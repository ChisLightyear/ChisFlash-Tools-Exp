using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private string? confirmedPort;
    private string lastProgrammerPort = Services.AppConfigService.LoadLastProgrammerPort();
    private string? analyzedPort;
    private bool WorkspaceUnlocked => HasManualGbaProfile() || analyzedPort is not null && analyzedPort == GetSelectedPortName();
    private bool keepMulticartList;
    private bool analyzingShellCard;

    private string ShellText(string zh, string en) => language.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;

    private void RefreshAndConnectProgrammer()
    {
        RefreshPorts(resetAnalysisState: true);
        if (GetSelectedPortName() is not null) ConnectSelectedProgrammer();
    }

    private void ConnectSelectedProgrammer()
    {
        if (!TryGetSelectedProgrammerKind(out _, out string reason))
        {
            confirmedPort = null;
            labelStatus.Text = reason;
        }
        else if (GetSelectedSerialPort() is { Module: { } module, PortName: var port } entry)
        {
            try
            {
                if (confirmedPort != port && entry.ManualModule is null && !Ch340Programmer.MatchesUsbId(entry.PnpDeviceId))
                    module.ConfirmPort(port);
                confirmedPort = port;
                if (lastProgrammerPort != port)
                {
                    Services.AppConfigService.SaveLastProgrammerPort(port);
                    lastProgrammerPort = port;
                }
            }
            catch (Exception ex)
            {
                confirmedPort = null;
                labelStatus.Text = GetFriendlyScanFailureMessage(ex, port);
                AppendLog(labelStatus.Text);
            }
        }
        RefreshPixelShell(isBusy);
    }

    private void RefreshPixelShell(bool busy)
    {
        if (dataGridViewRoms is null || Disposing || IsDisposed) return;
        bool ready = WorkspaceUnlocked && !analyzingShellCard;
        // 页面沿用选型下拉框的单卡／合卡分组，目录是否存在只影响列表内容。
        bool single = IsGbaSingleProfileSelected() || IsGbcRawImageMode();
        if (!WorkspaceUnlocked) keepMulticartList = false;
        if (ready && burnProfileModeSelectionInitialized && !analyzingShellCard) keepMulticartList = !single;

        if (gbaAddMenuArrow is not null && gbaAddMenuCommand is not null)
        {
            gbaAddMenuArrow.Visible = keepMulticartList &&
                (IsMbc5MaxMode() || IsGbcFreeWorkspace() || SupportsGbaCardMode() && !IsGbaMulticartUnavailable());
            gbaAddMenuArrow.Enabled = !busy && !isAnalyzingQueueImports;
            bool hasMenu = IsMbc5MaxMode() ? ActiveMbc5Layout.HasMenu :
                IsGbcFreeWorkspace() ? HasGbcFreeMenu() : HasGbaListMenu();
            gbaAddMenuArrow.AccessibleName = gbaAddMenuCommand.Text = hasMenu
                ? ShellText("更换菜单…", "Change menu…") : ShellText("添加菜单…", "Add menu…");
        }
        bool canApplyPendingWork = startBurnEnabled && !analyzingShellCard;
        groupBoxList.Enabled = ready || canApplyPendingWork;
        comboBoxLanguage.Enabled = ready && !busy && !isAnalyzingQueueImports;
        comboBoxPorts.Enabled = !busy && !isAnalyzingQueueImports && !analyzingShellCard;
        comboBoxProgrammerType.Enabled = comboBoxPorts.Enabled && GetSelectedPortName() is not null;
        panelProgrammerModeHost.Enabled = !busy && !isAnalyzingQueueImports && !analyzingShellCard;
        menuDevice.Enabled = ready;
        menuCartridge.Enabled &= ready;
        menuRom.Enabled = (menuRom.Enabled && ready) || canApplyPendingWork;
        menuSave.Enabled &= ready;
        dataGridViewRoms.BackgroundColor = ready ? SystemColors.Window : SystemColors.ControlDark;
        buttonScan.Enabled = buttonRefreshPorts.Enabled = !busy && !isAnalyzingQueueImports && !analyzingShellCard;
        buttonScan.Visible = true;
        menuCartridge.Visible = menuRom.Visible = menuSave.Visible = true;
        menuScan.Visible = ready;
    }
}
