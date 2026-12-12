using System.Buffers.Binary;
using System.Diagnostics;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal sealed partial class GbLinkGbcTransport
{
    private int flashBank = -1;
    private bool templateLoaded;
    internal bool UseMbcx { get; set; }

    private static ReadOnlySpan<byte> MapperDefaults => [1, 0, 0, 0, 1, 0, 0x30, 0, 1, 0, 0x21, 1];
    private static ReadOnlySpan<byte> ResetNor => [1, 0, 0, 0xF0];

    internal byte[] ReadFlashId()
    {
        // 保留官方配置匹配用的原始字节，同时按上位机现有格式返回四个 ID 字段。
        byte[] raw = Run([.. MapperDefaults, .. ResetNor, 1, 0xAA, 0x0A, 0xAA, 1, 0x55, 5, 0x55,
            1, 0xAA, 0x0A, 0x90, 2, 0, 0, 0x20, 0, .. ResetNor], 32, operations: 9);
        UseMbcx = raw.AsSpan(0, 4).SequenceEqual(new byte[] { 0xC2, 0xC2, 0x7E, 0x7E });
        return [raw[0], raw[2], raw[0x1C], raw[0x1E]];
    }

    internal byte[] ReadCfi()
    {
        byte[] cfi = Run([.. MapperDefaults, .. ResetNor, 1, 0xAA, 0x0A, 0x98,
            2, 0, 0, 0, 4, .. ResetNor], 0x400, operations: 7);
        return cfi[..0x100];
    }

    // 与 Cart Doctor 的 GbFlashMapper 一样，先选 8 MiB 分区，再选其中的 16 KiB bank。
    private int AppendBank(List<byte> program, int bank)
    {
        if ((uint)bank >= (UseMbcx ? 2048u : 512u)) throw Failure($"bank {bank}");
        int operations = 0;
        int partition = bank >> 9;
        if (UseMbcx && ((bank & 0x1FF) == 0 || flashBank != partition))
        {
            program.AddRange([1, 0, 0, 5, 1, 0, 0x40, 0x82, 1, 0, 0xA0, (byte)partition, 1, 0, 0, 0, 4, 100, 0]);
            operations += 5;
        }
        program.AddRange([1, 0, 0x30, (byte)((bank >> 8) & 1), 1, 0, 0x21, (byte)bank]);
        operations += 2;
        // AA 也是 AMD 解锁序列的首字节。按官方配置追加分隔写。
        if ((byte)bank == 0xAA)
        {
            program.AddRange([1, 0, 0x40, 0]);
            operations++;
        }
        return operations;
    }

    internal void SelectBank(int bank)
    {
        var program = new List<byte>();
        int operations = AppendBank(program, bank);
        Run(program.ToArray(), 0, operations: operations);
        flashBank = bank >> 9;
    }

    internal void ProgramBank(int bank, int offset, ReadOnlySpan<byte> data)
    {
        if (offset < 0 || offset > 0x4000 - data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        while (!data.IsEmpty)
        {
            var program = new List<byte>(ChunkSize + 64);
            if (!templateLoaded) program.AddRange(WriteTemplate);
            int operations = AppendBank(program, bank) + (templateLoaded ? 1 : 2);
            int address = (UseMbcx || bank != 0 ? 0x4000 : 0) + offset;
            int count = Math.Min(ChunkSize, data.Length);
            program.AddRange([6, (byte)address, (byte)(address >> 8), (byte)count, (byte)(count >> 8)]);
            program.AddRange(data[..count]);
            Run(program.ToArray(), 4, address, operations, 120000);
            flashBank = bank >> 9;
            templateLoaded = true;
            transferObserver?.Invoke(count);
            offset += count;
            data = data[count..];
        }
    }

    private void FinishBankAccess()
    {
        var program = new List<byte>();
        program.AddRange(ResetNor);
        int operations = AppendBank(program, 0);
        program.AddRange(MapperDefaults);
        Run(program.ToArray(), 0, operations: operations + 4);
        flashBank = 0;
        templateLoaded = false;
    }

    internal void Erase(int? sectorOffset)
    {
        bool chip = !sectorOffset.HasValue;
        int offset = sectorOffset ?? 0;
        int bank = offset >> 14;
        int address = chip ? 0xAAA : ((UseMbcx || bank != 0 ? 0x4000 : 0) + (offset & 0x3FFF));
        int waitAddress = chip ? 0 : address;
        int timeout = chip ? (UseMbcx ? 120000 : 300000) : 20000;
        int ticks = timeout * 64 / 1000;
        var program = new List<byte>();
        int operations = AppendBank(program, bank);
        program.AddRange([
            1, 0, 0, 0xF0,
            1, 0xAA, 0x0A, 0xAA, 1, 0x55, 5, 0x55, 1, 0xAA, 0x0A, 0x80,
            1, 0xAA, 0x0A, 0xAA, 1, 0x55, 5, 0x55,
            1, (byte)address, (byte)(address >> 8), chip ? (byte)0x10 : (byte)0x30,
            3, (byte)waitAddress, (byte)(waitAddress >> 8), 0xFF, 0xFF, (byte)ticks, (byte)(ticks >> 8),
            1, 0, 0, 0xF0
        ]);
        Run(program.ToArray(), 1, operations: operations + 9, timeoutMs: timeout + (chip ? 60000 : 30000), erase: true);
        flashBank = bank >> 9;
    }

    // 整卡传输由 GBC 菜单执行。先通过 agent 读头部，然后 EXIT，避免把菜单命令发给 agent。
    private byte[] ReadHeader()
    {
        var header = Run([1, 0, 0, 0, 1, 0, 0x60, 0, 2, 0, 1, 0x50, 0], 0x50, operations: 3);
        int sum = 0;
        for (int i = 0x34; i <= 0x4C; i++) sum -= header[i] + 1;
        if ((byte)sum != header[0x4D]) throw Failure("GB header");
        return header;
    }

    private byte[] ReadClock()
    {
        var ops = new List<byte> { 1, 0, 0, 0x0A, 1, 0, 0x60, 0, 1, 0, 0x60, 1 };
        for (byte reg = 8; reg <= 12; reg++)
            ops.AddRange([1, 0, 0x40, reg, 2, 0, 0xA0, 1, 0]);
        ops.AddRange([1, 0, 0x40, 0, 1, 0, 0, 0]);
        var raw = Run(ops.ToArray(), 5, operations: 15);
        if (raw.All(value => value == 0xFF)) return [];
        ReadOnlySpan<byte> masks = [0x3F, 0x3F, 0x1F, 0xFF, 0xC1];
        byte[] record = new byte[48];
        for (int i = 0; i < 5; i++)
            record[4 * i] = record[4 * i + 20] = (byte)(raw[i] & masks[i]);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(40), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return record;
    }

    private static int SaveSize(int index) => index switch
    {
        1 => 2048, 2 => 8192, 3 => 32768, 4 => 131072, 5 => 65536, 6 => 512, _ => 0
    };

    private static int RomSize(int index) => index switch
    {
        >= 0 and <= 8 => 32768 << index,
        0x12 => 72 * 16384, 0x13 => 80 * 16384, 0x14 => 96 * 16384, _ => 0
    };

    private byte ExchangeByte(byte value) => link.ExchangeBytes([value])[0];

    private int BeginTransfer(byte type, int inputSize = 0)
    {
        Disconnect();
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 5000)
        {
            if (ExchangeByte((byte)(0xC0 | type)) != 0xF5) continue;
            byte received = ExchangeByte(0);
            byte index = ExchangeByte(0);
            byte check = ExchangeByte(0);
            if (check != (0xF5 ^ received ^ index))
            {
                ExchangeByte(0);
                continue;
            }
            if (received != type)
            {
                ExchangeByte(0);
                throw Failure("transfer type");
            }
            int length = type == 1 ? RomSize(index) : SaveSize(index);
            if (length == 0 || type == 3 && inputSize != length)
            {
                ExchangeByte(type == 3 ? (byte)0 : (byte)0xCA);
                throw Failure($"size {index}");
            }
            ExchangeByte(1);
            return length;
        }
        throw Failure("0xF5");
    }

    private static byte Xor(ReadOnlySpan<byte> data)
    {
        byte check = 0;
        foreach (byte value in data) check ^= value;
        return check;
    }

    private byte[] ReceiveDump(byte type)
    {
        var result = new byte[BeginTransfer(type)];
        byte[] zeros = new byte[256];
        for (int offset = 0; offset < result.Length;)
        {
            byte[] section = link.ExchangeBytes(zeros);
            if (ExchangeByte(0) != Xor(section))
            {
                ExchangeByte(0);
                continue;
            }
            ExchangeByte(1);
            section.CopyTo(result, offset);
            offset += section.Length;
            transferObserver?.Invoke(section.Length);
        }
        return result;
    }

    internal byte[] DumpRom()
    {
        ReadHeader();
        return ReceiveDump(1);
    }

    internal byte[] TransferSave(byte[]? input)
    {
        var header = ReadHeader();
        byte type = header[0x47];
        int size = type is 5 or 6 ? 512 : SaveSize(header[0x49]);
        if (size == 0 || type is not (2 or 3 or 5 or 6 or 8 or 9 or 0x0C or 0x0D or 0x10 or 0x12 or 0x13 or
            0x1A or 0x1B or 0x1D or 0x1E or 0xFC or 0xFE or 0xFF))
            throw new IOException(ClientText.T("client", "gblink_missing_save", "No cartridge save memory detected."));
        if (input is null)
        {
            byte[] clock = type == 0x10 ? ReadClock() : [];
            byte[] save = ReceiveDump(2);
            return clock.Length == 0 ? save : [.. save, .. clock];
        }
        if (input.Length < size)
            throw new IOException(ClientText.Tf("client", "gblink_save_length", "GB-Link: cartridge save requires {0} bytes.", size));
        BeginTransfer(3, size);
        for (int offset = 0; offset < size; offset += 256)
        {
            var section = input.AsSpan(offset, 256);
            for (int attempt = 1; ; attempt++)
            {
                link.ExchangeBytes(section);
                ExchangeByte(Xor(section));
                if (ExchangeByte(0) == 1) break;
                if (attempt == 8) throw Failure($"SRAM 0x{offset:X}");
            }
            transferObserver?.Invoke(section.Length);
        }
        return input.Length == size ? input : input[..size];
    }
}
