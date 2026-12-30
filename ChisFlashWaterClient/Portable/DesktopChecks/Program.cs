using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using System.Buffers.Binary;
using System.IO.Compression;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Desktop;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

AppBuilder.Configure<DesktopApp>().UseSkia().WithInterFont()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
var temp = Directory.CreateTempSubdirectory("chisflash-desktop-check-");
string FileAt(string name) => Path.Combine(temp.FullName, name);
// 语言文件位于构建输出中。源码检查从验证工程所在目录定位，避免迁移后静默跳过。
static string PortableSource([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
    Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, ".."));
int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
    checks++;
}
byte[] Asset(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", name));
string themePath = FileAt("config.ini");
File.WriteAllText(themePath, "[ui]\ndesktop_theme=unknown\nlanguage=zh_CN\n");
var window = new MainWindow(false, themePath);
var session = window.Session;
void CheckThemes()
{
    var picker = window.FindControl<ComboBox>("ThemePicker")!;
    var table = window.FindControl<ListBox>("Games")!;
    Check(picker.ItemCount == 4 && window.ActualThemeVariant == ThemeVariant.Light, "未知主题应回到默认配色。");
    var backgrounds = new HashSet<Avalonia.Media.Color>();
    foreach (var variant in new[] { DesktopTheme.Classic, DesktopTheme.Cheese, ThemeVariant.Dark, ThemeVariant.Light })
    {
        var selected = table.SelectedItem;
        picker.SelectedItem = picker.Items.Cast<DesktopTheme>().Single(item => item.Variant == variant);
        Dispatcher.UIThread.RunJobs();
        Check(window.ActualThemeVariant == variant && window.Background is ISolidColorBrush brush && backgrounds.Add(brush.Color),
            $"主题 {variant.Key} 未即时生效。");
        Check(ReferenceEquals(selected, table.SelectedItem) && session.GameCount == 2 && session.Changed,
            "切换主题丢失了选择或待写入的游戏。");
        Check(DesktopTheme.Load(DesktopTheme.Options(), themePath).Variant == variant &&
              IniDocument.Load(themePath).Get("ui", "language") == "zh_CN", "主题配置未正确保存。");
        if (variant == ThemeVariant.Dark)
        {
            var reopened = new MainWindow(false, themePath);
            reopened.Show();
            Check((reopened.FindControl<ComboBox>("ThemePicker")!.SelectedItem as DesktopTheme)?.Variant == variant,
                "重开窗口时没有恢复保存的主题。");
            reopened.Close();
        }
        Render($"theme-{variant.Key}", 1120, 715);
        CheckButton("BurnButton", true, "Selection");
        CheckButton("ExportButton", true, "PrimaryFill");
    }
}
void CheckButton(string name, bool enabled, string color)
{
    var button = window.FindControl<Button>(name)!;
    var expected = (ISolidColorBrush)window.FindResource(window.ActualThemeVariant, color)!;
    Check(button.IsEnabled == enabled && button.Presenter?.Background is ISolidColorBrush brush &&
        brush.Color == expected.Color, $"{name} 状态或主题底色异常。");
}
void Render(string name, int width, int height)
{
    window.Width = width;
    window.Height = height;
    window.Render();
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    using var frame = window.CaptureRenderedFrame() ?? throw new Exception("未能渲染窗口。");
    Check(frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0, "窗口布局为空。");
    var table = window.FindControl<ListBox>("Games")!;
    Check(table.ItemCount == session.Rows().Count(), "表格与工作区不一致。");
    if (args.Length != 0)
    {
        Directory.CreateDirectory(args[0]);
        frame.Save(Path.Combine(args[0], name + ".png"));
    }
}
try
{
    window.Show();
    var version = window.FindControl<TextBlock>("VersionLabel")!.Text!;
    Check(window.Title!.EndsWith(version, StringComparison.Ordinal) && version == DesktopApp.DisplayVersion &&
        version.Contains(" r", StringComparison.Ordinal), "窗口版本与桌面工程的修订号不一致。");
    Render("empty", 1050, 680);
    CheckButton("BurnButton", false, "Selection");
    CheckButton("Refresh", true, "PrimaryFill");
    CheckButton("Analyze", true, "Selection");
    CheckButton("Add", true, "PrimaryFill");
    byte[] gba = new byte[0x100000];
    Asset("menu_NS.gba").AsSpan(0, 192).CopyTo(gba);
    "CHIS TEST   TEST"u8.CopyTo(gba.AsSpan(0xA0));
    GbaRomHeaderTitle.Write(gba, "CHIS TEST");
    "SRAM_V113"u8.CopyTo(gba.AsSpan(4096));
    string game1 = FileAt("Forest.gba");
    string game2 = FileAt("Ocean.gba");
    File.WriteAllBytes(game1, gba);
    File.WriteAllBytes(game2, gba);
    session.SelectProfile(Mode.ChisFlash10);
    session.Import([game1]);
    string image = FileAt("result.bin");
    session.ExportImage(image, default);
    Check(File.ReadAllBytes(image).SequenceEqual(gba), "1.0V 原文件发生变化。");
    var tooLarge = FileAt("Large.gba");
    File.WriteAllBytes(tooLarge, gba.Concat(gba).ToArray());
    try { session.Import([tooLarge], 0); throw new Exception("替换未保留原容量上限。"); }
    catch (InvalidOperationException) { Check(session.Rows().Single().Title == "Forest", "超限替换丢失原游戏。"); }
    try { session.Import([game2]); throw new Exception("单卡错误接纳第二款游戏。"); }
    catch (InvalidOperationException) { Check(session.GameCount == 1, "单卡原工作区丢失。"); }
    try { session.DescribeWrite(); throw new Exception("离线状态不应执行写卡。"); }
    catch (InvalidOperationException) { Check(session.Scan is null, "离线状态产生硬件结果。"); }

    string archive = FileAt("games.zip");
    using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
    {
        zip.CreateEntryFromFile(game1, "one/Forest.gba");
        zip.CreateEntryFromFile(game2, "two/Ocean.gba");
    }
    foreach (Mode mode in new[] { Mode.BeggarFram, Mode.Chm1, Mode.WaterLinkSram, Mode.WaterLinkMultiNor })
    {
        session.SelectProfile(mode);
        session.CapacityMiB = mode == Mode.WaterLinkMultiNor ? 640 : 128;
        session.ChooseMenu(0);
        if (mode == Mode.BeggarFram) session.Import([archive]);
        else session.Import([game1, game2]);
        session.Move(1, -1);
        session.Edit(0, "Island", session.Options(0));
        Check(session.Rows().Last().Title == "Forest", "列表排序异常。");
        if (mode == Mode.BeggarFram)
        {
            Render("workspace", 1120, 715);
            CheckThemes();
            string cover = FileAt("cover.png");
            File.WriteAllBytes(cover, session.PreviewPng(0)!);
            session.SetCover(0, cover);
        }
        Render(mode.ToString(), 1340, 830);
        session.ExportImage(image, default);
        var scan = WaterCartScanner.ScanOfflineRomImage(File.ReadAllBytes(image));
        Check(scan.MenuConfig.Items.Count == 2 && scan.MenuConfig.Items[0].Title == "Island", $"{mode} 目录往返失败。");
        if (mode is Mode.BeggarFram or Mode.Chm1)
        {
            Check(scan.MenuConfig.Status.BatteryPresent &&
                  scan.MenuConfig.Items.Select(item => item.SaveType).SequenceEqual(new byte[] { 1, 1 }) &&
                  scan.MenuConfig.Items.Select(item => item.SaveIndex).SequenceEqual(new byte[] { 0, 1 }),
                $"{mode} 带电池合卡整卡构建未写入正确的 SaveType 或 SaveIndex。");
        }
        else
        {
            Check(!scan.MenuConfig.Status.BatteryPresent &&
                  scan.MenuConfig.Items.All(item => item.SaveType == 0 && item.SaveIndex == 0),
                $"{mode} 非电池模式不应写入菜单电池存档槽。");
        }
        if (mode == Mode.BeggarFram)
        {
            Check(scan.GbaMenuFirstScreenPreview.CoverPixelsByIndex.Count > 0, "NS 封面未写入镜像。");
            // 模拟“游戏已烧录进卡带后重新分析，给已安装游戏补设/替换/清除封面”完整链路
            byte[] burnedImage = File.ReadAllBytes(image);
            using var postBurn = new Form1 { Confirm = _ => true };
            postBurn.SelectProfile(Mode.BeggarFram);
            postBurn.ApplyScanForPreview(scan);
            Check(postBurn.CanEditCover(0) && postBurn.CanEditCover(1), "已烧录 NS 菜单卡带应允许编辑已安装游戏封面。");
            Check(postBurn.Rows().Where(r => r.Index >= 0).All(r => r.Installed), "初始已安装游戏应处于已烧录状态。");
            Check(postBurn.GetCoverSummary(0) != postBurn.GetCoverSummary(1), "游戏 0 应显示卡内已有封面，游戏 1 应显示无封面。");

            byte[] beforePreview1 = postBurn.PreviewPng(1)!;
            string cover2 = FileAt("post-burn-cover2.png");
            File.WriteAllBytes(cover2, beforePreview1);
            postBurn.SetCover(1, cover2);
            Check(postBurn.Changed, "给已烧录游戏设置封面后应标记工作区已修改。");
            Check(postBurn.GetCoverSummary(1) == "post-burn-cover2.png", "已烧录游戏新封面摘要应显示文件名。");
            Check(!postBurn.PreviewPng(1)!.SequenceEqual(beforePreview1), "给已烧录游戏补设封面后右侧预览应实时更新。");

            // 验证不加新 ROM 时，PrepareWorkspaceGbaCoverImage 能为已烧录游戏的封面编辑生成增量封面包和目录扇区
            var prepareCoverMethod = typeof(Form1).GetMethod("PrepareWorkspaceGbaCoverImage",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var createSnapshotMethod = typeof(Form1).GetMethod("CreateWorkspaceSnapshot",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var snapshot1 = createSnapshotMethod.Invoke(postBurn, null)!;
            var plannedItemType = typeof(Form1).GetNestedType("PlannedWorkspaceImport",
                System.Reflection.BindingFlags.NonPublic)!;
            var plannedListType = typeof(List<>).MakeGenericType(plannedItemType);
            var buildMetadataMethod = typeof(Form1).GetMethod("BuildWorkspaceMetadataPlan",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null,
                [typeof(WaterCartScanResult), typeof(IReadOnlyList<>).MakeGenericType(snapshot1.GetType().GetGenericArguments()[0]),
                 typeof(IReadOnlyList<>).MakeGenericType(plannedItemType), typeof(Mode)],
                null)
                ?? throw new InvalidOperationException("BuildWorkspaceMetadataPlan overload not found");
            var emptyPlanned = Activator.CreateInstance(plannedListType)!;
            var meta1 = buildMetadataMethod.Invoke(postBurn, [scan, snapshot1, emptyPlanned, Mode.BeggarFram])!;
            byte[] menuArea1 = burnedImage[..scan.MenuConfig.Status.ItemListAddress];
            prepareCoverMethod.Invoke(postBurn, [scan, snapshot1, meta1, null, menuArea1]);
            var coverSectors1 = (System.Collections.IList)meta1.GetType().GetProperty("CoverSectors")!.GetValue(meta1)!;
            var menuConfig1 = (WaterMenuConfigInfo)meta1.GetType().GetProperty("MenuConfig")!.GetValue(meta1)!;
            Check(coverSectors1.Count > 0, "仅修改已烧录游戏封面时应生成增量 CoverSectors。");
            Check(menuConfig1.Items.Count == 2 && menuConfig1.Items[0].CoverFlags == 1 && menuConfig1.Items[1].CoverFlags == 1,
                "补设游戏 1 封面后，游戏 0 原封面应保留且游戏 1 应写入 CoverFlags=1。");

            // 再验证清除已烧录游戏 0 封面
            postBurn.SetCover(0, null);
            var snapshot2 = createSnapshotMethod.Invoke(postBurn, null)!;
            var meta2 = buildMetadataMethod.Invoke(postBurn, [scan, snapshot2, emptyPlanned, Mode.BeggarFram])!;
            byte[] menuArea2 = burnedImage[..scan.MenuConfig.Status.ItemListAddress];
            prepareCoverMethod.Invoke(postBurn, [scan, snapshot2, meta2, null, menuArea2]);
            var menuConfig2 = (WaterMenuConfigInfo)meta2.GetType().GetProperty("MenuConfig")!.GetValue(meta2)!;
            Check(menuConfig2.Items[0].CoverFlags == 0 && menuConfig2.Items[0].CoverIndex == 0xFF &&
                  menuConfig2.Items[1].CoverFlags == 1 && menuConfig2.Items[1].CoverIndex == 0,
                "清除游戏 0 封面后应清零 CoverFlags/CoverIndex，同时保留游戏 1 封面。");

            // 验证切换到旧版 LK 菜单后禁止编辑封面并给出清晰提示
            postBurn.ChooseMenu(2);
            Check(!postBurn.CanEditCover(0), "旧版 LK 菜单不支持封面。");
            bool lkRejected = false;
            try { postBurn.EnsureCanEditCover(0); }
            catch (InvalidOperationException) { lkRejected = true; }
            Check(lkRejected, "旧版 LK 菜单调用 EnsureCanEditCover 应给出明确异常提示。");
        }
        if (mode != Mode.BeggarFram) Check(scan.WlMapping.RecordCount == 2, $"{mode} 映射缺失。");
        if (mode == Mode.WaterLinkMultiNor) Check(scan.WlMapping.Header.BucketOwnerCount == 160, "五路容量错误。");
        Console.WriteLine($"{mode} · {scan.MenuConfig.Items.Count} ROM");
    }
    string MakeTaggedGba(string fileName, ReadOnlySpan<byte> tag, byte? initialSaveByte = null)
    {
        byte[] rom = gba.ToArray();
        rom.AsSpan(4096, 32).Clear();
        tag.CopyTo(rom.AsSpan(4096));
        string path = FileAt(fileName);
        File.WriteAllBytes(path, rom);
        if (initialSaveByte is byte fill)
            File.WriteAllBytes(Path.ChangeExtension(path, ".sav"), Enumerable.Repeat(fill, 0x8000).ToArray());
        return path;
    }
    string sramRom = MakeTaggedGba("SaveSram.gba", "SRAM_V113"u8, 0x5A);
    byte[] converted64k = gba.ToArray();
    converted64k.AsSpan(4096, 32).Clear();
    "FLASH512_V130"u8.CopyTo(converted64k.AsSpan(4096));
    Convert.FromHexString("70B5A0B000034018E0210905091808781070013B01320131002BF8D1002020B070BC02BC0847").CopyTo(converted64k.AsSpan(4200));
    Convert.FromHexString("7CB590B000030A1CE0210905091801231B0310780870013B01320131002BF8D1002010B07CBC02BC0847").CopyTo(converted64k.AsSpan(4300));
    string flash512Rom = FileAt("SaveF512.gba");
    File.WriteAllBytes(flash512Rom, converted64k);
    string flash1mRom = MakeTaggedGba("SaveF1M.gba", "FLASH1M_V103"u8);
    session.SelectProfile(Mode.Chm1);
    session.CapacityMiB = 128;
    session.ChooseMenu(0);
    session.Import([sramRom, flash512Rom, flash1mRom]);
    var pendingSaveTexts = session.Rows().Where(r => r.Index >= 0).Select(r => r.Save).ToArray();
    Check(pendingSaveTexts.SequenceEqual(new[] { "SRAM_V113", "SRAM 512K ← FLASH512", "FLASH1M_V103" }),
        $"待写入存档识别列显示异常：{string.Join(", ", pendingSaveTexts)}");
    session.ExportImage(image, default);
    byte[] chm1Bytes = File.ReadAllBytes(image);
    var chm1Scan = WaterCartScanner.ScanOfflineRomImage(chm1Bytes);
    Check(chm1Scan.MenuConfig.Items.Select(item => item.SaveType).SequenceEqual(new byte[] { 1, 2, 3 }) &&
          chm1Scan.MenuConfig.Items.Select(item => item.SaveIndex).SequenceEqual(new byte[] { 0, 1, 2 }) &&
          chm1Scan.Entries.Where(entry => !entry.IsMenu).Select(entry => entry.SaveTypeText)
              .SequenceEqual(new[] { "SRAM 256K", "SRAM 512K", "SRAM 1M" }) &&
          chm1Bytes[GbaMultiMenuBuilder.Services.Chm1Layout.SaveAddress(0)] == 0x5A,
        "CHM1 带电池整卡构建未能按存档容量区分 256K/512K/1M 或写入初始存档。");
    var scanField = typeof(Form1).GetField("currentScanResult", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    chm1Scan.LegacySaveDataByEntrySlot[0] = true;
    chm1Scan.LegacySaveDataByEntrySlot[1] = false;
    scanField.SetValue(session, chm1Scan);
    session.SelectProfile(Mode.Chm1);
    var chm1InstalledRows = session.Rows().Where(r => r.Index >= 0).ToArray();
    Check(chm1InstalledRows.Select(r => r.Save).SequenceEqual(new[] { "SRAM 256K · 有存档", "SRAM 512K", "SRAM 1M" }) &&
          chm1InstalledRows.Select(r => r.Patches).SequenceEqual(new[] { "槽 01", "槽 02", "槽 03" }),
        "带电池合卡已安装游戏的存档状态或槽位显示异常。");
    chm1Scan.WaterLinkSaveDataByEntrySlot[0] = true;
    chm1Scan.WaterLinkSaveDataByEntrySlot[1] = false;
    session.SelectProfile(Mode.WaterLinkSram);
    var wlInstalledRows = session.Rows().Where(r => r.Index >= 0).ToArray();
    Check(wlInstalledRows.Select(r => r.Save).SequenceEqual(new[] { "SPI 128 KiB · 有存档", "SPI 128 KiB", "SPI 128 KiB" }) &&
          wlInstalledRows.Select(r => r.Patches).SequenceEqual(new[] { "槽 01", "槽 02", "槽 03" }),
        "水线合卡已安装游戏的 SPI 存档或槽位显示异常。");
    chm1Scan.BatterylessSaveDataByEntrySlot[0] = true;
    chm1Scan.BatterylessSaveSizeByEntrySlot[0] = 0x10000;
    chm1Scan.BatterylessSaveDataByEntrySlot[1] = false;
    chm1Scan.BatterylessSaveSizeByEntrySlot[1] = 0x8000;
    chm1Scan.BatterylessSaveDataByEntrySlot[2] = false;
    session.SelectProfile(Mode.Chm1NoBattery);
    var blInstalledRows = session.Rows().Where(r => r.Index >= 0).ToArray();
    Check(blInstalledRows.Select(r => r.Save).SequenceEqual(new[] { "免电池 64 KiB · 有存档", "免电池 32 KiB", "NONE" }) &&
          blInstalledRows.Select(r => r.Patches).SequenceEqual(new[] { "免电池", "免电池", "" }),
        "免电池合卡已安装游戏的尾部存档规格或状态显示异常。");
    scanField.SetValue(session, null);
    session.SelectProfile(Mode.Chm1NoBattery);
    session.ChooseMenu(0);
    session.Import([sramRom]);
    session.Edit(0, "SaveSram", session.Options(0) with { Batteryless = false });
    session.ExportImage(image, default);
    var chm1BatterylessScan = WaterCartScanner.ScanOfflineRomImage(File.ReadAllBytes(image));
    Check(!chm1BatterylessScan.MenuConfig.Status.BatteryPresent &&
          chm1BatterylessScan.MenuConfig.Items.Single().SaveType == 0,
        "CHM1 免电池模式不应分配电池存档类型。");
    session.SelectProfile(Mode.BeggarFram);
    session.ChooseMenu(2);
    session.ExportImage(image, default);
    Check(File.ReadAllBytes(image).Length == 0x400000, "空菜单镜像大小异常。");
    foreach (var profile in new[] { Mode.BeggarFram, Mode.Chm1, Mode.WaterLinkSram })
    {
        session.SelectProfile(profile);
        session.CapacityMiB = 128;
        session.ChooseMenu(0);
        session.ExportImage(image, default);
        var blank = WaterCartScanner.ScanOfflineRomImage(File.ReadAllBytes(image));
        Check(blank.MenuConfig.IsDetected && blank.MenuConfig.Items.Count == 0, $"{profile} 空菜单目录不可解析。");
    }
    session.SelectProfile(Mode.BeggarFram);
    session.ChooseMenu(1);
    session.Import([game1]);
    session.ExportImage(image, default);
    Check(WaterCartScanner.ScanOfflineRomImage(File.ReadAllBytes(image)).IsSimplifiedNsGbaMenuDetected, "NS Lite 菜单丢失。");

    byte[] gb = new byte[32768];
    Asset("menu_en.gb").AsSpan(0, 0x150).CopyTo(gb);
    gb[0x147] = 0x10;
    gb[0x148] = 0;
    gb[0x149] = 2;
    string cart = FileAt("Sunrise.gbc");
    File.WriteAllBytes(cart, gb);
    session.SetMode(true);
    Check(session.Profile == Mode.GbcUnselected, "未读取 GB 容量时自动选择了卡型。");
    foreach (Mode mode in new[] { Mode.MbcxRtcEightMiB, Mode.MbcxRtcThirtyTwoMiB, Mode.Mbc5EightMiB, Mode.GbcSixteenInOne })
    {
        session.SelectProfile(mode);
        session.Import([cart]);
        if (session.IsFixed) session.ChooseMenu(0, cart);
        session.ExportImage(image, default);
        int size = mode is Mode.MbcxRtcEightMiB or Mode.Mbc5EightMiB ? 8 : 32;
        Check(new FileInfo(image).Length == size << 20, $"{mode} 镜像容量错误。");
        Check(session.ReadGame(0, default).SequenceEqual(gb), $"{mode} 单游戏导出错误。");
        if (session.IsFixed)
        {
            session.Edit(0, "HELLO", null);
            Check(session.ReadGame(0, default).AsSpan(0x134, 5).SequenceEqual("HELLO"u8), "固定槽 ROM 标题未同步。");
        }
    }
    Render("fixed", 1080, 720);
    session.SelectProfile(Mode.BeggarMaxSram);
    session.ChooseMenu(0);
    session.ExportImage(image, default);
    Check(new FileInfo(image).Length == 0x100000, "空 GBC 目录长度错误。");
    session.Import([cart]);
    session.ExportImage(image, default);
    Check(new FileInfo(image).Length >= 0x108000, "GB 自由合卡失败。");
    if (args.Length >= 2)
    {
        session.FontPath = args[1];
        session.ChooseMenu(1);
        session.ExportImage(image, default);
        Check(new FileInfo(image).Length >= 0x108000, "GB 中文菜单生成失败。");
        session.SelectProfile(Mode.FcMbcx);
        var nes = new byte[16 + 0x4000 + 0x2000];
        "NES\x1a"u8.CopyTo(nes);
        nes[4] = nes[5] = 1;
        string nesPath = FileAt("Test.nes");
        File.WriteAllBytes(nesPath, nes);
        session.Import([nesPath]);
        var nesGame = session.ReadNesConfiguration(0);
        var manual = NesConfiguration.Manual(nesGame, 191, 0, 8192, 0, 0, 0, false);
        session.SetNesConfiguration(0, nesGame, manual);
        Check(session.ReadNesConfiguration(0).Mapper == 191, "手动 Mapper 配置未生效。");
        string mdPath = FileAt("Megadrive.md");
        byte[] md = new byte[65536];
        "SEGA MEGA DRIVE "u8.CopyTo(md.AsSpan(0x100));
        File.WriteAllBytes(mdPath, md);
        var snes = Enumerable.Repeat((byte)0xea, 65536).ToArray();
        var header = snes.AsSpan(0x7fc0, 64);
        header.Clear();
        header[..21].Fill(32);
        "SNES TEST"u8.CopyTo(header);
        header[21] = 0x20;
        header[22] = 2;
        header[23] = 6;
        header[24] = 5;
        header[25] = 1;
        header[26] = 0x33;
        BinaryPrimitives.WriteUInt16LittleEndian(header[28..], 0xedcb);
        BinaryPrimitives.WriteUInt16LittleEndian(header[30..], 0x1234);
        BinaryPrimitives.WriteUInt16LittleEndian(header[60..], 0x8000);
        string snesPath = FileAt("Super.sfc");
        File.WriteAllBytes(snesPath, snes);
        session.Import([mdPath, snesPath]);
        Check(session.GameCount == 3, "MIX 游戏导入失败。");
        session.ExportImage(image, default);
        Check(FcMbcxCodec.IsFcPrefix(File.ReadAllBytes(image)), "MIX v2 目录缺失。");
        session.Clear();
        session.Import([image]);
        Check(session.GameCount == 3 && session.ReadNesConfiguration(0).Mapper == 191 && session.ReadGame(1, default).SequenceEqual(md) &&
              session.ReadGame(2, default).SequenceEqual(snes), "MIX v2 镜像往返失败。");
        Render("mix", 1140, 740);
    }
    session.SetMode(false);
    session.SelectProfile(Mode.BeggarFram);
    session.Import([game1]);
    Check(session.Rows().Last().Disabled, "未选择菜单时必须禁用游戏 2。");
    // 仅模拟选中串口与已有分析结果。手选烧录器沿用原有流程，不打开端口。
    var ports = window.FindControl<ComboBox>("Ports")!;
    ports.ItemsSource = new[] { new DeviceChoice("TEST", "", null, "TEST") };
    ports.SelectedIndex = 0;
    window.FindControl<ComboBox>("Modules")!.SelectedIndex = 1;
    Check(SpinWait.SpinUntil(() =>
    {
        Dispatcher.UIThread.RunJobs();
        return ports.IsEffectivelyEnabled;
    }, 3000), "手选烧录器后界面未恢复。");
    Check(session.GameCount == 1 && session.Scan is null, "切换串口丢失本地游戏。");
    Render("guide-analyze", 1120, 715);
    CheckButton("Analyze", true, "PrimaryFill");
    var simulated = new WaterCartScanResult { NorId = [0x01, 0x7e], RawNorIdHex = "01 7E", ChipName = "TEST" };
    typeof(Form1).GetField("currentScanResult", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .SetValue(session, simulated);
    Render("guide-burn", 1120, 715);
    CheckButton("BurnButton", true, "PrimaryFill");
    CheckButton("Analyze", true, "Selection");
    // 检查方案 D 底部完成提示条、顶部完成徽标、四套主题切换与无头静音默认开关
    Check(window.SuppressSystemNotifications, "无头测试窗口应默认静音。");
    var statusFooter = window.FindControl<Border>("StatusFooter")!;
    var statusPill = window.FindControl<Border>("StatusPill")!;
    var statusText = window.FindControl<TextBlock>("Status")!;
    var rateText = window.FindControl<TextBlock>("Rate")!;
    var doneBadge = window.FindControl<Border>("DoneHeaderBadge")!;
    var doneBadgeText = window.FindControl<TextBlock>("DoneHeaderText")!;
    var themePicker = window.FindControl<ComboBox>("ThemePicker")!;
    window.ApplyFooterNotice(new(FooterNoticeKind.Success, "✓ 烧录完成，已重新扫描（12.3s）", "已完成 · 12.3s · 1.25 MiB/s", "✓ 烧录完成"));
    Check(statusFooter.Classes.Contains("burn-done") && statusPill.Classes.Contains("pill-success") &&
          !statusPill.Classes.Contains("pill-warn") && doneBadge.IsVisible && !doneBadge.Classes.Contains("pill-warn") &&
          statusText.Text == "✓ 烧录完成，已重新扫描（12.3s）" && rateText.Text == "已完成 · 12.3s · 1.25 MiB/s" &&
          doneBadgeText.Text == "✓ 烧录完成", "方案 D 成功态未正确应用。");
    foreach (var variant in new[] { DesktopTheme.Classic, DesktopTheme.Cheese, ThemeVariant.Dark, ThemeVariant.Light })
    {
        themePicker.SelectedItem = themePicker.Items.Cast<DesktopTheme>().Single(item => item.Variant == variant);
        Dispatcher.UIThread.RunJobs();
        Render($"burn-done-{variant.Key}", 1120, 715);
    }
    window.ApplyFooterNotice(new(FooterNoticeKind.Warning, "✓ 烧录完成（12.3s）· 自动重扫失败，请手动分析", "已完成 · 12.3s", "✓ 烧录完成（待重扫）"));
    Check(!statusFooter.Classes.Contains("burn-done") && !statusPill.Classes.Contains("pill-success") &&
          statusPill.Classes.Contains("pill-warn") && doneBadge.IsVisible && doneBadge.Classes.Contains("pill-warn") &&
          doneBadgeText.Text == "✓ 烧录完成（待重扫）", "方案 D 告警态未正确应用。");
    Render("burn-done-warn", 1120, 715);
    window.ClearCompletionNotice();
    Check(!statusFooter.Classes.Contains("burn-done") && !statusPill.Classes.Contains("pill-success") &&
          !statusPill.Classes.Contains("pill-warn") && !doneBadge.IsVisible && !doneBadge.Classes.Contains("pill-warn"),
          "清除方案 D 完成提示后状态未复位。");
    session.SelectDevice(null);
    session.Clear();
    Check(!session.HasContent, "清空后不应保留文件。");

    // 检查「卡带配置…」入口与弹窗（普通卡隐藏，1.2L 与 1.1V 虚拟时钟显示）
    var cfgBtn = window.FindControl<Button>("ConfigButton")!;
    var cfgSum = window.FindControl<TextBlock>("ConfigSummary")!;
    session.SelectProfile(Mode.BeggarFram);
    window.Render();
    Check(!cfgBtn.IsVisible && !cfgSum.IsVisible, "普通卡不应显示卡带配置入口。");

    session.SelectProfile(Mode.ChisFlash12L);
    Render("config-12l-main", 1220, 720);
    Check(cfgBtn.IsVisible && cfgSum.IsVisible, "1.2L 应显示卡带配置入口与摘要。");
    var dlg12l = window.BuildCurrentConfigDialog() ?? throw new Exception("1.2L 应能构建配置弹窗。");
    dlg12l.Show();
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    if (args.Length != 0)
    {
        using var f12l = dlg12l.CaptureRenderedFrame() ?? throw new Exception("未能渲染 1.2L 配置弹窗。");
        f12l.Save(Path.Combine(args[0], "config-12l-dialog.png"));
    }
    dlg12l.Close();

    session.SelectProfile(Mode.ChisFlash11VVirtualClock);
    window.Render();
    Check(cfgBtn.IsVisible && cfgSum.IsVisible, "1.1V 虚拟时钟应显示卡带配置入口。");
    var dlg11v = window.BuildCurrentConfigDialog() ?? throw new Exception("1.1V 虚拟时钟应能构建配置弹窗。");
    dlg11v.Show();
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    if (args.Length != 0)
    {
        using var f11v = dlg11v.CaptureRenderedFrame() ?? throw new Exception("未能渲染 1.1V 配置弹窗。");
        f11v.Save(Path.Combine(args[0], "config-11v-dialog.png"));
    }
    dlg11v.Close();

    // 检查右上角 GPIO / RTC 预览卡片与校时弹窗
    var gpioCard = window.FindControl<Border>("GpioCard")!;
    var gpioPrimary = window.FindControl<TextBlock>("GpioPrimary")!;
    session.SelectProfile(Mode.ChisFlash12L);
    window.SetSimulatedSensors(new GyroSample(8240, true, GyroSample.ExpectedSignature),
        new TiltSample(0x4A0, 0x2A0, true));
    Render("gpio-gyro-12l-main", 1220, 720);
    Check(gpioCard.IsVisible && gpioPrimary.Text!.Contains("dps"),
        "1.2L 右上角应显示实时陀螺仪角速度卡片。");
    var gyroDlg = window.BuildCurrentGyroDialog() ?? throw new Exception("1.2L 应能构建陀螺仪监控弹窗。");
    gyroDlg.Show();
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    if (args.Length != 0)
    {
        using var fGyro = gyroDlg.CaptureRenderedFrame() ?? throw new Exception("未能渲染陀螺仪监控弹窗。");
        fGyro.Save(Path.Combine(args[0], "gpio-gyro-dialog.png"));
    }
    gyroDlg.Close();
    window.SetSimulatedSensors(null, null);

    session.SelectProfile(Mode.ChisFlash11VVirtualClock);
    window.SetSimulatedRtc(
        GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 13, 20, 5), unixSeconds: (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
        null);
    Render("gpio-rtc-11v-main", 1220, 720);
    Check(gpioCard.IsVisible && gpioPrimary.Text!.Contains(':'), "1.1V 虚拟时钟右上角应显示 RTC 时间卡片。");

    // 渲染正版 GBA（宝可梦绿宝石 MX29L010 + RTC）与正版 GBC（宝可梦水晶 MBC30 + RTC）顶部动态卡片预览
    var gbaOfficialHdr = new byte[0xC0];
    System.Text.Encoding.ASCII.GetBytes("POKEMON EMER").CopyTo(gbaOfficialHdr, 0xA0);
    System.Text.Encoding.ASCII.GetBytes("BPEE").CopyTo(gbaOfficialHdr, 0xAC);
    var gbaOfficialGame = new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "POKEMON EMER", GameCode = "BPEE" };
    var gbaOfficialScan = new WaterCartScanResult
    {
        IsChipRecognized = false,
        HasGbaHeaderScan = true,
        OfficialGbaHeader = gbaOfficialHdr,
        DetectedGbaSaveFlashId = 0xC209,
        DetectedGbaSaveFlashBytes = 0x20000,
        DetectedGbaHardwareRtc = true,
        DetectedOfficialLegacyMode = "OfficialGbaFlashRtc",
        Games = [gbaOfficialGame],
        Entries = [new WaterCartEntry { HeaderGame = gbaOfficialGame, SourceTextOverride = "GBA Mask ROM", SaveTypeTextOverride = "FLASH 128 KiB" }],
    };
    session.ApplyScanForPreview(gbaOfficialScan);
    Render("official-gba-emerald", 1220, 720);
    Check(window.FindControl<TextBlock>("CardMenu")!.Text!.Contains("MX29L010"), "正版 GBA 顶部卡片应显示实测存档芯片 MX29L010。");
    Check(window.FindControl<TextBlock>("CardGames")!.Text!.Contains("128 KiB"), "正版 GBA 顶部卡片应显示实测存档容量 128 KiB。");

    var gbcOfficialHdr = new byte[0x150];
    System.Text.Encoding.ASCII.GetBytes("PM_CRYSTAL ").CopyTo(gbcOfficialHdr, 0x134);
    gbcOfficialHdr[0x147] = 0x10;
    gbcOfficialHdr[0x148] = 0x06; // 2 MiB
    gbcOfficialHdr[0x149] = 0x05; // 64 KiB (MBC30)
    var gbcOfficialGame = new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "PM_CRYSTAL", GameCode = "0x10" };
    var gbcOfficialScan = new WaterCartScanResult
    {
        IsChipRecognized = false,
        IsBeggarMaxGbcMode = true,
        DetectedGbcCartridgeType = 0x10,
        OfficialGbcHeader = gbcOfficialHdr,
        DetectedOfficialLegacyMode = "OfficialGbcMbc3Rtc",
        Games = [gbcOfficialGame],
        Entries = [new WaterCartEntry { HeaderGame = gbcOfficialGame, AllocatedSizeBytesOverride = 0x200000, SaveLengthBytesOverride = 0x10000, SourceTextOverride = "GB/GBC Mask ROM", SaveTypeTextOverride = "64 KiB", MbcTypeOverride = 0x10 }],
    };
    session.ApplyScanForPreview(gbcOfficialScan);
    window.SetSimulatedRtc(null, Mbc3RtcFooter.FromRegisters([25, 18, 14, 128, 0]));
    Render("official-gbc-crystal", 1220, 720);
    Check(window.FindControl<TextBlock>("Sector")!.Text == "MBC30 + RTC", "正版 GBC 水晶顶部卡片应显示 MBC30 + RTC。");
    Check(window.FindControl<TextBlock>("Capacity")!.Text == "2 MiB", "正版 GBC 水晶顶部卡片应显示 2 MiB ROM。");
    PocketCameraChecks.Run(Check, temp.FullName);
    PocketCameraChecks.Preview(window, Render, Check, args);

    // 恢复 1.1V 虚拟时钟状态以便后续弹窗检查
    session.SetMode(gb: false);
    session.SelectProfile(Mode.ChisFlash11VVirtualClock);
    window.SetSimulatedRtc(
        GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 13, 20, 5), unixSeconds: (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
        null);
    Render("gpio-rtc-11v-main", 1220, 720);
    var rtcGbaDlg = window.BuildCurrentRtcDialog() ?? throw new Exception("1.1V 应能构建 GBA RTC 校时弹窗。");
    rtcGbaDlg.Show();
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    if (args.Length != 0)
    {
        using var fGba = rtcGbaDlg.CaptureRenderedFrame() ?? throw new Exception("未能渲染 GBA RTC 校时弹窗。");
        fGba.Save(Path.Combine(args[0], "gpio-rtc-11v-dialog.png"));
    }
    rtcGbaDlg.Close();

    session.SetMode(true);
    session.SelectProfile(Mode.MbcxRtcThirtyTwoMiB);
    window.SetSimulatedRtc(null,
        new Mbc3RtcFooter(30, 15, 8, 42, 0, 30, 15, 8, 42, 0, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    window.Render();
    Check(gpioCard.IsVisible && gpioPrimary.Text!.Contains(':'), "MBCX RTC 右上角应显示 MBC3 RTC 卡片。");
    var rtcMbcDlg = window.BuildCurrentRtcDialog() ?? throw new Exception("MBCX RTC 应能构建 MBC3 校时弹窗。");
    rtcMbcDlg.Show();
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    if (args.Length != 0)
    {
        using var fMbc = rtcMbcDlg.CaptureRenderedFrame() ?? throw new Exception("未能渲染 MBC3 RTC 校时弹窗。");
        fMbc.Save(Path.Combine(args[0], "gpio-rtc-mbc3-dialog.png"));
    }
    rtcMbcDlg.Close();
    window.SetSimulatedRtc(null, null);
    session.SetMode(false);

    // 校验供电策略：AG32 延迟关电仅在有写入活动时保持供电 5000ms，上电 333ms 仅执行一次
    var delayed = CartridgeCatalog.FindById("chisflash.1.2l")!.Power;
    Check(delayed.Mode == CartridgePowerMode.DelayedPowerOff && delayed.BootSettleMs == 333 && delayed.SaveCommitHoldMs == 5000,
        "1.2L 供电策略应为 333ms / 5000ms 延迟关电。");

    var readWaits = new List<int>();
    var readLogs = new List<string>();
    using (var readSession = new WaterDeviceProtocol("COM1") { DelayAction = readWaits.Add })
    {
        readSession.ConfigurePowerPolicy(delayed, readLogs.Add);
        readSession.ApplyBootSettleIfNeeded();
        readSession.ApplyBootSettleIfNeeded();
    }
    Check(readWaits.SequenceEqual([333]) && readLogs.Count == 1,
        $"只读会话等待序列异常：{string.Join(",", readWaits)}");

    var writeWaits = new List<int>();
    var writeLogs = new List<string>();
    using (var writeSession = new WaterDeviceProtocol("COM1") { DelayAction = writeWaits.Add })
    {
        writeSession.ConfigurePowerPolicy(delayed, writeLogs.Add);
        writeSession.ApplyBootSettleIfNeeded();
        writeSession.MarkWriteActivity();
    }
    Check(writeWaits.SequenceEqual([333, 5000]) && writeLogs.Count == 2,
        $"写入会话等待序列异常：{string.Join(",", writeWaits)}");

    var demandWaits = new List<int>();
    using (var demandSession = new WaterDeviceProtocol("COM1") { DelayAction = demandWaits.Add })
    {
        demandSession.ConfigurePowerPolicy(new CartridgePowerPolicy(3.3, CartridgePowerMode.OnDemand, null, null));
        demandSession.ApplyBootSettleIfNeeded();
        demandSession.MarkWriteActivity();
    }
    Check(demandWaits.Count == 0, "OnDemand 策略不应附加额外等待。");

    // 校验 RTC 尾标编解码器（GBA 16B / GBC MBC3 48B & 44B）与模拟总线读写波形
    CheckRtcSaveAndProtocol();

    // 校验 1.2V / 1.2L 陀螺仪（0x8600..8603）与重力倾斜（0x8000..8500）SRAM 协议
    CheckGyroAndTiltProtocol();

    // 校验 1.2L CFD8_MAILBOX 震感库编解码（真文件 50/30 槽 CRC 对拍）与模拟总线写入
    CheckCfd8HapticsProtocol(window, args);

    // 校验外置语言文件（zh_CN.ini 与 en_US.ini 的 [client] 键一致性）并渲染英文弹窗截图
    CheckExternalLocalization(window, args);
CheckOnlineCoverCatalog(window, args);
CheckCapacityOverflowDetection(window, args);
    CheckGbaMenuSyncAndLanguage(window);

    // 逐卡核对产品、烧录策略、CHDR v2 与正版卡协议。
    BurnPolicyChecks.Run(Check);
    CheckCartridgeStrategySimulation();
    CheckChdrDirectoryCodec();
    ChdrCartridgeChecks.Run(Check, themePath);
    MtpCartridgeChecks.Run(Check, themePath, gba, FileAt("cover.png"));
    CheckOfficialCartridgesAndProtocols();
    CheckGenericFlashSramPatching();
    CheckBurnLoggingParity();
    SafetyParityChecks.Run(Check, temp.FullName);
    RepairDiagnosticsChecks.Run(Check, temp.FullName);
    BurnConsistencyChecks.Run(Check, temp.FullName);
    MenuResourcesChecks.Run(Check, temp.FullName);
    MixAndFixedSlotChecks.Run(Check, temp.FullName);
    GbaFlashSaveRegressionChecks.Run(Check, temp.FullName);
    BatchSixParityChecks.Run(Check, temp.FullName);
    SuperChisChecks.Run(Check, temp.FullName);
    FlashGbxChecks.Run(Check, window, temp.FullName);
    LocalizationChecks.Run(Check, temp.FullName);
    ChaosFuzzChecks.Run(Check, window, temp.FullName);
    WorkspaceModesAndMacBundleChecks.Run(Check, temp.FullName);

    Console.WriteLine($"PASS · {checks} 项桌面离线检查 · {Environment.OSVersion.Platform}");
}
finally
{
    window.Close();
    temp.Delete(true);
}

void CheckCartridgeStrategySimulation()
{
    var all = CartridgeCatalog.All;
    Check(all.Count == 47, $"期望 47 条卡带目录条目，实际 {all.Count} 条。");
    Check(CartridgeCatalog.Warnings.Count == 0,
        $"正式卡带目录不应有组合警告：{string.Join(" | ", CartridgeCatalog.Warnings)}");

    int rtcSupportedCount = 0;
    foreach (var entry in all)
    {
        var bundle = CartridgeModuleResolver.Resolve(entry);
        Check(bundle.Nor.Strategy == entry.WriteStrategy && bundle.SaveIo.Strategy == entry.SaveIoStrategy,
            $"策略装配不一致：{entry.Id}");

        // NOR 策略行为仿真
        if (bundle.Nor.IsReadOnly)
        {
            Check(!bundle.Nor.ValidateRomCount(1).IsValid, $"{entry.Id} 只读正版卡应拒绝烧录 ROM。");
            Check(!bundle.Nor.SupportsMenu, $"{entry.Id} 只读正版单卡不应支持菜单。");
        }
        else if (bundle.Nor.IsSingleGame)
        {
            Check(bundle.Nor.ValidateRomCount(1).IsValid, $"{entry.Id} 单卡应允许 1 个 ROM。");
            Check(!bundle.Nor.ValidateRomCount(0).IsValid && !bundle.Nor.ValidateRomCount(2).IsValid,
                $"{entry.Id} 单卡应拒绝 0 或 2 个 ROM。");
            Check(!bundle.Nor.SupportsMenu, $"{entry.Id} 单卡不应支持菜单。");
        }
        else if (bundle.Nor.FixedSlotCount is { } slots)
        {
            Check(bundle.Nor.ValidateRomCount(1).IsValid && bundle.Nor.ValidateRomCount(slots).IsValid,
                $"{entry.Id} 固定槽位应允许 1..{slots} 个 ROM。");
            Check(!bundle.Nor.ValidateRomCount(slots + 1).IsValid,
                $"{entry.Id} 固定槽位应拒绝超过 {slots} 个 ROM。");
        }
        else if (bundle.Nor.Strategy is CartridgeWriteStrategy.LegacyBucket4M or CartridgeWriteStrategy.Chm1Fragment)
        {
            Check(bundle.Nor.SupportsMenu && bundle.Nor.RequiresSramBackupBeforeScan && bundle.Nor.HasBankSwitchLockRisk,
                $"{entry.Id} 1.0G/CHM1 必须标记菜单、扫前备份 SRAM 与锁页风险。");
        }
        else if (bundle.Nor.Strategy == CartridgeWriteStrategy.WlmiV2)
        {
            Check(bundle.Nor.SupportsMenu && bundle.Nor.UsesWaterLinkLayout,
                $"{entry.Id} 水线策略必须支持菜单并使用 WLMI 布局。");
        }
        else if (bundle.Nor.Strategy == CartridgeWriteStrategy.MixV2)
        {
            Check(bundle.Nor.IsMix, $"{entry.Id} MIX 策略标识错误。");
        }

        if (bundle.SaveIo.SupportsRtcFooter) rtcSupportedCount++;
    }
    Check(rtcSupportedCount == 10, $"期望仅 10 条时钟卡支持 RTC 尾标，实际 {rtcSupportedCount} 条。");

    // 精确核对关键卡型策略与参数（捕捉此前 1.1V/1.2V/1.2L 错配 DirectChipRam 的问题）
    foreach (string flashId in new[] { "chisflash.1.1.flash", "chisflash.1.1.flash-rtc", "chisflash.1.1v.real-clock", "chisflash.1.1v.virtual-clock" })
    {
        var io = CartridgeModuleResolver.ResolveById(flashId)!.SaveIo;
        Check(io.Strategy == CartridgeSaveIoStrategy.DirectChipFlash &&
              io.UsesFlashSaveProtocol &&
              io.RequiresChipEraseBeforeWrite &&
              io.DefaultSaveLengthBytes == 0x20000 &&
              io.MaximumSaveLengthBytes == 0x20000 &&
              io.ChipStorageLabel == "FLASH",
            $"{flashId} 应使用 DirectChipFlash（128 KiB 默认，支持 64/128 KiB，写前擦除）。");
    }
    foreach (string framId in new[] { "chisflash.1.0", "chisflash.1.2" })
    {
        var io = CartridgeModuleResolver.ResolveById(framId)!.SaveIo;
        Check(io.Strategy == CartridgeSaveIoStrategy.DirectChipFram &&
              io.UsesFramSaveProtocol &&
              !io.RequiresChipEraseBeforeWrite &&
              io.DefaultSaveLengthBytes == 0x8000 &&
              io.MaximumSaveLengthBytes == 0x20000 &&
              io.ChipStorageLabel == "FRAM",
            $"{framId} 物理铁电单卡应使用 DirectChipFram（默认 32 KiB，最大 128 KiB，无需擦除）。");
    }
    foreach (string vFramId in new[] { "chisflash.1.2v", "chisflash.1.2l" })
    {
        var io = CartridgeModuleResolver.ResolveById(vFramId)!.SaveIo;
        Check(io.Strategy == CartridgeSaveIoStrategy.DirectChipFram &&
              io.UsesFramSaveProtocol &&
              !io.RequiresChipEraseBeforeWrite &&
              io.DefaultSaveLengthBytes == 0x20000 &&
              io.MaximumSaveLengthBytes == 0x20000 &&
              io.ChipStorageLabel == "FRAM",
            $"{vFramId} AG32 虚拟存档单卡默认导出容量应为 128 KiB（0x20000）。");
    }
    var c10vIo = CartridgeModuleResolver.ResolveById("chisflash.1.0v")!.SaveIo;
    Check(c10vIo.Strategy == CartridgeSaveIoStrategy.DirectChipRam &&
          c10vIo.DefaultSaveLengthBytes == 0x20000 &&
          c10vIo.MaximumSaveLengthBytes == 0x20000 &&
          c10vIo.ChipStorageLabel == "SRAM",
        "1.0V 应使用 DirectChipRam (SRAM) 且默认导出 128 KiB (0x20000)。");

    // 联合仿真：1.1V 虚拟时钟 + 16B RTC 尾标剥离 + 长度校验
    var v11Io = CartridgeModuleResolver.ResolveById("chisflash.1.1v.virtual-clock")!.SaveIo;
    var sampleUtc = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    var gbaSav64Plus16 = RtcSaveFooterCodec.AppendGba(new byte[0x10000],
        GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 20, 0, 0), unixSeconds: (ulong)sampleUtc.ToUnixTimeSeconds()));
    Check(v11Io.SupportsRtcFooter &&
          RtcSaveFooterCodec.TryParseGba(gbaSav64Plus16, out int len64, out _) &&
          v11Io.ValidateImportLength(len64).IsValid,
        "1.1V 虚拟时钟导入 64 KiB + 16B 应剥离尾标并通过校验。");
    var gbaSav128Plus16 = RtcSaveFooterCodec.AppendGba(new byte[0x20000],
        GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 20, 0, 0), unixSeconds: (ulong)sampleUtc.ToUnixTimeSeconds()));
    Check(RtcSaveFooterCodec.TryParseGba(gbaSav128Plus16, out int len128, out _) &&
          v11Io.ValidateImportLength(len128).IsValid,
        "1.1V 虚拟时钟导入 128 KiB + 16B 应剥离尾标并通过校验。");
    Check(!v11Io.ValidateImportLength(0x8000).IsValid &&
          !RtcSaveFooterCodec.TryParseGba(new byte[0x10011], out _, out _) &&
          !v11Io.ValidateImportLength(0x10011).IsValid,
        "1.1V 虚拟时钟应拒绝 32 KiB 或非法长度（64 KiB + 17B）。");

    // 联合仿真：1.2L FRAM 接受 32/128 KiB 且不支持 RTC 尾标
    var c12lIo = CartridgeModuleResolver.ResolveById("chisflash.1.2l")!.SaveIo;
    Check(!c12lIo.SupportsRtcFooter && c12lIo.ValidateImportLength(0x8000).IsValid && c12lIo.ValidateImportLength(0x20000).IsValid,
        "1.2L 应接受 32/128 KiB FRAM 存档且不启用 RTC 尾标。");

    // 联合仿真：非常规/实验组合只给出引导警告，不抛异常阻拦
    void ExpectWarning(CartridgeCatalog.Entry custom, string caseName)
    {
        var warns = CartridgeCatalog.CheckEntryWarnings(custom);
        Check(warns.Count > 0, $"非常规组合应给出引导警告：{caseName}");
    }

    var v11Entry = CartridgeCatalog.FindById("chisflash.1.1v.virtual-clock")!;
    var c12lEntry = CartridgeCatalog.FindById("chisflash.1.2l")!;
    var c10vEntry = CartridgeCatalog.FindById("chisflash.1.0v")!;
    var chm1Entry = CartridgeCatalog.FindById("chisflash.1.0g.chm1")!;
    var mbcxEntry = CartridgeCatalog.FindById("gbc.mbcx-rtc.32m")!;

    ExpectWarning(v11Entry with { SaveIoStrategy = CartridgeSaveIoStrategy.DirectChipRam }, "Flash+DirectChipRam");
    ExpectWarning(c12lEntry with { SaveIoStrategy = CartridgeSaveIoStrategy.DirectChipRam }, "Fram+DirectChipRam");
    ExpectWarning(c10vEntry with { SaveIoStrategy = CartridgeSaveIoStrategy.DirectChipFlash }, "Sram+DirectChipFlash");
    ExpectWarning(v11Entry with { Power = new CartridgePowerPolicy(3.3, CartridgePowerMode.DelayedPowerOff, 333, null) }, "DelayedPowerOff 缺 saveCommitHoldMs");
    ExpectWarning(v11Entry with { MaxGames = 2 }, "SingleAtZero+MaxGames=2");
    ExpectWarning(chm1Entry with { BankSwitchLockRisk = false }, "Chm1Fragment 缺锁页标记");
    ExpectWarning(c12lEntry with { HapticBank = null }, "HapticBankV2 缺 hapticBank");
    ExpectWarning(mbcxEntry with { Platform = CartridgePlatform.GBA }, "GbcPhysicalRam 配 GBA");

    // 校验 2026-12-25 人工审核落盘字段（GBC / MIX / VFHRAM / EEPROM / 水线 / 1.0G 免电池）
    foreach (string sramId in new[] { "gbc.beggar-max.free", "gbc.beggar-max.legacy-free", "gbc.mbc5.8m-5slots", "gbc.mbc5-max.32m-16in1", "mix.fc-mbcx" })
    {
        var e = CartridgeCatalog.FindById(sramId)!;
        Check(e.Battery == CartridgeBattery.Present && e.SaveInterface == CartridgeSaveInterface.Sram &&
              e.SaveIsVirtual == false && e.SaveBackend == CartridgeSaveBackend.DirectChip &&
              e.Power.Mode == CartridgePowerMode.OnDemand && e.Gpio.Clock == GbaClockKind.None &&
              e.Gpio.Gyro == CartridgeGyroKind.None && e.Gpio.Rumble == CartridgeRumbleKind.None,
            $"{sramId} 审核字段不符合物理 SRAM 电池存档约定。");
    }
    foreach (string rtcId in new[] { "gbc.mbcx-rtc.8m", "gbc.mbcx-rtc.32m" })
    {
        var e = CartridgeCatalog.FindById(rtcId)!;
        Check(e.Battery == CartridgeBattery.Present && e.SaveInterface == CartridgeSaveInterface.Sram &&
              e.SaveIsVirtual == false && e.SaveBackend == CartridgeSaveBackend.DirectChip &&
              e.Power.Mode == CartridgePowerMode.OnDemand && e.Gpio.Clock == GbaClockKind.RealTime &&
              e.Gpio.Rumble == CartridgeRumbleKind.None,
            $"{rtcId} 审核字段不符合 MBCX RTC 约定。");
    }
    var vfhram = CartridgeCatalog.FindById("gbc.vfhram")!;
    Check(vfhram.NominalCapacityMiB == 32 && vfhram.HasHardwareId && vfhram.DetectionMarkers.Contains("CHVF") &&
          vfhram.Battery == CartridgeBattery.Absent && vfhram.SaveInterface == CartridgeSaveInterface.Sram &&
          vfhram.SaveIsVirtual == true && vfhram.SaveBackend == CartridgeSaveBackend.SpiFlash &&
          vfhram.Gpio.Clock == GbaClockKind.RealTime && vfhram.Gpio.Gyro == CartridgeGyroKind.None &&
          vfhram.Gpio.Rumble == CartridgeRumbleKind.None,
        "gbc.vfhram 审核字段不符合 VF303 虚铁约定。");
    foreach (string eepromId in new[] { "gba.official.eeprom", "gba.official.tilt", "gba.official.solar-rtc", "gbc.official.mbc7", "gbc.official.tama5" })
    {
        Check(CartridgeCatalog.FindById(eepromId)!.SaveInterface == CartridgeSaveInterface.Eeprom,
            $"{eepromId} 应使用 CartridgeSaveInterface.Eeprom。");
    }
    Check(CartridgeCatalog.FindById("gba.official.gyro-rumble")!.SaveInterface == CartridgeSaveInterface.Sram,
        "gba.official.gyro-rumble 应使用 CartridgeSaveInterface.Sram（32 KiB FRAM/SRAM，SRAM_F_V103）。");
    foreach (string id in new[] { "chisflash.1.0g.batteryless", "chisflash.1.0g.chm1-batteryless", "chisflash.1.0g.battery", "chisflash.1.0g.chm1" })
    {
        var e = CartridgeCatalog.FindById(id)!;
        Check(e.SaveInterface == CartridgeSaveInterface.Sram && e.Gpio.Clock == GbaClockKind.None,
            $"{id} 应标明 SaveInterface=Sram 且无时钟。");
    }
    foreach (string wlId in new[] { "waterlink.sram", "waterlink.chimera", "waterlink.mtp-chdr" })
    {
        var e = CartridgeCatalog.FindById(wlId)!;
        Check(e.Battery == CartridgeBattery.Absent && e.SaveInterface == CartridgeSaveInterface.Sram &&
              e.Gpio.Clock == GbaClockKind.None,
            $"{wlId} 应标明无纽扣电池、SRAM 接口且无时钟。");
    }
    ExpectWarning(CartridgeCatalog.FindById("gba.official.eeprom")! with { SaveInterface = CartridgeSaveInterface.Unknown },
        "EEPROM 策略缺 saveInterface=Eeprom");
}

void CheckGyroAndTiltProtocol()
{
    var bus = new FakeGbaSramSensorBus { LiveGyroRawZ = -8000, LiveGyroValid = true, LiveX = 0x4A0, LiveY = 0x2A0, LiveTiltReady = true };
    var g = CartridgeGyroProtocol.ReadGyro(bus);
    Check(bus.GyroLatchedFirst && g.IsDetected && g.Valid && g.RawZ == -8000 && Math.Abs(g.DegreesPerSecond - (-70.0)) < 0.001,
        $"陀螺仪协议读取异常：raw={g.RawZ}, dps={g.DegreesPerSecond}, sig=0x{g.Signature:X2}");

    var t = CartridgeGyroProtocol.ReadTilt(bus);
    Check(bus.TiltSequenceMatched && t.Ready && t.X == 0x4A0 && t.Y == 0x2A0 &&
          Math.Abs(t.Xg - 1.0) < 0.001 && Math.Abs(t.Yg - (-1.0)) < 0.001,
        $"重力倾斜协议读取异常：X=0x{t.X:X3}, Y=0x{t.Y:X3}, ready={t.Ready}");

    // 正版 GBA GPIO 压电陀螺仪（RZWJ）模拟总线验证
    var officialBus = new FakeOfficialGbaGyroBus(0x1FFE, 0x0CF2);
    var og = CartridgeGyroProtocol.ReadOfficialGbaGyro(officialBus, zeroCenter: 0x679);
    Check(og.IsDetected && og.Raw16 == 0x0CF2 && og.Adc12 == 0x679 && og.SignedDelta == 0 &&
          officialBus.FramesIssued == 2 && !officialBus.RumbleEverSet && !officialBus.Enabled,
        $"正版 GPIO 陀螺仪热身重读/解码异常：det={og.IsDetected}, raw=0x{og.Raw16:X4}, adc=0x{og.Adc12:X3}, frames={officialBus.FramesIssued}, rumble={officialBus.RumbleEverSet}, en={officialBus.Enabled}");

    var openBus = new FakeOfficialGbaGyroBus(0xFFFF);
    Check(!CartridgeGyroProtocol.ReadOfficialGbaGyro(openBus).IsDetected, "开路 0xFFFF 不得误判为正版陀螺仪。");
    var zeroBus = new FakeOfficialGbaGyroBus(0x0000);
    Check(!CartridgeGyroProtocol.ReadOfficialGbaGyro(zeroBus).IsDetected, "全低 0x0000 不得误判为正版陀螺仪。");
    var floatingSramBus = new FakeFloatingSramSensorBus();
    Check(!CartridgeGyroProtocol.ReadGyro(floatingSramBus).IsDetected &&
          !CartridgeGyroProtocol.ReadTilt(floatingSramBus).Ready,
        "全 0xFF 浮空空槽不得被 ReadGyro 或 ReadTilt 误判为传感器在线。");

    int delayedMs = 0;
    CartridgeGyroProtocol.PulseOfficialGbaRumble(officialBus, ms => delayedMs = ms, 120);
    Check(officialBus.RumbleEverSet && !officialBus.RumbleActive && !officialBus.Enabled && delayedMs == 120,
        "点动震动后必须关闭马达与 GPIO 使能。");

    var officialGyroBundle = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbaGyroRumble")!;
    var summary = CartridgeGpioSummaryBuilder.Build(officialGyroBundle, isPocketCamera: false);
    Check(summary.IsVisible && summary.HasGyro && !summary.Secondary.Contains("LSM6DSR", StringComparison.OrdinalIgnoreCase),
        $"正版陀螺仪卡片元数据异常：primary={summary.Primary}, secondary={summary.Secondary}");
}

void CheckCfd8HapticsProtocol(MainWindow mainWindow, string[] checkArgs)
{
    // 1. 真实文件字节级 CRC32 对拍：shared-50-slots.json（50/50 槽）与 dragonball-v5-30-slots.json（16/16 非空 + 14 空槽）
    string bank50Path = @"F:\dev\chisflash1.2v\haptics\shared-50-slots.json";
    string bank30Path = @"F:\dev\chisflash1.2v\haptics\dragonball-advance-v5-30-slots.json";
    Check(File.Exists(bank50Path), $"未找到本地 50 槽震感库：{bank50Path}");
    Check(File.Exists(bank30Path), $"未找到本地 30 槽震感库：{bank30Path}");

    string bank50Json = File.ReadAllText(bank50Path);
    var parsed50 = HapticBankCodec.ParseBankJson(bank50Json);
    Check(parsed50.Capacity == 50 && parsed50.PopulatedCount == 50 && parsed50.FileCrcs.Count == 50,
        $"shared-50-slots.json 解析异常：cap={parsed50.Capacity}, populated={parsed50.PopulatedCount}, crcs={parsed50.FileCrcs.Count}");
    int crc50Matched = 0;
    for (int i = 0; i < 50; i++)
    {
        uint actual = HapticBankCodec.ComputeProgramCrc32(parsed50.Slots[i]!);
        uint expected = parsed50.FileCrcs[i];
        Check(actual == expected, $"shared-50-slots.json 槽位 #{i + 1} CRC32 不一致：actual=0x{actual:X8}, expected=0x{expected:X8}");
        crc50Matched++;
    }
    Check(crc50Matched == 50, "50 槽 CRC32 对拍未全部通过。");

    string bank30Json = File.ReadAllText(bank30Path);
    var parsed30 = HapticBankCodec.ParseBankJson(bank30Json);
    Check(parsed30.Capacity == 30 && parsed30.PopulatedCount == 16 && parsed30.FileCrcs.Count == 30,
        $"dragonball-v5-30-slots.json 解析异常：cap={parsed30.Capacity}, populated={parsed30.PopulatedCount}, crcs={parsed30.FileCrcs.Count}");
    for (int i = 0; i < 30; i++)
    {
        var slot = parsed30.Slots[i];
        if (slot is null)
            Check(parsed30.FileCrcs[i] == 0, $"30 槽空槽 #{i + 1} 期望 CRC=0。");
        else
            Check(HapticBankCodec.ComputeProgramCrc32(slot) == parsed30.FileCrcs[i],
                $"30 槽 #{i + 1} CRC32 不一致。");
    }

    // 2. 宽松解析：允许无 schema、无 crcs、无 sha256 的自定义 programs 列表
    var custom = HapticBankCodec.ParseBankJson("""
        {"programs":[{"id":1,"kind":"legacy","repeat":2,"steps":[{"on":true,"ms":30},{"on":false,"ms":70}]}]}
        """);
    Check(custom.Capacity == 30 && custom.PopulatedCount == 1 && custom.Slots[0]!.OpCode == 1,
        "自定义 legacy 震感 JSON 解析异常。");

    // 3. 完整 CFD8_MAILBOX 模拟总线端到端验证（50 槽写入 + sustain + release + legacy + 清空 + op=6 高掩码查询）
    var bus50 = new FakeCfd8MailboxBus(logicSlots: 50);
    var mixedSlots = new HapticSlot?[50];
    mixedSlots[0] = parsed50.Slots[0]; // driver op=3
    mixedSlots[1] = custom.Slots[0]! with { Id = 2 }; // legacy op=1
    mixedSlots[2] = new HapticSlot(3, "driver", "sustain", 1,
        [new HapticStep(253, 20, 40, true), new HapticStep(252, 40, 60, true), new HapticStep(253, 30, 0, true)],
        HapticDriverProfile.Default, IsRelease: false, SustainStart: 1, SustainEnd: 2); // sustain op=4
    mixedSlots[3] = new HapticSlot(4, "driver", "release", 1, [], HapticDriverProfile.Default, IsRelease: true); // release op=5
    mixedSlots[49] = parsed50.Slots[49]; // 高位槽位 #50（测试 op=6 高 18 位掩码）

    CartridgeHapticsProtocol.WriteBank(bus50, mixedSlots);
    Check(bus50.WriteActivityMarked, "WriteBank 必须调用 MarkWriteActivity 以便 AG32 关电前保持供电 5000ms。");
    Check(bus50.StoppedBeforeWrite, "WriteBank 开始前应先发送 0xA500 停震。");
    Check(!bus50.DiagWindowOpen, "WriteBank 结束后必须关闭 0xFF00A0 诊断窗口。");
    Check(bus50.UploadedCount == 50, $"50 槽写入应发送 50 个槽位请求（实际 {bus50.UploadedCount}）。");

    var lib50 = CartridgeHapticsProtocol.QueryLibraryStatus(bus50);
    Check(lib50.Capacity == 50 && lib50.OccupiedCount == 5 &&
          ((lib50.FullMask >> 0) & 1UL) == 1 &&
          ((lib50.FullMask >> 1) & 1UL) == 1 &&
          ((lib50.FullMask >> 2) & 1UL) == 1 &&
          ((lib50.FullMask >> 3) & 1UL) == 1 &&
          ((lib50.FullMask >> 49) & 1UL) == 1 &&
          ((lib50.FullMask >> 4) & 1UL) == 0,
        $"50 槽 op=6 完整掩码查询异常：cap={lib50.Capacity}, occupied={lib50.OccupiedCount}, mask=0x{lib50.FullMask:X}");

    // 4. 负例验证：分包次序错误（result=5）、SPI 不可用（result=3）、30 槽固件拒写 50 槽库
    var orderErrBus = new FakeCfd8MailboxBus(logicSlots: 50) { InjectOrderErrorAtWord = 5 };
    bool orderFailed = false;
    try { CartridgeHapticsProtocol.WriteBank(orderErrBus, [custom.Slots[0]]); }
    catch (IOException) { orderFailed = true; }
    Check(orderFailed && !orderErrBus.DiagWindowOpen, "分包次序错误应立即中止并关闭诊断窗口。");

    var noSpiBus = new FakeCfd8MailboxBus(logicSlots: 50) { ForceResultCode = 3 };
    bool noSpiFailed = false;
    try { CartridgeHapticsProtocol.WriteBank(noSpiBus, [custom.Slots[0]]); }
    catch (IOException ex) { noSpiFailed = ex.Message.Contains("3"); }
    Check(noSpiFailed, "SPI 震感存储不可用（result=3）应给出清晰错误。");

    var bus30 = new FakeCfd8MailboxBus(logicSlots: 30);
    bool need50Failed = false;
    try { CartridgeHapticsProtocol.WriteBank(bus30, mixedSlots); }
    catch (IOException) { need50Failed = true; }
    Check(need50Failed, "30 槽固件应拒绝写入 50 槽库。");

    // 5. 渲染中文态 1.2L CFD8 配置弹窗截图（已加载真实 shared-50-slots.json）
    mainWindow.Session.SelectProfile(Mode.ChisFlash12L);
    mainWindow.SetSelectedHapticBankForPreview(bank50Path, bank50Json);
    var cfgDlg = mainWindow.BuildCurrentConfigDialog()!;
    cfgDlg.Show();
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    if (checkArgs.Length != 0)
    {
        using var frame = cfgDlg.CaptureRenderedFrame() ?? throw new Exception("未能渲染 config-12l-cfd8-zh.png");
        frame.Save(Path.Combine(checkArgs[0], "config-12l-cfd8-zh.png"));
    }
    cfgDlg.Close();
}

void CheckGbaMenuSyncAndLanguage(MainWindow mainWindow)
{
    // 1. 内置菜单资产与版本标记一致性校验
    string clientAssets = Path.Combine(AppContext.BaseDirectory, "Assets");
    string menuVersionPath = Path.Combine(clientAssets, "menu-version.txt");
    Check(File.Exists(menuVersionPath), "输出目录缺少 Assets/menu-version.txt");
    string? bundledTag = GbaMenuSync.GetBundledTag();
    Check(!string.IsNullOrWhiteSpace(bundledTag), "GbaMenuSync.GetBundledTag() 返回空");
    static Version? ParseMenuVer(string? tag) =>
        Version.TryParse(tag?.TrimStart('v').Replace("-r", "."), out var v) ? v : null;
    Check(ParseMenuVer(bundledTag) >= ParseMenuVer("v2026.11.30-r6"),
        $"内置菜单版本过旧：{bundledTag}（期望 >= v2026.11.30-r6）");

    byte[] nsBytes = File.ReadAllBytes(Path.Combine(clientAssets, "menu_NS.gba"));
    byte[] nsLiteBytes = File.ReadAllBytes(Path.Combine(clientAssets, "menu_NSLite.gba"));
    string nsTitle = System.Text.Encoding.ASCII.GetString(nsBytes, 0xA0, 12).TrimEnd('\0');
    string nsLiteTitle = System.Text.Encoding.ASCII.GetString(nsLiteBytes, 0xA0, 12).TrimEnd('\0');
    string nsLiteAscii = System.Text.Encoding.ASCII.GetString(nsLiteBytes);
    Check(nsTitle == "NS MULTIMENU" && GbaMenuRomService.HasUniversalMenuSignature(nsBytes),
        $"menu_NS.gba 异常：title='{nsTitle}'");
    Check(nsLiteTitle == "NS LITE MENU" && GbaMenuRomService.HasSimplifiedNsMenuSignature(nsLiteBytes) &&
          nsLiteAscii.Contains("USE ROM BUILDER", StringComparison.Ordinal) &&
          nsLiteAscii.Contains("ADD GAMES VIA USB", StringComparison.Ordinal),
        $"menu_NSLite.gba 异常：title='{nsLiteTitle}'");

    string repoRoot = Path.GetFullPath(Path.Combine(PortableSource(), "..", ".."));
    string builderAssets = Path.Combine(repoRoot, "GbaMultiMenuBuilder", "Assets");
    Check(Directory.Exists(builderAssets), $"缺少合卡器菜单资源目录 {builderAssets}");
    Check(nsBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(builderAssets, "menu_NS.gba"))),
        "GbaMultiMenuBuilder/Assets/menu_NS.gba 与客户端不一致");
    Check(nsLiteBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(builderAssets, "menu_NSLite.gba"))),
        "GbaMultiMenuBuilder/Assets/menu_NSLite.gba 与客户端不一致");

    // 2. GbaMenuSync 动态多菜单离线模拟测试（多 Release 按文件取最新、自动新增主题菜单、热修增量、损坏自愈、别名去重）
    string tempCache = Path.Combine(Path.GetTempPath(), "chis-menu-sync-check-" + Guid.NewGuid().ToString("N"));
    try
    {
        byte[] lkBytes = File.ReadAllBytes(Path.Combine(clientAssets, "lk_multimenu.gba"));
        byte[] wlBytes = File.ReadAllBytes(Path.Combine(clientAssets, "wl_magic_menu.gba"));
        byte[] CloneWithTitle(byte[] source, string title)
        {
            byte[] copy = source.ToArray();
            GbaRomHeaderTitle.Write(copy, title);
            return copy;
        }
        byte[] nacOsR7 = CloneWithTitle(nsBytes, "NACOS R7");
        byte[] nacOsR8 = CloneWithTitle(nsBytes, "NACOS X");
        byte[] nindows95 = CloneWithTitle(nsBytes, "NINDOWS 95");
        byte[] nindowsXp = CloneWithTitle(nsBytes, "NINDOWS XP");
        byte[] nsR6 = CloneWithTitle(nsBytes, "NS MULTIMENU");

        const string fakeReleaseJson = """
        [
          {
            "tag_name": "v2026.12.28-r8",
            "draft": false,
            "prerelease": false,
            "assets": [
              {"name": "menu_nacOS.gba", "browser_download_url": "https://example.invalid/r8/menu_nacOS.gba"},
              {"name": "SHA256SUMS.txt", "browser_download_url": "https://example.invalid/r8/SHA256SUMS.txt"}
            ]
          },
          {
            "tag_name": "v2026.12.27-r7",
            "draft": false,
            "prerelease": false,
            "assets": [
              {"name": "menu_NS.gba", "browser_download_url": "https://example.invalid/r7/menu_NS.gba"},
              {"name": "menu_NSLite.gba", "browser_download_url": "https://example.invalid/r7/menu_NSLite.gba"},
              {"name": "menu_nacOS.gba", "browser_download_url": "https://example.invalid/r7/menu_nacOS.gba"},
              {"name": "menu_Nindows_95.gba", "browser_download_url": "https://example.invalid/r7/menu_Nindows_95.gba"},
              {"name": "menu_Nindows_XP.gba", "browser_download_url": "https://example.invalid/r7/menu_Nindows_XP.gba"},
              {"name": "lk_multimenu.gba", "browser_download_url": "https://example.invalid/r7/lk_multimenu.gba"},
              {"name": "wl_magic_menu.gba", "browser_download_url": "https://example.invalid/r7/wl_magic_menu.gba"},
              {"name": "bundle.zip", "browser_download_url": "https://example.invalid/r7/bundle.zip"}
            ]
          },
          {
            "tag_name": "v2026.11.30-r6",
            "draft": false,
            "prerelease": true,
            "assets": [
              {"name": "universal_menu.gba", "browser_download_url": "https://example.invalid/r6/universal_menu.gba"},
              {"name": "simplified_ns_menu.gba", "browser_download_url": "https://example.invalid/r6/simplified_ns_menu.gba"},
              {"name": "lk_multimenu_wl.gba", "browser_download_url": "https://example.invalid/r6/lk_multimenu_wl.gba"}
            ]
          }
        ]
        """;
        var mockFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["/r8/menu_nacOS.gba"] = nacOsR8,
            ["/r7/menu_NS.gba"] = nsBytes,
            ["/r7/menu_NSLite.gba"] = nsLiteBytes,
            ["/r7/menu_nacOS.gba"] = nacOsR7,
            ["/r7/menu_Nindows_95.gba"] = nindows95,
            ["/r7/menu_Nindows_XP.gba"] = nindowsXp,
            ["/r7/lk_multimenu.gba"] = lkBytes,
            ["/r7/wl_magic_menu.gba"] = wlBytes,
            ["/r6/universal_menu.gba"] = nsR6,
            ["/r6/simplified_ns_menu.gba"] = nsLiteBytes,
            ["/r6/lk_multimenu_wl.gba"] = wlBytes,
        };
        using var handler = new FakeMenuHttpHandler(fakeReleaseJson, mockFiles);
        using var http = new System.Net.Http.HttpClient(handler);

        // 历史别名归并去重验证
        var parsedReleases = Task.Run(() => GbaMenuSync.GetReleasesAsync(CancellationToken.None, http)).GetAwaiter().GetResult();
        var r6Release = parsedReleases.Single(r => r.Tag == "v2026.11.30-r6");
        Check(r6Release.EffectiveAssets.Select(a => a.CanonicalFileName).SequenceEqual(
                  new[] { "lk_multimenu.gba", "menu_NS.gba", "menu_NSLite.gba", "wl_magic_menu.gba" }
                      .Where(n => n != "lk_multimenu.gba")
                      .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)),
            $"历史别名归并失败：[{string.Join(", ", r6Release.EffectiveAssets.Select(a => a.CanonicalFileName))}]");

        // 全量同步：一次拉齐 7 个菜单（nacOS 取 r8，其余取 r7），3 新增 + 4 更新
        var synced = Task.Run(() => GbaMenuSync.SyncLatestAsync(tempCache, http, CancellationToken.None, "v2026.11.30-r6"))
            .GetAwaiter().GetResult();
        Check(synced is not null && synced.Tag == "v2026.12.28-r8" &&
              synced.AddedFiles.Count == 3 && synced.UpdatedFiles.Count == 4,
            $"动态全量同步结果异常：{synced?.Tag} added={synced?.AddedFiles.Count} updated={synced?.UpdatedFiles.Count}");
        Check(synced!.AddedFiles.Contains("menu_nacOS.gba") &&
              synced.AddedFiles.Contains("menu_Nindows_95.gba") &&
              synced.AddedFiles.Contains("menu_Nindows_XP.gba"),
            "AddedFiles 缺少新增主题菜单");

        // 验证 nacOS 实际落盘的是 r8 热修版而非 r7
        string? nacOsPath = GbaMenuSync.TryGetSyncedMenuPath("menu_nacOS.gba", tempCache);
        Check(nacOsPath is not null && WaterCartScanner.DecodeGbaHeaderTitle(File.ReadAllBytes(nacOsPath)) == "NACOS X",
            "menu_nacOS.gba 未取到最新的 r8 热修版本");

        // 二次同步返回 null（零重复下载）
        var upToDate = Task.Run(() => GbaMenuSync.SyncLatestAsync(tempCache, http, CancellationToken.None, "v2026.11.30-r6"))
            .GetAwaiter().GetResult();
        Check(upToDate is null, "所有菜单均已最新时 SyncLatestAsync 应返回 null");

        // 动态目录列表校验（两种布局均含 6 项，且排除 multiboot 工具）
        foreach (bool wl in new[] { false, true })
        {
            var available = GbaMenuSync.GetAvailableMenus(wl, tempCache);
            var names = available.Select(m => m.DisplayName).ToArray();
            Check(names.SequenceEqual(["NS", "NS Lite", "nacOS", "Nindows 95", "Nindows XP", "LK"]),
                $"动态菜单列表异常 (wl={wl})：[{string.Join(", ", names)}]");
            Check(!available.Any(m => m.FileName.Contains("dumper", StringComparison.OrdinalIgnoreCase) ||
                                      m.FileName.Contains("switch-to-gbc", StringComparison.OrdinalIgnoreCase)),
                "非菜单 multiboot 工具被误列为菜单");
        }

        // 选择动态新增菜单 nacOS 验证 Session 集成
        var nacOsEntry = GbaMenuSync.GetAvailableMenus(false, tempCache).Single(m => m.DisplayName == "nacOS");
        using (var pickSession = new Form1 { Confirm = _ => true })
        {
            pickSession.SelectProfile(Mode.BeggarFram);
            pickSession.ChooseGbaMenu(nacOsEntry);
            Check(pickSession.HasMenu && pickSession.MenuName == "nacOS" && pickSession.CanBatchMatchCovers,
                $"ChooseGbaMenu(nacOS) 状态异常：HasMenu={pickSession.HasMenu}, MenuName='{pickSession.MenuName}', Covers={pickSession.CanBatchMatchCovers}");
        }

        // 删除单个新菜单文件后应自动检测缺失并补齐
        string xpPath = GbaMenuSync.TryGetSyncedMenuPath("menu_Nindows_XP.gba", tempCache)!;
        File.Delete(xpPath);
        Check(GbaMenuSync.TryGetSyncedMenuPath("menu_Nindows_XP.gba", tempCache) is null,
            "删除 menu_Nindows_XP.gba 后 TryGetSyncedMenuPath 应返回 null");
        var repaired = Task.Run(() => GbaMenuSync.SyncLatestAsync(tempCache, http, CancellationToken.None, "v2026.11.30-r6"))
            .GetAwaiter().GetResult();
        Check(repaired is not null && repaired.AddedFiles.Contains("menu_Nindows_XP.gba") &&
              GbaMenuSync.TryGetSyncedMenuPath("menu_Nindows_XP.gba", tempCache) is not null,
            "删除单个新菜单后 SyncLatestAsync 未能自动补齐");

        // 手动同步旧 Release 不得删除已同步的其他新增菜单
        var r6Only = new GbaMenuRelease("v2026.11.30-r6", true,
            [r6Release.EffectiveAssets.Single(a => a.CanonicalFileName == GbaMenuSync.NsAsset)]);
        var r6Result = Task.Run(() => GbaMenuSync.SyncAsync(r6Only, tempCache, http, CancellationToken.None))
            .GetAwaiter().GetResult();
        Check(r6Result.Tag == "v2026.11.30-r6" &&
              GbaMenuSync.TryGetSyncedMenuPath("menu_nacOS.gba", tempCache) is not null &&
              GbaMenuSync.TryGetSyncedMenuPath("menu_Nindows_95.gba", tempCache) is not null,
            "同步旧 Release 后误删了其他已同步的新菜单");
    }
    finally
    {
        try { if (Directory.Exists(tempCache)) Directory.Delete(tempCache, recursive: true); } catch { }
    }

    // 3. 桌面端 Resources 菜单与 Android/Desktop 自动同步静态门禁
    var menuControl = mainWindow.FindControl<Menu>("Commands");
    Check(menuControl is not null, "桌面端缺少 Commands 菜单");
    var allMenuHeaders = menuControl!.Items.OfType<MenuItem>()
        .SelectMany(g => (g.ItemsSource as System.Collections.IEnumerable)?.OfType<MenuItem>() ?? [])
        .Select(m => m.Header?.ToString() ?? "")
        .ToArray();
    string manualSyncText = LocalizedText.T("client", "desk_menu_sync_gba", "Sync GBA menus…");
    string autoSyncText = LocalizedText.T("ui", "auto_sync_gba_menu", "Automatically Sync Menus");
    Check(allMenuHeaders.Any(h => h.Contains(manualSyncText, StringComparison.Ordinal)),
        $"桌面端菜单缺少手动同步项：{manualSyncText}");
    Check(allMenuHeaders.Any(h => h.Contains(autoSyncText, StringComparison.Ordinal)),
        $"桌面端菜单缺少自动同步开关：{autoSyncText}");

    string portableRoot = PortableSource();
    foreach (string sub in new[] { "Desktop", "Android" })
    {
        string dir = Path.Combine(portableRoot, sub);
        Check(Directory.Exists(dir), $"缺少 {sub} 源码目录 {dir}");
        string combined = string.Join("\n", Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Select(File.ReadAllText));
        foreach (string required in new[] { "SyncLatestAsync", "LoadGbaMenuAutoSync", "SaveGbaMenuAutoSync" })
            Check(combined.Contains(required, StringComparison.Ordinal), $"Portable/{sub} 缺少自动菜单同步调用：{required}");
    }

    // 4. 状态扇区 NS 设置保留与默认语言初始化单测
    byte[] rawStatus = new byte[0x20000];
    rawStatus.AsSpan(0, 16).Clear();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(rawStatus.AsSpan(0, 4), 0x414D554B);
    rawStatus[4] = 1;
    rawStatus[5] = 0;
    rawStatus[6] = 0xFF;
    rawStatus[7] = 0xFF;
    rawStatus[8] = 0xFF;
    rawStatus[9] = 0;
    rawStatus[10] = 1;
    rawStatus[11] = 0x53;
    rawStatus[12] = 0x3F;
    Check(WaterCartScanner.TryDecodeMenuFlashStatus(rawStatus, 0x0E0000, 0x20000, out var decoded),
        "TryDecodeMenuFlashStatus 无法解析带设置字段的状态扇区");
    Check(decoded.SettingsMagic == 0x53 && decoded.SettingsFlags == 0x3F,
        $"TryDecodeMenuFlashStatus 未保留设置字节：{decoded.SettingsMagic:X2}/{decoded.SettingsFlags:X2}");

    byte[] rebuilt = WaterMenuConfigCodec.BuildStatusSector(decoded);
    Check(rebuilt[11] == 0x53 && rebuilt[12] == 0x3F, "WaterMenuConfigCodec.BuildStatusSector 丢失设置字节");

    var normalized = WaterMagicUpgradeBuilder.NormalizeWlStatus(decoded);
    Check(normalized.SettingsMagic == 0x53 && normalized.SettingsFlags == 0x3F, "NormalizeWlStatus 丢失设置字节");

    var chm1Status = Chm1MenuBuilder.CreateStatus(decoded, [], magic: true, battery: false);
    Check(chm1Status.SettingsMagic == 0x53 && chm1Status.SettingsFlags == 0x3F, "Chm1MenuBuilder.CreateStatus 丢失设置字节");

    // 验证 CompleteMapping 保留既有 0x53/0x3F
    byte[] fakeImage = new byte[GbaCardWritePlan.HeadBytes];
    Array.Fill(fakeImage, (byte)0xFF);
    nsBytes.CopyTo(fakeImage, 0);
    byte[] fakeItem = WaterMenuConfigCodec.EncodeMenuItem(new MenuItemConfigInfo
    {
        Index = 0,
        RomOffsetBlocks = 8,
        RomSizeBlocks = 8,
        SaveType = 0,
        SaveIndex = 0,
        Title = "TEST",
    });
    fakeItem.CopyTo(fakeImage, 0x0C0000);
    rawStatus.CopyTo(fakeImage, 0x0E0000);
    byte[] completed = GbaCardWritePlan.CompleteMapping(fakeImage, waterLink: true, capacityBytes: 128 << 20);
    Check(completed[0x0E0000 + 11] == 0x53 && completed[0x0E0000 + 12] == 0x3F,
        $"GbaCardWritePlan.CompleteMapping 丢失设置字节：{completed[0x0E0000 + 11]:X2}/{completed[0x0E0000 + 12]:X2}");

    // 验证 ApplyDefaultMenuLanguageIfUnset 行为
    var unsetEn = new MenuFlashStatusInfo();
    WaterMenuConfigCodec.ApplyDefaultMenuLanguageIfUnset(unsetEn, english: true);
    Check(unsetEn.SettingsMagic == 0x53 && unsetEn.SettingsFlags == 0x1F,
        $"英文初始化结果异常：{unsetEn.SettingsMagic:X2}/{unsetEn.SettingsFlags:X2}");

    var unsetZh = new MenuFlashStatusInfo();
    WaterMenuConfigCodec.ApplyDefaultMenuLanguageIfUnset(unsetZh, english: false);
    Check(unsetZh.SettingsMagic == 0x53 && unsetZh.SettingsFlags == 0x0F,
        $"中文初始化结果异常：{unsetZh.SettingsMagic:X2}/{unsetZh.SettingsFlags:X2}");

    var existing = new MenuFlashStatusInfo { SettingsMagic = 0x53, SettingsFlags = 0x2F };
    WaterMenuConfigCodec.ApplyDefaultMenuLanguageIfUnset(existing, english: true);
    Check(existing.SettingsMagic == 0x53 && existing.SettingsFlags == 0x2F,
        $"ApplyDefaultMenuLanguageIfUnset 不应覆盖已有设置：{existing.SettingsMagic:X2}/{existing.SettingsFlags:X2}");
}

