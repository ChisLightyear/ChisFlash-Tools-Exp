using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private Mbc5EightMiBLayout mbc5Layout = new();
    private Mbc5EightMiBLayout? mbc5AppliedLayout;
    private readonly Dictionary<string, bool> mbc5ColumnVisibility = new();
    private ToolStripMenuItem? menuExportMbc5Image;
    private BurnProfileMode? mbc5ActiveProfile;
    private Mbc5EightMiBLayout mbc5MaxLayout = new Mbc5MaxThirtyTwoMiBLayout();
    private Mbc5EightMiBLayout? mbc5MaxAppliedLayout;
    private bool IsMbc5MaxMode() => GetSelectedBurnProfileMode() == BurnProfileMode.GbcSixteenInOne;
    private bool IsMbc5FixedSlotMode() => IsMbc5EightMiBMode() || IsMbc5MaxMode();
    private static readonly object Mbc5SingleGameHintTag = new();
    private int Mbc5VisibleSlotCount => ActiveMbc5Layout.HasMenu ? ActiveMbc5Layout.NumberOfSlots : 2;
    private string Mbc5SingleGameHint => ShellText(
        "游戏 1 超过 1 MiB，只能制作单卡。换成 1 MiB 以内的游戏后可添加菜单。",
        "Game 1 exceeds 1 MiB. Only a single game fits this layout. Use a game of 1 MiB or less to add a menu.");
    private Mbc5EightMiBLayout ActiveMbc5Layout
    {
        get => IsMbc5MaxMode() ? mbc5MaxLayout : mbc5Layout;
        set { if (IsMbc5MaxMode()) mbc5MaxLayout = value; else mbc5Layout = value; }
    }
    private Mbc5EightMiBLayout? ActiveMbc5AppliedLayout
    {
        get => IsMbc5MaxMode() ? mbc5MaxAppliedLayout : mbc5AppliedLayout;
        set { if (IsMbc5MaxMode()) mbc5MaxAppliedLayout = value; else mbc5AppliedLayout = value; }
    }
    private bool ActiveMbc5LayoutChanged
    {
        get
        {
            var layout = ActiveMbc5Layout;
            var applied = ActiveMbc5AppliedLayout;
            return Enumerable.Range(0, layout.NumberOfSlots)
                .Any(slot => !ReferenceEquals(layout.GetContent(slot), applied?.GetContent(slot)));
        }
    }
    private string Mbc5ProfileName => IsMbc5MaxMode() ? "MBC5 MAX 32M" : "MBC5 8M";
    private string Mbc5ImageSize => IsMbc5MaxMode() ? "32M" : "8M";
    private byte[]? mbc5LoadedScanImage;
    private readonly ConditionalWeakTable<Mbc5SlotContent, Mbc5SlotContent> mbc5TitleEditSources = new();
    private Mbc5EightMiBLayout? mbc5ScannedSaveLayout;
    private bool rebuildingMbc5Grid;
    private bool resizingMbc5Rows;

    private bool IsMbc5EightMiBMode() => GetSelectedBurnProfileMode() == BurnProfileMode.Mbc5EightMiB;

    private void HandleMbc5ProfileSelection()
    {
        bool selected = IsMbc5FixedSlotMode();
        BurnProfileMode? profile = selected ? GetSelectedBurnProfileMode() : null;
        if (profile != mbc5ActiveProfile)
        {
            currentScanResult = null;
            lastScannedPortName = string.Empty;
        }
        mbc5ActiveProfile = profile;
        if (!selected)
        {
            mbc5LoadedScanImage = null;
            mbc5ScannedSaveLayout = null;
        }
        if (selected && GetSelectedProgrammerKind() != ProgrammerKind.WaterLink)
        {
            bool initialized = beggarCartModeSelectionInitialized;
            beggarCartModeSelectionInitialized = false;
            try { radioButtonBeggarCartModeGb.Checked = true; radioButtonBeggarCartModeGba.Checked = false; }
            finally { beggarCartModeSelectionInitialized = initialized; }
        }
    }

    private string Mbc5Text(string key, string chinese, string english) =>
        T(IsMbc5MaxMode() ? "mbc5_max" : "mbc5", key, language.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? chinese : english);

    private string Mbc5SlotName(int slot) => slot == 0
        ? Mbc5Text("menu", "菜单", "Menu")
        : Mbc5Text("game", "游戏", "Game") + " " + slot;

    private static string FormatMbc5Size(int bytes) => bytes < Mbc5EightMiBLayout.MiB
        ? $"{bytes / 1024d:0.##}K" : $"{bytes / (double)Mbc5EightMiBLayout.MiB:0.###}M";

    private void ResizeMbc5Rows()
    {
        if (rebuildingMbc5Grid || resizingMbc5Rows || !IsMbc5FixedSlotMode() || dataGridViewRoms.Rows.Count == 0) return;
        resizingMbc5Rows = true;
        try
        {
            int available = dataGridViewRoms.ClientSize.Height - dataGridViewRoms.ColumnHeadersHeight - SystemInformation.HorizontalScrollBarHeight - 4;
            int minHeight = Math.Max(22, dataGridViewRoms.Font.Height + 2);
            int height = Math.Clamp(available / dataGridViewRoms.Rows.Count, minHeight, Math.Max(46, minHeight));
            foreach (DataGridViewRow row in dataGridViewRoms.Rows) row.Height = height;
            if (dataGridViewRoms.Rows.Count * height <= available)
                dataGridViewRoms.FirstDisplayedScrollingRowIndex = 0;
        }
        finally { resizingMbc5Rows = false; }
    }

    private string Mbc5LayoutDescription()
    {
        if (ActiveMbc5Layout.GameOneExceedsMenuLimit)
            return ShellText("单卡 · 游戏 1 从 NOR 起点写入", "Single game · Game 1 starts at NOR offset 0");
        if (!ActiveMbc5Layout.HasMenu)
            return IsMbc5MaxMode()
                ? Mbc5Text("single_layout", "单卡：游戏1可放32K～32M；添加菜单后进入16合1", "Single ROM: Game 1 accepts 32 KiB–32 MiB; add a menu for 16in1")
                : Mbc5Text("single_layout", "单卡：游戏1可放32K～8M；添加菜单后进入固定合卡", "Single ROM: Game 1 accepts 32 KiB–8 MiB; add a menu for fixed multicart");
        if (IsMbc5MaxMode())
            return Mbc5Text("fixed_layout", "16in1：游戏1为1M，游戏2～16各2M；菜单预留1M", "16in1: Game 1 = 1 MiB, Games 2–16 = 2 MiB each; 1 MiB for menu");
        string sizes = ActiveMbc5Layout.IsThreeInOne ? "3in1: 1M + 2M + 4M" : "4in1: 1M + 2M + 2M + 2M";
        return sizes + " · " + Mbc5Text("menu_reserved", "菜单另预留1M", "1 MiB reserved for menu");
    }

    private string Mbc5ErrorMessage(Mbc5LayoutError error) => error switch
    {
        Mbc5LayoutError.RomTooLarge => Mbc5Text("too_large", "ROM实际大小或头部声明的寻址大小超过槽容量。添加菜单时，已有游戏1必须不超过1M。", "The file or its declared ROM size exceeds the slot. Adding a menu requires Game 1 to fit within 1 MiB."),
        Mbc5LayoutError.RomTooSmall => Mbc5Text("too_small", "游戏ROM至少需要32K；菜单必须包含有效GB头部。", "Game ROMs must be at least 32 KiB; a menu must contain a valid GB header."),
        Mbc5LayoutError.FourthSlotOccupied => Mbc5Text("overlap", "游戏3超过2M会占用第四槽。请先移除游戏4，或改用不超过2M的游戏3；不会自动覆盖。", "Game 3 above 2 MiB occupies Game 4's region. Remove Game 4 first or use a smaller Game 3; nothing is overwritten automatically."),
        Mbc5LayoutError.GamesRequireMenu => Mbc5Text("menu_required", $"游戏2～{ActiveMbc5Layout.NumberOfSlots - 1}需要菜单。移除菜单前，请先移除这些游戏。", $"Games 2–{ActiveMbc5Layout.NumberOfSlots - 1} require a menu. Remove those games before removing the menu."),
        Mbc5LayoutError.SaveTooLarge => Mbc5Text("save_too_large", "此ROM需要的存档超过当前布局：合卡每游戏32K，单卡最多128K。", "The ROM's save requirement exceeds this layout: 32 KiB per multicart game, or 128 KiB for a single ROM."),
        _ => Mbc5Text("slot_unavailable", "此槽当前不可用，请先添加菜单或调整游戏3。", "This slot is unavailable; add a menu or adjust Game 3 first."),
    };

    private void RefreshMbc5Grid(int selectedSlot = -1)
    {
        if (InvokeRequired)
        {
            Invoke(new Action<int>(RefreshMbc5Grid), selectedSlot);
            return;
        }
        if (rebuildingMbc5Grid) return;
        rebuildingMbc5Grid = true;
        dataGridViewRoms.SuspendLayout();
        try
        {
            HandleMbc5ProfileSelection();
            if (mbc5ColumnVisibility.Count == 0)
                foreach (DataGridViewColumn column in dataGridViewRoms.Columns)
                    mbc5ColumnVisibility[column.Name] = column.Visible;
            foreach (string name in new[] { "Source", "Kind", "GbcDedicatedSave" })
                dataGridViewRoms.Columns[name]!.Visible = false;
            dataGridViewRoms.Columns["Order"]!.HeaderText = Mbc5Text("slot", "固定槽位", "Fixed Slot");
            dataGridViewRoms.Columns["HeaderTitle"]!.HeaderText = Mbc5Text("rom_size", "ROM大小", "ROM Size");
            dataGridViewRoms.Columns["AllocSize"]!.HeaderText = Mbc5Text("slot_capacity", "槽容量上限", "Slot Capacity");
            dataGridViewRoms.Columns["SaveType"]!.HeaderText = Mbc5Text("save_capacity", "存档空间", "Save Capacity");
            dataGridViewRoms.Columns["PatchStatus"]!.HeaderText = Mbc5Text("layout_hint", "布局说明", "Layout Hint");
            dataGridViewRoms.Columns["SpiSlot"]!.HeaderText = Mbc5Text("nor_offset", "NOR起点", "NOR Offset");
            dataGridViewRoms.Columns["SaveStatus"]!.HeaderText = Mbc5Text("slot_hint", "槽位状态", "Slot Status");
            dataGridViewRoms.ReadOnly = false;
            dataGridViewRoms.Rows.Clear();
            int visibleSlots = Mbc5VisibleSlotCount;
            bool singleOnly = ActiveMbc5Layout.GameOneExceedsMenuLimit;
            for (int slot = 0; slot < visibleSlots; slot++)
            {
                Mbc5SlotDefinition definition = ActiveMbc5Layout.GetSlot(slot);
                Mbc5SlotContent? content = ActiveMbc5Layout.GetContent(slot);
                bool available = definition.Enabled && !(slot == 0 && singleOnly);
                string reason = definition.Enabled ? string.Empty : Mbc5Text("merged_into_game3", "已并入游戏3", "Merged into Game 3");
                string hint = singleOnly ? string.Empty : slot == 3 && ActiveMbc5Layout.HasMenu && !IsMbc5MaxMode()
                    ? Mbc5Text("game3_hint", "超过2M将占用第四槽", "Above 2 MiB occupies Game 4")
                    : slot == 0 ? Mbc5Text("menu_hint", IsMbc5MaxMode() ? "需使用匹配的16in1菜单" : "需使用匹配的3/4in1菜单", IsMbc5MaxMode() ? "Use a matching 16in1 menu" : "Use a matching 3/4in1 menu") : string.Empty;
                string state = !available ? Mbc5Text("disabled", "不可用", "Unavailable")
                    : content is null ? Mbc5Text("empty", "可添加", "Empty")
                    : !ReferenceEquals(content, ActiveMbc5AppliedLayout?.GetContent(slot)) ? T("value", "row_state_pending", "Pending")
                    : content.Source == "cart" ? T("value", "row_state_cart", "On Cart") : T("value", "source_file", "File");
                string title = content?.Title ?? Mbc5Text("not_added", "未添加", "Not added");
                if (slot == 0 && content is null)
                    title = singleOnly ? ShellText("仅限单卡", "Single game only") : ShellText("点击添加菜单", "Click to add a menu");
                else if (available && content is null)
                    title = GbaCardText("add_game_hint", "点击添加游戏", "Click to add a game");
                int rowIndex = dataGridViewRoms.Rows.Add(Mbc5SlotName(slot), state,
                    content?.Source ?? string.Empty, slot == 0 ? "Menu" : "Game", title,
                    content is null ? "—" : FormatMbc5Size(content.Data.Length),
                    available ? "≤ " + FormatMbc5Size(definition.CapacityBytes) : "—",
                    slot == 0 || !definition.Enabled ? "—" : FormatMbc5Size(definition.SaveCapacityBytes), false, hint,
                    available && (slot != 0 || content is not null) ? $"0x{definition.OffsetBytes:X6}" : "—", reason);
                DataGridViewRow row = dataGridViewRoms.Rows[rowIndex];
                row.Tag = slot;
                row.ReadOnly = !definition.Enabled || content is null;
                row.Height = 46;
                row.DefaultCellStyle.BackColor = available ? slot == 0 ? Color.FromArgb(230, 241, 252) : Color.White : Color.FromArgb(235, 235, 235);
                row.DefaultCellStyle.ForeColor = available ? Color.FromArgb(35, 45, 60) : Color.Gray;
                if (!available)
                {
                    row.DefaultCellStyle.SelectionBackColor = Color.FromArgb(210, 210, 210);
                    row.DefaultCellStyle.SelectionForeColor = Color.FromArgb(85, 85, 85);
                }
                row.Cells["SaveStatus"].Style.Font = dataGridViewRoms.Font;
                foreach (DataGridViewCell cell in row.Cells)
                    cell.ToolTipText = string.Join("\n", new[] { reason, hint, content?.Source, Mbc5LayoutDescription() }.Where(text => !string.IsNullOrWhiteSpace(text)));
                if (slot == 0 && available) BindWorkspaceMenuRow(row, content, RomTitlePlatform.GbGbc, RomTitleLayout.FixedMulticart);
                else if (slot == 0) row.Cells["Title"].ToolTipText = Mbc5SingleGameHint;
                else if (definition.Enabled && content is not null)
                    BindMbc5RomTitle(row, slot, content, ActiveMbc5Layout.HasMenu);
            }
            if (singleOnly)
            {
                var note = dataGridViewRoms.Rows[dataGridViewRoms.Rows.Add()];
                note.Tag = Mbc5SingleGameHintTag;
                note.ReadOnly = true;
                note.Cells["Title"].Value = Mbc5SingleGameHint;
                foreach (DataGridViewCell cell in note.Cells) cell.ToolTipText = Mbc5SingleGameHint;
            }
            groupBoxList.Text = Mbc5ProfileName + " · " + Mbc5LayoutDescription();
            int gameCount = Enumerable.Range(1, ActiveMbc5Layout.NumberOfSlots - 1)
                .Count(slot => ActiveMbc5Layout.GetContent(slot) is not null);
            labelRomCountValue.Text = labelMenuItemCountValue.Text = gameCount.ToString();
            labelMenuTitleValue.Text = ActiveMbc5Layout.GetContent(0)?.Title ?? T("ui", "not_detected", "Not Detected");
            int selection = selectedSlot >= 0 && selectedSlot < visibleSlots ? selectedSlot : 1;
            dataGridViewRoms.ClearSelection();
            dataGridViewRoms.Rows[selection].Selected = true;
            dataGridViewRoms.CurrentCell = dataGridViewRoms.Rows[selection].Cells["Title"];
            ResizeMbc5Rows();
            if (menuExportMbc5Image is null)
            {
                menuExportMbc5Image = new ToolStripMenuItem();
                menuExportMbc5Image.Click += async (_, _) => await RunUiActionSafelyAsync(() => ExportMbc5ImageAsync());
                menuRom.DropDownItems.Add(menuExportMbc5Image);
            }
            RefreshMbc5Preview();
            UpdateAdaptiveLayout();
            UpdateActionButtons(isBusy);
        }
        finally
        {
            dataGridViewRoms.ResumeLayout();
            rebuildingMbc5Grid = false;
            ResizeMbc5Rows();
        }
    }

    private void RestoreMbc5GridColumns()
    {
        if (mbc5ColumnVisibility.Count == 0)
            return;
        foreach ((string name, bool visible) in mbc5ColumnVisibility)
            dataGridViewRoms.Columns[name]!.Visible = visible;
        mbc5ColumnVisibility.Clear();
        buttonQueueAdd.Text = T("ui", "queue_add_rom", "Add ROM");
        buttonQueueClear.Text = T("ui", "queue_clear", "Clear Queue");
        if (menuExportMbc5Image is not null)
            menuExportMbc5Image.Visible = false;
        RefreshGridHeaders();
    }

    private void DrawMbc5SingleGameHint(object? sender, DataGridViewRowPostPaintEventArgs e)
    {
        if (!ReferenceEquals(dataGridViewRoms.Rows.SharedRow(e.RowIndex).Tag, Mbc5SingleGameHintTag)) return;
        var bounds = e.RowBounds;
        bounds.Height--;
        e.Graphics.FillRectangle(SystemBrushes.Info, bounds);
        bounds.Inflate(-10, 0);
        TextRenderer.DrawText(e.Graphics, Mbc5SingleGameHint, dataGridViewRoms.Font, bounds, SystemColors.InfoText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private int SelectedMbc5Slot() => dataGridViewRoms.SelectedRows.Count == 0 ? 1 :
        dataGridViewRoms.SelectedRows[0].Tag is int slot && slot < Mbc5VisibleSlotCount ? slot : -1;

    private void RenameMbc5SlotRomTitle(DataGridViewCell cell, int slot, Mbc5SlotContent content, string editedTitle, string originalTitle)
    {
        if (string.Equals(editedTitle, originalTitle, StringComparison.Ordinal)) return;

        string title = editedTitle.Trim();
        if (title.Length == 0)
        {
            cell.Value = originalTitle;
            return;
        }

        int maxLength = GameBoyRomHeaderService.GetFixedSlotWritableTitleLength(content.Data.Span);
        if (title.Length > maxLength || title.Any(character => character is < ' ' or > '~'))
        {
            cell.Value = originalTitle;
            string message = Tf("mbc5", "rom_title_invalid",
                "The ROM header title accepts up to {0} printable ASCII characters.", maxLength);
            labelStatus.Text = message;
            AppendLog(message);
            return;
        }

        title = title.ToUpperInvariant();
        if (string.Equals(title, originalTitle, StringComparison.Ordinal))
        {
            cell.Value = originalTitle;
            return;
        }

        Mbc5SlotContent renamed = content.WithRomTitle(title);
        if (!ActiveMbc5Layout.TrySet(slot, renamed, out Mbc5LayoutError error))
        {
            cell.Value = originalTitle;
            throw new InvalidOperationException(Mbc5ErrorMessage(error));
        }

        BindMbc5RomTitle(cell.OwningRow!, slot, renamed, ActiveMbc5Layout.HasMenu);
        if (ActiveMbc5AppliedLayout?.GetContent(slot) is { } applied &&
            (ReferenceEquals(content, applied) ||
             mbc5TitleEditSources.TryGetValue(content, out var source) && ReferenceEquals(source, applied)))
            mbc5TitleEditSources.Add(renamed, applied);
        if (slot == 0)
        {
            Services.AppConfigService.RememberFixedSlotMenu(Mbc5MaxMenuIdentity.GetStandardMenuIdentity(renamed.Data.Span));
            labelMenuTitleValue.Text = title;
        }
        cell.Value = title;
        if (content.Source == "cart")
            cell.OwningRow!.Cells["State"].Value = T("value", "row_state_pending", "Pending");
        UpdateMbc5ActionButtons(isBusy);
        AppendLog(Tf("mbc5", "rom_title_updated", "ROM header title updated and checksums recalculated: {0}", title));
    }

    private bool CanWriteMbc5Image()
    {
        if (!IsMbc5FixedSlotMode() ||
            GetSelectedBeggarCartMode() != BeggarCartMode.Gb || !HasActiveScanResult() ||
            currentScanResult is not { IsBeggarMaxGbcMode: true })
            return false;

        // 盖中盖口径：不设任何读数失败门槛，容量与扇区表在烧录时现场重读 CFI。
        return true;
    }

    private void UpdateMbc5ActionButtons(bool busy)
    {
        bool idle = !busy && !isAnalyzingQueueImports;
        int selected = SelectedMbc5Slot();
        bool enabled = selected >= 0 && ActiveMbc5Layout.GetSlot(selected).Enabled;
        bool occupied = enabled && ActiveMbc5Layout.GetContent(selected) is not null;
        menuRom.Enabled = menuCartridge.Enabled = true;
        menuSave.Enabled = false;
        buttonScan.Enabled = idle && !string.IsNullOrWhiteSpace(GetSelectedPortName());
        menuScan.Enabled = buttonScan.Enabled;
        bool maxMode = IsMbc5MaxMode();
        buttonQueueAdd.Enabled = menuAddRom.Enabled = idle && (maxMode ? FindEmptyMbc5GameSlot() >= 0 : enabled);
        buttonQueueAdd.Text = menuAddRom.Text = selected == 0 && !maxMode
            ? Mbc5Text("add_menu", "添加菜单", "Add Menu")
            : Mbc5Text("add_game", "添加游戏", "Add Game");
        buttonQueueRemove.Enabled = menuRemoveSelectedRom.Enabled = idle && occupied;
        buttonQueueClear.Enabled = menuClearRomQueue.Enabled = idle && ActiveMbc5Layout.HasContent;
        buttonQueueClear.Text = menuClearRomQueue.Text = maxMode
            ? T("ui", "clear_workspace", "Clear Workspace") : Mbc5Text("clear_slots", "清空槽位", "Clear Slots");
        SetStartBurnEnabled(activeBurnCancellation is not null ? !isBurnCancellationRequested : idle && ActiveMbc5LayoutChanged);
        buttonQueueBurn.Text = menuStartBurn.Text = activeBurnCancellation is not null ? T("ui", "cancel_burn", "Cancel")
            : maxMode ? T("ui", "queue_burn", "Start Burn") : CanWriteMbc5Image()
            ? Mbc5Text("burn_image", "烧录完整ROM", "Burn Full ROM") : Mbc5Text("export_image", $"导出完整{Mbc5ImageSize} ROM", $"Export Full {ActiveMbc5Layout.ImageCapacityBytes / Mbc5EightMiBLayout.MiB} MiB ROM");
        menuReplaceSelectedRom.Enabled = menuItemReplaceRom.Enabled = idle && enabled;
        menuExportSelectedRom.Enabled = menuItemExportRom.Enabled = idle && occupied;
        foreach (ToolStripMenuItem item in new[] { menuUpdateMenu, menuReplaceMenuFile, menuRepairMenu, menuUpdateBackground, menuEraseConfig, menuDetectMagic, menuUnlockPpb, menuPendingGbaCovers, menuDeleteSelectedMapping, menuItemDeleteMapping, menuExportSelectedSave, menuImportSelectedSave, menuClearSelectedSave, menuExportChipSave, menuImportChipSave, menuClearChipSave, menuItemExportSave, menuItemImportSave, menuItemClearSave, menuItemExportChipSaveContext, menuItemImportChipSaveContext, menuItemClearChipSaveContext, menuFragmentTest })
            item.Enabled = false;
        menuEraseEntireNor.Enabled = idle && CanEraseEntireNorCurrentScan(out _);
        menuUnlockPpb.Enabled = idle && CanUnlockPpbCurrentScan(out _);
        menuRefreshPorts.Enabled = menuExit.Enabled = idle;
        if (menuFcTools is not null) menuFcTools.Visible = false;
        comboBoxBurnProfileMode.Enabled = idle && burnProfileModeOptions.Count > 0;
        checkBoxWaitcntPatch.Enabled = comboBoxGbaMenu.Enabled = comboBoxGbcMenuLanguage.Enabled = false;
        dataGridViewRoms.Enabled = groupBoxList.Enabled = !busy;
        UpdateNativeSaveCommands(idle, selected > 0 && occupied);
        if (menuExportMbc5Image is not null)
        {
            menuExportMbc5Image.Visible = true;
            menuExportMbc5Image.Text = Mbc5Text("export_image", $"导出完整{Mbc5ImageSize} ROM", $"Export Full {ActiveMbc5Layout.ImageCapacityBytes / Mbc5EightMiBLayout.MiB} MiB ROM");
            menuExportMbc5Image.Enabled = idle && ActiveMbc5Layout.HasContent;
        }
        UpdateProgrammerModeSelectorUi(idle);
        labelScanMethodValue.Text = Mbc5Text("scan_method", "GB NOR固定槽位扫描", "GB NOR fixed-slot scan");
        if (idle) labelStatus.Text = Mbc5LayoutDescription();
    }

    private int FindEmptyMbc5GameSlot()
    {
        bool Available(int slot) => ActiveMbc5Layout.GetSlot(slot).Enabled && ActiveMbc5Layout.GetContent(slot) is null;
        int selected = SelectedMbc5Slot();
        if (selected > 0 && Available(selected)) return selected;
        return Enumerable.Range(1, Mbc5VisibleSlotCount - 1).FirstOrDefault(Available, -1);
    }

    private Task SelectMbc5FilesAsync() => SelectMbc5SlotFilesAsync(SelectedMbc5Slot());

    private bool CanImportMbc5Slot(int slot)
    {
        if (slot < 0 || slot >= Mbc5VisibleSlotCount || !ActiveMbc5Layout.GetSlot(slot).Enabled) return false;
        if (slot != 0 || !ActiveMbc5Layout.GameOneExceedsMenuLimit) return true;
        MessageBox.Show(this, Mbc5SingleGameHint, Mbc5ProfileName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    private Task SelectMbc5SlotFilesAsync(int slot)
    {
        if (isBusy || isAnalyzingQueueImports || !CanImportMbc5Slot(slot))
            return Task.CompletedTask;
        using var dialog = new OpenFileDialog
        {
            Title = Mbc5SlotName(slot), Filter = "GB/GBC ROM (*.gb;*.gbc)|*.gb;*.gbc", Multiselect = slot != 0,
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? AddMbc5FilesAsync(dialog.FileNames, slot) : Task.CompletedTask;
    }

    private Mbc5SlotContent ReadMbc5File(string path, bool menuSlot, int capacity, bool maxMode, string? displayName = null)
    {
        FileInfo file = new(path);
        if (file.Length < 0x150 || file.Length > capacity)
            throw new InvalidOperationException(Mbc5Text("invalid_rom", $"文件必须是包含有效头部的GB/GBC ROM，大小不能超过{Mbc5ImageSize}。", $"Use a GB/GBC ROM with a valid header, no larger than {Mbc5ImageSize}."));
        string label = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileName(path) : displayName;
        byte[] bytes = File.ReadAllBytes(path);
        if (menuSlot && maxMode && Mbc5MaxMenuIdentity.IsKnownExtendedMenu(bytes))
            return new(bytes, bytes.Length, 0, label, label);
        string stagedPath = path;
        if (!PrepareGbRomForImport(label, ref stagedPath, ref bytes, maxAddressableBytes: capacity, padMinimum32KiBWhenUnrepaired: !menuSlot))
            throw new OperationCanceledException();
        var metadata = GameBoyRomHeaderService.Read(stagedPath, bytes);
        return new(bytes, checked((int)Math.Max(bytes.Length, metadata.EffectiveRomSizeBytes)), metadata.EffectiveRamBankCount * 0x2000,
            label, label);
    }

    private bool Mbc5GameOneRequiresSmallerRom(Mbc5EightMiBLayout layout, int slot, long size)
    {
        if (slot != 1 || size <= Mbc5EightMiBLayout.MiB) return false;
        // 移除菜单只改变草稿，已分析的卡内菜单仍在原位。
        return layout.HasMenu || (HasActiveScanResult() && mbc5ScannedSaveLayout?.HasMenu == true);
    }

    private void ShowMbc5GameOneLimit()
    {
        MessageBox.Show(this, ShellText(
            "已有合卡菜单，游戏 1 最多可放 1 MiB。请更换为不超过 1 MiB 的 ROM。",
            "A multicart menu is present. Please choose a ROM of 1 MiB or less for Game 1."),
            Mbc5SlotName(1), MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async Task AddMbc5FilesAsync(IEnumerable<string> paths, int? targetSlot = null)
    {
        if (isBusy || isAnalyzingQueueImports) return;
        string[] files = paths.ToArray();
        int slot = targetSlot ?? (IsMbc5MaxMode() ? FindEmptyMbc5GameSlot() : SelectedMbc5Slot());
        if (slot < 0)
            throw new InvalidOperationException(Mbc5Text("no_slot", "没有足够的可用槽位，本次文件未加入。", "Not enough available slots; this batch was not added."));
        if (files.Length == 0 || !CanImportMbc5Slot(slot)) return;
        if (slot == 1 && Mbc5GameOneRequiresSmallerRom(ActiveMbc5Layout, slot, new FileInfo(files[0]).Length))
        {
            ShowMbc5GameOneLimit();
            return;
        }
        int firstSlot = slot;
        Mbc5EightMiBLayout proposed = ActiveMbc5Layout.Snapshot();
        int capacity = proposed.ImageCapacityBytes;
        bool maxMode = proposed.IsMaxThirtyTwoMiB;
        SetBusy(true, Mbc5Text("loading", "正在读取ROM…", "Reading ROM…"));
        try
        {
            Mbc5SlotContent[] contents = await Task.Run(() => files.Select((path, index) => ReadMbc5File(path, slot == 0 && index == 0, capacity, maxMode)).ToArray());
            foreach (Mbc5SlotContent content in contents)
            {
                if (Mbc5GameOneRequiresSmallerRom(proposed, slot, content.AddressableSizeBytes))
                {
                    ShowMbc5GameOneLimit();
                    return;
                }
                if (!proposed.GetSlot(slot).Enabled)
                    throw new InvalidOperationException(Mbc5ErrorMessage(Mbc5LayoutError.FourthSlotUnavailable));
                if (!proposed.TrySet(slot, content, out Mbc5LayoutError error))
                    throw new InvalidOperationException(Mbc5ErrorMessage(error));
                if (!ReferenceEquals(content, contents[^1]))
                {
                    slot = Enumerable.Range(slot + 1, proposed.NumberOfSlots - slot - 1).FirstOrDefault(index => proposed.GetSlot(index).Enabled && proposed.GetContent(index) is null, -1);
                    if (slot < 0) throw new InvalidOperationException(Mbc5Text("no_slot", "没有足够的可用槽位，本次文件未加入。", "Not enough available slots; this batch was not added."));
                }
            }
            if (ActiveMbc5Layout.GetContent(firstSlot) is not null && MessageBox.Show(this,
                Mbc5Text("replace_confirm", "替换选中槽的工作区内容？此时不会写入卡带。", "Replace this workspace slot? This does not write to the cartridge."),
                Mbc5SlotName(firstSlot), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            ActiveMbc5Layout = proposed;
        }
        finally
        {
            SetBusy(false, Mbc5LayoutDescription());
            RefreshMbc5Grid(slot);
        }
    }

    private void RemoveMbc5Slot()
    {
        if (isBusy) return;
        int slot = SelectedMbc5Slot();
        if (slot < 0) return;
        if (!ActiveMbc5Layout.TrySet(slot, null, out Mbc5LayoutError error))
        {
            MessageBox.Show(this, Mbc5ErrorMessage(error), Mbc5SlotName(slot), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        RefreshMbc5Grid(slot);
    }

    private void ClearMbc5Slots()
    {
        if (isBusy || MessageBox.Show(this, Mbc5Text("clear_confirm", $"清空{ActiveMbc5Layout.NumberOfSlots}个工作区槽位？不会擦除卡带。", "Clear all workspace slots? The cartridge will not be erased."),
            Mbc5ProfileName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        ActiveMbc5Layout.Clear();
        RefreshMbc5Grid();
    }

    private async Task ExportMbc5ImageAsync(bool allowEmpty = false)
    {
        if (isBusy || (!allowEmpty && !ActiveMbc5Layout.HasContent)) return;
        using var dialog = new SaveFileDialog { Filter = "GB ROM (*.gb)|*.gb", FileName = $"MBC5_{Mbc5ImageSize}.gb" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        byte[] image = ActiveMbc5Layout.BuildImage();
        SetBusy(true, Mbc5Text("exporting", "正在导出完整ROM…", "Exporting full ROM…"));
        try { await File.WriteAllBytesAsync(dialog.FileName, image); }
        finally { SetBusy(false, Mbc5LayoutDescription()); }
        AppendLog(Mbc5Text("export_done", $"已导出完整{Mbc5ImageSize} ROM，空白和预留区域填充FF；可交给其他烧录器完整烧录。", $"Exported a full {Mbc5ImageSize} ROM, with unused areas filled with FF, for whole-image programming."));
    }

    private async Task ExportMbc5SlotAsync()
    {
        if (isBusy || SelectedMbc5Slot() < 0 || ActiveMbc5Layout.GetContent(SelectedMbc5Slot()) is not { } content) return;
        using var dialog = new SaveFileDialog { Filter = "GB ROM (*.gb)|*.gb", FileName = Mbc5SlotName(SelectedMbc5Slot()) + ".gb" };
        if (dialog.ShowDialog(this) == DialogResult.OK) await File.WriteAllBytesAsync(dialog.FileName, content.Data.ToArray());
    }

    private byte[] ReadMbc5ImageFromDevice(WaterDeviceProtocol protocol, int capacity)
    {
        if (protocol.GbLinkGbc is { } link) link.UseMbcx = capacity == 0x2000000;
        byte[] image = new byte[capacity];
        int selectedBank = -1;
        try
        {
            for (int bank = 0; bank < image.Length / Mbc5EightMiBWriter.BankBytes; bank++)
                ReadBeggarMaxSectorImage(protocol, bank * Mbc5EightMiBWriter.BankBytes, Mbc5EightMiBWriter.BankBytes, ref selectedBank)
                    .CopyTo(image, bank * Mbc5EightMiBWriter.BankBytes);
            return image;
        }
        finally
        {
            if (!TrySwitchBeggarMaxRomBank(protocol, 0)) throw new IOException("Could not restore ROM bank 0.");
        }
    }

    private void LoadMbc5ScanImage(byte[] image)
    {
        Mbc5EightMiBLayout proposed = IsMbc5MaxMode() ? new Mbc5MaxThirtyTwoMiBLayout() : new Mbc5EightMiBLayout();
        if (image.Length != proposed.ImageCapacityBytes) throw new InvalidDataException("Fixed-slot image capacity does not match the selected profile.");
        bool hasMenu = false;
        Mbc5SlotContent? first;
        if (IsMbc5MaxMode() && Mbc5MaxMenuIdentity.IsKnownExtendedMenu(image.AsSpan(0, 0x8000)))
        {
            first = new(image.AsSpan(0, 0x8000).ToArray(), 0x8000, 0, "MoriMENU 16in1 EX", "cart");
            hasMenu = true;
        }
        else if (TryReadMbc5CartContent(image, 0, proposed.ImageCapacityBytes, out first))
            hasMenu = first!.Title.Equals("MULTICARTLDR", StringComparison.OrdinalIgnoreCase) ||
                Services.AppConfigService.HasFixedSlotMenu(Mbc5MaxMenuIdentity.GetStandardMenuIdentity(first.Data.Span));
        if (hasMenu)
        {
            if (!proposed.TrySet(0, first, out Mbc5LayoutError menuError))
                throw new InvalidOperationException(Mbc5ErrorMessage(menuError));
            for (int slot = 1; slot < proposed.NumberOfSlots; slot++)
            {
                Mbc5SlotDefinition definition = proposed.GetSlot(slot);
                if (definition.Enabled && TryReadMbc5CartContent(image, definition.OffsetBytes, definition.CapacityBytes, out Mbc5SlotContent? content) &&
                    !proposed.TrySet(slot, content, out Mbc5LayoutError error))
                    throw new InvalidOperationException(Mbc5ErrorMessage(error));
            }
        }
        else if (first is not null && !proposed.TrySet(1, first, out Mbc5LayoutError error))
            throw new InvalidOperationException(Mbc5ErrorMessage(error));
        ActiveMbc5Layout = proposed;
        mbc5ScannedSaveLayout = proposed.Snapshot();
        ActiveMbc5AppliedLayout = mbc5ScannedSaveLayout;
    }

    private static bool TryReadMbc5CartContent(byte[] image, int offset, int capacity, out Mbc5SlotContent? content)
    {
        content = null;
        if (image[offset + 0x148] is not (<= 8 or 0x52 or 0x53 or 0x54)) return false;
        var metadata = GameBoyRomHeaderService.Read("cartridge.gb", image.AsSpan(offset, 0x150));
        if (!metadata.HasValidNintendoLogo) return false;
        int size = checked((int)metadata.DeclaredRomSizeBytes);
        if (size < 0x8000 || size > capacity) throw new InvalidOperationException("The cartridge header exceeds its fixed slot; back up the full ROM before editing.");
        var rom = image.AsSpan(offset, size);
        content = new(rom.ToArray(), size, metadata.EffectiveRamBankCount * 0x2000, GameBoyRomHeaderService.ReadFixedSlotRomTitle(rom), "cart");
        return true;
    }

    private async Task HandleMbc5PrimaryActionAsync()
    {
        if (activeBurnCancellation is not null) { RequestActiveBurnCancellation(); return; }
        if (isBusy || !ActiveMbc5LayoutChanged) return;
        if (!CanWriteMbc5Image())
        {
            if (IsMbc5MaxMode())
                throw new InvalidOperationException(T("error", "select_and_scan_first", "Please select and scan the current cart first."));
            await ExportMbc5ImageAsync(allowEmpty: true);
            return;
        }
        if (mbc5LoadedScanImage is { } originalImage && GetMbc5HeaderTitleWrites() is { Count: > 0 } titleWrites)
        {
            await BurnMbc5HeaderTitlesAsync(originalImage, titleWrites);
            return;
        }
        if (MessageBox.Show(this, Mbc5Text("burn_confirm", $"将全擦除{Mbc5ImageSize} NOR并烧录当前固定槽位布局。未加入工作区的旧ROM会被清除，SRAM存档不擦除。\n\n请确认卡带已安装匹配的{(IsMbc5MaxMode() ? "MBC5 MAX 16in1" : "MBC5 3/4in1")}固件。继续？", $"Erase the entire {Mbc5ImageSize} NOR and write this layout? Old ROMs absent from the workspace will be erased; SRAM is not erased.\n\nConfirm matching fixed-slot firmware before continuing."),
            Mbc5ProfileName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        byte[] image = ActiveMbc5Layout.BuildImage();
        WaterCartScanResult scan = currentScanResult!;
        string port = GetSelectedPortName()!;
        using var cancellation = new CancellationTokenSource();
        activeBurnCancellation = cancellation;
        isBurnCancellationRequested = false;
        SetBusy(true, Mbc5Text("burning", "正在完整擦写…", "Erasing and writing…"));
        try
        {
            await Task.Run(() => WriteMbc5ImageOnDevice(port, scan, image, cancellation.Token));
            ActiveMbc5AppliedLayout = ActiveMbc5Layout.Snapshot();
            RefreshMbc5Grid(SelectedMbc5Slot());
            AppendLog(Mbc5Text("written", $"完整{Mbc5ImageSize} ROM写入完成。", $"The full {Mbc5ImageSize} ROM was written."));
        }
        finally
        {
            activeBurnCancellation = null;
            isBurnCancellationRequested = false;
            currentScanResult = null;
            lastScannedPortName = string.Empty;
            SetBusy(false, Mbc5Text("rescan", "操作结束，请重新扫描卡带。", "Operation ended; rescan the cartridge."));
        }
    }

    private List<(int Address, Mbc5SlotContent Content)>? GetMbc5HeaderTitleWrites()
    {
        if (ActiveMbc5AppliedLayout is not { } applied) return null;
        var layout = ActiveMbc5Layout;
        List<(int Address, Mbc5SlotContent Content)> writes = [];
        for (int slot = 0; slot < layout.NumberOfSlots; slot++)
        {
            var content = layout.GetContent(slot);
            var original = applied.GetContent(slot);
            if (ReferenceEquals(content, original)) continue;
            if (content is null || !mbc5TitleEditSources.TryGetValue(content, out var source) || !ReferenceEquals(source, original))
                return null;
            writes.Add((layout.GetSlot(slot).OffsetBytes, content));
        }
        return writes;
    }

    private async Task BurnMbc5HeaderTitlesAsync(byte[] originalImage, List<(int Address, Mbc5SlotContent Content)> writes)
    {
        string title = ShellText("ROM 头标题", "ROM header titles");
        if (MessageBox.Show(this, ShellText("写入固定槽位的 ROM 头标题并擦写其所在扇区？",
            "Write the ROM header titles to the fixed slots and rewrite their flash sectors?"),
            title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

        var scan = currentScanResult!;
        string port = GetSelectedPortName()!;
        using var cancellation = new CancellationTokenSource();
        activeBurnCancellation = cancellation;
        isBurnCancellationRequested = false;
        SetBusy(true, title);
        bool succeeded = false;
        try
        {
            await Task.Run(() =>
            {
                using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
                OpenProgrammerProtocol(protocol, ProgrammerKind.BeggarLegacy);
                var geometry = GbcCfiSectorMap.UseMeasuredGeometry(scan.Geometry, originalImage.Length);
                var sectors = BuildMbc5TitleSectors(originalImage, writes, geometry.Sectors);
                BeginMeasuredProgress(title, sectors.Values.Sum(data => data.Length * 2L), sectors.Count * 2);
                int bank = -1;
                foreach (var (address, data) in sectors)
                {
                    RewriteBeggarMaxSectorWithBank(protocol, address, data,
                        scan.Geometry.CopyForWrite(geometry.DeviceSizeBytes, data.Length), title, ref bank, cancellation.Token);
                    data.CopyTo(originalImage, address);
                }
                if (!TrySelectBeggarMaxRomBank(protocol, 0, ref bank))
                    throw new IOException(ShellText("无法回到 ROM bank 0。", "Could not restore ROM bank 0."));
                CompleteGbaRomProgress(protocol);
            });
            succeeded = true;
            foreach (var (_, content) in writes) mbc5TitleEditSources.Remove(content);
            ActiveMbc5AppliedLayout = mbc5ScannedSaveLayout = ActiveMbc5Layout.Snapshot();
            RefreshMbc5Grid(SelectedMbc5Slot());
            AppendLog(ShellText("固定槽位 ROM 头标题已写入。", "Fixed-slot ROM header titles written."));
        }
        finally
        {
            activeBurnCancellation = null;
            isBurnCancellationRequested = false;
            if (!succeeded)
            {
                AbortMeasuredProgress();
                currentScanResult = null;
                lastScannedPortName = string.Empty;
            }
            SetBusy(false, succeeded ? title : string.Empty);
        }
    }

    private static SortedDictionary<int, byte[]> BuildMbc5TitleSectors(byte[] originalImage,
        List<(int Address, Mbc5SlotContent Content)> writes, IReadOnlyList<(int Offset, int Size)> sectorMap)
    {
        SortedDictionary<int, byte[]> sectors = [];
        foreach (var (address, content) in writes)
        {
            int titleAddress = address + 0x134;
            var (offset, size) = sectorMap.First(sector => sector.Offset <= titleAddress && titleAddress + 0x1C <= sector.Offset + sector.Size);
            if (!sectors.TryGetValue(offset, out var data))
                sectors.Add(offset, data = originalImage.AsSpan(offset, size).ToArray());
            content.Data.Span.Slice(0x134, 0x1C).CopyTo(data.AsSpan(titleAddress - offset));
        }
        return sectors;
    }

    private void WriteMbc5ImageOnDevice(string port, WaterCartScanResult expected, byte[] image, CancellationToken cancellationToken) =>
        WriteGbcImageOnDevice(port, expected, image, cancellationToken);

    private void WriteGbcImageOnDevice(
        string port,
        WaterCartScanResult expected,
        byte[] image,
        CancellationToken cancellationToken,
        bool isRtcSingleGame = false,
        int? sourceRomBytes = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
        protocol.GbcProgramLimit = expected.Geometry.ByteProgramLimit;
        OpenProgrammerProtocol(protocol, ProgrammerKind.BeggarLegacy);
        // 现场读数为空时，按所选镜像的布局擦写。
        GbcCfiBurnGeometry burn = ReadGbcBurnGeometry(protocol, expected.Geometry, image.Length);
        if (protocol.GbLinkGbc is { } link) link.UseMbcx = !isRtcSingleGame && burn.DeviceSizeBytes == 0x2000000;
        IReadOnlyList<(int Offset, int Size)> sectors = burn.Sectors;
        byte[] writeImage = image;
        if (isRtcSingleGame)
        {
            var (rtcSectors, rtcWriteLen) = GbcRtcRomValidator.ResolveRtcWriteWindow(
                burn.Sectors, burn.DeviceSizeBytes, sourceRomBytes ?? image.Length, image.Length);
            sectors = rtcSectors;
            if (rtcWriteLen < image.Length)
                writeImage = image[..rtcWriteLen];
            if (writeImage.Length > burn.DeviceSizeBytes)
                throw new InvalidOperationException(ClientText.T("client", "gb_image_exceeds_nor", "The image is larger than the available NOR capacity."));
            AppendLog(ShellText(
                $"MBC3/MBC30 写入窗口：0x000000-0x{writeImage.Length - 1:X6}（{sectors.Count} 个扇区，避免 8 位 Bank 回卷重复擦除）。",
                $"MBC3/MBC30 write window: 0x000000-0x{writeImage.Length - 1:X6} ({sectors.Count} sector(s), preventing 8-bit bank wrap-around erase)."));
        }
        else if (image.Length > burn.DeviceSizeBytes)
        {
            // 盖中盖用 CFI 解析出的容量判断是否有足够的 Flash 空间。
            throw new InvalidOperationException(ClientText.T("client", "gb_image_exceeds_nor", "The image is larger than the available NOR capacity."));
        }
        const string title = "GB/GBC NOR";
        int banks = writeImage.Length / GbcNorImageWriter.BankBytes;
        int total = checked(sectors.Count + banks);
        BeginMeasuredProgress(title, total, total);
        TimeSpan eraseElapsed = TimeSpan.Zero;
        TimeSpan programElapsed = TimeSpan.Zero;
        long programmedBytes = 0;
        int eraseDone = 0;
        int writeDone = 0;
        if (sectors.Count > 0)
        {
            BeginMeasuredProgressPhase(sectors.Count, true, BuildProgressDetailText(title, "progress_phase_erase", "Erase"));
            AppendLog(Tf(
                "log",
                "program_segment_erase_prepare",
                "Erase-before-write: {0} | {1} sector(s)",
                title,
                sectors.Count));
        }
        int selectedBank = -1;
        bool SelectBank(int bank) => TrySelectBeggarMaxRomBank(protocol, bank, ref selectedBank);
        bool programming = false;
        void BeginProgramPhase()
        {
            if (programming) return;
            programming = true;
            BeginMeasuredProgressPhase(banks, false, BuildProgressDetailText(title, "progress_phase_write", "Write"));
            AppendLog(Tf(
                "log",
                "legacy_rom_program_begin",
                "Start writing: {0} | 0x{1:X6}-0x{2:X6} | {3}",
                title,
                0u,
                (uint)Math.Max(0, writeImage.Length - 1),
                FormatMiBSize(writeImage.Length)));
        }
        try
        {
            Action<int, byte[]> programBank = (bank, data) =>
            {
                BeginProgramPhase();
                long bankWriteStart = System.Diagnostics.Stopwatch.GetTimestamp();
                if (protocol.GbLinkGbc is { } agent)
                {
                    selectedBank = -1;
                    for (int offset = 0; offset < data.Length; offset += 2048)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        agent.ProgramBank(bank, offset, data.AsSpan(offset, 2048));
                    }
                    programElapsed += System.Diagnostics.Stopwatch.GetElapsedTime(bankWriteStart);
                    programmedBytes += data.Length;
                    return;
                }
                if (!SelectBank(bank)) throw new IOException("ROM bank selection failed.");
                for (int offset = 0; offset < data.Length; offset += 4096)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!protocol.TryProgramGbcRom((uint)(GetBeggarMaxBankBaseAddress(protocol, bank) + offset), data.AsSpan(offset, 4096).ToArray(), (ushort)burn.BufferWriteBytes, BeggarMaxWriteTimeoutMs))
                        throw new IOException("GB ROM programming failed.");
                }
                if (bank == 0) selectedBank = -1;
                programElapsed += System.Diagnostics.Stopwatch.GetElapsedTime(bankWriteStart);
                programmedBytes += data.Length;
            };
            Action restoreBank = () =>
            {
                if (!SelectBank(0)) throw new IOException("Could not restore ROM bank 0.");
            };
            Action<int, int, string> progress = (_, _, phase) =>
            {
                if (phase == "erase")
                {
                    eraseDone++;
                    int eraseTotal = Math.Max(1, sectors.Count);
                    int logStep = Math.Max(8, (eraseTotal + 15) / 16);
                    if (eraseTotal <= 4 || eraseDone == 1 || eraseDone == eraseTotal || eraseDone % logStep == 0)
                    {
                        AppendProgressLog("gbc-image:erase", Tf(
                            "log",
                            "erase_segment_progress",
                            "Erase | {0}: sector {1}/{2}",
                            title, eraseDone, eraseTotal));
                    }
                }
                else if (phase == "write")
                {
                    BeginProgramPhase();
                    writeDone++;
                    int writeTotal = Math.Max(1, banks);
                    int logStep = Math.Max(8, (writeTotal + 15) / 16);
                    if (writeTotal <= 4 || writeDone == 1 || writeDone == writeTotal || writeDone % logStep == 0)
                    {
                        AppendProgressLog("gbc-image:write", Tf(
                            "log",
                            "program_bank_progress",
                            "Write | {0}: bank {1}/{2}",
                            title, writeDone, writeTotal));
                    }
                }
                AdvanceMeasuredProgress(1, 1);
            };

            Action<int, int> rawEraseSector = CreateGbcSectorEraser(protocol, SelectBank, cancellationToken);
            Action<int, int> eraseSector = (offset, size) =>
            {
                long sectorEraseStart = System.Diagnostics.Stopwatch.GetTimestamp();
                rawEraseSector(offset, size);
                eraseElapsed += System.Diagnostics.Stopwatch.GetElapsedTime(sectorEraseStart);
            };
            GbcNorImageWriter.WriteForSectorMap(writeImage, burn.DeviceSizeBytes, sectors,
                eraseSector, programBank, restoreBank, progress, cancellationToken);
            if (isRtcSingleGame && (sourceRomBytes ?? 0) > 0x200000 && protocol.GbLinkGbc is null)
            {
                byte[] sample1 = new byte[16];
                byte[] sample80 = new byte[16];
                selectedBank = -1;
                if (!SelectBank(0x01) || !protocol.TryReadGbc(0x4000, sample1, BeggarMaxWriteTimeoutMs) ||
                    !SelectBank(0x80) || !protocol.TryReadGbc(0x4000, sample80, BeggarMaxWriteTimeoutMs))
                {
                    throw new IOException(ShellText(
                        "MBC30 4 MiB 回读校验失败：无法读取 Bank 0x01 或 0x80。",
                        "MBC30 4 MiB readback verification failed: could not read bank 0x01 or 0x80."));
                }
                SelectBank(0);
                if (!sample1.AsSpan().SequenceEqual(writeImage.AsSpan(0x4000, 16)) ||
                    !sample80.AsSpan().SequenceEqual(writeImage.AsSpan(0x200000, 16)))
                {
                    throw new IOException(ShellText(
                        "MBC30 4 MiB 寻址校验失败（Bank 0x01 或 Bank 0x80 数据不一致）。该卡带 CPLD 可能仅支持 7 位 MBC3（最大 2 MiB），不支持 MBC30（4 MiB）。",
                        "MBC30 4 MiB addressing verification failed (bank 0x01 or bank 0x80 mismatch). This cartridge CPLD may only support 7-bit MBC3 (max 2 MiB), not MBC30 (4 MiB)."));
                }
                AppendLog(ShellText(
                    "MBC30 4 MiB 寻址校验通过（Bank 0x01 与 Bank 0x80 独立回读一致）。",
                    "MBC30 4 MiB addressing verified (independent bank 0x01 and 0x80 readback matched)."));
            }
            CompleteGbaRomProgress(writeImage.Length, programmedBytes, eraseElapsed, programElapsed);
        }
        catch { AbortMeasuredProgress(); throw; }
    }

    private void RefreshMbc5Preview()
    {
        var bitmap = new Bitmap(144, 112);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        using (var font = new Font("Microsoft YaHei UI", 7.5F))
        using (var pen = new Pen(Color.White, 2F))
        {
            graphics.Clear(Color.FromArgb(245, 248, 252));
            if (!ActiveMbc5Layout.HasMenu)
            {
                graphics.DrawString(ShellText("单卡", "Single ROM") + " · " + Mbc5ImageSize, font, Brushes.Black, 5, 8);
                var game = ActiveMbc5Layout.GetContent(1);
                graphics.FillRectangle(game is null ? Brushes.LightGray : Brushes.LightBlue, 6, 32, 132, 42);
                graphics.DrawString(Mbc5SlotName(1), font, Brushes.Black, 12, 44);
                string size = game is null ? Mbc5Text("not_added", "未添加", "Not added") : FormatMbc5Size(game.Data.Length);
                graphics.DrawString(size, font, Brushes.Black, 6, 81);
            }
            else if (IsMbc5MaxMode())
            {
                graphics.DrawString("16in1 · 1M + 15×2M", font, Brushes.Black, 3, 3);
                for (int slot = 1; slot <= 16; slot++)
                {
                    int x = 4 + ((slot - 1) % 8) * 17;
                    int y = 27 + ((slot - 1) / 8) * 27;
                    using var brush = new SolidBrush(!ActiveMbc5Layout.GetSlot(slot).Enabled ? Color.LightGray : ActiveMbc5Layout.GetContent(slot) is null ? Color.FromArgb(192, 213, 237) : Color.FromArgb(111, 167, 221));
                    graphics.FillRectangle(brush, x, y, 16, 24);
                    graphics.DrawString(slot.ToString(), font, Brushes.Black, x, y + 3);
                }
                graphics.DrawString(Mbc5Text("preview_hint", "菜单预留1M；每游戏32K存档", "Menu: 1 MiB; saves: 32 KiB/game"), font, Brushes.Black, new RectangleF(3, 84, 138, 27));
            }
            else
            {
                graphics.DrawString(ActiveMbc5Layout.IsThreeInOne ? "3in1 · 1+2+4" : "4in1 · 1+2+2+2", font, Brushes.Black, 5, 8);
                int[] slots = ActiveMbc5Layout.IsThreeInOne ? [0, 1, 2, 3] : [0, 1, 2, 3, 4];
                float start = 8;
                foreach (int slot in slots)
                {
                    int size = slot <= 1 ? 1 : slot == 3 && ActiveMbc5Layout.IsThreeInOne ? 4 : 2;
                    float width = size * 16;
                    using var brush = new SolidBrush(slot == 0 ? Color.LightSlateGray : ActiveMbc5Layout.GetContent(slot) is null ? Color.FromArgb(192, 213, 237) : Color.FromArgb(111, 167, 221));
                    graphics.FillRectangle(brush, start, 32, width, 42);
                    graphics.DrawRectangle(pen, start, 32, width, 42);
                    graphics.DrawString((slot == 0 ? "M" : slot.ToString()) + "\n" + size, font, Brushes.Black, new RectangleF(start + 2, 36, width - 2, 36));
                    start += width;
                }
                graphics.DrawString(Mbc5Text("preview_hint", "单位M；M为菜单\n小ROM余量不跨槽共享", "MiB; M = menu\nUnused space is not shared"), font, Brushes.Black, new RectangleF(5, 80, 136, 30));
            }
        }
        Image? previous = pictureBoxMenuBackgroundPreview.Image;
        pictureBoxMenuBackgroundPreview.Image = bitmap;
        previous?.Dispose();
        labelMenuBackgroundPreviewPlaceholder.Visible = false;
        pictureBoxMenuBackgroundPreview.Visible = true;
        tableLayoutMenuBackgroundPreview.Visible = true;
    }
}
