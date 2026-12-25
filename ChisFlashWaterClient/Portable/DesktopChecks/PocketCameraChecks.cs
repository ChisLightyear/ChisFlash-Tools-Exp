using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ChisFlashWaterClient.Desktop;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient;

internal static class PocketCameraChecks
{
    private static byte[] Blank()
    {
        byte[] save = new byte[0x20000];
        save.AsSpan(0x11D7, 30).Fill(0xFF);
        return save;
    }

    internal static void Run(Action<bool, string> check, string scratch)
    {
        var zh = IniDocument.Load(Path.Combine(LanguageService.LanguagesDirectory, "zh_CN.ini"));
        var en = IniDocument.Load(Path.Combine(LanguageService.LanguagesDirectory, "en_US.ini"));
        var keys = zh.GetEntries("camera").Select(p => p.Key).Order().ToArray();
        check(keys.Length >= 60 && keys.SequenceEqual(en.GetEntries("camera").Select(p => p.Key).Order()) &&
            keys.All(k => zh.Get("camera", k, "").Length > 0 && en.Get("camera", k, "").Length > 0), "相机双语键不完整。");
        using var offline = new Form1 { Confirm = _ => true, Log = _ => { } };
        offline.SetMode(true);
        check(offline.Profiles(true).Contains(Mode.OfficialGbcCamera), "离线相机入口丢失。");
        offline.SelectProfile(Mode.OfficialGbcCamera);
        check(offline.IsPocketCamera && !offline.CameraOnline && !offline.CameraLk, "离线状态不能允许设备操作。");
        bool rejected = false;
        try { PocketCameraCodec.Parse(new byte[0x1FFFF]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "相机存档长度校验失败。");
        var save = Blank();
        save[0x11D7] = 2;
        save[0x11D8] = 0;
        save[0x11D9] = 2;
        save[0x11DA] = 60;
        save[0x3000] = 0xA0;
        save[0x3001] = 0x60;
        save[0x11FC] = 0x80;
        save[0xF04] = 0x80;
        var photos = PocketCameraCodec.Parse(save);
        check(photos.Length == 32 && photos[0].Slot == 1 && photos[1].Slot == 0 &&
            photos[2..30].All(p => p.Deleted) && photos[2].Slot == 2, "相册排序、重复项与越界序号。");
        check(photos[0].Pixels[..4].SequenceEqual(new byte[] { 1,2,3,0 }) && !photos[0].Empty && photos[1].Empty,
            "相机位平面或空白检测。");
        check(photos[30].Pixels.Length == 128 * 112 && photos[30].Pixels[0] == 1 &&
            photos[31].Pixels.Length == 128 * 123 && photos[31].Pixels[122 * 128] == 1, "Game Face 和 Last Seen 偏移或裁剪。");

        int[] expected = [0xB0B0B0,0x78A46A,0xB5B3BD,0xDAC46A,0xDCA0A0,0x86C864];
        for (int i = 0; i < 6; i++)
        {
            var image = PocketCameraCodec.Render(photos[0].Pixels, i);
            check(BitConverter.ToUInt32(image.Bgra) == (0xFF000000u | (uint)expected[i]), $"调色板 {i} 颜色异常。");
        }
        foreach (int angle in new[] { 0,90,180,270 })
        foreach (int scale in new[] { 1,2,4 })
        {
            var image = PocketCameraCodec.Render(photos[0].Pixels, 0, scale, angle);
            int w = image.Width, h = image.Height;
            int corner = angle switch { 90 => w - 1, 180 => w * h - 1, 270 => w * (h - 1), _ => 0 };
            using var png = SkiaSharp.SKBitmap.Decode(image.Png());
            using var bmp = SkiaSharp.SKBitmap.Decode(image.Bmp());
            check(w == (angle % 180 == 0 ? 128 : 112) * scale && h * w == 128 * 112 * scale * scale &&
                png.Width == w && png.Height == h && png.GetPixel(corner % w, corner / w).Red == 176 &&
                bmp.GetPixel(corner % w, corner / w).Red == 176, "旋转、缩放或 PNG/BMP 导出错误。");
        }
        var path = Path.Combine(scratch, "camera-test.png");
        File.WriteAllBytes(path, PocketCameraCodec.Render(photos[0].Pixels, 0, 2).Png());
        check(PocketCameraDialog.Luminance(path).Length == 128 * 112, "导入图像未裁切到相册尺寸。");
        byte[] gray = Enumerable.Repeat((byte)128, 128 * 112).ToArray();
        PocketCameraCodec.Import(save, 2, gray);
        var recovered = PocketCameraCodec.Parse(save)[2];
        check(recovered.Slot == 2 && !recovered.Deleted && recovered.Pixels.Distinct().Order().SequenceEqual(new byte[] { 1,2 }) &&
            save[0x4000] == 0x55 && save[0x4001] == 0xAA, "Bayer 导入、打包或槽位恢复。");
        var table = save[0x11D7..0x11FC];
        check(table.SequenceEqual(save[0x11B2..0x11D7]) && table[..3].SequenceEqual(new byte[] { 1,0,2 }) &&
            table[30..35].AsSpan().SequenceEqual("Magic"u8) && table[35] == 0x17 && table[36] == 0xE9,
            "双表 Magic 与校验字段不匹配。");
        PocketCameraCodec.Import(save, 30, new byte[128 * 112]);
        check(save[0x11FC..0x1FFC].All(b => b == 255) && save[0x1FFC] == 0 && save[0x11D7..0x11FC].SequenceEqual(table),
            "Game Face 写入越界。");
        var single = Blank();
        single[0x2000] = 0x88;
        PocketCameraCodec.Restore(single, 0);
        check(single[0x2000] == 0x88 && single[0x11D7] == 0 && single[0x11FA] == 0x12 && single[0x11FB] == 0xEA,
            "恢复照片应保留原像素并生成有效校验。");
        CheckSensor(check);
        CheckCarbonate(check);
        CheckNativeCapture(check);
    }

    private static void SetTransport(WaterDeviceProtocol device, ICartridgeBusTransport transport) =>
        typeof(WaterDeviceProtocol).GetField("active", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.SetValue(device, transport);

    private static void CheckCarbonate(Action<bool, string> check)
    {
        static CarbonateLkProfile Identify(string name, byte id = (byte)'C', byte version = 15, byte cap = 1)
        {
            byte[] label = System.Text.Encoding.ASCII.GetBytes(name);
            byte[] reply = [8, id, 0, version, 2, 0x6A, 0x20, 0x68, 0x1E, (byte)label.Length, .. label, cap, 0];
            using var stream = new MemoryStream(reply);
            var profile = new CarbonateLkProfile(new CarbonateProgrammer(false));
            profile.ReadIdentity(stream.ReadByte, count =>
            {
                byte[] bytes = new byte[count];
                stream.ReadExactly(bytes);
                return bytes;
            });
            if (stream.Position != reply.Length) throw new InvalidDataException();
            return profile;
        }

        using var port = new System.IO.Ports.SerialPort();
        using var device = new WaterDeviceProtocol("offline");
        foreach (string name in new[] { "ChisFlash", "ChisFlash Original", "chisflash original" })
        {
            var profile = Identify(name);
            check(profile is { FirmwareVersion: 15, Board: 2, SupportsCartPower: true, MaxReadChunk: 0x2000,
                MaxWriteChunk: 0x800, UsesStreamingWrite: false, SupportsLegacy5ByteCameraClock: true } &&
                profile.SupportsCameraClock(profile.Board), name + " C15");
            SetTransport(device, new LkCartTransport(new SystemSerialLink(port), null, profile));
            check(device.Bus.SupportsCameraLiveView && WaterPocketCameraSensorBus.Create(device) is
                WaterPocketCameraSensorBus { SupportsLiveCapture: true, FrameHeight: 128 }, name + " LK camera");
        }
        check(!Identify("ChisFlash", version: 12, cap: 2).SupportsCartPower, "C12 power bit");
        foreach (Action invalid in new Action[] { () => Identify("GBFlash"), () => Identify("ChisFlash", (byte)'L'),
                     () => Identify("ChisFlash", version: 11) })
        {
            bool rejected = false;
            try { invalid(); }
            catch (IOException) { rejected = true; }
            check(rejected, "Invalid Carbonate identity");
        }
        check(LkCartTransport.ClockPacket(15, 49886, 1, allowLegacy5Byte: true)
            .SequenceEqual(new byte[] { 0xA9, 0, 0, 0xC2, 0xDE }), "C15 CLK_TOGGLE");
        check(LkCartTransport.ClockPacket(16, 49886, 1, allowLegacy5Byte: true)
            .SequenceEqual(new byte[] { 0xA9, 0, 0, 0xC2, 0xDE, 1 }), "L16 CLK_TOGGLE");
        bool refused = false;
        try { LkCartTransport.ClockPacket(15, 49886, 1, allowLegacy5Byte: false); }
        catch (NotSupportedException) { refused = true; }
        check(refused, "Standard L15 must reject frequency selection");

        foreach (bool compatibility in new[] { false, true })
        {
            var module = new CarbonateProgrammer(compatibility);
            SetTransport(device, new ChisCartTransport(new SystemSerialLink(port), null, default, _ => { }, module));
            check(module.DescribeCapabilities().SupportsCameraLiveView &&
                WaterPocketCameraSensorBus.Create(device) is CarbonateChisPocketCameraSensorBus, "Native Carbonate");
        }
        var beggar = new BeggarProgrammer();
        SetTransport(device, new ChisCartTransport(new SystemSerialLink(port), null, default, _ => { }, beggar));
        refused = false;
        try { WaterPocketCameraSensorBus.Create(device); }
        catch (NotSupportedException) { refused = true; }
        check(refused && !beggar.DescribeCapabilities().SupportsCameraLiveView, "Beggar has no CLK");
    }

    private static void CheckNativeCapture(Action<bool, string> check)
    {
        using var device = new WaterDeviceProtocol("offline");
        var io = new NativeCameraTransport { BusyReads = 1 };
        SetTransport(device, io);
        var bus = new CarbonateChisPocketCameraSensorBus(device, io.Delay);
        using (var camera = new PocketCameraCaptureSession(bus))
        {
            check(io.Trace.SequenceEqual(["Power2", "PhiDiv0", "wait200", "header", "bank16", "status", "init"]),
                "Native camera startup");
            byte[] pixels = camera.CaptureFrame();
            check(io.Trace.Skip(7).SequenceEqual(["bank16", "matrix", "exposure", "trigger", "PhiDiv44", "wait105",
                "PhiDiv0", "status", "PhiDiv44", "wait20", "PhiDiv0", "status", "bank0", "frame"]),
                "Native exposure and busy recovery");
            check(pixels.Length == 128 * 128 && pixels[0] == 1 && pixels[^1] == 2 &&
                camera.UsedExposure == 0x1000 && camera.Exposure == 3072, "Native full frame and metering");
        }
        check(io.Trace.TakeLast(2).SequenceEqual(["PhiDiv0", "Power1"]), "Native shutdown");
        foreach (int failAt in new[] { 200, 105, 20, 0 })
        {
            io = new NativeCameraTransport { BusyReads = 16, FailAtDelay = failAt };
            SetTransport(device, io);
            bus = new CarbonateChisPocketCameraSensorBus(device, io.Delay);
            PocketCameraCaptureSession? camera = null;
            bool failed = false;
            try
            {
                using (camera = new PocketCameraCaptureSession(bus)) camera.CaptureFrame();
            }
            catch (IOException) when (failAt != 0) { failed = true; }
            catch (TimeoutException) when (failAt == 0) { failed = true; }
            camera?.Dispose();
            check(failed && io.Trace.Count(t => t == "Power1") == 1 &&
                io.Trace.TakeLast(2).SequenceEqual(["PhiDiv0", "Power1"]) && !io.Trace.Contains("frame"),
                $"Native restore on failure {failAt}");
            if (failAt == 0)
                check(io.Trace.Count(t => t == "wait20") == 15 && io.Trace.Count(t => t == "status") == 17,
                    "Native busy limit");
            else if (failAt != 200)
                check(io.Trace.TakeLast(4).SequenceEqual([$"wait{failAt}", "PhiDiv0", "PhiDiv0", "Power1"]),
                    "Native clock stop on interrupted exposure");
        }
        io = new NativeCameraTransport();
        SetTransport(device, io);
        var restore = new CarbonateChisPocketCameraSensorBus(device, io.Delay).Begin();
        restore();
        restore();
        check(io.Trace.SequenceEqual(["Power2", "PhiDiv0", "wait200", "PhiDiv0", "Power1"]), "Idempotent restore");
    }

    private sealed class NativeCameraTransport : ICartridgeBusTransport
    {
        public ProgrammerModule Programmer => ProgrammerModules.Carbonate;
        internal List<string> Trace { get; } = [];
        internal int BusyReads, FailAtDelay;
        private bool exposing;
        internal void Delay(int ms)
        {
            Trace.Add($"wait{ms}");
            if (FailAtDelay == ms) throw new IOException();
        }
        public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address, byte[]? data, byte[]? response)
        {
            Trace.Add($"{command}{address}");
            return true;
        }
        public bool TryReadGbc(uint address, byte[] buffer, int timeoutMs)
        {
            if (timeoutMs != 2000) throw new InvalidOperationException();
            switch (address, buffer.Length)
            {
                case (0, 0x150):
                    Trace.Add("header");
                    buffer[0x147] = 0xFC;
                    break;
                case (0xA000, 1):
                    Trace.Add("status");
                    if (exposing && BusyReads-- > 0) buffer[0] = 1;
                    break;
                case (0xA000, 0x1000):
                    Trace.Add("frame");
                    buffer[0] = 0x80;
                    buffer[^1] = 1;
                    break;
                default: throw new InvalidOperationException();
            }
            return true;
        }
        public bool TryWriteGbc(uint address, byte[] bytes, int timeoutMs)
        {
            if (timeoutMs != 2000) throw new InvalidOperationException();
            Trace.Add((address, bytes) switch
            {
                (0x4000, [0x10]) => "bank16",
                (0x4000, [0]) => "bank0",
                (0xA001, [0xE4, 0, 0, 3, 0xA0]) => "init",
                (0xA006, [140, 152, 172, 149, 167, 219, ..]) when bytes.Length == 48 => "matrix",
                (0xA001, [0xE4, 0x10, 0]) => "exposure",
                (0xA000, [3]) => "trigger",
                _ => throw new InvalidOperationException()
            });
            if (address == 0xA000) exposing = true;
            return true;
        }
        public void Close() { }
        public bool TryReadLegacyNorId(out byte[] id, int t) => throw new NotSupportedException();
        public bool TryReadRom(uint a, byte[] b, int t) => throw new NotSupportedException();
        public bool TryWriteRom(uint a, byte[] b, int t) => throw new NotSupportedException();
        public bool TryReadRam(uint a, byte[] b, int t) => throw new NotSupportedException();
        public bool TryWriteRam(uint a, byte[] b, int t) => throw new NotSupportedException();
        public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int t) => throw new NotSupportedException();
        public bool TryProgramRom(uint a, byte[] b, ushort n, int t) => throw new NotSupportedException();
        public bool TryProgramGbcRom(uint a, byte[] b, ushort n, int t) => throw new NotSupportedException();
        public bool TryProgramFlashSave(uint a, byte[] b) => throw new NotSupportedException();
    }

