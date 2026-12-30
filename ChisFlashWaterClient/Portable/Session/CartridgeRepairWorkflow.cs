using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed record RepairOperationPlan(
    RepairActionKind Kind,
    bool Allowed,
    string BlockedReason,
    string Title,
    string Message,
    bool IsDestructive,
    bool SupportsChoiceClearVsKeep = false,
    string? ClearChoiceLabel = null,
    string? KeepChoiceLabel = null);

internal sealed record Chm1PreparedPlan(
    WaterCartScanResult SourceScan,
    WaterCartScanResult WorkScan,
    byte[] Head,
    bool Magic,
    bool Battery,
    bool RebuildEmptyDirectory,
    bool KeepSaveAreaInPlace,
    string ConfirmTitle,
    string ConfirmMessage);

internal sealed partial class Form1
{
    private void ApplyRepairedScanResult(WaterCartScanResult refreshed)
    {
        currentScanResult = refreshed;
        lastScannedPortName = PortName ?? string.Empty;
        RememberGbcProfileCapacity(refreshed);
        ResetWorkspace(clearFixedSlots: false);
        LoadInstalled(refreshed);
    }

    private string AppendPendingDraftResetWarning(string message)
    {
        if (!Changed && !workspaceRows.Any(r => r.PendingItem is not null))
            return message;
        return message + ShellText(
            "\n\n注意：此操作不会应用当前待处理的导入、替换或删除草稿，完成后草稿将被清除。",
            "\n\nNote: this operation does not apply queued import, replacement, or removal drafts, and those drafts will be cleared once it finishes.");
    }

    private bool EnsureGbaRepairPreconditions(out string reason)
    {
        if (IsMtpSession)
        {
            reason = MtpCartridgeSession.Text("mtp_maintenance");
            return false;
        }
        if (IsOfficialGba || IsOfficialGbc)
        {
            reason = T("client", "strat_rom_readonly_generic",
                "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only).");
            return false;
        }
        if (IsGb || IsSingle || IsMix || IsSuperChisSession || IsVfhramWorkspace() || Profile == BurnProfileMode.WaterLinkChdr)
        {
            reason = T("client", "desk_repair_none", "No menu repair or recovery action applies to the current cartridge state.");
            return false;
        }
        if (currentScanResult is { IsVfhram: true } or { IsChdrDetected: true } or { IsSuperChis: true })
        {
            reason = T("client", "maint_erase_cfg_unsupported",
                "This maintenance operation is not supported for the current cartridge profile to protect game ROMs and system areas.");
            return false;
        }
        if (currentScanResult is { IsNorProbeOnly: true })
        {
            reason = ShellText(
                "当前仅为 NOR 探测降级结果，未完成目录扫描，已禁止修复或重装菜单。请重新扫描后再试。",
                "The current scan is a NOR-probe fallback only; menu repair and reinstall are blocked until a full scan succeeds.");
            return false;
        }
        if (IsSingleGameHardwareScan(currentScanResult))
        {
            reason = ShellText(
                "当前硬件识别为单卡/只读卡，已禁止合卡菜单修复或重装。",
                "This cartridge was detected as a single-game or read-only cartridge; multicart menu repair and reinstall are blocked.");
            return false;
        }
        if (currentScanResult is { IsWriteProtected: true } wpScan)
        {
            reason = string.IsNullOrWhiteSpace(wpScan.WriteProtectionReason)
                ? ShellText("当前卡带处于写保护状态，已禁止修复或重装菜单。",
                    "This cartridge is write-protected; menu repair and reinstall are blocked.")
                : wpScan.WriteProtectionReason;
            return false;
        }
        return EnsureSelectedPortHasActiveScan(out reason) && EnsureCurrentScanIsWritable(out reason);
    }

    internal bool CanRepairMagicMetadataSafe(out string reason)
    {
        if (!EnsureGbaRepairPreconditions(out reason))
            return false;
        if (currentScanResult?.IsChm1 == true)
        {
            reason = ShellText(
                "01G/02G 碎片管理卡必须使用 CHM1 布局转换，禁止走普通 Magic 元数据修复。",
                "01G/02G fragment-management cartridges must use CHM1 layout conversion instead of generic Magic metadata repair.");
            return false;
        }
        return CanRepairCurrentScan(out reason);
    }

    internal bool CanUpgradeWaterLinkSafe(out string reason) =>
        EnsureGbaRepairPreconditions(out reason) && CanUpgradeCurrentScan(out reason);

    internal bool CanRepairLegacyBatterySaveMetadataSafe(out string reason) =>
        EnsureGbaRepairPreconditions(out reason) && CanRepairLegacyBatterySaveMetadataCurrentScan(out reason);

    internal bool CanRepairLegacyMenuSafe(out string reason) =>
        EnsureGbaRepairPreconditions(out reason) && CanRepairLegacyCurrentScan(out reason);