void CheckExternalLocalization(MainWindow mainWindow, string[] checkArgs)
{
    var zh = LanguageService.Load("zh_CN");
    var en = LanguageService.Load("en_US");
    var zhDoc = IniDocument.Load(Path.Combine(LanguageService.LanguagesDirectory, "zh_CN.ini"));
    var enDoc = IniDocument.Load(Path.Combine(LanguageService.LanguagesDirectory, "en_US.ini"));
    string[] prefixes = ["mtp_", "cfg_", "gpio_", "rtc_", "imu_", "strat_", "proto_", "save_chip_suffix", "desk_", "haptic_", "official_"];
    var zhKeys = zhDoc.GetEntries("client").Select(kv => kv.Key).Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).OrderBy(k => k).ToArray();
    var enKeys = enDoc.GetEntries("client").Select(kv => kv.Key).Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).OrderBy(k => k).ToArray();
    Check(zhKeys.Length >= 300, $"外置键数量异常：{zhKeys.Length}");
    Check(zhKeys.SequenceEqual(enKeys),
        $"zh_CN.ini 与 en_US.ini 的新增 [client] 键不一致：zh独有=[{string.Join(",", zhKeys.Except(enKeys))}]，en独有=[{string.Join(",", enKeys.Except(zhKeys))}]");

    // 强制校验 Android [mobile] 双语节与零硬编码中文静态门禁
    var mobileZh = zhDoc.GetEntries("mobile").ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    var mobileEn = enDoc.GetEntries("mobile").ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    var mZhKeys = mobileZh.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    var mEnKeys = mobileEn.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    Check(mZhKeys.Length >= 100, $"[mobile] 语言键数量异常：{mZhKeys.Length}");
    Check(mZhKeys.SequenceEqual(mEnKeys),
        $"zh_CN.ini 与 en_US.ini 的 [mobile] 键不一致：zh独有=[{string.Join(",", mZhKeys.Except(mEnKeys))}]，en独有=[{string.Join(",", mEnKeys.Except(mZhKeys))}]");
    static bool HasCjk(string text) => text.Any(ch => ch is >= '\u4e00' and <= '\u9fff');
    var badEnMobile = mobileEn.Where(kv => HasCjk(kv.Value)).Select(kv => kv.Key).ToArray();
    Check(badEnMobile.Length == 0, $"en_US.ini [mobile] 包含中文：{string.Join(",", badEnMobile)}");

    string androidDir = Path.Combine(PortableSource(), "Android");
    Check(Directory.Exists(androidDir), $"缺少 Android 源码目录 {androidDir}");
    {
        var offending = new List<string>();
        foreach (string file in Directory.EnumerateFiles(androidDir, "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".cs" or ".axaml")) continue;
            string text = File.ReadAllText(file);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"/\*.*?\*/", m => new string('\n', m.Value.Count(c => c == '\n')), System.Text.RegularExpressions.RegexOptions.Singleline);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"<!--.*?-->", m => new string('\n', m.Value.Count(c => c == '\n')), System.Text.RegularExpressions.RegexOptions.Singleline);
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i].Split("//", 2)[0];
                if (HasCjk(code))
                    offending.Add($"{Path.GetRelativePath(androidDir, file)}:{i + 1}");
            }
        }
        Check(offending.Count == 0, $"Portable/Android 存在硬编码中文：{string.Join(", ", offending.Take(10))}");

        // 静态门禁：校验 Android 端已对齐核心积木化能力
        var androidFiles = Directory.EnumerateFiles(androidDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Select(File.ReadAllText)
            .ToArray();
        string allAndroid = string.Join("\n", androidFiles);
        string[] requiredTokens =
        [
            "session.ActiveCartridge",
            "CartridgeHardwareInfoBuilder",
            "CartridgePowerFormatter",
            "CartridgeConfigSummaryFormatter",
            "CartridgeGpioSummaryBuilder",
            "ActiveIdentity",
            "ActiveCapabilities",
            "VirtualClockConfigStrategy",
            "HapticBankV2ConfigStrategy",
            "AndroidUsbMtpManager",
        ];
        foreach (string token in requiredTokens)
            Check(allAndroid.Contains(token, StringComparison.Ordinal), $"Portable/Android 缺少积木化对齐引用：{token}");
    }

    // 校验共享核心展示模型 CartridgePresentationModel
    var offlineModel = CartridgeHardwareInfoBuilder.Build(null,
        new CartridgeIdentity(CartridgeCategory.None, CartridgePlatform.GBA, CartridgeConfidence.Unknown, false, null, null, null, "—", null, GbcMapperSubtype.Unknown, null, null, null, null),
        isOnline: false, hasCartResponse: false);
    Check(!offlineModel.IsReadOnly && !offlineModel.IsMtp && offlineModel.Field1Label == "NOR ID", "CartridgeHardwareInfoBuilder 离线模型异常");
    var vclockBundle = CartridgeModuleResolver.ResolveById("chisflash.1.1v.virtual-clock")
        ?? throw new InvalidOperationException("缺少 1.1V 虚拟时钟配置");
    string pSummary = CartridgePowerFormatter.FormatSummary(vclockBundle.Power);
    string cSummary = CartridgeConfigSummaryFormatter.FormatSummary(vclockBundle, null);
    Check(!string.IsNullOrWhiteSpace(pSummary) && !string.IsNullOrWhiteSpace(cSummary), "CartridgePowerFormatter / CartridgeConfigSummaryFormatter 输出为空");
    var camSummary = CartridgeGpioSummaryBuilder.Build(null, isPocketCamera: true);
    Check(camSummary.IsVisible && camSummary.IsPocketCamera, "CartridgeGpioSummaryBuilder PocketCamera 摘要异常");

    // 校验跨平台自动更新版本解析、8 平台资产匹配与桌面端 Help 菜单存在性
    var v47Tag = ClientReleaseUpdate.ParseVersion("v2.046-r47");
    var v47Display = ClientReleaseUpdate.ParseVersion("2.046 r47 Beta");
    var v48Tag = ClientReleaseUpdate.ParseVersion("v2.046-r48");
    Check(v47Tag == v47Display && v48Tag > v47Tag,
        $"ClientReleaseUpdate.ParseVersion 异常：tag={v47Tag}, display={v47Display}, next={v48Tag}");

    const string sampleReleases = """
    [
      {"tag_name":"v2.046-r49","draft":true,"prerelease":true,"assets":[{"name":"ChisFlash-Water-2.046-r49-Beta-android-arm64.apk"}]},
      {"tag_name":"v2.046-r48","draft":false,"prerelease":false,"assets":[
        {"name":"ChisFlash-Water-2.046-r48-Beta-win-x64.zip"},
        {"name":"ChisFlash-Water-2.046-r48-Beta-win-arm64.zip"},
        {"name":"ChisFlash-Water-2.046-r48-Beta-linux-x64.tar.gz"},
        {"name":"ChisFlash-Water-2.046-r48-Beta-linux-arm64.tar.gz"},
        {"name":"ChisFlash-Water-2.046-r48-Beta-linux-arm.tar.gz"},
        {"name":"ChisFlash-Water-2.046-r48-Beta-osx-x64.tar.gz"},
        {"name":"ChisFlash-Water-2.046-r48-Beta-osx-arm64.tar.gz"},
        {"name":"ChisFlash-Water-2.046-r48-Beta-android-arm64.apk"}
      ]},
      {"tag_name":"v2.046-r47","draft":false,"prerelease":false,"assets":[{"name":"ChisFlash-Water-2.046-r47-Beta-win-x64.zip"}]}
    ]
    """;
    using var relDoc = System.Text.Json.JsonDocument.Parse(sampleReleases);
    string[] expectedSuffixes = ["-win-x64.zip", "-win-arm64.zip", "-linux-x64.tar.gz", "-linux-arm64.tar.gz", "-linux-arm.tar.gz", "-osx-x64.tar.gz", "-osx-arm64.tar.gz", "-android-arm64.apk"];
    foreach (string suf in expectedSuffixes)
    {
        var hit = ClientReleaseUpdate.FindLatest(relDoc.RootElement, suf);
        Check(hit is not null && hit.Tag == "v2.046-r48" && hit.AssetName.EndsWith(suf, StringComparison.OrdinalIgnoreCase),
            $"FindLatest 匹配失败：{suf} => {hit}");
    }
    var menuControl = mainWindow.FindControl<Menu>("Commands");
    Check(menuControl is not null && menuControl.Items.Count >= 5,
        $"桌面端顶部菜单缺少 Help / 帮助 分组：当前计数 {menuControl?.Items.Count ?? 0}");

    // 验证 DesktopUpdateInstaller 的 Windows ZIP 与 Linux/macOS tar.gz 解包及路径安全
    string updTemp = Path.Combine(Path.GetTempPath(), "chis-upd-check-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(updTemp);
    try
    {
        string fakeExe = Path.Combine(updTemp, "ChisFlash.Desktop.exe");
        File.WriteAllBytes(fakeExe, [1, 2, 3]);

        // 1) ZIP 更新包
        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                var e1 = zip.CreateEntry("ChisFlash Water/ChisFlash.Desktop.exe");
                using (var s = e1.Open()) s.Write([9, 8, 7, 6]);
                var e2 = zip.CreateEntry("ChisFlash Water/Languages/en_US.ini");
                using (var s = e2.Open()) s.Write("[mobile]\n"u8);
            }
            zipBytes = ms.ToArray();
        }
        string zipStage = Task.Run(() => DesktopUpdateInstaller.PreparePackageAsync(fakeExe, "ChisFlash-Water-2.046-r48-Beta-win-x64.zip",
            async (dst, _, ct) => await dst.WriteAsync(zipBytes, ct).ConfigureAwait(false), null, CancellationToken.None)).GetAwaiter().GetResult();
        Check(File.Exists(Path.Combine(zipStage, "payload", "ChisFlash.Desktop.exe")) &&
              File.Exists(Path.Combine(zipStage, "payload", "Languages", "en_US.ini")),
            "ZIP 更新包提取失败");

        // 2) Linux tar.gz 更新包
        byte[] tarGzBytes;
        using (var ms = new MemoryStream())
        {
            using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
            using (var tw = new System.Formats.Tar.TarWriter(gz, true))
            {
                var te = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "ChisFlash Water/ChisFlash.Desktop")
                {
                    DataStream = new MemoryStream([4, 5, 6, 7]),
                };
                tw.WriteEntry(te);
                var te2 = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "ChisFlash Water/Languages/zh_CN.ini")
                {
                    DataStream = new MemoryStream("[mobile]\n"u8.ToArray()),
                };
                tw.WriteEntry(te2);
            }
            tarGzBytes = ms.ToArray();
        }
        string fakeLinux = Path.Combine(updTemp, "ChisFlash.Desktop");
        File.WriteAllBytes(fakeLinux, [1, 2, 3]);
        string tarStage = Task.Run(() => DesktopUpdateInstaller.PreparePackageAsync(fakeLinux, "ChisFlash-Water-2.046-r48-Beta-linux-x64.tar.gz",
            async (dst, _, ct) => await dst.WriteAsync(tarGzBytes, ct).ConfigureAwait(false), null, CancellationToken.None)).GetAwaiter().GetResult();
        Check(File.Exists(Path.Combine(tarStage, "payload", "ChisFlash.Desktop")) &&
              File.Exists(Path.Combine(tarStage, "payload", "Languages", "zh_CN.ini")),
            "tar.gz 更新包提取失败");

        // 3) 非法路径穿越拦截
        byte[] evilTarGz;
        using (var ms = new MemoryStream())
        {
            using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
            using (var tw = new System.Formats.Tar.TarWriter(gz, true))
            {
                var evil = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "../evil.txt")
                {
                    DataStream = new MemoryStream([1]),
                };
                tw.WriteEntry(evil);
            }
            evilTarGz = ms.ToArray();
        }
        bool rejected = false;
        try
        {
            Task.Run(() => DesktopUpdateInstaller.PreparePackageAsync(fakeLinux, "ChisFlash-Water-2.046-r48-Beta-linux-x64.tar.gz",
                async (dst, _, ct) => await dst.WriteAsync(evilTarGz, ct).ConfigureAwait(false), null, CancellationToken.None)).GetAwaiter().GetResult();
        }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "tar.gz 非法 ../ 路径穿越未被拦截");
    }
    finally
    {
        try { Directory.Delete(updTemp, true); } catch { }
    }

    var previous = LocalizedText.CurrentLanguage;
    var languagePicker = mainWindow.FindControl<ComboBox>("Languages")!;
    var previousItem = languagePicker.SelectedItem;
    try
    {
        var enItem = languagePicker.Items.OfType<UiLanguage>().FirstOrDefault(l => l.Code == "en_US") ?? en;
        languagePicker.SelectedItem = enItem;
        LocalizedText.SetCurrent(en);
        Dispatcher.UIThread.RunJobs();
        var s = mainWindow.Session;
        void SaveDlg(string fileName, Window dlg)
        {
            dlg.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (checkArgs.Length != 0)
            {
                using var frame = dlg.CaptureRenderedFrame() ?? throw new Exception($"未能渲染 {fileName}");
                frame.Save(Path.Combine(checkArgs[0], fileName));
            }
            dlg.Close();
        }

        s.SelectProfile(Mode.ChisFlash12L);
        string bankPath = @"F:\dev\chisflash1.2v\haptics\shared-50-slots.json";
        if (File.Exists(bankPath))
            mainWindow.SetSelectedHapticBankForPreview(bankPath, File.ReadAllText(bankPath));
        mainWindow.SetSimulatedSensors(new GyroSample(8240, true, GyroSample.ExpectedSignature),
            new TiltSample(0x4A0, 0x2A0, true));
        mainWindow.Render();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        if (checkArgs.Length != 0)
        {
            using var mainFrame = mainWindow.CaptureRenderedFrame() ?? throw new Exception("未能渲染 en-workspace-full.png");
            mainFrame.Save(Path.Combine(checkArgs[0], "en-workspace-full.png"));
        }
        SaveDlg("en-config-12l-cfd8.png", mainWindow.BuildCurrentConfigDialog()!);
        SaveDlg("en-gpio-imu-6axis-dialog.png", mainWindow.BuildCurrentGyroDialog()!);

        s.SelectProfile(Mode.ChisFlash11VVirtualClock);
        mainWindow.SetSimulatedRtc(
            GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 13, 20, 5), unixSeconds: (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            null);
        SaveDlg("en-rtc-offset-gba.png", mainWindow.BuildCurrentRtcDialog()!);
        mainWindow.SetSimulatedSensors(null, null);
        mainWindow.SetSimulatedRtc(null, null);
    }
    finally
    {
        if (previousItem is not null) languagePicker.SelectedItem = previousItem;
        LocalizedText.SetCurrent(previous);
        Dispatcher.UIThread.RunJobs();
    }
}

