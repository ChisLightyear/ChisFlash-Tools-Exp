namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>水线奇美拉 USB MTP 文件对象会话工作区行为积木。</summary>
    internal sealed class MtpWorkspaceMode(Form1 session) : RowListWorkspaceModeBase(session)
    {
        public override WorkspaceModeKind Kind => WorkspaceModeKind.Mtp;
        public override bool HasMenu => s.gbaDraftMenu is not null || s.Scan?.MtpMenuObjectId is not null;
        public override string MenuName => s.gbaDraftMenu is not null ? s.gbaDraftMenuName : (s.Scan?.MtpMenuFileName ?? string.Empty);
        public override string ImageExtension => "gba";
        public override bool CanBatchMatchCovers => true;

        public override bool HasPendingChanges()
        {
            if (s.gbaDraftMenu is not null || s.HasPendingMenuHeaderTitleDraft() || s.mtpCoverPaths.Count > 0)
                return true;
            if (s.workspaceRows.Any(r => r.PendingItem is not null || r.DisplayTitleOverride.Length > 0 || r.HasCoverEdit))
                return true;
            if (s.currentScanResult is { } scan)
            {
                return s.workspaceRows.Count != scan.Entries.Count ||
                       s.workspaceRows.Where((r, i) => !ReferenceEquals(r.CartEntry, scan.Entries[i])).Any();
            }
            return false;
        }

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (s.gbaDraftMenu is null) s.menuSelection = GbaMenuSelection.Universal;
            s.workspaceRows.InsertRange(0, scan.Entries.Select(e => new WorkspaceListRow { CartEntry = e }));
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            if (s.CanHaveMenu)
                yield return s.BuildStandardMenuRow();
            foreach (var row in s.BuildStandardGameRows())
                yield return row;
        }

        public override WorkspaceCapacitySummary GetCapacitySummary()
        {
            long raw = s.workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? KnownGbaSourceLength(e) : 0L));
            long pending = s.workspaceRows.Where(r => r.PendingItem is not null && r.CartEntry is null).Sum(r => r.PendingItem!.FileSizeBytes);
            long cap = (long)(s.Scan?.MtpStorageTotalBytes ?? 0UL);
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false, PendingBytes: pending);
        }

        public override void Edit(int index, string title, GameOptions? options)
        {
            title = title.Trim();
            if (title.Length == 0) throw new InvalidDataException(s.ShellText("标题不能为空。", "Enter a title."));
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            var row = s.workspaceRows[index];
            if (title != s.GetWorkspaceRowDisplayTitle(row))
                row.DisplayTitleOverride = title;
            if (options is { } edit && row.PendingItem is { } item)
                s.ApplyGbaRowPatchOptions(item, edit);
            s.RecalculateChangedState();
        }

        public override void Remove(int index)
        {
            if (index < 0)
            {
                if (s.gbaDraftMenu is null) throw new InvalidOperationException(MtpCartridgeSession.Text("mtp_keep_menu"));
                s.gbaDraftMenu = null;
                s.gbaDraftMenuName = string.Empty;
                s.changed = true;
                return;
            }
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            if (s.workspaceRows[index].CartEntry is { } entry)
                s.mtpCoverPaths.Remove(entry);
            s.workspaceRows.RemoveAt(index);
            s.changed = true;
        }

        public override void Clear()
        {
            s.mtpCoverPaths.Clear();
            s.workspaceRows.Clear();
            s.gbaDraftMenu = null;
            s.changed = true;
        }

        public override void ChooseMenu(int selection, string? file) =>
            s.ChooseStandardGbaMenu(selection, file, isMtp: true);

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (GetCapacitySummary().IsOverCapacity)
            {
                errorMessage = s.T("client", "multicart_exceeds_nor", "The multicart list exceeds the detected NOR capacity.");
                return false;
            }
            return true;
        }

        public override string DescribeWrite()
        {
            var mtp = s.RequireMtpScan();
            if (!s.changed) throw new InvalidOperationException(s.T("log", "workspace_no_changes", "No pending changes."));
            int remove = mtp.Entries.Count - s.workspaceRows.Count(r => !r.IsPending);
            return MtpCartridgeSession.Text("mtp_confirm", GameCount, remove, s.workspaceRows.Count(r => r.IsPending && Sidecar(r.PendingItem!) != null));
        }

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame) =>
            DescribeWrite();

        public override BurnPreflightPlan PrepareBurnPreflight(bool? keepCurrentGbaGame) =>
            new(true, "", "", s.T("dialog", "apply_workspace_confirm_title", "Apply Workspace Changes"),
                DescribeWrite(), false, "", "", null);

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame) =>
            s.BurnMtp(token);

        public override byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            if (s.workspaceRows[index].PendingItem is not null)
                return base.ReadGame(index, token, prepare, size);
            var (mtp, game) = s.MtpGame(index);
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            var data = MtpCartridgeSession.ExportRom(client, mtp.MtpObjectMap[game.EntrySlot],
                s.MtpProgress(game.AllocatedSizeBytesOverride), token);
            s.CompleteMeasuredProgress();
            return data;
        }

        public override IReadOnlyList<SaveExportLengthChoice> GetExportSaveLengthChoices(int index) => [];

        public override byte[] ExportSave(int index, int? requestedBytes, CancellationToken token)
        {
            if (s.HasEmbeddedDCardSave(index))
                return s.workspaceRows[index].PendingItem!.EmbeddedDCardSave!;
            var (mtp, game) = s.MtpGame(index);
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            var result = MtpCartridgeSession.ExportSave(client, game.Title, s.MtpProgress(game.SaveLengthBytesOverride), token);
            s.CompleteMeasuredProgress();
            return result;
        }

        public override void ImportSave(int index, string path, CancellationToken token)
        {
            var (mtp, game) = s.MtpGame(index);
            byte[] bytes = File.ReadAllBytes(path);
            MtpCartridgeSession.ValidateSave(bytes);
            if (!s.Confirm(MtpCartridgeSession.Text("mtp_overwrite", game.Title, Path.GetFileName(path))))
                throw new OperationCanceledException();
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            try
            {
                string id = MtpCartridgeSession.ImportSave(client, game.Title, bytes, s.MtpProgress(bytes.Length), token);
                MtpCartridgeSession.SetSave(mtp, game, id, MtpCartridgeSession.SaveSize(bytes));
                s.CompleteMeasuredProgress();
            }
            catch (IOException)
            {
                MtpCartridgeSession.SetSave(mtp, game, null, 0);
                mtp.WaterLinkSaveDataByEntrySlot.Remove(game.EntrySlot);
                mtp.WaterLinkSaveStatusTextByEntrySlot[game.EntrySlot] = s.T("client", "id_unknown", "Unknown");
                throw;
            }
        }

        public override void ClearSave(int index)
        {
            var (mtp, game) = s.MtpGame(index);
            if (!s.Confirm(MtpCartridgeSession.Text("mtp_clear", game.Title)))
                throw new OperationCanceledException();
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            MtpCartridgeSession.ClearSave(client, game.Title);
            MtpCartridgeSession.SetSave(mtp, game, null, 0);
        }

        public override byte[]? BuildPreviewPng(int selectedIndex) =>
            !HasMenu ? s.PreviewSingleCardCore(selectedIndex) : s.PreviewGbaMenuCore(selectedIndex);
    }
}
