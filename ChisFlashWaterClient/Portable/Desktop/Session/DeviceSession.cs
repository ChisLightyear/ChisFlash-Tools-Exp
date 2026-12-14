using System.Diagnostics;
using System.IO.Ports;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;

namespace ChisFlashWaterClient;

internal sealed record DeviceChoice(string Port, string Id, ProgrammerModule? Module, string Description)
{
    public override string ToString() => Description;
}

internal sealed record TransferProgress(string Stage, double? Percent, long Bytes, TimeSpan Elapsed);

// 与原客户端共用事务成员。所有控件选择在进入工作线程前写入会话，设备代码只读取会话数据。
internal sealed partial class Form1 : IDisposable
{
    private UiLanguage language => LocalizedText.CurrentLanguage;
    private SerialPortEntry? port;
    private WaterCartEntry? selectedEntry;
    private readonly Stopwatch timer = new();
    private long transferred;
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
    internal WaterCartScanResult? Scan => currentScanResult;
    internal BurnProfileMode Profile { get; private set; } = BurnProfileMode.BeggarFram;
    internal bool IsGb => lastSelectedBeggarCartMode == BeggarCartMode.Gb;
    internal string? PortName => port?.PortName;
    internal ProgrammerModule? Module => port?.Module;
    internal bool IsMix => Profile == BurnProfileMode.FcMbcx;
    internal bool IsFixed => IsMbc5FixedSlotMode();
    internal bool IsRtc => IsGbcRawImageMode();
    internal bool IsSingle => IsGbaSingleProfileSelected() || IsRtc;
    internal bool CanHaveMenu => !IsSingle && !IsMix && Profile != BurnProfileMode.GbcUnselected;
    internal string ProfileName(BurnProfileMode mode) => GetBurnProfileModeDisplayName(mode);

    private SerialPortEntry? GetSelectedSerialPort() => port;
    private BeggarCartMode GetSelectedBeggarCartMode() => lastSelectedBeggarCartMode;
    private BurnProfileMode GetSelectedBurnProfileMode() => Profile;
    private GbaMenuSelection GetSelectedGbaMenuSelection() => menuSelection;
    private GbcMenuLanguageMode GetSelectedGbcMenuLanguageMode() => gbcFreeMenuDraft ?? GbcMenuLanguageMode.English;
    private bool TryGetSelectedEntry(out WaterCartEntry? entry) => (entry = selectedEntry) is not null;
    private bool ConfirmLegacyRepower(string message) => Confirm(message);
    private bool ConfirmGbLinkInsertion() => Confirm(ShellText("请保持 GBA 开机，插入卡带后继续。", "Keep the GBA on and insert the cartridge before continuing."));

