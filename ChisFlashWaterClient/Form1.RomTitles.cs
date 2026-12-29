using System.Runtime.CompilerServices;
using System.Text;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private sealed record RomTitleBinding(RomTitlePolicy Policy, object Entry, int Slot = -1);

    private readonly ConditionalWeakTable<object, string> romHeaderTitleDrafts = new();
    private DataGridViewCell? romTitleEditCell;
    private string romTitleEditOriginalValue = string.Empty;

    private RomTitleLayout GetGbWorkspaceTitleLayout()
    {
        if (!IsGbcWorkspaceMode()) return RomTitleLayout.Other;
        if (!IsGbcFreeWorkspace() && !IsVfhramWorkspace()) return RomTitleLayout.Other;
        return HasGbcFreeMenu() || IsVfhramWorkspace() || IsGbcFreeWorkspace() && workspaceRows.Count > 1
            ? RomTitleLayout.FreeMulticart
            : RomTitleLayout.Single;
    }

    private void BindWorkspaceRomTitle(DataGridViewRow gridRow, WorkspaceListRow row,
        RomTitleLayout gbaLayout, RomTitleLayout gbLayout)
    {
        if (row.IsLoadingPlaceholder) return;

        RomTitlePlatform platform = row.PendingItem?.ImportedPlatform switch
        {
            RomPlatform.Gba => RomTitlePlatform.Gba,
            RomPlatform.Gbc => RomTitlePlatform.GbGbc,
            null when gbaLayout != RomTitleLayout.Other => RomTitlePlatform.Gba,
            null when gbLayout != RomTitleLayout.Other => RomTitlePlatform.GbGbc,
            _ => RomTitlePlatform.Other,
        };
        RomTitleLayout layout = platform switch
        {
            RomTitlePlatform.Gba => gbaLayout,
            RomTitlePlatform.GbGbc => gbLayout,
            _ => RomTitleLayout.Other,
        };
        var policy = RomTitlePolicy.ForWorkspaceGame(platform, layout);
        if (policy.Storage == RomTitleStorage.RomHeader)
        {
            if (((object?)row.PendingItem ?? row.CartEntry?.HeaderGame) is { } target)
                BindRomHeaderTitle(gridRow, target, policy);
        }
        else
            gridRow.Cells["Title"].Tag = new RomTitleBinding(policy, row);
    }

    private void BindGbaSingleRomTitle(DataGridViewRow row, object entry) =>
        BindRomHeaderTitle(row, entry, RomTitlePolicy.ForRomHeader(RomTitlePlatform.Gba, RomTitleLayout.Single));

    private void BindRomHeaderTitle(DataGridViewRow row, object entry, RomTitlePolicy policy)
    {
        var cell = row.Cells["Title"];
        cell.Tag = new RomTitleBinding(policy, entry);
        if (GetRomHeaderTitleDraft(entry) is { } title)
        {
            cell.Value = title;
            row.Cells["State"].Value = T("value", "row_state_pending", "Pending");
        }
    }

    private string? GetRomHeaderTitleDraft(object? entry) =>
        entry is not null && romHeaderTitleDrafts.TryGetValue(entry, out string? title) ? title : null;

    private void RenameRomHeaderTitle(DataGridViewCell cell, RomTitleBinding binding, string editedTitle, string originalTitle)
    {
        string title = editedTitle.Trim();
        cell.Value = originalTitle;
        if (title.Length == 0 || string.Equals(editedTitle, originalTitle, StringComparison.Ordinal)) return;

        bool gba = binding.Policy.Platform == RomTitlePlatform.Gba;
        int maxLength = gba ? GbaRomHeaderTitle.Capacity : binding.Entry switch
        {
            PendingRomImportItem game => game.GameBoyRomTitleCapacity,
            DetectedNorGameInfo game => game.GameBoyRomTitleCapacity,
            WaterCartScanResult scan => scan.GameBoyMenuTitleCapacity,
            _ => 16, // 随附的 MAX/MBCX GB 菜单使用 16 字节标题区。
        };
        if (title.Length > maxLength || title.Any(character => character is < ' ' or > '~'))
        {
            string message = Tf("mbc5", "rom_title_invalid", "The ROM header title accepts up to {0} printable ASCII characters.", maxLength);
            labelStatus.Text = message;
            AppendLog(message);
            return;
        }

        title = title.ToUpperInvariant();
        if (string.Equals(title, originalTitle, StringComparison.Ordinal)) return;
        if (binding.Entry is byte[] rom)
        {
            GbaRomHeaderTitle.Write(rom, title);
            cell.OwningRow!.Cells["HeaderTitle"].Value = title;
        }
        if (binding.Entry is PendingRomImportItem pending) pending.DisplayTitle = title;
        romHeaderTitleDrafts.Remove(binding.Entry);
        romHeaderTitleDrafts.Add(binding.Entry, title);
        cell.Value = title;
        cell.OwningRow!.Cells["State"].Value = T("value", "row_state_pending", "Pending");
        UpdateActionButtons(isBusy);
        AppendLog(ShellText($"ROM 头标题待写入：{title}", $"Pending ROM header title: {title}"));
    }

    private string? GetInstalledGbaMenuTitleDraft(WaterCartScanResult? scan) =>
        gbaDraftMenu is null && !gbaMenuRemoved && !HasPendingGbaWorkspaceClear() && scan?.IsBeggarMaxGbcMode == false
            ? GetRomHeaderTitleDraft(scan) : null;

    private DetectedNorGameInfo? GetInstalledGbaSingleTitleTarget() =>
        (IsChisFlash10Mode() ? GetChisFlash10CartGame() : GetGbaSingleGame())?.HeaderGame;

    private bool HasInstalledGbaSingleTitleDraft() => GetRomHeaderTitleDraft(GetInstalledGbaSingleTitleTarget()) is not null;

    private string? GetGbcFreeMenuTitleDraft(WaterCartScanResult scan) => gbcFreeMenuDraft.HasValue
        ? GetRomHeaderTitleDraft(gbcFreeMenuDraftTitleKey) : gbcFreeMenuHidden ? null : GetRomHeaderTitleDraft(scan);

    private WaterCartEntry? GetInstalledGbcSingleTitleTarget() =>
        IsGbcFreeWorkspace() && !HasGbcFreeMenu() && workspaceRows.Count == 1 && workspaceRows[0].PendingItem is null
            ? workspaceRows[0].CartEntry : null;

    private async Task BurnInstalledRomTitleAsync(string title, DetectedNorGameInfo? game = null, int gbRomLength = 0)
    {
        if (!EnsureSelectedPortHasActiveScan(out string reason) || !EnsureCurrentScanIsWritable(out reason))
            throw new InvalidOperationException(reason);

        var scan = currentScanResult!;
        bool gb = scan.IsBeggarMaxGbcMode;
        if (IsChisFlash10Mode() && !CanWriteChisFlash10())
            throw new InvalidOperationException(ShellText("请选择支持 1.0V 的盖中盖烧录器。", "Select a Beggar programmer that supports 1.0V."));

        string label = ShellText("ROM 头标题", "ROM header title");
        string message = ShellText($"将卡内 ROM 头标题改为 {title}，并擦写头部所在扇区。继续？",
            $"Rename the on-cartridge ROM header to {title} and rewrite its flash sector?");
        if (MessageBox.Show(this, message, label, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

        string port = GetSelectedPortName()!;
        var kind = GetRequiredSelectedProgrammerKind();
        using var cancellation = new CancellationTokenSource();
        activeBurnCancellation = cancellation;
        isBurnCancellationRequested = false;
        SetBusy(true, label);
        bool writeStarted = false;
        bool succeeded = false;
        try
        {
            await Task.Run(() =>
            {
                using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
                OpenProgrammerProtocol(protocol, kind);
                int sectorSize = scan.Geometry.SectorSizeBytes > 0 ? scan.Geometry.SectorSizeBytes : 0x20000;
                if (gb)
                {
                    var geometry = scan.Geometry;
                    var regions = geometry.EraseRegions;
                    if (regions.Length > 0)
                    {
                        int firstRegion = regions.Length == 2 && geometry.GbcBootBlockFlag == GbcCfiSectorMap.TopBootFlag ? 1 : 0;
                        if (regions[firstRegion].SectorSizeBytes > 0)
                        {
                            sectorSize = regions[firstRegion].SectorSizeBytes;
                            geometry = geometry.CopyForWrite(geometry.DeviceSizeBytes, sectorSize);
                        }
                    }
                    int length = game is null ? BeggarMaxFixedMapReservedBytes : gbRomLength;
                    byte[] rom = ReadBeggarMaxRomPrefix(protocol, length, sectorSize, cancellation.Token);
                    if (!GameBoyRomHeaderService.HasNintendoLogo(rom))
                        throw new InvalidDataException(ShellText("卡内没有标准 GB/GBC ROM 头。", "The cartridge has no standard GB/GBC ROM header."));
                    GameBoyRomHeaderService.WriteFixedSlotRomTitle(rom.AsSpan(0, length), title);
                    BeginMeasuredProgress(label, sectorSize * 2L, 2);
                    writeStarted = true;
                    RewriteBeggarMaxSector(protocol, 0, rom[..sectorSize], geometry, label, cancellation.Token);
                    CompleteMeasuredProgress(label);
                }
                else
                {
                    uint address = game?.StartAddress ?? 0;
                    var gbaSectorMap = NorSectorMap.FromGeometry(scan.Geometry, sectorSize);
                    if (!gbaSectorMap.TryGetSectorAt(address, out var targetSector))
                        throw new InvalidOperationException(Services.LocalizedText.T("client", "nor_geometry_invalid",
                            "The NOR capacity or sector size is invalid. Analyze the cartridge again."));
                    int targetSectorSize = targetSector.Size;
                    bool useLegacyTitleWriter = kind == ProgrammerKind.BeggarLegacy && game is { StartAddress: 0 } &&
                        (GetSelectedBurnProfileMode() == BurnProfileMode.ChisFlash10 ||
                         scan.Geometry.IsCfiWindowBlank ||
                         scan.Geometry.BufferWriteBytes == 0 ||
                         !RomRangeReader.UsesDirectLinearGbaAddressing(scan, true));
                    if (useLegacyTitleWriter)
                    {
                        byte[] sector = new byte[targetSectorSize];
                        if (!protocol.TryReadRomRange(0, sector))
                            throw new IOException(ShellText("无法读取 ROM 头所在扇区。", "Failed to read the ROM header sector."));
                        UpdateGbaRomTitleSector(sector, title);
                        writeStarted = true;
                        ProgramLegacyGbaTitleSector(protocol, scan.Geometry, sector, label, cancellation.Token);
                    }
                    else
                    {
                        byte[] sector = ReadGbaRomTitleSector(protocol, kind, address, targetSectorSize, title);
                        BeginMeasuredProgress(label, targetSectorSize * 2L, 2);
                        writeStarted = true;
                        RewriteNorSectorBatch(protocol, [(address, sector, label)], scan.Geometry, kind, cancellationToken: cancellation.Token);
                        CompleteGbaRomProgress(protocol);
                    }
                }
            });
            succeeded = true;
            romHeaderTitleDrafts.Remove((object?)game ?? scan);
            if (game is not null) game.Title = title;
            else if (gb) scan.GameBoyMenuHeaderTitle = title;
            else if (scan.Games.FirstOrDefault(candidate => candidate.IsMenu && candidate.StartBucket == 0) is { } menu)
                menu.Title = title;
            gbaSingleGridActive = false;
            ApplyScanResult(scan, false);
            AppendLog(ShellText($"已写入 ROM 头标题：{title}", $"ROM header title written: {title}"));
        }
        finally
        {
            activeBurnCancellation = null;
            isBurnCancellationRequested = false;
            if (!succeeded)
            {
                AbortMeasuredProgress();
                if (writeStarted) { currentScanResult = null; lastScannedPortName = string.Empty; }
            }
            SetBusy(false, succeeded ? label : string.Empty);
        }
    }

    private byte[] ReadGbaRomTitleSector(WaterDeviceProtocol protocol, ProgrammerKind kind, uint address, int sectorSize, string title)
    {
        byte[] sector = ReadRomRangeFromDevice(protocol, kind, address, sectorSize);
        UpdateGbaRomTitleSector(sector, title);
        return sector;
    }

    private void UpdateGbaRomTitleSector(byte[] sector, string title)
    {
        if (!WaterCartScanner.HasValidGbaHeader(sector))
            throw new InvalidDataException(ShellText("卡内没有有效 GBA ROM 头。", "The cartridge has no valid GBA ROM header."));
        GbaRomHeaderTitle.Write(sector, title);
    }

    private void BindMbc5RomTitle(DataGridViewRow row, int slot, Mbc5SlotContent content, bool hasMenu)
    {
        var cell = row.Cells["Title"];
        cell.Tag = new RomTitleBinding(RomTitlePolicy.ForFixedSlotGame(hasMenu), content, slot);
        int maxLength = GameBoyRomHeaderService.GetFixedSlotWritableTitleLength(content.Data.Span);
        string editHint = Tf("mbc5", "rom_title_hint",
            "Double-click to edit the ROM header title (up to {0} ASCII characters).", maxLength);
        cell.ToolTipText = slot == 0 ? editHint + "\n" + MenuRowContextHint : editHint;
    }

    private void DataGridViewRoms_CellMouseDoubleClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex < 0 || isBusy || isAnalyzingQueueImports)
            return;

        var cell = dataGridViewRoms.Rows[e.RowIndex].Cells["Title"];
        if (cell.ReadOnly || cell.Tag is not RomTitleBinding) return;

        dataGridViewRoms.CurrentCell = cell;
        dataGridViewRoms.BeginEdit(true);
    }

    private void DataGridViewRoms_CellBeginEdit(object? sender, DataGridViewCellCancelEventArgs e)
    {
        if (isBusy || isAnalyzingQueueImports || e.RowIndex < 0 ||
            e.ColumnIndex != dataGridViewRoms.Columns["Title"]?.Index ||
            dataGridViewRoms.Rows[e.RowIndex].Cells[e.ColumnIndex] is not { Tag: RomTitleBinding } cell)
        {
            e.Cancel = true;
            return;
        }

        romTitleEditCell = cell;
        romTitleEditOriginalValue = Convert.ToString(cell.Value) ?? string.Empty;
    }

    private void DataGridViewRoms_EditingControlShowing(object? sender, DataGridViewEditingControlShowingEventArgs e)
    {
        if (dataGridViewRoms.CurrentCell is not { Tag: RomTitleBinding binding } || e.Control is not TextBox textBox)
            return;

        textBox.MaxLength = UsesGbcEnglishTitle(binding) ? 16 : WaterMenuConfigCodec.TitleCharCapacity;
        textBox.KeyDown -= DataGridViewRoms_TitleEditingControl_KeyDown;
        textBox.KeyDown += DataGridViewRoms_TitleEditingControl_KeyDown;
        BeginInvoke(new Action(textBox.SelectAll));
    }

    private void DataGridViewRoms_TitleEditingControl_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;

        e.Handled = true;
        e.SuppressKeyPress = true;
        if (e.KeyCode == Keys.Escape) dataGridViewRoms.CancelEdit();
        dataGridViewRoms.EndEdit();
    }

    private void DataGridViewRoms_CellEndEdit(object? sender, DataGridViewCellEventArgs e)
    {
        var cell = romTitleEditCell;
        string originalTitle = romTitleEditOriginalValue;
        romTitleEditCell = null;
        romTitleEditOriginalValue = string.Empty;
        if (cell is null || cell.RowIndex != e.RowIndex || cell.ColumnIndex != e.ColumnIndex ||
            cell.Tag is not RomTitleBinding binding)
            return;

        string editedTitle = Convert.ToString(cell.Value) ?? string.Empty;
        if (binding.Policy.Storage == RomTitleStorage.RomHeader)
        {
            if (binding.Entry is Mbc5SlotContent content)
                RenameMbc5SlotRomTitle(cell, binding.Slot, content, editedTitle, originalTitle);
            else
                RenameRomHeaderTitle(cell, binding, editedTitle, originalTitle);
            return;
        }

        string title = NormalizeEditedWorkspaceTitle(editedTitle, originalTitle, UsesGbcEnglishTitle(binding));
        if (!string.Equals(title, editedTitle, StringComparison.Ordinal)) cell.Value = title;
        if (string.Equals(title, originalTitle, StringComparison.Ordinal)) return;

        var row = (WorkspaceListRow)binding.Entry;
        if (row.PendingItem is { } pending)
        {
            pending.DisplayTitle = title;
            row.DisplayTitleOverride = string.Empty;
        }
        else
        {
            row.DisplayTitleOverride = title;
        }
        UpdateActionButtons(isBusy);

        AppendLog(Tf("log", "workspace_title_updated", "Display title updated: {0}", title));
    }

    private bool UsesGbcEnglishTitle(RomTitleBinding binding) =>
        binding.Policy.Storage is RomTitleStorage.Workspace or RomTitleStorage.MenuDirectory &&
        currentScanResult?.IsBeggarMaxGbcMode == true &&
        GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.English;

    private static string NormalizeEditedWorkspaceTitle(string editedTitle, string originalTitle, bool useGbcEnglishTitle)
    {
        if (!useGbcEnglishTitle)
            return string.IsNullOrWhiteSpace(editedTitle) ? originalTitle : WaterMenuConfigCodec.NormalizeTitle(editedTitle);

        string source = string.IsNullOrWhiteSpace(editedTitle) ? originalTitle : editedTitle;
        StringBuilder normalized = new(16);
        foreach (char ch in source.Trim())
        {
            if (normalized.Length >= 16) break;
            normalized.Append(ch is >= ' ' and <= '~' ? ch : '?');
        }

        string result = normalized.ToString().TrimEnd();
        return string.IsNullOrWhiteSpace(result) ? originalTitle : result;
    }
}
