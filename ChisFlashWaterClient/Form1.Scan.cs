using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Management;
using System.Text;
using System.Windows.Forms;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;
using ClientUiLanguage = ChisFlashWaterClient.Services.UiLanguage;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private const int SaveStatusChunkBytes = 0x2000;

    private sealed record ScanReadAttempt(WaterCartScanResult? Result, string FailureMessage);
    private sealed class ScanSaveBackupException(string message, Exception inner) : IOException(message, inner);

    private void OnSerialPortSelectionChanged(object? sender, EventArgs e)
    {
        legacyCoverWindow.Invalidate();
        SyncProgrammerTypeChoices();
        analyzedPort = null;
        keepMulticartList = false;
        UpdateProgrammerModeSelectorUi(!isBusy && !isAnalyzingQueueImports);
        ResetGbaMenuDraft();
        ResetGbcFreeMenuDraft();
        ClearGbcProfileCapacity();
        RefreshBurnProfileModeOptions(GetSelectedBeggarCartMode() == BeggarCartMode.Gb
            ? BurnProfileMode.GbcUnselected : GetSelectedBurnProfileMode());
        InvalidateFcDevice();
        if (dataGridViewRoms is not null && !dataGridViewRoms.IsDisposed && dataGridViewRoms.Columns.Count > 0)
        {
            int selectedIndex = dataGridViewRoms.SelectedRows.Count > 0 ? dataGridViewRoms.SelectedRows[0].Index : -1;
            RebuildWorkspaceRows(selectedIndex);
        }
        UpdateActionButtons(isBusy);
    }

    private void RefreshPorts(bool allowFallbackSelection = true, bool resetAnalysisState = false)
    {
        var previousDevice = GetSelectedSerialPort();
        // 主动刷新使用本次识别结果。内部端口检查仍沿用已有手选。
        SerialPortEntry[] manualSelections = allowFallbackSelection ? [] :
            serialPorts.Values.Where(entry => entry.ManualModule is not null).ToArray();
        comboBoxPorts.SelectedIndexChanged -= OnSerialPortSelectionChanged;
        try
        {
            PopulateSerialPortChoices(previousDevice, allowFallbackSelection, manualSelections);
        }
        finally { comboBoxPorts.SelectedIndexChanged += OnSerialPortSelectionChanged; }
        var selectedDevice = GetSelectedSerialPort();
        bool sameDevice = string.Equals(previousDevice?.PortName, selectedDevice?.PortName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(previousDevice?.PnpDeviceId, selectedDevice?.PnpDeviceId, StringComparison.OrdinalIgnoreCase) &&
            previousDevice?.Module == selectedDevice?.Module;
        if (!sameDevice || !keepMulticartList)
        {
            if (!sameDevice || resetAnalysisState)
            {
                if (!sameDevice)
                {
                    confirmedPort = null;
                    manualGbaBurnProfile = null;
                }
                keepMulticartList = false;
                ClearGbcProfileCapacity();
                ResetCurrentCartAnalysisView();
            }
            OnSerialPortSelectionChanged(this, EventArgs.Empty);
        }
        else UpdateActionButtons(isBusy);
        if (!TryGetSelectedProgrammerKind(out _, out string reason))
            labelStatus.Text = serialPorts.IsEmpty
                ? T("log", "ports_not_found", "No serial ports were found.") : reason;
    }

    private void PopulateSerialPortChoices(SerialPortEntry? previousDevice, bool allowFallbackSelection,
        IReadOnlyList<SerialPortEntry> manualSelections)
    {
        var knownVersions = serialPorts.Values.Where(entry => entry.FirmwareVersion is not null)
            .ToDictionary(entry => (entry.PortName, entry.PnpDeviceId), entry => entry.FirmwareVersion);
        comboBoxPorts.Items.Clear();
        serialPorts.Clear();

        try
        {
            foreach (var port in ProgrammerPorts.EnumerateMetadata())
            {
                string portName = port.PortName;
                string pnpDeviceId = port.DeviceId;
                var identifiedModule = allowFallbackSelection && Ch340Programmer.MatchesUsbId(pnpDeviceId)
                    ? IdentifyCh340Programmer(portName) : port.Module;
                DateTime? arrival = port.UsbLastArrival;
                if (!allowFallbackSelection && previousDevice is not null && Ch340Programmer.MatchesUsbId(pnpDeviceId) &&
                    string.Equals(previousDevice.PortName, portName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(previousDevice.PnpDeviceId, pnpDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    // 内部端口检查沿用已确认的设备，不再握手。
                    identifiedModule = previousDevice.DetectedModule;
                    arrival = previousDevice.UsbLastArrival;
                }
                string? version = null;
                if (identifiedModule is CarbonateProgrammer)
                {
                    if (allowFallbackSelection)
                    {
                        try { version = CarbonateProgrammer.ReadFirmwareVersion(portName); }
                        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
                        {
                            AppendLog($"{portName}: {GetFriendlyScanFailureMessage(ex, portName)}");
                        }
                        if (version is not null) AppendLog($"{portName} · {version}");
                    }
                    else knownVersions.TryGetValue((portName, pnpDeviceId), out version);
                }
                AddSerialPortEntry(portName, pnpDeviceId, port.ProductName, arrival, identifiedModule, port.SystemName, version);
            }
        }
        catch (ManagementException ex)
        {
            AppendLog(Tf("log", "wmi_port_detect_failed", "WMI port detection failed: {0}", ex.Message));
        }
        catch (Exception ex)
        {
            AppendLog(Tf("log", "port_enum_failed", "Port enumeration failed: {0}", ex.Message));
        }

        try
        {
            AddUnlistedSerialPorts(SerialPort.GetPortNames());
        }
        catch (Win32Exception ex)
        {
            AppendLog(Tf("log", "port_enum_failed", "Port enumeration failed: {0}", ex.Message));
        }

        try
        {
            foreach (var ch347 in new Ch347ProgrammerDiscoveryProvider().Discover(activeProbe: allowFallbackSelection, log: AppendLog))
            {
                if (!serialPorts.ContainsKey(ch347.PortName))
                {
                    AddSerialPortEntry(ch347.PortName, ch347.DeviceId, ch347.DisplayLabel, null, ch347.Module, ch347.PortName, ch347.FirmwareBadge);
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog(Tf("log", "port_enum_failed", "Port enumeration failed: {0}", ex.Message));
        }

        int waterLinkCount = serialPorts.Values.Count(entry => entry.DetectedModule?.Workflow == ProgrammerWorkflow.WaterLink);
        int beggarCount = serialPorts.Values.Count(entry => entry.DetectedModule?.Workflow == ProgrammerWorkflow.BeggarCompatible);
        int unknownCount = serialPorts.Values.Count(entry => entry.DetectedModule is null);
        RestoreManualProgrammerTypes(manualSelections);
        if (allowFallbackSelection)
            SelectPreferredProgrammer(lastProgrammerPort);
        if (comboBoxPorts.SelectedIndex < 0)
            TrySelectSerialPortByName(previousDevice?.PortName);

        AppendLog(comboBoxPorts.Items.Count > 0
            ? Tf("log", "ports_detected", "Detected {0} port(s). WaterLink={1}, Beggar={2}, Unknown={3}.", comboBoxPorts.Items.Count, waterLinkCount, beggarCount, unknownCount)
            : T("log", "ports_not_found", "No serial ports were found."));
    }

    private ProgrammerModule? IdentifyCh340Programmer(string portName)
    {
        try { return Ch340Programmer.Identify(portName); }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            AppendLog(Tf("log", "ch340_programmer_unconfirmed", "{0}: CH340 programmer identity could not be confirmed: {1}",
                portName, GetFriendlyScanFailureMessage(ex, portName)));
            return null;
        }
    }

    private void AddUnlistedSerialPorts(IEnumerable<string> portNames)
    {
        foreach (string portName in portNames)
        {
            if (!serialPorts.ContainsKey(portName))
                AddSerialPortEntry(portName, string.Empty);
        }
    }

    private void RestoreManualProgrammerTypes(IEnumerable<SerialPortEntry> previousEntries)
    {
        foreach (var previous in previousEntries)
        {
            if (serialPorts.TryGetValue(previous.PortName, out var current) &&
                string.Equals(previous.PnpDeviceId, current.PnpDeviceId, StringComparison.OrdinalIgnoreCase) &&
                (current.DetectedModule is null || current.DetectedModule == previous.DetectedModule))
            {
                serialPorts[current.PortName] = current with { ManualModule = previous.ManualModule };
            }
        }
    }

    private void SyncProgrammerTypeChoices()
    {
        var entry = GetSelectedSerialPort();
        comboBoxProgrammerType.Items.Clear();
        if (entry?.DetectedModule is null)
            comboBoxProgrammerType.Items.Add(new ProgrammerTypeChoice(null, T("ui", "select_programmer_type", "Select type")));

        bool isCh347 = Ch347DeviceDiscovery.IsCh347Port(entry?.PortName);
        IEnumerable<ProgrammerModule> available = isCh347
            ? [ProgrammerModules.BeggarBacon, ProgrammerModules.ChisBreadBacon]
            : ProgrammerModules.Choices.Where(m => m is not BaconProgrammerBase);

        foreach (var module in available)
            comboBoxProgrammerType.Items.Add(new ProgrammerTypeChoice(module, module.DisplayName(entry?.PnpDeviceId)));

        var selectedChoice = comboBoxProgrammerType.Items.Cast<ProgrammerTypeChoice>()
            .FirstOrDefault(choice => choice.Module == entry?.Module)
            ?? comboBoxProgrammerType.Items.Cast<ProgrammerTypeChoice>().First();
        comboBoxProgrammerType.SelectedItem = selectedChoice;
    }

    private void RefreshSerialPortLabels()
    {
        if (comboBoxPorts.Items.Count == 0) return;

        var items = comboBoxPorts.Items.Cast<object>().ToArray();
        int selectedIndex = comboBoxPorts.SelectedIndex;
        comboBoxPorts.SelectedIndexChanged -= OnSerialPortSelectionChanged;
        try
        {
            comboBoxPorts.Items.Clear();
            comboBoxPorts.Items.AddRange(items);
            comboBoxPorts.SelectedIndex = selectedIndex;
        }
        finally { comboBoxPorts.SelectedIndexChanged += OnSerialPortSelectionChanged; }
    }

    private bool SetSelectedProgrammerType(ProgrammerModule? module)
    {
        if (GetSelectedSerialPort() is not { } entry || entry.Module == module)
            return false;

        serialPorts[entry.PortName] = entry with { ManualModule = module == entry.DetectedModule ? null : module };
        return true;
    }

    private void OnProgrammerTypeSelectionCommitted(object? sender, EventArgs e)
    {
        if (comboBoxProgrammerType.SelectedItem is not ProgrammerTypeChoice choice || !SetSelectedProgrammerType(choice.Module))
            return;

        confirmedPort = null;
        analyzedPort = null;
        keepMulticartList = false;
        manualGbaBurnProfile = null;
        ResetCurrentCartAnalysisView();
        OnSerialPortSelectionChanged(this, EventArgs.Empty);
        ConnectSelectedProgrammer();
    }

    private void ResetCurrentCartAnalysisView()
    {
        legacyCoverWindow.Invalidate();
        lastScannedPortName = string.Empty;
        currentScanResult = null;
        if (GetSelectedBeggarCartMode() == BeggarCartMode.Gba)
            RefreshBurnProfileModeOptions(GetSelectedBurnProfileMode());
        ResetInfoValues();
        workspaceRows.Clear();
        RefreshWorkspaceGrid();
        if (!isBusy && !isAnalyzingQueueImports)
        {
            labelStatus.Text = T("status", "ready", "Ready");
        }
    }

    private async Task ScanSelectedPortAsync()
    {
        if (GetSelectedPortName() is null)
        {
            analyzedPort = null;
            labelStatus.Text = ShellText("未找到烧录器，请连接设备后刷新。", "No programmer found. Connect it and refresh.");
            UpdateActionButtons(false);
            return;
        }
        // 刷新过程中保留当前列表；本次主动分析结束后再决定下一张卡的页面。
        analyzingShellCard = true;
        try { await AnalyzeSelectedPortAsync(); }
        finally
        {
            analyzingShellCard = false;
            keepMulticartList = false;
            UpdateActionButtons(isBusy);
        }
    }

    private async Task<bool> PrepareGbLinkGbcAsync(string portName)
    {
        var send = new TaskDialogCommandLinkButton(ShellText("发送引导", "Send Multiboot"),
            ShellText("首次使用或主机重启后，连接 GB-Link 和联机线，保持卡槽为空，打开 GBA 或 GBA SP，再点这里。",
                "For a first connection or after a restart, connect GB-Link and the link cable, turn on the GBA or GBA SP with an empty slot, then select this option."));
        var reuse = new TaskDialogCommandLinkButton(ShellText("已在 GBC 菜单", "GBC menu already running"),
            ShellText("GBA 已显示 Cart Doctor 的 GBC 菜单时，保持开机。换卡或再次分析也选这里。",
                "If the GBA shows the Cart Doctor GBC menu, leave it on. Choose this option to swap cartridges or analyze again."));
        var selected = TaskDialog.ShowDialog(this, new TaskDialogPage
        {
            Caption = "GB-Link",
            Heading = ShellText("准备分析 GB/GBC 卡带", "Prepare to analyze a GB/GBC cartridge"),
            Text = ShellText("请等 GBA 显示 GBC 菜单后再插卡。插好后，在下一步点“确定”开始分析。",
                "Wait for the GBC menu before inserting the cartridge. Click OK in the next step to start analysis."),
            Buttons = { send, reuse, TaskDialogButton.Cancel }
        });
        if (selected != send && selected != reuse) return false;

        if (selected == send)
        {
            SetBusy(true, ShellText("GB-Link 正在发送引导并切换到 GBC 模式…", "GB-Link is sending Multiboot and switching to GBC mode…"));
            try
            {
                await Task.Run(() =>
                {
                    using var protocol = new WaterDeviceProtocol(portName);
                    protocol.BootGbLinkGbc();
                });
            }
            finally { SetBusy(false, T("status", "ready", "Ready")); }
        }

        return MessageBox.Show(this, ShellText(
            "1. 确认 GBA 已显示 Cart Doctor 的 GBC 菜单，保持开机。\n2. 插入要分析的 GB/GBC 卡带。已插好可直接继续。\n3. 点“确定”开始分析。读卡时 GBA 屏幕会暂时变黑。",
            "1. Wait for the Cart Doctor GBC menu and keep the GBA on.\n2. Insert the GB/GBC cartridge if it is not already in the slot.\n3. Click OK to start analysis. The GBA screen will go dark briefly while reading."),
            "GB-Link", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
    }

    private async Task AnalyzeSelectedPortAsync()
    {
        string? portName = GetSelectedPortName();
        if (string.IsNullOrWhiteSpace(portName))
        {
            AppendLog(T("log", "select_port_first", "Please select a serial port first."));
            return;
        }

        if (!EnsureSelectedPortAvailableForScan(ref portName))
        {
            return;
        }

        if (!TryGetSelectedProgrammerKind(out _, out string programmerReason))
        {
            AppendLog(programmerReason);
            return;
        }

        string activePortName = portName!;
        bool gbLink = GetSelectedSerialPort()?.Module is GbLinkProgrammer;
        bool gbLinkGbc = gbLink && GetSelectedBeggarCartMode() == BeggarCartMode.Gb;
        if (gbLinkGbc && !await PrepareGbLinkGbcAsync(activePortName)) return;
        analyzedPort = activePortName;
        if (GetSelectedBurnProfileMode() == BurnProfileMode.FcMbcx)
        {
            await ActivateFcWorkspaceAsync();
            await fcWorkspace!.ScanAsync();
            return;
        }
        SetBusy(true, gbLink && !gbLinkGbc
            ? ShellText("GB-Link：请连接联机线，空卡槽启动 GBA。若 Cart Doctor 已运行，请保持开机。",
                "GB-Link: Connect the cable and start the GBA without a cart, or keep Cart Doctor running.")
            : Tf("status", "scanning_port", "Reading {0}...", activePortName));
        AppendLog(Tf(
            "log",
            "scan_start",
            "Start reading cart info from {0} via {1}.",
            activePortName,
            GetSelectedProgrammerDisplayName()));

        try
        {
            ScanReadAttempt attempt = await ReadScanResultAsync(activePortName, analyzeConfiguration: true);
            if (attempt.Result is not WaterCartScanResult result)
            {
                ResetCurrentCartAnalysisView();
                RebuildWorkspaceRows();
                AppendLog(Tf("log", "scan_failed", "Read failed: {0}", attempt.FailureMessage));
                SetBusy(false, T("status", "scan_failed", "Read failed"));
                return;
            }

            if (IsFcWorkspaceActive)
            {
                UpdateFcHardwareInfo(result);
                SetBusy(false, T("status", "scan_complete", "Read complete"));
                return;
            }
            confirmedPort = activePortName;
            ApplyScanResultCore(result, appendUpgradeHint: true, isUserAnalysis: true);
            if (!result.HasNorId)
            {
                HasWritableNor(result, out string reason);
                AppendLog(reason);
                SetBusy(false, T("status", "scan_failed", "Read failed"));
                return;
            }

            AppendLog(Tf("log", "scan_complete", "Read completed. Output {0} visible entrie(s).", GetWorkspaceBaseEntries(result).Count()));
            SetBusy(false, T("status", "scan_complete", "Read complete"));
        }
        catch (Exception ex)
        {
            AppendLog(Tf("log", "scan_failed", "Read failed: {0}", GetFriendlyScanFailureMessage(ex)));
            SetBusy(false, T("status", "scan_failed", "Read failed"));
        }
    }

    private string GetFriendlyScanFailureMessage(Exception ex, string? portName = null)
    {
        Exception actual = ex.GetBaseException();
        string? selectedPortName = string.IsNullOrWhiteSpace(portName)
            ? GetSelectedPortName()
            : portName;
        if (actual is UnauthorizedAccessException &&
            !string.IsNullOrWhiteSpace(selectedPortName) &&
            ExceptionRefersToSerialPort(actual, selectedPortName))
        {
            return Tf(
                "error",
                "serial_port_in_use",
                "Serial port {0} is being used by another program. Close the other programmer or serial tool, then retry.",
                selectedPortName);
        }

        if (actual is FileNotFoundException && !string.IsNullOrWhiteSpace(selectedPortName))
        {
            return Tf(
                "error",
                "selected_port_unavailable",
                "The selected serial port {0} is no longer available. Please refresh or reconnect the programmer.",
                selectedPortName);
        }

        if (IsCartMissingOrUnresponsiveScanFailure(actual))
        {
            return T(
                "error",
                "cart_not_detected_or_unresponsive",
                "No cart was detected, or the cart did not respond. Please reseat the cart and try again.");
        }

        return string.IsNullOrWhiteSpace(actual.Message)
            ? T("error", "device_not_responding", "The current programmer device did not respond.")
            : actual.Message;
    }

    private static bool ExceptionRefersToSerialPort(Exception exception, string portName)
    {
        return string.Equals(exception.Source, "System.IO.Ports", StringComparison.OrdinalIgnoreCase) ||
               exception.Message.Contains(portName, StringComparison.OrdinalIgnoreCase);
    }

    private string GetFriendlyUiFailureMessage(Exception ex) =>
        GetFriendlyScanFailureMessage(ex, GetSelectedPortName());

    private bool EnsureSelectedPortAvailableForScan(ref string? portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return false;
        }

        if (IsPortCurrentlyPresent(portName))
        {
            return true;
        }

        string previousPortName = portName;
        AppendLog(Tf(
            "log",
            "selected_port_missing_refresh",
            "The previously selected port {0} is no longer present. Refreshing the port list.",
            previousPortName));

        RefreshPorts(allowFallbackSelection: false, resetAnalysisState: false);
        portName = GetSelectedPortName();
        if (string.IsNullOrWhiteSpace(portName))
        {
            if (comboBoxPorts.Items.Count > 0)
            {
                AppendLog(Tf(
                    "log",
                    "selected_port_requires_manual_reselect",
                    "Port {0} is no longer available. The port list was refreshed, but the client will not automatically switch to another programmer. Please select the target port manually.",
                    previousPortName));
            }
            else
            {
                AppendLog(Tf(
                    "log",
                    "selected_port_missing_after_refresh",
                    "Port {0} is no longer available, and no serial device is currently connected.",
                    previousPortName));
            }

            return false;
        }

        return true;
    }

    private static bool IsPortCurrentlyPresent(string? portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return false;
        }

        if (Ch347DeviceDiscovery.IsCh347Port(portName))
        {
            return Ch347DeviceDiscovery.IsDevicePresent(portName);
        }

        return SerialPort.GetPortNames()
            .Any(name => string.Equals(name, portName, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsCartMissingOrUnresponsiveScanFailure(Exception ex)
    {
        return ExceptionMessageMatches(ex, "error", "read_nor_id_failed", "Failed to read NOR ID.") ||
               ExceptionMessageMatches(ex, "error", "send_cfi_query_failed", "Failed to send CFI Query.") ||
               ExceptionMessageMatches(ex, "error", "read_cfi_failed", "Failed to read CFI data.");
    }

    private bool ExceptionMessageMatches(Exception ex, string section, string key, string fallback)
    {
        return string.Equals(ex.Message, T(section, key, fallback), StringComparison.Ordinal);
    }

    private async Task<ScanReadAttempt> ReadScanResultAsync(string portName, bool analyzeConfiguration = true)
    {
        ProgrammerKind programmerKind = GetRequiredSelectedProgrammerKind();
        BeggarCartMode beggarCartMode = GetSelectedBeggarCartMode();
        BurnProfileMode burnProfileMode = GetSelectedBurnProfileMode();

        return await Task.Run(() =>
        {
            WaterCartScanResult? hardware = null;
            try
            {
                using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
                OpenProgrammerProtocol(protocol, programmerKind, initializeCartPower: true);
                if (protocol.GbLinkBooted && !ConfirmGbLinkInsertion())
                    return new ScanReadAttempt(null, ShellText("已取消插卡。", "Cartridge insertion cancelled."));
                byte[] localIdentifier = [];
                if (programmerKind == ProgrammerKind.WaterLink &&
                    burnProfileMode != BurnProfileMode.ChisFlash10)
                {
                    if (!protocol.TryReadLocalMagicId(out localIdentifier)) localIdentifier = [];
                }
                bool isChwq = WaterDeviceProtocol.IsChwqIdentifier(localIdentifier);
                WaterCartScanResult result;
                if (programmerKind == ProgrammerKind.BeggarLegacy)
                {
                    if (beggarCartMode == BeggarCartMode.Gb)
                    {
                        AppendLog(T(
                            "log",
                            "beggar_scan_mode_gb",
                            "Beggar cart mode is set to GB. Using the GBC/MAX probe."));

                        // The outer Analyze Cart action is intentionally NOR-only.
                        // MIX metadata is read by the dedicated MIX workspace
                        // command after the user selects MIX.
                        if (!WaterCartScanner.TryScanBeggarMaxGbc(protocol, AppendLog, out result, scanContent: analyzeConfiguration))
                        {
                            return new ScanReadAttempt(
                                null,
                                T(
                                    "error",
                                    "beggar_max_probe_failed",
                                    "The GBC/MAX mode probe failed. Please check the cart connection and firmware."));
                        }
                    }
                    else
                    {
                        AppendLog(T(
                            "log",
                            "beggar_scan_mode_gba",
                            "Beggar cart mode is set to GBA. Using the legacy NOR scan."));
                        result = WaterCartScanner.ScanLegacyBeggar(protocol, AppendLog,
                            scanContent: analyzeConfiguration, scanGameHeaders: !analyzeConfiguration,
                            readLocalIdentity: burnProfileMode != BurnProfileMode.ChisFlash10, onNorRead: probe => hardware = probe,
                            beforeBucketScan: probe =>
                            {
                                if (!Requires01GScanSaveBackup(probe, burnProfileMode)) return;
                                Backup01GSaveBeforeScan(protocol);
                                probe.Has01GSaveBackup = true;
                                if (protocol.BankSaveRestore is { } restore) restore.HasScanBackup = true;
                            });
                        isChwq = result.IsChwq;
                        if (result.UsesChm1Layout)
                            result.MenuConfig.Status.ExplicitSaveAreaAddress = Chm1Layout.SaveAreaOffset;
                    }
                }
                else
                {
                    result = WaterCartScanner.Scan(
                        protocol,
                        AppendLog,
                        useWaterLinkMultiNor: burnProfileMode == BurnProfileMode.WaterLinkMultiNor,
                        scanContent: analyzeConfiguration,
                        scanGameHeaders: !analyzeConfiguration && beggarCartMode == BeggarCartMode.Gba,
                        isChwq: isChwq,
                        standardWaterLinkId: WaterDeviceProtocol.GetStandardWaterLinkId(localIdentifier),
                        onNorRead: probe => hardware = probe);
                }

                result.IsChwq = isChwq;
                hardware = result;
                if (result.StandardWaterLinkId is string boardId) AppendLog(StandardWaterLinkName(boardId));
                if (isChwq) AppendLog(T("log", "chwq_detected", "CHWQ: Chimera cartridge identified."));

                // CHDR 的 SPI 槽和菜单不使用旧水线的存档选择表或背景布局。
                if (result.IsChdrDetected) return new ScanReadAttempt(result, string.Empty);

                if (!result.IsVfhram && !result.IsOfficialMaskRomDetected && analyzeConfiguration && burnProfileMode is (BurnProfileMode.Mbc5EightMiB or BurnProfileMode.GbcSixteenInOne))
                {
                    int fixedCapacity = burnProfileMode == BurnProfileMode.GbcSixteenInOne ? 0x2000000 : 0x800000;
                    if (result.IsBeggarMaxGbcMode && result.Geometry.DeviceSizeBytes == fixedCapacity)
                        result.Mbc5FixedSlotRomImage = ReadMbc5ImageFromDevice(protocol, fixedCapacity);
                }
                else if (!result.IsVfhram && !result.IsOfficialMaskRomDetected && analyzeConfiguration && !IsSingleGameOnlyGbaScan(result) && (!result.IsBeggarMaxGbcMode || IsBeggarMaxMode(burnProfileMode)) && !result.IsFcMbcxContent && !result.IsMdMbcxContent)
                {
                    PopulateSavePresenceForScan(protocol, result, programmerKind);
                    PopulateMenuBackgroundPreviewForScan(protocol, result, programmerKind);
                }
                return new ScanReadAttempt(result, string.Empty);
            }
            // 存档备份或恢复失败时，不能退回只含 NOR 信息的成功结果。
            catch (Exception ex) when (ex is GbaSaveRestoreException or ScanSaveBackupException or LegacySramRestoreException)
            {
                legacyCoverWindow.Invalidate(cancelActiveCover: false);
                return new ScanReadAttempt(null, ex.Message);
            }
            catch (Exception ex)
            {
                legacyCoverWindow.Invalidate(cancelActiveCover: false);
                if (hardware?.HasNorId == true && serialPorts.GetValueOrDefault(portName)?.Module is not GbLinkProgrammer)
                {
                    AppendLog(GetFriendlyScanFailureMessage(ex, portName));
                    return new ScanReadAttempt(hardware, string.Empty);
                }
                return new ScanReadAttempt(null, GetFriendlyScanFailureMessage(ex, portName));
            }
        });
    }

    private bool ConfirmGbLinkInsertion()
    {
        if (InvokeRequired) return (bool)Invoke(new Func<bool>(ConfirmGbLinkInsertion));
        return MessageBox.Show(this, ShellText(
            "Cart Doctor 已启动。保持 GBA 开机，插入 GBA 卡带后点击“确定”开始分析。",
            "Cart Doctor is running. Keep the GBA on, insert the GBA cartridge and click OK to analyze it."),
            "GB-Link", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
    }

    internal static bool Requires01GScanSaveBackup(WaterCartScanResult probe, BurnProfileMode profile)
    {
        if (probe.IsSuperChis) return false;
        if (probe.IsChwq || probe.StandardWaterLinkId is not null) return false;
        if (probe.NoCartridgeDetected || (!probe.HasNorId && !probe.IsChm1 && probe.Geometry.DeviceSizeBytes <= 0))
            return false;
        if (WaterCartScanner.IsGba01GNor(probe.NorId)) return true;
        if (probe.Geometry.DeviceSizeBytes > 0 && !probe.Geometry.IsCfiWindowBlank)
            return probe.Geometry.DeviceSizeBytes == 0x08000000;
        if (probe.Geometry.IsS70Gl02GsDualDie || WaterCartScanner.ClassifyGbaNor(probe.NorId) != GbaNorCategory.Unknown)
            return false;
        // 容量未读到时，按已识别的碎片卡或用户选择的需扫描前备份 SRAM 卡型保留存档。
        return probe.IsChm1 || FindCartridge(profile)?.BackupSramBeforeScan == true;
    }

    private void Backup01GSaveBeforeScan(WaterDeviceProtocol protocol)
    {
        AppendLog(ShellText("分桶扫描前备份 1.0G 存档芯片（128 KiB）…", "Backing up the 1.0G save chip (128 KiB) before scanning ROM buckets…"));
        string path;
        try
        {
            byte[] save = ReadBeggarChipSave(protocol, 0x20000);
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChisFlashWaterClient", "GBA-01G-Save-Backups");
            Directory.CreateDirectory(folder);
            string name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{SanitizeSaveFileName(protocol.PortName)}-{Guid.NewGuid():N}";
            path = Path.Combine(folder, name + ".sav");
            string temp = Path.Combine(folder, name + ".tmp");
            try
            {
                File.WriteAllBytes(temp, save);
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex)
        {
            throw new ScanSaveBackupException(
                ShellText("1.0G 存档备份失败，已停止分桶扫描。", "The 1.0G save backup failed. ROM bucket scanning was stopped.") + " " + ex.Message, ex);
        }
        AppendLog(ShellText("1.0G 存档备份已保存到 ", "1.0G save backup saved to ") + path);
    }

    private void PopulateMenuBackgroundPreviewForScan(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        result.MenuBackgroundBitmapData = [];
        result.MenuBackgroundPaletteData = [];
        result.IsUniversalGbaMenuDetected = false;
        result.IsSimplifiedNsGbaMenuDetected = false;
        result.GbaMenuFirstScreenPreview = new GbaMenuFirstScreenPreviewInfo();

        if (result.NoCartridgeDetected || !result.MenuConfig.IsDetected)
        {
            return;
        }

        int menuAreaLength = result.MenuConfig.Status.ItemListAddress;
        if (menuAreaLength <= 0 || menuAreaLength > WaterCartScanner.BucketSizeBytes)
        {
            return;
        }

        byte[] currentMenuArea;
        try
        {
            currentMenuArea = ReadRomRangeFromDevice(protocol, programmerKind, 0, menuAreaLength);
        }
        catch
        {
            return;
        }

        result.IsUniversalGbaMenuDetected = GbaMenuRomService.SupportsCovers(currentMenuArea);
        result.IsSimplifiedNsGbaMenuDetected = GbaMenuRomService.HasSimplifiedNsMenuSignature(currentMenuArea);

        result.GbaMenuFirstScreenPreview = GbaMenuFirstScreenPreviewCodec.Decode(
            currentMenuArea,
            result.MenuConfig.Items);
        if (programmerKind == ProgrammerKind.BeggarLegacy)
            legacyCoverWindow.Finish(protocol, result);

        if (!TryResolveMenuBackgroundRegion(currentMenuArea, UsesWlMode(result), out int backgroundOffset))
        {
            return;
        }

        const int bitmapLength = BackgroundImageEncoder.Width * BackgroundImageEncoder.Height;
        const int paletteLength = 0x200;
        if (backgroundOffset < 0 ||
            backgroundOffset + bitmapLength + paletteLength > currentMenuArea.Length)
        {
            return;
        }

        result.MenuBackgroundBitmapData = currentMenuArea.AsSpan(backgroundOffset, bitmapLength).ToArray();
        result.MenuBackgroundPaletteData = currentMenuArea.AsSpan(backgroundOffset + bitmapLength, paletteLength).ToArray();
    }

    private void PopulateSavePresenceForScan(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        if (programmerKind == ProgrammerKind.WaterLink)
        {
            (Dictionary<int, bool> waterLinkPresence, Dictionary<int, string> waterLinkStatusText) =
                ReadWaterLinkSavePresence(protocol, result);
            result.WaterLinkSaveDataByEntrySlot = waterLinkPresence;
            result.WaterLinkSaveStatusTextByEntrySlot = waterLinkStatusText;
            return;
        }

        if (programmerKind != ProgrammerKind.BeggarLegacy)
        {
            return;
        }

        if (result.IsBeggarMaxGbcMode)
        {
            (Dictionary<int, bool> maxPresence, Dictionary<int, string> maxStatusText) =
                ReadBeggarMaxSavePresence(protocol, result);
            result.LegacySaveDataByEntrySlot = maxPresence;
            result.LegacySaveStatusTextByEntrySlot = maxStatusText;
            return;
        }

        BurnProfileMode detectedMode = GetDetectedBurnProfileMode(
            result,
            programmerKind,
            GetDefaultBurnProfileMode(programmerKind));

        if (UsesBatterylessPatch(detectedMode))
        {
            result.BatterylessSaveDataByEntrySlot = ReadBatterylessSavePresence(protocol, result, programmerKind);
            return;
        }

        (Dictionary<int, bool> legacyPresence, Dictionary<int, string> legacyStatusText) =
            ReadLegacyMenuSavePresence(protocol, result, programmerKind);
        result.LegacySaveDataByEntrySlot = legacyPresence;
        result.LegacySaveStatusTextByEntrySlot = legacyStatusText;
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) ReadWaterLinkSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result)
    {
        if (!TryReadWaterLinkSelectorState(protocol, out byte[] bank0CopySelect, out byte[] bank1CopySelect))
        {
            return ([], []);
        }

        return BuildWaterLinkSaveStateFromSelectors(protocol, result, bank0CopySelect, bank1CopySelect);
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) BuildWaterLinkSaveStateFromSelectors(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        byte[] bank0CopySelect,
        byte[] bank1CopySelect)
    {
        Dictionary<int, bool> map = [];
        Dictionary<int, string> textMap = [];

        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot >= 0))
        {
            string occupancyText = ReadWaterLinkSelectedSaveOccupancyText(
                protocol,
                entry.EntrySlot,
                bank0CopySelect,
                bank1CopySelect,
                out bool activeSaveHasData);
            if (!string.IsNullOrWhiteSpace(occupancyText))
            {
                textMap[entry.EntrySlot] = occupancyText;
            }

            map[entry.EntrySlot] = activeSaveHasData;
        }

        return (map, textMap);
    }

    private string ReadWaterLinkSelectedSaveOccupancyText(
        WaterDeviceProtocol protocol,
        int entrySlot,
        byte[] bank0CopySelect,
        byte[] bank1CopySelect,
        out bool hasAnyData)
    {
        hasAnyData = false;
        if (entrySlot < 0 || entrySlot >= WaterSaveSlotSummaryInfo.SlotCount)
        {
            return string.Empty;
        }

        if (!TryReadWaterLinkSelectedSaveImage(
                protocol,
                entrySlot,
                bank0CopySelect,
                bank1CopySelect,
                out byte[] saveData,
                out uint bank0Address,
                out uint bank1Address))
        {
            AppendLog(Tf(
                "log",
                "wl_save_distribution_direct_read_failed",
                "WL save distribution direct SPI read failed: slot #{0:000}, bank0=0x{1:X6}, bank1=0x{2:X6}.",
                entrySlot + 1,
                bank0Address,
                bank1Address));
            return string.Empty;
        }

        return BuildLocalSaveOccupancyText(0x20000, saveData, out hasAnyData);
    }

    private bool TryReadWaterLinkSelectedSaveImage(
        WaterDeviceProtocol protocol,
        int entrySlot,
        byte[] bank0CopySelect,
        byte[] bank1CopySelect,
        out byte[] saveData,
        out uint bank0Address,
        out uint bank1Address)
    {
        saveData = new byte[0x20000];
        uint slotBaseAddress = GetWaterLinkSaveSlotBaseAddress(entrySlot);
        bool bank0SelectB = entrySlot < bank0CopySelect.Length && bank0CopySelect[entrySlot] != 0;
        bool bank1SelectB = entrySlot < bank1CopySelect.Length && bank1CopySelect[entrySlot] != 0;
        bank0Address = slotBaseAddress + (bank0SelectB ? 0x10000u : 0x00000u);
        bank1Address = slotBaseAddress + (bank1SelectB ? 0x30000u : 0x20000u);

        byte[] bank0 = new byte[0x10000];
        byte[] bank1 = new byte[0x10000];
        if (!protocol.TryReadSpiFlashRange(bank0Address, bank0, 4096) ||
            !protocol.TryReadSpiFlashRange(bank1Address, bank1, 4096))
        {
            return false;
        }

        Buffer.BlockCopy(bank0, 0, saveData, 0, bank0.Length);
        Buffer.BlockCopy(bank1, 0, saveData, bank0.Length, bank1.Length);
        return true;
    }

    private bool TryReadWaterLinkSelectorState(
        WaterDeviceProtocol protocol,
        out byte[] bank0CopySelect,
        out byte[] bank1CopySelect)
    {
        bank0CopySelect = new byte[WaterSaveSlotSummaryInfo.SlotCount];
        bank1CopySelect = new byte[WaterSaveSlotSummaryInfo.SlotCount];
        byte[] journalBytes = new byte[0x30000];
        if (!protocol.TryReadSpiFlashRange(0x010000u, journalBytes, 4096))
        {
            AppendLog(T("log", "wl_selector_journal_direct_read_failed", "WL selector journal direct SPI read failed."));
            return false;
        }

        for (int offset = 0; offset + 16 <= journalBytes.Length; offset += 16)
        {
            uint word0 = BitConverter.ToUInt32(journalBytes, offset);
            uint word1 = BitConverter.ToUInt32(journalBytes, offset + 4);
            uint word2 = BitConverter.ToUInt32(journalBytes, offset + 8);
            uint word3 = BitConverter.ToUInt32(journalBytes, offset + 12);

            if (word0 == 0xFFFFFFFFu &&
                word1 == 0xFFFFFFFFu &&
                word2 == 0xFFFFFFFFu &&
                word3 == 0xFFFFFFFFu)
            {
                break;
            }

            if (word0 != 0x534A4E31u ||
                word2 != ~word1 ||
                (word1 & ~0x3FFu) != 0u)
            {
                continue;
            }

            int slot = (int)(word1 & 0xFFu);
            if (slot < 0 || slot >= WaterSaveSlotSummaryInfo.SlotCount)
            {
                continue;
            }

            bank0CopySelect[slot] = (byte)((word1 >> 8) & 0x1u);
            bank1CopySelect[slot] = (byte)((word1 >> 9) & 0x1u);
        }

        return true;
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) ReadLegacyMenuSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        Dictionary<int, bool> map = [];
        Dictionary<int, string> textMap = [];
        if (!result.MenuConfig.IsDetected)
        {
            return (map, textMap);
        }

        int sectorSize = result.MenuConfig.Status.SectorSize > 0
            ? result.MenuConfig.Status.SectorSize
            : result.Geometry.SectorSizeBytes;
        if (sectorSize <= 0)
        {
            return (map, textMap);
        }

        uint saveAreaBase = (uint)result.MenuConfig.Status.SaveAreaAddress;
        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot >= 0))
        {
            bool hasData = false;
            if (entry.SaveType is > 0 && entry.SaveIndex.HasValue)
            {
                uint saveAddress = saveAreaBase + (uint)(entry.SaveIndex.Value * sectorSize);
                string occupancyText = ReadSaveOccupancyText(protocol, programmerKind, saveAddress, sectorSize, out hasData);
                if (!string.IsNullOrWhiteSpace(occupancyText))
                {
                    textMap[entry.EntrySlot] = occupancyText;
                }
            }

            map[entry.EntrySlot] = hasData;
        }

        return (map, textMap);
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) ReadBeggarMaxSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result)
    {
        Dictionary<int, bool> map = [];
        Dictionary<int, string> textMap = [];

        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot is >= 0))
        {
            int saveLength = entry.SaveLengthBytes;
            if (saveLength <= 0)
            {
                map[entry.EntrySlot] = false;
                continue;
            }

            if (!TryReadBeggarMaxSaveOccupancy(protocol, entry, saveLength, out bool hasData, out string occupancyText))
            {
                map[entry.EntrySlot] = false;
                continue;
            }

            map[entry.EntrySlot] = hasData;
            if (!string.IsNullOrWhiteSpace(occupancyText))
            {
                textMap[entry.EntrySlot] = occupancyText;
            }
        }

        return (map, textMap);
    }

    private Dictionary<int, bool> ReadBatterylessSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        Dictionary<int, bool> map = [];
        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot >= 0))
        {
            bool hasData = false;
            if (TryLocateBatterylessSaveRegion(
                protocol,
                programmerKind,
                entry,
                result.Geometry.DeviceSizeBytes,
                out uint saveAddress,
                out int saveLength))
            {
                result.BatterylessSaveSizeByEntrySlot[entry.EntrySlot] = saveLength;
                if (TryIsRomRangeAllFf(protocol, programmerKind, saveAddress, saveLength, out bool isAllFf))
                {
                    hasData = !isAllFf;
                }
            }

            map[entry.EntrySlot] = hasData;
        }

        return map;
    }

    private bool TryLocateBatterylessSaveRegion(
        WaterDeviceProtocol protocol, ProgrammerKind programmerKind, WaterCartEntry entry,
        int deviceSizeBytes, out uint saveAddress, out int saveLength) =>
        TryLocateBatterylessSaveRegion(entry, deviceSizeBytes,
            (address, buffer) => TryReadRomRangeForProgrammer(protocol, programmerKind, address, buffer, Timeout.Infinite),
            out saveAddress, out saveLength);

    private static bool TryLocateBatterylessSaveRegion(
        WaterCartEntry entry, int deviceSizeBytes, Func<uint, byte[], bool> readPhysical,
        out uint saveAddress, out int saveLength)
    {
        saveAddress = 0;
        saveLength = 0;
        var buckets = entry.PhysicalBuckets;
        uint logicalSize = checked((uint)buckets.Count * WaterCartScanner.BucketSizeBytes);
        bool ReadLogical(uint address, byte[] buffer)
        {
            if ((ulong)address + (uint)buffer.Length > logicalSize) return false;
            for (int offset = 0; offset < buffer.Length;)
            {
                uint logical = address + (uint)offset;
                int bank = (int)(logical / WaterCartScanner.BucketSizeBytes);
                int within = (int)(logical % WaterCartScanner.BucketSizeBytes);
                int count = Math.Min(buffer.Length - offset, WaterCartScanner.BucketSizeBytes - within);
                uint physical = checked((uint)(buckets[bank] * WaterCartScanner.BucketSizeBytes + within));
                if ((ulong)physical + (uint)count > (ulong)deviceSizeBytes) return false;
                byte[] chunk = new byte[count];
                if (!readPhysical(physical, chunk)) return false;
                chunk.CopyTo(buffer, offset);
                offset += count;
            }
            return true;
        }

        byte[] boot = new byte[4];
        if (!ReadLogical(0, boot)) return false;
        uint searchAddress = ((BitConverter.ToUInt32(boot, 0) & 0x00FFFFFFu) + 2u) << 2;
        if (searchAddress >= logicalSize) return false;
        byte[] searchBuffer = new byte[Math.Min(0x2000u, logicalSize - searchAddress)];
        if (!ReadLogical(searchAddress, searchBuffer)) return false;
        byte[] marker = Encoding.ASCII.GetBytes("<3 from Maniac");
        for (int i = 0; i <= searchBuffer.Length - marker.Length - 2; i++)
        {
            if (!searchBuffer.AsSpan(i, marker.Length).SequenceEqual(marker)) continue;
            int payloadSize = searchBuffer[i + 0x0E] | (searchBuffer[i + 0x0F] << 8);
            if (payloadSize == 0) payloadSize = 0x414;
            uint offset = searchAddress + (uint)i + 0x10u;
            if (offset < payloadSize) continue;
            byte[] header = new byte[12];
            if (!ReadLogical(offset - (uint)payloadSize, header)) return false;
            int detectedSize = BitConverter.ToInt32(header, 8);
            // Existing payloads keep the save in one aligned NOR sector.
            if (detectedSize <= 0 || (ulong)offset + (uint)detectedSize > logicalSize ||
                offset % WaterCartScanner.BucketSizeBytes + detectedSize > WaterCartScanner.BucketSizeBytes) return false;
            saveAddress = checked((uint)buckets[(int)(offset / WaterCartScanner.BucketSizeBytes)] * WaterCartScanner.BucketSizeBytes
                + offset % WaterCartScanner.BucketSizeBytes);
            saveLength = detectedSize;
            return true;
        }
        return false;
    }

    private bool TryIsRomRangeAllFf(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount,
        out bool isAllFf)
    {
        isAllFf = false;
        int selectedBucket = -1;
        byte[] buffer = new byte[Math.Min(4096, Math.Max(1, byteCount))];

        for (int offset = 0; offset < byteCount; offset += buffer.Length)
        {
            int readLength = Math.Min(buffer.Length, byteCount - offset);
            byte[] chunk = readLength == buffer.Length ? buffer : new byte[readLength];
            if (!ReadRomRangeWithSelectedBucket(protocol, programmerKind, startAddress + (uint)offset, chunk, ref selectedBucket))
            {
                return false;
            }

            for (int i = 0; i < readLength; i++)
            {
                if (chunk[i] != 0xFF)
                {
                    isAllFf = false;
                    return true;
                }
            }
        }

        isAllFf = true;
        return true;
    }

    private bool TryReadBeggarMaxSaveOccupancy(
        WaterDeviceProtocol protocol,
        WaterCartEntry entry,
        int saveLengthBytes,
        out bool hasAnyData,
        out string occupancyText)
    {
        hasAnyData = false;
        occupancyText = string.Empty;

        if (saveLengthBytes <= 0)
        {
            return false;
        }

        if (!TryReadBeggarMaxRamImage(protocol, entry, saveLengthBytes, out byte[] saveData))
        {
            return false;
        }

        occupancyText = BuildBeggarMaxSaveOccupancyText(entry, saveLengthBytes, saveData, out hasAnyData);
        return true;
    }

    private bool TryReadBeggarMaxRamImage(
        WaterDeviceProtocol protocol,
        WaterCartEntry entry,
        int saveLengthBytes,
        out byte[] saveData)
    {
        saveData = [];
        int[] ramBankSequence = ResolveBeggarMaxPhysicalBanks(entry, saveLengthBytes);
        if (ramBankSequence.Length == 0)
        {
            return false;
        }

        if (!TrySetBeggarMaxRamEnabled(protocol, true))
        {
            return false;
        }

        try
        {
            byte[] buffer = new byte[saveLengthBytes];
            int readOffset = 0;
            int currentBank = -1;
            while (readOffset < saveLengthBytes)
            {
                int absoluteAddress = readOffset;
                int sequenceIndex = absoluteAddress >> 13;
                int bankOffset = absoluteAddress & 0x1FFF;
                int readLength = Math.Min(4096, saveLengthBytes - readOffset);
                readLength = Math.Min(readLength, 0x2000 - bankOffset);
                int ramBank = ramBankSequence[sequenceIndex];

                if (ramBank != currentBank)
                {
                    currentBank = ramBank;
                    if (!TrySwitchBeggarMaxRamBank(protocol, ramBank))
                    {
                        return false;
                    }
                }

                byte[] chunk = new byte[readLength];
                if (!protocol.TryReadGbc((uint)(0xA000 + bankOffset), chunk))
                {
                    return false;
                }

                Buffer.BlockCopy(chunk, 0, buffer, readOffset, readLength);
                readOffset += readLength;
            }

            saveData = buffer;
            return true;
        }
        finally
        {
            TrySetBeggarMaxRamEnabled(protocol, false);
        }
    }

    private static bool TrySetBeggarMaxRamEnabled(WaterDeviceProtocol protocol, bool enabled)
    {
        byte value = enabled ? (byte)0x0A : (byte)0x00;
        return protocol.TryWriteGbc(0x0000, [value]);
    }

    private static bool TrySwitchBeggarMaxRamBank(WaterDeviceProtocol protocol, int bank)
    {
        return protocol.TryWriteGbc(0x4000, [(byte)(bank & 0xFF)]);
    }

    private bool TryIsRomRangeEmptyForSaveStatus(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount,
        ref int selectedBucket,
        out bool isEmpty)
    {
        isEmpty = false;
        byte[] buffer = new byte[Math.Min(4096, Math.Max(1, byteCount))];
        bool allFf = true;
        bool all00 = true;

        for (int offset = 0; offset < byteCount; offset += buffer.Length)
        {
            int readLength = Math.Min(buffer.Length, byteCount - offset);
            byte[] chunk = readLength == buffer.Length ? buffer : new byte[readLength];
            if (!ReadRomRangeWithSelectedBucket(protocol, programmerKind, startAddress + (uint)offset, chunk, ref selectedBucket))
            {
                return false;
            }

            for (int i = 0; i < readLength; i++)
            {
                byte value = chunk[i];
                allFf &= value == 0xFF;
                all00 &= value == 0x00;
                if (!allFf && !all00)
                {
                    isEmpty = false;
                    return true;
                }
            }
        }

        isEmpty = allFf || all00;
        return true;
    }

    private static bool IsSaveStatusChunkEmpty(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty)
        {
            return true;
        }

        bool allFf = true;
        bool all00 = true;
        foreach (byte value in chunk)
        {
            allFf &= value == 0xFF;
            all00 &= value == 0x00;
            if (!allFf && !all00)
            {
                return false;
            }
        }

        return true;
    }

    private string ReadSaveOccupancyText(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount,
        out bool hasAnyData)
    {
        hasAnyData = false;
        if (byteCount <= 0)
        {
            return string.Empty;
        }

        int chunkCount = Math.Max(1, (byteCount + SaveStatusChunkBytes - 1) / SaveStatusChunkBytes);
        bool[] occupiedChunks = new bool[chunkCount];
        int selectedBucket = -1;

        for (int chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            int offset = chunkIndex * SaveStatusChunkBytes;
            int chunkLength = Math.Min(SaveStatusChunkBytes, byteCount - offset);
            if (chunkLength <= 0)
            {
                break;
            }

            if (!TryIsRomRangeEmptyForSaveStatus(protocol, programmerKind, startAddress + (uint)offset, chunkLength, ref selectedBucket, out bool isEmpty))
            {
                hasAnyData = false;
                return string.Empty;
            }

            bool occupied = !isEmpty;
            occupiedChunks[chunkIndex] = occupied;
            hasAnyData |= occupied;
        }

        return FormatSaveOccupancyText(occupiedChunks);
    }

    private static string FormatSaveOccupancyText(IReadOnlyList<bool> occupiedChunks)
    {
        if (occupiedChunks.Count == 0)
        {
            return string.Empty;
        }

        int halfIndex = occupiedChunks.Count / 2;
        StringBuilder builder = new(occupiedChunks.Count * 3);
        for (int i = 0; i < occupiedChunks.Count; i++)
        {
            if (i > 0)
            {
                if (i == halfIndex)
                {
                    builder.Append("　｜　");
                }
                else if (i % 4 == 0)
                {
                    builder.Append('　');
                }
            }

            builder.Append(occupiedChunks[i] ? '●' : '○');
        }

        return builder.ToString();
    }

    private bool TryReadRomRangeForProgrammer(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        byte[] buffer,
        int timeoutMsPerChunk = Timeout.Infinite,
        Action<int>? onRead = null)
    {
        int selectedBucket = -1;
        return ReadRomRangeWithSelectedBucket(protocol, programmerKind, startAddress, buffer, ref selectedBucket, timeoutMsPerChunk, onRead);
    }

    private bool ReadRomRangeWithSelectedBucket(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        byte[] buffer,
        ref int selectedBucket,
        int timeoutMsPerChunk = Timeout.Infinite,
        Action<int>? onRead = null,
        CancellationToken cancellationToken = default)
    {
        if (programmerKind != ProgrammerKind.BeggarLegacy)
        {
            return protocol.TryReadRomRange(startAddress, buffer, 4096, timeoutMsPerChunk, onRead);
        }

        const int LegacyBeggarReadChunkBytes = 4096;
        bool directLinear = (long)startAddress + buffer.Length <= ChisFlash10Image.CapacityBytes &&
            RomRangeReader.UsesDirectLinearGbaAddressing(currentScanResult, IsGbaSingleProfile(GetSelectedBurnProfileMode()));
        int written = 0;
        while (written < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint absoluteAddress = startAddress + (uint)written;
            uint readAddress;
            int readLength;
            if (directLinear)
            {
                readAddress = absoluteAddress;
                readLength = buffer.Length - written;
            }
            else
            {
                int bucket = (int)(absoluteAddress / WaterCartScanner.BucketSizeBytes);
                int bucketOffset = (int)(absoluteAddress % WaterCartScanner.BucketSizeBytes);
                readLength = Math.Min(buffer.Length - written, WaterCartScanner.BucketSizeBytes - bucketOffset);
                if (!TrySelectLegacyBeggarBucket(protocol, bucket, ref selectedBucket, timeoutMsPerChunk))
                    return false;
                readAddress = (uint)bucketOffset;
            }

            if (protocol.GbLinkGba is { } link && (readAddress & 255) == 0 && readLength >= 256)
            {
                readLength &= ~255;
                link.DumpRange(readAddress, buffer.AsSpan(written, readLength), cancellationToken);
                written += readLength;
                onRead?.Invoke(readLength);
                continue;
            }
            readLength = Math.Min(readLength, LegacyBeggarReadChunkBytes);
            byte[] chunk = new byte[readLength];
            if (!protocol.TryReadRom(readAddress, chunk, timeoutMsPerChunk))
            {
                return false;
            }

            Buffer.BlockCopy(chunk, 0, buffer, written, readLength);
            written += readLength;
            onRead?.Invoke(readLength);
        }

        return true;
    }

    private static bool TrySelectLegacyBeggarBucket(
        WaterDeviceProtocol protocol, int bucket, ref int selectedBucket, int timeoutMs = Timeout.Infinite)
    {
        if (bucket == selectedBucket) return true;
        selectedBucket = -1;
        if (!TrySwitchLegacyBeggarBucketLocal(protocol, bucket, timeoutMs)) return false;
        selectedBucket = bucket;
        return true;
    }

    private static bool TrySwitchLegacyBeggarBucketLocal(WaterDeviceProtocol protocol, int bucket, int timeoutMs)
    {
        if (bucket < 0)
        {
            return false;
        }

        return protocol.SelectLegacyRomBucket(bucket, timeoutMs);
    }

    private void AddSerialPortEntry(string portName, string pnpDeviceId, string? productName = null,
        DateTime? usbLastArrival = null, ProgrammerModule? identifiedModule = null, string? systemName = null,
        string? firmwareVersion = null)
    {
        if (string.IsNullOrWhiteSpace(portName))
            return;

        var module = identifiedModule ?? ProgrammerModules.Resolve(pnpDeviceId, productName);
        var entry = new SerialPortEntry(portName, pnpDeviceId, module, usbLastArrival, systemName)
            { FirmwareVersion = firmwareVersion };
        if (serialPorts.TryAdd(portName, entry))
            comboBoxPorts.Items.Add(entry);
    }

    private bool TrySelectSerialPortByName(string? portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return false;
        }

        for (int i = 0; i < comboBoxPorts.Items.Count; i++)
        {
            if (comboBoxPorts.Items[i] is SerialPortEntry item &&
                string.Equals(item.PortName, portName, StringComparison.OrdinalIgnoreCase))
            {
                comboBoxPorts.SelectedIndex = i;
                return true;
            }
        }

        return false;
    }

    private void SelectPreferredProgrammer(string preferredPort)
    {
        var selected = serialPorts.Values
            .Where(entry => entry.Kind != ProgrammerKind.Unknown)
            .OrderByDescending(entry => string.Equals(entry.PortName, preferredPort, StringComparison.OrdinalIgnoreCase))
            .ThenBy(entry => Ch340Programmer.MatchesUsbId(entry.PnpDeviceId))
            .ThenByDescending(entry => entry.UsbLastArrival)
            .ThenBy(entry => int.TryParse(entry.PortName.AsSpan(3), out int number) ? number : int.MaxValue)
            .FirstOrDefault();
        if (selected is null) comboBoxPorts.SelectedIndex = -1;
        else TrySelectSerialPortByName(selected.PortName);
    }

    private SerialPortEntry? GetSelectedSerialPort() =>
        comboBoxPorts.SelectedItem is SerialPortEntry item && serialPorts.TryGetValue(item.PortName, out var entry)
            ? entry
            : null;

    private string? GetSelectedPortName() => GetSelectedSerialPort()?.PortName;

    private ProgrammerKind? GetSelectedProgrammerKind() => GetSelectedSerialPort()?.Kind;

    // 卡带操作共用兼容路径，GBFlash 通过独立的 LK 传输连接。
    private static bool IsBeggarCompatibleProgrammer(ProgrammerKind? kind) =>
        kind == ProgrammerKind.BeggarLegacy;

    private bool IsBeggarCompatibleSelectedProgrammer() =>
        IsBeggarCompatibleProgrammer(GetSelectedProgrammerKind());

    private string GetSelectedProgrammerDisplayName()
    {
        var entry = GetSelectedSerialPort();
        return entry?.Module?.LogName(entry.PnpDeviceId) ?? T("value", "programmer_unknown", "Unknown");
    }

    private void RefreshBurnProfileModeOptions(BurnProfileMode preferredMode)
    {
        ProgrammerKind? programmerKind = GetSelectedProgrammerKind();
        BurnProfileMode defaultMode = GetDefaultBurnProfileMode(programmerKind);
        BeggarCartMode beggarCartMode = GetSelectedBeggarCartMode();

        burnProfileModeOptions = beggarCartMode == BeggarCartMode.Gb && HasActiveScanResult() && currentScanResult?.IsVfhram == true
            ? [new(GetBurnProfileModeDisplayName(BurnProfileMode.Vfhram), BurnProfileMode.Vfhram)]
            : programmerKind != ProgrammerKind.WaterLink && beggarCartMode == BeggarCartMode.Gb
            ? GetGbcProfileModes().Select(mode => new BurnProfileModeOption(GetBurnProfileModeDisplayName(mode), mode)).ToList()
            :
            [
                new BurnProfileModeOption(GetBurnProfileModeDisplayName(BurnProfileMode.WaterLinkSram), BurnProfileMode.WaterLinkSram),
                new BurnProfileModeOption(GetBurnProfileModeDisplayName(BurnProfileMode.WaterLinkMultiNor), BurnProfileMode.WaterLinkMultiNor),
                new BurnProfileModeOption(GetBurnProfileModeDisplayName(BurnProfileMode.Chm1), BurnProfileMode.Chm1),
                new BurnProfileModeOption(GetBurnProfileModeDisplayName(BurnProfileMode.Chm1NoBattery), BurnProfileMode.Chm1NoBattery),
                new BurnProfileModeOption(GetBurnProfileModeDisplayName(BurnProfileMode.BeggarNoBattery), BurnProfileMode.BeggarNoBattery),
                new BurnProfileModeOption(GetBurnProfileModeDisplayName(BurnProfileMode.BeggarFram), BurnProfileMode.BeggarFram),
            ];

        burnProfileModeSelectionInitialized = false;
        BurnProfileModeOption? analysisPrompt = null;
        if (beggarCartMode == BeggarCartMode.Gba)
        {
            burnProfileModeOptions.AddRange(GetGbaSingleProfileOptions());
            if (HasManualGbaProfile())
                preferredMode = manualGbaBurnProfile!.Value.Mode;
            else if (!HasActiveScanResult() || currentScanResult?.NoCartridgeDetected == true)
            {
                analysisPrompt = new BurnProfileModeOption(WorkspaceUnlocked
                        ? ShellText("请选择卡带类型", "Select cartridge type")
                        : T("ui", "analyze_cart_first", "Please analyze the cartridge"), defaultMode);
            }
        }
        comboBoxBurnProfileMode.DataSource = null;
        BindBurnProfileOptions(analysisPrompt);
        comboBoxBurnProfileMode.SelectedItem = analysisPrompt
            ?? burnProfileModeOptions.FirstOrDefault(option => option.Mode == preferredMode)
            ?? burnProfileModeOptions.FirstOrDefault(option => option.Mode == defaultMode)
            ?? burnProfileModeOptions.FirstOrDefault();
        burnProfileModeSelectionInitialized = true;
        comboBoxBurnProfileMode.Enabled = !isBusy && burnProfileModeOptions.Count > 0;
        if (IsMbc5FixedSlotMode()) RefreshMbc5Grid();
        else if (mbc5ActiveProfile is not null)
        {
            HandleMbc5ProfileSelection();
            RefreshWorkspaceGrid();
        }
        ApplyGbcProfileWorkspace();
        ApplyChisFlash10Workspace();
        RefreshMenuButtonForProfile(isBusy);
    }

    private void AdjustConnectionDropDownWidth(ComboBox selector)
    {
        int width = selector.Width;

        foreach (object item in selector.Items)
        {
            string text = selector.GetItemText(item) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            int itemWidth = TextRenderer.MeasureText(text, selector.Font).Width
                + SystemInformation.VerticalScrollBarWidth
                + 12;
            if (itemWidth > width)
            {
                width = itemWidth;
            }
        }

        int maxWidth = Screen.FromControl(selector).WorkingArea.Width - 40;
        if (maxWidth < selector.Width)
        {
            maxWidth = selector.Width;
        }

        selector.DropDownWidth = Math.Min(width, maxWidth);
    }

    private BurnProfileMode? GetUnknownBeggarGbaDefaultProfile(WaterCartScanResult result, ProgrammerKind? programmerKind)
    {
        if (programmerKind != ProgrammerKind.BeggarLegacy || GetSelectedBeggarCartMode() != BeggarCartMode.Gba ||
            result.IsChipRecognized || result.NoCartridgeDetected || result.IsBeggarMaxGbcMode || result.IsVfhram || result.IsChm1 || result.IsChwq || result.StandardWaterLinkId is not null ||
            result.Geometry.IsCfiWindowBlank || result.Geometry.DeviceSizeBytes <= 0)
            return null;

        if (GetSelectedSerialPort()?.Module?.UsesGenericGbaProfileFallback == false)
            return null;

        if (result.Geometry.DeviceSizeBytes <= 32 * 1024 * 1024)
            return BurnProfileMode.GbaSingle;

        return result.MenuConfig.IsDetected && !result.MenuConfig.Status.BatteryPresent
            ? BurnProfileMode.BeggarNoBattery
            : BurnProfileMode.BeggarFram;
    }

    private void ApplyScanResult(WaterCartScanResult result, bool appendUpgradeHint = true) =>
        ApplyScanResultCore(result, appendUpgradeHint, isUserAnalysis: false);

    private void ApplyScanResultCore(WaterCartScanResult result, bool appendUpgradeHint, bool isUserAnalysis)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action<WaterCartScanResult, bool, bool>(ApplyScanResultCore), result, appendUpgradeHint, isUserAnalysis);
            return;
        }

        // 主动分析只刷新卡内内容，保留用户已选的本地菜单。
        if (!ReferenceEquals(currentScanResult, result))
        {
            var menu = gbaDraftMenu;
            string menuName = gbaDraftMenuName;
            ResetGbaMenuDraft();
            if (isUserAnalysis && menu is not null)
            {
                gbaDraftMenu = menu;
                gbaDraftMenuName = menuName;
                // 后续分析发现的原单卡不自动加入合卡；写入前给用户导出机会。
            }
            ResetGbcFreeMenuDraft();
        }
        RememberGbcProfileCapacity(result);
        lastScannedPortName = GetSelectedPortName() ?? string.Empty;
        currentScanResult = result;
        ProgrammerKind? programmerKind = GetSelectedProgrammerKind();
        BurnProfileMode preferredMode = GetSelectedBurnProfileMode();
        BurnProfileMode? unknownGbaDefault = GetUnknownBeggarGbaDefaultProfile(result, programmerKind);
        if (unknownGbaDefault is { } defaultMode)
        {
            // 主动分析时给默认值，后续刷新保留手动选择。
            if (isUserAnalysis) preferredMode = defaultMode;
        }
        else
        {
            preferredMode = GetDetectedBurnProfileMode(result, programmerKind, preferredMode);
            if (isUserAnalysis && (preferredMode == BurnProfileMode.GbcUnselected || gbcFreeProfileAutoMatched) &&
                GetSelectedBeggarCartMode() == BeggarCartMode.Gb &&
                IsBeggarCompatibleProgrammer(programmerKind))
            {
                gbcFreeProfileAutoMatched = MatchesGbcFreeMulticart(result);
                preferredMode = gbcFreeProfileAutoMatched ? BurnProfileMode.BeggarMaxSram : BurnProfileMode.GbcUnselected;
            }
        }
        RefreshBurnProfileModeOptions(preferredMode);
        byte[]? mbc5Image = result.Mbc5FixedSlotRomImage ?? result.Mbc5EightMiBRomImage;
        if (IsMbc5FixedSlotMode() && mbc5Image is null)
        {
            // 本次分析没有读到固定槽位时，旧卡布局不能用于存档寻址。
            mbc5LoadedScanImage = null;
            mbc5ScannedSaveLayout = null;
        }
        else if (IsMbc5FixedSlotMode() && mbc5Image is not null && !ReferenceEquals(mbc5LoadedScanImage, mbc5Image))
        {
            try { LoadMbc5ScanImage(mbc5Image); mbc5LoadedScanImage = mbc5Image; }
            catch { currentScanResult = null; lastScannedPortName = string.Empty; throw; }
        }
        if (result.NoCartridgeDetected)
        {
            currentScanResult = null;
            labelNorIdValue.Text = result.RawNorIdHex;
            labelChipNameValue.Text = T("ui", "not_read", "Not Read");
            labelCapacityValue.Text = T("ui", "not_read", "Not Read");
            labelSectorInfoValue.Text = T("ui", "not_read", "Not Read");
            labelRomCountValue.Text = "0";
            labelScanMethodValue.Text = T("ui", "scan_method_nor_only", "NOR 4MiB Header Scan");
            labelMenuConfigValue.Text = T("ui", "not_detected", "Not Detected");
            labelMenuItemCountValue.Text = "0";
            labelMenuTitleValue.Text = T("ui", "not_detected", "Not Detected");
            UpdateMenuBackgroundPreview(null);
            RebuildWorkspaceRows();
            UpdateActionButtons(isBusy);
            return;
        }

        int visibleEntryCount = GetWorkspaceBaseEntries(result).Count();

        labelNorIdValue.Text = result.RawNorIdHex;
        labelChipNameValue.Text = !string.IsNullOrWhiteSpace(result.ChipName)
            ? result.ChipName
            : WaterCartScanner.GetChipName(result.NorId, result.Geometry)
            ?? T("value", "chip_unknown", "Unknown / Needs confirmation");
        labelCapacityValue.Text = BuildCapacityValueText(result);
        labelSectorInfoValue.Text = FormatSectorSummary(result.Geometry);
        labelRomCountValue.Text = visibleEntryCount.ToString(CultureInfo.CurrentCulture);
        labelScanMethodValue.Text = UsesWlMode(result)
            ? T("ui", "scan_method_wl_menu_nor", "WL Mapping + Menu Config + NOR Headers")
            : result.IsBeggarMaxGbcMode
                ? result.Entries.Any(entry => !entry.IsMenu)
                    ? T("ui", "scan_method_gbc_max_headers", "GBC/MAX Flash ID + CFI + MBC5 Header Scan")
                    : T("ui", "scan_method_gbc_max", "GBC/MAX Flash ID + CFI Probe")
            : result.MenuConfig.IsDetected
                ? T("ui", "scan_method_menu_nor", "Menu Config + NOR Headers")
                : T("ui", "scan_method_nor_only", "NOR 4MiB Header Scan");
        labelMenuConfigValue.Text = BuildMenuConfigValue(result);
        labelMenuItemCountValue.Text = result.IsBeggarMaxGbcMode
            ? result.Entries.Count(entry => !entry.IsMenu).ToString(CultureInfo.CurrentCulture)
            : result.MenuConfig.IsDetected
            ? result.MenuConfig.ItemCount.ToString(CultureInfo.CurrentCulture)
            : "0";
        labelMenuTitleValue.Text = BuildMenuTitleValue(result);
        if (result.IsVfhram)
        {
            labelScanMethodValue.Text = "CHVF · VFHRAM";
            labelMenuConfigValue.Text = result.VfhramDirectory is null
                ? ShellText("目录无法解析", "Directory cannot be parsed")
                : ShellText("VFHRAM 双副本映射目录", "VFHRAM dual-copy mapping directory");
            labelMenuItemCountValue.Text = visibleEntryCount.ToString(CultureInfo.CurrentCulture);
        }
        RebuildWorkspaceRows();
        UpdateMenuBackgroundPreview(result);

        if (result.IsNorProbeOnly)
        {
            labelScanMethodValue.Text = GetNorProbeScanMethodText(result);
            labelMenuConfigValue.Text = T("ui", "configuration_not_read", "Configuration not analyzed");
            labelMenuItemCountValue.Text = labelMenuTitleValue.Text = T("ui", "not_read", "Not Read");
            if (!result.HasGbaHeaderScan) labelRomCountValue.Text = T("ui", "not_read", "Not Read");
        }

        if (result.IsWriteProtected && !string.IsNullOrWhiteSpace(result.WriteProtectionReason))
        {
            AppendLog(result.WriteProtectionReason);
        }

        UpdateActionButtons(isBusy);
        if (GetSelectedBeggarCartMode() == BeggarCartMode.Gba && IsSingleGameOnlyGbaScan(result))
        {
            labelScanMethodValue.Text = GbaCardText("single_header_scan", "NOR ID/CFI＋地址0单ROM头", "NOR ID/CFI + single ROM header at 0");
            labelMenuConfigValue.Text = GbaCardText("single_no_config", "单卡，不适用", "Single game; not applicable");
            labelMenuItemCountValue.Text = labelMenuTitleValue.Text = "—";
        }
        if (result.IsNorProbeOnly) labelScanMethodValue.Text = GetNorProbeScanMethodText(result);
        if (!appendUpgradeHint)
        {
            return;
        }

        if (result.IsNorProbeOnly)
        {
            AppendLog(result.HasGbaHeaderScan
                ? GbaCardText("header_scan_configuration_hint", "NOR信息及4MiB游戏头扫描完成。点击“分析卡带”读取所选模式的配置。", "NOR information and 4 MiB headers read. Use Analyze Cart to read the selected mode's configuration.")
                : T("log", "nor_probe_configuration_hint", "NOR information read. Use Analyze Cart to read the selected multicart mode."));
            return;
        }

        if (IsMbc5FixedSlotMode() || result.IsVfhram) return;

        if (IsBeggarCompatibleSelectedProgrammer())
        {
            AppendLog(T(
                "log",
                "beggar_programmer_legacy_hint",
                "Detected the Beggar programmer. This port always uses the Beggar erase-then-write path for NOR writes."));
            AppendLog(T(
                "log",
                "beggar_legacy_only_hint",
                "On the Beggar path, selecting the WaterLink flash-cart target unlocks WL menu and fragmented WL mapping management. If you keep a legacy flash-cart target selected, workspace burns stay on the legacy menu/config path."));
            if (result.IsBeggarMaxGbcMode)
            {
                AppendLog(T(
                    "log",
                    "beggar_max_detected_hint",
                    "MAX detected in GBC mode. The client can rewrite the bundled MAX/MBCX menu and rebuild its index from the current cartridge contents."));

                if (!result.HasBeggarMaxDirectoryHeaders &&
                    result.Geometry.DeviceSizeBytes > 0 &&
                    result.Entries.Any(entry => !entry.IsMenu && entry.RomOffsetBank > 0 && entry.RomBankCount > 0))
                {
                    AppendLog(T(
                        "log",
                        "beggar_max_update_menu_hint",
                        "No valid MBCX directory was detected, but the NOR chip and MAX slot headers were recognized. Use Update Menu to rewrite the bundled MAX menu and rebuild the index from the detected slots."));
                }
            }

            if (result.MenuConfig.IsDetected &&
                !UsesWaterLinkTargetMode(GetSelectedBurnProfileMode()))
            {
                AppendLog(Tf(
                    "log",
                    "beggar_mode_auto_selected",
                    "Legacy menu status indicates battery mode = {0}. The flash-cart mode was auto-selected accordingly.",
                    result.MenuConfig.Status.BatteryPresent
                        ? T("value", "state_on", "On")
                        : T("value", "state_off", "Off")));
            }
        }

        if (SupportsGbaCardMode() && !result.MenuConfig.IsDetected)
        {
            AppendLog(T("log", "gba_menu_config_unrecognized", "No menu directory was recognized. The ROM workspace is editable."));
        }
        else if (result.IsChm1 && NeedsChm1LayoutChange())
        {
            AppendLog(T("log", "chm1_layout_differs", "The cartridge layout differs from the selected mode."));
        }
        else if (result.IsBeggarMaxGbcMode && !result.MenuConfig.IsDetected &&
            result.Games.Any(game => game.IsMenu) && CanUpdateBeggarMaxMenuCurrentScan(out _))
        {
            AppendLog(T("log", "beggar_max_update_menu_hint", "Use Update Menu to rebuild the MAX index from the detected slots."));
        }
        else if (CanRepairLegacyBatterySaveMetadataCurrentScan(out _))
        {
            AppendLog(T(
                "log",
                "legacy_battery_save_repair_hint",
                "Battery/FRAM mode is enabled, but one or more legacy menu entries still use save=NONE. Click 'Repair Menu' to assign save slots to the current entries."));
        }
        else if (UsesSelectedWaterLinkTargetMode() && result.WlMapping.LegacyVersionDetected)
        {
            AppendLog(T(
                "log",
                "wl_mapping_legacy_repair_hint",
                "Detected an old WL mapping format without checksum. The new menu no longer accepts it. Click 'Update Menu' to rebuild the mapping sector."));
        }
        else if (CanUpgradeCurrentScan(out _))
        {
            AppendLog(T("log", "legacy_menu_upgrade_hint", "Legacy menu detected. You can click 'Update Menu'."));
        }
        else if (UsesSelectedWaterLinkTargetMode() && result.MagicMetadataSync.IsApplicable && result.MagicMetadataSync.NeedsRepair)
        {
            AppendLog(Tf(
                "log",
                "magic_metadata_repair_hint",
                "Detected stale or desynced Magic metadata. itemlist-only: {0}, mapping-only: {1}, mismatched slots: {2}, non-sequential mapping slots: {3}. You can click 'Update Menu'.",
                FormatSlotListForHint(result.MagicMetadataSync.MenuOnlySlots),
                FormatSlotListForHint(result.MagicMetadataSync.MappingOnlySlots),
                FormatSlotListForHint(result.MagicMetadataSync.SlotRangeMismatchSlots),
                FormatSlotListForHint(result.MagicMetadataSync.NonSequentialRecordSlots)));
        }
    }

    private string GetNorProbeScanMethodText(WaterCartScanResult result) => result.HasGbaHeaderScan
        ? GbaCardText("nor_headers_probe", "NOR ID/CFI＋4MiB游戏头", "NOR ID/CFI + 4 MiB headers")
        : T("ui", "scan_method_nor_probe", "NOR ID / CFI");

    private string BuildMenuConfigValue(WaterCartScanResult result)
    {
        if (result.IsBeggarMaxGbcMode)
        {
            return T("ui", "menu_config_gbc_slots", "MBC5 Header Slots (Read Only)");
        }

        if (result.MenuConfig.IsDetected)
        {
            return UsesWlMode(result)
                ? Tf(
                    "ui",
                    "menu_config_status_wl",
                    "Status 0x{0:X6} / WL 0x{1:X6}",
                    result.MenuConfig.Status.StatusAddress,
                    result.WlMapping.SourceAddress)
                : Tf(
                    "ui",
                    "menu_config_status_itemlist",
                    "Status 0x{0:X6} / ItemList 0x{1:X6}",
                    result.MenuConfig.Status.StatusAddress,
                    result.MenuConfig.Status.ItemListAddress);
        }

        if (UsesWlMode(result))
        {
            return Tf("ui", "menu_config_only_wl", "WL 0x{0:X6}", result.WlMapping.SourceAddress);
        }

        return T("ui", "not_detected", "Not Detected");
    }

    private string BuildMenuTitleValue(WaterCartScanResult result)
    {
        DetectedNorGameInfo? menuGame = result.Games
            .FirstOrDefault(game => game.IsMenu && game.StartBucket == 0)
            ?? result.Games.FirstOrDefault(game => game.IsMenu);

        if (menuGame is null || string.IsNullOrWhiteSpace(menuGame.Title))
        {
            return T("ui", "not_detected", "Not Detected");
        }

        return menuGame.Title;
    }

    private void DataGridViewRoms_CellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.RowIndex < 0 || e.Button != MouseButtons.Right)
        {
            return;
        }

        dataGridViewRoms.ClearSelection();
        dataGridViewRoms.Rows[e.RowIndex].Selected = true;
        if (e.ColumnIndex >= 0)
        {
            dataGridViewRoms.CurrentCell = dataGridViewRoms.Rows[e.RowIndex].Cells[e.ColumnIndex];
        }
    }

    private void RomContextMenu_Opening(object? sender, CancelEventArgs e)
    {
        UpdateSelectionCommandStates();
    }

    private void UpdateSelectionCommandStates()
    {
        if (IsGbaSingleCardMode()) { UpdateGbaSingleButtons(isBusy); return; }
        if (IsChisFlash10Mode()) { UpdateChisFlash10ActionButtons(isBusy); return; }
        if (IsGbcRawImageMode() || IsGbcProfileUnselected()) { UpdateGbcProfileActionButtons(isBusy); return; }
        if (IsMbc5FixedSlotMode()) { UpdateMbc5ActionButtons(isBusy); return; }
        _ = TryGetSelectedEntry(out WaterCartEntry? selectedEntry);
        bool hasActiveScan = HasActiveScanResult();
        bool scanCapacityInvalid = IsCurrentScanCapacityInvalid();
        bool scanWritable = hasActiveScan && EnsureCurrentScanIsWritable(out _);
        bool canExportRom = false;
        bool canExport = false;
        bool canImport = false;
        bool canClear = false;
        bool canExportChip = false;
        bool canImportChip = false;
        bool canClearChip = false;
        bool canReplace = SupportsGbaCardMode() ? CanReplaceGbaWorkspaceSelection() :
            IsGbcFreeWorkspace() ? CanReplaceGbcFreeSelection() :
            !IsWorkspaceModificationLocked() &&
            selectedEntry is not null &&
            !selectedEntry.IsMenu &&
            (selectedEntry.FoundInMenuConfig || selectedEntry.FoundInWlMapping || selectedEntry.RomOffsetBank >= 0);
        bool canDelete = !IsWorkspaceModificationLocked() &&
            TryGetSelectedEntry(out WaterCartEntry? entry) &&
            entry is not null &&
            entry.CanDelete;

        if (!IsVfhramWorkspace() && selectedEntry is not null &&
            currentScanResult is not null &&
            hasActiveScan &&
            !scanCapacityInvalid &&
            !selectedEntry.IsMenu)
        {
            canExportRom = true;
            ProgrammerKind? programmerKind = GetSelectedProgrammerKind();
            bool hasEntrySave = programmerKind == ProgrammerKind.WaterLink
                ? selectedEntry.EntrySlot is >= 0 and < WaterSaveSlotSummaryInfo.SlotCount
                : HasEntryAccessibleSave(selectedEntry, currentScanResult);
            if (!hasEntrySave)
            {
                canExport = false;
                canImport = false;
                canClear = false;
            }
            else if (currentScanResult.IsBeggarMaxGbcMode)
            {
                canExport = true;
                canImport = scanWritable;
                canClear = scanWritable && !IsGbLinkSingleGbc(selectedEntry, currentScanResult);
            }
            else if (programmerKind == ProgrammerKind.WaterLink)
            {
                canExport = selectedEntry.EntrySlot >= 0;
                canImport = scanWritable && selectedEntry.EntrySlot >= 0;
                canClear = scanWritable && selectedEntry.EntrySlot >= 0;
            }
            else if (programmerKind == ProgrammerKind.BeggarLegacy &&
                     currentScanResult.MenuConfig.IsDetected &&
                     currentScanResult.MenuConfig.Status.BatteryPresent)
            {
                canExport = selectedEntry.SaveType is > 0 && selectedEntry.SaveIndex.HasValue;
                canImport = scanWritable && canExport;
                canClear = scanWritable && canExport;
            }
            else if (programmerKind == ProgrammerKind.BeggarLegacy)
            {
                canExport = true;
                canImport = scanWritable;
                canClear = scanWritable;
            }

            if (IsCurrentChipSaveEntry(selectedEntry))
            {
                canExportChip = hasEntrySave;
                canImportChip = scanWritable && hasEntrySave;
                canClearChip = scanWritable && hasEntrySave;

                if (currentScanResult.MenuConfig.IsDetected && currentScanResult.MenuConfig.Status.BatteryPresent)
                {
                    canClear = false;
                }
            }
        }

        bool saveIdle = !isBusy && !isAnalyzingQueueImports;
        canExport = saveIdle && (canExport || SelectedEmbeddedDCardSave() is not null);
        canImport &= saveIdle;
        canClear &= saveIdle;
        canExportChip &= saveIdle;
        canImportChip &= saveIdle;
        canClearChip &= saveIdle;
        menuItemReplaceRom.Enabled = canReplace;
        menuItemDeleteMapping.Enabled = canDelete;
        menuItemExportRom.Enabled = canExportRom;
        menuItemExportSave.Enabled = canExport;
        menuItemImportSave.Enabled = canImport;
        menuItemClearSave.Enabled = canClear;
        menuItemChipSaveSeparator.Visible = canExportChip || canImportChip;
        menuItemExportChipSaveContext.Visible = canExportChip;
        menuItemImportChipSaveContext.Visible = canImportChip;
        menuItemClearChipSaveContext.Visible = canClearChip;
        menuItemExportChipSaveContext.Enabled = canExportChip;
        menuItemImportChipSaveContext.Enabled = canImportChip;
        menuItemClearChipSaveContext.Enabled = canClearChip;
        menuReplaceSelectedRom.Enabled = canReplace;
        menuDeleteSelectedMapping.Enabled = canDelete;
        menuExportSelectedRom.Enabled = canExportRom;
        menuExportSelectedSave.Enabled = canExport;
        menuImportSelectedSave.Enabled = canImport;
        menuClearSelectedSave.Enabled = canClear;
        menuChipSaveSeparator.Visible = canExportChip || canImportChip || canClearChip;
        menuExportChipSave.Visible = canExportChip;
        menuImportChipSave.Visible = canImportChip;
        menuClearChipSave.Visible = canClearChip;
        menuExportChipSave.Enabled = canExportChip;
        menuImportChipSave.Enabled = canImportChip;
        menuClearChipSave.Enabled = canClearChip;
    }

    private bool TryGetSelectedEntry(out WaterCartEntry? entry)
    {
        entry = null;
        return TryGetSelectedWorkspaceRow(out WorkspaceListRow? row, out _) &&
               (entry = row?.CartEntry) is not null;
    }

    private void comboBoxLanguage_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (!languageSelectionInitialized || comboBoxLanguage.SelectedItem is not ClientUiLanguage selectedLanguage)
        {
            return;
        }

        if (string.Equals(selectedLanguage.Code, language.Code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        LocalizedText.SetCurrent(selectedLanguage);
        ApplyLanguage(selectedLanguage);
    }

    private string FormatSlotListForHint(IEnumerable<int> slots)
    {
        List<int> slotList = slots
            .Distinct()
            .OrderBy(slot => slot)
            .ToList();

        return slotList.Count == 0
            ? T("value", "none", "None")
            : string.Join(", ", slotList.Select(slot => (slot + 1).ToString("000", CultureInfo.InvariantCulture)));
    }
}
