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
    bool UsesAlignmentBuckets)
{
    public bool IsOverCapacity => CapacityBytes > 0 && AllocatedTotalBytes > CapacityBytes;
    public long OverflowBytes => Math.Max(0L, AllocatedTotalBytes - CapacityBytes);
}

internal sealed record GameRow(int Index, string State, string Platform, string Title, string Header,
    long Size, string Save, string Patches, string Location, bool Installed, bool Empty = false, bool Disabled = false,
    long AllocatedSize = 0, bool IsExpandedBucket = false, bool IsOverflowRow = false,
    string SizeTooltip = "", string OverflowBadge = "")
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
    bool CanSram, bool CanFlash, bool CanBatteryless, bool CanEditSave);

internal sealed partial class Form1
{
    private GbaMenuSelection menuSelection = GbaMenuSelection.Universal;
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
    internal bool Changed => changed;
    private readonly Dictionary<WaterCartEntry, string> mtpCoverPaths = [];
    internal bool HasMenu => IsMtpSession ? gbaDraftMenu != null || Scan?.MtpMenuObjectId != null : IsFixed ? ActiveMbc5Layout.HasMenu : IsGb ? HasGbcFreeMenu() : HasGbaListMenu();
    internal bool HasContent => IsFixed ? ActiveMbc5Layout.HasContent : IsMix ? mixGames.Count > 0 : workspaceRows.Count > 0 || HasMenu;
    internal bool HeadAtRisk => !IsMtpSession && !IsGb && GetSingleGameAtRisk() is not null && !overwriteConfirmed;
    internal string HeadName => GetSingleGameAtRisk()?.Title ?? "";
    private bool overwriteConfirmed;
    internal string ImageExtension => IsMix ? "bin" : IsGb ? "gbc" : "gba";
    internal int GameCount => IsMix ? mixGames.Count : IsFixed
        ? Enumerable.Range(1, ActiveMbc5Layout.NumberOfSlots - 1).Count(i => ActiveMbc5Layout.GetContent(i) is not null)
        : workspaceRows.Count;
    internal string MenuName => IsFixed ? ActiveMbc5Layout.GetContent(0)?.Title ?? ""
        : IsGb ? GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.Chinese ? "MAX · 中文" : "MAX · English"
        : gbaDraftMenu is not null ? gbaDraftMenuName
        : IsMtpSession ? Scan?.MtpMenuFileName ?? ""
        : currentScanResult?.ChdrDirectory is { } chdr ? chdr.MenuFileName ?? LocalizedText.T("client", "chdr_label", "CHDR v2")
        : currentScanResult?.IsSimplifiedNsGbaMenuDetected == true ? "NS Lite"
        : currentScanResult?.IsUniversalGbaMenuDetected == true ? ResolveInstalledNsMenuName(currentScanResult) : "LK";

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
        if (mbc5ScannedSaveLayout is not null && !changed) ActiveMbc5Layout.Clear();
        mbc5ScannedSaveLayout = null;
        ActiveMbc5AppliedLayout = null;
        selectedEntry = null;
        gbaWorkspaceClearSource = null;
        removedGbaGames.Clear();
        gbaSingleCartSource = null;
        overwriteConfirmed = false;
        gbaSingleGameRemoved = false;
        gbaIncludeCartGameInDraft = false;
        gbaMenuRemoved = gbcFreeMenuHidden = false;
    }

    private void ResetWorkspace()
    {
        workspaceRows.Clear();
        mixGames.Clear();
        mbc5Layout.Clear();
        mbc5MaxLayout.Clear();
        ClearInstalled();
        gbaDraftMenu = gbcImageData = null;
        gbaDraftMenuName = "";
        gbcFreeMenuDraft = null;
        gbcFreeMenuDraftTitleKey = null;
        changed = false;
    }

    private void LoadInstalled(WaterCartScanResult scan)
    {
        if (scan.IsMtpMode)
        {
            if (gbaDraftMenu == null) menuSelection = GbaMenuSelection.Universal;
            workspaceRows.InsertRange(0, scan.Entries.Select(e => new WorkspaceListRow { CartEntry = e }));
            return;
        }
        RememberGbcProfileCapacity(scan);
        if (IsMix)
        {
            if (mixSnapshot is not null) mixGames.InsertRange(0, mixSnapshot.Games.Select(game => game.Copy()));
            return;
        }
        if (IsFixed)
        {
            if (scan.Mbc5FixedSlotRomImage is { } image && image.Length == ActiveMbc5Layout.ImageCapacityBytes)
            {
                var draft = ActiveMbc5Layout.Snapshot();
                LoadMbc5ScanImage(image);
                if (changed && draft.HasContent) ActiveMbc5Layout = draft;
            }
            return;
        }
        if (!IsGb && gbaDraftMenu is null)
            menuSelection = scan.IsSimplifiedNsGbaMenuDetected ? GbaMenuSelection.Simplified :
                scan.IsUniversalGbaMenuDetected || !HasScannedGbaMulticart() ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy;
        if (workspaceRows.Count != 0 && (IsSingle || !HasMenu && !IsVfhramWorkspace())) return;
        if (IsSingle && !IsGb)
        {
            if (GetHeadAreaGame() is { } game) workspaceRows.Add(new() { CartEntry = game });
            return;
        }
        IEnumerable<WaterCartEntry> installed = GetWorkspaceBaseEntries(scan);
        if (gbaDraftMenu is not null) installed = installed.Where(e => e.StartBucket != 0);
        workspaceRows.InsertRange(0, installed.Select(entry => new WorkspaceListRow { CartEntry = entry }));
    }

    internal IEnumerable<GameRow> Rows()
    {
        string pending = ShellText("待写入", "Pending");
        string installed = ShellText("卡内", "On cart");
        string platform = IsGb ? "GB/GBC" : "GBA";
        if (CanHaveMenu)
            yield return new(-1, HasMenu ? (gbaDraftMenu is not null || gbcFreeMenuDraft.HasValue || IsFixed && changed ? pending : installed) : "—",
                platform, HasMenu ? MenuName : ShellText("选择菜单", "Choose menu"), "", gbaDraftMenu?.Length ?? 0, "", "", "0x000000", false, !HasMenu);
        if (IsMix)
        {
            for (int i = 0; i < mixGames.Count; i++)
            {
                var game = mixGames[i];
                bool onCard = game.OriginalOffset >= 0;
                string allocation = game.Info.SaveBanks == 0 ? "—" : game.Info.Battery ? ShellText("独占", "Dedicated") : ShellText("共享", "Shared");
                yield return new(i, onCard ? installed : pending, game.Platform, game.Name, game.MapperDisplay,
                    game.RomBytes, game.Ram, allocation, onCard ? $"0x{game.OriginalOffset:X6}" : "—", onCard);
            }
            yield break;
        }
        if (IsFixed)
        {
            for (int slot = 1; slot < Mbc5VisibleSlotCount; slot++)
            {
                var definition = ActiveMbc5Layout.GetSlot(slot);
                var content = ActiveMbc5Layout.GetContent(slot);
                bool onCard = content is not null && ReferenceEquals(content, mbc5ScannedSaveLayout?.GetContent(slot));
                yield return new(slot - 1, content is null ? "—" : onCard ? installed : pending, platform,
                    content?.Title ?? (definition.Enabled ? ShellText("空槽位", "Empty slot") : ShellText("已借用", "In use")),
                    "", content?.Data.Length ?? 0, content is null ? "" : FormatSaveTransferSize(content.SaveSizeBytes),
                    "", $"0x{definition.OffsetBytes:X6}", onCard, content is null, !definition.Enabled);
            }
            yield break;
        }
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
            if (options.Sram) patches.Add("SRAM");
            if (options.Flash) patches.Add("FLASH");
            if (options.Waitcnt) patches.Add("WAITCNT");
            if (options.Batteryless) patches.Add(ShellText("免电池", "Batteryless"));
            if (options.CanEditSave) patches.Add(options.Dedicated ? ShellText("独占", "Dedicated") : ShellText("共享", "Shared"));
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
            yield return new(i, item is null && row.DisplayTitleOverride.Length == 0 && !row.HasCoverEdit && (entry == null || !mtpCoverPaths.ContainsKey(entry)) ? installed : pending, platform,
                GetWorkspaceRowDisplayTitle(row), item?.HeaderTitle ?? (IsMtpSession ? "" : entry?.HeaderGame?.Title ?? ""),
                size, FormatWorkspaceRowSave(item, entry), string.Join(" + ", patches),
                entry is null ? "—" : IsMtpSession ? "USB MTP" : entry.RomOffsetBank >= 0 ? $"0x{entry.RomOffsetBank * 16384:X6}" : $"0x{entry.StartAddress:X6}",
                item is null, AllocatedSize: allocated, IsExpandedBucket: isExpanded, IsOverflowRow: isOverflow,
                SizeTooltip: sizeTooltip, OverflowBadge: isOverflow ? overBadge : "");
        }
        if (!IsMtpSession && !IsGb && !IsSingle && !HasMenu && workspaceRows.Count == 1)
            yield return new(1, ShellText("不可用", "Unavailable"), "GBA", ShellText("添加菜单后可加入游戏 2", "Add a menu to enable game 2"),
                "", 0, "", "", "", false, true, true);
    }

    internal GameOptions Options(int index)
    {
        var row = workspaceRows[index];
        var item = row.PendingItem;
        bool canSave = IsGbcFreeWorkspace() && (item?.GameBoyHasBattery ?? row.CartEntry?.SaveLengthBytes > 0);
        return new(item?.WantsSram(Profile) == true, item?.WantsFlash(Profile) == true,
            item?.WantsBatteryless(Profile) == true && item.SaveTypeInfo.Kind != DetectedSaveTypeKind.None,
            item?.ApplyWaitcntPatch == true, canSave && ResolveWorkspaceRowUsesDedicatedSave(row),
            item?.ApplySramPatch == true, item?.CanApplyFlashPatch == true &&
            GbaCartridgeProfiles.Find(Profile)?.DefaultPatches.HasFlag(GbaRomPatch.Flash) == true,
            UsesBatterylessPatch(Profile) && item is not null, canSave);
    }

    internal void Edit(int index, string title, GameOptions? options)
    {
        title = title.Trim();
        if (title.Length == 0) throw new InvalidDataException(ShellText("标题不能为空。", "Enter a title."));
        if (IsRtc || IsVfhramWorkspace()) throw new InvalidOperationException(ShellText("此卡型保留原游戏标题。", "This profile preserves the original title."));
        if (IsMix) mixGames[index].Name = title;
        else if (IsFixed)
        {
            var game = ActiveMbc5Layout.GetContent(index + 1)!;
            ValidateHeaderTitle(title, GameBoyRomHeaderService.GetFixedSlotWritableTitleLength(game.Data.Span));
            var renamed = game.WithRomTitle(title.ToUpperInvariant());
            if (!ActiveMbc5Layout.TrySet(index + 1, renamed, out var error))
                throw new InvalidDataException(Mbc5ErrorMessage(error));
            if (ActiveMbc5AppliedLayout?.GetContent(index + 1) is { } original &&
                (ReferenceEquals(game, original) || mbc5TitleEditSources.TryGetValue(game, out var prior) && ReferenceEquals(prior, original)))
                mbc5TitleEditSources.Add(renamed, original);
        }
        else
        {
            var row = workspaceRows[index];
            if (title != GetWorkspaceRowDisplayTitle(row))
            {
                if (!IsMtpSession && !HasMenu && !IsVfhramWorkspace())
                {
                    ValidateHeaderTitle(title, IsGb ? row.PendingItem?.GameBoyRomTitleCapacity ??
                        row.CartEntry?.HeaderGame?.GameBoyRomTitleCapacity ?? 11 : GbaRomHeaderTitle.Capacity);
                    title = title.ToUpperInvariant();
                    if (row.PendingItem is { } single) romHeaderTitleDrafts.AddOrUpdate(single, title);
                }
                row.DisplayTitleOverride = title;
            }
            if (options is { } edit)
            {
                if (edit.CanEditSave) row.GbcDedicatedSaveAllocationOverride = edit.Dedicated;
                if (row.PendingItem is { } item && !IsGb)
                {
                    item.ApplyWaitcntPatch = edit.Waitcnt;
                    void Toggle(HashSet<BurnProfileMode> skipped, bool enabled)
                    {
                        if (enabled) skipped.Remove(Profile);
                        else skipped.Add(Profile);
                    }
                    Toggle(item.SkipSramFor, edit.Sram || !edit.CanSram);
                    Toggle(item.SkipFlashFor, edit.Flash);
                    Toggle(item.SkipBatterylessFor, edit.Batteryless);
                }
            }
        }
        changed = true;
    }

    internal void Move(int index, int direction)
    {
        int target = index + direction;
        if (IsMtpSession || IsFixed || index < 0 || target < 0 || target >= GameCount) return;
        if (IsMix) (mixGames[index], mixGames[target]) = (mixGames[target], mixGames[index]);
        else (workspaceRows[index], workspaceRows[target]) = (workspaceRows[target], workspaceRows[index]);
        changed = true;
    }

    internal void Remove(int index)
    {
        if (IsFixed)
        {
            if (!ActiveMbc5Layout.TrySet(index + 1, null, out var error)) throw new InvalidDataException(Mbc5ErrorMessage(error));
        }
        else if (IsMix) mixGames.RemoveAt(index);
        else if (index < 0)
        {
            if (IsMtpSession)
            {
                if (gbaDraftMenu == null) throw new InvalidOperationException(MtpCartridgeSession.Text("mtp_keep_menu"));
                gbaDraftMenu = null;
                gbaDraftMenuName = "";
                changed = true;
                return;
            }
            if (GameCount > 1) throw new InvalidOperationException(ShellText("请先移除游戏 2 及以后的游戏。", "Remove games 2 and later first."));
            if (IsGb) { gbcFreeMenuDraft = null; gbcFreeMenuHidden = true; }
            else
            {
                gbaDraftMenu = null;
                gbaMenuRemoved = true;
                gbaSingleCartSource = workspaceRows.FirstOrDefault()?.CartEntry;
                if (GameCount == 0) StageGbaWorkspaceClear();
            }
        }
        else
        {
            if (workspaceRows[index].CartEntry is { } entry && !IsGb)
            {
                if (IsMtpSession) mtpCoverPaths.Remove(entry);
                else if (currentScanResult?.IsChdrDetected == true || entry.FoundInMenuConfig || entry.FoundInWlMapping) removedGbaGames.Add(entry);
                else gbaSingleGameRemoved = true;
            }
            workspaceRows.RemoveAt(index);
            if (IsRtc) gbcImageData = null;
        }
        changed = true;
    }

    internal void Clear()
    {
        if (IsMtpSession)
        {
            mtpCoverPaths.Clear();
            workspaceRows.Clear();
            gbaDraftMenu = null;
            changed = true;
            return;
        }
        if (!IsGb) StageGbaWorkspaceClear();
        workspaceRows.Clear();
        mixGames.Clear();
        ActiveMbc5Layout.Clear();
        gbaDraftMenu = gbcImageData = null;
        gbcFreeMenuDraft = null;
        gbaSingleCartSource = null;
        gbaSingleGameRemoved = gbaMenuRemoved = gbcFreeMenuHidden = true;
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
        gbaDraftMenu = menu;
        gbaDraftMenuName = entry.DisplayName;
        if (!IsMtpSession && GetSingleGameAtRisk() is not null)
        {
            workspaceRows.RemoveAll(row => !row.IsPending && row.CartEntry?.StartBucket == 0);
            foreach (var row in workspaceRows.Where(row => row.CartEntry?.StartBucket == 0)) row.CartEntry = null;
        }
        changed = true;
    }

    internal void ChooseMenu(int selection, string? file = null)
    {
        if (!CanHaveMenu) throw new InvalidOperationException(ShellText("请先选择合卡卡型。", "Select a multicart profile."));
        if (IsFixed)
        {
            var menu = ReadMbc5File(file!, true, ActiveMbc5Layout.ImageCapacityBytes, IsMbc5MaxMode());
            if (!ActiveMbc5Layout.TrySet(0, menu, out var error)) throw new InvalidDataException(Mbc5ErrorMessage(error));
        }
        else if (IsGb)
        {
            gbcFreeMenuDraft = selection == 0 ? GbcMenuLanguageMode.English : GbcMenuLanguageMode.Chinese;
            gbcFreeMenuDraftTitleKey = new object();
            gbcFreeMenuHidden = false;
        }
        else
        {
            var selectionMode = selection switch { 0 => GbaMenuSelection.Universal, 1 => GbaMenuSelection.Simplified, _ => GbaMenuSelection.Legacy };
            byte[] menu = file is null ? LoadBundledGbaMenuRom(UsesWlTargetPlanningMode(Profile), selectionMode, out _)
                : IsMtpSession ? File.ReadAllBytes(file) : LoadMenuRomForUpdate(file, UsesWlTargetPlanningMode(Profile), out _);
            if (menu.Length > GbaCardWritePlan.HeadBytes || !WaterCartScanner.HasValidGbaHeader(menu))
                throw new InvalidDataException(ShellText("请选择兼容的 GBA 菜单。", "Select a compatible GBA menu."));
            menuSelection = GbaMenuRomService.HasSimplifiedNsMenuSignature(menu) ? GbaMenuSelection.Simplified :
                GbaMenuRomService.SupportsCovers(menu) ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy;
            gbaDraftMenu = menu;
            gbaDraftMenuName = file is not null ? Path.GetFileName(file) : selection switch { 0 => "NS", 1 => "NS Lite", _ => "LK" };
            if (!IsMtpSession && GetSingleGameAtRisk() is not null)
            {
                workspaceRows.RemoveAll(row => !row.IsPending && row.CartEntry?.StartBucket == 0);
                foreach (var row in workspaceRows.Where(row => row.CartEntry?.StartBucket == 0)) row.CartEntry = null;
            }
        }
        changed = true;
    }

    internal WorkspaceCapacitySummary GetCapacitySummary()
    {
        if (IsMtpSession)
        {
            long raw = workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? KnownGbaSourceLength(e) : 0L));
            long cap = (long)(Scan?.MtpStorageTotalBytes ?? 0UL);
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false);
        }
        if (IsMix)
        {
            long raw = mixGames.Sum(g => (long)g.RomBytes);
            long cap = currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes : FcMbcxCodec.CapacityBytes;
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false);
        }
        if (IsFixed)
        {
            long raw = Enumerable.Range(1, ActiveMbc5Layout.NumberOfSlots - 1)
                .Sum(i => (long)(ActiveMbc5Layout.GetContent(i)?.Data.Length ?? 0));
            long menu = HasMenu ? Mbc5EightMiBLayout.MiB : 0L;
            return new(raw, menu + raw, menu, ActiveMbc5Layout.ImageCapacityBytes, UsesAlignmentBuckets: false);
        }
        if (IsRtc)
        {
            long raw = workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? GetCartEntryAllocatedSizeBytes(e) : 0L));
            long cap = currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes : SelectedGbcImageCapacity();
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false);
        }
        if (IsGb)
        {
            long menu = HasMenu ? 0x100000L : 0L;
            long raw = workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? GetCartEntryAllocatedSizeBytes(e) : 0L));
            long alloc = menu + workspaceRows.Sum(r => (long)GetWorkspaceRowAllocatedSizeBytes(r));
            long cap = currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes : (32L << 20);
            return new(raw, alloc, menu, cap, UsesAlignmentBuckets: HasMenu);
        }
        if (IsSingle)
        {
            long raw = workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? KnownGbaSourceLength(e) : 0L));
            long cap = currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes : (32L << 20);
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false);
        }
        else
        {
            long menu = HasMenu ? WaterCartScanner.BucketSizeBytes : 0L;
            long raw = workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? KnownGbaSourceLength(e) : 0L));
            long alloc = menu + workspaceRows.Sum(r => (long)GetWorkspaceRowAllocatedSizeBytes(r));
            long cap = currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes : ((long)CapacityMiB << 20);
            return new(raw, alloc, menu, cap, UsesAlignmentBuckets: HasMenu);
        }
    }

    internal bool CanBatchMatchCovers =>
        !IsGb && !IsMix && !IsSingle && Profile != BurnProfileMode.WaterLinkChdr &&
        (IsMtpSession || menuSelection != GbaMenuSelection.Legacy);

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
        if (IsGb || IsMix || IsSingle || index < 0 || index >= workspaceRows.Count) return false;
        if (IsMtpSession) return true;
        if (Profile == BurnProfileMode.WaterLinkChdr) return false;
        var row = workspaceRows[index];
        if (row.PendingItem is not null) return menuSelection != GbaMenuSelection.Legacy;
        return row.CartEntry is not null && HasMenu && menuSelection != GbaMenuSelection.Legacy &&
            (gbaDraftMenu is not null || currentScanResult?.GbaMenuFirstScreenPreview.IsDetected == true);
    }

    internal void EnsureCanEditCover(int index)
    {
        if (IsGb || IsMix || IsSingle || index < 0 || index >= workspaceRows.Count)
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

    private string FormatWorkspaceRowSave(PendingRomImportItem? item, WaterCartEntry? entry)
    {
        if (item is not null)
        {
            var info = item.SaveTypeInfo;
            if (info.Kind == DetectedSaveTypeKind.None) return T("value", "save_type_none", "NONE");
            if (info.Kind == DetectedSaveTypeKind.Unknown) return ShellText("未知", "Unknown");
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
                return origin.Length > 0 ? $"{sramLabel} ← {origin}" : sramLabel;
            }
            if (!string.IsNullOrWhiteSpace(info.Identifier)) return info.Identifier;
            return info.Kind switch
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
            };
        }

        if (entry is null) return "—";
        if (IsMtpSession) return Scan?.WaterLinkSaveStatusTextByEntrySlot.GetValueOrDefault(entry.EntrySlot) ?? "—";
        bool hasSave = ResolveWorkspaceSavePresence(entry) == true;
        string hasSaveSuffix = ShellText(" · 有存档", " · Has Save");
        if (IsGb)
        {
            string gbText = string.IsNullOrWhiteSpace(entry.SaveTypeText) ? "—" : entry.SaveTypeText;
            return hasSave && gbText is not ("—" or "NONE") ? gbText + hasSaveSuffix : gbText;
        }
        if (IsGbaConversionDraft() || (!entry.FoundInMenuConfig && !entry.FoundInWlMapping))
            return ShellText("未分析", "Not analyzed");
        if (UsesWaterLinkTargetMode(Profile))
            return "SPI 128 KiB" + (hasSave ? hasSaveSuffix : "");
        if (UsesBatterylessPatch(Profile))
        {
            if (currentScanResult?.BatterylessSaveSizeByEntrySlot.TryGetValue(entry.EntrySlot, out int saveBytes) == true && saveBytes > 0)
            {
                string sizeText = FormatSaveTransferSize(saveBytes);
                return ShellText($"免电池 {sizeText}", $"Batteryless {sizeText}") +
                    (hasSave ? ShellText(" · 有存档", " · Saved") : "");
            }
            if (currentScanResult?.BatterylessSaveDataByEntrySlot.ContainsKey(entry.EntrySlot) == true)
                return T("value", "save_type_none", "NONE");
            return ShellText("免电池", "Batteryless");
        }
        string legacyText = string.IsNullOrWhiteSpace(entry.SaveTypeText) ? "—" : entry.SaveTypeText;
        return entry.SaveType is > 0 && hasSave ? legacyText + hasSaveSuffix : legacyText;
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