    internal bool CanInstallOrRecoverMenuSafe(out string reason)
    {
        if (!EnsureGbaRepairPreconditions(out reason))
            return false;
        if (currentScanResult is { } scan &&
            (scan.WlMapping.IsDetected || scan.WlMapping.LegacyVersionDetected || scan.WlMapping.Header.Magic == WaterWlMappingCodec.Magic))
        {
            reason = ShellText(
                "检测到已有或损坏的 WL 映射区，已禁止按连续游戏头重装目录，以免破坏原有碎片映射关系。",
                "An existing or damaged WL mapping sector was detected; reinstalling from contiguous ROM headers is blocked to protect fragmented mappings.");
            return false;
        }
        return UsesSelectedMagicTargetMode()
            ? CanInstallCurrentScan(out reason) || (currentScanResult is { MenuConfig.IsDetected: false, WlMapping.IsDetected: false } &&
                !currentScanResult.Games.Any(g => !g.IsMenu && g.StartBucket > 0))
            : CanInstallLegacyCurrentScan(out reason) || (currentScanResult is { MenuConfig.IsDetected: false } &&
                !currentScanResult.Games.Any(g => !g.IsMenu && g.StartBucket > 0));
    }

    internal bool CanRebuildBeggarMaxMenu(out string reason)
    {
        if (IsMtpSession)
        {
            reason = MtpCartridgeSession.Text("mtp_maintenance");
            return false;
        }
        if (IsOfficialGba || IsOfficialGbc)
        {
            reason = T("client", "strat_rom_readonly_generic",
                "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only).");
            return false;
        }
        if (Profile is not (BurnProfileMode.BeggarMaxSram or BurnProfileMode.BeggarMaxLegacyFree) ||
            currentScanResult is { IsVfhram: true } or { IsChdrDetected: true })
        {
            reason = T("error", "beggar_max_menu_update_requires_max_scan",
                "Switch the cartridge to GB mode and identify it as a MAX/MBCX cartridge first.");
            return false;
        }
        if (currentScanResult is { IsNorProbeOnly: true })
        {
            reason = ShellText(
                "当前仅为 NOR 探测降级结果，未完成目录扫描，已禁止重建 MAX 菜单。请重新扫描后再试。",
                "The current scan is a NOR-probe fallback only; MAX menu rebuild is blocked until a full scan succeeds.");
            return false;
        }
        if (currentScanResult is { IsFcMbcxContent: true } or { IsMdMbcxContent: true })
        {
            reason = ShellText(
                "检测到已识别的 MIX/MD 内容，已禁止执行 MAX 菜单重建以免误清原有数据。",
                "MIX/MD content was detected on this cartridge; MAX menu rebuild is blocked to avoid erasing existing data.");
            return false;
        }
        if (currentScanResult is { IsWriteProtected: true } wpScan)
        {
            reason = string.IsNullOrWhiteSpace(wpScan.WriteProtectionReason)
                ? ShellText("当前卡带处于写保护状态，已禁止重建 MAX 菜单。",
                    "This cartridge is write-protected; MAX menu rebuild is blocked.")
                : wpScan.WriteProtectionReason;
            return false;
        }
        return CanUpdateBeggarMaxMenuCurrentScan(out reason);
    }

    internal RepairActionKind ResolvePrimaryRepairAction(out string reason)
    {
        if (CanManageChm1() && (NeedsChm1LayoutChange() || !currentScanResult!.MenuConfig.IsDetected))
        {
            reason = string.Empty;
            return RepairActionKind.Chm1LayoutConvert;
        }
        if (CanRebuildBeggarMaxMenu(out _))
        {
            reason = string.Empty;
            return RepairActionKind.RebuildBeggarMaxMenu;
        }
        if (CanRepairMagicMetadataSafe(out _))
        {
            reason = string.Empty;
            return RepairActionKind.RepairMagicMetadata;
        }
        if (CanUpgradeWaterLinkSafe(out _))
        {
            reason = string.Empty;
            return RepairActionKind.UpgradeWaterLinkFromLegacy;
        }
        if (CanRepairLegacyBatterySaveMetadataSafe(out _))
        {
            reason = string.Empty;
            return RepairActionKind.RepairLegacyBatterySave;
        }
        if (CanRepairLegacyMenuSafe(out _))
        {
            reason = string.Empty;
            return RepairActionKind.RepairLegacyMenu;
        }
        if (CanInstallOrRecoverMenuSafe(out _))
        {
            reason = string.Empty;
            return RepairActionKind.InstallOrRecoverMenu;
        }

        reason = T("client", "desk_repair_none", "No menu repair or recovery action applies to the current cartridge state.");
        return RepairActionKind.None;
    }

