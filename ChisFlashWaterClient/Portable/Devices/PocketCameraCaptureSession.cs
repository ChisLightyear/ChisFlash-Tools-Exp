using System.Diagnostics;
using System.Numerics;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

internal interface IPocketCameraSensorBus
{
    int FirmwareVersion { get; }
    bool SupportsLiveCapture => FirmwareVersion >= 16;
    int FrameHeight => 121;
    bool ClockWaitsForReady => false;
    Action Begin();
    byte[] ReadHeader();
    void WriteBus(uint address, byte value);
    byte[] ReadRam(uint address, int length);
    void WriteRam(uint address, byte[] data);
    void ToggleClock(uint pulses, byte frequencyMhz);
}

internal sealed class WaterPocketCameraSensorBus(WaterDeviceProtocol device) : IPocketCameraSensorBus
{
    internal static IPocketCameraSensorBus Create(WaterDeviceProtocol device) => device.Bus switch
    {
        { SupportsCameraLiveView: true } => new WaterPocketCameraSensorBus(device),
        ChisCartTransport { Programmer: CarbonateProgrammer } => new CarbonateChisPocketCameraSensorBus(device),
        _ => throw new NotSupportedException(CameraText.Get("requires"))
    };

    private readonly LkCartTransport lk = device.CameraTransport;
    public int FirmwareVersion => device.FirmwareVersion;
    public bool SupportsLiveCapture => device.Bus.SupportsCameraLiveView;
    public int FrameHeight => lk.Programmer is CarbonateProgrammer ? 128 : 121;
    public Action Begin() => lk.BeginCamera();
    public byte[] ReadHeader()
    {
        byte[] header = new byte[0x150];
        lk.Read(true, false, 0, header);
        return header;
    }
    public void WriteBus(uint address, byte value) => lk.WriteBus(true, address, [value]);
    public byte[] ReadRam(uint address, int length) => device.ReadCameraRamNoCsPulse(address, length);
    public void WriteRam(uint address, byte[] data) => device.WriteCameraRamNoCsPulse(address, data);
    public void ToggleClock(uint pulses, byte frequencyMhz) => device.ToggleClock(pulses, frequencyMhz);
}

internal sealed class CarbonateChisPocketCameraSensorBus(WaterDeviceProtocol device, Action<int>? delay = null)
    : IPocketCameraSensorBus
{
    private readonly Action<int> wait = delay ?? Thread.Sleep;
    public int FirmwareVersion => device.FirmwareVersion;
    public bool SupportsLiveCapture => true;
    public int FrameHeight => 128;
    public bool ClockWaitsForReady => true;

    public Action Begin()
    {
        int restored = 0;
        void Restore()
        {
            if (Interlocked.Exchange(ref restored, 1) != 0) return;
            try { device.SetCartPhiDiv(0); }
            finally { device.SetCartPower(1); }
        }
        try
        {
            device.SetCartPower(2);
            device.SetCartPhiDiv(0);
            wait(200);
            return Restore;
        }
        catch { Restore(); throw; }
    }

    public byte[] ReadHeader() => ReadRam(0, 0x150);
    public void WriteBus(uint address, byte value) => WriteRam(address, [value]);

    public byte[] ReadRam(uint address, int length)
    {
        var data = new byte[length];
        if (!device.TryReadGbc(address, data, 2000)) throw new IOException(device.DescribeLastAckFailure());
        return data;
    }

    public void WriteRam(uint address, byte[] data)
    {
        if (!device.TryWriteGbc(address, data, 2000)) throw new IOException(device.DescribeLastAckFailure());
    }

    private void RunClock(int milliseconds)
    {
        try
        {
            // STC8H 的 44.2368 MHz 主频经 44 分频后约为 1.0054 MHz。
            device.SetCartPhiDiv(44);
            wait(milliseconds);
        }
        finally { device.SetCartPhiDiv(0); }
    }

    public void ToggleClock(uint pulses, byte frequencyMhz)
    {
        if (frequencyMhz != 1) throw new NotSupportedException(CameraText.Get("clock"));
        RunClock(Math.Max(15, (int)((pulses + 999L) / 1000) + 5));
        // 读取状态前必须停钟。原生模式按时间输出方波，曝光未结束时才补时钟。
        for (int extra = 0; (ReadRam(0xA000, 1)[0] & 1) != 0; extra++)
        {
            if (extra == 15) throw new TimeoutException(CameraText.Get("timeout"));
            RunClock(20);
        }
    }
}

