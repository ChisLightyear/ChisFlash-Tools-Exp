using ChisFlash.Preview;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>SuperChis 128 MiB（块 0 SuperFW 固件 + 31 块追加 TOC 游戏目录 + FRAM）工作区行为积木。</summary>
    internal sealed class SuperChisWorkspaceMode(Form1 session) : RowListWorkspaceModeBase(session)
    {
        public override bool SupportsConfigurationErase => s.HasVerifiedSuperChisHardware;
        public override bool CanChooseMenu => true;
        public override bool CanExportImage => false;
        public override WorkspaceModeKind Kind => WorkspaceModeKind.SuperChis;
        public override bool HasMenu => s.superChisDraftFirmware is not null || s.Scan?.SuperChisFirmware is not null;
        public override string MenuName => s.superChisDraftFirmwareInfo?.ShortSummary ?? s.Scan?.SuperChisFirmware?.ShortSummary ?? string.Empty;
        public override string ImageExtension => "gba";
        public override bool CanReorder => true;

        public override bool HasPendingChanges() => s.HasPendingSuperChisChanges();

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (s.gbaDraftMenu is null)
                s.menuSelection = s.HasScannedGbaMulticart()
                    ? scan.IsSimplifiedNsGbaMenuDetected ? GbaMenuSelection.Simplified :
                      scan.IsUniversalGbaMenuDetected ? GbaMenuSelection.Universal : GbaMenuSelection.Legacy
                    : s.preferredGbaMenuSelection;
            if (s.workspaceRows.Count != 0 && !HasMenu)
                return;
            IEnumerable<WaterCartEntry> installed = s.GetWorkspaceBaseEntries(scan);
            if (s.gbaDraftMenu is not null) installed = installed.Where(e => e.StartBucket != 0);
            s.workspaceRows.InsertRange(0, installed.Select(entry => new WorkspaceListRow { CartEntry = entry }));
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            if (s.CanHaveMenu)
                yield return s.BuildSuperChisMenuRow();
            foreach (var row in s.BuildStandardGameRows())
                yield return row;
        }

        public override WorkspaceCapacitySummary GetCapacitySummary() => s.BuildSuperChisCapacitySummary();

        public override GameOptions GetOptions(int index) =>
            new(false, false, false, false, false, false, false, false, false);

        public override void Edit(int index, string title, GameOptions? options)
        {
            title = title.Trim();
            if (title.Length == 0) throw new InvalidDataException(s.ShellText("标题不能为空。", "Enter a title."));
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            var row = s.workspaceRows[index];
            if (title != s.GetWorkspaceRowDisplayTitle(row))
            {
                if (row.PendingItem is { } pendingSc)
                {
                    pendingSc.DisplayTitle = title;
                    row.DisplayTitleOverride = string.Empty;
                }
                else
                {
                    string? baseTitle = row.CartEntry?.DirectoryTitleOverride ?? row.CartEntry?.Title;
                    row.DisplayTitleOverride = baseTitle is not null && string.Equals(title, baseTitle, StringComparison.Ordinal)
                        ? string.Empty
                        : title;
                }
            }
            s.RecalculateChangedState();
        }

        public override void Remove(int index)
        {
            if (index < 0)
            {
                if (!s.HasSuperChisFirmwareDraft)
                    throw new InvalidOperationException(s.ShellText("没有待移除的固件草稿。", "No pending firmware draft to remove."));
                s.ClearSuperChisDraftFirmware();
                return;
            }
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            s.workspaceRows.RemoveAt(index);
            s.changed = true;
        }

        public override void Clear()
        {
            s.superChisDraftFirmware = null;
            s.superChisDraftFirmwareInfo = null;
            s.superChisDraftFirmwareName = string.Empty;
            s.workspaceRows.Clear();
            s.changed = true;
        }

        public override void ExportImage(string path, CancellationToken token)
        {
            if (!HasContent) throw new InvalidOperationException(s.ShellText("工作区为空。", "Empty workspace."));
            throw new NotSupportedException(s.ShellText(
                "SuperChis 采用 128 MiB 多块 NOR + SuperFW 结构，暂不支持导出单文件合卡镜像；请分别导出固件、游戏 ROM 或 FRAM 存档。",
                "SuperChis uses a 128 MiB multi-block NOR + SuperFW layout and does not support single-file multicart image export. Export firmware, game ROMs, or FRAM saves individually."));
        }

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage) =>
            s.TryValidateSuperChisWorkspaceForBurn(out errorMessage);

        public override string DescribeWrite() => s.DescribeSuperChisWrite();

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame) =>
            s.DescribeSuperChisWrite();

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame) =>
            s.BurnSuperChis(token);

        public override byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size)
        {
            token.ThrowIfCancellationRequested();
            if (index == -1) return s.ExportSuperChisFirmware(token);
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            var row = s.workspaceRows[index];
            if (row.PendingItem is not null)
                return base.ReadGame(index, token, prepare, size);
            if (row.CartEntry is { } scEntry)
                return s.ExportSuperChisGameRom(scEntry, size, token);
            throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
        }

        public override IReadOnlyList<SaveExportLengthChoice> GetExportSaveLengthChoices(int index) =>
        [
            new(s.Tf("dialog", "export_save_size_auto", "Auto ({0})", FormatKiBSize(SuperChisLayout.FramCapacityBytes)), null),
            new(FormatKiBSize(0x8000), 0x8000),
            new(FormatKiBSize(0x10000), 0x10000),
            new(FormatKiBSize(0x20000), 0x20000),
        ];

        public override byte[] ExportSave(int index, int? requestedBytes, CancellationToken token) =>
            s.HasEmbeddedDCardSave(index)
                ? s.workspaceRows[index].PendingItem!.EmbeddedDCardSave!
                : s.ExportSuperChisFram(requestedBytes, token);

        public override void ImportSave(int index, string path, CancellationToken token) =>
            s.ImportSuperChisFram(path, token);

        public override void ClearSave(int index) =>
            s.ClearSuperChisFram(default);

        public override byte[]? BuildPreviewPng(int selectedIndex) => null;

        public override bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame) =>
            preferSelectedGame && selectedIndex >= 0 && selectedIndex < s.workspaceRows.Count &&
            s.workspaceRows[selectedIndex].PendingItem is not null;

        public override PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!preferSelectedGame || selectedIndex < 0 || selectedIndex >= s.workspaceRows.Count ||
                s.workspaceRows[selectedIndex].PendingItem is null)
            {
                throw new NotSupportedException(s.ShellText(
                    "SuperChis 暂不支持合卡菜单预览；请选择待写入的本地 GBA ROM 进行单游戏预览。",
                    "SuperChis does not support multicart menu preview; select a pending local GBA ROM to preview it."));
            }
            return base.BuildPreviewCartridgeImage(selectedIndex, preferSelectedGame: true, token);
        }
    }
}
