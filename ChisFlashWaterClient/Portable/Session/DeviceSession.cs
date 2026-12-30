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

internal enum RomHeaderRepairChoice
{
    RepairOnce,
    KeepOnce,
    RepairAllInBatch,
    KeepAllInBatch,
    SkipOnce,
}

// 与原客户端共用事务成员。所有控件选择在进入工作线程前写入会话，设备代码只读取会话数据。
internal sealed partial class Form1 : IDisposable
{
    private UiLanguage language => LocalizedText.CurrentLanguage;
    private SerialPortEntry? port;
    private WaterCartEntry? selectedEntry;
    private long lastReportMs = long.MinValue;
    private string lastMixLoggedMessage = "";
    private static readonly AsyncLocal<Action<string>?> ActiveLogTap = new();
    internal TransferMetricsTracker Metrics { get; } = new();

    internal Action<string> Log { get; init; } = _ => { };
    internal Action<string, string>? ProgressLog { get; init; }
    internal Action<TransferProgress> Progress { get; init; } = _ => { };
    internal required Func<string, bool> Confirm { get; init; }
    internal Func<string, bool?>? ConfirmRtcSync { get; init; }
    internal Func<string, bool?>? ConfirmRomHeaderRepair { get; init; }
    internal Func<string, bool, RomHeaderRepairChoice>? ConfirmRomHeaderRepairBatch { get; init; }
    internal WaterCartScanResult? Scan => currentScanResult;
    internal BurnProfileMode Profile { get; private set; } = BurnProfileMode.BeggarFram;
    internal bool IsMtpSession => currentScanResult?.IsMtpMode == true || Module?.Protocol == ProgrammerProtocol.Mtp ||
        port?.PortName.StartsWith("MTP::", StringComparison.Ordinal) == true;
    internal bool IsGb => lastSelectedBeggarCartMode == BeggarCartMode.Gb;
    internal string? PortName => port?.PortName;
    internal ProgrammerModule? Module => port?.Module;
    // 自定义配置不继承后台普通卡型的 GPIO、震感库和供电策略。
    internal CartridgeModuleBundle? ActiveCartridge => IsFlashGbxSession ? null :
        CartridgeModuleResolver.ResolveByLegacyMode(Profile.ToString());
    internal bool IsMix => !IsFlashGbxSession && Profile == BurnProfileMode.FcMbcx;
    internal bool IsFixed => !IsFlashGbxSession && IsMbc5FixedSlotMode();
    internal bool IsRtc => !IsFlashGbxSession && IsGbcRawImageMode();
    internal bool IsSingle => IsFlashGbxSession || (IsGb
        ? ActiveCartridge?.Nor.IsSingleGame == true
        : IsGbaSingleProfileSelected());
    internal bool CanHaveMenu => ActiveWorkspace.CanChooseMenu;
    internal bool CanEditWorkspaceGame => ActiveWorkspace.CanEditGame;
    internal bool CanImportWorkspaceRom => ActiveWorkspace.CanImportRom;
    internal bool CanExportWorkspaceImage => ActiveWorkspace.CanExportImage;
    internal bool CanBurnWorkspace => !IsOfficialCartridgeSession && (IsFlashGbxSession ? Changed : HasContent || Changed);
    internal bool CanChooseProfile => !IsMtpSession && !IsFlashGbxSession;
    internal string ProfileName(BurnProfileMode mode) => GetBurnProfileModeDisplayName(mode);

