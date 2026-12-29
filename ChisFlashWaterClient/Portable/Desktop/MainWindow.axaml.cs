using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Profile = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient.Desktop;

internal enum FooterNoticeKind { Normal, Success, Warning }
internal sealed record FooterCompletionNotice(FooterNoticeKind Kind, string StatusText, string RateText, string BadgeText);

public sealed partial class MainWindow : Window
{
    private static readonly DataFormat<string> RowDragFormat = DataFormat.CreateStringApplicationFormat("chisflash.workspace.row");
    private readonly Form1 session;
    private readonly RollingLogBuffer log = new(maxLines: 2000, newestFirst: false);
    private Point? rowDragStartPoint;
    private int rowDragSourceIndex = -1;
    private bool rowDragInProgress;
    private Border? dragOverHighlightBorder;
    private bool headerColumnsCustomized;
    private readonly DispatcherTimer logTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer rtcTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private GbaRtcFooter? lastGbaRtc;
    private double? lastMeasuredVirtualRtcSpeed;
    private Mbc3RtcFooter? lastMbc3Rtc;
    private GyroSample? lastGyroSample;
    private TiltSample? lastTiltSample;
    private OfficialGbaGyroSample? lastOfficialGyroSample;
    private ushort officialGyroZeroCenter = OfficialGbaGyroSample.DefaultZeroCenter;
    private bool officialGyroZeroCalibrated;
    private CancellationTokenSource? previewGyroMonitorCts;
    private Task previewGyroMonitorTask = Task.CompletedTask;
    private bool previewGyroMonitorActive;
    private bool previewGyroSensorLost;
    private bool updating;
    private bool busy;
    private bool logChanged;
    private bool canCancel;
    private bool closeAfterOperation;
    private long activeOperationId;
    private string? postScanStatusMessage;
    private CancellationTokenSource? operation;
    private readonly IReadOnlyList<UiLanguage> languages;
    private readonly string themeConfigPath;
    private ProgrammerModule?[] modules = [];
    private readonly int[] capacities = [32, 64, 128, 256, 512, 640];
    private string? selectedHapticBankPath;
    private HapticBankValidationResult? selectedHapticBankValidation;
    private HapticBankParseResult? selectedHapticBankParsed;

    internal void SetSelectedHapticBankForPreview(string path, string json)
    {
        selectedHapticBankPath = path;
        selectedHapticBankParsed = HapticBankCodec.ParseBankJson(json);
        selectedHapticBankValidation = new(true, null, selectedHapticBankParsed.Schema,
            selectedHapticBankParsed.Sha256, selectedHapticBankParsed.Capacity, selectedHapticBankParsed.FileCrcs.Count);
    }
    private bool syncHapticOnBurn;
    private FooterCompletionNotice? pendingCompletionNotice;
    private FooterCompletionNotice? activeCompletionNotice;
    internal bool SuppressSystemNotifications { get; set; }
    private GameRow? Selected => Games.SelectedItem as GameRow;
    internal Form1 Session => session;

    private async Task OpenEmulatorPreviewAsync(bool preferSelectedGame)
    {
        if (!session.CanLaunchEmulatorPreview(Selected?.Index ?? -1, preferSelectedGame))
        {
            ShowError(new InvalidOperationException(TClient("preview_unavailable_hint", "No offline menu or local ROM is available to preview.")));
            return;
        }
        var dialog = new EmulatorPreviewDialog(session, this, Selected?.Index ?? -1, preferSelectedGame);
        await dialog.ShowDialog(this);
    }

    public MainWindow() : this(true) { }

