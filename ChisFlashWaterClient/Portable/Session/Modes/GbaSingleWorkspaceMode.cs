namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>GBA 单游戏烧录卡（1.0V / 1.1 / 1.2 / 32M 单卡）及正版 GBA 只读单卡工作区行为积木。</summary>
    internal sealed class GbaSingleWorkspaceMode(Form1 session) : RowListWorkspaceModeBase(session)
    {
        public override WorkspaceModeKind Kind => WorkspaceModeKind.GbaSingle;
        public override string ImageExtension => "gba";

        public override bool HasPendingChanges() => s.HasStandardRowListPendingChanges();

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (s.gbaDraftMenu is null)
                s.menuSelection = s.HasScannedGbaMulticart()
                    ? scan.IsSimplifiedNsGbaMenuDetected ? GbaMenuSelection.Simplified :
                      scan.IsUniversalGbaMenuDetected ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy
                    : s.preferredGbaMenuSelection;
            if (s.workspaceRows.Count != 0)
                return;
            if (s.GetHeadAreaGame() is { } game)
                s.workspaceRows.Add(new() { CartEntry = game });
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            foreach (var row in s.BuildStandardGameRows())
                yield return row;
            if (s.workspaceRows.Count == 0 && !s.IsOfficialGba)
                yield return s.BuildSingleAddablePlaceholderRow("GBA");
        }

        public override WorkspaceCapacitySummary GetCapacitySummary()
        {
            long raw = s.workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? KnownGbaSourceLength(e) : 0L));
            long pending = s.workspaceRows.Where(r => r.PendingItem is not null).Sum(r => r.PendingItem!.FileSizeBytes);
            long cap = s.currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes
                : (32L << 20);
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false, PendingBytes: pending);
        }

        public override void Edit(int index, string title, GameOptions? options) =>
            s.EditStandardWorkspaceRow(index, title, options);

        public override void Remove(int index) =>
            s.RemoveStandardGbaWorkspaceRow(index);

        public override void Clear() =>
            s.ClearStandardGbaWorkspace();

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage) =>
            s.TryValidateStandardRowListCapacityForBurn(keepCurrentGbaGame, out errorMessage);

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame) =>
            s.BuildStandardRowListBurnConfirmation(scan, headerPrefix, keepCurrentGbaGame);

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame) =>
            s.BurnStandardRowListWorkspace(token, keepCurrentGbaGame);

        public override byte[]? BuildPreviewPng(int selectedIndex) =>
            s.PreviewSingleCardCore(selectedIndex);
    }
}
