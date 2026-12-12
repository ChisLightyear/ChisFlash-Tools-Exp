namespace ChisFlashWaterClient;

public partial class Form1
{
    private ContextMenuStrip? menuRowContextMenu;
    private string MenuRowContextHint => GbaCardText("replace_menu_hint", "右键替换菜单", "Right-click to replace the menu");

    private void BindWorkspaceMenuRow(DataGridViewRow row, object? menu, RomTitlePlatform platform, RomTitleLayout layout)
    {
        row.ContextMenuStrip = GetMenuRowContextMenu();
        row.ReadOnly = menu is null;
        row.Cells["GbcDedicatedSave"].ReadOnly = true;

        var titleCell = row.Cells["Title"];
        string hint = menu is null ? (IsMbc5FixedSlotMode() ? ShellText("添加菜单", "Add Menu") : MenuRowContextHint) :
            ShellText("双击改 ROM 头标题，右键替换菜单", "Double-click to rename the ROM header. Right-click to replace the menu.");
        titleCell.ToolTipText = string.IsNullOrEmpty(titleCell.ToolTipText) ? hint : hint + "\n" + titleCell.ToolTipText;
        if (menu is Mbc5SlotContent fixedMenu)
        {
            if (GbaMultiMenuBuilder.Services.GameBoyRomHeaderService.HasNintendoLogo(fixedMenu.Data.Span))
                BindMbc5RomTitle(row, 0, fixedMenu, hasMenu: true);
            else
            {
                titleCell.ReadOnly = true;
                titleCell.ToolTipText = ShellText("此菜单没有标准 GB/GBC ROM 头。右键可替换菜单。",
                    "This menu has no standard GB/GBC ROM header. Right-click to replace it.");
            }
        }
        else if (menu is not null)
        {
            BindRomHeaderTitle(row, menu, RomTitlePolicy.ForRomHeader(platform, layout));
        }
    }

    private ContextMenuStrip GetMenuRowContextMenu()
    {
        if (menuRowContextMenu is not null) return menuRowContextMenu;
        menuRowContextMenu = new ContextMenuStrip(components);
        var changeMenu = new ToolStripMenuItem();
        menuRowContextMenu.Items.Add(changeMenu);
        menuRowContextMenu.Opening += (_, _) =>
        {
            changeMenu.Text = IsMbc5FixedSlotMode() && !ActiveMbc5Layout.HasMenu
                ? ShellText("添加菜单", "Add Menu") : ShellText("替换菜单", "Replace Menu");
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
