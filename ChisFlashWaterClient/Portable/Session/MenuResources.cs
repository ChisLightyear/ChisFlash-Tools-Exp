using System.Text;
using ChisFlash.Rendering;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;
using ClientAppConfigService = ChisFlashWaterClient.Services.AppConfigService;

namespace ChisFlashWaterClient;

internal sealed record CoverCommitEntry(
    int RowIndex,
    string Title,
    string? CoverPath,
    bool CoverCleared,
    bool CoverChanged,
    bool TitleChanged);

internal sealed record FontImportBatchResult(
    IReadOnlyList<string> ImportedNames,
    int SkippedCount,
    IReadOnlyList<(string FileName, string Reason)> Failed);

internal sealed record MenuPreviewBadgeInfo(
    bool ShowBadge,
    bool IsPendingMenu,
    bool IsPendingWorkspace,
    string MenuDisplayName,
    string BadgeText,
    string DetailText);

internal sealed partial class Form1
{
    private bool gbcFontPreviewChanged;
    private readonly HashSet<string> promptedCoverCsvPaths = new(StringComparer.OrdinalIgnoreCase);

    internal GbaCoverCsvSchemaIssue? CheckCoverCatalogSchemaIssueOnce()
    {
        string? dir = GbaCoverCatalog.FindCatalogDirectory();
        if (dir is null) return null;
        var issue = GbaCoverCatalog.InspectCatalogCsv(dir);
        if (issue is null) return null;
        return promptedCoverCsvPaths.Add(issue.SourceCsvPath) ? issue : null;
    }

    internal string CreateNormalizedCoverCsvBesideSource(GbaCoverCsvSchemaIssue issue)
    {
        string dir = Path.GetDirectoryName(issue.SourceCsvPath)!;
        string created = GbaCoverCatalog.CreateNormalizedCsvFile(dir, issue);
        AppendLog(ShellText(
            $"已新建标准封面索引 CSV（未修改原文件）：{created}",
            $"Created standard cover index CSV (original untouched): {created}"));
        return created;
    }

    internal string BuildNormalizedCoverCsvText(GbaCoverCsvSchemaIssue issue)
    {
        string dir = Path.GetDirectoryName(issue.SourceCsvPath)!;
        return GbaCoverCatalog.BuildNormalizedCsvContent(dir, issue);
    }

    // ── M14: LK 背景图导出与原位替换 ────────────────────────────────────

    private static bool HasLocatedInstalledLkBackground(WaterCartScanResult scan) =>
        !scan.IsUniversalGbaMenuDetected &&
        !scan.IsSimplifiedNsGbaMenuDetected &&
        scan.MenuBackgroundBitmapData is { Length: 240 * 160 } &&
        scan.MenuBackgroundPaletteData is { Length: 512 };

    internal bool CanEditDraftLkBackground() =>
        !IsMtpSession && !IsGb && !IsFixed && !IsMix && !IsSingle &&
        gbaDraftMenu is not null &&
        menuSelection == GbaMenuSelection.Legacy &&
        GbaMenuBackgroundLocator.TryFind(gbaDraftMenu, out _);

