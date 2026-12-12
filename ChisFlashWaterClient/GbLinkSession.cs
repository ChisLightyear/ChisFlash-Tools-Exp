using System.Buffers.Binary;
using System.Diagnostics;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

// GB-Link CDC 帧、GBA BIOS Multiboot 和 Cart Doctor 的 CMD_CART_RUN。
// 协议及配套 GBA 程序版本见 Assets/GB-Link-NOTICE.txt。
internal sealed partial class GbLinkSession(Stream stream)
{
    private const int BatchWords = 14;
    private const uint Ready = 0x52454459;
    private const uint Done = 0x444F4E45;
    private const uint Continue = 0x4742C047;
    private const uint Abort = 0x4742AB0B;
    private const uint CartRun = 0x47420007;

    private static IOException LinkError(string stage) => new(ClientText.Tf("client", "gblink_link_error",
        "GB-Link communication failed ({0}). Check the cable and restart the GBA without a cartridge, then analyze again.", stage));

    private void ConfigureLink(bool gbc)
    {
        SendFrame(0, [0, 2]); // 固件的 GB_LINK 透传模式
        Thread.Sleep(100);
        // 仅切换联机口参考电压。GBA 引导用 3.3 V，GBC 菜单运行后才用 5 V。
        SendFrame(0, gbc ? [0x41] : [0x40]);
        Thread.Sleep(100);
        SendFrame(0, gbc ? [0x30, 50, 0, 0, 1] : [0x30, 36, 0, 0, 4]);
        Thread.Sleep(50);
    }

    internal void ConfigureGbc() => ConfigureLink(gbc: true);

    internal void BootGbc()
    {
        ConfigureLink(gbc: false);
        WaitForBios(switchToGbc: true);
        SendMultiboot("gba-switch-to-gbc_mb.gba");
        Thread.Sleep(3000);
    }

    internal bool Configure(bool allowMultiboot)
    {
        ConfigureLink(gbc: false);
        if (!allowMultiboot) return false;
        uint initial = Exchange(0);
        if (initial == Ready) return false;
        if (initial == Done)
        {
            Exchange(Abort);
            WaitReady(5000);
            return false;
        }

        if (!WaitForBios(switchToGbc: false)) return false;
        SendMultiboot("gba-cart-dumper_mb.gba");
        Thread.Sleep(1800);
        WaitReady(5000);
        return true;
    }