    private static void CheckSensor(Action<bool, string> check)
    {
        check(LkCartTransport.ClockPacket(16, 0x12345678, 1).SequenceEqual(new byte[] { 0xA9,0x12,0x34,0x56,0x78,1 }) &&
            LkCartTransport.ClockPacket(12, 23, 0).SequenceEqual(new byte[] { 0xA9,0,0,0,23 }), "LK 时钟包版本或大端序错误。");
        var bus = new FakePocketCameraSensorBus();
        using (var camera = new PocketCameraCaptureSession(bus))
        {
            var pixels = camera.CaptureFrame();
            check(pixels.Length == 128 * 121 && camera.Level == 0 && camera.Exposure == 3072 &&
                bus.Clocks.Single() == (32446 + 16 * 4096 + 1024, 1), "默认 CLK 或亮场自动曝光。");
            check(bus.Writes[0].Address == 0x4000 && bus.Writes[0].Data[0] == 0x10 &&
                bus.Writes[1].Data.SequenceEqual(new byte[] { 0xE4,0,0,3,0xA0 }) &&
                bus.Writes[2].Address == 0x4000 && bus.Writes[2].Data[0] == 0x10 &&
                bus.Writes[3].Address == 0xA006 && bus.Writes[3].Data.Length == 48 &&
                bus.Writes[3].Data[..6].SequenceEqual(new byte[] { 140,152,172,149,167,219 }) &&
                bus.Writes[4].Data.SequenceEqual(new byte[] { 0xE4,0x10,0 }) &&
                bus.Writes[5].Address == 0xA000 && bus.Writes[5].Data[0] == 3 &&
                bus.Writes[6].Address == 0x4000 && bus.Writes[6].Data[0] == 0, "取景寄存器事务错误。");
            bus.Fill = 255;
            check(camera.CaptureFrame(verticalSharpening: false).All(v => v == 3) && camera.Level == 82 &&
                camera.Exposure == 3456 && bus.Clocks.Last() == (32446 + 512 + 16 * 3072 + 1024, 1) &&
                bus.Writes[^3].Data[0] == 0x24 && bus.Writes.Count(w => w.Address == 0xA006) == 1,
                "暗场测光、关闭垂直锐化或矩阵复用错误。");
            camera.CaptureFrame(16,16);
            check(camera.Level == 159 && bus.Writes.Last(w => w.Address == 0xA006).Data.All(v => v == 152), "最高档亮度和对比度。");
        }
        check(bus.Restored, "未恢复 CS Pulse。");
        var old = new FakePocketCameraSensorBus { FirmwareVersion = 15 };
        bool unsupported = false;
        try { using var camera = new PocketCameraCaptureSession(old); }
        catch (NotSupportedException ex) { unsupported = ex.Message.Contains("L16"); }
        check(unsupported && old.Writes.Count == 0, "旧固件未提示 L16。");
        var wrong = new FakePocketCameraSensorBus { Type = 0x19 };
        try { using var camera = new PocketCameraCaptureSession(wrong); }
        catch (IOException) { }
        check(wrong.Restored && wrong.Writes.Count == 0, "非相机卡不应访问传感器。");
        foreach (bool busy in new[] { true, false })
        {
            var fault = new FakePocketCameraSensorBus { Stuck = busy, ShortRead = !busy };
            bool failed = false;
            try
            {
                using var camera = new PocketCameraCaptureSession(fault);
                camera.CaptureFrame();
            }
            catch (TimeoutException) when (busy) { failed = true; }
            catch (IOException) when (!busy) { failed = true; }
            check(failed && fault.Restored && fault.Clocks.Count == 1 && fault.StatusReads == (busy ? 3 : 2),
                "忙状态超时与短读应正常退出并恢复总线。");
        }
        foreach (int version in new[] { 11,15 })
        {
            bool refused = false;
            try { LkCartTransport.ClockPacket(version, 1, version == 11 ? (byte)0 : (byte)1); }
            catch (NotSupportedException) { refused = true; }
            check(refused, "低版本时钟命令缺少限制。");
        }
    }