    internal IReadOnlyList<DeviceChoice> Discover(bool active)
    {
        var choices = new List<DeviceChoice>();
        ProgrammerModule? Identify(string name)
        {
            try { return Ch340Programmer.Identify(name); }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                AppendLog($"{name} · {GetFriendlyScanFailureMessage(e, name)}");
                return null;
            }
        }
        try
        {
            foreach (var item in ProgrammerPorts.EnumerateMetadata(active ? Identify : null))
            {
                var module = item.Module;
                if (active && !OperatingSystem.IsWindows() && Ch340Programmer.MatchesUsbId(item.DeviceId))
                    module = Identify(item.PortName);
                string label = module?.DisplayName(item.DeviceId) ?? item.ProductName;
                if (active && module is CarbonateProgrammer)
                {
                    try { label += " " + CarbonateProgrammer.ReadFirmwareVersion(item.PortName); }
                    catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
                    { AppendLog(GetFriendlyScanFailureMessage(e, item.PortName)); }
                }
                choices.Add(new(item.PortName, item.DeviceId, module, $"{item.PortName}  {label}".Trim()));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Management.ManagementException or System.Runtime.InteropServices.COMException)
        { AppendLog(e.Message); }
        if (OperatingSystem.IsWindows())
            foreach (string name in SerialPort.GetPortNames())
                if (!choices.Any(c => c.Port.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    choices.Add(new(name, "", null, name));
        string lastPort = AppConfigService.LoadLastProgrammerPort();
        return choices.OrderByDescending(c => c.Module is BeggarProgrammer)
            .ThenByDescending(c => c.Port == lastPort).ThenBy(c => c.Port).ToArray();
    }

    internal void SelectDevice(DeviceChoice? choice, ProgrammerModule? manual = null)
    {
        if (choice?.Port != port?.PortName || choice?.Id != port?.PnpDeviceId) ManualProfile = false;
        legacyCoverWindow.Invalidate();
        serialPorts.Clear();
        port = choice is null ? null : new SerialPortEntry(choice.Port, choice.Id, choice.Module, null, choice.Description)
            { ManualModule = manual };
        if (port is not null) serialPorts[port.PortName] = port;
        ForgetHardware();
        if (Module?.ModeSupport == ProgrammerModeSupport.GbaOnly && IsGb) SetMode(false);
        if (Module?.ModeSupport == ProgrammerModeSupport.GbcOnly && !IsGb) SetMode(true);
    }

    internal void Connect()
    {
        if (port?.Module is not { } programmer || port.ManualModule is not null || Ch340Programmer.MatchesUsbId(port.PnpDeviceId)) return;
        programmer.ConfirmPort(port.PortName);
        AppConfigService.SaveLastProgrammerPort(port.PortName);
    }

    internal void BootGbLink()
    {
        using var protocol = new WaterDeviceProtocol(PortName!);
        protocol.BootGbLinkGbc();
    }

    internal void SetMode(bool gb)
    {
        if (gb && Module?.ModeSupport == ProgrammerModeSupport.GbaOnly ||
            !gb && Module?.ModeSupport == ProgrammerModeSupport.GbcOnly)
            throw new InvalidOperationException(ShellText("烧录器不支持所选模式。", "The programmer does not support this mode."));
        ForgetHardware();
        lastSelectedBeggarCartMode = gb ? BeggarCartMode.Gb : BeggarCartMode.Gba;
        SelectProfile(gb ? BurnProfileMode.GbcUnselected : port is null ? BurnProfileMode.BeggarFram : GetDefaultBurnProfileMode(port.Kind));
    }

    internal IEnumerable<BurnProfileMode> Profiles()
    {
        if (IsGb)
        {
            var capacity = GetGbcProfileCapacity();
            foreach (var mode in GetGbcProfileModes())
            {
                bool small = mode is BurnProfileMode.Mbc5EightMiB or BurnProfileMode.MbcxRtcEightMiB;
                if (capacity is null || mode == BurnProfileMode.GbcUnselected ||
                    capacity == (small ? 8 : 32) * 1024 * 1024)
                    yield return mode;
            }
            yield break;
        }
        foreach (var mode in new[] { BurnProfileMode.BeggarFram, BurnProfileMode.BeggarNoBattery,
            BurnProfileMode.Chm1, BurnProfileMode.Chm1NoBattery, BurnProfileMode.WaterLinkSram,
            BurnProfileMode.WaterLinkMultiNor })
            yield return mode;
        foreach (var option in GbaCartridgeProfiles.SingleGameProfiles) yield return option.Mode;
    }

    internal void SelectProfile(BurnProfileMode profile)
    {
        Profile = profile;
        ResetWorkspace();
        if (currentScanResult is not null) LoadInstalled(currentScanResult);
    }

    internal async Task AnalyzeAsync(bool configuration)
    {
        string name = PortName ?? throw new InvalidOperationException(ShellText("请选择串口。", "Select a port."));
        var kind = GetRequiredSelectedProgrammerKind();
        ForgetHardware();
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
        if (IsGb)
        {
            if (!Profiles().Contains(Profile)) Profile = BurnProfileMode.GbcUnselected;
            gbcFreeProfileAutoMatched = Profile == BurnProfileMode.GbcUnselected && MatchesGbcFreeMulticart(result);
            if (gbcFreeProfileAutoMatched) Profile = BurnProfileMode.BeggarMaxSram;
        }
        else if (!ManualProfile && !changed)
            Profile = GetUnknownBeggarGbaDefaultProfile(result, kind) ?? GetDetectedBurnProfileMode(result, kind, Profile);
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

    private void ForgetHardware()
    {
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
        eraseSeconds = 0;
        units = unitCount = 0;
        phase = "";
    }

    private void AppendLog(string message) => Log(message);
    private void AppendProgressLog(string key, string message) => Log(message);
    private void ReportTransferredBytes(int count)
    {
        transferred += count;
        Report(false);
    }
    private void Report(bool force)
    {
        if (!force && timer.ElapsedMilliseconds - lastReport < 90) return;
        lastReport = timer.ElapsedMilliseconds;
        Progress(new(phase, unitCount > 0 ? Math.Clamp(100d * units / unitCount, 0, 100) : null, transferred, timer.Elapsed));
    }

    private void BeginMeasuredProgress(string operationTitle, long totalBytes, int totalUnits) =>
        BeginMeasuredProgressPhase(totalUnits, false, operationTitle, totalBytes);
    private void BeginMeasuredProgressPhase(int totalUnits, bool erasing, string detailText, long totalBytes = 0, int completedUnits = 0)
    {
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