    internal RepairOperationPlan PlanRepair(RepairActionKind kind)
    {
        RepairOperationPlan Blocked(string msg) =>
            new(kind, false, msg, string.Empty, string.Empty, false);

        if (kind == RepairActionKind.None)
            return Blocked(T("client", "desk_repair_none", "No menu repair or recovery action applies to the current cartridge state."));

        if (kind == RepairActionKind.RebuildBeggarMaxMenu)
        {
            if (!CanRebuildBeggarMaxMenu(out string blocked))
                return Blocked(blocked);

            var scanSnapshot = currentScanResult!;
            var workspaceSnapshot = scanSnapshot.Entries
                .Where(entry => !entry.IsMenu && entry.RomOffsetBank >= 0 && entry.RomBankCount > 0)
                .Select(entry => new WorkspaceListRow
                {
                    CartEntry = entry,
                    GbcDedicatedSaveAllocationOverride = entry.HasBattery && entry.RamBankCount > 0
                        ? !entry.UsesSharedSave : null,
                })
                .ToArray();
            int detectedEntryCount = workspaceSnapshot.Length;
            var gbcLang = GetSelectedGbcMenuLanguageMode();
            string recoveryError = string.Empty;
            if (detectedEntryCount > 0)
            {
                try
                {
                    ValidateBeggarMaxWorkspaceSnapshot(workspaceSnapshot, Profile, gbcLang);
                }
                catch (InvalidOperationException ex)
                {
                    recoveryError = ex.Message;
                }
            }
            bool rebuildEmptyDirectory = detectedEntryCount == 0 || recoveryError.Length > 0;
            bool hasQueuedChanges = workspaceRows.Any(r => r.PendingItem is not null);
            string queuedHint = hasQueuedChanges
                ? T("dialog", "beggar_max_update_menu_queue_ignored",
                    "\n\nNote: this operation does not apply queued ROM imports or replacements. It only rebuilds the menu from content already on the cartridge.")
                : string.Empty;
            string languageHint = gbcLang == GbcMenuLanguageMode.English
                ? T("dialog", "beggar_max_update_menu_english_language_hint",
                    "\n\nThe English MAX/MBCX menu will be used. No external font rendering is needed for this update.")
                : string.Empty;
            string updateHint = queuedHint + languageHint + MaxSaveMigrationNotice(workspaceSnapshot);
            if (!hasQueuedChanges && Changed)
                updateHint = AppendPendingDraftResetWarning(updateHint);

            string message = rebuildEmptyDirectory
                ? EmptyMenuDirectoryConfirmation() + ShellText(
                    "\n\n将重写头部 1 MiB 的菜单和配置区。后面的游戏 ROM 与存档芯片保留。",
                    "\n\nThe first 1 MiB will be rewritten. Game ROM data beyond that range and the save chip are preserved.")
                    + (recoveryError.Length > 0 ? "\n\n" + recoveryError : string.Empty) + updateHint
                : scanSnapshot.HasBeggarMaxDirectoryHeaders
                    ? Tf("dialog", "beggar_max_update_menu_clear_config_prompt",
                        "Clear the configuration area?\n\nYes: clear the current MBCX directory, fully erase and rewrite the first 1 MiB, and install a new empty MAX/MBCX menu.\nNo: keep the current directory, update the menu and rebuild its index from the {0} detected slot(s).\nCancel: make no changes.\n\nGame ROM data beyond the first 1 MiB will not be erased. After clearing, the current legacy menu will display NO MENU LAYERS until at least one game is imported.{1}",
                        detectedEntryCount, updateHint)
                    : Tf("dialog", "beggar_max_update_menu_clear_config_nonfree_prompt",
                        "No valid MBCX directory was detected, but the NOR chip and MAX slot headers were recognized.\n\nYes: clear the configuration area, fully erase and rewrite the first 1 MiB, and install a new empty MAX/MBCX menu.\nNo: create a directory from the {0} detected slot(s) and update the menu.\nCancel: make no changes.\n\nIf the cartridge firmware does not support the free multicart/MAX format, the cartridge may not boot after this update. Game ROM data beyond the first 1 MiB will not be erased. After clearing, the current legacy menu will display NO MENU LAYERS until at least one game is imported.{1}",
                        detectedEntryCount, updateHint);

            return new RepairOperationPlan(
                kind,
                Allowed: true,
                BlockedReason: string.Empty,
                Title: T("dialog", "update_menu_confirm_title", "Update Menu"),
                Message: NormalizeDialogText(message),
                IsDestructive: rebuildEmptyDirectory,
                SupportsChoiceClearVsKeep: !rebuildEmptyDirectory,
                ClearChoiceLabel: T("client", "desk_max_clear_empty", "Clear & empty menu"),
                KeepChoiceLabel: T("client", "desk_max_keep_rebuild", "Keep & rebuild index"));
        }

        if (kind == RepairActionKind.RepairMagicMetadata)
        {
            if (!CanRepairMagicMetadataSafe(out string blocked)) return Blocked(blocked);
            var scanSnapshot = currentScanResult!;
            var repairPlan = WaterMagicUpgradeBuilder.BuildRepairPlan(scanSnapshot);
            var syncInfo = repairPlan.SyncInfo;
            int itemListAddress = repairPlan.RepairedMenuConfig.Status.ItemListAddress;
            bool rebuildingFromItemlist = scanSnapshot.WlMapping.Header.Magic == WaterWlMappingCodec.Magic &&
                                          !scanSnapshot.WlMapping.IsDetected;
            string message = rebuildingFromItemlist
                ? Tf("dialog", "repair_magic_confirm_message_legacy",
                    "Detected a WL mapping sector that needs to be rebuilt.\n\nThis will:\n1. Rewrite itemlist sector at 0x{0:X6}-0x{1:X6}\n2. Rewrite status sector at 0x{2:X6}-0x{3:X6}\n3. Rewrite WL mapping sector at 0x{4:X6}-0x{5:X6}\n4. Rebuild {6} visible entry/entries from the current itemlist\n5. Upgrade the cart to the new checksummed WL mapping format\n\nROM data and save data will not be erased.\n\nDo you want to continue?",
                    itemListAddress, itemListAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                    repairPlan.RepairedMenuConfig.Status.StatusAddress, repairPlan.RepairedMenuConfig.Status.StatusAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                    WaterWlMappingCodec.Offset, WaterWlMappingCodec.Offset + WaterWlMappingCodec.SectorSize - 1,
                    repairPlan.RepairedMenuConfig.ItemCount)
                : Tf("dialog", "repair_magic_confirm_message",
                    "Repair the current Magic metadata?\n\nThis will:\n1. Rewrite itemlist sector at 0x{0:X6}-0x{1:X6}\n2. Rewrite status sector at 0x{2:X6}-0x{3:X6}\n3. Rewrite WL mapping sector at 0x{4:X6}-0x{5:X6}\n4. Rebuild {6} visible entry/entries from current WL mapping records\n5. Remove {7} stale itemlist-only entry/entries\n\nDetected desync:\n- itemlist-only slots: {8}\n- mapping-only slots: {9}\n- mismatched slots: {10}\n- non-sequential mapping slots: {11}\n\nROM data and save data will not be erased.\n\nDo you want to continue?",
                    itemListAddress, itemListAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                    repairPlan.RepairedMenuConfig.Status.StatusAddress, repairPlan.RepairedMenuConfig.Status.StatusAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                    WaterWlMappingCodec.Offset, WaterWlMappingCodec.Offset + WaterWlMappingCodec.SectorSize - 1,
                    repairPlan.RepairedMenuConfig.ItemCount,
                    repairPlan.RemovedMenuOnlyItems.Count,
                    FormatSlotListForLog(syncInfo.MenuOnlySlots),
                    FormatSlotListForLog(syncInfo.MappingOnlySlots),
                    FormatSlotListForLog(syncInfo.SlotRangeMismatchSlots),
                    FormatSlotListForLog(syncInfo.NonSequentialRecordSlots));
            return new RepairOperationPlan(kind, true, string.Empty,
                T("dialog", "repair_magic_confirm_title", "Repair Magic Metadata"),
                NormalizeDialogText(AppendPendingDraftResetWarning(message)), IsDestructive: true);
        }

        if (kind == RepairActionKind.UpgradeWaterLinkFromLegacy)
        {
            if (!CanUpgradeWaterLinkSafe(out string blocked)) return Blocked(blocked);
            var updatePlan = BuildWaterLinkMenuUpdatePlan(currentScanResult!);
            string message = Tf("dialog", "repair_menu_wl_from_legacy_confirm_message",
                "The WaterLink flash-cart target is selected, but the scan found legacy menu config on this cart.\n\nContinuing will:\n1. Flash the bundled WL menu\n2. Rebuild {0} WL menu entries, status, and WL mapping from the current legacy itemlist/status\n3. Preserve current game ROM data\n\nMapped 4MiB buckets this time: {1}\n\nDo you want to continue?",
                updatePlan.MenuConfig.ItemCount, updatePlan.MappedBucketCount);
            if (currentScanResult!.MenuConfig.Status.BatteryPresent)
            {
                message += ShellText(
                    "\n\n警告：原旧菜单标记为有电池/NOR 存档模式，这些本地 NOR 存档不会被迁移到 WaterLink SPI 存档芯片，升级后将被永久清除。",
                    "\n\nWarning: the legacy menu uses battery/NOR save mode. Those local NOR saves will NOT be migrated to the WaterLink SPI save chip and will be permanently erased.");
            }
            return new RepairOperationPlan(kind, true, string.Empty,
                T("dialog", "repair_menu_confirm_title", "Repair Menu"),
                NormalizeDialogText(AppendPendingDraftResetWarning(message)), IsDestructive: true);
        }

        if (kind == RepairActionKind.RepairLegacyBatterySave)
        {
            if (!CanRepairLegacyBatterySaveMetadataSafe(out string blocked)) return Blocked(blocked);
            var repairPlan = WaterLegacyMenuRepairBuilder.BuildBatterySaveMetadataRepairPlan(currentScanResult!);
            string message = Tf("dialog", "repair_legacy_save_slots_confirm_message",
                "The current cart is in battery/FRAM mode, but one or more legacy menu entries still use save=NONE.\n\nContinuing will:\n1. Rewrite the itemlist sector at 0x{0:X6}-0x{1:X6}\n2. Rewrite the status sector at 0x{2:X6}-0x{3:X6}\n3. Assign legacy SRAM save slots to the current {4} menu entrie(s)\n\nROM data will not be erased.\n\nDo you want to continue?",
                repairPlan.RepairedMenuConfig.Status.ItemListAddress,
                repairPlan.RepairedMenuConfig.Status.ItemListAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                repairPlan.RepairedMenuConfig.Status.StatusAddress,
                repairPlan.RepairedMenuConfig.Status.StatusAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                repairPlan.RepairedMenuConfig.ItemCount);
            return new RepairOperationPlan(kind, true, string.Empty,
                T("dialog", "repair_menu_confirm_title", "Repair Menu"),
                NormalizeDialogText(AppendPendingDraftResetWarning(message)), IsDestructive: true);
        }

        if (kind == RepairActionKind.RepairLegacyMenu)
        {
            if (!CanRepairLegacyMenuSafe(out string blocked)) return Blocked(blocked);
            var repairPlan = WaterLegacyMenuRepairBuilder.BuildRepairPlan(
                currentScanResult!, IsBatteryPresentForSelectedMode(Profile));
            string message = Tf("dialog", "repair_legacy_menu_confirm_message",
                "A legacy menu ROM header was found, but itemlist/status were not recognized.\n\nContinuing will:\n1. Rewrite the itemlist sector at 0x{0:X6}-0x{1:X6}\n2. Rewrite the status sector at 0x{2:X6}-0x{3:X6}\n3. Rebuild {4} legacy menu entrie(s) from current NOR headers\n\nThe menu ROM itself will not be erased, and game ROM data will not be touched.\n\nDo you want to continue?",
                repairPlan.RepairedMenuConfig.Status.ItemListAddress,
                repairPlan.RepairedMenuConfig.Status.ItemListAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                repairPlan.RepairedMenuConfig.Status.StatusAddress,
                repairPlan.RepairedMenuConfig.Status.StatusAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1,
                repairPlan.RepairedMenuConfig.ItemCount);
            return new RepairOperationPlan(kind, true, string.Empty,
                T("dialog", "repair_legacy_menu_confirm_title", "Repair Legacy Menu"),
                NormalizeDialogText(AppendPendingDraftResetWarning(message)), IsDestructive: true);
        }

        if (kind == RepairActionKind.InstallOrRecoverMenu)
        {
            if (!CanInstallOrRecoverMenuSafe(out string blocked)) return Blocked(blocked);
            var scanSnapshot = currentScanResult!;
            bool hasHeaderGames = scanSnapshot.Games.Any(g => !g.IsMenu && g.StartBucket > 0);
            if (!hasHeaderGames)
            {
                return new RepairOperationPlan(kind, true, string.Empty,
                    T("dialog", "repair_menu_confirm_title", "Repair Menu"),
                    NormalizeDialogText(AppendPendingDraftResetWarning(EmptyMenuDirectoryConfirmation(GetHeadAreaGame()))),
                    IsDestructive: true);
            }
            if (UsesSelectedMagicTargetMode())
            {
                byte[] wlMenu = LoadSelectedGbaMenuRom(usesWlLayout: true, out _);
                var wlPlan = WaterMagicUpgradeBuilder.BuildInstallPlan(wlMenu, scanSnapshot);
                int mappedBuckets = wlPlan.InstalledMenuConfig.Items.Sum(item => item.CoveredBucketCount);
                string wlMsg = wlPlan.DroppedHeadGame is not null
                    ? Tf("dialog", "repair_menu_wl_head_confirm_message",
                        "The first 4 MiB head area is currently occupied by:\n{0}\n\nContinuing will:\n1. Erase 0x000000-0x3FFFFF\n2. Flash the new WL menu\n3. Rewrite itemlist/status/WL mapping\n4. Rebuild {1} visible menu entries from current NOR headers\n5. Generate a WaterLink multicart\n\nThis will destroy the head-area game above.\n\nDo you want to continue?",
                        wlPlan.DroppedHeadGame.Title, wlPlan.InstalledMenuConfig.ItemCount)
                    : Tf("dialog", "repair_menu_wl_confirm_message",
                        "No menu config was detected on this cart.\n\nContinuing will:\n1. Erase 0x000000-0x3FFFFF\n2. Flash the new WL menu\n3. Rewrite itemlist/status/WL mapping\n4. Rebuild {0} visible menu entries from current NOR headers\n5. Generate a WaterLink multicart\n\nMapped 4MiB buckets this time: {1}\n\nDo you want to continue?",
                        wlPlan.InstalledMenuConfig.ItemCount, mappedBuckets);
                return new RepairOperationPlan(kind, true, string.Empty,
                    T("dialog", "repair_menu_confirm_title", "Repair Menu"),
                    NormalizeDialogText(AppendPendingDraftResetWarning(wlMsg)), IsDestructive: true);
            }
            else
            {
                byte[] legMenu = LoadSelectedGbaMenuRom(usesWlLayout: false, out _);
                var legPlan = WaterLegacyMenuRepairBuilder.BuildInstallPlan(
                    legMenu, scanSnapshot, IsBatteryPresentForSelectedMode(Profile));
                int saveStart = legPlan.InstalledMenuConfig.Status.StatusAddress + legPlan.InstalledMenuConfig.Status.SectorSize;
                bool battery = legPlan.InstalledMenuConfig.Status.BatteryPresent;
                string legMsg = legPlan.DroppedHeadGame is not null
                    ? Tf("dialog", "repair_menu_legacy_head_confirm_message",
                        battery
                            ? "The first 4 MiB head area is currently occupied by:\n{0}\n\nContinuing will:\n1. Rewrite the legacy menu area 0x000000-0x{2:X6}\n2. Preserve the save area 0x{3:X6}-0x3FFFFF\n3. Rewrite itemlist/status\n4. Rebuild {1} visible menu entries from current NOR headers\n5. Generate a Chis legacy multicart\n\nThis will destroy the head-area game above, but keep the battery save area intact.\n\nDo you want to continue?"
                            : "The first 4 MiB head area is currently occupied by:\n{0}\n\nContinuing will:\n1. Erase 0x000000-0x3FFFFF\n2. Flash the legacy menu\n3. Rewrite itemlist/status\n4. Rebuild {1} visible menu entries from current NOR headers\n5. Generate a Chis legacy multicart\n\nThis will destroy the head-area game above.\n\nDo you want to continue?",
                        legPlan.DroppedHeadGame.Title, legPlan.InstalledMenuConfig.ItemCount, saveStart - 1, saveStart)
                    : Tf("dialog", "repair_menu_legacy_confirm_message",
                        battery
                            ? "No menu config was detected on this cart.\n\nContinuing will:\n1. Rewrite the legacy menu area 0x000000-0x{1:X6}\n2. Preserve the save area 0x{2:X6}-0x3FFFFF\n3. Rewrite itemlist/status\n4. Rebuild {0} visible menu entries from current NOR headers\n5. Generate a Chis legacy multicart\n\nDo you want to continue?"
                            : "No menu config was detected on this cart.\n\nContinuing will:\n1. Erase 0x000000-0x3FFFFF\n2. Flash the legacy menu\n3. Rewrite itemlist/status\n4. Rebuild {0} visible menu entries from current NOR headers\n5. Generate a Chis legacy multicart\n\nDo you want to continue?",
                        legPlan.InstalledMenuConfig.ItemCount, saveStart - 1, saveStart);
                return new RepairOperationPlan(kind, true, string.Empty,
                    T("dialog", "repair_menu_confirm_title", "Repair Menu"),
                    NormalizeDialogText(AppendPendingDraftResetWarning(legMsg)), IsDestructive: true);
            }
        }

        return Blocked(T("client", "desk_repair_none", "No menu repair or recovery action applies to the current cartridge state."));
    }

