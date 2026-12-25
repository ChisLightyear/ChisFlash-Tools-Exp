using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ChisFlashWaterClient.AndroidApp.Services;
using ChisFlashWaterClient.AndroidApp.Usb;
using ChisFlashWaterClient.Services;

using AvBitmap = Avalonia.Media.Imaging.Bitmap;
using AvButton = Avalonia.Controls.Button;
using AvColor = Avalonia.Media.Color;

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
    private UiLanguage[] availableLanguages = [];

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
        InitCamera();
        WireEvents();
        SwitchTab(0);
        RefreshProfiles();
        RefreshDevices(requestPermission: false);
        RenderQueue();
        RefreshSaveGameList();
        AddLog("ChisFlash Water Android 已启动（与桌面端共用完整 Form1 会话引擎）。");

        clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clockTimer.Tick += (_, _) => RtcPhoneText.Text = $"手机当前时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}";
        clockTimer.Start();
    }

    private void WireEvents()
    {
        NavCart.Click += (_, _) => SwitchTab(0);
        NavSaves.Click += (_, _) => { SwitchTab(1); RefreshSaveGameList(); };
        NavPeripherals.Click += (_, _) => SwitchTab(2);
        NavSettings.Click += (_, _) => SwitchTab(3);

        BtnCancelOp.Click += (_, _) => activeCts?.Cancel();

        // Tab 0: 卡带与烧录
        BtnRefreshUsb.Click += async (_, _) => await RunSafe(RefreshAndAuthorizeUsbAsync);
        DevicePicker.SelectionChanged += (_, _) => OnDeviceSelectionChanged();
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
        BtnClearQueue.Click += async (_, _) =>
        {
            if (!session.HasContent) return;
            bool ok = await ShowConfirmAsync("清空工作区", "将移除当前工作区中的所有项目，是否继续？", destructive: true);
            if (!ok) return;
            session.Clear();
            selectedRowIndex = -1;
            RenderQueue();
            RefreshSaveGameList();
            AddLog("已清空工作区。");
        };
        BtnExportImage.Click += async (_, _) => await RunSafe(ExportImageAsync);
        BtnStartBurn.Click += async (_, _) => await RunSafe(BurnAsync);

        // Tab 1: 存档
        BtnPickSaveDir.Click += (_, _) => App.Activity?.OpenFolderPicker(MainActivity.RequestSaveTreeCode);
        BtnRefreshSaveDir.Click += async (_, _) => { if (saveTreeUri is not null) await RunSafe(() => RefreshSaveDirListAsync(saveTreeUri)); };
        BtnExportSave.Click += async (_, _) => await RunSafe(ExportSelectedSaveAsync);
        BtnImportSave.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestSaveFileCode, "*/*");
        BtnClearSave.Click += async (_, _) => await RunSafe(ClearSelectedSaveAsync);

        // Tab 2: 外设（口袋相机 + RTC + 陀螺仪/震感）
        WireCameraEvents();
        BtnReadRtc.Click += async (_, _) => await RunSafe(ReadRtcAsync);
        BtnMeasureRtc.Click += async (_, _) => await RunSafe(MeasureGbaRtcAsync);
        BtnSyncRtc.Click += async (_, _) => await RunSafe(SyncRtcAsync);
        BtnReadGyro.Click += async (_, _) => await RunSafe(ReadGyroAsync);
        BtnReadTilt.Click += async (_, _) => await RunSafe(ReadTiltAsync);
        BtnQueryHaptics.Click += async (_, _) => await RunSafe(QueryHapticsAsync);
        BtnWriteHaptics.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestHapticBankCode, "*/*");

        // Tab 3: 设置
        LangPicker.SelectionChanged += (_, _) => OnLanguageChanged();
        BtnCoverSource.Click += (_, _) => CycleCoverSource();
        ChkWaitcnt.IsCheckedChanged += (_, _) => AppConfigService.SaveWaitcntPatchEnabled(ChkWaitcnt.IsChecked == true);
        BtnPickFont.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestFontFileCode, "*/*");
        BtnClearCache.Click += (_, _) => { App.Activity?.ClearSafCache(); AddLog("已清理 SAF 临时缓存。"); };
        BtnClearLog.Click += (_, _) => { logs.Clear(); LogBox.Text = ""; };

        // 系统事件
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
            UpdateCoverSourceButton();
            string? savedFont = AppConfigService.LoadGbcFontName();
            if (!string.IsNullOrWhiteSpace(savedFont))
            {
                FontPathText.Text = $"GB/MIX 字体：{savedFont}";
                session.FontPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", savedFont);
            }
        }
        finally { updatingUi = false; }
    }

    private void OnLanguageChanged()
    {
        if (updatingUi || LangPicker.SelectedIndex < 0 || LangPicker.SelectedIndex >= availableLanguages.Length) return;
        var chosen = availableLanguages[LangPicker.SelectedIndex];
        AppConfigService.SaveLanguageCode(chosen.Code);
        LocalizedText.Initialize(chosen);
        RefreshProfiles();
        RenderQueue();
        AddLog($"界面语言已切换为：{chosen.DisplayName}");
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
            AddLog("正在执行上一项操作，请稍候。");
            return;
        }
        busy = true;
        activeCts?.Dispose();
        activeCts = new CancellationTokenSource();
        if (showProgress)
        {
            ProgressHost.IsVisible = true;
            ProgressBarMain.IsIndeterminate = true;
            ProgressStageText.Text = "处理中…";
            ProgressDetailText.Text = "";
        }
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            AddLog("操作已取消。");
        }
        catch (Exception ex)
        {
            AddLog($"错误：{ex.Message}");
            ShowNoticeModal("操作失败", ex.Message);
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
        ProgressStageText.Text = string.IsNullOrWhiteSpace(p.Stage) ? "处理中…" : p.Stage;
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
            SaveDirText.Text = $"存档目录：{uri.LastPathSegment ?? uri.ToString()}";
            AddLog($"已授权模拟器存档目录：{uri.LastPathSegment}");
            _ = RunSafe(() => RefreshSaveDirListAsync(uri));
            return;
        }
        if (requestCode == MainActivity.RequestRomTreeCode)
        {
            romTreeUri = uri;
            RomDirText.Text = $"ROM 扫描目录：{uri.LastPathSegment ?? uri.ToString()}";
            AddLog($"开始递归扫描 ROM 目录：{uri.LastPathSegment}…");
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
            AddLog($"已保存文件：{label}（{data.Length:N0} 字节）");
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
        FontPathText.Text = $"GB/MIX 字体：{name}";
        RenderPreview();
        AddLog($"已导入字体：{name}");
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
        AddLog($"在线封面源已切换为：{next}");
    }

    private void UpdateCoverSourceButton()
    {
        BtnCoverSource.Content = AppConfigService.LoadOnlineCoverSource() switch
        {
            OnlineCoverSourceMode.Libretro => "libretro 官方",
            OnlineCoverSourceMode.Off => "仅本地",
            _ => "CDN 加速",
        };
    }

    private void AddLog(string msg)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        logs.Insert(0, line);
        if (logs.Count > 120) logs.RemoveAt(logs.Count - 1);
        LogBox.Text = string.Join("\n", logs);
    }

    // ─── 统一内嵌模态弹窗层（供 UI 线程和 Form1 工作线程回调共用）───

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
        }, ("知道了", "primary", CloseModal));
    }

    private Task<bool> ShowConfirmAsync(string title, string message, bool destructive = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        ShowModal(title, body =>
        {
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20 });
        },
        ("取消", "", () => { CloseModal(); tcs.TrySetResult(false); }),
        ("继续", destructive ? "danger" : "primary", () => { CloseModal(); tcs.TrySetResult(true); }));
        return tcs.Task;
    }

    private bool ConfirmFromWorker(string message)
    {
        if (Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException("设备确认提示必须在工作线程中调用。");
        return Dispatcher.UIThread.InvokeAsync(() => ShowConfirmAsync("确认操作", message, destructive: true)).GetAwaiter().GetResult();
    }

    private bool? ConfirmRtcSyncFromWorker(string message)
    {
        if (Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException("RTC 确认提示必须在工作线程中调用。");
        return Dispatcher.UIThread.InvokeAsync(() =>
        {
            var tcs = new TaskCompletionSource<bool?>();
            ShowModal("检测到 RTC 时钟尾标", body =>
            {
                body.Children.Add(new TextBlock
                {
                    Text = message.Replace("\\n", "\n"),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    LineHeight = 20,
                });
            },
            ("取消", "", () => { CloseModal(); tcs.TrySetResult(null); }),
            ("仅写存档", "", () => { CloseModal(); tcs.TrySetResult(false); }),
            ("同步时钟", "primary", () => { CloseModal(); tcs.TrySetResult(true); }));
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