void CheckOnlineCoverCatalog(MainWindow mainWindow, string[] checkArgs)
{
    // 1. 嵌入式 4 位 GBA 游戏码索引校验
    var index = OnlineCoverCatalogService.LoadIndex();
    Check(index.Count > 1500, $"嵌入式 gba-game-index.csv 码表数量异常：{index.Count}");
    Check(index.Values.Sum(v => v.Count) > 3000, "嵌入式 gba-game-index.csv 总条目数应超过 3000。");
    Check(OnlineCoverCatalogService.FindIndexEntries("BPEE").Count > 0, "索引应包含 BPEE（绿宝石）。");
    Check(OnlineCoverCatalogService.FindIndexEntries("A2CE").Count > 0, "索引应包含 A2CE（晓月圆舞曲）。");
    Check(OnlineCoverCatalogService.FindIndexEntries("BZME").Count > 0, "索引应包含 BZME（缩小帽）。");
    Check(OnlineCoverCatalogService.FindIndexEntries("A3UJ").Count > 0, "索引应包含 A3UJ（Mother 3）。");

    // 2. 特殊字符清洗 & 候选文件名生成
    Check(OnlineCoverCatalogService.SanitizeLibretroName("A&B*C/D:E`F<G>H?I\\J|K\"L") == "A_B_C_D_E_F_G_H_I_J_K_L",
        "libretro 特殊字符清洗结果不符预期。");
    var bpeeNames = OnlineCoverCatalogService.BuildCandidateFileNames("BPEE");
    Check(bpeeNames.Any(n => n.Equals("Pokemon - Emerald Version (USA, Europe).png", StringComparison.Ordinal)),
        $"BPEE 候选名应包含 Pokemon - Emerald Version (USA, Europe).png，实际：[{string.Join(", ", bpeeNames)}]");
    Check(OnlineCoverCatalogService.FindIndexEntries("A2C0").Count == 0 &&
          OnlineCoverCatalogService.FindIndexEntries("BP00").Count == 0 ||
          OnlineCoverCatalogService.FindIndexEntries("BPEE").Count > 0, "0↔O 容错不应抛出异常。");

    // 3. 构造有效最小 PNG 负载（>64 B）
    byte[] validPng = new byte[96];
    byte[] pngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    pngSig.CopyTo(validPng, 0);
    Check(OnlineCoverCatalogService.IsValidPng(validPng), "有效 PNG 魔数应校验通过。");
    Check(!OnlineCoverCatalogService.IsValidPng(System.Text.Encoding.UTF8.GetBytes("<html>not a png</html>")),
        "HTML 响应不应通过 PNG 魔数校验。");

    string tempCovers = Path.Combine(Path.GetTempPath(), "chisflash-online-cover-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        // 4. CDN 优先 + 404 回落 libretro 官方源 + 缓存二次零请求
        var fallbackHandler = new FakeCoverHttpHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("cdn.jsdelivr.net", StringComparison.Ordinal))
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            if (url.Contains("thumbnails.libretro.com", StringComparison.Ordinal))
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.ByteArrayContent(validPng),
                };
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        });
        using var fallbackClient = new System.Net.Http.HttpClient(fallbackHandler);
        var res1 = OnlineCoverCatalogService.FetchGbaCoverAsync(
            "BPEE", OnlineCoverArtKind.Boxart, OnlineCoverSourceMode.Cdn, tempCovers, httpClient: fallbackClient)
            .GetAwaiter().GetResult();
        Check(res1.Found && !res1.FromCache && res1.LocalPath is not null && File.Exists(res1.LocalPath),
            "CDN 404 时应自动回落 libretro 官方源并写入本地缓存。");
        Check(fallbackHandler.RequestedUrls.Any(u => u.Contains("cdn.jsdelivr.net")) &&
              fallbackHandler.RequestedUrls.Any(u => u.Contains("thumbnails.libretro.com")),
            "Cdn 模式应先尝试 CDN 再回落 libretro 官方源。");
        int requestsBeforeCache = fallbackHandler.RequestedUrls.Count;
        var res2 = OnlineCoverCatalogService.FetchGbaCoverAsync(
            "BPEE", OnlineCoverArtKind.Boxart, OnlineCoverSourceMode.Cdn, tempCovers, httpClient: fallbackClient)
            .GetAwaiter().GetResult();
        Check(res2.Found && res2.FromCache && fallbackHandler.RequestedUrls.Count == requestsBeforeCache,
            "命中本地缓存后应零 HTTP 请求直接返回。");

        // 5. 非 PNG（200 HTML）拒绝落盘 & Off 模式零请求
        var htmlHandler = new FakeCoverHttpHandler(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new System.Net.Http.StringContent("<html>blocked</html>"),
        });
        using var htmlClient = new System.Net.Http.HttpClient(htmlHandler);
        var htmlRes = OnlineCoverCatalogService.FetchGbaCoverAsync(
            "A2CE", OnlineCoverArtKind.Boxart, OnlineCoverSourceMode.Cdn, tempCovers, httpClient: htmlClient)
            .GetAwaiter().GetResult();
        Check(!htmlRes.Found && OnlineCoverCatalogService.TryGetCachedCoverPath("A2CE", OnlineCoverArtKind.Boxart, tempCovers) is null,
            "返回非 PNG 内容时不应写入本地缓存。");

        var offHandler = new FakeCoverHttpHandler(_ => throw new InvalidOperationException("Off 模式不应发出请求"));
        using var offClient = new System.Net.Http.HttpClient(offHandler);
        var offRes = OnlineCoverCatalogService.FetchGbaCoverAsync(
            "BZME", OnlineCoverArtKind.Boxart, OnlineCoverSourceMode.Off, tempCovers, httpClient: offClient)
            .GetAwaiter().GetResult();
        Check(!offRes.Found && offHandler.RequestedUrls.Count == 0, "Off 模式必须零 HTTP 请求。");

        // 6. 配置读写往返（保留原值）
        var prevSource = AppConfigService.LoadOnlineCoverSource();
        try
        {
            AppConfigService.SaveOnlineCoverSource(OnlineCoverSourceMode.Libretro);
            Check(AppConfigService.LoadOnlineCoverSource() == OnlineCoverSourceMode.Libretro, "在线封面源配置保存失败。");
            AppConfigService.SaveOnlineCoverSource(OnlineCoverSourceMode.Off);
            Check(AppConfigService.LoadOnlineCoverSource() == OnlineCoverSourceMode.Off, "在线封面源 Off 保存失败。");
        }
        finally { AppConfigService.SaveOnlineCoverSource(prevSource); }

        // 7. 工作区「一键匹配封面」核心规则：不覆写手动封面；清除后后台不擅自补，但手动一键匹配会重新命中
        string MakeDemoRom(string fileName, string title, string code)
        {
            byte[] data = new byte[0x40000];
            Array.Fill(data, (byte)0xFF);
            GbaLogoBytes().CopyTo(data, 0x04);
            System.Text.Encoding.ASCII.GetBytes(title.PadRight(12, '\0')[..12]).CopyTo(data, 0xA0);
            System.Text.Encoding.ASCII.GetBytes(code.PadRight(4, '0')[..4]).CopyTo(data, 0xAC);
            System.Text.Encoding.ASCII.GetBytes("01").CopyTo(data, 0xB0);
            data[0xB2] = 0x96;
            int sum = 0;
            for (int i = 0xA0; i <= 0xBC; i++) sum -= data[i];
            data[0xBD] = (byte)(sum - 0x19);
            string p = Path.Combine(tempCovers, fileName);
            File.WriteAllBytes(p, data);
            return p;
        }
        string MakeDemoPng(string fileName, Avalonia.Media.Color bg, Avalonia.Media.Color accent)
        {
            using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(88, 88));
            using (var ctx = rtb.CreateDrawingContext())
            {
                ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(bg), new Avalonia.Rect(0, 0, 88, 88));
                ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(accent), new Avalonia.Rect(0, 0, 14, 88));
                ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.White), new Avalonia.Rect(24, 24, 48, 22));
            }
            string p = Path.Combine(tempCovers, fileName);
            rtb.Save(p);
            return p;
        }

        string manualPng = MakeDemoPng("manual-custom.png", Avalonia.Media.Color.FromRgb(18, 92, 62), Avalonia.Media.Color.FromRgb(56, 189, 128));
        string matchedPng = MakeDemoPng("matched-auto.png", Avalonia.Media.Color.FromRgb(49, 46, 129), Avalonia.Media.Color.FromRgb(129, 140, 248));
        string zeldaPng = MakeDemoPng("zelda-box.png", Avalonia.Media.Color.FromRgb(21, 94, 117), Avalonia.Media.Color.FromRgb(34, 211, 238));

        var s = mainWindow.Session;
        s.SelectProfile(Mode.BeggarFram);
        s.ChooseMenu(0);
        s.Import([
            MakeDemoRom("emerald.gba", "POKEMON EMER", "BPEE"),
            MakeDemoRom("aria.gba", "ARIA SORROW", "A2CE"),
            MakeDemoRom("minish.gba", "MINISH CAP", "BZME"),
            MakeDemoRom("mother3.gba", "MOTHER 3 CN", "A3UJ"),
            MakeDemoRom("homebrew.gba", "DEMO RUN", "0000"),
        ]);

        // 0: 手动封面，一键匹配绝不能覆盖
        s.SetCover(0, manualPng);
        Check(!s.NeedsCoverMatch(0, includeCleared: false) && !s.NeedsCoverMatch(0, includeCleared: true),
            "已手动放上封面的游戏不应参与自动或一键匹配。");
        Check(!s.ApplyMatchedCoverIfEligible(0, matchedPng, includeCleared: true) && s.GetCurrentCoverFilePath(0) == manualPng,
            "一键匹配不应覆盖已手动放上的封面。");

        // 1: 先设封面再清除 -> 后台自动不补，但手动一键匹配可重新命中并解除清除态
        s.SetCover(1, matchedPng);
        s.SetCover(1, null);
        Check(s.IsCoverCleared(1), "清除后 IsCoverCleared 应为 true。");
        Check(!s.NeedsCoverMatch(1, includeCleared: false), "已清除的封面不应被后台自动补回。");
        Check(s.NeedsCoverMatch(1, includeCleared: true), "已清除的封面在用户点击「一键匹配」时应重新纳入匹配。");
        Check(s.ApplyMatchedCoverIfEligible(1, matchedPng, includeCleared: true) &&
              !s.IsCoverCleared(1) && s.GetCurrentCoverFilePath(1) == matchedPng,
            "一键匹配重新命中后应解除清除态并应用新封面。");

        // 2: 无封面有码 -> 可匹配；3: 无封面再清除 -> 演示列表状态；4: 无官方码 -> 不可匹配
        s.SetCover(2, zeldaPng);
        s.SetCover(3, null);
        Check(!s.NeedsCoverMatch(4, includeCleared: true), "0000 占位码应被忽略，不参与在线匹配。");

        mainWindow.Render();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        if (checkArgs.Length != 0)
        {
            Directory.CreateDirectory(checkArgs[0]);
            using var mainShot = mainWindow.CaptureRenderedFrame() ?? throw new Exception("未能渲染 main-cover-actions.png");
            mainShot.Save(Path.Combine(checkArgs[0], "main-cover-actions.png"));

            var mgr = mainWindow.BuildCoverManagerDialog(1);
            mgr.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using var mgrShot = mgr.CaptureRenderedFrame() ?? throw new Exception("未能渲染 cover-manager-list.png");
            mgrShot.Save(Path.Combine(checkArgs[0], "cover-manager-list.png"));
            mgr.Close();
        }
    }
    finally
    {
        try { if (Directory.Exists(tempCovers)) Directory.Delete(tempCovers, true); } catch { }
    }
}

