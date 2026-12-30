using ChisFlash.Preview;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>GB/GBC 自由合卡（MAX / Legacy Free）及正版 GBC 单卡工作区行为积木。</summary>
    internal class GbcFreeWorkspaceMode(Form1 session) : RowListWorkspaceModeBase(session)
    {
        public override bool SupportsConfigurationErase => CanChooseMenu && !s.IsOfficialCartridgeSession;
        public override bool CanChooseMenu => !s.IsSingle && s.Profile != BurnProfileMode.GbcUnselected;
        public override WorkspaceModeKind Kind => WorkspaceModeKind.GbcFree;
        public override bool HasMenu => s.HasGbcFreeMenu();
        public override string MenuName =>
            s.GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.Chinese ? "MAX · 中文" : "MAX · English";
        public override string ImageExtension => "gbc";
        public override bool CanReorder => !s.IsSingle && !s.IsOfficialGbc;

        public override bool CanDeleteMappingOnly(int index) =>
            !s.IsSingle && !s.IsOfficialGbc && (uint)index < (uint)s.workspaceRows.Count &&
            s.workspaceRows[index] is { PendingItem: null, CartEntry: { CanDelete: true } };

        public override bool HasPendingChanges() => s.HasStandardRowListPendingChanges();

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (s.workspaceRows.Count != 0 && (s.IsSingle || !HasMenu))
                return;
            IEnumerable<WaterCartEntry> installed = s.GetWorkspaceBaseEntries(scan);
            s.workspaceRows.InsertRange(0, installed.Select(entry => new WorkspaceListRow { CartEntry = entry }));
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            if (s.CanHaveMenu)
                yield return s.BuildStandardMenuRow();
            foreach (var row in s.BuildStandardGameRows())
                yield return row;
            if (s.IsSingle && s.workspaceRows.Count == 0 && !s.IsOfficialGbc)
                yield return s.BuildSingleAddablePlaceholderRow("GB");
        }

        public override WorkspaceCapacitySummary GetCapacitySummary()
        {
            long menu = HasMenu ? 0x100000L : 0L;
            long raw = s.workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? GetCartEntryAllocatedSizeBytes(e) : 0L));
            long alloc = menu + s.workspaceRows.Sum(r => (long)s.GetWorkspaceRowAllocatedSizeBytes(r));
            long cap = s.currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes
                : (32L << 20);
            long pendingBytes;
            long? contiguousBytes = null;
            if (s.currentScanResult is { IsBeggarMaxGbcMode: true } && s.GetWorkspaceUsageSummary() is { } maxUsage)
            {
                pendingBytes = Math.Max(0L, maxUsage.Pending);
                contiguousBytes = maxUsage.LargestContiguousFree.HasValue
                    ? Math.Max(0L, maxUsage.LargestContiguousFree.Value)
                    : null;
            }
            else
            {
                pendingBytes = s.workspaceRows
                    .Where(r => r.PendingItem is not null && r.CartEntry is null)
                    .Sum(r => (long)s.GetPendingAllocatedSizeBytes(r.PendingItem!));
            }
            return new(raw, alloc, menu, cap, UsesAlignmentBuckets: HasMenu,
                PendingBytes: pendingBytes, LargestContiguousFreeBytes: contiguousBytes);
        }

        public override void Edit(int index, string title, GameOptions? options) =>
            s.EditStandardWorkspaceRow(index, title, options);

        public override void Remove(int index)
        {
            if (index < 0)
            {
                if (GameCount > 1)
                    throw new InvalidOperationException(s.ShellText("请先移除游戏 2 及以后的游戏。", "Remove games 2 and later first."));
                s.gbcFreeMenuDraft = null;
                s.gbcFreeMenuHidden = true;
                s.gbcFontPreviewChanged = false;
                s.ClearMenuHeaderTitleDrafts();
                s.changed = true;
                return;
            }
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            s.workspaceRows.RemoveAt(index);
            s.changed = true;
        }

        public override void Clear()
        {
            s.workspaceRows.Clear();
            s.mixGames.Clear();
            s.gbaDraftMenu = s.gbcImageData = null;
            s.gbcFreeMenuDraft = null;
            s.gbcFontPreviewChanged = false;
            s.ClearMenuHeaderTitleDrafts();
            s.gbaSingleCartSource = null;
            s.gbcFreeMenuHidden = true;
            s.changed = true;
        }

        public override void ChooseMenu(int selection, string? file)
        {
            if (!s.CanHaveMenu)
                throw new InvalidOperationException(s.ShellText("请先选择合卡卡型。", "Select a multicart profile."));
            s.SetGbcPreviewLanguage(selection);
        }

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage) =>
            s.TryValidateStandardRowListCapacityForBurn(keepCurrentGbaGame, out errorMessage);

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame) =>
            s.BuildStandardRowListBurnConfirmation(scan, headerPrefix, keepCurrentGbaGame);

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame) =>
            s.BurnStandardRowListWorkspace(token, keepCurrentGbaGame);

        public override byte[]? BuildPreviewPng(int selectedIndex) =>
            !HasMenu ? s.PreviewSingleCardCore(selectedIndex) : s.PreviewGameBoyCore();

        public override (IReadOnlyList<PreviewMenuChoice> Items, int SelectedIndex) BuildPreviewMenuChoices() =>
            s.BuildGbcLanguagePreviewMenuChoices();
    }
}
