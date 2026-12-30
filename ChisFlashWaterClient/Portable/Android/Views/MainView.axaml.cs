using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ChisFlashWaterClient.AndroidApp.Services;
using ChisFlashWaterClient.AndroidApp.Usb;
using ChisFlashWaterClient.Services;

using AvBitmap = Avalonia.Media.Imaging.Bitmap;
using AvButton = Avalonia.Controls.Button;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView : UserControl
{
    private static readonly int[] OfflineCapacitiesMiB = [32, 64, 128, 256, 512, 640];

    private sealed record PendingFileSave(
        byte[]? Data,
        string? TempFilePath,
        string Label,
        bool DeleteTempOnFinish = false,
        Action? OnSaved = null,
        Action<bool>? OnCompleted = null);

    private sealed record ModalDescriptor(
        string Title,
        Action<StackPanel> BuildBody,
        (string Label, string Style, Action OnClick)[] Buttons,
        Action? OnCancel,
        Action? OnClosed = null);

    private readonly Form1 session;
    private readonly RollingLogBuffer logs = new(maxLines: 400, newestFirst: true);
    private readonly DispatcherTimer clockTimer;
    private readonly Queue<ModalDescriptor> modalQueue = new();
    private readonly HashSet<string> activeWorkspacePaths = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<DeviceChoice> discoveredDevices = [];
    private IReadOnlyList<AndroidUsbPortEntry> usbEntries = [];
    private AndroidUsbPortEntry? activeUsb;
    private Android.Net.Uri? romTreeUri;
    private Android.Net.Uri? saveTreeUri;

    private bool busy;
    private bool switchingSelection;
    private bool savingFile;
    private bool systemEventsHooked;
    private bool updatingUi;
    private bool isBurningForeground;
    private bool logDirty;
    private bool portPanelManualExpanded;
    private int currentTabIndex;
    private int workspaceMutationVersion;
    private int selectedRowIndex = -1;
    private int pendingCoverEditIndex = -1;
    private int pendingReplaceIndex = -1;
    private long lastProgressUiTickMs;
    private long lastProgressNotifyTickMs;
    private long activeOperationId;
    private string lastProgressStage = "";
    private PendingFileSave? pendingSave;
    private ModalDescriptor? activeModal;
    private TopLevel? hookedTopLevel;
    private CancellationTokenSource? activeCts;
    private CancellationTokenSource? camCaptureCts;
    private CancellationTokenSource? sensorMonitorCts;
    private CancellationTokenSource? autoCoverCts;
    private CancellationTokenSource? modalAnimCts;
    private UiLanguage[] availableLanguages = [];
    private ChisFlashWaterClient.Programmers.ProgrammerModule? manualProgrammer;

    public MainView()
    {
        InitializeComponent();

        session = new Form1
        {
            Confirm = ConfirmFromWorker,
            ConfirmRtcSync = ConfirmRtcSyncFromWorker,
            ConfirmRomHeaderRepair = ConfirmRomHeaderRepairFromWorker,
            ConfirmRomHeaderRepairBatch = ConfirmRomHeaderRepairBatchFromWorker,
            Log = msg => Dispatcher.UIThread.Post(() => AddLog(msg)),
            ProgressLog = (key, msg) => Dispatcher.UIThread.Post(() => AddProgressLog(key, msg)),
            Progress = p => Dispatcher.UIThread.Post(() => OnSessionProgress(p)),
        };

        InitSettings();
        LocalizeUi();
        WireEvents();
        SwitchTab(0);
        RefreshProfiles();
        RefreshDevices(requestPermission: false);
        RenderQueue();
        RefreshSaveGameList();
        AddLog(TM("app_started", "ChisFlash Water Android started (sharing the desktop Form1 session engine)."));
        if (AppConfigService.LoadClientAutoUpdate())
            _ = CheckForUpdatesAsync(showUpToDate: false);
        if (AppConfigService.LoadGbaMenuAutoSync())
            _ = AutoSyncGbaMenuAsync();
        _ = ShowReleaseNotesOnFirstLaunchAsync();

        clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clockTimer.Tick += (_, _) => RtcPhoneText.Text = TMf("rtc_phone_fmt", "Phone time: {0}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        clockTimer.Start();
    }

    private void WireEvents()
    {
        NavCart.Click += (_, _) => SwitchTab(0);
        NavSaves.Click += (_, _) => { SwitchTab(1); RefreshSaveGameList(); };
        NavPeripherals.Click += (_, _) => SwitchTab(2);
        NavSettings.Click += (_, _) => SwitchTab(3);

        BtnCancelOp.Click += (_, _) => activeCts?.Cancel();

        // Tab 0: Cart & Burn
        BtnTogglePortPanel.Click += (_, _) =>
        {
            portPanelManualExpanded = !PortPickerPanel.IsVisible;
            UpdatePortPanelVisibility();
        };
        BtnRefreshUsb.Click += async (_, _) => await RunSafe(RefreshAndAuthorizeUsbAsync);
        DevicePicker.SelectionChanged += async (_, _) => await OnDeviceSelectionChangedAsync();
        ProgrammerPicker.SelectionChanged += async (_, _) => await OnProgrammerSelectionChangedAsync();
        BtnBootGbLink.Click += async (_, _) => await RunSafe(BootGbLinkAsync);
        ModePicker.SelectionChanged += async (_, _) => await OnModeChangedAsync();
        ProfilePicker.SelectionChanged += async (_, _) => await OnProfileChangedAsync();
        CapacityPicker.SelectionChanged += (_, _) => OnCapacityChanged();
        BtnAnalyzeCart.Click += async (_, _) => await RunSafe(AnalyzeCartAsync);
        BtnMaintain.Click += (_, _) => OpenMaintenanceModal();
        BtnCartConfig.Click += (_, _) => OpenCartridgeConfigModal();
        BtnGpioQuickAction.Click += (_, _) =>
        {
            var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
            if (!session.IsPocketCamera && bundle?.Config.IsAvailable == true && bundle.Gpio.Gyro != CartridgeGyroKind.Present &&
                bundle.Gpio.Clock is not (GbaClockKind.RealTime or GbaClockKind.Virtual))
                OpenCartridgeConfigModal();
            else
                SwitchTab(2);
        };
        BtnChooseMenu.Click += (_, _) => OpenMenuChooserModal();
        BtnChooseMenuQuick.Click += (_, _) => OpenMenuChooserModal();
        BtnScanRomDir.Click += (_, _) =>
        {
            if (romTreeUri is not null) _ = RunSafe(() => ScanRomTreeAndShowPickerAsync(romTreeUri));
            else App.Activity?.OpenFolderPicker(MainActivity.RequestRomTreeCode);
        };
        BtnPickSingleRom.Click += (_, _) =>
        {
            pendingReplaceIndex = -1;
            App.Activity?.OpenSingleRomPicker();
        };
        BtnQueueMore.Click += (_, _) => OpenQueueMoreModal();
        BtnSortQueue.Click += (_, _) => SortQueueByTitle(null);
        BtnExportImage.Click += async (_, _) => await RunSafe(ExportImageAsync);
        BtnStartBurn.Click += async (_, _) => await RunSafe(BurnAsync);
        PreviewCard.PointerPressed += (_, _) => OpenEmulatorPreviewModal(false);

        // Tab 1: Saves
        BtnPickSaveDir.Click += (_, _) => App.Activity?.OpenFolderPicker(MainActivity.RequestSaveTreeCode);
        BtnRefreshSaveDir.Click += async (_, _) => { if (saveTreeUri is not null) await RunSafe(() => RefreshSaveDirListAsync(saveTreeUri)); };
        BtnExportSave.Click += async (_, _) => await RunSafe(ExportSelectedSaveAsync);
        BtnImportSave.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestSaveFileCode, "*/*");
        BtnClearSave.Click += async (_, _) => await RunSafe(ClearSelectedSaveAsync);
        SaveGamePicker.SelectionChanged += (_, _) => UpdateSaveActionButtons();
        BtnExportChipSave.Click += async (_, _) => await RunSafe(ExportChipSaveAsync);
        BtnImportChipSave.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestChipSaveFileCode, "*/*");
        BtnClearChipSave.Click += async (_, _) => await RunSafe(ClearChipSaveAsync);

        // Tab 2: Tools
        WireCameraEvents();
        BtnReadRtc.Click += async (_, _) => await RunSafe(ReadRtcAsync);
        BtnMeasureRtc.Click += async (_, _) => await RunSafe(MeasureGbaRtcAsync);
        BtnSyncRtc.Click += async (_, _) => await RunSafe(SyncRtcAsync);
        BtnRtcOffset.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestRtcOffsetSaveCode, "*/*");
        BtnEditRtc.Click += (_, _) => OpenEditRtcModal();
        BtnReadGyro.Click += async (_, _) => await RunSafe(ReadGyroAsync);
        BtnReadTilt.Click += async (_, _) => await RunSafe(ReadTiltAsync);
        BtnMonitorGyro.Click += (_, _) => ToggleSensorMonitor();
        BtnZeroGyro.Click += async (_, _) => await RunSafe(ZeroOfficialGyroAsync);
        BtnPulseRumble.Click += async (_, _) => await RunSafe(PulseOfficialRumbleAsync);
        BtnQueryHaptics.Click += async (_, _) => await RunSafe(QueryHapticsAsync);
        BtnWriteHaptics.Click += (_, _) =>
        {
            pickingHapticForConfig = false;
            App.Activity?.OpenDocumentPicker(MainActivity.RequestHapticBankCode, "*/*");
        };

        // Tab 3: Settings
        LangPicker.SelectionChanged += (_, _) => OnLanguageChanged();
        ThemePicker.SelectionChanged += (_, _) => OnThemeChanged();
        BtnCoverSource.Click += (_, _) => CycleCoverSource();
        ChkWaitcnt.IsCheckedChanged += (_, _) =>
        {
            if (updatingUi) return;
            session.SetDefaultWaitcntPatch(ChkWaitcnt.IsChecked == true, applyToPendingRows: false);
        };
        ChkAutoUpdate.IsCheckedChanged += (_, _) => AppConfigService.SaveClientAutoUpdate(ChkAutoUpdate.IsChecked == true);
        ChkAutoSyncMenu.IsCheckedChanged += (_, _) =>
        {
            if (updatingUi) return;
            bool enabled = ChkAutoSyncMenu.IsChecked == true;
            AppConfigService.SaveGbaMenuAutoSync(enabled);
            if (enabled) _ = AutoSyncGbaMenuAsync();
            else CancelAutoGbaMenuSync();
        };
        BtnSyncMenus.Click += async (_, _) => await RunSafe(SyncGbaMenusAsync, showProgress: true);
        WireFlashGbxEvents();
        BtnCheckUpdate.Click += async (_, _) => await CheckForUpdatesAsync(showUpToDate: true);
        BtnUpdateBadge.Click += async (_, _) =>
        {
            if (availableUpdate is { } pending) await PromptInstallAndroidUpdateAsync(pending);
            else await CheckForUpdatesAsync(showUpToDate: true);
        };
        BtnPickFont.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestFontFileCode, "*/*", allowMultiple: true);
        BtnAbout.Click += (_, _) => OpenAboutModal();
        BtnClearCache.Click += (_, _) =>
        {
            if (App.Activity is not { } act) return;
            var keep = new List<string>(activeWorkspacePaths);
            for (int i = 0; i < session.GameCount; i++)
            {
                if (session.GetCurrentCoverFilePath(i) is { Length: > 0 } cp) keep.Add(cp);
            }
            if (!string.IsNullOrWhiteSpace(session.FontPath)) keep.Add(session.FontPath);
            if (!string.IsNullOrWhiteSpace(selectedHapticBankPath)) keep.Add(selectedHapticBankPath);
            if (!string.IsNullOrWhiteSpace(pendingSave?.TempFilePath)) keep.Add(pendingSave.TempFilePath);
            var (removed, freed) = act.ClearTemporaryCaches(keep);
            AddLog(TMf("cache_cleared_fmt", "Cleared {0} cached file(s) ({1:0.00} MiB freed; active workspace files preserved).", removed, freed / 1048576d));
        };
        BtnClearLog.Click += (_, _) => { logs.Clear(); logDirty = false; LogBox.Text = ""; };

        // 动效、遮罩关闭与返回键联动
        ModalOverlay.PointerPressed += (_, e) =>
        {
            if (activeModal is null) return;
            if (e.Source is Visual v && (ReferenceEquals(v, ModalCard) || ModalCard.IsVisualAncestorOf(v)))
                return;
            var cancelAction = activeModal.OnCancel;
            CloseModal();
            cancelAction?.Invoke();
            e.Handled = true;
        };
        NavGrid.SizeChanged += (_, _) => UpdateNavIndicator(currentTabIndex);
        AttachedToVisualTree += (_, _) =>
        {
            HookSystemEvents();
            UpdateNavIndicator(currentTabIndex);
            HookBackButton();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            previewModalOpen = false;
            _ = StopActivePreviewAsync();
            CancelAutoGbaMenuSync();
            DisposePendingSave();
            UnhookSystemEvents();
            UnhookBackButton();
            var detachedModal = activeModal;
            activeModal = null;
            if (detachedModal?.OnClosed is { } cleanup)
            {
                try { cleanup(); } catch { }
            }
            while (modalQueue.Count > 0)
            {
                var queued = modalQueue.Dequeue();
                if (queued.OnClosed is { } qCleanup)
                {
                    try { qCleanup(); } catch { }
                }
            }
            ClearCoverThumbCache();
        };

        HookSystemEvents();
    }

    private void OnDevicesChangedEvent() => Dispatcher.UIThread.Post(() => RefreshDevices(false));
    private void OnFolderPickedEvent(Android.Net.Uri uri, int code) => Dispatcher.UIThread.Post(() => OnFolderPicked(uri, code));
    private void OnFilePickedEvent(Android.Net.Uri uri, int code) => Dispatcher.UIThread.Post(() => OnFilePicked(uri, code));
    private void OnFilesPickedEvent(IReadOnlyList<Android.Net.Uri> uris, int code) => Dispatcher.UIThread.Post(() => OnFilesPicked(uris, code));
    private void OnFileSavePickedEvent(Android.Net.Uri uri) => Dispatcher.UIThread.Post(() => OnFileSavePicked(uri));
    private void OnPickerCanceledEvent(int code) => Dispatcher.UIThread.Post(() => OnPickerCanceled(code));
    private void OnForegroundCancelEvent() => activeCts?.Cancel();
    private void OnActivityPausedEvent() => Dispatcher.UIThread.Post(() => activePreviewSession?.SetPaused(true));
    private void OnActivityStoppedEvent() => Dispatcher.UIThread.Post(() => { _ = StopActivePreviewAsync(); });

    private void HookSystemEvents()
    {
        if (systemEventsHooked) return;
        systemEventsHooked = true;
        AndroidUsbSerialManager.DevicesChanged += OnDevicesChangedEvent;
        MainActivity.FolderPicked += OnFolderPickedEvent;
        MainActivity.FilePicked += OnFilePickedEvent;
        MainActivity.FilesPicked += OnFilesPickedEvent;
        MainActivity.FileSavePicked += OnFileSavePickedEvent;
        MainActivity.PickerCanceled += OnPickerCanceledEvent;
        MainActivity.ActivityPaused += OnActivityPausedEvent;
        MainActivity.ActivityStopped += OnActivityStoppedEvent;
        BurnForegroundService.CancelRequested += OnForegroundCancelEvent;
    }

    private void UnhookSystemEvents()
    {
        if (!systemEventsHooked) return;
        systemEventsHooked = false;
        AndroidUsbSerialManager.DevicesChanged -= OnDevicesChangedEvent;
        MainActivity.FolderPicked -= OnFolderPickedEvent;
        MainActivity.FilePicked -= OnFilePickedEvent;
        MainActivity.FilesPicked -= OnFilesPickedEvent;
        MainActivity.FileSavePicked -= OnFileSavePickedEvent;
        MainActivity.PickerCanceled -= OnPickerCanceledEvent;
        MainActivity.ActivityPaused -= OnActivityPausedEvent;
        MainActivity.ActivityStopped -= OnActivityStoppedEvent;
        BurnForegroundService.CancelRequested -= OnForegroundCancelEvent;
    }

    private void HookBackButton()
    {
        var tl = TopLevel.GetTopLevel(this);
        if (ReferenceEquals(tl, hookedTopLevel)) return;
        UnhookBackButton();
        hookedTopLevel = tl;
        if (hookedTopLevel is not null)
            hookedTopLevel.BackRequested += OnTopLevelBackRequested;
    }

    private void UnhookBackButton()
    {
        if (hookedTopLevel is not null)
        {
            hookedTopLevel.BackRequested -= OnTopLevelBackRequested;
            hookedTopLevel = null;
        }
    }

    private void OnTopLevelBackRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!ModalOverlay.IsVisible || activeModal is null) return;
        e.Handled = true;
        var cancelAction = activeModal.OnCancel;
        CloseModal();
        cancelAction?.Invoke();
    }

    private void InvalidateWorkspaceMutation()
    {
        workspaceMutationVersion++;
        try { autoCoverCts?.Cancel(); autoCoverCts?.Dispose(); } catch { }
        autoCoverCts = null;
    }

    private void UpdateConnDot(bool connected, bool pending)
    {
        ConnDot.Classes.Set("online", connected);
        ConnDot.Classes.Set("pending", !connected && pending);
    }

    private void InitSettings()
    {
        updatingUi = true;
        try
        {
            availableLanguages = LanguageService.LoadAvailableLanguages().ToArray();
            LangPicker.ItemsSource = availableLanguages.Select(l => l.DisplayName).ToArray();
            int curLangIdx = Array.FindIndex(availableLanguages, l =>
                string.Equals(l.Code, LocalizedText.CurrentLanguage.Code, StringComparison.OrdinalIgnoreCase));
            LangPicker.SelectedIndex = curLangIdx >= 0 ? curLangIdx : 0;

            ChkWaitcnt.IsChecked = AppConfigService.LoadWaitcntPatchEnabled();
            ChkAutoUpdate.IsChecked = AppConfigService.LoadClientAutoUpdate();
            ChkAutoSyncMenu.IsChecked = AppConfigService.LoadGbaMenuAutoSync();
            ApplyThemeVariant(AppConfigService.LoadAndroidThemeMode());
            RestorePersistedDirectories();
            string? savedFont = AppConfigService.LoadGbcFontName();
            if (!string.IsNullOrWhiteSpace(savedFont))
                session.FontPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", savedFont);
        }
        finally { updatingUi = false; }
    }

    private void OnLanguageChanged()
    {
        if (updatingUi || LangPicker.SelectedIndex < 0 || LangPicker.SelectedIndex >= availableLanguages.Length) return;
        var chosen = availableLanguages[LangPicker.SelectedIndex];
        AppConfigService.SaveLanguageCode(chosen.Code);
        LocalizedText.Initialize(chosen);
        LocalizeUi();
        RefreshProfiles();
        RenderQueue();
        RefreshSaveGameList();
        AddLog(TMf("lang_switched", "Interface language changed to: {0}", chosen.DisplayName));
    }

    private void SwitchTab(int index)
    {
        currentTabIndex = index;
        StackPanel[] tabs = [TabCart, TabSaves, TabPeripherals, TabSettings];
        for (int i = 0; i < tabs.Length; i++)
            tabs[i].IsVisible = i == index;

        AvButton[] navs = [NavCart, NavSaves, NavPeripherals, NavSettings];
        for (int i = 0; i < navs.Length; i++)
            navs[i].Classes.Set("nav-active", i == index);

        if (index == 3 && logDirty)
        {
            logDirty = false;
            LogBox.Text = logs.BuildText();
        }

        MainScroll.Offset = Vector.Zero;
        UpdateNavIndicator(index);
        AnimateTabPage(tabs[Math.Clamp(index, 0, tabs.Length - 1)]);
    }

    private void UpdateNavIndicator(int index)
    {
        double gridWidth = NavGrid.Bounds.Width;
        if (gridWidth <= 0) return;
        double spacing = NavGrid.ColumnSpacing;
        double colWidth = (gridWidth - spacing * 3) / 4.0;
        if (colWidth <= 0) return;
        double offsetX = index * (colWidth + spacing);
        NavIndicator.RenderTransform = TransformOperations.Parse($"translateX({offsetX:F1}px)");
    }

    private static void AnimateTabPage(StackPanel tab)
    {
        tab.Opacity = 0.01;
        Dispatcher.UIThread.Post(() => tab.Opacity = 1, DispatcherPriority.Render);
    }

    private void SetBusyUi(bool isBusy, bool allowMonitorStop = false)
    {
        DevicePicker.IsEnabled = !isBusy;
        ProgrammerPicker.IsEnabled = !isBusy;
        ModePicker.IsEnabled = !isBusy;
        ProfilePicker.IsEnabled = !isBusy;
        CapacityPicker.IsEnabled = !isBusy;
        BtnRefreshUsb.IsEnabled = !isBusy;
        BtnBootGbLink.IsEnabled = !isBusy;
        BtnAnalyzeCart.IsEnabled = !isBusy;
        BtnMaintain.IsEnabled = !isBusy;
        BtnCartConfig.IsEnabled = !isBusy;
        BtnGpioQuickAction.IsEnabled = !isBusy;
        BtnScanRomDir.IsEnabled = !isBusy;
        BtnPickSingleRom.IsEnabled = !isBusy;
        BtnChooseMenu.IsEnabled = !isBusy;
        BtnChooseMenuQuick.IsEnabled = !isBusy;
        BtnQueueMore.IsEnabled = !isBusy;
        BtnSortQueue.IsEnabled = !isBusy && session.CanSortGames;
        BtnExportImage.IsEnabled = !isBusy;
        BtnStartBurn.IsEnabled = !isBusy;
        BtnExportSave.IsEnabled = !isBusy;
        BtnImportSave.IsEnabled = !isBusy;
        BtnClearSave.IsEnabled = !isBusy;
        BtnExportChipSave.IsEnabled = !isBusy;
        BtnImportChipSave.IsEnabled = !isBusy;
        BtnClearChipSave.IsEnabled = !isBusy;
        if (!isBusy)
        {
            UpdateSaveActionButtons();
            RefreshChipSaveCard();
        }
        BtnCamRead.IsEnabled = !isBusy;
        BtnCamOpenSav.IsEnabled = !isBusy;
        BtnCamWrite.IsEnabled = !isBusy;
        BtnCamRestore.IsEnabled = !isBusy;
        BtnCamImportImg.IsEnabled = !isBusy;
        BtnCamStoreFrame.IsEnabled = !isBusy;
        BtnCamCaptureOnce.IsEnabled = !isBusy;
        BtnReadRtc.IsEnabled = !isBusy;
        BtnMeasureRtc.IsEnabled = !isBusy;
        BtnSyncRtc.IsEnabled = !isBusy;
        BtnRtcOffset.IsEnabled = !isBusy;
        BtnReadGyro.IsEnabled = !isBusy;
        BtnReadTilt.IsEnabled = !isBusy;
        BtnZeroGyro.IsEnabled = !isBusy;
        BtnPulseRumble.IsEnabled = !isBusy;
        BtnQueryHaptics.IsEnabled = !isBusy;
        BtnWriteHaptics.IsEnabled = !isBusy;
        BtnMonitorGyro.IsEnabled = !isBusy || allowMonitorStop;
        BtnCamStream.IsEnabled = !isBusy || camCaptureCts is not null;
    }

    private void ShowProgressBanner(bool show)
    {
        if (show)
        {
            ProgressHost.IsVisible = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (ProgressHost.IsVisible)
                    ProgressHost.Classes.Set("open", true);
            }, DispatcherPriority.Render);
        }
        else
        {
            ProgressHost.Classes.Set("open", false);
            ProgressHost.IsVisible = false;
        }
    }

    private static string FormatProgressBytes(long bytes) => bytes switch
    {
        <= 0 => "",
        >= 1048576 => $"{bytes / 1048576d:0.00} MiB",
        >= 1024 => $"{bytes / 1024d:0.0} KiB",
        _ => $"{bytes} B",
    };

    private void SetProgressIndeterminate(string stage, string detail = "")
    {
        lastProgressStage = stage;
        ProgressStageText.Text = stage;
        ProgressBarMain.IsIndeterminate = true;
        ProgressDetailText.Text = detail;
        ShowProgressBanner(true);
    }

    private async Task RunWithForegroundKeepAliveAsync(
        string initialDetail,
        Func<Task> work,
        int initialPercent = -1,
        bool vibrateOnSuccess = false,
        Func<string>? completionDetail = null)
    {
        var activity = App.Activity;
        bool succeeded = false;
        isBurningForeground = true;
        if (activity is not null)
        {
            activity.SetKeepScreenOn(true);
            BurnForegroundService.StartOrUpdate(activity, "ChisFlash Water", initialDetail, initialPercent);
        }

        try
        {
            await work();
            succeeded = true;
        }
        finally
        {
            isBurningForeground = false;
            if (activity is not null)
            {
                activity.SetKeepScreenOn(false);
                if (succeeded && completionDetail is not null)
                {
                    if (vibrateOnSuccess) BurnForegroundService.VibrateDone(activity);
                    BurnForegroundService.Stop(activity, "ChisFlash Water", completionDetail());
                }
                else
                {
                    if (succeeded && vibrateOnSuccess) BurnForegroundService.VibrateDone(activity);
                    BurnForegroundService.Stop(activity);
                }
            }
        }
    }

    private void BeginSessionOperation()
    {
        session.BeginOperation();
        activeOperationId = session.OperationId;
    }

    private async Task RunSafe(Func<Task> action, bool showProgress = false)
    {
        if (busy)
        {
            AddLog(sensorMonitorCts is not null
                ? TM("usb_busy_sensor", "Stop the live sensor monitor before running other device operations.")
                : TM("op_busy", "Another operation is already in progress. Please wait."));
            return;
        }
        busy = true;
        SetBusyUi(true);
        activeCts?.Dispose();
        activeCts = new CancellationTokenSource();
        BeginSessionOperation();
        if (showProgress)
        {
            ProgressBarMain.IsIndeterminate = true;
            ProgressStageText.Text = TM("working", "Working…");
            ProgressDetailText.Text = "";
            ShowProgressBanner(true);
        }
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            AddLog(TM("op_canceled", "Operation canceled."));
        }
        catch (Exception ex)
        {
            AddLog(TMf("err_prefix", "Error: {0}", ex.Message));
            ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message);
        }
        finally
        {
            busy = false;
            SetBusyUi(false);
            UpdateCapabilityDrivenUi();
            ShowProgressBanner(false);
            activeCts?.Dispose();
            activeCts = null;
        }
    }

    private void OnSessionProgress(TransferProgress p)
    {
        if (p.OperationId != 0 && p.OperationId != activeOperationId) return;
        long nowMs = Environment.TickCount64;
        string stage = string.IsNullOrWhiteSpace(p.Stage) ? TM("working", "Working…") : p.Stage;
        bool wasHidden = !ProgressHost.IsVisible && busy;
        bool stageChanged = !string.Equals(stage, lastProgressStage, StringComparison.Ordinal);
        bool isBoundary = p.Percent is double pctVal && (pctVal <= 0 || pctVal >= 100);

        if (wasHidden) ShowProgressBanner(true);
        if (wasHidden || stageChanged || isBoundary || nowMs - lastProgressUiTickMs >= 60)
        {
            lastProgressUiTickMs = nowMs;
            lastProgressStage = stage;
            ProgressStageText.Text = stage;
            if (p.Percent is double pct)
            {
                ProgressBarMain.IsIndeterminate = false;
                ProgressBarMain.Value = Math.Clamp(pct, 0, 100);
            }
            else
            {
                ProgressBarMain.IsIndeterminate = true;
            }

            string speedText = p.BytesPerSecond is double bps && bps > 0
                ? TransferMetricsTracker.FormatThroughput(bps)
                : "";
            var parts = new List<string>(4);
            if (p.Percent is double pctNum)
                parts.Add($"{Math.Clamp(pctNum, 0, 100):0}%");
            string sizeText = FormatProgressBytes(p.Bytes);
            if (sizeText.Length > 0)
                parts.Add(sizeText);
            parts.Add(TransferMetricsTracker.FormatElapsed(p.Elapsed));
            if (speedText.Length > 0)
                parts.Add(speedText);
            ProgressDetailText.Text = string.Join(" · ", parts);

            if (isBurningForeground && App.Activity is { } act &&
                (wasHidden || stageChanged || isBoundary || nowMs - lastProgressNotifyTickMs >= 500))
            {
                lastProgressNotifyTickMs = nowMs;
                int intPct = p.Percent is double d ? (int)Math.Clamp(d, 0, 100) : -1;
                string notifySpeed = speedText.Length > 0 ? $" · {speedText}" : "";
                BurnForegroundService.StartOrUpdate(act, "ChisFlash Water", $"{stage}{notifySpeed}", intPct);
            }
        }
    }

    private void OnFolderPicked(Android.Net.Uri uri, int requestCode)
    {
        if (requestCode == MainActivity.RequestSaveTreeCode)
        {
            saveTreeUri = uri;
            AppConfigService.SaveAndroidSaveTreeUri(uri.ToString());
            UpdateDirLabels();
            AddLog(TMf("save_dir_granted", "Granted emulator save folder: {0}", uri.LastPathSegment ?? ""));
            _ = RunSafe(() => RefreshSaveDirListAsync(uri));
            return;
        }
        if (requestCode == MainActivity.RequestRomTreeCode)
        {
            romTreeUri = uri;
            AppConfigService.SaveAndroidRomTreeUri(uri.ToString());
            UpdateDirLabels();
            AddLog(TMf("rom_scan_started", "Scanning ROM folder recursively: {0}…", uri.LastPathSegment ?? ""));
            _ = RunSafe(() => ScanRomTreeAndShowPickerAsync(uri));
        }
    }

    private void OnFilePicked(Android.Net.Uri uri, int requestCode)
    {
        switch (requestCode)
        {
            case MainActivity.RequestSingleRomCode:
                _ = RunSafe(() => ImportSingleRomUriAsync(uri));
                break;
            case MainActivity.RequestCoverImageCode:
                _ = RunSafe(() => ApplyPickedCoverUriAsync(uri));
                break;
            case MainActivity.RequestSaveFileCode:
                _ = RunSafe(() => ImportSaveUriAsync(uri));
                break;
            case MainActivity.RequestChipSaveFileCode:
                _ = RunSafe(() => ImportChipSaveUriAsync(uri));
                break;
            case MainActivity.RequestHapticBankCode:
                if (pickingHapticForConfig)
                    _ = RunSafe(() => HandleHapticBankPickedInConfigAsync(uri));
                else
                    _ = RunSafe(() => WriteHapticsFromUriAsync(uri));
                break;
            case MainActivity.RequestFontFileCode:
                _ = RunSafe(() => ImportFontUrisAsync([uri]));
                break;
            case MainActivity.RequestMenuRomCode:
                _ = RunSafe(() => ImportCustomMenuUriAsync(uri));
                break;
            case MainActivity.RequestBgImageCode:
                _ = RunSafe(() => ApplyLkBackgroundUriAsync(uri));
                break;
            case MainActivity.RequestCameraImageCode:
                _ = RunSafe(() => ImportCameraImageUriAsync(uri));
                break;
            case MainActivity.RequestCameraSaveOpenCode:
                _ = RunSafe(() => OpenCameraSaveUriAsync(uri));
                break;
            case MainActivity.RequestRtcOffsetSaveCode:
                _ = RunSafe(() => ComputeAndApplyRtcOffsetFromUriAsync(uri));
                break;
            case MainActivity.RequestPreviewCoreCode:
                _ = HandlePreviewCorePickedAsync(uri);
                break;
            case MainActivity.RequestPreviewCustomMenuCode:
                _ = HandlePreviewCustomMenuPickedAsync(uri);
                break;
            case MainActivity.RequestFlashGbxConfigCode:
                _ = RunSafe(() => ImportFlashGbxUrisAsync([uri]));
                break;
        }
    }

    private void RequestFileSave(string suggestedName, string mimeType, byte[] data, string? label = null, Action? onSaved = null, Action<bool>? onCompleted = null)
    {
        if (savingFile)
        {
            onCompleted?.Invoke(false);
            ShowNoticeModal(TM("op_busy", "Another operation is already in progress. Please wait."),
                TM("save_in_progress", "Another file save is already in progress. Please wait."));
            return;
        }
        var act = App.Activity;
        if (act is null)
        {
            onCompleted?.Invoke(false);
            return;
        }
        DisposePendingSave();
        pendingSave = new PendingFileSave(data, null, label ?? suggestedName, false, onSaved, onCompleted);
        act.OpenCreateFilePicker(suggestedName, mimeType, label ?? suggestedName);
    }

    private Task<bool> RequestFileSaveAndWaitAsync(string suggestedName, string mimeType, byte[] data, string? label = null)
    {
        if (savingFile)
        {
            ShowNoticeModal(TM("op_busy", "Another operation is already in progress. Please wait."),
                TM("save_in_progress", "Another file save is already in progress. Please wait."));
            return Task.FromResult(false);
        }
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestFileSave(suggestedName, mimeType, data, label, onCompleted: ok => tcs.TrySetResult(ok));
        return tcs.Task;
    }

    private void RequestTempFileSave(string suggestedName, string mimeType, string tempFilePath, string? label = null, Action? onSaved = null)
    {
        if (savingFile)
        {
            try { if (File.Exists(tempFilePath)) File.Delete(tempFilePath); } catch { }
            ShowNoticeModal(TM("op_busy", "Another operation is already in progress. Please wait."),
                TM("save_in_progress", "Another file save is already in progress. Please wait."));
            return;
        }
        DisposePendingSave();
        pendingSave = new PendingFileSave(null, tempFilePath, label ?? suggestedName, true, onSaved);
        App.Activity?.OpenCreateFilePicker(suggestedName, mimeType, label ?? suggestedName);
    }

    private void DisposePendingSave()
    {
        var old = pendingSave;
        pendingSave = null;
        if (old?.DeleteTempOnFinish == true && !string.IsNullOrWhiteSpace(old.TempFilePath))
        {
            try { if (File.Exists(old.TempFilePath)) File.Delete(old.TempFilePath); } catch { }
        }
        old?.OnCompleted?.Invoke(false);
    }

    private void OnPickerCanceled(int requestCode)
    {
        switch (requestCode)
        {
            case MainActivity.RequestCreateFileCode:
                _ = App.Activity?.ConsumePendingCreateTag();
                DisposePendingSave();
                break;
            case MainActivity.RequestSingleRomCode:
                pendingReplaceIndex = -1;
                break;
            case MainActivity.RequestCoverImageCode:
                pendingCoverEditIndex = -1;
                if (coverMgrReturnCallback is { } ret)
                    OpenCoverManagerModal(ret);
                break;
            case MainActivity.RequestHapticBankCode:
                pickingHapticForConfig = false;
                break;
            case MainActivity.RequestPreviewCustomMenuCode:
                OnPreviewCustomMenuCanceled();
                break;
        }
    }

    private void OnFileSavePicked(Android.Net.Uri uri)
    {
        var act = App.Activity;
        string? tag = act?.ConsumePendingCreateTag();
        if (act is null || savingFile || pendingSave is not { } save) return;
        pendingSave = null;
        savingFile = true;

        _ = Task.Run(async () =>
        {
            try
            {
                long writtenBytes;
                if (save.Data is { } bytes)
                {
                    await act.WriteBytesToUriAsync(uri, bytes).ConfigureAwait(false);
                    writtenBytes = bytes.Length;
                }
                else if (!string.IsNullOrWhiteSpace(save.TempFilePath) && File.Exists(save.TempFilePath))
                {
                    writtenBytes = new FileInfo(save.TempFilePath).Length;
                    await act.CopyFileToUriAsync(save.TempFilePath, uri).ConfigureAwait(false);
                }
                else
                {
                    throw new FileNotFoundException(TM("saf_read_failed", "Could not read selected file."));
                }

                string label = tag ?? save.Label ?? act.GetDisplayName(uri);
                Dispatcher.UIThread.Post(() =>
                {
                    save.OnSaved?.Invoke();
                    save.OnCompleted?.Invoke(true);
                    AddLog(TMf("file_saved", "Saved file: {0} ({1:N0} bytes)", label, writtenBytes));
                });
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    save.OnCompleted?.Invoke(false);
                    AddLog(TMf("err_prefix", "Error: {0}", ex.Message));
                    ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message);
                });
            }
            finally
            {
                if (save.DeleteTempOnFinish && !string.IsNullOrWhiteSpace(save.TempFilePath))
                {
                    try { if (File.Exists(save.TempFilePath)) File.Delete(save.TempFilePath); } catch { }
                }
                Dispatcher.UIThread.Post(() => savingFile = false);
            }
        });
    }

    private void OnFilesPicked(IReadOnlyList<Android.Net.Uri> uris, int requestCode)
    {
        if (requestCode == MainActivity.RequestFontFileCode)
            _ = RunSafe(() => ImportFontUrisAsync(uris));
        else if (requestCode == MainActivity.RequestFlashGbxConfigCode)
            _ = RunSafe(() => ImportFlashGbxUrisAsync(uris));
    }

    private async Task ImportFontUrisAsync(IReadOnlyList<Android.Net.Uri> uris)
    {
        if (App.Activity is not { } act || uris.Count == 0) return;
        string fontsDir = Path.GetFullPath(act.GetWritableDirectory(Path.Combine("Assets", "Fonts")));
        Directory.CreateDirectory(fontsDir);
        string stagingDir = Path.Combine(act.CacheDir?.AbsolutePath ?? Path.GetTempPath(), "font_stage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        var stagedPaths = new List<string>(uris.Count);
        try
        {
            foreach (var uri in uris)
            {
                string rawName = act.GetDisplayName(uri, "custom.ttf");
                string name = Path.GetFileName(rawName);
                foreach (char bad in Path.GetInvalidFileNameChars())
                    name = name.Replace(bad, '_');
                if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
                    name = "custom.ttf";
                string staged = Path.Combine(stagingDir, name);
                byte[] bytes = await act.ReadBytesFromUriAsync(uri);
                await File.WriteAllBytesAsync(staged, bytes);
                stagedPaths.Add(staged);
            }
            var report = await session.ImportGbcFontsAsync(
                stagedPaths,
                name => ShowConfirmAsync(
                    TM("settings_pick_font", "Import Font"),
                    LocalizedText.Tf("resources", "replace_font", "Replace the existing font {0}?", name),
                    destructive: true),
                fontsDir);
            if (report.ImportedNames.Count == 1)
            {
                string single = report.ImportedNames[0];
                string full = Path.Combine(fontsDir, single);
                session.SetGbcPreviewFont(full, single);
                FontPathText.Text = TMf("font_label", "GB/MIX Font: {0}", single);
                RenderQueue();
            }
            else if (report.ImportedNames.Count > 1)
            {
                RenderPreview();
            }
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
        }
    }

    private void CycleCoverSource()
    {
        var cur = AppConfigService.LoadOnlineCoverSource();
        var next = cur switch
        {
            OnlineCoverSourceMode.Cdn => OnlineCoverSourceMode.Libretro,
            OnlineCoverSourceMode.Libretro => OnlineCoverSourceMode.Off,
            _ => OnlineCoverSourceMode.Cdn,
        };
        AppConfigService.SaveOnlineCoverSource(next);
        UpdateCoverSourceButton();
        AddLog(TMf("cover_source_switched", "Online cover source changed to: {0}", next));
    }

    private void UpdateCoverSourceButton()
    {
        BtnCoverSource.Content = AppConfigService.LoadOnlineCoverSource() switch
        {
            OnlineCoverSourceMode.Libretro => TM("cover_src_libretro", "libretro"),
            OnlineCoverSourceMode.Off => TM("cover_src_off", "Local only"),
            _ => TM("cover_src_cdn", "CDN"),
        };
    }

    private void AddLog(string msg)
    {
        logs.Append($"[{DateTime.Now:HH:mm:ss}] {msg}");
        FlushAndroidLog();
    }

    private void AddProgressLog(string key, string msg)
    {
        logs.AppendOrReplace(key, $"[{DateTime.Now:HH:mm:ss}] {msg}");
        FlushAndroidLog();
    }

    private void FlushAndroidLog()
    {
        if (currentTabIndex == 3)
        {
            logDirty = false;
            LogBox.Text = logs.BuildText();
        }
        else
        {
            logDirty = true;
        }
    }

    private void ShowModal(string title, Action<StackPanel> buildBody, params (string Label, string Style, Action OnClick)[] buttons) =>
        ShowModalCore(new ModalDescriptor(title, buildBody, buttons, OnCancel: null));

    private void ShowModalWithCancel(string title, Action<StackPanel> buildBody, Action onCancel, params (string Label, string Style, Action OnClick)[] buttons) =>
        ShowModalCore(new ModalDescriptor(title, buildBody, buttons, onCancel));

    private void ShowModalWithCleanup(string title, Action<StackPanel> buildBody, Action onClosed, params (string Label, string Style, Action OnClick)[] buttons) =>
        ShowModalCore(new ModalDescriptor(title, buildBody, buttons, OnCancel: null, OnClosed: onClosed));

    private void OpenAboutModal()
    {
        var data = Form1.BuildAboutDialogData(App.Activity?.GetDisplayVersion() ?? "");
        bool isDark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var accentBrush = new SolidColorBrush(isDark
            ? Avalonia.Media.Color.FromRgb(45, 212, 191)
            : Avalonia.Media.Color.FromRgb(0, 105, 81));
        var mutedBrush = new SolidColorBrush(Avalonia.Media.Color.FromArgb(180, 128, 128, 128));

        void OpenSafeUrl(string? url)
        {
            if (!Form1.IsSafeExternalUrl(url)) return;
            try { App.Activity?.OpenUrl(url!); }
            catch (Exception ex) { AddLog(ex.Message); }
        }

        Control MakeLinkOrText(AboutLinkEntry entry, double fontSize = 12)
        {
            if (Form1.IsSafeExternalUrl(entry.Url))
            {
                string url = entry.Url!;
                var btn = new AvButton
                {
                    Content = new TextBlock
                    {
                        Text = entry.Label,
                        FontSize = fontSize,
                        Foreground = accentBrush,
                        TextDecorations = TextDecorations.Underline,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0, 2),
                    MinHeight = 0,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                };
                btn.Click += (_, _) => OpenSafeUrl(url);
                return btn;
            }
            return new TextBlock
            {
                Text = entry.Label,
                FontSize = fontSize,
                Opacity = 0.88,
                TextWrapping = TextWrapping.Wrap,
            };
        }

        ShowModal(
            TM("settings_about", "About & Acknowledgements"),
            body =>
            {
                body.Spacing = 8;
                body.Children.Add(new TextBlock { Text = data.AppTitle, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                body.Children.Add(MakeLinkOrText(new AboutLinkEntry(data.ProjectLabel, data.ProjectUrl), 12));
                body.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Avalonia.Media.Color.FromArgb(70, 128, 128, 128)) });

                var list = new StackPanel { Spacing = 8 };
                foreach (var section in data.Sections)
                {
                    var group = new StackPanel { Spacing = 2 };
                    group.Children.Add(new TextBlock { Text = section.Title, FontSize = 12, FontWeight = FontWeight.SemiBold });
                    foreach (var item in section.Items)
                        group.Children.Add(MakeLinkOrText(item, 12));
                    list.Children.Add(group);
                }

                body.Children.Add(new ScrollViewer { MaxHeight = 360, Content = list });
                body.Children.Add(new TextBlock { Text = data.FooterNote, FontSize = 11, Foreground = mutedBrush, TextWrapping = TextWrapping.Wrap });
            },
            (TM("about_view_licenses", "View Licenses"), "", () =>
            {
                string noticeText;
                try
                {
                    using var stream = App.Activity?.Assets?.Open("LICENSES/NOTICE.txt");
                    if (stream is null) throw new FileNotFoundException("LICENSES/NOTICE.txt");
                    using var reader = new StreamReader(stream);
                    noticeText = reader.ReadToEnd();
                }
                catch (Exception ex)
                {
                    noticeText = ex.Message;
                }
                CloseModal();
                ShowModal(
                    TM("about_view_licenses", "View Licenses"),
                    b => b.Children.Add(new ScrollViewer
                    {
                        MaxHeight = 420,
                        Content = new TextBlock
                        {
                            Text = noticeText,
                            FontSize = 11,
                            FontFamily = FontFamily.Parse("monospace"),
                            TextWrapping = TextWrapping.Wrap,
                        },
                    }),
                    (TM("btn_close", "Close"), "primary", CloseModal));
            }),
            (TM("about_open_github", "Open GitHub"), "", () => OpenSafeUrl(data.ProjectUrl)),
            (TM("btn_close", "Close"), "primary", CloseModal));
    }

    private void ShowModalCore(ModalDescriptor descriptor)
    {
        if (activeModal is not null)
        {
            modalQueue.Enqueue(descriptor);
            return;
        }
        try { modalAnimCts?.Cancel(); modalAnimCts?.Dispose(); } catch { }
        modalAnimCts = null;
        activeModal = descriptor;
        RenderModalDescriptor(descriptor);
        if (!ModalOverlay.IsVisible)
        {
            ModalOverlay.IsVisible = true;
            ModalOverlay.Classes.Set("open", false);
            ModalCard.Classes.Set("open", false);
            Dispatcher.UIThread.Post(() =>
            {
                if (activeModal is not null)
                {
                    ModalOverlay.Classes.Set("open", true);
                    ModalCard.Classes.Set("open", true);
                }
            }, DispatcherPriority.Render);
        }
        else
        {
            ModalOverlay.Classes.Set("open", true);
            ModalCard.Classes.Set("open", true);
        }
    }

    private void RenderModalDescriptor(ModalDescriptor descriptor)
    {
        ModalTitle.Text = descriptor.Title;
        ModalBody.Children.Clear();
        descriptor.BuildBody(ModalBody);
        ModalButtons.Children.Clear();
        foreach (var (label, style, onClick) in descriptor.Buttons)
        {
            var btn = new AvButton
            {
                Content = label,
                Margin = new Thickness(6, 4, 0, 0),
                Padding = new Thickness(14, 8),
            };
            if (!string.IsNullOrEmpty(style)) btn.Classes.Add(style);
            btn.Click += (_, _) => onClick();
            ModalButtons.Children.Add(btn);
        }
        ModalScroll.Offset = Vector.Zero;
    }

    private void CloseModal()
    {
        var closing = activeModal;
        activeModal = null;
        if (closing?.OnClosed is { } cleanup)
        {
            try { cleanup(); } catch { }
        }
        if (modalQueue.Count > 0)
        {
            var next = modalQueue.Dequeue();
            activeModal = next;
            RenderModalDescriptor(next);
            ModalOverlay.IsVisible = true;
            ModalOverlay.Classes.Set("open", true);
            ModalCard.Classes.Set("open", true);
            return;
        }

        try { modalAnimCts?.Cancel(); modalAnimCts?.Dispose(); } catch { }
        var cts = new CancellationTokenSource();
        modalAnimCts = cts;
        ModalOverlay.Classes.Set("open", false);
        ModalCard.Classes.Set("open", false);
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(210, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || activeModal is not null) return;
                ModalOverlay.IsVisible = false;
                ModalBody.Children.Clear();
                ModalButtons.Children.Clear();
            });
        }, cts.Token);
    }

    private void ShowNoticeModal(string title, string message)
    {
        ShowModalWithCancel(title, body =>
        {
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20 });
        }, () => { }, (TM("btn_ok", "OK"), "primary", CloseModal));
    }

    private Task<bool> ShowConfirmAsync(string title, string message, bool destructive = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        ShowModalWithCancel(title, body =>
        {
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20 });
        },
        () => tcs.TrySetResult(false),
        (TM("btn_cancel", "Cancel"), "", () => { CloseModal(); tcs.TrySetResult(false); }),
        (TM("btn_continue", "Continue"), destructive ? "danger" : "primary", () => { CloseModal(); tcs.TrySetResult(true); }));
        return tcs.Task;
    }

    private bool ConfirmFromWorker(string message)
    {
        if (Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException(TM("confirm_worker_only", "Device confirmation must be requested from a worker thread."));
        return Dispatcher.UIThread.InvokeAsync(() => ShowConfirmAsync(TM("confirm_title", "Confirm"), message, destructive: true)).GetAwaiter().GetResult();
    }

    private bool? ConfirmRtcSyncFromWorker(string message)
    {
        if (Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException(TM("rtc_prompt_worker_only", "RTC prompt must be requested from a worker thread."));
        return Dispatcher.UIThread.InvokeAsync(() =>
        {
            var tcs = new TaskCompletionSource<bool?>();
            ShowModalWithCancel(TM("rtc_prompt_title", "RTC Clock Footer Detected"), body =>
            {
                body.Children.Add(new TextBlock
                {
                    Text = message.Replace("\\n", "\n"),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    LineHeight = 20,
                });
            },
            () => tcs.TrySetResult(null),
            (TM("btn_cancel", "Cancel"), "", () => { CloseModal(); tcs.TrySetResult(null); }),
            (TM("rtc_btn_save_only", "Save Only"), "", () => { CloseModal(); tcs.TrySetResult(false); }),
            (TM("rtc_btn_sync", "Sync Clock"), "primary", () => { CloseModal(); tcs.TrySetResult(true); }));
            return tcs.Task;
        }).GetAwaiter().GetResult();
    }

    private bool? ConfirmRomHeaderRepairFromWorker(string message) =>
        ConfirmRomHeaderRepairBatchFromWorker(message, isMultiFileBatch: false) switch
        {
            RomHeaderRepairChoice.RepairOnce or RomHeaderRepairChoice.RepairAllInBatch => true,
            RomHeaderRepairChoice.KeepOnce or RomHeaderRepairChoice.KeepAllInBatch => false,
            _ => null,
        };

    private RomHeaderRepairChoice ConfirmRomHeaderRepairBatchFromWorker(string message, bool isMultiFileBatch)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return RomHeaderRepairChoice.KeepOnce;
        return Dispatcher.UIThread.InvokeAsync(() =>
        {
            var tcs = new TaskCompletionSource<RomHeaderRepairChoice>();
            Avalonia.Controls.CheckBox? applyBatchBox = null;
            ShowModalWithCancel(TM("rom_hdr_prompt_title", "ROM Header / Size Warning"), body =>
            {
                body.Children.Add(new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    LineHeight = 20,
                });
                if (isMultiFileBatch)
                {
                    var box = new Avalonia.Controls.CheckBox
                    {
                        Content = TM("rom_hdr_apply_batch", "Apply to remaining warnings in this batch"),
                        IsChecked = true,
                        Margin = new Thickness(0, 8, 0, 0),
                    };
                    applyBatchBox = box;
                    body.Children.Add(box);
                }
            },
            () => tcs.TrySetResult(RomHeaderRepairChoice.SkipOnce),
            (isMultiFileBatch ? TM("rom_hdr_btn_skip", "Skip") : TM("btn_cancel", "Cancel"), "", () =>
            {
                CloseModal();
                tcs.TrySetResult(RomHeaderRepairChoice.SkipOnce);
            }),
            (TM("rom_hdr_btn_keep", "Import As-Is"), "", () =>
            {
                bool all = applyBatchBox?.IsChecked == true;
                CloseModal();
                tcs.TrySetResult(all ? RomHeaderRepairChoice.KeepAllInBatch : RomHeaderRepairChoice.KeepOnce);
            }),
            (TM("rom_hdr_btn_repair", "Repair & Import"), "primary", () =>
            {
                bool all = applyBatchBox?.IsChecked == true;
                CloseModal();
                tcs.TrySetResult(all ? RomHeaderRepairChoice.RepairAllInBatch : RomHeaderRepairChoice.RepairOnce);
            }));
            return tcs.Task;
        }).GetAwaiter().GetResult();
    }

    private static void DisposeBitmap(Avalonia.Controls.Image img)
    {
        var old = img.Source as AvBitmap;
        img.Source = null;
        old?.Dispose();
    }
}
