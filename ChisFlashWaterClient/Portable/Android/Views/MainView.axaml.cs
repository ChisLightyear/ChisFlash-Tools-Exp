using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ChisFlashWaterClient.AndroidApp.Services;
using ChisFlashWaterClient.AndroidApp.Usb;
using ChisFlashWaterClient.Services;

using AvBitmap = Avalonia.Media.Imaging.Bitmap;
using AvButton = Avalonia.Controls.Button;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView : UserControl
{
    private static readonly int[] OfflineCapacitiesMiB = [32, 64, 128, 256, 512, 640];

    private readonly Form1 session;
    private readonly List<string> logs = [];
    private readonly DispatcherTimer clockTimer;
    private readonly Stack<Action> modalCloseStack = [];

    private IReadOnlyList<DeviceChoice> discoveredDevices = [];
    private List<Form1.BurnProfileMode> visibleProfiles = [];
    private AndroidUsbPortEntry? activeUsb;
    private Android.Net.Uri? romTreeUri;
    private Android.Net.Uri? saveTreeUri;

    private bool busy;
    private bool updatingUi;
    private bool isBurningForeground;
    private int selectedRowIndex = -1;
    private int pendingCoverEditIndex = -1;
    private int pendingReplaceIndex = -1;
    private byte[]? pendingSaveBytes;
    private CancellationTokenSource? activeCts;
    private CancellationTokenSource? camCaptureCts;
    private CancellationTokenSource? sensorMonitorCts;
    private CancellationTokenSource? autoCoverCts;
    private UiLanguage[] availableLanguages = [];
    private ChisFlashWaterClient.Programmers.ProgrammerModule? manualProgrammer;

    public MainView()
    {
        InitializeComponent();

        session = new Form1
        {
            Confirm = ConfirmFromWorker,
            ConfirmRtcSync = ConfirmRtcSyncFromWorker,
            Log = msg => Dispatcher.UIThread.Post(() => AddLog(msg)),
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
        BtnRefreshUsb.Click += async (_, _) => await RunSafe(RefreshAndAuthorizeUsbAsync);
        DevicePicker.SelectionChanged += (_, _) => OnDeviceSelectionChanged();
        ProgrammerPicker.SelectionChanged += (_, _) => OnProgrammerSelectionChanged();
        BtnBootGbLink.Click += async (_, _) => await RunSafe(BootGbLinkAsync);
        ModePicker.SelectionChanged += (_, _) => OnModeChanged();
        ProfilePicker.SelectionChanged += (_, _) => OnProfileChanged();
        CapacityPicker.SelectionChanged += (_, _) => OnCapacityChanged();
        BtnAnalyzeCart.Click += async (_, _) => await RunSafe(AnalyzeCartAsync);
        BtnMaintain.Click += (_, _) => OpenMaintenanceModal();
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
        BtnMatchCovers.Click += async (_, _) => await RunSafe(() => MatchMissingCoversAsync(includeCleared: true));
        BtnManageCovers.Click += (_, _) => OpenCoverManagerModal();
        BtnSyncGbaMenu.Click += async (_, _) => await RunSafe(SyncGbaMenusAsync, showProgress: true);
        BtnClearQueue.Click += async (_, _) =>
        {
            if (!session.HasContent) return;
            bool ok = await ShowConfirmAsync(
                TM("clear_ws_title", "Clear Workspace"),
                TM("clear_ws_msg", "Remove all items from the current workspace?"),
                destructive: true);
            if (!ok) return;
            session.Clear();
            selectedRowIndex = -1;
            RenderQueue();
            RefreshSaveGameList();
            AddLog(TM("clear_ws_done", "Workspace cleared."));
        };
        BtnExportImage.Click += async (_, _) => await RunSafe(ExportImageAsync);
        BtnStartBurn.Click += async (_, _) => await RunSafe(BurnAsync);

        // Tab 1: Saves
        BtnPickSaveDir.Click += (_, _) => App.Activity?.OpenFolderPicker(MainActivity.RequestSaveTreeCode);
        BtnRefreshSaveDir.Click += async (_, _) => { if (saveTreeUri is not null) await RunSafe(() => RefreshSaveDirListAsync(saveTreeUri)); };
        BtnExportSave.Click += async (_, _) => await RunSafe(ExportSelectedSaveAsync);
        BtnImportSave.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestSaveFileCode, "*/*");
        BtnClearSave.Click += async (_, _) => await RunSafe(ClearSelectedSaveAsync);

        // Tab 2: Tools
        WireCameraEvents();
        BtnReadRtc.Click += async (_, _) => await RunSafe(ReadRtcAsync);
        BtnMeasureRtc.Click += async (_, _) => await RunSafe(MeasureGbaRtcAsync);
        BtnSyncRtc.Click += async (_, _) => await RunSafe(SyncRtcAsync);
        BtnRtcOffset.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestRtcOffsetSaveCode, "*/*");
        BtnReadGyro.Click += async (_, _) => await RunSafe(ReadGyroAsync);
        BtnReadTilt.Click += async (_, _) => await RunSafe(ReadTiltAsync);
        BtnMonitorGyro.Click += (_, _) => ToggleSensorMonitor();
        BtnQueryHaptics.Click += async (_, _) => await RunSafe(QueryHapticsAsync);
        BtnWriteHaptics.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestHapticBankCode, "*/*");

        // Tab 3: Settings
        LangPicker.SelectionChanged += (_, _) => OnLanguageChanged();
        ThemePicker.SelectionChanged += (_, _) => OnThemeChanged();
        BtnCoverSource.Click += (_, _) => CycleCoverSource();
        ChkWaitcnt.IsCheckedChanged += (_, _) => AppConfigService.SaveWaitcntPatchEnabled(ChkWaitcnt.IsChecked == true);
        ChkAutoUpdate.IsCheckedChanged += (_, _) => AppConfigService.SaveClientAutoUpdate(ChkAutoUpdate.IsChecked == true);
        BtnCheckUpdate.Click += async (_, _) => await CheckForUpdatesAsync(showUpToDate: true);
        BtnUpdateBadge.Click += async (_, _) =>
        {
            if (availableUpdate is { } pending) await PromptInstallAndroidUpdateAsync(pending);
            else await CheckForUpdatesAsync(showUpToDate: true);
        };
        BtnPickFont.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestFontFileCode, "*/*");
        BtnClearCache.Click += (_, _) => { App.Activity?.ClearSafCache(); AddLog(TM("cache_cleared", "Cleared SAF temporary cache.")); };
        BtnClearLog.Click += (_, _) => { logs.Clear(); LogBox.Text = ""; };

        // System events
        AndroidUsbSerialManager.DevicesChanged += () => Dispatcher.UIThread.Post(() => RefreshDevices(false));
        MainActivity.FolderPicked += (uri, code) => Dispatcher.UIThread.Post(() => OnFolderPicked(uri, code));
        MainActivity.FilePicked += (uri, code) => Dispatcher.UIThread.Post(() => OnFilePicked(uri, code));
        MainActivity.FileSavePicked += uri => Dispatcher.UIThread.Post(() => OnFileSavePicked(uri));
        BurnForegroundService.CancelRequested += () => activeCts?.Cancel();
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
        TabCart.IsVisible = index == 0;
        TabSaves.IsVisible = index == 1;
        TabPeripherals.IsVisible = index == 2;
        TabSettings.IsVisible = index == 3;

        AvButton[] navs = [NavCart, NavSaves, NavPeripherals, NavSettings];
        for (int i = 0; i < navs.Length; i++)
            navs[i].Classes.Set("primary", i == index);
    }

    private async Task RunSafe(Func<Task> action, bool showProgress = false)
    {
        if (busy)
        {
            AddLog(TM("op_busy", "Another operation is already in progress. Please wait."));
            return;
        }
        busy = true;
        activeCts?.Dispose();
        activeCts = new CancellationTokenSource();
        if (showProgress)
        {
            ProgressHost.IsVisible = true;
            ProgressBarMain.IsIndeterminate = true;
            ProgressStageText.Text = TM("working", "Working…");
            ProgressDetailText.Text = "";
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
            ProgressHost.IsVisible = false;
            activeCts?.Dispose();
            activeCts = null;
        }
    }

    private void OnSessionProgress(TransferProgress p)
    {
        if (!ProgressHost.IsVisible && busy) ProgressHost.IsVisible = true;
        ProgressStageText.Text = string.IsNullOrWhiteSpace(p.Stage) ? TM("working", "Working…") : p.Stage;
        if (p.Percent is double pct)
        {
            ProgressBarMain.IsIndeterminate = false;
            ProgressBarMain.Value = Math.Clamp(pct, 0, 100);
        }
        else
        {
            ProgressBarMain.IsIndeterminate = true;
        }

        string speed = p.BytesPerSecond is double bps && bps > 0 ? $" · {bps / 1024d:0.0} KiB/s" : "";
        ProgressDetailText.Text = $"{p.Bytes / 1048576d:0.00} MiB · {p.Elapsed:mm\\:ss}{speed}";

        if (isBurningForeground && App.Activity is { } act)
        {
            int intPct = p.Percent is double d ? (int)Math.Clamp(d, 0, 100) : -1;
            BurnForegroundService.StartOrUpdate(act, "ChisFlash Water", $"{ProgressStageText.Text}{speed}", intPct);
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
            case MainActivity.RequestHapticBankCode:
                _ = RunSafe(() => WriteHapticsFromUriAsync(uri));
                break;
            case MainActivity.RequestFontFileCode:
                _ = RunSafe(() => ImportFontUriAsync(uri));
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
        }
    }

    private void OnFileSavePicked(Android.Net.Uri uri)
    {
        var act = App.Activity;
        string? tag = act?.ConsumePendingCreateTag();
        byte[]? data = pendingSaveBytes;
        pendingSaveBytes = null;
        if (act is null || data is null) return;
        _ = RunSafe(async () =>
        {
            await act.WriteBytesToUriAsync(uri, data);
            string label = tag ?? act.GetDisplayName(uri);
            AddLog(TMf("file_saved", "Saved file: {0} ({1:N0} bytes)", label, data.Length));
            if (tag == "camera_sav") camDirty = false;
        });
    }

    private async Task ImportFontUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "custom.bdf");
        string fontsDir = act.GetWritableDirectory(Path.Combine("Assets", "Fonts"));
        byte[] bytes = await act.ReadBytesFromUriAsync(uri);
        string dest = Path.Combine(fontsDir, name);
        await File.WriteAllBytesAsync(dest, bytes);
        session.FontPath = dest;
        AppConfigService.SaveGbcFontName(name);
        FontPathText.Text = TMf("font_label", "GB/MIX Font: {0}", name);
        RenderPreview();
        AddLog(TMf("font_imported", "Imported font: {0}", name));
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
        string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        logs.Insert(0, line);
        if (logs.Count > 120) logs.RemoveAt(logs.Count - 1);
        LogBox.Text = string.Join("\n", logs);
    }

    private void ShowModal(string title, Action<StackPanel> buildBody, params (string Label, string Style, Action OnClick)[] buttons)
    {
        ModalTitle.Text = title;
        ModalBody.Children.Clear();
        buildBody(ModalBody);
        ModalButtons.Children.Clear();
        foreach (var (label, style, onClick) in buttons)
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
        ModalOverlay.IsVisible = true;
    }

    private void CloseModal()
    {
        ModalOverlay.IsVisible = false;
        ModalBody.Children.Clear();
        ModalButtons.Children.Clear();
        if (modalCloseStack.Count > 0) modalCloseStack.Pop().Invoke();
    }

    private void ShowNoticeModal(string title, string message)
    {
        ShowModal(title, body =>
        {
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20 });
        }, (TM("btn_ok", "OK"), "primary", CloseModal));
    }

    private Task<bool> ShowConfirmAsync(string title, string message, bool destructive = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        ShowModal(title, body =>
        {
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20 });
        },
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
            ShowModal(TM("rtc_prompt_title", "RTC Clock Footer Detected"), body =>
            {
                body.Children.Add(new TextBlock
                {
                    Text = message.Replace("\\n", "\n"),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    LineHeight = 20,
                });
            },
            (TM("btn_cancel", "Cancel"), "", () => { CloseModal(); tcs.TrySetResult(null); }),
            (TM("rtc_btn_save_only", "Save Only"), "", () => { CloseModal(); tcs.TrySetResult(false); }),
            (TM("rtc_btn_sync", "Sync Clock"), "primary", () => { CloseModal(); tcs.TrySetResult(true); }));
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
