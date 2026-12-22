using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private bool gbaIncludeCartGameInDraft;

    private bool updatingGbaCardMode;
    private bool rebuildingGbaSingleGrid;
    private bool gbaSingleGridActive;
    private WaterCartScanResult? gbaSingleGridScan;
    private byte[]? gbaSingleGridRom;
    private byte[]? gbaSingleRom;
    private string gbaSingleRomName = string.Empty;
    private DetectedSaveTypeInfo? gbaSingleRomSave;

    private bool SupportsGbaCardMode() => GetSelectedBeggarCartMode() == BeggarCartMode.Gba &&
        GetSelectedBurnProfileMode() is not (BurnProfileMode.ChisFlash10 or BurnProfileMode.FcMbcx) &&
        !IsGbcRawImageMode() && !IsGbcProfileUnselected() && !IsMbc5FixedSlotMode() &&
        currentScanResult?.IsBeggarMaxGbcMode != true;

    private static bool IsSingleGameOnlyGbaScan(WaterCartScanResult? scan) => scan is { NoCartridgeDetected: false, IsBeggarMaxGbcMode: false, IsChm1: false, IsChwq: false, StandardWaterLinkId: null } &&
        (scan.IsOfficialMaskRomDetected || WaterCartScanner.IsSingleGameGbaNor(scan.NorId));

    private bool IsGbaSingleCardMode() => SupportsGbaCardMode() && IsGbaMulticartUnavailable();

    private bool IsGbaConversionDraft() => SupportsGbaCardMode() && !IsGbaMulticartUnavailable() && gbaDraftMenu is not null &&
        (gbaMenuRemoved || !HasScannedGbaMulticart());

    private string GbaCardText(string key, string chinese, string english) =>
        T("gba_card", key, language.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? chinese : english);

    private void RefreshGbaCardModeUi()
    {
        if (updatingGbaCardMode || workspaceLayout is null || dataGridViewRoms is null || gbaMenuButton is null) return;
        updatingGbaCardMode = true;
        try
        {
            bool single = IsGbaSingleCardMode();
            bool conversion = IsGbaConversionDraft();
            // 两种模式共用原表格和工具栏，不移除或替换工作区控件。
            if (single)
            {
                RefreshSingleGbaGrid();
                groupBoxList.Text = IsGbaSingleProfileSelected()
                    ? GbaCardText("single_list", "ROM 工作区（单卡）", "ROM Workspace (Single)")
                    : ShellText("ROM 工作区（合卡）", "ROM Workspace (Multicart)");
                if (currentScanResult is not null) labelCapacityValue.Text = FormatMiBSize(currentScanResult.Geometry.DeviceSizeBytes);
                UpdateGbaSingleButtons(isBusy);
            }
            else
            {
                gbaSingleGridActive = false;
                if (conversion)
                {
                    groupBoxList.Text = GbaCardText("multicart_list", "ROM 工作区（合卡 · 待烧录）", "ROM Workspace (Multicart draft)");
                    buttonQueueBurn.Text = menuStartBurn.Text = activeBurnCancellation is not null ? T("ui", "cancel_burn", "Cancel") : T("ui", "queue_burn", "Start Burn");
                }
            }
            UpdateGbaMenuRowActions(isBusy);
            RefreshSingleGbaMenuPreviewState();
            RefreshWaitcntPatchUi();
        }
        finally { updatingGbaCardMode = false; }
    }

    private void RefreshSingleGbaGrid()
    {
        var head = GetGbaSingleGame();
        bool singleChip = IsGbaMulticartUnavailable();
        int count = singleChip ? 1 : 3;
        if (gbaSingleGridActive && ReferenceEquals(gbaSingleGridScan, currentScanResult) &&
            ReferenceEquals(gbaSingleGridRom, gbaSingleRom) && dataGridViewRoms.Rows.Count == count) return;
        rebuildingGbaSingleGrid = true;
        dataGridViewRoms.SuspendLayout();
        try
        {
            RestoreMbc5GridColumns();
            dataGridViewRoms.Columns["GbcDedicatedSave"]!.Visible = false;
            dataGridViewRoms.ReadOnly = false;
            dataGridViewRoms.Rows.Clear();
            if (!singleChip) AddGbaMenuGridRow();
            if (head is not null || gbaSingleRom is not null)
            {
                bool pending = gbaSingleRom is not null;
                string title = pending ? gbaSingleRomName : head!.Title;
                string header = pending ? WaterCartScanner.DecodeGbaHeaderTitle(gbaSingleRom!) : head!.HeaderTitle;
                string gameCode = pending ? WaterCartScanner.DecodeGbaHeaderGameCode(gbaSingleRom!) : head!.HeaderGame?.GameCode ?? string.Empty;
                int index = dataGridViewRoms.Rows.Add(ClientText.T("client", "game_one", "Game 1"),
                    pending ? T("value", "row_state_pending", "Pending") : T("value", "row_state_cart", "On Cart"),
                    pending ? T("value", "source_file", "File") : head!.SourceText,
                    "GBA", title, header,
                    pending ? FormatMiBSize(gbaSingleRom!.Length) : head!.FoundInMenuConfig || head.FoundInWlMapping
                        ? FormatMiBSize(head.LogicalBucketCount * WaterCartScanner.BucketSizeBytes) : GbaCardText("size_unconfirmed", "未确定", "Not determined"),
                    pending ? FormatDetectedSaveTypeDisplay(gbaSingleRomSave!) : GbaCardText("save_unanalyzed", "未分析", "Not analyzed"),
                    false, GbaCardText("original_rom", "原文件，不打补丁", "Original ROM; no patches"), "—", string.Empty);
                var row = dataGridViewRoms.Rows[index];
                row.Tag = new WorkspaceListRow { CartEntry = head, PendingItem = pending ? singleGbaPatchItem : null };
                BindGbaSingleRomTitle(row, pending ? gbaSingleRom! : (object?)head!.HeaderGame ?? head);
                if (pending) InstallPatchPickerCell(row);
                foreach (DataGridViewCell cell in row.Cells)
                    cell.ToolTipText = $"{header}\n{gameCode}\n" + (gbaSingleNeedsRelocation ? ClientText.T("client", "single_relocation_hint", "Pending write to 0x000000; current data remains at its original mapped location") : "0x000000") +
                        (pending && head is not null ? "\n" + GbaCardText("on_card", "卡内游戏", "Current game") + ": " + head.Title : string.Empty);
                row.Selected = true;
                dataGridViewRoms.CurrentCell = row.Cells["Title"];
            }
            else
            {
                AddGbaEmptyGameRow(1);
                dataGridViewRoms.CurrentCell = dataGridViewRoms.Rows[singleChip ? 0 : 1].Cells["Title"];
            }
            if (!singleChip) AddGbaDisabledGameRow();
            gbaSingleGridScan = currentScanResult;
            gbaSingleGridRom = gbaSingleRom;
            gbaSingleGridActive = true;
        }
        finally { dataGridViewRoms.ResumeLayout(); rebuildingGbaSingleGrid = false; }
    }

    private void UpdateGbaSingleButtons(bool busy)
    {
        buttonQueueAdd.Text = T("gbc_profile", "add_image", "Import ROM / BIN");
        buttonQueueClear.Text = menuClearRomQueue.Text = T("ui", "clear_workspace", "Clear Workspace");
        bool idle = !busy && !isAnalyzingQueueImports;
        bool pending = gbaSingleRom is not null || gbaSingleNeedsRelocation || HasPendingGbaWorkspaceClear();
        bool hasGame = HasActiveScanResult() && GetGbaSingleGame() is not null;
        menuRom.Enabled = menuCartridge.Enabled = true;
        menuSave.Enabled = false;
        menuScan.Enabled = buttonScan.Enabled = idle && !string.IsNullOrWhiteSpace(GetSelectedPortName());
        buttonQueueAdd.Enabled = menuAddRom.Enabled = idle && gbaSingleRom is null && GetGbaSingleGame() is null;
        menuReplaceSelectedRom.Enabled = menuItemReplaceRom.Enabled = CanReplaceGbaWorkspaceSelection();
        buttonQueueRemove.Enabled = buttonQueueClear.Enabled = menuRemoveSelectedRom.Enabled = menuClearRomQueue.Enabled = idle && pending;
        menuExportSelectedRom.Enabled = menuItemExportRom.Enabled = idle && hasGame;
        SetStartBurnEnabled(activeBurnCancellation is not null ? !isBurnCancellationRequested :
            idle && (pending || HasPendingGbaHeadRemoval() || HasInstalledGbaSingleTitleDraft()));
        buttonQueueBurn.Text = menuStartBurn.Text = activeBurnCancellation is not null ? T("ui", "cancel_burn", "Cancel") : T("ui", "queue_burn", "Start Burn");
        foreach (var item in new[] { menuUpdateMenu, menuReplaceMenuFile, menuRepairMenu, menuUpdateBackground, menuEraseConfig, menuPendingGbaCovers, menuDeleteSelectedMapping, menuFragmentTest,
            menuItemDeleteMapping, menuItemExportSave, menuItemImportSave, menuItemClearSave, menuItemExportChipSaveContext, menuItemImportChipSaveContext, menuItemClearChipSaveContext }) item.Enabled = false;
        menuEraseEntireNor.Enabled = idle && CanEraseEntireNorCurrentScan(out _);
        menuUnlockPpb.Enabled = idle && CanUnlockPpbCurrentScan(out _);
        comboBoxBurnProfileMode.Enabled = idle;
        dataGridViewRoms.Enabled = !busy;
        UpdateProgrammerModeSelectorUi(idle);
        UpdateGbaMenuRowActions(busy);
        UpdateNativeSaveCommands(idle, GetHeadAreaGame() is not null);
    }

    private async Task SelectSingleGbaFileAsync()
    {
        if (isBusy) return;
        if (gbaSingleRom is not null || GetGbaSingleGame() is not null)
            throw new InvalidOperationException(T("ui", "delete_game_before_add", "Delete the existing game before adding another."));
        using var dialog = new OpenFileDialog { Filter = "GBA ROM (*.gba)|*.gba", Multiselect = false };
        if (dialog.ShowDialog(this) == DialogResult.OK) await AddSingleGbaFilesAsync(dialog.FileNames);
    }

    private async Task AddSingleGbaFilesAsync(IEnumerable<string> paths)
    {
        if (isBusy) return;
        if (gbaSingleRom is not null || GetGbaSingleGame() is not null)
            throw new InvalidOperationException(T("ui", "delete_game_before_add", "Delete the existing game before adding another."));
        string[] files = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length != 1) throw new InvalidDataException(GbaCardText("one_rom", "单卡每次只导入一个 GBA ROM。", "Choose one GBA ROM for single-card mode."));
        if (new FileInfo(files[0]).Length is < 192 or > ChisFlash10Image.CapacityBytes) throw new InvalidDataException(ClientText.T("client", "gba_rom_size", "The GBA ROM must be between 192 bytes and 32 MiB."));
        SetBusy(true, ClientText.T("client", "single_reading", "Reading single-game ROM…"));
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(files[0]);
            if (!WaterCartScanner.HasValidGbaHeader(bytes)) throw new InvalidDataException(ClientText.T("client", "gba_header_invalid", "No valid GBA header was found. Check the ROM file."));
            var save = ChisFlash10Image.Analyze(bytes);
            singleGbaPatchItem = await Task.Run(() => AnalyzeSinglePatchItem(bytes, files[0], save));
            void Apply() { gbaSingleReplacementCapacityBytes = 0; gbaSingleRom = bytes; gbaSingleRomPath = Path.GetFullPath(files[0]); gbaSingleRomName = Path.GetFileName(files[0]); gbaSingleRomSave = save; gbaSingleWaitcntPatch = defaultWaitcntPatchEnabled; gbaSingleGameRemoved = false; RefreshGbaCardModeUi(); }
            if (InvokeRequired) Invoke(new Action(Apply)); else Apply();
        }
        finally
        {
            void Complete() { SetBusy(false, ClientText.T("client", "single_ready", "Single-game ROM ready")); RefreshGbaCardModeUi(); }
            if (InvokeRequired) Invoke(new Action(Complete)); else Complete();
        }
    }

    private void ClearSingleGbaPending()
    {
        if (isBusy) return;
        gbaSingleReplacementCapacityBytes = 0;
        gbaSingleRom = null; gbaSingleRomName = string.Empty; gbaSingleRomSave = null;
        RefreshGbaCardModeUi();
    }

    private static int KnownGbaSourceLength(WaterCartEntry? source)
    {
        if (source?.MenuItem is { RomSizeBlocks: > 0 } item)
            return item.RomSizeBlocks * WaterRomImportPlanner.BlockSizeBytes;
        if (source?.WlRecord is { } record)
            return record.LogicalBucketCount * GbaCardWritePlan.HeadBytes;
        return source?.AllocatedSizeBytesOverride ?? 0;
    }

    private int GetGbaPreservationLength()
    {
        var source = GetGbaSingleGame();
        if (source is null) return 0;
        int known = KnownGbaSourceLength(source);
        if (known > 0) return known;
        // 裸 GBA 头没有长度字段。按单游戏寻址窗口预留，到下一游戏头或已知卡尾为止。
        int limit = ChisFlash10Image.CapacityBytes;
        if (currentScanResult is { } scan)
        {
            if (!scan.Geometry.IsCfiWindowBlank && scan.Geometry.DeviceSizeBytes > 0)
                limit = Math.Min(limit, scan.Geometry.DeviceSizeBytes);
            foreach (var game in scan.Games)
                if (game.StartBucket > 0)
                    limit = (int)Math.Min(limit, (long)game.StartBucket * GbaCardWritePlan.HeadBytes);
        }
        return limit;
    }

    private async Task ExportSingleGbaAsync()
    {
        if (isBusy || IsSelectedGbaMenuRow() || IsSelectedGbaDisabledGameRow() || !HasActiveScanResult() || GetGbaSingleGame() is not { } head) return;
        await ExportCartGbaGameAsync(head);
    }

    private async Task<bool> ExportCartGbaGameAsync(WaterCartEntry head)
    {
        using var lengthDialog = new Form { Text = ClientText.T("client", "read_length_title", "Select ROM Read Length"), Width = 340, Height = 155, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var length = new ComboBox { Left = 18, Top = 18, Width = 280, DropDownStyle = ComboBoxStyle.DropDownList };
        int[] sizes = [512 * 1024, 1 << 20, 2 << 20, 4 << 20, 8 << 20, 16 << 20, 32 << 20];
        foreach (int size in sizes) length.Items.Add(size < 1 << 20 ? "512 KiB" : $"{size >> 20} MiB");
        int knownIndex = Array.IndexOf(sizes, KnownGbaSourceLength(head));
        length.SelectedIndex = knownIndex >= 0 ? knownIndex : 3;
        var ok = new Button { Text = ClientText.T("client", "ok", "OK"), DialogResult = DialogResult.OK, Left = 210, Top = 58 };
        var cancel = new Button { Text = ClientText.T("client", "cancel", "Cancel"), DialogResult = DialogResult.Cancel, Left = 124, Top = 58 };
        lengthDialog.Controls.AddRange([length, ok, cancel]); lengthDialog.AcceptButton = ok; lengthDialog.CancelButton = cancel;
        bool mapped = head.FoundInMenuConfig || head.FoundInWlMapping;
        bool automatic = !mapped && head.StartAddress == 0 && GetSelectedSerialPort()?.Module is Programmers.GbLinkProgrammer &&
            currentScanResult is { } scan && WaterCartScanner.IsSingleGameGbaNor(scan.NorId);
        if (!mapped && !automatic && lengthDialog.ShowDialog(this) != DialogResult.OK) return false;
        int bytes = mapped ? checked(head.LogicalBucketCount * WaterCartScanner.BucketSizeBytes) : sizes[length.SelectedIndex];
        if (!automatic && currentScanResult?.Geometry is { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } geometry && bytes > geometry.DeviceSizeBytes)
            throw new InvalidDataException(ClientText.T("client", "read_exceeds_nor", "The read length exceeds the detected NOR capacity."));
        using var destination = new SaveFileDialog { Filter = "GBA ROM (*.gba)|*.gba", FileName = SanitizeSaveFileName(head.Title) + ".gba" };
        if (destination.ShowDialog(this) != DialogResult.OK) return false;
        string port = GetSelectedPortName()!;
        var kind = GetRequiredSelectedProgrammerKind();
        SetBusy(true, ClientText.T("client", "single_exporting", "Exporting single-game ROM…"));
        try
        {
            byte[] data = await Task.Run(() =>
            {
                using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
                OpenProgrammerProtocol(protocol, kind);
                if (automatic && protocol.GbLinkGba is { } link) return link.DumpRom();
                return mapped ? ReadMappedGbaRomFromDevice(protocol, kind, head) : ReadRomRangeFromDevice(protocol, kind, head.StartAddress, bytes);
            });
            string path = Path.GetFullPath(destination.FileName);
            string temp = Path.Combine(Path.GetDirectoryName(path)!, $".chis-export-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(temp, data);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
            AppendLog(ClientText.Tf("client", "single_game_exported", "Exported {0} ({1}) to {2}.", head.Title, FormatMiBSize(data.Length), path));
            return true;
        }
        finally { SetBusy(false, ClientText.T("client", "rom_export_ended", "ROM export ended")); }
    }
}
