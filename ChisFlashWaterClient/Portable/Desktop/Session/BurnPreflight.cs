using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed record GbaConversionChoiceOption(
    string CurrentGameTitle,
    int PendingGameCount,
    bool OriginalLengthUnknown,
    long ReservedBytes,
    string KeepDetail,
    string DiscardDetail,
    string SummaryNotice);

internal sealed record BurnPreflightPlan(
    bool CanProceed,
    string BlockedTitle,
    string BlockedMessage,
    string ConfirmTitle,
    string ConfirmMessage,
    bool RequiresGbcEnglishMenuConfirm,
    string GbcEnglishConfirmTitle,
    string GbcEnglishConfirmMessage,
    GbaConversionChoiceOption? GbaConversionChoice);

internal sealed partial class Form1
{
    private bool TryValidateGbaBatterySaveSlotCount(
        WaterCartScanResult effectiveScan,
        IReadOnlyList<WorkspaceListRow> snapshot,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        if (!IsBatteryPresentForSelectedMode(Profile) || snapshot.Count == 0)
            return true;
        try
        {
            byte[] menu = LoadSelectedGbaMenuRom(UsesWlTargetPlanningMode(Profile), out _);
            var probe = CreateGbaConversionRequest(effectiveScan, Profile, string.Empty, string.Empty, []);
            int maxSaveSlots = CompilationBuilder.GetMaxBatterySaveSlotCount(
                menu.Length, probe.Cartridge, probe.FlashCartMode);
            int neededSlots = 0;
            foreach (var row in snapshot)
            {
                byte? saveType = row.PendingItem is { } item
                    ? ResolveLegacyMenuSaveTypeOverride(item)
                    : row.CartEntry?.SaveType is byte existing and > 0 ? existing : null;
                if (saveType is not 0)
                    neededSlots++;
            }
            if (neededSlots > maxSaveSlots)
            {
                errorMessage = Tf("error", "legacy_mode_no_save_slot",
                    "No free legacy save slot remains ({0}/{1}).", neededSlots, maxSaveSlots);
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    internal bool TryValidateWorkspaceCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (IsMtpSession)
        {
            var summary = GetCapacitySummary();
            if (summary.IsOverCapacity)
            {
                errorMessage = T("client", "multicart_exceeds_nor", "The multicart list exceeds the detected NOR capacity.");
                return false;
            }
            return true;
        }
        if (IsSuperChisSession)
            return TryValidateSuperChisWorkspaceForBurn(out errorMessage);

        var scan = currentScanResult;
        if (scan is null) return true;

        var snapshot = CreateWorkspaceSnapshot();
        try
        {
            foreach (var row in snapshot)
            {
                if (row.PendingItem is { ReplacementCapacityBytes: > 0 } item)
                    EnsureReplacementRomFits(item, GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, Profile));
            }
        }
        catch (InvalidOperationException ex)
        {
            errorMessage = ex.Message;
            return false;
        }

        // P1-06: 与 Programming.Burn 使用同一有效规划几何，避免 CFI 空白绕过容量检查。
        var effectiveScan = (scan.Geometry.IsCfiWindowBlank || scan.Geometry.DeviceSizeBytes <= 0 || scan.Geometry.SectorSizeBytes <= 0)
            ? PlanningScan(scan)
            : scan;
        int effectiveCapacity = effectiveScan.Geometry.DeviceSizeBytes;

        if (IsFixed)
        {
            int targetImageBytes = ActiveMbc5Layout.ImageCapacityBytes;
            if (effectiveCapacity > 0 && targetImageBytes > effectiveCapacity)
            {
                errorMessage = T("error", "gbc_image_too_large", "The ROM exceeds the detected NOR capacity.");
                return false;
            }
            return true;
        }

        if (IsRtc)
        {
            if (gbcImageData is null)
            {
                errorMessage = ShellText("请先导入要烧录的 GB/GBC 游戏 ROM。", "Import a GB/GBC ROM before burning.");
                return false;
            }
            if (gbcImageData.Length > GbcRtcRomValidator.MaximumGameBytes ||
                (effectiveCapacity > 0 && gbcImageData.Length > effectiveCapacity))
            {
                errorMessage = T("error", "gbc_image_too_large", "The ROM exceeds the detected NOR capacity.");
                return false;
            }
            return true;
        }

        if (IsMix)
        {
            var invalidChecked = mixGames.Where(g => g.Enabled && !g.Info.CanPack).ToArray();
            if (invalidChecked.Length > 0)
            {
                errorMessage = ShellText(
                    $"有 {invalidChecked.Length} 个已勾选游戏格式/配置无效，请取消勾选或移除后再烧录。",
                    $"{invalidChecked.Length} checked game(s) have invalid format or configuration. Uncheck or remove them before burning.");
                return false;
            }
            try
            {
                int mixCap = effectiveCapacity > 0 ? Math.Min(effectiveCapacity, FcMbcxCodec.CapacityBytes) : FcMbcxCodec.CapacityBytes;
                _ = FcMbcxCodec.Plan(mixGames, mixCap, preserveLocations: mixSnapshot?.IsFc == true);
                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        if (scan.IsVfhram) return true;

        if (!IsGb && !HasMenu)
        {
            if (GameCount == 0) return true;
            var singleRow = snapshot.FirstOrDefault();
            if (singleRow?.PendingItem is { } singleItem)
            {
                long estLen = GetEstimatedPreparedRomLengthBytes(singleItem, singleItem.FileSizeBytes, Profile);
                if (estLen <= 0 || estLen > ChisFlash10Image.CapacityBytes ||
                    (effectiveCapacity > 0 && estLen > effectiveCapacity))
                {
                    errorMessage = T("client", "game_length_invalid", "The game length is invalid or exceeds the detected NOR capacity.");
                    return false;
                }
            }
            return true;
        }

        if (!IsGb && IsGbaConversionDraft())
        {
            long bucket = WaterCartScanner.BucketSizeBytes;
            var keptRows = keepCurrentGbaGame && gbaIncludeCartGameInDraft
                ? snapshot.Where(row => row.CartEntry is not null && row.PendingItem is null).ToArray()
                : [];
            long bytes = bucket + snapshot.Where(row => row.PendingItem is not null)
                .Sum(row => ((GetEstimatedPreparedRomLengthBytes(row.PendingItem!, row.PendingItem!.FileSizeBytes, Profile) + bucket - 1) / bucket) * bucket);
            if (keptRows.Length > 0)
            {
                long reserved = GetGbaPreservationLength();
                bytes += ((reserved + bucket - 1) / bucket) * bucket;
            }
            if (effectiveCapacity > 0 && bytes > effectiveCapacity)
            {
                errorMessage = T("client", "multicart_exceeds_nor", "The multicart list exceeds the detected NOR capacity.");
                return false;
            }
            var finalRows = keepCurrentGbaGame
                ? snapshot
                : snapshot.Where(r => r.PendingItem is not null).ToArray();
            return TryValidateGbaBatterySaveSlotCount(effectiveScan, finalRows, out errorMessage);
        }

        if (scan.IsBeggarMaxGbcMode)
        {
            if (ShouldEraseGbcFreeMenu(snapshot) || (IsGbcFreeWorkspace() && HasGbcFreeMenu() && snapshot.Count == 0))
                return true;
            if (IsGbcFreeWorkspace() && !HasGbcFreeMenu() && snapshot.Count == 1 && snapshot[0].PendingItem is { } single)
            {
                if (effectiveCapacity <= 0 || Math.Max(single.FileSizeBytes, single.GameBoyEffectiveRomSizeBytes) <= effectiveCapacity)
                    return true;
                errorMessage = T("error", "gbc_image_too_large", "The ROM exceeds the detected NOR capacity.");
                return false;
            }
            // P1-04: 所有非空自由合卡目录草稿均完整模拟 ROM 与 SRAM bank 分配（含仅改独占存档/搬移场景）。
            try
            {
                var gbcLang = GetSelectedGbcMenuLanguageMode();
                ValidateBeggarMaxWorkspaceSnapshot(snapshot, Profile, gbcLang);
                var rowPlans = AnalyzeBeggarMaxWorkspaceRows(snapshot, Profile, gbcLang);
                AllocateBeggarMaxRomBanks(rowPlans);
                AllocateBeggarMaxSaveBanks(rowPlans, Profile);
                return true;
            }
            catch (InvalidOperationException ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        if (Profile == BurnProfileMode.WaterLinkChdr)
            return true;

        if (NeedsFullLayout())
        {
            long bucket = WaterCartScanner.BucketSizeBytes;
            long total = bucket;
            foreach (var row in snapshot)
            {
                long rowLen = row.PendingItem is { } item
                    ? GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, Profile)
                    : row.CartEntry is { } entry ? KnownGbaSourceLength(entry) : 0L;
                if (rowLen > 0)
                    total += ((rowLen + bucket - 1) / bucket) * bucket;
            }
            if (effectiveCapacity > 0 && total > effectiveCapacity)
            {
                errorMessage = T("client", "multicart_exceeds_nor", "The multicart list exceeds the detected NOR capacity.");
                return false;
            }
            return TryValidateGbaBatterySaveSlotCount(effectiveScan, snapshot, out errorMessage);
        }

        if (snapshot.All(row => !row.IsPending))
            return true;

        try
        {
            WaterCartScanResult plannedScan = BuildWorkspacePlanningScanResult(effectiveScan, snapshot, Profile);
            bool useExistingWl = effectiveScan.WlMapping.IsDetected && !HasPendingGbaWorkspaceClear();
            foreach (var row in snapshot.OrderBy(r => r.CartEntry is null).ThenBy(r => r.CartEntry?.SaveType is not > 0))
            {
                if (!row.IsPending || row.PendingItem is null)
                    continue;
                var item = row.PendingItem;
                long fileSizeBytes = Math.Max(1L, item.FileSizeBytes);
                int plannedRomLengthBytes = GetEstimatedPreparedRomLengthBytes(item, fileSizeBytes, Profile);
                byte? legacyMenuSaveTypeOverride = ResolveLegacyMenuSaveTypeOverride(item);
                WaterRomImportPlan plan = WaterRomImportPlanner.Plan(
                    plannedScan,
                    item.FilePath,
                    CapacityPlanningPlaceholderRom,
                    GetWorkspaceRowDisplayTitle(row),
                    plannedRomLengthBytes,
                    legacyMenuSaveTypeOverride,
                    row.CartEntry,
                    useExistingWl);
                plannedScan = RebuildImportedScanResult(plannedScan, plan, string.Empty);
            }
            return true;
        }
        catch (InvalidOperationException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private GbaConversionChoiceOption? BuildGbaConversionChoiceOption(WaterCartScanResult scan)
    {
        if (IsSuperChisSession || IsMtpSession || IsGb || !IsGbaConversionDraft() || !gbaIncludeCartGameInDraft)
            return null;
        if (GetGbaSingleGame() is not { } currentGame)
            return null;
        if (!workspaceRows.Any(row => row.CartEntry is not null && row.PendingItem is null))
            return null;

        int pendingCount = workspaceRows.Count(row => row.PendingItem is not null);
        bool unknownLen = KnownGbaSourceLength(currentGame) == 0;
        long reserved = GetGbaPreservationLength();
        // P1-02: 与当前实际 BuildImage + Multicart 写入流程完全对齐。
        string keepDetail = ShellText("整个旧游戏将搬移到合卡游戏区。", "The entire old game will be moved to the multicart game area.");
        if (unknownLen)
        {
            string range = FormatMiBSize(reserved);
            keepDetail += ShellText($" 旧 ROM 长度未知，自动预留 {range}。", $" Original ROM length unknown; reserving {range}.");
        }
        if (scan.MenuConfig is { IsDetected: true, Status.BatteryPresent: true } &&
            currentGame.SaveType is > 0 && !IsBatteryPresentForSelectedMode(Profile))
        {
            keepDetail += "\n" + ShellText(
                "警告：目标模式不使用本地 NOR 电池存档，原有本地 NOR 存档不会被迁移，并将在重写前 4 MiB 时清除。",
                "Warning: the target profile does not use local NOR battery saves; existing local NOR saves will NOT be migrated and will be erased when the first 4 MiB is rewritten.");
        }
        string discardDetail = ShellText(
            "旧游戏不加入新菜单（仅从转换列表排除，不额外擦除其旧启动扇区；前 4 MiB 菜单区及新游戏覆盖区域仍会被写入）。",
            "The old game will be omitted from the new menu (excluded from the conversion list without erasing its old boot sector separately; the first 4 MiB menu area and areas covered by new games will still be written).");
        string summary = ShellText(
            $"将加入 {pendingCount} 个新游戏。先写游戏，最后覆盖前 4 MiB 写入菜单。未保留的旧内容可能被覆盖。",
            $"Add {pendingCount} new game(s). Games are written first, then the menu replaces the first 4 MiB. Other existing content may be overwritten.")
            + (HasPendingGbaWorkspaceClear() ? "\n" + GbaWorkspaceClearConfirmation() : "")
            + GbaMappedHeadEraseNotice(scan);
        return new GbaConversionChoiceOption(
            currentGame.Title,
            pendingCount,
            unknownLen,
            reserved,
            keepDetail,
            discardDetail,
            NormalizeDialogText(summary));
    }

    internal string BuildBurnConfirmationMessage(WaterCartScanResult scan, bool keepCurrentGbaGame = true)
    {
        string detail = $"{PortName} · {ProfileName(Profile)}\n{scan.ChipName}  {scan.RawNorIdHex}\n";
        if (Profile == BurnProfileMode.GbcUnselected)
            throw new InvalidOperationException(ProfileName(Profile));
        if (!changed)
            throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));
        if (IsSuperChisSession)
            return DescribeSuperChisWrite();

        var snapshot = CreateWorkspaceSnapshot();
        var pendingRows = snapshot.Where(r => r.PendingItem is not null).Select(r => r.PendingItem!).ToArray();
        bool eraseGbcMenu = ShouldEraseGbcFreeMenu(snapshot);
        bool emptyGbcDirectory = IsGbcFreeWorkspace() && HasGbcFreeMenu() && snapshot.Count == 0;
        bool burnGbcSingle = IsGbcFreeWorkspace() && !HasGbcFreeMenu() && !eraseGbcMenu && pendingRows.Length == 1;
        bool updatesGbaMenu = !IsGb && HasGbaMenuSelectionChanges(scan);
        bool metadataOnly = pendingRows.Length == 0 && !HasPendingGbaWorkspaceClear() && !eraseGbcMenu && !emptyGbcDirectory;

        if (Profile == BurnProfileMode.WaterLinkChdr)
        {
            BuildChdrDirectoryDraft(scan);
            detail += LocalizedText.T("client", "chdr_confirm",
                "Commit the CHDR directory changes. Removed entries will disappear from the menu. ROM data and save slots are retained.");
            return detail + ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。", $"\n{GameCount} games in the workspace. Apply changes to this cartridge?");
        }
        if (HasTitleOnlyChange())
        {
            if (HasInstalledMenuTitleOnlyChange())
            {
                string menuTitle = (IsGb ? GetGbcFreeMenuTitleDraft(scan) : GetInstalledGbaMenuTitleDraft(scan))!;
                detail += ShellText($"将把卡内菜单 ROM 头改名为 {menuTitle}，并擦写头部所在扇区。",
                    $"Rename the on-cartridge menu ROM header to {menuTitle} and rewrite its flash sector.");
            }
            else if (IsFixed)
            {
                detail += ShellText("将仅重写标题所在扇区，不进行整片 NOR 擦除。",
                    "Only the title sector(s) will be rewritten; the full NOR will not be erased.");
                detail += "\n\n" + BuildMbc5FirmwareMatchNotice();
            }
            else
            {
                detail += ShellText("将仅擦写标题所在扇区。", "Rewrite only the sectors containing edited ROM titles.");
            }
            return detail + ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。", $"\n{GameCount} games in the workspace. Apply changes to this cartridge?");
        }
        if (IsMix)
        {
            if (currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(ShellText("VFHRAM 保留系统区，不允许使用 MIX 模式写入。",
                    "VFHRAM reserves a system area and cannot be written using MIX mode."));
            var mix = RequireMix();
            if (!mix.IsFc)
                detail += (mix.Warning ?? "") + ShellText("\n将重建 MIX v2 目录并覆盖原卡内容。", "\nConvert to MIX v2 and replace the current contents.");
            var newMix = mixGames.Where(g => g.Enabled && g.OriginalOffset < 0).ToArray();
            int uncheckedCount = mixGames.Count(g => !g.Enabled);
            if (newMix.Length > 0)
                detail += "\n" + ShellText($"待写入游戏（{newMix.Length} 个）：", $"Pending games ({newMix.Length}):") + "\n" +
                          string.Join("\n", newMix.Select(g => $"- [{g.Platform}] {g.Name} ({FormatMiBSize(g.RomBytes)})"));
            if (uncheckedCount > 0)
                detail += "\n" + ShellText($"未勾选游戏（{uncheckedCount} 个）不会写入卡带。",
                    $"{uncheckedCount} unchecked game(s) will not be written.");
            int checkedTotal = mixGames.Count(g => g.Enabled);
            return detail + ShellText($"\n将写入 {checkedTotal} 个已勾选游戏。继续将把变更写入卡带。",
                $"\n{checkedTotal} checked game(s) will be written. Apply changes to this cartridge?");
        }
        if (IsFixed || IsRtc)
        {
            if (currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(ShellText("VFHRAM 保留系统区，不允许使用固定槽或完整镜像模式写入。",
                    "VFHRAM reserves a system area and cannot be written using fixed-slot or full-image modes."));
            detail += IsRtc
                ? ShellText("将仅擦写源 ROM 覆盖的 NOR 区域（标准 MBC3 ≤2 MiB / MBC30 ≤4 MiB），独立 SRAM 保留。",
                    "Erase and write only the NOR region covered by the source ROM (MBC3 ≤2 MiB / MBC30 ≤4 MiB). Separate SRAM is preserved.")
                : ShellText("将完整擦写 NOR，覆盖卡内所有游戏。独立 SRAM 保留。", "Erase the entire NOR and replace all games. Separate SRAM is preserved.");
            if (IsFixed)
            {
                detail += "\n\n" + BuildMbc5FirmwareMatchNotice();
                var slotLines = Enumerable.Range(1, ActiveMbc5Layout.NumberOfSlots - 1)
                    .Select(slot => (Slot: slot, Content: ActiveMbc5Layout.GetContent(slot)))
                    .Where(x => x.Content is not null)
                    .Select(x => $"- Slot {x.Slot:00}: {x.Content!.Title} ({FormatMiBSize(x.Content.Data.Length)})")
                    .ToArray();
                if (slotLines.Length > 0)
                    detail += "\n" + string.Join("\n", slotLines);
            }
            if (IsRtc)
            {
                if (gbcImageData is not null)
                    detail += "\n" + ShellText($"目标镜像大小：{FormatMiBSize(SelectedGbcImageCapacity())}（源 ROM：{FormatMiBSize(gbcImageData.Length)}）",
                        $"Target image: {FormatMiBSize(SelectedGbcImageCapacity())} (source ROM: {FormatMiBSize(gbcImageData.Length)})");
                detail += "\n" + RtcHeaderNotice(InspectRtcGame(gbcImageData));
            }
            return detail + ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。", $"\n{GameCount} games in the workspace. Apply changes to this cartridge?");
        }
        if (scan.IsVfhram)
        {
            detail += ShellText("将当前游戏列表写入 VFHRAM？本次只写映射分区中的新游戏和 A/B 目录，保留现有菜单、救援和存档。",
                "Write this VFHRAM game list? Only the mapped space for new games and the A/B directory are written. The menu, rescue image and saves are preserved.");
            if (pendingRows.Length > 0)
                detail += "\n" + FormatPendingBurnItemsList(pendingRows, includeGbaPatch: false);
        }
        else if (eraseGbcMenu)
        {
            detail += ShellText("将擦除 GB 菜单和目录区的前 1 MiB。", "Erase the first 1 MiB containing the GB menu and directory.");
        }
        else if (burnGbcSingle)
        {
            detail += string.Format(
                ShellText("从地址 0 烧录单个游戏 {0}（{1}）？确认后会擦除游戏占用的扇区和待清除的旧菜单区，存档保留。",
                    "Write the single game {0} ({1}) at address 0? This erases its target sectors and any menu area marked for clearing. Saves are preserved."),
                pendingRows[0].FileName, FormatMiBSize(pendingRows[0].FileSizeBytes));
        }
        else if (emptyGbcDirectory)
        {
            detail += ShellText("要写入 MAX/MBCX 空菜单目录吗？本次只更新菜单和配置区，旧游戏将从菜单中移除。",
                "Write an empty MAX/MBCX menu directory? This updates the menu and configuration. Old games will disappear from the menu.");
            if (HasPendingMenuHeaderTitleDraft() && GetCurrentMenuHeaderTitleDisplay() is { Length: > 0 } emptyGbcTitle)
                detail += "\n" + ShellText($"菜单 ROM 头标题：{emptyGbcTitle}", $"Menu ROM header title: {emptyGbcTitle}");
        }
        else if (IsGbcFreeWorkspace() && HasMenu)
        {
            if (snapshot.Any(row => row.PendingItem is null && row.CartEntry is { RomOffsetBank: 0 }))
                detail += ShellText("将把地址 0 的单卡游戏搬移到合卡游戏区，再写入菜单和目录。",
                    "The single game at address 0 will be moved to the game area before writing the menu and directory.");
            else if (metadataOnly)
                detail += ShellText($"将更新 {MenuName} 菜单和目录，不写入新 ROM 数据。游戏 ROM 保留在原位置。",
                    $"Update the {MenuName} menu and directory without writing new ROM data. Game ROMs remain in place.");
            else
                detail += ShellText($"将更新 {MenuName} 菜单和目录。", $"Update the {MenuName} menu and directory.");
            if (HasPendingMenuHeaderTitleDraft() && GetCurrentMenuHeaderTitleDisplay() is { Length: > 0 } gbcMenuTitle)
                detail += "\n" + ShellText($"菜单 ROM 头标题：{gbcMenuTitle}", $"Menu ROM header title: {gbcMenuTitle}");
            if (pendingRows.Length > 0)
                detail += "\n" + FormatPendingBurnItemsList(pendingRows, includeGbaPatch: false);
            detail += MaxSaveMigrationNotice(snapshot);
        }
        else if (!IsGb)
        {
            bool hasClear = HasPendingGbaWorkspaceClear();
            if (hasClear)
                detail += GbaWorkspaceClearConfirmation();

            if (hasClear && GameCount == 0 && !HasMenu)
            {
                // 纯清空配置/工作区
            }
            else if (GameCount == 0 && !HasMenu && HasPendingGbaHeadRemoval())
            {
                detail += (hasClear ? "\n" : "") + ShellText("将擦除首扇区并填入 CHIS，原游戏将无法启动。", "Erase the boot sector and fill it with CHIS. The game will no longer boot.");
            }
            else if (!HasMenu)
            {
                if (pendingRows.Length > 0)
                {
                    var item = pendingRows[0];
                    string patchText = FormatPendingPatchDisplay(item);
                    int estLen = GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, Profile);
                    string sizeText = estLen != item.FileSizeBytes
                        ? $"{FormatMiBSize(item.FileSizeBytes)} → {FormatMiBSize(estLen)}"
                        : FormatMiBSize(item.FileSizeBytes);
                    detail += (hasClear ? "\n\n" : "") + Tf("client", "single_burn_confirm",
                        "Write {0} ({1}) from address 0?\n\nThis overwrites the existing content in that range.\n{2}\nData on the separate save chip will be preserved.",
                        item.FileName, sizeText, patchText);
                }
                else
                {
                    detail += (hasClear ? "\n" : "") + ShellText("将从地址 0 开始覆盖游戏 ROM。", "Overwrite the game ROM starting at address 0.");
                }
            }
            else if (metadataOnly && !NeedsFullLayout())
            {
                string modeText = UsesWlManagementMode(scan, Profile)
                    ? T("value", "mode_magic", "Magic")
                    : T("value", "mode_legacy", "Legacy");
                string mappingText = UsesWlManagementMode(scan, Profile)
                    ? T("value", "apply_workspace_mapping_suffix", " and WL mapping")
                    : string.Empty;
                detail += (hasClear ? "\n\n" : "") + (removedGbaGames.Count > 0
                    ? ShellText("应用当前工作区改动并更新合卡菜单目录？本次不会写入新的 ROM 数据。",
                        "Apply the workspace changes and update the multicart directory? No new ROM data will be written.")
                    : Tf("dialog", updatesGbaMenu ? "apply_gba_menu_confirm_message" : "apply_workspace_confirm_message",
                        updatesGbaMenu
                            ? "Apply the selected GBA menu to the cart in {0} mode?\n\nNo game ROM data will be written. This will rewrite the head-area menu program and menu metadata{1}."
                            : "Apply the current workspace changes to the cart in {0} mode?\n\nNo new ROM data will be written. This will only rewrite the menu metadata{1}.",
                        modeText, mappingText));
            }
            else
            {
                // P1-11: 清空后再加入游戏时保留后续重排与 ROM/补丁明细，不得被 hasClear 截断。
                if (hasClear) detail += "\n\n";
                if (NeedsFullLayout())
                {
                    detail += ShellText("将按工作区顺序重新分配游戏区，最后覆盖前 4 MiB 菜单和目录。",
                        "Repack games and replace the first 4 MiB containing the menu and directory.");
                    if (IsGbaConversionDraft() && !keepCurrentGbaGame)
                        detail += "\n" + ShellText("（已选择不保留原卡内游戏，仅排除转换列表）", "(Existing cartridge game excluded from conversion list)");
                }
                if (pendingRows.Length > 0)
                    detail += "\n" + FormatPendingBurnItemsList(pendingRows, includeGbaPatch: true);
                if (pendingRows.Any(i => i.ApplyWaitcntPatch))
                    detail += "\n\n" + T("dialog", "import_rom_confirm_waitcnt_patch",
                        "Only selected pending GBA games will receive the WAITCNT patch.");
            }
            if (GetInstalledGbaMenuTitleDraft(scan) is { } menuTitleDraft)
                detail += "\n\n" + ShellText($"同时将菜单 ROM 头改名为 {menuTitleDraft}，并擦写头部所在扇区。",
                    $"The menu ROM header will also be renamed to {menuTitleDraft}, rewriting its flash sector.");
            detail += GbaMappedHeadEraseNotice(scan);
        }

        int finalCount = !IsGb && IsGbaConversionDraft() && !keepCurrentGbaGame
            ? snapshot.Count(r => r.PendingItem is not null)
            : GameCount;
        return NormalizeDialogText(detail + ShellText(
            $"\n工作区共 {finalCount} 个游戏。继续将把变更写入卡带。",
            $"\n{finalCount} games in the workspace. Apply changes to this cartridge?"));
    }

    private string FormatPendingBurnItemsList(IReadOnlyList<PendingRomImportItem> pendingRows, bool includeGbaPatch)
    {
        var lines = new List<string>
        {
            ShellText($"待写入 ROM（{pendingRows.Count} 个）：", $"Pending ROMs ({pendingRows.Count}):"),
        };
        foreach (var item in pendingRows)
        {
            long rawLen = item.FileSizeBytes;
            int estLen = includeGbaPatch ? GetEstimatedPreparedRomLengthBytes(item, rawLen, Profile) : (int)Math.Min(int.MaxValue, rawLen);
            string size = includeGbaPatch && estLen != rawLen
                ? $"{FormatMiBSize(rawLen)} → {FormatMiBSize(estLen)}"
                : FormatMiBSize(rawLen);
            string line = includeGbaPatch
                ? $"- {item.FileName} ({size}) · {FormatPendingPatchDisplay(item)}"
                : $"- {item.FileName} ({size})";
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    internal BurnPreflightPlan PrepareBurnPreflight(bool? keepCurrentGbaGame = null)
    {
        if (IsMtpSession)
        {
            string mtpMsg = DescribeWrite();
            return new BurnPreflightPlan(true, "", "", T("dialog", "apply_workspace_confirm_title", "Apply Workspace Changes"),
                mtpMsg, false, "", "", null);
        }

        var scan = WritableScan();
        if (scan.IsWriteProtected)
            throw new InvalidOperationException(ShellText("当前卡带处于写保护状态。", "The current cartridge is write-protected."));
        if (Profile == BurnProfileMode.GbcUnselected)
            throw new InvalidOperationException(ProfileName(Profile));
        if (!changed)
            throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));

        var conversionOption = keepCurrentGbaGame is null ? BuildGbaConversionChoiceOption(scan) : null;
        bool effectiveKeep = keepCurrentGbaGame ?? true;
        if (!TryValidateWorkspaceCapacityForBurn(effectiveKeep, out string capacityError))
        {
            // 若仅因保留原单卡导致超容，仍允许弹出 M30 选择框让用户决定是否放弃旧游戏。
            bool canRetryWithoutOld = conversionOption is not null && TryValidateWorkspaceCapacityForBurn(false, out _);
            if (!canRetryWithoutOld)
            {
                AppendLog(Tf("log", "workspace_capacity_exceeded_detail",
                    "Current workspace exceeds cart capacity: {0}", capacityError));
                return new BurnPreflightPlan(
                    CanProceed: false,
                    BlockedTitle: T("dialog", "workspace_capacity_exceeded_title", "Workspace Exceeds Capacity"),
                    BlockedMessage: NormalizeDialogText(Tf("dialog", "workspace_capacity_exceeded_message",
                        "The current workspace exceeds the cart capacity and cannot be burned.\n\nDetails: {0}", capacityError)),
                    ConfirmTitle: "",
                    ConfirmMessage: "",
                    RequiresGbcEnglishMenuConfirm: false,
                    GbcEnglishConfirmTitle: "",
                    GbcEnglishConfirmMessage: "",
                    GbaConversionChoice: null);
            }
            conversionOption = conversionOption! with
            {
                KeepDetail = conversionOption.KeepDetail + "\n" + ShellText(
                    $"⚠ 保留旧游戏将超出容量：{capacityError}",
                    $"⚠ Keeping the old game exceeds capacity: {capacityError}"),
            };
        }

        var snapshot = CreateWorkspaceSnapshot();
        bool eraseGbcMenu = ShouldEraseGbcFreeMenu(snapshot);
        bool requiresGbcEnglishConfirm = !IsFixed && !IsRtc && !IsMix && !scan.IsVfhram &&
            scan.IsBeggarMaxGbcMode && !eraseGbcMenu && HasMenu && !HasTitleOnlyChange() &&
            GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.English;
        bool hasPending = snapshot.Any(r => r.PendingItem is not null);
        string title = hasPending
            ? T("dialog", "import_rom_confirm_title", "Import ROMs")
            : T("dialog", "apply_workspace_confirm_title", "Apply Workspace Changes");
        string message = BuildBurnConfirmationMessage(scan, effectiveKeep);
        return new BurnPreflightPlan(
            CanProceed: true,
            BlockedTitle: "",
            BlockedMessage: "",
            ConfirmTitle: title,
            ConfirmMessage: message,
            RequiresGbcEnglishMenuConfirm: requiresGbcEnglishConfirm,
            GbcEnglishConfirmTitle: T("dialog", "gbc_english_start_burn_update_menu_confirm_title", "Update English Menu"),
            GbcEnglishConfirmMessage: NormalizeDialogText(T("dialog", "gbc_english_start_burn_update_menu_confirm_message",
                "The GBC menu language is set to English. Start Burn will rewrite the MAX/MBCX menu as the English menu and rebuild the game index. Font rendering will not be used.\n\nDo you want to continue?")),
            GbaConversionChoice: conversionOption);
    }

    private string BuildMbc5FirmwareMatchNotice() => Mbc5Text("fw_match_notice",
        IsMbc5MaxMode()
            ? "请确认卡带已安装匹配的 MBC5 MAX 16in1 固定槽固件。"
            : "请确认卡带已安装匹配的 MBC5 3/4in1 固定槽固件。",
        IsMbc5MaxMode()
            ? "Confirm matching MBC5 MAX 16in1 fixed-slot firmware before continuing."
            : "Confirm matching MBC5 3/4in1 fixed-slot firmware before continuing.");
}
