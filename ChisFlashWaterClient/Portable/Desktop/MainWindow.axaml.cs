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

public sealed partial class MainWindow : Window
{
    private readonly Form1 session;
    private readonly Queue<string> log = new();
    private readonly DispatcherTimer logTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool updating;
    private bool busy;
    private bool logChanged;
    private bool canCancel;
    private bool closeAfterOperation;
    private CancellationTokenSource? operation;
    private readonly IReadOnlyList<UiLanguage> languages;
    private readonly string themeConfigPath;
    private Profile[] profiles = [];
    private ProgrammerModule?[] modules = [];
    private readonly int[] capacities = [32, 64, 128, 256, 512, 640];
    private GameRow? Selected => Games.SelectedItem as GameRow;
    internal Form1 Session => session;

    public MainWindow() : this(true) { }

    internal MainWindow(bool discover, string? themeConfigPath = null)
    {
        InitializeComponent();
        VersionLabel.Text = DesktopApp.DisplayVersion;
        AddLog($"ChisFlash Water {DesktopApp.DisplayVersion} · {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}");
        this.themeConfigPath = themeConfigPath ?? AppConfigService.ConfigPath;
        session = new Form1
        {
            Confirm = ConfirmFromWorker,
            Log = message => Dispatcher.UIThread.Post(() => AddLog(message)),
            Progress = value => Dispatcher.UIThread.Post(() => ShowProgress(value)),
        };
        session.FontPath = AppConfigService.LoadGbcFontName();
        languages = LanguageService.LoadAvailableLanguages();
        Languages.ItemsSource = languages;
        Languages.SelectedIndex = languages.ToList().FindIndex(l => l.Code == LocalizedText.CurrentLanguage.Code);
        Sizes.ItemsSource = capacities.Select(c => $"{c} MiB").ToArray();
        Ports.ItemsSource = new[] { new DeviceChoice("", "", null, L("离线", "Offline")) };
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
        Status.Text = L("就绪，可离线编辑或连接烧录器。", "Ready to edit offline or connect a programmer.");
        Opened += async (_, _) =>
        {
            logTimer.Start();
            if (discover) await Run(() => RefreshDevices(false));
        };
        logTimer.Tick += (_, _) => FlushLog();
        Closing += (_, args) =>
        {
            if (!busy) return;
            args.Cancel = true;
            closeAfterOperation = true;
            if (canCancel) RequestCancellation();
        };
        Closed += (_, _) =>
        {
            logTimer.Stop();
            (Preview.Source as IDisposable)?.Dispose();
            session.Dispose();
        };
    }

