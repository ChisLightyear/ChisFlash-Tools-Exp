using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>GBA 多合一合卡（1.0G 分桶 / CHM1 碎片管理 / WaterLink / 五路奇美拉 / CHDR / VFHRAM）工作区行为积木。</summary>
    internal sealed class GbaMulticartWorkspaceMode(Form1 session) : RowListWorkspaceModeBase(session)
    {
        public override WorkspaceModeKind Kind => WorkspaceModeKind.GbaMulticart;
        public override bool HasMenu => s.HasGbaListMenu();
        public override string MenuName =>
            s.gbaDraftMenu is not null ? s.gbaDraftMenuName
            : s.currentScanResult?.ChdrDirectory is { } chdr ? chdr.MenuFileName ?? LocalizedText.T("client", "chdr_label", "CHDR v2")
            : s.currentScanResult?.IsSimplifiedNsGbaMenuDetected == true ? "NS Lite"
            : s.currentScanResult?.IsUniversalGbaMenuDetected == true ? ResolveInstalledNsMenuName(s.currentScanResult)
            : "LK";
        public override string ImageExtension => "gba";
        public override bool CanReorder => !s.IsOfficialGba && s.Profile != BurnProfileMode.Vfhram;
        public override bool CanBatchMatchCovers =>
            s.Profile != BurnProfileMode.WaterLinkChdr && s.menuSelection != GbaMenuSelection.Legacy;

        public override bool HasPendingChanges() => s.HasStandardRowListPendingChanges();

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (s.gbaDraftMenu is null)
                s.menuSelection = s.HasScannedGbaMulticart()
                    ? scan.IsSimplifiedNsGbaMenuDetected ? GbaMenuSelection.Simplified :
                      scan.IsUniversalGbaMenuDetected ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy
                    : s.preferredGbaMenuSelection;
            if (s.workspaceRows.Count != 0 && !HasMenu && !s.IsVfhramWorkspace())
                return;
            IEnumerable<WaterCartEntry> installed = s.GetWorkspaceBaseEntries(scan);
            if (s.gbaDraftMenu is not null) installed = installed.Where(e => e.StartBucket != 0);
            s.workspaceRows.InsertRange(0, installed.Select(entry => new WorkspaceListRow { CartEntry = entry }));
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            if (s.CanHaveMenu)
                yield return s.BuildStandardMenuRow();
            foreach (var row in s.BuildStandardGameRows())
                yield return row;
            if (!HasMenu && s.workspaceRows.Count == 1)
            {
                string disabledHint = s.ShellText("添加菜单后可加入游戏 2", "Add a menu to enable game 2");
                yield return new(1, s.ShellText("不可用", "Unavailable"), "GBA", disabledHint,
                    "", 0, "", "", "", false, true, true, DetailTooltip: disabledHint);
            }
        }

        public override WorkspaceCapacitySummary GetCapacitySummary()
        {
            long menu = HasMenu ? WaterCartScanner.BucketSizeBytes : 0L;
            long raw = s.workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? KnownGbaSourceLength(e) : 0L));
            long alloc = menu + s.workspaceRows.Sum(r => (long)s.GetWorkspaceRowAllocatedSizeBytes(r));
            long cap = s.currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes
                : ((long)s.CapacityMiB << 20);
            long pendingBytes;
            long? contiguousBytes = null;
            if (s.currentScanResult is { Geometry.DeviceSizeBytes: > 0 } && s.GetWorkspaceUsageSummary() is { } gbaUsage)
            {
                pendingBytes = Math.Max(0L, (long)gbaUsage.Pending * WaterCartScanner.BucketSizeBytes);
                contiguousBytes = gbaUsage.LargestContiguousFree.HasValue
                    ? Math.Max(0L, (long)gbaUsage.LargestContiguousFree.Value * WaterCartScanner.BucketSizeBytes)
                    : null;
            }
            else
            {
                pendingBytes = s.workspaceRows
                    .Where(r => r.PendingItem is not null && r.CartEntry is null)
                    .Sum(r => (long)s.GetPendingAllocatedSizeBytes(r.PendingItem!));
            }
            var saveUsage = s.GetWorkspaceSaveUsageSummary();
            return new(raw, alloc, menu, cap, UsesAlignmentBuckets: HasMenu,
                PendingBytes: pendingBytes,
                LargestContiguousFreeBytes: contiguousBytes,
                SaveSlotsUsed: saveUsage?.Used,
                SaveSlotsTotal: saveUsage?.Total,
                SaveSlotsFree: saveUsage?.Free);
        }

        public override void ApplySortedIndices(int[] orderedOldIndices)
        {
            bool movedWaterLinkSaveRow = UsesWaterLinkTargetMode(s.Profile) &&
                s.currentScanResult is not null &&
                orderedOldIndices.Where((oldIdx, newIdx) =>
                    oldIdx != newIdx &&
                    s.workspaceRows[oldIdx] is { PendingItem: null, CartEntry: { EntrySlot: >= 0 } wlEntry } &&
                    s.currentScanResult.WaterLinkSaveDataByEntrySlot.GetValueOrDefault(wlEntry.EntrySlot)).Any();

            base.ApplySortedIndices(orderedOldIndices);

            if (movedWaterLinkSaveRow)
            {
                s.AppendLog(s.T("client", "log_sorted_wl_save_note",
                    "Note: WaterLink SPI saves are bound to list slot numbers; back up existing saves before burning if reordered."));
            }
        }

        public override bool CanDeleteMappingOnly(int index) =>
            !s.IsOfficialGba &&
            index >= 0 && index < s.workspaceRows.Count &&
            s.workspaceRows[index] is { PendingItem: null, CartEntry: { CanDelete: true } };

        public override void Edit(int index, string title, GameOptions? options) =>
            s.EditStandardWorkspaceRow(index, title, options);

        public override void Remove(int index) =>
            s.RemoveStandardGbaWorkspaceRow(index);

        public override void Clear() =>
            s.ClearStandardGbaWorkspace();

        public override void ChooseMenu(int selection, string? file) =>
            s.ChooseStandardGbaMenu(selection, file, isMtp: false);

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage) =>
            s.TryValidateStandardRowListCapacityForBurn(keepCurrentGbaGame, out errorMessage);

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame) =>
            s.BuildStandardRowListBurnConfirmation(scan, headerPrefix, keepCurrentGbaGame);

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame) =>
            s.BurnStandardRowListWorkspace(token, keepCurrentGbaGame);

        public override byte[]? BuildPreviewPng(int selectedIndex) =>
            !HasMenu ? s.PreviewSingleCardCore(selectedIndex) : s.PreviewGbaMenuCore(selectedIndex);
    }
}