    private bool WaitForBios(bool switchToGbc)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 15000)
        {
            uint reply = Exchange(0x6202);
            if (reply == Ready)
            {
                if (switchToGbc) throw LinkError("GBA → GBC");
                return false;
            }
            Thread.Sleep(10);
            if (reply >> 16 == 0x7202) return true;
        }
        throw LinkError("Multiboot");
    }

    private void SendFrame(byte channel, ReadOnlySpan<byte> data)
    {
        Span<byte> frame = stackalloc byte[69];
        frame[0] = 0x47;
        frame[1] = 0x42;
        frame[2] = channel;
        BinaryPrimitives.WriteUInt16LittleEndian(frame[3..], (ushort)data.Length);
        data.CopyTo(frame[5..]);
        stream.Write(frame[..(5 + data.Length)]);
    }

    private void ReceiveData(Span<byte> destination)
    {
        Span<byte> header = stackalloc byte[5];
        Span<byte> payload = stackalloc byte[64];
        while (!destination.IsEmpty)
        {
            stream.ReadExactly(header);
            int size = BinaryPrimitives.ReadUInt16LittleEndian(header[3..]);
            if (header[0] != 0x47 || header[1] != 0x42 || size > payload.Length)
                throw LinkError("CDC");
            stream.ReadExactly(payload[..size]);
            if (header[2] == 2) continue; // 状态帧与 SPI 数据分通道返回
            if (header[2] != 1 || size == 0 || size > destination.Length)
                throw LinkError("SPI");
            payload[..size].CopyTo(destination);
            destination = destination[size..];
        }
    }

    internal byte[] ExchangeBytes(ReadOnlySpan<byte> bytes)
    {
        byte[] reply = new byte[bytes.Length];
        for (int offset = 0; offset < bytes.Length; offset += 56)
        {
            int count = Math.Min(56, bytes.Length - offset);
            SendFrame(1, bytes.Slice(offset, count));
            ReceiveData(reply.AsSpan(offset, count));
        }
        return reply;
    }

    // 帧长度和程序内容用小端，联机线上的每个 32 位字用大端。
    private void Exchange(Span<uint> words)
    {
        Span<byte> buffer = stackalloc byte[BatchWords * 4];
        while (!words.IsEmpty)
        {
            int count = Math.Min(BatchWords, words.Length);
            Span<byte> batch = buffer[..(count * 4)];
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteUInt32BigEndian(batch[(i * 4)..], words[i]);
            SendFrame(1, batch);
            ReceiveData(batch);
            for (int i = 0; i < count; i++)
                words[i] = BinaryPrimitives.ReadUInt32BigEndian(batch[(i * 4)..]);
            words = words[count..];
        }
    }

    private uint Exchange(uint word)
    {
        Span<uint> single = [word];
        Exchange(single);
        return single[0];
    }

    private static uint BiosChecksum(uint checksum, uint word)
    {
        for (int i = 0; i < 32; i++)
        {
            bool bit = ((checksum ^ word) & 1) != 0;
            checksum = (checksum >> 1) ^ (bit ? 0xC37Bu : 0);
            word >>= 1;
        }
        return checksum;
    }

    internal static byte[] LoadPayload(string name)
    {
        using var resource = typeof(GbLinkSession).Assembly.GetManifestResourceStream("ChisFlashWaterClient." + name)
            ?? throw LinkError(name);
        byte[] data = new byte[resource.Length];
        resource.ReadExactly(data);
        return data;
    }

    private void SendMultiboot(string name)
    {
        byte[] rom = LoadPayload(name);
        Array.Resize(ref rom, (rom.Length + 15) & ~15);

        Exchange(0x6102);
        Span<uint> header = stackalloc uint[0xC0 / 2];
        for (int i = 0; i < header.Length; i++)
            header[i] = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(i * 2));
        Exchange(header);
        Exchange(0x6200);
        Exchange(0x6202);
        Exchange(0x63D1);
        uint token = Exchange(0x63D1);
        if (token >> 24 != 0x73) throw LinkError("BIOS");
        uint client = (token >> 16) & 0xFF;
        uint seed = 0xFFFF00D1 | (client << 8);
        uint handshake = (client + 0x0F) & 0xFF;
        Exchange(0x6400 | handshake);
        uint lengthReply = Exchange((uint)(rom.Length - 0x190) / 4);
        uint checksum = 0xC387;
        Span<uint> batch = stackalloc uint[BatchWords];
        for (int start = 0xC0; start < rom.Length; start += BatchWords * 4)
        {
            int count = Math.Min(BatchWords, (rom.Length - start) / 4);
            for (int i = 0; i < count; i++)
            {
                int offset = start + i * 4;
                uint word = BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(offset));
                checksum = BiosChecksum(checksum, word);
                seed = unchecked(seed * 0x6F646573 + 1);
                batch[i] = word ^ seed ^ (0xFE000000 - (uint)offset) ^ 0x43202F2F;
            }
            Exchange(batch[..count]);
            for (int i = 0; i < count; i++)
                if (batch[i] >> 16 != (ushort)(start + i * 4))
                    throw LinkError($"BIOS +0x{start + i * 4:X}");
        }
        checksum = BiosChecksum(checksum, 0xFFFF0000 | ((lengthReply >> 8) & 0xFF00) | handshake);
        Exchange(0x65);
        var timer = Stopwatch.StartNew();
        while (Exchange(0x65) >> 16 != 0x75)
        {
            if (timer.ElapsedMilliseconds >= 5000) throw LinkError("BIOS ACK");
            Thread.Sleep(10);
        }
        Exchange(0x66);
        Exchange(checksum & 0xFFFF);
    }

    private void WaitReady(int timeoutMs)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < timeoutMs)
        {
            uint reply = Exchange(0);
            if (reply == Ready) return;
            if (reply == Done) Exchange(Abort);
            Thread.Sleep(25);
        }
        throw LinkError("READY");
    }

    private void BeginCommand(uint command)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            WaitReady(10000);
            if (Exchange(command) == Ready && Exchange(0x4742600D) == ~command) return;
        }
        throw LinkError($"CMD 0x{command:X8}");
    }

    // 每节 64 个字加一个异或值，只有 GBA 明确返回 FAIL 时才重传该节。
    private void SendSections(ReadOnlySpan<byte> program)
    {
        Span<uint> section = stackalloc uint[65];
        int failures = 0;
        while (!program.IsEmpty)
        {
            uint sum = 0;
            for (int i = 0; i < 64; i++)
            {
                section[i] = BinaryPrimitives.ReadUInt32LittleEndian(program[(i * 4)..]);
                sum ^= section[i];
            }
            section[64] = sum;
            Exchange(section);
            uint ack = Exchange(Continue);
            if (ack == 0x4641494C && ++failures <= 8) continue;
            if (ack != 0x4F4B4F4B) throw LinkError($"ACK 0x{ack:X8}");
            failures = 0;
            program = program[256..];
        }
    }

    private byte[] ReceiveSections(uint size)
    {
        byte[] result = new byte[size];
        Span<uint> section = stackalloc uint[65];
        int failures = 0;
        for (int offset = 0; offset < result.Length;)
        {
            section.Clear();
            Exchange(section);
            uint sum = 0;
            for (int i = 0; i < 64; i++) sum ^= section[i];
            if (sum != section[64])
            {
                if (++failures > 50)
                {
                    Exchange(Abort);
                    throw LinkError("XOR");
                }
                Exchange(0x4742BAD0);
                continue;
            }
            Exchange(Continue);
            failures = 0;
            for (int i = 0; i < 64; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + i * 4), section[i]);
            offset += 256;
        }
        return result;
    }

    internal byte[] Run(ReadOnlySpan<byte> program)
    {
        if (program.Length is 0 or > 0x20000 || program.Length % 256 != 0)
            throw new ArgumentOutOfRangeException(nameof(program));
        BeginCommand(CartRun);
        uint length = (uint)program.Length;
        Span<uint> request = [length, ~length];
        Exchange(request);
        if (request[1] != length) throw LinkError("CMD_CART_RUN length");
        SendSections(program);
        WaitDone(60000);
        uint size = Exchange(0);
        if (size is 0 or > 0x4000 || size % 256 != 0) throw LinkError("result length");
        return ReceiveSections(size);
    }

    private void WaitDone(int timeoutMs)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < timeoutMs)
        {
            uint reply = Exchange(0);
            if (reply == Done)
            {
                Exchange(Continue);
                return;
            }
            if (reply == Ready) throw LinkError("unexpected READY");
            Thread.Sleep(200);
        }
        throw LinkError("DONE");
    }
}
