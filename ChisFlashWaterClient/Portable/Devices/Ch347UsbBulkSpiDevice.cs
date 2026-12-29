using System.Buffers.Binary;

namespace ChisFlashWaterClient;

/// <summary>
/// 纯托管跨平台 CH347 USB Bulk SPI 协议驱动（基于 flashrom ch347_spi.c 帧格式），
/// 供 Android USB Host OTG 直连与离线单测使用。
/// </summary>
internal sealed class Ch347UsbBulkSpiDevice(IUsbBulkPipe pipe, string deviceKey) : ICh347SpiDevice
{
    private const byte CmdSpiSetCfg = 0xC0;
    private const byte CmdSpiCsCtrl = 0xC1;
    private const byte CmdSpiInOut = 0xC2;

    private const byte CsAssert = 0x00;
    private const byte CsDeassert = 0x40;
    private const byte CsChange = 0x80;

    private const int DefaultTimeoutMs = 2000;
    private const int MaxBulkSpiChunk = 507; // 3B header + 507B payload = 510 <= 512B USB packet
    private const int MaxEmptyReadRetries = 4;

    private readonly IUsbBulkPipe pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));
    private readonly object ioLock = new();
    private bool disposed;

    public string DeviceKey { get; } = deviceKey;

    public void Configure(Ch347SpiSettings settings)
    {
        lock (ioLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            // 29 字节 0xC0 配置帧（3 字节头 + 26 字节 SPI_InitTypeDef 等效负载）
            byte[] packet = new byte[29];
            packet[0] = CmdSpiSetCfg;
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(1, 2), 26);
            // [3..4] SPI_Direction = 0x0000 (2-line full duplex)
            // [5..6] SPI_Mode = 0x0104 (Master)
            packet[5] = 0x04;
            packet[6] = 0x01;
            // [7..8] SPI_DataSize = 0x0000 (8-bit)
            ushort cpol = (settings.Mode & 2) != 0 ? (ushort)0x0002 : (ushort)0x0000;
            ushort cpha = (settings.Mode & 1) != 0 ? (ushort)0x0001 : (ushort)0x0000;
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(9, 2), cpol);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(11, 2), cpha);
            // [13..14] SPI_NSS = 0x0200 (Software NSS)
            packet[14] = 0x02;
            ushort prescaler = (ushort)((settings.ClockDivisor & 0x07) << 3);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(15, 2), prescaler);
            ushort firstBit = settings.MsbFirst ? (ushort)0x0000 : (ushort)0x0080;
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(17, 2), firstBit);
            // [19..20] CRC polynomial = 7
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(19, 2), 7);
            // [21..22] WriteReadInterval = 0
            packet[23] = settings.DefaultOutData;
            // [24] OtherCfg = 0 (CS1/CS2 active low)
            packet[24] = 0x00;

            WriteAll(packet, 0, packet.Length);

            byte[] reply = new byte[4];
            ReadExact(reply, 0, reply.Length);
            if (reply[0] != CmdSpiSetCfg || reply[3] != 0)
                throw new IOException($"CH347 SPI init failed (cmd=0x{reply[0]:X2}, status=0x{reply[3]:X2}).");
        }
    }

    public void Transfer(Ch347ChipSelectMode chipSelect, ReadOnlySpan<byte> tx, Span<byte> rx)
    {
        if (tx.IsEmpty) return;
        if (!rx.IsEmpty && rx.Length < tx.Length)
            throw new ArgumentException("Receive buffer is smaller than transmit buffer.", nameof(rx));

        lock (ioLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            var (cs1, cs2) = chipSelect switch
            {
                Ch347ChipSelectMode.Cs1 => ((byte)(CsAssert | CsChange), (byte)(CsDeassert | CsChange)),
                Ch347ChipSelectMode.Cs2 => ((byte)(CsDeassert | CsChange), (byte)(CsAssert | CsChange)),
                Ch347ChipSelectMode.Cs1AndCs2 => ((byte)(CsAssert | CsChange), (byte)(CsAssert | CsChange)),
                _ => ((byte)(CsDeassert | CsChange), (byte)(CsDeassert | CsChange)),
            };

            SendCsControl(cs1, cs2);
            bool bodyFailed = false;
            try
            {
                int offset = 0;
                while (offset < tx.Length)
                {
                    int chunkLen = Math.Min(MaxBulkSpiChunk, tx.Length - offset);
                    byte[] cmd = new byte[3 + chunkLen];
                    cmd[0] = CmdSpiInOut;
                    BinaryPrimitives.WriteUInt16LittleEndian(cmd.AsSpan(1, 2), (ushort)chunkLen);
                    tx.Slice(offset, chunkLen).CopyTo(cmd.AsSpan(3));

                    WriteAll(cmd, 0, cmd.Length);

                    byte[] reply = new byte[3 + chunkLen];
                    ReadExact(reply, 0, reply.Length);
                    ushort replyLen = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(1, 2));
                    if (reply[0] != CmdSpiInOut || replyLen != chunkLen)
                        throw new IOException($"CH347 SPI transfer response mismatch (cmd=0x{reply[0]:X2}, len={replyLen}, expected={chunkLen}).");

                    if (!rx.IsEmpty)
                        reply.AsSpan(3, chunkLen).CopyTo(rx.Slice(offset, chunkLen));
                    offset += chunkLen;
                }
            }
            catch
            {
                bodyFailed = true;
                throw;
            }
            finally
            {
                if (bodyFailed)
                {
                    try { SendCsControl((byte)(CsDeassert | CsChange), (byte)(CsDeassert | CsChange)); } catch { }
                }
                else
                {
                    SendCsControl((byte)(CsDeassert | CsChange), (byte)(CsDeassert | CsChange));
                }
            }
        }
    }

    private void SendCsControl(byte cs1, byte cs2)
    {
        byte[] cmd = new byte[13];
        cmd[0] = CmdSpiCsCtrl;
        BinaryPrimitives.WriteUInt16LittleEndian(cmd.AsSpan(1, 2), 10);
        cmd[3] = cs1;
        cmd[8] = cs2;
        WriteAll(cmd, 0, cmd.Length);
    }

    private void WriteAll(byte[] buffer, int offset, int count)
    {
        int written = 0;
        while (written < count)
        {
            int n = pipe.BulkWrite(buffer, offset + written, count - written, DefaultTimeoutMs);
            if (n <= 0)
                throw new IOException($"CH347 bulk write failed ({written}/{count} B).");
            written += n;
        }
        int maxOut = pipe.MaxPacketSizeOut;
        if (count > 0 && maxOut > 0 && count % maxOut == 0)
            pipe.BulkWrite([], 0, 0, DefaultTimeoutMs);
    }

    private void ReadExact(byte[] buffer, int offset, int count)
    {
        int read = 0;
        int emptyRetries = 0;
        while (read < count)
        {
            int n = pipe.BulkRead(buffer, offset + read, count - read, DefaultTimeoutMs);
            if (n > 0)
            {
                read += n;
                emptyRetries = 0;
                continue;
            }
            if (n < 0)
                throw new IOException($"CH347 bulk read failed with status {n}.");
            if (++emptyRetries > MaxEmptyReadRetries)
                throw new IOException($"CH347 bulk read returned empty packets repeatedly ({read}/{count} B).");
        }
    }

    public void Dispose()
    {
        lock (ioLock)
        {
            if (disposed) return;
            disposed = true;
            try { SendCsControl((byte)(CsDeassert | CsChange), (byte)(CsDeassert | CsChange)); } catch { }
            pipe.Dispose();
        }
    }
}