static byte[] GbaLogoBytes() =>
[
    0x24,0xFF,0xAE,0x51,0x69,0x9A,0xA2,0x21,0x3D,0x84,0x82,0x0A,0x84,0xE4,0x09,0xAD,
    0x11,0x24,0x8B,0x98,0xC0,0x81,0x7F,0x21,0xA3,0x52,0xBE,0x19,0x93,0x09,0xCE,0x20,
    0x10,0x46,0x4A,0x4A,0xF8,0x27,0x31,0xEC,0x58,0xC7,0xE8,0x33,0x82,0xE3,0xCE,0xBF,
    0x85,0xF4,0xDF,0x94,0xCE,0x4B,0x09,0xC1,0x94,0x56,0x8A,0xC0,0x13,0x72,0xA7,0xFC,
    0x9F,0x84,0x4D,0x73,0xA3,0xCA,0x9A,0x61,0x58,0x97,0xA3,0x27,0xFC,0x03,0x98,0x76,
    0x23,0x1D,0xC7,0x61,0x03,0x04,0xAE,0x56,0xBF,0x38,0x84,0x00,0x40,0xA7,0x0E,0xFD,
    0xFF,0x52,0xFE,0x03,0x6F,0x95,0x30,0xF1,0x97,0xFB,0xC0,0x85,0x60,0xD6,0x80,0x25,
    0xA9,0x63,0xBE,0x03,0x01,0x4E,0x38,0xE2,0xF9,0xA2,0x34,0xFF,0xBB,0x3E,0x03,0x44,
    0x78,0x00,0x90,0xCB,0x88,0x11,0x3A,0x94,0x65,0xC0,0x7C,0x63,0x87,0xF0,0x3C,0xAF,
    0xD6,0x25,0xE4,0x8B,0x38,0x0A,0xAC,0x72,0x21,0xD4,0xF8,0x07,
];

