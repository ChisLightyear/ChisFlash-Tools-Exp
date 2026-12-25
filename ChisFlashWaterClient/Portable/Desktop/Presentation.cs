using Avalonia.Automation;
using Avalonia.Controls;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using Profile = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private void Localize()
    {
        Title = $"{TClient("desk_title", "ChisFlash Water Client")} {DesktopApp.DisplayVersion}";
        ThemeLabel.Text = TClient("desk_theme", "Theme");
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
        ExportButton.Content = TClient("desk_export_image", "Export image");
        BurnButton.Content = TClient("desk_start_burn", "Start burn");
        LogButton.Content = TClient("desk_log", "Log");
        ToolTip.SetTip(Up, TClient("desk_move_up", "Move up"));
        ToolTip.SetTip(Down, TClient("desk_move_down", "Move down"));
        ToolTip.SetTip(Sizes, TClient("desk_offline_cap", "Offline image capacity"));
        ToolTip.SetTip(MatchCoversButton, TClient("desk_btn_match_covers_tip", "Match covers for GBA games with missing or cleared covers (keeps existing and manual covers)"));
        ToolTip.SetTip(ManageCoversButton, TClient("desk_btn_manage_covers_tip", "Manage, pick, clear, or fetch covers in a compact list"));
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
        MenuItem Replace() => Command(TClient("desk_menu_replace_rom", "Replace ROM…"), () => AddGames(true));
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
        var openGithubItem = new MenuItem { Header = T("updates", "release_notes_github", "View releases on GitHub") };
        openGithubItem.Click += (_, _) => OpenReleasesPage(ClientReleaseUpdate.ReleasesPage);
        string helpHeader = availableUpdate is not null
            ? T("updates", "help_available", "Help · Update available")
            : T("updates", "help", "Help");

        Commands.ItemsSource = new[]
        {
            Group("ROM", Command(TClient("desk_menu_add_rom", "Add ROM…"), () => AddGames(false)), Replace(), RomOut(),
                Command(TClient("desk_menu_nes_cfg", "NES configuration…"), ConfigureNes),
                Command(TClient("desk_menu_edit_game", "Edit game…"), EditRow), new Separator(),
                Command(TClient("desk_menu_remove_sel", "Remove selected"), RemoveSelected), Command(TClient("desk_menu_clear_ws", "Clear workspace"), ClearWorkspace),
                new Separator(), Command(TClient("desk_menu_export_img", "Export image…"), ExportImage, true)),
            Group(TClient("desk_menu_cartridge", "Cartridge"), Command(TClient("desk_menu_refresh", "Refresh devices"), () => RefreshDevices(true)),
                Command(TClient("desk_analyze", "Analyze cart"), Scan),
                Command(LocalizedText.T("client", "cfg_menu_item", "Cartridge Configuration…"), OpenCartridgeConfig),
                Command(TClient("desk_menu_burn", "Start burn…"), ProgramCard, true), new Separator(),
                MaintenanceCommand(Maintenance.RebuildMix, TClient("desk_menu_rebuild_mix", "Rebuild MIX configuration…")),
                MaintenanceCommand(Maintenance.UnlockPpb, TClient("desk_menu_unlock_ppb", "Unlock PPB…")),
                MaintenanceCommand(Maintenance.EraseConfiguration, TClient("desk_menu_erase_cfg", "Erase configuration…")),
                MaintenanceCommand(Maintenance.EraseNor, TClient("desk_menu_erase_nor", "Erase entire NOR…"))),
            Group(TClient("desk_menu_saves", "Saves"), SaveOut(), SaveIn(), new Separator(), ClearSave()),
            Group(TClient("desk_menu_resources", "Resources"), Command(TClient("desk_menu_choose_menu", "Choose menu…"), AddMenu), Cover(), ClearCoverItem(), ManageCovers(),
                Command(TClient("desk_menu_batch_online_cover", "Match missing covers"), BatchFetchOnlineCovers, true),
                Command(TClient("desk_menu_online_cover_source", "Online cover source…"), ChooseOnlineCoverSource),
                Command(TClient("desk_menu_sync_gba", "Sync GBA menus…"), SyncMenu, true),
                Command(TClient("desk_menu_change_bg", "Change LK background…"), ChooseBackground),
                Command(TClient("desk_menu_choose_font", "Choose GB / MIX font…"), ChooseFont)),
            Group(helpHeader, checkUpdateItem, autoUpdateItem, new Separator(), openGithubItem),
        };
        Games.ContextMenu = new ContextMenu
        {
            ItemsSource = new object[] { Command(TClient("desk_menu_edit_game", "Edit game…"), EditRow), Replace(), RomOut(), Cover(), ClearCoverItem(), ManageCovers(),
                new Separator(), SaveOut(), SaveIn(), ClearSave(), new Separator(), Command(TClient("desk_menu_remove_sel", "Remove selected"), RemoveSelected) },
        };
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
            PortLabel.Text = mtp ? LocalizedText.T("value", "mtp_usb") : TClient("desk_port", "Serial port");
            ModuleLabel.Text = mtp ? MtpCartridgeSession.Text("mtp_protocol") : TClient("desk_programmer", "Programmer");
            modules = mtp ? [session.Module] : [null, .. ProgrammerModules.Choices];
            Modules.ItemsSource = modules.Select(m => m?.DisplayName((Ports.SelectedItem as DeviceChoice)?.Id)
                ?? TClient("desk_select_programmer", "Select programmer")).ToArray();
            Modules.SelectedIndex = Math.Max(0, Array.IndexOf(modules, session.Module));
            Modules.IsEnabled = session.PortName is not null && !mtp;
            Profiles.IsEnabled = Sizes.IsEnabled = !mtp;
            Modes.SelectedIndex = session.IsGb ? 1 : 0;
            Modes.IsEnabled = capabilities.SupportsGba && capabilities.SupportsGb;
            profiles = session.Profiles(includeCameraTool: true).ToArray();
            Profiles.ItemsSource = profiles.Select(session.ProfileName).ToArray();
            Profiles.SelectedIndex = Array.IndexOf(profiles, session.Profile);
            Sizes.SelectedIndex = Array.IndexOf(capacities, session.CapacityMiB);
            Sizes.IsVisible = !session.IsGb && !session.IsSingle;
            var moduleBundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
            bool hasConfig = moduleBundle?.Config.IsAvailable == true;
            ConfigButton.IsVisible = hasConfig;
            ConfigSummary.IsVisible = hasConfig;
            ConfigSummary.Text = FormatConfigSummary(moduleBundle);
            ToolTip.SetTip(ConfigSummary, moduleBundle?.Config.NotReadyReason ?? ConfigSummary.Text);
            MenuButton.IsVisible = session.CanHaveMenu;
            MenuButton.Content = session.HasMenu ? TClient("desk_change_menu", "Change menu") : TClient("desk_add_menu", "Add menu");
            RenderHardwareCard(scan, session.ActiveIdentity);
            ColHeader.Text = session.IsMix ? "Mapper" : TClient("desk_col_header", "Header");
            var rows = session.Rows().ToArray();
            Games.ItemsSource = rows;
            Games.SelectedItem = rows.FirstOrDefault(r => r.Index == selection) ?? rows.FirstOrDefault(r => r.Index >= 0 && !r.Empty);
            EmptyHint.IsVisible = session.GameCount == 0 && !session.IsFixed;
            DropTitle.Text = TClient("desk_drop_title", "Drop games here or click Add ROM");
            DropDetails.Text = session.IsMix ? "NES  ·  MD  ·  SNES  ·  ZIP" : session.IsGb ? "GB  ·  GBC  ·  ZIP" : "GBA  ·  AGB  ·  ZIP";
            var cap = session.GetCapacitySummary();
            string count = TfClient("desk_game_count", "{0} games", session.GameCount);
            static string FormatMiBNum(long bytes) => $"{bytes / 1048576d:0.##}";
            if (session.GameCount == 0 && cap.AllocatedTotalBytes == 0)
            {
                Summary.Text = count;
                Summary.Classes.Set("over-capacity", false);
                ToolTip.SetTip(Summary, count);
            }
            else if (cap.IsOverCapacity)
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
            else
            {
                Summary.Classes.Set("over-capacity", false);
                if (cap.CapacityBytes > 0)
                {
                    Summary.Text = TfClient("desk_summary_cap",
                        "{0}  ·  {1} / {2} MiB",
                        count, FormatMiBNum(cap.AllocatedTotalBytes), FormatMiBNum(cap.CapacityBytes));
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

    private void UpdateActions()
    {
        bool game = Selected is { Index: >= 0, Empty: false };
        RemoveButton.IsEnabled = Selected is { Empty: false };
        EditButton.IsEnabled = game && !session.IsRtc && session.Profile != Profile.Vfhram;
        ExportGameButton.IsEnabled = game;
        SaveButton.IsEnabled = game || session.IsMix;
        bool canCovers = session.CanBatchMatchCovers;
        MatchCoversButton.IsVisible = ManageCoversButton.IsVisible = canCovers;
        MatchCoversButton.IsEnabled = ManageCoversButton.IsEnabled = canCovers && session.GameCount > 0;
        bool canMove = game && !session.ActiveCapabilities.UsesMtpObjectStorage && !session.IsFixed;
        Up.IsEnabled = canMove && Selected!.Index > 0;
        Down.IsEnabled = canMove && Selected!.Index < session.GameCount - 1;
        ExportButton.IsEnabled = session.HasContent;
        ClearButton.IsEnabled = session.HasContent;
        BurnButton.IsEnabled = session.HasContent || session.Changed;
        UpdateActionHighlights();
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (UpdateGpioCard(bundle))
        {
            var prev = Preview.Source;
            Preview.Source = null;
            (prev as IDisposable)?.Dispose();
            Preview.IsVisible = false;
            PreviewHint.IsVisible = false;
            return;
        }
        GpioCard.IsVisible = false;
        Preview.IsVisible = true;
        PreviewHint.IsVisible = true;
        PreviewHint.Text = TClient("desk_preview_hint", "Menu preview");
        ToolTip.SetTip(Preview, session.Changed ? TClient("desk_preview_pending", "Pending preview · Click to enlarge")
            : TClient("desk_preview_installed", "Installed preview · Click to enlarge"));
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
        bool readyToWrite = !session.IsOfficialGba && !session.IsOfficialGbc && session.HasCartResponse && session.Changed;
        Refresh.Classes.Set("primary", offline);
        Analyze.Classes.Set("primary", needsScan);
        Add.Classes.Set("primary", !needsScan && !readyToWrite && session.GameCount == 0 &&
            session.Profile != Profile.GbcUnselected);
        MenuButton.Classes.Set("guide", session.GameCount > 0 && !session.HasMenu);
        ExportButton.Classes.Set("primary", offline && session.HasContent);
        BurnButton.Classes.Set("primary", readyToWrite);
    }

    private static bool HasVisibleGpio(CartridgeGpioCapabilities gpio) =>
        gpio.Clock is GbaClockKind.RealTime or GbaClockKind.Virtual ||
        gpio.Gyro == CartridgeGyroKind.Present ||
        gpio.Rumble is CartridgeRumbleKind.Standard or CartridgeRumbleKind.Linear;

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

        // 无时钟单卡：优先展示陀螺仪实时卡片（1.2V / 1.2L），其余展示外设摘要
        bool hasGyro = bundle.Gpio.Gyro == CartridgeGyroKind.Present;
        if (hasGyro)
        {
            string rumbleLabel = bundle.Gpio.Rumble switch
            {
                CartridgeRumbleKind.Linear => TClient("gpio_linear", "Linear"),
                CartridgeRumbleKind.Standard => TClient("gpio_rumble_standard", "Rumble"),
                _ => "GPIO",
            };
            GpioTitle.Text = TClient("gpio_gyro", "Gyro") + " · " + rumbleLabel;
            if (lastGyroSample is { IsDetected: true } g)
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
                GpioPrimary.Text = TClient("gpio_z_tilt", "Z-Gyro / Tilt");
                GpioSecondary.Text = bundle.Config is HapticBankV2ConfigStrategy hb
                    ? TfClient("gpio_haptic_slots", "{0}-slot haptics", hb.ExpectedSlotCount)
                    : TClient("gpio_lsm6dsr_sensor", "LSM6DSR sensor");
            }
            GpioBadge.Text = TClient("gpio_click_monitor", "Click to monitor");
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
        bundle ??= CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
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
        string unknown = TClient("id_unknown", "Unknown");
        if (scan?.IsMtpMode == true)
        {
            CardLabel.Text = TClient("id_card_type", "Cartridge");
            Chip.Text = MtpCartridgeSession.Text("mtp_card");
            NorIdLabel.Text = MtpCartridgeSession.Text("mtp_protocol");
            NorId.Text = "MTP";
            ToolTip.SetTip(NorId, NorId.Text);
            CapacityLabel.Text = TClient("desk_capacity", "Capacity");
            Capacity.Text = $"{scan.MtpStorageTotalBytes / 1048576d:0.##} MiB";
            SectorLabel.Text = MtpCartridgeSession.Text("mtp_space");
            Sector.Text = MtpCartridgeSession.Text("mtp_free", scan.MtpStorageFreeBytes / 1048576d);
            MenuLabel.Text = TClient("desk_menu", "Installed menu");
            CardMenu.Text = scan.MtpMenuFileName ?? TClient("chdr_label", "CHDR v2");
            GameLabel.Text = TClient("desk_games", "Installed games");
            CardGames.Text = scan.Entries.Count.ToString();
            BufferLabel.Text = MtpCartridgeSession.Text("mtp_directory");
            Buffer.Text = TClient("chdr_label", "CHDR v2");
            ConnectionLabel.Text = TClient("desk_status_label", "Device status");
            ConnectionStatus.Text = TClient("desk_conn_ok", "Responding");
            return;
        }
        if (identity.IsOfficial && identity.Platform == CartridgePlatform.GB_GBC)
        {
            CardLabel.Text = TClient("id_card_type", "Cartridge");
            Chip.Text = TClient("id_card_official_gbc", "Official · GB/GBC");
            NorIdLabel.Text = TClient("id_game_title", "Game title");
            NorId.Text = identity.GameTitle ?? unknown;
            ToolTip.SetTip(NorId, NorId.Text);
            CapacityLabel.Text = TClient("id_rom_capacity", "ROM size");
            Capacity.Text = identity.RomSizeBytes is > 0 ? FormatByteSize(identity.RomSizeBytes.Value) : unknown;
            SectorLabel.Text = TClient("id_mapper", "Mapper");
            Sector.Text = CartridgeIdentityBuilder.FormatGbcMapperName(identity.GbcMapper, identity.RawGbcCartridgeType);
            MenuLabel.Text = TClient("id_save_type", "Save type");
            CardMenu.Text = identity.SaveSizeBytes is > 0
                ? $"{identity.SaveMediumLabel} · {FormatByteSize(identity.SaveSizeBytes.Value)}"
                : identity.SaveMediumLabel ?? unknown;
            GameLabel.Text = TClient("id_peripherals", "Peripherals");
            CardGames.Text = identity.PeripheralsLabel ?? "—";
            BufferLabel.Text = TClient("id_rom_access", "ROM access");
            Buffer.Text = TClient("id_readonly", "Read-only (Mask ROM)");
            ConnectionLabel.Text = TClient("desk_status_label", "Device status");
            ConnectionStatus.Text = session.PortName is null
                ? TClient("desk_conn_offline", "Offline")
                : TClient("desk_conn_ok", "Responding");
            return;
        }

        if (identity.IsOfficial && identity.Platform == CartridgePlatform.GBA)
        {
            CardLabel.Text = TClient("id_card_type", "Cartridge");
            Chip.Text = TClient("id_card_official_gba", "Official · GBA");
            NorIdLabel.Text = TClient("id_game_title", "Game title");
            NorId.Text = identity.GameTitle ?? unknown;
            ToolTip.SetTip(NorId, NorId.Text);
            CapacityLabel.Text = TClient("id_game_code", "Game code");
            Capacity.Text = identity.GameCode ?? unknown;
            SectorLabel.Text = TClient("id_rom_type", "ROM type");
            Sector.Text = identity.RomTypeLabel;
            MenuLabel.Text = TClient("id_save_chip", "Save chip");
            CardMenu.Text = identity.SaveMediumLabel ?? unknown;
            GameLabel.Text = TClient("id_save_capacity", "Save size");
            CardGames.Text = identity.SaveSizeBytes is > 0 ? FormatByteSize(identity.SaveSizeBytes.Value) : unknown;
            BufferLabel.Text = TClient("id_peripherals", "Peripherals");
            Buffer.Text = identity.PeripheralsLabel ?? "—";
            ConnectionLabel.Text = TClient("id_rom_access", "ROM access");
            ConnectionStatus.Text = TClient("id_readonly", "Read-only (Mask ROM)");
            return;
        }

        // 烧录卡或未分析状态：保持原有 NOR 芯片信息布局
        CardLabel.Text = TClient("desk_nor_chip", "NOR chip");
        NorIdLabel.Text = "NOR ID";
        CapacityLabel.Text = TClient("desk_capacity", "Capacity");
        SectorLabel.Text = TClient("desk_sector", "Sector size");
        MenuLabel.Text = TClient("desk_menu", "Installed menu");
        GameLabel.Text = TClient("desk_games", "Installed games");
        BufferLabel.Text = TClient("desk_buffer", "Write buffer");
        ConnectionLabel.Text = TClient("desk_status_label", "Device status");

        Chip.Text = string.IsNullOrWhiteSpace(scan?.ChipName) ? "—" : scan.ChipName;
        NorId.Text = string.IsNullOrWhiteSpace(scan?.RawNorIdHex) ? "—" : scan.RawNorIdHex;
        ToolTip.SetTip(NorId, NorId.Text);
        Capacity.Text = scan?.Geometry.DeviceSizeBytes > 0 ? $"{scan.Geometry.DeviceSizeBytes / 1048576d:0.##} MiB" : "—";
        Sector.Text = scan?.Geometry.SectorSizeBytes > 0 ? $"{scan.Geometry.SectorSizeBytes / 1024d:0.##} KiB" : "—";
        Buffer.Text = scan?.Geometry.BufferWriteBytes > 0 ? $"{scan.Geometry.BufferWriteBytes} B" : "—";
        CardMenu.Text = scan?.IsChdrDetected == true ? LocalizedText.T("client", "chdr_label", "CHDR v2") :
            scan is null || scan.IsNorProbeOnly ? "—" : scan.IsFcMbcxContent ? "MIX" :
            scan.HasBeggarMaxDirectoryHeaders ? "MBCX" : scan.IsSimplifiedNsGbaMenuDetected ? "NS Lite" :
            scan.IsUniversalGbaMenuDetected ? "NS" : scan.MenuConfig.IsDetected ? "LK" : TClient("desk_not_detected", "Not detected");
        CardGames.Text = scan is null || scan.IsNorProbeOnly && !scan.HasGbaHeaderScan ? "—" :
            scan.Games.Count(g => !g.IsMenu).ToString();
        ConnectionStatus.Text = session.PortName is null ? TClient("desk_conn_offline", "Offline") :
            scan is null ? TClient("desk_conn_pending", "Not analyzed") : session.HasCartResponse ? TClient("desk_conn_ok", "Responding") : TClient("desk_conn_no_id", "No NOR ID");
    }

    private static string FormatByteSize(int bytes) => bytes switch
    {
        0x108000 => "1.03 MiB",
        >= 1048576 => $"{bytes / 1048576d:0.##} MiB",
        >= 1024 => $"{bytes / 1024d:0.##} KiB",
        _ => $"{bytes} B",
    };
}
