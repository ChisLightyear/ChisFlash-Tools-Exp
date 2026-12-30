using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Md;
using GbaMultiMenuBuilder.Services;
using GbaMultiMenuBuilder.Snes;

namespace ChisFlashWaterClient;

internal sealed record WorkspaceCapacitySummary(
    long RawGamesBytes,
    long AllocatedTotalBytes,
    long MenuReservedBytes,
    long CapacityBytes,
    bool UsesAlignmentBuckets,
    long PendingBytes = 0,
    long? LargestContiguousFreeBytes = null,
    int? SaveSlotsUsed = null,
    int? SaveSlotsTotal = null,
    int? SaveSlotsFree = null)
{
    public bool IsOverCapacity => CapacityBytes > 0 && AllocatedTotalBytes > CapacityBytes;
    public long OverflowBytes => Math.Max(0L, AllocatedTotalBytes - CapacityBytes);
}

internal sealed record GameRow(int Index, string State, string Platform, string Title, string Header,
    long Size, string Save, string Patches, string Location, bool Installed, bool Empty = false, bool Disabled = false,
    long AllocatedSize = 0, bool IsExpandedBucket = false, bool IsOverflowRow = false,
    string SizeTooltip = "", string OverflowBadge = "",
    bool ShowCheck = false, bool IsChecked = true, string DetailTooltip = "",
    bool HasDetailedSaveDistribution = false, bool HasSaveData = false, bool IsEmptySaveSlot = false)
{
    public string Number => Index < 0 ? "M" : (Index + 1).ToString("00");
    public bool IsExpandedOnly => IsExpandedBucket && !IsOverflowRow;
    public string SizeText
    {
        get
        {
            if (Size <= 0) return "—";
            string core;
            if (Index >= 0 && AllocatedSize > Size && (AllocatedSize - Size) >= 65536)
            {
                string raw = Size < 1048576 ? $"{Size / 1024d:0.#}K" : $"{Size / 1048576d:0.##}";
                core = $"{raw} → {AllocatedSize / 1048576d:0.##}M";
            }
            else
            {
                core = Size < 1048576 ? $"{Size / 1024d:0.#} KiB" : $"{Size / 1048576d:0.##} MiB";
            }
            return IsOverflowRow && OverflowBadge.Length > 0 ? core + OverflowBadge : core;
        }
    }
}

internal sealed record GameOptions(bool Sram, bool Flash, bool Batteryless, bool Waitcnt, bool Dedicated,
    bool CanSram, bool CanFlash, bool CanBatteryless, bool CanEditSave,
    bool IsFlash1MSram = false, bool BatterylessSupported = false, bool BatterylessRequiresSram = false);

internal readonly record struct GameSortResult(bool Ascending, bool OrderChanged, int NewSelectedIndex);

internal sealed partial class Form1
{
    private GbaMenuSelection menuSelection = ParseGbaMenuSelectionPreference(ChisFlashWaterClient.Services.AppConfigService.LoadGbaMenuSelection());
    private FcCardSnapshot? mixSnapshot;
    private readonly List<FcGame> mixGames = [];
    private bool changed;
    internal string? FontPath
    {
        get => GbcFontService.SelectedFont;
        set
        {
            GbcFontService.SelectedFont = value;
            FcTitleRenderer.PreferredFontName = Path.GetFileName(value);
        }
    }
    internal int CapacityMiB { get; set; } = 128;
    internal bool Changed => IsFixed ? changed || ActiveMbc5LayoutChanged : changed;
    private readonly Dictionary<WaterCartEntry, string> mtpCoverPaths = [];
    internal bool HasMenu => ActiveWorkspace.HasMenu;
    internal bool HasContent => ActiveWorkspace.HasContent;
    internal bool HeadAtRisk => !IsMtpSession && !IsGb && GetSingleGameAtRisk() is not null && !overwriteConfirmed;
    internal string HeadName => GetSingleGameAtRisk()?.Title ?? "";
    private bool overwriteConfirmed;
    private bool gbaDeletedMappingOnly;
    internal string ImageExtension => ActiveWorkspace.ImageExtension;
    internal int GameCount => ActiveWorkspace.GameCount;
    internal string MenuName => ActiveWorkspace.MenuName;

    private static string ResolveInstalledNsMenuName(WaterCartScanResult scan)
    {
        string? header = scan.Games.FirstOrDefault(g => g.IsMenu)?.Title?.Trim();
        if (!string.IsNullOrWhiteSpace(header) &&
            !header.Equals("NS MULTIMENU", StringComparison.OrdinalIgnoreCase) &&
            !header.Equals("LK MULTIMENU", StringComparison.OrdinalIgnoreCase))
            return header;
        return "NS";
    }

    private void ClearInstalled()
    {
        mtpCoverPaths.Clear();
        workspaceRows.RemoveAll(r => r.PendingItem is null);
        foreach (var row in workspaceRows) row.CartEntry = null;
        mixGames.RemoveAll(g => g.OriginalOffset >= 0);
        if (mbc5ScannedSaveLayout is not null)
        {
            bool keep8 = mbc5AppliedLayout is not null && Enumerable.Range(0, mbc5Layout.NumberOfSlots)
                .Any(slot => !ReferenceEquals(mbc5Layout.GetContent(slot), mbc5AppliedLayout.GetContent(slot)));
            bool keep32 = mbc5MaxAppliedLayout is not null && Enumerable.Range(0, mbc5MaxLayout.NumberOfSlots)
                .Any(slot => !ReferenceEquals(mbc5MaxLayout.GetContent(slot), mbc5MaxAppliedLayout.GetContent(slot)));
            if (!keep8 && ReferenceEquals(mbc5ScannedSaveLayout, mbc5AppliedLayout))
                mbc5Layout.Clear();
            if (!keep32 && ReferenceEquals(mbc5ScannedSaveLayout, mbc5MaxAppliedLayout))
                mbc5MaxLayout.Clear();
        }
        mbc5ScannedSaveLayout = null;
        mbc5AppliedLayout = null;
        mbc5MaxAppliedLayout = null;
        ClearMenuHeaderTitleDrafts();
        gbcFontPreviewChanged = false;
        selectedEntry = null;
        gbaWorkspaceClearSource = null;
        removedGbaGames.Clear();
        gbaSingleCartSource = null;
        overwriteConfirmed = false;
        gbaDeletedMappingOnly = false;
        gbaSingleGameRemoved = false;
        gbaIncludeCartGameInDraft = false;
        gbaMenuRemoved = gbcFreeMenuHidden = false;
    }