void CheckCapacityOverflowDetection(MainWindow mainWindow, string[] checkArgs)
{
    string tempDir = Path.Combine(Path.GetTempPath(), "chisflash-cap-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tempDir);
    try
    {
        string MakeRom(string fileName, string title, int byteLength)
        {
            byte[] data = new byte[byteLength];
            Array.Fill(data, (byte)0xFF);
            GbaLogoBytes().CopyTo(data, 0x04);
            System.Text.Encoding.ASCII.GetBytes(title.PadRight(12, '\0')[..12]).CopyTo(data, 0xA0);
            System.Text.Encoding.ASCII.GetBytes("TEST").CopyTo(data, 0xAC);
            System.Text.Encoding.ASCII.GetBytes("01").CopyTo(data, 0xB0);
            data[0xB2] = 0x96;
            int sum = 0;
            for (int i = 0xA0; i <= 0xBC; i++) sum -= data[i];
            data[0xBD] = (byte)(sum - 0x19);
            string p = Path.Combine(tempDir, fileName);
            File.WriteAllBytes(p, data);
            return p;
        }

        // 首屏 6 行同时展示三种视觉层次（128 MiB 卡 + 4 MiB 菜单）：
        // 01: 32 MiB（累计 36/128M，正常）
        // 02: 32 MiB（累计 68/128M，正常）
        // 03: 32 MiB（累计 100/128M，正常）
        // 04: 8.3 → 12M（累计 112/128M，橙色多占桶提示）
        // 05: 5.07 → 8M（累计 120/128M，橙色多占桶提示）
        // 06: 16 MiB · 超容（累计 136/128M，红色溢出分界线！）
        // 原始游戏总和 ≈ 125.37 MiB (< 128 MiB)，实占 136 MiB，超出 8 MiB！
        var s = mainWindow.Session;
        s.SelectProfile(Mode.BeggarFram);
        s.CapacityMiB = 128;
        s.ChooseMenu(0);
        s.Import([
            MakeRom("g1.gba", "GAME 32A", 32 * 1048576),
            MakeRom("g2.gba", "GAME 32B", 32 * 1048576),
            MakeRom("g3.gba", "GAME 32C", 32 * 1048576),
            MakeRom("g4.gba", "GAME 83", (int)(8.30 * 1048576)),
            MakeRom("g5.gba", "GAME 507", (int)(5.07 * 1048576)),
            MakeRom("g6.gba", "GAME 16OV", 16 * 1048576),
        ]);

        var rows = s.Rows().Where(r => r.Index >= 0).ToArray();
        Check(rows[0].SizeText == "32 MiB" && !rows[0].IsExpandedBucket && !rows[0].IsOverflowRow,
            $"32 MiB 整数倍未超容行应正常显示，实际：{rows[0].SizeText}");
        Check(rows[3].SizeText == "8.3 → 12M" && rows[3].IsExpandedOnly && !rows[3].IsOverflowRow,
            $"8.3 MiB 行应橙标显示 8.3 → 12M 且未超容，实际：{rows[3].SizeText}");
        Check(rows[4].SizeText == "5.07 → 8M" && rows[4].IsExpandedOnly && !rows[4].IsOverflowRow,
            $"5.07 MiB 行应橙标显示 5.07 → 8M 且未超容，实际：{rows[4].SizeText}");
        Check(rows[5].IsOverflowRow && rows[5].SizeText.Contains("16 MiB") && rows[5].SizeText.Contains("超容"),
            $"第 6 行累计 136/128M 应触发超容红标，实际：{rows[5].SizeText}");
        Check(rows[3].SizeTooltip.Contains("4 MiB") && rows[5].SizeTooltip.Contains("136"),
            $"ToolTip 应含多占与累计信息：{rows[3].SizeTooltip} | {rows[5].SizeTooltip}");

        var cap128 = s.GetCapacitySummary();
        Check(cap128.RawGamesBytes < (128L << 20), "原始游戏总大小应小于 128 MiB（模拟用户的错觉场景）。");
        Check(cap128.AllocatedTotalBytes == (136L << 20), $"按 4M 菜单 + 4M 分桶对齐实占应为 136 MiB，实际：{cap128.AllocatedTotalBytes / 1048576d}");
        Check(cap128.IsOverCapacity && cap128.OverflowBytes == (8L << 20), "128 MiB 卡应自动识别超出 8 MiB。");

        mainWindow.Render();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var summaryTb = mainWindow.FindControl<TextBlock>("Summary")!;
        Check(summaryTb.Classes.Contains("over-capacity"), "超容时底部汇总应加上 over-capacity 红字告警样式。");
        Check(summaryTb.Text!.Contains("136") && summaryTb.Text.Contains("128") && summaryTb.Text.Contains("8"),
            $"超容汇总文案应同时含实占/上限/超出值，实际：{summaryTb.Text}");

        if (checkArgs.Length != 0)
        {
            Directory.CreateDirectory(checkArgs[0]);
            var listBox = mainWindow.FindControl<ListBox>("Games")!;
            listBox.ScrollIntoView(listBox.Items[^1]!);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using var shot = mainWindow.CaptureRenderedFrame() ?? throw new Exception("未能渲染 capacity-overflow-demo.png");
            shot.Save(Path.Combine(checkArgs[0], "capacity-overflow-demo.png"));
        }

        // 切到 256 MiB 后应立刻解除超容红字告警，但 8.3 → 12M 仍保持橙标提示
        s.CapacityMiB = 256;
        mainWindow.Render();
        Dispatcher.UIThread.RunJobs();
        var rows256 = s.Rows().Where(r => r.Index >= 0).ToArray();
        Check(!s.GetCapacitySummary().IsOverCapacity && !summaryTb.Classes.Contains("over-capacity"),
            "切到 256 MiB 后超容告警应自动解除。");
        Check(rows256[3].IsExpandedOnly && rows256.All(r => !r.IsOverflowRow),
            "切到 256 MiB 后应清除全部行级超容红标，但保留跨 4M 橙标。");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
}

void CheckRtcSaveAndProtocol()
{
    // 1. GBA 16B 尾标往返与防误判
    byte[] rawGba = new byte[128 * 1024];
    rawGba[0] = 0x5A;
    Check(!RtcSaveFooterCodec.TryParseGba(rawGba, out _, out _), "纯 128 KiB GBA 存档不应误判为带 RTC 尾标。");
    var baseUtc = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    var gbaFooter = GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 23, 30, 0),
        control: GbaRtcFooter.LegacyFlashGbxPlaceholderControl,
        unixSeconds: (ulong)baseUtc.ToUnixTimeSeconds());
    byte[] gbaWithFooter = RtcSaveFooterCodec.AppendGba(rawGba, gbaFooter);
    Check(gbaWithFooter.Length == rawGba.Length + 16, "GBA 存档追加尾标后长度应为 +16 字节。");
    Check(RtcSaveFooterCodec.TryParseGba(gbaWithFooter, out int gbaRawLen, out var parsedGba) &&
          gbaRawLen == rawGba.Length &&
          parsedGba.EffectiveControl == GbaRtcFooter.DefaultControl24Hour &&
          parsedGba.TryGetDateTime(out var dt) && dt == new DateTime(2026, 12, 20, 23, 30, 0),
        "GBA 16B 尾标解析或旧版 0x01 控制字节回落异常。");
    var advancedGba = parsedGba.Advance(baseUtc.AddHours(14));
    Check(advancedGba.TryGetDateTime(out var nextDt) && nextDt == new DateTime(2026, 12, 21, 13, 30, 0) &&
          (advancedGba.HourBcd & 0x80) != 0 && advancedGba.WeekdayBcd == 1,
        "GBA RTC 尾标时间差推进（跨日/星期/PM 位）异常。");
    byte[] gbaResetSav = [.. new byte[0x8000], .. Enumerable.Repeat((byte)0xFF, 16)];
    Check(RtcSaveFooterCodec.TryParseGba(gbaResetSav, out int gbaResetLen, out var gbaReset) &&
          gbaResetLen == 0x8000 && gbaReset.IsReset &&
          gbaReset.Advance(baseUtc).Control == (GbaRtcFooter.DefaultControl24Hour | GbaRtcFooter.PowerLossResetFlag),
        "GBA 全 0xFF 复位尾标解析异常。");

    // 2. MBC3 48B / 44B 尾标往返、防误判、512 天 Carry 与 Halt 保护
    byte[] rawGb = new byte[32 * 1024];
    Check(!RtcSaveFooterCodec.TryParseMbc3(rawGb, out _, out _), "纯 32 KiB GBC 存档不应误判为带 RTC 尾标。");
    var mbcFooter = new Mbc3RtcFooter(50, 59, 23, 511, 0, 50, 59, 23, 511, 0, (ulong)baseUtc.ToUnixTimeSeconds());
    byte[] gbWith48 = RtcSaveFooterCodec.AppendMbc3(rawGb, mbcFooter);
    Check(gbWith48.Length == rawGb.Length + 48, "MBC3 存档追加尾标后长度应为 +48 字节。");
    Check(RtcSaveFooterCodec.TryParseMbc3(gbWith48, out int gbRawLen, out var parsedMbc) &&
          gbRawLen == rawGb.Length && parsedMbc.Days == 511 && parsedMbc.RegisterDaysHigh == 0x01,
        "MBC3 48B 尾标解析异常。");
    var wrappedMbc = parsedMbc.Advance(baseUtc.AddSeconds(15));
    Check(wrappedMbc.Days == 0 && (wrappedMbc.DaysHighFlags & Mbc3RtcFooter.CarryFlag) != 0 &&
          wrappedMbc.Hours == 0 && wrappedMbc.Minutes == 0 && wrappedMbc.Seconds == 5,
        "MBC3 512 天 Carry 溢出推进异常。");
    var haltedMbc = parsedMbc with { DaysHighFlags = Mbc3RtcFooter.HaltFlag };
    Check(haltedMbc.Advance(baseUtc.AddHours(5)).Days == 511, "MBC3 Halt 状态下不应推进时间。");
    byte[] gb44 = new byte[rawGb.Length + 44];
    gbWith48.AsSpan(0, rawGb.Length + 40).CopyTo(gb44);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(gb44.AsSpan(rawGb.Length + 40, 4), (uint)baseUtc.ToUnixTimeSeconds());
    Check(RtcSaveFooterCodec.TryParseMbc3(gb44, out int gb44RawLen, out var parsed44) &&
          gb44RawLen == rawGb.Length && parsed44.UnixTimeSeconds == (ulong)baseUtc.ToUnixTimeSeconds(),
        "MBC3 旧版 44B 尾标兼容解析异常。");

    // 3. GBA S3511 模拟总线（MSB-first 命令 + LSB-first 数据 + 掉电标志自动复位）
    var gbaBus = new FakeGbaGpioBus();
    Check(CartridgeRtcProtocol.ProbeGbaRtc(gbaBus), "FakeGbaGpioBus 应被识别为带 GPIO/RTC。");
    gbaBus.Status = GbaRtcFooter.DefaultControl24Hour | GbaRtcFooter.PowerLossResetFlag;
    Check(CartridgeRtcProtocol.ProbeGbaRtc(gbaBus) && CartridgeRtcProtocol.ReadGbaRtc(gbaBus, baseUtc) is not null,
        "掉电态 S3511（bit7=1）仍应被正确识别为带 RTC。");
    Check(!CartridgeRtcProtocol.IsValidS3511Response(0xFF, [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]) &&
          !CartridgeRtcProtocol.IsValidS3511Response(0x00, [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]),
        "S3511 校验应排除全 0xFF / 全 0x00 的非 RTC GPIO 误报。");
    var nonRtcHighBus = new FakeNonRtcGpioBus(sioHigh: true);
    Check(!CartridgeRtcProtocol.ProbeGbaRtc(nonRtcHighBus) && CartridgeRtcProtocol.ReadGbaRtc(nonRtcHighBus) is null,
        "RZWJ 风格非 RTC GPIO（SIO 恒高 0xFF）不得误报为 S3511 RTC。");
    var nonRtcLowBus = new FakeNonRtcGpioBus(sioHigh: false);
    Check(!CartridgeRtcProtocol.ProbeGbaRtc(nonRtcLowBus) && CartridgeRtcProtocol.ReadGbaRtc(nonRtcLowBus) is null,
        "非 RTC GPIO（SIO 恒低 0x00）不得误报为 S3511 RTC。");
    var writeGba = GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 15, 42, 18), unixSeconds: (ulong)baseUtc.ToUnixTimeSeconds());
    CartridgeRtcProtocol.WriteGbaRtc(gbaBus, writeGba, advance: false, nowUtc: baseUtc);
    Check(gbaBus.ResetCount == 1 && gbaBus.Status == GbaRtcFooter.DefaultControl24Hour,
        "检测到掉电标志后应先复位并设为 24h 模式（0x40）。");
    var readBackGba = CartridgeRtcProtocol.ReadGbaRtc(gbaBus, baseUtc);
    Check(readBackGba is { } rb && rb.Control == GbaRtcFooter.DefaultControl24Hour &&
          (rb.HourBcd & 0x80) != 0 &&
          rb.TryGetDateTime(out var rbDt) && rbDt == new DateTime(2026, 12, 20, 15, 42, 18),
        "S3511 bit-bang 读写往返数据不一致。");

    // 4. MBC3 模拟总线（严格 0x08..0x0C，DH bit0 取自 day >> 8）
    var mbcBus = new FakeGbcMbc3Bus();
    var writeMbc = new Mbc3RtcFooter(12, 34, 5, 300, 0, 12, 34, 5, 300, 0, (ulong)baseUtc.ToUnixTimeSeconds());
    CartridgeRtcProtocol.WriteMbc3Rtc(mbcBus, writeMbc, advance: false, nowUtc: baseUtc);
    Check(!mbcBus.SelectedRegisters.Contains((byte)0x0D), "MBC3 写入不得访问 0x0D 寄存器。");
    Check(mbcBus.Registers[0x0C] == 0x01, $"MBC3 day=300 时 RTC DH bit0 应为 1，实际为 0x{mbcBus.Registers[0x0C]:X2}。");
    mbcBus.SelectedRegisters.Clear();
    var readBackMbc = CartridgeRtcProtocol.ReadMbc3Rtc(mbcBus, baseUtc);
    Check(!mbcBus.SelectedRegisters.Contains((byte)0x0D) &&
          readBackMbc.Days == 300 && readBackMbc.Hours == 5 && readBackMbc.Minutes == 34 && readBackMbc.Seconds == 12,
        "MBC3 寄存器读写往返数据不一致。");

    // 5. 存档 RTC 偏置解析与反算（Gen 3 Slot A/B 竞争、16B 尾标兼容、倒流检测、安全反算；Gen 2 GS/Crystal）
    byte[] gen3Sav = new byte[128 * 1024];
    void WriteGen3Section0(int slotOffset, uint saveIdx, short offDays, sbyte offH, sbyte offM, short berryDays, sbyte berryH, sbyte berryM)
    {
        var sec = gen3Sav.AsSpan(slotOffset, 0x1000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(sec.Slice(0x98, 2), offDays);
        sec[0x9A] = unchecked((byte)offH);
        sec[0x9B] = unchecked((byte)offM);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(sec.Slice(0xA0, 2), berryDays);
        sec[0xA2] = unchecked((byte)berryH);
        sec[0xA3] = unchecked((byte)berryM);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(sec.Slice(0xFF4, 2), 0); // section 0
        ushort sum = RtcSaveOffsetCodec.ComputeGen3Checksum(sec, 3968); // Emerald
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(sec.Slice(0xFF6, 2), sum);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sec.Slice(0xFF8, 4), RtcSaveOffsetCodec.Gen3SectionSignature);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sec.Slice(0xFFC, 4), saveIdx);
    }
    WriteGen3Section0(0x0000, saveIdx: 10, offDays: 5, offH: 1, offM: 0, berryDays: 8, berryH: 0, berryM: 0);
    WriteGen3Section0(0xE000, saveIdx: 42, offDays: 12, offH: 4, offM: 30, berryDays: 18, berryH: 9, berryM: 0);
    byte[] gen3WithFooter = RtcSaveFooterCodec.AppendGba(gen3Sav, gbaFooter);
    Check(RtcSaveOffsetCodec.TryParseGen3Save(gen3WithFooter, out var g3) && g3 is not null &&
          g3.SlotName == "Slot B" && g3.SaveIndex == 42 && g3.GameHint == "Emerald" &&
          g3.LocalTimeOffset.Days == 12 && g3.LastBerryTreeUpdate.Days == 18,
        "Gen 3 存档 Slot B 最新 Section 0 与偏置解析异常。");

    // 换电池后硬件复位到 2000-01-01 -> 推算游戏时间倒流，应检测为 IsBehindBerryUpdate=true
    var (_, isBehind) = RtcSaveOffsetCodec.ComputeGen3LocalTime(new DateTime(2000, 1, 1, 0, 0, 0), g3!);
    Check(isBehind, "硬件 RTC 复位到 2000-01-01 时应检测到落后于上次树果刷新时间。");

    // 按偏置反算安全硬件时间（目标游戏内 21:30:00，+1 天裕量），再正算回来必须等于目标 21:30:00 且不落后
    var safeHw = RtcSaveOffsetCodec.ComputeGen3SafeHardwareRtc(g3!, new DateTime(2000, 1, 1, 0, 0, 0), 21, 30, 0, extraDaysAfterBerry: 1);
    var (verifyLocal, verifyBehind) = RtcSaveOffsetCodec.ComputeGen3LocalTime(safeHw, g3!);
    Check(!verifyBehind && verifyLocal.Days == 19 && verifyLocal.Hours == 21 && verifyLocal.Minutes == 30,
        $"Gen 3 反算往返异常：hw={safeHw:yyyy-MM-dd HH:mm:ss}, local={verifyLocal}, behind={verifyBehind}");

    // Gen 2 Crystal 国际版校验和与 MBC3 反算
    byte[] crystalSav = new byte[32 * 1024];
    crystalSav[0x202A] = 2; // 周二
    crystalSav[0x202B] = 10; // 10:00:00
    crystalSav[0x202C] = 0;
    crystalSav[0x202D] = 0;
    ushort cSum = RtcSaveOffsetCodec.ComputeGen2Checksum(crystalSav, 0x2009, 0x2B82);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(crystalSav.AsSpan(0x2D0D, 2), cSum);
    Check(RtcSaveOffsetCodec.TryParseGen2Save(crystalSav, out var g2) && g2 is not null &&
          g2.EditionHint.Contains("Crystal") && g2.StartDay == 2 && g2.StartHour == 10,
        "Gen 2 Crystal 存档起始偏置解析异常。");
    var (mbcD, mbcH, mbcM, mbcS) = RtcSaveOffsetCodec.ComputeGen2Mbc3ForTarget(g2!, targetWeekday: 4, targetHour: 22, targetMinute: 30, targetSecond: 0, currentDays: 10);
    Check(mbcD >= 10 && (mbcD % 7) == 2 && mbcH == 12 && mbcM == 30 && mbcS == 0,
        $"Gen 2 MBC3 偏置反算异常：d={mbcD}, {mbcH:00}:{mbcM:00}:{mbcS:00}");

    // 6. 虚拟时钟自动测速（1.0x / 10.0x / 0.0x / 跨午夜 23:59:55 -> 00:00:15）
    var t0 = GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 23, 59, 55));
    var t1x = GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 20, 23, 59, 57));
    var t10x = GbaRtcFooter.FromDateTime(new DateTime(2026, 12, 21, 0, 0, 15));
    Check(CartridgeRtcProtocol.ComputeMeasuredSpeed(t0, t1x, 2.0) == 1.0, "1.0x 测速异常。");
    Check(CartridgeRtcProtocol.ComputeMeasuredSpeed(t0, t10x, 2.0) == 10.0, "跨午夜 10.0x 测速异常。");
    Check(CartridgeRtcProtocol.ComputeMeasuredSpeed(t0, t0, 2.0) == 0.0, "0.0x 暂停测速异常。");

    // 7. MBCX/MBC3 RTC 两步只读探测（5 场景安全与防误判仿真）
    byte[] romBank0 = Enumerable.Range(0, 16).Select(i => (byte)(0x10 + i)).ToArray();
    byte[] romBank1 = Enumerable.Range(0, 16).Select(i => (byte)(0xA0 + i)).ToArray();
    byte[] blankRom = Enumerable.Repeat((byte)0xFF, 16).ToArray();

    // (1) 真 MBCX-MBC3RTC（有游戏 ROM）
    var realRtcBus = new FakeGbcProbeBus(romBank0, romBank1, isMbc3Rtc: true, rtcRegs: [25, 42, 13, 100, 0x01]);
    Check(CartridgeRtcProtocol.ProbeMbc3Rtc(realRtcBus, out var probedRtc, baseUtc) &&
          probedRtc.Seconds == 25 && probedRtc.Minutes == 42 && probedRtc.Hours == 13 && probedRtc.Days == 356,
        "真 MBCX-MBC3RTC（有 ROM）应探测成功并读取准确时间。");
    Check(realRtcBus.RomBank == 1 && realRtcBus.SelectedReg == 0 && !realRtcBus.RamEnabled &&
          realRtcBus.Writes.All(w => w.Addr < 0xA000),
        "真 MBCX-MBC3RTC 探测后应恢复寄存器且不得写 0xA000..0xBFFF。");

    // (2) 真 MBCX-MBC3RTC（空片全 0xFF + 初始 00:00:00，0x0D 浮空 0xFF）
    var blankRtcBus = new FakeGbcProbeBus(blankRom, blankRom, isMbc3Rtc: true, rtcRegs: [0, 0, 0, 0, 0], slot0dByte: 0xFF);
    Check(CartridgeRtcProtocol.ProbeMbc3Rtc(blankRtcBus, out var blankProbedRtc, baseUtc) &&
          blankProbedRtc.Seconds == 0 && blankProbedRtc.Minutes == 0 && blankProbedRtc.Hours == 0 && blankProbedRtc.Days == 0,
        "真 MBCX-MBC3RTC（空片 + 初始 00:00:00）应探测成功。");
    Check(blankRtcBus.SelectedReg == 0 && !blankRtcBus.RamEnabled && blankRtcBus.Writes.All(w => w.Addr < 0xA000),
        "空片 RTC 探测后应恢复寄存器且不得写 SRAM/RTC。");

    // (3) 普通 MBC5 / MBC5r 震动卡（有游戏 ROM）：第一步应直接退出，不得碰 0x0000/0x4000/0x6000/0xA000
    var mbc5GameBus = new FakeGbcProbeBus(romBank0, romBank1, isMbc3Rtc: false, sramFill: 0x00);
    Check(!CartridgeRtcProtocol.ProbeMbc3Rtc(mbc5GameBus, out _, baseUtc),
        "普通 MBC5/MBC5r 游戏卡不应误判为 RTC。");
    Check(mbc5GameBus.RomBank == 1 &&
          mbc5GameBus.Writes.All(w => w.Addr == 0x2000),
        "普通 MBC5/MBC5r 游戏卡应在 bank0 初筛直接退出，不得写 0x4000/0x6000/0x0000/0xA000。");

    // (4) 普通 MBC5 空卡 + 全 0x00 / 全 0xFF / 非镜像随机 SRAM
    foreach (byte fill in new byte[] { 0x00, 0xFF })
    {
        var mbc5Blank = new FakeGbcProbeBus(blankRom, blankRom, isMbc3Rtc: false, sramFill: fill, slot0dByte: fill);
        Check(!CartridgeRtcProtocol.ProbeMbc3Rtc(mbc5Blank, out _, baseUtc),
            $"普通 MBC5 空卡 + 全 0x{fill:X2} SRAM 不应误判为 RTC。");
        Check(mbc5Blank.SelectedReg == 0 && !mbc5Blank.RamEnabled &&
              mbc5Blank.Writes.All(w => w.Addr < 0xA000 && !(w.Addr == 0x4000 && (w.Val & 0x50) != 0)),
            "MBC5 空卡探测不得写 SRAM 或触发 0x4000 bit4/bit6 合卡锁。");
    }
    var mbc5Pattern = new FakeGbcProbeBus(blankRom, blankRom, isMbc3Rtc: false, nonMirrorSram: true);
    Check(!CartridgeRtcProtocol.ProbeMbc3Rtc(mbc5Pattern, out _, baseUtc),
        "普通 MBC5 非镜像 SRAM 不应误判为 RTC。");

    // (5) CartridgeIdentityBuilder 烧录卡画像应反映 DetectedGbcHardwareRtc
    var gbcRtcScan = new WaterCartScanResult
    {
        IsBeggarMaxGbcMode = true,
        IsChipRecognized = true,
        ChipName = "S29GL256P",
        NorId = [0x01, 0x7E],
        GbcFlashId = [0x01, 0x01, 0x7E, 0x7E],
        DetectedGbcHardwareRtc = true,
    };
    var gbcRtcIdentity = CartridgeIdentityBuilder.Build(gbcRtcScan, "MbcxRtcThirtyTwoMiB");
    Check(gbcRtcIdentity.GbcMapper == GbcMapperSubtype.Mbc3Rtc && gbcRtcIdentity.PeripheralsLabel == "RTC",
        "DetectedGbcHardwareRtc=true 时画像应标为 Mbc3Rtc + RTC。");
}

void CheckChdrDirectoryCodec()
{
    // 1. CHDR v2 目录编码 + 提交记录 + 菜单原名往返校验
    var dir = new ChdrDirectory { Seq = 7, NextOrder = 3, MenuSize = 680 * 1024, Reserved2Byte0 = 0 };
    dir.Owners[0] = new ChdrSaveOwner("BPEE", 0x12345678u, false);
    dir.Entries[0] = new ChdrEntry(0, true, 4, [1, 2, 3, 4, 0, 0, 0, 0], 1, 1, 16 * 1024 * 1024, 0x12345678u, "BPEE", 0x00, 0xA1, "宝可梦绿宝石");
    dir.Entries[5] = new ChdrEntry(5, true, 2, [30, 31, 0, 0, 0, 0, 0, 0], 1, 2, 8 * 1024 * 1024, 0xCAFEBABEu, "A2YE", 0x03, 0x00, "恶魔城-高die");
    byte[] bodyA = ChdrDirectoryCodec.EncodeDirectory(dir);
    byte[] commitA = ChdrDirectoryCodec.EncodeCommitRecord(bodyA, dir.Seq, "menu_CHDR.gba");
    Check(bodyA.Length == ChdrDirectoryCodec.DirSizeV2 && commitA.Length == 32 + 2 + "menu_CHDR.gba".Length * 2,
        $"CHDR v2 编码长度异常：body={bodyA.Length}, commit={commitA.Length}");
    Check(ChdrDirectoryCodec.TryParseCopy(bodyA, commitA, out var parsed) && parsed is not null &&
          parsed.Seq == 7 && parsed.ActiveGameCount == 2 && parsed.MenuFileName == "menu_CHDR.gba" &&
          parsed.Entries[0].Name == "宝可梦绿宝石" && parsed.Entries[0].CoverBank == 0xA1 &&
          parsed.Entries[5].GetPhysicalBucket(0) == 62 && parsed.Entries[5].GetPhysicalBucket(1) == 63,
        "CHDR v2 往返解析或高 die 桶号映射异常。");

    // 2. A/B 双副本选择：B 更新但模拟断电破坏 CRC -> 自动回退到合法的 A
    dir.Seq = 8;
    byte[] bodyB = ChdrDirectoryCodec.EncodeDirectory(dir);
    byte[] commitB = ChdrDirectoryCodec.EncodeCommitRecord(bodyB, 8);
    Check(ChdrDirectoryCodec.SelectCurrentCopy(bodyA, commitA, bodyB, commitB, out var chosenOk) == 1 && chosenOk!.Seq == 8,
        "A/B 均合法时应选择 seq 更大的 B 副本。");
    bodyB[100] ^= 0x01; // 模拟断电写坏 B 副本
    Check(ChdrDirectoryCodec.SelectCurrentCopy(bodyA, commitA, bodyB, commitB, out var fallbackA) == 0 && fallbackA!.Seq == 7,
        "B 副本损坏时应安全回退到 A 副本。");

    // 3. 策略积木装配验证（waterlink.mtp-chdr -> ChdrV2 + ChdrFixedSramSlot + DelayedPowerOff）
    var bundle = CartridgeModuleResolver.ResolveByLegacyMode("WaterLinkChdr");
    Check(bundle is not null && bundle.Nor.Strategy == CartridgeWriteStrategy.ChdrV2 &&
          bundle.Nor.SupportsMenu && bundle.Nor.UsesWaterLinkLayout &&
          bundle.SaveIo.Strategy == CartridgeSaveIoStrategy.ChdrFixedSramSlot &&
          bundle.SaveIo.DefaultSaveLengthBytes == 0x20000 &&
          bundle.Power.Mode == CartridgePowerMode.DelayedPowerOff && bundle.Power.SaveCommitHoldMs == 5000,
        "WaterLinkChdr 策略积木装配异常。");
}

