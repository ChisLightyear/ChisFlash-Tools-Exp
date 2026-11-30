namespace ChisFlashWaterClient;

public partial class Form1
{
    private ContextMenuStrip? menuRowContextMenu;
    private string MenuRowContextHint => GbaCardText("replace_menu_hint", "右键替换菜单", "Right-click to replace the menu");

    private void BindWorkspaceMenuRow(DataGridViewRow row, object? menu)
    {
        row.ContextMenuStrip = GetMenuRowContextMenu();
        row.ReadOnly = menu is null;
        row.Cells["GbcDedicatedSave"].ReadOnly = true;

        var titleCell = row.Cells["Title"];
        string hint = menu is null ? MenuRowContextHint :
            GbaCardText("rename_menu_hint", "双击改名，右键替换菜单", "Double-click to rename. Right-click to replace the menu.");
        titleCell.ToolTipText = string.IsNullOrEmpty(titleCell.ToolTipText) ? hint : hint + "\n" + titleCell.ToolTipText;
        if (menu is not null) BindDisplayOnlyTitle(row, menu);
    }

    private ContextMenuStrip GetMenuRowContextMenu()
    {
        if (menuRowContextMenu is not null) return menuRowContextMenu;
        menuRowContextMenu = new ContextMenuStrip(components);
        var changeMenu = new ToolStripMenuItem();
        menuRowContextMenu.Items.Add(changeMenu);
        menuRowContextMenu.Opening += (_, _) =>
        {
            changeMenu.Text = ShellText("替换菜单", "Replace Menu");
            changeMenu.Enabled = !isBusy && !isAnalyzingQueueImports &&
                (IsSelectedGbaMenuRow() || IsSelectedGbcFreeMenuRow() || IsMbc5FixedSlotMode() && SelectedMbc5Slot() == 0);
        };
        changeMenu.Click += async (_, _) => await RunUiActionSafelyAsync(async () =>
        {
            if (isBusy || isAnalyzingQueueImports) return;
            if (IsSelectedGbaMenuRow()) await SelectGbaMenuAsync();
            else if (IsSelectedGbcFreeMenuRow()) SelectGbcFreeMenu();
            else if (IsMbc5FixedSlotMode() && SelectedMbc5Slot() == 0) await SelectMbc5FilesAsync();
        });
        return menuRowContextMenu;
    }
}