    private void WireCommands()
    {
        Refresh.Click += async (_, _) => await Run(() => RefreshDevices(true));
        Analyze.Click += async (_, _) => await Run(() => Scan(true));
        Configuration.Click += async (_, _) => await Run(() => Scan(false));
        Add.Click += async (_, _) => await Run(() => AddGames(false));
        MenuButton.Click += async (_, _) => await Run(AddMenu);
        RemoveButton.Click += async (_, _) => await Run(RemoveSelected);
        ClearButton.Click += async (_, _) => await Run(ClearWorkspace);
        EditButton.Click += async (_, _) => await Run(EditRow);
        ExportGameButton.Click += async (_, _) => await Run(ExportGame);
        ExportButton.Click += async (_, _) => await Run(ExportImage, true);
        SaveButton.Click += async (_, _) => await Run(ExportSave);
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
            string title = session.Changed ? L("待写入预览", "Pending preview") : L("卡内菜单预览", "Installed menu");
            await Dialog(title, enlarged, 700).ShowDialog(this);
        };
        Languages.SelectionChanged += (_, _) =>
        {
            if (updating || busy || Languages.SelectedItem is not UiLanguage value) return;
            try { LocalizedText.SetCurrent(value); Localize(); Render(); Status.Text = L("就绪", "Ready"); }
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
            if (!updating && !busy && Sizes.SelectedIndex >= 0) session.CapacityMiB = capacities[Sizes.SelectedIndex];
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
            if (paths.Length > 0) await Run(() => Task.Run(() => session.Import(paths)));
        });
    }

    private void RequestCancellation()
    {
        operation?.Cancel();
        BurnButton.IsEnabled = false;
        Status.Text = L("正在取消…", "Cancelling…");
    }

    private async Task Run(Func<Task> action, bool cancellable = false)
    {
        if (busy) return;
        using var source = new CancellationTokenSource();
        operation = source;
        session.BeginOperation();
        SetWorking(true, cancellable);
        try
        {
            await action();
            Status.Text = L("就绪", "Ready");
            if (session.EraseSpeed > 0) AddLog(L("平均擦除速度", "Erase speed") + $" · {session.EraseSpeed:F2} MiB/s");
            Meter.Value = 100;
        }
        catch (OperationCanceledException)
        {
            Meter.Value = 0;
            Status.Text = L("已取消", "Cancelled");
            AddLog(Status.Text);
        }
        catch (Exception ex)
        {
            Meter.Value = 0;
            ShowError(ex);
            await Ask(L("操作未完成", "Operation failed"), Status.Text ?? ex.Message, false, L("关闭", "Close"));
        }
        finally
        {
            operation = null;
            SetWorking(false, false);
            if (closeAfterOperation) Close();
            else Render();
        }
    }

    private void ShowError(Exception ex)
    {
        Status.Text = ex.GetBaseException().Message;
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
        BurnButton.Content = canCancel ? L("取消", "Cancel") : L("开始烧录", "Start burn");
        Meter.IsIndeterminate = working;
        if (working)
        {
            Rate.Text = "";
            Status.Text = L("正在处理…", "Working…");
        }
    }

    private void ShowProgress(TransferProgress value)
    {
        if (!busy || operation?.IsCancellationRequested == true) return;
        Meter.IsIndeterminate = !value.Percent.HasValue;
        Meter.Value = value.Percent ?? 0;
        Status.Text = value.Stage;
        Rate.Text = (value.Elapsed.TotalSeconds > 0.3 && value.Bytes > 0
            ? $"{value.Bytes / value.Elapsed.TotalSeconds / 1048576:F2} MiB/s    " : "") +
            (value.Percent.HasValue ? $"{value.Percent:F0}%" : "");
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
        await Confirm(L("切换后将丢弃当前工作区的待写入更改。", "Discard pending workspace changes and switch?"));

    private async Task RefreshDevices(bool active)
    {
        var choices = await Task.Run(() => session.Discover(active));
        var offline = new DeviceChoice("", "", null, L("离线", "Offline"));
        var selected = active ? choices.FirstOrDefault(c => c.Module is not null) : null;
        if (selected is not null && session.Changed && (session.IsGb && selected.Module?.ModeSupport == ProgrammerModeSupport.GbaOnly ||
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
        AddLog(L($"发现 {choices.Count} 个串口。", $"Found {choices.Count} serial ports."));
    }

    private async Task ChangeDevice(ProgrammerModule? manual)
    {
        var chosen = Ports.SelectedItem as DeviceChoice;
        if (chosen?.Port.Length == 0) chosen = null;
        var support = (manual ?? chosen?.Module)?.ModeSupport;
        if ((support == ProgrammerModeSupport.GbaOnly && session.IsGb || support == ProgrammerModeSupport.GbcOnly && !session.IsGb)
            && !await DiscardChanges())
        {
            updating = true;
            Ports.SelectedItem = Ports.Items.OfType<DeviceChoice>().FirstOrDefault(c => c.Port == (session.PortName ?? ""));
            updating = false;
            return;
        }
        session.SelectDevice(chosen, manual);
        if (session.Module is not null) await Task.Run(session.Connect);
    }

    private async Task Scan(bool configuration)
    {
        if (session.IsGb && session.Module is GbLinkProgrammer)
        {
            int choice = await Ask("GB-Link", L("首次连接请保持卡槽为空并打开 GBA。若已进入 Cart Doctor 的 GBC 菜单，选择复用。",
                "Start the GBA with the slot empty. If the Cart Doctor GBC menu is running, reuse it."),
                false, L("发送引导", "Multiboot"), L("复用菜单", "Reuse menu"), L("取消", "Cancel"));
            if (choice is not (1 or 2)) throw new OperationCanceledException();
            if (choice == 1) await Task.Run(session.BootGbLink);
            if (!await Confirm(L("等 GBC 菜单出现后，保持开机，插入 GB/GBC 卡带再继续。",
                "Wait for the GBC menu, keep the GBA on and insert the cartridge."))) throw new OperationCanceledException();
        }
        AddLog(configuration ? L("分析卡带", "Analyze cartridge") : L("快速识别", "Quick scan"));
        await session.AnalyzeAsync(configuration);
        if (session.Scan?.HasNorId != true) throw new IOException(L("未读到有效 NOR ID。", "No valid NOR ID."));
    }
}