    internal string BuildChm1ConversionConfirmMessage(
        WaterCartScanResult workScan,
        bool battery,
        bool keepSaveAreaInPlace,
        bool rebuildEmptyDirectory)
    {
        bool clearsBatterySaves = !battery &&
                                  workScan.MenuConfig.IsDetected &&
                                  workScan.MenuConfig.Status.BatteryPresent &&
                                  !keepSaveAreaInPlace;
        string confirmation = rebuildEmptyDirectory
            ? EmptyMenuDirectoryConfirmation()
            : clearsBatterySaves
                ? ShellText(
                    "更新 01G/02G 碎片管理菜单并切换到无电池模式？游戏 ROM 会保留。\n\n警告：原有 NOR 电池存档不会被迁移，切换后将以 0xFF 初始化并被永久清除。",
                    "Update the 01G/02G fragment management menu and switch to batteryless mode? Game ROMs are preserved.\n\nWarning: existing NOR battery saves will NOT be migrated; the save area will be initialized to 0xFF and those saves will be permanently erased.")
                : T("dialog", "chm1_menu_confirm",
                    "Update the 01G/02G fragment management menu and layout? Game ROMs are preserved. Existing NOR saves are moved to their corresponding slots.");
        if (GetHeadAreaGame() is { } headGame)
            confirmation += ShellText($"\n地址 0 处的游戏《{headGame.Title}》将被覆盖。",
                $"\nThe game at address zero ({headGame.Title}) will be overwritten.");
        return NormalizeDialogText(AppendPendingDraftResetWarning(confirmation));
    }

