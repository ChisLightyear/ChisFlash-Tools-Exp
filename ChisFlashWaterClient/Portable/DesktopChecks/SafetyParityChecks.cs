using System.IO.Compression;
using System.Reflection;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using GbaMultiMenuBuilder.Services;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class SafetyParityChecks
{
    private static readonly FieldInfo ScanField =
        typeof(Form1).GetField("currentScanResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo LastPortField =
        typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo RemovedGbaField =
        typeof(Form1).GetField("removedGbaGames", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo GbaMenuRemovedField =
        typeof(Form1).GetField("gbaMenuRemoved", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo HasClearMethod =
        typeof(Form1).GetMethod("HasPendingGbaWorkspaceClear", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo LoadInstalledMethod =
        typeof(Form1).GetMethod("LoadInstalled", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static WaterCartScanResult MakeWritableGbaScan(bool dualDie = false, int capacityBytes = 128 << 20, string? headGameTitle = null)
    {
        var scan = new WaterCartScanResult
        {
            NorId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
            RawNorIdHex = "01 7E 22 22 22 01 22",
            ChipName = dualDie ? "S70GL02GS" : "S29GL01GS",
            IsChipRecognized = true,
            CapacitySummary = $"{capacityBytes >> 20} MiB",
            Geometry = new NorGeometryInfo
            {
                DeviceSizeBytes = capacityBytes,
                SectorSizeBytes = 128 * 1024,
                BufferWriteBytes = 64,
                IsS70Gl02GsDualDie = dualDie,
                IsCfiWindowBlank = false,
            },
        };
        if (headGameTitle is not null)
        {
            var game = new DetectedNorGameInfo
            {
                StartBucket = 0,
                EndBucket = 0,
                Title = headGameTitle,
                GameCode = "TEST",
            };
            scan.Games.Add(game);
            scan.Entries.Add(new WaterCartEntry { HeaderGame = game, SourceTextOverride = "GBA NOR" });
        }
        return scan;
    }

    private static WaterCartScanResult MakeWritableGbcScan(int capacityBytes = 32 << 20, bool isVfhram = false)
    {
        var scan = MakeWritableGbaScan(dualDie: false, capacityBytes: capacityBytes);
        scan.IsBeggarMaxGbcMode = true;
        scan.GbcFlashId = [0x01, 0x7E, 0x22, 0x01];
        scan.IsVfhram = isVfhram;
        return scan;
    }

    private static void AttachMockScan(Form1 s, WaterCartScanResult scan, string portName = "COM9", ProgrammerModule? module = null)
    {
        s.SelectDevice(new DeviceChoice(portName, "TEST-HW", module ?? ProgrammerModules.Beggar, "TEST"));
        ScanField.SetValue(s, scan);
        LastPortField.SetValue(s, portName);
        LoadInstalledMethod.Invoke(s, [scan]);
    }

    private static void BindPortAndScan(Form1 s, Mode profile, WaterCartScanResult scan, bool gb = false, string portName = "COM9", ProgrammerModule? module = null)
    {
        s.SelectDevice(new DeviceChoice(portName, "TEST-HW", module ?? ProgrammerModules.Beggar, "TEST"));
        if (gb != s.IsGb) s.SetMode(gb);
        s.SelectProfile(profile);
        ScanField.SetValue(s, scan);
        LastPortField.SetValue(s, portName);
        LoadInstalledMethod.Invoke(s, [scan]);
    }

    private static void ExpectThrows<TEx>(Action action, string message) where TEx : Exception
    {
        try { action(); }
        catch (TEx) { return; }
        throw new InvalidOperationException(message);
    }

    public static void Run(Action<bool, string> check, string tempDir)
    {
        string FileAt(string name) => Path.Combine(tempDir, name);
        byte[] Asset(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", name));

        // 构造可复用的最小 GBA / GBC ROM 文件
        byte[] gbaRom = new byte[0x10000];
        Asset("menu_NS.gba").AsSpan(0, 192).CopyTo(gbaRom);
        GbaRomHeaderTitle.Write(gbaRom, "SAFE TEST");
        string gbaPathA = FileAt("safety_alpha.gba");
        string gbaPathB = FileAt("safety_beta.gba");
        File.WriteAllBytes(gbaPathA, gbaRom);
        File.WriteAllBytes(gbaPathB, gbaRom);

        byte[] gbRom = new byte[0x8000];
        Asset("menu_en.gb").AsSpan(0, 0x150).CopyTo(gbRom);
        gbRom[0x147] = 0x1B;
        gbRom[0x148] = 0x00;
        gbRom[0x149] = 0x02;
        string gbPathA = FileAt("safety_gb_a.gbc");
        string gbPathB = FileAt("safety_gb_b.gbc");
        File.WriteAllBytes(gbPathA, gbRom);
        File.WriteAllBytes(gbPathB, gbRom);

        // H01: 全片擦除二段确认（GBA 单片 / 双 Die / GBC）
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectProfile(Mode.BeggarFram);
            AttachMockScan(s, MakeWritableGbaScan(dualDie: false, capacityBytes: 128 << 20));
            var p1 = s.PlanMaintenance(Maintenance.EraseNor);
            check(p1.Allowed && p1.IsDestructive && p1.RequiresFinalConfirm &&
                  !string.IsNullOrWhiteSpace(p1.FinalMessage) &&
                  p1.CapacityMiB == 128 && p1.TargetCount == 1 && p1.TargetMask == 0x1 &&
                  p1.PrimaryMessage.Contains("128") && p1.PrimaryMessage.Contains("0x1"),
                "H01: GBA 单片全擦计划应包含容量、目标数、mask 与二次最终确认。");

            AttachMockScan(s, MakeWritableGbaScan(dualDie: true, capacityBytes: 256 << 20));
            var p2 = s.PlanMaintenance(Maintenance.EraseNor);
            check(p2.Allowed && p2.RequiresFinalConfirm && p2.TargetCount == 2 && p2.TargetMask == 0x3,
                "H01: BeggarLegacy 下双 Die 02G 全擦目标数应为 2、mask=0x3。");

            BindPortAndScan(s, Mode.BeggarMaxSram, MakeWritableGbcScan(capacityBytes: 32 << 20), gb: true);
            var p3 = s.PlanMaintenance(Maintenance.EraseNor);
            check(p3.Allowed && p3.RequiresFinalConfirm && p3.PrimaryMessage.Contains("32"),
                $"H01: GBC 全擦计划应包含二次确认和容量说明。actual: Allowed={p3.Allowed}, Final={p3.RequiresFinalConfirm}, Blocked={p3.BlockedReason}, Msg={p3.PrimaryMessage}");
        }

        // H02: 擦除配置的卡型限制（单卡 / 1.0V / 固定槽 / RTC / MIX / VFHRAM / CHDR / 正版 / MTP）
        foreach (var blockedMode in new[]
                 {
                     Mode.ChisFlash12V, Mode.ChisFlash10, Mode.ChisFlash12L, Mode.WaterLinkChdr,
                 })
        {
            using var s = new Form1 { Confirm = _ => true };
            s.SelectProfile(blockedMode);
            AttachMockScan(s, MakeWritableGbaScan());
            check(!s.CanMaintain(Maintenance.EraseConfiguration, out _),
                $"H02: 卡型 {blockedMode} 应禁止擦除配置。");
            ExpectThrows<InvalidOperationException>(() => s.Maintain(Maintenance.EraseConfiguration, default),
                $"H02: 卡型 {blockedMode} 后台调用 Maintain(EraseConfiguration) 必须抛异常。");
        }
        foreach (var blockedGbMode in new[]
                 {
                     Mode.Mbc5EightMiB, Mode.GbcSixteenInOne, Mode.MbcxRtcThirtyTwoMiB, Mode.FcMbcx, Mode.Vfhram,
                 })
        {
            using var s = new Form1 { Confirm = _ => true };
            BindPortAndScan(s, blockedGbMode, MakeWritableGbcScan(capacityBytes: 32 << 20, isVfhram: blockedGbMode == Mode.Vfhram), gb: true);
            check(!s.CanMaintain(Maintenance.EraseConfiguration, out _),
                $"H02: GB/MIX 卡型 {blockedGbMode} 应禁止擦除配置。");
            ExpectThrows<InvalidOperationException>(() => s.Maintain(Maintenance.EraseConfiguration, default),
                $"H02: GB/MIX 卡型 {blockedGbMode} 后台调用 Maintain(EraseConfiguration) 必须抛异常。");
        }
        foreach (var allowedMode in new[] { Mode.BeggarFram, Mode.WaterLinkSram })
        {
            using var s = new Form1 { Confirm = _ => true };
            BindPortAndScan(s, allowedMode, MakeWritableGbaScan());
            check(s.CanMaintain(Maintenance.EraseConfiguration, out _),
                $"H02: 合卡卡型 {allowedMode} 应允许擦除配置。");
        }
        using (var s = new Form1 { Confirm = _ => true })
        {
            BindPortAndScan(s, Mode.BeggarMaxSram, MakeWritableGbcScan(capacityBytes: 32 << 20), gb: true);
            check(s.CanMaintain(Maintenance.EraseConfiguration, out _),
                "H02: GBC 自由合卡 BeggarMaxSram 应允许擦除配置。");
        }

        // H02 补充: 已检出 CHDR 后即使手动切到普通合卡卡型仍必须禁止擦除配置
        using (var s = new Form1 { Confirm = _ => true })
        {
            var chdrScan = MakeWritableGbaScan();
            chdrScan.ChdrDirectory = new ChdrDirectory { Seq = 1, NextOrder = 1, MenuSize = 0x10000, MenuFileName = "menu.gba" };
            BindPortAndScan(s, Mode.BeggarFram, chdrScan);
            check(!s.CanMaintain(Maintenance.EraseConfiguration, out _),
                "H02: 已检出 CHDR 时即使手动切到 BeggarFram 也必须禁止擦除配置。");
        }

        // H03: 擦配置前提示头部游戏名与地址（含 CHM1 0x140000 本地存档警告）
        using (var s = new Form1 { Confirm = _ => true })
        {
            BindPortAndScan(s, Mode.BeggarFram, MakeWritableGbaScan(headGameTitle: "HEAD_HERO"));
            var plan = s.PlanMaintenance(Maintenance.EraseConfiguration);
            check(plan.Allowed && plan.IsDestructive &&
                  plan.PrimaryMessage.Contains("HEAD_HERO") &&
                  plan.PrimaryMessage.Contains("0x000000") &&
                  plan.PrimaryMessage.Contains("0x3FFFFF"),
                "H03: GBA 擦配置提示应包含头部游戏名、起始地址与 0x000000-0x3FFFFF 范围。");

            var chm1Scan = MakeWritableGbaScan(headGameTitle: "CHM1_HEAD");
            chm1Scan.IsChm1 = true;
            BindPortAndScan(s, Mode.Chm1, chm1Scan);
            var chm1Plan = s.PlanMaintenance(Maintenance.EraseConfiguration);
            check(chm1Plan.Allowed && chm1Plan.PrimaryMessage.Contains("0x140000"),
                "H03: CHM1 擦配置提示应明确警告 0x140000 本地 NOR 存档区将被清除。");

            BindPortAndScan(s, Mode.BeggarMaxSram, MakeWritableGbcScan(capacityBytes: 32 << 20), gb: true);
            var gbPlan = s.PlanMaintenance(Maintenance.EraseConfiguration);
            check(gbPlan.Allowed && gbPlan.PrimaryMessage.Contains("0x000000-0x0FFFFF"),
                "H03: GBC 擦配置提示应包含 0x000000-0x0FFFFF。");
        }

        // H04: 仅删除映射 vs 移除游戏
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectProfile(Mode.BeggarFram);
            var scan = MakeWritableGbaScan();
            var item0 = new MenuItemConfigInfo { Index = 0, Title = "MAP_ONE", RomOffsetBlocks = 8, RomSizeBlocks = 8, SaveType = 1, SaveIndex = 0 };
            var entry0 = new WaterCartEntry { MenuItem = item0 };
            scan.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [item0],
                Status = new MenuFlashStatusInfo { BatteryPresent = true, SectorSize = 0x20000, ExplicitSaveAreaAddress = 0x200000 },
            };
            scan.Entries.Add(entry0);
            AttachMockScan(s, scan);
            check(s.CanDeleteMappingOnly(0), "H04: 卡内映射游戏应支持仅删除映射。");
            check(s.DescribeDeleteMappingOnly(0).Length > 0, "H04: 应生成仅删除映射确认说明。");
            s.DeleteMappingOnly(0);
            var removedList = (HashSet<WaterCartEntry>)RemovedGbaField.GetValue(s)!;
            check(s.GameCount == 0 && removedList.Count == 0 && s.Changed,
                "H04: 仅删除映射应移除列表行且不得加入 removedGbaGames。");

            // 对比 Remove(0) 会加入 removedGbaGames
            AttachMockScan(s, scan);
            s.Remove(0);
            removedList = (HashSet<WaterCartEntry>)RemovedGbaField.GetValue(s)!;
            check(removedList.Count == 1, "H04: 普通 Remove(0) 仍应将映射游戏加入 removedGbaGames。");
        }

        // H05 & H06: 物理芯片存档状态与活动存档禁止误清 NOR 归档槽
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectProfile(Mode.BeggarFram);
            var scan = MakeWritableGbaScan();
            var item0 = new MenuItemConfigInfo { Index = 0, Title = "ACTIVE_SAVE", RomOffsetBlocks = 8, RomSizeBlocks = 8, SaveType = 1, SaveIndex = 0 };
            var item1 = new MenuItemConfigInfo { Index = 1, Title = "ARCHIVED_SAVE", RomOffsetBlocks = 16, RomSizeBlocks = 8, SaveType = 1, SaveIndex = 1 };
            var entry0 = new WaterCartEntry { MenuItem = item0 };
            var entry1 = new WaterCartEntry { MenuItem = item1 };
            scan.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [item0, item1],
                Status = new MenuFlashStatusInfo
                {
                    BatteryPresent = true,
                    LastBootSaveType = 1,
                    LastBootSaveIndex = 0,
                    LastBootMenuIndex = 0,
                    SramBankType = 0,
                    SectorSize = 0x20000,
                    ExplicitSaveAreaAddress = 0x200000,
                },
            };
            scan.Entries.Add(entry0);
            scan.Entries.Add(entry1);
            AttachMockScan(s, scan, module: ProgrammerModules.Beggar);

            var chip = s.DescribeChipSave();
            check(chip.CanExport && chip.CanImport && chip.CanClear &&
                  chip.EntryTitle == "ACTIVE_SAVE" && chip.SaveSizeBytes == 0x10000,
                "H05: 应正确识别当前活动物理 SRAM/FRAM 芯片存档。");
            check(s.CanOperateChipSaveForRow(0) && !s.CanOperateChipSaveForRow(1),
                "H05: 仅活动行应显示右键芯片存档操作。");
            check(!s.CanClearEntrySave(0, out var blockedReason) && blockedReason.Length > 0,
                "H06: 活动游戏应禁止清空 NOR 归档槽。");
            check(s.CanClearEntrySave(1, out _),
                "H06: 非活动游戏应允许清空 NOR 归档槽。");
            ExpectThrows<InvalidOperationException>(() => s.ClearSave(0),
                "H06: 后台调用 ClearSave(活动游戏) 必须抛异常拦截。");

            // H06 补充: CHM1 活动归档槽同样禁止清空
            scan.IsChm1 = true;
            BindPortAndScan(s, Mode.Chm1, scan, module: ProgrammerModules.Beggar);
            check(!s.CanClearEntrySave(0, out _) && s.CanClearEntrySave(1, out _),
                "H06: CHM1 活动存档槽同样应禁止清空，非活动槽保持允许。");
            ExpectThrows<InvalidOperationException>(() => s.ClearSave(0),
                "H06: CHM1 后台调用 ClearSave(活动游戏) 必须抛异常拦截。");
        }

        // H07 & H08: 导入风险提示与按介质清空说明
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectProfile(Mode.BeggarFram);
            var targetType = typeof(Form1).GetNestedType("SelectedSaveTargetInfo", BindingFlags.NonPublic)!;
            var storageKindType = typeof(Form1).GetNestedType("SelectedSaveStorageKind", BindingFlags.NonPublic)!;
            var buildImportMethod = typeof(Form1).GetMethod("BuildSaveImportConfirmation", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var buildClearMethod = typeof(Form1).GetMethod("BuildSaveClearConfirmation", BindingFlags.Instance | BindingFlags.NonPublic)!;

            object MakeTarget(WaterCartEntry entry, string kindName, int entrySlot = 0, int saveLength = 0, uint saveAddress = 0, int? saveSlotIndex = null, string source = "")
            {
                var obj = Activator.CreateInstance(targetType)!;
                targetType.GetProperty("Entry")!.SetValue(obj, entry);
                targetType.GetProperty("Kind")!.SetValue(obj, Enum.Parse(storageKindType, kindName));
                targetType.GetProperty("EntrySlot")!.SetValue(obj, entrySlot);
                targetType.GetProperty("SaveLength")!.SetValue(obj, saveLength);
                targetType.GetProperty("SaveAddress")!.SetValue(obj, saveAddress);
                targetType.GetProperty("SaveSlotIndex")!.SetValue(obj, saveSlotIndex);
                targetType.GetProperty("SourceDescription")!.SetValue(obj, source);
                return obj;
            }

            var flashTarget = MakeTarget(
                new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { Title = "FLASH_GAME" } },
                "BeggarFlash", saveLength: 0x10000, source: "FLASH chip");
            string flashMsg = (string)buildImportMethod.Invoke(s, ["COM9", "demo.sav", flashTarget, 0x20000, 0x20000, 0x10000])!;
            check(flashMsg.Contains("FLASH") && (flashMsg.Contains("只导入前") || flashMsg.Contains("Only the first")),
                "H07: 导入提示应包含超长截断与 FLASH 整片擦除警告。");

            var maxSharedTarget = MakeTarget(
                new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { Title = "MAX_GAME" }, UsesSharedSaveOverride = true },
                "BeggarMaxRamSlot", entrySlot: 1, saveLength: 0x8000, source: "MAX SRAM");
            string maxMsg = (string)buildImportMethod.Invoke(s, ["COM9", "short.sav", maxSharedTarget, 0x2000, 0x2000, 0x2000])!;
            check(maxMsg.Contains("FF") && (maxMsg.Contains("同一 SRAM") || maxMsg.Contains("sharing this SRAM")),
                "H07: MAX 共享 SRAM 短文件导入提示应包含尾填 FF 与覆盖共享存档警告。");

            var wlClearTarget = MakeTarget(
                new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { Title = "WL_GAME" } },
                "WaterLinkLogicalSlot", entrySlot: 2, saveLength: 0x20000);
            var legacyClearTarget = MakeTarget(
                new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { Title = "LEG_GAME" } },
                "LegacyFlashSlot", saveSlotIndex: 3, saveAddress: 0x240000);
            var blClearTarget = MakeTarget(
                new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { Title = "BL_GAME" } },
                "BatterylessRomTail", saveAddress: 0x700000, saveLength: 0x10000);
            var maxSharedClearTarget = MakeTarget(
                new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { Title = "MAX_SHARED" }, UsesSharedSaveOverride = true },
                "BeggarMaxRamSlot", entrySlot: 1, saveLength: 0x8000);
            string wlClear = (string)buildClearMethod.Invoke(s, ["COM9", wlClearTarget])!;
            string legacyClear = (string)buildClearMethod.Invoke(s, ["COM9", legacyClearTarget])!;
            string blClear = (string)buildClearMethod.Invoke(s, ["COM9", blClearTarget])!;
            string maxSharedClear = (string)buildClearMethod.Invoke(s, ["COM9", maxSharedClearTarget])!;
            check(wlClear.Contains("#003") && legacyClear.Contains("0x240000") && blClear.Contains("0x700000-0x70FFFF") &&
                  (maxSharedClear.Contains("共享 SRAM") || maxSharedClear.Contains("shared SRAM")),
                "H08: 清空存档说明应按 WL/Legacy/Batteryless/MAX共享SRAM 展示精确槽位、地址与风险。");
        }

        // H09 & 延迟断电提醒
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectProfile(Mode.ChisFlash10);
            AttachMockScan(s, MakeWritableGbaScan());
            check(s.ShouldSkipAutoRescanAfterBurn, "H09: 1.0V 应跳过烧录后自动重扫。");
            s.CompleteBurnPostStateForSkippedRescan();
            check(s.Scan is null, "H09: 1.0V 烧录后应清除旧分析状态。");

            s.SelectProfile(Mode.ChisFlash12L);
            check(!string.IsNullOrWhiteSpace(s.BuildDelayedPowerOffBurnNotice()),
                "延迟断电卡带 1.2L 应生成共享延迟断电提醒。");
            s.SelectProfile(Mode.BeggarFram);
            check(s.BuildDelayedPowerOffBurnNotice() is null,
                "普通卡带 BeggarFram 不应生成延迟断电提醒。");
        }

        // H11: 撤销待写入草稿菜单后恢复原单卡
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectProfile(Mode.BeggarFram);
            AttachMockScan(s, MakeWritableGbaScan(headGameTitle: "ORIG_SINGLE"));
            check(s.HeadAtRisk, "H11: 单卡扫描初始应处于 HeadAtRisk 状态。");
            s.ChooseMenu(0);
            s.AcknowledgeHead();
            check(!s.HeadAtRisk && s.HasMenu, "H11: 添加草稿菜单并确认后 HeadAtRisk 应清除。");
            s.Remove(-1);
            check(!s.HasMenu && s.HeadAtRisk && s.GameCount == 1 &&
                  s.Rows().Single(r => r.Index >= 0 && !r.Empty && !r.Disabled).Title == "ORIG_SINGLE" &&
                  !(bool)GbaMenuRemovedField.GetValue(s)! &&
                  !(bool)HasClearMethod.Invoke(s, null)!,
                "H11: 撤销草稿菜单后应恢复原单卡条目与 HeadAtRisk 且不触发菜单移除或清空。");

            // 未烧录单卡转合卡且已含 1 个新游戏时撤销草稿菜单也应阻止（避免恢复原单卡后变无菜单 2 游戏）
            s.ChooseMenu(0);
            s.AcknowledgeHead();
            s.Import([gbaPathA]);
            ExpectThrows<InvalidOperationException>(() => s.Remove(-1),
                "H11: 原单卡草稿菜单下已导入 1 个新游戏时撤销菜单应抛异常。");
            s.Import([gbaPathB]);
            ExpectThrows<InvalidOperationException>(() => s.Remove(-1),
                "H11: 草稿菜单下有 2 个游戏时撤销菜单应抛异常。");
        }

        // H04 + H11 组合: 仅删除映射后添加并撤销草稿菜单不应丢失 Changed 脏状态
        using (var s = new Form1 { Confirm = _ => true })
        {
            var scan = MakeWritableGbaScan();
            var item0 = new MenuItemConfigInfo { Index = 0, Title = "KEEP_ME", RomOffsetBlocks = 8, RomSizeBlocks = 8 };
            var item1 = new MenuItemConfigInfo { Index = 1, Title = "DROP_MAP", RomOffsetBlocks = 16, RomSizeBlocks = 8 };
            scan.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [item0, item1],
                Status = new MenuFlashStatusInfo { BatteryPresent = false, SectorSize = 0x20000, ExplicitSaveAreaAddress = 0x200000 },
            };
            scan.Entries.Add(new WaterCartEntry { MenuItem = item0 });
            scan.Entries.Add(new WaterCartEntry { MenuItem = item1 });
            BindPortAndScan(s, Mode.BeggarFram, scan);
            s.DeleteMappingOnly(1);
            s.ChooseMenu(0);
            s.Remove(-1);
            check(s.Changed && s.GameCount == 1, "H04+H11: 仅删映射后再撤销草稿菜单仍必须保留 Changed=true。");
        }

        // H12: 双固定槽布局互切保留
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SetMode(true);
            s.SelectProfile(Mode.Mbc5EightMiB);
            s.Import([gbPathA]);
            check(s.GameCount == 1 && s.Changed, "H12: MBC5 8M 导入后应有 1 个待写游戏。");
            s.SelectProfile(Mode.GbcSixteenInOne);
            check(s.GameCount == 0 && !s.Changed, "H12: 切换到空 MAX 32M 时应为 0 游戏且未修改。");
            s.Import([gbPathB]);
            check(s.GameCount == 1 && s.Changed, "H12: MAX 32M 导入后应有 1 个待写游戏。");
            s.SelectProfile(Mode.Mbc5EightMiB);
            check(s.GameCount == 1 && s.Changed, "H12: 切回 MBC5 8M 时应保留原槽位草稿。");
            s.SelectProfile(Mode.GbcSixteenInOne);
            check(s.GameCount == 1 && s.Changed, "H12: 切回 MAX 32M 时应保留其槽位草稿。");
            check(!s.ShouldPromptDiscardOnProfileSwitch(Mode.Mbc5EightMiB),
                "H12: 固定槽互切不应弹出放弃修改确认。");
            check(s.ShouldPromptDiscardOnProfileSwitch(Mode.BeggarMaxSram),
                "H12: 从固定槽切到自由合卡应弹出放弃修改确认。");
        }

        // H13: VFHRAM 锁定专用卡型
        using (var s = new Form1 { Confirm = _ => true })
        {
            BindPortAndScan(s, Mode.Vfhram, MakeWritableGbcScan(capacityBytes: 32 << 20, isVfhram: true), gb: true);
            var profiles = s.Profiles().ToArray();
            check(profiles.Length == 1 && profiles[0] == Mode.Vfhram,
                "H13: 检出 VFHRAM 后 Profiles() 必须仅返回 Vfhram。");
            ExpectThrows<InvalidOperationException>(() => s.SelectProfile(Mode.Mbc5EightMiB),
                "H13: 检出 VFHRAM 后强切其他卡型必须抛异常拦截。");
        }

        // H14: GBC 换端口清回 GbcUnselected
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectDevice(new DeviceChoice("COM1", "ID1", ProgrammerModules.Beggar, "P1"));
            s.SetMode(true);
            s.SelectProfile(Mode.BeggarMaxSram);
            s.SelectDevice(new DeviceChoice("COM2", "ID2", ProgrammerModules.Beggar, "P2"));
            check(s.Profile == Mode.GbcUnselected, "H14: GBC 模式下换端口必须重置回 GbcUnselected。");
        }

        // H17: 无有效 NOR ID 拦截普通存档写/清
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectProfile(Mode.BeggarFram);
            var noNorScan = new WaterCartScanResult { NorId = [], RawNorIdHex = "", ChipName = "NONE" };
            AttachMockScan(s, noNorScan);
            ExpectThrows<InvalidOperationException>(() => s.EnsureWritableSaveTargetPreconditions(),
                "H17: 无有效 NOR ID 时普通烧录卡存档写/清必须拦截。");
        }

        // 新增：拖放 / 多选 / 目录 / ZIP 自然排序（含前导零、嵌套目录）
        var messy = new[]
        {
            @"C:\roms\Game 10.gba",
            @"C:\roms\Game 01.gba",
            @"C:\roms\Game 2.gba",
            @"C:\roms\Game 1.gba",
            @"C:\roms\alpha.gba",
        };
        var sorted = RomArchiveImportService.SortPathsNaturally(messy);
        check(sorted.Select(Path.GetFileName).SequenceEqual(["alpha.gba", "Game 1.gba", "Game 01.gba", "Game 2.gba", "Game 10.gba"]),
            $"拖放自然排序结果错误：{string.Join(", ", sorted)}");

        string sortDir = Path.Combine(tempDir, "nat_sort_dir");
        Directory.CreateDirectory(sortDir);
        File.WriteAllBytes(Path.Combine(sortDir, "Title 10.gba"), gbaRom);
        File.WriteAllBytes(Path.Combine(sortDir, "Title 2.gba"), gbaRom);
        File.WriteAllBytes(Path.Combine(sortDir, "Title 1.gba"), gbaRom);
        var expanded = RomArchiveImportService.ExpandPaths([sortDir]).Select(Path.GetFileName).ToArray();
        check(expanded.SequenceEqual(["Title 1.gba", "Title 2.gba", "Title 10.gba"]),
            $"目录展开自然排序结果错误：{string.Join(", ", expanded)}");

        string sortZip = FileAt("nat_sort.zip");
        using (var zip = ZipFile.Open(sortZip, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(gbaPathA, "Stage 10.gba");
            zip.CreateEntryFromFile(gbaPathA, "Stage 2.gba");
            zip.CreateEntryFromFile(gbaPathA, "Stage 1.gba");
        }
        var zipOrder = RomArchiveImportService.Preview(sortZip).Select(x => x.EntryName).ToArray();
        check(zipOrder.SequenceEqual(["Stage 1.gba", "Stage 2.gba", "Stage 10.gba"]),
            $"ZIP 成员自然排序结果错误：{string.Join(", ", zipOrder)}");

        using (var s = new Form1 { Confirm = _ => true })
        {
            string zPath = FileAt("explicit_z.gba");
            string aPath = FileAt("explicit_a.gba");
            File.WriteAllBytes(zPath, gbaRom);
            File.WriteAllBytes(aPath, gbaRom);
            s.SelectProfile(Mode.BeggarFram);
            s.ChooseMenu(0);
            s.Import([zPath, aPath]);
            var importedTitles = s.Rows().Where(r => r.Index >= 0).Select(r => r.Title).ToArray();
            check(importedTitles.SequenceEqual(["explicit_z", "explicit_a"]),
                $"显式传入顺序不应被 Form1.Import 篡改：{string.Join(", ", importedTitles)}");
        }
    }
}