    private SerialPortEntry? GetSelectedSerialPort() => port;
    private BeggarCartMode GetSelectedBeggarCartMode() => lastSelectedBeggarCartMode;
    private BurnProfileMode GetSelectedBurnProfileMode() => Profile;
    private CartridgePowerPolicy? GetActivePowerPolicy() => FindCartridge(Profile)?.Power;
    private ICartridgeSaveIoStrategy? GetActiveSaveIo() => ActiveCartridge?.SaveIo;
    private GbaMenuSelection GetSelectedGbaMenuSelection() => menuSelection;
    private GbcMenuLanguageMode GetSelectedGbcMenuLanguageMode() => gbcFreeMenuDraft ?? preferredGbcMenuLanguage;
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
        if (choice is not null && manual is not null)
        {
            bool isCh347 = Ch347DeviceDiscovery.IsCh347Port(choice.Port);
            bool isBacon = manual is BaconProgrammerBase;
            if (isCh347 && !isBacon)
                throw new NotSupportedException(T("client", "ch347_serial_protocol_unsupported",
                    "CH347 USB SPI ports only support Bacon programmers and cannot use serial protocols."));
            if (!isCh347 && isBacon)
                throw new NotSupportedException(T("client", "bacon_requires_ch347_port",
                    "Bacon programmers require a CH347 USB SPI device port, not a standard serial port."));
        }
        bool portChanged = !string.Equals(choice?.Port, port?.PortName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(choice?.Id, port?.PnpDeviceId, StringComparison.OrdinalIgnoreCase);
        if (choice?.Module?.Protocol == ProgrammerProtocol.Mtp) ExitFlashGbxMode();
        if (portChanged) ManualProfile = false;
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
        if (portChanged && (platformBeforeFlashGbx ?? lastSelectedBeggarCartMode) == BeggarCartMode.Gb && Profile != BurnProfileMode.GbcUnselected)
        {
            ManualProfile = false;
            Profile = BurnProfileMode.GbcUnselected;
            if (IsFlashGbxSession) profileBeforeFlashGbx = Profile;
        }
        if (Module == choice?.Module) runtimeInfo = choice?.RuntimeInfo;
    }

    internal void Connect()
    {
        if (IsMtpSession) return;
        if (port?.Module is not { } programmer) return;
        if (Ch347DeviceDiscovery.IsCh347Port(port.PortName))
        {
            programmer.ConfirmPort(port.PortName, info => runtimeInfo = info);
            AppConfigService.SaveLastProgrammerPort(port.PortName);
            return;
        }
        if (port.ManualModule is not null || Ch340Programmer.MatchesUsbId(port.PnpDeviceId)) return;
        programmer.ConfirmPort(port.PortName, info => runtimeInfo = info);
        AppConfigService.SaveLastProgrammerPort(port.PortName);
    }

    internal bool UsesGbLinkGbcMenu => IsGb && Module is GbLinkProgrammer;

    // 只在用户发起的 GB/GBC 分析中引导。烧录、自动重扫和 GBA 自有的握手路径不进入这里。
    internal async Task PrepareGbLinkGbcScanAsync(Func<Task<bool?>> chooseBoot,
        Func<Task> boot, Func<Task<bool>> confirmInsertion)
    {
        if (!UsesGbLinkGbcMenu) return;
        bool? send = await chooseBoot();
        if (!send.HasValue) throw new OperationCanceledException();
        if (send.Value) await boot();
        if (!await confirmInsertion()) throw new OperationCanceledException();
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
        ExitFlashGbxMode();
        ForgetHardware(resetProgrammer: false);
        lastSelectedBeggarCartMode = gb ? BeggarCartMode.Gb : BeggarCartMode.Gba;
        SelectProfile(gb ? BurnProfileMode.GbcUnselected : port is null ? BurnProfileMode.BeggarFram : GetDefaultBurnProfileMode(port.Kind));
    }

    internal bool IsOfficialCartridgeSession =>
        currentScanResult?.IsOfficialMaskRomDetected == true ||
        OfficialCartridgeDetector.IsOfficialLegacyMode(Profile.ToString());

