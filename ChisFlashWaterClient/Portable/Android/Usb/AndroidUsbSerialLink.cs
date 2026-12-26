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
            if (!conn.ClaimInterface(comm, true))
                throw new IOException(LocalizedText.Tf("mobile", "usb_claim_comm_failed", "Could not claim USB control interface on {0}", PortName));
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
        Ch340Control(conn, 0xA1, 0, 0, "init-ver");
        Ch340Control(conn, 0x9A, 0x1312, 0xB282, "init-baud");
        Ch340Control(conn, 0x9A, 0x0F2C, 0x0008, "init-prescaler");
        Ch340Control(conn, 0x9A, 0x2518, 0x00C3, "init-lcr");
        Ch340Control(conn, 0xA4, 0xFF, 0, "init-modem");
    }

    private void ApplyLineCoding()
    {
        if (connection is not { } conn) return;
        if (isCh340)
        {
            // 对照 usb-serial-for-android (Ch34xSerialDriver) / Linux ch341.c 精确分频算法
            var (val1, val2) = ComputeCh340BaudRegisters(baudRate);
            Ch340Control(conn, 0x9A, 0x1312, val1, "baud-val1");
            Ch340Control(conn, 0x9A, 0x0F2C, val2, "baud-val2");
            Ch340Control(conn, 0x9A, 0x2518, 0x00C3, "lcr-8n1"); // 8N1
            return;
        }

        // 标准 USB CDC-ACM SET_LINE_CODING (0x20)
        byte[] coding = new byte[7];
        BinaryPrimitives.WriteInt32LittleEndian(coding, baudRate);
        coding[4] = 0; // 1 stop bit
        coding[5] = 0; // None parity
        coding[6] = 8; // 8 data bits
        int idx = controlInterface?.Id ?? dataInterface?.Id ?? 0;
        int rc = conn.ControlTransfer((UsbAddressing)0x21, 0x20, 0, idx, coding, coding.Length, ControlTimeoutMs);
        if (rc < 0)
            throw new IOException(LocalizedText.Tf("mobile", "usb_ctrl_failed", "USB control transfer failed ({0}, code {1}).", "CDC-SET_LINE_CODING", rc));
    }

    private void ApplyControlLines()
    {
        if (connection is not { } conn) return;
        if (isCh340)
        {
            // CH340 DTR/RTS 为低有效
            int value = ~((dtrEnable ? 0x20 : 0) | (rtsEnable ? 0x40 : 0)) & 0xFF;
            Ch340Control(conn, 0xA4, value, 0, "modem-lines");
            return;
        }

        int lineState = (dtrEnable ? 0x01 : 0) | (rtsEnable ? 0x02 : 0);
        int idx = controlInterface?.Id ?? dataInterface?.Id ?? 0;
        int rc = conn.ControlTransfer((UsbAddressing)0x21, 0x22, lineState, idx, null, 0, ControlTimeoutMs);
        if (rc < 0)
            throw new IOException(LocalizedText.Tf("mobile", "usb_ctrl_failed", "USB control transfer failed ({0}, code {1}).", "CDC-SET_CONTROL_LINE_STATE", rc));
    }

    internal static (int Val1, int Val2) ComputeCh340BaudRegisters(int baud)
    {
        if (baud <= 0) throw new ArgumentOutOfRangeException(nameof(baud));
        const long baudBaseFactor = 1_532_620_800L;
        long factor = baudBaseFactor / baud;
        int divisor = 3;
        while (factor > 0xFFF0 && divisor > 0)
        {
            factor >>= 3;
            divisor--;
        }
        if (factor > 0xFFF0)
            throw new ArgumentOutOfRangeException(nameof(baud), $"Unsupported CH340 baud rate: {baud}");
        factor = 0x10000 - factor;
        // 置位 0x0080 防止 CH340/CH341 等待缓冲区满才上报
        int val1 = (int)((factor & 0xFF00) | (uint)(divisor | 0x0080));
        int val2 = (int)(factor & 0x00FF);
        return (val1, val2);
    }

    private static void Ch340Control(UsbDeviceConnection conn, int request, int value, int index, string stage)
    {
        int rc = conn.ControlTransfer((UsbAddressing)0x40, request, value, index, null, 0, ControlTimeoutMs);
        if (rc < 0)
            throw new IOException(LocalizedText.Tf("mobile", "usb_ctrl_failed", "USB control transfer failed ({0}, code {1}).", stage, rc));
    }

    private int BulkReadRaw(byte[] dest, int length, int timeoutMs)
    {
        if (connection is not { } conn || inEndpoint is not { } ep) return -1;
        int clamped = Math.Clamp(length, 1, dest.Length);
        return conn.BulkTransfer(ep, dest, clamped, Math.Max(1, timeoutMs));
    }

    private void BulkWriteRaw(byte[] buffer, int offset, int count)
    {
        if (connection is not { } conn || outEndpoint is not { } ep)
            throw new IOException(LocalizedText.T("mobile", "usb_not_open", "USB serial port is not open."));
        if (count <= 0) return;

        int maxChunk = Math.Max(64, Math.Min(16 * 1024, ep.MaxPacketSize * 64));
        int written = 0;
        int totalTimeoutMs = Math.Max(100, WriteTimeout);
        byte[] scratch = new byte[Math.Min(maxChunk, count)];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (written < count)
        {
            long remainingMs = totalTimeoutMs - sw.ElapsedMilliseconds;
            if (remainingMs <= 0)
                throw new TimeoutException(LocalizedText.Tf("mobile", "usb_write_timeout", "USB bulk write timed out or failed ({0}/{1} bytes sent).", written, count));

            int chunk = Math.Min(scratch.Length, count - written);
            Buffer.BlockCopy(buffer, offset + written, scratch, 0, chunk);
            int sent = conn.BulkTransfer(ep, scratch, chunk, (int)Math.Max(50, Math.Min(totalTimeoutMs, remainingMs)));
            if (sent < 0)
                throw new TimeoutException(LocalizedText.Tf("mobile", "usb_write_timeout", "USB bulk write timed out or failed ({0}/{1} bytes sent).", written, count));
            if (sent == 0)
            {
                if (sw.ElapsedMilliseconds >= totalTimeoutMs)
                    throw new TimeoutException(LocalizedText.Tf("mobile", "usb_write_timeout", "USB bulk write timed out or failed ({0}/{1} bytes sent).", written, count));
                Thread.Sleep(2);
                continue;
            }
            written += sent;
            sw.Restart();
        }
    }

    private sealed class UsbBulkStream(AndroidUsbSerialLink owner) : Stream
    {
        private readonly object sync = new();
        private readonly object ioSync = new();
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
            int maxPacket = Math.Max(64, owner.inEndpoint?.MaxPacketSize ?? 64);
            lock (ioSync)
            {
                int space;
                lock (sync) space = ring.Length - count;
                // 按 maxPacket 向下对齐可接收空间，确保绝不截断或静默丢弃字节
                if (space < maxPacket) return;
                int requestLen = Math.Min(rxChunk.Length, (space / maxPacket) * maxPacket);
                int n = owner.BulkReadRaw(rxChunk, requestLen, timeoutMs);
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