internal sealed class PocketCameraCaptureSession : IDisposable
{
    // 对齐 FlashGBX 5.2.1 的美版相机 ROM 中增益表、测光步进与抖动次序。
    private static readonly byte[][] ContrastAnchors =
    [
        [128,148,220,255], [130,149,210,255], [132,150,202,255], [134,150,196,255],
        [136,151,190,255], [138,151,184,255], [139,152,178,245], [140,152,172,235],
        [141,152,170,221], [142,152,168,208], [143,152,166,196], [144,152,164,186],
        [146,152,161,177], [148,152,157,168], [150,152,153,160], [152,152,152,152]
    ];
    private static readonly int[] ExposureShifts =
    [
        2,3,3,3,4,3,4,4,4,4,4,4,4,4,4,4,
        4,4,4,5,4,5,5,5,5,5,6,5,6,6,6,7,
        7,8,9,16,16,16,9,8,7,7,6,6,5,6,5,5,
        5,5,4,5, .. Enumerable.Repeat(4, 28), .. Enumerable.Repeat(3, 80)
    ];
    private static readonly byte[] Ranks = [0,12,3,15,8,4,11,7,2,14,1,13,10,6,9,5];
    private readonly IPocketCameraSensorBus bus;
    private readonly Stopwatch lastCheck = new();
    private Action? restore;
    private byte[]? header;
    private int lastContrast;
    internal int Exposure { get; private set; }
    internal int UsedExposure { get; private set; }
    internal int Level { get; private set; }

    internal PocketCameraCaptureSession(IPocketCameraSensorBus bus, int exposure = 0x1000)
    {
        if (!bus.SupportsLiveCapture) throw new NotSupportedException(CameraText.Get("requires"));
        if ((uint)exposure > 0xFFFF) throw new ArgumentOutOfRangeException(nameof(exposure));
        this.bus = bus;
        Exposure = UsedExposure = exposure;
        restore = bus.Begin();
        try
        {
            CheckCamera();
            bus.WriteBus(0x4000, 0x10);
            WaitReady();
            bus.WriteRam(0xA001, [0xE4, 0, 0, 3, 0xA0]);
        }
        catch { Dispose(); throw; }
    }

    private void CheckCamera()
    {
        byte[] current = bus.ReadHeader();
        if (current.Length != 0x150 || current[0x147] != 0xFC ||
            (header != null && !current.AsSpan().SequenceEqual(header)))
            throw new IOException(CameraText.Get("wrong"));
        header = current;
        lastCheck.Restart();
    }

    private byte[] Read(int length)
    {
        byte[] data = bus.ReadRam(0xA000, length);
        return data.Length == length ? data : throw new IOException(CameraText.Get("short"));
    }

    private void WaitReady()
    {
        if ((Read(1)[0] & 1) == 0) return;
        Thread.Sleep(100);
        if ((Read(1)[0] & 1) != 0) throw new TimeoutException(CameraText.Get("timeout"));
    }

    internal byte[] CaptureFrame(int brightness = 10, int contrast = 8, bool verticalSharpening = true)
    {
        ObjectDisposedException.ThrowIf(restore is null, this);
        if (brightness is < 1 or > 16 || contrast is < 1 or > 16)
            throw new ArgumentException(CameraText.Get("range"));
        if (lastCheck.ElapsedMilliseconds >= 1000) CheckCamera();
        bus.WriteBus(0x4000, 0x10);
        if (contrast != lastContrast)
        {
            byte[] a = ContrastAnchors[contrast - 1], matrix = new byte[48];
            for (int i = 0; i < 16; i++)
            for (int k = 0; k < 3; k++)
                matrix[i * 3 + k] = (byte)(a[k] + (a[k + 1] - a[k]) * Ranks[i] / 16);
            bus.WriteRam(0xA006, matrix);
            lastContrast = contrast;
        }
        UsedExposure = Exposure;
        bus.WriteRam(0xA001, [(byte)(verticalSharpening ? 0xE4 : 0x24), (byte)(Exposure >> 8), (byte)Exposure]);
        bus.WriteRam(0xA000, [3]);
        bus.ToggleClock((uint)(32446 + (verticalSharpening ? 0 : 512) + 16 * Exposure + 1024), 1);
        if (!bus.ClockWaitsForReady) WaitReady();
        bus.WriteBus(0x4000, 0);
        var data = Read(0x1000);
        AdjustExposure(data.AsSpan(0x100, 0xE00), 12 * (17 - brightness));
        return PocketCameraCodec.Decode(data, bus.FrameHeight);
    }

    private void AdjustExposure(ReadOnlySpan<byte> pixels, int divisor)
    {
        ReadOnlySpan<int> columns = [0,22,44,50,72,94,100,122,128,150,172,178];
        int total = 0;
        foreach (var (start, rows, stride, count, weight) in new[] { (0x220,10,0x103,12,2), (0x440,6,0x100,8,1) })
        for (int row = 0; row < rows; row++)
        foreach (int col in columns[..count])
        {
            int p = start + row * stride + col;
            total += weight * (BitOperations.PopCount(pixels[p]) + 2 * BitOperations.PopCount(pixels[p + 1]));
        }
        Level = Math.Min(159, total / divisor);
        int step = Exposure >> ExposureShifts[Level];
        Exposure = Math.Clamp(Exposure + (Level < 36 ? -step : step), 0x10, 0xFFFF);
    }

    public void Dispose() => Interlocked.Exchange(ref restore, null)?.Invoke();
}
