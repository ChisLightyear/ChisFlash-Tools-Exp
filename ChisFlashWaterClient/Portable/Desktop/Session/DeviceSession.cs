using System.Diagnostics;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;

namespace ChisFlashWaterClient;

internal sealed record DeviceChoice(string Port, string Id, ProgrammerModule? Module, string Description)
{
    internal ProgrammerRuntimeInfo? RuntimeInfo { get; init; }
    public override string ToString() => Description;
}

internal sealed record TransferProgress(string Stage, double? Percent, long Bytes, TimeSpan Elapsed, double? BytesPerSecond = null);

// 与原客户端共用事务成员。所有控件选择在进入工作线程前写入会话，设备代码只读取会话数据。
internal sealed partial class Form1 : IDisposable
{
    private UiLanguage language => LocalizedText.CurrentLanguage;
    private SerialPortEntry? port;
    private WaterCartEntry? selectedEntry;
    private readonly Stopwatch timer = new();
    private long transferred;
    private readonly Queue<(long TimestampMs, int Bytes)> speedWindow = new();
    private long speedWindowBytes;
    private long lastTransferMs;
    private bool inErasePhase;
    private int unitCount;
    private int units;
    private string phase = "";
    private long lastReport;
    private long erasedBytes;
    private double eraseSeconds;
    private readonly bool defaultWaitcntPatchEnabled = AppConfigService.LoadWaitcntPatchEnabled();

    internal Action<string> Log { get; init; } = _ => { };
    internal Action<TransferProgress> Progress { get; init; } = _ => { };
    internal required Func<string, bool> Confirm { get; init; }
    internal Func<string, bool?>? ConfirmRtcSync { get; init; }
    internal WaterCartScanResult? Scan => currentScanResult;
    internal BurnProfileMode Profile { get; private set; } = BurnProfileMode.BeggarFram;
    internal bool IsMtpSession => Module?.Protocol == ProgrammerProtocol.Mtp ||
        port?.PortName.StartsWith("MTP::", StringComparison.Ordinal) == true;
    internal bool IsGb => lastSelectedBeggarCartMode == BeggarCartMode.Gb;
    internal string? PortName => port?.PortName;
    internal ProgrammerModule? Module => port?.Module;
    internal bool IsMix => Profile == BurnProfileMode.FcMbcx;
    internal bool IsFixed => IsMbc5FixedSlotMode();
    internal bool IsRtc => IsGbcRawImageMode();
    internal bool IsSingle => IsGb
        ? CartridgeModuleResolver.ResolveByLegacyMode(Profile.ToString())?.Nor.IsSingleGame == true
        : IsGbaSingleProfileSelected();
    internal bool CanHaveMenu => !IsSingle && !IsMix && Profile is not (BurnProfileMode.GbcUnselected or BurnProfileMode.Vfhram);
    internal string ProfileName(BurnProfileMode mode) => GetBurnProfileModeDisplayName(mode);

    private SerialPortEntry? GetSelectedSerialPort() => port;
    private BeggarCartMode GetSelectedBeggarCartMode() => lastSelectedBeggarCartMode;
    private BurnProfileMode GetSelectedBurnProfileMode() => Profile;
    private CartridgePowerPolicy? GetActivePowerPolicy() => FindCartridge(Profile)?.Power;
    private ICartridgeSaveIoStrategy? GetActiveSaveIo() => CartridgeModuleResolver.ResolveByLegacyMode(Profile.ToString())?.SaveIo;
    private GbaMenuSelection GetSelectedGbaMenuSelection() => menuSelection;
    private GbcMenuLanguageMode GetSelectedGbcMenuLanguageMode() => gbcFreeMenuDraft ?? GbcMenuLanguageMode.English;
    private bool TryGetSelectedEntry(out WaterCartEntry? entry) => (entry = selectedEntry) is not null;
    private bool ConfirmLegacyRepower(string message) => Confirm(message);
    private bool ConfirmGbLinkInsertion() => Confirm(ShellText("请保持 GBA 开机，插入卡带后继续。", "Keep the GBA on and insert the cartridge before continuing."));

    private readonly ProgrammerDiscoveryPipeline discovery = new();

