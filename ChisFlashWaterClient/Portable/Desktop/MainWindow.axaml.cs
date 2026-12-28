using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Profile = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient.Desktop;

internal enum FooterNoticeKind { Normal, Success, Warning }
internal sealed record FooterCompletionNotice(FooterNoticeKind Kind, string StatusText, string RateText, string BadgeText);

public sealed partial class MainWindow : Window
{
    private readonly Form1 session;
    private readonly Queue<string> log = new();
    private readonly DispatcherTimer logTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer rtcTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private GbaRtcFooter? lastGbaRtc;
    private double? lastMeasuredVirtualRtcSpeed;
    private Mbc3RtcFooter? lastMbc3Rtc;
    private GyroSample? lastGyroSample;
    private TiltSample? lastTiltSample;
    private bool updating;
    private bool busy;
    private bool logChanged;
    private bool canCancel;
    private bool closeAfterOperation;
    private long activeOperationId;
    private CancellationTokenSource? operation;
    private readonly IReadOnlyList<UiLanguage> languages;
    private readonly string themeConfigPath;
    private Profile[] profiles = [];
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
            if (!busy) return;
            args.Cancel = true;
            closeAfterOperation = true;
            if (canCancel) RequestCancellation();
        };
        Closed += (_, _) =>
        {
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
        EditButton.Click += async (_, _) => await Run(EditRow);
        ExportGameButton.Click += async (_, _) => await Run(ExportGame);
        ExportButton.Click += async (_, _) => await Run(ExportImage, true);
        SaveButton.Click += async (_, _) => await Run(ExportSave);
        MatchCoversButton.Click += async (_, _) => await Run(BatchFetchOnlineCovers, true);
        ManageCoversButton.Click += async (_, _) => await Run(OpenCoverManagerDialog);
        Up.Click += async (_, _) => await Shift(-1);
        Down.Click += async (_, _) => await Shift(1);
        BurnButton.Click += async (_, _) =>
        {
            if (!busy) await Run(ProgramCard, true);
            else if (canCancel) RequestCancellation();
        };
        LogButton.Click += (_, _) => { LogBox.IsVisible = !LogBox.IsVisible; FlushLog(); };
        Preview.PointerPressed += async (_, e) =>
        {
            if (busy || Preview.Source is not { } image) return;
            e.Handled = true;
            var enlarged = new Avalonia.Controls.Image { Source = image, Height = 430 };
            Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(enlarged, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
            string title = session.Changed ? TClient("desk_preview_pending_title", "Pending preview") : TClient("desk_preview_installed_title", "Installed menu");
            await Dialog(title, enlarged, 700).ShowDialog(this);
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
                session.SetMode(Modes.SelectedIndex == 1);
            });
        };
        Profiles.SelectionChanged += async (_, _) =>
        {
            if (updating || busy || Profiles.SelectedIndex < 0) return;
            var selected = profiles[Profiles.SelectedIndex];
            await Run(async () =>
            {
                if (selected == session.Profile || !await DiscardChanges()) return;
                session.ManualProfile = selected != Profile.GbcUnselected;
                session.SelectProfile(selected);
                if (selected == Profile.WaterLinkMultiNor) session.CapacityMiB = 640;
                else if (session.CapacityMiB == 640) session.CapacityMiB = 128;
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
            await Run(row.Index < 0 ? AddMenu : row.Empty ? () => AddGames(true) : EditRow);
        };
        Games.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Delete || busy || Selected is null) return;
            e.Handled = true;
            await Run(RemoveSelected);
        };
        Games.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(Games).Properties.IsRightButtonPressed && e.Source is Control { DataContext: GameRow row })
                Games.SelectedItem = row;
        }, RoutingStrategies.Tunnel);
        DropArea.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = !busy && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        DropArea.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            if (busy) return;
            string[] paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
            if (paths.Length > 0)
            {
                await Run(() => Task.Run(() => session.Import(paths)));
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

    private async Task Run(Func<Task> action, bool cancellable = false)
    {
        if (busy) return;
        using var source = new CancellationTokenSource();
        operation = source;
        pendingCompletionNotice = null;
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
                Status.Text = TClient("desk_ready", "Ready");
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
            else Render();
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
        log.Enqueue($"{DateTime.Now:HH:mm:ss}   {message}");
        while (log.Count > 800) log.Dequeue();
        logChanged = true;
    }

    private void FlushLog()
    {
        if (!logChanged || !LogBox.IsVisible) return;
        LogBox.Text = string.Join(Environment.NewLine, log);
        LogBox.CaretIndex = LogBox.Text.Length;
        logChanged = false;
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
        AddLog(choices.Any(c => c.Module?.Protocol == ProgrammerProtocol.Mtp)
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
        session.SelectDevice(chosen, manual);
        if (session.Module is not null) await Task.Run(session.Connect);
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
        await session.AnalyzeAsync(true);
        lastMbc3Rtc = session.Scan?.DetectedGbcRtcFooter;
        if (!session.HasCartResponse) throw new IOException(TClient("desk_no_nor_id", "No valid NOR ID."));
    }
}
