namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private long MtpPreparedLength(WorkspaceListRow row) =>
        row.PendingItem is { } item
            ? GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, Profile)
            : KnownGbaSourceLength(row.CartEntry);

    private long MtpAllocation(WorkspaceListRow row) => (long)MtpCartridgeSession.Allocated((ulong)MtpPreparedLength(row));

    /// <summary>水线奇美拉 USB MTP 文件对象会话工作区行为积木。</summary>
    internal sealed class MtpWorkspaceMode(Form1 session) : RowListWorkspaceModeBase(session)
    {
        public override bool CanChooseMenu => true;
        public override WorkspaceModeKind Kind => WorkspaceModeKind.Mtp;
        public override bool HasMenu => s.gbaDraftMenu is not null || s.Scan?.MtpMenuObjectId is not null;
        public override string MenuName => s.gbaDraftMenu is not null ? s.gbaDraftMenuName : (s.Scan?.MtpMenuFileName ?? string.Empty);
        public override string ImageExtension => "gba";
        public override bool CanBatchMatchCovers => true;

        public override bool HasPendingChanges()
        {
            if (s.gbaDraftMenu is not null || s.HasPendingMenuHeaderTitleDraft())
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
            long pending = s.workspaceRows.Where(r => r.IsPending).Sum(s.MtpAllocation);
            long used = s.workspaceRows.Sum(s.MtpAllocation);
            long cap = (long)(s.Scan?.MtpStorageTotalBytes ?? 0UL);
            if (s.Scan is { } scan)
            {
                long remaining = GetRemainingBytes(scan);
                used = Math.Max(used, cap - remaining);
            }
            return new(raw, used, 0L, cap, UsesAlignmentBuckets: true, PendingBytes: pending);
        }

        private long GetRemainingBytes(WaterCartScanResult scan)
        {
            var kept = s.workspaceRows.Where(r => !r.IsPending && r.CartEntry is not null)
                .Select(r => r.CartEntry!.EntrySlot).ToHashSet();
            return MtpCartridgeSession.RemainingBytes(scan, scan.Entries.Where(e => !kept.Contains(e.EntrySlot)),
                s.workspaceRows.Where(r => r.IsPending).Select(s.MtpPreparedLength));
        }

        public override void Edit(int index, string title, GameOptions? options)
        {
            title = title.Trim();
            if (title.Length == 0) throw new InvalidDataException(s.ShellText("标题不能为空。", "Enter a title."));
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            var row = s.workspaceRows[index];
            if (title != s.GetWorkspaceRowDisplayTitle(row))
                row.DisplayTitleOverride = title == (row.PendingItem?.DisplayTitle ?? row.CartEntry?.Title) ? string.Empty : title;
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
                s.RecalculateChangedState();
                return;
            }
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            s.workspaceRows.RemoveAt(index);
            s.RecalculateChangedState();
        }

        public override void Clear()
        {
            s.workspaceRows.Clear();
            s.gbaDraftMenu = null;
            s.gbaDraftMenuName = string.Empty;
            s.RecalculateChangedState();
        }

        public override void ChooseMenu(int selection, string? file) =>
            s.ChooseStandardGbaMenu(selection, file, isMtp: true);

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (s.workspaceRows.Any(r => r.IsPending && s.MtpPreparedLength(r) is <= 0 or > 32 * 1024 * 1024))
            {
                errorMessage = MtpCartridgeSession.Text("mtp_rom_size");
                return false;
            }
            if (GameCount > ChdrDirectoryCodec.EntryCount || s.Scan is { } scan && GetRemainingBytes(scan) < 0)
            {
                errorMessage = MtpCartridgeSession.Text("mtp_full");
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

        public override BurnPreflightPlan PrepareBurnPreflight(bool? keepCurrentGbaGame)
        {
            string message = DescribeWrite();
            if (!TryValidateCapacityForBurn(true, out var error))
                return new(false, s.T("client", "workspace_capacity_exceeded_title", "Workspace Exceeds Capacity"),
                    error, "", "", false, "", "", null);
            return new(true, "", "", s.T("dialog", "apply_workspace_confirm_title", "Apply Workspace Changes"),
                message, false, "", "", null);
        }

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
