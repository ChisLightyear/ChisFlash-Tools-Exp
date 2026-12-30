using System.IO.Compression;
using System.Reflection;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class BurnConsistencyChecks
{
    private static readonly FieldInfo ScanField =
        typeof(Form1).GetField("currentScanResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo LastPortField =
        typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo WorkspaceRowsField =
        typeof(Form1).GetField("workspaceRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo LoadInstalledMethod =
        typeof(Form1).GetMethod("LoadInstalled", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo ChangedField =
        typeof(Form1).GetField("changed", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static byte[] MakeValidGbaRom(string title = "B3TEST", string code = "AB3E", int size = 0x10000, byte[]? saveTag = null)
    {
        byte[] rom = new byte[size];
        byte[] template = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "lk_multimenu.gba"));
        template.AsSpan(0, 0xC0).CopyTo(rom);
        System.Text.Encoding.ASCII.GetBytes(title.PadRight(12)[..12]).CopyTo(rom, 0xA0);
        System.Text.Encoding.ASCII.GetBytes(code.PadRight(4)[..4]).CopyTo(rom, 0xAC);
        byte sum = 0;
        for (int i = 0xA0; i <= 0xBC; i++) sum += rom[i];
        rom[0xBD] = unchecked((byte)(0 - sum - 0x19));
        if (saveTag is not null) saveTag.CopyTo(rom, 0x4000);
        return rom;
    }

    private static WaterCartScanResult MakeGbaScan(int capacityBytes = 32 << 20, bool withMenu = false) => new()
    {
        NorId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
        RawNorIdHex = "01 7E 22 22 22 01 22",
        ChipName = "S29GL256",
        IsChipRecognized = true,
        CapacitySummary = $"{capacityBytes >> 20} MiB",
        Geometry = new NorGeometryInfo
        {
            DeviceSizeBytes = capacityBytes,
            SectorSizeBytes = 128 * 1024,
            BufferWriteBytes = 64,
            IsCfiWindowBlank = false,
        },
        MenuConfig = withMenu
            ? new WaterMenuConfigInfo { IsDetected = true, Status = new MenuFlashStatusInfo { SectorSize = 0x20000, StatusAddress = 0x100000 } }
            : new WaterMenuConfigInfo(),
    };

    private static WaterCartScanResult MakeGbcScan(int capacityBytes = 32 << 20, bool withHeader = true) => new()
    {
        IsBeggarMaxGbcMode = true,
        HasBeggarMaxDirectoryHeaders = withHeader,
        GbcFlashId = [0x01, 0x7E, 0x22, 0x01],
        RawNorIdHex = "01 7E 22 01",
        ChipName = "S29GL256",
        IsChipRecognized = true,
        CapacitySummary = $"{capacityBytes >> 20} MiB",
        Geometry = new NorGeometryInfo
        {
            DeviceSizeBytes = capacityBytes,
            SectorSizeBytes = 128 * 1024,
            BufferWriteBytes = 64,
            IsCfiWindowBlank = false,
        },
    };

    private static void Bind(Form1 s, Mode profile, WaterCartScanResult scan, ProgrammerModule module, bool gb = false, string portName = "COM9")
    {
        s.SelectDevice(new DeviceChoice(portName, "B3-HW", module, "B3"));
        if (gb != s.IsGb) s.SetMode(gb);
        s.SelectProfile(profile);
        ScanField.SetValue(s, scan);
        LastPortField.SetValue(s, portName);
        LoadInstalledMethod.Invoke(s, [scan]);
    }

    public static void Run(Action<bool, string> check, string tempDir)
    {
        string cfgPath = AppConfigService.ConfigPath;
        bool hadCfg = File.Exists(cfgPath);
        byte[]? cfgBackup = hadCfg ? File.ReadAllBytes(cfgPath) : null;
        try
        {
            // M11: GBA 菜单偏好持久化（新会话可恢复，且扫描卡内不同菜单不会覆盖偏好）
            using (var s = new Form1 { Confirm = _ => true })
            {
                s.SelectProfile(Mode.BeggarFram);
                s.ChooseMenu(1); // NS Lite -> Simplified
                check(AppConfigService.LoadGbaMenuSelection() == "simplified",
                    "M11: 选择内置 NS Lite 菜单后应持久化为 simplified。");
            }
            using (var s2 = new Form1 { Confirm = _ => true })
            {
                check(s2.PreferredGbaMenuSelectionKey == "simplified",
                    "M11: 新会话应从配置恢复 GBA 菜单偏好。");
                var lkScan = MakeGbaScan(withMenu: true);
                lkScan.IsUniversalGbaMenuDetected = false;
                lkScan.IsSimplifiedNsGbaMenuDetected = false;
                Bind(s2, Mode.BeggarFram, lkScan, ProgrammerModules.Beggar);
                check(AppConfigService.LoadGbaMenuSelection() == "simplified",
                    "M11: 扫描到不同卡内菜单时不得覆写用户保存的菜单偏好。");
            }

            // M12: GBC 中英文菜单偏好持久化
            using (var s = new Form1 { Confirm = _ => true })
            {
                s.SetMode(true);
                s.SelectProfile(Mode.BeggarMaxSram);
                s.ChooseMenu(1); // 中文
                check(AppConfigService.LoadGbcMenuLanguage() == "zh",
                    "M12: 选择 GBC 中文菜单后应持久化为 zh。");
            }
            using (var s2 = new Form1 { Confirm = _ => true })
            {
                check(s2.PreferredGbcMenuChoiceIndex == 1,
                    "M12: 新会话应恢复 GBC 中文菜单偏好索引为 1。");
                s2.SetMode(true);
                s2.SelectProfile(Mode.BeggarMaxSram);
                check(s2.MenuName.Contains("中文", StringComparison.Ordinal),
                    "M12: 新会话未改草稿时 MenuName 应反映已保存的中文偏好。");
            }

            // M13: GBC 英文菜单重写专项确认
            using (var s = new Form1 { Confirm = _ => true })
            {
                var gbcScan = MakeGbcScan(withHeader: true);
                Bind(s, Mode.BeggarMaxSram, gbcScan, ProgrammerModules.Beggar, gb: true);
                s.ChooseMenu(0); // English
                var pre = s.PrepareBurnPreflight();
                check(pre.CanProceed && pre.RequiresGbcEnglishMenuConfirm &&
                      !string.IsNullOrWhiteSpace(pre.GbcEnglishConfirmMessage),
                    "M13: GBC MAX 选英文菜单烧录前预检必须要求英文菜单专项确认。");
            }

            // M22: WAITCNT 三态切换与默认值持久化
            using (var s = new Form1 { Confirm = _ => true })
            {
                string r1 = Path.Combine(tempDir, "b3_w1.gba");
                string r2 = Path.Combine(tempDir, "b3_w2.gba");
                File.WriteAllBytes(r1, MakeValidGbaRom("WAIT1", "AW1E"));
                File.WriteAllBytes(r2, MakeValidGbaRom("WAIT2", "AW2E"));
                s.SetDefaultWaitcntPatch(false, applyToPendingRows: false);
                check(!AppConfigService.LoadWaitcntPatchEnabled(), "M22: 默认 WAITCNT 开关应持久化为 false。");
                s.SelectProfile(Mode.BeggarFram);
                s.ChooseMenu(0);
                s.Import([r1, r2]);
                check(s.GetWorkspaceWaitcntCheckState() == false, "M22: 全部未勾选时三态应为 false。");
                s.Edit(0, "WAIT1", s.Options(0) with { Waitcnt = true });
                check(s.GetWorkspaceWaitcntCheckState() is null, "M22: 部分勾选时三态应为 null（半选）。");
                bool nextOn = s.ToggleAllWaitcntPatches();
                check(nextOn && s.GetWorkspaceWaitcntCheckState() == true && AppConfigService.LoadWaitcntPatchEnabled(),
                    "M22: 半选点全选应全开并持久化默认值为 true。");
                bool nextOff = s.ToggleAllWaitcntPatches();
                check(!nextOff && s.GetWorkspaceWaitcntCheckState() == false && !AppConfigService.LoadWaitcntPatchEnabled(),
                    "M22: 全开点切换应全关并持久化默认值为 false。");
            }

            // M23 / M24: FLASH1M 专用 SRAM 标签区分 & 隐藏 Batteryless 时改标题不误写 SkipBatterylessFor（零条件跳过）
            using (var s = new Form1 { Confirm = _ => true })
            {
                string f1mPath = Path.Combine(tempDir, "b3_f1m.gba");
                byte[] f1mRom = MakeValidGbaRom("F1MTEST", "AF1E", 0x10000);
                File.WriteAllBytes(f1mPath, f1mRom);
                s.SelectProfile(Mode.BeggarNoBattery);
                s.ChooseMenu(0);
                s.Import([f1mPath]);

                var rowsList = (System.Collections.IList)WorkspaceRowsField.GetValue(s)!;
                var rowObj = rowsList[0]!;
                var pendingItem = rowObj.GetType().GetProperty("PendingItem")!.GetValue(rowObj)!;
                var pType = pendingItem.GetType();
                pType.GetProperty("SramPatchTargetIdentifier")!.SetValue(pendingItem, "FLASH1M_V103");
                pType.GetProperty("ApplySramPatch")!.SetValue(pendingItem, true);

                var opts = s.Options(0);
                check(opts.CanSram && opts.IsFlash1MSram, "M23: FLASH1M 目标必须标记 IsFlash1MSram = true。");

                // P1-08: 强制让 Batteryless 不可安装（AlreadyPatched=true 且 CanInstallPayload=false），仅改标题不应写入 SkipBatterylessFor
                var skipBl = (HashSet<Mode>)pType.GetProperty("SkipBatterylessFor")!.GetValue(pendingItem)!;
                skipBl.Clear();
                var inspectProp = pType.GetProperty("PreparedBatterylessInspection")!;
                inspectProp.SetValue(pendingItem,
                    Activator.CreateInstance(inspectProp.PropertyType, [true, false, false]));
                var hiddenOpts = s.Options(0);
                check(!hiddenOpts.BatterylessSupported && !hiddenOpts.CanBatteryless,
                    "M24: 不可安装 payload 时 BatterylessSupported 必须为 false。");
                s.Edit(0, "F1MREN", hiddenOpts);
                check(!skipBl.Contains(Mode.BeggarNoBattery),
                    "P1-08: 隐藏 Batteryless 时仅编辑标题不得写入 SkipBatterylessFor。");
            }

            // M25: GBC 专用存档可选条件（仅电池且有效 RAM bank > 0 可选）
            using (var s = new Form1 { Confirm = _ => true })
            {
                byte[] gbNoRam = new byte[0x8000];
                File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_en.gb")).AsSpan(0, 0x150).CopyTo(gbNoRam);
                gbNoRam[0x147] = 0x1B; gbNoRam[0x148] = 0x00; gbNoRam[0x149] = 0x00; // battery flag, 0 RAM
                string noRamPath = Path.Combine(tempDir, "b3_noram.gbc");
                File.WriteAllBytes(noRamPath, gbNoRam);

                byte[] gbWithRam = gbNoRam.ToArray();
                gbWithRam[0x149] = 0x02; // 8 KiB RAM
                string withRamPath = Path.Combine(tempDir, "b3_withram.gbc");
                File.WriteAllBytes(withRamPath, gbWithRam);

                s.SetMode(true);
                s.SelectProfile(Mode.BeggarMaxSram);
                s.ChooseMenu(0);
                s.Import([noRamPath, withRamPath]);
                check(!s.Options(0).CanEditSave, "M25: 无 RAM bank 的 GBC ROM 不应允许切换独占存档。");
                check(s.Options(1).CanEditSave, "M25: 有电池且 RAM bank > 0 的 GBC ROM 应允许切换独占存档。");

                // P1-07: 替换已有共享存档的 GBC 卡内行时，新 Pending 行必须显式继承共享状态
                var sharedGbcScan = MakeGbcScan();
                sharedGbcScan.Entries.Add(new WaterCartEntry
                {
                    HeaderGame = new DetectedNorGameInfo { Title = "SHARED_OLD" },
                    RomOffsetBankOverride = 0x40,
                    RomBankCountOverride = 0x02,
                    HasBatteryOverride = true,
                    RamBankCountOverride = 1,
                    UsesSharedSaveOverride = true,
                });
                Bind(s, Mode.BeggarMaxSram, sharedGbcScan, ProgrammerModules.Beggar, gb: true);
                check(!s.Options(0).Dedicated, "M25: 替换前已安装共享存档行应显示为共享。");
                s.Import([withRamPath], replace: 0);
                check(!s.Options(0).Dedicated, "P1-07: 替换 GBC 共享存档行后必须继承共享状态（Dedicated=false）。");
            }

            // M26: D 卡内嵌存档检测（含 P1-09: MTP 会话优先离线导出）
            using (var s = new Form1 { Confirm = _ => true })
            {
                string gbaPath = Path.Combine(tempDir, "b3_emb.gba");
                File.WriteAllBytes(gbaPath, MakeValidGbaRom("EMBTEST", "AEME"));
                s.SelectProfile(Mode.BeggarFram);
                s.ChooseMenu(0);
                s.Import([gbaPath]);
                check(!s.HasEmbeddedDCardSave(0), "M26: 普通 ROM 不应标记存在 D 卡内嵌存档。");
                var rowsObj = (System.Collections.IList)WorkspaceRowsField.GetValue(s)!;
                var rowObj = rowsObj[0]!;
                var pendingObj = rowObj.GetType().GetProperty("PendingItem")!.GetValue(rowObj)!;
                var embProp = pendingObj.GetType().GetProperty("EmbeddedDCardSave")!;
                embProp.SetValue(pendingObj, new byte[64]);
                check(s.HasEmbeddedDCardSave(0) && s.ExportSave(0, null, default).Length == 64,
                    "M26: 含 D 卡内嵌存档的待写入行应支持离线导出。");

                // P1-09: MTP 模式下也必须离线返回内嵌存档
                s.SelectDevice(new DeviceChoice("MTP::TEST-EMB", "TEST-EMB", ProgrammerModules.WaterLinkMtp, "MTP"));
                s.Import([gbaPath]);
                var mtpRows = (System.Collections.IList)WorkspaceRowsField.GetValue(s)!;
                var mtpPending = mtpRows[0]!.GetType().GetProperty("PendingItem")!.GetValue(mtpRows[0])!;
                mtpPending.GetType().GetProperty("EmbeddedDCardSave")!.SetValue(mtpPending, new byte[32]);
                check(s.HasEmbeddedDCardSave(0) && s.ExportSave(0, null, default).Length == 32,
                    "P1-09: MTP 会话下待写入行内嵌 D 卡存档必须优先离线导出。");
            }

            // M27: 批量导入重复跳过 + 单个坏文件容错继续 + stableSourceKeys + 固定槽去重
            using (var s = new Form1 { Confirm = _ => true })
            {
                string good1 = Path.Combine(tempDir, "b3_good1.gba");
                string bad = Path.Combine(tempDir, "b3_bad.gba");
                string good2 = Path.Combine(tempDir, "b3_good2.gba");
                string good1Copy = Path.Combine(tempDir, "b3_good1_cached_copy.gba");
                string zipPath = Path.Combine(tempDir, "b3_dup.zip");
                File.WriteAllBytes(good1, MakeValidGbaRom("GOOD1", "AG1E"));
                File.WriteAllBytes(good1Copy, MakeValidGbaRom("GOOD1", "AG1E"));
                File.WriteAllBytes(bad, new byte[32]); // 过小坏文件
                File.WriteAllBytes(good2, MakeValidGbaRom("GOOD2", "AG2E"));
                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("zip_game.gba");
                    using var stream = entry.Open();
                    var zBytes = MakeValidGbaRom("ZIPG", "AZ1E");
                    stream.Write(zBytes, 0, zBytes.Length);
                }

                s.SelectProfile(Mode.BeggarFram);
                s.ChooseMenu(0);
                var stable1 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [good1] = "content://roms/good1" };
                var r1 = s.ImportWithReport([good1, bad, good2, zipPath], null, stable1);
                check(r1.AddedCount == 3 && r1.AddedNames.Count == 3 && !r1.AddedNames.Contains("b3_bad.gba") &&
                      r1.FailedFiles.Count == 1 && r1.SkippedDuplicates.Count == 0,
                    $"M27: 混入坏文件时应导入 3 个好文件并记录 1 个失败。actual=({r1.AddedCount},{r1.SkippedDuplicates.Count},{r1.FailedFiles.Count})");

                var stable2 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [good1Copy] = "content://roms/good1" };
                var r2 = s.ImportWithReport([good1Copy, zipPath], null, stable2);
                check(r2.AddedCount == 0 && r2.SkippedDuplicates.Count == 2,
                    $"P1-10: 不同缓存路径但相同稳定 URI 及 ZIP 成员重复导入应跳过 2 项。actual=({r2.AddedCount},{r2.SkippedDuplicates.Count})");

                // 固定槽重复去重
                byte[] gbSlotRom = new byte[0x8000];
                File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_en.gb")).AsSpan(0, 0x150).CopyTo(gbSlotRom);
                gbSlotRom[0x147] = 0x1B; gbSlotRom[0x148] = 0x00; gbSlotRom[0x149] = 0x02;
                string slotPath = Path.Combine(tempDir, "b3_fixed_dup.gbc");
                File.WriteAllBytes(slotPath, gbSlotRom);
                s.SetMode(true);
                s.SelectProfile(Mode.Mbc5EightMiB);
                var rf1 = s.ImportWithReport([slotPath]);
                var rf2 = s.ImportWithReport([slotPath]);
                check(rf1.AddedCount == 1 && rf2.AddedCount == 0 && rf2.SkippedDuplicates.Count == 1,
                    "P1-10: 固定槽模式重复导入同一文件应被跳过。");
            }

            // M28 / M29: 烧录前容量预检拦截与详细确认文案
            using (var s = new Form1 { Confirm = _ => true })
            {
                string smallPath = Path.Combine(tempDir, "b3_cap_small.gba");
                string bigPath = Path.Combine(tempDir, "b3_cap_big.gba");
                File.WriteAllBytes(smallPath, MakeValidGbaRom("CAP1", "AC1E", 0x10000));
                File.WriteAllBytes(bigPath, MakeValidGbaRom("CAP2", "AC2E", 0x500000)); // 5 MiB -> 8 MiB buckets
                var tinyScan = MakeGbaScan(capacityBytes: 8 << 20, withMenu: false);
                Bind(s, Mode.BeggarFram, tinyScan, ProgrammerModules.Beggar);
                s.ChooseMenu(0);
                s.Import([smallPath, bigPath]); // 4M menu + 4M + 8M = 16M > 8M
                var blocked = s.PrepareBurnPreflight();
                check(!blocked.CanProceed && !string.IsNullOrWhiteSpace(blocked.BlockedMessage),
                    "M28: 转换合卡总分配超出 NOR 容量时预检必须拦截。");

                var okScan = MakeGbaScan(capacityBytes: 32 << 20, withMenu: false);
                Bind(s, Mode.BeggarFram, okScan, ProgrammerModules.Beggar);
                s.ChooseMenu(0);
                s.Import([smallPath]);
                ChangedField.SetValue(s, true);
                var okPlan = s.PrepareBurnPreflight();
                check(okPlan.CanProceed && okPlan.ConfirmMessage.Contains("b3_cap_small.gba"),
                    "M29: 烧录确认文案必须包含待写入 ROM 文件名与摘要。");

                // P1-06: CFI 空白时转换草稿仍必须按 PlanningScan 容量拦超容
                var blankCfiScan = MakeGbaScan(capacityBytes: 0, withMenu: false);
                blankCfiScan.Geometry = new NorGeometryInfo { IsCfiWindowBlank = true, DeviceSizeBytes = 0, SectorSizeBytes = 0 };
                Bind(s, Mode.BeggarFram, blankCfiScan, ProgrammerModules.Beggar);
                s.CapacityMiB = 8;
                var planScan = s.ResolveWriteLayout(blankCfiScan);
                check(planScan.Geometry.DeviceSizeBytes == 8 << 20 && blankCfiScan.Geometry.DeviceSizeBytes == 0 &&
                    !ReferenceEquals(planScan.Nor, blankCfiScan.Nor) && ReferenceEquals(planScan.SourceScan, blankCfiScan) &&
                    !ReferenceEquals(planScan.SourceScan, new WaterCartScanResult().SourceScan),
                    "写入规划不可修改实测几何或借用其他扫描的身份");
                s.ChooseMenu(0);
                s.Import([smallPath, bigPath]); // 4+4+8 = 16M > 8M
                check(!s.PrepareBurnPreflight().CanProceed,
                    "P1-06: CFI 空白时转换草稿必须按 PlanningScan(CapacityMiB) 拦截超容。");

                // P1-05: 固定槽 8 MiB 目标镜像大于 4 MiB NOR 时必须拦截
                var tinyGbcScan = MakeGbcScan(capacityBytes: 4 << 20);
                Bind(s, Mode.Mbc5EightMiB, tinyGbcScan, ProgrammerModules.Beggar, gb: true);
                ChangedField.SetValue(s, true);
                check(!s.TryValidateWorkspaceCapacityForBurn(true, out _),
                    "P1-05: 固定槽目标镜像超 NOR 容量时必须拦截。");

                // P1-11: 清空后再加游戏，确认文案不得截断新增 ROM 明细
                var clearThenAddScan = MakeGbaScan(capacityBytes: 32 << 20, withMenu: true);
                Bind(s, Mode.BeggarFram, clearThenAddScan, ProgrammerModules.Beggar);
                s.Clear();
                var eraseSectors = typeof(Form1).GetMethod("PendingGbaWorkspaceEraseSectors", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var planForClear = clearThenAddScan.WithWriteGeometry(32 << 20, 0x20000);
                check(((uint[])eraseSectors.Invoke(s, [planForClear, null])!).Length > 0 &&
                    ((uint[])eraseSectors.Invoke(s, [MakeGbaScan(withMenu: true), null])!).Length == 0,
                    "清空任务必须跟随原扫描的规划副本，不能跨卡套用");
                planForClear.MenuConfig = new();
                check(clearThenAddScan.MenuConfig.IsDetected, "规划副本重新绑定目录时污染了实测数据");
                s.ChooseMenu(0);
                s.Import([smallPath]);
                var clearAddPlan = s.PrepareBurnPreflight();
                check(clearAddPlan.CanProceed && clearAddPlan.ConfirmMessage.Contains("b3_cap_small.gba"),
                    "P1-11: 清空后重新添加游戏时，确认文案必须保留新增 ROM 明细。");
            }

            // M30: 原已映射游戏转换合卡时提供保留/放弃选项，文案与实际行为一致，且放弃不误加 removedGbaGames
            using (var s = new Form1 { Confirm = _ => true })
            {
                string newPath = Path.Combine(tempDir, "b3_conv_new.gba");
                File.WriteAllBytes(newPath, MakeValidGbaRom("NEWG", "AN1E", 0x10000));
                var mappedScan = MakeGbaScan(capacityBytes: 12 << 20, withMenu: true);
                mappedScan.WlMapping = new WaterWlMappingInfo
                {
                    IsDetected = true,
                    Header = new WlMappingHeaderInfo { Magic = WaterWlMappingCodec.Magic, BucketOwnerCount = 3 },
                };
                var mappedEntry = new DetectedNorGameInfo { StartBucket = 1, EndBucket = 2, Title = "OLD_MAPPED" };
                mappedScan.Games.Add(mappedEntry);
                mappedScan.Entries.Add(new WaterCartEntry
                {
                    HeaderGame = mappedEntry,
                    WlRecord = new WlRomMapRecordInfo { EntrySlot = 0, LogicalBucketCount = 2, PhysicalBuckets = [1, 2] },
                });
                Bind(s, Mode.WaterLinkSram, mappedScan, ProgrammerModules.WaterLink);
                s.Remove(-1); // 移掉旧菜单，保留已映射游戏 OLD_MAPPED
                s.ChooseMenu(0); // 转合卡：4M menu + 8M kept = 12M
                s.Import([newPath]); // +4M new = 16M > 12M (only over when keeping old game!)
                var pre = s.PrepareBurnPreflight();
                check(pre.CanProceed && pre.GbaConversionChoice is { CurrentGameTitle: "OLD_MAPPED" } conv &&
                      !conv.KeepDetail.Contains("首个 4 MiB") && !conv.KeepDetail.Contains("first 4 MiB"),
                    "M30/P1-02: 仅因保留旧映射游戏超容时应弹选择框，且文案必须与实际整体搬移一致。");
                var keepOver = s.PrepareBurnPreflight(keepCurrentGbaGame: true);
                check(!keepOver.CanProceed, "M30: 选择保留旧游戏且超容时最终预检必须拦截。");
                var discardOk = s.PrepareBurnPreflight(keepCurrentGbaGame: false);
                check(discardOk.CanProceed && discardOk.ConfirmMessage.Contains("b3_conv_new.gba"),
                    "M30: 选择不保留旧游戏后容量足够时预检应放行。");

                // P0-01: 放弃旧游戏执行 Burn 前置剥离时不得加入 removedGbaGames
                var removedField = typeof(Form1).GetField("removedGbaGames", BindingFlags.Instance | BindingFlags.NonPublic)!;
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                try { s.Burn(cts.Token, keepCurrentGbaGame: false); } catch (OperationCanceledException) { }
                // 再以非取消方式让它在打开串口前触发剥离（此处仅确认未在移除阶段误加 removedGbaGames）
                var removedSet = (HashSet<WaterCartEntry>)removedField.GetValue(s)!;
                check(removedSet.Count == 0, "P0-01: 放弃旧游戏不得将其加入 removedGbaGames。");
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