    private sealed class FakePocketCameraSensorBus : IPocketCameraSensorBus
    {
        public int FirmwareVersion { get; init; } = 16;
        internal byte Type = 0xFC, Fill;
        internal bool Restored, Stuck, ShortRead;
        internal int StatusReads;
        internal List<(uint Address, byte[] Data)> Writes = [];
        internal List<(uint Pulses, byte Frequency)> Clocks = [];
        public Action Begin() => () => Restored = true;
        public byte[] ReadHeader() { var header = new byte[0x150]; header[0x147] = Type; return header; }
        public void WriteBus(uint address, byte value) => Writes.Add((address, [value]));
        public void WriteRam(uint address, byte[] data) => Writes.Add((address, data));
        public byte[] ReadRam(uint address, int length)
        {
            if (address != 0xA000 || length is not (1 or 0x1000)) throw new IOException();
            if (length == 1)
            {
                StatusReads++;
                return [(byte)(Stuck && Clocks.Count > 0 ? 1 : 0)];
            }
            return Enumerable.Repeat(Fill, ShortRead ? length - 1 : length).ToArray();
        }
        public void ToggleClock(uint pulses, byte frequencyMhz) => Clocks.Add((pulses, frequencyMhz));
    }

    internal static void Preview(MainWindow window, Action<string, int, int> render, Action<bool, string> check, string[] args)
    {
        var header = new byte[0x150];
        "POCKETCAMERA"u8.CopyTo(header.AsSpan(0x134));
        header[0x147] = 0xFC;
        header[0x148] = 5;
        header[0x149] = 4;
        var game = new DetectedNorGameInfo { Title = "POCKETCAMERA", GameCode = "0xFC" };
        var session = window.Session;
        session.SelectDevice(null);
        session.ManualProfile = false;
        session.ApplyScanForPreview(new WaterCartScanResult
        {
            IsChipRecognized = false, IsBeggarMaxGbcMode = true, DetectedGbcCartridgeType = 0xFC,
            OfficialGbcHeader = header, DetectedOfficialLegacyMode = "OfficialGbcCamera", Games = [game],
            Entries = [new WaterCartEntry { HeaderGame = game, AllocatedSizeBytesOverride = 0x100000,
                SaveLengthBytesOverride = 0x20000, SourceTextOverride = "GB/GBC Mask ROM", SaveTypeTextOverride = "128 KiB", MbcTypeOverride = 0xFC }]
        });
        render("official-gbc-camera-main", 1220, 720);
        check(session.Rows().Single().Title == "POCKETCAMERA", "相机预览仍含上一次扫描的游戏。");
        check(session.IsPocketCamera && window.FindControl<Border>("GpioCard")!.IsVisible &&
            window.FindControl<TextBlock>("GpioPrimary")!.Text == "MAC-GBD", "右上角相机入口异常。");
        var data = Blank();
        for (int n = 0; n < 31; n++) PocketCameraCodec.Import(data, n, Landscape(n));
        data.AsSpan(0x11D7 + 18, 12).Fill(255);
        data.AsSpan(0x2000, 3584).CopyTo(data);
        var dialog = new PocketCameraDialog(session, window);
        dialog.LoadAlbum(data);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = dialog.CaptureRenderedFrame() ?? throw new Exception("相机窗口渲染失败。");
        if (args.Length > 0) frame.Save(Path.Combine(args[0], "pocket-camera-dialog.png"));
        var tabs = dialog.GetVisualDescendants().OfType<TabControl>().Single();
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var controls = dialog.GetVisualDescendants().OfType<Button>().ToArray();
        foreach (string key in new[] { "once", "start" })
            check(!controls.Single(b => Equals(b.Content, CameraText.Get(key))).IsEnabled, "离线取景按钮应禁用。");
        check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == CameraText.Get("requires")),
            "缺少取景设备要求提示。");
        dialog.Close();
    }

    // 生成带山峰、落日、倒影与松树的灰度场景，通过生产编码器写成模拟照片。
    private static byte[] Landscape(int n)
    {
        var pixels = new byte[128 * 112];
        int sun = 88 - n * 17 % 60, top = 25 + n * 11 % 24;
        int[] trees = [6, 17, 26, 111, 121];
        for (int y = 0; y < 112; y++)
        for (int x = 0; x < 128; x++)
        {
            int dx = x - sun, dy = y - top;
            double ridge = 72 - Math.Abs(Math.Sin((x + n * 13) / 23.0)) * 32 + 3 * Math.Sin(x / 4.0);
            int light = 153 + y;
            if (dx * dx + dy * dy < 16 * 16) light = 255;
            if (y > ridge) light = y < ridge + 4 && ridge < 45 ? 255 : 105;
            if (y > 63 + 9 * Math.Sin(x / 17.0 + n)) light = 70;
            if (y >= 76) light = Math.Abs(dx) < (y % 5) * 4 + 3 ? 255 : 125 + (x / 11 + 31 * y) % 53;
            if (y > 94 + 12 * Math.Sin(x / 26.0 + n)) light = 12;
            foreach (int tree in trees)
            {
                int h = y - 48 - (tree * 13 + n * 17) % 39;
                if (h > 0 && Math.Abs(x - tree) <= 1 + h / 10 + h % 10 / 3) light = 0;
            }
            pixels[y * 128 + x] = (byte)(n % 4 == 2 ? 255 - light : light);
        }
        return pixels;
    }
}