    private void ResetWorkspace(bool clearFixedSlots = true)
    {
        workspaceRows.Clear();
        mixGames.Clear();
        if (clearFixedSlots)
        {
            mbc5Layout.Clear();
            mbc5MaxLayout.Clear();
            mbc5AppliedLayout = null;
            mbc5MaxAppliedLayout = null;
        }
        ClearInstalled();
        superChisDraftFirmware = null;
        superChisDraftFirmwareInfo = null;
        superChisDraftFirmwareName = string.Empty;
        gbaDraftMenu = gbcImageData = null;
        gbaDraftMenuName = "";
        gbcFreeMenuDraft = null;
        gbcFontPreviewChanged = false;
        ClearMenuHeaderTitleDrafts();
        if (!IsGb && !HasScannedGbaMulticart())
            menuSelection = preferredGbaMenuSelection;
        changed = IsFixed && ActiveMbc5LayoutChanged;
    }

    private bool HasRowGbcDedicatedSaveChange(WorkspaceListRow row)
    {
        if (!IsGbcFreeWorkspace() || row.PendingItem is not null || row.CartEntry is not { } entry)
            return false;
        bool expectedDedicated = entry.HasBattery && entry.RamBankCount > 0 && !entry.UsesSharedSave;
        return ResolveWorkspaceRowUsesDedicatedSave(row) != expectedDedicated;
    }

    internal bool HasPendingWorkspaceChanges() => ActiveWorkspace.HasPendingChanges();

    private bool HasStandardRowListPendingChanges()
    {
        if (gbaDraftMenu is not null || gbcFreeMenuDraft.HasValue || gbcFontPreviewChanged ||
            gbaMenuRemoved || gbcFreeMenuHidden || HasPendingGbaWorkspaceClear() ||
            removedGbaGames.Count > 0 || gbaDeletedMappingOnly || gbaSingleGameRemoved ||
            HasPendingMenuHeaderTitleDraft() || mtpCoverPaths.Count > 0)
        {
            return true;
        }
        if (workspaceRows.Any(r => r.PendingItem is not null || r.DisplayTitleOverride.Length > 0 ||
                                   r.HasCoverEdit || HasRowGbcDedicatedSaveChange(r)))
        {
            return true;
        }
        if (currentScanResult is { } scan)
        {
            var expected = GetWorkspaceBaseEntries(scan).ToArray();
            if (expected.Length != workspaceRows.Count ||
                expected.Where((e, i) => !ReferenceEquals(e, workspaceRows[i].CartEntry)).Any())
                return true;
        }
        return false;
    }

    internal void RecalculateChangedState()
    {
        changed = HasPendingWorkspaceChanges();
    }

    private void LoadInstalled(WaterCartScanResult scan)
    {
        if (scan.IsMtpMode)
        {
            WorkspaceModes.Mtp.LoadInstalled(scan);
            return;
        }
        RememberGbcProfileCapacity(scan);
        ActiveWorkspace.LoadInstalled(scan);
    }

    internal IEnumerable<GameRow> Rows() => ActiveWorkspace.BuildRows();

    private GameRow BuildStandardMenuRow()
    {
        string pending = ShellText("待写入", "Pending");
        string installed = ShellText("卡内", "On cart");
        string platform = IsGb ? "GB/GBC" : "GBA";
        bool menuPending = gbaDraftMenu is not null || gbcFreeMenuDraft.HasValue || HasPendingMenuHeaderTitleDraft();
        string headerDisplay = GetCurrentMenuHeaderTitleDisplay() ?? "";
        return new(-1, HasMenu ? (menuPending ? pending : installed) : "—",
            platform, HasMenu ? MenuName : ShellText("选择菜单", "Choose menu"), headerDisplay,
            gbaDraftMenu?.Length ?? 0,
            "", "", "0x000000", false, !HasMenu);
    }

    private GameRow BuildSingleAddablePlaceholderRow(string platformLabel)
    {
        string addHint = T("ui", "click_to_add_game", ShellText("点击添加游戏", "Click to add game"));
        return new(0, T("status", "row_addable", ShellText("可添加", "Addable")),
            platformLabel, addHint, "", 0, "", "", "", false, Empty: true, DetailTooltip: addHint);
    }

