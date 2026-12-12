using System.Buffers.Binary;
using System.Diagnostics;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

// Cart Doctor 的 GBC 菜单加载 gbc-agent.bin。每次打开串口接管一次，关闭时回到菜单。
internal sealed partial class GbLinkGbcTransport(GbLinkSession link, Action<int>? transferObserver)
{
    private const byte Loader = 0x5C;
    private const byte Ready = 0xA7;
    private const byte Done = 0xD7;
    private const byte Info = 10;
    private const byte Exit = 11;
    private const int ChunkSize = 0x800;
    private const int MaxFrame = 0xB00 - 2;
    private bool inMenu;

    private static IOException Failure(string stage) => new(ClientText.Tf("client", "gblink_gbc_error",
        "GB-Link GB/GBC communication failed ({0}). Check the link cable and the GBC menu on the GBA.", stage));

    private static ushort Fletcher(ReadOnlySpan<byte> data, ushort seed = 0)
    {
        int first = seed & 255;
        int second = seed >> 8;
        foreach (byte value in data)
        {
            first = (first + value) & 255;
            second = (second + first) & 255;
        }
        return (ushort)(first | (second << 8));
    }

    private byte Sync(byte expected, int timeoutMs, byte? alternate = null)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            byte[] reply = link.ExchangeBytes([0, 0x5A, 0x96]);
            if (reply[1] == reply[2] && (reply[2] == expected || reply[2] == alternate)) return reply[2];
            if (reply[2] == Loader && alternate != Loader) throw Failure("loader");
        } while (timer.ElapsedMilliseconds < timeoutMs);
        throw Failure($"sync 0x{expected:X2}");
    }

    private void SendBlock(ReadOnlySpan<byte> data)
    {
        ushort length = checked((ushort)data.Length);
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(header, length);
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], (ushort)~length);
        link.ExchangeBytes(header);
        byte[] body = new byte[length + 2];
        data.CopyTo(body);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(length), Fletcher(data));
        link.ExchangeBytes(body);
    }

    // 返回状态、已执行操作数和数据。损坏的结果只要求重发结果帧，不能重做擦写。
    private byte[] Receive(int attempts)
    {
        for (int i = 0; i < attempts; i++)
        {
            byte[] header = link.ExchangeBytes([0, 0]);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(header);
            if (length is >= 3 and <= MaxFrame)
            {
                byte[] frame = link.ExchangeBytes(new byte[length + 2]);
                ushort check = Fletcher(frame.AsSpan(0, length), Fletcher(header));
                if (check == BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(length)))
                {
                    link.ExchangeBytes([1]);
                    return frame[..length];
                }
            }
            if (i + 1 == attempts) break;
            link.ExchangeBytes([0]);
            Sync(Done, 5000);
        }
        throw Failure("Fletcher");
    }

    internal void Connect()
    {
        inMenu = false;
        flashBank = -1;
        templateLoaded = false;
        link.ConfigureGbc();
        var timer = Stopwatch.StartNew();
        int uploads = 0;
        byte[] enter = [0xC5, 0xC5, 0xC5, 0xC5, 0xC5, 0xC5, 0xC5, 0xC5];
        while (timer.ElapsedMilliseconds < 5000)
        {
            byte[] reply = link.ExchangeBytes(enter);
            if (reply[6] != reply[7]) continue;
            switch (reply[7])
            {
                case Ready:
                    if (Run([Info], 2)[0] == 1) return;
                    Run([Exit], 0);
                    break;
                case Done:
                    Sync(Done, 2000);
                    Receive(4);
                    break;
                case Loader:
                    if (++uploads > 3) throw Failure("upload");
                    if (link.ExchangeBytes([0xA5])[0] != Loader) continue;
                    SendBlock(GbLinkSession.LoadPayload("gbc-agent.bin"));
                    if (Sync(Ready, 3000, Loader) != Ready) continue;
                    // 上一步已经完成 READY 握手，直接发送 INFO。
                    SendBlock([Info]);
                    Sync(Done, 3000);
                    if (Receive(4) is not [0, 1, 0, 1, 0]) throw Failure("agent version");
                    return;
            }
        }
        throw Failure("CMD_ENTER");
    }

    internal void Disconnect()
    {
        if (inMenu) return;
        if (templateLoaded || UseMbcx && flashBank > 0) FinishBankAccess();
        Run([Exit], 0);
        inMenu = true;
    }

    private byte[] Run(ReadOnlySpan<byte> program, int resultLength, int? flashAddress = null,
        int operations = 1, int timeoutMs = 30000, bool erase = false)
    {
        if (inMenu) throw Failure("agent");
        byte tag = Sync(Ready, 5000, Done);
        while (tag == Done)
        {
            Receive(4);
            tag = Sync(Ready, 5000, Done);
        }
        for (int attempt = 0; attempt < 5; attempt++)
        {
            SendBlock(program);
            if (Sync(Done, timeoutMs, Ready) == Ready) continue;
            byte[] frame = Receive(5);
            int executed = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1));
            if (frame[0] == 1 && (flashAddress.HasValue || erase))
            {
                // Cart Doctor 在 NOR 等待超时后退出命令模式，保留原始出错位置。
                try { Run(ResetNor, 0, timeoutMs: 10000); }
                catch (Exception ex) when (ex is IOException or TimeoutException) { }
            }
            if (flashAddress is int address && frame.Length == 7)
            {
                ushort offset = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(3));
                if (frame[0] == 1 || offset != 0xFFFF)
                    throw new IOException(ClientText.Tf("client", "gblink_gbc_program_error",
                        "GB-Link NOR write failed at 0x{0:X4} (status {1}, read 0x{2:X2}, expected 0x{3:X2}).",
                        address + offset, frame[0], frame[5], frame[6]));
            }
            if (frame[0] != 0 || executed != operations || frame.Length != resultLength + 3)
                throw Failure($"op {program[0]}, status {frame[0]}, count {executed}");
            return frame[3..];
        }
        throw Failure("program");
    }

    // GB/GBC 总线只映射两段卡带窗口，中间的 VRAM 和后面的 WRAM 正在运行程序。
    private static void CheckWindow(uint address, int length, bool romOnly = false)
    {
        long end = (long)address + length;
        if (end <= 0x8000 || (!romOnly && address >= 0xA000 && end <= 0xC000)) return;
        throw new ArgumentOutOfRangeException(nameof(address), $"GB-Link 0x{address:X4}+0x{length:X}");
    }

    internal void Read(uint address, Span<byte> data)
    {
        CheckWindow(address, data.Length);
        while (!data.IsEmpty)
        {
            int count = Math.Min(ChunkSize, data.Length);
            byte[] result = Run([2, (byte)address, (byte)(address >> 8), (byte)count, (byte)(count >> 8)], count);
            result.CopyTo(data);
            transferObserver?.Invoke(count);
            address += (uint)count;
            data = data[count..];
        }
    }

    internal void Write(uint address, ReadOnlySpan<byte> data)
    {
        CheckWindow(address, data.Length);
        if (data.Length == 1)
        {
            Run([1, (byte)address, (byte)(address >> 8), data[0]], 0);
            return;
        }
        WriteBlocks(address, data, flash: false);
    }

    internal void ProgramRom(uint address, ReadOnlySpan<byte> data)
    {
        CheckWindow(address, data.Length, romOnly: true);
        WriteBlocks(address, data, flash: true);
    }

    // TMPL 的四步依次写 AA、55、A0 和目标字节，使用 ChisFlash 的 AMD /WR 命令。
    private static ReadOnlySpan<byte> WriteTemplate => [
        5, 4, 0, 0xAA, 0xAA, 0x0A, 0, 0x55, 0x55, 0x05,
        0, 0xA0, 0xAA, 0x0A, 3, 0, 0, 0
    ];

    private void WriteBlocks(uint address, ReadOnlySpan<byte> data, bool flash)
    {
        ReadOnlySpan<byte> template = WriteTemplate;
        int prefix = flash ? template.Length : 0;
        while (!data.IsEmpty)
        {
            int count = Math.Min(ChunkSize, data.Length);
            byte[] program = new byte[prefix + 5 + count];
            if (flash) template.CopyTo(program);
            Span<byte> op = program.AsSpan(prefix);
            op[0] = flash ? (byte)6 : (byte)9; // PROG 或 WRBLK
            BinaryPrimitives.WriteUInt16LittleEndian(op[1..], (ushort)address);
            BinaryPrimitives.WriteUInt16LittleEndian(op[3..], (ushort)count);
            data[..count].CopyTo(op[5..]);
            if (flash) Run(program, 4, (int)address, operations: 2, timeoutMs: 120000);
            else Run(program, 0);
            transferObserver?.Invoke(count);
            address += (uint)count;
            data = data[count..];
        }
    }
}
