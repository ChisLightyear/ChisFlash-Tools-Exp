using System.Buffers.Binary;
using System.Reflection;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using SkiaSharp;
using Bitmap = ChisFlash.Rendering.MenuBitmap;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class MenuResourcesChecks
{
    private static readonly FieldInfo ScanField =
        typeof(Form1).GetField("currentScanResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo LastPortField =
        typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo LoadInstalledMethod =
        typeof(Form1).GetMethod("LoadInstalled", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo PrepareGbaCoverEditsMethod =
        typeof(Form1).GetMethod("PrepareGbaCoverEdits", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static WaterCartScanResult MakeGbaScan(bool universal = false, bool withBg = false, bool writeProtected = false)
    {
        var scan = new WaterCartScanResult
        {
            NorId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
            RawNorIdHex = "01 7E 22 22 22 01 22",
            ChipName = "S29GL256",
            IsChipRecognized = true,
            IsUniversalGbaMenuDetected = universal,
            IsWriteProtected = writeProtected,
            CapacitySummary = "32 MiB",
            Geometry = new NorGeometryInfo
            {
                DeviceSizeBytes = 32 << 20,
                SectorSizeBytes = 128 * 1024,
                BufferWriteBytes = 64,
                IsCfiWindowBlank = false,
            },
            MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Status = new MenuFlashStatusInfo { SectorSize = 0x20000, StatusAddress = 0x100000 },
            },
        };
        scan.Games.Add(new DetectedNorGameInfo { IsMenu = true, StartBucket = 0, EndBucket = 0, Title = "CUSTOM LK" });
        if (withBg)
        {
            scan.MenuBackgroundBitmapData = new byte[240 * 160];
            scan.MenuBackgroundPaletteData = new byte[512];
            scan.MenuBackgroundPaletteData[0] = 0x1F; // red RGB555
        }
        return scan;
    }

    private static WaterCartScanResult MakeGbcScan(string menuHeaderTitle = "MORI ORIG", bool writeProtected = false)
    {
        var scan = new WaterCartScanResult
        {
            NorId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
            GbcFlashId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
            RawNorIdHex = "01 7E 22 22 22 01 22",
            ChipName = "S29GL256",
            IsChipRecognized = true,
            IsBeggarMaxGbcMode = true,
            HasBeggarMaxDirectoryHeaders = true,
            IsWriteProtected = writeProtected,
            GameBoyMenuHeaderTitle = menuHeaderTitle,
            GameBoyMenuTitleCapacity = 16,
            CapacitySummary = "32 MiB",
            Geometry = new NorGeometryInfo
            {
                DeviceSizeBytes = 32 << 20,
                SectorSizeBytes = 128 * 1024,
                BufferWriteBytes = 64,
                IsCfiWindowBlank = false,
            },
        };
        var gameHeader = new DetectedNorGameInfo { IsMenu = false, StartBucket = 0, EndBucket = 0, Title = "POKEMON RED" };
        scan.Games.Add(gameHeader);
        scan.Entries.Add(new WaterCartEntry
        {
            HeaderGame = gameHeader,
            DirectoryTitleOverride = "RED VERSION",
            AllocatedSizeBytesOverride = 1 << 20,
            RomOffsetBankOverride = 0x40,
            RomBankCountOverride = 64,
            HasBatteryOverride = true,
            RamBankCountOverride = 4,
            UsesSharedSaveOverride = true,
            SourceTextOverride = "GBC",
        });
        return scan;
    }

    private static WaterCartScanResult MakeGbaCoverScanWithSharedSlot(int gameCount = 2, bool shareFirstTwo = true)
    {
        var scan = MakeGbaScan(universal: true, withBg: false);
        var items = new List<MenuItemConfigInfo>(gameCount);
        for (int i = 0; i < gameCount; i++)
        {
            var mi = new MenuItemConfigInfo
            {
                Index = i,
                Title = $"GAME{i + 1}",
                TitleLength = (byte)$"GAME{i + 1}".Length,
                RomOffsetBlocks = (ushort)((i + 1) << 3),
                RomSizeBlocks = 8,
                CoverFlags = 0x05, // bit0=hasCover + bit2 保留测试
                CoverIndex = (byte)(shareFirstTwo && i == 1 ? 0 : i),
            };
            items.Add(mi);
            var g = new DetectedNorGameInfo { IsMenu = false, StartBucket = i + 1, EndBucket = i + 1, Title = mi.Title, GameCode = $"AG{i:00}" };
            scan.Games.Add(g);
            scan.Entries.Add(new WaterCartEntry
            {
                HeaderGame = g,
                MenuItem = mi,
                AllocatedSizeBytesOverride = 4 << 20,
            });
        }
        scan.MenuConfig.Items = items;
        var dummySources = new List<GbaMenuCoverSource>();
        int slotCount = Math.Max(1, items.Max(x => x.CoverIndex) + 1);
        try
        {
            for (int s = 0; s < slotCount; s++)
            {
                var bmp = new Bitmap(GbaMenuCoverPackBuilder.CoverWidth, GbaMenuCoverPackBuilder.CoverHeight);
                dummySources.Add(new GbaMenuCoverSource($"GC{s:00}", bmp));
            }
            var pack = GbaMenuCoverPackBuilder.Build(dummySources.ToArray());
            const int packOffset = 0x010000;
            const int trailerOffset = 0x0AFFF0;
            const int packSize = trailerOffset - packOffset;
            var menuArea = new byte[trailerOffset + 16];
            Buffer.BlockCopy(pack.PackData, 0, menuArea, packOffset, pack.PackData.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(menuArea.AsSpan(trailerOffset, 4), 0x54564347u); // GCVT
            BinaryPrimitives.WriteUInt16LittleEndian(menuArea.AsSpan(trailerOffset + 4, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(menuArea.AsSpan(trailerOffset + 6, 2), 16);
            BinaryPrimitives.WriteUInt32LittleEndian(menuArea.AsSpan(trailerOffset + 8, 4), packOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(menuArea.AsSpan(trailerOffset + 12, 4), packSize);
            scan.GbaMenuFirstScreenPreview = GbaMenuFirstScreenPreviewCodec.Decode(menuArea, items);
        }
        finally
        {
            foreach (var src in dummySources) src.Image.Dispose();
        }
        return scan;
    }

    private static void Bind(Form1 s, Mode profile, WaterCartScanResult scan, ProgrammerModule module, bool gb = false, string portName = "COM10")
    {
        s.SelectDevice(new DeviceChoice(portName, "B4-HW", module, "B4"));
        if (gb != s.IsGb) s.SetMode(gb);
        s.SelectProfile(profile);
        ScanField.SetValue(s, scan);
        LastPortField.SetValue(s, portName);
        LoadInstalledMethod.Invoke(s, [scan]);
    }

    private static byte[] MakeValidGbaRom(string title = "B4TEST", string code = "AB4E")
    {
        byte[] rom = new byte[0x10000];
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "lk_multimenu.gba")).AsSpan(0, 0xC0).CopyTo(rom);
        System.Text.Encoding.ASCII.GetBytes(title.PadRight(12)[..12]).CopyTo(rom, 0xA0);
        System.Text.Encoding.ASCII.GetBytes(code.PadRight(4)[..4]).CopyTo(rom, 0xAC);
        byte sum = 0;
        for (int i = 0xA0; i <= 0xBC; i++) sum += rom[i];
        rom[0xBD] = unchecked((byte)(0 - sum - 0x19));
        return rom;
    }

    private static string MakePng(string path, int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(w, h);
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    public static void Run(Action<bool, string> check, string tempDir)
    {
        string cfgPath = AppConfigService.ConfigPath;
        bool hadCfg = File.Exists(cfgPath);
        byte[]? cfgBackup = hadCfg ? File.ReadAllBytes(cfgPath) : null;
        try
        {
            // M14: 真实自定义 LK 草稿 + 已安装无背景拦截 + 本地准备失败不丢扫描
            using (var s = new Form1 { Confirm = _ => true })
            {
                string customLkPath = Path.Combine(tempDir, "my_custom_lk.gba");
                byte[] customLkBytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "lk_multimenu.gba"));
                GbaRomHeaderTitle.Write(customLkBytes, "MYCUSTOMLK");
                File.WriteAllBytes(customLkPath, customLkBytes);
                s.SelectProfile(Mode.BeggarFram);
                s.ChooseMenu(3, customLkPath);
                check(s.CanReplaceLkBackground(out bool draftInPlace, out _) && !draftInPlace && s.CanExportCurrentLkBackground(),
                    "M14: 真实自定义 LK 草稿应允许导出与替换背景。");
                using (var decodedDraft = SKBitmap.Decode(s.ExportLkBackgroundPng()))
                {
                    check(decodedDraft is { Width: 240, Height: 160 },
                        "M14: 自定义 LK 草稿导出的背景 PNG 尺寸必须为 240×160。");
                }

                // 已安装 LK 缺少已定位背景数据时必须同时禁止导出与替换 (P2-01)
                var lkNoBg = MakeGbaScan(universal: false, withBg: false);
                Bind(s, Mode.BeggarFram, lkNoBg, ProgrammerModules.Beggar);
                check(!s.CanUpdateInstalledLkBackground(out _) && !s.CanExportCurrentLkBackground(),
                    "M14(P2-01): 已安装 LK 未定位到背景数据时必须同时禁用导出与原位替换。");

                var lkScan = MakeGbaScan(universal: false, withBg: true);
                Bind(s, Mode.BeggarFram, lkScan, ProgrammerModules.Beggar);
                check(s.CanReplaceLkBackground(out bool inPlace, out _) && inPlace,
                    "M14: 自定义卡内 LK 菜单应允许原位替换背景。");
                check(s.CanExportCurrentLkBackground(),
                    "M14: 卡内 LK 具备有效背景数据时应允许导出 PNG。");
                byte[] bgPng = s.ExportLkBackgroundPng();
                using (var decoded = SKBitmap.Decode(bgPng))
                {
                    check(decoded is { Width: 240, Height: 160 },
                        "M14: 导出的 LK 背景 PNG 尺寸必须为 240×160。");
                }

                // 本地图片文件不存在时失败不得丢弃 session.Scan (P2-02)
                bool bgThrew = false;
                try { s.UpdateInstalledLkBackground(Path.Combine(tempDir, "missing_bg.png"), CancellationToken.None); }
                catch { bgThrew = true; }
                check(bgThrew && s.Scan is not null,
                    "M14(P2-02): 本地背景编码失败不得调用 InvalidateAfterFailedWrite 丢弃扫描状态。");

                // 封面菜单必须拒绝 LK 背景编辑
                var nsScan = MakeGbaScan(universal: true, withBg: false);
                Bind(s, Mode.WaterLinkSram, nsScan, ProgrammerModules.WaterLink);
                check(!s.CanReplaceLkBackground(out _, out _) && !s.CanExportCurrentLkBackground(),
                    "M14: 封面菜单 (NS) 必须禁用 LK 背景替换与导出。");
            }

            // M15: 菜单 ROM 头标题编辑（GBA + GBC GameBoyMenuHeaderTitle + 混合修改 + 写保护 + 清理）
            using (var s = new Form1 { Confirm = _ => true })
            {
                var lkScan = MakeGbaScan(universal: false, withBg: false);
                Bind(s, Mode.BeggarFram, lkScan, ProgrammerModules.Beggar);
                check(s.CanEditMenuHeaderTitle(out int maxLen, out _, out _) && maxLen == 12,
                    "M15: GBA 合卡菜单应允许编辑 12 字节 ROM 头标题。");
                s.EditMenuHeaderTitle("my menu");
                check(s.HasPendingMenuHeaderTitleDraft() && s.HasInstalledMenuTitleOnlyChange() &&
                      s.GetCurrentMenuHeaderTitleDisplay() == "MY MENU",
                    "M15: 修改卡内菜单头标题后应标记待写入并触发仅标题写入路径。");
                var pre = s.PrepareBurnPreflight();
                check(pre.CanProceed && pre.ConfirmMessage.Contains("MY MENU"),
                    "M15: 仅改菜单头标题确认文案必须包含目标标题 MY MENU。");

                // 菜单行状态与 Header 列同步
                var menuRow = s.Rows().First(r => r.Index == -1);
                check(menuRow.Header == "MY MENU" && (menuRow.State.Contains("待") || menuRow.State.Contains("Pending")),
                    "M15: 菜单行必须展示待写入状态与新 ROM 头标题。");

                // P2-03: 选择新菜单后撤销，旧菜单头标题草稿不得复活
                s.ChooseMenu(0);
                s.Remove(-1);
                check(!s.HasPendingMenuHeaderTitleDraft() && !s.Changed,
                    "M15(P2-03): 更换菜单后再撤回不得复活旧菜单头标题草稿。");

                // 写保护拦截 (P2-05)
                var wpScan = MakeGbaScan(universal: false, withBg: false, writeProtected: true);
                Bind(s, Mode.BeggarFram, wpScan, ProgrammerModules.Beggar);
                check(!s.CanEditMenuHeaderTitle(out _, out _, out _),
                    "M15(P2-05): 写保护卡必须禁止编辑菜单 ROM 头标题。");

                // 超长或非 ASCII 应抛异常
                Bind(s, Mode.BeggarFram, lkScan, ProgrammerModules.Beggar);
                bool threw = false;
                try { s.EditMenuHeaderTitle("中文标题123456789"); }
                catch (InvalidDataException) { threw = true; }
                check(threw, "M15: 菜单 ROM 头标题必须拒绝非 ASCII / 超长输入。");

                // 草稿菜单直接写入头部
                s.ChooseMenu(0);
                s.EditMenuHeaderTitle("DRAFT1");
                check(s.GetCurrentMenuHeaderTitleDisplay() == "DRAFT1",
                    "M15: 草稿 GBA 菜单修改头标题后应直接更新草稿头。");
            }

            // M15 (GBC): GameBoyMenuHeaderTitle + 存档分配混合排除 + 英文重建提示排除 + 空菜单导出/预览
            using (var s = new Form1 { Confirm = _ => true })
            {
                var gbcScan = MakeGbcScan("MORI ORIG");
                Bind(s, Mode.BeggarMaxSram, gbcScan, ProgrammerModules.Beggar, gb: true);
                check(s.CanEditMenuHeaderTitle(out int gbMax, out string gbCur, out _) &&
                      gbMax == 16 && gbCur == "MORI ORIG",
                    $"M15(P1-06): GBC 已安装菜单必须读取 GameBoyMenuHeaderTitle。actual={gbCur}");
                s.EditMenuHeaderTitle("NEW GBC");
                check(s.HasInstalledMenuTitleOnlyChange(),
                    "M15(P1-06): 仅改 GBC 菜单头标题应走标题专用写入路径。");

                // P2-05: 英文模式下仅改菜单头标题不得弹出重写英文菜单提示
                s.SetGbcPreviewLanguage(0); // 先切草稿会置 gbcFreeMenuDraft，重置为已安装英文偏好再测
                AppConfigService.SaveGbcMenuLanguage("en");
                var gbcEnScan = MakeGbcScan("MORI EN");
                Bind(s, Mode.BeggarMaxSram, gbcEnScan, ProgrammerModules.Beggar, gb: true);
                s.EditMenuHeaderTitle("MORI EN2");
                var gbcEnPre = s.PrepareBurnPreflight();
                check(gbcEnPre.CanProceed && !gbcEnPre.RequiresGbcEnglishMenuConfirm,
                    "M15(P2-05): 仅改已安装 GBC 菜单头标题时不得误弹重写英文菜单确认。");

                // P1-05: 叠加存档分配修改后必须退出仅标题路径
                var curOpts = s.Options(0);
                s.Edit(0, "RED VERSION", curOpts with { Dedicated = true });
                check(!s.HasInstalledMenuTitleOnlyChange(),
                    "M15(P1-05): 叠加 GBC 存档分配修改后必须退出仅标题写入路径。");

                // P2-04: GBC 空菜单导出与模拟预览必须包含菜单头标题草稿
                s.Clear();
                s.ChooseMenu(0);
                s.EditMenuHeaderTitle("EMPTYHDR");
                string emptyExport = Path.Combine(tempDir, "b4_empty_gbc.gbc");
                s.ExportImage(emptyExport, CancellationToken.None);
                byte[] emptyBytes = File.ReadAllBytes(emptyExport);
                check(GbaMultiMenuBuilder.Services.GameBoyRomHeaderService.ReadFixedSlotRomTitle(emptyBytes) == "EMPTYHDR",
                    "M15(P2-04): GBC 空菜单导出镜像必须写入菜单头标题 EMPTYHDR。");
                var previewImg = s.BuildPreviewCartridgeImage(0, false, CancellationToken.None);
                check(GbaMultiMenuBuilder.Services.GameBoyRomHeaderService.ReadFixedSlotRomTitle(previewImg.RomBytes) == "EMPTYHDR",
                    "M15(P2-04): GBC 模拟预览镜像必须写入菜单头标题 EMPTYHDR。");

                // P2-03: 切换设备必须清理旧扫描标题草稿
                s.SelectDevice(new DeviceChoice("COM11", "B4-HW2", ProgrammerModules.Beggar, "B4-2"));
                check(!s.HasPendingMenuHeaderTitleDraft(),
                    "M15(P2-03): 切换设备必须清理旧扫描的菜单头标题草稿。");
            }

            // M16: GBC 英文标题 16 字符 ASCII 归一化 + P1-07 已安装英文目录标题保留
            check(Form1.NormalizeWorkspaceMenuTitle("  Pokémon Red Very Long Title!  ", "FALLBACK", useGbcEnglishTitle: true) == "Pok?mon Red Very",
                "M16: GBC 英文标题必须截断至 16 字符并将非 ASCII 替换为 '?'。");
            check(Form1.NormalizeWorkspaceMenuTitle("   ", "KEEPME", useGbcEnglishTitle: true) == "KEEPME",
                "M16: 空白标题必须回退到原标题。");

            using (var s = new Form1 { Confirm = _ => true })
            {
                var gbcEnScan = MakeGbcScan("MORI EN");
                Bind(s, Mode.BeggarMaxSram, gbcEnScan, ProgrammerModules.Beggar, gb: true);
                s.SetGbcPreviewLanguage(0); // English
                check(s.Rows().First(r => r.Index == 0).Title == "RED VERSION",
                    "M16(P1-07): 已安装英文目录标题 RED VERSION 不得被 ROM 头标题 POKEMON RED 覆盖。");

                // 中文目录在英文模式下应回退到 ROM 头标题
                gbcEnScan.Entries[0].DirectoryTitleOverride = "口袋妖怪红";
                check(s.Rows().First(r => r.Index == 0).Title == "POKEMON RED",
                    "M16(P1-07): 已安装中文目录在英文模式下应回退到 ROM 头标题 POKEMON RED。");

                byte[] gbRom = new byte[0x8000];
                File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_en.gb")).AsSpan(0, 0x150).CopyTo(gbRom);
                gbRom[0x147] = 0x1B; gbRom[0x148] = 0x00; gbRom[0x149] = 0x02;
                string gbPath = Path.Combine(tempDir, "b4_gbc_title.gbc");
                File.WriteAllBytes(gbPath, gbRom);
                s.Clear();
                s.ChooseMenu(0); // English
                s.Import([gbPath]);
                s.Edit(0, "Éclair Quest 123456789", null);
                string savedTitle = s.Rows().First(r => r.Index == 0).Title;
                check(savedTitle == "?clair Quest 123",
                    $"M16: Edit() 在 GBC 英文菜单下必须归一化标题。actual={savedTitle}");
            }

            // M17 / M18: 封面 PNG 导出、单项撤销、差异快照、PrepareGbaCoverEdits 共享槽与标志位保护
            using (var s = new Form1 { Confirm = _ => true })
            {
                string romPath = Path.Combine(tempDir, "b4_cov.gba");
                string covPath = MakePng(Path.Combine(tempDir, "b4_cov.png"), 56, 56, SKColors.CornflowerBlue);
                File.WriteAllBytes(romPath, MakeValidGbaRom("COVGAME", "ACVE"));
                s.SelectProfile(Mode.BeggarFram);
                s.ChooseMenu(0); // NS menu
                s.Import([romPath]);
                s.SetCover(0, covPath);
                byte[]? exported = s.ExportCoverPng(0);
                check(exported is { Length: > 0 }, "M17: 已设置封面后 ExportCoverPng 必须返回 PNG 字节。");
                s.RevertCover(0);
                check(s.GetCurrentCoverFilePath(0) is null && !s.IsCoverCleared(0),
                    "M17: RevertCover 必须撤销单项封面修改。");
                check(!s.CanCommitCoversInPlace(out _),
                    "M18: 存在待写入草稿时必须禁止原位写入封面。");
            }

            // P1-01/02/03/04 + P2-02/07: 已安装封面扫描测试（独立会话避免前段草稿污染）
            using (var s2 = new Form1 { Confirm = _ => true })
            {
                var covScan = MakeGbaCoverScanWithSharedSlot(2, shareFirstTwo: true);
                check(covScan.GbaMenuFirstScreenPreview.IsDetected,
                    "M18: 测试夹具必须生成有效的 GCVT/GCOV 封面预览元数据。");
                Bind(s2, Mode.WaterLinkSram, covScan, ProgrammerModules.WaterLink);
                s2.SetCover(0, null); // 清除游戏 0 封面
                check(s2.HasOriginalInstalledCartCover(0) && !s2.HasInstalledCartCover(0),
                    "M17(P2-07): 清除已安装封面后 HasOriginalInstalledCartCover 仍应为 true。");
                s2.Edit(1, "RENAMED2", null);
                var snap = s2.BuildPendingCoverAndTitleCommitEntries();
                check(snap[0].CoverChanged && snap[0].CoverCleared && !snap[0].TitleChanged &&
                      !snap[1].CoverChanged && snap[1].TitleChanged && snap[1].Title == "RENAMED2",
                    "M18(P1-02/04): BuildPendingCoverAndTitleCommitEntries 必须准确捕获既有封面与标题草稿。");

                // 本地无效封面路径失败不得丢弃 session.Scan (P2-02)
                bool covThrew = false;
                try
                {
                    s2.CommitCoversAndTitlesInPlace(
                        [new CoverCommitEntry(0, "GAME1", Path.Combine(tempDir, "no_cover.png"), false, true, false)],
                        CancellationToken.None);
                }
                catch { covThrew = true; }
                check(covThrew && s2.Scan is not null,
                    "M18(P2-02): 本地封面文件缺失抛错时不得丢弃 session.Scan。");

                // P1-03: 存在菜单头标题草稿时撤销封面后 Changed 仍须为 true
                s2.EditMenuHeaderTitle("KEEPHEADER");
                s2.RevertCover(0);
                check(s2.Changed && s2.HasPendingMenuHeaderTitleDraft(),
                    "M18(P1-03): 撤销封面时不得清除菜单头标题草稿的 Changed 状态。");

                // P1-01: PrepareGbaCoverEdits 保留共享槽（未编辑的 game1 留槽 0，编辑的 game0 分离到槽 1）与 CoverFlags 其他位
                using var replBmp = new Bitmap(GbaMenuCoverPackBuilder.CoverWidth, GbaMenuCoverPackBuilder.CoverHeight);
                var res = ((List<MenuItemConfigInfo> Items, byte[]? Pack))PrepareGbaCoverEditsMethod.Invoke(null,
                [
                    covScan,
                    covScan.MenuConfig.Items,
                    new Bitmap?[] { replBmp, null },
                    new bool[] { true, false },
                    new Dictionary<int, string> { [1] = "AG00", [2] = "AG01" },
                ])!;
                check(res.Pack is { Length: > 0 } &&
                      res.Items[0].CoverIndex == 1 && res.Items[1].CoverIndex == 0 &&
                      (res.Items[0].CoverFlags & 0x04) != 0 && (res.Items[1].CoverFlags & 0x04) != 0,
                    $"M18(P1-01): PrepareGbaCoverEdits 必须保留未编辑的共享槽并保留 CoverFlags 其他位。actual=({res.Items[0].CoverIndex},{res.Items[1].CoverIndex})");

                // P1-01: 63 槽满时必须抛异常而不是清空后续封面
                var fullScan = MakeGbaCoverScanWithSharedSlot(63, shareFirstTwo: false);
                fullScan.MenuConfig.Items.Add(new MenuItemConfigInfo
                {
                    Index = 63, Title = "EXTRA", TitleLength = 5, RomOffsetBlocks = 64 << 3, RomSizeBlocks = 8,
                    CoverFlags = 0, CoverIndex = 0xFF,
                });
                bool fullThrew = false;
                try
                {
                    var imgArr = new Bitmap?[64];
                    var chgArr = new bool[64];
                    imgArr[63] = replBmp;
                    chgArr[63] = true;
                    PrepareGbaCoverEditsMethod.Invoke(null,
                    [
                        fullScan,
                        fullScan.MenuConfig.Items,
                        imgArr,
                        chgArr,
                        new Dictionary<int, string>(),
                    ]);
                }
                catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException)
                {
                    fullThrew = true;
                }
                check(fullThrew, "M18(P1-01): 63 槽已满时新增封面必须明确抛错，不得静默清空已有封面。");
            }

            // M19: 字体批量导入（真实 TTF / 合法 BDF / 伪造 TTF 拒绝 / 异步覆盖确认）
            using (var s = new Form1 { Confirm = _ => true })
            {
                string fontDir = Path.Combine(tempDir, "b4_fonts");
                string? realWinFont = Directory.Exists(@"C:\Windows\Fonts")
                    ? (File.Exists(@"C:\Windows\Fonts\ariblk.ttf")
                        ? @"C:\Windows\Fonts\ariblk.ttf"
                        : Directory.EnumerateFiles(@"C:\Windows\Fonts", "*.ttf").FirstOrDefault())
                    : null;
                string srcBdf = Path.Combine(tempDir, "mini.bdf");
                File.WriteAllText(srcBdf, "STARTFONT 2.1\nFONT mini\nCHARS 0\nENDFONT\n");
                string srcFakeTtf = Path.Combine(tempDir, "fake.ttf");
                File.WriteAllBytes(srcFakeTtf, [1, 2, 3, 4]);
                string srcBadExt = Path.Combine(tempDir, "bad.txt");
                File.WriteAllBytes(srcBadExt, [9, 9]);

                var inputs = new List<string> { srcBdf, srcFakeTtf, srcBadExt };
                int expectedOk = 1;
                if (realWinFont is not null)
                {
                    string srcTtf = Path.Combine(tempDir, "real_test.ttf");
                    File.Copy(realWinFont, srcTtf, overwrite: true);
                    inputs.Insert(0, srcTtf);
                    expectedOk = 2;
                }

                var r1 = Task.Run(() => s.ImportGbcFontsAsync(inputs, async _ => { await Task.Yield(); return false; }, fontDir))
                    .GetAwaiter().GetResult();
                check(r1.ImportedNames.Count == expectedOk && r1.Failed.Count == 2,
                    $"M19(P1-08/P2-08): 真实字体导入应成功 {expectedOk} 个并拒绝伪造 TTF 与非法扩展名。actual=({r1.ImportedNames.Count},{r1.Failed.Count})");

                // 异步同名拒绝覆盖保留原文件
                string origBdf = File.ReadAllText(Path.Combine(fontDir, "mini.bdf"));
                File.WriteAllText(srcBdf, "STARTFONT 2.1\nFONT updated\nCHARS 0\nENDFONT\n");
                var r2 = Task.Run(() => s.ImportGbcFontsAsync([srcBdf], async _ => { await Task.Yield(); return false; }, fontDir))
                    .GetAwaiter().GetResult();
                check(r2.ImportedNames.Count == 0 && r2.SkippedCount == 1 &&
                      File.ReadAllText(Path.Combine(fontDir, "mini.bdf")) == origBdf,
                    "M19: 异步同名拒绝覆盖时必须保留原字体文件。");

                // 异步同名允许覆盖并原子替换
                var r3 = Task.Run(() => s.ImportGbcFontsAsync([srcBdf], async _ => { await Task.Yield(); return true; }, fontDir))
                    .GetAwaiter().GetResult();
                check(r3.ImportedNames.Count == 1 &&
                      File.ReadAllText(Path.Combine(fontDir, "mini.bdf")).Contains("FONT updated"),
                    "M19: 异步同名允许覆盖时必须原子替换原字体文件。");
            }

            // M20: SetGbcPreviewLanguage 保留标题草稿 + SetGbcPreviewFont 标记中文菜单待写入
            using (var s = new Form1 { Confirm = _ => true })
            {
                var gbcScan = MakeGbcScan("MORI KEEP");
                Bind(s, Mode.BeggarMaxSram, gbcScan, ProgrammerModules.Beggar, gb: true);
                s.EditMenuHeaderTitle("KEPTTITLE");
                s.SetGbcPreviewLanguage(1); // Chinese
                check(s.GetCurrentMenuHeaderTitleDisplay() == "KEPTTITLE" && s.HasPendingMenuHeaderTitleDraft(),
                    "M20(P2-09): 切换 GBC 预览语言不得丢失已输入的菜单头标题草稿。");

                var cleanGbc = MakeGbcScan("MORI ZH");
                Bind(s, Mode.BeggarMaxSram, cleanGbc, ProgrammerModules.Beggar, gb: true);
                s.SetGbcPreviewFont(Path.Combine(tempDir, "mini.bdf"), "mini.bdf");
                check(s.Changed && s.DescribeMenuPreviewState().IsPendingMenu,
                    "M20(P2-09): 中文菜单切换字体后必须标记待写入与 Pending menu 徽章。");
            }

            // M21: 待写入菜单预览状态标注（无菜单 / 单卡 / 卡内 / 仅草稿 / 待写入）
            using (var s = new Form1 { Confirm = _ => true })
            {
                s.SelectProfile(Mode.ChisFlash10);
                var singleBadge = s.DescribeMenuPreviewState();
                check(!singleBadge.ShowBadge && singleBadge.MenuDisplayName.Length == 0,
                    "M21(P2-10): 单卡/无菜单模式必须隐藏徽章且不得展示虚假菜单名。");

                var installedScan = MakeGbaCoverScanWithSharedSlot(1);
                Bind(s, Mode.WaterLinkSram, installedScan, ProgrammerModules.WaterLink);
                var cartBadge = s.DescribeMenuPreviewState();
                check(!cartBadge.ShowBadge && !cartBadge.IsPendingMenu && !cartBadge.IsPendingWorkspace,
                    "M21: 未改动时菜单预览状态应隐藏徽章并标记为卡内菜单。");

                s.SetCover(0, null);
                var draftBadge = s.DescribeMenuPreviewState();
                check(draftBadge.ShowBadge && !draftBadge.IsPendingMenu && draftBadge.IsPendingWorkspace,
                    "M21(P2-10): 仅修改封面时应显示 Draft 徽章。");

                s.RevertCover(0);
                var revertedBadge = s.DescribeMenuPreviewState();
                check(!revertedBadge.ShowBadge && !revertedBadge.IsPendingWorkspace,
                    "M21(P2-10): 撤销唯一封面修改后应恢复隐藏徽章。");

                s.ChooseMenu(1); // 待写入 NS Lite
                var pendingBadge = s.DescribeMenuPreviewState();
                check(pendingBadge.ShowBadge && pendingBadge.IsPendingMenu && pendingBadge.IsPendingWorkspace &&
                      (pendingBadge.DetailText.Contains("尚未写入") || pendingBadge.DetailText.Contains("not written")),
                    "M21: 选择草稿菜单后必须明确标注为待写入（尚未写入卡带）。");
            }
        }
        finally
        {
            try
            {
                if (hadCfg && cfgBackup is not null)
                    File.WriteAllBytes(cfgPath, cfgBackup);
                else if (File.Exists(cfgPath))
                    File.Delete(cfgPath);
            }
            catch { }
        }
    }
}
