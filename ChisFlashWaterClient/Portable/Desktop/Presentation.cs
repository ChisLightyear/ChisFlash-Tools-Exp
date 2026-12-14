using Avalonia.Automation;
using Avalonia.Controls;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Profile = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private void Localize()
    {
        Title = $"{L("ChisFlash 水线上位机", "ChisFlash Water Client")} {DesktopApp.DisplayVersion}";
        ThemeLabel.Text = L("主题", "Theme");
        AutomationProperties.SetName(ThemePicker, ThemeLabel.Text);
        var choices = DesktopTheme.Options(LocalizedText.CurrentLanguage.Code == "zh_CN");
        var chosen = ThemePicker.SelectedItem is DesktopTheme previous
            ? choices.Single(t => t.Variant == previous.Variant)
            : DesktopTheme.Load(choices, themeConfigPath);
        updating = true;
        try
        {
            ThemePicker.ItemsSource = choices;
            ThemePicker.SelectedItem = chosen;
            chosen.Apply();
        }
        finally { updating = false; }
        PortLabel.Text = L("串口", "Serial port");
        ModuleLabel.Text = L("烧录器", "Programmer");
        Refresh.Content = L("刷新设备", "Refresh");
        Analyze.Content = L("分析卡带", "Analyze cart");
        Configuration.Content = L("快速识别", "Quick scan");
        ModeLabel.Text = L("模式", "Mode");
        CardLabel.Text = L("芯片型号", "NOR chip");
        CapacityLabel.Text = L("实测容量", "Capacity");
        SectorLabel.Text = L("扇区大小", "Sector size");
        MenuLabel.Text = L("卡内菜单", "Installed menu");
        GameLabel.Text = L("卡内游戏", "Installed games");
        BufferLabel.Text = L("写缓冲", "Write buffer");
        ConnectionLabel.Text = L("设备状态", "Device status");
        ProfileLabel.Text = L("烧录卡", "Profile");
        Add.Content = L("+ 添加 ROM", "+ Add ROM");
        RemoveButton.Content = L("移除", "Remove");
        ClearButton.Content = L("清空", "Clear");
        ColState.Text = L("状态", "Status");
        ColPlatform.Text = L("平台", "Platform");
        ColTitle.Text = L("游戏 / 菜单", "Game / menu");
        ColHeader.Text = L("头部标题", "Header");
        ColSize.Text = L("大小", "Size");
        ColSave.Text = L("存档", "Save");
        ColPatch.Text = L("补丁 / 分配", "Patches / banks");
        ColOffset.Text = L("地址", "Address");
        EditButton.Content = L("编辑", "Edit");
        ExportGameButton.Content = L("导出 ROM", "Export ROM");
        SaveButton.Content = L("导出存档", "Export save");
        ExportButton.Content = L("导出镜像", "Export image");
        BurnButton.Content = L("开始烧录", "Start burn");
        LogButton.Content = L("日志", "Log");
        ToolTip.SetTip(Up, L("上移", "Move up"));
        ToolTip.SetTip(Down, L("下移", "Move down"));
        ToolTip.SetTip(Sizes, L("离线镜像容量", "Offline image capacity"));
        BuildMenus();
    }

    private void BuildMenus()
    {
        MenuItem Command(string name, Func<Task> handler, bool cancel = false)
        {
            var item = new MenuItem { Header = name };
            item.Click += async (_, _) => await Run(handler, cancel);
            return item;
        }
        MenuItem Group(string name, params object[] items) => new() { Header = name, ItemsSource = items };
        MenuItem Replace() => Command(L("替换 ROM…", "Replace ROM…"), () => AddGames(true));
        MenuItem SaveOut() => Command(L("导出存档…", "Export save…"), ExportSave);
        MenuItem SaveIn() => Command(L("导入存档…", "Import save…"), ImportSave);
        MenuItem ClearSave() => Command(L("清除所选存档…", "Clear selected save…"), () =>
        {
            int index = SelectedGame().Index;
            return Task.Run(() => session.ClearSave(index));
        });
        MenuItem Cover() => Command(L("选择封面…", "Choose cover…"), ChooseCover);
        MenuItem RomOut() => Command(L("导出所选 ROM…", "Export selected ROM…"), ExportGame);
        MenuItem MaintenanceCommand(Maintenance task, string name) => Command(name, () => Maintain(task));
        Commands.ItemsSource = new[]
        {
            Group("ROM", Command(L("添加 ROM…", "Add ROM…"), () => AddGames(false)), Replace(), RomOut(),
                Command(L("NES 配置…", "NES configuration…"), ConfigureNes),
                Command(L("编辑游戏…", "Edit game…"), EditRow), new Separator(),
                Command(L("移除所选", "Remove selected"), RemoveSelected), Command(L("清空工作区", "Clear workspace"), ClearWorkspace),
                new Separator(), Command(L("导出镜像…", "Export image…"), ExportImage, true)),
            Group(L("卡带", "Cartridge"), Command(L("刷新设备", "Refresh devices"), () => RefreshDevices(true)),
                Command(L("快速识别", "Quick scan"), () => Scan(false)), Command(L("分析配置", "Read layout"), () => Scan(true)),
                Command(L("开始烧录…", "Start burn…"), ProgramCard, true), new Separator(),
                MaintenanceCommand(Maintenance.RebuildMix, L("重建 MIX 配置…", "Rebuild MIX configuration…")),
                MaintenanceCommand(Maintenance.UnlockPpb, L("解除 PPB 保护…", "Unlock PPB…")),
                MaintenanceCommand(Maintenance.EraseConfiguration, L("擦除配置区…", "Erase configuration…")),
                MaintenanceCommand(Maintenance.EraseNor, L("擦除整片 NOR…", "Erase entire NOR…"))),
            Group(L("存档", "Saves"), SaveOut(), SaveIn(), new Separator(), ClearSave()),
            Group(L("资源", "Resources"), Command(L("选择菜单…", "Choose menu…"), AddMenu), Cover(),
                Command(L("同步 GBA 菜单…", "Sync GBA menus…"), SyncMenu, true),
                Command(L("更换 LK 背景…", "Change LK background…"), ChooseBackground),
                Command(L("选择 GB / MIX 字体…", "Choose GB / MIX font…"), ChooseFont)),
        };
        Games.ContextMenu = new ContextMenu
        {
            ItemsSource = new object[] { Command(L("编辑游戏…", "Edit game…"), EditRow), Replace(), RomOut(), Cover(),
                new Separator(), SaveOut(), SaveIn(), ClearSave(), new Separator(), Command(L("移除所选", "Remove selected"), RemoveSelected) },
        };
    }

    internal void Render()
    {
        updating = true;
        try
        {
            var selection = Selected?.Index;
            var scan = session.Scan;
            if (Ports.Items.Count > 0 && Ports.Items[0] is DeviceChoice { Port: "" } offline && offline.Description != L("离线", "Offline"))
            {
                int current = Ports.SelectedIndex;
                Ports.ItemsSource = Ports.Items.Cast<DeviceChoice>().Select(c => c.Port.Length == 0
                    ? c with { Description = L("离线", "Offline") } : c).ToArray();
                Ports.SelectedIndex = current;
            }
            modules = new ProgrammerModule?[] { null }.Concat(ProgrammerModules.Choices).ToArray();
            Modules.ItemsSource = modules.Select(m => m?.DisplayName((Ports.SelectedItem as DeviceChoice)?.Id)
                ?? L("请选择烧录器", "Select programmer")).ToArray();
            Modules.SelectedIndex = Math.Max(0, Array.IndexOf(modules, session.Module));
            Modules.IsEnabled = session.PortName is not null;
            Modes.SelectedIndex = session.IsGb ? 1 : 0;
            Modes.IsEnabled = session.Module is null || session.Module.ModeSupport == ProgrammerModeSupport.GbaAndGbc;
            profiles = session.Profiles().ToArray();
            Profiles.ItemsSource = profiles.Select(session.ProfileName).ToArray();
            Profiles.SelectedIndex = Array.IndexOf(profiles, session.Profile);
            Sizes.SelectedIndex = Array.IndexOf(capacities, session.CapacityMiB);
            Sizes.IsVisible = !session.IsGb && !session.IsSingle;
            MenuButton.IsVisible = session.CanHaveMenu;
            MenuButton.Content = session.HasMenu ? L("替换菜单", "Change menu") : L("添加菜单", "Add menu");
            Chip.Text = string.IsNullOrWhiteSpace(scan?.ChipName) ? "—" : scan.ChipName;
            NorId.Text = string.IsNullOrWhiteSpace(scan?.RawNorIdHex) ? "—" : scan.RawNorIdHex;
            ToolTip.SetTip(NorId, NorId.Text);
            Capacity.Text = scan?.Geometry.DeviceSizeBytes > 0 ? $"{scan.Geometry.DeviceSizeBytes / 1048576d:0.##} MiB" : "—";
            Sector.Text = scan?.Geometry.SectorSizeBytes > 0 ? $"{scan.Geometry.SectorSizeBytes / 1024d:0.##} KiB" : "—";
            Buffer.Text = scan?.Geometry.BufferWriteBytes > 0 ? $"{scan.Geometry.BufferWriteBytes} B" : "—";
            CardMenu.Text = scan is null || scan.IsNorProbeOnly ? "—" : scan.IsFcMbcxContent ? "MIX" :
                scan.HasBeggarMaxDirectoryHeaders ? "MBCX" : scan.IsSimplifiedNsGbaMenuDetected ? "NS Lite" :
                scan.IsUniversalGbaMenuDetected ? "NS" : scan.MenuConfig.IsDetected ? "LK" : L("未检测到", "Not detected");
            CardGames.Text = scan is null || scan.IsNorProbeOnly && !scan.HasGbaHeaderScan ? "—" :
                scan.Games.Count(g => !g.IsMenu).ToString();
            ConnectionStatus.Text = session.PortName is null ? L("离线编辑", "Offline") :
                scan is null ? L("待分析", "Not analyzed") : scan.HasNorId ? L("已响应", "Responding") : L("未读到 ID", "No NOR ID");
            ColHeader.Text = session.IsMix ? "Mapper" : L("头部标题", "Header");
            var rows = session.Rows().ToArray();
            Games.ItemsSource = rows;
            Games.SelectedItem = rows.FirstOrDefault(r => r.Index == selection) ?? rows.FirstOrDefault(r => r.Index >= 0 && !r.Empty);
            EmptyHint.IsVisible = session.GameCount == 0 && !session.IsFixed;
            DropTitle.Text = L("拖入游戏文件或点击「添加 ROM」", "Drop games here or click Add ROM");
            DropDetails.Text = session.IsMix ? "NES  ·  MD  ·  SNES  ·  ZIP" : session.IsGb ? "GB  ·  GBC  ·  ZIP" : "GBA  ·  AGB  ·  ZIP";
            long total = rows.Where(r => r.Index >= 0).Sum(r => r.Size);
            string count = L($"{session.GameCount} 个游戏", $"{session.GameCount} games");
            Summary.Text = total > 0 ? $"{count}   ·   {total / 1048576d:0.##} MiB" : count;
            ToolTip.SetTip(Summary, Summary.Text);
        }
        finally { updating = false; }
        UpdateActions();
    }

    private void UpdateActions()
    {
        bool game = Selected is { Index: >= 0, Empty: false };
        RemoveButton.IsEnabled = Selected is { Empty: false };
        EditButton.IsEnabled = game && !session.IsRtc;
        ExportGameButton.IsEnabled = game;
        SaveButton.IsEnabled = game || session.IsMix;
        Up.IsEnabled = game && !session.IsFixed && Selected!.Index > 0;
        Down.IsEnabled = game && !session.IsFixed && Selected!.Index < session.GameCount - 1;
        ExportButton.IsEnabled = session.HasContent;
        ClearButton.IsEnabled = session.HasContent;
        BurnButton.IsEnabled = session.HasContent || session.Changed;
        UpdateActionHighlights();
        PreviewHint.Text = L("菜单预览", "Menu preview");
        ToolTip.SetTip(Preview, session.Changed ? L("待写入预览，点击放大", "Pending preview · Click to enlarge")
            : L("卡内菜单预览，点击放大", "Installed preview · Click to enlarge"));
        var old = Preview.Source;
        Preview.Source = null;
        (old as IDisposable)?.Dispose();
        try
        {
            if (session.PreviewPng(Selected?.Index ?? -1) is { } png)
            {
                using var stream = new MemoryStream(png);
                Preview.Source = new Avalonia.Media.Imaging.Bitmap(stream);
                PreviewHint.Text = "";
            }
        }
        catch (Exception ex) { AddLog(ex.Message); }
    }

    private void UpdateActionHighlights()
    {
        // 根据当前操作阶段提示下一步，按钮能否点击仍由工作区规则决定。
        bool offline = session.PortName is null;
        bool needsScan = session.Module is not null && session.Scan?.HasNorId != true;
        bool readyToWrite = session.Scan?.HasNorId == true && session.Changed;
        Refresh.Classes.Set("primary", offline);
        Analyze.Classes.Set("primary", needsScan);
        Add.Classes.Set("primary", !needsScan && !readyToWrite && session.GameCount == 0 &&
            session.Profile != Profile.GbcUnselected);
        MenuButton.Classes.Set("guide", session.GameCount > 0 && !session.HasMenu);
        ExportButton.Classes.Set("primary", offline && session.HasContent);
        BurnButton.Classes.Set("primary", readyToWrite);
    }
}
