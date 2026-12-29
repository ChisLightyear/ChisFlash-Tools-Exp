using System.IO.Compression;
using System.Reflection;
using ChisFlash.Preview.Distribution;
using ChisFlashWaterClient;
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
    }
}