void CheckOfficialCartridgesAndProtocols()
{
    // 1. 20 款正版卡（对齐 FlashGBX 4.4）全部具备只读 Mask ROM 拦截 + 各自对应存档 IO 策略
    string[] officialModes =
    [
        "OfficialGbaSram", "OfficialGbaEeprom", "OfficialGbaFlash", "OfficialGbaFlashRtc",
        "OfficialGbaDacs8M", "OfficialGbaGyroRumble", "OfficialGbaTilt", "OfficialGbaSolarRtc", "OfficialGbaRumbleSram",
        "OfficialGbcMbc1", "OfficialGbcMbc2", "OfficialGbcMbc3Rtc", "OfficialGbcMbc5",
        "OfficialGbcMbc6", "OfficialGbcMbc7", "OfficialGbcMmm01", "OfficialGbcHuc1",
        "OfficialGbcHuc3", "OfficialGbcTama5", "OfficialGbcCamera",
    ];
    foreach (string m in officialModes)
    {
        var b = CartridgeModuleResolver.ResolveByLegacyMode(m);
        Check(b is not null && b.Nor.IsReadOnly && !b.Nor.ValidateRomCount(1).IsValid,
            $"正版卡 {m} 必须为只读 Mask ROM 且拦截烧录 ROM。");
    }
    var gbaEeprom = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbaEeprom")!;
    Check(gbaEeprom.SaveIo.UsesEepromProtocol && gbaEeprom.SaveIo.ValidateImportLength(512).IsValid &&
          gbaEeprom.SaveIo.ValidateImportLength(8192).IsValid && !gbaEeprom.SaveIo.ValidateImportLength(32768).IsValid,
        "正版 GBA EEPROM 长度校验异常。");
    var gbaRtc = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbaFlashRtc")!;
    Check(gbaRtc.SaveIo.SupportsRtcFooter && gbaRtc.Gpio.Clock == GbaClockKind.RealTime,
        "正版 GBA FLASH+RTC 应支持 16B RTC 尾标与校时卡片。");
    var gbaDacs = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbaDacs8M")!;
    Check(gbaDacs.SaveIo.DefaultSaveLengthBytes == 0x100000 && gbaDacs.SaveIo.ChipStorageLabel == "8M DACS",
        "正版 GBA 8M DACS 策略属性异常。");
    var gbaGyro = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbaGyroRumble")!;
    Check(gbaGyro.SaveIo.Strategy == CartridgeSaveIoStrategy.DirectChipRam &&
          gbaGyro.SaveIo.DefaultSaveLengthBytes == 0x8000 &&
          !gbaGyro.SaveIo.UsesEepromProtocol &&
          CartridgeCatalog.Warnings.All(w => !w.Contains("gba.official.gyro-rumble", StringComparison.Ordinal)),
        "正版 GBA 陀螺仪卡应配置为 32 KiB DirectChipRam（SRAM/FRAM）且无目录警告。");
    var fakeMaskRom = new byte[0x100];
    fakeMaskRom[0x00] = 0x32; fakeMaskRom[0x03] = 0xEA; // ARM branch，不含 QRY
    fakeMaskRom[0x4E] = 0x1A; fakeMaskRom[0x58] = 0x03; fakeMaskRom[0x5A] = 0xFF; fakeMaskRom[0x5E] = 0xFF;
    var nonQryGeom = WaterCartScanner.ParseGbaCfiGeometryForTest(fakeMaskRom);
    Check(nonQryGeom.DeviceSizeBytes == 0 && nonQryGeom.SectorCount == 0 && nonQryGeom.RegionCount == 0,
        "非 QRY 正版 Mask ROM 不得解出垃圾 CFI 几何。");
    var blankGbcGeom = WaterCartScanner.ParseGbcCfiGeometry(Enumerable.Repeat((byte)0xFF, 0x100).ToArray());
    Check(blankGbcGeom.DeviceSizeBytes == 0 && blankGbcGeom.SectorCount == 0 &&
          blankGbcGeom.BufferWriteBytes == 0 && blankGbcGeom.RegionCount == 0,
        "GB/GBC 全 0xFF 空槽 CFI 不得解出 2048 MiB 假几何。");
    var emptyGbaProbe = new WaterCartScanResult
    {
        NoCartridgeDetected = false,
        NorId = Enumerable.Repeat((byte)0xFF, 8).ToArray(),
        IsChm1 = false,
    };
    Check(!Form1.Requires01GScanSaveBackup(emptyGbaProbe, Form1.BurnProfileMode.BeggarFram),
        "GBA 全 0xFF 无响应空槽不得触发 1.0G 存档备份。");
    var chm1Probe = new WaterCartScanResult
    {
        NorId = Enumerable.Repeat((byte)0xFF, 8).ToArray(),
        IsChm1 = true,
    };
    Check(Form1.Requires01GScanSaveBackup(chm1Probe, Form1.BurnProfileMode.Chm1),
        "已识别的 CHM1 1.0G 碎片卡仍必须触发扫描前存档备份。");
    var valid1gProbe = new WaterCartScanResult
    {
        NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
    };
    Check(Form1.Requires01GScanSaveBackup(valid1gProbe, Form1.BurnProfileMode.BeggarFram),
        "真实 1.0G NOR ID 仍必须触发扫描前存档备份。");
    var gbaSolar = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbaSolarRtc")!;
    Check(gbaSolar.SaveIo.SupportsRtcFooter && gbaSolar.SaveIo.UsesEepromProtocol && gbaSolar.Gpio.Clock == GbaClockKind.RealTime,
        "正版 GBA 太阳传感器 + RTC 策略属性异常。");
    var gbcMbc2 = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbcMbc2")!;
    Check(gbcMbc2.SaveIo.UsesMbc2Protocol && gbcMbc2.SaveIo.DefaultSaveLengthBytes == 512,
        "正版 GB MBC2 策略属性异常。");
    var gbcRtc = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbcMbc3Rtc")!;
    Check(gbcRtc.SaveIo.SupportsRtcFooter && gbcRtc.Gpio.Clock == GbaClockKind.RealTime,
        "正版 GBC MBC3+RTC 应支持 48B RTC 尾标与校时卡片。");
    var gbcMbc6 = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbcMbc6")!;
    Check(gbcMbc6.SaveIo.DefaultSaveLengthBytes == 0x108000 && gbcMbc6.SaveIo.ChipStorageLabel == "MBC6",
        "正版 GBC MBC6 策略属性异常。");
    var gbcMbc7 = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbcMbc7")!;
    Check(gbcMbc7.SaveIo.ValidateImportLength(256).IsValid && gbcMbc7.SaveIo.ValidateImportLength(512).IsValid &&
          !gbcMbc7.SaveIo.ValidateImportLength(1024).IsValid && gbcMbc7.Gpio.Gyro == CartridgeGyroKind.Present,
        "正版 GBC MBC7 长度校验或加速度计标记异常。");
    var gbcTama5 = CartridgeModuleResolver.ResolveByLegacyMode("OfficialGbcTama5")!;
    Check(gbcTama5.SaveIo.SupportsRtcFooter && gbcTama5.SaveIo.ValidateImportLength(32).IsValid &&
          !gbcTama5.SaveIo.ValidateImportLength(64).IsValid,
        "正版 GB TAMA5 长度校验或 RTC 标记异常。");

    // 2. GBA EEPROM 4K (512B) & 64K (8KiB) 模拟总线往返
    var eeBus = new FakeGbaEepromBus();
    byte[] ee4k = Enumerable.Range(0, 512).Select(i => (byte)(i * 7 + 3)).ToArray();
    CartridgeOfficialSaveProtocol.WriteGbaEeprom(eeBus, ee4k);
    Check(CartridgeOfficialSaveProtocol.ReadGbaEeprom(eeBus, is64K: false).SequenceEqual(ee4k),
        "GBA 4Kbit EEPROM 读写往返不一致。");
    byte[] ee64k = Enumerable.Range(0, 8192).Select(i => (byte)(i * 13 + 5)).ToArray();
    CartridgeOfficialSaveProtocol.WriteGbaEeprom(eeBus, ee64k);
    Check(CartridgeOfficialSaveProtocol.ReadGbaEeprom(eeBus, is64K: true).SequenceEqual(ee64k),
        "GBA 64Kbit EEPROM 读写往返不一致。");

    // 3. GB MBC2 512×4-bit 模拟总线往返（高 4 位强制清零、写后锁回 RAM）
    var mbc2Bus = new FakeGbcMbc2Bus();
    byte[] rawMbc2 = Enumerable.Range(0, 512).Select(i => (byte)(0xF0 | (i & 0x0F))).ToArray();
    CartridgeOfficialSaveProtocol.WriteGbcMbc2Ram(mbc2Bus, rawMbc2);
    Check(!mbc2Bus.RamEnabled, "MBC2 写完后必须关闭 RAM 使能。");
    byte[] readMbc2 = CartridgeOfficialSaveProtocol.ReadGbcMbc2Ram(mbc2Bus);
    Check(!mbc2Bus.RamEnabled && readMbc2.Length == 512 && readMbc2.All(b => (b & 0xF0) == 0) &&
          readMbc2[17] == 1 && readMbc2[511] == 0x0F,
        "GB MBC2 512×4-bit 读写往返或掩码处理异常。");

    // 4. GBC MBC7 256B (2K) & 512B (4K) 串行 EEPROM 模拟总线往返
    var mbc7Bus = new FakeGbcMbc7EepromBus();
    byte[] mbc7_2k = Enumerable.Range(0, 256).Select(i => (byte)(i * 11 + 1)).ToArray();
    CartridgeOfficialSaveProtocol.WriteGbcMbc7Eeprom(mbc7Bus, mbc7_2k);
    Check(CartridgeOfficialSaveProtocol.ReadGbcMbc7Eeprom(mbc7Bus, is4K: false).SequenceEqual(mbc7_2k),
        "GBC MBC7 256B EEPROM 读写往返不一致。");
    byte[] mbc7_4k = Enumerable.Range(0, 512).Select(i => (byte)(i * 17 + 9)).ToArray();
    CartridgeOfficialSaveProtocol.WriteGbcMbc7Eeprom(mbc7Bus, mbc7_4k);
    Check(CartridgeOfficialSaveProtocol.ReadGbcMbc7Eeprom(mbc7Bus, is4K: true).SequenceEqual(mbc7_4k),
        "GBC MBC7 512B EEPROM 读写往返不一致。");

    // 5. 正版卡自动识别器规则校验（烧录卡不误判，GBA GameCode + GBC 0x0147 准确命中）
    var flashCartScan = new WaterCartScanResult
    {
        IsChipRecognized = true,
        Games = [new DetectedNorGameInfo { Title = "POKEMON EMER", GameCode = "BPEE" }],
    };
    Check(!OfficialCartridgeDetector.TryDetectOfficialLegacyMode(flashCartScan, out _),
        "已知烧录卡 NOR Flash 不得误判为正版卡。");

    (string Code, string Expected)[] gbaCases =
    [
        ("RZWE", "OfficialGbaGyroRumble"),
        ("KYGE", "OfficialGbaTilt"),
        ("U3IE", "OfficialGbaSolarRtc"),
        ("V49E", "OfficialGbaRumbleSram"),
        ("B69J", "OfficialGbaDacs8M"),
        ("BPEE", "OfficialGbaFlashRtc"),
        ("BPRE", "OfficialGbaFlash"),
        ("AX4E", "OfficialGbaSram"),
    ];
    foreach (var (code, expected) in gbaCases)
    {
        var scan = new WaterCartScanResult
        {
            IsChipRecognized = false,
            Games = [new DetectedNorGameInfo { Title = "TEST", GameCode = code }],
        };
        Check(OfficialCartridgeDetector.TryDetectOfficialLegacyMode(scan, out string detected) && detected == expected,
            $"GBA 正版卡 {code} 期望识别为 {expected}，实际为 {detected}。");
    }

    GbaSaveFlashProbeChecks.Run(Check);
    OfficialRomReadChecks.Run(Check);
    NorWriteEngineChecks.Run(Check);
    ProgrammerTransportChecks.Run(Check);
    ProgrammerDiscoveryAndCapabilitiesChecks.Run(Check);
    BaconProgrammerChecks.Run(Check);
    EmulatorPreviewChecks.Run(Check);
    OfficialGbaSaveChecks.Run(Check);
    OfficialGbcSaveChecks.Run(Check);

    // 5.2 冷门游戏码结合硬件实测 FLASH ID + S3511 RTC 综合判定
    var hwFlashScan = new WaterCartScanResult
    {
        IsChipRecognized = false,
        Games = [new DetectedNorGameInfo { Title = "RAREGAME", GameCode = "AX4E" }],
        DetectedGbaSaveFlashId = 0xC209,
        DetectedGbaSaveFlashBytes = 0x20000,
    };
    Check(OfficialCartridgeDetector.TryDetectOfficialLegacyMode(hwFlashScan, out string hwFlashMode) &&
          hwFlashMode == "OfficialGbaFlash",
        "冷门 GBA 卡实测命中 FLASH ID 应自动判为 OfficialGbaFlash。");
    hwFlashScan.DetectedGbaHardwareRtc = true;
    Check(OfficialCartridgeDetector.TryDetectOfficialLegacyMode(hwFlashScan, out string hwRtcMode) &&
          hwRtcMode == "OfficialGbaFlashRtc",
        "冷门 GBA 卡实测命中 FLASH ID + S3511 RTC 应自动判为 OfficialGbaFlashRtc。");

    (byte Type, string Expected)[] gbcCases =
    [
        (0x01, "OfficialGbcMbc1"), (0x06, "OfficialGbcMbc2"), (0x10, "OfficialGbcMbc3Rtc"),
        (0x1E, "OfficialGbcMbc5"), (0x20, "OfficialGbcMbc6"), (0x22, "OfficialGbcMbc7"),
        (0x0D, "OfficialGbcMmm01"), (0xFF, "OfficialGbcHuc1"), (0xFE, "OfficialGbcHuc3"),
        (0xFD, "OfficialGbcTama5"), (0xFC, "OfficialGbcCamera"),
    ];
    foreach (var (cartType, expected) in gbcCases)
    {
        var scan = new WaterCartScanResult
        {
            IsChipRecognized = false,
            IsBeggarMaxGbcMode = true,
            DetectedGbcCartridgeType = cartType,
        };
        Check(OfficialCartridgeDetector.TryDetectOfficialLegacyMode(scan, out string detected) && detected == expected,
            $"GB/GBC 正版卡 0x{cartType:X2} 期望识别为 {expected}，实际为 {detected}。");
    }

    // 6. 下拉列表动态显示校验：平时隐藏正版卡，自动识别正版卡后展开并自动切换
    var dynSession = new ChisFlashWaterClient.Form1 { Confirm = _ => true, Log = _ => { } };
    Check(!dynSession.Profiles().Any(p => OfficialCartridgeDetector.IsOfficialLegacyMode(p.ToString())),
        "未识别正版卡时 GBA 下拉列表不应展示正版卡选项。");
    var warioScan = new WaterCartScanResult
    {
        IsChipRecognized = false,
        Games = [new DetectedNorGameInfo { Title = "WARIOTWIST", GameCode = "RZWE" }],
    };
    Check(dynSession.TryApplyOfficialDetection(warioScan) &&
          dynSession.Profile == ChisFlashWaterClient.Form1.BurnProfileMode.OfficialGbaGyroRumble &&
          dynSession.Profiles().Count(p => OfficialCartridgeDetector.IsOfficialLegacyMode(p.ToString())) == 9,
        "自动识别正版 GBA 陀螺仪卡后应切换至 OfficialGbaGyroRumble 并展开 9 款正版 GBA 选项。");

    dynSession.SetMode(gb: true);
    Check(!dynSession.Profiles().Any(p => OfficialCartridgeDetector.IsOfficialLegacyMode(p.ToString())),
        "切回 GB/GBC 未识别正版卡时下拉列表不应展示正版卡选项。");
    var kirbyScan = new WaterCartScanResult
    {
        IsChipRecognized = false,
        IsBeggarMaxGbcMode = true,
        DetectedGbcCartridgeType = 0x22,
    };
    Check(dynSession.TryApplyOfficialDetection(kirbyScan) &&
          dynSession.Profile == ChisFlashWaterClient.Form1.BurnProfileMode.OfficialGbcMbc7 &&
          dynSession.Profiles().Count(p => OfficialCartridgeDetector.IsOfficialLegacyMode(p.ToString())) == 11,
        "自动识别正版 GBC MBC7 卡后应切换至 OfficialGbcMbc7 并展开 11 款正版 GB/GBC 选项。");
}