    private IEnumerable<GameRow> BuildStandardGameRows()
    {
        string pending = ShellText("待写入", "Pending");
        string installed = ShellText("卡内", "On cart");
        string platform = IsGb ? "GB/GBC" : "GBA";
        var capSummary = GetCapacitySummary();
        long runningBytes = capSummary.MenuReservedBytes;
        string overBadge = T("client", "desk_row_over_cap", " · Over");
        static string FmtMiB(long bytes) => $"{bytes / 1048576d:0.##}";
        for (int i = 0; i < workspaceRows.Count; i++)
        {
            var row = workspaceRows[i];
            var item = row.PendingItem;
            var entry = row.CartEntry;
            var options = Options(i);
            var patches = new List<string>();
            if (options.Sram) patches.Add(options.IsFlash1MSram ? "SRAM 1M" : "SRAM");
            if (options.Flash) patches.Add("FLASH");
            if (options.Waitcnt) patches.Add("WAITCNT");
            if (options.Batteryless) patches.Add(ShellText("免电池", "Batteryless"));
            if (options.CanEditSave) patches.Add(options.Dedicated ? ShellText("独占", "Dedicated") : ShellText("共享", "Shared"));
            if (IsSuperChisSession && item is null && entry is not null && !string.IsNullOrWhiteSpace(entry.SourceTextOverride))
                patches.Add(entry.SourceTextOverride);
            if (!IsMtpSession && item is null && entry is not null && !IsGb && FormatInstalledGbaAllocation(entry) is { Length: > 0 } slotText)
                patches.Add(slotText);
            long size = item?.FileSizeBytes ?? (entry is null ? 0 : IsGb ? GetCartEntryAllocatedSizeBytes(entry) : KnownGbaSourceLength(entry));
            long rowAlloc = (!IsMtpSession && !IsSingle && HasMenu)
                ? Math.Max(size, GetWorkspaceRowAllocatedSizeBytes(row))
                : size;
            long allocated = (!IsMtpSession && !IsSingle && !IsGb && HasMenu) ? rowAlloc : 0;
            runningBytes += rowAlloc;
            bool isOverflow = capSummary.CapacityBytes > 0 && runningBytes > capSummary.CapacityBytes;
            bool isExpanded = !IsMtpSession && !IsSingle && !IsGb && HasMenu &&
                allocated > size && (allocated - size) >= 65536;
            bool patchCrossed = false;
            if (isExpanded)
            {
                long bucket = WaterCartScanner.BucketSizeBytes;
                long rawBuckets = size > 0 ? (size + bucket - 1) / bucket : 0;
                long allocBuckets = allocated > 0 ? (allocated + bucket - 1) / bucket : 0;
                patchCrossed = size > 0 && allocBuckets > rawBuckets;
            }
            var tipLines = new List<string>();
            if (patchCrossed)
            {
                tipLines.Add(Tf("client", "desk_size_tip_patch_cross",
                    "Raw {0} MiB crosses a 4 MiB boundary after patching, taking {1} MiB (+{2} MiB)",
                    FmtMiB(size), FmtMiB(allocated), FmtMiB(allocated - size)));
            }
            else if (isExpanded)
            {
                tipLines.Add(Tf("client", "desk_size_tip_align",
                    "Raw {0} MiB rounds to {1} MiB on 4 MiB buckets (+{2} MiB)",
                    FmtMiB(size), FmtMiB(allocated), FmtMiB(allocated - size)));
            }
            if (isOverflow)
            {
                tipLines.Add(Tf("client", "desk_size_tip_overflow",
                    "Cumulative usage reaches {0} / {1} MiB; overflows starting from this row",
                    FmtMiB(runningBytes), FmtMiB(capSummary.CapacityBytes)));
            }
            string sizeTooltip = tipLines.Count > 0 ? string.Join("\n", tipLines) : "";
            string rowState = item is null && row.DisplayTitleOverride.Length == 0 && !row.HasCoverEdit && (entry == null || !mtpCoverPaths.ContainsKey(entry)) ? installed : pending;
            string rowTitle = GetWorkspaceRowDisplayTitle(row);
            string rowHeader = item?.HeaderTitle ?? (IsMtpSession ? "" : entry?.HeaderGame?.Title ?? "");
            var saveInfo = FormatWorkspaceRowSaveInfo(item, entry);
            string patchText = string.Join(" + ", patches);
            string locText = entry is null ? "—" : IsSuperChisSession ? $"B[{entry.BucketRangeText}]" : IsMtpSession ? "USB MTP" : entry.RomOffsetBank >= 0 ? $"0x{entry.RomOffsetBank * 16384:X6}" : $"0x{entry.StartAddress:X6}";
            var detailLines = new List<string> { $"{platform} · {rowTitle}" };
            if (!string.IsNullOrWhiteSpace(rowHeader)) detailLines.Add($"Header: {rowHeader}");
            if (size > 0)
            {
                string szLine = allocated > size && (allocated - size) >= 65536
                    ? $"{FormatMiBSize(size)} → {FormatMiBSize(allocated)}"
                    : (size < 1048576 ? FormatKiBSize(size) : FormatMiBSize(size));
                detailLines.Add(ShellText($"大小: {szLine}", $"Size: {szLine}"));
            }
            if (!string.IsNullOrWhiteSpace(saveInfo.Text))
                detailLines.Add(ShellText($"存档: {saveInfo.Text}", $"Save: {saveInfo.Text}"));
            if (!string.IsNullOrWhiteSpace(patchText))
                detailLines.Add(ShellText($"补丁/配置: {patchText}", $"Patches: {patchText}"));
            detailLines.Add(ShellText($"位置: {locText}", $"Location: {locText}"));
            if (item is not null && !string.IsNullOrWhiteSpace(item.FilePath))
                detailLines.Add(item.FilePath);
            if (tipLines.Count > 0)
                detailLines.AddRange(tipLines);
            yield return new(i, rowState, platform,
                rowTitle, rowHeader,
                size, saveInfo.Text, patchText,
                locText,
                item is null, AllocatedSize: allocated, IsExpandedBucket: isExpanded, IsOverflowRow: isOverflow,
                SizeTooltip: sizeTooltip, OverflowBadge: isOverflow ? overBadge : "",
                DetailTooltip: string.Join("\n", detailLines),
                HasDetailedSaveDistribution: saveInfo.HasDetailed,
                HasSaveData: saveInfo.HasSaveData,
                IsEmptySaveSlot: saveInfo.IsEmpty);
        }
    }

    private bool IsGbcDedicatedSaveAllocationSelectable(WorkspaceListRow row)
    {
        if (!IsGbcFreeWorkspace() || row.IsLoadingPlaceholder)
            return false;
        if (row.PendingItem is not null)
            return row.PendingItem.GameBoyHasBattery && row.PendingItem.GameBoyEffectiveRamBankCount > 0;
        return row.CartEntry is not null && !row.CartEntry.IsMenu &&
               row.CartEntry.HasBattery && row.CartEntry.RamBankCount > 0;
    }

    internal GameOptions Options(int index) => ActiveWorkspace.GetOptions(index);

    private GameOptions ComputeWorkspaceRowOptions(int index)
    {
        if ((uint)index >= (uint)workspaceRows.Count)
            return new(false, false, false, false, false, false, false, false, false);
        var row = workspaceRows[index];
        var item = row.PendingItem;
        bool canSave = IsGbcDedicatedSaveAllocationSelectable(row);
        bool isFlash1MSram = item is not null &&
            item.SramPatchTargetIdentifier.StartsWith("FLASH1M", StringComparison.OrdinalIgnoreCase);
        bool canSram = item?.ApplySramPatch == true;
        bool canFlash = item?.CanApplyFlashPatch == true &&
            GbaCartridgeProfiles.Find(Profile)?.DefaultPatches.HasFlag(GbaRomPatch.Flash) == true;
        bool batterySupported = false;
        bool batterylessRequiresSram = false;
        bool canBatteryless = false;
        bool wantsBatteryless = false;
        if (item is not null && !IsGb && UsesBatterylessPatch(Profile))
        {
            var inspection = GetBatterylessInspection(item);
            batterySupported = !inspection.AlreadyPatched && inspection.CanInstallPayload &&
                item.SaveTypeInfo.Kind != DetectedSaveTypeKind.None &&
                (!IsGbaConversionDraft() || item.ApplySramPatch || item.SaveTypeInfo.Kind == DetectedSaveTypeKind.Sram);
            batterylessRequiresSram = item.ApplySramPatch;
            canBatteryless = batterySupported && (!item.ApplySramPatch || !item.SkipSramFor.Contains(Profile));
            wantsBatteryless = batterySupported && item.WantsBatteryless(Profile);
        }
        return new(item?.WantsSram(Profile) == true, item?.WantsFlash(Profile) == true,
            wantsBatteryless,
            item?.ApplyWaitcntPatch == true, canSave && ResolveWorkspaceRowUsesDedicatedSave(row),
            canSram, canFlash, canBatteryless, canSave,
            IsFlash1MSram: isFlash1MSram,
            BatterylessSupported: batterySupported,
            BatterylessRequiresSram: batterylessRequiresSram);
    }

    internal void Edit(int index, string title, GameOptions? options) =>
        ActiveWorkspace.Edit(index, title, options);

