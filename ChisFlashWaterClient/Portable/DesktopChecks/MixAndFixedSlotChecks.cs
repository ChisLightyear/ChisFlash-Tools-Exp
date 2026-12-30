using System.Reflection;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;
using SkiaSharp;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class MixAndFixedSlotChecks
{
    private static readonly FieldInfo ScanField =
        typeof(Form1).GetField("currentScanResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo LastPortField =
        typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo MixSnapshotField =
        typeof(Form1).GetField("mixSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static byte[] MakeValidNesRom(int prgBanks16K = 2, int chrBanks8K = 1, byte mapper = 0, bool battery = false)
    {
        byte[] rom = new byte[16 + prgBanks16K * 16384 + chrBanks8K * 8192];
        "NES\x1a"u8.CopyTo(rom);
        rom[4] = (byte)prgBanks16K;
        rom[5] = (byte)chrBanks8K;
        rom[6] = (byte)(((mapper & 0x0F) << 4) | (battery ? 0x02 : 0));
        rom[7] = (byte)(mapper & 0xF0);
        return rom;
    }

    private static byte[] MakeValidGbRom(int sizeBytes, byte romSizeCode, byte ramSizeCode = 0x00, byte mbcType = 0x1B)
    {
        byte[] rom = new byte[sizeBytes];
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_en.gb")).AsSpan(0, 0x150).CopyTo(rom);
        rom[0x147] = mbcType;
        rom[0x148] = romSizeCode;
        rom[0x149] = ramSizeCode;
        byte h = 0;
        for (int i = 0x134; i <= 0x14C; i++) h = unchecked((byte)(h - rom[i] - 1));
        rom[0x14D] = h;
        return rom;
    }

    private static WaterCartScanResult MakeGbcWritableScan(int capacityBytes) => new()
    {
        NorId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
        GbcFlashId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
        RawNorIdHex = "01 7E 22 22 22 01 22",
        ChipName = "S29GL256",
        IsChipRecognized = true,
        IsBeggarMaxGbcMode = true,
        CapacitySummary = $"{capacityBytes >> 20} MiB",
        Geometry = new NorGeometryInfo
        {
            DeviceSizeBytes = capacityBytes,
            SectorSizeBytes = 128 * 1024,
            BufferWriteBytes = 64,
            IsCfiWindowBlank = false,
        },
    };

    public static void Run(Action<bool, string> check, string tempDir)
    {
        // Hotfix: GbaCoverCatalog 缺失 primary_for_code 列 / BOM / 空白表头 / 缺必需列安全降级
        {
            string catDir = Path.Combine(tempDir, "b5_cover_no_primary");
            Directory.CreateDirectory(catDir);
            string covA = Path.Combine(catDir, "ABCE.png");
            File.WriteAllBytes(covA, [137, 80, 78, 71]);
            File.WriteAllText(
                Path.Combine(catDir, "cover_index.csv"),
                "\uFEFF game_code , canonical_title , cover_file \nABCE,Test Game,ABCE.png\nABCE,Dup Game,ABCE.png\n");

            var clientCatalog = ChisFlashWaterClient.GbaCoverCatalog.LoadPrimaryByGameCode(catDir);
            var builderCatalog = GbaMultiMenuBuilder.Services.GbaCoverCatalog.LoadPrimaryByGameCode(catDir);
            check(clientCatalog.ContainsKey("ABCE") && clientCatalog["ABCE"].Title == "Test Game",
                "Hotfix: 客户端 GbaCoverCatalog 缺失 primary_for_code 列时必须安全加载且首命中生效。");
            check(builderCatalog.ContainsKey("ABCE") && builderCatalog["ABCE"].Title == "Test Game",
                "Hotfix: 构建器 GbaCoverCatalog 缺失 primary_for_code 列时必须安全加载且首命中生效。");

            // 缺必需列时安全返回空字典，不抛 KeyNotFoundException
            string badDir = Path.Combine(tempDir, "b5_cover_missing_cols");
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, "cover_index.csv"), "foo,bar\n1,2\n");
            var emptyClient = ChisFlashWaterClient.GbaCoverCatalog.LoadPrimaryByGameCode(badDir);
            var emptyBuilder = GbaMultiMenuBuilder.Services.GbaCoverCatalog.LoadPrimaryByGameCode(badDir);
            check(emptyClient.Count == 0 && emptyBuilder.Count == 0,
                "Hotfix: 缺失 game_code/cover_file 时必须安全降级为空字典而不是抛异常。");
        }

        // M31 / M32 / M33 / M34 / M35 / M38 (MIX)
        using (var s = new Form1 { Confirm = _ => true })
        {
            string nesA = Path.Combine(tempDir, "b5_a.nes");
            string nesB = Path.Combine(tempDir, "b5_b.nes");
            File.WriteAllBytes(nesA, MakeValidNesRom(prgBanks16K: 2, chrBanks8K: 1, mapper: 0, battery: false));
            File.WriteAllBytes(nesB, MakeValidNesRom(prgBanks16K: 4, chrBanks8K: 1, mapper: 4, battery: true));

            s.SelectDevice(new DeviceChoice("COM20", "B5-MIX", ProgrammerModules.Beggar, "B5"));
            s.SetMode(true);
            s.SelectProfile(Mode.FcMbcx);
            s.Import([nesA, nesB]);

            // M38: 非空 MIX 清空需要确认
            check(s.RequiresClearWorkspaceConfirm(out _, out string mixClearMsg) && mixClearMsg.Length > 0,
                "M38: 非空 MIX 工作区清空必须要求确认。");

            // M35: 汇总与 SRAM bank 分配
            var sum1 = s.EvaluateMixWorkspaceSummary();
            check(sum1.TotalCount == 2 && sum1.CheckedCount == 2 && sum1.UncheckedCount == 0 && sum1.PlanError is null,
                $"M35: MIX 汇总统计应准确。actual=({sum1.TotalCount},{sum1.CheckedCount},{sum1.UncheckedCount}) err={sum1.PlanError}");
            var rows = s.Rows().ToList();
            check(rows.Count == 2 && rows[0].ShowCheck && rows[0].IsChecked && rows[0].DetailTooltip.Contains("Mapper"),
                "M35: MIX 行必须带勾选框与完整 Mapper/RAM/Bank 详情提示。");

            // M31: 取消勾选后排除出容量统计，状态标记为跳过
            var scan = MakeGbcWritableScan(32 << 20);
            ScanField.SetValue(s, scan);
            LastPortField.SetValue(s, "COM20");
            MixSnapshotField.SetValue(s, new FcCardSnapshot("MIX-TEST", 32 << 20, 128 * 1024, [], [], true, true, null, null));
            long capBefore = s.GetCapacitySummary().RawGamesBytes;
            s.SetMixGameEnabled(0, false);
            long capAfter = s.GetCapacitySummary().RawGamesBytes;
            var sum2 = s.EvaluateMixWorkspaceSummary();
            check(!s.IsMixGameEnabled(0) && sum2.CheckedCount == 1 && sum2.UncheckedCount == 1 && capAfter < capBefore,
                "M31: 取消勾选 MIX 游戏后必须同步排除容量统计并更新已勾选计数。");
            var preMix = s.PrepareBurnPreflight();
            check(preMix.CanProceed && (preMix.ConfirmMessage.Contains("1") || preMix.ConfirmMessage.Contains("unchecked")),
                "M31/M39: MIX 烧录确认文案必须说明未勾选游戏不会写入。");

            // M32: 1bpp 条带渲染为 PNG（含像素验证与 0 宽度保护）
            byte[] strip = new byte[FcTitleRenderer.RowBytes * 12];
            strip[0] = 0x80; // (0,0) 黑像素
            byte[] png = Form1.RenderFc1BppStripToPng(strip, 16, 12, scale: 4, stride: FcTitleRenderer.RowBytes);
            using (var bmp = SKBitmap.Decode(png))
            {
                check(bmp is { Width: 64, Height: 48 } && bmp.GetPixel(0, 0).Red == 0 && bmp.GetPixel(10, 0).Red == 255,
                    "M32: 1bpp 12px 标题条带渲染 PNG 尺寸与黑白像素必须准确。");
            }
            byte[] emptyPng = Form1.RenderFc1BppStripToPng([], 0, 12, scale: 4, stride: 1);
            using (var emptyBmp = SKBitmap.Decode(emptyPng))
            {
                check(emptyBmp is { Width: 4, Height: 48 },
                    "M32: 宽度为 0 时必须安全夹到 1 像素而不抛异常。");
            }

            // M33 & M34: 批量检查 + 手动配置保留自动来源
            s.SetMixGameEnabled(0, true);
            var nesGame = s.ReadNesConfiguration(0);
            var autoInfo = Form1.ComputeNesAutoIdentify(nesGame);
            var defaultsInfo = Form1.ComputeNesMapperDefaults(nesGame, 1, 0);
            check(defaultsInfo.Mapper == 1 && defaultsInfo.WorkRamBytes == 8192,
                $"M34: Mapper 1 默认 RAM 应为 8 KiB WRAM。actual={defaultsInfo.WorkRamBytes}");
            var keptAuto = Form1.BuildManualNesConfiguration(
                nesGame, autoInfo.Mapper, autoInfo.Submapper, autoInfo.WorkRamBytes,
                autoInfo.SaveRamBytes, autoInfo.ChrRamBytes, autoInfo.SaveChrRamBytes,
                autoInfo.Battery, autoInfo);
            check(keptAuto.CorrectionKind == autoInfo.CorrectionKind,
                "M34: 未改动几何参数应用时必须保留原识别来源。");
            var batchReport = s.PreviewBatchRebuildNesConfigurations(CancellationToken.None);
            check(batchReport.Items.Count == 2 && batchReport.FullText.Contains("Mapper"),
                "M33: 批量检查 NES 配置必须生成全部已勾选游戏的前后对照文本。");
            s.ApplyBatchRebuildNesConfigurations(batchReport);

            // 检查 MixSnapshot + Enabled 变化触发 Changed
            MixSnapshotField.SetValue(s, new FcCardSnapshot(
                "MIX-TEST", 32 << 20, 128 * 1024, [], batchReport.StagedGames.Select(g => g.Copy()).ToList(), true, true, null, null));
            s.RecalculateChangedState();
            check(!s.Changed, "M31: 与 mixSnapshot 完全一致时 Changed 应为 false。");
            s.SetMixGameEnabled(1, false);
            check(s.Changed, "M31: 切换 MIX 勾选状态后 Changed 必须变为 true。");
        }

        // M36 / M37 / M38 / M39 (MBC5 固定槽)
        using (var s = new Form1 { Confirm = _ => true })
        {
            string menuPath = Path.Combine(tempDir, "b5_menu.gb");
            string smallGame = Path.Combine(tempDir, "b5_g1_small.gb");
            string bigGame = Path.Combine(tempDir, "b5_g1_big.gb");
            string game3Big = Path.Combine(tempDir, "b5_g3_big.gb");
            File.WriteAllBytes(menuPath, MakeValidGbRom(0x8000, romSizeCode: 0x00));
            File.WriteAllBytes(smallGame, MakeValidGbRom(0x100000, romSizeCode: 0x05, ramSizeCode: 0x02)); // 1 MiB
            File.WriteAllBytes(bigGame, MakeValidGbRom(0x200000, romSizeCode: 0x06, ramSizeCode: 0x02));   // 2 MiB
            File.WriteAllBytes(game3Big, MakeValidGbRom(0x400000, romSizeCode: 0x07, ramSizeCode: 0x02));  // 4 MiB

            s.SelectDevice(new DeviceChoice("COM21", "B5-MBC5", ProgrammerModules.Beggar, "B5-F"));
            s.SetMode(true);
            s.SelectProfile(Mode.Mbc5EightMiB);
            ScanField.SetValue(s, MakeGbcWritableScan(8 << 20));
            LastPortField.SetValue(s, "COM21");

            // 游戏 1 超过 1 MiB 时显示警告横幅并禁用菜单槽
            s.Import([bigGame]);
            var warnBanner = s.DescribeFixedSlotBanner();
            var disabledMenuRow = s.Rows().First(r => r.Index == -1);
            check(warnBanner.Visible && warnBanner.IsWarning && disabledMenuRow.Disabled,
                "M37: 游戏 1 超过 1 MiB 时必须展示警告横幅并禁用菜单槽。");

            // M38: 非空固定槽清空需要确认
            check(s.RequiresClearWorkspaceConfirm(out _, out string fixClearMsg) && fixClearMsg.Length > 0,
                "M38: 非空 MBC5 固定槽清空必须要求确认。");

            // 清空后添加菜单 + 游戏 1（1 MiB）+ 导出菜单槽（M36）
            s.Clear();
            s.ChooseMenu(0, menuPath);
            s.Import([smallGame]);
            check(s.CanExportFixedMenuSlot(), "M36: 添加固定槽菜单后应允许单独导出 Slot 0。");
            var (suggested, menuBytes) = s.ExportFixedMenuSlot();
            check(suggested.Length > 0 && menuBytes.Length == 0x8000 &&
                  s.ReadGame(-1, CancellationToken.None).Length == 0x8000,
                "M36: ExportFixedMenuSlot 与 ReadGame(-1) 必须返回完整 Slot 0 菜单 ROM。");

            // M37: 8M 3in1 游戏 3 占用 4 MiB 时槽 4 被并入游戏 3
            s.Import([game3Big], replace: 2);
            var mergedRow = s.Rows().First(r => r.Index == 3);
            check(mergedRow.Disabled && mergedRow.Title.Contains("3"),
                $"M37: 游戏 3 超过 2 MiB 时槽 4 必须显示已并入游戏 3 且禁用。actual={mergedRow.Title}");

            // M39: 8M 烧录确认必须提醒 3/4in1 固定槽固件
            var pre8 = s.PrepareBurnPreflight();
            check(pre8.CanProceed && pre8.ConfirmMessage.Contains("3/4in1"),
                "M39: MBC5 8M 烧录确认必须提醒匹配 3/4in1 固件。");

            // M39: MAX 32M 烧录确认必须提醒 16in1 固定槽固件
            s.SelectProfile(Mode.GbcSixteenInOne);
            ScanField.SetValue(s, MakeGbcWritableScan(32 << 20));
            LastPortField.SetValue(s, "COM21");
            s.ChooseMenu(0, menuPath);
            var pre32 = s.PrepareBurnPreflight();
            string gapNotice = ChisFlashWaterClient.Services.LocalizedText.T("client", "burn_bank_readback_gap", "");
            check(gapNotice.Length > 0 && pre32.ConfirmMessage.Contains(gapNotice) && !pre8.ConfirmMessage.Contains(gapNotice),
                "仅完整镜像校验声明与实际不符的卡型需展示差异");
            check(pre32.CanProceed && pre32.ConfirmMessage.Contains("16in1"),
                "M39: MBC5 MAX 32M 烧录确认必须提醒匹配 16in1 固件。");

            // P1-02: MBC5 固定槽仅改标题时也必须提醒匹配固件并说明仅重写标题扇区
            var scannedLayoutField = typeof(Form1).GetField("mbc5ScannedSaveLayout", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var activeProp = typeof(Form1).GetProperty("ActiveMbc5Layout", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var appliedProp = typeof(Form1).GetProperty("ActiveMbc5AppliedLayout", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var fixedLayout = new Mbc5EightMiBLayout();
            var g1Data = File.ReadAllBytes(smallGame);
            var menuData = File.ReadAllBytes(menuPath);
            fixedLayout.TrySet(0, new Mbc5SlotContent(menuData, menuData.Length, 0, "MENU", menuPath), out _);
            fixedLayout.TrySet(1, new Mbc5SlotContent(g1Data, g1Data.Length, 0x8000, "GAME1", smallGame), out _);
            var titleScan = MakeGbcWritableScan(8 << 20);
            titleScan.Mbc5FixedSlotRomImage = fixedLayout.BuildImage();
            s.SelectProfile(Mode.Mbc5EightMiB);
            ScanField.SetValue(s, titleScan);
            LastPortField.SetValue(s, "COM21");
            var appliedSnap = fixedLayout.Snapshot();
            scannedLayoutField.SetValue(s, appliedSnap);
            appliedProp.SetValue(s, appliedSnap);
            activeProp.SetValue(s, fixedLayout);
            s.Edit(0, "NEW TITLE", null);
            var preTitleOnly = s.PrepareBurnPreflight();
            check(preTitleOnly.CanProceed &&
                  preTitleOnly.ConfirmMessage.Contains("3/4in1") &&
                  (preTitleOnly.ConfirmMessage.Contains("标题") || preTitleOnly.ConfirmMessage.Contains("title sector")),
                $"P1-02: MBC5 固定槽仅改标题确认文案必须同时包含固件提醒与仅改标题扇区说明。actual={preTitleOnly.ConfirmMessage}");
        }

        // P1-01 / P2-01 / P2-02: GbaCoverCatalog 路径边界、0 字节拒绝与异常目录安全降级
        {
            string catRoot = Path.Combine(tempDir, "cover_sec_test");
            string nested = Path.Combine(catRoot, "sub");
            string outsideFile = Path.Combine(tempDir, "outside_cover.png");
            Directory.CreateDirectory(nested);
            File.WriteAllBytes(outsideFile, [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(nested, "ok.png"), [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(nested, "empty.png"), []);
            File.WriteAllText(Path.Combine(catRoot, "cover_index.csv"),
                "game_code,canonical_title,cover_file,primary_for_code\n" +
                "OKAY,Valid,sub/ok.png,true\n" +
                "EMPT,Empty,sub/empty.png,true\n" +
                "TRVL,Travel,../outside_cover.png,true\n" +
                $"ABSL,Abs,{outsideFile},true\n",
                System.Text.Encoding.UTF8);

            var clientCat = GbaCoverCatalog.LoadPrimaryByGameCode(catRoot);
            var builderCat = GbaMultiMenuBuilder.Services.GbaCoverCatalog.LoadPrimaryByGameCode(catRoot);
            check(clientCat.ContainsKey("OKAY") && !clientCat.ContainsKey("EMPT") &&
                  !clientCat.ContainsKey("TRVL") && !clientCat.ContainsKey("ABSL"),
                "P1-01/P2-02: 客户端 GbaCoverCatalog 必须接收有效非空封面并拒绝 0 字节、.. 越界及绝对路径。");
            check(builderCat.ContainsKey("OKAY") && !builderCat.ContainsKey("EMPT") &&
                  !builderCat.ContainsKey("TRVL") && !builderCat.ContainsKey("ABSL"),
                "P1-01/P2-02: Builder GbaCoverCatalog 必须接收有效非空封面并拒绝 0 字节、.. 越界及绝对路径。");

            // P2-01: 不存在/非法路径不抛异常
            var emptyMissing = GbaCoverCatalog.LoadPrimaryByGameCode(Path.Combine(tempDir, "does_not_exist_cat"));
            var builderMissing = GbaMultiMenuBuilder.Services.GbaCoverCatalog.LoadPrimaryByGameCode(Path.Combine(tempDir, "does_not_exist_cat"));
            check(emptyMissing.Count == 0 && builderMissing.Count == 0,
                "P2-01: 不存在的封面目录必须安全返回空字典。");
        }

        // P2-04: MIX 未加载 ROM 数据时，Header 与 DetailTooltip 不应显示占位符 "Header: —"
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectDevice(new DeviceChoice("COM22", "B5-MIX-HDR", ProgrammerModules.Beggar, "B5-HDR"));
            s.SetMode(true);
            s.SelectProfile(Mode.FcMbcx);
            ScanField.SetValue(s, MakeGbcWritableScan(32 << 20));
            LastPortField.SetValue(s, "COM22");

            var unreadInfo = new NesRomInfo(
                Mapper: 4, Submapper: 0, PrgBytes: 0x20000, ChrBytes: 0x20000,
                WorkRamBytes: 8192, SaveRamBytes: 0, ChrRamBytes: 0, SaveChrRamBytes: 0,
                Battery: false, Nes20: false, ContentCrc: 0, MetadataSource: "On card", Error: null);
            var unreadGame = new FcGame
            {
                Id = Guid.NewGuid(), Name = "UNREAD_NES",
                OriginalRomBytes = 0x40010, Data = [], Info = unreadInfo, OriginalOffset = 0x100000, Enabled = true
            };
            var mixGamesField = typeof(Form1).GetField("mixGames", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var list = (List<FcGame>)mixGamesField.GetValue(s)!;
            list.Clear();
            list.Add(unreadGame);
            var row = s.Rows().First(r => r.Index == 0);
            check(!row.Header.Contains("—") &&
                  !(row.DetailTooltip?.Contains("Header: —") ?? false),
                $"P2-04: 未加载 Header 数据时不应显示占位符 '—'。header={row.Header}, tip={row.DetailTooltip}");
        }

        // 关于与致谢：共享清单、双语与安全 URL 校验
        {
            var prevLang = LocalizedText.CurrentLanguage;
            try
            {
                string[] requiredDomains =
                [
                    "thumbnails.libretro.com",
                    "jsdelivr.com",
                    "no-intro.org",
                    "libretro.com",
                    "mgba.io",
                    "sameboy.github.io",
                    "takwolf.com",
                    "mesen.ca",
                    "dot.net",
                    "avaloniaui.net",
                ];

                foreach (string code in new[] { "zh_CN", "en_US" })
                {
                    LocalizedText.SetCurrent(LanguageService.Load(code));
                    var about = Form1.BuildAboutDialogData("2.046 r52 Beta");
                    check(about.AppTitle == "ChisFlash Water · 2.046 r52 Beta",
                        $"About({code}): AppTitle 应包含版本号。actual={about.AppTitle}");
                    check(about.Sections.Count == 6,
                        $"About({code}): 应包含 6 个致谢分组。actual={about.Sections.Count}");
                    check(Form1.IsSafeExternalUrl(about.ProjectUrl),
                        $"About({code}): 主页链接必须是安全的 https URL。");

                    var allItems = about.Sections.SelectMany(sec => sec.Items).ToArray();
                    string joinedLabels = string.Join(" | ", allItems.Select(i => i.Label));
                    foreach (string domain in requiredDomains)
                    {
                        check(joinedLabels.Contains(domain, StringComparison.OrdinalIgnoreCase),
                            $"About({code}): 清单应显示域名 {domain}。");
                    }

                    foreach (var item in allItems)
                    {
                        if (item.Url is not null)
                        {
                            check(Form1.IsSafeExternalUrl(item.Url),
                                $"About({code}): 条目 '{item.Label}' 的链接必须是安全的 https URL：{item.Url}");
                        }
                    }

                    check(allItems.Count(i => i.Url is null) == 1,
                        $"About({code}): 仅 GBA 合卡菜单作者组应无单一链接。");
                    check(!string.IsNullOrWhiteSpace(about.FooterNote),
                        $"About({code}): 尾注不应为空。");
                }

                string[] unsafeUrls =
                [
                    "",
                    "   ",
                    null!,
                    "http://example.com",
                    "file:///C:/Windows/win.ini",
                    "javascript:alert(1)",
                    "/relative/path",
                    "https://",
                ];
                foreach (string bad in unsafeUrls)
                {
                    check(!Form1.IsSafeExternalUrl(bad),
                        $"About: IsSafeExternalUrl 必须拒绝不安全或无效地址 '{bad ?? "<null>"}'。");
                }

                check(LocalizedText.T("client", "desk_menu_about", "").Length > 0,
                    "About: 语言文件必须包含 [client].desk_menu_about。");
                check(LocalizedText.T("mobile", "settings_about", "").Length > 0,
                    "About: 语言文件必须包含 [mobile].settings_about。");
                check(LocalizedText.T("mobile", "about_open_github", "").Length > 0,
                    "About: 语言文件必须包含 [mobile].about_open_github。");
            }
            finally
            {
                LocalizedText.SetCurrent(prevLang);
            }
        }

        // 封面 CSV 缺列内存兼容 + 无 CSV 扫图兜底 + 不碰原文件新建标准 CSV
        {
            string dir3 = Path.Combine(tempDir, "csv_3col_compat");
            Directory.CreateDirectory(dir3);
            string origCsvPath = Path.Combine(dir3, "cover_index.csv");
            string origCsvText = "game_code,game_name,version\nBPEE,Pokemon Emerald,USA\nBPEE,Pokemon Emerald Alt,EUR\n";
            File.WriteAllText(origCsvPath, origCsvText);
            byte[] origBytes = File.ReadAllBytes(origCsvPath);
            File.WriteAllBytes(Path.Combine(dir3, "BPEE.png"), [137, 80, 78, 71]);

            var loaded3 = GbaCoverCatalog.LoadPrimaryByGameCode(dir3);
            check(loaded3.TryGetValue("BPEE", out var bpee) && bpee.Title == "Pokemon Emerald",
                "CSV-3Col: 缺 canonical_title/cover_file/primary_for_code 时应回退 game_name 并自动命中 BPEE.png。");

            var issue3 = GbaCoverCatalog.InspectCatalogCsv(dir3);
            check(issue3 is not null &&
                  issue3.MissingColumns.Contains("cover_file") &&
                  issue3.MissingColumns.Contains("primary_for_code") &&
                  issue3.HasValidGameCodeColumn,
                "CSV-Inspect: 应准确检出 3 列 CSV 缺少 cover_file / primary_for_code。");

            string stdPath1 = GbaCoverCatalog.CreateNormalizedCsvFile(dir3, issue3!);
            check(Path.GetFileName(stdPath1) == "cover_index.standard.csv",
                $"CSV-Create: 首个新建标准文件应为 cover_index.standard.csv。actual={stdPath1}");
            check(File.ReadAllBytes(origCsvPath).SequenceEqual(origBytes),
                "CSV-Create: 绝不能修改用户的原始 cover_index.csv。");

            string stdContent = File.ReadAllText(stdPath1);
            check(stdContent.StartsWith("game_code,canonical_title,cover_file,primary_for_code") &&
                  stdContent.Contains("BPEE,Pokemon Emerald,BPEE.png,true") &&
                  stdContent.Contains("BPEE,Pokemon Emerald Alt,BPEE.png,false"),
                $"CSV-Create: 新建标准 CSV 应补齐 4 列并首条标 true。content={stdContent}");

            string stdPath2 = GbaCoverCatalog.CreateNormalizedCsvFile(dir3, issue3!);
            check(Path.GetFileName(stdPath2) == "cover_index.standard-2.csv",
                $"CSV-Create: 再次新建应自动顺延文件名而不覆盖。actual={stdPath2}");

            // 标准 4 列 CSV Inspect 返回 null
            string dirStd = Path.Combine(tempDir, "csv_4col_std");
            Directory.CreateDirectory(dirStd);
            File.WriteAllText(Path.Combine(dirStd, "cover_index.csv"), stdContent);
            File.WriteAllBytes(Path.Combine(dirStd, "BPEE.png"), [137, 80, 78, 71]);
            check(GbaCoverCatalog.InspectCatalogCsv(dirStd) is null,
                "CSV-Inspect: 标准 4 列 CSV 不应再报告缺列。");

            // 无 CSV 仅放 4 位游戏码图片也可兜底命中
            string dirLoose = Path.Combine(tempDir, "csv_loose_imgs");
            Directory.CreateDirectory(Path.Combine(dirLoose, "images"));
            File.WriteAllBytes(Path.Combine(dirLoose, "images", "AGBJ.png"), [137, 80, 78, 71]);
            var looseCat = GbaCoverCatalog.LoadPrimaryByGameCode(dirLoose);
            check(GbaMultiMenuBuilder.Services.GbaCoverCatalog.FindCatalogDirectory(dirLoose) == Path.GetFullPath(dirLoose) &&
                  looseCat.ContainsKey("AGBJ"),
                "CSV-Loose: 无 CSV 仅放置 {CODE}.png 时应自动识别目录并兜底命中封面。");

            // 确认 CheckCoverCatalogSchemaIssueOnce 对同一路径去重（用本地运行目录临时检查若存在则测）
            using var s = new Form1 { Confirm = _ => true };
            var first = s.CheckCoverCatalogSchemaIssueOnce();
            if (first is not null)
            {
                check(s.CheckCoverCatalogSchemaIssueOnce() is null,
                    "CSV-PromptOnce: 同一非标准 cover_index.csv 在单次会话内应仅询问一次。");
            }
        }

        // GBC 单卡：SaveTypeTextOverride 应依据头信息显示 RAM 容量或 NONE，而非空白 '—'
        {
            byte[] header32k = MakeValidGbRom(0x150, romSizeCode: 0x06, ramSizeCode: 0x03, mbcType: 0x1B);
            check(WaterCartScanner.TryBuildBeggarMaxSingleRomEntry(header32k, 32 * 1024 * 1024, out var entry32k),
                "GBC-Single: 合法 0x1B/0x06/0x03 单卡头应解析成功。");
            check(entry32k.SaveLengthBytesOverride == 32768 && entry32k.SaveTypeText == "RAM 32 KiB",
                $"GBC-Single: 32 KiB 电池存档应显示 'RAM 32 KiB'，实际 len={entry32k.SaveLengthBytesOverride}, text='{entry32k.SaveTypeText}'。");

            byte[] headerNone = MakeValidGbRom(0x150, romSizeCode: 0x00, ramSizeCode: 0x00, mbcType: 0x00);
            check(WaterCartScanner.TryBuildBeggarMaxSingleRomEntry(headerNone, 32 * 1024 * 1024, out var entryNone),
                "GBC-Single: 合法无电池单卡头应解析成功。");
            check(entryNone.SaveLengthBytesOverride == 0 && entryNone.SaveTypeText == "NONE",
                $"GBC-Single: 无电池单卡应显示 'NONE'，实际 len={entryNone.SaveLengthBytesOverride}, text='{entryNone.SaveTypeText}'。");
        }

        // MBC3 / MBC30：放宽至 4 MiB + 按 ROM 覆盖窗口擦写（杜绝 8 位 bank 回卷重复擦除前 4 MiB）
        {
            byte[] rom4m = MakeValidGbRom(0x400000, romSizeCode: 0x07, ramSizeCode: 0x05, mbcType: 0x10);
            var insp4m = GbcRtcRomValidator.Inspect(rom4m);
            check(insp4m.HasMbc3Rtc && insp4m.IsMbc30,
                $"MBC30: 4 MiB 0x10/0x07/0x05 应识别为 HasMbc3Rtc && IsMbc30，实际 {insp4m}。");

            byte[] rom2m = MakeValidGbRom(0x200000, romSizeCode: 0x06, ramSizeCode: 0x03, mbcType: 0x10);
            var insp2m = GbcRtcRomValidator.Inspect(rom2m);
            check(insp2m.HasMbc3Rtc && !insp2m.IsMbc30,
                $"MBC3: 2 MiB 0x10/0x06/0x03 应识别为 HasMbc3Rtc && !IsMbc30，实际 {insp2m}。");

            byte[] rom8mHdr = MakeValidGbRom(0x400000, romSizeCode: 0x08, ramSizeCode: 0x05, mbcType: 0x10);
            bool rejected8m = false;
            try { GbcRtcRomValidator.Inspect(rom8mHdr); }
            catch (InvalidDataException ex) when (ex.Message == "RTC_ROM_SIZE") { rejected8m = true; }
            check(rejected8m, "MBC30: 头部声明 8 MiB (0x148=0x08) 必须抛 RTC_ROM_SIZE。");

            check(CartridgeCatalog.FindByLegacyMode("MbcxRtcEightMiB")?.MaxSingleRomMiB == 4 &&
                  CartridgeCatalog.FindByLegacyMode("MbcxRtcThirtyTwoMiB")?.MaxSingleRomMiB == 4,
                "CartridgeCatalog: MbcxRtcEightMiB / MbcxRtcThirtyTwoMiB 的 MaxSingleRomMiB 应均为 4。");

            var allSectors32M = Enumerable.Range(0, 256).Select(i => (i * 0x20000, 0x20000)).ToList();
            var (sec2m, len2m) = GbcRtcRomValidator.ResolveRtcWriteWindow(allSectors32M, 0x2000000, 0x200000, 0x2000000);
            check(sec2m.Count == 16 && len2m == 0x200000 && sec2m.All(s => s.Offset < 0x200000),
                $"MBC3 写入窗口异常: count={sec2m.Count}, len=0x{len2m:X}");

            var (sec4m, len4m) = GbcRtcRomValidator.ResolveRtcWriteWindow(allSectors32M, 0x2000000, 0x400000, 0x2000000);
            check(sec4m.Count == 32 && len4m == 0x400000 && sec4m.All(s => s.Offset < 0x400000),
                $"MBC30 写入窗口异常: count={sec4m.Count}, len=0x{len4m:X}");
        }

        // MBC30 RTC 烧录后自动重扫状态复位：避免残留 PendingItem / gbcImageData 导致 LoadInstalled 提前返回卡在「待写入」
        {
            byte[] rom4m = MakeValidGbRom(0x400000, romSizeCode: 0x07, ramSizeCode: 0x05, mbcType: 0x10);
            string romPath = Path.Combine(tempDir, "mbc30_rtc_post_burn.gbc");
            File.WriteAllBytes(romPath, rom4m);

            var gbcImageField = typeof(Form1).GetField("gbcImageData", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var runtimeInfoField = typeof(Form1).GetField("runtimeInfo", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var loadInstalledMethod = typeof(Form1).GetMethod("LoadInstalled", BindingFlags.Instance | BindingFlags.NonPublic)!;

            using var s = new Form1 { Confirm = _ => true };
            var runtime = new ProgrammerRuntimeInfo(FirmwareVersion: 12, CanControlPower: true, PcbBoard: 1);
            s.SelectDevice(new DeviceChoice("COM29", "B5-RTC-POST", ProgrammerModules.Beggar, "COM29") { RuntimeInfo = runtime });
            s.SetMode(true);
            s.SelectProfile(Mode.MbcxRtcThirtyTwoMiB);
            s.Import([romPath]);

            check(s.Changed && s.HasPendingWorkspaceChanges(),
                "RTC-PostBurn: 导入 4 MiB ROM 后应处于待写入状态。");
            var preRows = s.Rows().ToList();
            check(preRows.Count == 1 && !preRows[0].Installed && s.GetCapacitySummary().PendingBytes == 0x400000,
                $"RTC-PostBurn: 导入后应显示 1 条待写入行且 PendingBytes=4 MiB，实际 count={preRows.Count}, pending={s.GetCapacitySummary().PendingBytes}。");
            check(gbcImageField.GetValue(s) is byte[] { Length: 0x400000 } && runtimeInfoField.GetValue(s) is ProgrammerRuntimeInfo,
                "RTC-PostBurn: 导入后 gbcImageData 与 runtimeInfo 应非空。");

            s.CompleteRtcBurnPostState();
            var resetRows = s.Rows().ToList();
            check(s.Scan is null && !s.Changed && !s.HasPendingWorkspaceChanges() &&
                  s.GameCount == 0 && resetRows.All(r => r.Empty),
                $"RTC-PostBurn: 复位后应清空旧扫描、待写入行与 changed 标志，实际 scan={s.Scan is not null}, changed={s.Changed}, pending={s.HasPendingWorkspaceChanges()}, gameCount={s.GameCount}, rows={resetRows.Count}, nonEmpty={resetRows.Count(r => !r.Empty)}。");
            check(s.Profile == Mode.MbcxRtcThirtyTwoMiB,
                $"RTC-PostBurn: 复位后必须保留当前卡型，实际 {s.Profile}。");
            check(gbcImageField.GetValue(s) is null && runtimeInfoField.GetValue(s) is ProgrammerRuntimeInfo,
                "RTC-PostBurn: 复位后 gbcImageData 必须释放，且 runtimeInfo 不得被误清。");

            var rescan = MakeGbcWritableScan(0x2000000);
            rescan.DetectedGbcHardwareRtc = true;
            check(WaterCartScanner.TryBuildBeggarMaxSingleRomEntry(rom4m, 0x2000000, out var burnedEntry),
                "RTC-PostBurn: 模拟重扫单卡头解析失败。");
            rescan.Games.Add(burnedEntry.HeaderGame!);
            rescan.Entries.Add(burnedEntry);
            ScanField.SetValue(s, rescan);
            LastPortField.SetValue(s, "COM29");
            loadInstalledMethod.Invoke(s, [rescan]);

            var postRows = s.Rows().ToList();
            check(postRows.Count == 1 && postRows[0].Installed && postRows[0].Location == "0x000000" &&
                  postRows[0].Size == 0x400000 && postRows[0].Save == "RAM 64 KiB",
                $"RTC-PostBurn: 自动重扫后应加载为卡内行，实际 count={postRows.Count}, inst={(postRows.Count > 0 ? postRows[0].Installed : false)}, loc={(postRows.Count > 0 ? postRows[0].Location : "-")}, size={(postRows.Count > 0 ? postRows[0].Size : 0)}, save={(postRows.Count > 0 ? postRows[0].Save : "-")}。");
            check(s.GetCapacitySummary().PendingBytes == 0 && !s.Changed && !s.HasPendingWorkspaceChanges(),
                "RTC-PostBurn: 自动重扫后 PendingBytes 应为 0 且无残留未提交变更。");
        }

        // P0-4: GbcCfiSectorMap.ReadBurnGeometry 对非 QRY 的 ROM 头字节必须安全回落 UseMeasuredGeometry
        {
            byte[] fakeCfi = MakeValidGbRom(0x150, romSizeCode: 0x07, ramSizeCode: 0x05, mbcType: 0x10)[..GbcCfiSectorMap.CfiWindowBytes];
            fakeCfi[0x4E] = 0x19; // 若未检 QRY 会被误解码为 32 MiB
            var measured = new NorGeometryInfo { DeviceSizeBytes = 0x800000, SectorSizeBytes = 0x20000, BufferWriteBytes = 64, IsCfiWindowBlank = false };
            var geo = GbcCfiSectorMap.ReadBurnGeometry(fakeCfi, measured, 0x400000);
            check(geo.DeviceSizeBytes == 0x800000 && geo.Sectors.Count == 32,
                $"CFI-QRY: 非 QRY 窗口应回落 measured 几何 (8 MiB/32 sectors)，实际 size=0x{geo.DeviceSizeBytes:X}, count={geo.Sectors.Count}");
        }

        // P1-8 & P1-9: RTC Remove/Clear 不污染 GBA 标志且不硬置 changed=true；4 MiB 物理 NOR 允许 4 MiB MBC30 预检通过
        {
            byte[] rom4m = MakeValidGbRom(0x400000, romSizeCode: 0x07, ramSizeCode: 0x05, mbcType: 0x10);
            string romPath = Path.Combine(tempDir, "mbc30_4m_nor.gbc");
            File.WriteAllBytes(romPath, rom4m);
            using var s = new Form1 { Confirm = _ => true };
            s.SelectDevice(new DeviceChoice("COM30", "B5-RTC-4M", ProgrammerModules.Beggar, "COM30"));
            s.SetMode(true);
            s.SelectProfile(Mode.MbcxRtcEightMiB);
            var scan4m = MakeGbcWritableScan(0x400000);
            scan4m.DetectedGbcHardwareRtc = true;
            ScanField.SetValue(s, scan4m);
            LastPortField.SetValue(s, "COM30");
            s.Import([romPath]);
            var pf4m = s.PrepareBurnPreflight();
            check(pf4m.CanProceed, $"MBC30-4M-NOR: 4 MiB 物理 NOR 烧写 4 MiB MBC30 应放行，实际 err={pf4m.BlockedMessage}");

            s.Remove(0);
            check(!s.Changed && !s.HasPendingWorkspaceChanges(),
                "RTC-Remove: 移除唯一 ROM 后 changed 与 HasPendingWorkspaceChanges 必须均为 false。");
            s.Import([romPath]);
            s.Clear();
            check(!s.Changed && !s.HasPendingWorkspaceChanges(),
                "RTC-Clear: 清空 RTC 工作区后 changed 与 HasPendingWorkspaceChanges 必须均为 false。");
            var gbaSingleRm = (bool)typeof(Form1).GetField("gbaSingleGameRemoved", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(s)!;
            check(!gbaSingleRm, "RTC-Clear: 不得污染 gbaSingleGameRemoved 标志。");
        }

        // P1-1: 校验关键 [client] / [error] / [mobile] 多语言键双语对称且 {0} 可正常格式化
        {
            var prev = LocalizedText.CurrentLanguage;
            try
            {
                LocalizedText.SetCurrent(LanguageService.Load("zh_CN"));
                check(!LocalizedText.T("client", "desk_cap_summary_base", "").Contains("games") &&
                      LocalizedText.T("client", "desk_cap_summary_base", "").Length > 0,
                    "i18n: 中文 [client].desk_cap_summary_base 必须存在且为中文。");
                check(LocalizedText.T("client", "gpio_official_gyro", "") == "GPIO 陀螺仪" &&
                      LocalizedText.T("client", "imu_cart_removed", "").Contains("拔出") &&
                      LocalizedText.T("client", "rtc_title_gba", "").Length > 0 &&
                      !LocalizedText.Tf("client", "superchis_fram_size_err", "", 123456).Contains("{0}"),
                    "i18n: 迁移/新增 [client] 键与占位符格式化异常。");
            }
            finally
            {
                LocalizedText.SetCurrent(prev);
            }
        }

        // P2-5: 封面目录按代码大小写不敏感匹配（兼容 Linux/Android 小写文件名）
        {
            string caseDir = Path.Combine(tempDir, "csv_case_insensitive");
            Directory.CreateDirectory(caseDir);
            File.WriteAllText(Path.Combine(caseDir, "cover_index.csv"), "game_code,game_name\nbpee,Pokemon Emerald\n");
            File.WriteAllBytes(Path.Combine(caseDir, "bpee.png"), [137, 80, 78, 71]);
            var cat = GbaCoverCatalog.LoadPrimaryByGameCode(caseDir);
            check(cat.TryGetValue("BPEE", out var entry) && Path.GetFileName(entry.CoverPath).Equals("bpee.png", StringComparison.OrdinalIgnoreCase),
                "CSV-Case: 缺失 cover_file 列时应大小写不敏感命中 bpee.png。");
        }
    }
}