void CheckGenericFlashSramPatching()
{
    var patchSvc = new GbaMultiMenuBuilder.Services.SramPatchService();
    static void PutU16(byte[] buf, int off, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off), v);
    static void PutU32(byte[] buf, int off, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off), v);
    static ushort EncLdrPc(int pc, int rd, int targetWord)
    {
        int aligned = (pc + 4) & ~3;
        int delta = targetWord - aligned;
        if (delta < 0 || (delta & 3) != 0 || delta > 1020) throw new InvalidOperationException("LDR PC 越界");
        return (ushort)(0x4800 | (rd << 8) | (delta >> 2));
    }
    static (ushort High, ushort Low) EncBl(int pc, int target)
    {
        int disp = (target - (pc + 4)) >> 1;
        return ((ushort)(0xF000 | ((disp >> 11) & 0x7FF)), (ushort)(0xF800 | (disp & 0x7FF)));
    }
    byte[] MakeBaseRom(int size = 0x8000)
    {
        var r = new byte[size];
        Asset("menu_NS.gba").AsSpan(0, 192).CopyTo(r);
        return r;
    }

    // 1) 合成 Modern GCC t_flash_setup_info_v2 128K ROM
    //    含 4 个表函数 + 叶子 SwitchFlashBank + 先读 0x0E000001 再读 0x0E000000 的 ReadFlashId (pop {r1}; bx r1 返回)
    var gccRom = MakeBaseRom();
    "FLASH1M_V103"u8.CopyTo(gccRom.AsSpan(0x4000));
    int tblOff = 0x4020;
    PutU32(gccRom, tblOff + 0, 0x08001001u);  // ProgramByte
    PutU32(gccRom, tblOff + 4, 0x08001101u);  // ProgramSector
    PutU32(gccRom, tblOff + 8, 0x08001201u);  // EraseChip
    PutU32(gccRom, tblOff + 12, 0x08001301u); // EraseSector
    PutU32(gccRom, tblOff + 16, 0x08001401u); // WaitFlashWrite
    PutU32(gccRom, tblOff + 20, 0x08004060u); // lut
    PutU32(gccRom, tblOff + 24, 0x20000u);    // flashSize = 128 KiB
    PutU32(gccRom, tblOff + 28, 0x1000u);     // sectorSize = 4 KiB
    gccRom[tblOff + 32] = 12;                 // shift
    gccRom[tblOff + 33] = 0;                  // pad
    PutU16(gccRom, tblOff + 34, 32);          // sectorCount
    PutU16(gccRom, tblOff + 38, 0);           // pad
    PutU16(gccRom, tblOff + 40, 1);           // ws0
    PutU16(gccRom, tblOff + 42, 1);           // ws1
    PutU16(gccRom, tblOff + 44, 0x09C2);      // Macronix 128K ID

    // 4 个表函数（均含真实 LDR PC 引用成对 0x0E005555/0x0E002AAA）
    foreach (int fn in new[] { 0x1000, 0x1100, 0x1200, 0x1300 })
    {
        int p55 = fn + 0x40, p2a = fn + 0x44;
        PutU16(gccRom, fn + 0, EncLdrPc(fn + 0, 3, p55));
        PutU16(gccRom, fn + 2, EncLdrPc(fn + 2, 2, p2a));
        PutU16(gccRom, fn + 4, 0x4770); // bx lr
        PutU32(gccRom, p55, 0x0E005555u);
        PutU32(gccRom, p2a, 0x0E002AAAu);
    }
    PutU16(gccRom, 0x1400, 0x4770); // WaitFlashWrite: bx lr

    // 叶子 SwitchFlashBank（紧跟 bx r3; 0x0000 后，无 push）
    PutU16(gccRom, 0x14FC, 0x4718); // bx r3
    PutU16(gccRom, 0x14FE, 0x0000);
    int swFn = 0x1500, swP55 = 0x1520, swP2a = 0x1524;
    PutU16(gccRom, swFn + 0x00, 0x22AA); // movs r2, #0xAA
    PutU16(gccRom, swFn + 0x02, 0x2155); // movs r1, #0x55
    PutU16(gccRom, swFn + 0x04, EncLdrPc(swFn + 0x04, 3, swP55));
    PutU16(gccRom, swFn + 0x06, 0x701A); // strb r2, [r3]
    PutU16(gccRom, swFn + 0x08, EncLdrPc(swFn + 0x08, 2, swP2a));
    PutU16(gccRom, swFn + 0x0A, 0x7011); // strb r1, [r2]
    PutU16(gccRom, swFn + 0x0C, 0x22B0); // movs r2, #0xB0
    PutU16(gccRom, swFn + 0x0E, 0x701A); // strb r2, [r3]
    PutU16(gccRom, swFn + 0x10, 0x23E0); // movs r3, #0xE0
    PutU16(gccRom, swFn + 0x12, 0x051B); // lsls r3, r3, #20
    PutU16(gccRom, swFn + 0x14, 0x7018); // strb r0, [r3]
    PutU16(gccRom, swFn + 0x16, 0x4770); // bx lr
    PutU32(gccRom, swP55, 0x0E005555u);
    PutU32(gccRom, swP2a, 0x0E002AAAu);

    // ReadFlashId（先 bl(0x0E000001) 再 bl(0x0E000000)，并以 pop {r1}; bx r1 返回）
    int idFn = 0x1600, idP55 = 0x1640, idP2a = 0x1644, idE1 = 0x1648;
    int c = idFn;
    PutU16(gccRom, c, 0xB510); c += 2; // push {r4, lr}
    PutU16(gccRom, c, 0x22AA); c += 2;
    PutU16(gccRom, c, 0x2155); c += 2;
    PutU16(gccRom, c, EncLdrPc(c, 3, idP55)); c += 2;
    PutU16(gccRom, c, 0x701A); c += 2;
    PutU16(gccRom, c, EncLdrPc(c, 2, idP2a)); c += 2;
    PutU16(gccRom, c, 0x7011); c += 2;
    PutU16(gccRom, c, 0x2290); c += 2;
    PutU16(gccRom, c, 0x701A); c += 2;
    PutU16(gccRom, c, EncLdrPc(c, 0, idE1)); c += 2; // r0 = 0x0E000001
    int blDevPc = c;
    var (bl1H, bl1L) = EncBl(c, 0x1700);
    PutU16(gccRom, c, bl1H); c += 2;
    PutU16(gccRom, c, bl1L); c += 2;
    PutU16(gccRom, c, 0x0604); c += 2; // lsls r4, r0, #24
    PutU16(gccRom, c, 0x20E0); c += 2; // movs r0, #0xE0
    PutU16(gccRom, c, 0x0500); c += 2; // lsls r0, r0, #20 -> 0x0E000000
    int blMfgPc = c;
    var (bl2H, bl2L) = EncBl(c, 0x1700);
    PutU16(gccRom, c, bl2H); c += 2;
    PutU16(gccRom, c, bl2L); c += 2;
    PutU16(gccRom, c, 0x22AA); c += 2;
    PutU16(gccRom, c, 0x2155); c += 2;
    PutU16(gccRom, c, 0x701A); c += 2;
    PutU16(gccRom, c, 0x7011); c += 2;
    PutU16(gccRom, c, 0x22F0); c += 2;
    PutU16(gccRom, c, 0x701A); c += 2;
    PutU16(gccRom, c, 0x701A); c += 2; // 双重复位 0xF0
    PutU16(gccRom, c, 0xBC10); c += 2; // pop {r4}
    PutU16(gccRom, c, 0xBC02); c += 2; // pop {r1}
    PutU16(gccRom, c, 0x4708);         // bx r1
    PutU32(gccRom, idP55, 0x0E005555u);
    PutU32(gccRom, idP2a, 0x0E002AAAu);
    PutU32(gccRom, idE1, 0x0E000001u);
    PutU16(gccRom, 0x1700, 0x4770);

    Check(patchSvc.DetectPatchTarget(gccRom) == "FLASH1M_V103", "Layer 1 合成 GCC 128K ROM 应识别为 FLASH1M_V103。");
    var gccPatched = patchSvc.TryApply(gccRom);
    Check(gccPatched.Patched && gccPatched.PatchSetName == "FLASH1M_V103", "Layer 1 合成 GCC 128K ROM 应成功应用补丁。");
    Check(gccPatched.RomData.AsSpan(0x1000, 30).SequenceEqual(Convert.FromHexString("10B490242405030923700007000CE0231B051B185A540020207010BC7047")),
        "Layer 1 ProgramByte 128K stub 不匹配。");
    Check(gccPatched.RomData.AsSpan(0x1100, 44).SequenceEqual(Convert.FromHexString("10B490242405020922700007000CE0221205121810231B020878107001310132013BF9D10020207010BC7047")),
        "Layer 1 ProgramSector 128K stub 不匹配。");
    Check(gccPatched.RomData.AsSpan(0x1200, 42).SequenceEqual(Convert.FromHexString("10B49024240500232370E021090501221204FF2008700131013AFBD10133022BF2D10020207010BC7047")),
        "Layer 1 EraseChip 128K stub 不匹配。");
    Check(gccPatched.RomData.AsSpan(0x1300, 38).SequenceEqual(Convert.FromHexString("90231B05010919700007000CE0210905091810221202FF2008700131013AFBD1002018707047")),
        "Layer 1 EraseSector 128K stub 不匹配。");
    Check(gccPatched.RomData.AsSpan(swFn, 8).SequenceEqual(Convert.FromHexString("9021090508707047")),
        "Layer 1 叶子 SwitchFlashBank 应替换为 8B 0x09000000 stub。");
    Check(gccPatched.RomData.AsSpan(blDevPc, 4).SequenceEqual(new byte[] { 0x09, 0x20, 0xC0, 0x46 }),
        "Layer 1 ReadFlashId 对 0x0E000001 的读取应改为 movs r0, #0x09; nop。");
    Check(gccPatched.RomData.AsSpan(blMfgPc, 4).SequenceEqual(new byte[] { 0xC2, 0x20, 0xC0, 0x46 }),
        "Layer 1 ReadFlashId 对 0x0E000000 的读取应改为 movs r0, #0xC2; nop。");
    Check(patchSvc.DetectPatchTarget(gccPatched.RomData) is null, "Layer 1 补丁后应幂等（DetectPatchTarget == null）。");
    Check(patchSvc.DetectAppliedPatchTarget(gccPatched.RomData) == "FLASH1M_V103", "Layer 1 补丁后应反向识别为 FLASH1M_V103。");
    var gccSaveAfter = SaveTypeDetectorService.Detect(gccPatched.RomData);
    Check(gccSaveAfter.Kind == DetectedSaveTypeKind.Sram && gccSaveAfter.IsSramPatched && gccSaveAfter.SizeBytes == 131072,
        "Layer 1 补丁后存档探测应为已打补丁 Sram (131072)。");

    // 2) 合成手写 JEDEC Flash1M ROM（无 FLASH 标签 + ARM-32 伪引用防线 + 穿插 ldr r5, [sp, #68] 与提前出错 b.n 分支）
    var jedecRom = MakeBaseRom();
    int jFn = 0x1000, jP55 = 0x1120, jP2a = 0x1124;
    // 在常量池前方放置模拟 ARM-32 指令块，0xD5C 处 0xE92D4FF0 的低半字恰好指向 0x1120
    PutU32(jedecRom, 0x0D54, 0xE1A00000u);
    PutU32(jedecRom, 0x0D58, 0xE3A01001u);
    PutU32(jedecRom, 0x0D5C, 0xE92D4FF0u);
    PutU32(jedecRom, 0x0D60, 0xE24DD004u);

    int jc = jFn;
    PutU16(jedecRom, jc, 0xB5F0); jc += 2; // push {r4-r7, lr}
    PutU16(jedecRom, jc, 0x20E0); jc += 2; // movs r0, #0xE0
    PutU16(jedecRom, jc, 0x0500); jc += 2; // lsls r0, r0, #20 -> 0x0E000000
    PutU16(jedecRom, jc, 0x9016); jc += 2; // str r0, [sp, #88]
    // ReadId (AA/55/90 + ldrb [r0,#0] + ldrb [r0,#1] + AA/55/F0)
    PutU16(jedecRom, jc, 0x25AA); jc += 2;
    PutU16(jedecRom, jc, EncLdrPc(jc, 4, jP55)); jc += 2;
    PutU16(jedecRom, jc, 0x7025); jc += 2;
    PutU16(jedecRom, jc, 0x2655); jc += 2; // movs r6, #0x55
    PutU16(jedecRom, jc, EncLdrPc(jc, 2, jP2a)); jc += 2; // r2 = 0x0E002AAA
    PutU16(jedecRom, jc, 0x7016); jc += 2; // strb r6, [r2]
    PutU16(jedecRom, jc, 0x2190); jc += 2;
    PutU16(jedecRom, jc, 0x7021); jc += 2;
    PutU16(jedecRom, jc, 0x7801); jc += 2; // ldrb r1, [r0, #0]
    PutU16(jedecRom, jc, 0x7840); jc += 2; // ldrb r0, [r0, #1]
    PutU16(jedecRom, jc, 0x7025); jc += 2; // F0 reset seq
    PutU16(jedecRom, jc, 0x7016); jc += 2;
    PutU16(jedecRom, jc, 0x21F0); jc += 2;
    PutU16(jedecRom, jc, 0x7021); jc += 2;
    // SwitchBank (方案 4d：movs r7, #0xB0 -> ldr r7, [pc] 改写 jP55 为 0x09000000)
    PutU16(jedecRom, jc, 0x7025); jc += 2; // AA
    PutU16(jedecRom, jc, 0x7016); jc += 2; // 55
    PutU16(jedecRom, jc, 0x27B0); jc += 2; // movs r7, #0xB0
    PutU16(jedecRom, jc, 0x7027); jc += 2; // strb r7, [r4]
    PutU16(jedecRom, jc, 0x9816); jc += 2; // ldr r0, [sp, #88]
    PutU16(jedecRom, jc, 0x2101); jc += 2; // movs r1, #1
    PutU16(jedecRom, jc, 0x7001); jc += 2; // strb r1, [r0]
    // SectorErase（含穿插 ldr r5, [sp, #68] + 轮询循环 + 提前出错 b.n 分支 + movs r1, r5 活跃读取）
    int seStart = jc;
    PutU16(jedecRom, jc, 0x2380); jc += 2; // movs r3, #0x80
    PutU16(jedecRom, jc, 0x2000); jc += 2; // movs r0, #0 (offset)
    PutU16(jedecRom, jc, 0x2130); jc += 2; // movs r1, #0x30
    PutU16(jedecRom, jc, 0x7025); jc += 2; // AA
    PutU16(jedecRom, jc, 0x7016); jc += 2; // 55
    PutU16(jedecRom, jc, 0x7023); jc += 2; // 80
    PutU16(jedecRom, jc, 0x7025); jc += 2; // AA
    PutU16(jedecRom, jc, 0x9D11); jc += 2; // ldr r5, [sp, #68] (必须在 postIns 中保留！)
    PutU16(jedecRom, jc, 0x7016); jc += 2; // 55
    PutU16(jedecRom, jc, 0x9B16); jc += 2; // ldr r3, [sp, #88] (baseReg -> preIns)
    PutU16(jedecRom, jc, 0x5419); jc += 2; // strb r1, [r3, r0] (0x30)
    PutU16(jedecRom, jc, 0x2710); jc += 2; // movs r7, #16 (避免覆盖 r4=0x0E005555)
    int pollPc = jc;
    PutU16(jedecRom, jc, 0x5C19); jc += 2; // ldrb r1, [r3, r0] (不覆盖 r6=0x55)
    PutU16(jedecRom, jc, 0x29FF); jc += 2; // cmp r1, #0xFF
    PutU16(jedecRom, jc, 0xD002); jc += 2; // beq +2 (to seEnd)
    PutU16(jedecRom, jc, 0x3F01); jc += 2; // subs r7, #1
    PutU16(jedecRom, jc, (ushort)(0xD100 | (((pollPc - (jc + 4)) >> 1) & 0xFF))); jc += 2; // bne pollPc
    PutU16(jedecRom, jc, 0xE003); jc += 2; // b.n err
    int seEnd = jc;
    // 提前出错无条件分支 + 之后的 r5 活跃读取
    PutU16(jedecRom, jc, 0x2800); jc += 2; // cmp r0, #0
    PutU16(jedecRom, jc, 0xD100); jc += 2; // bne +0
    PutU16(jedecRom, jc, 0xE000); jc += 2; // b.n err
    PutU16(jedecRom, jc, 0x0029); jc += 2; // movs r1, r5 (活跃读取 r5！)
    // err: ProgramByte (AA/55/A0)
    PutU16(jedecRom, jc, 0x25AA); jc += 2; // 重新装载 AA（r5 之前被 ldr r5, [sp, #68] 覆盖）
    PutU16(jedecRom, jc, 0x7025); jc += 2;
    PutU16(jedecRom, jc, 0x7016); jc += 2;
    PutU16(jedecRom, jc, 0x21A0); jc += 2;
    PutU16(jedecRom, jc, 0x7021); jc += 2;
    PutU16(jedecRom, jc, 0xBCF0); jc += 2;
    PutU16(jedecRom, jc, 0xBC02); jc += 2;
    PutU16(jedecRom, jc, 0x4708);         // bx r1
    PutU32(jedecRom, jP55, 0x0E005555u);
    PutU32(jedecRom, jP2a, 0x0E002AAAu);

    var jSaveBefore = SaveTypeDetectorService.Detect(jedecRom);
    Check(jSaveBefore.Kind == DetectedSaveTypeKind.Flash1M && jSaveBefore.SizeBytes == 131072,
        "无标签手写 JEDEC Flash1M ROM 应识别为 Flash1M (131072)。");
    var jPatched = patchSvc.TryApply(jedecRom);
    Check(jPatched.Patched && jPatched.PatchSetName == "FLASH1M_V103",
        "无标签手写 JEDEC Flash1M ROM（含 ARM-32 伪引用）应成功补丁。");
    Check(BinaryPrimitives.ReadUInt32LittleEndian(jPatched.RomData.AsSpan(jP55)) == 0x09000000u,
        "Layer 2 换页常量池应改写为 0x09000000。");
    bool has4kFill = false, hasSavedR5 = false;
    for (int p = seStart; p + 2 <= seEnd; p += 2)
    {
        if (BinaryPrimitives.ReadUInt16LittleEndian(jPatched.RomData.AsSpan(p)) == 0x9D11) hasSavedR5 = true;
        if (p + 14 <= seEnd && BinaryPrimitives.ReadUInt16LittleEndian(jPatched.RomData.AsSpan(p + 12)) == 0xD1FB) has4kFill = true;
    }
    Check(has4kFill && hasSavedR5, "Layer 2 SectorErase 应嵌入 4 KiB 0xFF 填充循环并保留活跃 ldr r5, [sp, #68]。");
    Check(patchSvc.DetectPatchTarget(jPatched.RomData) is null, "Layer 2 补丁后应幂等（DetectPatchTarget == null）。");

    var jTagged = (byte[])jPatched.RomData.Clone();
    "FLASH1M_V103"u8.CopyTo(jTagged.AsSpan(0xC0));
    Check(patchSvc.DetectAppliedPatchTarget(jTagged) == "FLASH1M_V103", "带标签 Layer 2 补丁后应反向识别。");
    var jTaggedSave = SaveTypeDetectorService.Detect(jTagged);
    Check(jTaggedSave.Kind == DetectedSaveTypeKind.Sram && jTaggedSave.IsSramPatched && jTaggedSave.SizeBytes == 131072,
        "带标签 Layer 2 补丁后存档探测应为已打补丁 Sram (131072)。");

    // 3) 合成 EZ4 已打补丁负样本（含 0x00004A59 "JY" 魔数且 EraseChip 立即返回 0）
    var ez4Rom = (byte[])gccRom.Clone();
    PutU16(ez4Rom, 0x1200, 0x2000); // movs r0, #0
    PutU16(ez4Rom, 0x1202, 0x4770); // bx lr
    PutU32(ez4Rom, 0x1048, 0x00004A59u); // EZ4 "JY" 魔数
    Check(patchSvc.DetectPatchTarget(ez4Rom) is null && !patchSvc.TryApply(ez4Rom).Patched,
        "EZ4 已打补丁负样本必须零误报、零改写。");

    // 4) 支配性防线 A：分支跳过 [sp, #slot] 的 ldr rBase（复现 Diablo blank_check）
    //    禁止改写被跳过的 ldr r0, [sp, #8]；应改用支配 storePc 的 rCmd（如 r3）并将对应池字改写为 0x09000000。
    var domBlankRom = new byte[0x2000];
    int dbFn = 0x1000, dbP2a = 0x1080, dbP55 = 0x1084;
    int dbC = dbFn;
    PutU16(domBlankRom, dbC, 0xB5F0); dbC += 2; // push {r4-r7, lr}
    PutU16(domBlankRom, dbC, 0x2007); dbC += 2; // movs r0, #7
    PutU16(domBlankRom, dbC, 0x0640); dbC += 2; // lsls r0, r0, #25 -> 0x0E000000
    PutU16(domBlankRom, dbC, 0x9002); dbC += 2; // str r0, [sp, #8]
    PutU16(domBlankRom, dbC, EncLdrPc(dbC, 3, dbP2a)); dbC += 2; // r3 = 0x0E002AAA
    PutU16(domBlankRom, dbC, EncLdrPc(dbC, 2, dbP55)); dbC += 2; // r2 = 0x0E005555
    PutU16(domBlankRom, dbC, 0x25AA); dbC += 2; // movs r5, #0xAA
    PutU16(domBlankRom, dbC, 0x2755); dbC += 2; // movs r7, #0x55
    PutU16(domBlankRom, dbC, 0x26B0); dbC += 2; // movs r6, #0xB0
    PutU16(domBlankRom, dbC, 0x2400); dbC += 2; // movs r4, #0
    // 第一次 SwitchBank（保证函数被识别为 128K，并带 ProgramByte 满足 requireWriteOps）
    PutU16(domBlankRom, dbC, 0x7015); dbC += 2; // strb r5, [r2] (AA)
    PutU16(domBlankRom, dbC, 0x701F); dbC += 2; // strb r7, [r3] (55)
    PutU16(domBlankRom, dbC, 0x7016); dbC += 2; // strb r6, [r2] (B0)
    PutU16(domBlankRom, dbC, 0x7004); dbC += 2; // strb r4, [r0] (bank 0)
    // 条件分支：空卡路径直接跳过脏盘的 ldr r0, [sp, #8]！
    PutU16(domBlankRom, dbC, 0x2C00); dbC += 2; // cmp r4, #0
    int dbSkipBranch = dbC;
    PutU16(domBlankRom, dbC, 0xD000); dbC += 2; // beq dbMerge（跳过 ldr r0, [sp, #8]）
    int dbSkippedLdr = dbC;
    PutU16(domBlankRom, dbC, 0x9802); dbC += 2; // ldr r0, [sp, #8]（绝不能被改写！）
    int dbMerge = dbC;
    domBlankRom[dbSkipBranch] = (byte)(((dbMerge - (dbSkipBranch + 4)) >> 1) & 0xFF);
    PutU16(domBlankRom, dbC, 0x7015); dbC += 2; // strb r5, [r2] (AA)
    PutU16(domBlankRom, dbC, 0x701F); dbC += 2; // strb r7, [r3] (55)
    PutU16(domBlankRom, dbC, 0x7016); dbC += 2; // strb r6, [r2] (B0)
    int dbStore = dbC;
    PutU16(domBlankRom, dbC, 0x7004); dbC += 2; // strb r4, [r0] (bank 0)
    // 补一条 ProgramByte 事务满足 Layer 2 无表模式 requireWriteOps
    PutU16(domBlankRom, dbC, 0x7015); dbC += 2;
    PutU16(domBlankRom, dbC, 0x701F); dbC += 2;
    PutU16(domBlankRom, dbC, 0x21A0); dbC += 2;
    PutU16(domBlankRom, dbC, 0x7011); dbC += 2;
    PutU16(domBlankRom, dbC, 0x7004); dbC += 2;
    // 补一条芯片擦除序列满足 requireWriteOps
    PutU16(domBlankRom, dbC, 0x7015); dbC += 2;
    PutU16(domBlankRom, dbC, 0x701F); dbC += 2;
    PutU16(domBlankRom, dbC, 0x2180); dbC += 2;
    PutU16(domBlankRom, dbC, 0x7011); dbC += 2;
    PutU16(domBlankRom, dbC, 0x7015); dbC += 2;
    PutU16(domBlankRom, dbC, 0x701F); dbC += 2;
    PutU16(domBlankRom, dbC, 0x2110); dbC += 2;
    PutU16(domBlankRom, dbC, 0x7011); dbC += 2;
    PutU16(domBlankRom, dbC, 0xBCF0); dbC += 2;
    PutU16(domBlankRom, dbC, 0xBC02); dbC += 2;
    PutU16(domBlankRom, dbC, 0x4708);
    PutU32(domBlankRom, dbP2a, 0x0E002AAAu);
    PutU32(domBlankRom, dbP55, 0x0E005555u);
    var dbPatched = patchSvc.TryApply(domBlankRom);
    Check(dbPatched.Patched, "支配性防线 A 合成样本应成功补丁。");
    Check(BinaryPrimitives.ReadUInt16LittleEndian(dbPatched.RomData.AsSpan(dbSkippedLdr)) == 0x9802,
        "分支跳过的 ldr r0, [sp, #8] 不得被改写为 ldr r0, =0x09000000。");
    ushort dbStoreAfter = BinaryPrimitives.ReadUInt16LittleEndian(dbPatched.RomData.AsSpan(dbStore));
    Check((dbStoreAfter & 0xF800) == 0x7000 && ((dbStoreAfter >> 3) & 7) is 2 or 3,
        $"支配性防线 A storePc 应改用支配它的 r2/r3，实际=0x{dbStoreAfter:X4}。");
    int dbRewrittenPool = ((dbStoreAfter >> 3) & 7) == 2 ? dbP55 : dbP2a;
    Check(BinaryPrimitives.ReadUInt32LittleEndian(dbPatched.RomData.AsSpan(dbRewrittenPool)) == 0x09000000u,
        "支配性防线 A 对应的常量池字应改写为 0x09000000。");

    // 5) 支配性防线 B：条件分支跳过第二次 SwitchBank 的全部命令加载直达 storePc（复现 Diablo read_save 的 bmi -> storePc）
    //    storePc 必须复用支配双路径的前置 rB0（r7 = 0x09000000），禁止改用被跳过的第二组 rCmd（r1）。
    var domReadRom = new byte[0x2000];
    int drFn = 0x1000, drP55 = 0x1080, drP2a = 0x1084;
    int drC = drFn;
    PutU16(domReadRom, drC, 0xB5F0); drC += 2; // push {r4-r7, lr}
    PutU16(domReadRom, drC, EncLdrPc(drC, 0, drP55)); drC += 2; // r0 = 0x0E005555
    PutU16(domReadRom, drC, 0x22AA); drC += 2; // movs r2, #0xAA
    PutU16(domReadRom, drC, 0x7002); drC += 2; // strb r2, [r0] (AA)
    PutU16(domReadRom, drC, EncLdrPc(drC, 2, drP2a)); drC += 2; // r2 = 0x0E002AAA
    PutU16(domReadRom, drC, 0x2355); drC += 2; // movs r3, #0x55
    PutU16(domReadRom, drC, 0x7013); drC += 2; // strb r3, [r2] (55)
    int drB0Def = drC;
    PutU16(domReadRom, drC, 0x27B0); drC += 2; // movs r7, #0xB0 -> 应改为 ldr r7, =0x09000000！
    PutU16(domReadRom, drC, 0x7007); drC += 2; // strb r7, [r0] (B0)
    PutU16(domReadRom, drC, 0x2007); drC += 2; // movs r0, #7
    PutU16(domReadRom, drC, 0x0643); drC += 2; // lsls r3, r0, #25 -> 0x0E000000
    PutU16(domReadRom, drC, 0x2200); drC += 2; // movs r2, #0
    PutU16(domReadRom, drC, 0x2900); drC += 2; // cmp r1, #0
    int drBmi = drC;
    PutU16(domReadRom, drC, 0xD400); drC += 2; // bmi drStore2（跳过第二组命令！）
    PutU16(domReadRom, drC, 0x7019); drC += 2; // strb r1, [r3] (切到 r1 bank)
    // 第二组 SwitchBank（被 bmi 跳过）
    PutU16(domReadRom, drC, EncLdrPc(drC, 0, drP55)); drC += 2; // r0 = 0x0E005555
    PutU16(domReadRom, drC, 0x24AA); drC += 2;
    PutU16(domReadRom, drC, 0x7004); drC += 2; // AA
    PutU16(domReadRom, drC, EncLdrPc(drC, 1, drP2a)); drC += 2; // r1 = 0x0E002AAA（被跳过，禁止用于 drStore2！）
    PutU16(domReadRom, drC, 0x2455); drC += 2;
    PutU16(domReadRom, drC, 0x700C); drC += 2; // 55
    PutU16(domReadRom, drC, 0x7007); drC += 2; // strb r7, [r0] (B0)
    int drStore2 = drC;
    domReadRom[drBmi] = (byte)(((drStore2 - (drBmi + 4)) >> 1) & 0xFF);
    PutU16(domReadRom, drC, 0x701A); drC += 2; // strb r2, [r3] -> 必须复用 r7 -> 0x703A！
    // 补 ProgramByte + ChipErase 满足无表模式 requireWriteOps
    PutU16(domReadRom, drC, EncLdrPc(drC, 0, drP55)); drC += 2;
    PutU16(domReadRom, drC, EncLdrPc(drC, 1, drP2a)); drC += 2;
    PutU16(domReadRom, drC, 0x24AA); drC += 2;
    PutU16(domReadRom, drC, 0x2555); drC += 2;
    PutU16(domReadRom, drC, 0x26A0); drC += 2;
    PutU16(domReadRom, drC, 0x7004); drC += 2;
    PutU16(domReadRom, drC, 0x700D); drC += 2;
    PutU16(domReadRom, drC, 0x7006); drC += 2;
    PutU16(domReadRom, drC, 0x701A); drC += 2;
    PutU16(domReadRom, drC, 0x7004); drC += 2;
    PutU16(domReadRom, drC, 0x700D); drC += 2;
    PutU16(domReadRom, drC, 0x2680); drC += 2;
    PutU16(domReadRom, drC, 0x7006); drC += 2;
    PutU16(domReadRom, drC, 0x7004); drC += 2;
    PutU16(domReadRom, drC, 0x700D); drC += 2;
    PutU16(domReadRom, drC, 0x2610); drC += 2;
    PutU16(domReadRom, drC, 0x7006); drC += 2;
    PutU16(domReadRom, drC, 0xBCF0); drC += 2;
    PutU16(domReadRom, drC, 0xBC02); drC += 2;
    PutU16(domReadRom, drC, 0x4708);
    PutU32(domReadRom, drP55, 0x0E005555u);
    PutU32(domReadRom, drP2a, 0x0E002AAAu);
    var drPatched = patchSvc.TryApply(domReadRom);
    Check(drPatched.Patched, "支配性防线 B 合成样本应成功补丁。");
    ushort drB0After = BinaryPrimitives.ReadUInt16LittleEndian(drPatched.RomData.AsSpan(drB0Def));
    Check((drB0After & 0xF800) == 0x4800 && ((drB0After >> 8) & 7) == 7,
        $"支配性防线 B 前置 movs r7, #0xB0 应改写为 ldr r7, [pc, #imm]，实际=0x{drB0After:X4}。");
    ushort drStore2After = BinaryPrimitives.ReadUInt16LittleEndian(drPatched.RomData.AsSpan(drStore2));
    Check(drStore2After == 0x703A,
        $"支配性防线 B storePc 应复用支配双路径的 r7 (0x703A)，实际=0x{drStore2After:X4}。");
    Check(BinaryPrimitives.ReadUInt32LittleEndian(drPatched.RomData.AsSpan(drP55)) == 0x09000000u,
        "支配性防线 B pool5555 应改写为 0x09000000。");
}

