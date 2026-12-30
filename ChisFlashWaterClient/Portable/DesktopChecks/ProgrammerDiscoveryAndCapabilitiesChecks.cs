using System.IO.Ports;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using static ChisFlashWaterClient.Programmers.ProgrammerModules;

internal static class ProgrammerDiscoveryAndCapabilitiesChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckDiscovery(check);
        CheckCapabilities(check);
        CheckSession(check);
        CheckGbLinkScan(check);
        CheckProtocol(check);
    }

    private sealed class BrokenProbe : ISerialHandshakeProbe
    {
        public bool CanProbe(ProgrammerPort port) => port.PortName == "COM2";
        public ProgrammerPort Probe(ProgrammerPort port, Action<string>? log) => throw new IOException("probe failed");
    }

    private static void CheckDiscovery(Action<bool, string> check)
    {
        const string ch340 = @"USB\VID_1A86&PID_7523\test";
        var logs = new List<string>();
        int identities = 0, versions = 0;
        ProgrammerModule Identify(string port, out ProgrammerRuntimeInfo info)
        {
            identities++;
            info = new(12, false, 5);
            return GbXCartV14;
        }
        string? Version(string port)
        {
            versions++;
            return port == "COM3" ? "RC17" : throw new TimeoutException("badge failed");
        }
        var serial = new SerialProgrammerDiscoveryProvider(
            () => [
                new("COM9", "", "", "") { Module = Beggar },
                new("COM3", "", "", "") { Module = Carbonate },
                new("COM2", ch340, "", ""),
                new("COM4", "", "", "") { Module = CarbonateFlashGbx },
                new("COM2", ch340, "", ""),
            ],
            () => ["com2", "COM1", "COM8"],
            [new BrokenProbe(), new Ch340LkHandshakeProbe(Identify), new CarbonateFirmwareProbe(Version)]);
        var mtp = new MtpProgrammerDiscoveryProvider(() => [new("wpd", "Chimera", "Chis", "WaterLink", "1")]);
        var pipeline = new ProgrammerDiscoveryPipeline([mtp, serial, mtp]);
        var passive = pipeline.Discover(false, null, logs.Add);
        check(identities == 0 && versions == 0 && logs.Count == 0 && passive.Count == 7, "Passive enumeration");
        check(passive.Single(d => d.PortName == "COM2").Module == null, "Passive CH340");
        var devices = pipeline.Discover(true, "com8", logs.Add);
        check(devices.Select(d => d.PortName).SequenceEqual(["COM9", "COM8", "COM1", "COM2", "COM3", "COM4", "MTP::wpd"]),
            "Beggar / last port / stable order");
        check(identities == 1 && versions == 2 && logs.Count == 2 &&
            logs[0].Contains("COM2") && logs[1].Contains("COM4"), "Independent probe failures");
        check(devices[3].Module == GbXCartV14 && devices[3].RuntimeInfo == new ProgrammerRuntimeInfo(12, false, 5),
            "CH340 identity and runtime");
        check(devices[4].FirmwareBadge == "RC17" && devices[4].DisplayLabel.EndsWith(" RC17"), "Carbonate badge");
        check(devices[5].Module == CarbonateFlashGbx && devices[5].FirmwareBadge == null, "Carbonate timeout");
        check(devices[6].Module == WaterLinkMtp && devices[6].DeviceId == "wpd" &&
            devices[6].DisplayLabel == "USB MTP · Chimera", "WPD device");
        var fallback = new SerialProgrammerDiscoveryProvider(() => throw new IOException("metadata"), () => ["COM1"]);
        check(new ProgrammerDiscoveryPipeline([fallback, mtp]).Discover(false, "MTP::wpd", logs.Add)
            .Select(d => d.PortName).SequenceEqual(["MTP::wpd", "COM1"]) && logs.Last() == "metadata", "WMI fallback");
    }

    private static void CheckCapabilities(Action<bool, string> check)
    {
        check(All.Count == 14 && All.Distinct().Count() == 14 && Choices.Count == 13 &&
            !Choices.Contains(WaterLinkMtp) && All.Contains(WaterLinkMtp), "Module registry");
        check(Choices.Contains(BeggarBacon) && Choices.Contains(ChisBreadBacon) &&
            BeggarBacon.ModeSupport == ProgrammerModeSupport.GbaAndGbc &&
            ChisBreadBacon.ModeSupport == ProgrammerModeSupport.GbaOnly, "Bacon registry");
        check(WaterLinkMtp.UsbProductIdentity == new UsbProgrammerId("CAFE", "4020") &&
            WaterLinkMtp.Protocol == ProgrammerProtocol.Mtp && WaterLinkMtp.Workflow == ProgrammerWorkflow.WaterLink,
            "MTP registration");
        var legacy = new ProgrammerCapabilities("legacy", true, true, true, true, true, true, true, true, false);
        check(legacy.SupportsGbaEeprom && legacy.SupportsGbaEepromWrite &&
            ProgrammerCapabilities.FromWorkflowAndName("legacy", true, false, false, false).SupportsGbaEeprom,
            "Legacy API");

        // 期望值独立于生产工厂。记录相等同时核对名称、全部能力位和固件版本。
        var none = new ProgrammerCapabilities("", true, true, false, false, false, false,
            false, false, false, false, false, false, false, false);
        var saves = none with
        {
            SupportsGbaEepromRead = true, SupportsGbaEepromWrite = true, SupportsGbaAtmelFlash = true,
            SupportsGbaDacsWrite = true, SupportsGbcMbc7Eeprom = true, SupportsGbcMbc6FlashWrite = true,
            SupportsPowerControl = true,
        };
        var chis = saves with { SupportsWaterLinkVendorCommands = true };
        var lk = saves with { SupportsLkCommands = true, SupportsCameraLiveView = true };
        var expected = new Dictionary<ProgrammerModule, ProgrammerCapabilities>
        {
            [Beggar] = chis,
            [BeggarBacon] = saves,
            [ChisBreadBacon] = saves with { SupportsGb = false, SupportsGbcMbc7Eeprom = false, SupportsGbcMbc6FlashWrite = false },
            [Carbonate] = chis with { SupportsCameraLiveView = true },
            [CarbonateFlashGbx] = chis with { SupportsGbaEepromWrite = false, SupportsCameraLiveView = true },
            [WaterLink] = chis with { SupportsGb = false, SupportsGbaAtmelFlash = false,
                SupportsGbcMbc7Eeprom = false, SupportsGbcMbc6FlashWrite = false },
            [WaterLinkMtp] = none with { SupportsGb = false, UsesMtpObjectStorage = true },
            [GbLink] = none with { SupportsGbLinkNative = true },
            [GbFlash] = lk, [JoeyJr] = lk, [GameBub] = lk, [GbXCartV14] = lk,
            [GbXCartV13] = lk with { SupportsCameraLiveView = false, SupportsPowerControl = false },
            [Dmg02] = none with { SupportsGba = false },
        };
        foreach (var module in All)
        {
            var baseline = expected[module] with { Name = module.DisplayName(null) };
            check(baseline.Name.Length > 0 && module.DescribeCapabilities() == baseline, baseline.Name);
            check(module.DescribeCapabilities().SupportsGbaEeprom == baseline.SupportsGbaEepromRead, baseline.Name + " EEPROM");
            foreach (int version in new[] { 1, 12, 15, 16 })
            {
                bool power = version is 1 or 16;
                var dynamicProfile = baseline with
                {
                    FirmwareVersion = version,
                    SupportsPowerControl = baseline.SupportsPowerControl && (!baseline.SupportsLkCommands || power),
                    SupportsCameraLiveView = baseline.SupportsCameraLiveView && (!baseline.SupportsLkCommands || version >= 16),
                };
                check(module.DescribeCapabilities(new(version, power, 5)) == dynamicProfile, $"{baseline.Name} L{version}");
            }
        }
        foreach (int pcb in new[] { 4, 5, 6, 100, 101 })
        {
            bool camera = pcb is 5 or 6 or 101;
            check(GbXCartV14.DescribeCapabilities(new(16, false, pcb)) is { SupportsPowerControl: false } caps &&
                caps.SupportsCameraLiveView == camera, $"PCB {pcb}");
            check(GbXCartV14.DescribeCapabilities(new(PcbBoard: pcb)).SupportsCameraLiveView == camera, $"PCB {pcb} candidate");
        }
    }

    private static void CheckGbLinkScan(Action<bool, string> check)
    {
        using var session = new Form1 { Confirm = _ => true };
        const string legacy = @"USB\VID_2FE3&PID_000A\offline";
        check(Resolve(legacy, "") is null && Resolve(legacy, "Other") is null &&
              Resolve(legacy, "GBLink USB") == GbLink, "旧版共享 USB 标识必须结合产品名");
        var device = new DeviceChoice("USB:20", @"USB\VID_1209&PID_B011\offline", GbLink, "GB-Link");
        session.SelectDevice(device);

        string Run(bool? send, bool inserted, bool failBoot = false)
        {
            var events = new List<string>();
            try
            {
                session.PrepareGbLinkGbcScanAsync(
                    () => { events.Add("choose"); return Task.FromResult(send); },
                    () => { events.Add("boot"); return failBoot ? Task.FromException(new IOException("boot")) : Task.CompletedTask; },
                    () => { events.Add("insert"); return Task.FromResult(inserted); }).GetAwaiter().GetResult();
                events.Add("scan");
            }
            catch (OperationCanceledException) { events.Add("cancel"); }
            catch (IOException ex) when (ex.Message == "boot") { events.Add("failed"); }
            return string.Join(",", events);
        }

        check(Run(true, true) == "scan", "GBA 模式不得发送 GBC 引导");
        session.SetMode(true);
        check(Run(true, true) == "choose,boot,insert,scan", "新引导应先发菜单，再确认插卡");
        check(Run(false, true) == "choose,insert,scan", "复用菜单不应重复发送引导");
        check(Run(null, true) == "choose,cancel", "取消选择不得引导或扫描");
        check(Run(true, false) == "choose,boot,insert,cancel", "取消插卡不得继续扫描");
        check(Run(true, true, true) == "choose,boot,failed", "引导失败不得提示插卡或继续扫描");
        session.SelectDevice(device with { Module = null }, GbLink);
        check(Run(false, true) == "choose,insert,scan", "手选 GB-Link 应允许复用菜单");
        session.SelectDevice(device with { Module = Beggar });
        check(Run(true, true) == "scan", "普通 GB 烧录器不得进入 GB-Link 引导");
        foreach (string name in new[] { "gba-cart-dumper_mb.gba", "gba-switch-to-gbc_mb.gba", "gbc-agent.bin" })
            check(GbLinkSession.LoadPayload(name).Length > 0, $"缺少 GB-Link 资源 {name}");
    }

    private static void CheckSession(Action<bool, string> check)
    {
        using var session = new Form1 { Confirm = _ => true };
        session.SelectDevice(new("COM2", "id", GbFlash, "") { RuntimeInfo = new(12, false, 5) });
        session.SetMode(true);
        check(session.ActiveCapabilities is { FirmwareVersion: 12, SupportsCameraLiveView: false,
            SupportsPowerControl: false }, "Probe runtime survives cartridge mode selection");
        // 模拟已分析的相机，打开传感器通道时由握手结果更新先前的候选能力。
        session.SelectDevice(new("offline", "test", new OfflineModule(), ""));
        var header = new byte[0x150];
        header[0x147] = 0xFC;
        var cameraScan = new WaterCartScanResult
        {
            IsChipRecognized = false, IsBeggarMaxGbcMode = true,
            DetectedOfficialLegacyMode = "OfficialGbcCamera", OfficialGbcHeader = header,
        };
        void ApplyCameraScan()
        {
            session.ApplyScanForPreview(cameraScan);
            typeof(Form1).GetField("lastScannedPortName", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)!.SetValue(session, session.PortName);
        }
        ApplyCameraScan();
        check(session.CameraOnline && session.CameraLk, "Candidate camera");
        using (session.OpenSensorSession())
            check(session.CameraOnline && !session.CameraLk && session.ActiveCapabilities.FirmwareVersion == 12,
                "L12 must disable live view");
        using (session.OpenSensorSession())
            check(session.CameraLk && session.ActiveCapabilities.FirmwareVersion == 16, "L16 live view");
        using (var device = session.OpenCameraCaptureSession())
            check(WaterPocketCameraSensorBus.Create(device) is WaterPocketCameraSensorBus
                { SupportsLiveCapture: true, FrameHeight: 121 }, "L16 camera session");
        foreach (var module in new ProgrammerModule[] { Carbonate, CarbonateFlashGbx, Beggar })
        {
            session.SelectDevice(new("offline", "test", module, ""));
            ApplyCameraScan();
            check(session.CameraOnline && session.CameraLk == (module is CarbonateProgrammer),
                module.DisplayName(null) + " camera session");
        }

        session.SelectDevice(new("MTP::wpd", "wpd", null, ""));
        session.SetMode(true);
        session.SelectProfile(Form1.BurnProfileMode.BeggarFram);
        check(session.Module == WaterLinkMtp && session.IsMtpSession && session.ActiveCapabilities.UsesMtpObjectStorage &&
            !session.IsGb && session.Profile == Form1.BurnProfileMode.WaterLinkChdr, "Legacy MTP selection");
        session.SelectDevice(new("wpd", "wpd", WaterLinkMtp, ""));
        check(session.PortName == "MTP::wpd" && session.IsMtpSession && session.ActiveCapabilities.FirmwareVersion == null, "Protocol-only selection");
        session.SelectDevice(new("COM2", "other", GbFlash, ""));
        check(!session.IsMtpSession && session.ActiveCapabilities is { FirmwareVersion: null, SupportsCameraLiveView: true },
            "Stale runtime cleared");
    }

    private sealed class OfflineModule() : ProgrammerModule(
        ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Gbx)
    {
        private int version = 12;
        internal override string DisplayName(string? pnpDeviceId) => "offline";
        internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
            GbFlash.DescribeCapabilities(runtime);
        internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower)
        {
            protocol.OpenLk(new OfflineProfile(false, version));
            version = 16;
        }
    }

    private sealed class OfflineProfile(bool fail, int version = 16) : LkBoardProfile(GbFlash, "offline")
    {
        protected override string IdentityErrorKey => "offline";
        public override void Open(LkCartTransport lk, ISerialLink port)
        {
            FirmwareVersion = version;
            Board = 6;
            SupportsCartPower = true;
            if (fail) throw new IOException("handshake");
        }
    }

    private static void CheckProtocol(Action<bool, string> check)
    {
        using var protocol = new WaterDeviceProtocol("offline");
        check(protocol.RuntimeInfo == default, "Unopened protocol");
        bool failed = false;
        try { protocol.OpenLk(new OfflineProfile(true)); }
        catch (IOException e) when (e.Message == "handshake") { failed = true; }
        var active = typeof(WaterDeviceProtocol).GetField("active", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance)!;
        check(failed && protocol.RuntimeInfo == default && active.GetValue(protocol) == null,
            "Failed LK handshake must not publish the connection");
        protocol.OpenLk(new OfflineProfile(false));
        check(protocol.RuntimeInfo == new ProgrammerRuntimeInfo(16, true, 6), "LK runtime");
        using var port = new SerialPort();
        var transport = new LkCartTransport(new SystemSerialLink(port), null, new GbXCartV14Profile(new(101, 16, "", true), 1_500_000));
        check(transport.RuntimeInfo == new ProgrammerRuntimeInfo(16, true, 101), "GBxCart power capability");
        foreach (Action open in new Action[] { () => WaterLinkMtp.ConfirmPort("offline"), () => WaterLinkMtp.Open(protocol, false) })
        {
            bool rejected = false;
            try { open(); }
            catch (NotSupportedException e) { rejected = e.Message.Contains("WPD"); }
            check(rejected, "MTP must reject serial access");
        }
    }
}
