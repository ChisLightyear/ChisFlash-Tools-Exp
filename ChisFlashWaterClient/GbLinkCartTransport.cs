using System.Buffers.Binary;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal sealed class GbLinkCartTransport(GbLinkSession session, Action<int>? transferObserver)
{
    // 对应 GBA 端 cartops.h。每条操作四个小端字，末尾一条全零 END，再放附加数据。
    private enum Op : uint { Write16 = 1, Write8 = 2, Read16 = 3, ReadSave = 4, Configure = 7, Program = 8, WriteSave = 13 }
    private readonly record struct Operation(Op Code, uint A, uint B, uint C = 0);
    private const int OpBytes = 16;
    private const int ResultHeader = 8;
    private const int MaxRead = 0x4000 - ResultHeader;
    private const uint RomMask = 0x01FFFFFF;

    internal byte[] DumpRom()
    {
        var data = session.DumpRom(transferObserver);
        // Cart Doctor 只在末尾擦除区跨过一个 ROM 容量边界时裁掉 FF。
        int end = data.AsSpan().LastIndexOfAnyExcept((byte)0xFF) + 1;
        return end > 0 && System.Numerics.BitOperations.RoundUpToPowerOf2((uint)end) < data.Length
            ? data[..end] : data;
    }

    internal bool SelectBucket(int bucket)
    {
        Execute([new(Op.Write8, 2, (uint)((bucket >> 3) & 15) << 4),
            new(Op.Write8, 3, (uint)(0x40 | ((bucket & 7) << 3)))]);
        return true;
    }

    internal void DumpRange(uint start, Span<byte> data, CancellationToken token) =>
        session.DumpRange(start, data, transferObserver, token);

    internal byte[] TransferSave(byte[]? input, int? expectedBytes = null)
    {
        byte[] data = session.TransferSave(input, expectedBytes);
        transferObserver?.Invoke(data.Length);
        return data;
    }

    private byte[] Execute(ReadOnlySpan<Operation> ops, ReadOnlySpan<byte> extra = default, ReadOnlySpan<byte> data = default)
    {
        int offset = (ops.Length + 1) * OpBytes;
        byte[] program = new byte[(offset + extra.Length + data.Length + 255) & ~255];
        for (int i = 0; i < ops.Length; i++)
        {
            Span<byte> entry = program.AsSpan(i * OpBytes, OpBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)ops[i].Code);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], ops[i].A);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], ops[i].B);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], ops[i].C);
        }
        extra.CopyTo(program.AsSpan(offset));
        data.CopyTo(program.AsSpan(offset + extra.Length));
        byte[] result = session.Run(program);
        uint executed = BinaryPrimitives.ReadUInt32LittleEndian(result);
        uint status = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(4));
        if (status != 0 || executed != ops.Length)
            throw new IOException(ClientText.Tf("client", "gblink_cart_error",
                "GB-Link: GBA operation {0}/{1} failed (status {2}, address 0x{3:X8}, value 0x{4:X4}).",
                executed, ops.Length, status, BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(8)),
                BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(12))));
        return result;
    }

    internal byte[] ReadNorId()
    {
        byte[] result = Execute([
            new(Op.Write16, 0xAAA, 0xAA), new(Op.Write16, 0x554, 0x55), new(Op.Write16, 0xAAA, 0x90),
            new(Op.Read16, 0, 4), new(Op.Read16, 0x1C, 4), new(Op.Write16, 0, 0xF0)
        ]);
        return result.AsSpan(ResultHeader, 8).ToArray();
    }

    internal void Read(bool ram, uint address, Span<byte> destination)
    {
        while (!destination.IsEmpty)
        {
            int prefix = ram ? 0 : (int)(address & 1);
            int count = Math.Min(MaxRead - prefix, destination.Length);
            uint start = ram ? address : (address & RomMask) - (uint)prefix;
            int length = count + prefix;
            if (!ram) length += length & 1;
            byte[] result = Execute([new(ram ? Op.ReadSave : Op.Read16, start, (uint)length)]);
            if (result.Length < ResultHeader + length)
                throw new IOException(ClientText.T("client", "gblink_short_read", "GB-Link returned an incomplete cartridge read."));
            result.AsSpan(ResultHeader + prefix, count).CopyTo(destination);
            transferObserver?.Invoke(count);
            destination = destination[count..];
            address += (uint)count;
        }
    }

    internal void WriteNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands)
    {
        var ops = new Operation[commands.Length];
        for (int i = 0; i < commands.Length; i++)
            ops[i] = new(Op.Write16, (commands[i].WordAddress << 1) & RomMask, commands[i].Value);
        Execute(ops);
    }

    internal void WriteRom(uint wordAddress, ReadOnlySpan<byte> data)
    {
        if (data.Length % 2 != 0) throw new ArgumentException(nameof(data));
        var ops = new Operation[data.Length / 2];
        for (int i = 0; i < ops.Length; i++)
            ops[i] = new(Op.Write16, ((wordAddress + (uint)i) << 1) & RomMask,
                BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]));
        Execute(ops);
    }

    internal void WriteRam(uint address, ReadOnlySpan<byte> data)
    {
        if (data.Length == 1) Execute([new(Op.Write8, address, data[0])]);
        else Execute([new(Op.WriteSave, 2 * OpBytes, address, (uint)data.Length)], data);
        transferObserver?.Invoke(data.Length);
    }

    // AMD 写缓冲按实际页宽配置，首尾不足一页按单字写，避免跨页或填充相邻数据。
    internal void ProgramRom(uint address, ReadOnlySpan<byte> data, ushort pageBytes)
    {
        if ((address & 1) != 0 || data.Length % 2 != 0 || pageBytes > 4096 || pageBytes % 2 != 0)
            throw new ArgumentException(ClientText.T("client", "gblink_alignment", "Invalid GB-Link NOR address, length or buffer size."));
        int page = Math.Max(2, (int)pageBytes);
        while (!data.IsEmpty)
        {
            int inPage = (int)(address % page);
            int count = Math.Min(data.Length, 0x10000);
            int unit = 2;
            if (inPage != 0) count = Math.Min(count, page - inPage);
            else if (count >= page)
            {
                unit = page;
                count -= count % page;
            }

            byte[] profile = BuildProfile((uint)unit);
            const uint profileOffset = 3 * OpBytes;
            uint dataOffset = profileOffset + (uint)profile.Length;
            Execute([new(Op.Configure, profileOffset, (uint)profile.Length),
                new(Op.Program, dataOffset, address & RomMask, (uint)count)], profile, data[..count]);
            transferObserver?.Invoke(count);
            address += (uint)count;
            data = data[count..];
        }
    }

    private static byte[] BuildProfile(uint unit)
    {
        // kinds 低字节指定地址，次字节指定数值。GBA 在每个写单元结束后轮询最后一字。
        const uint absolute = 0x0101, start = 0x0102, wordCount = 0x0202, payload = 0x0303;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(1u); // AMD
        writer.Write(unit);
        writer.Write(unit / 2 - 1);
        writer.Write(0x00800080u);
        writer.Write(250u);
        writer.Write(unit == 2 ? 4u : 6u);
        Step(absolute, 0xAAA, 0xAA);
        Step(absolute, 0x554, 0x55);
        if (unit == 2) Step(absolute, 0xAAA, 0xA0);
        else
        {
            Step(start, 0, 0x25);
            Step(wordCount, 0, 0);
        }
        Step(payload, 0, 0);
        if (unit != 2) Step(start, 0, 0x29);
        return buffer.ToArray();

        void Step(uint kinds, uint address, uint value)
        {
            writer.Write(kinds);
            writer.Write(address);
            writer.Write(value);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0xFFFFu);
        }
    }
}