    internal IReadOnlyList<DeviceChoice> Discover(bool active) =>
        discovery.Discover(active, AppConfigService.LoadLastProgrammerPort(), AppendLog)
            .Select(d => new DeviceChoice(d.PortName, d.DeviceId, d.Module, d.DisplayLabel) { RuntimeInfo = d.RuntimeInfo })
            .ToArray();

    internal void SelectDevice(DeviceChoice? choice, ProgrammerModule? manual = null)
    {
        if (choice?.Port.StartsWith("MTP::", StringComparison.Ordinal) == true)
            choice = choice with { Module = ProgrammerModules.WaterLinkMtp };
        else if (choice?.Module?.Protocol == ProgrammerProtocol.Mtp)
            choice = choice with { Port = "MTP::" + choice.Id };
        if (choice?.Module?.Protocol == ProgrammerProtocol.Mtp) manual = null;
        if (choice?.Port != port?.PortName || choice?.Id != port?.PnpDeviceId) ManualProfile = false;
        legacyCoverWindow.Invalidate();
        serialPorts.Clear();
        port = choice is null ? null : new SerialPortEntry(choice.Port, choice.Id, choice.Module, null, choice.Description)
            { ManualModule = manual };
        if (port is not null) serialPorts[port.PortName] = port;
        ForgetHardware();
        if (IsMtpSession)
        {
            if (IsGb || Profile != BurnProfileMode.WaterLinkChdr) ResetWorkspace();
            lastSelectedBeggarCartMode = BeggarCartMode.Gba;
            Profile = BurnProfileMode.WaterLinkChdr;
            return;
        }
        var capabilities = ActiveCapabilities;
        if (!capabilities.SupportsGb && IsGb) SetMode(false);
        if (!capabilities.SupportsGba && !IsGb) SetMode(true);
        if (Module == choice?.Module) runtimeInfo = choice?.RuntimeInfo;
    }

    internal void Connect()
    {
        if (IsMtpSession) return;
        if (port?.Module is not { } programmer || port.ManualModule is not null || Ch340Programmer.MatchesUsbId(port.PnpDeviceId)) return;
        programmer.ConfirmPort(port.PortName, info => runtimeInfo = info);
        AppConfigService.SaveLastProgrammerPort(port.PortName);
    }

    internal void BootGbLink()
    {
        using var protocol = new WaterDeviceProtocol(PortName!);
        protocol.BootGbLinkGbc();
    }

    internal void SetMode(bool gb)
    {
        if (IsMtpSession) return;
        if (gb ? !ActiveCapabilities.SupportsGb : !ActiveCapabilities.SupportsGba)
            throw new InvalidOperationException(ShellText("烧录器不支持所选模式。", "The programmer does not support this mode."));
        ForgetHardware(resetProgrammer: false);
        lastSelectedBeggarCartMode = gb ? BeggarCartMode.Gb : BeggarCartMode.Gba;
        SelectProfile(gb ? BurnProfileMode.GbcUnselected : port is null ? BurnProfileMode.BeggarFram : GetDefaultBurnProfileMode(port.Kind));
    }

    internal bool IsOfficialCartridgeSession =>
        currentScanResult?.IsOfficialMaskRomDetected == true ||
        OfficialCartridgeDetector.IsOfficialLegacyMode(Profile.ToString());

    internal bool IsOfficialGba => !IsGb && IsOfficialCartridgeSession;
    internal bool IsOfficialGbc => IsGb && IsOfficialCartridgeSession;
    internal bool HasCartResponse => currentScanResult is { IsMtpMode: true } or { HasNorId: true } or { IsOfficialMaskRomDetected: true };
    internal bool OfficialEeprom => IsOfficialGba && GetActiveSaveIo()?.UsesEepromProtocol == true;
    internal bool OfficialMbc7 => IsOfficialGbc && Profile == BurnProfileMode.OfficialGbcMbc7;
    internal bool IsPocketCamera => IsGb && Profile == BurnProfileMode.OfficialGbcCamera;
    internal bool CameraOnline => IsPocketCamera && Module != null && PortName != null &&
        currentScanResult is { IsOfficialMaskRomDetected: true, OfficialGbcHeader: { Length: >= 0x150 } header } &&
        header[0x147] == 0xFC && HasActiveScanResult();
    internal bool CameraLk => CameraOnline && ActiveCapabilities.SupportsCameraLiveView;

