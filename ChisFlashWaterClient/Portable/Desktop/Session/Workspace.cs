using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Md;
using GbaMultiMenuBuilder.Services;
using GbaMultiMenuBuilder.Snes;

namespace ChisFlashWaterClient;

internal sealed record GameRow(int Index, string State, string Platform, string Title, string Header,
    long Size, string Save, string Patches, string Location, bool Installed, bool Empty = false, bool Disabled = false)
{
    public string Number => Index < 0 ? "M" : (Index + 1).ToString("00");
    public string SizeText => Size <= 0 ? "—" : Size < 1048576 ? $"{Size / 1024d:0.#} KiB" : $"{Size / 1048576d:0.##} MiB";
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
    internal bool HasMenu => IsFixed ? ActiveMbc5Layout.HasMenu : IsGb ? HasGbcFreeMenu() : HasGbaListMenu();
    internal bool HasContent => IsFixed ? ActiveMbc5Layout.HasContent : IsMix ? mixGames.Count > 0 : workspaceRows.Count > 0 || HasMenu;
    internal bool HeadAtRisk => !IsGb && GetSingleGameAtRisk() is not null && !overwriteConfirmed;
    internal string HeadName => GetSingleGameAtRisk()?.Title ?? "";
    private bool overwriteConfirmed;
    internal string ImageExtension => IsMix ? "bin" : IsGb ? "gbc" : "gba";
    internal int GameCount => IsMix ? mixGames.Count : IsFixed
        ? Enumerable.Range(1, ActiveMbc5Layout.NumberOfSlots - 1).Count(i => ActiveMbc5Layout.GetContent(i) is not null)
        : workspaceRows.Count;
    internal string MenuName => IsFixed ? ActiveMbc5Layout.GetContent(0)?.Title ?? ""
        : IsGb ? GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.Chinese ? "MAX · 中文" : "MAX · English"
        : gbaDraftMenu is not null ? gbaDraftMenuName : currentScanResult?.IsSimplifiedNsGbaMenuDetected == true ? "NS Lite"
        : currentScanResult?.IsUniversalGbaMenuDetected == true ? "NS" : "LK";

    private void ClearInstalled()
    {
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
        if (workspaceRows.Count != 0 && (IsSingle || !HasMenu)) return;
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
            long size = item?.FileSizeBytes ?? (entry is null ? 0 : IsGb ? GetCartEntryAllocatedSizeBytes(entry) : KnownGbaSourceLength(entry));
            yield return new(i, item is null && row.DisplayTitleOverride.Length == 0 ? installed : pending, platform,
                GetWorkspaceRowDisplayTitle(row), item?.HeaderTitle ?? entry?.HeaderGame?.Title ?? "",
                size, item?.SaveTypeInfo.Kind.ToString() ?? entry?.SaveTypeText ?? "—", string.Join(" + ", patches),
                entry is null ? "—" : entry.RomOffsetBank >= 0 ? $"0x{entry.RomOffsetBank * 16384:X6}" : $"0x{entry.StartAddress:X6}",
                item is null);
        }
        if (!IsGb && !IsSingle && !HasMenu && workspaceRows.Count == 1)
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
        if (IsRtc) throw new InvalidOperationException(ShellText("此卡型保留原游戏标题。", "This profile preserves the original title."));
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
                if (!HasMenu)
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
        if (IsFixed || index < 0 || target < 0 || target >= GameCount) return;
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
                if (entry.FoundInMenuConfig || entry.FoundInWlMapping) removedGbaGames.Add(entry);
                else gbaSingleGameRemoved = true;
            }
            workspaceRows.RemoveAt(index);
            if (IsRtc) gbcImageData = null;
        }
        changed = true;
    }

    internal void Clear()
    {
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
                : LoadMenuRomForUpdate(file, UsesWlTargetPlanningMode(Profile), out _);
            if (menu.Length > GbaCardWritePlan.HeadBytes || !WaterCartScanner.HasValidGbaHeader(menu))
                throw new InvalidDataException(ShellText("请选择兼容的 GBA 菜单。", "Select a compatible GBA menu."));
            menuSelection = GbaMenuRomService.HasSimplifiedNsMenuSignature(menu) ? GbaMenuSelection.Simplified :
                GbaMenuRomService.SupportsCovers(menu) ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy;
            gbaDraftMenu = menu;
            gbaDraftMenuName = file is not null ? Path.GetFileName(file) : selection switch { 0 => "NS", 1 => "NS Lite", _ => "LK" };
            if (GetSingleGameAtRisk() is not null)
            {
                workspaceRows.RemoveAll(row => !row.IsPending && row.CartEntry?.StartBucket == 0);
                foreach (var row in workspaceRows.Where(row => row.CartEntry?.StartBucket == 0)) row.CartEntry = null;
            }
        }
        changed = true;
    }

    internal void SetCover(int index, string? path)
    {
        var item = workspaceRows[index].PendingItem ?? throw new InvalidOperationException(ShellText("请选择待写入的游戏。", "Select a pending game."));
        if (path is not null) { using var decoded = new Bitmap(path); }
        item.CoverPath = path;
        item.CoverCleared = path is null;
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

    private void ValidateHeaderTitle(string title, int max)
    {
        if (title.Length > max || title.Any(c => c < 32 || c > 126))
            throw new InvalidDataException(ShellText($"头部标题限 {max} 个 ASCII 字符。", $"Header title accepts {max} printable ASCII characters."));
    }
}
