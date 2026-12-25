using System.Buffers.Binary;
using Android.Hardware.Usb;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Usb;

/// <summary>
/// Android USB Host 串口链路实现（ISerialLink），内置 CDC-ACM 与 CH340 两种驱动，
/// 直接喂给桌面端同源的 ChisCartTransport / LkCartTransport / GbLinkBusTransport。
/// </summary>
internal sealed class AndroidUsbSerialLink : ISerialLink
{
    private const int Ch340Vid = 0x1A86;
    private const int Ch340Pid = 0x7523;
    private const int ControlTimeoutMs = 1000;
    private const int ReadBufferCapacity = 128 * 1024;

    private readonly UsbManager usbManager;
    private readonly UsbDevice device;
    private readonly UsbBulkStream stream;

    private UsbDeviceConnection? connection;
    private UsbInterface? controlInterface;
    private UsbInterface? dataInterface;
    private UsbEndpoint? inEndpoint;
    private UsbEndpoint? outEndpoint;
    private bool isCh340;
    private int baudRate = 115200;
    private bool dtrEnable;
    private bool rtsEnable;
    private bool disposed;

    public string PortName { get; }
    public int ReadTimeout { get; set; } = 3000;
    public int WriteTimeout { get; set; } = 3000;
    public bool IsOpen => connection is not null && !disposed;
    public Stream BaseStream => stream;

    public int BaudRate
    {
        get => baudRate;
        set
        {
            if (value <= 0) return;
            baudRate = value;
            if (connection is not null) ApplyLineCoding();
        }
    }

    public bool DtrEnable
    {
        get => dtrEnable;
        set
        {
            dtrEnable = value;
            if (connection is not null) ApplyControlLines();
        }
    }

    public bool RtsEnable
    {
        get => rtsEnable;
        set
        {
            rtsEnable = value;
            if (connection is not null) ApplyControlLines();
        }
    }

    public int BytesToRead
    {
        get
        {
            if (!IsOpen) return 0;
            stream.PollOnce(0);
            return stream.BufferedCount;
        }
    }

    public AndroidUsbSerialLink(string portName, UsbManager usbManager, UsbDevice device)
    {
        PortName = portName;
        this.usbManager = usbManager;
        this.device = device;
        stream = new UsbBulkStream(this);
    }

    public void Open()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (connection is not null) return;
        if (!usbManager.HasPermission(device))
            throw new UnauthorizedAccessException(LocalizedText.Tf("mobile", "usb_no_perm_port", "USB permission not granted for {0}", PortName));