    private void EditStandardWorkspaceRow(int index, string title, GameOptions? options)
    {
        title = title.Trim();
        if (title.Length == 0) throw new InvalidDataException(ShellText("标题不能为空。", "Enter a title."));
        if (IsVfhramWorkspace())
            throw new InvalidOperationException(ShellText("此卡型保留原游戏标题。", "This profile preserves the original title."));
        if ((uint)index >= (uint)workspaceRows.Count)
            throw new InvalidOperationException(T("client", "desk_select_game_first", "Select a game first."));
        var row = workspaceRows[index];
        if (title != GetWorkspaceRowDisplayTitle(row))
        {
            if (!HasMenu)
            {
                ValidateHeaderTitle(title, IsGb ? row.PendingItem?.GameBoyRomTitleCapacity ??
                    row.CartEntry?.HeaderGame?.GameBoyRomTitleCapacity ?? 11 : GbaRomHeaderTitle.Capacity);
                title = title.ToUpperInvariant();
                if (row.PendingItem is { } single) romHeaderTitleDrafts.AddOrUpdate(single, title);
                row.DisplayTitleOverride = title;
            }
            else
            {
                string normalized = NormalizeWorkspaceMenuTitle(
                    title, GetWorkspaceRowDisplayTitle(row), UsesGbcEnglishMenuTitleNormalization);
                if (row.PendingItem is { } pendingMenuGame)
                {
                    pendingMenuGame.DisplayTitle = normalized;
                    row.DisplayTitleOverride = string.Empty;
                }
                else
                {
                    string? baseTitle = IsGb
                        ? row.CartEntry?.Title
                        : row.CartEntry?.MenuItem?.Title;
                    row.DisplayTitleOverride = baseTitle is not null && string.Equals(normalized, baseTitle, StringComparison.Ordinal)
                        ? string.Empty
                        : normalized;
                }
            }
        }
        if (options is { } edit)
        {
            if (edit.CanEditSave)
            {
                row.GbcDedicatedSaveAllocationOverride = edit.Dedicated;
                if (row.PendingItem is not null)
                    row.PendingItem.GbcDedicatedSaveAllocationOverride = edit.Dedicated;
            }
            if (row.PendingItem is { } item && !IsGb)
                ApplyGbaRowPatchOptions(item, edit);
        }
        RecalculateChangedState();
    }

    private void ApplyGbaRowPatchOptions(PendingRomImportItem item, GameOptions edit)
    {
        item.ApplyWaitcntPatch = edit.Waitcnt;
        bool wantsFlash = edit.Flash && edit.CanFlash;
        if (wantsFlash)
        {
            item.SkipFlashFor.Remove(Profile);
            if (item.ApplySramPatch)
                item.SkipSramFor.Add(Profile);
        }
        else
        {
            item.SkipFlashFor.Add(Profile);
            if (edit.CanSram)
            {
                if (edit.Sram) item.SkipSramFor.Remove(Profile);
                else item.SkipSramFor.Add(Profile);
            }
            else if (item.ApplySramPatch)
            {
                item.SkipSramFor.Add(Profile);
            }
        }
        bool sramActive = item.ApplySramPatch && !item.SkipSramFor.Contains(Profile);
        if (edit.BatterylessSupported)
        {
            bool canKeepBatteryless = !wantsFlash && (!edit.BatterylessRequiresSram || sramActive);
            if (edit.Batteryless && canKeepBatteryless)
                item.SkipBatterylessFor.Remove(Profile);
            else
                item.SkipBatterylessFor.Add(Profile);
        }
    }

    internal bool CanReorder => ActiveWorkspace.CanReorder;

    internal bool CanSortGames => CanReorder && GameCount > 1;

    internal string GetGameSortTitle(int index) => ActiveWorkspace.GetSortTitle(index);

    internal bool IsGamesSortedByTitle(bool ascending)
    {
        int count = GameCount;
        if (count <= 1) return false;
        bool hasDistinctPair = false;
        for (int i = 0; i < count - 1; i++)
        {
            int cmp = GameTitleNaturalComparer.Compare(GetGameSortTitle(i), GetGameSortTitle(i + 1), descending: !ascending);
            if (cmp > 0) return false;
            if (cmp < 0) hasDistinctPair = true;
        }
        return hasDistinctPair;
    }

    internal GameSortResult SortGamesByTitle(bool? ascending = null, int selectedIndex = -1)
    {
        int count = GameCount;
        int preservedSelection = selectedIndex >= 0 && selectedIndex < count ? selectedIndex : -1;
        if (!CanSortGames)
            return new GameSortResult(ascending ?? true, false, preservedSelection);

        bool targetAscending = ascending ?? !IsGamesSortedByTitle(ascending: true);
        var comparer = targetAscending ? GameTitleNaturalComparer.Ascending : GameTitleNaturalComparer.Descending;
        int[] orderedIndices = Enumerable.Range(0, count)
            .OrderBy(i => GetGameSortTitle(i), comparer)
            .ToArray();

        bool moved = false;
        for (int i = 0; i < count; i++)
        {
            if (orderedIndices[i] != i)
            {
                moved = true;
                break;
            }
        }

        int newSelected = preservedSelection >= 0 ? Array.IndexOf(orderedIndices, preservedSelection) : -1;
        if (!moved)
        {
            AppendLog(T("client",
                targetAscending ? "log_sorted_already_az" : "log_sorted_already_za",
                targetAscending
                    ? "Game list is already in title order (A → Z)."
                    : "Game list is already in reverse title order (Z → A)."));
            return new GameSortResult(targetAscending, false, newSelected);
        }

        ActiveWorkspace.ApplySortedIndices(orderedIndices);
        RecalculateChangedState();
        AppendLog(Tf("client",
            targetAscending ? "log_sorted_az" : "log_sorted_za",
            targetAscending ? "Sorted {0} games by title (A → Z)." : "Sorted {0} games by title (Z → A).",
            count));

        return new GameSortResult(targetAscending, true, newSelected);
    }

    internal bool MoveTo(int fromIndex, int targetIndex) =>
        ActiveWorkspace.MoveTo(fromIndex, targetIndex);

    internal bool CanDropToRow(GameRow? row, out string? rejectReason) =>
        ActiveWorkspace.CanDropToRow(row, out rejectReason);

    internal void Move(int index, int direction)
    {
        int target = index + direction;
        if (!CanReorder || index < 0 || target < 0 || target >= GameCount) return;
        MoveTo(index, target);
    }

    internal bool CanDeleteMappingOnly(int index) =>
        ActiveWorkspace.CanDeleteMappingOnly(index);

    internal string DescribeDeleteMappingOnly(int index)
    {
        if (!CanDeleteMappingOnly(index))
            throw new InvalidOperationException(T("log", "delete_mapping_no_selection", "The current row does not contain a deletable game mapping."));
        var entry = workspaceRows[index].CartEntry!;
        if (IsVfhramWorkspace())
            return ShellText("将所选游戏从 VFHRAM 工作区移除？开始烧录时更新映射目录，保留游戏数据和存档。",
                "Remove this game from the VFHRAM workspace? Start Burn updates the mapping directory and preserves the game data and saves.");
        string bucketText = WaterCartEntry.FormatBucketList(entry.PhysicalBuckets);
        return NormalizeDialogText(Tf("dialog", "delete_mapping_confirm_message",
            "This will remove the selected game from the current workspace mapping and release these 4MiB blocks: {0}\n\nThis does not erase NOR ROM data immediately and does not write to the cart right now. The menu metadata will be updated only after you click Start Burn.\n\nDo you want to continue?",
            bucketText));
    }

