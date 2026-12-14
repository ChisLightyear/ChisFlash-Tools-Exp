using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private static string L(string zh, string en) => LocalizedText.CurrentLanguage.Code == "zh_CN" ? zh : en;

    private Window Dialog(string title, Control content, int width = 480) => new()
    {
        Title = title, Icon = this.Icon, Width = width, CanResize = false, SizeToContent = SizeToContent.Height,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        Content = new Border { Padding = new Thickness(24), Child = content },
    };

    private static TextBlock Paragraph(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, LineHeight = 23,
    };

    private async Task<int> Ask(string title, string message, bool destructive, params string[] choices)
    {
        var panel = new StackPanel { Spacing = 22 };
        var dialog = Dialog(title, panel, 516);
        panel.Children.Add(Paragraph(message));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 9 };
        for (int i = 0; i < choices.Length; i++)
        {
            int result = i + 1;
            var button = new Button { Content = choices[i], IsCancel = result == choices.Length };
            if (i == 0) button.Classes.Add(destructive ? "danger" : "primary");
            button.Click += (_, _) => dialog.Close(result);
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        return await dialog.ShowDialog<int>(this);
    }

    private async Task<bool> Confirm(string message, bool destructive = false) =>
        await Ask(L("确认操作", "Confirm"), message, destructive, L("继续", "Continue"), L("取消", "Cancel")) == 1;

    private bool ConfirmFromWorker(string message)
    {
        if (Dispatcher.UIThread.CheckAccess()) throw new InvalidOperationException("Device prompts require a worker thread.");
        return Dispatcher.UIThread.InvokeAsync(async () => await Confirm(message, true)).GetAwaiter().GetResult();
    }

    private async Task<int> Choose(string title, IReadOnlyList<string> choices, int selected = 0)
    {
        if (choices.Count == 0) throw new InvalidOperationException(L("没有可用选项。", "No choices available."));
        var panel = new StackPanel { Spacing = 16 };
        var dialog = Dialog(title, panel);
        panel.Children.Add(Paragraph(title));
        var list = new ComboBox { ItemsSource = choices, SelectedIndex = selected };
        panel.Children.Add(list);
        var apply = new Button { Content = L("确定", "OK"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = L("取消", "Cancel"), IsCancel = true };
        apply.Click += (_, _) => dialog.Close(list.SelectedIndex + 1);
        cancel.Click += (_, _) => dialog.Close();
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, apply },
        });
        int result = await dialog.ShowDialog<int>(this);
        return result == 0 ? throw new OperationCanceledException() : result - 1;
    }

    private async Task EditRow()
    {
        var row = SelectedGame();
        if (session.IsRtc)
            throw new InvalidOperationException(L("此卡型保留原游戏标题。", "This profile preserves the original title."));
        var panel = new StackPanel { Spacing = 12 };
        var dialog = Dialog(L("编辑游戏", "Edit game"), panel);
        var title = new TextBox { Text = row.Title, Watermark = L("游戏标题", "Game title") };
        panel.Children.Add(Paragraph(session.IsFixed || !session.HasMenu && !session.IsMix ?
            L("ROM 头标题（可打印 ASCII）", "ROM header title (printable ASCII)") : L("目录标题", "Menu title")));
        panel.Children.Add(title);
        GameOptions? options = session.IsFixed || session.IsMix ? null : session.Options(row.Index);
        CheckBox Option(string name, bool visible, bool value)
        {
            var control = new CheckBox { Content = name, IsChecked = value, IsVisible = visible };
            panel.Children.Add(control);
            return control;
        }
        var wait = Option(L("应用 WAITCNT 补丁", "Apply WAITCNT patch"), options is not null && !session.IsGb && !row.Installed, options?.Waitcnt == true);
        var sram = Option(L("转换为 SRAM", "Convert to SRAM"), options?.CanSram == true, options?.Sram == true);
        var flash = Option(L("转换为 FLASH", "Convert to FLASH"), options?.CanFlash == true, options?.Flash == true);
        var battery = Option(L("免电池补丁", "Batteryless patch"), options?.CanBatteryless == true, options?.Batteryless == true);
        var dedicated = Option(L("独占存档空间", "Dedicated save banks"), options?.CanEditSave == true, options?.Dedicated == true);
        sram.IsCheckedChanged += (_, _) => { if (sram.IsChecked == true) flash.IsChecked = false; };
        flash.IsCheckedChanged += (_, _) => { if (flash.IsChecked == true) sram.IsChecked = false; };
        var apply = new Button { Content = L("保存更改", "Apply"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = L("取消", "Cancel"), IsCancel = true };
        apply.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, apply } });
        if (!await dialog.ShowDialog<bool>(this)) return;
        session.Edit(row.Index, title.Text ?? "", options is null ? null : options with
        {
            Sram = sram.IsChecked == true, Flash = flash.IsChecked == true, Waitcnt = wait.IsChecked == true,
            Batteryless = battery.IsChecked == true, Dedicated = dedicated.IsChecked == true,
        });
    }

    private async Task ConfigureNes()
    {
        int index = SelectedGame().Index;
        var game = await Task.Run(() => session.ReadNesConfiguration(index));
        var info = game.Info;
        var panel = new StackPanel { Spacing = 10 };
        var dialog = Dialog("NES · " + game.Name, panel);
        NumericUpDown Field(string label, int value, int maximum)
        {
            var field = new NumericUpDown { Minimum = 0, Maximum = maximum, Value = value, FormatString = "0", Width = 180 };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            line.Children.Add(Paragraph(label));
            Grid.SetColumn(field, 1);
            line.Children.Add(field);
            panel.Children.Add(line);
            return field;
        }
        var mapper = Field("Mapper", info.Mapper, 4095);
        var sub = Field("Submapper", info.Submapper, 15);
        var work = Field("WRAM (B)", info.WorkRamBytes, 60 * 8192);
        var save = Field("PRG NVRAM (B)", info.SaveRamBytes, 60 * 8192);
        var chr = Field("CHR RAM (B)", info.ChrRamBytes, int.MaxValue);
        var chrSave = Field("CHR NVRAM (B)", info.SaveChrRamBytes, 60 * 8192);
        var battery = new CheckBox { Content = L("电池存档", "Battery-backed save"), IsChecked = info.Battery };
        panel.Children.Add(battery);
        var apply = new Button { Content = L("应用", "Apply"), Classes = { "primary" } };
        var detect = new Button { Content = L("重新识别", "Reidentify") };
        var cancel = new Button { Content = L("取消", "Cancel"), IsCancel = true };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, detect, apply } });
        apply.Click += (_, _) => dialog.Close(1);
        detect.Click += (_, _) => dialog.Close(2);
        cancel.Click += (_, _) => dialog.Close();
        int choice = await dialog.ShowDialog<int>(this);
        if (choice == 0) return;
        static int Number(NumericUpDown field) => field.Value is decimal n && decimal.Truncate(n) == n
            ? (int)n : throw new InvalidDataException(L("请输入整数。", "Enter an integer."));
        var selected = choice == 2 ? NesConfiguration.Reidentify(game) : NesConfiguration.Manual(game,
            Number(mapper), Number(sub), Number(work), Number(save), Number(chr), Number(chrSave), battery.IsChecked == true);
        session.SetNesConfiguration(index, game, selected);
    }

    private async Task<string[]> Pick(string title, bool multiple, params string[] extensions)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = multiple,
            FileTypeFilter = [new FilePickerFileType(title) { Patterns = extensions.Select(e => "*." + e).ToArray() }, FilePickerFileTypes.All],
        });
        if (files.Count == 0) throw new OperationCanceledException();
        return files.Select(f => f.TryGetLocalPath() ?? throw new IOException(L("请选择本地文件。", "Choose a local file."))).ToArray();
    }

    private async Task<string> Destination(string title, string name, string extension)
    {
        string clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c)).Trim();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, DefaultExtension = extension, SuggestedFileName = $"{clean}.{extension}",
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath() ?? throw new OperationCanceledException();
    }
}
