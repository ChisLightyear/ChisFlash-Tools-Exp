using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using ChisFlash.Preview.Distribution;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Desktop;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class BatchSixParityChecks
{
    private static readonly FieldInfo ScanField =
        typeof(Form1).GetField("currentScanResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo LastPortField =
        typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static byte[] MakeSyntheticGbaRom(string title, string code, int size = 0x100000)
    {
        byte[] rom = new byte[size];
        byte[] src = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_ns.gba"));
        Array.Copy(src, 0, rom, 0, 0xC0);
        Array.Clear(rom, 0xA0, 16);
        System.Text.Encoding.ASCII.GetBytes(title.PadRight(12, '\0')[..12]).CopyTo(rom, 0xA0);
        System.Text.Encoding.ASCII.GetBytes(code.PadRight(4, '0')[..4]).CopyTo(rom, 0xAC);
        byte sum = 0;
        for (int i = 0xA0; i <= 0xBC; i++) sum = unchecked((byte)(sum - rom[i]));
        rom[0xBD] = unchecked((byte)(sum - 0x19));
        return rom;
    }

    private static byte[] MakeSyntheticGbRom(string title, int size = 0x80000)
    {
        byte[] rom = new byte[size];
        byte[] src = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_en.gb"));
        Array.Copy(src, 0, rom, 0, 0x150);
        Array.Clear(rom, 0x134, 16);
        System.Text.Encoding.ASCII.GetBytes(title.PadRight(15, '\0')[..15]).CopyTo(rom, 0x134);
        rom[0x147] = 0x1B;
        rom[0x148] = (byte)Math.Clamp((int)Math.Log2(Math.Max(1, size / 0x8000)), 0, 8);
        rom[0x149] = 0x02;
        byte h = 0;
        for (int i = 0x134; i <= 0x14C; i++) h = unchecked((byte)(h - rom[i] - 1));
        rom[0x14D] = h;
        return rom;
    }

    public static void Run(Action<bool, string> check, string tempDir)
    {
        // L01: 烧录卡顺序与未分析占位提示
        using (var s = new Form1 { Confirm = _ => true })
        {
            var gbaProfiles = s.Profiles().ToList();
            int wlIdx = gbaProfiles.IndexOf(Mode.WaterLinkSram);
            int chm1Idx = gbaProfiles.IndexOf(Mode.Chm1);
            int beggarIdx = gbaProfiles.IndexOf(Mode.BeggarFram);
            check(wlIdx >= 0 && chm1Idx > wlIdx && beggarIdx > chm1Idx,
                $"L01: GBA 合卡顺序应为 WaterLink -> CHM1 -> Beggar。wl={wlIdx}, chm1={chm1Idx}, beggar={beggarIdx}");

            var noHintChoices = s.ProfileChoices(includeCameraTool: true);
            check(noHintChoices.All(c => !c.IsPlaceholder),
                "L01: 默认 ProfileChoices() 不应包含占位项以兼容已有调用方。");

            var withHintChoices = s.ProfileChoices(includeCameraTool: true, includeUnanalyzedPrompt: true);
            check(withHintChoices.Count > 0 && withHintChoices[0].IsPlaceholder && !string.IsNullOrWhiteSpace(s.UnanalyzedGbaProfileHint),
                "L01: 未分析且未手选卡型时，带提示参数的 ProfileChoices 应置顶占位项。");

            check(!s.ManualProfile, "L01: 初始未分析状态下 ManualProfile 应为 false。");
            s.ManualProfile = true;
            check(s.UnanalyzedGbaProfileHint is null, "L01: 手动选择卡型后应隐藏未分析占位提示。");
            var manualChoices = s.ProfileChoices(includeCameraTool: true, includeUnanalyzedPrompt: true);
            check(manualChoices.All(c => !c.IsPlaceholder), "L01: 手动选卡后带提示参数的 ProfileChoices 不应再包含占位项。");

            // 正版卡 RZWJ 列表行 Save 列与容量摘要回归验证
            var rzwjScan = new WaterCartScanResult
            {
                IsChipRecognized = false,
                HasGbaHeaderScan = true,
                OfficialGbaHeader = new byte[0xC0],
                DetectedOfficialLegacyMode = "OfficialGbaGyroRumble",
                Games = [new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "MAWARUWARIO", GameCode = "RZWJ" }],
                Entries = [new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "MAWARUWARIO", GameCode = "RZWJ" } }],
            };
            s.ManualProfile = false;
            s.ApplyScanForPreview(rzwjScan);
            check(s.Profile == Mode.OfficialGbaGyroRumble,
                "正版 RZWJ 应自动切换到 OfficialGbaGyroRumble。");
            var rzwjRows = s.Rows().ToList();
            check(rzwjRows.Count == 1 && rzwjRows[0].Save.Contains("SRAM", StringComparison.OrdinalIgnoreCase) &&
                  rzwjRows[0].Save.Contains("32 KiB", StringComparison.OrdinalIgnoreCase),
                $"正版 RZWJ 主列表 Save 列应显示 SRAM 32 KiB，实际={rzwjRows.FirstOrDefault()?.Save}");
            string rzwjCap = s.FormatCapacitySummaryText(s.GetCapacitySummary());
            check(rzwjCap.Contains("Mask ROM", StringComparison.OrdinalIgnoreCase) &&
                  !rzwjCap.Contains("0 MiB / 32 MiB", StringComparison.OrdinalIgnoreCase),
                $"正版 RZWJ 容量摘要不应显示 0 MiB / 32 MiB，实际={rzwjCap}");
        }

        // L03 + L05 + L06 + L07 + L08 + L09
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SetMode(false);
            s.SelectProfile(Mode.BeggarFram);

            // L05: 单卡空白游戏 1 占位行
            s.SelectProfile(Mode.BeggarFram);
            var singleProfiles = s.Profiles().First(m => GbaCartridgeProfiles.Find(m)?.IsSingleGame == true);
            s.SelectProfile(singleProfiles);
            var singleRows = s.Rows().ToList();
            check(singleRows.Count == 1 && singleRows[0].Empty && !singleRows[0].Disabled && singleRows[0].Index == 0 && s.GameCount == 0,
                "L05: 单卡无游戏时应展示可点击的空白游戏 1 占位行，且 GameCount 仍为 0。");
            check(!s.CanReorder, "L03: 单卡模式不应允许拖拽排序。");

            // L03 + L06 + L07 + L09: GBA 合卡常规操作
            s.SelectProfile(Mode.BeggarFram);
            string rom1 = Path.Combine(tempDir, "b6_gba1.gba");
            string rom2 = Path.Combine(tempDir, "b6_gba2.gba");
            string rom3 = Path.Combine(tempDir, "b6_gba3.gba");
            File.WriteAllBytes(rom1, MakeSyntheticGbaRom("ALPHA", "AALP"));
            File.WriteAllBytes(rom2, MakeSyntheticGbaRom("BETA", "ABET"));
            File.WriteAllBytes(rom3, MakeSyntheticGbaRom("GAMMA", "AGAM"));
            s.ChooseMenu(0, null);
            check(s.UnanalyzedGbaProfileHint is null, "P1 #1: 已有菜单草稿时不应继续返回未分析占位提示。");
            s.Import([rom1, rom2, rom3]);

            check(s.CanReorder, "L03: GBA 合卡应允许拖拽排序。");
            check(s.MoveTo(0, 2), "L03: MoveTo(0, 2) 应成功移动。");
            var reordered = s.Rows().Where(r => r.Index >= 0 && !r.Empty).Select(r => r.Title).ToArray();
            check(reordered.Length == 3 && reordered[2].Contains("b6_gba1", StringComparison.OrdinalIgnoreCase),
                $"L03: 移动后首项应位于末尾。actual={string.Join(",", reordered)}");

            // L06: 单行 WAITCNT 切换
            check(s.CanToggleRowWaitcnt(0), "L06: 待写 GBA ROM 行应允许单行切换 WAITCNT。");
            bool before = s.Options(0).Waitcnt;
            bool after = s.ToggleRowWaitcnt(0);
            check(after != before && s.Options(0).Waitcnt == after, "L06: ToggleRowWaitcnt 应正确翻转当前行补丁状态。");

            // L07: 常规行完整 DetailTooltip
            var gbaRow = s.Rows().First(r => r.Index == 0);
            check(!string.IsNullOrWhiteSpace(gbaRow.DetailTooltip) && gbaRow.DetailTooltip.Contains("b6_gba"),
                $"L07: 常规行应包含完整 DetailTooltip。tip={gbaRow.DetailTooltip}");

            // L09: 容量摘要与单位换算
            var scan = new WaterCartScanResult
            {
                NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
                RawNorIdHex = "01 00 7E 22 28 22 01 22",
                ChipName = "S29GL01GS",
                IsChipRecognized = true,
                CapacitySummary = "128 MiB",
                Geometry = new NorGeometryInfo { DeviceSizeBytes = 128 * 1024 * 1024, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
            };
            ScanField.SetValue(s, scan);
            var cap = s.GetCapacitySummary();
            check(cap.PendingBytes >= 12L * 1024 * 1024, $"L09: GBA 3 个 4 MiB 桶待写容量换算应 >= 12 MiB，actual={cap.PendingBytes}");
            check(cap.LargestContiguousFreeBytes is > 0, $"L09: 应计算最大连续可用空间，actual={cap.LargestContiguousFreeBytes}");
            string capText = s.FormatCapacitySummaryText(cap);
            check(capText.Contains("MiB") && (capText.Contains("待写入") || capText.Contains("Pending")),
                $"L09: FormatCapacitySummaryText 应展示待写入容量。text={capText}");
        }

        // L04: 固定槽 ImportToFixedSlot 与禁用行拦截
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SetMode(true);
            s.SelectProfile(Mode.Mbc5EightMiB);
            string menuGb = Path.Combine(tempDir, "b6_menu.gb");
            string slot1Gb = Path.Combine(tempDir, "b6_slot1.gb");
            string slot2Gb = Path.Combine(tempDir, "b6_slot2.gb");
            File.WriteAllBytes(menuGb, MakeSyntheticGbRom("MENU", 0x80000));
            File.WriteAllBytes(slot1Gb, MakeSyntheticGbRom("SLOTONE", 0x80000));
            File.WriteAllBytes(slot2Gb, MakeSyntheticGbRom("SLOTTWO", 0x80000));

            var rep = s.ImportToFixedSlot([menuGb, slot1Gb, slot2Gb], targetSlot: 0);
            check(rep.AddedCount == 3 && rep.FailedFiles.Count == 0,
                $"L04: 从菜单槽 0 拖入 3 个文件应顺延填充槽 0/1/2。added={rep.AddedCount}, failed={rep.FailedFiles.Count} ({string.Join("; ", rep.FailedFiles.Select(f => $"{f.FileName}: {f.Reason}"))})");
            check(s.HasMenu && s.GameCount == 2, $"L04: 固定槽应包含菜单与 2 个游戏。hasMenu={s.HasMenu}, games={s.GameCount}");

            // P1 #3: 固定槽直接拖入 ZIP 应自动解压并写入槽位
            string zipPath = Path.Combine(tempDir, "b6_fixed_zip.zip");
            if (File.Exists(zipPath)) File.Delete(zipPath);
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("zipped_slot1.gb");
                using var es = entry.Open();
                byte[] romBytes = MakeSyntheticGbRom("ZIPSLOT", 0x80000);
                es.Write(romBytes, 0, romBytes.Length);
            }
            var zipRep = s.ImportToFixedSlot([zipPath], targetSlot: 1);
            var row0Title = s.Rows().FirstOrDefault(r => r.Index == 0)?.Title ?? "";
            check(zipRep.AddedCount == 1 && zipRep.FailedFiles.Count == 0 &&
                  (row0Title.Contains("zipped_slot1", StringComparison.OrdinalIgnoreCase) ||
                   row0Title.Contains("ZIPSLOT", StringComparison.OrdinalIgnoreCase)),
                $"P1 #3: 固定槽直接拖入 ZIP 应成功解压导入。added={zipRep.AddedCount}, failed={zipRep.FailedFiles.Count}, row0='{row0Title}'");

            var disabledRow = new GameRow(2, "Unavailable", "GB/GBC", "Merged", "", 0, "", "", "—", false, Empty: true, Disabled: true);
            check(!s.CanDropToRow(disabledRow, out string? reject) && !string.IsNullOrWhiteSpace(reject),
                "L04: CanDropToRow 必须拦截禁用行并返回原因。");
        }

        // L08: 存档详细占用状态标记
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SetMode(false);
            s.SelectProfile(Mode.WaterLinkSram);
            var game = new DetectedNorGameInfo { StartBucket = 1, EndBucket = 1, Title = "SAVE_TEST" };
            var scan = new WaterCartScanResult
            {
                NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
                RawNorIdHex = "01 00 7E 22 28 22 01 22",
                ChipName = "S29GL01GS",
                IsChipRecognized = true,
                Geometry = new NorGeometryInfo { DeviceSizeBytes = 128 * 1024 * 1024, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
                WlMapping = new WaterWlMappingInfo
                {
                    IsDetected = true,
                    Header = new WlMappingHeaderInfo { Magic = WaterWlMappingCodec.Magic, BucketOwnerCount = 2 },
                },
                WaterLinkSaveDataByEntrySlot = { [0] = true },
                WaterLinkSaveStatusTextByEntrySlot = { [0] = "●●●● ○○○○" },
            };
            scan.Games.Add(game);
            scan.Entries.Add(new WaterCartEntry
            {
                HeaderGame = game,
                WlRecord = new WlRomMapRecordInfo { EntrySlot = 0, LogicalBucketCount = 1, PhysicalBuckets = [1] },
            });
            s.ApplyScanForPreview(scan);
            s.SelectProfile(Mode.WaterLinkSram);
            var r = s.Rows().First(x => x.Index == 0);
            check(r.HasDetailedSaveDistribution && r.HasSaveData && r.Save.Contains("●●●●"),
                $"L08: 应透传详细存档占用分布与高亮标志。save={r.Save}, detailed={r.HasDetailedSaveDistribution}");
        }

        // L11: RollingLogBuffer 正序/倒序/原位替换/裁剪/清空
        {
            var fwd = new RollingLogBuffer(maxLines: 3, newestFirst: false);
            fwd.Append("a");
            fwd.AppendOrReplace("prog", "10%");
            fwd.AppendOrReplace("prog", "50%");
            check(fwd.Count == 2 && fwd.BuildText() == $"a{Environment.NewLine}50%",
                $"L11: 正序缓冲同 key 应原位替换末行。actual={fwd.BuildText()}");
            fwd.Append("b");
            fwd.Append("c");
            check(fwd.Count == 3 && !fwd.BuildText().StartsWith("a" + Environment.NewLine),
                "L11: 正序缓冲超出上限应裁剪最旧行。");
            fwd.Clear();
            check(fwd.Count == 0 && fwd.BuildText() == "", "L11: Clear 应清空日志缓冲。");

            var rev = new RollingLogBuffer(maxLines: 2, newestFirst: true);
            rev.Append("old");
            rev.AppendOrReplace("p", "1");
            rev.AppendOrReplace("p", "2");
            check(rev.Count == 2 && rev.BuildText() == $"2{Environment.NewLine}old",
                $"L11: 倒序缓冲同 key 应原位替换首行。actual={rev.BuildText()}");
        }

        // 第四节: WouldDeviceSwitchDiscardWorkspace & BuildPreviewMenuChoices & 词条核查
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SetMode(false);
            s.SelectProfile(Mode.BeggarFram);
            string rom1 = Path.Combine(tempDir, "b6_switch.gba");
            File.WriteAllBytes(rom1, MakeSyntheticGbaRom("SWITCH", "ASWT"));
            s.Import([rom1]);
            check(s.Changed, "设备切换预判前置: 导入后 Changed 应为 true。");
            var dmg = new DeviceChoice("COM5", "DMG02", ProgrammerModules.Dmg02, "DMG02");
            var mtp = new DeviceChoice("MTP::1", "CHDR", ProgrammerModules.WaterLinkMtp, "CHDR");
            var beggar = new DeviceChoice("COM4", "BEGGAR", ProgrammerModules.Beggar, "BEGGAR");
            check(s.WouldDeviceSwitchDiscardWorkspace(dmg), "切入 GBC 专用烧录器应预判丢弃 GBA 草稿。");
            check(s.WouldDeviceSwitchDiscardWorkspace(mtp), "切入 MTP 应预判丢弃非 CHDR 草稿。");
            check(!s.WouldDeviceSwitchDiscardWorkspace(beggar), "切入兼容 GBA 烧录器不应误报丢弃草稿。");

            var (menuItems, menuSel) = s.BuildPreviewMenuChoices();
            check(menuItems.Count >= 2 && menuItems[^1].IsCustom && menuSel >= 0,
                "BuildPreviewMenuChoices 应返回内置菜单选项并附带自定义菜单项。");
        }

        // L12 & L13 & 第六批双语词条核查
        {
            var prev = LocalizedText.CurrentLanguage;
            try
            {
                foreach (string lang in new[] { "zh_CN", "en_US" })
                {
                    LocalizedText.SetCurrent(LanguageService.Load(lang));
                    check(LocalizedText.T("dialog", "export_save_size_auto_plain", "").Length > 0, $"L13({lang}): 缺少 export_save_size_auto_plain。");
                    check(LocalizedText.T("log", "erase_entire_nor_done", "").Length > 0, $"L12({lang}): 缺少 erase_entire_nor_done。");
                    check(LocalizedText.T("value", "unlock_ppb_start", "").Length > 0, $"L12({lang}): 缺少 unlock_ppb_start。");
                    check(LocalizedText.T("value", "unlock_ppb_done", "").Length > 0, $"L12({lang}): 缺少 unlock_ppb_done。");
                    check(LocalizedText.T("client", "desk_clear_log", "").Length > 0, $"L11({lang}): 缺少 desk_clear_log。");
                    check(LocalizedText.T("mobile", "rtc_btn_edit", "").Length > 0, $"RTC({lang}): 缺少 rtc_btn_edit。");
                }
            }
            finally { LocalizedText.SetCurrent(prev); }
        }

        // CoreInstaller .zip 安全校验与拒绝测试（路径穿越 / 无效扩展名）
        {
            string coreRoot = Path.Combine(tempDir, "b6_cores");
            var installer = new CoreInstaller(coreRoot);
            string rid = CoreCatalog.GetCurrentRid();
            string ext = CoreCatalog.GetNativeExtension(rid);
            string evilZip = Path.Combine(tempDir, "evil_core.zip");
            using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry($"../escape{ext}");
                using var w = new StreamWriter(entry.Open());
                w.Write("not-a-binary");
            }
            var evilRes = installer.ImportLocalCore(evilZip);
            check(!evilRes.Succeeded, "CoreInstaller.ImportLocalCore 必须拒绝包含路径穿越条目的 .zip。");

            string badBinZip = Path.Combine(tempDir, "bad_bin_core.zip");
            using (var zip = ZipFile.Open(badBinZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry($"mgba_libretro{ext}");
                using var s = entry.Open();
                s.Write([0x00, 0x01, 0x02, 0x03]);
            }
            var badRes = installer.ImportLocalCore(badBinZip);
            check(!badRes.Succeeded, "CoreInstaller.ImportLocalCore 必须拒绝非法二进制格式的 .zip。");
        }

        // 合卡游戏按名称首字母排序（汉语拼音首字母 + 英文 A-Z + 数字自然序 + 正倒序切换 + UI 联动）
        {
            string[] rawTitles =
            [
                "塞尔达传说 缩小帽",
                "Zelda - The Minish Cap",
                "黄金太阳 10",
                "10 - 合金弹头",
                "口袋妖怪 绿宝石",
                "黄金太阳 2",
                "advance wars",
                "02 - 星之卡比",
                "恶魔城 晓月圆舞曲",
                "1 - 洛克人",
            ];
            string[] expectedAsc =
            [
                "1 - 洛克人",
                "02 - 星之卡比",
                "10 - 合金弹头",
                "advance wars",
                "Zelda - The Minish Cap",
                "恶魔城 晓月圆舞曲",
                "黄金太阳 2",
                "黄金太阳 10",
                "口袋妖怪 绿宝石",
                "塞尔达传说 缩小帽",
            ];
            string[] actualAsc = rawTitles.OrderBy(t => t, GbaMultiMenuBuilder.Services.GameTitleNaturalComparer.Ascending).ToArray();
            check(actualAsc.SequenceEqual(expectedAsc),
                $"首字母正序排序不符: {string.Join(" | ", actualAsc)}");
            string[] actualDesc = rawTitles.OrderBy(t => t, GbaMultiMenuBuilder.Services.GameTitleNaturalComparer.Descending).ToArray();
            check(actualDesc.SequenceEqual(expectedAsc.Reverse()),
                $"首字母倒序排序不符: {string.Join(" | ", actualDesc)}");

            string[] rawPaths =
            [
                "F:/ROMs/口袋妖怪.gba",
                "F:/ROMs/黄金太阳 10.gba",
                "F:/ROMs/黄金太阳.gba",
                "F:/ROMs/黄金太阳 2.gba",
                "F:/ROMs/恶魔城.gba",
            ];
            string[] sortedPaths = GbaMultiMenuBuilder.Services.RomArchiveImportService.SortPathsNaturally(rawPaths);
            check(sortedPaths.Select(Path.GetFileName).SequenceEqual(
                ["恶魔城.gba", "黄金太阳.gba", "黄金太阳 2.gba", "黄金太阳 10.gba", "口袋妖怪.gba"]),
                $"批量路径自然拼音排序不符: {string.Join(", ", sortedPaths.Select(Path.GetFileName))}");

            // GBA 合卡会话：卡内已有游戏 + 待导入游戏混排、存档槽跟随、选中行追踪及正反序自动切换
            string sortDir = Path.Combine(tempDir, "title_sort_roms");
            Directory.CreateDirectory(sortDir);
            string gbaH10 = Path.Combine(sortDir, "黄金太阳 10.gba");
            string gbaH2 = Path.Combine(sortDir, "黄金太阳 2.gba");
            File.WriteAllBytes(gbaH10, MakeSyntheticGbaRom("GOLDEN10", "AG10"));
            File.WriteAllBytes(gbaH2, MakeSyntheticGbaRom("GOLDEN2", "AG02"));

            using (var s = new Form1 { Confirm = _ => true })
            {
                s.SetMode(false);
                s.SelectProfile(Mode.GbaSingle);
                check(!s.CanSortGames, "单卡模式不应启用游戏排序。");

                s.SelectProfile(Mode.BeggarFram);
                var menuGame = new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "NS MULTIMENU", IsMenu = true };
                var g1 = new DetectedNorGameInfo { StartBucket = 1, EndBucket = 2, Title = "POKEMON", GameCode = "BPEE" };
                var g2 = new DetectedNorGameInfo { StartBucket = 3, EndBucket = 4, Title = "CASTLEVANIA", GameCode = "A2CE" };
                var m1 = new MenuItemConfigInfo { Index = 0, RomOffsetBlocks = 8, RomSizeBlocks = 16, SaveType = 2, SaveIndex = 3, Title = "口袋妖怪 绿宝石", TitleLength = 8 };
                var m2 = new MenuItemConfigInfo { Index = 1, RomOffsetBlocks = 24, RomSizeBlocks = 16, SaveType = 2, SaveIndex = 5, Title = "恶魔城 晓月圆舞曲", TitleLength = 8 };
                var scan = new WaterCartScanResult
                {
                    NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
                    RawNorIdHex = "01 00 7E 22 28 22 01 22",
                    ChipName = "S29GL01GS",
                    IsChipRecognized = true,
                    IsUniversalGbaMenuDetected = true,
                    Geometry = new NorGeometryInfo { DeviceSizeBytes = 128 * 1024 * 1024, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
                    MenuConfig = new WaterMenuConfigInfo
                    {
                        IsDetected = true,
                        Status = new MenuFlashStatusInfo { BatteryPresent = true, SectorSize = 128 * 1024, LastBootMenuIndex = 0 },
                        Items = [m1, m2],
                    },
                    Games = [menuGame, g1, g2],
                    Entries =
                    [
                        new WaterCartEntry { HeaderGame = g1, MenuItem = m1 },
                        new WaterCartEntry { HeaderGame = g2, MenuItem = m2 },
                    ],
                };
                s.ApplyScanForPreview(scan);
                s.SelectProfile(Mode.BeggarFram);
                s.Import([gbaH10, gbaH2]);
                check(s.CanSortGames && s.GameCount == 4, "GBA 合卡包含 4 个游戏时应允许按标题排序。");

                var firstSort = s.SortGamesByTitle(null, selectedIndex: 0); // 原第 0 项为 "口袋妖怪 绿宝石"
                var rowsAsc = s.Rows().Where(r => r.Index >= 0).ToArray();
                check(firstSort.Ascending && firstSort.OrderChanged && firstSort.NewSelectedIndex == 3,
                    $"首次点击应正序排列并追踪原选中项到索引 3，实际 asc={firstSort.Ascending}, idx={firstSort.NewSelectedIndex}");
                check(rowsAsc.Select(r => r.Title).SequenceEqual(
                    ["恶魔城 晓月圆舞曲", "黄金太阳 2", "黄金太阳 10", "口袋妖怪 绿宝石"]),
                    $"GBA 合卡正序结果不符: {string.Join(" | ", rowsAsc.Select(r => r.Title))}");
                check(rowsAsc[0].Installed && rowsAsc[0].Patches.Contains("06") &&
                      rowsAsc[3].Installed && rowsAsc[3].Patches.Contains("04"),
                    $"重排后卡内游戏的物理存档槽号必须随条目移动: row0={rowsAsc[0].Patches}, row3={rowsAsc[3].Patches}");

                var secondSort = s.SortGamesByTitle(null, selectedIndex: 3);
                var rowsDesc = s.Rows().Where(r => r.Index >= 0).ToArray();
                check(!secondSort.Ascending && secondSort.OrderChanged && secondSort.NewSelectedIndex == 0,
                    "已处于 A->Z 时再次点击应自动切换为 Z->A 倒序并更新选中索引。");
                check(rowsDesc.Select(r => r.Title).SequenceEqual(
                    ["口袋妖怪 绿宝石", "黄金太阳 10", "黄金太阳 2", "恶魔城 晓月圆舞曲"]),
                    $"GBA 合卡倒序结果不符: {string.Join(" | ", rowsDesc.Select(r => r.Title))}");
            }

            // GBC MBCX 自由合卡 & 固定槽位防误排
            string gbK = Path.Combine(sortDir, "口袋妖怪 水晶.gbc");
            string gbE = Path.Combine(sortDir, "恶魔城 漆黑前奏曲.gbc");
            string gbZ = Path.Combine(sortDir, "Zelda DX.gbc");
            File.WriteAllBytes(gbK, MakeSyntheticGbRom("CRYSTAL"));
            File.WriteAllBytes(gbE, MakeSyntheticGbRom("CASTLE"));
            File.WriteAllBytes(gbZ, MakeSyntheticGbRom("ZELDADX"));
            using (var s = new Form1 { Confirm = _ => true })
            {
                s.SetMode(true);
                s.SelectProfile(Mode.Mbc5EightMiB);
                check(!s.CanSortGames, "MBC5 固定槽位合卡不应允许自由排序。");

                s.SelectProfile(Mode.BeggarMaxSram);
                s.ChooseMenu(1, null);
                s.Import([gbK, gbZ, gbE]);
                var gbSort = s.SortGamesByTitle();
                var gbTitles = s.Rows().Where(r => r.Index >= 0).Select(r => r.Title).ToArray();
                check(gbSort.Ascending && gbTitles.SequenceEqual(["Zelda DX", "恶魔城 漆黑前奏曲", "口袋妖怪 水晶"]),
                    $"GBC MBCX 合卡排序结果不符: {string.Join(" | ", gbTitles)}");

                // 汉化扩容未补齐尾部 0xFF 的 GBC ROM（1.25 MiB 文件 + 0x148=0x06 声明 2 MiB，如塞尔达大地之章/时空之章）导入与镜像导出校验
                string zeldaUnpadded = Path.Combine(sortDir, "塞尔达传说-大地之章.gbc");
                byte[] unpadded125M = MakeSyntheticGbRom("ZELDA DIN", size: 0x140000);
                unpadded125M[0x148] = 0x06; // 头部声明 2 MiB (128 banks)，实际文件 1.25 MiB (80 banks)
                byte hdrSum = 0;
                for (int i = 0x134; i <= 0x14C; i++) hdrSum = unchecked((byte)(hdrSum - unpadded125M[i] - 1));
                unpadded125M[0x14D] = hdrSum;
                File.WriteAllBytes(zeldaUnpadded, unpadded125M);

                s.Clear();
                s.ChooseMenu(0, null);
                var zeldaReport = s.ImportWithReport([zeldaUnpadded]);
                check(zeldaReport.AddedCount == 1 && zeldaReport.FailedFiles.Count == 0,
                    $"1.25 MiB 扩容未补齐 GBC ROM 应允许正常导入 MAX 自由合卡，实际失败={zeldaReport.FailedFiles.Count}");
                check(s.GetCapacitySummary().AllocatedTotalBytes == 0x100000L + 0x200000L,
                    $"1.25 MiB (0x148=0x06) GBC ROM 在 MAX 合卡中应按 2 MiB 寻址窗口分配，实际={s.GetCapacitySummary().AllocatedTotalBytes}");
                string zeldaImg = Path.Combine(sortDir, "max_zelda_unpadded.gbc");
                s.ExportImage(zeldaImg, CancellationToken.None);
                byte[] exportedMax = File.ReadAllBytes(zeldaImg);
                check(exportedMax.Length == 0x300000 &&
                      exportedMax.AsSpan(0x100000, 0x140000).SequenceEqual(unpadded125M) &&
                      exportedMax.AsSpan(0x240000, 0xC0000).IndexOfAnyExcept((byte)0xFF) < 0,
                    $"包含未补齐扩容 GBC ROM 的 MAX 合卡镜像应按 1M 菜单 + 2M 寻址区生成并补齐尾部 0xFF，实际长度=0x{exportedMax.Length:X}");

                // 头部/大小异常不强拦：提醒并询问是否修复头部 + 重新计算校验和（同时保护用户原文件不被篡改）
                string truncatedGb = Path.Combine(sortDir, "custom_16k_bad_hdr.gbc");
                byte[] shortGb = MakeSyntheticGbRom("SHORT", size: 0x8000)[..0x4000];
                shortGb[0x104] ^= 0xFF; // 破坏任天堂 Logo
                shortGb[0x148] = 0xFE;  // 非法容量码
                shortGb[0x14D] ^= 0x55; // 破坏头部校验和
                File.WriteAllBytes(truncatedGb, shortGb);

                // 1) 用户选择「不修复，直接导入」(false)：不拦截，保留原头部字节导入
                int promptCount = 0;
                using (var keepSession = new Form1 { Confirm = _ => true, ConfirmRomHeaderRepair = _ => { promptCount++; return false; } })
                {
                    keepSession.SetMode(true);
                    keepSession.SelectProfile(Mode.BeggarMaxSram);
                    keepSession.ChooseMenu(0, null);
                    var keepRep = keepSession.ImportWithReport([truncatedGb]);
                    check(promptCount == 1 && keepRep.AddedCount == 1 && keepRep.FailedFiles.Count == 0,
                        $"选择不修复时应原样放行导入，prompt={promptCount}, added={keepRep.AddedCount}");
                    byte[] keptBytes = keepSession.ReadGame(0, CancellationToken.None);
                    check(keptBytes.SequenceEqual(shortGb), "选择不修复直接导入时应保持原始字节不变。");
                }

                // 2) 用户选择「修复头部并导入」(true)：在临时副本上恢复 Logo、修正 0x148、补齐 32 KiB 并重算 0x14D 与 0x14E-0x14F 全局校验，原文件不变
                string brokenZelda = Path.Combine(sortDir, "broken_zelda_125m.gbc");
                byte[] broken125M = unpadded125M.ToArray();
                broken125M[0x105] ^= 0xAA; // 破坏 Logo
                broken125M[0x148] = 0x05;  // 错写成 1 MiB（小于实际 1.25 MiB）
                broken125M[0x14D] ^= 0x33; // 破坏 0x14D 头校验
                File.WriteAllBytes(brokenZelda, broken125M);

                using (var repairSession = new Form1 { Confirm = _ => true, ConfirmRomHeaderRepair = _ => true })
                {
                    repairSession.SetMode(true);
                    repairSession.SelectProfile(Mode.BeggarMaxSram);
                    repairSession.ChooseMenu(0, null);
                    var repairRep = repairSession.ImportWithReport([brokenZelda]);
                    check(repairRep.AddedCount == 1, "选择修复头部并导入应成功加入工作区。");
                    check(File.ReadAllBytes(brokenZelda).SequenceEqual(broken125M),
                        "修复头部只能在工作区临时副本上进行，绝不能篡改用户磁盘上的原文件。");

                    byte[] fixedRom = repairSession.ReadGame(0, CancellationToken.None);
                    var healthAfter = GbaMultiMenuBuilder.Services.GameBoyRomHeaderService.InspectHealth(fixedRom);
                    ushort expectedGlobal = GbaMultiMenuBuilder.Services.GameBoyRomHeaderService.ComputeGlobalChecksum(fixedRom);
                    ushort actualGlobal = (ushort)((fixedRom[0x14E] << 8) | fixedRom[0x14F]);
                    check(!healthAfter.HasAnyIssue && fixedRom.Length == 0x200000 && fixedRom[0x148] == 0x06 && actualGlobal == expectedGlobal,
                        $"修复后应补齐至 2 MiB、0x148=0x06 且头校验与全局校验全部正确: len=0x{fixedRom.Length:X}, code=0x{fixedRom[0x148]:X2}, global=0x{actualGlobal:X4}/0x{expectedGlobal:X4}");
                }

                // 3) 用户在提醒弹窗点「取消」(null)：安静取消，不记为崩溃错误
                using (var cancelSession = new Form1 { Confirm = _ => true, ConfirmRomHeaderRepair = _ => null })
                {
                    cancelSession.SetMode(true);
                    cancelSession.SelectProfile(Mode.BeggarMaxSram);
                    cancelSession.ChooseMenu(0, null);
                    bool cancelledCleanly = false;
                    try { cancelSession.ImportWithReport([brokenZelda]); }
                    catch (OperationCanceledException) { cancelledCleanly = true; }
                    check(cancelledCleanly && cancelSession.GameCount == 0, "提醒弹窗点击取消时应安静取消导入。");
                }

                // 4) GBA 头部损坏同样支持提醒 + 一键修复 Logo / 0x96 / 0xBD 补码校验和
                string brokenGba = Path.Combine(sortDir, "broken_homebrew.gba");
                byte[] badGbaBytes = MakeSyntheticGbaRom("HOMEBREW", "AHBW", size: 0x20000);
                badGbaBytes[0x10] ^= 0xFF;
                badGbaBytes[0xB2] = 0x00;
                badGbaBytes[0xBD] ^= 0x77;
                File.WriteAllBytes(brokenGba, badGbaBytes);
                using (var gbaRepairSession = new Form1 { Confirm = _ => true, ConfirmRomHeaderRepair = _ => true })
                {
                    gbaRepairSession.SetMode(false);
                    gbaRepairSession.SelectProfile(Mode.BeggarFram);
                    gbaRepairSession.ChooseMenu(0, null);
                    gbaRepairSession.Import([brokenGba]);
                    byte[] fixedGba = gbaRepairSession.ReadGame(0, CancellationToken.None);
                    check(WaterCartScanner.HasValidGbaHeader(fixedGba) && File.ReadAllBytes(brokenGba).SequenceEqual(badGbaBytes),
                        "GBA 头部修复后应通过完整 GBA 头校验且不改动原文件。");
                }

                // 5) 批量导入多文件：勾选「对本批其余异常 ROM 执行相同操作」后只弹窗 1 次即可全部修复，且下一批重新恢复提示
                string brokenZelda2 = Path.Combine(sortDir, "broken_zelda_ages_125m.gbc");
                File.WriteAllBytes(brokenZelda2, broken125M);
                string brokenZelda3 = Path.Combine(sortDir, "broken_zelda_third_125m.gbc");
                File.WriteAllBytes(brokenZelda3, broken125M);
                int batchPrompts = 0;
                bool sawMultiFlag = false;
                using (var batchSession = new Form1
                {
                    Confirm = _ => true,
                    ConfirmRomHeaderRepairBatch = (_, isMulti) =>
                    {
                        batchPrompts++;
                        sawMultiFlag = isMulti;
                        return RomHeaderRepairChoice.RepairAllInBatch;
                    },
                })
                {
                    batchSession.SetMode(true);
                    batchSession.SelectProfile(Mode.BeggarMaxSram);
                    batchSession.ChooseMenu(0, null);
                    var batchRep = batchSession.ImportWithReport([brokenZelda, brokenZelda2]);
                    check(batchPrompts == 1 && sawMultiFlag && batchRep.AddedCount == 2,
                        $"批量导入勾选本批全部修复时只应询问 1 次并修复全部 2 个 ROM，实际 prompts={batchPrompts}, multi={sawMultiFlag}, added={batchRep.AddedCount}");
                    check(!GbaMultiMenuBuilder.Services.GameBoyRomHeaderService.InspectHealth(batchSession.ReadGame(0, CancellationToken.None)).HasAnyIssue &&
                          !GbaMultiMenuBuilder.Services.GameBoyRomHeaderService.InspectHealth(batchSession.ReadGame(1, CancellationToken.None)).HasAnyIssue,
                        "批量全部修复后列表内 2 个 ROM 的头部与校验均应修复完毕。");

                    // 下一批单独导入单文件时，批次记忆必须已重置且 isMulti=false
                    var nextSingleRep = batchSession.ImportWithReport([brokenZelda3]);
                    check(batchPrompts == 2 && !sawMultiFlag && nextSingleRep.AddedCount == 1,
                        $"下一批导入单文件时应重置批次记忆并按单文件提示，实际 prompts={batchPrompts}, multi={sawMultiFlag}");
                }
            }

            // WaterLink SPI 存档槽位移动提示校验
            var wlLogs = new List<string>();
            using (var s = new Form1 { Confirm = _ => true, Log = msg => wlLogs.Add(msg) })
            {
                s.SetMode(false);
                s.SelectProfile(Mode.WaterLinkSram);
                var gA = new DetectedNorGameInfo { StartBucket = 1, EndBucket = 1, Title = "ZELDA" };
                var gB = new DetectedNorGameInfo { StartBucket = 2, EndBucket = 2, Title = "ADVANCE" };
                var wlScan = new WaterCartScanResult
                {
                    NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
                    RawNorIdHex = "01 00 7E 22 28 22 01 22",
                    ChipName = "S29GL01GS",
                    IsChipRecognized = true,
                    Geometry = new NorGeometryInfo { DeviceSizeBytes = 128 * 1024 * 1024, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
                    WlMapping = new WaterWlMappingInfo
                    {
                        IsDetected = true,
                        Header = new WlMappingHeaderInfo { Magic = WaterWlMappingCodec.Magic, BucketOwnerCount = 3 },
                    },
                    WaterLinkSaveDataByEntrySlot = { [0] = true },
                    Games = [gA, gB],
                    Entries =
                    [
                        new WaterCartEntry { HeaderGame = gA, WlRecord = new WlRomMapRecordInfo { EntrySlot = 0, LogicalBucketCount = 1, PhysicalBuckets = [1] } },
                        new WaterCartEntry { HeaderGame = gB, WlRecord = new WlRomMapRecordInfo { EntrySlot = 1, LogicalBucketCount = 1, PhysicalBuckets = [2] } },
                    ],
                };
                s.ApplyScanForPreview(wlScan);
                s.SelectProfile(Mode.WaterLinkSram);
                var wlSort = s.SortGamesByTitle(true);
                check(wlSort.OrderChanged && wlLogs.Count >= 2,
                    "WaterLink 卡带移动含有 SPI 存档的已安装条目时应输出备份提示日志。");
            }

            // 桌面端 MainWindow 排序按钮状态与顶栏菜单不增删校验
            string uiCfg = Path.Combine(sortDir, "ui_theme.ini");
            var win = new MainWindow(discover: false, themeConfigPath: uiCfg);
            try
            {
                var topMenu = win.FindControl<Menu>("Commands")!;
                var sortBtn = win.FindControl<Button>("SortButton")!;
                var colTitle = win.FindControl<TextBlock>("ColTitle")!;
                check(topMenu.Items.Count == 5, $"桌面顶栏菜单数必须保持 5，实际={topMenu.Items.Count}");
                check(!sortBtn.IsEnabled, "空工作区时 SortButton 应禁用。");

                win.Session.SetMode(false);
                win.Session.SelectProfile(Mode.BeggarFram);
                win.Session.ChooseMenu(1, null);
                win.Session.Import([gbaH10, gbaH2]);
                win.Render();
                Dispatcher.UIThread.RunJobs();
                check(sortBtn.IsEnabled && sortBtn.Content?.ToString() == "A↓Z",
                    $"存在未排序多游戏时 SortButton 应启用并显示 A↓Z，实际={sortBtn.Content}");

                win.Session.SortGamesByTitle(true);
                win.Render();
                Dispatcher.UIThread.RunJobs();
                check(sortBtn.Content?.ToString() == "Z↑A" && (colTitle.Text?.Contains('↑') == true),
                    $"正序完成后 SortButton 应切换为 Z↑A 且表头带 ↑ 标记，实际 btn={sortBtn.Content}, col={colTitle.Text}");
            }
            finally
            {
                win.Close();
            }

            // 新增双语词条完整性核查
            var prevLang = LocalizedText.CurrentLanguage;
            try
            {
                foreach (string lang in new[] { "zh_CN", "en_US" })
                {
                    LocalizedText.SetCurrent(LanguageService.Load(lang));
                    check(LocalizedText.T("client", "desk_sort_title_tip", "").Length > 0, $"({lang}): 缺少 desk_sort_title_tip。");
                    check(LocalizedText.T("client", "desk_menu_sort_az", "").Length > 0, $"({lang}): 缺少 desk_menu_sort_az。");
                    check(LocalizedText.T("client", "desk_menu_sort_za", "").Length > 0, $"({lang}): 缺少 desk_menu_sort_za。");
                    check(LocalizedText.T("client", "log_sorted_az", "").Length > 0, $"({lang}): 缺少 log_sorted_az。");
                    check(LocalizedText.T("mobile", "btn_sort_title_az", "").Length > 0, $"({lang}): 缺少 btn_sort_title_az。");
                    check(LocalizedText.T("mobile", "btn_sort_title_za", "").Length > 0, $"({lang}): 缺少 btn_sort_title_za。");
                }
            }
            finally { LocalizedText.SetCurrent(prevLang); }
        }
    }
}
