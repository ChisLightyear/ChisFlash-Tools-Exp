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

internal sealed record TransferProgress(string Stage, double? Percent, long Bytes, TimeSpan Elapsed, double? BytesPerSecond = null, long OperationId = 0);

// 与原客户端共用事务成员。所有控件选择在进入工作线程前写入会话，设备代码只读取会话数据。
internal sealed partial class Form1 : IDisposable
{
    private UiLanguage language => LocalizedText.CurrentLanguage;
    private SerialPortEntry? port;
    private WaterCartEntry? selectedEntry;
    private long lastReportMs = long.MinValue;
    private string lastMixLoggedMessage = "";
    private readonly bool defaultWaitcntPatchEnabled = AppConfigService.LoadWaitcntPatchEnabled();
    internal TransferMetricsTracker Metrics { get; } = new();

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

    internal long OperationId => Metrics.OperationId;
    internal long OperationBytes => Metrics.TransferredBytes;
    internal TimeSpan OperationElapsed => Metrics.Elapsed;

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
                    AppendLog(Tf("client", "gbc_rtc_cart_auto_detected", "Detected hardware RTC cartridge: {0}", ProfileName(Profile)));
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
        Metrics.BeginOperation();
        lastReportMs = long.MinValue;
        lastMixLoggedMessage = "";
    }

    private void AppendLog(string message) => Log(message);
    private void AppendProgressLog(string key, string message) => Log(message);
    private void ReportTransferredBytes(int count)
    {
        Metrics.ReportTransferredBytes(count);
        Report(false);
    }

    private void Report(bool force)
    {
        var snap = Metrics.CaptureSnapshot();
        long nowMs = (long)snap.Elapsed.TotalMilliseconds;
        if (!force && snap.IsRunning && lastReportMs != long.MinValue && nowMs - lastReportMs < 90)
            return;
        lastReportMs = nowMs;
        Progress(new(snap.Stage, snap.Percent, snap.TransferredBytes, snap.Elapsed, snap.InstantBytesPerSecond, snap.OperationId));
    }

    private void BeginMeasuredProgress(string operationTitle, long totalBytes, int totalUnits) =>
        BeginMeasuredProgressPhase(totalUnits, false, operationTitle, totalBytes);

    private void BeginMeasuredProgressPhase(int totalUnits, bool erasing, string detailText, long totalBytes = 0, int completedUnits = 0)
    {
        Metrics.BeginPhase(totalUnits, erasing, detailText, totalBytes, completedUnits);
        Report(true);
    }

    private void AdvanceMeasuredProgress(long completedBytesDelta, int completedUnitsDelta, string? detailText = null)
    {
        Metrics.Advance(completedBytesDelta, completedUnitsDelta, detailText);
        Report(false);
    }

    private void BeginIndeterminateProgress(string title, string detail) => BeginMeasuredProgress(detail, 0, 0);

    private void UpdateIndeterminateProgress(string detail)
    {
        Metrics.UpdateStage(detail);
        Report(false);
    }

    private void CompleteMeasuredProgress(string? summaryTitle = null, bool appendSummaryLog = true)
    {
        Metrics.Complete(summaryTitle);
        Report(true);
    }

    private void AbortMeasuredProgress()
    {
        Metrics.Abort();
        Report(true);
    }

    private long StartLandscapeErase() => Stopwatch.GetTimestamp();

    private void FinishLandscapeErase(long start, int bytes) => Metrics.RecordErase(start, bytes);

    private void CompleteLegacyGbaRomProgress(int romBytes, (TimeSpan Erase, TimeSpan Program) timing) =>
        CompleteGbaRomProgress(romBytes, romBytes, timing.Erase, timing.Program);

    private void CompleteGbaRomProgress(WaterDeviceProtocol protocol)
    {
        var timing = protocol.RomTiming;
        CompleteGbaRomProgress(timing.ImageBytes, timing.ProgrammedBytes, timing.Erase, timing.Program);
    }

    internal void CompleteGbaRomProgress(long imageBytes, long programmedBytes, TimeSpan erase, TimeSpan program)
    {
        Metrics.RecordRomTransfer(imageBytes, programmedBytes, erase, program);
        CompleteMeasuredProgress(appendSummaryLog: false);
        if (erase > TimeSpan.Zero)
            AppendLog(Tf("log", "legacy_rom_erase_time", "ROM erase took {0:F3} s.", erase.TotalSeconds));

        if (imageBytes == 0) return;
        double seconds = program.TotalSeconds;
        if (programmedBytes == 0)
        {
            AppendLog(Tf("log", "rom_program_all_blank", "Programming took {0:F3} s. All sectors were FF and were skipped.", seconds));
            return;
        }
        if (seconds < 0.001)
        {
            AppendLog(Tf("log", "legacy_rom_program_time_only", "ROM programming took {0:F3} s.", seconds));
            return;
        }

        double speed = programmedBytes / seconds / 1024.0;
        if (programmedBytes == imageBytes)
            AppendLog(Tf("log", "legacy_rom_program_speed", "ROM programming took {0:F3} s, average speed {1:F3} KiB/s.", seconds, speed));
        else
            AppendLog(Tf("log", "rom_program_image_speed",
                "ROM programming took {0:F3} s, write speed {1:F3} KiB/s ({3} programmed of {2} image).",
                seconds, speed, FormatMiBSize(imageBytes), FormatMiBSize(programmedBytes)));
    }

    internal double EraseSpeed => Metrics.EraseSpeedMiBPerSec;
    internal TimeSpan RomEraseElapsed => Metrics.RomEraseElapsed;
    internal TimeSpan RomProgramElapsed => Metrics.RomProgramElapsed;
    internal long RomImageBytes => Metrics.RomImageBytes;
    internal long RomProgrammedBytes => Metrics.RomProgrammedBytes;
    internal double PureProgramBytesPerSecond => Metrics.PureProgramBytesPerSecond;

    internal static string FormatThroughput(double bytesPerSecond) =>
        TransferMetricsTracker.FormatThroughput(bytesPerSecond);

    internal string FormatBurnFooterRateDetail(TimeSpan totalElapsed)
    {
        string elapsedText = $"{totalElapsed.TotalSeconds:F1}s";
        if (PureProgramBytesPerSecond > 0)
            return $"{elapsedText} · " + Tf("client", "desk_write_speed_short", "Write {0}", FormatThroughput(PureProgramBytesPerSecond));
        return elapsedText;
    }

    internal string? BuildPostOperationSpeedSummaryLog()
    {
        bool hasEraseSpeed = EraseSpeed > 0;
        bool hasEraseTime = RomEraseElapsed > TimeSpan.Zero;
        bool hasWrite = PureProgramBytesPerSecond > 0;
        if (hasWrite)
        {
            string writePart = Tf("client", "desk_summary_write", "Write {0:F1}s ({1})",
                RomProgramElapsed.TotalSeconds, FormatThroughput(PureProgramBytesPerSecond));
            if (hasEraseSpeed || hasEraseTime)
            {
                string erasePart = hasEraseTime && hasEraseSpeed
                    ? Tf("client", "desk_summary_erase_time_speed", "Erase {0:F1}s ({1:F2} MiB/s)", RomEraseElapsed.TotalSeconds, EraseSpeed)
                    : hasEraseTime
                        ? Tf("client", "desk_summary_erase_time", "Erase {0:F1}s", RomEraseElapsed.TotalSeconds)
                        : $"{T("client", "desk_erase_speed", "Erase speed")} {EraseSpeed:F2} MiB/s";
                return Tf("client", "desk_burn_speed_summary", "Burn summary · {0}", $"{erasePart} · {writePart}");
            }
            return Tf("client", "desk_burn_speed_summary", "Burn summary · {0}", writePart);
        }
        if (hasEraseTime && hasEraseSpeed)
            return Tf("client", "desk_burn_speed_summary", "Burn summary · {0}",
                Tf("client", "desk_summary_erase_time_speed", "Erase {0:F1}s ({1:F2} MiB/s)", RomEraseElapsed.TotalSeconds, EraseSpeed));
        if (hasEraseTime)
            return Tf("client", "desk_burn_speed_summary", "Burn summary · {0}",
                Tf("client", "desk_summary_erase_time", "Erase {0:F1}s", RomEraseElapsed.TotalSeconds));
        if (hasEraseSpeed)
            return T("client", "desk_erase_speed", "Erase speed") + $" · {EraseSpeed:F2} MiB/s";
        return null;
    }
}