    internal void DeleteMappingOnly(int index)
    {
        if (!CanDeleteMappingOnly(index))
            throw new InvalidOperationException(T("log", "delete_mapping_no_selection", "The current row does not contain a deletable game mapping."));
        var entry = workspaceRows[index].CartEntry!;
        string bucketText = WaterCartEntry.FormatBucketList(entry.PhysicalBuckets);
        // 仅删除映射不加入 removedGbaGames，因此不会顺带擦除启动扇区。
        workspaceRows.RemoveAt(index);
        gbaDeletedMappingOnly = true;
        changed = true;
        if (IsVfhramWorkspace())
            AppendLog(ShellText("已从工作区移除 VFHRAM 游戏，点击开始烧录提交目录。",
                "Removed the VFHRAM game from the workspace. Start Burn commits the directory."));
        else
            AppendLog(Tf("log", "delete_mapping_queued",
                "Removed game mapping from the workspace: #{0:000} {1} | buckets {2}. This change has not been written to the cart yet; click Start Burn to apply it.",
                entry.EntrySlot + 1, entry.Title, bucketText));
    }

    internal void Remove(int index) => ActiveWorkspace.Remove(index);

    private void RemoveStandardGbaWorkspaceRow(int index)
    {
        if (index < 0)
        {
            if (gbaDraftMenu is not null)
            {
                if (!HasScannedGbaMulticart() && GameCount > 1)
                    throw new InvalidOperationException(ShellText("请先移除游戏 2 及以后的游戏。", "Remove games 2 and later first."));
                bool restoreHead = overwriteConfirmed && !gbaSingleGameRemoved;
                var head = restoreHead ? GetSingleGameAtRisk() : null;
                if (head is not null && !workspaceRows.Any(row => row.CartEntry?.StartBucket == 0) && workspaceRows.Count >= 1)
                    throw new InvalidOperationException(ShellText("请先移除游戏 2 及以后的游戏。", "Remove games 2 and later first."));
                overwriteConfirmed = false;
                gbaDraftMenu = null;
                gbaDraftMenuName = "";
                gbaIncludeCartGameInDraft = false;
                if (head is not null && !workspaceRows.Any(row => row.CartEntry?.StartBucket == 0))
                    workspaceRows.Insert(0, new WorkspaceListRow { CartEntry = head });
                RecalculateChangedState();
                return;
            }
            if (GameCount > 1)
                throw new InvalidOperationException(ShellText("请先移除游戏 2 及以后的游戏。", "Remove games 2 and later first."));
            gbaDraftMenu = null;
            gbaMenuRemoved = true;
            ClearMenuHeaderTitleDrafts(currentScanResult);
            gbaSingleCartSource = workspaceRows.FirstOrDefault()?.CartEntry;
            if (GameCount == 0) StageGbaWorkspaceClear();
            changed = true;
            return;
        }
        if ((uint)index >= (uint)workspaceRows.Count)
            throw new InvalidOperationException(T("client", "desk_select_remove", "Select an item to remove."));
        if (IsGbaConversionDraft() && workspaceRows[index].CartEntry is not null && workspaceRows[index].PendingItem is null)
            gbaIncludeCartGameInDraft = false;
        if (workspaceRows[index].CartEntry is { } entry)
        {
            if (currentScanResult?.IsChdrDetected == true || entry.FoundInMenuConfig || entry.FoundInWlMapping)
                removedGbaGames.Add(entry);
            else
                gbaSingleGameRemoved = true;
        }
        workspaceRows.RemoveAt(index);
        changed = true;
    }

    internal void Clear() => ActiveWorkspace.Clear();

    private void ClearStandardGbaWorkspace()
    {
        StageGbaWorkspaceClear();
        workspaceRows.Clear();
        mixGames.Clear();
        gbaDraftMenu = gbcImageData = null;
        gbcFreeMenuDraft = null;
        gbcFontPreviewChanged = false;
        ClearMenuHeaderTitleDrafts();
        gbaSingleCartSource = null;
        gbaSingleGameRemoved = gbaMenuRemoved = true;
        changed = true;
    }

    internal IReadOnlyList<GbaMenuCatalogEntry> AvailableGbaMenus() =>
        GbaMenuSync.GetAvailableMenus(UsesWlTargetPlanningMode(Profile));

    internal void ChooseGbaMenu(GbaMenuCatalogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!CanHaveMenu) throw new InvalidOperationException(ShellText("请先选择合卡卡型。", "Select a multicart profile."));
        if (IsFixed || IsGb) throw new InvalidOperationException(ShellText("请选择 GBA 合卡卡型。", "Select a GBA multicart profile."));

