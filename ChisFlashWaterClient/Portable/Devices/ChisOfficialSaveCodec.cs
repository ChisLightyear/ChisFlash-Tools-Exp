using System.Buffers.Binary;
using System.Diagnostics;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal sealed class ChisOfficialSaveCodec(IChisSaveBus bus, bool carbonateFlashGbxCompatibility = false,
    CancellationToken cancellation = default, Action<int>? delay = null)
{
    private const int IoTimeout = 2000;
    private const uint EepromWord = 0xFFFF00;
    private const uint EepromByte = EepromWord << 1;
    private const uint Mbc7Register = 0xA080;
    private const byte Cs = 0x80, Clk = 0x40, Di = 2;

    private void Require(bool ok)
    {
        if (!ok) throw new IOException(bus.DescribeLastAckFailure());
    }

    private void Poll(int timeout, Func<int, bool> ready, string key)
    {
        long start = Stopwatch.GetTimestamp();
        int remaining = timeout;
        while (remaining > 0)
        {
            if (ready(remaining)) return;
            (delay ?? Thread.Sleep)(1);
            remaining = timeout - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        throw new TimeoutException(ClientText.T("client", key, key));
    }

    private static void CheckEepromRange(bool is64K, uint block, int length)
    {
        if (length % 8 != 0 || (long)block * 8 + length > (is64K ? 8192 : 512))
            throw new ArgumentOutOfRangeException(nameof(block));
    }

    // 每个数据位占一个小端半字。最后的停止位保留为零。
    private static byte[] Request(bool is64K, uint block, ReadOnlySpan<byte> data)
    {
        int width = is64K ? 14 : 6;
        var packet = new byte[(3 + width + 8 * data.Length) * 2];
        packet[0] = 1;
        packet[2] = data.IsEmpty ? (byte)1 : (byte)0;
        int pos = 4;
        for (int shift = width - 1; shift >= 0; shift--, pos += 2)
            packet[pos] = (byte)((block >> shift) & 1);
        foreach (byte b in data)
            for (int shift = 7; shift >= 0; shift--, pos += 2)
                packet[pos] = (byte)((b >> shift) & 1);
        return packet;
    }

    internal void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination)
    {
        CheckEepromRange(is64K, startBlock, destination.Length);
        byte[] reply = new byte[136];
        for (int offset = 0; offset < destination.Length; offset += 8)
        {
            cancellation.ThrowIfCancellationRequested();
            Require(bus.TryWriteRom(EepromWord, Request(is64K, startBlock++, []), IoTimeout));
            Require(bus.TryReadRom(EepromByte, reply, IoTimeout));
            // 跳过前四个半字，只取每个半字的 D0。
            int pos = 8;
            for (int i = offset; i < offset + 8; i++)
            {
                int b = 0;
                for (int bit = 0; bit < 8; bit++, pos += 2) b = (b << 1) | (reply[pos] & 1);
                destination[i] = (byte)b;
            }
        }
    }

    internal void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data)
    {
        // 155 / 171 字节帧会在兼容模式下拆包，CS1 不能在位流中途释放。
        if (carbonateFlashGbxCompatibility)
            throw new NotSupportedException(ClientText.T("client", "carbonate_eeprom_write",
                "Switch to normal mode or use an LK programmer to write GBA EEPROM."));
        CheckEepromRange(is64K, startBlock, data.Length);
        byte[] status = new byte[2];
        for (int offset = 0; offset < data.Length; offset += 8)
        {
            cancellation.ThrowIfCancellationRequested();
            Require(bus.TryWriteRom(EepromWord, Request(is64K, startBlock++, data.AsSpan(offset, 8)), IoTimeout));
            Poll(100, timeout =>
            {
                Require(bus.TryReadRom(EepromByte, status, timeout));
                return (status[0] & 1) != 0;
            }, "chis_eeprom_timeout");
        }
    }

    private void Pins(byte value) => Require(bus.TryWriteGbc(Mbc7Register, [value], IoTimeout));

    private int Sample(int timeout)
    {
        byte[] value = new byte[1];
        Require(bus.TryReadGbc(Mbc7Register, value, timeout));
        return value[0] & 1;
    }

    private void Shift(int bits, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            byte low = (byte)(Cs | (((bits >> i) & 1) * Di));
            Pins(low);
            Pins((byte)(low | Clk));
            Pins(low);
        }
    }

    private void Command(int command)
    {
        Pins(0);
        Pins(Cs);
        Shift(command, 11);
    }

    private static int WordAddress(uint address, int length)
    {
        if ((address & 1) != 0 || (length & 1) != 0 || (long)address + length > 512)
            throw new ArgumentOutOfRangeException(nameof(address));
        return (int)(address >> 1);
    }

    internal void ReadGbcMbc7Eeprom(uint address, byte[] destination)
    {
        int word = WordAddress(address, destination.Length);
        for (int i = 0; i < destination.Length; i += 2)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                Command(0x600 | word++);
                int value = 0;
                for (int bit = 0; bit < 16; bit++)
                {
                    Pins(Cs);
                    Pins(Cs | Clk);
                    value = (value << 1) | Sample(IoTimeout);
                    Pins(Cs);
                }
                BinaryPrimitives.WriteUInt16BigEndian(destination.AsSpan(i), (ushort)value);
            }
            finally { Pins(0); }
        }
    }

    internal void WriteGbcMbc7Eeprom(uint address, byte[] data)
    {
        int word = WordAddress(address, data.Length);
        cancellation.ThrowIfCancellationRequested();
        try
        {
            Command(0x4C0); // EWEN
            Pins(0);
            for (int i = 0; i < data.Length; i += 2)
            {
                cancellation.ThrowIfCancellationRequested();
                Command(0x500 | word++);
                Shift(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i)), 16);
                Pins(0);
                Pins(Cs);
                Poll(50, timeout => Sample(timeout) == 1, "chis_mbc7_timeout");
                Pins(0);
            }
        }
        finally
        {
            try { Command(0x400); } // EWDS
            finally { Pins(0); }
        }
    }

    internal void WriteGbaAtmelSavePage(uint address, byte[] data)
    {
        if (data.Length != 128 || address % 128 != 0 || address > 0xFF80)
            throw new ArgumentOutOfRangeException(nameof(address));
        cancellation.ThrowIfCancellationRequested();
        Require(bus.TryWriteRam(0x5555, [0xAA], IoTimeout));
        Require(bus.TryWriteRam(0x2AAA, [0x55], IoTimeout));
        Require(bus.TryWriteRam(0x5555, [0xA0], IoTimeout));
        Require(bus.TryWriteRam(address, data, IoTimeout));
        byte[] tail = new byte[1];
        Poll(100, timeout =>
        {
            Require(bus.TryReadRam(address + 127, tail, timeout));
            return tail[0] == data[127];
        }, "chis_atmel_timeout");
    }

    internal void ProgramGbaDacs(uint address, byte[] data)
    {
        if ((address & 1) != 0 || (data.Length & 1) != 0 || (address & 0x1FFF) + data.Length > 8192)
            throw new ArgumentOutOfRangeException(nameof(address));
        byte[] status = new byte[2];
        for (int i = 0; i < data.Length; i += 2)
        {
            cancellation.ThrowIfCancellationRequested();
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i));
            if (value == 0xFFFF) continue;
            uint current = address + (uint)i, word = current >> 1;
            Require(bus.TryWriteGbaNorCommands([(word, 0x10), (word, value), (word, 0x70)], IoTimeout));
            Poll(100, timeout =>
            {
                Require(bus.TryReadRom(current, status, timeout));
                return (status[0] & 0x80) != 0;
            }, "chis_dacs_timeout");
            if ((status[0] & 0x18) != 0)
                throw new IOException(ClientText.Tf("client", "chis_dacs_error",
                    "DACS programming failed at 0x{0:X7} (SR 0x{1:X2}).", current, status[0]));
        }
    }

    internal void WriteGbcMbc6FlashBlock(uint address, byte[] data)
    {
        if (data.Length != 128) throw new ArgumentOutOfRangeException(nameof(data));
        Require(bus.TryWriteGbc(address, data, IoTimeout));
    }
}