void CheckBurnLoggingParity()
{
    // 1) 双语 [log] 新键校验（zh_CN / en_US 同步且英文不含中文）
    var zhDoc = IniDocument.Load(Path.Combine(LanguageService.LanguagesDirectory, "zh_CN.ini"));
    var enDoc = IniDocument.Load(Path.Combine(LanguageService.LanguagesDirectory, "en_US.ini"));
    foreach (string key in new[]
             {
                 "rom_patches_applied",
                 "legacy_rom_erase_skipped",
                 "legacy_rom_program_begin",
                 "program_bank_progress",
                 "legacy_rom_program_time_only",
             })
    {
        string? zhVal = zhDoc.Get("log", key);
        string? enVal = enDoc.Get("log", key);
        Check(!string.IsNullOrWhiteSpace(zhVal) && !string.IsNullOrWhiteSpace(enVal),
            $"语言包缺失 [log] 键: {key}");
        Check(!enVal!.Any(ch => ch is >= '\u4e00' and <= '\u9fff'),
            $"en_US.ini [log] 键 {key} 不应包含中文: {enVal}");
    }
    foreach (string key in new[]
             {
                 "desk_write_speed_short",
                 "desk_summary_erase_time_speed",
                 "desk_summary_erase_time",
                 "desk_summary_write",
                 "desk_burn_speed_summary",
                 "gbc_rtc_cart_auto_detected",
             })
    {
        string? zhVal = zhDoc.Get("client", key);
        string? enVal = enDoc.Get("client", key);
        Check(!string.IsNullOrWhiteSpace(zhVal) && !string.IsNullOrWhiteSpace(enVal),
            $"语言包缺失 [client] 键: {key}");
        Check(!enVal!.Any(ch => ch is >= '\u4e00' and <= '\u9fff'),
            $"en_US.ini [client] 键 {key} 不应包含中文: {enVal}");
    }

    // 2) 通过独立离线 Form1 实例校验补丁日志 + 旧版单卡擦写过程日志
    var logs = new List<string>();
    var prevLang = LocalizedText.CurrentLanguage;
    LocalizedText.SetCurrent(LanguageService.Load("zh_CN"));
    try
    {
        using var logSession = new Form1
        {
            Confirm = _ => true,
            Log = msg => logs.Add(msg),
        };
        logSession.SelectProfile(Mode.BeggarWithBattery);

        // 2a) 合成含 FLASH1M_V103 的经典补丁 ROM（t_flash_setup_info_v2 128K），校验 ReadGame(prepare: true) 输出补丁日志
        var patchRom = new byte[0x8000];
        Asset("menu_NS.gba").AsSpan(0, 192).CopyTo(patchRom);
        GbaRomHeaderTitle.Write(patchRom, "LOG TEST");
        "FLASH1M_V103"u8.CopyTo(patchRom.AsSpan(0x4000));
        int t = 0x4020;
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 0), 0x08001001u);
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 4), 0x08001101u);
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 8), 0x08001201u);
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 12), 0x08001301u);
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 16), 0x08001401u);
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 20), 0x08004060u);
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 24), 0x20000u);
        BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(t + 28), 0x1000u);
        patchRom[t + 32] = 12;
        BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(t + 34), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(t + 40), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(t + 42), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(t + 44), 0x09C2);
        foreach (int fn in new[] { 0x1000, 0x1100, 0x1200, 0x1300 })
        {
            int p55 = fn + 0x40, p2a = fn + 0x44;
            int d1 = (p55 - ((fn + 4) & ~3)) >> 2;
            int d2 = (p2a - ((fn + 6) & ~3)) >> 2;
            BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(fn + 0), (ushort)(0x4B00 | d1));
            BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(fn + 2), (ushort)(0x4A00 | d2));
            BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(fn + 4), 0x4770);
            BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(p55), 0x0E005555u);
            BinaryPrimitives.WriteUInt32LittleEndian(patchRom.AsSpan(p2a), 0x0E002AAAu);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(patchRom.AsSpan(0x1400), 0x4770);
        string patchPath = FileAt("log_patch_test.gba");
        File.WriteAllBytes(patchPath, patchRom);
        logSession.Import([patchPath]);
        logSession.ReadGame(0, default, prepare: true);
        Check(logs.Any(l => l.Contains("已应用补丁", StringComparison.Ordinal) && l.Contains("FLASH1M_V103", StringComparison.Ordinal)),
            $"ReadGame(prepare: true) 应输出补丁应用日志，实际: [{string.Join(" | ", logs)}]");

        // 2b) 模拟旧版单卡写入（需擦除的非 FF 镜像）
        const int SectorSize = 0x20000;
        const int Capacity = 0x400000;
        byte[] nonEmptyImage = new byte[0x40000];
        Array.Fill(nonEmptyImage, (byte)0x5A);
        byte[] mockFlash = new byte[0x40000];
        Array.Fill(mockFlash, (byte)0x11);
        byte[] MockRead(uint addr, int len)
        {
            var buf = new byte[len];
            Array.Fill(buf, (byte)0xFF);
            if (addr < (uint)mockFlash.Length)
            {
                int copy = Math.Min(len, mockFlash.Length - (int)addr);
                mockFlash.AsSpan((int)addr, copy).CopyTo(buf);
            }
            return buf;
        }
        logs.Clear();
        logSession.BeginOperation();
        logSession.WriteLegacyGbaRomWithLogs(
            nonEmptyImage,
            "TEST_NON_FF",
            SectorSize,
            (addr, word) =>
            {
                if (word == 0x30)
                {
                    int byteAddr = (int)(addr << 1);
                    if (byteAddr >= 0 && byteAddr < mockFlash.Length)
                        Array.Fill(mockFlash, (byte)0xFF, byteAddr, Math.Min(SectorSize, mockFlash.Length - byteAddr));
                }
            },
            MockRead,
            (addr, data, _) => data.CopyTo(mockFlash, (int)addr),
            default,
            writeLayout: (Capacity, SectorSize, 64));
        Check(logs.Any(l => l.Contains("写入段 1/1: TEST_NON_FF", StringComparison.Ordinal)), "应输出段头日志。");
        Check(logs.Any(l => l.Contains("先擦后写，先擦除: TEST_NON_FF", StringComparison.Ordinal)), "应输出先擦后写日志。");
        Check(logs.Any(l => l.Contains("擦除 | TEST_NON_FF: 扇区", StringComparison.Ordinal)), "应输出擦除进度日志。");
        Check(logs.Any(l => l.Contains("开始写入: TEST_NON_FF", StringComparison.Ordinal)), "应输出开始写入日志。");
        Check(logs.Any(l => l.Contains("写入 | TEST_NON_FF: 扇区", StringComparison.Ordinal)), "应输出写入进度日志。");
        Check(logs.Any(l => l.Contains("ROM 擦除耗时", StringComparison.Ordinal)), "应输出擦除耗时汇总。");
        Check(logs.Any(l => l.Contains("ROM 写入耗时", StringComparison.Ordinal)), "应输出写入速度汇总。");

        // 2c) 模拟旧版单卡写入（首部全 FF 跳过擦除）
        Array.Fill(mockFlash, (byte)0xFF);
        logs.Clear();
        logSession.BeginOperation();
        logSession.WriteLegacyGbaRomWithLogs(
            nonEmptyImage,
            "TEST_BLANK",
            SectorSize,
            (_, _) => { },
            MockRead,
            (addr, data, _) => data.CopyTo(mockFlash, (int)addr),
            default,
            writeLayout: (Capacity, SectorSize, 64));
        Check(logs.Any(l => l.Contains("擦除跳过: TEST_BLANK", StringComparison.Ordinal)), "首部全 FF 时应输出擦除跳过日志。");
        Check(logs.Any(l => l.Contains("开始写入: TEST_BLANK", StringComparison.Ordinal)) &&
              logs.Any(l => l.Contains("写入 | TEST_BLANK: 扇区", StringComparison.Ordinal)) &&
              logs.Any(l => l.Contains("ROM 写入耗时", StringComparison.Ordinal)),
            "跳过擦除后仍应完整输出开始写入、写入进度与耗时汇总日志。");

        // 2d) 校验底部完成条采用纯写入速度而非 totalElapsed 分母，且汇总日志含擦除 + 写入（直接强类型调用，无反射）
        logs.Clear();
        logSession.BeginOperation();
        const long EightMiB = 8L * 1024 * 1024;
        logSession.CompleteGbaRomProgress(EightMiB, EightMiB, TimeSpan.FromSeconds(38.0), TimeSpan.FromSeconds(29.5));
        string expectedWriteStr = Form1.FormatThroughput(EightMiB / 29.5);
        string footerDetail = logSession.FormatBurnFooterRateDetail(TimeSpan.FromSeconds(72.5));
        Check(footerDetail == $"72.5s · 写入 {expectedWriteStr}",
            $"底部完成条应使用纯写入速度而非总耗时分母，实际: {footerDetail}，期望: 72.5s · 写入 {expectedWriteStr}");
        string? speedSummary = logSession.BuildPostOperationSpeedSummaryLog();
        Check(speedSummary is not null &&
              speedSummary.Contains("烧录汇总", StringComparison.Ordinal) &&
              speedSummary.Contains("擦除", StringComparison.Ordinal) &&
              speedSummary.Contains("写入", StringComparison.Ordinal) &&
              speedSummary.Contains(expectedWriteStr, StringComparison.Ordinal),
            $"重扫后汇总日志应同时包含擦除与纯写入速度，实际: {speedSummary ?? "<null>"}");

        // 2e) 仅擦除（无写入）时仍输出平均擦除速度，且底部不输出误导性字节写速
        logSession.BeginOperation();
        logSession.Metrics.RecordEraseDuration(TimeSpan.FromSeconds(10.0), 4L * 1024 * 1024);
        string eraseOnlyFooter = logSession.FormatBurnFooterRateDetail(TimeSpan.FromSeconds(10.0));
        Check(eraseOnlyFooter == "10.0s", $"仅擦除时底部不应显示写速，实际: {eraseOnlyFooter}");
        string? eraseOnlySummary = logSession.BuildPostOperationSpeedSummaryLog();
        Check(eraseOnlySummary is not null && eraseOnlySummary.Contains("平均擦除速度", StringComparison.Ordinal),
            $"仅擦除时汇总应保留平均擦除速度，实际: {eraseOnlySummary ?? "<null>"}");

        // 2f) 全 FF / 部分 FF 跳空 / <1ms 边界：纯写速按实际写入量计算，不按镜像大小虚高，不足 1ms 不伪造速度
        logs.Clear();
        logSession.BeginOperation();
        logSession.CompleteGbaRomProgress(EightMiB, 0, TimeSpan.FromSeconds(12.0), TimeSpan.FromSeconds(0.5));
        Check(logs.Any(l => l.Contains("全部扇区均为 FF", StringComparison.Ordinal)), "全 FF 镜像应输出跳过编程日志。");
        Check(logSession.FormatBurnFooterRateDetail(TimeSpan.FromSeconds(12.5)) == "12.5s", "全 FF 镜像底部不应显示写速。");
        string? blankEraseSummary = logSession.BuildPostOperationSpeedSummaryLog();
        Check(blankEraseSummary is not null && blankEraseSummary.Contains("擦除 12.0s", StringComparison.Ordinal),
            $"仅有 romEraseElapsed 无写速时汇总仍应包含擦除耗时，实际: {blankEraseSummary ?? "<null>"}");

        logs.Clear();
        logSession.BeginOperation();
        logSession.CompleteGbaRomProgress(EightMiB, 1L * 1024 * 1024, TimeSpan.Zero, TimeSpan.FromSeconds(4.0));
        string expectedPartialKiB = $"{1L * 1024 * 1024 / 4.0 / 1024.0:F3}";
        Check(logs.Any(l => l.Contains("纯写入速度", StringComparison.Ordinal) && l.Contains(expectedPartialKiB, StringComparison.Ordinal)),
            $"部分跳空镜像日志应按实际写入量报告纯写速({expectedPartialKiB} KiB/s)，实际: [{string.Join(" | ", logs)}]");

        logs.Clear();
        logSession.BeginOperation();
        logSession.CompleteGbaRomProgress(EightMiB, EightMiB, TimeSpan.Zero, TimeSpan.FromTicks(5000)); // 0.5ms
        Check(logSession.PureProgramBytesPerSecond == 0, "耗时不足 1ms 时不应伪造纯写速。");
        Check(logs.Any(l => l.Contains("ROM 写入耗时", StringComparison.Ordinal) && !l.Contains("KiB/s", StringComparison.Ordinal)),
            $"耗时不足 1ms 时日志不应输出 KiB/s，实际: [{string.Join(" | ", logs)}]");

        // 2g) TransferMetricsTracker 虚拟时钟回归：冷启动防护、双轨进度、completedUnits 断点、阶段切换/Abort 清窗、超 1h 格式、无写速不兜底
        long fakeNowMs = 0;
        var tracker = new TransferMetricsTracker(() => fakeNowMs, 1000);
        // 未调用 BeginOperation()：不应产生窗口假速度或抛出异常
        tracker.ReportTransferredBytes(65536);
        var idleSnap = tracker.CaptureSnapshot();
        Check(!idleSnap.IsRunning && idleSnap.InstantBytesPerSecond is null && idleSnap.OperationId == 0,
            "未调用 BeginOperation() 时不应计算滑动窗口速度。");

        // 首次操作：冷启动导出（Bytes-only，unitsDelta=0）
        long op1 = tracker.BeginOperation();
        Check(op1 == 1 && tracker.TransferredBytes == 0, "BeginOperation 应递增 OperationId 并清零字节。");
        tracker.BeginPhase(0, erasing: false, "Read ROM", totalBytes: 1000);
        tracker.Advance(250, 0);
        fakeNowMs = 500;
        tracker.ReportTransferredBytes(500_000);
        var readSnap = tracker.CaptureSnapshot();
        Check(Math.Abs((readSnap.Percent ?? -1) - 25.0) < 0.01 && readSnap.InstantBytesPerSecond is > 0,
            $"Bytes-only 阶段应精确显示 25% 且有瞬时速度，实际 Percent={readSnap.Percent}, Bps={readSnap.InstantBytesPerSecond}");

        // 切换非擦除阶段（Read -> Verify）：必须清空速度窗口避免串速
        tracker.BeginPhase(4, erasing: false, "Verify ROM", totalBytes: 0, completedUnits: 2);
        var verifySnap = tracker.CaptureSnapshot();
        Check(verifySnap.InstantBytesPerSecond is null && Math.Abs((verifySnap.Percent ?? -1) - 50.0) < 0.01,
            $"切换非擦除阶段应清窗并保留 completedUnits=2/4 (50%)，实际 Percent={verifySnap.Percent}, Bps={verifySnap.InstantBytesPerSecond}");

        // 窗口过期边界（1200ms）
        fakeNowMs = 1000;
        tracker.ReportTransferredBytes(100_000);
        fakeNowMs = 2201;
        Check(tracker.CaptureSnapshot().InstantBytesPerSecond is null, "超过 1200ms 无传输后瞬时速度应清空为 null。");

        // Complete 保留真实计数且返回 Percent == 100
        tracker.Complete("Done");
        var doneSnap = tracker.CaptureSnapshot();
        Check(doneSnap.IsCompleted && doneSnap.Percent == 100.0 && doneSnap.PhaseTotalUnits == 4 && doneSnap.PhaseCompletedUnits == 2,
            "Complete() 应返回 100% 且保留真实 PhaseTotalUnits/PhaseCompletedUnits，不伪造 1/1。");

        // Abort 清窗与阶段状态
        long op2 = tracker.BeginOperation();
        Check(op2 == 2 && tracker.RomProgrammedBytes == 0 && tracker.RomEraseElapsed == TimeSpan.Zero, "第二次 BeginOperation 应递增 ID 并清零残留。");
        tracker.BeginPhase(10, erasing: false, "Write", totalBytes: 1000);
        fakeNowMs = 2500;
        tracker.ReportTransferredBytes(200_000);
        tracker.Abort();
        var abortSnap = tracker.CaptureSnapshot();
        Check(!abortSnap.IsRunning && !abortSnap.IsCompleted && abortSnap.InstantBytesPerSecond is null && abortSnap.PhaseTotalUnits == 0,
            "Abort() 应清空运行态、阶段计数与速度窗口。");

        // 无写速时不拿 OperationBytes / totalElapsed 凑假写速；超 1h 时长不回绕
        logSession.BeginOperation();
        logSession.Metrics.ReportTransferredBytes(1024 * 1024);
        Check(logSession.FormatBurnFooterRateDetail(TimeSpan.FromSeconds(10.0)) == "10.0s",
            "无有效纯写速时底部完成条不应拿 OperationBytes / totalElapsed 凑假写速。");
        Check(TransferMetricsTracker.FormatElapsed(TimeSpan.FromSeconds(3665)) == "1:01:05",
            "FormatElapsed 超过 1 小时不应回绕。");
        Check(TransferMetricsTracker.FormatElapsed(TimeSpan.FromSeconds(125)) == "02:05",
            "FormatElapsed 1 小时内应为 mm:ss。");
        Check(TransferMetricsTracker.FormatThroughput(1048576.0) == "1.00 MiB/s" &&
              TransferMetricsTracker.FormatThroughput(512 * 1024.0) == "512.0 KiB/s",
            "FormatThroughput 单位切换应与两端统一。");

        // < 0.1 KiB/s 协议噪声应过滤为 null，避免 UI 闪现 0.0 KiB/s
        fakeNowMs = 0;
        tracker.BeginOperation();
        tracker.BeginPhase(4, erasing: false, "Write", totalBytes: 1000);
        fakeNowMs = 1000;
        tracker.ReportTransferredBytes(20); // 20 B/s
        Check(tracker.CaptureSnapshot().InstantBytesPerSecond is null, "极微弱协议噪声 (<0.1 KiB/s) 应返回 null 避免显示 0.0 KiB/s。");
    }
    finally
    {
        LocalizedText.SetCurrent(prevLang);
    }
}

sealed class FakeGbaGpioBus : IGbaGpioBus
{
    public byte Status { get; set; } = GbaRtcFooter.DefaultControl24Hour;
    public byte[] Time { get; } = [0x00, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00];
    public int ResetCount { get; private set; }
    private bool enabled;
    private ushort direction;
    private ushort data;
    private bool prevCs;
    private bool prevSck = true;
    private bool commandPhase = true;
    private int bitIndex;
    private byte shift;
    private byte activeCmd;
    private int dataIndex;

    public void WriteWord(uint byteAddress, ushort value)
    {
        if (byteAddress == 0xC8)
        {
            enabled = (value & 1) != 0;
            if (!enabled) { prevCs = false; commandPhase = true; bitIndex = 0; }
            return;
        }
        if (!enabled) return;
        if (byteAddress == 0xC6) { direction = value; return; }
        if (byteAddress != 0xC4) return;

        bool cs = (value & 4) != 0;
        bool sck = (value & 1) != 0;
        bool sioOut = (direction & 2) != 0;
        int bit = (value >> 1) & 1;

        if (!cs) { prevCs = false; prevSck = sck; commandPhase = true; bitIndex = 0; shift = 0; dataIndex = 0; return; }
        if (!prevCs) { prevCs = true; prevSck = sck; data = value; return; }

        if (!prevSck && sck) // SCK 上升沿采样/移位
        {
            if (commandPhase && sioOut)
            {
                shift = (byte)((shift << 1) | bit);
                if (++bitIndex == 8)
                {
                    activeCmd = shift;
                    shift = 0;
                    bitIndex = 0;
                    dataIndex = 0;
                    commandPhase = false;
                    if (activeCmd == 0x60) { ResetCount++; Status = 0; Array.Clear(Time); Time[1] = 0x01; Time[2] = 0x01; }
                }
            }
            else if (!commandPhase && sioOut)
            {
                shift = (byte)((shift >> 1) | (bit << 7));
                if (++bitIndex == 8)
                {
                    if (activeCmd == 0x62) Status = shift;
                    else if (activeCmd == 0x64 && dataIndex < 7) Time[dataIndex++] = shift;
                    shift = 0;
                    bitIndex = 0;
                }
            }
            else if (!commandPhase && !sioOut)
            {
                byte current = activeCmd == 0x63 ? Status : (activeCmd == 0x65 && dataIndex < 7 ? Time[dataIndex] : (byte)0);
                int outBit = (current >> bitIndex) & 1;
                data = (ushort)((value & ~2) | (outBit << 1));
                if (++bitIndex == 8) { bitIndex = 0; dataIndex++; }
            }
        }
        prevSck = sck;
    }

    public void ReadBytes(uint byteAddress, byte[] buffer)
    {
        if (!enabled)
        {
            for (int i = 0; i < buffer.Length; i++) buffer[i] = 0xAA;
            return;
        }
        buffer[0] = (byte)(data & 0xFF);
        for (int i = 1; i < buffer.Length; i++) buffer[i] = 0x00;
    }
}

sealed class FakeNonRtcGpioBus(bool sioHigh) : IGbaGpioBus
{
    private bool enabled;
    public void WriteWord(uint byteAddress, ushort value)
    {
        if (byteAddress == 0xC8) enabled = (value & 1) != 0;
    }
    public void ReadBytes(uint byteAddress, byte[] buffer)
    {
        byte fill = enabled ? (sioHigh ? (byte)0xFF : (byte)0x00) : (byte)0xAA;
        Array.Fill(buffer, fill);
    }
}

sealed class FakeOfficialGbaGyroBus(params ushort[] frames) : IGbaGpioBus
{
    public bool Enabled { get; private set; }
    public bool RumbleActive { get; private set; }
    public bool RumbleEverSet { get; private set; }
    public int FramesIssued { get; private set; }
    private int bitIndex;
    private ushort currentFrame;
    private bool prevReset;
    private bool prevClk = true;

    public void WriteWord(uint byteAddress, ushort value)
    {
        if (byteAddress == 0xC8) { Enabled = (value & 1) != 0; return; }
        if (!Enabled || byteAddress != 0xC4) return;
        bool reset = (value & 1) != 0;
        bool clk = (value & 2) != 0;
        bool rumble = (value & 8) != 0;
        RumbleActive = rumble;
        if (rumble) RumbleEverSet = true;
        if (prevReset && !reset && clk)
        {
            currentFrame = FramesIssued < frames.Length ? frames[FramesIssued] : frames[^1];
            FramesIssued++;
            bitIndex = 0;
        }
        else if (!prevClk && clk && bitIndex < 16)
        {
            bitIndex++;
        }
        prevReset = reset;
        prevClk = clk;
    }

    public void ReadBytes(uint byteAddress, byte[] buffer)
    {
        if (!Enabled) { Array.Fill(buffer, (byte)0xAA); return; }
        if (FramesIssued == 0) { Array.Fill(buffer, (byte)0x00); return; }
        int shift = Math.Clamp(16 - bitIndex, 0, 15);
        int bit = (currentFrame >> shift) & 1;
        Array.Fill(buffer, (byte)(bit << 2));
    }
}

sealed class FakeFloatingSramSensorBus : IGbaSramBus
{
    public void WriteByte(uint sramOffset, byte value) { }
    public byte ReadByte(uint sramOffset) => 0xFF;
}

sealed class FakeGbcMbc3Bus : IGbcMbc3Bus
{
    public Dictionary<byte, byte> Registers { get; } = new()
    {
        [0x08] = 0, [0x09] = 0, [0x0A] = 0, [0x0B] = 0, [0x0C] = 0,
    };
    public List<byte> SelectedRegisters { get; } = [];
    private byte selected;
    private bool ramEnabled;

    public void WriteByte(uint byteAddress, byte value)
    {
        if (byteAddress == 0x0000) ramEnabled = (value & 0x0F) == 0x0A;
        else if (byteAddress == 0x4000) { selected = value; SelectedRegisters.Add(value); }
        else if (byteAddress == 0xA000 && ramEnabled && selected is >= 0x08 and <= 0x0C) Registers[selected] = value;
    }

    public byte ReadByte(uint byteAddress) =>
        byteAddress == 0xA000 && ramEnabled && Registers.TryGetValue(selected, out byte v) ? v : (byte)0xFF;
}

sealed class FakeGbaSramSensorBus : IGbaSramBus
{
    public short LiveGyroRawZ { get; set; }
    public bool LiveGyroValid { get; set; }
    public ushort LiveX { get; set; }
    public ushort LiveY { get; set; }
    public bool LiveTiltReady { get; set; }
    public bool GyroLatchedFirst { get; private set; }
    public bool TiltSequenceMatched { get; private set; }

    private short latchedGyro;
    private bool latchedValid;
    private bool tiltKey;
    private ushort latchedX, latchedY;
    private bool latchedReady;
    private bool readAnyGyro;

    public void WriteByte(uint sramOffset, byte value)
    {
        if (sramOffset == 0x8000) { tiltKey = value == 0x55; latchedReady = false; }
        else if (sramOffset == 0x8100)
        {
            if (tiltKey && value == 0xAA)
            {
                latchedX = LiveX;
                latchedY = LiveY;
                latchedReady = LiveTiltReady;
                TiltSequenceMatched = true;
            }
            tiltKey = false;
        }
    }

    public byte ReadByte(uint sramOffset)
    {
        switch (sramOffset)
        {
            case 0x8600:
                if (!readAnyGyro) GyroLatchedFirst = true;
                readAnyGyro = true;
                latchedGyro = LiveGyroRawZ;
                latchedValid = LiveGyroValid;
                return (byte)(latchedGyro & 0xFF);
            case 0x8601:
                readAnyGyro = true;
                return (byte)((latchedGyro >> 8) & 0xFF);
            case 0x8602:
                readAnyGyro = true;
                return (byte)(latchedValid ? 1 : 0);
            case 0x8603:
                readAnyGyro = true;
                return GyroSample.ExpectedSignature;
            case 0x8200: return (byte)(latchedX & 0xFF);
            case 0x8300: return (byte)((latchedReady ? 0x80 : 0) | ((latchedX >> 8) & 0x0F));
            case 0x8400: return (byte)(latchedY & 0xFF);
            case 0x8500: return (byte)((latchedY >> 8) & 0x0F);
            default: return 0;
        }
    }
}

sealed class FakeCfd8MailboxBus(uint logicSlots) : ICfd8MailboxBus
{
    public bool WriteActivityMarked { get; private set; }
    public bool StoppedBeforeWrite { get; private set; }
    public bool DiagWindowOpen { get; private set; }
    public int UploadedCount { get; private set; }
    public int InjectOrderErrorAtWord { get; set; } = -1;
    public byte ForceResultCode { get; set; }

    private uint mailboxSeq;
    private uint lastMailbox;
    private uint lastAck;
    private uint lastToken;
    private uint lastResult;
    private uint lastCrc;
    private ulong storeMask;
    private readonly byte[] packet = new byte[64];
    private int expectedWord;

    public void MarkWriteActivity() => WriteActivityMarked = true;

    public void DelayMs(int milliseconds, CancellationToken cancellationToken)
        => cancellationToken.ThrowIfCancellationRequested();

    public void WriteRomWords(uint wordAddress, ReadOnlySpan<ushort> words)
    {
        if (wordAddress == CartridgeHapticsProtocol.DiagWindowWordAddress)
        {
            DiagWindowOpen = words.Length > 0 && words[0] == CartridgeHapticsProtocol.DiagExtendedKey;
            return;
        }
        DiagWindowOpen = false;
        if (wordAddress == CartridgeHapticsProtocol.PlayIdWordAddress && words.Length > 0 && words[0] == CartridgeHapticsProtocol.StopPlayKey)
        {
            if (UploadedCount == 0) StoppedBeforeWrite = true;
            return;
        }
        if (wordAddress == CartridgeHapticsProtocol.UploadBeginWordAddress && words.Length >= 2)
        {
            int idx = words[0] & 0x1F;
            ushort val = words[1];
            mailboxSeq++;
            lastMailbox = (mailboxSeq << 16) | ((uint)idx << 8) | 0x20u;
            if (idx == 0) expectedWord = 0;

            if (InjectOrderErrorAtWord == idx || idx != expectedWord)
            {
                expectedWord = 0;
                lastToken = 0;
                lastResult = 5;
                lastCrc = 0;
                return;
            }

            packet[idx * 2] = (byte)(val & 0xFF);
            packet[idx * 2 + 1] = (byte)(val >> 8);
            expectedWord++;
            lastAck = lastMailbox;

            if (expectedWord == 32)
            {
                expectedWord = 0;
                ProcessCompletePacket();
            }
        }
    }

    private void ProcessCompletePacket()
    {
        uint magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(0, 4));
        uint token = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4));
        byte op = packet[8];
        byte id = packet[9];
        uint reqCrc = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(56, 4));
        uint end = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(60, 4));
        uint calcCrc = HapticBankCodec.ComputeCrc32(packet.AsSpan(0, 56));
        bool valid = token != 0 && end == HapticBankCodec.CommitMagicEnd8 && reqCrc == calcCrc;

        lastToken = token;
        if (magic == HapticBankCodec.DebugMagicCfd9)
        {
            if (op == 6 && id == 5 && valid && logicSlots == 50)
            {
                lastResult = ((uint)op << 16) | ((uint)id << 8) | 1u;
                lastCrc = (uint)(storeMask >> 32);
            }
            else
            {
                lastResult = ((uint)op << 16) | ((uint)id << 8) | 2u;
                lastCrc = 0;
            }
            return;
        }

        UploadedCount++;
        if (ForceResultCode != 0)
        {
            lastResult = ((uint)op << 16) | ((uint)id << 8) | ForceResultCode;
            lastCrc = 0;
            return;
        }
        if (!valid || id < 1 || id > logicSlots)
        {
            lastResult = ((uint)op << 16) | ((uint)id << 8) | 2u;
            lastCrc = 0;
            return;
        }

        if (op == 2) storeMask &= ~(1UL << (id - 1));
        else storeMask |= 1UL << (id - 1);
        lastResult = ((uint)op << 16) | ((uint)id << 8) | 1u;
        lastCrc = calcCrc;
    }

    public void ReadRam(uint byteAddress, Span<byte> buffer)
    {
        buffer.Clear();
        if (!DiagWindowOpen || byteAddress != CartridgeHapticsProtocol.DiagRamByteAddress || buffer.Length < 40)
            return;
        buffer[0] = (byte)'C'; buffer[1] = (byte)'F'; buffer[2] = (byte)'D'; buffer[3] = (byte)'8';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(4, 4), 0x8000_0000u); // ready
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(8, 4), lastMailbox);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(12, 4), 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(16, 4), lastAck);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(20, 4), lastToken);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(24, 4), lastResult);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(28, 4), lastCrc);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(32, 4), (uint)(storeMask & 0xFFFF_FFFFu));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(36, 4), logicSlots);
    }
}

sealed class FakeGbaEepromBus : IGbaEepromBus
{
    private readonly byte[] mem4k = new byte[512];
    private readonly byte[] mem64k = new byte[8192];

    public void ReadBlocks(bool is64K, uint startBlock, Span<byte> destination)
    {
        var src = is64K ? mem64k : mem4k;
        src.AsSpan((int)(startBlock * 8), destination.Length).CopyTo(destination);
    }

    public void WriteBlocks(bool is64K, uint startBlock, ReadOnlySpan<byte> data)
    {
        var dst = is64K ? mem64k : mem4k;
        data.CopyTo(dst.AsSpan((int)(startBlock * 8), data.Length));
    }
}

sealed class FakeGbcMbc2Bus : IGbcMbc2Bus
{
    public bool RamEnabled { get; private set; }
    private readonly byte[] ram = new byte[512];

    public void WriteByte(uint address, byte value)
    {
        if (address < 0x4000 && (address & 0x0100) == 0)
            RamEnabled = (value & 0x0F) == 0x0A;
    }

    public void ReadBytes(uint address, Span<byte> destination)
    {
        if (!RamEnabled || address != 0xA000) { destination.Fill(0xFF); return; }
        for (int i = 0; i < destination.Length; i++)
            destination[i] = (byte)(0xF0 | (ram[i] & 0x0F)); // 模拟正版 MBC2 高 4 位浮空为 1
    }

    public void WriteBytes(uint address, ReadOnlySpan<byte> data)
    {
        if (!RamEnabled || address != 0xA000) return;
        for (int i = 0; i < data.Length; i++)
            ram[i] = (byte)(data[i] & 0x0F);
    }
}

sealed class FakeGbcMbc7EepromBus : IGbcMbc7EepromBus
{
    private readonly byte[] mem = new byte[512];

    public void ReadBytes(uint address, Span<byte> destination) =>
        mem.AsSpan((int)address, destination.Length).CopyTo(destination);

    public void WriteBytes(uint address, ReadOnlySpan<byte> data) =>
        data.CopyTo(mem.AsSpan((int)address, data.Length));
}

sealed class FakeCoverHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
{
    public List<string> RequestedUrls { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestedUrls.Add(request.RequestUri!.ToString());
        return Task.FromResult(handler(request));
    }
}

sealed class FakeGbcProbeBus(
    byte[] bank0,
    byte[] bank1,
    bool isMbc3Rtc,
    byte[]? rtcRegs = null,
    byte sramFill = 0x00,
    byte slot0dByte = 0xFF,
    bool nonMirrorSram = false) : IGbcMbc3Bus
{
    public int RomBank { get; private set; } = 1;
    public byte SelectedReg { get; private set; }
    public bool RamEnabled { get; private set; }
    public List<(uint Addr, byte Val)> Writes { get; } = [];
    private byte lastLatch;
    private readonly byte[] latched = rtcRegs is null ? new byte[5] : [.. rtcRegs];

    public void WriteByte(uint addr, byte value)
    {
        Writes.Add((addr, value));
        if (addr < 0x2000) RamEnabled = (value & 0x0F) == 0x0A;
        else if (addr < 0x4000) RomBank = isMbc3Rtc && value == 0 ? 1 : value;
        else if (addr < 0x6000) SelectedReg = value;
        else if (addr < 0x8000)
        {
            if (isMbc3Rtc && lastLatch == 0 && value == 1 && rtcRegs is not null)
                Array.Copy(rtcRegs, latched, 5);
            lastLatch = value;
        }
    }

    public byte ReadByte(uint addr)
    {
        if (addr < 0x4000) return bank0[addr % (uint)bank0.Length];
        if (addr < 0x8000) return (RomBank == 0 ? bank0 : bank1)[(addr - 0x4000) % (uint)bank1.Length];
        if (addr >= 0xA000 && addr < 0xC000)
        {
            if (!RamEnabled) return 0xFF;
            if (isMbc3Rtc)
            {
                if (SelectedReg is >= 0x08 and <= 0x0C) return latched[SelectedReg - 0x08];
                if (SelectedReg == 0x0D) return slot0dByte;
                return 0xFF;
            }
            if (SelectedReg == 0x0D) return slot0dByte;
            return nonMirrorSram ? (byte)(0x10 + (addr & 0x07)) : sramFill;
        }
        return 0xFF;
    }
}

sealed class FakeMenuHttpHandler(string releasesJson, IReadOnlyDictionary<string, byte[]> filesBySuffix) : System.Net.Http.HttpMessageHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string url = request.RequestUri?.ToString() ?? "";
        if (url.Contains("/releases?", StringComparison.Ordinal))
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(releasesJson, System.Text.Encoding.UTF8, "application/json"),
            });
        foreach (var (suffix, bytes) in filesBySuffix)
        {
            if (url.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.ByteArrayContent(bytes),
                });
        }
        return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }
}