    internal WaterDeviceProtocol OpenCameraCaptureSession()
    {
        if (Module is not CarbonateProgrammer carbonate) return OpenSensorSession();
        var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes);
        try
        {
            if (!protocol.TryOpenCarbonateCameraLk(carbonate))
                OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
            return protocol;
        }
        catch
        {
            protocol.Dispose();
            throw;
        }
    }

    internal byte[] TransferCameraSave(byte[]? input = null)
    {
        if (!CameraOnline) throw new InvalidOperationException(CameraText.Get("offline"));
        var plan = OfficialGbcSavePlan.Create(currentScanResult!, Profile.ToString());
        using var protocol = OpenSensorSession();
        if (input == null) return OfficialGbcSaveTransfer.Export(protocol, plan, null).RawSave;
        OfficialGbcSaveTransfer.Import(protocol, plan, input);
        return input;
    }

    internal CartridgeIdentity ActiveIdentity =>
        CartridgeIdentityBuilder.Build(currentScanResult, Profile.ToString(), ManualProfile);

    internal ProgrammerCapabilities ActiveCapabilities =>
        Module?.DescribeCapabilities(runtimeInfo) ?? ProgrammerCapabilities.Unknown;

    internal void ApplyScanForPreview(WaterCartScanResult scan)
    {
        currentScanResult = scan;
        if (scan.IsBeggarMaxGbcMode && !IsGb) SetMode(gb: true);
        else if (!scan.IsBeggarMaxGbcMode && IsGb) SetMode(gb: false);
        currentScanResult = scan;
        if (scan.IsMtpMode) Profile = BurnProfileMode.WaterLinkChdr;
        else if (!ApplyChdrDetection(scan)) TryApplyOfficialDetection(scan);
        LoadInstalled(scan);
    }

    internal void EnsureWritableGbaRom()
    {
        if (IsOfficialGba || IsOfficialGbc)
            throw new InvalidOperationException(T("client", "strat_rom_readonly_generic",
                "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only)."));
    }

    internal IEnumerable<BurnProfileMode> Profiles(bool includeCameraTool = false)
    {
        if (IsMtpSession) { yield return BurnProfileMode.WaterLinkChdr; yield break; }
        if (IsGb)
        {
            if (IsOfficialCartridgeSession)
            {
                foreach (string name in OfficialCartridgeDetector.GbcOfficialLegacyModes)
                    if (Enum.TryParse<BurnProfileMode>(name, out var officialMode))
                        yield return officialMode;
            }
            // 仅桌面选择器补充离线相册入口，不影响自动识别和容量筛选。
            else if (includeCameraTool && currentScanResult == null)
                yield return BurnProfileMode.OfficialGbcCamera;
            var capacity = GetGbcProfileCapacity();
            foreach (var mode in GetGbcProfileModes())
            {
                bool small = mode is BurnProfileMode.Mbc5EightMiB or BurnProfileMode.MbcxRtcEightMiB;
                if (capacity is null || mode == BurnProfileMode.GbcUnselected ||
                    capacity == (small ? 8 : 32) * 1024 * 1024)
                    yield return mode;
            }
            if (capacity is null or 0x2000000) yield return BurnProfileMode.Vfhram;
            yield break;
        }
        if (IsOfficialCartridgeSession)
        {
            foreach (string name in OfficialCartridgeDetector.GbaOfficialLegacyModes)
                if (Enum.TryParse<BurnProfileMode>(name, out var officialMode))
                    yield return officialMode;
        }
        foreach (var mode in new[] { BurnProfileMode.BeggarFram, BurnProfileMode.BeggarNoBattery,
            BurnProfileMode.Chm1, BurnProfileMode.Chm1NoBattery, BurnProfileMode.WaterLinkSram,
            BurnProfileMode.WaterLinkMultiNor, BurnProfileMode.WaterLinkChdr })
            yield return mode;
        foreach (var option in GbaCartridgeProfiles.WritableSingleGameProfiles) yield return option.Mode;
    }

    private bool ApplyChdrDetection(WaterCartScanResult result)
    {
        if (IsGb || !result.IsChdrDetected) return false;
        if (!ManualProfile && !changed) Profile = BurnProfileMode.WaterLinkChdr;
        return true;
    }

    internal bool TryApplyOfficialDetection(WaterCartScanResult result)
    {
        string? officialName = result.DetectedOfficialLegacyMode;
        if (string.IsNullOrEmpty(officialName) &&
            !OfficialCartridgeDetector.TryDetectOfficialLegacyMode(result, out officialName))
            return false;
        if (!Enum.TryParse<BurnProfileMode>(officialName, out var officialMode))
            return false;

        result.DetectedOfficialLegacyMode = officialName;
        if (!ManualProfile && !changed)
            Profile = officialMode;
        return true;
    }

    internal void SelectProfile(BurnProfileMode profile)
    {
        if (IsMtpSession) return;
        Profile = profile;
        ResetWorkspace();
        if (currentScanResult is not null) LoadInstalled(currentScanResult);
    }

    internal long OperationBytes => transferred;
    internal TimeSpan OperationElapsed => timer.Elapsed;

    internal async Task AnalyzeAsync(bool configuration, bool preserveProfile = false)
    {
        string name = PortName ?? throw new InvalidOperationException(ShellText("请选择串口。", "Select a port."));
        var previousProfile = Profile;
        if (IsMtpSession)
        {
            ForgetHardware(resetProgrammer: !preserveProfile);
            currentScanResult = await Task.Run(() =>
            {
                using var client = MtpDeviceDiscovery.Open(name[5..]);
                return MtpCartridgeSession.Scan(client, AppendLog);
            });
            lastScannedPortName = name;
            LoadInstalled(currentScanResult);
            return;
        }
        var kind = GetRequiredSelectedProgrammerKind();
        ForgetHardware(resetProgrammer: !preserveProfile);
        if (IsMix)
        {
            mixSnapshot = await Task.Run(() =>
            {
                using var io = new FcIo(this, name, default);
                return FcCardEngine.Scan(io, default, MixProgress);
            });
            LoadInstalled(currentScanResult!);
            if (mixSnapshot.Warning is { } warning) AppendLog(warning);
            AppConfigService.SaveLastProgrammerPort(name);
            return;
        }
        var attempt = await ReadScanResultAsync(name, configuration);
        if (attempt.Result is not { } result) throw new IOException(attempt.FailureMessage);
        currentScanResult = result;
        lastScannedPortName = name;
        RememberGbcProfileCapacity(result);
        bool chdrDetected = !preserveProfile && ApplyChdrDetection(result);
        bool officialDetected = !preserveProfile && !chdrDetected && TryApplyOfficialDetection(result);
        if (preserveProfile)
        {
            Profile = IsGb && !Profiles().Contains(previousProfile) ? BurnProfileMode.GbcUnselected : previousProfile;
        }
        else if (IsGb)
        {
            if (!Profiles().Contains(Profile)) Profile = BurnProfileMode.GbcUnselected;
            if (!officialDetected)
            {
                gbcFreeProfileAutoMatched = Profile == BurnProfileMode.GbcUnselected && MatchesGbcFreeMulticart(result);
                if (gbcFreeProfileAutoMatched) Profile = BurnProfileMode.BeggarMaxSram;
                else if (Profile == BurnProfileMode.GbcUnselected && result.DetectedGbcHardwareRtc)
                {
                    Profile = result.Geometry.DeviceSizeBytes == 0x800000
                        ? BurnProfileMode.MbcxRtcEightMiB
                        : BurnProfileMode.MbcxRtcThirtyTwoMiB;
                    AppendLog(Tf("client", "official_cart_auto_detected", "Detected official cartridge: {0}", ProfileName(Profile)));
                }
                if (result.IsVfhram) Profile = BurnProfileMode.Vfhram;
            }
        }
        else if (!chdrDetected && !officialDetected && !ManualProfile && !changed)
        {
            var fallback = GbaCartridgeProfiles.Find(Profile)?.Nor.IsReadOnly == true
                ? GetDefaultBurnProfileMode(kind) : Profile;
            Profile = GetUnknownBeggarGbaDefaultProfile(result, kind) ?? GetDetectedBurnProfileMode(result, kind, fallback);
        }
        if (officialDetected && Enum.TryParse<BurnProfileMode>(result.DetectedOfficialLegacyMode, out var detected))
            AppendLog(Tf("client", "official_cart_auto_detected", "Detected official cartridge: {0}", ProfileName(detected)));
        LoadInstalled(result);
        AppConfigService.SaveLastProgrammerPort(name);
        AppendLog($"{name} · {result.ChipName} · {result.RawNorIdHex} · {result.CapacitySummary}");
    }

    internal bool ManualProfile { get; set; }
    private void UpdateFcHardwareInfo(WaterCartScanResult info)
    {
        currentScanResult = info;
        lastScannedPortName = PortName ?? "";
    }

    private void ForgetHardware(bool resetProgrammer = true)
    {
        if (resetProgrammer) runtimeInfo = null;
        currentScanResult = null;
        lastScannedPortName = "";
        ClearGbcProfileCapacity();
        mixSnapshot = null;
        legacyCoverWindow.Invalidate();
        ClearInstalled();
    }

    internal void BeginOperation()
    {
        timer.Restart();
        transferred = lastReport = erasedBytes = 0;
        ResetSpeedWindow();
        inErasePhase = false;
        eraseSeconds = 0;
        units = unitCount = 0;
        phase = "";
    }

    private void ResetSpeedWindow()
    {
        lock (speedWindow)
        {
            speedWindow.Clear();
            speedWindowBytes = 0;
            lastTransferMs = 0;
        }
    }

    private double? ComputeInstantBytesPerSecond(long nowMs)
    {
        if (inErasePhase) return null;
        lock (speedWindow)
        {
            const long windowMs = 1200;
            while (speedWindow.Count > 0 && nowMs - speedWindow.Peek().TimestampMs > windowMs)
                speedWindowBytes -= speedWindow.Dequeue().Bytes;
            if (speedWindow.Count == 0 || speedWindowBytes <= 0 || nowMs - lastTransferMs > 1500)
                return null;
            long firstMs = speedWindow.Peek().TimestampMs;
            double spanSec = Math.Max((nowMs - firstMs) / 1000.0, 0.25);
            return speedWindowBytes / spanSec;
        }
    }

    private void AppendLog(string message) => Log(message);
    private void AppendProgressLog(string key, string message) => Log(message);
    private void ReportTransferredBytes(int count)
    {
        transferred += count;
        if (count > 0)
        {
            long nowMs = timer.ElapsedMilliseconds;
            lock (speedWindow)
            {
                speedWindow.Enqueue((nowMs, count));
                speedWindowBytes += count;
                lastTransferMs = nowMs;
            }
        }
        Report(false);
    }
    private void Report(bool force)
    {
        long nowMs = timer.ElapsedMilliseconds;
        if (!force && nowMs - lastReport < 90) return;
        lastReport = nowMs;
        Progress(new(phase, unitCount > 0 ? Math.Clamp(100d * units / unitCount, 0, 100) : null,
            transferred, timer.Elapsed, ComputeInstantBytesPerSecond(nowMs)));
    }

    private void BeginMeasuredProgress(string operationTitle, long totalBytes, int totalUnits) =>
        BeginMeasuredProgressPhase(totalUnits, false, operationTitle, totalBytes);
    private void BeginMeasuredProgressPhase(int totalUnits, bool erasing, string detailText, long totalBytes = 0, int completedUnits = 0)
    {
        if (inErasePhase != erasing) ResetSpeedWindow();
        inErasePhase = erasing;
        phase = detailText;
        unitCount = totalUnits;
        units = completedUnits;
        Report(true);
    }
    private void AdvanceMeasuredProgress(long completedBytesDelta, int completedUnitsDelta, string? detailText = null)
    {
        units += completedUnitsDelta;
        phase = detailText ?? phase;
        Report(false);
    }
    private void BeginIndeterminateProgress(string title, string detail) => BeginMeasuredProgress(detail, 0, 0);
    private void UpdateIndeterminateProgress(string detail) { phase = detail; Report(false); }
    private void CompleteMeasuredProgress(string? summaryTitle = null, bool appendSummaryLog = true)
    {
        phase = summaryTitle ?? phase;
        unitCount = units = 1;
        Report(true);
    }
    private void AbortMeasuredProgress() { units = 0; Report(true); }
    private long StartLandscapeErase() => Stopwatch.GetTimestamp();
    private void FinishLandscapeErase(long start, int bytes)
    {
        erasedBytes += bytes;
        eraseSeconds += Stopwatch.GetElapsedTime(start).TotalSeconds;
    }
    internal double EraseSpeed => eraseSeconds > 0 ? erasedBytes / eraseSeconds / 1048576 : 0;
}
