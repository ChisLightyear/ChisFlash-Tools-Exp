using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Profile = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private readonly List<(MenuItem Item, Func<bool> Enabled)> workspaceActions = [];
    private MenuItem? menuDeleteMapping;
    private MenuItem? ctxDeleteMapping;
    private MenuItem? menuSortTitleAsc;
    private MenuItem? menuSortTitleDesc;
    private MenuItem? ctxSortTitleAsc;
    private MenuItem? ctxSortTitleDesc;
    private MenuItem? menuToggleWaitcnt;
    private MenuItem? menuEditMenuTitle;
    private MenuItem? ctxEditMenuTitle;
    private MenuItem? menuChangeBackground;
    private MenuItem? menuExportBackground;
    private MenuItem? menuGbcPreviewSettings;
    private MenuItem? menuMixTitlePreview;
    private MenuItem? ctxMixTitlePreview;
    private MenuItem? menuMixBatchNesCheck;
    private MenuItem? menuMixToggleEnable;
    private MenuItem? ctxMixToggleEnable;
    private MenuItem? menuDetectMagic;
    private MenuItem? menuFragmentTest;
    private MenuItem? menuRepairMenu;
    private MenuItem? menuChm1Convert;
    private MenuItem? menuRebuildMax;
    private MenuItem? menuRebuildMix;
    private MenuItem? menuUnlockPpb;
    private MenuItem? menuSuperChisExportFw;
    private MenuItem? menuSuperChisSdramTest;
    private MenuItem? menuEraseConfig;
    private MenuItem? menuEraseNor;
    private MenuItem? menuClearSave;
    private MenuItem? ctxClearSave;
    private Separator? menuChipSaveSep;
    private MenuItem? menuExportChipSave;
    private MenuItem? menuImportChipSave;
    private MenuItem? menuClearChipSave;
    private Separator? ctxChipSaveSep;
    private MenuItem? ctxExportChipSave;
    private MenuItem? ctxImportChipSave;
    private MenuItem? ctxClearChipSave;
    private MenuItem? previewEmuItem;
    private MenuItem? previewStaticItem;

    private void Localize()
    {
        Title = $"{TClient("desk_title", "ChisFlash Water Client")} {DesktopApp.DisplayVersion}";
        ThemeLabel.Text = TClient("desk_theme", "Theme");
        FlashGbxButton.Content = TClient("fgbx_btn_top", "FlashGBX Configs");
        ToolTip.SetTip(FlashGbxButton, TClient("fgbx_btn_top_tip", "Open the FlashGBX config library to browse, sync from GitHub, or import .txt profiles."));
        FlashGbxVerifyCheck.Content = TClient("fgbx_chk_verify", "Verify");
        FlashGbxChipEraseCheck.Content = TClient("fgbx_chk_chip_erase", "Prefer chip erase");
        FlashGbxEraseChipButton.Content = TClient("fgbx_btn_erase_chip", "Erase chip");
        FlashGbxSwitchButton.Content = TClient("fgbx_btn_switch", "Switch config…");
        AutomationProperties.SetName(ThemePicker, ThemeLabel.Text);
        var choices = DesktopTheme.Options();
        var chosen = ThemePicker.SelectedItem is DesktopTheme previous
            ? choices.Single(t => t.Variant == previous.Variant)
            : DesktopTheme.Load(choices, themeConfigPath);
        updating = true;
        try
        {
            ThemePicker.ItemsSource = choices;
            ThemePicker.SelectedItem = chosen;
            chosen.Apply();
        }
        finally { updating = false; }
        PortLabel.Text = TClient("desk_port", "Serial port");
        ModuleLabel.Text = TClient("desk_programmer", "Programmer");
        Refresh.Content = TClient("desk_refresh", "Refresh");
        Analyze.Content = TClient("desk_analyze", "Analyze cart");
        ModeLabel.Text = TClient("desk_mode", "Mode");
        CardLabel.Text = TClient("desk_nor_chip", "NOR chip");
        CapacityLabel.Text = TClient("desk_capacity", "Capacity");
        SectorLabel.Text = TClient("desk_sector", "Sector size");
        MenuLabel.Text = TClient("desk_menu", "Installed menu");
        GameLabel.Text = TClient("desk_games", "Installed games");
        BufferLabel.Text = TClient("desk_buffer", "Write buffer");
        ConnectionLabel.Text = TClient("desk_status_label", "Device status");
        ProfileLabel.Text = TClient("desk_profile", "Profile");
        ConfigButton.Content = LocalizedText.T("client", "cfg_btn_open", "Config…");
        Add.Content = TClient("desk_add_rom", "+ Add ROM");
        RemoveButton.Content = TClient("desk_remove", "Remove");
        ClearButton.Content = TClient("desk_clear", "Clear");
        ColState.Text = TClient("desk_col_status", "Status");
        ColPlatform.Text = TClient("desk_col_platform", "Platform");
        ColTitle.Text = TClient("desk_col_title", "Game / menu");
        ColHeader.Text = TClient("desk_col_header", "Header");
        ColSize.Text = TClient("desk_col_size", "Size");
        ColSave.Text = TClient("desk_col_save", "Save");
        ColPatch.Text = TClient("desk_col_patch", "Patches / banks");
        ColOffset.Text = TClient("desk_col_addr", "Address");
        EditButton.Content = TClient("desk_edit", "Edit");
        ExportGameButton.Content = TClient("desk_export_rom", "Export ROM");
        SaveButton.Content = TClient("desk_export_save", "Export save");
        MatchCoversButton.Content = TClient("desk_btn_match_covers", "Match covers");
        ManageCoversButton.Content = TClient("desk_btn_manage_covers", "Covers…");
        WaitcntAllCheck.Content = TClient("desk_waitcnt_all", "WAITCNT All");
        ToolTip.SetTip(WaitcntAllCheck, TClient("desk_waitcnt_all_tip", "Toggle the WAITCNT patch for all pending GBA games and save as the default for new imports."));
        ExportButton.Content = TClient("desk_export_image", "Export image");
        BurnButton.Content = TClient("desk_start_burn", "Start burn");
        LogButton.Content = TClient("desk_log", "Log");
        ClearLogButton.Content = TClient("desk_clear_log", "Clear Log");
        ToolTip.SetTip(Up, TClient("desk_move_up", "Move up"));
        ToolTip.SetTip(Down, TClient("desk_move_down", "Move down"));
        SortButton.Content = TClient("desk_btn_sort_az", "A↓Z");
        ToolTip.SetTip(SortButton, TClient("desk_sort_title_tip",
            "Sort games by title first letter (Pinyin / A-Z / natural numbers; click again to reverse)"));
        ToolTip.SetTip(Sizes, TClient("desk_offline_cap", "Offline image capacity"));
        ToolTip.SetTip(MatchCoversButton, TClient("desk_btn_match_covers_tip", "Match covers for GBA games with missing or cleared covers (keeps existing and manual covers)"));
        ToolTip.SetTip(ManageCoversButton, TClient("desk_btn_manage_covers_tip", "Manage, pick, clear, or fetch covers in a compact list"));
        if (previewEmuItem is not null) previewEmuItem.Header = TClient("preview_open_emulator", "Emulator preview…");
        if (previewStaticItem is not null) previewStaticItem.Header = TClient("desk_static_preview_enlarge", "Enlarge static preview…");
        BuildMenus();
    }

    private void BuildMenus()
    {
        MenuItem Command(string name, Func<Task> handler, bool cancel = false)
        {
            var item = new MenuItem { Header = name };
            item.Click += async (_, _) => await Run(handler, cancel);
            return item;
        }
        MenuItem Group(string name, params object[] items) => new() { Header = name, ItemsSource = items };
        workspaceActions.Clear();
        MenuItem When(MenuItem item, Func<bool> enabled)
        {
            workspaceActions.Add((item, enabled));
            return item;
        }
        MenuItem Replace() => When(Command(TClient("desk_menu_replace_rom", "Replace ROM…"), () => AddGames(true)), () => session.CanImportWorkspaceRom);
        MenuItem SaveOut() => Command(TClient("desk_menu_export_save", "Export save…"), ExportSave);
        MenuItem SaveIn() => Command(TClient("desk_menu_import_save", "Import save…"), ImportSave);
        MenuItem ClearSave() => Command(TClient("desk_menu_clear_save", "Clear selected save…"), () =>
        {
            int index = SelectedGame().Index;
            return Task.Run(() => session.ClearSave(index));
        });
        MenuItem Cover() => Command(TClient("desk_menu_choose_cover", "Choose cover…"), ChooseCover);
        MenuItem ClearCoverItem() => Command(TClient("desk_menu_clear_cover", "Clear cover"), ClearCover);
        MenuItem ManageCovers() => Command(TClient("desk_menu_manage_covers", "Manage covers…"), OpenCoverManagerDialog);
        MenuItem RomOut() => Command(TClient("desk_menu_export_sel_rom", "Export selected ROM…"), ExportGame);
        MenuItem MaintenanceCommand(Maintenance task, string name) => Command(name, () => Maintain(task));
        bool autoUpdateEnabled = AppConfigService.LoadClientAutoUpdate();
        var autoUpdateItem = new MenuItem
        {
            Header = (autoUpdateEnabled ? "✓ " : "") + T("updates", "auto_update", "Check for client updates on startup"),
        };
        autoUpdateItem.Click += (_, _) =>
        {
            AppConfigService.SaveClientAutoUpdate(!autoUpdateEnabled);
            BuildMenus();
        };
        var checkUpdateItem = new MenuItem { Header = T("updates", "check", "Check for updates…") };
        checkUpdateItem.Click += async (_, _) =>
        {
            if (availableUpdate is { } pending) await PromptInstallUpdateAsync(pending);
            else await CheckForUpdatesAsync(showResult: true);
        };
        bool autoSyncMenuEnabled = AppConfigService.LoadGbaMenuAutoSync();
        var autoSyncGbaMenuItem = new MenuItem
        {
            Header = (autoSyncMenuEnabled ? "✓ " : "") + T("ui", "auto_sync_gba_menu", "Automatically Sync Menus"),
        };
        autoSyncGbaMenuItem.Click += (_, _) =>
        {
            bool next = !autoSyncMenuEnabled;
            AppConfigService.SaveGbaMenuAutoSync(next);
            BuildMenus();
            if (next) _ = AutoSyncGbaMenuAsync();
            else CancelAutoGbaMenuSync();
        };
        var openGithubItem = new MenuItem { Header = T("updates", "release_notes_github", "View releases on GitHub") };
        openGithubItem.Click += (_, _) => OpenReleasesPage(ClientReleaseUpdate.ReleasesPage);
        var aboutItem = new MenuItem { Header = TClient("desk_menu_about", "About & Acknowledgements…") };
        aboutItem.Click += (_, _) => OpenAboutDialog();
        var helpItems = new List<object> { checkUpdateItem, autoUpdateItem, new Separator(), openGithubItem };
        if (Ch347DriverService.IsSupportedPlatform)
        {
            helpItems.Add(Command(
                TClient("ch347_drv_menu_item", "Install CH347 (Bacon) Driver…"),
                () => InstallCh347DriverCoreAsync(requireConfirmation: true)));
        }
        helpItems.Add(new Separator());
        helpItems.Add(aboutItem);
        string helpHeader = availableUpdate is not null
            ? T("updates", "help_available", "Help · Update available")
            : T("updates", "help", "Help");

        menuDeleteMapping = Command(TClient("desk_menu_delete_mapping", "Delete mapping only…"), DeleteSelectedMappingOnly);
        ctxDeleteMapping = Command(TClient("desk_menu_delete_mapping", "Delete mapping only…"), DeleteSelectedMappingOnly);
        menuSortTitleAsc = Command(TClient("desk_menu_sort_az", "Sort by title (A → Z)"), () => SortWorkspaceByTitle(true));
        menuSortTitleDesc = Command(TClient("desk_menu_sort_za", "Sort by title (Z → A)"), () => SortWorkspaceByTitle(false));
        ctxSortTitleAsc = Command(TClient("desk_menu_sort_az", "Sort by title (A → Z)"), () => SortWorkspaceByTitle(true));
        ctxSortTitleDesc = Command(TClient("desk_menu_sort_za", "Sort by title (Z → A)"), () => SortWorkspaceByTitle(false));
        menuToggleWaitcnt = Command(TClient("desk_menu_waitcnt_toggle", "Toggle all WAITCNT patches"), () =>
        {
            session.ToggleAllWaitcntPatches();
            return Task.CompletedTask;
        });
        menuEditMenuTitle = Command(TClient("desk_menu_edit_menu_title", "Edit menu header title…"), EditMenuHeaderTitleDialog);
        ctxEditMenuTitle = Command(TClient("desk_menu_edit_menu_title", "Edit menu header title…"), EditMenuHeaderTitleDialog);
        menuChangeBackground = Command(TClient("desk_menu_change_bg", "Change LK background…"), ChooseBackground);
        menuExportBackground = Command(TClient("desk_menu_export_bg", "Export LK background…"), ExportBackground);
        menuGbcPreviewSettings = Command(TClient("desk_menu_gbc_preview", "GBC preview & font…"), OpenGbcMenuPreviewDialog);
        menuMixTitlePreview = Command(T("fc", "title_preview", "12px title preview"), PreviewMixTitleDialog);
        ctxMixTitlePreview = Command(T("fc", "title_preview", "12px title preview"), PreviewMixTitleDialog);
        menuMixBatchNesCheck = Command(T("fc", "rebuild_config", "Check / rebuild NES configuration"), BatchCheckNesConfigurationsDialog);
        menuMixToggleEnable = Command(TClient("desk_mix_toggle_enable", "Enable / skip selected game"), ToggleSelectedMixGameEnabled);
        ctxMixToggleEnable = Command(TClient("desk_mix_toggle_enable", "Enable / skip selected game"), ToggleSelectedMixGameEnabled);
        menuDetectMagic = Command(TClient("desk_menu_detect_magic", "Detect Magic support…"), DetectMagicSupport);
        menuFragmentTest = Command(TClient("desk_menu_fragment_test", "Fragmented save test (read-only)…"), RunFragmentedSaveSlotTest);
        menuRepairMenu = Command(TClient("desk_menu_repair_menu", "Repair / recover menu…"), RepairOrRecoverMenu);
        menuChm1Convert = Command(TClient("desk_menu_chm1_convert", "CHM1 01G/02G layout conversion…"), ConvertChm1Layout);
        menuRebuildMax = Command(TClient("desk_menu_rebuild_max", "Rebuild MAX / MBCX menu…"), RebuildBeggarMaxMenu);
        menuRebuildMix = MaintenanceCommand(Maintenance.RebuildMix, TClient("desk_menu_rebuild_mix", "Rebuild MIX configuration…"));
        menuUnlockPpb = MaintenanceCommand(Maintenance.UnlockPpb, TClient("desk_menu_unlock_ppb", "Unlock PPB…"));
        menuSuperChisExportFw = Command(TClient("superchis_menu_export_fw", "Export SuperFW firmware…"), ExportSuperChisFirmware, true);
        menuSuperChisSdramTest = Command(TClient("superchis_menu_sdram_test", "SuperChis SDRAM self-test (32 MiB)…"), RunSuperChisSdramTest, true);
        menuEraseConfig = MaintenanceCommand(Maintenance.EraseConfiguration, TClient("desk_menu_erase_cfg", "Erase configuration…"));
        menuEraseNor = MaintenanceCommand(Maintenance.EraseNor, TClient("desk_menu_erase_nor", "Erase entire NOR…"));
        menuClearSave = ClearSave();
        ctxClearSave = ClearSave();
        menuChipSaveSep = new Separator();
        menuExportChipSave = Command(TClient("desk_menu_export_chip_save", "Export current chip save…"), ExportChipSave);
        menuImportChipSave = Command(TClient("desk_menu_import_chip_save", "Import current chip save…"), ImportChipSave);
        menuClearChipSave = Command(TClient("desk_menu_clear_chip_save", "Clear current chip save…"), ClearChipSave);
        ctxChipSaveSep = new Separator();
        ctxExportChipSave = Command(TClient("desk_menu_export_chip_save", "Export current chip save…"), ExportChipSave);
        ctxImportChipSave = Command(TClient("desk_menu_import_chip_save", "Import current chip save…"), ImportChipSave);
        ctxClearChipSave = Command(TClient("desk_menu_clear_chip_save", "Clear current chip save…"), ClearChipSave);

        Commands.ItemsSource = new[]
        {
            Group("ROM", When(Command(TClient("desk_menu_add_rom", "Add ROM…"), () => AddGames(false)), () => session.CanImportWorkspaceRom), Replace(), RomOut(),
                Command(TClient("desk_menu_nes_cfg", "NES configuration…"), ConfigureNes),
                menuMixBatchNesCheck,
                menuMixTitlePreview,
                menuMixToggleEnable,
                When(Command(TClient("desk_menu_edit_game", "Edit game…"), EditRow), () => session.CanEditWorkspaceGame),
                menuSortTitleAsc,
                menuSortTitleDesc,
                new Separator(),
                menuToggleWaitcnt,
                menuDeleteMapping,
                Command(TClient("desk_menu_remove_sel", "Remove selected"), RemoveSelected), Command(TClient("desk_menu_clear_ws", "Clear workspace"), ClearWorkspace),
                new Separator(), When(Command(TClient("desk_menu_export_img", "Export image…"), ExportImage, true), () => session.CanExportWorkspaceImage)),
            Group(TClient("desk_menu_cartridge", "Cartridge"), Command(TClient("desk_menu_refresh", "Refresh devices"), () => RefreshDevices(true)),
                Command(TClient("desk_analyze", "Analyze cart"), Scan),
                Command(LocalizedText.T("client", "cfg_menu_item", "Cartridge Configuration…"), OpenCartridgeConfig),
                When(Command(TClient("desk_menu_burn", "Start burn…"), ProgramCard, true), () => session.CanBurnWorkspace), new Separator(),
                menuDetectMagic,
                menuFragmentTest,
                new Separator(),
                menuRepairMenu,
                menuChm1Convert,
                menuRebuildMax,
                new Separator(),
                menuRebuildMix,
                menuUnlockPpb,
                menuSuperChisExportFw,
                menuSuperChisSdramTest,
                menuEraseConfig,
                menuEraseNor),
            Group(TClient("desk_menu_saves", "Saves"), SaveOut(), SaveIn(), new Separator(), menuClearSave,
                menuChipSaveSep, menuExportChipSave, menuImportChipSave, menuClearChipSave),
            Group(TClient("desk_menu_resources", "Resources"),
                Command(TClient("desk_menu_choose_menu", "Choose menu…"), AddMenu),
                menuEditMenuTitle,
                Command(TClient("desk_menu_sync_gba", "Sync GBA menus…"), SyncMenu, true),
                autoSyncGbaMenuItem,
                new Separator(),
                Command(TClient("preview_menu_item", "Emulator Preview…"), () => OpenEmulatorPreviewAsync(false)),
                menuGbcPreviewSettings,
                new Separator(),
                Cover(), ClearCoverItem(), ManageCovers(),
                Command(TClient("desk_menu_batch_online_cover", "Match missing covers"), BatchFetchOnlineCovers, true),
                Command(TClient("desk_menu_online_cover_source", "Online cover source…"), ChooseOnlineCoverSource),
                new Separator(),
                menuChangeBackground,
                menuExportBackground,
                Command(TClient("desk_menu_choose_font", "Choose / import GB / MIX font…"), ChooseFont),
                new Separator(),
                Command(T("resources", "open_fonts", "Open Fonts Folder…"),
                    () => { OpenDirectoryEnsured(GbaMultiMenuBuilder.Services.GbcFontService.GetBuiltInFontsDirectory()); return Task.CompletedTask; }),
                Command(T("resources", "open_covers", "Open Covers Folder…"),
                    () => { OpenDirectoryEnsured(GbaMultiMenuBuilder.Services.GbaCoverCatalog.GetLocalCatalogDirectory()); return Task.CompletedTask; })),
            Group(helpHeader, helpItems.ToArray()),
        };
        var gameContextItems = new object[]
        {
            When(Command(TClient("desk_menu_edit_game", "Edit game…"), EditRow), () => session.CanEditWorkspaceGame), ctxEditMenuTitle, Replace(), RomOut(),
            ctxMixToggleEnable, ctxMixTitlePreview,
            Command(TClient("preview_selected_game", "Preview Selected Game…"), () => OpenEmulatorPreviewAsync(true)),
            new Separator(),
            Cover(), ClearCoverItem(), ManageCovers(),
            new Separator(), SaveOut(), SaveIn(), ctxClearSave,
            ctxChipSaveSep, ctxExportChipSave, ctxImportChipSave, ctxClearChipSave,
            new Separator(), ctxSortTitleAsc, ctxSortTitleDesc,
            new Separator(), ctxDeleteMapping, Command(TClient("desk_menu_remove_sel", "Remove selected"), RemoveSelected),
        };
        var ctxMenuAddOrReplace = Command(TClient("desk_menu_add_menu", "Add menu…"), AddMenu);
        var ctxMenuExportFixed = Command(T("client", "menu_export_fixed_rom", "Export menu ROM…"), ExportGame);
        var ctxMenuPreview = Command(TClient("preview_menu_item", "Emulator Preview…"), () => OpenEmulatorPreviewAsync(false));
        var ctxMenuRemove = Command(TClient("desk_menu_remove_menu", "Remove pending menu"), RemoveSelected);
        var ctxEmptyAddRom = Command(TClient("desk_menu_add_rom", "Add ROM…"), () => AddGames(session.IsFixed));
        var contextMenu = new ContextMenu { ItemsSource = gameContextItems };
        contextMenu.Opening += (_, e) =>
        {
            var row = Selected;
            if (row is null || row.Disabled)
            {
                e.Cancel = true;
                return;
            }
            if (row.Index == -1)
            {
                ctxMenuAddOrReplace.Header = session.IsSuperChisSession
                    ? TClient("superchis_menu_update_fw", "Update SuperFW firmware…")
                    : session.HasMenu
                        ? TClient("desk_menu_replace_menu", "Replace menu…")
                        : TClient("desk_menu_add_menu", "Add menu…");
                ctxMenuAddOrReplace.IsEnabled = !busy && session.CanHaveMenu;
                ctxEditMenuTitle.IsVisible = session.CanEditMenuHeaderTitle(out int _, out string _, out string _);
                ctxEditMenuTitle.IsEnabled = ctxEditMenuTitle.IsVisible && !busy;
                ctxMenuExportFixed.Header = session.IsSuperChisSession
                    ? TClient("superchis_menu_export_fw", "Export SuperFW firmware…")
                    : T("client", "menu_export_fixed_rom", "Export menu ROM…");
                ctxMenuExportFixed.IsVisible = session.IsSuperChisSession
                    ? session.HasVerifiedSuperChisHardware && session.Scan?.SuperChisFirmware is not null
                    : session.CanExportFixedMenuSlot();
                ctxMenuExportFixed.IsEnabled = ctxMenuExportFixed.IsVisible && !busy;
                ctxMenuPreview.IsVisible = !session.IsSuperChisSession && session.CanLaunchEmulatorPreview(-1, false);
                ctxMenuPreview.IsEnabled = ctxMenuPreview.IsVisible && !busy;
                ctxMenuRemove.Header = session.IsSuperChisSession
                    ? TClient("superchis_menu_remove_fw", "Remove pending firmware")
                    : TClient("desk_menu_remove_menu", "Remove pending menu");
                ctxMenuRemove.IsVisible = (session.IsSuperChisSession ? session.HasSuperChisFirmwareDraft : !row.Empty) && !busy;
                contextMenu.ItemsSource = new object[]
                {
                    ctxMenuAddOrReplace,
                    ctxEditMenuTitle,
                    ctxMenuExportFixed,
                    ctxMenuPreview,
                    new Separator(),
                    ctxMenuRemove,
                };
                return;
            }
            if (row.Empty)
            {
                ctxEmptyAddRom.Header = session.IsFixed
                    ? TClient("desk_menu_add_rom", "Add ROM…")
                    : TClient("desk_menu_add_rom", "Add ROM…");
                ctxEmptyAddRom.IsEnabled = !busy && session.CanImportWorkspaceRom;
                contextMenu.ItemsSource = new object[] { ctxEmptyAddRom };
                return;
            }
            contextMenu.ItemsSource = gameContextItems;
        };
        Games.ContextMenu = contextMenu;
    }

    internal void Render()
    {
        updating = true;
        try
        {
            var selection = Selected?.Index;
            var scan = session.Scan;
            if (Ports.Items.Count > 0 && Ports.Items[0] is DeviceChoice { Port: "" } offline && offline.Description != TClient("desk_offline", "Offline"))
            {
                int current = Ports.SelectedIndex;
                Ports.ItemsSource = Ports.Items.Cast<DeviceChoice>().Select(c => c.Port.Length == 0
                    ? c with { Description = TClient("desk_offline", "Offline") } : c).ToArray();
                Ports.SelectedIndex = current;
            }
            var capabilities = session.ActiveCapabilities;
            bool mtp = capabilities.UsesMtpObjectStorage;
            bool isCh347 = Ch347DeviceDiscovery.IsCh347Port(session.PortName);
            PortLabel.Text = mtp
                ? LocalizedText.T("value", "mtp_usb")
                : isCh347
                    ? LocalizedText.T("value", "ch347_usb", "USB SPI")
                    : TClient("desk_port", "Serial port");
            ModuleLabel.Text = mtp ? MtpCartridgeSession.Text("mtp_protocol") : TClient("desk_programmer", "Programmer");
            modules = mtp
                ? [session.Module]
                : isCh347
                    ? [null, ProgrammerModules.BeggarBacon, ProgrammerModules.ChisBreadBacon]
                    : [null, .. ProgrammerModules.Choices.Where(m => m is not BaconProgrammerBase)];
            Modules.ItemsSource = modules.Select(m => m?.DisplayName((Ports.SelectedItem as DeviceChoice)?.Id)
                ?? TClient("desk_select_programmer", "Select programmer")).ToArray();
            Modules.SelectedIndex = Math.Max(0, Array.IndexOf(modules, session.Module));
            Modules.IsEnabled = session.PortName is not null && !mtp;
            Profiles.IsEnabled = session.CanChooseProfile;
            Sizes.IsEnabled = !mtp;
            Modes.SelectedIndex = session.IsGb ? 1 : 0;
            Modes.IsEnabled = session.CanChooseProfile && capabilities.SupportsGba && capabilities.SupportsGb;
            var profileItems = session.ProfileChoices(includeCameraTool: true, includeUnanalyzedPrompt: false)
                .Select(BuildProfileComboItem).ToArray();
            Profiles.ItemsSource = profileItems;
            if (session.UnanalyzedGbaProfileHint is { } profileHint)
            {
                Profiles.PlaceholderText = profileHint;
                Profiles.SelectedItem = null;
            }
            else
            {
                Profiles.PlaceholderText = null;
                Profiles.SelectedItem = profileItems.FirstOrDefault(i => i.Tag is Profile p && p == session.Profile)
                                        ?? profileItems.FirstOrDefault(i => i.Tag is Profile);
            }
            Sizes.SelectedIndex = Array.IndexOf(capacities, session.CapacityMiB);
            Sizes.IsVisible = !session.IsGb && !session.IsSingle && !session.IsSuperChisSession;
            var moduleBundle = session.ActiveCartridge;
            bool hasConfig = moduleBundle?.Config.IsAvailable == true;
            ConfigButton.IsVisible = hasConfig;
            ConfigSummary.IsVisible = hasConfig;
            ConfigSummary.Text = FormatConfigSummary(moduleBundle);
            ToolTip.SetTip(ConfigSummary, moduleBundle?.Config.NotReadyReason ?? ConfigSummary.Text);
            MenuButton.IsVisible = session.CanHaveMenu;
            MenuButton.Content = session.IsSuperChisSession
                ? TClient("superchis_btn_update_fw", "Update FW…")
                : session.HasMenu ? TClient("desk_change_menu", "Change menu") : TClient("desk_add_menu", "Add menu");
            RenderHardwareCard(scan, session.ActiveIdentity);
            ColHeader.Text = session.IsMix ? "Mapper" : TClient("desk_col_header", "Header");
            var rows = session.Rows().ToArray();
            Games.ItemsSource = rows;
            Games.SelectedItem = rows.FirstOrDefault(r => r.Index == selection) ?? rows.FirstOrDefault(r => r.Index >= 0 && !r.Empty);
            EmptyHint.IsVisible = session.GameCount == 0 && !session.IsFixed && !session.IsSingle;
            DropTitle.Text = TClient("desk_drop_title", "Drop games here or click Add ROM");
            DropDetails.Text = session.IsMix ? "NES  ·  MD  ·  SNES  ·  ZIP" : session.IsGb ? "GB  ·  GBC  ·  ZIP" : "GBA  ·  AGB  ·  ZIP";
            var cap = session.GetCapacitySummary();
            string count = TfClient("desk_game_count", "{0} games", session.GameCount);
            static string FormatMiBNum(long bytes) => $"{bytes / 1048576d:0.##}";
            if (session.IsFlashGbxSession && session.ActiveFlashGbxConfig is { } fgCfg)
            {
                var compat = session.EvaluateActiveFlashGbxCompat();
                FlashGbxButton.Content = $"● FlashGBX · {fgCfg.ShortDisplayName}";
                FlashGbxButton.Classes.Set("primary", true);
                ToolTip.SetTip(FlashGbxButton, $"{fgCfg.PrimaryName} ({fgCfg.FileName}) · {fgCfg.VoltageVolts:0.#}V · WE={fgCfg.NormalizedWritePin}");
                WorkspaceInfoBanner.IsVisible = true;
                FlashGbxBar.IsVisible = true;
                WorkspaceInfoText.Text = compat.BlockReason is not null
                    ? $"⚠ {compat.BadgeText} — {compat.BlockReason}"
                    : TfClient("fgbx_banner_line", "FlashGBX: {0} · {1:0.##} MiB · {2:0.#}V · WE={3} · {4}",
                        fgCfg.FileName,
                        (session.LastFlashGbxCfi?.DeviceSizeBytes ?? fgCfg.FlashSizeBytes) / 1048576d,
                        fgCfg.VoltageVolts,
                        fgCfg.NormalizedWritePin,
                        compat.BadgeText) + (string.IsNullOrWhiteSpace(compat.Notice) ? "" : $" · ⚠ {compat.Notice}");
                WorkspaceInfoText.Foreground = compat.CanWrite
                    ? (this.TryFindResource("AccentInk", ActualThemeVariant, out var ab) && ab is IBrush ba ? ba : Brushes.Teal)
                    : Brushes.IndianRed;
                FlashGbxBarSummary.Text = session.LastFlashGbxMatches.Count > 1
                    ? TfClient("fgbx_multi_match_short", "⚠ {0} ID matches", session.LastFlashGbxMatches.Count)
                    : fgCfg.PrimaryFlashIdHex;
                var saveItems = FlashGbxConfig.GetSaveChoices(fgCfg.Platform);
                FlashGbxSaveBox.ItemsSource = saveItems.Select(FlashGbxConfig.FormatSaveOverrideLabel).ToArray();
                int saveIdx = -1;
                for (int i = 0; i < saveItems.Count; i++)
                    if (saveItems[i] == session.FlashGbxSaveMode) { saveIdx = i; break; }
                FlashGbxSaveBox.SelectedIndex = Math.Max(0, saveIdx);
                FlashGbxSaveBox.IsEnabled = session.Module?.FlashGbxProfile.SupportsStandaloneSaveBus != false && !busy;
                FlashGbxVerifyCheck.IsChecked = session.FlashGbxVerifyAfterWrite;
                FlashGbxChipEraseCheck.IsChecked = session.FlashGbxPreferChipErase;
                FlashGbxEraseChipButton.IsEnabled = compat.CanWrite && fgCfg.SupportsChipErase && !busy;
            }
            else
            {
                FlashGbxButton.Content = TClient("fgbx_btn_top", "FlashGBX Configs");
                FlashGbxButton.Classes.Set("primary", false);
                ToolTip.SetTip(FlashGbxButton, TClient("fgbx_btn_top_tip", "Open the FlashGBX config library to browse, sync from GitHub, or import .txt profiles."));
                FlashGbxBar.IsVisible = false;
                if (session.IsMix)
                {
                    var mixSum = session.EvaluateMixWorkspaceSummary();
                    Summary.Text = mixSum.PlanError is not null
                        ? mixSum.PlanError
                        : $"{mixSum.CheckedCount}/{mixSum.TotalCount} · {mixSum.EndBytes / 1048576d:0.##}/{mixSum.CapacityBytes / 1048576d:0.##} MiB · SRAM {mixSum.DedicatedBanks}/60+{mixSum.SharedBanks}/4";
                    Summary.Classes.Set("over-capacity", mixSum.PlanError is not null);
                    ToolTip.SetTip(Summary, mixSum.DetailTooltip);
                    WorkspaceInfoBanner.IsVisible = mixSum.TotalCount > 0 || mixSum.PlanError is not null;
                    WorkspaceInfoText.Text = mixSum.SummaryLine;
                    WorkspaceInfoText.Foreground = mixSum.PlanError is not null
                        ? Brushes.IndianRed
                        : (this.TryFindResource("Muted", ActualThemeVariant, out var mb) && mb is IBrush b1 ? b1 : Brushes.Gray);
                    ToolTip.SetTip(WorkspaceInfoBanner, mixSum.DetailTooltip);
                }
                else if (session.IsFixed)
                {
                    var banner = session.DescribeFixedSlotBanner();
                    WorkspaceInfoBanner.IsVisible = banner.Visible;
                    WorkspaceInfoText.Text = banner.Text;
                    WorkspaceInfoText.Foreground = banner.IsWarning
                        ? Brushes.DarkOrange
                        : (this.TryFindResource("Muted", ActualThemeVariant, out var mb) && mb is IBrush b2 ? b2 : Brushes.Gray);
                    ToolTip.SetTip(WorkspaceInfoBanner, banner.DetailTooltip);
                }
                else if (session.LastFlashGbxMatches.Count > 1)
                {
                    WorkspaceInfoBanner.IsVisible = true;
                    WorkspaceInfoText.Text = TfClient("fgbx_probe_multi_hit",
                        "FlashGBX ID matched {0} candidate profiles. Open FlashGBX Configs to confirm.",
                        session.LastFlashGbxMatches.Count);
                    WorkspaceInfoText.Foreground = Brushes.DarkOrange;
                }
                else
                {
                    WorkspaceInfoBanner.IsVisible = false;
                }
            }
            if (!session.IsMix && session.GameCount == 0 && cap.AllocatedTotalBytes == 0)
            {
                Summary.Text = count;
                Summary.Classes.Set("over-capacity", false);
                ToolTip.SetTip(Summary, count);
            }
            else if (!session.IsMix && cap.IsOverCapacity)
            {
                Summary.Text = TfClient("desk_summary_over_cap",
                    "{0}  ·  {1} / {2} MiB (Over by {3} MiB)",
                    count, FormatMiBNum(cap.AllocatedTotalBytes), FormatMiBNum(cap.CapacityBytes), FormatMiBNum(cap.OverflowBytes));
                Summary.Classes.Set("over-capacity", true);
                ToolTip.SetTip(Summary, TfClient("desk_summary_over_cap_tip",
                    "Raw ROMs {0} MiB + menu ({1} MiB) with alignment need {2} MiB, exceeding {3} MiB capacity by {4} MiB. Remove games or choose a larger capacity.",
                    FormatMiBNum(cap.RawGamesBytes), FormatMiBNum(cap.MenuReservedBytes),
                    FormatMiBNum(cap.AllocatedTotalBytes), FormatMiBNum(cap.CapacityBytes), FormatMiBNum(cap.OverflowBytes)));
            }
            else if (!session.IsMix)
            {
                Summary.Classes.Set("over-capacity", false);
                if (session.IsOfficialGba && cap.AllocatedTotalBytes == 0)
                {
                    Summary.Text = session.FormatCapacitySummaryText(cap);
                    ToolTip.SetTip(Summary, Summary.Text);
                }
                else if (cap.CapacityBytes > 0)
                {
                    Summary.Text = session.FormatCapacitySummaryText(cap);
                    ToolTip.SetTip(Summary, cap.AllocatedTotalBytes != cap.RawGamesBytes
                        ? TfClient("desk_summary_cap_tip",
                            "Raw ROMs {0} MiB + menu ({1} MiB) with bucket alignment = {2} / {3} MiB",
                            FormatMiBNum(cap.RawGamesBytes), FormatMiBNum(cap.MenuReservedBytes),
                            FormatMiBNum(cap.AllocatedTotalBytes), FormatMiBNum(cap.CapacityBytes))
                        : Summary.Text);
                }
                else
                {
                    Summary.Text = $"{count}   ·   {FormatMiBNum(cap.RawGamesBytes)} MiB";
                    ToolTip.SetTip(Summary, Summary.Text);
                }
            }
        }
        finally { updating = false; }
        UpdateActions();
    }

    private ComboBoxItem BuildProfileComboItem(Form1.ProfileChoiceEntry entry)
    {
        if (entry.IsPlaceholder)
        {
            return new ComboBoxItem
            {
                Content = new TextBlock
                {
                    Text = entry.Label,
                    FontStyle = FontStyle.Italic,
                    Foreground = this.TryFindResource("Muted", ActualThemeVariant, out var mv) && mv is IBrush mb ? mb : Brushes.Gray,
                },
                Tag = "unanalyzed_hint",
                IsEnabled = false,
                Focusable = false,
            };
        }
        if (!entry.IsHeader)
            return new ComboBoxItem { Content = entry.Label, Tag = entry.Mode!.Value };

        IBrush FindBrush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;
        var ruleBrush = FindBrush("Rule");
        var mutedBrush = FindBrush("Muted");
        var headerGrid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto,*"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var leftLine = new Border { Height = 1, Background = ruleBrush, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock
        {
            Text = entry.Label,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = mutedBrush,
            Margin = new Thickness(8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var rightLine = new Border { Height = 1, Background = ruleBrush, VerticalAlignment = VerticalAlignment.Center };
        headerGrid.Children.Add(leftLine);
        Grid.SetColumn(text, 1);
        headerGrid.Children.Add(text);
        Grid.SetColumn(rightLine, 2);
        headerGrid.Children.Add(rightLine);

        return new ComboBoxItem
        {
            Content = headerGrid,
            IsEnabled = false,
            Focusable = false,
            IsHitTestVisible = false,
            Padding = new Thickness(10, 5, 10, 3),
        };
    }

    private void UpdateActions()
    {
        bool game = Selected is { Index: >= 0, Empty: false };
        bool fixedMenuSelected = Selected?.Index == -1 && session.CanExportFixedMenuSlot();
        bool superChisFwSelected = Selected?.Index == -1 && session.IsSuperChisSession &&
            session.HasVerifiedSuperChisHardware && session.Scan?.SuperChisFirmware is not null;
        bool menuTitleEditable = Selected?.Index == -1 && session.CanEditMenuHeaderTitle(out _, out _, out _);
        RemoveButton.IsEnabled = Selected is { Empty: false } &&
            !(Selected.Index == -1 && session.IsSuperChisSession && !session.HasSuperChisFirmwareDraft);
        foreach (var (item, enabled) in workspaceActions) item.IsEnabled = enabled();
        Add.IsEnabled = session.CanImportWorkspaceRom;
        EditButton.IsEnabled = (game && session.CanEditWorkspaceGame) || menuTitleEditable;
        ExportGameButton.IsEnabled = game || fixedMenuSelected || superChisFwSelected;
        SaveButton.IsEnabled = game || session.IsMix || (session.IsSuperChisSession && session.HasVerifiedSuperChisHardware);
        bool canCovers = session.CanBatchMatchCovers;
        MatchCoversButton.IsVisible = ManageCoversButton.IsVisible = canCovers;
        MatchCoversButton.IsEnabled = ManageCoversButton.IsEnabled = canCovers && session.GameCount > 0;
        bool canMove = game && session.CanReorder;
        Up.IsEnabled = canMove && Selected!.Index > 0;
        Down.IsEnabled = canMove && Selected!.Index < session.GameCount - 1;
        bool canSort = session.CanSortGames;
        SortButton.IsEnabled = canSort && !busy;
        bool nextSortDesc = canSort && session.IsGamesSortedByTitle(ascending: true);
        SortButton.Content = nextSortDesc
            ? TClient("desk_btn_sort_za", "Z↑A")
            : TClient("desk_btn_sort_az", "A↓Z");
        string baseColTitle = TClient("desk_col_title", "Game / menu");
        ColTitle.Text = canSort
            ? (nextSortDesc ? $"{baseColTitle} ↑" : (session.IsGamesSortedByTitle(ascending: false) ? $"{baseColTitle} ↓" : baseColTitle))
            : baseColTitle;
        ColTitle.Cursor = canSort && !busy ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) : null;
        ToolTip.SetTip(ColTitle, canSort
            ? TClient("desk_sort_title_tip", "Sort games by title first letter (Pinyin / A-Z / natural numbers; click again to reverse)")
            : null);
        if (menuSortTitleAsc is not null) menuSortTitleAsc.IsEnabled = canSort && !busy;
        if (menuSortTitleDesc is not null) menuSortTitleDesc.IsEnabled = canSort && !busy;
        if (ctxSortTitleAsc is not null) ctxSortTitleAsc.IsEnabled = canSort && !busy;
        if (ctxSortTitleDesc is not null) ctxSortTitleDesc.IsEnabled = canSort && !busy;
        ExportButton.IsEnabled = session.CanExportWorkspaceImage;
        ClearButton.IsEnabled = session.HasContent;
        BurnButton.IsEnabled = session.CanBurnWorkspace;
        int selIdx = game ? Selected!.Index : -1;
        if (menuDetectMagic is not null) menuDetectMagic.IsEnabled = session.CanDetectMagicSupport(out _);
        if (menuFragmentTest is not null) menuFragmentTest.IsEnabled = session.CanRunFragmentedSaveSlotTest(out _);
        if (menuRepairMenu is not null) menuRepairMenu.IsEnabled = session.ResolvePrimaryRepairAction(out _) != RepairActionKind.None;
        if (menuChm1Convert is not null) menuChm1Convert.IsEnabled = session.CanManageChm1();
        if (menuRebuildMax is not null) menuRebuildMax.IsEnabled = session.CanRebuildBeggarMaxMenu(out _);
        if (menuRebuildMix is not null) menuRebuildMix.IsEnabled = session.CanMaintain(Maintenance.RebuildMix, out _);
        if (menuUnlockPpb is not null) menuUnlockPpb.IsEnabled = session.CanMaintain(Maintenance.UnlockPpb, out _);
        bool isSuperChis = session.IsSuperChisSession;
        if (menuSuperChisExportFw is not null)
        {
            menuSuperChisExportFw.IsVisible = isSuperChis;
            menuSuperChisExportFw.IsEnabled = isSuperChis && session.HasVerifiedSuperChisHardware && session.Scan?.SuperChisFirmware is not null && !busy;
        }
        if (menuSuperChisSdramTest is not null)
        {
            menuSuperChisSdramTest.IsVisible = isSuperChis;
            menuSuperChisSdramTest.IsEnabled = isSuperChis && session.HasVerifiedSuperChisHardware && !busy;
        }
        if (menuEraseConfig is not null) menuEraseConfig.IsEnabled = session.CanMaintain(Maintenance.EraseConfiguration, out _);
        if (menuEraseNor is not null) menuEraseNor.IsEnabled = session.CanMaintain(Maintenance.EraseNor, out _);
        bool canDeleteMap = game && session.CanDeleteMappingOnly(selIdx);
        if (menuDeleteMapping is not null) menuDeleteMapping.IsEnabled = canDeleteMap;
        if (ctxDeleteMapping is not null) ctxDeleteMapping.IsEnabled = canDeleteMap;
        bool canWaitcntAll = session.CanToggleWaitcntWorkspace;
        WaitcntAllCheck.IsVisible = canWaitcntAll;
        WaitcntAllCheck.IsEnabled = canWaitcntAll && !busy;
        if (canWaitcntAll)
        {
            bool prevUpdating = updating;
            updating = true;
            try { WaitcntAllCheck.IsChecked = session.GetWorkspaceWaitcntCheckState(); }
            finally { updating = prevUpdating; }
        }
        if (menuToggleWaitcnt is not null) menuToggleWaitcnt.IsEnabled = canWaitcntAll;
        bool canEditMenuTitle = session.CanEditMenuHeaderTitle(out _, out _, out _);
        if (menuEditMenuTitle is not null) menuEditMenuTitle.IsEnabled = canEditMenuTitle;
        if (ctxEditMenuTitle is not null) { ctxEditMenuTitle.IsVisible = Selected?.Index == -1; ctxEditMenuTitle.IsEnabled = canEditMenuTitle; }
        if (menuChangeBackground is not null) menuChangeBackground.IsEnabled = session.CanReplaceLkBackground(out _, out _);
        if (menuExportBackground is not null) menuExportBackground.IsEnabled = session.CanExportCurrentLkBackground();
        if (menuGbcPreviewSettings is not null) menuGbcPreviewSettings.IsEnabled = session.IsGb && session.HasMenu && !session.IsFixed;
        bool isMixGame = session.IsMix && game;
        if (menuMixTitlePreview is not null) { menuMixTitlePreview.IsVisible = session.IsMix; menuMixTitlePreview.IsEnabled = isMixGame; }
        if (ctxMixTitlePreview is not null) { ctxMixTitlePreview.IsVisible = session.IsMix; ctxMixTitlePreview.IsEnabled = isMixGame; }
        if (menuMixBatchNesCheck is not null) { menuMixBatchNesCheck.IsVisible = session.IsMix; menuMixBatchNesCheck.IsEnabled = session.IsMix && session.GameCount > 0; }
        if (menuMixToggleEnable is not null) { menuMixToggleEnable.IsVisible = session.IsMix; menuMixToggleEnable.IsEnabled = isMixGame; }
        if (ctxMixToggleEnable is not null) { ctxMixToggleEnable.IsVisible = session.IsMix; ctxMixToggleEnable.IsEnabled = isMixGame; }
        bool canClearSave = game && session.CanClearEntrySave(selIdx, out _);
        if (menuClearSave is not null) menuClearSave.IsEnabled = canClearSave;
        if (ctxClearSave is not null) ctxClearSave.IsEnabled = canClearSave;
        var chip = session.DescribeChipSave();
        bool showTopChip = chip.CanExport;
        if (menuChipSaveSep is not null) menuChipSaveSep.IsVisible = showTopChip;
        if (menuExportChipSave is not null) { menuExportChipSave.IsVisible = showTopChip; menuExportChipSave.IsEnabled = chip.CanExport; }
        if (menuImportChipSave is not null) { menuImportChipSave.IsVisible = showTopChip; menuImportChipSave.IsEnabled = chip.CanImport; }
        if (menuClearChipSave is not null) { menuClearChipSave.IsVisible = showTopChip; menuClearChipSave.IsEnabled = chip.CanClear; }
        bool showCtxChip = game && session.CanOperateChipSaveForRow(selIdx) && chip.CanExport;
        if (ctxChipSaveSep is not null) ctxChipSaveSep.IsVisible = showCtxChip;
        if (ctxExportChipSave is not null) { ctxExportChipSave.IsVisible = showCtxChip; ctxExportChipSave.IsEnabled = chip.CanExport; }
        if (ctxImportChipSave is not null) { ctxImportChipSave.IsVisible = showCtxChip; ctxImportChipSave.IsEnabled = chip.CanImport; }
        if (ctxClearChipSave is not null) { ctxClearChipSave.IsVisible = showCtxChip; ctxClearChipSave.IsEnabled = chip.CanClear; }
        UpdateActionHighlights();
        var bundle = session.ActiveCartridge;
        if (UpdateGpioCard(bundle))
        {
            var prev = Preview.Source;
            Preview.Source = null;
            (prev as IDisposable)?.Dispose();
            Preview.IsVisible = false;
            PreviewHint.IsVisible = false;
            PreviewStateBadge.IsVisible = false;
            return;
        }
        GpioCard.IsVisible = false;
        Preview.IsVisible = true;
        PreviewHint.IsVisible = true;
        PreviewHint.Text = TClient("desk_preview_hint", "Menu preview");
        var previewBadge = session.DescribeMenuPreviewState();
        PreviewStateBadge.IsVisible = previewBadge.ShowBadge;
        PreviewStateBadgeText.Text = previewBadge.BadgeText;
        ToolTip.SetTip(Preview, previewBadge.DetailText);
        var old = Preview.Source;
        Preview.Source = null;
        (old as IDisposable)?.Dispose();
        try
        {
            if (session.PreviewPng(Selected?.Index ?? -1) is { } png)
            {
                using var stream = new MemoryStream(png);
                Preview.Source = new Avalonia.Media.Imaging.Bitmap(stream);
                PreviewHint.Text = "";
            }
        }
        catch (Exception ex) { AddLog(ex.Message); }
    }

    private void UpdateActionHighlights()
    {
        // 根据当前操作阶段提示下一步，按钮能否点击仍由工作区规则决定。
        bool offline = session.PortName is null;
        bool needsScan = session.Module is not null && !session.HasCartResponse;
        bool readyToWrite = session.CanBurnWorkspace && session.HasCartResponse && session.Changed;
        Refresh.Classes.Set("primary", offline);
        Analyze.Classes.Set("primary", needsScan);
        Add.Classes.Set("primary", !needsScan && !readyToWrite && session.GameCount == 0 &&
            session.Profile != Profile.GbcUnselected);
        MenuButton.Classes.Set("guide", session.GameCount > 0 && !session.HasMenu);
        ExportButton.Classes.Set("primary", offline && session.HasContent);
        BurnButton.Classes.Set("primary", readyToWrite);
    }

    private static bool HasVisibleGpio(CartridgeGpioCapabilities gpio) =>
        CartridgeGpioSummaryBuilder.HasVisibleGpio(gpio);

    private static string TClient(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string TfClient(string key, string fallback, params object[] args) => LocalizedText.Tf("client", key, fallback, args);

    private bool UpdateGpioCard(CartridgeModuleBundle? bundle)
    {
        if (session.IsPocketCamera)
        {
            GpioCard.IsVisible = true;
            GpioTitle.Text = CameraText.Get("title");
            GpioPrimary.FontSize = 20;
            GpioPrimary.Text = CameraText.Get("model");
            GpioSecondary.Text = CameraText.Get("subtitle");
            GpioBadge.Text = CameraText.Get("click");
            ToolTip.SetTip(GpioCard, GpioSecondary.Text);
            return true;
        }
        if (bundle is null || !bundle.Nor.IsSingleGame || !HasVisibleGpio(bundle.Gpio))
        {
            GpioCard.IsVisible = false;
            return false;
        }
        GpioCard.IsVisible = true;
        bool hasClock = bundle.Gpio.Clock is GbaClockKind.RealTime or GbaClockKind.Virtual;
        if (hasClock)
        {
            bool isGb = bundle.Entry.Platform == CartridgePlatform.GB_GBC;
            GpioTitle.Text = isGb
                ? "MBC3 RTC"
                : bundle.Gpio.Clock == GbaClockKind.Virtual
                    ? TClient("rtc_title_virtual", "Virtual RTC")
                    : TClient("rtc_title_real", "RTC Clock");
            GpioPrimary.FontSize = 20;
            RefreshGpioClockTextOnly(bundle);
            ToolTip.SetTip(GpioCard, TClient("gpio_card_rtc_tip", "Click to inspect or adjust cartridge RTC (no polling)"));
            return true;
        }

        // 无时钟单卡：优先展示陀螺仪实时卡片（正版 RZWJ / 1.2V / 1.2L / 倾角），其余展示外设摘要
        bool hasGyro = bundle.Gpio.Gyro == CartridgeGyroKind.Present;
        if (hasGyro)
        {
            bool isOfficialGyro = bundle.Entry.Id == "gba.official.gyro-rumble";
            bool isOfficialTilt = bundle.Entry.Id == "gba.official.tilt";
            string rumbleLabel = bundle.Gpio.Rumble switch
            {
                CartridgeRumbleKind.Linear => TClient("gpio_linear", "Linear"),
                CartridgeRumbleKind.Standard => TClient("gpio_rumble_standard", "Rumble"),
                _ => "GPIO",
            };
            if (previewGyroSensorLost)
            {
                GpioTitle.Text = "⚠ " + TClient("gpio_gyro", "Gyro") + " · " + rumbleLabel;
                GpioPrimary.FontSize = 14;
                GpioPrimary.Text = TClient("gpio_cart_removed", "Cartridge removed");
                GpioSecondary.Text = TClient("gpio_no_sensor_signal", "No sensor response");
                GpioBadge.Text = TClient("gpio_reinsert_hint", "Reinsert or re-analyze");
                ToolTip.SetTip(GpioCard, TClient("imu_cart_removed", "⚠ Cartridge removed or sensor unresponsive (will resume on reinsert)."));
                return true;
            }
            GpioTitle.Text = (previewGyroMonitorActive ? "● " : "") + TClient("gpio_gyro", "Gyro") + " · " + rumbleLabel;
            if (isOfficialGyro)
            {
                if (lastOfficialGyroSample is { IsDetected: true } og)
                {
                    GpioPrimary.FontSize = 18;
                    GpioPrimary.Text = $"{og.EstimatedDegreesPerSecond:+0.0;-0.0;0.0} dps";
                    GpioSecondary.Text = $"ADC 0x{og.Adc12:X3} ({og.Adc12})";
                }
                else
                {
                    GpioPrimary.FontSize = 15;
                    GpioPrimary.Text = TClient("gpio_official_gyro", "GPIO Gyro");
                    GpioSecondary.Text = TClient("gpio_piezo_sensor", "Piezo Gyro (GPIO)");
                }
            }
            else if (lastGyroSample is { IsDetected: true } g)
            {
                GpioPrimary.FontSize = 18;
                GpioPrimary.Text = $"{g.DegreesPerSecond:+0.0;-0.0;0.0} dps";
                GpioSecondary.Text = g.Valid ? $"raw {g.RawZ}" : TClient("imu_card_invalid", "Invalid");
            }
            else if (lastTiltSample is { Ready: true } t)
            {
                GpioPrimary.FontSize = 15;
                GpioPrimary.Text = $"{t.Xg:+0.00;-0.00;0.00}g / {t.Yg:+0.00;-0.00;0.00}g";
                GpioSecondary.Text = $"X:{t.X}  Y:{t.Y}";
            }
            else
            {
                GpioPrimary.FontSize = 15;
                GpioPrimary.Text = isOfficialTilt
                    ? TClient("gpio_tilt_only", "Tilt Sensor")
                    : TClient("gpio_z_tilt", "Z-Gyro / Tilt");
                GpioSecondary.Text = isOfficialTilt
                    ? TClient("gpio_tilt_sram", "SRAM Tilt (0x8000)")
                    : bundle.Config is HapticBankV2ConfigStrategy hb
                        ? TfClient("gpio_haptic_slots", "{0}-slot haptics", hb.ExpectedSlotCount)
                        : TClient("gpio_lsm6dsr_sensor", "LSM6DSR sensor");
            }
            GpioBadge.Text = previewGyroMonitorActive
                ? TClient("gpio_live_details", "Live · Click for details")
                : TClient("gpio_click_monitor", "Click to monitor");
            ToolTip.SetTip(GpioCard, TClient("gpio_card_gyro_tip", "Click to open live gyro / tilt monitor"));
            return true;
        }

        var parts = new List<string>();
        if (bundle.Gpio.Rumble == CartridgeRumbleKind.Linear) parts.Add(TClient("gpio_linear", "Linear"));
        else if (bundle.Gpio.Rumble == CartridgeRumbleKind.Standard) parts.Add(TClient("gpio_rumble", "Rumble"));

        GpioTitle.Text = TClient("gpio_card_title", "GPIO / Peripherals");
        GpioPrimary.FontSize = 14;
        GpioPrimary.Text = string.Join(" · ", parts);
        GpioSecondary.Text = bundle.Config is HapticBankV2ConfigStrategy hb2
            ? TfClient("gpio_haptic_slots", "{0}-slot haptics", hb2.ExpectedSlotCount)
            : TClient("gpio_onboard", "On-board GPIO");
        GpioBadge.Text = bundle.Config.IsAvailable
            ? TClient("gpio_click_config", "Click to configure")
            : TClient("gpio_click_info", "Click for info");
        ToolTip.SetTip(GpioCard, GpioPrimary.Text);
        return true;
    }

    private void RefreshGpioClockTextOnly(CartridgeModuleBundle? bundle = null)
    {
        if (!GpioCard.IsVisible) return;
        bundle ??= session.ActiveCartridge;
        if (bundle is null || bundle.Gpio.Clock is not (GbaClockKind.RealTime or GbaClockKind.Virtual)) return;

        bool isGb = bundle.Entry.Platform == CartridgePlatform.GB_GBC;
        var nowUtc = DateTimeOffset.UtcNow;
        if (isGb)
        {
            if (lastMbc3Rtc is { } mbc)
            {
                var cur = mbc.Advance(nowUtc);
                GpioPrimary.Text = $"{cur.Hours:00}:{cur.Minutes:00}:{cur.Seconds:00}";
                GpioSecondary.Text = TfClient("rtc_day", "Day {0}", cur.Days);
                bool halted = (mbc.DaysHighFlags & Mbc3RtcFooter.HaltFlag) != 0;
                bool carry = (cur.DaysHighFlags & Mbc3RtcFooter.CarryFlag) != 0;
                GpioBadge.Text = halted ? TClient("rtc_halted", "Halted") : carry ? TClient("rtc_carry", "Carry") : TClient("rtc_click_set", "Click to set");
            }
            else
            {
                GpioPrimary.Text = "--:--:--";
                GpioSecondary.Text = TClient("rtc_not_read", "Not read yet");
                GpioBadge.Text = TClient("rtc_click_read_set", "Click to read / set");
            }
        }
        else
        {
            if (lastGbaRtc is { } gba)
            {
                bool isVirtual = bundle.Gpio.Clock == GbaClockKind.Virtual;
                if (isVirtual && lastMeasuredVirtualRtcSpeed is { } spd && gba.TryGetDateTime(out var baseDt))
                {
                    double elapsed = Math.Max(0, nowUtc.ToUnixTimeSeconds() - (long)gba.LastLatchUnixSeconds);
                    var est = baseDt.AddSeconds(elapsed * spd);
                    GpioPrimary.Text = est.ToString("HH:mm:ss");
                    GpioSecondary.Text = est.ToString("yyyy-MM-dd");
                }
                else
                {
                    var cur = gba.Advance(nowUtc);
                    if (cur.TryGetDateTime(out var dt))
                    {
                        GpioPrimary.Text = dt.ToString("HH:mm:ss");
                        GpioSecondary.Text = dt.ToString("yyyy-MM-dd");
                    }
                    else
                    {
                        GpioPrimary.Text = "--:--:--";
                        GpioSecondary.Text = "BCD";
                    }
                }
                bool lost = (gba.Control & GbaRtcFooter.PowerLossResetFlag) != 0 || gba.IsReset;
                if (lost)
                    GpioBadge.Text = TClient("rtc_power_lost", "⚠ Power lost");
                else if (isVirtual && lastMeasuredVirtualRtcSpeed is { } badgeSpd)
                    GpioBadge.Text = badgeSpd <= 0.05
                        ? TClient("rtc_speed_paused_badge", "0.0x (Paused)")
                        : TfClient("rtc_speed_badge", "{0:0.0}x · Set", badgeSpd);
                else
                    GpioBadge.Text = TClient("rtc_click_set", "Click to set");
            }
            else
            {
                GpioPrimary.Text = "--:--:--";
                GpioSecondary.Text = TClient("rtc_not_read", "Not read yet");
                GpioBadge.Text = TClient("rtc_click_read_set", "Click to read / set");
            }
        }
    }

    /// <summary>
    /// 顶部硬件信息卡片统一消费 CartridgeIdentity：
    /// 烧录卡保持 NOR/扇区/写缓冲布局；正版 GBA/GBC 动态切换为游戏名、ROM 类型/容量、Mapper/存档芯片、外设与只读权限。
    /// </summary>
    private void RenderHardwareCard(WaterCartScanResult? scan, CartridgeIdentity identity)
    {
        var model = session.IsFlashGbxSession && session.ActiveFlashGbxConfig is { } fgCfg
            ? CartridgeHardwareInfoBuilder.BuildFlashGbx(
                fgCfg,
                scan,
                session.LastFlashGbxCfi,
                session.LastFlashGbxObservedId,
                session.LastFlashGbxMatches.Count,
                session.EvaluateActiveFlashGbxCompat(),
                session.FlashGbxSaveMode,
                isOnline: session.PortName is not null)
            : CartridgeHardwareInfoBuilder.Build(
                scan,
                identity,
                isOnline: session.PortName is not null,
                hasCartResponse: session.HasCartResponse);
        CardLabel.Text = model.CardLabel;
        Chip.Text = model.CardValue;
        ToolTip.SetTip(Chip, Chip.Text);
        NorIdLabel.Text = model.Field1Label;
        NorId.Text = model.Field1Value;
        ToolTip.SetTip(NorId, NorId.Text);
        CapacityLabel.Text = model.Field2Label;
        Capacity.Text = model.Field2Value;
        ToolTip.SetTip(Capacity, Capacity.Text);
        SectorLabel.Text = model.Field3Label;
        Sector.Text = model.Field3Value;
        ToolTip.SetTip(Sector, Sector.Text);
        MenuLabel.Text = model.Field4Label;
        CardMenu.Text = model.Field4Value;
        ToolTip.SetTip(CardMenu, CardMenu.Text);
        GameLabel.Text = model.Field5Label;
        CardGames.Text = model.Field5Value;
        ToolTip.SetTip(CardGames, CardGames.Text);
        BufferLabel.Text = model.Field6Label;
        Buffer.Text = model.Field6Value;
        ToolTip.SetTip(Buffer, Buffer.Text);
        ConnectionLabel.Text = model.StatusLabel;
        ConnectionStatus.Text = model.StatusValue;
        ToolTip.SetTip(ConnectionStatus, ConnectionStatus.Text);
    }
}