        byte[] menu = IsMtpSession
            ? File.ReadAllBytes(entry.FilePath)
            : GbaMenuRomService.LoadCatalogMenuRom(entry, UsesWlTargetPlanningMode(Profile), out _);
        if (menu.Length > GbaCardWritePlan.HeadBytes || !WaterCartScanner.HasValidGbaHeader(menu))
            throw new InvalidDataException(ShellText("请选择兼容的 GBA 菜单。", "Select a compatible GBA menu."));
        menuSelection = GbaMenuRomService.HasSimplifiedNsMenuSignature(menu) ? GbaMenuSelection.Simplified :
            GbaMenuRomService.SupportsCovers(menu) ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy;
        bool isStandardBundledMenu =
            entry.FileName.Equals(GbaMenuSync.NsAsset, StringComparison.OrdinalIgnoreCase) ||
            entry.FileName.Equals(GbaMenuSync.NsLiteAsset, StringComparison.OrdinalIgnoreCase) ||
            entry.FileName.Equals(GbaMenuSync.LkAsset, StringComparison.OrdinalIgnoreCase) ||
            entry.FileName.Equals(GbaMenuSync.WlAsset, StringComparison.OrdinalIgnoreCase);
        if (isStandardBundledMenu)
            SetGbaMenuPreference(menuSelection, persist: true);
        bool wasConversion = !IsMtpSession && !HasGbaListMenu();
        ClearMenuHeaderTitleDrafts(currentScanResult);
        gbaDraftMenu = menu;
        gbaDraftMenuName = entry.DisplayName;
        if (!IsMtpSession && GetSingleGameAtRisk() is not null)
        {
            workspaceRows.RemoveAll(row => !row.IsPending && row.CartEntry?.StartBucket == 0);
            foreach (var row in workspaceRows.Where(row => row.CartEntry?.StartBucket == 0)) row.CartEntry = null;
            gbaIncludeCartGameInDraft = false;
        }
        else if (wasConversion)
        {
            gbaIncludeCartGameInDraft = workspaceRows.Any(row =>
                row.CartEntry is { } e && (e.FoundInMenuConfig || e.FoundInWlMapping) && row.PendingItem is null);
        }
        changed = true;
    }

    internal void ChooseMenu(int selection, string? file = null) =>
        ActiveWorkspace.ChooseMenu(selection, file);

    private void ChooseStandardGbaMenu(int selection, string? file, bool isMtp)
    {
        if (!CanHaveMenu) throw new InvalidOperationException(ShellText("请先选择合卡卡型。", "Select a multicart profile."));
        var selectionMode = selection switch { 0 => GbaMenuSelection.Universal, 1 => GbaMenuSelection.Simplified, _ => GbaMenuSelection.Legacy };
        byte[] menu = file is null ? LoadBundledGbaMenuRom(UsesWlTargetPlanningMode(Profile), selectionMode, out _)
            : isMtp ? File.ReadAllBytes(file) : LoadMenuRomForUpdate(file, UsesWlTargetPlanningMode(Profile), out _);
        if (menu.Length > GbaCardWritePlan.HeadBytes || !WaterCartScanner.HasValidGbaHeader(menu))
            throw new InvalidDataException(ShellText("请选择兼容的 GBA 菜单。", "Select a compatible GBA menu."));
        menuSelection = GbaMenuRomService.HasSimplifiedNsMenuSignature(menu) ? GbaMenuSelection.Simplified :
            GbaMenuRomService.SupportsCovers(menu) ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy;
        if (file is null)
            SetGbaMenuPreference(menuSelection, persist: true);
        bool wasConversion = !isMtp && !HasGbaListMenu();
        ClearMenuHeaderTitleDrafts(currentScanResult);
        gbaDraftMenu = menu;
        gbaDraftMenuName = file is not null ? Path.GetFileName(file) : selection switch { 0 => "NS", 1 => "NS Lite", _ => "LK" };
        if (!isMtp && GetSingleGameAtRisk() is not null)
        {
            workspaceRows.RemoveAll(row => !row.IsPending && row.CartEntry?.StartBucket == 0);
            foreach (var row in workspaceRows.Where(row => row.CartEntry?.StartBucket == 0)) row.CartEntry = null;
            gbaIncludeCartGameInDraft = false;
        }
        else if (wasConversion)
        {
            gbaIncludeCartGameInDraft = workspaceRows.Any(row =>
                row.CartEntry is { } e && (e.FoundInMenuConfig || e.FoundInWlMapping) && row.PendingItem is null);
        }
        changed = true;
    }

    internal WorkspaceCapacitySummary GetCapacitySummary() =>
        ActiveWorkspace.GetCapacitySummary();

    private string FormatOfficialGbaSaveLabel()
    {
        var id = ActiveIdentity;
        string medium = !string.IsNullOrWhiteSpace(id.SaveMediumLabel)
            ? id.SaveMediumLabel
            : (GetActiveSaveIo()?.ChipStorageLabel ?? ShellText("未知", "Unknown"));
        return id.SaveSizeBytes is > 0 && !medium.Contains('(')
            ? $"{medium} {FormatSaveTransferSize(id.SaveSizeBytes.Value)}"
            : medium;
    }

    internal string FormatCapacitySummaryText(WorkspaceCapacitySummary cap)
    {
        if (IsOfficialGba && cap.AllocatedTotalBytes == 0)
        {
            string count = Tf("client", "desk_game_count", "{0} games", GameCount);
            return $"{count} · Mask ROM · {FormatOfficialGbaSaveLabel()}";
        }
        var parts = new List<string>
        {
            Tf("client", "desk_cap_summary_base", "{0} games · {1} / {2}",
                GameCount, FormatMiBSize(cap.AllocatedTotalBytes), FormatMiBSize(cap.CapacityBytes)),
        };
        if (cap.PendingBytes > 0)
            parts.Add(ShellText($"待写入 {FormatMiBSize(cap.PendingBytes)}", $"Pending {FormatMiBSize(cap.PendingBytes)}"));
        if (cap.LargestContiguousFreeBytes is >= 0)
            parts.Add(ShellText($"最大连续 {FormatMiBSize(cap.LargestContiguousFreeBytes.Value)}",
                $"Max contiguous {FormatMiBSize(cap.LargestContiguousFreeBytes.Value)}"));
        if (cap.SaveSlotsTotal is > 0)
            parts.Add(ShellText($"存档槽 {cap.SaveSlotsUsed ?? 0}/{cap.SaveSlotsTotal.Value}（剩 {cap.SaveSlotsFree ?? 0}）",
                $"Save slots {cap.SaveSlotsUsed ?? 0}/{cap.SaveSlotsTotal.Value} ({cap.SaveSlotsFree ?? 0} free)"));
        return string.Join(" · ", parts);
    }

    internal bool CanBatchMatchCovers => ActiveWorkspace.CanBatchMatchCovers;

    internal string GetGbaGameCode(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return string.Empty;
        var row = workspaceRows[index];
        string? raw = row.PendingItem?.GbaGameCode;
        if (string.IsNullOrWhiteSpace(raw)) raw = row.CartEntry?.HeaderGame?.GameCode;
        if (string.IsNullOrWhiteSpace(raw) && row.CartEntry?.MenuItem is { } mi &&
            currentScanResult?.GbaMenuFirstScreenPreview.GameCodesByIndex.TryGetValue(mi.Index, out var mapped) == true)
            raw = mapped;
        return OnlineCoverCatalogService.NormalizeGameCode(raw);
    }

    internal string? GetCurrentCoverFilePath(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return null;
        var row = workspaceRows[index];
        if (row.PendingItem is { } pending)
            return pending.CoverCleared || string.IsNullOrWhiteSpace(pending.CoverPath) ? null : pending.CoverPath;
        if (IsMtpSession && row.CartEntry is { } mtpEntry && mtpCoverPaths.TryGetValue(mtpEntry, out string? mtpPath))
            return mtpPath;
        if (row.CoverClearedOverride || string.IsNullOrWhiteSpace(row.CoverPathOverride)) return null;
        return row.CoverPathOverride;
    }

    internal bool HasInstalledCartCover(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return false;
        var row = workspaceRows[index];
        return row.PendingItem is null && !row.CoverClearedOverride &&
            row.CartEntry?.MenuItem is { } mi && (mi.CoverFlags & 1) != 0;
    }

    internal bool IsCoverCleared(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return false;
        var row = workspaceRows[index];
        return row.PendingItem?.CoverCleared == true || row.CoverClearedOverride;
    }

    internal bool NeedsCoverMatch(int index, bool includeCleared)
    {
        if (!CanEditCover(index)) return false;
        if (string.IsNullOrWhiteSpace(GetGbaGameCode(index))) return false;
        var row = workspaceRows[index];
        if (row.PendingItem is { } pending)
        {
            // 已有封面（手动放上或已匹配）绝不覆写。
            if (!string.IsNullOrWhiteSpace(pending.CoverPath)) return false;
            return !pending.CoverCleared || includeCleared;
        }
        if (row.CartEntry is not { } entry) return false;
        if (!string.IsNullOrWhiteSpace(row.CoverPathOverride)) return false;
        if (IsMtpSession && mtpCoverPaths.ContainsKey(entry)) return false;
        if (row.CoverClearedOverride) return includeCleared;
        return entry.MenuItem is not { } mi || (mi.CoverFlags & 1) == 0;
    }

    internal bool ApplyMatchedCoverIfEligible(int index, string localPath, bool includeCleared)
    {
        if (!NeedsCoverMatch(index, includeCleared)) return false;
        SetCover(index, localPath);
        return true;
    }

    internal string? TryFindLocalCatalogCover(string gameCode)
    {
        string code = OnlineCoverCatalogService.NormalizeGameCode(gameCode);
        if (code.Length != 4) return null;
        try
        {
            string? directory = GbaCoverCatalog.FindCatalogDirectory();
            if (directory is null) return null;
            var catalog = GbaCoverCatalog.LoadPrimaryByGameCode(directory);
            return GbaCoverCatalog.TryFindByGameCode(catalog, code, out var entry, out _) ? entry?.CoverPath : null;
        }
        catch
        {
            return null;
        }
    }

    internal bool CanEditCover(int index)
    {
        if (IsGb || IsMix || IsSingle || IsSuperChisSession || index < 0 || index >= workspaceRows.Count) return false;
        if (IsMtpSession) return true;
        if (Profile == BurnProfileMode.WaterLinkChdr) return false;
        var row = workspaceRows[index];
        if (row.PendingItem is not null) return menuSelection != GbaMenuSelection.Legacy;
        return row.CartEntry is not null && HasMenu && menuSelection != GbaMenuSelection.Legacy &&
            (gbaDraftMenu is not null || currentScanResult?.GbaMenuFirstScreenPreview.IsDetected == true);
    }

    internal void EnsureCanEditCover(int index)
    {
        if (IsGb || IsMix || IsSingle || IsSuperChisSession || index < 0 || index >= workspaceRows.Count)
            throw new InvalidOperationException(T("client", "desk_cover_gba_multicart_only",
                "Covers are available for GBA multicart games."));
        if (IsMtpSession) return;
        if (Profile == BurnProfileMode.WaterLinkChdr)
            throw new InvalidOperationException(T("client", "desk_cover_chdr_mtp_only",
                "Use USB MTP mode to edit covers on a WaterLink Chimera cartridge."));
        var row = workspaceRows[index];
        if (row.PendingItem is not null)
        {
            if (menuSelection == GbaMenuSelection.Legacy)
                throw new InvalidOperationException(T("client", "desk_cover_menu_required",
                    "The current menu does not support covers. Choose NS or NS Lite menu first."));
            return;
        }
        if (row.CartEntry is null || !HasMenu || menuSelection == GbaMenuSelection.Legacy ||
            (gbaDraftMenu is null && currentScanResult?.GbaMenuFirstScreenPreview.IsDetected != true))
            throw new InvalidOperationException(T("client", "desk_cover_menu_required",
                "The current menu does not support covers. Choose NS or NS Lite menu first."));
    }

    internal string GetCoverSummary(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return T("client", "desk_cover_none", "No cover");
        var row = workspaceRows[index];
        if (row.PendingItem is { } pending)
        {
            if (pending.CoverCleared) return T("client", "desk_cover_cleared", "Will clear cover");
            if (!string.IsNullOrWhiteSpace(pending.CoverPath)) return Path.GetFileName(pending.CoverPath);
            return T("client", "desk_cover_none", "No cover");
        }
        if (IsMtpSession && row.CartEntry is { } mtpEntry && mtpCoverPaths.TryGetValue(mtpEntry, out string? mtpPath))
            return Path.GetFileName(mtpPath);
        if (row.CoverClearedOverride) return T("client", "desk_cover_cleared", "Will clear cover");
        if (!string.IsNullOrWhiteSpace(row.CoverPathOverride)) return Path.GetFileName(row.CoverPathOverride);
        if (row.CartEntry?.MenuItem is { } item && (item.CoverFlags & 1) != 0)
            return T("client", "desk_cover_installed", "Installed cover on cart");
        return T("client", "desk_cover_none", "No cover");
    }

    internal void SetCover(int index, string? path)
    {
        EnsureCanEditCover(index);
        var row = workspaceRows[index];
        if (IsMtpSession && row is { PendingItem: null, CartEntry: { } installed })
        {
            if (path == null) mtpCoverPaths.Remove(installed);
            else
            {
                using var decoded = new Bitmap(path);
                mtpCoverPaths[installed] = path;
            }
            changed = true;
            return;
        }
        if (path is not null) { using var decoded = new Bitmap(path); }
        if (row.PendingItem is { } item)
        {
            item.CoverPath = path;
            item.CoverCleared = path is null;
        }
        else if (row.CartEntry is not null)
        {
            row.CoverPathOverride = path;
            row.CoverClearedOverride = path is null;
        }
        else
        {
            throw new InvalidOperationException(T("client", "desk_select_game_first", "Select a game first."));
        }
        changed = true;
    }

    internal void SetBackground(string path)
    {
        if (gbaDraftMenu is null || menuSelection != GbaMenuSelection.Legacy)
            throw new InvalidOperationException(ShellText("请先添加 LK 菜单。", "Add the LK menu first."));
        var encoded = BackgroundImageEncoder.Encode(path);
        if (!GbaMenuBackgroundLocator.TryFind(gbaDraftMenu, out int offset))
            throw new InvalidDataException(ShellText("无法定位菜单背景。", "Cannot locate menu background."));
        encoded.BitmapData.CopyTo(gbaDraftMenu, offset);
        encoded.PaletteData.CopyTo(gbaDraftMenu, offset + GbaMenuBackgroundLocator.BitmapBytes);
        changed = true;
    }

    private string FormatWorkspaceRowSave(PendingRomImportItem? item, WaterCartEntry? entry) =>
        FormatWorkspaceRowSaveInfo(item, entry).Text;

    private (string Text, bool HasDetailed, bool HasSaveData, bool IsEmpty) FormatWorkspaceRowSaveInfo(PendingRomImportItem? item, WaterCartEntry? entry)
    {
        if (item is not null)
        {
            var info = item.SaveTypeInfo;
            if (info.Kind == DetectedSaveTypeKind.None) return (T("value", "save_type_none", "NONE"), false, false, false);
            if (info.Kind == DetectedSaveTypeKind.Unknown) return (ShellText("未知", "Unknown"), false, false, false);
            if (!IsGb && (info.IsSramPatched || !string.IsNullOrWhiteSpace(item.AppliedSramPatchIdentifier) ||
                info.CodeEvidence is GbaFlashSavePatchService.EepromFlashCode or GbaFlashSavePatchService.SramFlashCode))
            {
                string sramLabel = ResolveLegacyMenuSaveTypeOverride(item) switch
                {
                    1 => "SRAM 256K",
                    2 => "SRAM 512K",
                    3 => "SRAM 1M",
                    _ => "SRAM",
                };
                string rawSource = !string.IsNullOrWhiteSpace(item.AppliedSramPatchIdentifier)
                    ? item.AppliedSramPatchIdentifier : info.Identifier ?? "";
                string origin = rawSource.StartsWith("FLASH1M", StringComparison.OrdinalIgnoreCase) ? "FLASH1M" :
                    rawSource.StartsWith("FLASH512", StringComparison.OrdinalIgnoreCase) ? "FLASH512" :
                    rawSource.StartsWith("FLASH", StringComparison.OrdinalIgnoreCase) ? "FLASH" :
                    rawSource.StartsWith("EEPROM", StringComparison.OrdinalIgnoreCase) ? "EEPROM" : "";
                return (origin.Length > 0 ? $"{sramLabel} ← {origin}" : sramLabel, false, false, false);
            }
            if (!string.IsNullOrWhiteSpace(info.Identifier)) return (info.Identifier, false, false, false);
            return (info.Kind switch
            {
                DetectedSaveTypeKind.Sram => ResolveLegacyMenuSaveTypeOverride(item) switch
                {
                    1 => "SRAM 256K",
                    2 => "SRAM 512K",
                    3 => "SRAM 1M",
                    _ => "SRAM",
                },
                DetectedSaveTypeKind.Eeprom => "EEPROM",
                DetectedSaveTypeKind.Flash => "FLASH",
                DetectedSaveTypeKind.Flash512 => "FLASH512",
                DetectedSaveTypeKind.Flash1M => "FLASH1M",
                _ => ShellText("未知", "Unknown"),
            }, false, false, false);
        }

        if (entry is null) return ("—", false, false, false);
        string? detailed = IsMtpSession
            ? Scan?.WaterLinkSaveStatusTextByEntrySlot.GetValueOrDefault(entry.EntrySlot)
            : ResolveWorkspaceSaveStatusDetailText(entry);
        bool? presence = IsMtpSession
            ? (Scan?.WaterLinkSaveDataByEntrySlot.TryGetValue(entry.EntrySlot, out bool mp) == true ? mp : null)
            : ResolveWorkspaceSavePresence(entry);
        bool hasSave = presence == true;
        bool isEmpty = presence == false;

        if (IsMtpSession)
        {
            if (!string.IsNullOrWhiteSpace(detailed))
                return (detailed, true, hasSave, isEmpty);
            if (presence.HasValue)
                return (T("value", hasSave ? "save_status_has_data" : "save_status_empty_slot", hasSave ? "Has Save" : "Empty Slot"), false, hasSave, isEmpty);
            return ("—", false, false, false);
        }

        string baseText;
        bool allowStatus = true;
        if (IsGb)
        {
            baseText = string.IsNullOrWhiteSpace(entry.SaveTypeText) ? "—" : entry.SaveTypeText;
            allowStatus = baseText is not ("—" or "NONE");
        }
        else if (IsOfficialGba)
        {
            return (FormatOfficialGbaSaveLabel(), false, false, false);
        }
        else if (IsSuperChisSession)
        {
            return (string.IsNullOrWhiteSpace(entry.SaveTypeText) ? "—" : entry.SaveTypeText, false, false, false);
        }
        else if (IsGbaConversionDraft() || (!entry.FoundInMenuConfig && !entry.FoundInWlMapping))
        {
            return (ShellText("未分析", "Not analyzed"), false, false, false);
        }
        else if (UsesWaterLinkTargetMode(Profile))
        {
            baseText = "SPI 128 KiB";
        }
        else if (UsesBatterylessPatch(Profile))
        {
            if (currentScanResult?.BatterylessSaveSizeByEntrySlot.TryGetValue(entry.EntrySlot, out int saveBytes) == true && saveBytes > 0)
            {
                baseText = ShellText($"免电池 {FormatSaveTransferSize(saveBytes)}", $"Batteryless {FormatSaveTransferSize(saveBytes)}");
            }
            else if (currentScanResult?.BatterylessSaveDataByEntrySlot.ContainsKey(entry.EntrySlot) == true)
            {
                return (T("value", "save_type_none", "NONE"), false, false, false);
            }
            else
            {
                baseText = ShellText("免电池", "Batteryless");
            }
        }
        else
        {
            baseText = string.IsNullOrWhiteSpace(entry.SaveTypeText) ? "—" : entry.SaveTypeText;
            allowStatus = entry.SaveType is > 0;
        }

        if (!allowStatus) return (baseText, false, false, false);
        if (!string.IsNullOrWhiteSpace(detailed))
            return ($"{baseText}  {detailed}", true, hasSave, isEmpty);
        if (hasSave)
        {
            string statusText = T("value", "save_status_has_data", "Has Save");
            return ($"{baseText} · {statusText}", false, true, false);
        }
        return (baseText, false, false, isEmpty);
    }

    private string FormatInstalledGbaAllocation(WaterCartEntry entry)
    {
        if (currentScanResult?.IsChdrDetected == true)
            return LocalizedText.Tf("client", "chdr_slot", "Slot {0:00}", entry.EntrySlot + 1);
        if (IsGbaConversionDraft() || (!entry.FoundInMenuConfig && !entry.FoundInWlMapping)) return "";
        if (UsesWaterLinkTargetMode(Profile) && entry.EntrySlot >= 0)
            return ShellText($"槽 {entry.EntrySlot + 1:00}", $"Slot {entry.EntrySlot + 1:00}");
        if (UsesBatterylessPatch(Profile))
        {
            if (currentScanResult?.BatterylessSaveSizeByEntrySlot.TryGetValue(entry.EntrySlot, out int saveBytes) == true && saveBytes > 0)
                return ShellText("免电池", "Batteryless");
            return currentScanResult?.BatterylessSaveDataByEntrySlot.ContainsKey(entry.EntrySlot) == true
                ? "" : ShellText("免电池", "Batteryless");
        }
        if (entry.SaveType is > 0 && entry.SaveIndex is byte slotIndex)
            return ShellText($"槽 {slotIndex + 1:00}", $"Slot {slotIndex + 1:00}");
        return "";
    }

    private void ValidateHeaderTitle(string title, int max)
    {
        if (title.Length > max || title.Any(c => c < 32 || c > 126))
            throw new InvalidDataException(ShellText($"头部标题限 {max} 个 ASCII 字符。", $"Header title accepts {max} printable ASCII characters."));
    }
}