    internal MainWindow(bool discover, string? themeConfigPath = null)
    {
        InitializeComponent();
        SuppressSystemNotifications = !discover;
        VersionLabel.Text = DesktopApp.DisplayVersion;
        AddLog($"ChisFlash Water {DesktopApp.DisplayVersion} · {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}");
        this.themeConfigPath = themeConfigPath ?? AppConfigService.ConfigPath;
        session = new Form1
        {
            Confirm = ConfirmFromWorker,
            ConfirmRtcSync = ConfirmRtcSyncFromWorker,
            Log = message => Dispatcher.UIThread.Post(() => AddLog(message)),
            ProgressLog = (key, message) => Dispatcher.UIThread.Post(() => AddProgressLog(key, message)),
            Progress = value => Dispatcher.UIThread.Post(() => ShowProgress(value)),
        };
        session.FontPath = AppConfigService.LoadGbcFontName();
        languages = LanguageService.LoadAvailableLanguages();
        Languages.ItemsSource = languages;
        Languages.SelectedIndex = languages.ToList().FindIndex(l => l.Code == LocalizedText.CurrentLanguage.Code);
        Sizes.ItemsSource = capacities.Select(c => $"{c} MiB").ToArray();
        Ports.ItemsSource = new[] { new DeviceChoice("", "", null, TClient("desk_offline", "Offline")) };
        Ports.SelectedIndex = 0;
        WireCommands();
        Localize();
        ThemePicker.SelectionChanged += (_, _) =>
        {
            if (updating || ThemePicker.SelectedItem is not DesktopTheme theme) return;
            theme.Apply();
            try { theme.Save(this.themeConfigPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError(ex); }
        };
        Render();
        Status.Text = TClient("desk_ready_offline", "Ready to edit offline or connect a programmer.");
        Opened += async (_, _) =>
        {
            logTimer.Start();
            rtcTimer.Start();
            if (discover)
            {
                await Run(() => RefreshDevices(false));
                await ShowReleaseNotesOnFirstLaunchAsync();
                if (AppConfigService.LoadClientAutoUpdate())
                    _ = CheckForUpdatesAsync(showResult: false);
                if (AppConfigService.LoadGbaMenuAutoSync())
                    _ = AutoSyncGbaMenuAsync();
            }
        };
        logTimer.Tick += (_, _) => FlushLog();
        rtcTimer.Tick += (_, _) => RefreshGpioClockTextOnly();
        Closing += (_, args) =>
        {
            previewGyroMonitorCts?.Cancel();
            if (!busy) return;
            args.Cancel = true;
            closeAfterOperation = true;
            if (canCancel) RequestCancellation();
        };
        Closed += (_, _) =>
        {
            previewGyroMonitorCts?.Cancel();
            CancelAutoOnlineCoverFetch();
            CancelAutoGbaMenuSync();
            logTimer.Stop();
            rtcTimer.Stop();
            (Preview.Source as IDisposable)?.Dispose();
            session.Dispose();
        };
    }

    private void WireCommands()
    {
        Refresh.Click += async (_, _) => await Run(() => RefreshDevices(true));
        Analyze.Click += async (_, _) => await Run(Scan);
        Add.Click += async (_, _) => await Run(() => AddGames(false));
        ConfigButton.Click += async (_, _) => await Run(OpenCartridgeConfig);
        MenuButton.Click += async (_, _) => await Run(AddMenu);
        RemoveButton.Click += async (_, _) => await Run(RemoveSelected);
        ClearButton.Click += async (_, _) => await Run(ClearWorkspace);
        EditButton.Click += async (_, _) => await Run(EditSelectedOrMenuRow);
        ExportGameButton.Click += async (_, _) => await Run(ExportGame);
        ExportButton.Click += async (_, _) => await Run(ExportImage, true);
        SaveButton.Click += async (_, _) => await Run(ExportSave);
        MatchCoversButton.Click += async (_, _) => await Run(BatchFetchOnlineCovers, true);
        ManageCoversButton.Click += async (_, _) => await Run(OpenCoverManagerDialog);
        WaitcntAllCheck.Click += (_, _) =>
        {
            if (updating || busy) return;
            session.ToggleAllWaitcntPatches();
            Render();
        };
        Up.Click += async (_, _) => await Shift(-1);
        Down.Click += async (_, _) => await Shift(1);
        BurnButton.Click += async (_, _) =>
        {
            if (!busy) await Run(ProgramCard, true);
            else if (canCancel) RequestCancellation();
        };
        LogButton.Click += (_, _) => { LogBox.IsVisible = !LogBox.IsVisible; FlushLog(); };
        ClearLogButton.Click += (_, _) =>
        {
            log.Clear();
            LogBox.Text = "";
            logChanged = false;
        };
        HeaderGrid.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Source is GridSplitter || (e.Source as Visual)?.FindAncestorOfType<GridSplitter>(includeSelf: true) is not null)
            {
                headerColumnsCustomized = true;
                SyncVisibleRowColumnWidths();
            }
        }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        HeaderGrid.LayoutUpdated += (_, _) =>
        {
            if (headerColumnsCustomized) SyncVisibleRowColumnWidths();
        };
        Preview.PointerPressed += async (_, e) =>
        {
            if (busy || e.GetCurrentPoint(Preview).Properties.IsRightButtonPressed) return;
            e.Handled = true;
            if (session.CanLaunchEmulatorPreview(Selected?.Index ?? -1))
            {
                await OpenEmulatorPreviewAsync(preferSelectedGame: false);
                return;
            }
            await OpenStaticPreviewDialogAsync();
        };
        previewEmuItem = new MenuItem { Header = TClient("preview_open_emulator", "Emulator preview…") };
        previewEmuItem.Click += async (_, _) => { if (!busy) await OpenEmulatorPreviewAsync(preferSelectedGame: false); };
        previewStaticItem = new MenuItem { Header = TClient("desk_static_preview_enlarge", "Enlarge static preview…") };
        previewStaticItem.Click += async (_, _) => { if (!busy) await OpenStaticPreviewDialogAsync(); };
        Preview.ContextMenu = new ContextMenu
        {
            ItemsSource = new object[] { previewEmuItem, previewStaticItem },
        };
        GpioCard.PointerPressed += async (_, e) =>
        {
            if (busy) return;
            e.Handled = true;
            await Run(OpenGpioCard);
        };
        Languages.SelectionChanged += (_, _) =>
        {
            if (updating || busy || Languages.SelectedItem is not UiLanguage value) return;
            try
            {
                LocalizedText.SetCurrent(value);
                Localize();
                Render();
                if (activeCompletionNotice is null) Status.Text = TClient("desk_ready", "Ready");
            }
            catch (Exception ex) { ShowError(ex); }
        };
        Ports.SelectionChanged += async (_, _) =>
        {
            if (updating || busy) return;
            await Run(() => ChangeDevice(null));
        };
        Modules.SelectionChanged += async (_, _) =>
        {
            if (updating || busy || Modules.SelectedIndex < 0) return;
            await Run(() => ChangeDevice(modules[Modules.SelectedIndex]));
        };
        Modes.SelectionChanged += async (_, _) =>
        {
            if (updating || busy || Modes.SelectedIndex < 0) return;
            await Run(async () =>
            {
                if (!await DiscardChanges()) return;
                session.ManualProfile = false;
                ClearCachedSensorSamples();
                session.SetMode(Modes.SelectedIndex == 1);
            });
        };
        Profiles.SelectionChanged += async (_, _) =>
        {
            if (updating || busy || Profiles.SelectedItem is not ComboBoxItem { Tag: Profile selected }) return;
            await Run(async () =>
            {
                if (selected == session.Profile && session.ManualProfile) return;
                if (selected != session.Profile && session.ShouldPromptDiscardOnProfileSwitch(selected) && !await DiscardChanges()) return;
                session.ManualProfile = selected != Profile.GbcUnselected;
                if (selected != session.Profile)
                {
                    ClearCachedSensorSamples();
                    session.SelectProfile(selected);
                    if (selected == Profile.WaterLinkMultiNor) session.CapacityMiB = 640;
                    else if (session.CapacityMiB == 640) session.CapacityMiB = 128;
                }
            });
        };
        Sizes.SelectionChanged += (_, _) =>
        {
            if (!updating && !busy && Sizes.SelectedIndex >= 0)
            {
                session.CapacityMiB = capacities[Sizes.SelectedIndex];
                Render();
            }
        };
        Games.SelectionChanged += (_, _) => { if (!updating && !busy) UpdateActions(); };
        Games.DoubleTapped += async (_, _) =>
        {
            if (Selected is not { Disabled: false } row || busy) return;
            if (row.Empty) return; // 空行已在 Tapped 单击中响应，避免双弹
            await Run(row.Index < 0 ? (session.IsFixed && session.CanEditMenuHeaderTitle(out _, out _, out _) ? EditMenuHeaderTitleDialog : AddMenu) : EditRow);
        };
        Games.Tapped += async (_, e) =>
        {
            if (busy || e.Source is not Control { DataContext: GameRow row } || row.Disabled || !row.Empty) return;
            await Run(() => row.Index < 0 ? AddMenu() : AddGames(session.IsFixed));
        };
        Games.KeyDown += async (_, e) =>
        {
            if (busy || Selected is null) return;
            if (e.Key == Key.Delete)
            {
                e.Handled = true;
                await Run(RemoveSelected);
                return;
            }
            if (e.Key == Key.F2 && !Selected.Disabled && !Selected.Empty)
            {
                e.Handled = true;
                await Run(EditSelectedOrMenuRow);
                return;
            }
            if (e.Key == Key.Space && Selected.Index >= 0 && !Selected.Empty && !Selected.Disabled)
            {
                if (session.IsMix)
                {
                    e.Handled = true;
                    session.SetMixGameEnabled(Selected.Index, !Selected.IsChecked);
                    Render();
                    return;
                }
                if (session.CanToggleRowWaitcnt(Selected.Index))
                {
                    e.Handled = true;
                    session.ToggleRowWaitcnt(Selected.Index);
                    Render();
                    return;
                }
            }
            if (e.KeyModifiers == KeyModifiers.Alt && Selected.Index >= 0 && !Selected.Empty && session.CanReorder)
            {
                if (e.Key == Key.Up)
                {
                    e.Handled = true;
                    session.Move(Selected.Index, -1);
                    Render();
                }
                else if (e.Key == Key.Down)
                {
                    e.Handled = true;
                    session.Move(Selected.Index, 1);
                    Render();
                }
            }
        };
        Games.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var props = e.GetCurrentPoint(Games).Properties;
            if (props.IsRightButtonPressed && e.Source is Control { DataContext: GameRow row })
            {
                Games.SelectedItem = row;
                return;
            }
            if (props.IsLeftButtonPressed && !busy && session.CanReorder &&
                e.Source is Visual srcVisual &&
                srcVisual.FindAncestorOfType<CheckBox>(includeSelf: true) is null &&
                srcVisual.FindAncestorOfType<Button>(includeSelf: true) is null &&
                srcVisual.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) is null &&
                e.Source is Control { DataContext: GameRow dragRow } && dragRow.Index >= 0 && !dragRow.Empty && !dragRow.Disabled)
            {
                rowDragStartPoint = e.GetPosition(Games);
                rowDragSourceIndex = dragRow.Index;
            }
            else
            {
                rowDragStartPoint = null;
                rowDragSourceIndex = -1;
            }
        }, RoutingStrategies.Tunnel);
        Games.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (busy || rowDragInProgress || rowDragStartPoint is null || rowDragSourceIndex < 0) return;
            if (!e.GetCurrentPoint(Games).Properties.IsLeftButtonPressed)
            {
                rowDragStartPoint = null;
                rowDragSourceIndex = -1;
                return;
            }
            var cur = e.GetPosition(Games);
            if (Math.Abs(cur.X - rowDragStartPoint.Value.X) < 6 && Math.Abs(cur.Y - rowDragStartPoint.Value.Y) < 6)
                return;
            int sourceIndex = rowDragSourceIndex;
            rowDragStartPoint = null;
            rowDragSourceIndex = -1;
            rowDragInProgress = true;
            try
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.Create(RowDragFormat, sourceIndex.ToString()));
                await DragDrop.DoDragDropAsync(e, transfer, DragDropEffects.Move);
            }
            finally
            {
                ClearDragOverHighlight();
                rowDragInProgress = false;
            }
        }, RoutingStrategies.Tunnel);
        Games.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            rowDragStartPoint = null;
            rowDragSourceIndex = -1;
        }, RoutingStrategies.Tunnel);
        DropArea.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (busy)
            {
                e.DragEffects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            if (e.DataTransfer.Contains(RowDragFormat))
            {
                var hitItem = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
                var hitRow = (e.Source as Control)?.DataContext as GameRow ?? hitItem?.DataContext as GameRow;
                if (hitRow is { Index: >= 0, Empty: false, Disabled: false } && session.CanReorder)
                {
                    e.DragEffects = DragDropEffects.Move;
                    SetDragOverHighlight(hitItem?.FindDescendantOfType<Border>());
                }
                else
                {
                    e.DragEffects = DragDropEffects.None;
                    ClearDragOverHighlight();
                }
                e.Handled = true;
                return;
            }
            ClearDragOverHighlight();
            if (e.DataTransfer.Contains(DataFormat.File))
            {
                var hitRow = (e.Source as Control)?.DataContext as GameRow
                    ?? (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as GameRow;
                e.DragEffects = session.CanDropToRow(hitRow, out string? _) ? DragDropEffects.Copy : DragDropEffects.None;
            }
            else
            {
                e.DragEffects = DragDropEffects.None;
            }
            e.Handled = true;
        });
        DropArea.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearDragOverHighlight());
        DropArea.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            ClearDragOverHighlight();
            if (busy) return;
            if (e.DataTransfer.Contains(RowDragFormat))
            {
                string? rawIdx = e.DataTransfer.TryGetValue(RowDragFormat);
                var hitItem = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
                var hitRow = (e.Source as Control)?.DataContext as GameRow ?? hitItem?.DataContext as GameRow;
                if (int.TryParse(rawIdx, out int fromIdx) && hitRow is { Index: >= 0, Empty: false, Disabled: false } && session.CanReorder)
                {
                    if (session.MoveTo(fromIdx, hitRow.Index))
                        Render();
                }
                return;
            }
            var targetRow = (e.Source as Control)?.DataContext as GameRow
                ?? (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as GameRow;
            if (!session.CanDropToRow(targetRow, out string? rejectReason))
            {
                if (!string.IsNullOrWhiteSpace(rejectReason))
                {
                    AddLog(rejectReason);
                    Status.Text = rejectReason;
                }
                return;
            }
            string[] paths = GbaMultiMenuBuilder.Services.RomArchiveImportService.SortPathsNaturally(
                e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>() ?? []);
            if (paths.Length > 0)
            {
                await Run(async () =>
                {
                    var report = session.IsFixed && targetRow is not null
                        ? await Task.Run(() => session.ImportToFixedSlot(paths, targetRow.Index == -1 ? 0 : targetRow.Index + 1))
                        : await Task.Run(() => session.ImportWithReport(paths));
                    if (report.SkippedDuplicates.Count > 0 || report.FailedFiles.Count > 0)
                        AddLog(TfClient("desk_import_summary_fmt", "Import result: {0} added, {1} duplicate skipped, {2} failed",
                            report.AddedCount, report.SkippedDuplicates.Count, report.FailedFiles.Count));
                });
                await PromptCoverCsvNormalizationIfNeededAsync();
                StartAutoOnlineCoverFetchIfNeeded();
            }
        });
    }

    internal void ApplyFooterNotice(FooterCompletionNotice? notice)
    {
        if (notice is null || notice.Kind == FooterNoticeKind.Normal)
        {
            ClearCompletionNotice();
            return;
        }
        bool isWarn = notice.Kind == FooterNoticeKind.Warning;
        activeCompletionNotice = notice;
        StatusFooter.Classes.Set("burn-done", !isWarn);
        StatusPill.Classes.Set("pill-success", !isWarn);
        StatusPill.Classes.Set("pill-warn", isWarn);
        DoneHeaderBadge.Classes.Set("pill-warn", isWarn);
        Status.Text = notice.StatusText;
        Rate.Text = notice.RateText;
        Meter.IsIndeterminate = false;
        Meter.Value = 100;
        DoneHeaderText.Text = notice.BadgeText;
        DoneHeaderBadge.IsVisible = true;
    }

    internal void ClearCompletionNotice()
    {
        activeCompletionNotice = null;
        StatusFooter.Classes.Set("burn-done", false);
        StatusPill.Classes.Set("pill-success", false);
        StatusPill.Classes.Set("pill-warn", false);
        DoneHeaderBadge.Classes.Set("pill-warn", false);
        DoneHeaderBadge.IsVisible = false;
    }

    private void NotifyBurnCompleted()
    {
        if (SuppressSystemNotifications || !OperatingSystem.IsWindows()) return;
        try { _ = MessageBeep(MbIconAsterisk); } catch { }
        if (IsActive) return;
        try
        {
            if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != 0)
            {
                var info = new FlashWindowInfo
                {
                    Size = (uint)Marshal.SizeOf<FlashWindowInfo>(),
                    Hwnd = hwnd,
                    Flags = FlashwTray | FlashwTimerNoFg,
                    Count = 3,
                    Timeout = 0,
                };
                _ = FlashWindowEx(ref info);
            }
        }
        catch { }
    }

    private const uint MbIconAsterisk = 0x00000040;
    private const uint FlashwTray = 0x00000002;
    private const uint FlashwTimerNoFg = 0x0000000C;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashWindowInfo
    {
        public uint Size;
        public nint Hwnd;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashWindowInfo pwfi);

    private void RequestCancellation()
    {
        operation?.Cancel();
        BurnButton.IsEnabled = false;
        Status.Text = TClient("desk_cancelling", "Cancelling…");
    }

    private void BeginSessionOperation()
    {
        session.BeginOperation();
        activeOperationId = session.OperationId;
    }

    private void ClearCachedSensorSamples()
    {
        lastGyroSample = null;
        lastTiltSample = null;
        lastOfficialGyroSample = null;
        officialGyroZeroCalibrated = false;
        officialGyroZeroCenter = OfficialGbaGyroSample.DefaultZeroCenter;
        previewGyroSensorLost = false;
    }

    private async Task StopPreviewGyroMonitorAsync()
    {
        var cts = previewGyroMonitorCts;
        var task = previewGyroMonitorTask;
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        try { await task; } catch { }
        if (ReferenceEquals(previewGyroMonitorCts, cts))
        {
            previewGyroMonitorCts = null;
            previewGyroMonitorActive = false;
        }
        try { cts.Dispose(); } catch { }
    }

    private void MaybeStartPreviewGyroMonitor()
    {
        if (busy || closeAfterOperation || SuppressSystemNotifications ||
            previewGyroMonitorCts is not null || !session.SupportsLiveGyroPreviewCard)
            return;

        var cts = new CancellationTokenSource();
        previewGyroMonitorCts = cts;
        previewGyroMonitorActive = true;
        UpdateGpioCard(CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()));

        previewGyroMonitorTask = Task.Run(async () =>
        {
            const int LossThreshold = 3;
            int consecutiveMisses = 0;
            bool reportedLost = false;
            bool exitedByError = false;
            try
            {
                using var proto = session.OpenSensorSession();
                while (!cts.Token.IsCancellationRequested)
                {
                    ushort? zero = officialGyroZeroCalibrated ? officialGyroZeroCenter : null;
                    var reading = session.ReadActiveCartSensor(proto, zero);
                    if (cts.Token.IsCancellationRequested) break;

                    if (reading.IsDetected)
                    {
                        consecutiveMisses = 0;
                        reportedLost = false;
                        if (reading.Kind == CartridgeSensorKind.OfficialGbaGpioGyro && reading.OfficialGyro is { } og)
                        {
                            if (!officialGyroZeroCalibrated)
                            {
                                officialGyroZeroCenter = og.Adc12;
                                officialGyroZeroCalibrated = true;
                                og = og with { ZeroCenter = og.Adc12 };
                            }
                            var captured = og;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(previewGyroMonitorCts, cts)) return;
                                previewGyroSensorLost = false;
                                lastOfficialGyroSample = captured;
                                UpdateGpioCard(CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()));
                            });
                        }
                        else if (reading.Kind == CartridgeSensorKind.ChisSramGyro && reading.ChisGyro is { } g)
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(previewGyroMonitorCts, cts)) return;
                                previewGyroSensorLost = false;
                                lastGyroSample = g;
                                UpdateGpioCard(CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()));
                            });
                        }
                        else if (reading.Kind == CartridgeSensorKind.ChisSramTilt && reading.ChisTilt is { } t)
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(previewGyroMonitorCts, cts)) return;
                                previewGyroSensorLost = false;
                                lastTiltSample = t;
                                UpdateGpioCard(CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()));
                            });
                        }
                    }
                    else
                    {
                        consecutiveMisses++;
                        if (consecutiveMisses >= LossThreshold && !reportedLost)
                        {
                            reportedLost = true;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(previewGyroMonitorCts, cts)) return;
                                previewGyroSensorLost = true;
                                lastOfficialGyroSample = null;
                                lastGyroSample = null;
                                lastTiltSample = null;
                                officialGyroZeroCalibrated = false;
                                UpdateGpioCard(CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()));
                            });
                        }
                    }

                    await Task.Delay(200, cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                exitedByError = true;
                // 静默退出后台预览采样（拔线/忙/端口被占用时不弹窗打扰）
            }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ReferenceEquals(previewGyroMonitorCts, cts)) return;
                    if (exitedByError && previewGyroMonitorActive)
                    {
                        previewGyroSensorLost = true;
                        lastOfficialGyroSample = null;
                        lastGyroSample = null;
                        lastTiltSample = null;
                        officialGyroZeroCalibrated = false;
                    }
                    previewGyroMonitorCts = null;
                    previewGyroMonitorActive = false;
                    UpdateGpioCard(CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()));
                });
            }
        }, cts.Token);
    }

    private async Task Run(Func<Task> action, bool cancellable = false)
    {
        if (busy) return;
        await StopPreviewGyroMonitorAsync();
        using var source = new CancellationTokenSource();
        operation = source;
        pendingCompletionNotice = null;
        postScanStatusMessage = null;
        ClearCompletionNotice();
        BeginSessionOperation();
        SetWorking(true, cancellable);
        try
        {
            await action();
            if (session.BuildPostOperationSpeedSummaryLog() is { } speedSummary)
                session.Log(speedSummary);
            if (pendingCompletionNotice is { } notice)
            {
                ApplyFooterNotice(notice);
                NotifyBurnCompleted();
            }
            else
            {
                Status.Text = string.IsNullOrWhiteSpace(postScanStatusMessage)
                    ? TClient("desk_ready", "Ready")
                    : postScanStatusMessage;
                Meter.Value = 100;
            }
        }
        catch (OperationCanceledException)
        {
            ClearCompletionNotice();
            Meter.Value = 0;
            Status.Text = TClient("desk_cancelled", "Cancelled");
            AddLog(Status.Text);
        }
        catch (Exception ex)
        {
            ClearCompletionNotice();
            Meter.Value = 0;
            ShowError(ex);
            await Ask(TClient("desk_op_failed", "Operation failed"), Status.Text ?? ex.Message, false, TClient("cfg_close", "Close"));
        }
        finally
        {
            pendingCompletionNotice = null;
            operation = null;
            SetWorking(false, false);
            if (closeAfterOperation) Close();
            else
            {
                Render();
                MaybeStartPreviewGyroMonitor();
            }
        }
    }

    private void ShowError(Exception ex)
    {
        Status.Text = session.IsMtpSession ? ex.Message : ex.GetBaseException().Message;
        AddLog(Status.Text);
    }

    private void SetWorking(bool working, bool cancellable)
    {
        busy = working;
        canCancel = working && cancellable;
        Commands.IsEnabled = Languages.IsEnabled = ThemePicker.IsEnabled = Connection.IsEnabled = Toolbar.IsEnabled =
            Games.IsEnabled = RowActions.IsEnabled = ExportButton.IsEnabled = !working;
        BurnButton.IsEnabled = !working || canCancel;
        BurnButton.Classes.Set("danger", canCancel);
        BurnButton.Content = canCancel ? TClient("desk_cancel", "Cancel") : TClient("desk_start_burn", "Start burn");
        Meter.IsIndeterminate = working;
        if (working)
        {
            Rate.Text = "";
            Status.Text = TClient("desk_working", "Working…");
        }
    }

    private void ShowProgress(TransferProgress value)
    {
        if (!busy || operation?.IsCancellationRequested == true) return;
        if (value.OperationId != 0 && value.OperationId != activeOperationId) return;
        Meter.IsIndeterminate = !value.Percent.HasValue;
        Meter.Value = value.Percent ?? 0;
        Status.Text = value.Stage;
        string speedText = value.BytesPerSecond is > 0 and var bps
            ? Form1.FormatThroughput(bps) + "    "
            : "";
        Rate.Text = speedText + (value.Percent.HasValue ? $"{value.Percent:F0}%" : "");
    }

    private void AddLog(string message)
    {
        log.Append($"{DateTime.Now:HH:mm:ss}   {message}");
        logChanged = true;
    }

    private void AddProgressLog(string key, string message)
    {
        log.AppendOrReplace(key, $"{DateTime.Now:HH:mm:ss}   {message}");
        logChanged = true;
    }

    private void FlushLog()
    {
        if (!logChanged || !LogBox.IsVisible) return;
        LogBox.Text = log.BuildText();
        LogBox.CaretIndex = LogBox.Text.Length;
        logChanged = false;
    }

    private void SetDragOverHighlight(Border? border)
    {
        if (ReferenceEquals(dragOverHighlightBorder, border)) return;
        ClearDragOverHighlight();
        if (border is not null)
        {
            border.Classes.Add("row-drag-over");
            dragOverHighlightBorder = border;
        }
    }

    private void ClearDragOverHighlight()
    {
        dragOverHighlightBorder?.Classes.Remove("row-drag-over");
        dragOverHighlightBorder = null;
    }

    private void SyncVisibleRowColumnWidths()
    {
        var srcCols = HeaderGrid.ColumnDefinitions;
        if (srcCols.Count < 9) return;
        foreach (var item in Games.GetVisualDescendants().OfType<ListBoxItem>())
        {
            var rowGrid = item.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Classes.Contains("cells"));
            if (rowGrid is null || rowGrid.ColumnDefinitions.Count != srcCols.Count) continue;
            for (int i = 0; i < srcCols.Count; i++)
            {
                double w = srcCols[i].ActualWidth;
                if (w <= 0) continue;
                bool isStarCol = i is 3 or 4 or 6 or 7;
                rowGrid.ColumnDefinitions[i].Width = isStarCol
                    ? new GridLength(w, GridUnitType.Star)
                    : new GridLength(w, GridUnitType.Pixel);
            }
        }
    }

    private async Task<bool> DiscardChanges() => !session.Changed ||
        await Confirm(TClient("desk_discard_changes", "Discard pending workspace changes and switch?"));

    private async Task RefreshDevices(bool active)
    {
        var choices = await Task.Run(() => session.Discover(active));
        var offline = new DeviceChoice("", "", null, TClient("desk_offline", "Offline"));
        var selected = choices.FirstOrDefault(c => c.Port == session.PortName && session.IsMtpSession)
            ?? (active ? choices.FirstOrDefault(c => c.Module != null)
                : choices.Count == 1 && choices[0].Module?.Protocol == ProgrammerProtocol.Mtp ? choices[0] : null);
        if (selected is not null && session.Changed && (selected.Module?.Protocol == ProgrammerProtocol.Mtp && !session.IsMtpSession ||
            session.IsGb && selected.Module?.ModeSupport == ProgrammerModeSupport.GbaOnly ||
            !session.IsGb && selected.Module?.ModeSupport == ProgrammerModeSupport.GbcOnly) && !await DiscardChanges())
            selected = null;
        updating = true;
        try
        {
            Ports.ItemsSource = new[] { offline }.Concat(choices).ToList();
            Ports.SelectedItem = selected ?? offline;
        }
        finally { updating = false; }
        session.SelectDevice(selected);
        if (selected is not null) await Task.Run(session.Connect);
        AddLog(choices.Any(c => c.Module?.Protocol == ProgrammerProtocol.Mtp || Ch347DeviceDiscovery.IsCh347Port(c.Port))
            ? MtpCartridgeSession.Text("mtp_found", choices.Count)
            : TfClient("desk_found_ports", "Found {0} serial ports.", choices.Count));
    }

    private async Task ChangeDevice(ProgrammerModule? manual)
    {
        var chosen = Ports.SelectedItem as DeviceChoice;
        if (chosen?.Port.Length == 0) chosen = null;
        var support = (manual ?? chosen?.Module)?.ModeSupport;
        if ((chosen?.Module?.Protocol == ProgrammerProtocol.Mtp && !session.IsMtpSession ||
            support == ProgrammerModeSupport.GbaOnly && session.IsGb || support == ProgrammerModeSupport.GbcOnly && !session.IsGb)
            && !await DiscardChanges())
        {
            updating = true;
            Ports.SelectedItem = Ports.Items.OfType<DeviceChoice>().FirstOrDefault(c => c.Port == (session.PortName ?? ""));
            updating = false;
            return;
        }
        lastMbc3Rtc = null;
        ClearCachedSensorSamples();
        var prevPort = session.PortName;
        var prevChoice = Ports.Items.OfType<DeviceChoice>().FirstOrDefault(c => c.Port == (prevPort ?? ""));
        var prevManual = session.Module;
        try
        {
            session.SelectDevice(chosen, manual);
            if (session.Module is not null) await Task.Run(session.Connect);
        }
        catch
        {
            try
            {
                if (prevChoice is { Port.Length: > 0 })
                    session.SelectDevice(prevChoice, prevManual == prevChoice.Module ? null : prevManual);
                else
                    session.SelectDevice(null);
            }
            catch { session.SelectDevice(null); }
            updating = true;
            try
            {
                Ports.SelectedItem = Ports.Items.OfType<DeviceChoice>().FirstOrDefault(c => c.Port == (session.PortName ?? ""));
            }
            finally { updating = false; }
            throw;
        }
    }

    private async Task Scan()
    {
        if (session.IsGb && session.Module is GbLinkProgrammer)
        {
            int choice = await Ask("GB-Link",
                TClient("desk_gblink_prompt", "Start the GBA with the slot empty. If the Cart Doctor GBC menu is running, reuse it."),
                false, TClient("desk_gblink_boot", "Multiboot"), TClient("desk_gblink_reuse", "Reuse menu"), TClient("desk_cancel", "Cancel"));
            if (choice is not (1 or 2)) throw new OperationCanceledException();
            if (choice == 1) await Task.Run(session.BootGbLink);
            if (!await Confirm(TClient("desk_gblink_insert", "Wait for the GBC menu, keep the GBA on and insert the cartridge."))) throw new OperationCanceledException();
        }
        AddLog(TClient("desk_analyze", "Analyze cart"));
        ClearCachedSensorSamples();
        await session.AnalyzeAsync(true);
        lastMbc3Rtc = session.Scan?.DetectedGbcRtcFooter;
        if (!session.HasCartResponse) throw new IOException(TClient("desk_no_nor_id", "No valid NOR ID."));
        if (session.EvaluateScanAdvice().FirstOrDefault() is { } firstAdvice)
            postScanStatusMessage = firstAdvice.Message;
    }

    private async Task OpenStaticPreviewDialogAsync()
    {
        if (Preview.Source is not { } image) return;
        var badge = session.DescribeMenuPreviewState();
        var enlarged = new Avalonia.Controls.Image { Source = image, Height = 430 };
        Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(enlarged, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        var previewPanel = new StackPanel { Spacing = 12 };
        previewPanel.Children.Add(enlarged);
        var btnRow = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8 };
        var dlg = Dialog(badge.DetailText, previewPanel, 700);
        if (session.CanExportCurrentLkBackground())
        {
            var expBtn = new Button { Content = TClient("desk_menu_export_bg", "Export LK background…") };
            expBtn.Click += async (_, _) => { dlg.Close(); await Run(ExportBackground); };
            btnRow.Children.Add(expBtn);
        }
        if (session.CanReplaceLkBackground(out bool _, out string _))
        {
            var repBtn = new Button { Content = TClient("desk_menu_change_bg", "Change LK background…") };
            repBtn.Click += async (_, _) => { dlg.Close(); await Run(ChooseBackground); };
            btnRow.Children.Add(repBtn);
        }
        if (session.IsGb && session.HasMenu && !session.IsFixed)
        {
            var gbBtn = new Button { Content = TClient("desk_menu_gbc_preview", "GBC preview & font…") };
            gbBtn.Click += async (_, _) => { dlg.Close(); await Run(OpenGbcMenuPreviewDialog); };
            btnRow.Children.Add(gbBtn);
        }
        if (btnRow.Children.Count > 0)
            previewPanel.Children.Add(btnRow);
        await dlg.ShowDialog(this);
    }

    private void OnRowCheckClicked(object? sender, RoutedEventArgs e)
    {
        if (updating || busy || sender is not CheckBox { Tag: int index } box || !session.IsMix) return;
        try
        {
            session.SetMixGameEnabled(index, box.IsChecked == true);
            Render();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private Task EditSelectedOrMenuRow() =>
        Selected?.Index == -1 && session.CanEditMenuHeaderTitle(out _, out _, out _)
            ? EditMenuHeaderTitleDialog()
            : EditRow();
}