    internal bool IsOfficialGba => !IsGb && IsOfficialCartridgeSession;
    internal bool IsOfficialGbc => IsGb && IsOfficialCartridgeSession;
    internal bool HasCartResponse => IsFlashGbxSession
        ? currentScanResult is { HasNorId: true } or { IsOfficialMaskRomDetected: true } || LastFlashGbxObservedId is { Length: > 0 }
        : currentScanResult is { IsMtpMode: true } or { HasNorId: true } or { IsOfficialMaskRomDetected: true };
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
        if (scan.IsMtpMode) ExitFlashGbxMode();
        currentScanResult = scan;
        if (scan.IsBeggarMaxGbcMode && !IsGb) SetMode(gb: true);
        else if (!scan.IsBeggarMaxGbcMode && IsGb) SetMode(gb: false);
        currentScanResult = scan;
        if (scan.IsMtpMode)
        {
            lastSelectedBeggarCartMode = BeggarCartMode.Gba;
            Profile = BurnProfileMode.WaterLinkChdr;
        }
        else if (!ApplySuperChisDetection(scan) && !ApplyChdrDetection(scan)) TryApplyOfficialDetection(scan);
        LoadInstalled(scan);
    }

    internal void EnsureWritableGbaRom()
    {
        var nor = CartridgeModuleResolver.ResolveByLegacyMode(Profile.ToString())?.Nor;
        if (nor is { IsReadOnly: true })
            throw new InvalidOperationException(nor.ValidateRomCount(1).Error);
        if (IsOfficialCartridgeSession)
            throw new InvalidOperationException(T("client", "strat_rom_readonly_generic",
                "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only)."));
    }

    internal sealed record ProfileChoiceEntry(string Label, BurnProfileMode? Mode, bool IsHeader, bool IsPlaceholder = false);

    internal string? UnanalyzedGbaProfileHint
    {
        get
        {
            if (IsGb || IsMtpSession || ManualProfile || IsOfficialCartridgeSession || GameCount > 0 || HasMenu || changed) return null;
            if (HasActiveScanResult() && currentScanResult?.NoCartridgeDetected != true) return null;
            return port is null
                ? ShellText("请选择卡带类型", "Select cartridge type")
                : T("ui", "analyze_cart_first", "Please analyze the cartridge");
        }
    }

    internal IReadOnlyList<ProfileChoiceEntry> ProfileChoices(bool includeCameraTool = false, bool includeUnanalyzedPrompt = false)
    {
        var all = Profiles(includeCameraTool).ToList();
        if (IsMtpSession || all.Count <= 1)
            return all.Select(m => new ProfileChoiceEntry(ProfileName(m), m, false)).ToList();

        var result = new List<ProfileChoiceEntry>();
        void AddGroup(string label, IEnumerable<BurnProfileMode> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            result.Add(new ProfileChoiceEntry(label, null, true));
            foreach (var mode in list)
                result.Add(new ProfileChoiceEntry(ProfileName(mode), mode, false));
        }

        if (!IsGb)
        {
            if (includeUnanalyzedPrompt && UnanalyzedGbaProfileHint is { } hint)
                result.Add(new ProfileChoiceEntry(hint, null, IsHeader: false, IsPlaceholder: true));
            AddGroup(T("client", "profile_group_official", ShellText("正版卡", "Official")),
                all.Where(m => OfficialCartridgeDetector.IsOfficialLegacyMode(m.ToString())));
            AddGroup(T("client", "profile_group_multicart", ShellText("合卡", "Multicart")),
                all.Where(m => !OfficialCartridgeDetector.IsOfficialLegacyMode(m.ToString()) &&
                               GbaCartridgeProfiles.Find(m)?.IsSingleGame != true));
            AddGroup(T("client", "profile_group_single", ShellText("单卡", "Single game")),
                all.Where(m => !OfficialCartridgeDetector.IsOfficialLegacyMode(m.ToString()) &&
                               GbaCartridgeProfiles.Find(m)?.IsSingleGame == true));
            return result;
        }

        if (all.Contains(BurnProfileMode.GbcUnselected))
            result.Add(new ProfileChoiceEntry(ProfileName(BurnProfileMode.GbcUnselected), BurnProfileMode.GbcUnselected, false));

        var rest = all.Where(m => m != BurnProfileMode.GbcUnselected).ToList();
        AddGroup(T("client", "profile_group_official_gb", ShellText("正版 / 配件", "Official / Accessories")),
            rest.Where(m => OfficialCartridgeDetector.IsOfficialLegacyMode(m.ToString())));
        AddGroup(T("client", "profile_group_multicart_gb", ShellText("合卡 / MIX", "Multicart / MIX")),
            rest.Where(m => !OfficialCartridgeDetector.IsOfficialLegacyMode(m.ToString()) &&
                            m is BurnProfileMode.Mbc5EightMiB or BurnProfileMode.GbcSixteenInOne or
                                 BurnProfileMode.BeggarMaxSram or BurnProfileMode.BeggarMaxLegacyFree or
                                 BurnProfileMode.FcMbcx));
        AddGroup(T("client", "profile_group_single_gb", ShellText("单卡 / 专用", "Single / Special")),
            rest.Where(m => !OfficialCartridgeDetector.IsOfficialLegacyMode(m.ToString()) &&
                            m is not (BurnProfileMode.Mbc5EightMiB or BurnProfileMode.GbcSixteenInOne or
                                      BurnProfileMode.BeggarMaxSram or BurnProfileMode.BeggarMaxLegacyFree or
                                      BurnProfileMode.FcMbcx)));
        return result;
    }

    internal IEnumerable<BurnProfileMode> Profiles(bool includeCameraTool = false)
    {
        if (IsMtpSession) { yield return BurnProfileMode.WaterLinkChdr; yield break; }
        if (IsGb)
        {
            if (HasActiveScanResult() && currentScanResult?.IsVfhram == true)
            {
                yield return BurnProfileMode.Vfhram;
                yield break;
            }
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
        foreach (var mode in new[] { BurnProfileMode.WaterLinkSram, BurnProfileMode.WaterLinkMultiNor,
            BurnProfileMode.WaterLinkChdr, BurnProfileMode.SuperChis, BurnProfileMode.Chm1, BurnProfileMode.Chm1NoBattery,
            BurnProfileMode.BeggarNoBattery, BurnProfileMode.BeggarFram })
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

    internal bool ShouldPromptDiscardOnProfileSwitch(BurnProfileMode target)
    {
        if (!Changed || target == Profile) return false;
        bool switchingBetweenFixedSlots =
            Profile is BurnProfileMode.Mbc5EightMiB or BurnProfileMode.GbcSixteenInOne &&
            target is BurnProfileMode.Mbc5EightMiB or BurnProfileMode.GbcSixteenInOne;
        return !switchingBetweenFixedSlots;
    }

    internal void SelectProfile(BurnProfileMode profile)
    {
        if (IsMtpSession) return;
        if (IsGb && HasActiveScanResult() && currentScanResult?.IsVfhram == true && profile != BurnProfileMode.Vfhram)
            throw new InvalidOperationException(ShellText("已检出 VFHRAM 卡带，已锁定为 VFHRAM 专用卡型以保护系统区。",
                "VFHRAM cartridge detected. Profile is locked to VFHRAM to protect the system area."));
        if (IsFlashGbxSession)
        {
            var targetPlatform = profile == BurnProfileMode.GbcUnselected ||
                FindCartridge(profile)?.Platform is CartridgePlatform.GB_GBC or CartridgePlatform.MIX
                ? BeggarCartMode.Gb : BeggarCartMode.Gba;
            ExitFlashGbxMode();
            if (lastSelectedBeggarCartMode != targetPlatform)
            {
                ForgetHardware(resetProgrammer: false);
                lastSelectedBeggarCartMode = targetPlatform;
            }
        }
        flashGbxProbe = null;
        // 先按旧 Profile 清理已安装视图，避免 ClearInstalled 作用于新固定槽布局。
        ClearInstalled();
        Profile = profile;
        ResetWorkspace(clearFixedSlots: false);
        if (currentScanResult is not null) LoadInstalled(currentScanResult);
        if (IsFixed) changed = ActiveMbc5LayoutChanged;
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
            if (currentScanResult?.IsVfhram == true)
            {
                mixSnapshot = null;
                mixGames.Clear();
                Profile = BurnProfileMode.Vfhram;
                AppendLog(ShellText("已检出 VFHRAM 卡带，已自动切换并锁定为 VFHRAM 专用卡型。",
                    "Detected VFHRAM cartridge. Switched and locked to VFHRAM profile."));
                return;
            }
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
        bool superChisDetected = !preserveProfile && ApplySuperChisDetection(result);
        bool chdrDetected = !preserveProfile && !superChisDetected && ApplyChdrDetection(result);
        bool officialDetected = !preserveProfile && !superChisDetected && !chdrDetected && TryApplyOfficialDetection(result);
        if (preserveProfile)
        {
            Profile = IsGb && result.IsVfhram
                ? BurnProfileMode.Vfhram
                : IsGb && !Profiles().Contains(previousProfile) ? BurnProfileMode.GbcUnselected : previousProfile;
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
                    Profile = result.Geometry.DeviceSizeBytes is > 0 and <= 0x800000
                        ? BurnProfileMode.MbcxRtcEightMiB
                        : BurnProfileMode.MbcxRtcThirtyTwoMiB;
                    AppendLog(Tf("client", "gbc_rtc_cart_auto_detected", "Detected hardware RTC cartridge: {0}", ProfileName(Profile)));
                }
                if (result.IsVfhram) Profile = BurnProfileMode.Vfhram;
            }
        }
        else if (!superChisDetected && !chdrDetected && !officialDetected && !ManualProfile && !changed)
        {
            var fallback = GbaCartridgeProfiles.Find(Profile)?.Nor.IsReadOnly == true
                ? GetDefaultBurnProfileMode(kind) : Profile;
            Profile = GetUnknownBeggarGbaDefaultProfile(result, kind) ?? GetDetectedBurnProfileMode(result, kind, fallback);
        }
        if (!preserveProfile && !superChisDetected && !chdrDetected && !officialDetected &&
            !result.IsVfhram && !result.IsBeggarMaxGbcMode && !result.IsChm1 && !result.IsChipRecognized)
        {
            TryAutoMatchFlashGbxFallback(IsGb);
        }
        if (officialDetected && Enum.TryParse<BurnProfileMode>(result.DetectedOfficialLegacyMode, out var detected))
            AppendLog(Tf("client", "official_cart_auto_detected", "Detected official cartridge: {0}", ProfileName(detected)));
        LoadInstalled(result);
        AppConfigService.SaveLastProgrammerPort(name);
        AppendLog($"{name} · {result.ChipName} · {result.RawNorIdHex} · {result.CapacitySummary}");
        if (configuration)
        {
            foreach (var advice in EvaluateScanAdvice())
                AppendLog(advice.Message);
        }
    }

    internal bool ManualProfile { get; set; }
    private void UpdateFcHardwareInfo(WaterCartScanResult info)
    {
        currentScanResult = info;
        lastScannedPortName = PortName ?? "";
    }

    private void ForgetHardware(bool resetProgrammer = true)
    {
        flashGbxProbe = null;
        var prevScan = currentScanResult;
        if (resetProgrammer) runtimeInfo = null;
        ClearMenuHeaderTitleDrafts(prevScan);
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

    private void AppendLog(string message)
    {
        ActiveLogTap.Value?.Invoke(message);
        Log(message);
    }
    internal bool WouldDeviceSwitchDiscardWorkspace(DeviceChoice? choice, ProgrammerModule? manual = null)
    {
        if (!Changed) return false;
        var nextModule = choice?.Port.StartsWith("MTP::", StringComparison.Ordinal) == true
            ? ProgrammerModules.WaterLinkMtp
            : manual ?? choice?.Module;
        bool nextIsMtp = nextModule?.Protocol == ProgrammerProtocol.Mtp ||
                         choice?.Port.StartsWith("MTP::", StringComparison.Ordinal) == true;
        if (nextIsMtp)
            return IsFlashGbxSession || IsGb || Profile != BurnProfileMode.WaterLinkChdr;

        bool portChanged = !string.Equals(choice?.Port, port?.PortName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(choice?.Id, port?.PnpDeviceId, StringComparison.OrdinalIgnoreCase);
        var nextCaps = nextModule?.DescribeCapabilities(choice?.RuntimeInfo) ?? ProgrammerCapabilities.Unknown;
        if (!nextCaps.SupportsGb && IsGb) return true;
        if (!nextCaps.SupportsGba && !IsGb) return true;
        if (portChanged && IsGb && Profile != BurnProfileMode.GbcUnselected) return true;
        return false;
    }

    private void AppendProgressLog(string key, string message)
    {
        if (ProgressLog is not null && !string.IsNullOrWhiteSpace(key))
            ProgressLog(key, message);
        else
            Log(message);
    }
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

    internal bool SmartDiffWriteEnabled { get; set; } = true;
    internal bool VerifyAfterWriteEnabled { get; set; }

    private void FinishLandscapeErase(long start, int bytes) => Metrics.RecordErase(start, bytes);

    private void CompleteLegacyGbaRomProgress(int romBytes, (TimeSpan Erase, TimeSpan Program) timing) =>
        CompleteGbaRomProgress(romBytes, romBytes, timing.Erase, timing.Program);

    private void CompleteGbaRomProgress(WaterDeviceProtocol protocol)
    {
        var timing = protocol.RomTiming;
        CompleteGbaRomProgress(timing.ImageBytes, timing.ProgrammedBytes, timing.Erase, timing.Program, timing.SkippedIdenticalSectors);
    }

    internal void CompleteGbaRomProgress(long imageBytes, long programmedBytes, TimeSpan erase, TimeSpan program, int skippedIdenticalSectors = 0)
    {
        Metrics.RecordRomTransfer(imageBytes, programmedBytes, erase, program);
        CompleteMeasuredProgress(appendSummaryLog: false);
        if (erase > TimeSpan.Zero)
            AppendLog(Tf("log", "legacy_rom_erase_time", "ROM erase took {0:F3} s.", erase.TotalSeconds));

        if (imageBytes == 0) return;
        double seconds = program.TotalSeconds;
        if (programmedBytes == 0)
        {
            if (skippedIdenticalSectors > 0 && erase == TimeSpan.Zero)
                AppendLog(Tf("log", "rom_program_all_identical", "Smart diff: all {0} sector(s) already match; skipped erase and write.", skippedIdenticalSectors));
            else if (skippedIdenticalSectors == 0)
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
