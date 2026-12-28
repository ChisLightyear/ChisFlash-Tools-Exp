using Android.Provider;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ChisFlashWaterClient.AndroidApp.Services;
using ChisFlashWaterClient.AndroidApp.Usb;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;

using AvBitmap = Avalonia.Media.Imaging.Bitmap;
using AvButton = Avalonia.Controls.Button;
using AvCheckBox = Avalonia.Controls.CheckBox;
using AvColor = Avalonia.Media.Color;
using AvImage = Avalonia.Controls.Image;
using AvOrientation = Avalonia.Layout.Orientation;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private sealed record ScannedRomItem(
        string DisplayName,
        string RelativePath,
        string Extension,
        long SizeBytes,
        Android.Net.Uri Uri);

    private const int CoverThumbCacheCapacity = 64;
    private readonly Dictionary<string, AvBitmap> coverThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> coverThumbLru = new();
    private readonly List<AvBitmap> coverMgrThumbBitmaps = [];
    private int queueRenderGeneration;
    private int previewRenderGeneration;

    private void ClearCoverThumbCache()
    {
        foreach (var bmp in coverThumbCache.Values) bmp.Dispose();
        coverThumbCache.Clear();
        coverThumbLru.Clear();
    }

    private AvBitmap? TryGetCachedThumb(string cacheKey)
    {
        if (!coverThumbCache.TryGetValue(cacheKey, out var bmp)) return null;
        coverThumbLru.Remove(cacheKey);
        coverThumbLru.AddFirst(cacheKey);
        return bmp;
    }

    private void PutCachedThumb(string cacheKey, AvBitmap bmp)
    {
        if (coverThumbCache.TryGetValue(cacheKey, out var existing))
        {
            if (ReferenceEquals(existing, bmp)) return;
            coverThumbLru.Remove(cacheKey);
            coverThumbCache[cacheKey] = bmp;
            coverThumbLru.AddFirst(cacheKey);
            // 避免正在显示的位图被同步释放，旧条目留给 GC
            return;
        }
        coverThumbCache[cacheKey] = bmp;
        coverThumbLru.AddFirst(cacheKey);
        while (coverThumbLru.Count > CoverThumbCacheCapacity && coverThumbLru.Last is { } oldest)
        {
            coverThumbLru.RemoveLast();
            if (coverThumbCache.Remove(oldest.Value, out var evicted))
            {
                // 延迟由 GC 处理，避免列表滚动中异步引用触发 ObjectDisposedException
                _ = evicted;
            }
        }
    }

    private Android.Hardware.Usb.UsbDevice? activeMtpDevice;

    private Android.Hardware.Usb.UsbDevice? ActiveUsbDevice => activeUsb?.Device ?? activeMtpDevice;

    private bool HasActiveUsbPermission =>
        ActiveUsbDevice is { } dev && AndroidUsbSerialManager.HasPermission(dev);

    private void SyncActiveUsbHandle(DeviceChoice? chosen)
    {
        if (chosen is null)
        {
            activeUsb = null;
            activeMtpDevice = null;
            return;
        }
        activeUsb = usbEntries.FirstOrDefault(u => string.Equals(u.PortKey, chosen.Port, StringComparison.OrdinalIgnoreCase));
        if (activeUsb is not null)
        {
            activeMtpDevice = null;
            return;
        }
        if (chosen.Port.StartsWith("MTP::", StringComparison.Ordinal))
            activeMtpDevice = AndroidUsbMtpManager.FindMtpDevice(chosen.Id);
        else
            activeMtpDevice = null;
    }

    private void RefreshDevices(bool requestPermission)
    {
        if (busy) return;
        string? prevPort = session.PortName;
        bool prevHasPerm = HasActiveUsbPermission;
        usbEntries = AndroidUsbSerialManager.RefreshDevices();
        AndroidUsbMtpManager.RefreshMtpDevices();

        bool selectionChanged = false;
        updatingUi = true;
        try
        {
            discoveredDevices = session.Discover(active: false);
            DevicePicker.ItemsSource = discoveredDevices.Select(d => d.Description).ToArray();
            if (discoveredDevices.Count > 0)
            {
                int keepIdx = string.IsNullOrWhiteSpace(prevPort)
                    ? -1
                    : discoveredDevices.ToList().FindIndex(d => string.Equals(d.Port, prevPort, StringComparison.OrdinalIgnoreCase));
                int targetIdx = keepIdx >= 0 ? keepIdx : 0;
                DevicePicker.SelectedIndex = targetIdx;
                var chosen = discoveredDevices[targetIdx];
                SyncActiveUsbHandle(chosen);
                if (keepIdx < 0 || HasActiveUsbPermission != prevHasPerm)
                {
                    session.SelectDevice(chosen, manualProgrammer);
                    selectionChanged = true;
                }
            }
            else
            {
                DevicePicker.SelectedIndex = -1;
                SyncActiveUsbHandle(null);
                if (prevPort is not null)
                {
                    session.SelectDevice(null);
                    selectionChanged = true;
                }
            }
        }
        finally { updatingUi = false; }

        UpdateUsbHeaderTexts();
        UpdateCapabilityDrivenUi();
        UpdateGbLinkBootButtonVisibility();
        UpdatePortPanelVisibility();
        if (selectionChanged)
        {
            InvalidateWorkspaceMutation();
            RefreshProfiles();
            RenderQueue();
            RefreshSaveGameList();
        }
    }

    private void RefreshProgrammerPickerItems()
    {
        updatingUi = true;
        try
        {
            var items = new List<string> { TM("prog_auto", "Auto-detect programmer") };
            items.AddRange(ProgrammerModules.Choices.Select(m => m.DisplayName("")));
            ProgrammerPicker.ItemsSource = items;
            int idx = manualProgrammer is null ? 0 : ProgrammerModules.Choices.ToList().IndexOf(manualProgrammer) + 1;
            ProgrammerPicker.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally { updatingUi = false; }
    }

    private void OnProgrammerSelectionChanged()
    {
        if (updatingUi || busy || ProgrammerPicker.SelectedIndex < 0) return;
        manualProgrammer = ProgrammerPicker.SelectedIndex == 0
            ? null
            : ProgrammerModules.Choices[ProgrammerPicker.SelectedIndex - 1];
        if (DevicePicker.SelectedIndex >= 0 && DevicePicker.SelectedIndex < discoveredDevices.Count)
            session.SelectDevice(discoveredDevices[DevicePicker.SelectedIndex], manualProgrammer);
        InvalidateWorkspaceMutation();
        RefreshProfiles();
        UpdateUsbHeaderTexts();
        UpdateCapabilityDrivenUi();
        UpdateGbLinkBootButtonVisibility();
        RenderQueue();
        RefreshSaveGameList();
    }

    private void UpdateGbLinkBootButtonVisibility()
    {
        BtnBootGbLink.IsVisible = session.Module is GbLinkProgrammer && session.IsGb;
        UpdatePortPanelVisibility();
    }

    private void UpdatePortPanelVisibility()
    {
        bool autoExpand = discoveredDevices.Count > 1 || manualProgrammer is not null || BtnBootGbLink.IsVisible;
        bool visible = portPanelManualExpanded || autoExpand;
        PortPickerPanel.IsVisible = visible;
        BtnTogglePortPanel.Content = visible
            ? TM("btn_ports_hide", "Hide ▴")
            : TM("btn_ports_show", "Ports ▾");
    }

    private async Task BootGbLinkAsync()
    {
        await EnsureReadyForHardwareAsync();
        await Task.Run(() => session.BootGbLink());
        AddLog(TM("gblink_booted", "Sent GB-Link GBC boot command."));
    }

    private void RefreshThemePickerItems()
    {
        updatingUi = true;
        try
        {
            ThemePicker.ItemsSource = new[]
            {
                TM("theme_system", "System"),
                TM("theme_light", "Light"),
                TM("theme_dark", "Dark"),
            };
            ThemePicker.SelectedIndex = AppConfigService.LoadAndroidThemeMode() switch
            {
                "light" => 1,
                "dark" => 2,
                _ => 0,
            };
        }
        finally { updatingUi = false; }
    }

    private void OnThemeChanged()
    {
        if (updatingUi || ThemePicker.SelectedIndex < 0) return;
        string mode = ThemePicker.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
        AppConfigService.SaveAndroidThemeMode(mode);
        ApplyThemeVariant(mode);
    }

    private static void ApplyThemeVariant(string mode)
    {
        if (Avalonia.Application.Current is not { } app) return;
        app.RequestedThemeVariant = mode switch
        {
            "light" => Avalonia.Styling.ThemeVariant.Light,
            "dark" => Avalonia.Styling.ThemeVariant.Dark,
            _ => Avalonia.Styling.ThemeVariant.Default,
        };
    }

    private void RestorePersistedDirectories()
    {
        var act = App.Activity;
        if (act is null) return;
        if (AppConfigService.LoadAndroidRomTreeUri() is { } romStr)
        {
            try
            {
                var uri = Android.Net.Uri.Parse(romStr);
                if (uri is not null && act.HasPersistedTreePermission(uri))
                {
                    romTreeUri = uri;
                    AddLog(TMf("dir_restored_rom", "Restored ROM folder: {0}", uri.LastPathSegment ?? ""));
                }
            }
            catch { }
        }
        if (AppConfigService.LoadAndroidSaveTreeUri() is { } saveStr)
        {
            try
            {
                var uri = Android.Net.Uri.Parse(saveStr);
                if (uri is not null && act.HasPersistedTreePermission(uri))
                {
                    saveTreeUri = uri;
                    AddLog(TMf("dir_restored_save", "Restored save folder: {0}", uri.LastPathSegment ?? ""));
                    _ = RunSafe(() => RefreshSaveDirListAsync(uri));
                }
            }
            catch { }
        }
    }

    private Task<int> ShowChoiceModalAsync(string title, IReadOnlyList<string> options, int selected = 0)
    {
        var tcs = new TaskCompletionSource<int>();
        var list = new ComboBox { ItemsSource = options, SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, options.Count - 1)), HorizontalAlignment = HorizontalAlignment.Stretch };
        ShowModalWithCancel(title, body =>
        {
            body.Children.Add(list);
        },
        () => tcs.TrySetCanceled(),
        (TM("btn_cancel", "Cancel"), "", () => { CloseModal(); tcs.TrySetCanceled(); }),
        (TM("btn_ok", "OK"), "primary", () =>
        {
            int idx = list.SelectedIndex;
            CloseModal();
            if (idx < 0) tcs.TrySetCanceled();
            else tcs.TrySetResult(idx);
        }));
        return tcs.Task;
    }

    private async Task SyncGbaMenusAsync()
    {
        CancelAutoGbaMenuSync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        AddLog(TM("menu_sync_checking", "Fetching GBA menu releases…"));
        var releases = await GbaMenuSync.GetReleasesAsync(ct);
        if (releases.Count == 0)
        {
            ShowNoticeModal(TM("menu_sync_title", "Sync GBA Menus"), TM("menu_sync_none", "No GBA menu releases found."));
            return;
        }
        var labels = new List<string> { TM("menu_sync_latest_all", "Sync latest (all menus)") };
        labels.AddRange(releases.Select(r =>
            TMf("menu_sync_count_fmt", "{0} ({1} menus)", r.Tag + (r.IsPrerelease ? " (beta)" : ""), r.EffectiveAssets.Count)));
        int idx = await ShowChoiceModalAsync(TM("menu_sync_title", "Sync GBA Menus"), labels.ToArray(), 0);
        GbaMenuSyncSummary? summary = idx == 0
            ? await GbaMenuSync.SyncLatestAsync(cancellationToken: ct)
            : await GbaMenuSync.SyncAsync(releases[idx - 1], cancellationToken: ct);
        UpdateMenuVersionLabel();
        string msg = summary is null
            ? TM("menu_sync_up_to_date", "All GBA menus are already up to date.")
            : TMf("menu_sync_done", "Synced GBA menu release: {0}", $"{summary.Tag} ({summary.FormatDetails()})");
        AddLog(msg);
        ShowNoticeModal(TM("menu_sync_title", "Sync GBA Menus"), msg);
    }

    private void UpdateUsbHeaderTexts()
    {
        var dev = ActiveUsbDevice;
        if (dev is null)
        {
            ConnBadge.Text = TM("conn_offline", "Offline");
            UpdateConnDot(connected: false, pending: false);
            DeviceTitle.Text = TM("usb_none_title", "No USB programmer connected");
            DeviceHint.Text = TM("usb_none_hint", "Connect a programmer via OTG (Beggar / Carbonate / WaterLink / GBxCart / Joey Jr / GB-Link / Game Bub)");
            return;
        }

        bool hasPerm = HasActiveUsbPermission;
        ConnBadge.Text = hasPerm ? TM("conn_connected", "Connected") : TM("conn_pending", "Pending");
        UpdateConnDot(connected: hasPerm, pending: !hasPerm);

        string displayProduct = activeUsb?.ProductName ?? (session.IsMtpSession ? "WaterLink Chimera" : dev.ProductName ?? "USB");
        string devId = activeUsb?.DeviceId ?? AndroidUsbMtpManager.BuildDeviceKey(dev);
        string portLabel = activeUsb?.PortKey ?? "USB MTP";
        string moduleName = session.Module?.DisplayName(devId)
            ?? activeUsb?.Module?.DisplayName(devId)
            ?? TM("usb_unknown_model", "Unknown model");
        string fwSuffix = session.ActiveCapabilities.FirmwareVersion is { } fw
            ? $" · {TMf("usb_fw_fmt", "FW v{0}", fw)}"
            : "";

        DeviceTitle.Text = displayProduct;
        DeviceHint.Text = session.IsMtpSession
            ? $"{moduleName}{fwSuffix} · {TM("cap_mtp_hint", "USB MTP mode: file-level CHDR v2 management.")}"
            : $"{moduleName}{fwSuffix} · {portLabel}";
    }

    private void UpdateCapabilityDrivenUi()
    {
        var caps = session.ActiveCapabilities;
        bool mtp = caps.UsesMtpObjectStorage || session.IsMtpSession;
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        bool isReadOnly = bundle?.Nor.IsReadOnly == true || session.IsOfficialGba || session.IsOfficialGbc;

        if (!busy)
        {
            ProgrammerPicker.IsEnabled = !mtp;
            ModePicker.IsEnabled = !mtp && caps.SupportsGba && caps.SupportsGb;
            ProfilePicker.IsEnabled = !mtp;
            CapacityPicker.IsEnabled = !mtp && !session.IsGb && !session.IsSingle;
            BtnMaintain.IsEnabled = !mtp && !isReadOnly;
            BtnStartBurn.IsEnabled = !isReadOnly && (session.HasContent || session.Changed);
            BtnExportImage.IsEnabled = !isReadOnly && session.HasContent;
            BtnScanRomDir.IsEnabled = !isReadOnly;
            BtnPickSingleRom.IsEnabled = !isReadOnly;
        }
        bool liveSupported = caps.SupportsCameraLiveView;
        CamLiveCapHint.IsVisible = !liveSupported;
        BtnCamCaptureOnce.IsEnabled = !busy && liveSupported;
        BtnCamStream.IsEnabled = camCaptureCts is not null || (!busy && liveSupported);
    }

    private async Task RefreshAndAuthorizeUsbAsync()
    {
        var prevBusy = busy;
        busy = false;
        try { RefreshDevices(false); }
        finally { busy = prevBusy; }
        var dev = ActiveUsbDevice;
        if (dev is null)
        {
            AddLog(TM("usb_not_detected", "No compatible USB OTG programmer detected."));
            return;
        }
        string displayName = activeUsb?.ProductName ?? (session.IsMtpSession ? "WaterLink Chimera" : dev.ProductName ?? "USB");
        if (!HasActiveUsbPermission)
        {
            AddLog(TMf("usb_req_perm", "Requesting USB permission for {0}…", displayName));
            bool ok = await AndroidUsbSerialManager.RequestPermissionAsync(dev);
            busy = false;
            try { RefreshDevices(false); }
            finally { busy = prevBusy; }
            AddLog(ok ? TM("usb_perm_ok", "USB permission granted.") : TM("usb_perm_denied", "USB permission denied."));
            if (!ok) return;
        }

        // 授权后执行主动枚举与 CH340/碳酸钙握手，补齐运行时固件信息与能力画像
        var activeChoices = await Task.Run(() => session.Discover(active: true));
        if (activeChoices.Count > 0)
        {
            string? currentPort = session.PortName;
            var match = currentPort is null
                ? activeChoices[0]
                : activeChoices.FirstOrDefault(c => string.Equals(c.Port, currentPort, StringComparison.OrdinalIgnoreCase)) ?? activeChoices[0];
            updatingUi = true;
            try
            {
                discoveredDevices = activeChoices;
                DevicePicker.ItemsSource = activeChoices.Select(d => d.Description).ToArray();
                int idx = activeChoices.ToList().IndexOf(match);
                DevicePicker.SelectedIndex = idx;
                SyncActiveUsbHandle(match);
                session.SelectDevice(match, manualProgrammer);
            }
            finally { updatingUi = false; }
        }
        if (session.PortName is not null && !session.IsMtpSession)
        {
            try { await Task.Run(() => session.Connect()); }
            catch (Exception ex) { AddLog(ex.Message); }
        }
        UpdateUsbHeaderTexts();
        UpdateCapabilityDrivenUi();
        UpdateGbLinkBootButtonVisibility();
        AddLog(TMf("usb_connected_log", "Connected: {0}", displayName));
    }

    private async Task EnsureReadyForHardwareAsync()
    {
        var dev = ActiveUsbDevice;
        if (dev is null)
            throw new InvalidOperationException(TM("usb_need_connect", "Connect a programmer via OTG and tap Refresh / Auth first."));
        if (!HasActiveUsbPermission)
        {
            bool granted = await AndroidUsbSerialManager.RequestPermissionAsync(dev);
            if (!granted) throw new UnauthorizedAccessException(TM("usb_need_perm", "USB permission not granted."));
            bool savedBusy = busy;
            busy = false;
            try { RefreshDevices(false); }
            finally { busy = savedBusy; }
        }
        if (session.PortName is null)
        {
            bool savedBusy = busy;
            busy = false;
            try { RefreshDevices(false); }
            finally { busy = savedBusy; }
            if (session.PortName is null)
                throw new InvalidOperationException(TM("usb_port_not_ready", "Programmer port is not ready. Please refresh and try again."));
        }
    }

    private void OnDeviceSelectionChanged()
    {
        if (updatingUi || busy || DevicePicker.SelectedIndex < 0 || DevicePicker.SelectedIndex >= discoveredDevices.Count) return;
        var chosen = discoveredDevices[DevicePicker.SelectedIndex];
        SyncActiveUsbHandle(chosen);
        session.SelectDevice(chosen, manualProgrammer);
        InvalidateWorkspaceMutation();
        UpdateUsbHeaderTexts();
        UpdateCapabilityDrivenUi();
        RefreshProfiles();
        UpdateGbLinkBootButtonVisibility();
        RenderQueue();
        RefreshSaveGameList();
    }

    private void OnModeChanged()
    {
        if (updatingUi || busy) return;
        bool gb = ModePicker.SelectedIndex == 1;
        try
        {
            session.SetMode(gb);
        }
        catch (Exception ex)
        {
            AddLog(ex.Message);
            updatingUi = true;
            ModePicker.SelectedIndex = session.IsGb ? 1 : 0;
            updatingUi = false;
            return;
        }
        InvalidateWorkspaceMutation();
        selectedRowIndex = -1;
        RefreshProfiles();
        UpdateGbLinkBootButtonVisibility();
        RenderQueue();
        RefreshSaveGameList();
    }

    private void RefreshProfiles()
    {
        updatingUi = true;
        try
        {
            visibleProfiles = session.Profiles(includeCameraTool: true).ToList();
            ProfilePicker.ItemsSource = visibleProfiles.Select(p => session.ProfileName(p)).ToArray();
            int idx = visibleProfiles.IndexOf(session.Profile);
            ProfilePicker.SelectedIndex = idx >= 0 ? idx : (visibleProfiles.Count > 0 ? 0 : -1);
            ModePicker.SelectedIndex = session.IsGb ? 1 : 0;
        }
        finally { updatingUi = false; }
    }

    private void OnProfileChanged()
    {
        if (updatingUi || busy || ProfilePicker.SelectedIndex < 0 || ProfilePicker.SelectedIndex >= visibleProfiles.Count) return;
        var target = visibleProfiles[ProfilePicker.SelectedIndex];
        session.ManualProfile = true;
        session.SelectProfile(target);
        // 对齐桌面端 WaterLinkMultiNor ↔ 640 MiB 自动联动
        if (target == Form1.BurnProfileMode.WaterLinkMultiNor)
            session.CapacityMiB = 640;
        else if (session.CapacityMiB == 640)
            session.CapacityMiB = 128;
        int capIdx = Array.IndexOf(OfflineCapacitiesMiB, session.CapacityMiB);
        if (capIdx >= 0)
        {
            updatingUi = true;
            CapacityPicker.SelectedIndex = capIdx;
            updatingUi = false;
        }
        InvalidateWorkspaceMutation();
        selectedRowIndex = -1;
        UpdateCartInfoText();
        UpdateCapabilityDrivenUi();
        RenderQueue();
        RefreshSaveGameList();
    }

    private void OnCapacityChanged()
    {
        if (updatingUi || busy || CapacityPicker.SelectedIndex < 0 || CapacityPicker.SelectedIndex >= OfflineCapacitiesMiB.Length) return;
        session.CapacityMiB = OfflineCapacitiesMiB[CapacityPicker.SelectedIndex];
        RenderQueue();
    }

    private async Task AnalyzeCartAsync()
    {
        await EnsureReadyForHardwareAsync();
        CartInfoText.Text = TM("analyze_reading", "Reading cartridge chip, layout and menu directory…");
        await session.AnalyzeAsync(configuration: true);
        InvalidateWorkspaceMutation();
        RefreshProfiles();
        UpdateCartInfoText();
        RenderQueue();
        RefreshSaveGameList();
        AddLog(TM("analyze_done", "Cartridge analysis complete."));
    }

    private void UpdateCartInfoText()
    {
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (session.Scan is null)
        {
            CartInfoText.Text = TM("cart_offline_info", "Cartridge info: Offline mode (queue ROMs and covers now, flash when connected)");
        }
        else
        {
            var model = CartridgeHardwareInfoBuilder.Build(
                session.Scan,
                session.ActiveIdentity,
                isOnline: session.PortName is not null,
                hasCartResponse: session.HasCartResponse);
            CartInfoText.Text = model.CompactSummary;
        }

        if (bundle is not null)
        {
            CartStrategyPills.Children.Clear();
            bool isReadOnly = bundle.Nor.IsReadOnly || session.IsOfficialGba || session.IsOfficialGbc;
            if (isReadOnly)
                AddStrategyPill(TM("pill_readonly", "Read-Only Official"), warn: true);

            AddStrategyPill($"NOR: {bundle.Nor.Strategy}", warn: false);
            AddStrategyPill($"{TC("cfg_lbl_save", "Save")}: {bundle.SaveIo.Strategy}", warn: false);
            if (bundle.Config.IsAvailable || bundle.Config.Strategy != CartridgeConfigStrategy.None)
                AddStrategyPill($"{TC("cfg_lbl_config", "Config")}: {bundle.Config.Strategy}", warn: false);
            bool isDelayedOff = bundle.Power.Mode == CartridgePowerMode.DelayedPowerOff;
            AddStrategyPill(CartridgePowerFormatter.FormatSummary(bundle.Power), warn: isDelayedOff);
            CartStrategyPills.IsVisible = true;
        }
        else
        {
            CartStrategyPills.Children.Clear();
            CartStrategyPills.IsVisible = false;
        }

        bool hasConfig = bundle?.Config.IsAvailable == true;
        CartConfigRow.IsVisible = hasConfig;
        if (hasConfig)
            CartConfigSummaryText.Text = CartridgeConfigSummaryFormatter.FormatSummary(bundle, selectedHapticBankValidation);

        var gpio = CartridgeGpioSummaryBuilder.Build(bundle, session.IsPocketCamera);
        GpioQuickCard.IsVisible = gpio.IsVisible;
        if (gpio.IsVisible)
        {
            GpioQuickTitle.Text = gpio.Title;
            GpioQuickPrimary.Text = gpio.Primary;
            GpioQuickSecondary.Text = gpio.Secondary;
            BtnGpioQuickAction.Content = !session.IsPocketCamera && bundle?.Config.IsAvailable == true && !gpio.HasGyro && !gpio.HasClock
                ? TM("btn_cart_config", "Config…")
                : TM("gpio_open_tools", "Open Tools");
        }
    }

    private void AddStrategyPill(string text, bool warn)
    {
        var pill = new Border();
        pill.Classes.Add("strategy-pill");
        if (warn) pill.Classes.Add("warn");
        pill.Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = warn ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = warn ? new SolidColorBrush(AvColor.FromRgb(180, 83, 9)) : null,
            Opacity = warn ? 1.0 : 0.88,
        };
        CartStrategyPills.Children.Add(pill);
    }

    private void OpenQueueMoreModal()
    {
        if (busy) return;
        bool canCovers = session.CanBatchMatchCovers && !session.IsGb && !session.IsMix && !session.IsSingle;
        ShowModal(TM("queue_more_title", "Workspace Tools"), body =>
        {
            var btnMatch = new AvButton
            {
                Content = TM("btn_match_covers", "Match Covers"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 9),
                IsEnabled = canCovers,
            };
            btnMatch.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(() => MatchMissingCoversAsync(includeCleared: true));
            };
            body.Children.Add(btnMatch);

            var btnManage = new AvButton
            {
                Content = TM("btn_manage_covers", "Covers…"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 9),
                IsEnabled = canCovers,
            };
            btnManage.Click += (_, _) =>
            {
                CloseModal();
                OpenCoverManagerModal();
            };
            body.Children.Add(btnManage);

            var btnSyncMenu = new AvButton
            {
                Content = TM("btn_sync_menu", "Sync GBA Menus…"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 9),
            };
            btnSyncMenu.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(SyncGbaMenusAsync, showProgress: true);
            };
            body.Children.Add(btnSyncMenu);

            var btnClear = new AvButton
            {
                Content = TM("btn_clear", "Clear"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 9),
                IsEnabled = session.HasContent,
            };
            btnClear.Classes.Add("danger");
            btnClear.Click += async (_, _) =>
            {
                CloseModal();
                if (busy || !session.HasContent) return;
                bool ok = await ShowConfirmAsync(
                    TM("clear_ws_title", "Clear Workspace"),
                    TM("clear_ws_msg", "Remove all items from the current workspace?"),
                    destructive: true);
                if (!ok || busy) return;
                session.Clear();
                activeWorkspacePaths.Clear();
                InvalidateWorkspaceMutation();
                selectedRowIndex = -1;
                RenderQueue();
                RefreshSaveGameList();
                AddLog(TM("clear_ws_done", "Workspace cleared."));
            };
            body.Children.Add(btnClear);
        }, (TM("btn_close", "Close"), "", CloseModal));
    }

    private void RenderPreview()
    {
        int gen = ++previewRenderGeneration;
        int idx = selectedRowIndex >= 0 ? selectedRowIndex : 0;
        string menuName = session.MenuName;

        _ = Task.Run(() =>
        {
            byte[]? png = null;
            try { png = session.PreviewPng(idx); }
            catch { }
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (gen != previewRenderGeneration) return;
                try
                {
                    if (png is null || png.Length == 0)
                    {
                        PreviewCard.IsVisible = false;
                        DisposeBitmap(MenuPreviewImage);
                        return;
                    }
                    DisposeBitmap(MenuPreviewImage);
                    using var ms = new MemoryStream(png);
                    MenuPreviewImage.Source = new AvBitmap(ms);
                    PreviewTitleText.Text = TMf("preview_title_fmt", "Menu Preview · {0}", menuName);
                    PreviewCard.IsVisible = true;
                }
                catch
                {
                    PreviewCard.IsVisible = false;
                }
            });
        });
    }

    private void RenderQueue()
    {
        int gen = ++queueRenderGeneration;

        var rows = session.Rows().ToList();
        var cap = session.GetCapacitySummary();
        QueueHost.Children.Clear();
        QueueEmptyText.IsVisible = rows.Count == 0;

        static string FmtMiB(long bytes) => $"{bytes / 1048576d:0.##}";
        if (cap.IsOverCapacity)
        {
            QueueCapText.Text = TMf("queue_cap_over", "Over +{0} MiB · {1} / {2} MiB",
                FmtMiB(cap.OverflowBytes), FmtMiB(cap.AllocatedTotalBytes), FmtMiB(cap.CapacityBytes));
            QueueCapText.Classes.Set("over-capacity", true);
        }
        else if (cap.CapacityBytes > 0)
        {
            QueueCapText.Text = TMf("queue_cap_fmt", "{0} games · {1} / {2} MiB",
                session.GameCount, FmtMiB(cap.AllocatedTotalBytes), FmtMiB(cap.CapacityBytes));
            QueueCapText.Classes.Set("over-capacity", false);
        }
        else
        {
            QueueCapText.Text = TMf("queue_cap_raw", "{0} games · {1} MiB", session.GameCount, FmtMiB(cap.RawGamesBytes));
            QueueCapText.Classes.Set("over-capacity", false);
        }

        if (cap.CapacityBytes > 0)
        {
            double pct = Math.Clamp((double)cap.AllocatedTotalBytes * 100.0 / cap.CapacityBytes, 0, 100);
            QueueCapBar.Value = pct;
            QueueCapBar.Classes.Set("over", cap.IsOverCapacity);
            QueueCapBar.Classes.Set("warn", !cap.IsOverCapacity && pct >= 85.0);
            QueueCapBar.IsVisible = true;
        }
        else
        {
            QueueCapBar.IsVisible = false;
        }

        foreach (var row in rows)
        {
            var card = new Border();
            card.Classes.Add(row.IsOverflowRow ? "row-overflow" : "row-card");

            var outer = new StackPanel { Spacing = 4 };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("44,*,Auto"), ColumnSpacing = 9 };

            var thumb = new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(row.Index < 0
                    ? AvColor.FromArgb(40, 0, 105, 81)
                    : row.IsOverflowRow
                        ? AvColor.FromArgb(35, 220, 38, 38)
                        : AvColor.FromArgb(24, 100, 116, 139)),
                ClipToBounds = true,
            };
            string? coverPath = row.Index >= 0 && !session.IsGb && !session.IsMix ? session.GetCurrentCoverFilePath(row.Index) : null;
            thumb.Child = new TextBlock
            {
                Text = row.Number,
                FontSize = 12,
                FontWeight = FontWeight.Bold,
                FontFamily = new FontFamily("monospace"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (!string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath))
            {
                string key;
                try { key = $"{coverPath}|{File.GetLastWriteTimeUtc(coverPath).Ticks}"; }
                catch { key = coverPath; }

                if (TryGetCachedThumb(key) is { } cachedBmp)
                {
                    thumb.Child = new AvImage { Source = cachedBmp, Stretch = Stretch.UniformToFill };
                }
                else
                {
                    var capturedPath = coverPath;
                    var capturedKey = key;
                    var capturedThumb = thumb;
                    _ = Task.Run(() =>
                    {
                        AvBitmap? decoded = null;
                        try
                        {
                            using var fs = File.OpenRead(capturedPath);
                            decoded = AvBitmap.DecodeToWidth(fs, 84);
                        }
                        catch { }
                        if (decoded is null) return;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            PutCachedThumb(capturedKey, decoded);
                            if (gen != queueRenderGeneration) return;
                            capturedThumb.Child = new AvImage { Source = decoded, Stretch = Stretch.UniformToFill };
                        });
                    });
                }
            }
            grid.Children.Add(thumb);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = row.Title,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = row.Disabled ? 0.55 : 1.0,
            });
            string meta = row.Index < 0
                ? $"{row.Platform} · {row.State}"
                : string.Join(" · ", new[] { row.State, row.Save, row.Patches }.Where(s => !string.IsNullOrWhiteSpace(s)));
            info.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 2 };
            var sizeText = new TextBlock
            {
                Text = row.SizeText,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            if (row.IsOverflowRow) sizeText.Classes.Add("size-overflow");
            else if (row.IsExpandedOnly) sizeText.Classes.Add("size-expanded");
            right.Children.Add(sizeText);
            if (!string.IsNullOrWhiteSpace(row.Location) && row.Location != "—")
            {
                right.Children.Add(new TextBlock
                {
                    Text = row.Location,
                    FontSize = 10,
                    Opacity = 0.58,
                    FontFamily = new FontFamily("monospace"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                });
            }
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            outer.Children.Add(grid);

            if (!string.IsNullOrWhiteSpace(row.SizeTooltip))
            {
                outer.Children.Add(new TextBlock
                {
                    Text = row.SizeTooltip.Replace("\n", " · "),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(row.IsOverflowRow
                        ? AvColor.FromRgb(220, 38, 38)
                        : AvColor.FromRgb(217, 119, 6)),
                });
            }

            card.Child = outer;
            if (!row.Disabled)
            {
                var captured = row;
                card.Tapped += (_, _) =>
                {
                    if (busy) return;
                    if (captured.Index < 0)
                    {
                        OpenMenuChooserModal();
                        return;
                    }
                    selectedRowIndex = captured.Index;
                    RenderPreview();
                    if (!captured.Empty) OpenGameActionModal(captured);
                    else if (session.IsFixed)
                    {
                        pendingReplaceIndex = captured.Index;
                        App.Activity?.OpenSingleRomPicker();
                    }
                };
            }

            QueueHost.Children.Add(card);
        }

        RenderPreview();
        UpdateCartInfoText();
        UpdateCapabilityDrivenUi();
    }

    private void OpenMenuChooserModal()
    {
        if (session.IsFixed)
        {
            ShowModal(TM("menu_fixed_title", "Fixed-Slot Menu"), body =>
            {
                body.Children.Add(new TextBlock { Text = TM("menu_fixed_msg", "Choose a compatible MBC5 fixed-slot menu ROM (.gb/.gbc/.bin)."), TextWrapping = TextWrapping.Wrap, FontSize = 13 });
            },
            (TM("btn_cancel", "Cancel"), "", CloseModal),
            (TM("menu_fixed_pick", "Select Menu ROM"), "primary", () =>
            {
                CloseModal();
                App.Activity?.OpenDocumentPicker(MainActivity.RequestMenuRomCode, "*/*");
            }));
            return;
        }
        if (!session.CanHaveMenu)
        {
            ShowNoticeModal(TM("menu_cant_add_title", "Cannot Add Menu"), TM("menu_cant_add_msg", "Select a multicart profile first."));
            return;
        }

        var gbaMenus = session.IsGb ? [] : session.AvailableGbaMenus();
        string[] options = session.IsGb
            ? [TM("menu_gbc_en", "English menu"), TM("menu_gbc_zh", "Chinese menu")]
            : gbaMenus.Select(m => m.FileName.Equals(GbaMenuSync.NsAsset, StringComparison.OrdinalIgnoreCase)
                ? TM("menu_gba_ns", "NS universal menu (covers)")
                : m.FileName.Equals(GbaMenuSync.NsLiteAsset, StringComparison.OrdinalIgnoreCase)
                    ? TM("menu_gba_nslite", "NS Lite menu (covers)")
                    : m.FileName.Equals(GbaMenuSync.LkAsset, StringComparison.OrdinalIgnoreCase) ||
                      m.FileName.Equals(GbaMenuSync.WlAsset, StringComparison.OrdinalIgnoreCase)
                        ? TM("menu_gba_lk", "LK classic menu (background)")
                        : m.DisplayName).ToArray();
        var bodyActions = new List<(string Label, string Style, Action OnClick)> { (TM("btn_cancel", "Cancel"), "", CloseModal) };
        if (session.HasMenu)
            bodyActions.Add((TM("menu_remove", "Remove Menu"), "danger", () =>
            {
                CloseModal();
                try { session.Remove(-1); RenderQueue(); }
                catch (Exception ex) { ShowNoticeModal(TM("menu_remove_failed", "Remove Failed"), ex.Message); }
            }));

        ShowModal(TM("menu_choose_title", "Choose Menu"), body =>
        {
            for (int i = 0; i < options.Length; i++)
            {
                int choice = i;
                var btn = new AvButton { Content = options[i], HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                btn.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(async () =>
                    {
                        bool ack = session.HeadAtRisk;
                        if (ack)
                        {
                            bool ok = await ShowConfirmAsync(
                                TM("menu_overwrite_title", "Overwrite Warning"),
                                TMf("menu_overwrite_msg", "Adding a menu will overwrite single-cart game \"{0}\". Continue?", session.HeadName),
                                destructive: true);
                            if (!ok) return;
                        }
                        if (session.IsGb)
                            await Task.Run(() => session.ChooseMenu(choice));
                        else
                            await Task.Run(() => session.ChooseGbaMenu(gbaMenus[choice]));
                        if (ack) session.AcknowledgeHead();
                        RenderQueue();
                        AddLog(TMf("menu_applied", "Applied menu: {0}", session.MenuName));
                    });
                };
                body.Children.Add(btn);
            }
            if (!session.IsGb)
            {
                var customBtn = new AvButton { Content = TM("menu_import_custom", "Import custom GBA menu ROM…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                customBtn.Click += (_, _) =>
                {
                    CloseModal();
                    App.Activity?.OpenDocumentPicker(MainActivity.RequestMenuRomCode, "*/*");
                };
                body.Children.Add(customBtn);

                if (session.HasMenu && session.MenuName == "LK")
                {
                    var bgBtn = new AvButton { Content = TM("menu_change_bg", "Change LK menu background…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                    bgBtn.Click += (_, _) =>
                    {
                        CloseModal();
                        App.Activity?.OpenDocumentPicker(MainActivity.RequestBgImageCode, "image/*");
                    };
                    body.Children.Add(bgBtn);
                }
            }
        }, bodyActions.ToArray());
    }

    private async Task ImportCustomMenuUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, act.GetDisplayName(uri, "menu.gba"), "menus");
        activeWorkspacePaths.Add(path);
        await Task.Run(() => session.ChooseMenu(session.IsFixed ? 0 : 3, path));
        InvalidateWorkspaceMutation();
        RenderQueue();
        AddLog(TMf("menu_custom_loaded", "Loaded custom menu: {0}", Path.GetFileName(path)));
    }

    private async Task ApplyLkBackgroundUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, act.GetDisplayName(uri, "bg.png"), "covers");
        activeWorkspacePaths.Add(path);
        await Task.Run(() => session.SetBackground(path));
        RenderQueue();
        AddLog(TM("menu_bg_updated", "Updated LK menu background."));
    }

    private void OpenGameActionModal(GameRow row)
    {
        int index = row.Index;
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        bool isReadOnly = bundle?.Nor.IsReadOnly == true || session.IsOfficialGba || session.IsOfficialGbc;
        bool canMove = !isReadOnly && !session.IsMtpSession && !session.IsFixed;
        bool editable = !isReadOnly && !session.IsRtc && session.Profile != Form1.BurnProfileMode.Vfhram;
        GameOptions? opts = isReadOnly || session.IsFixed || session.IsMix ? null : session.Options(index);

        TextBox titleBox = new() { Text = row.Title, Watermark = TM("edit_title_watermark", "Game title") };
        AvCheckBox chkWait = new() { Content = TM("edit_waitcnt", "Apply WAITCNT patch"), IsChecked = opts?.Waitcnt == true, IsVisible = opts is not null && !session.IsGb && !row.Installed };
        AvCheckBox chkSram = new() { Content = TM("edit_sram", "Convert to SRAM"), IsChecked = opts?.Sram == true, IsVisible = opts?.CanSram == true };
        AvCheckBox chkFlash = new() { Content = TM("edit_flash", "Convert to FLASH"), IsChecked = opts?.Flash == true, IsVisible = opts?.CanFlash == true };
        AvCheckBox chkBatt = new() { Content = TM("edit_batteryless", "Batteryless patch"), IsChecked = opts?.Batteryless == true, IsVisible = opts?.CanBatteryless == true };
        AvCheckBox chkDed = new() { Content = TM("edit_dedicated", "Dedicated save banks"), IsChecked = opts?.Dedicated == true, IsVisible = opts?.CanEditSave == true };
        chkSram.IsCheckedChanged += (_, _) => { if (chkSram.IsChecked == true) chkFlash.IsChecked = false; };
        chkFlash.IsCheckedChanged += (_, _) => { if (chkFlash.IsChecked == true) chkSram.IsChecked = false; };

        var modalButtons = new List<(string Label, string Style, Action OnClick)>();
        if (!isReadOnly)
        {
            modalButtons.Add((TM("btn_remove", "Remove"), "danger", () =>
            {
                CloseModal();
                if (busy) return;
                try { InvalidateWorkspaceMutation(); session.Remove(index); selectedRowIndex = -1; RenderQueue(); RefreshSaveGameList(); }
                catch (Exception ex) { ShowNoticeModal(TM("menu_remove_failed", "Remove Failed"), ex.Message); }
            }));
        }
        modalButtons.Add((TM("btn_cancel", "Cancel"), "", CloseModal));
        if (editable || opts is not null)
        {
            modalButtons.Add((TM("btn_save", "Save"), "primary", () =>
            {
                CloseModal();
                try
                {
                    GameOptions? updated = opts is null ? null : opts with
                    {
                        Waitcnt = chkWait.IsChecked == true,
                        Sram = chkSram.IsChecked == true,
                        Flash = chkFlash.IsChecked == true,
                        Batteryless = chkBatt.IsChecked == true,
                        Dedicated = chkDed.IsChecked == true,
                    };
                    if (editable) session.Edit(index, titleBox.Text ?? row.Title, updated);
                    RenderQueue();
                    RefreshSaveGameList();
                }
                catch (Exception ex) { ShowNoticeModal(TM("edit_save_failed", "Save Failed"), ex.Message); }
            }));
        }

        ShowModal($"#{row.Number} · {row.Title}", body =>
        {
            if (editable)
            {
                body.Children.Add(new TextBlock { Text = TM("edit_title_hint", "Title (header titles require printable ASCII)"), FontSize = 11, Opacity = 0.72 });
                body.Children.Add(titleBox);
            }
            if (chkWait.IsVisible) body.Children.Add(chkWait);
            if (chkSram.IsVisible) body.Children.Add(chkSram);
            if (chkFlash.IsVisible) body.Children.Add(chkFlash);
            if (chkBatt.IsVisible) body.Children.Add(chkBatt);
            if (chkDed.IsVisible) body.Children.Add(chkDed);

            if (!isReadOnly)
            {
                var moveRow = new Grid { ColumnDefinitions = new ColumnDefinitions(canMove ? "*,*,*" : "*"), ColumnSpacing = 6 };
                if (canMove)
                {
                    var btnUp = new AvButton { Content = TM("edit_up", "Up"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                    var btnDown = new AvButton { Content = TM("edit_down", "Down"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                    btnUp.Click += (_, _) => { CloseModal(); if (busy) return; InvalidateWorkspaceMutation(); session.Move(index, -1); RenderQueue(); };
                    btnDown.Click += (_, _) => { CloseModal(); if (busy) return; InvalidateWorkspaceMutation(); session.Move(index, 1); RenderQueue(); };
                    moveRow.Children.Add(btnUp);
                    Grid.SetColumn(btnDown, 1); moveRow.Children.Add(btnDown);
                }
                var btnRep = new AvButton { Content = TM("edit_replace_rom", "Replace ROM"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                btnRep.Click += (_, _) => { CloseModal(); if (busy) return; pendingReplaceIndex = index; App.Activity?.OpenSingleRomPicker(); };
                Grid.SetColumn(btnRep, canMove ? 2 : 0); moveRow.Children.Add(btnRep);
                body.Children.Add(moveRow);
            }

            var extraRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6 };
            var btnExpRom = new AvButton { Content = TM("edit_export_rom", "Export ROM"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            var btnPickCov = new AvButton { Content = TM("edit_pick_cover", "Cover…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = !isReadOnly && session.CanEditCover(index) };
            btnExpRom.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    int? length = null;
                    if (session.NeedsReadSize(index))
                    {
                        int[] sizes = [512 * 1024, 1 << 20, 2 << 20, 4 << 20, 8 << 20, 16 << 20, 32 << 20];
                        var labels = sizes.Select(i => i < 1048576 ? "512 KiB" : $"{i >> 20} MiB").ToArray();
                        int picked = await ShowChoiceModalAsync(TM("rom_len_title", "Choose ROM Read Length"), labels, 3);
                        if (session.Scan is { IsOfficialMaskRomDetected: false, Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } geometry } &&
                            sizes[picked] > geometry.DeviceSizeBytes)
                            throw new InvalidDataException(TM("rom_len_exceed", "The selected length exceeds NOR capacity."));
                        length = sizes[picked];
                    }
                    var ct = activeCts?.Token ?? CancellationToken.None;
                    byte[] rom = [];
                    string exportLabel = TM("edit_export_rom", "Export ROM");
                    BeginSessionOperation();
                    SetProgressIndeterminate(exportLabel);
                    await RunWithForegroundKeepAliveAsync(
                        exportLabel,
                        async () => { rom = await Task.Run(() => session.ReadGame(index, ct, size: length), ct); },
                        initialPercent: 0);
                    string fname = $"{SanitizeFileName(row.Title)}.{session.GameExtension(index)}";
                    RequestFileSave(fname, "application/octet-stream", rom, fname);
                });
            };
            btnPickCov.Click += (_, _) =>
            {
                CloseModal();
                pendingCoverEditIndex = index;
                App.Activity?.OpenDocumentPicker(MainActivity.RequestCoverImageCode, "image/*");
            };
            extraRow.Children.Add(btnExpRom);
            Grid.SetColumn(btnPickCov, 1); extraRow.Children.Add(btnPickCov);
            body.Children.Add(extraRow);

            if (session.IsMix && string.Equals(row.Platform, "NES", StringComparison.OrdinalIgnoreCase))
            {
                var btnNes = new AvButton { Content = TM("edit_nes_cfg", "NES Config…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                btnNes.Click += async (_, _) => { CloseModal(); await RunSafe(() => OpenNesConfigModalAsync(index)); };
                body.Children.Add(btnNes);
            }

            if (row.Installed)
            {
                var saveRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6 };
                var btnExpSav = new AvButton { Content = TM("edit_export_save", "Export Save"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                var btnClrSav = new AvButton { Content = TM("edit_clear_save", "Clear Save"), Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = !isReadOnly };
                btnExpSav.Click += async (_, _) => { CloseModal(); await RunSafe(() => ExportSaveByIndexAsync(index, row.Title)); };
                btnClrSav.Click += async (_, _) => { CloseModal(); await RunSafe(async () => { await Task.Run(() => session.ClearSave(index)); RenderQueue(); AddLog(TMf("edit_save_cleared", "Cleared save: {0}", row.Title)); }); };
                saveRow.Children.Add(btnExpSav);
                Grid.SetColumn(btnClrSav, 1); saveRow.Children.Add(btnClrSav);
                body.Children.Add(saveRow);
            }
        }, modalButtons.ToArray());
    }

    private async Task ScanRomTreeAndShowPickerAsync(Android.Net.Uri treeUri)
    {
        var act = App.Activity;
        if (act?.ContentResolver is not { } resolver) return;

        var found = await Task.Run(() =>
        {
            var list = new List<ScannedRomItem>();
            string? rootDocId = DocumentsContract.GetTreeDocumentId(treeUri);
            if (string.IsNullOrEmpty(rootDocId)) return list;
            var stack = new Stack<(string Id, string Rel)>();
            stack.Push((rootDocId, ""));
            string[] proj =
            [
                DocumentsContract.Document.ColumnDocumentId,
                DocumentsContract.Document.ColumnDisplayName,
                DocumentsContract.Document.ColumnMimeType,
                DocumentsContract.Document.ColumnSize,
            ];
            while (stack.Count > 0)
            {
                var (docId, rel) = stack.Pop();
                var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, docId);
                using var cursor = resolver.Query(childrenUri!, proj, null, null, null);
                if (cursor is null) continue;
                while (cursor.MoveToNext())
                {
                    string childId = cursor.GetString(0) ?? "";
                    string name = cursor.GetString(1) ?? "";
                    string mime = cursor.GetString(2) ?? "";
                    long size = cursor.GetLong(3);
                    string childRel = string.IsNullOrEmpty(rel) ? name : $"{rel}/{name}";
                    if (mime == DocumentsContract.Document.MimeTypeDir)
                    {
                        stack.Push((childId, childRel));
                        continue;
                    }
                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    if (!GbaMultiMenuBuilder.Services.RomArchiveImportService.IsGameFile(name) && ext != ".zip")
                        continue;
                    var fileUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, childId)!;
                    list.Add(new ScannedRomItem(name, childRel, ext, size, fileUri));
                }
            }
            return list.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        });

        if (found.Count == 0)
        {
            ShowNoticeModal(
                TM("rom_scan_empty_title", "ROM Scan Result"),
                TM("rom_scan_empty_msg", "No compatible ROM files found (.gba/.gb/.gbc/.nes/.sfc/.md/.zip)."));
            return;
        }

        var selectedSet = new HashSet<ScannedRomItem>();
        CancellationTokenSource? filterDebounceCts = null;
        var visibleItems = new List<ScannedRomItem>();
        AvButton? importBtnRef = null;
        ShowModalWithCancel(TMf("rom_lib_title", "ROM Library ({0} found)", found.Count), body =>
        {
            var filterBox = new TextBox { Watermark = TM("rom_search_hint", "Search filename…") };
            var countText = new TextBlock { FontSize = 11, Opacity = 0.78, VerticalAlignment = VerticalAlignment.Center };
            var btnSelAll = new AvButton { Content = TM("rom_select_visible", "Select Shown"), Classes = { "subtle" }, Padding = new Thickness(8, 3), FontSize = 11 };
            var btnClrSel = new AvButton { Content = TM("rom_clear_selected", "Clear"), Classes = { "subtle" }, Padding = new Thickness(8, 3), FontSize = 11 };
            var toolRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
            toolRow.Children.Add(countText);
            Grid.SetColumn(btnSelAll, 1); toolRow.Children.Add(btnSelAll);
            Grid.SetColumn(btnClrSel, 2); toolRow.Children.Add(btnClrSel);

            var listHost = new StackPanel { Spacing = 6 };
            void UpdateSelectionSummary()
            {
                countText.Text = TMf("rom_selected_count", "Selected {0} / {1}", selectedSet.Count, found.Count);
                if (importBtnRef is null && ModalButtons.Children.Count > 0)
                    importBtnRef = ModalButtons.Children.OfType<AvButton>().LastOrDefault();
                if (importBtnRef is not null)
                {
                    importBtnRef.Content = TMf("rom_import_selected_fmt", "Import ({0})", selectedSet.Count);
                    importBtnRef.IsEnabled = selectedSet.Count > 0;
                }
            }
            void Rebuild()
            {
                listHost.Children.Clear();
                visibleItems.Clear();
                string kw = (filterBox.Text ?? "").Trim();
                foreach (var item in found)
                {
                    if (kw.Length > 0 && !item.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
                    visibleItems.Add(item);
                    var chk = new AvCheckBox
                    {
                        Content = $"{item.DisplayName} ({item.SizeBytes / 1048576d:0.##} MiB)",
                        IsChecked = selectedSet.Contains(item),
                        FontSize = 12,
                    };
                    var capItem = item;
                    chk.IsCheckedChanged += (_, _) =>
                    {
                        if (chk.IsChecked == true) selectedSet.Add(capItem);
                        else selectedSet.Remove(capItem);
                        UpdateSelectionSummary();
                    };
                    listHost.Children.Add(chk);
                }
                UpdateSelectionSummary();
            }
            btnSelAll.Click += (_, _) =>
            {
                foreach (var it in visibleItems) selectedSet.Add(it);
                Rebuild();
            };
            btnClrSel.Click += (_, _) =>
            {
                selectedSet.Clear();
                Rebuild();
            };
            filterBox.TextChanged += (_, _) =>
            {
                try { filterDebounceCts?.Cancel(); filterDebounceCts?.Dispose(); } catch { }
                var cts = new CancellationTokenSource();
                filterDebounceCts = cts;
                var ct = cts.Token;
                _ = Task.Run(async () =>
                {
                    try { await Task.Delay(120, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested) Rebuild();
                    });
                }, ct);
            };
            body.Children.Add(filterBox);
            body.Children.Add(toolRow);
            body.Children.Add(listHost);
            Rebuild();
            Avalonia.Threading.Dispatcher.UIThread.Post(UpdateSelectionSummary);
        },
        () => { try { filterDebounceCts?.Cancel(); filterDebounceCts?.Dispose(); } catch { } },
        (TM("rom_repick_dir", "Change Dir"), "", () => { try { filterDebounceCts?.Cancel(); } catch { } CloseModal(); App.Activity?.OpenFolderPicker(MainActivity.RequestRomTreeCode); }),
        (TM("btn_cancel", "Cancel"), "", () => { try { filterDebounceCts?.Cancel(); } catch { } CloseModal(); }),
        (TMf("rom_import_selected_fmt", "Import ({0})", 0), "primary", () =>
        {
            try { filterDebounceCts?.Cancel(); } catch { }
            CloseModal();
            if (selectedSet.Count == 0) return;
            _ = RunSafe(async () =>
            {
                var paths = new List<string>();
                foreach (var item in selectedSet)
                {
                    string cached = await act.CopyUriToCacheAsync(item.Uri, item.DisplayName, "roms");
                    paths.Add(cached);
                    activeWorkspacePaths.Add(cached);
                }
                await Task.Run(() => session.Import(paths));
                InvalidateWorkspaceMutation();
                RenderQueue();
                RefreshSaveGameList();
                AddLog(TMf("rom_imported_count", "Imported {0} ROM(s) from folder.", paths.Count));
                StartAutoOnlineCoverFetchIfNeeded();
            });
        }));
    }

    private async Task OpenNesConfigModalAsync(int index)
    {
        var game = await Task.Run(() => session.ReadNesConfiguration(index));
        var info = game.Info;
        NumericUpDown MakeField(StackPanel host, string label, int value, int max)
        {
            var field = new NumericUpDown { Minimum = 0, Maximum = max, Value = value, FormatString = "0", Width = 140 };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            line.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(field, 1);
            line.Children.Add(field);
            host.Children.Add(line);
            return field;
        }
        NumericUpDown mapper = null!, sub = null!, work = null!, save = null!, chr = null!, chrSave = null!;
        AvCheckBox battery = null!;
        ShowModal(TMf("nes_cfg_title", "NES Config · {0}", game.Name), body =>
        {
            mapper = MakeField(body, "Mapper", info.Mapper, 4095);
            sub = MakeField(body, "Submapper", info.Submapper, 15);
            work = MakeField(body, "WRAM (B)", info.WorkRamBytes, 60 * 8192);
            save = MakeField(body, "PRG NVRAM (B)", info.SaveRamBytes, 60 * 8192);
            chr = MakeField(body, "CHR RAM (B)", info.ChrRamBytes, int.MaxValue);
            chrSave = MakeField(body, "CHR NVRAM (B)", info.SaveChrRamBytes, 60 * 8192);
            battery = new AvCheckBox { Content = TM("nes_battery", "Battery-backed save"), IsChecked = info.Battery };
            body.Children.Add(battery);
        },
        (TM("btn_cancel", "Cancel"), "", CloseModal),
        (TM("nes_reidentify", "Reidentify"), "", () =>
        {
            CloseModal();
            try
            {
                session.SetNesConfiguration(index, game, NesConfiguration.Reidentify(game));
                RenderQueue();
                AddLog(TMf("nes_updated", "Updated NES configuration: {0}", game.Name));
            }
            catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); }
        }),
        (TM("nes_apply", "Apply"), "primary", () =>
        {
            CloseModal();
            try
            {
                int Num(NumericUpDown f) => f.Value is decimal n && decimal.Truncate(n) == n
                    ? (int)n : throw new InvalidDataException(TM("nes_bad_int", "Enter a valid integer."));
                var manual = NesConfiguration.Manual(game, Num(mapper), Num(sub), Num(work), Num(save), Num(chr), Num(chrSave), battery.IsChecked == true);
                session.SetNesConfiguration(index, game, manual);
                RenderQueue();
                AddLog(TMf("nes_updated", "Updated NES configuration: {0}", game.Name));
            }
            catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); }
        }));
    }

    private void StartAutoOnlineCoverFetchIfNeeded()
    {
        if (session.IsGb || session.IsMix || session.IsSingle || !session.CanBatchMatchCovers) return;
        var mode = AppConfigService.LoadOnlineCoverSource();
        if (mode == OnlineCoverSourceMode.Off) return;

        var targets = new List<(int Index, string Code)>();
        for (int i = 0; i < session.GameCount; i++)
            if (session.NeedsCoverMatch(i, includeCleared: false))
                targets.Add((i, session.GetGbaGameCode(i)));
        if (targets.Count == 0) return;

        try { autoCoverCts?.Cancel(); autoCoverCts?.Dispose(); } catch { }
        var cts = new CancellationTokenSource();
        autoCoverCts = cts;
        var ct = cts.Token;
        int capturedVersion = workspaceMutationVersion;

        _ = Task.Run(async () =>
        {
            int matched = 0;
            using var gate = new SemaphoreSlim(3, 3);
            var tasks = targets.Select(async target =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string? local = session.TryFindLocalCatalogCover(target.Code);
                    if (local is null)
                    {
                        var res = await OnlineCoverCatalogService.FetchGbaCoverAsync(target.Code, OnlineCoverArtKind.Boxart, mode, ct: ct).ConfigureAwait(false);
                        if (res.Found) local = res.LocalPath;
                    }
                    if (!string.IsNullOrWhiteSpace(local))
                    {
                        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (ct.IsCancellationRequested || busy || capturedVersion != workspaceMutationVersion) return;
                            if (!string.Equals(session.GetGbaGameCode(target.Index), target.Code, StringComparison.OrdinalIgnoreCase)) return;
                            if (session.ApplyMatchedCoverIfEligible(target.Index, local, includeCleared: false))
                                matched++;
                        });
                    }
                }
                catch { }
                finally { gate.Release(); }
            });
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
            if (matched > 0 && !ct.IsCancellationRequested && capturedVersion == workspaceMutationVersion)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (capturedVersion != workspaceMutationVersion) return;
                    RenderQueue();
                    AddLog(TMf("cover_auto_done", "Background cover match: updated {0} cover(s) (kept manual & cleared).", matched));
                });
            }
        }, ct);
    }

    private async Task ImportSingleRomUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "rom.gba");
        string path = await act.CopyUriToCacheAsync(uri, name, "roms");
        activeWorkspacePaths.Add(path);
        int? replaceIdx = pendingReplaceIndex >= 0 ? pendingReplaceIndex : null;
        pendingReplaceIndex = -1;
        await Task.Run(() => session.Import([path], replaceIdx));
        InvalidateWorkspaceMutation();
        RenderQueue();
        RefreshSaveGameList();
        AddLog(replaceIdx.HasValue
            ? TMf("rom_replaced_log", "Replaced ROM: {0}", name)
            : TMf("rom_added_log", "Added ROM: {0}", name));
        StartAutoOnlineCoverFetchIfNeeded();
    }

    private async Task ApplyPickedCoverUriAsync(Android.Net.Uri uri)
    {
        if (pendingCoverEditIndex < 0) return;
        int idx = pendingCoverEditIndex;
        pendingCoverEditIndex = -1;
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, $"manual_{idx}_{DateTime.UtcNow.Ticks}.png", "covers");
        activeWorkspacePaths.Add(path);
        await Task.Run(() => session.SetCover(idx, path));
        RenderQueue();
        AddLog(TMf("cover_manual_set", "Manually set cover for #{0:00}", idx + 1));
    }

    private async Task MatchMissingCoversAsync(bool includeCleared)
    {
        if (!session.CanBatchMatchCovers)
        {
            AddLog(TM("cover_unsupported", "Covers require a GBA multicart with NS or NS Lite menu."));
            return;
        }
        var mode = AppConfigService.LoadOnlineCoverSource();
        var targets = new List<(int Index, string Code)>();
        for (int i = 0; i < session.GameCount; i++)
            if (session.NeedsCoverMatch(i, includeCleared))
                targets.Add((i, session.GetGbaGameCode(i)));
        if (targets.Count == 0)
        {
            AddLog(TM("cover_none_needed", "No covers need matching (existing and manual covers preserved)."));
            return;
        }
        int hit = 0;
        foreach (var (idx, code) in targets)
        {
            string? local = session.TryFindLocalCatalogCover(code);
            if (local is null)
            {
                var res = await OnlineCoverCatalogService.FetchGbaCoverAsync(code, OnlineCoverArtKind.Boxart, mode);
                if (res.Found) local = res.LocalPath;
            }
            if (!string.IsNullOrWhiteSpace(local) && session.ApplyMatchedCoverIfEligible(idx, local, includeCleared))
                hit++;
        }
        RenderQueue();
        AddLog(TMf("cover_match_done", "Cover match complete: {0}/{1} matched (existing and manual covers preserved).", hit, targets.Count));
    }

    private void OpenCoverManagerModal()
    {
        if (session.IsGb || session.IsMix || session.IsSingle)
        {
            ShowNoticeModal(
                TM("cover_mgr_title", "Cover Manager"),
                TM("cover_mgr_unsupported", "Cover manager is only available for GBA multicarts (NS / NS Lite menu)."));
            return;
        }
        foreach (var bmp in coverMgrThumbBitmaps) bmp.Dispose();
        coverMgrThumbBitmaps.Clear();

        var rows = session.Rows().Where(r => r.Index >= 0 && !r.Empty).ToList();
        ShowModal(TMf("cover_mgr_title_fmt", "Cover Manager ({0} games)", rows.Count), body =>
        {
            foreach (var row in rows)
            {
                int idx = row.Index;
                string code = session.GetGbaGameCode(idx);
                string? cover = session.GetCurrentCoverFilePath(idx);
                bool cleared = session.IsCoverCleared(idx);
                bool installedCover = session.HasInstalledCartCover(idx);
                string status = cover is not null ? TM("cover_st_present", "Matched / Set")
                    : installedCover ? TM("cover_st_cart", "On cart")
                    : cleared ? TM("cover_st_cleared", "Cleared")
                    : code.Length == 4 ? TM("cover_st_pending", "Pending") : TM("cover_st_nocode", "No code");

                var itemCard = new Border { Classes = { "row-card" }, Padding = new Thickness(8, 6) };
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("44,*,Auto"), ColumnSpacing = 8 };
                var thumb = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(AvColor.FromArgb(26, 0, 105, 81)), ClipToBounds = true };
                if (cover is not null && File.Exists(cover))
                {
                    try
                    {
                        using var fs = File.OpenRead(cover);
                        var bmp = AvBitmap.DecodeToWidth(fs, 80);
                        coverMgrThumbBitmaps.Add(bmp);
                        thumb.Child = new AvImage { Source = bmp, Stretch = Stretch.UniformToFill };
                    }
                    catch { }
                }
                if (thumb.Child is null)
                    thumb.Child = new TextBlock { Text = code.Length == 4 ? code : "—", FontSize = 10, FontFamily = new FontFamily("monospace"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                g.Children.Add(thumb);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                info.Children.Add(new TextBlock { Text = row.Title, FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock { Text = $"{(code.Length == 4 ? code : "----")} · {status}", FontSize = 11, Opacity = 0.7 });
                Grid.SetColumn(info, 1); g.Children.Add(info);

                var ops = new StackPanel { Orientation = AvOrientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                var bPick = new AvButton { Content = TM("cover_btn_pick", "Pick"), Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = session.CanEditCover(idx) };
                var bClr = new AvButton { Content = TM("cover_btn_clear", "Clear"), Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = session.CanEditCover(idx) };
                bPick.Click += (_, _) => { CloseModal(); pendingCoverEditIndex = idx; App.Activity?.OpenDocumentPicker(MainActivity.RequestCoverImageCode, "image/*"); };
                bClr.Click += (_, _) => { try { session.SetCover(idx, null); CloseModal(); RenderQueue(); OpenCoverManagerModal(); } catch (Exception ex) { ShowNoticeModal(TM("cover_clear_failed", "Clear Failed"), ex.Message); } };
                ops.Children.Add(bPick);
                ops.Children.Add(bClr);
                Grid.SetColumn(ops, 2); g.Children.Add(ops);

                itemCard.Child = g;
                body.Children.Add(itemCard);
            }
        },
        (TM("btn_close", "Close"), "", CloseModal),
        (TM("cover_btn_match_missing", "Match Missing"), "primary", () =>
        {
            CloseModal();
            _ = RunSafe(() => MatchMissingCoversAsync(includeCleared: true));
        }));
    }

    private async Task ExportImageAsync()
    {
        if (!session.HasContent)
            throw new InvalidOperationException(TM("img_empty_ws", "Workspace is empty; nothing to export."));
        var ct = activeCts?.Token ?? CancellationToken.None;
        string ext = session.ImageExtension;
        string tempDir = Path.Combine(App.Activity?.CacheDir?.AbsolutePath ?? Path.GetTempPath(), "saf_cache");
        Directory.CreateDirectory(tempDir);
        string temp = Path.Combine(tempDir, $"export_{Guid.NewGuid():N}.{ext}");
        bool handedOff = false;
        try
        {
            await Task.Run(() => session.ExportImage(temp, ct), ct);
            long sizeBytes = new FileInfo(temp).Length;
            string suggested = $"ChisFlash.{ext}";
            handedOff = true;
            RequestTempFileSave(suggested, "application/octet-stream", temp, suggested);
            AddLog(TMf("img_export_started", "Image built: {0} ({1:0.00} MiB). Choose a destination to save.", suggested, sizeBytes / 1048576d));
        }
        finally
        {
            if (!handedOff)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }

    private async Task ResolveHeadAtRiskAsync()
    {
        if (!session.HeadAtRisk) return;
        var tcs = new TaskCompletionSource<int>();
        ShowModalWithCancel(
            TM("burn_head_title", "Installed Single Game"),
            body =>
            {
                body.Children.Add(new TextBlock
                {
                    Text = TMf("burn_head_msg", "Writing a menu will overwrite \"{0}\". Export it first?", session.HeadName),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    LineHeight = 20,
                });
            },
            () => tcs.TrySetResult(0),
            (TM("btn_cancel", "Cancel"), "", () => { CloseModal(); tcs.TrySetResult(0); }),
            (TM("burn_head_skip", "Skip & Continue"), "", () => { CloseModal(); tcs.TrySetResult(2); }),
            (TM("burn_head_export", "Export ROM"), "primary", () => { CloseModal(); tcs.TrySetResult(1); }));

        int answer = await tcs.Task;
        if (answer is not (1 or 2)) throw new OperationCanceledException();
        if (answer == 1)
        {
            int length = 0;
            if (!session.AutomaticGbLinkRead)
            {
                int[] sizes = [512 * 1024, 1 << 20, 2 << 20, 4 << 20, 8 << 20, 16 << 20, 32 << 20];
                var labels = sizes.Select(i => i < 1048576 ? "512 KiB" : $"{i >> 20} MiB").ToArray();
                int picked = await ShowChoiceModalAsync(TM("rom_len_title", "Choose ROM Read Length"), labels, 3);
                length = sizes[picked];
            }
            byte[] rom = [];
            string exportLabel = TM("edit_export_rom", "Export ROM");
            BeginSessionOperation();
            SetProgressIndeterminate(exportLabel);
            await RunWithForegroundKeepAliveAsync(
                exportLabel,
                async () => { rom = await Task.Run(() => session.ReadHead(length)); },
                initialPercent: 0);
            string fileName = $"{SanitizeFileName(session.HeadName)}.gba";
            RequestFileSave(fileName, "application/octet-stream", rom, fileName);
        }
    }

    private async Task BurnAsync()
    {
        await EnsureReadyForHardwareAsync();
        session.EnsureWritableGbaRom();
        var activeBundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (activeBundle is { Nor.IsReadOnly: true })
            throw new InvalidOperationException(activeBundle.Nor.ValidateRomCount(1).Error
                ?? TM("burn_readonly_blocked", "This official cartridge has a read-only Mask ROM (ROM export and save transfer only)."));

        if (ChkLowBatt.IsChecked == true && App.Activity is { } act)
        {
            int batt = act.GetBatteryPercent();
            if (batt is > 0 and < 20)
                throw new InvalidOperationException(TMf("burn_low_batt", "Battery is at {0}%. Charge your phone before burning to avoid OTG power drops.", batt));
        }

        if (session.HasMenu && session.HeadAtRisk)
        {
            await ResolveHeadAtRiskAsync();
            session.AcknowledgeHead();
        }

        string desc = session.DescribeWrite();
        bool ok = await ShowConfirmAsync(TM("burn_confirm_title", "Confirm Cartridge Write"), desc, destructive: true);
        if (!ok) return;

        bool skipRescanFor10V = session.Profile == Form1.BurnProfileMode.ChisFlash10;
        var ct = activeCts?.Token ?? CancellationToken.None;
        bool rescanOk = false;
        string? rescanErr = null;
        string? speedSummary = null;
        await RunWithForegroundKeepAliveAsync(
            TM("burn_fg_preparing", "Preparing cartridge write…"),
            async () =>
            {
                try
                {
                    BeginSessionOperation();
                    await Task.Run(() => session.Burn(ct), ct);
                }
                catch
                {
                    if (!session.IsMtpSession) session.InvalidateAfterFailedWrite();
                    throw;
                }

                await TrySyncHapticAfterBurnAsync(ct);

                if (!skipRescanFor10V)
                {
                    AddLog(TM("burn_done_rescan_log", "Burn complete! Rescanning cartridge…"));
                    string rescanStage = TM("burn_fg_rescanning", "Burn complete, rescanning cartridge…");
                    SetProgressIndeterminate(rescanStage);
                    if (App.Activity is { } rescanAct)
                        BurnForegroundService.StartOrUpdate(rescanAct, "ChisFlash Water", rescanStage, -1);
                    try
                    {
                        await session.AnalyzeAsync(configuration: true, preserveProfile: true);
                        rescanOk = true;
                    }
                    catch (Exception ex)
                    {
                        rescanErr = ex.Message;
                        AddLog(TMf("burn_rescan_failed", "Burn completed, but automatic rescan failed: {0}", ex.Message));
                    }
                }

                speedSummary = session.BuildPostOperationSpeedSummaryLog();
            },
            initialPercent: 0,
            vibrateOnSuccess: true,
            completionDetail: () => skipRescanFor10V
                ? TM("burn_done_no_rescan_msg", "Successfully written to cartridge. (Automatic rescan skipped to match the original 1.0V flow.)")
                : rescanOk
                    ? TM("burn_done_msg", "Successfully written to cartridge and rescanned.")
                    : TMf("burn_done_rescan_warn_msg", "Successfully written to cartridge, but automatic rescan failed: {0}\nPlease tap Analyze Cart manually.", rescanErr ?? ""));

        string delayedHoldNotice = "";
        if (activeBundle?.Power.Mode == CartridgePowerMode.DelayedPowerOff &&
            activeBundle.Power.SaveCommitHoldMs is int holdMs && holdMs > 0)
        {
            int holdSec = (int)Math.Ceiling(holdMs / 1000.0);
            delayedHoldNotice = "\n\n" + TMf("burn_delayed_poweroff_warn",
                "⚠ This cartridge uses delayed power-off commit. Keep power connected for at least {0}s before removing!",
                holdSec);
        }

        string speedNotice = string.IsNullOrWhiteSpace(speedSummary) ? "" : "\n\n" + speedSummary;
        if (!string.IsNullOrWhiteSpace(speedSummary)) session.Log(speedSummary);

        if (skipRescanFor10V)
        {
            string doneMsg10V = TM("burn_done_no_rescan_msg", "Successfully written to cartridge. (Automatic rescan skipped to match the original 1.0V flow.)");
            AddLog(doneMsg10V);
            ShowNoticeModal(TM("burn_done_title", "Burn Complete"), doneMsg10V + delayedHoldNotice + speedNotice);
            return;
        }

        InvalidateWorkspaceMutation();
        RenderQueue();
        RefreshSaveGameList();
        if (rescanOk)
        {
            ShowNoticeModal(TM("burn_done_title", "Burn Complete"),
                TM("burn_done_msg", "Successfully written to cartridge and rescanned.") + delayedHoldNotice + speedNotice);
        }
        else
        {
            ShowNoticeModal(TM("burn_done_title", "Burn Complete"),
                TMf("burn_done_rescan_warn_msg", "Successfully written to cartridge, but automatic rescan failed: {0}\nPlease tap Analyze Cart manually.", rescanErr ?? "") + delayedHoldNotice + speedNotice);
        }
    }

    private void OpenMaintenanceModal()
    {
        if (session.IsMtpSession)
        {
            ShowNoticeModal(TM("maint_title", "Cartridge Maintenance"),
                TM("maint_mtp_blocked", "USB MTP mode does not support low-level NOR maintenance."));
            return;
        }
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (bundle?.Nor.IsReadOnly == true || session.IsOfficialGba || session.IsOfficialGbc)
        {
            ShowNoticeModal(TM("maint_title", "Cartridge Maintenance"),
                TM("maint_readonly_blocked", "Read-only official cartridges do not support NOR maintenance."));
            return;
        }
        ShowModal(TM("maint_title", "Cartridge Maintenance"), body =>
        {
            var tasks = new List<(Maintenance Task, string Label, string Style)>
            {
                (Maintenance.UnlockPpb, TM("maint_unlock_ppb", "Unlock PPB write protection"), ""),
                (Maintenance.EraseConfiguration, TM("maint_erase_cfg", "Erase menu configuration"), ""),
            };
            if (session.IsMix)
                tasks.Add((Maintenance.RebuildMix, TM("maint_rebuild_mix", "Rebuild MIX directory"), ""));
            tasks.Add((Maintenance.EraseNor, TM("maint_erase_nor", "Erase entire NOR (destructive)"), "danger"));
            foreach (var (task, label, style) in tasks)
            {
                var btn = new AvButton { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 10) };
                if (!string.IsNullOrEmpty(style)) btn.Classes.Add(style);
                btn.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(async () =>
                    {
                        await EnsureReadyForHardwareAsync();
                        bool ok = await ShowConfirmAsync(
                            TM("maint_confirm_title", "Confirm Maintenance"),
                            TMf("maint_confirm_msg", "Proceed with \"{0}\"?", label),
                            destructive: task == Maintenance.EraseNor);
                        if (!ok) return;
                        var ct = activeCts?.Token ?? CancellationToken.None;
                        if (task == Maintenance.EraseNor)
                        {
                            await RunWithForegroundKeepAliveAsync(
                                label,
                                async () =>
                                {
                                    BeginSessionOperation();
                                    await Task.Run(() => session.Maintain(task, ct), ct);
                                });
                        }
                        else
                        {
                            BeginSessionOperation();
                            await Task.Run(() => session.Maintain(task, ct), ct);
                        }
                        if (session.BuildPostOperationSpeedSummaryLog() is { } maintSpeed)
                            session.Log(maintSpeed);
                        InvalidateWorkspaceMutation();
                        RenderQueue();
                        AddLog(TMf("maint_done", "Maintenance complete: {0}", label));
                    }, showProgress: true);
                };
                body.Children.Add(btn);
            }
        }, (TM("btn_close", "Close"), "", CloseModal));
    }

    private static string SanitizeFileName(string raw)
    {
        string name = string.IsNullOrWhiteSpace(raw) ? "rom" : raw.Trim();
        foreach (char bad in Path.GetInvalidFileNameChars())
            name = name.Replace(bad, '_');
        return name;
    }
}
