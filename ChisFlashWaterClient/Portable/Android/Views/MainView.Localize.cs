using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private static string TM(string key, string fallback) => LocalizedText.T("mobile", key, fallback);
    private static string TMf(string key, string fallback, params object[] args) => LocalizedText.Tf("mobile", key, fallback, args);

    private void LocalizeUi()
    {
        TopSubtitle.Text = TM("subtitle", "2.046 r53 · Android ARM64");
        NavCart.Content = TM("nav_cart", "Cart");
        NavSaves.Content = TM("nav_saves", "Saves");
        NavPeripherals.Content = TM("nav_peripherals", "Tools");
        NavSettings.Content = TM("nav_settings", "Settings");

        BtnCancelOp.Content = TM("btn_cancel", "Cancel");
        ProgressStageText.Text = TM("working", "Working…");

        // Tab 0
        BtnRefreshUsb.Content = TM("btn_refresh_usb", "Refresh / Auth");
        DevicePicker.PlaceholderText = TM("device_picker_hint", "Select programmer port");
        ProgrammerPicker.PlaceholderText = TM("prog_picker_hint", "Programmer model");
        BtnBootGbLink.Content = TM("btn_boot_gblink", "Boot GB-Link");
        ProfilePicker.PlaceholderText = TM("profile_picker_hint", "Cartridge profile");
        BtnAnalyzeCart.Content = TM("btn_analyze", "Analyze Cart");
        BtnMaintain.Content = TM("btn_maintain", "Tools…");
        BtnCartConfig.Content = TM("btn_cart_config", "Config…");
        BtnGpioQuickAction.Content = TM("gpio_open_tools", "Open Tools");
        PreviewTitleText.Text = TM("preview_title", "Menu Screen Preview");
        PreviewHintText.Text = TM("preview_hint", "Tap a game row below to preview and edit title, patches or save");
        BtnChooseMenuQuick.Content = TM("btn_choose_menu_quick", "Choose / Change Menu");
        LblQueueTitle.Text = TM("queue_title", "Workspace Queue");
        BtnSortQueue.Content = session.CanSortGames && session.IsGamesSortedByTitle(ascending: true)
            ? TM("btn_sort_za_short", "Z↑A")
            : TM("btn_sort_az_short", "A↓Z");
        QueueEmptyText.Text = TM("queue_empty", "Workspace is empty. Tap + Scan Dir to pick from a ROM folder, or + File for a single ROM/ZIP.");
        BtnScanRomDir.Content = TM("btn_scan_rom", "+ Scan Dir");
        BtnPickSingleRom.Content = TM("btn_pick_rom", "+ File");
        BtnChooseMenu.Content = session.IsSuperChisSession
            ? LocalizedText.T("client", "superchis_btn_update_fw", "Update FW…")
            : TM("btn_choose_menu", "Menu");
        BtnQueueMore.Content = TM("btn_queue_more", "More…");
        BtnExportImage.Content = TM("btn_export_image", "Export Image");
        BtnStartBurn.Content = TM("btn_start_burn", "Start Burn");
        UpdatePortPanelVisibility();

        // Tab 1
        LblSaveHeader.Text = TM("save_header", "Cartridge ↔ Emulator Save Sync");
        LblSaveDesc.Text = TM("save_desc", "Grant access to your mGBA / Pizza Boy / RetroArch save folder once to export and restore saves directly. Saves with RTC footers prompt for clock sync.");
        BtnPickSaveDir.Content = TM("btn_pick_save_dir", "Grant Save Folder");
        BtnRefreshSaveDir.Content = TM("btn_refresh", "Refresh");
        LblSaveTargetTitle.Text = TM("save_target_title", "Selected Game Save");
        SaveGamePicker.PlaceholderText = TM("save_game_picker_hint", "Analyze a cartridge to list installed games");
        BtnExportSave.Content = TM("btn_export_save", "Export Save");
        BtnImportSave.Content = TM("btn_import_save", "Import File");
        BtnClearSave.Content = TM("btn_clear_save_short", "Clear");
        LblChipSaveTitle.Text = TM("chip_save_title", "Current SRAM/FRAM Chip Save");
        BtnExportChipSave.Content = TM("chip_save_export", "Export Chip");
        BtnImportChipSave.Content = TM("chip_save_import", "Import Chip");
        BtnClearChipSave.Content = TM("chip_save_clear", "Clear");
        SaveStatusText.Text = TM("save_hint", "Official GBA/GBC, CHDR, MBC5 fixed-slot and MIX carts all use the shared desktop save pipeline.");
        LblSaveFilesTitle.Text = TM("save_files_title", "Files in Granted Folder (.sav / .json)");
        SaveFilesEmptyText.Text = TM("save_files_empty", "Save files appear here after granting a folder. Tap Write to restore to the selected game.");

        // Tab 2: Camera
        LblCamTitle.Text = TM("cam_title", "Game Boy Pocket Camera (MAC-GBD)");
        BtnCamRead.Content = TM("cam_btn_read", "Read");
        BtnCamOpenSav.Content = TM("cam_btn_open_sav", "Open .sav");
        BtnCamSaveSav.Content = TM("cam_btn_save_sav", "Save .sav");
        BtnCamWrite.Content = TM("cam_btn_write", "Write");
        CamShowDeleted.Content = TM("cam_show_deleted", "Deleted");
        BtnCamExportPng.Content = TM("cam_btn_export_png", "Export PNG");
        BtnCamExportAll.Content = TM("cam_btn_export_all", "Export All");
        BtnCamRestore.Content = TM("cam_btn_restore", "Restore");
        BtnCamImportImg.Content = TM("cam_btn_import_img", "Import Phone Photo to Current Slot");
        ExpCamLive.Header = TM("cam_live_header", "Live View (Carbonate / LK Mode)");
        CamLiveCapHint.Text = TM("cap_camera_live_hint", "Live View requires Carbonate / LK programmer.");
        CamBrightLabel.Text = TMf("cam_bright_fmt", "Bright {0}", (int)CamBrightSlider.Value);
        CamContrastLabel.Text = TMf("cam_contrast_fmt", "Contrast {0}", (int)CamContrastSlider.Value);
        CamSharpen.Content = TM("cam_sharpen", "Sharpen");
        BtnCamCaptureOnce.Content = TM("cam_btn_once", "Capture");
        BtnCamStream.Content = camCaptureCts is not null ? TM("cam_btn_stop", "Stop") : TM("cam_btn_stream", "Live Stream");
        BtnCamSaveFrame.Content = TM("cam_btn_save_frame", "Save Frame");
        BtnCamStoreFrame.Content = TM("cam_btn_store_frame", "Store to Album");
        if (camData is null)
        {
            CamCountText.Text = TM("cam_not_loaded", "No album loaded");
            CamCaptionText.Text = TM("cam_empty_caption", "Open a 128 KiB .sav offline or read from a Pocket Camera cart");
        }
        if (camLiveFrame is null)
            CamExposureText.Text = TM("cam_exposure_empty", "Exposure: —");

        // Tab 2: RTC / Gyro / Haptics
        LblRtcTitle.Text = TM("rtc_title", "RTC Clock & 1.1V Virtual Speed Probe");
        RtcPhoneText.Text = TMf("rtc_phone_fmt", "Phone time: {0}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        if (!rtcHasRead) RtcCartText.Text = TM("rtc_cart_empty", "Cart time: Not read");
        BtnReadRtc.Content = TM("rtc_btn_read", "Read");
        BtnMeasureRtc.Content = TM("rtc_btn_measure", "Measure");
        BtnSyncRtc.Content = TM("rtc_btn_sync_short", "Sync Time");
        BtnRtcOffset.Content = TM("rtc_btn_offset", "Offset from .sav");
        BtnEditRtc.Content = TM("rtc_btn_edit", "Manual Edit / Reset…");
        LblGyroTitle.Text = TM("gyro_title", "1.2L Gyro / Tilt & Haptic Bank");
        if (!gyroHasRead) GyroText.Text = TM("gyro_empty", "Waiting (requires a 1.2L / 1.2V cartridge)");
        BtnReadGyro.Content = TM("gyro_btn_read", "Read Gyro");
        BtnReadTilt.Content = TM("tilt_btn_read", "Read Tilt");
        BtnZeroGyro.Content = LocalizedText.T("client", "imu_btn_zero", "Zero");
        BtnPulseRumble.Content = LocalizedText.T("client", "imu_btn_rumble", "Pulse Rumble (120ms)");
        BtnMonitorGyro.Content = sensorMonitorCts is not null ? TM("btn_stop_monitor", "Stop Monitor") : TM("btn_auto_monitor", "Live Monitor");
        if (!hapticsHasRead) HapticsText.Text = TM("haptics_empty", "Haptic bank: Not queried");
        BtnQueryHaptics.Content = TM("haptics_btn_query", "Query Bank");
        BtnWriteHaptics.Content = TM("haptics_btn_write", "Write JSON Bank");

        // Tab 3: Settings & Log
        LblSettingsTitle.Text = TM("settings_title", "General Settings");
        LblLanguage.Text = TM("settings_language", "Language");
        LblTheme.Text = TM("settings_theme", "Theme");
        RefreshThemePickerItems();
        RefreshProgrammerPickerItems();
        LblCoverSource.Text = TM("settings_cover_source", "Online Cover Source");
        LblWaitcnt.Text = TM("settings_waitcnt", "Enable WAITCNT patch by default (GBA)");
        LblLowBatt.Text = TM("settings_low_batt", "Low battery warning (<20%)");
        BtnPickFont.Content = TM("settings_pick_font", "Import Font");
        LblAutoUpdate.Text = TM("settings_auto_update", "Check for updates on startup");
        BtnCheckUpdate.Content = TM("settings_check_update", "Check for Updates");
        VersionInfoText.Text = TMf("settings_version_fmt", "Current version: {0}", App.Activity?.GetDisplayVersion() ?? "2.046 r53");
        LblAutoSyncMenu.Text = TM("settings_auto_sync_menu", "Automatically sync GBA menus on startup");
        BtnSyncMenus.Content = TM("settings_sync_menu_now", "Sync Menus");
        BtnImportFlashGbx.Content = TC("fgbx_btn_import_short", "Import .txt");
        BtnSyncFlashGbx.Content = TC("fgbx_btn_sync_short", "Sync");
        ChkFlashGbxVerify.Content = TC("fgbx_chk_verify", "Verify");
        ChkFlashGbxChipErase.Content = TC("fgbx_chk_chip_erase", "Prefer chip erase");
        BtnFlashGbxEraseChip.Content = TC("fgbx_btn_erase_chip", "Erase chip");
        BtnFlashGbxSwitch.Content = TC("fgbx_btn_switch", "Switch config…");
        UpdateMenuVersionLabel();
        UpdateFlashGbxUi();
        BtnUpdateBadge.Content = TM("upd_badge_new", "Update");
        BtnClearCache.Content = TM("settings_clear_cache", "Clear SAF Cache");
        BtnAbout.Content = TM("settings_about", "About & Acknowledgements");
        LblLogTitle.Text = TM("log_title", "Activity Log");
        BtnClearLog.Content = TM("btn_clear", "Clear");

        string fontName = AppConfigService.LoadGbcFontName() is { Length: > 0 } saved
            ? saved : TM("font_default", "Built-in default");
        FontPathText.Text = TMf("font_label", "GB/MIX Font: {0}", fontName);

        UpdateDirLabels();
        UpdateCoverSourceButton();
        UpdateUsbHeaderTexts();
        UpdateCartInfoText();
        UpdateCapabilityDrivenUi();
        RefreshCameraPalettes();
    }

    private void UpdateMenuVersionLabel()
    {
        string version = GbaMenuSync.GetActiveTag()
            ?? GbaMenuSync.GetBundledTag()
            ?? TM("menu_sync_bundled", "Bundled");
        MenuVersionText.Text = TMf("settings_menu_version_fmt", "GBA menus: {0}", version);
    }

    private void UpdateDirLabels()
    {
        RomDirText.Text = romTreeUri is not null
            ? TMf("rom_dir_set", "ROM scan folder: {0}", romTreeUri.LastPathSegment ?? romTreeUri.ToString() ?? "")
            : TM("rom_dir_unset", "ROM scan folder: Not granted");
        SaveDirText.Text = saveTreeUri is not null
            ? TMf("save_dir_set", "Save folder: {0}", saveTreeUri.LastPathSegment ?? saveTreeUri.ToString() ?? "")
            : TM("save_dir_unset", "Save folder: Not granted (uses system Save dialog)");
    }

    private void RefreshCameraPalettes()
    {
        int prev = CamPalettePicker.SelectedIndex;
        updatingUi = true;
        try
        {
            CamPalettePicker.ItemsSource = Enumerable.Range(0, 6).Select(i => CameraText.Get($"palette{i}")).ToArray();
            CamPalettePicker.SelectedIndex = prev >= 0 ? prev : 3;
        }
        finally { updatingUi = false; }
    }
}
