using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>直连 CHDR 只提交目录，游戏和菜单文件由 MTP 管理。</summary>
    internal sealed class ChdrWorkspaceMode(Form1 session) : GbaMulticartWorkspaceMode(session)
    {
        public override WorkspaceModeKind Kind => WorkspaceModeKind.Chdr;
        public override bool CanChooseMenu => false;
        public override bool CanImportRom => false;
        public override bool CanBatchMatchCovers => false;
        public override string MenuName => s.Scan?.Directories.ChdrDirectory?.MenuFileName ?? LocalizedText.T("client", "chdr_label", "CHDR v2");

        private static string DirectoryOnly => LocalizedText.T("client", "chdr_directory_only",
            "CHDR supports renaming, reordering and removing existing games. Use MTP for ROM or menu changes.");

        public override bool CanDropToRow(GameRow? row, out string? rejectReason)
        {
            rejectReason = DirectoryOnly;
            return false;
        }

        public override int ImportSources(IReadOnlyList<ArchiveRomSource> filteredSources, int? replace,
            IReadOnlyDictionary<string, string>? stableSourceKeys, List<string> addedNames,
            Action<string, Exception> recordFailure) => throw new NotSupportedException(DirectoryOnly);

        public override void ChooseMenu(int selection, string? file) => throw new NotSupportedException(DirectoryOnly);

        public override void Remove(int index)
        {
            if ((uint)index >= (uint)GameCount) throw new InvalidOperationException(DirectoryOnly);
            s.workspaceRows.RemoveAt(index);
            s.RecalculateChangedState();
        }

        public override void Clear()
        {
            s.workspaceRows.Clear();
            s.RecalculateChangedState();
        }

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            return true;
        }

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame)
        {
            s.BuildChdrDirectoryDraft(scan);
            string detail = headerPrefix + LocalizedText.T("client", "chdr_confirm",
                "Commit the CHDR directory changes. Removed entries will disappear from the menu. ROM data and save slots are retained.");
            return NormalizeDialogText(detail + s.ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。",
                $"\n{GameCount} games in the workspace. Apply changes to this cartridge?"));
        }

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame) => s.BurnChdrDirectory(token);
    }

    internal ChdrDirectory BuildChdrDirectoryDraft(WaterCartScanResult scan)
    {
        if (scan.ChdrDirectory is not { } source || gbaDraftMenu is not null || gbaMenuRemoved ||
            workspaceRows.Any(row => row.PendingItem is not null || row.CartEntry is null))
            throw new NotSupportedException(LocalizedText.T("client", "chdr_directory_only",
                "CHDR supports renaming, reordering and removing existing games. Use MTP for ROM or menu changes."));

        // 草稿与活动目录分离。删除只释放条目，保留 SPI 归属；排序只改显示顺序。
        var draft = new ChdrDirectory
        {
            Seq = source.Seq, NextOrder = source.NextOrder, MenuSize = source.MenuSize,
            MenuFileName = source.MenuFileName, Reserved2Byte0 = source.Reserved2Byte0,
        };
        source.Owners.CopyTo(draft.Owners, 0);
        var orders = workspaceRows.Select(row => source.Entries[row.CartEntry!.EntrySlot].Order).Order().ToArray();
        for (int i = 0; i < workspaceRows.Count; i++)
        {
            var row = workspaceRows[i];
            int slot = row.CartEntry!.EntrySlot;
            draft.Entries[slot] = source.Entries[slot] with { Order = orders[i], Name = GetWorkspaceRowDisplayTitle(row) };
        }
        if (!ChdrDirectoryCodec.IsSane(draft))
            throw new InvalidDataException(LocalizedText.T("client", "chdr_invalid", "Invalid CHDR directory or menu filename."));
        return draft;
    }

    private void BurnChdrDirectory(CancellationToken token)
    {
        var scan = WritableScan();
        var kind = GetRequiredSelectedProgrammerKind();
        string name = RequirePort();
        token.ThrowIfCancellationRequested();
        var draft = BuildChdrDirectoryDraft(scan);
        if (kind != ProgrammerKind.WaterLink)
            throw new NotSupportedException(LocalizedText.T("client", "chdr_write_requires",
                "CHDR writes require WaterLink sector passthrough and 128 KiB NOR sectors."));
        using var protocol = new WaterDeviceProtocol(name, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        using var bus = new WaterChdrNorBus(protocol)
        {
            Geometry = scan.Geometry, EraseSector = TryEraseWaterLinkSectorPassthrough,
        };
        int active = ChdrCartridgeService.CommitDirectory(bus, draft, scan.ChdrActiveCopyIndex);
        WaterCartScanner.ApplyChdrDirectory(scan, draft, active, legacy: false);
        ResetWorkspace();
        LoadInstalled(scan);
    }
}
