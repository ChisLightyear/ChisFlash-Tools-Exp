using System.Reflection;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class RepairDiagnosticsChecks
{
    private static readonly FieldInfo ScanField =
        typeof(Form1).GetField("currentScanResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo LastPortField =
        typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo LoadInstalledMethod =
        typeof(Form1).GetMethod("LoadInstalled", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static WaterCartScanResult MakeGbaScan(int capacityBytes = 128 << 20, bool chm1 = false) => new()
    {
        NorId = [0x01, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
        RawNorIdHex = "01 7E 22 22 22 01 22",
        ChipName = "S29GL01GS",
        IsChipRecognized = true,
        IsChm1 = chm1,
        CapacitySummary = $"{capacityBytes >> 20} MiB",
        Geometry = new NorGeometryInfo
        {
            DeviceSizeBytes = capacityBytes,
            SectorSizeBytes = 128 * 1024,
            BufferWriteBytes = 64,
            IsCfiWindowBlank = false,
        },
    };

    private static WaterCartScanResult MakeGbcScan(int capacityBytes = 32 << 20, bool isVfhram = false) => new()
    {
        IsBeggarMaxGbcMode = true,
        GbcFlashId = [0x01, 0x7E, 0x22, 0x01],
        RawNorIdHex = "01 7E 22 01",
        ChipName = "S29GL256",
        IsChipRecognized = true,
        IsVfhram = isVfhram,
        CapacitySummary = $"{capacityBytes >> 20} MiB",
        Geometry = new NorGeometryInfo
        {
            DeviceSizeBytes = capacityBytes,
            SectorSizeBytes = 128 * 1024,
            BufferWriteBytes = 64,
            IsCfiWindowBlank = false,
        },
    };

    private static void Bind(Form1 s, Mode profile, WaterCartScanResult scan, ProgrammerModule module, bool gb = false, string portName = "COM8")
    {
        s.SelectDevice(new DeviceChoice(portName, "DIAG-HW", module, "DIAG"));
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
        // M01: Magic 能力独立检测可用性
        using (var s = new Form1 { Confirm = _ => true })
        {
            Bind(s, Mode.BeggarFram, MakeGbaScan(), ProgrammerModules.Beggar);
            check(s.CanDetectMagicSupport(out _), "M01: Beggar GBA 有效扫描应支持检测 Magic。");

            Bind(s, Mode.WaterLinkSram, MakeGbaScan(), ProgrammerModules.WaterLink);
            check(s.CanDetectMagicSupport(out _), "M01: WaterLink GBA 有效扫描应支持检测 Magic。");

            Bind(s, Mode.BeggarFram, MakeGbaScan(), ProgrammerModules.GbLink);
            check(!s.CanDetectMagicSupport(out _), "M01: GB-Link 不应开放 Magic 能力检测。");

            Bind(s, Mode.BeggarMaxSram, MakeGbcScan(), ProgrammerModules.Beggar, gb: true);
            check(!s.CanDetectMagicSupport(out _), "M01: GB/GBC 模式不应开放 GBA Magic 检测。");

            Bind(s, Mode.FcMbcx, MakeGbcScan(), ProgrammerModules.Beggar, gb: true);
            check(!s.CanDetectMagicSupport(out _), "M01: MIX 模式不应开放 Magic 检测。");
        }

        // M02: WaterLink 碎片存档只读测试
        using (var s = new Form1 { Confirm = _ => true })
        {
            Bind(s, Mode.WaterLinkSram, MakeGbaScan(), ProgrammerModules.WaterLink);
            check(s.CanRunFragmentedSaveSlotTest(out _), "M02: WaterLink GBA 有效扫描应允许只读碎片存档测试。");

            Bind(s, Mode.BeggarFram, MakeGbaScan(), ProgrammerModules.Beggar);
            check(!s.CanRunFragmentedSaveSlotTest(out _), "M02: Beggar 路径不应开放 WaterLink 碎片存档测试。");
        }

        // M03: Magic 元数据修复（四类不同步 + 旧无校验 WL + CHDR/VFHRAM 强拦）
        using (var s = new Form1 { Confirm = _ => true })
        {
            var scan = MakeGbaScan();
            var item0 = new MenuItemConfigInfo { Index = 0, Title = "DESYNC_A", RomOffsetBlocks = 8, RomSizeBlocks = 8 };
            scan.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [item0],
                Status = new MenuFlashStatusInfo
                {
                    StatusAddress = WaterMagicUpgradeBuilder.WlStatusOffset,
                    ExplicitItemListAddress = WaterMagicUpgradeBuilder.WlItemListOffset,
                    SectorSize = WaterWlMappingCodec.SectorSize,
                },
            };
            scan.WlMapping = new WaterWlMappingInfo
            {
                IsDetected = true,
                Header = new WlMappingHeaderInfo { Magic = WaterWlMappingCodec.Magic, BucketOwnerCount = 32 },
                Records = [new WlRomMapRecordInfo { EntrySlot = 1, LogicalBucketCount = 1, PhysicalBuckets = [2] }],
                BucketOwners = new ushort[32],
                RawSector = new byte[WaterWlMappingCodec.SectorSize],
            };
            scan.WlMapping.BucketOwners[2] = 1;
            scan.MagicMetadataSync = new WaterMagicMetadataSyncInfo
            {
                IsApplicable = true,
                MenuItemCount = 1,
                MappingRecordCount = 1,
                MenuOnlySlots = [0],
                MappingOnlySlots = [1],
                SlotRangeMismatchSlots = [0],
                NonSequentialRecordSlots = [1],
            };
            Bind(s, Mode.WaterLinkSram, scan, ProgrammerModules.WaterLink);
            check(s.CanRepairMagicMetadataSafe(out string m03Reason), $"M03: Magic 四类不同步应允许修复。reason={m03Reason}");
            var plan = s.PlanRepair(RepairActionKind.RepairMagicMetadata);
            check(plan.Allowed && plan.IsDestructive &&
                  plan.Message.Contains($"0x{WaterMagicUpgradeBuilder.WlItemListOffset:X6}") &&
                  plan.Message.Contains($"0x{WaterMagicUpgradeBuilder.WlStatusOffset:X6}"),
                "M03: Magic 修复计划应包含 itemlist/status 扇区地址与差异明细。");
            check(s.ResolvePrimaryRepairAction(out _) == RepairActionKind.RepairMagicMetadata,
                "M03: 主修复路由应优先指向 RepairMagicMetadata。");

            // 主动建议应包含 Magic 不同步详情
            var advice = s.EvaluateScanAdvice();
            check(advice.Any(a => a.SuggestedAction == RepairActionKind.RepairMagicMetadata),
                "M09: 扫描建议应包含 Magic 元数据修复提示。");

            // CHDR 必须强拦
            scan.ChdrDirectory = new ChdrDirectory { Seq = 1, NextOrder = 1, MenuSize = 0x10000, MenuFileName = "menu.gba" };
            Bind(s, Mode.WaterLinkSram, scan, ProgrammerModules.WaterLink);
            check(!s.CanRepairMagicMetadataSafe(out _), "M03: 已检出 CHDR 时必须拦截 Magic 元数据修复。");

            // P1-02: CHM1 布局禁止走普通 Magic 修复器
            var chm1Desync = MakeGbaScan(chm1: true);
            chm1Desync.MenuConfig = scan.MenuConfig;
            chm1Desync.WlMapping = scan.WlMapping;
            Bind(s, Mode.Chm1, chm1Desync, ProgrammerModules.Beggar);
            check(!s.CanRepairMagicMetadataSafe(out _), "P1-02: CHM1 卡带必须禁止落入普通 Magic 元数据修复。");
        }

        // M04: 旧菜单升级 WaterLink
        using (var s = new Form1 { Confirm = _ => true })
        {
            var scan = MakeGbaScan();
            var game0 = new DetectedNorGameInfo { StartBucket = 1, EndBucket = 1, Title = "LEGACY_G", GameCode = "LEGG" };
            var item0 = new MenuItemConfigInfo { Index = 0, Title = "LEGACY_G", RomOffsetBlocks = 8, RomSizeBlocks = 8 };
            scan.Games.Add(game0);
            scan.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [item0],
                Status = new MenuFlashStatusInfo { StatusAddress = 0x3C0000, ExplicitItemListAddress = 0x3A0000, SectorSize = 0x20000, BatteryPresent = true },
            };
            scan.Entries.Add(new WaterCartEntry { HeaderGame = game0, MenuItem = item0 });
            Bind(s, Mode.WaterLinkSram, scan, ProgrammerModules.WaterLink);
            check(s.CanUpgradeWaterLinkSafe(out _), "M04: WaterLink 卡型 + 旧菜单应允许升级为 WaterLink。");
            var plan = s.PlanRepair(RepairActionKind.UpgradeWaterLinkFromLegacy);
            check(plan.Allowed && plan.IsDestructive && plan.Message.Contains("1") &&
                  (plan.Message.Contains("SPI") || plan.Message.Contains("permanently erased")),
                "M04/P1-03: 升级带电池旧菜单至 WL 必须明确警告本地 NOR 存档不会被迁移。");
            check(s.EvaluateScanAdvice().Any(a => a.SuggestedAction == RepairActionKind.UpgradeWaterLinkFromLegacy),
                "M09: 扫描建议应包含旧菜单升级 WL 提示。");
        }

        // M05: CHM1 01G/02G 布局管理与拦截
        using (var s = new Form1 { Confirm = _ => true })
        {
            var chm1Scan = MakeGbaScan(capacityBytes: 128 << 20, chm1: true);
            chm1Scan.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [new MenuItemConfigInfo { Index = 0, Title = "CHM_G", RomOffsetBlocks = 8, RomSizeBlocks = 8 }],
                Status = new MenuFlashStatusInfo { StatusAddress = 0x100000, SectorSize = 0x20000, BatteryPresent = false },
            };
            Bind(s, Mode.Chm1, chm1Scan, ProgrammerModules.Beggar);
            check(s.CanManageChm1() && s.NeedsChm1LayoutChange(), "M05: CHM1 布局不同时应允许转换且标记需要转换。");
            check(s.EvaluateScanAdvice().Any(a => a.SuggestedAction == RepairActionKind.Chm1LayoutConvert),
                "M09: CHM1 布局差异应输出主动建议。");

            // P0-01: 带电池 CHM1 切免电且不能原地保留存档区时，确认文案必须警告永久清除且不得承诺搬移存档
            var batteryChm1 = MakeGbaScan(capacityBytes: 128 << 20, chm1: true);
            batteryChm1.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [new MenuItemConfigInfo { Index = 0, Title = "CHM_BAT", RomOffsetBlocks = 8, RomSizeBlocks = 8 }],
                Status = new MenuFlashStatusInfo { StatusAddress = 0x100000, SectorSize = 0x20000, BatteryPresent = true },
            };
            Bind(s, Mode.Chm1, batteryChm1, ProgrammerModules.Beggar);
            string chm1Msg = s.BuildChm1ConversionConfirmMessage(
                batteryChm1, battery: false, keepSaveAreaInPlace: false, rebuildEmptyDirectory: false);
            check((chm1Msg.Contains("永久清除") || chm1Msg.Contains("permanently erased")) &&
                  !chm1Msg.Contains("搬移到对应槽位") &&
                  !chm1Msg.Contains("moved to their corresponding slots"),
                "P0-01: 带电池 CHM1 切免电且不原地保留存档时必须警告永久清除且不得承诺搬移存档。");

            // P1-06: 单卡 NOR ID (MX29GL256) 手动切到合卡模式时必须拦截菜单重装与 CHM1 管理
            var singleNorScan = MakeGbaScan(capacityBytes: 32 << 20);
            singleNorScan.NorId = [0xC2, 0x00, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22];
            singleNorScan.RawNorIdHex = "C2 00 7E 22 22 22 01 22";
            singleNorScan.ChipName = "MX29GL256E/F";
            Bind(s, Mode.BeggarFram, singleNorScan, ProgrammerModules.Beggar);
            check(!s.CanInstallOrRecoverMenuSafe(out _) && !s.CanManageChm1(),
                "P1-06: 单卡 NOR ID (MX29GL256) 手动切到 BeggarFram 必须禁止菜单重装与 CHM1 管理。");

            Bind(s, Mode.ChisFlash10, chm1Scan, ProgrammerModules.Beggar);
            check(!s.CanManageChm1(), "M05: 单卡 1.0V 不应开放 CHM1 布局转换。");
            Bind(s, Mode.BeggarMaxSram, MakeGbcScan(isVfhram: false), ProgrammerModules.Beggar, gb: true);
            check(!s.CanManageChm1(), "M05: GBC 不应开放 CHM1 布局转换。");
        }

        // M06: 旧电池/FRAM 菜单 save=NONE 修复
        using (var s = new Form1 { Confirm = _ => true })
        {
            var scan = MakeGbaScan();
            var item0 = new MenuItemConfigInfo { Index = 0, Title = "NO_SAVE", RomOffsetBlocks = 8, RomSizeBlocks = 8, SaveType = 0, SaveIndex = 0 };
            scan.MenuConfig = new WaterMenuConfigInfo
            {
                IsDetected = true,
                Items = [item0],
                Status = new MenuFlashStatusInfo { StatusAddress = 0x100000, ExplicitItemListAddress = 0x0E0000, SectorSize = 0x20000, BatteryPresent = true },
            };
            scan.Entries.Add(new WaterCartEntry { MenuItem = item0 });
            Bind(s, Mode.BeggarFram, scan, ProgrammerModules.Beggar);
            check(s.CanRepairLegacyBatterySaveMetadataSafe(out _), "M06: 旧电池菜单存在 save=NONE 应允许修复。");
            var plan = s.PlanRepair(RepairActionKind.RepairLegacyBatterySave);
            check(plan.Allowed && plan.Message.Contains("0x0E0000") && plan.Message.Contains("0x100000"),
                "M06: save=NONE 修复计划应包含 itemlist/status 地址范围。");
            check(s.EvaluateScanAdvice().Any(a => a.SuggestedAction == RepairActionKind.RepairLegacyBatterySave),
                "M09: 扫描建议应包含 save=NONE 修复提示。");
        }

        // M07: 无菜单从游戏头恢复目录 + 覆盖头部游戏提醒
        using (var s = new Form1 { Confirm = _ => true })
        {
            var scan = MakeGbaScan();
            scan.Games.Add(new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "HEAD_LOST" });
            scan.Games.Add(new DetectedNorGameInfo { StartBucket = 1, EndBucket = 1, Title = "BODY_GAME" });
            scan.Entries.Add(new WaterCartEntry { HeaderGame = scan.Games[0] });
            scan.Entries.Add(new WaterCartEntry { HeaderGame = scan.Games[1] });
            Bind(s, Mode.WaterLinkSram, scan, ProgrammerModules.WaterLink);
            check(s.CanInstallOrRecoverMenuSafe(out _), "M07: 无菜单但有 4 MiB 游戏头时应允许恢复 WL 目录。");
            var plan = s.PlanRepair(RepairActionKind.InstallOrRecoverMenu);
            check(plan.Allowed && plan.IsDestructive && plan.Message.Contains("HEAD_LOST"),
                "M07: WL 恢复计划应明确警告将覆盖头部游戏 HEAD_LOST。");

            Bind(s, Mode.BeggarFram, scan, ProgrammerModules.Beggar);
            check(s.CanInstallOrRecoverMenuSafe(out _), "M07: 旧合卡无菜单时应允许恢复旧合卡目录。");
            var legPlan = s.PlanRepair(RepairActionKind.InstallOrRecoverMenu);
            check(legPlan.Allowed && legPlan.Message.Contains("HEAD_LOST"),
                "M07: 旧合卡恢复计划应明确警告将覆盖头部游戏 HEAD_LOST。");

            // P1-04: 已有/损坏的 WL 映射必须阻止无目录恢复覆盖碎片关系
            var wlScan = MakeGbaScan();
            wlScan.Games.AddRange(scan.Games);
            wlScan.Entries.AddRange(scan.Entries);
            wlScan.WlMapping = new WaterWlMappingInfo
            {
                IsDetected = true,
                Header = new WlMappingHeaderInfo { Magic = WaterWlMappingCodec.Magic, BucketOwnerCount = 32 },
            };
            Bind(s, Mode.WaterLinkSram, wlScan, ProgrammerModules.WaterLink);
            check(!s.CanInstallOrRecoverMenuSafe(out _), "P1-04: 存在 WL 映射时必须禁止按连续游戏头恢复目录。");

            // P1-01: 扫描降级 IsNorProbeOnly 必须禁止破坏性修复
            var probeScan = MakeGbaScan();
            probeScan.IsNorProbeOnly = true;
            Bind(s, Mode.WaterLinkSram, probeScan, ProgrammerModules.WaterLink);
            check(!s.CanInstallOrRecoverMenuSafe(out _) && !s.CanManageChm1(),
                "P1-01: IsNorProbeOnly 降级扫描结果必须禁止破坏性修复与重装。");
        }

        // M08: MAX/MBCX 重建菜单（保留目录 vs 空目录，以及非自由合卡强拦）
        using (var s = new Form1 { Confirm = _ => true })
        {
            byte[] gbRom = new byte[0x8000];
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_en.gb")).AsSpan(0, 0x150).CopyTo(gbRom);
            gbRom[0x147] = 0x1B; gbRom[0x148] = 0x00; gbRom[0x149] = 0x02;
            string gbPath = Path.Combine(tempDir, "max_queue_pending.gbc");
            File.WriteAllBytes(gbPath, gbRom);

            var maxScan = MakeGbcScan();
            maxScan.HasBeggarMaxDirectoryHeaders = true;
            maxScan.Entries.Add(new WaterCartEntry
            {
                HeaderGame = new DetectedNorGameInfo { Title = "MAX_G1" },
                RomOffsetBankOverride = 0x40,
                RomBankCountOverride = 0x20,
                AllocatedSizeBytesOverride = 0x80000,
                MbcTypeOverride = 0x1B,
            });
            Bind(s, Mode.BeggarMaxSram, maxScan, ProgrammerModules.Beggar, gb: true);
            s.Import([gbPath]);
            check(s.CanRebuildBeggarMaxMenu(out _), "M08: GBC 自由合卡 MAX 应允许重建菜单。");
            var plan = s.PlanRepair(RepairActionKind.RebuildBeggarMaxMenu);
            check(plan.Allowed && plan.SupportsChoiceClearVsKeep && !string.IsNullOrWhiteSpace(plan.KeepChoiceLabel) &&
                  !string.IsNullOrWhiteSpace(plan.ClearChoiceLabel),
                "M08: 存在有效槽位时 MAX 重建应支持保留目录与清空建空菜单两选。");

            // 空槽位自动退回仅确认重建空菜单
            var emptyMaxScan = MakeGbcScan();
            Bind(s, Mode.BeggarMaxSram, emptyMaxScan, ProgrammerModules.Beggar, gb: true);
            var emptyPlan = s.PlanRepair(RepairActionKind.RebuildBeggarMaxMenu);
            check(emptyPlan.Allowed && !emptyPlan.SupportsChoiceClearVsKeep,
                "M08: 空槽位 MAX 扫描应退回单确认建空菜单。");

            // P1-05: 已识别 MIX/MD 内容的扫描必须禁止 MAX 重建误清
            var mixContentScan = MakeGbcScan();
            mixContentScan.IsFcMbcxContent = true;
            Bind(s, Mode.BeggarMaxSram, mixContentScan, ProgrammerModules.Beggar, gb: true);
            check(!s.CanRebuildBeggarMaxMenu(out _), "P1-05: IsFcMbcxContent 必须禁止 MAX 重建菜单。");

            var mdContentScan = MakeGbcScan();
            mdContentScan.IsMdMbcxContent = true;
            Bind(s, Mode.BeggarMaxSram, mdContentScan, ProgrammerModules.Beggar, gb: true);
            check(!s.CanRebuildBeggarMaxMenu(out _), "P1-05: IsMdMbcxContent 必须禁止 MAX 重建菜单。");

            // P1-01: GBC IsNorProbeOnly 必须禁止 MAX 重建
            var gbProbeScan = MakeGbcScan();
            gbProbeScan.IsNorProbeOnly = true;
            Bind(s, Mode.BeggarMaxSram, gbProbeScan, ProgrammerModules.Beggar, gb: true);
            check(!s.CanRebuildBeggarMaxMenu(out _), "P1-01: GBC IsNorProbeOnly 必须禁止 MAX 重建菜单。");

            // 安全红线：固定槽 / RTC / MIX / VFHRAM / 未选卡型必须全部强拦
            foreach (var forbidden in new[] { Mode.Mbc5EightMiB, Mode.GbcSixteenInOne, Mode.MbcxRtcThirtyTwoMiB, Mode.FcMbcx, Mode.Vfhram, Mode.GbcUnselected })
            {
                var badScan = MakeGbcScan(isVfhram: forbidden == Mode.Vfhram);
                Bind(s, forbidden, badScan, ProgrammerModules.Beggar, gb: true);
                check(!s.CanRebuildBeggarMaxMenu(out _), $"M08 安全红线: {forbidden} 必须禁止 MAX 重建菜单。");
                ExpectThrows<InvalidOperationException>(() => s.ExecuteRepair(RepairActionKind.RebuildBeggarMaxMenu, default),
                    $"M08 安全红线: {forbidden} 后台执行 MAX 重建必须抛异常。");
            }
        }

        // M09 & M10: 写保护建议与无响应防误报
        using (var s = new Form1 { Confirm = _ => true })
        {
            var wpScan = MakeGbaScan();
            wpScan.IsWriteProtected = true;
            wpScan.WriteProtectionReason = "PPB sector locked";
            Bind(s, Mode.BeggarFram, wpScan, ProgrammerModules.Beggar);
            check(s.EvaluateScanAdvice().Any(a => a.IsWarning && a.Message.Contains("PPB sector locked")),
                "M09: 扫描建议必须汇总写保护原因。");

            var deadScan = new WaterCartScanResult { NorId = [], RawNorIdHex = "", ChipName = "" };
            Bind(s, Mode.BeggarFram, deadScan, ProgrammerModules.Beggar);
            check(!s.HasCartResponse, "M10: 空 NOR ID 且非正版/非 MTP 扫描时 HasCartResponse 必须为 false。");
        }
    }
}