    internal Chm1PreparedPlan PrepareChm1Conversion(CancellationToken token, string? suppliedMenuPath = null, bool allowEmptyDirectory = true)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        if (!CanManageChm1())
            throw new InvalidOperationException(T("error", "chm1_scan_required",
                "Read and identify the 01G/02G fragment management cartridge first."));

        var source = currentScanResult!;
        int capacity = source.Geometry.DeviceSizeBytes > 0
            ? source.Geometry.DeviceSizeBytes
            : Math.Max(WaterWlMappingCodec.MinimumBucketCount, (int)source.WlMapping.Header.BucketOwnerCount) * Chm1Layout.BucketBytes;
        var workScan = source.WithWriteGeometry(Math.Min(capacity, Chm1Layout.MaxCapacity), Chm1Layout.SectorBytes);
        string portName = RequirePort();
        var programmerKind = GetRequiredSelectedProgrammerKind();
        bool magic = UsesChm1Mode(Profile);
        bool battery = IsBatteryPresentForSelectedMode(Profile);
        byte[] menu = suppliedMenuPath is null
            ? LoadSelectedGbaMenuRom(magic, menuSelection, out _)
            : LoadMenuRomForUpdate(suppliedMenuPath, magic, out _);

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, programmerKind);
        bool keepSaveAreaInPlace = !workScan.MenuConfig.IsDetected || Chm1MenuBuilder.CanKeepSaveAreaInPlace(workScan, magic, battery);
        byte[] original = keepSaveAreaInPlace
            ? new byte[Chm1Layout.BucketBytes]
            : ReadRomRangeFromDevice(protocol, programmerKind, 0, Chm1Layout.BucketBytes);
        if (keepSaveAreaInPlace && !workScan.WlMapping.IsDetected)
        {
            int selectedBucket = -1;
            byte[] signature = new byte[4];
            foreach (int offset in new[] { 0xB0000, Chm1Layout.MappingOffset })
            {
                if (!ReadRomRangeWithSelectedBucket(protocol, programmerKind, (uint)offset, signature, ref selectedBucket))
                    throw new IOException(Tf("error", "read_save_range_failed", "Failed to read save data at 0x{0:X6}.", offset));
                signature.CopyTo(original, offset);
            }
        }
        bool rebuildEmptyDirectory = allowEmptyDirectory && Chm1MenuBuilder.RequiresEmptyDirectoryRebuild(original, workScan);
        byte[] head = Chm1MenuBuilder.BuildHead(original, menu, workScan, magic, battery, rebuildEmptyDirectory, keepSaveAreaInPlace);
        byte[]? previousMenu = keepSaveAreaInPlace ? null : original;
        if (!rebuildEmptyDirectory && GbaMenuRomService.SupportsCovers(menu))
            PreserveCurrentGbaMenuCovers(protocol, programmerKind, workScan, head, previousMenu);
        else if (!rebuildEmptyDirectory && workScan.MenuConfig.IsDetected && !workScan.IsUniversalGbaMenuDetected)
            PreserveCurrentMenuBackground(protocol, programmerKind, workScan, head, magic, previousMenu);

        string confirmation = BuildChm1ConversionConfirmMessage(workScan, battery, keepSaveAreaInPlace, rebuildEmptyDirectory);

        return new Chm1PreparedPlan(source, workScan, head, magic, battery, rebuildEmptyDirectory, keepSaveAreaInPlace,
            T("ui", "update_menu", "Update Menu"), confirmation);
    }

    internal void ExecuteChm1Conversion(Chm1PreparedPlan prepared, CancellationToken token)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        if (!CanManageChm1())
            throw new InvalidOperationException(T("error", "chm1_scan_required",
                "Read and identify the 01G/02G fragment management cartridge first."));

        string portName = RequirePort();
        var programmerKind = GetRequiredSelectedProgrammerKind();
        const string label = "01G/02G fragment management menu";
        var segments = prepared.RebuildEmptyDirectory || prepared.KeepSaveAreaInPlace
            ? BuildWaterLinkInheritedMenuWriteSegments(prepared.Head, new WaterMenuConfigInfo
            {
                Status = Chm1MenuBuilder.CreateStatus(new(), [], prepared.Magic, prepared.Battery),
            }, includeWlMapping: prepared.Magic || prepared.RebuildEmptyDirectory)
            : [new WaterNorWriteSegment { StartAddress = 0, Data = prepared.Head, Label = label }];

        using (var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token })
        {
            OpenProgrammerProtocol(protocol, programmerKind);
            BeginMeasuredProgress(T("ui", "update_menu", "Update Menu"),
                segments.Sum(segment => CountRewriteRangeProgressWorkBytes(segment.Data, prepared.WorkScan.Geometry)),
                segments.Sum(segment => CountRewriteRangeProgressUnits(segment.Data, prepared.WorkScan.Geometry)));
            var sectors = segments.SelectMany(segment =>
                BuildNorSectorWriteBatch(segment.StartAddress, segment.Data, Chm1Layout.SectorBytes, segment.Label)).ToList();
            RewriteNorSectorBatch(protocol, sectors, prepared.SourceScan.Geometry, programmerKind);
            CompleteGbaRomProgress(protocol);
        }

        ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(prepared.SourceScan, headImage: prepared.Head));
        AppendLog(T("log", "chm1_menu_done", "01G/02G fragment management menu and save layout updated."));
    }

    internal void ExecuteRepair(RepairActionKind kind, CancellationToken token, bool clearConfigArea = false)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        string portName = RequirePort();
        var scanSnapshot = currentScanResult!;

        switch (kind)
        {
            case RepairActionKind.RepairMagicMetadata:
            {
                if (!CanRepairMagicMetadataSafe(out string blocked)) throw new InvalidOperationException(blocked);
                var plan = WaterMagicUpgradeBuilder.BuildRepairPlan(scanSnapshot);
                RepairMagicMetadataOnDevice(portName, GetRequiredSelectedProgrammerKind(), scanSnapshot, plan);
                ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(
                    scanSnapshot, plan.RepairedMenuConfig, mappingSector: plan.MappingSector));
                AppendLog(T("log", "repair_magic_done", "Magic itemlist and WL mapping sector were repaired successfully."));
                return;
            }
            case RepairActionKind.UpgradeWaterLinkFromLegacy:
            {
                if (!CanUpgradeWaterLinkSafe(out string blocked)) throw new InvalidOperationException(blocked);
                var updatePlan = BuildWaterLinkMenuUpdatePlan(scanSnapshot);
                byte[] head = UpdateWaterLinkMenuOnDevice(portName, GetRequiredSelectedProgrammerKind(), scanSnapshot, updatePlan,
                    T("ui", "repair_menu", "Repair Menu"), preserveCurrentBackground: false, preserveCurrentCovers: true);
                ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(scanSnapshot, updatePlan.MenuConfig, head));
                AppendLog(T("log", "repair_menu_done_wl_from_legacy",
                    "WL menu, itemlist, status, and WL mapping were rebuilt from the current legacy menu config."));
                return;
            }
            case RepairActionKind.RepairLegacyBatterySave:
            {
                if (!CanRepairLegacyBatterySaveMetadataSafe(out string blocked)) throw new InvalidOperationException(blocked);
                var repairPlan = WaterLegacyMenuRepairBuilder.BuildBatterySaveMetadataRepairPlan(scanSnapshot);
                RepairLegacyMenuOnDevice(portName, GetRequiredSelectedProgrammerKind(), scanSnapshot, repairPlan);
                ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(scanSnapshot, repairPlan.RepairedMenuConfig));
                AppendLog(T("log", "repair_legacy_save_slots_done", "Legacy menu save slots were assigned successfully."));
                return;
            }
            case RepairActionKind.RepairLegacyMenu:
            {
                if (!CanRepairLegacyMenuSafe(out string blocked)) throw new InvalidOperationException(blocked);
                var repairPlan = WaterLegacyMenuRepairBuilder.BuildRepairPlan(
                    scanSnapshot, IsBatteryPresentForSelectedMode(Profile));
                RepairLegacyMenuOnDevice(portName, GetRequiredSelectedProgrammerKind(), scanSnapshot, repairPlan);
                ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(scanSnapshot, repairPlan.RepairedMenuConfig));
                AppendLog(T("log", "repair_legacy_menu_done", "Legacy menu itemlist/status were written successfully."));
                return;
            }
            case RepairActionKind.InstallOrRecoverMenu:
            {
                if (!CanInstallOrRecoverMenuSafe(out string blocked)) throw new InvalidOperationException(blocked);
                var programmerKind = GetRequiredSelectedProgrammerKind();
                bool hasHeaderGames = scanSnapshot.Games.Any(g => !g.IsMenu && g.StartBucket > 0);
                if (!hasHeaderGames)
                {
                    if (UsesSelectedMagicTargetMode())
                    {
                        var emptyPlan = BuildWaterLinkMenuUpdatePlan(scanSnapshot, clearConfigArea: true);
                        byte[] head = UpdateWaterLinkMenuOnDevice(portName, programmerKind, scanSnapshot, emptyPlan,
                            T("ui", "repair_menu", "Repair Menu"), preserveCurrentBackground: false, preserveCurrentCovers: false);
                        ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(scanSnapshot, emptyPlan.MenuConfig, head));
                    }
                    else
                    {
                        var legPlan = BuildLegacyMenuUpdatePlan(scanSnapshot);
                        byte[] head = UpdateLegacyMenuOnDevice(portName, programmerKind, scanSnapshot, legPlan);
                        ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(
                            scanSnapshot, legPlan.MenuConfig, head, preserveWlMapping: legPlan.MenuConfig.Status.BatteryPresent));
                    }
                    AppendLog(T("client", "desk_repair_done", "Menu repair / recovery complete."));
                    return;
                }
                if (UsesSelectedMagicTargetMode())
                {
                    byte[] menu = LoadSelectedGbaMenuRom(usesWlLayout: true, out string menuPath);
                    var wlPlan = WaterMagicUpgradeBuilder.BuildInstallPlan(menu, scanSnapshot);
                    InstallMagicMenuOnDevice(portName, programmerKind, scanSnapshot, wlPlan, menuPath);
                    ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(
                        scanSnapshot, wlPlan.InstalledMenuConfig, wlPlan.HeadAreaImage));
                    AppendLog(T("log", "repair_menu_done_wl",
                        "WL menu head area, itemlist, status, and WL mapping were written successfully."));
                }
                else
                {
                    byte[] menu = LoadSelectedGbaMenuRom(usesWlLayout: false, out string menuPath);
                    var legPlan = WaterLegacyMenuRepairBuilder.BuildInstallPlan(
                        menu, scanSnapshot, IsBatteryPresentForSelectedMode(Profile));
                    InstallLegacyMenuOnDevice(portName, programmerKind, scanSnapshot, legPlan, menuPath);
                    ApplyRepairedScanResult(WaterCartScanner.RebuildCachedGbaMenuResult(
                        scanSnapshot, legPlan.InstalledMenuConfig, legPlan.HeadAreaImage,
                        preserveWlMapping: legPlan.InstalledMenuConfig.Status.BatteryPresent));
                    AppendLog(T("log", "repair_menu_done_legacy",
                        "Legacy menu head area, itemlist, and status were written successfully."));
                }
                return;
            }
            case RepairActionKind.RebuildBeggarMaxMenu:
            {
                if (!CanRebuildBeggarMaxMenu(out string blocked)) throw new InvalidOperationException(blocked);
                var workspaceSnapshot = scanSnapshot.Entries
                    .Where(entry => !entry.IsMenu && entry.RomOffsetBank >= 0 && entry.RomBankCount > 0)
                    .Select(entry => new WorkspaceListRow
                    {
                        CartEntry = entry,
                        GbcDedicatedSaveAllocationOverride = entry.HasBattery && entry.RamBankCount > 0
                            ? !entry.UsesSharedSave : null,
                    })
                    .ToArray();
                var gbcLang = GetSelectedGbcMenuLanguageMode();
                bool forceEmpty = clearConfigArea || workspaceSnapshot.Length == 0;
                if (!forceEmpty)
                    ValidateBeggarMaxWorkspaceSnapshot(workspaceSnapshot, Profile, gbcLang);
                var refreshed = forceEmpty
                    ? RewriteEmptyBeggarMaxMenuOnDevice(portName, scanSnapshot, Profile, FontPath, null, gbcLang, clearConfigArea: true, token)
                    : ImportRomFilesOnDevice(portName, ProgrammerKind.BeggarLegacy, scanSnapshot, workspaceSnapshot,
                        Profile, false, FontPath, null, gbcLang, cancellationToken: token);
                ApplyRepairedScanResult(refreshed);
                AppendLog(T("log", forceEmpty ? "beggar_max_update_menu_done_clear" : "beggar_max_update_menu_done_inherit",
                    forceEmpty
                        ? "MBCX configuration cleared and empty menu written."
                        : "MBCX menu updated while preserving the current directory."));
                return;
            }
            default:
                throw new InvalidOperationException(T("client", "desk_repair_none",
                    "No menu repair or recovery action applies to the current cartridge state."));
        }
    }
}