        var conn = usbManager.OpenDevice(device)
            ?? throw new IOException(LocalizedText.Tf("mobile", "usb_open_failed", "Could not open USB device: {0}", PortName));
        try
        {
            isCh340 = device.VendorId == Ch340Vid && device.ProductId == Ch340Pid;
            SelectEndpoints(conn);
            connection = conn;

            if (isCh340) InitCh340(conn);
            ApplyLineCoding();
            ApplyControlLines();
            DiscardInBuffer();
        }
        catch
        {
            ReleaseInterfaces(conn);
            conn.Close();
            connection = null;
            throw;
        }
    }

    public void Close()
    {
        if (connection is not { } conn) return;
        connection = null;
        stream.ClearBuffer();
        ReleaseInterfaces(conn);
        conn.Close();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Close();
    }

    public int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);

    public int ReadByte()
    {
        byte[] one = new byte[1];
        int n = stream.Read(one, 0, 1);
        return n <= 0 ? -1 : one[0];
    }

    public string ReadTo(string value)
    {
        if (string.IsNullOrEmpty(value)) throw new ArgumentException("Delimiter cannot be empty.", nameof(value));
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            int b = ReadByte();
            if (b < 0) throw new TimeoutException("ReadTo timed out.");
            sb.Append((char)b);
            if (sb.Length >= value.Length && sb.ToString(sb.Length - value.Length, value.Length) == value)
                return sb.ToString(0, sb.Length - value.Length);
        }
    }

    public void Write(byte[] buffer, int offset, int count) => stream.Write(buffer, offset, count);

    public void DiscardInBuffer()
    {
        stream.ClearBuffer();
        if (connection is not { } conn || inEndpoint is not { } ep) return;
        byte[] drain = new byte[Math.Max(64, ep.MaxPacketSize)];
        for (int i = 0; i < 8; i++)
        {
            int n = conn.BulkTransfer(ep, drain, drain.Length, 10);
            if (n <= 0) break;
        }
    }

    public void DiscardOutBuffer() { }

    private void SelectEndpoints(UsbDeviceConnection conn)
    {
        UsbInterface? comm = null;
        UsbInterface? data = null;
        UsbEndpoint? epIn = null;
        UsbEndpoint? epOut = null;

        for (int i = 0; i < device.InterfaceCount; i++)
        {
            var iface = device.GetInterface(i);
            if (!isCh340 && iface.InterfaceClass == UsbClass.Comm && comm is null)
                comm = iface;

            UsbEndpoint? candIn = null;
            UsbEndpoint? candOut = null;
            for (int e = 0; e < iface.EndpointCount; e++)
            {
                var ep = iface.GetEndpoint(e);
                if (ep is null || ep.Type != UsbAddressing.XferBulk) continue;
                if (ep.Direction == UsbAddressing.In && candIn is null) candIn = ep;
                if (ep.Direction == UsbAddressing.Out && candOut is null) candOut = ep;
            }
            if (candIn is not null && candOut is not null && data is null)
            {
                data = iface;
                epIn = candIn;
                epOut = candOut;
            }
        }

        if (data is null || epIn is null || epOut is null)
            throw new IOException(LocalizedText.Tf("mobile", "usb_no_bulk_ep", "No compatible USB bulk serial endpoints found on {0}", PortName));

        if (comm is not null && !ReferenceEquals(comm, data))
        {
            conn.ClaimInterface(comm, true);
            controlInterface = comm;
        }
        if (!conn.ClaimInterface(data, true))
            throw new IOException(LocalizedText.Tf("mobile", "usb_claim_failed", "Could not claim USB data interface on {0}", PortName));
        dataInterface = data;
        inEndpoint = epIn;
        outEndpoint = epOut;
    }

    private void ReleaseInterfaces(UsbDeviceConnection conn)
    {
        try { if (dataInterface is not null) conn.ReleaseInterface(dataInterface); } catch { }
        try { if (controlInterface is not null) conn.ReleaseInterface(controlInterface); } catch { }
        dataInterface = null;
        controlInterface = null;
        inEndpoint = null;
        outEndpoint = null;
    }

    private void InitCh340(UsbDeviceConnection conn)
    {
        // CH340 标准初始化序列（与 usb-serial-for-android 对齐）
        Ch340Control(conn, 0xA1, 0, 0);
        Ch340Control(conn, 0x9A, 0x1312, 0xB282);
        Ch340Control(conn, 0x9A, 0x0F2C, 0x0008);
        Ch340Control(conn, 0x9A, 0x2518, 0x00C3);
        Ch340Control(conn, 0xA4, 0xFF, 0);
    }

    private void ApplyLineCoding()
    {
        if (connection is not { } conn) return;
        if (isCh340)
        {
            // 按 CH340 12MHz 主频计算 0x9A 分频寄存器（覆盖 115200 / 1M / 1.5M / 2M）
            (int factor, int divisor) = baudRate switch
            {
                >= 2_000_000 => (0x03, 0xF3),
                >= 1_500_000 => (0x03, 0xF4),
                >= 1_000_000 => (0x03, 0xFA),
                _ => ComputeCh340Factor(baudRate),
            };
            int value = (divisor << 8) | factor;
            Ch340Control(conn, 0x9A, 0x1312, value);
            Ch340Control(conn, 0x9A, 0x2518, 0x00C3); // 8N1
            return;
        }

        // 标准 USB CDC-ACM SET_LINE_CODING (0x20)
        byte[] coding = new byte[7];
        BinaryPrimitives.WriteInt32LittleEndian(coding, baudRate);
        coding[4] = 0; // 1 stop bit
        coding[5] = 0; // None parity
        coding[6] = 8; // 8 data bits
        int idx = controlInterface?.Id ?? dataInterface?.Id ?? 0;
        conn.ControlTransfer((UsbAddressing)0x21, 0x20, 0, idx, coding, coding.Length, ControlTimeoutMs);
    }

    private void ApplyControlLines()
    {
        if (connection is not { } conn) return;
        if (isCh340)
        {
            // CH340 DTR/RTS 为低有效
            int value = ~((dtrEnable ? 0x20 : 0) | (rtsEnable ? 0x40 : 0)) & 0xFF;
            Ch340Control(conn, 0xA4, value, 0);
            return;
        }

        int lineState = (dtrEnable ? 0x01 : 0) | (rtsEnable ? 0x02 : 0);
        int idx = controlInterface?.Id ?? dataInterface?.Id ?? 0;
        conn.ControlTransfer((UsbAddressing)0x21, 0x22, lineState, idx, null, 0, ControlTimeoutMs);
    }

    private static (int Factor, int Divisor) ComputeCh340Factor(int baud)
    {
        long[] baseClocks = [12_000_000 / 256, 12_000_000 / 64, 12_000_000 / 8, 12_000_000];
        long bestDiff = long.MaxValue;
        int bestFactor = 0, bestDiv = 0;
        for (int s = 0; s < baseClocks.Length; s++)
        {
            long clk = baseClocks[s];
            long div = (clk + baud / 2) / baud;
            if (div < 2 || div > 256) continue;
            long actual = clk / div;
            long diff = Math.Abs(actual - baud);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestFactor = s;
                bestDiv = (int)(256 - div);
            }
        }
        return (bestFactor, bestDiv);
    }

    private static void Ch340Control(UsbDeviceConnection conn, int request, int value, int index) =>
        conn.ControlTransfer((UsbAddressing)0x40, request, value, index, null, 0, ControlTimeoutMs);

    private int BulkReadRaw(byte[] dest, int timeoutMs)
    {
        if (connection is not { } conn || inEndpoint is not { } ep) return -1;
        return conn.BulkTransfer(ep, dest, dest.Length, Math.Max(1, timeoutMs));
    }

    private void BulkWriteRaw(byte[] buffer, int offset, int count)
    {
        if (connection is not { } conn || outEndpoint is not { } ep)
            throw new IOException(LocalizedText.T("mobile", "usb_not_open", "USB serial port is not open."));

        int maxPacket = Math.Max(64, Math.Min(16 * 1024, ep.MaxPacketSize * 64));
        int written = 0;
        byte[]? scratch = offset == 0 && count <= maxPacket ? null : new byte[maxPacket];
        while (written < count)
        {
            int chunk = Math.Min(maxPacket, count - written);
            int sent;
            if (scratch is null)
            {
                sent = conn.BulkTransfer(ep, buffer, chunk, Math.Max(100, WriteTimeout));
            }
            else
            {
                Buffer.BlockCopy(buffer, offset + written, scratch, 0, chunk);
                sent = conn.BulkTransfer(ep, scratch, chunk, Math.Max(100, WriteTimeout));
            }
            if (sent < 0)
                throw new TimeoutException(LocalizedText.Tf("mobile", "usb_write_timeout", "USB bulk write timed out or failed ({0}/{1} bytes sent).", written, count));
            written += sent;
        }
    }

    private sealed class UsbBulkStream(AndroidUsbSerialLink owner) : Stream
    {
        private readonly object sync = new();
        private readonly byte[] ring = new byte[ReadBufferCapacity];
        private readonly byte[] rxChunk = new byte[16 * 1024];
        private int head;
        private int count;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public int BufferedCount { get { lock (sync) return count; } }

        public void ClearBuffer()
        {
            lock (sync) { head = 0; count = 0; }
        }

        public void PollOnce(int timeoutMs)
        {
            int space;
            lock (sync) space = ring.Length - count;
            if (space <= 0) return;
            int n = owner.BulkReadRaw(rxChunk, timeoutMs);
            if (n <= 0) return;
            lock (sync)
            {
                int copy = Math.Min(n, ring.Length - count);
                for (int i = 0; i < copy; i++)
                {
                    ring[(head + count) % ring.Length] = rxChunk[i];
                    count++;
                }
            }
        }

        public override int Read(byte[] buffer, int offset, int length)
        {
            if (length <= 0) return 0;
            int timeoutMs = owner.ReadTimeout <= 0 ? int.MaxValue : owner.ReadTimeout;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            while (true)
            {
                lock (sync)
                {
                    if (count > 0)
                    {
                        int take = Math.Min(length, count);
                        for (int i = 0; i < take; i++)
                        {
                            buffer[offset + i] = ring[head];
                            head = (head + 1) % ring.Length;
                            count--;
                        }
                        return take;
                    }
                }

                if (!owner.IsOpen) return 0;
                long remaining = timeoutMs == int.MaxValue ? 500 : timeoutMs - sw.ElapsedMilliseconds;
                if (remaining <= 0) throw new TimeoutException(LocalizedText.T("mobile", "usb_read_timeout", "USB bulk read timed out."));
                PollOnce((int)Math.Min(250, Math.Max(10, remaining)));
            }
        }

        public override void Write(byte[] buffer, int offset, int length) => owner.BulkWriteRaw(buffer, offset, length);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