    internal bool CanUpdateInstalledLkBackground(out string reason)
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
        if (IsGb || IsFixed || IsMix || IsSingle || IsVfhramWorkspace() || Profile == BurnProfileMode.WaterLinkChdr)
        {
            reason = T("client", "desk_bg_lk_only",
                "LK menu background editing is only available for classic GBA LK menus.");
            return false;
        }
        if (currentScanResult is not { } scan || scan.IsNorProbeOnly || scan.IsWriteProtected || scan.IsChdrDetected)
        {
            reason = T("error", "select_and_scan_first", "Please select and scan the current cart first.");
            return false;
        }
        if (scan.IsUniversalGbaMenuDetected || scan.IsSimplifiedNsGbaMenuDetected)
        {
            reason = T("client", "desk_bg_lk_only",
                "LK menu background editing is only available for classic GBA LK menus.");
            return false;
        }
        if (!CanUpdateMenuBackgroundCurrentScan(out reason))
            return false;
        if (!HasLocatedInstalledLkBackground(scan))
        {
            reason = T("error", "update_menu_current_background_not_found",
                "Unable to locate the existing menu background region on the cartridge.");
            return false;
        }
        return true;
    }

    internal bool CanReplaceLkBackground(out bool isInPlaceCartWrite, out string reason)
    {
        if (gbaDraftMenu is not null)
        {
            isInPlaceCartWrite = false;
            if (CanEditDraftLkBackground())
            {
                reason = string.Empty;
                return true;
            }
            reason = T("client", "desk_bg_lk_only",
                "LK menu background editing is only available for classic GBA LK menus.");
            return false;
        }
        isInPlaceCartWrite = true;
        return CanUpdateInstalledLkBackground(out reason);
    }

    internal bool CanExportCurrentLkBackground()
    {
        if (IsMtpSession || IsGb || IsFixed || IsMix || IsSingle) return false;
        if (gbaDraftMenu is not null)
            return menuSelection == GbaMenuSelection.Legacy && GbaMenuBackgroundLocator.TryFind(gbaDraftMenu, out _);
        return currentScanResult is { } scan && HasLocatedInstalledLkBackground(scan);
    }

    internal byte[] ExportLkBackgroundPng()
    {
        ReadOnlySpan<byte> pixels = default;
        ReadOnlySpan<byte> palette = default;
        if (gbaDraftMenu is not null && menuSelection == GbaMenuSelection.Legacy)
        {
            if (!GbaMenuBackgroundLocator.TryFind(gbaDraftMenu, out int start))
                throw new InvalidOperationException(ShellText("无法定位草稿菜单背景。", "Cannot locate background in draft menu."));
            pixels = gbaDraftMenu.AsSpan(start, GbaMenuBackgroundLocator.BitmapBytes);
            palette = gbaDraftMenu.AsSpan(start + pixels.Length, GbaMenuBackgroundLocator.PaletteBytes);
        }
        else if (currentScanResult is
        {
            IsUniversalGbaMenuDetected: false,
            IsSimplifiedNsGbaMenuDetected: false,
            MenuBackgroundBitmapData.Length: 240 * 160,
            MenuBackgroundPaletteData.Length: 512,
        } scan)
        {
            pixels = scan.MenuBackgroundBitmapData;
            palette = scan.MenuBackgroundPaletteData;
        }
        if (pixels.Length != 240 * 160 || palette.Length != 512)
            throw new InvalidOperationException(ShellText("当前没有可导出的 LK 菜单背景图。", "No LK menu background is available to export."));

        var argb = new uint[240 * 160];
        var colors = new uint[256];
        for (int i = 0; i < colors.Length; i++)
        {
            int color = palette[i * 2] | (palette[i * 2 + 1] << 8);
            uint r = (uint)((color & 31) * 255 / 31);
            uint g = (uint)(((color >> 5) & 31) * 255 / 31);
            uint b = (uint)(((color >> 10) & 31) * 255 / 31);
            colors[i] = 0xFF000000u | (r << 16) | (g << 8) | b;
        }
        for (int i = 0; i < pixels.Length; i++)
            argb[i] = colors[pixels[i]];
        return SessionGraphics.RequireBackend().EncodePng(240, 160, argb);
    }

    internal void UpdateInstalledLkBackground(string imagePath, CancellationToken token)
    {
        if (!CanUpdateInstalledLkBackground(out string blocked))
            throw new InvalidOperationException(blocked);
        var encoded = BackgroundImageEncoder.Encode(imagePath);
        string portName = RequirePort();
        var programmerKind = GetRequiredSelectedProgrammerKind();
        var scanSnapshot = currentScanResult!;
        token.ThrowIfCancellationRequested();
        AppendLog(Tf("log", "update_menu_background_start",
            "Start updating the current menu background from image: {0}", imagePath));
        try
        {
            UpdateMenuBackgroundOnDevice(portName, programmerKind, scanSnapshot, encoded.BitmapData, encoded.PaletteData);
        }
        catch
        {
            InvalidateAfterFailedWrite();
            throw;
        }
        scanSnapshot.MenuBackgroundBitmapData = encoded.BitmapData;
        scanSnapshot.MenuBackgroundPaletteData = encoded.PaletteData;
        AppendLog(Tf("log", "update_menu_background_done",
            "Menu background updated successfully: {0}", imagePath));
    }

    // ── M15: 菜单 ROM 头标题编辑 ────────────────────────────────────────

    internal void ClearMenuHeaderTitleDrafts(WaterCartScanResult? scan = null)
    {
        if (scan is not null) romHeaderTitleDrafts.Remove(scan);
        if (currentScanResult is not null) romHeaderTitleDrafts.Remove(currentScanResult);
        if (gbcFreeMenuDraftTitleKey is not null)
        {
            romHeaderTitleDrafts.Remove(gbcFreeMenuDraftTitleKey);
            gbcFreeMenuDraftTitleKey = null;
        }
    }

    internal string? ResolveEffectiveGbcMenuHeaderTitle(WaterCartScanResult? sourceScan)
    {
        if (gbcFreeMenuDraft.HasValue)
            return GetRomHeaderTitleDraft(gbcFreeMenuDraftTitleKey);
        if (sourceScan is null) return null;
        if (GetGbcFreeMenuTitleDraft(sourceScan) is { } draft)
            return draft;
        return string.IsNullOrWhiteSpace(sourceScan.GameBoyMenuHeaderTitle)
            ? null
            : sourceScan.GameBoyMenuHeaderTitle;
    }

    internal bool HasPendingMenuHeaderTitleDraft()
    {
        if (IsMtpSession || IsMix || IsRtc || !HasMenu) return false;
        if (IsFixed)
            return ActiveMbc5Layout.GetContent(0) is { } m &&
                   ActiveMbc5AppliedLayout?.GetContent(0) is { } orig &&
                   !ReferenceEquals(m, orig) &&
                   mbc5TitleEditSources.TryGetValue(m, out var src) &&
                   ReferenceEquals(src, orig);
        if (IsGb)
            return gbcFreeMenuDraft.HasValue
                ? GetRomHeaderTitleDraft(gbcFreeMenuDraftTitleKey) is not null
                : currentScanResult is { IsBeggarMaxGbcMode: true } s && GetGbcFreeMenuTitleDraft(s) is not null;
        return gbaDraftMenu is null && currentScanResult is { IsBeggarMaxGbcMode: false } gbaScan &&
               GetInstalledGbaMenuTitleDraft(gbaScan) is not null;
    }

    internal string? GetCurrentMenuHeaderTitleDisplay()
    {
        if (!HasMenu || IsMtpSession || IsMix || IsRtc) return null;
        if (IsFixed)
            return ActiveMbc5Layout.GetContent(0)?.Title;
        if (IsGb)
        {
            if (gbcFreeMenuDraft.HasValue)
                return GetRomHeaderTitleDraft(gbcFreeMenuDraftTitleKey) ?? "MORI MENU EX";
            return currentScanResult is { IsBeggarMaxGbcMode: true } s
                ? GetGbcFreeMenuTitleDraft(s) ?? s.GameBoyMenuHeaderTitle ?? ""
                : null;
        }
        if (gbaDraftMenu is not null)
            return WaterCartScanner.DecodeGbaHeaderTitle(gbaDraftMenu);
        return currentScanResult is { } gbaScan
            ? GetInstalledGbaMenuTitleDraft(gbaScan) ?? gbaScan.Games.FirstOrDefault(g => g.IsMenu)?.Title ?? ""
            : null;
    }

    internal bool CanEditMenuHeaderTitle(out int maxLength, out string currentTitle, out string reason)
    {
        maxLength = 0;
        currentTitle = string.Empty;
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
        if (IsMix || IsRtc || IsSingle || IsVfhramWorkspace() || Profile == BurnProfileMode.WaterLinkChdr || !HasMenu)
        {
            reason = T("client", "desk_menu_title_unsupported",
                "Menu ROM header title editing is not available for the current mode.");
            return false;
        }
        if (IsFixed)
        {
            var fixedMenu = ActiveMbc5Layout.GetContent(0);
            if (fixedMenu is null || !GameBoyRomHeaderService.HasNintendoLogo(fixedMenu.Data.Span))
            {
                reason = ShellText("此菜单没有标准 GB/GBC ROM 头。",
                    "This menu has no standard GB/GBC ROM header.");
                return false;
            }
            maxLength = GameBoyRomHeaderService.GetFixedSlotWritableTitleLength(fixedMenu.Data.Span);
            currentTitle = fixedMenu.Title;
            reason = string.Empty;
            return true;
        }
        if (IsGb)
        {
            if (gbcFreeMenuDraft.HasValue)
            {
                maxLength = 16;
                currentTitle = GetRomHeaderTitleDraft(gbcFreeMenuDraftTitleKey) ?? "MORI MENU EX";
                reason = string.Empty;
                return true;
            }
            if (currentScanResult is { IsBeggarMaxGbcMode: true, IsNorProbeOnly: false } gbScan)
            {
                if (gbScan.IsWriteProtected)
                {
                    reason = ShellText("当前卡带处于写保护状态。", "The current cartridge is write-protected.");
                    return false;
                }
                maxLength = Math.Clamp(gbScan.GameBoyMenuTitleCapacity, 11, 16);
                currentTitle = GetGbcFreeMenuTitleDraft(gbScan) ?? gbScan.GameBoyMenuHeaderTitle ?? "";
                reason = string.Empty;
                return true;
            }
            reason = T("client", "desk_menu_title_unsupported",
                "Menu ROM header title editing is not available for the current mode.");
            return false;
        }
        maxLength = GbaRomHeaderTitle.Capacity;
        if (gbaDraftMenu is not null)
        {
            currentTitle = WaterCartScanner.DecodeGbaHeaderTitle(gbaDraftMenu);
            reason = string.Empty;
            return true;
        }
        if (currentScanResult is { IsBeggarMaxGbcMode: false, IsNorProbeOnly: false, MenuConfig.IsDetected: true } gbaScan)
        {
            if (gbaScan.IsWriteProtected)
            {
                reason = ShellText("当前卡带处于写保护状态。", "The current cartridge is write-protected.");
                return false;
            }
            currentTitle = GetInstalledGbaMenuTitleDraft(gbaScan) ?? gbaScan.Games.FirstOrDefault(g => g.IsMenu)?.Title ?? "";
            reason = string.Empty;
            return true;
        }
        reason = T("client", "desk_menu_title_unsupported",
            "Menu ROM header title editing is not available for the current mode.");
        return false;
    }

    internal void EditMenuHeaderTitle(string newTitle)
    {
        if (!CanEditMenuHeaderTitle(out int maxLength, out _, out string reason))
            throw new InvalidOperationException(reason);
        string trimmed = (newTitle ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new InvalidDataException(ShellText("标题不能为空。", "Enter a title."));
        ValidateHeaderTitle(trimmed, maxLength);
        string upper = trimmed.ToUpperInvariant();

        if (IsFixed)
        {
            var menu = ActiveMbc5Layout.GetContent(0)!;
            var renamed = menu.WithRomTitle(upper);
            if (!ActiveMbc5Layout.TrySet(0, renamed, out var error))
                throw new InvalidDataException(Mbc5ErrorMessage(error));
            if (ActiveMbc5AppliedLayout?.GetContent(0) is { } original &&
                (ReferenceEquals(menu, original) || (mbc5TitleEditSources.TryGetValue(menu, out var prior) && ReferenceEquals(prior, original))))
                mbc5TitleEditSources.Add(renamed, original);
            RememberRenamedFixedMenuIfStandard(renamed);
        }
        else if (IsGb)
        {
            object targetKey = gbcFreeMenuDraft.HasValue
                ? (gbcFreeMenuDraftTitleKey ??= new object())
                : currentScanResult!;
            romHeaderTitleDrafts.Remove(targetKey);
            romHeaderTitleDrafts.Add(targetKey, upper);
        }
        else if (gbaDraftMenu is not null)
        {
            GbaRomHeaderTitle.Write(gbaDraftMenu, upper);
        }
        else
        {
            romHeaderTitleDrafts.Remove(currentScanResult!);
            romHeaderTitleDrafts.Add(currentScanResult!, upper);
        }
        changed = true;
        AppendLog(ShellText($"菜单 ROM 头标题待写入：{upper}", $"Pending menu ROM header title: {upper}"));
    }

    // ── M16: GBC 英文标题 16 字符 ASCII 归一化 ──────────────────────────

    internal bool UsesGbcEnglishMenuTitleNormalization =>
        !IsMtpSession && IsGbcFreeWorkspace() && HasMenu &&
        GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.English;

    internal static string NormalizeWorkspaceMenuTitle(string editedTitle, string originalTitle, bool useGbcEnglishTitle)
    {
        if (!useGbcEnglishTitle)
            return string.IsNullOrWhiteSpace(editedTitle) ? originalTitle : WaterMenuConfigCodec.NormalizeTitle(editedTitle);

        string source = string.IsNullOrWhiteSpace(editedTitle) ? originalTitle : editedTitle;
        var normalized = new StringBuilder(16);
        foreach (char ch in source.Trim())
        {
            if (normalized.Length >= 16) break;
            normalized.Append(ch is >= ' ' and <= '~' ? ch : '?');
        }
        string result = normalized.ToString().TrimEnd();
        return string.IsNullOrWhiteSpace(result) ? originalTitle : result;
    }

    // ── M17 / M18: 卡内封面 PNG 导出、单项撤销、原位提交封面/标题 ────────

    internal byte[]? ExportInstalledCoverPng(int index)
    {
        if (IsGb || IsMix || IsSingle || index < 0 || index >= workspaceRows.Count) return null;
        var row = workspaceRows[index];
        if (row.PendingItem is not null || row.CartEntry?.MenuItem is not { } item) return null;
        if (currentScanResult?.GbaMenuFirstScreenPreview is not { IsDetected: true } preview) return null;
        if ((item.CoverFlags & 1) == 0) return null;
        using var bmp = DecodeGbaMenuCover(preview, item, BuildGbaPreviewCoverPalette(preview));
        return bmp?.EncodePng();
    }

    internal bool HasOriginalInstalledCartCover(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return false;
        var row = workspaceRows[index];
        return row.PendingItem is null &&
               row.CartEntry?.MenuItem is { } mi &&
               (mi.CoverFlags & 1) != 0;
    }

    internal string? GetInstalledMenuTitle(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return null;
        return workspaceRows[index].CartEntry?.MenuItem?.Title;
    }

    internal static byte[] EncodeCoverPngFromFile(string imagePath)
    {
        using var source = new Bitmap(imagePath);
        using var fitted = GbaMenuCoverPackBuilder.FitCover(source);
        return fitted.EncodePng();
    }

    internal IReadOnlyList<CoverCommitEntry> BuildPendingCoverAndTitleCommitEntries()
    {
        var list = new List<CoverCommitEntry>(workspaceRows.Count);
        for (int i = 0; i < workspaceRows.Count; i++)
        {
            var row = workspaceRows[i];
            if (row.PendingItem is not null || row.CartEntry?.MenuItem is not { } mi)
                continue;
            bool coverCleared = row.CoverClearedOverride;
            string? coverPath = coverCleared || string.IsNullOrWhiteSpace(row.CoverPathOverride)
                ? null
                : row.CoverPathOverride;
            bool coverChanged = coverCleared || coverPath is not null;
            string editedTitle = string.IsNullOrWhiteSpace(row.DisplayTitleOverride)
                ? mi.Title
                : row.DisplayTitleOverride.Trim();
            bool titleChanged = !string.IsNullOrWhiteSpace(row.DisplayTitleOverride) &&
                                !string.Equals(editedTitle, mi.Title, StringComparison.Ordinal);
            list.Add(new CoverCommitEntry(i, editedTitle, coverPath, coverCleared, coverChanged, titleChanged));
        }
        return list;
    }

    internal byte[]? ExportCoverPng(int index)
    {
        if (IsGb || IsMix || IsSingle || index < 0 || index >= workspaceRows.Count) return null;
        var row = workspaceRows[index];
        if (row.CoverClearedOverride || row.PendingItem?.CoverCleared == true) return null;
        string? path = GetCurrentCoverFilePath(index);
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            return EncodeCoverPngFromFile(path);
        return ExportInstalledCoverPng(index);
    }

    internal void RevertCover(int index)
    {
        if (index < 0 || index >= workspaceRows.Count)
            throw new InvalidOperationException(T("client", "desk_select_game_first", "Select a game first."));
        var row = workspaceRows[index];
        if (IsMtpSession && row is { PendingItem: null, CartEntry: { } mtpEntry })
        {
            mtpCoverPaths.Remove(mtpEntry);
            RecalculateChangedState();
            return;
        }
        if (row.PendingItem is { } pending)
        {
            pending.CoverPath = null;
            pending.CoverCleared = false;
        }
        else
        {
            row.CoverPathOverride = null;
            row.CoverClearedOverride = false;
        }
        RecalculateChangedState();
    }

    internal bool CanCommitCoversInPlace(out string reason)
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
        if (IsGb || IsFixed || IsMix || IsSingle || IsVfhramWorkspace() || Profile == BurnProfileMode.WaterLinkChdr)
        {
            reason = T("client", "desk_cover_gba_multicart_only", "Covers are available for GBA multicart games.");
            return false;
        }
        if (gbaDraftMenu is not null || gbaMenuRemoved || HasPendingGbaWorkspaceClear() ||
            removedGbaGames.Count > 0 || gbaDeletedMappingOnly ||
            workspaceRows.Any(r => r.IsPending))
        {
            reason = ShellText("当前工作区存在待写入菜单或游戏变更，请先使用“开始烧录”统一提交，或撤销后再原位写入封面。",
                "Pending menu or game changes exist in the workspace. Use Start Burn to commit them, or clear drafts before writing covers in place.");
            return false;
        }
        if (!EnsureSelectedPortHasActiveScan(out reason) || !EnsureCurrentScanIsWritable(out reason))
            return false;
        if (currentScanResult is not
            {
                IsNorProbeOnly: false,
                IsWriteProtected: false,
                MenuConfig.IsDetected: true,
                GbaMenuFirstScreenPreview.IsDetected: true,
            } scan)
        {
            reason = T("client", "desk_cover_menu_required",
                "The current menu does not support covers. Choose NS or NS Lite menu first.");
            return false;
        }
        if (workspaceRows.Count != scan.MenuConfig.Items.Count ||
            workspaceRows.Where((r, i) => r.CartEntry?.MenuItem is not { } mi || mi.Index != i || scan.MenuConfig.Items[i].Index != i).Any())
        {
            reason = ShellText("列表顺序或条目与卡内目录不一致，请使用“开始烧录”提交。",
                "Workspace list order differs from the cartridge directory. Use Start Burn to commit changes.");
            return false;
        }
        reason = string.Empty;
        return true;
    }

    internal void CommitCoversAndTitlesInPlace(IReadOnlyList<CoverCommitEntry> edits, CancellationToken token)
    {
        if (!CanCommitCoversInPlace(out string blocked))
            throw new InvalidOperationException(blocked);
        var scan = currentScanResult!;
        var originalItems = scan.MenuConfig.Items;
        var visibleItems = originalItems.Select(WaterMenuConfigCodec.Clone).ToList();
        var editByRow = edits.ToDictionary(e => e.RowIndex);
        bool anyCoverChanged = edits.Any(e => e.CoverChanged);
        bool anyTitleChanged = edits.Any(e => e.TitleChanged);
        if (!anyCoverChanged && !anyTitleChanged) return;

        foreach (var edit in edits.Where(e => e.TitleChanged))
        {
            if (edit.RowIndex < 0 || edit.RowIndex >= visibleItems.Count) continue;
            string norm = NormalizeWorkspaceMenuTitle(edit.Title, visibleItems[edit.RowIndex].Title, false);
            visibleItems[edit.RowIndex].Title = norm;
            visibleItems[edit.RowIndex].TitleLength = checked((byte)norm.Length);
        }

        List<MenuItemConfigInfo> finalItems;
        byte[]? packData;
        var stagedCovers = new List<Bitmap?>(visibleItems.Count);
        var changedFlags = new List<bool>(visibleItems.Count);
        try
        {
            var gameCodesByBucket = new Dictionary<int, string>();
            foreach (var game in scan.Games.Where(g => !g.IsMenu && !string.IsNullOrWhiteSpace(g.GameCode)))
                gameCodesByBucket.TryAdd(game.StartBucket, game.GameCode);

            for (int i = 0; i < visibleItems.Count; i++)
            {
                if (editByRow.TryGetValue(i, out var e) && e.CoverChanged)
                {
                    changedFlags.Add(true);
                    if (e.CoverCleared || string.IsNullOrWhiteSpace(e.CoverPath))
                    {
                        stagedCovers.Add(null);
                    }
                    else
                    {
                        using var src = new Bitmap(e.CoverPath);
                        stagedCovers.Add(GbaMenuCoverPackBuilder.FitCover(src));
                    }
                }
                else
                {
                    changedFlags.Add(false);
                    stagedCovers.Add(null);
                }
            }

            (finalItems, packData) = PrepareGbaCoverEdits(scan, visibleItems, stagedCovers, changedFlags, gameCodesByBucket);
        }
        finally
        {
            foreach (var bmp in stagedCovers) bmp?.Dispose();
        }

        string portName = RequirePort();
        var programmerKind = GetRequiredSelectedProgrammerKind();
        token.ThrowIfCancellationRequested();

        (byte[] MenuArea, List<MenuItemConfigInfo> Items) written;
        try
        {
            written = UpdateGbaMenuCoversOnDevice(portName, programmerKind, scan, finalItems, packData);
        }
        catch
        {
            InvalidateAfterFailedWrite();
            throw;
        }

        var refreshedPreview = GbaMenuFirstScreenPreviewCodec.Decode(written.MenuArea, written.Items);
        scan.MenuConfig.Items = written.Items;
        foreach (var entry in scan.Entries.Where(entry => entry.MenuItem is not null))
            entry.MenuItem = scan.MenuConfig.Items.FirstOrDefault(item => item.Index == entry.MenuItem!.Index);
        scan.GbaMenuFirstScreenPreview = refreshedPreview;
        for (int i = 0; i < workspaceRows.Count; i++)
        {
            if (!editByRow.TryGetValue(i, out var e)) continue;
            if (e.CoverChanged)
            {
                workspaceRows[i].CoverPathOverride = null;
                workspaceRows[i].CoverClearedOverride = false;
            }
            if (e.TitleChanged)
                workspaceRows[i].DisplayTitleOverride = string.Empty;
        }
        RecalculateChangedState();
        AppendLog(T("log", "update_menu_covers_done", "Menu covers saved successfully."));
    }

    // ── M19: 字体批量导入与同名覆盖确认 ─────────────────────────────────

    private void ValidateGbcFontFile(string sourcePath, string ext)
    {
        if (ext == ".bdf")
        {
            string head = File.ReadAllText(sourcePath, Encoding.UTF8);
            if (!head.Contains("STARTFONT", StringComparison.OrdinalIgnoreCase) ||
                (!head.Contains("ENDFONT", StringComparison.OrdinalIgnoreCase) &&
                 !head.Contains("CHARS", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(T("resources", "ttf_required", "Choose a valid .ttf / .otf / .bdf font file."));
            return;
        }
        if (!SessionGraphics.RequireBackend().CanOpenFontFile(sourcePath))
            throw new InvalidDataException(T("resources", "ttf_required", "Choose a valid .ttf / .otf / .bdf font file."));
    }

    internal async Task<FontImportBatchResult> ImportGbcFontsAsync(
        IReadOnlyList<string> sourcePaths,
        Func<string, Task<bool>> confirmOverwriteAsync,
        string? targetDirectoryOverride = null)
    {
        var imported = new List<string>();
        var importedSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failed = new List<(string FileName, string Reason)>();
        int skipped = 0;
        string directory = string.IsNullOrWhiteSpace(targetDirectoryOverride)
            ? GbcFontService.GetBuiltInFontsDirectory()
            : targetDirectoryOverride;
        Directory.CreateDirectory(directory);
        string? lastTarget = null;

        foreach (string source in sourcePaths)
        {
            string name = Path.GetFileName(source);
            try
            {
                string ext = Path.GetExtension(name).ToLowerInvariant();
                if (ext is not (".ttf" or ".otf" or ".bdf"))
                    throw new InvalidDataException(T("resources", "ttf_required", "Choose a valid .ttf / .otf / .bdf font file."));
                if (!File.Exists(source))
                    throw new FileNotFoundException(null, source);
                ValidateGbcFontFile(source, ext);
                string target = Path.Combine(directory, name);
                if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    bool exists = File.Exists(target);
                    if (exists && !await confirmOverwriteAsync(name))
                    {
                        skipped++;
                        continue;
                    }
                    string temp = Path.Combine(directory, Path.GetRandomFileName());
                    try
                    {
                        using (var input = File.OpenRead(source))
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            await input.CopyToAsync(output);
                        }
                        File.Move(temp, target, overwrite: exists);
                    }
                    finally
                    {
                        if (File.Exists(temp)) File.Delete(temp);
                    }
                }

                if (importedSeen.Add(name))
                {
                    imported.Add(name);
                    lastTarget = target;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                skipped++;
                failed.Add((name, ex.Message));
                AppendLog(Tf("resources", "import_failed", "Could not import {0}. {1}", name, ex.Message));
            }
        }

        if (imported.Count == 1 && lastTarget is not null)
        {
            string selected = string.IsNullOrWhiteSpace(targetDirectoryOverride) ? imported[0] : lastTarget;
            FontPath = selected;
            ClientAppConfigService.SaveGbcFontName(selected);
        }

        string result = Tf("resources", "import_result", "GBC fonts ready: {0}. Skipped: {1}.", imported.Count, skipped);
        AppendLog(result);
        return new FontImportBatchResult(imported, skipped, failed);
    }

    internal FontImportBatchResult ImportGbcFonts(
        IReadOnlyList<string> sourcePaths,
        Func<string, bool> confirmOverwrite,
        string? targetDirectoryOverride = null) =>
        ImportGbcFontsAsync(sourcePaths, n => Task.FromResult(confirmOverwrite(n)), targetDirectoryOverride)
            .GetAwaiter().GetResult();

    internal IReadOnlyList<(string FileName, string DisplayName, string FullPath)> ListAvailableGbcFonts()
    {
        var list = new List<(string FileName, string DisplayName, string FullPath)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var opt in GbcFontService.GetBuiltInFontOptions())
            {
                if (seen.Add(opt.FullPath))
                    list.Add((opt.FileName, opt.DisplayName, opt.FullPath));
            }
        }
        catch { }
        try
        {
            string dir = GbcFontService.GetBuiltInFontsDirectory();
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext is not (".ttf" or ".otf" or ".bdf")) continue;
                    string full = Path.GetFullPath(file);
                    if (seen.Add(full))
                        list.Add((Path.GetFileName(full), Path.GetFileNameWithoutExtension(full), full));
                }
            }
        }
        catch { }
        return list;
    }

    // ── M20: GBC 预览语言/字体联动（保留标题草稿） ───────────────────────

    internal void SetGbcPreviewLanguage(int choiceIndex)
    {
        if (!CanHaveMenu || !IsGb || IsFixed)
            throw new InvalidOperationException(ShellText("请先选择 GBC 合卡卡型。", "Select a GBC multicart profile."));
        string? keptTitle = ResolveEffectiveGbcMenuHeaderTitle(currentScanResult);
        bool hadDraftTitle = gbcFreeMenuDraft.HasValue
            ? GetRomHeaderTitleDraft(gbcFreeMenuDraftTitleKey) is not null
            : currentScanResult is { IsBeggarMaxGbcMode: true } s && GetGbcFreeMenuTitleDraft(s) is not null;
        gbcFreeMenuDraft = choiceIndex == 0 ? GbcMenuLanguageMode.English : GbcMenuLanguageMode.Chinese;
        SetGbcMenuLanguagePreference(gbcFreeMenuDraft.Value, persist: true);
        gbcFreeMenuDraftTitleKey ??= new object();
        if (hadDraftTitle && keptTitle is not null)
        {
            romHeaderTitleDrafts.Remove(gbcFreeMenuDraftTitleKey);
            romHeaderTitleDrafts.Add(gbcFreeMenuDraftTitleKey, keptTitle);
        }
        gbcFreeMenuHidden = false;
        RecalculateChangedState();
    }

    internal void SetGbcPreviewFont(string fullPath, string configName)
    {
        FontPath = fullPath;
        ClientAppConfigService.SaveGbcFontName(configName);
        if (IsGb && HasMenu && !IsFixed && GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.Chinese)
        {
            gbcFontPreviewChanged = true;
            RecalculateChangedState();
        }
    }

    // ── M21: 待写入菜单预览状态标注 ─────────────────────────────────────

    internal MenuPreviewBadgeInfo DescribeMenuPreviewState()
    {
        if (!HasMenu)
        {
            string hint = (IsSingle || !CanHaveMenu)
                ? T("ui", "single_card_preview_hint", "This is a single-game cartridge")
                : T("client", "desk_preview_hint", "Menu preview");
            return new MenuPreviewBadgeInfo(
                ShowBadge: false,
                IsPendingMenu: false,
                IsPendingWorkspace: Changed,
                MenuDisplayName: string.Empty,
                BadgeText: string.Empty,
                DetailText: hint);
        }

        string name = MenuName;
        bool isPendingMenu = gbaDraftMenu is not null || gbcFreeMenuDraft.HasValue ||
                             gbcFontPreviewChanged ||
                             (IsFixed && ActiveMbc5Layout.GetContent(0) is not null &&
                              !ReferenceEquals(ActiveMbc5Layout.GetContent(0), mbc5ScannedSaveLayout?.GetContent(0))) ||
                             HasPendingMenuHeaderTitleDraft();
        if (isPendingMenu)
        {
            return new MenuPreviewBadgeInfo(
                ShowBadge: true,
                IsPendingMenu: true,
                IsPendingWorkspace: true,
                MenuDisplayName: name,
                BadgeText: T("client", "desk_preview_badge_pending_menu", "Pending menu"),
                DetailText: Tf("client", "desk_preview_detail_pending_menu",
                    "Selected menu: {0} (not written yet)", name));
        }
        if (Changed)
        {
            return new MenuPreviewBadgeInfo(
                ShowBadge: true,
                IsPendingMenu: false,
                IsPendingWorkspace: true,
                MenuDisplayName: name,
                BadgeText: T("client", "desk_preview_badge_draft", "Draft"),
                DetailText: T("client", "desk_preview_pending", "Pending preview · Click to enlarge"));
        }
        return new MenuPreviewBadgeInfo(
            ShowBadge: false,
            IsPendingMenu: false,
            IsPendingWorkspace: false,
            MenuDisplayName: name,
            BadgeText: T("client", "desk_preview_badge_cart", "On cart"),
            DetailText: T("client", "desk_preview_installed", "Installed preview · Click to enlarge"));
    }
}
