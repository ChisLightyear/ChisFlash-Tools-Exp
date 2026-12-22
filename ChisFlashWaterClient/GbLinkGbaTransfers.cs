using System.Buffers.Binary;
using System.Numerics;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal sealed partial class GbLinkSession
{
    private const uint RomWindow = 0x2000000;

    internal byte[] DumpRom(Action<int>? progress)
    {
        BeginCommand(0x47420001);
        WaitDone(60000);
        uint length = Exchange(0);
        if (length == uint.MaxValue) throw MissingCart();
        if (length is 0 or > RomWindow || length % 256 != 0) throw LinkError("ROM length");
        byte[] data = new byte[length];
        ReceiveRecords(data, progress, default);
        return data;
    }

    internal void DumpRange(uint start, Span<byte> data, Action<int>? progress, CancellationToken cancellationToken = default)
    {
        uint length = (uint)data.Length;
        if (length is 0 or > RomWindow || start > RomWindow - length || ((start | length) & 255) != 0)
            throw new ArgumentOutOfRangeException(nameof(start));
        BeginCommand(0x47420008);
        Span<uint> request = [start, length, ~(start ^ length)];
        Exchange(request);
        if (request[1] != start || request[2] != length) throw LinkError("CMD_DUMP_RANGE");
        WaitDone(60000);
        ReceiveRecords(data, progress, cancellationToken);
    }

    // 官方 ROM 流跨 USB 帧连续发送 DATA、FILL 和 END。坏记录从未收齐的第一节续传。
    private void ReceiveRecords(Span<byte> data, Action<int>? progress, CancellationToken cancellationToken)
    {
        const uint poll = 0x47425EED, finish = 0x4742F1A1, seek = 0x53000000;
        const uint dataTag = 0xDA, fillTag = 0xF1, endTag = 0xE0;
        Span<uint> batch = stackalloc uint[BatchWords];
        Span<uint> record = stackalloc uint[66];
        int have = 0, need = 0, failures = 0;
        uint next = 0, sections = (uint)data.Length / 256;
        while (true)
        {
            if (cancellationToken.IsCancellationRequested || failures > 50)
            {
                Exchange(Abort);
                cancellationToken.ThrowIfCancellationRequested();
                throw LinkError($"ROM section {next}");
            }
            batch.Fill(poll);
            bool seeking = failures > 0 && have == 0;
            if (seeking) batch[0] = seek | next;
            Exchange(batch);
            for (int i = seeking ? 1 : 0; i < batch.Length; i++)
            {
                uint word = batch[i];
                if (have == 0)
                {
                    uint tag = word >> 24;
                    uint index = word & 0xFFFFFF;
                    if (tag == endTag && index == sections && next == sections)
                    {
                        Exchange(finish);
                        return;
                    }
                    if (index != next || next >= sections || tag is not (dataTag or fillTag))
                    {
                        failures++;
                        break;
                    }
                    need = tag == dataTag ? 66 : 4;
                }
                record[have++] = word;
                if (have < need) continue;
                have = 0;
                uint check = record[0];
                for (int j = 1; j < need - 1; j++) check = BitOperations.RotateLeft(check, 1) ^ record[j];
                uint count = need == 4 ? record[2] : 1;
                if (record[need - 1] != check || count == 0 || count > sections - next)
                {
                    failures++;
                    break;
                }
                int bytes = (int)count * 256;
                var destination = data.Slice((int)next * 256, bytes);
                if (need == 4)
                    System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(destination).Fill(record[1]);
                else
                    for (int j = 0; j < 64; j++)
                        BinaryPrimitives.WriteUInt32LittleEndian(destination[(j * 4)..], record[j + 1]);
                failures = 0;
                next += count;
                progress?.Invoke(bytes);
            }
        }
    }

    private static IOException MissingCart() => new(ClientText.T("client", "gblink_missing_cart", "No GBA cartridge detected."));

    // 单卡存档由 GBA 程序判定实际介质和长度，写入前须收到主机的 GO。
    internal byte[] TransferSave(byte[]? input, int? expectedBytes = null)
    {
        BeginCommand(input is null ? 0x47420002u : 0x47420003u);
        WaitDone(60000);
        Span<uint> sizes = [0, 0];
        Exchange(sizes);
        if (sizes[0] == uint.MaxValue) throw MissingCart();
        uint length = sizes[1];
        if (length == 0) throw new IOException(ClientText.T("client", "gblink_missing_save", "No cartridge save memory detected."));
        if (length > 0x20000 || length % 256 != 0 || input is not null && input.Length < length ||
            expectedBytes.HasValue && length != expectedBytes.Value)
        {
            Exchange(Abort);
            throw new IOException(ClientText.Tf("client", "gblink_save_length", "GB-Link: cartridge save requires {0} bytes.", length));
        }
        if (input is null)
        {
            WaitDone(120000);
            return ReceiveSections(length);
        }
        Exchange(0x4742600D);
        SendSections(input.AsSpan(0, (int)length));
        WaitDone(180000);
        return input.Length == length ? input : input[..(int)length];
    }
}
