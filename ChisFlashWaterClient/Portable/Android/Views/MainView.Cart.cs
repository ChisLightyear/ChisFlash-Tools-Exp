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
    private Android.Hardware.Usb.UsbDevice? activeCh347Device;

    private Android.Hardware.Usb.UsbDevice? ActiveUsbDevice => activeUsb?.Device ?? activeCh347Device ?? activeMtpDevice;

    private bool HasActiveUsbPermission =>
        ActiveUsbDevice is { } dev && AndroidUsbSerialManager.HasPermission(dev);

    private void SyncActiveUsbHandle(DeviceChoice? chosen)
    {
        if (chosen is null)
        {
            activeUsb = null;
            activeCh347Device = null;
            activeMtpDevice = null;
            return;
        }
        activeUsb = usbEntries.FirstOrDefault(u => string.Equals(u.PortKey, chosen.Port, StringComparison.OrdinalIgnoreCase));
        if (activeUsb is not null)
        {
            activeCh347Device = null;
            activeMtpDevice = null;
            return;
        }
        if (Ch347DeviceDiscovery.IsCh347Port(chosen.Port))
        {
            activeCh347Device = AndroidUsbCh347Manager.FindDevice(chosen.Port);
            activeMtpDevice = null;
            return;
        }
        activeCh347Device = null;
        if (chosen.Port.StartsWith("MTP::", StringComparison.Ordinal))
            activeMtpDevice = AndroidUsbMtpManager.FindMtpDevice(chosen.Id);
        else
            activeMtpDevice = null;
    }

    private void RefreshDevices(bool requestPermission)
    {
        if (busy) return;
        string? prevPort = session.PortName;
        // 权限回调到达时系统状态已经改变，必须与上一次枚举快照比较。
        bool prevHasPerm = activeUsb?.HasPermission ?? HasActiveUsbPermission;
        usbEntries = AndroidUsbSerialManager.RefreshDevices();
        AndroidUsbCh347Manager.RefreshDevices();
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
                var chosen = discoveredDevices[targetIdx];
                if (keepIdx >= 0)
                {
                    DevicePicker.SelectedIndex = targetIdx;
                    SyncActiveUsbHandle(chosen);
                    if (HasActiveUsbPermission != prevHasPerm ||
                        (manualProgrammer is null && chosen.Module is GbLinkProgrammer && session.Module != chosen.Module))
                    {
                        manualProgrammer = ResolveCompatibleManualProgrammer(chosen, manualProgrammer);
                        session.SelectDevice(chosen, manualProgrammer);
                        selectionChanged = true;
                    }
                }
                else
                {
                    var nextManual = ResolveCompatibleManualProgrammer(chosen, manualProgrammer);
                    if (session.WouldDeviceSwitchDiscardWorkspace(chosen, nextManual))
                    {
                        AddLog(TM("usb_auto_switch_deferred",
                            "Unsaved workspace changes detected. Skipped automatic switch to the new USB device; select it manually to discard changes."));
                        DevicePicker.SelectedIndex = -1;
                        SyncActiveUsbHandle(null);
                    }
                    else
                    {
                        DevicePicker.SelectedIndex = targetIdx;
                        SyncActiveUsbHandle(chosen);
                        manualProgrammer = nextManual;
                        session.SelectDevice(chosen, manualProgrammer);
                        selectionChanged = true;
                    }
                }
            }
            else
            {
                DevicePicker.SelectedIndex = -1;
                SyncActiveUsbHandle(null);
                if (prevPort is not null && !session.WouldDeviceSwitchDiscardWorkspace(null, null))
                {
                    session.SelectDevice(null);
                    selectionChanged = true;
                }
            }
        }
        finally { updatingUi = false; }

        UpdateUsbHeaderTexts();
        RefreshProgrammerPickerItems();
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
            bool isCh347 = Ch347DeviceDiscovery.IsCh347Port(session.PortName);
            IEnumerable<ProgrammerModule> available = isCh347
                ? [ProgrammerModules.BeggarBacon, ProgrammerModules.ChisBreadBacon]
                : ProgrammerModules.Choices.Where(m => m is not BaconProgrammerBase);
            var availableList = available.ToList();
            if (manualProgrammer is not null && !availableList.Contains(manualProgrammer))
                manualProgrammer = null;
            var items = new List<string> { TM("prog_auto", "Auto-detect programmer") };
            items.AddRange(availableList.Select(m => m.DisplayName("")));
            ProgrammerPicker.ItemsSource = items;
            int idx = manualProgrammer is null ? 0 : availableList.IndexOf(manualProgrammer) + 1;
            ProgrammerPicker.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally { updatingUi = false; }
    }

    private async Task OnProgrammerSelectionChangedAsync()
    {
        if (updatingUi || busy || switchingSelection || ProgrammerPicker.SelectedIndex < 0) return;
        bool isCh347 = Ch347DeviceDiscovery.IsCh347Port(session.PortName);
        var available = isCh347
            ? new ProgrammerModule[] { ProgrammerModules.BeggarBacon, ProgrammerModules.ChisBreadBacon }
            : ProgrammerModules.Choices.Where(m => m is not BaconProgrammerBase).ToArray();
        var nextManual = ProgrammerPicker.SelectedIndex == 0 || ProgrammerPicker.SelectedIndex - 1 >= available.Length
            ? null
            : available[ProgrammerPicker.SelectedIndex - 1];
        var chosen = DevicePicker.SelectedIndex >= 0 && DevicePicker.SelectedIndex < discoveredDevices.Count
            ? discoveredDevices[DevicePicker.SelectedIndex]
            : null;
        if (chosen is not null && session.WouldDeviceSwitchDiscardWorkspace(chosen, nextManual))
        {
            switchingSelection = true;
            int capturedVersion = workspaceMutationVersion;
            try
            {
                bool discard = await ShowConfirmAsync(
                    TM("discard_switch_title", "Discard Changes?"),
                    TM("discard_switch_msg", "Switching programmer will discard pending workspace changes. Continue?"),
                    destructive: true);
                if (!discard || capturedVersion != workspaceMutationVersion || busy)
                {
                    RefreshProgrammerPickerItems();
                    return;
                }
            }
            finally { switchingSelection = false; }
        }
        manualProgrammer = nextManual;
        if (chosen is not null)
            session.SelectDevice(chosen, manualProgrammer);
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
        BtnBootGbLink.IsVisible = session.UsesGbLinkGbcMenu;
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
        await SendGbLinkBootAsync();
        ShowNoticeModal("GB-Link", TM("gblink_manual_next",
            "Wait for the Cart Doctor GBC menu. Keep the GBA on, insert the cartridge, then tap Analyze Cart and choose Reuse menu."));
    }

    private async Task SendGbLinkBootAsync()
    {
        await Task.Run(session.BootGbLink);
        AddLog(TM("gblink_booted", "Sent GB-Link GBC boot command."));
    }

    private Task<bool?> ChooseGbLinkBootAsync()
    {
        var result = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Finish(bool? send)
        {
            CloseModal();
            result.TrySetResult(send);
        }
        ShowModalWithCancel("GB-Link", body =>
        {
            body.Children.Add(new TextBlock
            {
                Text = TC("desk_gblink_prompt", "Start the GBA with the slot empty. If the Cart Doctor GBC menu is running, reuse it."),
                TextWrapping = TextWrapping.Wrap,
            });
        }, () => result.TrySetResult(null),
            (TM("btn_cancel", "Cancel"), "", () => Finish(null)),
            (TC("desk_gblink_reuse", "Reuse menu"), "subtle", () => Finish(false)),
            (TC("desk_gblink_boot", "Multiboot"), "primary", () => Finish(true)));
        return result.Task;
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

        string ch347Product = "CH347 USB-SPI";
        if (activeCh347Device is not null)
        {
            try { ch347Product = string.IsNullOrWhiteSpace(activeCh347Device.ProductName) ? "CH347 USB-SPI" : activeCh347Device.ProductName!; }
            catch { }
        }
        string displayProduct = activeUsb?.ProductName
            ?? (activeCh347Device is not null ? ch347Product
            : session.IsMtpSession ? "WaterLink Chimera" : dev.ProductName ?? "USB");
        string devId = activeUsb?.DeviceId
            ?? (activeCh347Device is not null ? AndroidUsbCh347Manager.BuildLocator(activeCh347Device)
            : AndroidUsbMtpManager.BuildDeviceKey(dev));
        string portLabel = activeUsb?.PortKey
            ?? (activeCh347Device is not null ? LocalizedText.T("value", "ch347_usb", "USB SPI") : "USB MTP");
        string moduleName = session.Module?.DisplayName(devId)
            ?? activeUsb?.Module?.DisplayName(devId)
            ?? TM("usb_unknown_model", "Unknown model");
        string fwSuffix = session.ActiveCapabilities.FirmwareVersion is { } fw
            ? $" · {TMf("usb_fw_fmt", "FW v{0}", fw)}"
            : "";

        DeviceTitle.Text = displayProduct;
        if (session.Module is GbLinkProgrammer && hasPerm)
        {
            DeviceHint.Text = session.IsGb
                ? TM("gblink_gbc_hint", "GB-Link: Tap Analyze Cart to start or reuse the Cart Doctor GBC menu.")
                : TM("gblink_gba_hint", "GB-Link: Start the GBA with the slot empty. Tap Analyze Cart, then insert the cartridge when prompted.");
            return;
        }
        DeviceHint.Text = session.IsMtpSession
            ? $"{moduleName}{fwSuffix} · {TM("cap_mtp_hint", "USB MTP mode: file-level CHDR v2 management.")}"
            : $"{moduleName}{fwSuffix} · {portLabel}";
    }

    private void UpdateCapabilityDrivenUi()
    {
        var caps = session.ActiveCapabilities;
        bool mtp = caps.UsesMtpObjectStorage || session.IsMtpSession;
        var bundle = session.ActiveCartridge;
        bool isReadOnly = bundle?.Nor.IsReadOnly == true || session.IsOfficialGba || session.IsOfficialGbc;

        if (!busy)
        {
            ProgrammerPicker.IsEnabled = !mtp;
            ModePicker.IsEnabled = session.CanChooseProfile && caps.SupportsGba && caps.SupportsGb;
            ProfilePicker.IsEnabled = session.CanChooseProfile;
            BtnChooseMenu.IsEnabled = session.CanHaveMenu;
            CapacityPicker.IsEnabled = !mtp && !session.IsGb && !session.IsSingle && !session.IsSuperChisSession;
            BtnChooseMenu.Content = session.IsSuperChisSession
                ? LocalizedText.T("client", "superchis_btn_update_fw", "Update FW…")
                : TM("btn_choose_menu", "Menu");
            BtnMaintain.IsEnabled = !mtp && !isReadOnly;
            BtnStartBurn.IsEnabled = session.CanBurnWorkspace;
            BtnExportImage.IsEnabled = session.CanExportWorkspaceImage;
            BtnScanRomDir.IsEnabled = BtnPickSingleRom.IsEnabled = session.CanImportWorkspaceRom;
        }
        bool liveSupported = caps.SupportsCameraLiveView;
        CamLiveCapHint.IsVisible = !liveSupported;
        BtnCamCaptureOnce.IsEnabled = !busy && liveSupported;
        BtnCamStream.IsEnabled = camCaptureCts is not null || (!busy && liveSupported);
        OfficialGyroActionRow.IsVisible = session.UsesOfficialGbaGpioGyro;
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

        // 授权后执行主动枚举与 CH340/碳酸钙/CH347 Bacon 探测，补齐运行时固件信息与能力画像
        string? prevPort = session.PortName;
        var activeChoices = await Task.Run(() => session.Discover(active: true));
        if (activeChoices.Count > 0)
        {
            var match = prevPort is null
                ? activeChoices[0]
                : activeChoices.FirstOrDefault(c => string.Equals(c.Port, prevPort, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                AddLog(TMf("usb_device_missing", "Connected USB programmer not found: {0}", prevPort ?? ""));
                return;
            }
            bool isSamePort = string.Equals(match.Port, prevPort, StringComparison.OrdinalIgnoreCase);
            if (!isSamePort && session.WouldDeviceSwitchDiscardWorkspace(match, manualProgrammer))
            {
                bool discard = await ShowConfirmAsync(
                    TM("discard_switch_title", "Discard Changes?"),
                    TM("discard_switch_msg", "Switching USB device will discard pending workspace changes. Continue?"),
                    destructive: true);
                if (!discard)
                {
                    AddLog(TM("usb_auto_switch_deferred", "Kept current workspace; skipped switching to new USB device."));
                    return;
                }
            }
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
        bool connectedOk = false;
        if (session.IsMtpSession)
        {
            connectedOk = true;
        }
        else if (session.PortName is not null && session.Module is not null)
        {
            try
            {
                await Task.Run(() => session.Connect());
                connectedOk = true;
            }
            catch (Exception ex) { AddLog(ex.Message); }
        }
        InvalidateWorkspaceMutation();
        RefreshProgrammerPickerItems();
        RefreshProfiles();
        UpdateUsbHeaderTexts();
        UpdateCapabilityDrivenUi();
        UpdateGbLinkBootButtonVisibility();
        RenderQueue();
        RefreshSaveGameList();
        if (connectedOk)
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
        if (Ch347DeviceDiscovery.IsCh347Port(session.PortName) && session.Module is null && manualProgrammer is null)
        {
            string currentPort = session.PortName;
            var activeChoices = await Task.Run(() => session.Discover(active: true));
            var match = activeChoices.FirstOrDefault(c => string.Equals(c.Port, currentPort, StringComparison.OrdinalIgnoreCase));
            if (match is { Module: not null })
            {
                updatingUi = true;
                try
                {
                    discoveredDevices = activeChoices;
                    DevicePicker.ItemsSource = activeChoices.Select(d => d.Description).ToArray();
                    DevicePicker.SelectedIndex = activeChoices.ToList().IndexOf(match);
                    SyncActiveUsbHandle(match);
                    manualProgrammer = ResolveCompatibleManualProgrammer(match, manualProgrammer);
                    session.SelectDevice(match, manualProgrammer);
                }
                finally { updatingUi = false; }
                await Task.Run(() => session.Connect());
                InvalidateWorkspaceMutation();
                RefreshProgrammerPickerItems();
                RefreshProfiles();
                UpdateUsbHeaderTexts();
                UpdateCapabilityDrivenUi();
                UpdateGbLinkBootButtonVisibility();
                RenderQueue();
                RefreshSaveGameList();
            }
        }
    }

    private static ChisFlashWaterClient.Programmers.ProgrammerModule? ResolveCompatibleManualProgrammer(
        DeviceChoice? chosen, ChisFlashWaterClient.Programmers.ProgrammerModule? currentManual)
    {
        if (chosen is null || currentManual is null) return null;
        if (chosen.Port.StartsWith("MTP::", StringComparison.Ordinal) ||
            chosen.Module?.Protocol == ChisFlashWaterClient.Programmers.ProgrammerProtocol.Mtp)
            return null;
        bool isCh347 = Ch347DeviceDiscovery.IsCh347Port(chosen.Port);
        bool isBacon = currentManual is ChisFlashWaterClient.Programmers.BaconProgrammerBase;
        return isCh347 == isBacon ? currentManual : null;
    }

    private async Task OnDeviceSelectionChangedAsync()
    {
        if (updatingUi || busy || switchingSelection || DevicePicker.SelectedIndex < 0 || DevicePicker.SelectedIndex >= discoveredDevices.Count) return;
        var chosen = discoveredDevices[DevicePicker.SelectedIndex];
        var nextManual = ResolveCompatibleManualProgrammer(chosen, manualProgrammer);
        if (session.WouldDeviceSwitchDiscardWorkspace(chosen, nextManual))
        {
            switchingSelection = true;
            int capturedVersion = workspaceMutationVersion;
            try
            {
                bool discard = await ShowConfirmAsync(
                    TM("discard_switch_title", "Discard Changes?"),
                    TM("discard_switch_msg", "Switching device will discard pending workspace changes. Continue?"),
                    destructive: true);
                if (!discard || capturedVersion != workspaceMutationVersion || busy)
                {
                    updatingUi = true;
                    try
                    {
                        int prevIdx = discoveredDevices.ToList().FindIndex(d => string.Equals(d.Port, session.PortName, StringComparison.OrdinalIgnoreCase));
                        DevicePicker.SelectedIndex = prevIdx;
                    }
                    finally { updatingUi = false; }
                    return;
                }
            }
            finally { switchingSelection = false; }
        }
        SyncActiveUsbHandle(chosen);
        manualProgrammer = nextManual;
        session.SelectDevice(chosen, manualProgrammer);
        InvalidateWorkspaceMutation();
        RefreshProgrammerPickerItems();
        UpdateUsbHeaderTexts();
        UpdateCapabilityDrivenUi();
        RefreshProfiles();
        UpdateGbLinkBootButtonVisibility();
        RenderQueue();
        RefreshSaveGameList();
    }

    private async Task OnModeChangedAsync()
    {
        if (updatingUi || busy || switchingSelection) return;
        bool gb = ModePicker.SelectedIndex == 1;
        if (gb == session.IsGb) return;
        switchingSelection = true;
        int capturedVersion = workspaceMutationVersion;
        bool prevManual = session.ManualProfile;
        try
        {
            if (session.Changed)
            {
                bool discard = await ShowConfirmAsync(
                    TM("discard_switch_title", "Discard Changes?"),
                    TM("discard_switch_msg", "Discard pending workspace changes and switch?"),
                    destructive: true);
                if (!discard || capturedVersion != workspaceMutationVersion || busy)
                {
                    updatingUi = true;
                    try { ModePicker.SelectedIndex = session.IsGb ? 1 : 0; }
                    finally { updatingUi = false; }
                    return;
                }
            }
            session.ManualProfile = false;
            session.SetMode(gb);
            UpdateUsbHeaderTexts();
            InvalidateWorkspaceMutation();
            selectedRowIndex = -1;
            RefreshProfiles();
            UpdateGbLinkBootButtonVisibility();
            RenderQueue();
            RefreshSaveGameList();
        }
        catch (Exception ex)
        {
            session.ManualProfile = prevManual;
            AddLog(ex.Message);
            updatingUi = true;
            try { ModePicker.SelectedIndex = session.IsGb ? 1 : 0; }
            finally { updatingUi = false; }
        }
        finally
        {
            switchingSelection = false;
        }
    }

    private ComboBoxItem BuildAndroidProfileComboItem(Form1.ProfileChoiceEntry entry)
    {
        if (entry.IsPlaceholder)
        {
            return new ComboBoxItem
            {
                Content = new TextBlock
                {
                    Text = entry.Label,
                    FontStyle = FontStyle.Italic,
                    Opacity = 0.72,
                },
                Tag = "unanalyzed_hint",
                IsEnabled = false,
                Focusable = false,
            };
        }
        if (!entry.IsHeader)
            return new ComboBoxItem { Content = entry.Label, Tag = entry.Mode!.Value };

        var lineBrush = new SolidColorBrush(Avalonia.Media.Color.FromArgb(90, 128, 128, 128));
        var labelBrush = new SolidColorBrush(Avalonia.Media.Color.FromArgb(200, 128, 128, 128));
        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto,*"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        grid.Children.Add(new Border { Height = 1, Background = lineBrush, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        var label = new TextBlock
        {
            Text = entry.Label,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = labelBrush,
            Margin = new Thickness(8, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        var right = new Border { Height = 1, Background = lineBrush, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        return new ComboBoxItem
        {
            Content = grid,
            IsEnabled = false,
            Focusable = false,
            IsHitTestVisible = false,
            Padding = new Thickness(10, 5, 10, 3),
        };
    }

    private void RefreshProfiles()
    {
        updatingUi = true;
        try
        {
            var items = session.ProfileChoices(includeCameraTool: true, includeUnanalyzedPrompt: false)
                .Select(BuildAndroidProfileComboItem).ToArray();
            ProfilePicker.ItemsSource = items;
            if (session.UnanalyzedGbaProfileHint is { } profileHint)
            {
                ProfilePicker.PlaceholderText = profileHint;
                ProfilePicker.SelectedItem = null;
            }
            else
            {
                ProfilePicker.PlaceholderText = null;
                ProfilePicker.SelectedItem = items.FirstOrDefault(i => i.Tag is Form1.BurnProfileMode m && m == session.Profile)
                                             ?? items.FirstOrDefault(i => i.Tag is Form1.BurnProfileMode);
            }
            ModePicker.SelectedIndex = session.IsGb ? 1 : 0;
        }
        finally { updatingUi = false; }
    }

    private async Task OnProfileChangedAsync()
    {
        if (updatingUi || busy || switchingSelection || ProfilePicker.SelectedItem is not ComboBoxItem { Tag: Form1.BurnProfileMode target }) return;
        if (target == session.Profile && session.ManualProfile) return;
        if (target == session.Profile)
        {
            session.ManualProfile = target != Form1.BurnProfileMode.GbcUnselected;
            RefreshProfiles();
            return;
        }
        switchingSelection = true;
        int capturedVersion = workspaceMutationVersion;
        bool prevManual = session.ManualProfile;
        try
        {
            if (session.ShouldPromptDiscardOnProfileSwitch(target))
            {
                bool discard = await ShowConfirmAsync(
                    TM("discard_switch_title", "Discard Changes?"),
                    TM("discard_switch_msg", "Discard pending workspace changes and switch?"),
                    destructive: true);
                if (!discard || capturedVersion != workspaceMutationVersion || busy)
                {
                    RefreshProfiles();
                    return;
                }
            }
            session.ManualProfile = target != Form1.BurnProfileMode.GbcUnselected;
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
                try { CapacityPicker.SelectedIndex = capIdx; }
                finally { updatingUi = false; }
            }
            InvalidateWorkspaceMutation();
            selectedRowIndex = -1;
            UpdateCartInfoText();
            UpdateCapabilityDrivenUi();
            RenderQueue();
            RefreshSaveGameList();
        }
        catch (Exception ex)
        {
            session.ManualProfile = prevManual;
            ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message);
            RefreshProfiles();
        }
        finally
        {
            switchingSelection = false;
        }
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
        await session.PrepareGbLinkGbcScanAsync(ChooseGbLinkBootAsync, SendGbLinkBootAsync,
            () => ShowConfirmAsync("GB-Link", TC("desk_gblink_insert",
                "Wait for the GBC menu, keep the GBA on and insert the cartridge.")));
        CartInfoText.Text = TM("analyze_reading", "Reading cartridge chip, layout and menu directory…");
        await session.AnalyzeAsync(configuration: true);
        InvalidateWorkspaceMutation();
        RefreshProfiles();
        UpdateCartInfoText();
        RenderQueue();
        RefreshSaveGameList();
        if (!session.HasCartResponse)
            throw new IOException(TM("analyze_no_nor_id", "No valid NOR ID or cartridge response."));
        AddLog(TM("analyze_done", "Cartridge analysis complete."));
    }

    private void UpdateCartInfoText()
    {
        UpdateFlashGbxUi();
        if (session.IsFlashGbxSession && session.ActiveFlashGbxConfig is { } fgCfg)
        {
            var fgModel = CartridgeHardwareInfoBuilder.BuildFlashGbx(
                fgCfg,
                session.Scan,
                session.LastFlashGbxCfi,
                session.LastFlashGbxObservedId,
                session.LastFlashGbxMatches.Count,
                session.EvaluateActiveFlashGbxCompat(),
                session.FlashGbxSaveMode,
                isOnline: session.PortName is not null);
            CartInfoText.Text = fgModel.CompactSummary;
            CartStrategyPills.Children.Clear();
            CartStrategyPills.IsVisible = false;
            CartConfigRow.IsVisible = false;
            return;
        }
        var bundle = session.ActiveCartridge;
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
            var advice = session.EvaluateScanAdvice();
            if (advice.Count > 0)
                CartInfoText.Text += "\n" + TMf("scan_advice_prefix", "Suggestion: {0}", advice[0].Message);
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

    private void SortQueueByTitle(bool? ascending)
    {
        if (busy || !session.CanSortGames) return;
        var res = session.SortGamesByTitle(ascending, selectedRowIndex);
        selectedRowIndex = res.NewSelectedIndex;
        InvalidateWorkspaceMutation();
        RenderQueue();
        RefreshSaveGameList();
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
        bool canCovers = session.CanBatchMatchCovers;
        ShowModal(TM("queue_more_title", "Workspace Tools"), body =>
        {
            if (session.CanReorder)
            {
                var btnSortAz = new AvButton
                {
                    Content = TM("btn_sort_title_az", "Sort by Title (A → Z)"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(12, 9),
                    IsEnabled = session.CanSortGames,
                };
                btnSortAz.Click += (_, _) =>
                {
                    CloseModal();
                    SortQueueByTitle(true);
                };
                body.Children.Add(btnSortAz);

                var btnSortZa = new AvButton
                {
                    Content = TM("btn_sort_title_za", "Sort by Title (Z → A)"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(12, 9),
                    IsEnabled = session.CanSortGames,
                };
                btnSortZa.Click += (_, _) =>
                {
                    CloseModal();
                    SortQueueByTitle(false);
                };
                body.Children.Add(btnSortZa);
            }

            if (session.CanToggleWaitcntWorkspace)
            {
                bool? state = session.GetWorkspaceWaitcntCheckState();
                string stateLabel = state == true
                    ? TM("waitcnt_state_all", "All On")
                    : state == false
                        ? TM("waitcnt_state_none", "All Off")
                        : TM("waitcnt_state_mixed", "Mixed");
                var btnWaitcnt = new AvButton
                {
                    Content = TMf("btn_waitcnt_toggle_all", "WAITCNT: {0}", stateLabel),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(12, 9),
                };
                btnWaitcnt.Click += (_, _) =>
                {
                    CloseModal();
                    bool next = session.ToggleAllWaitcntPatches();
                    updatingUi = true;
                    try { ChkWaitcnt.IsChecked = next; }
                    finally { updatingUi = false; }
                    RenderQueue();
                    AddLog(TMf("btn_waitcnt_toggle_all", "WAITCNT: {0}", next ? TM("waitcnt_state_all", "All On") : TM("waitcnt_state_none", "All Off")));
                };
                body.Children.Add(btnWaitcnt);
            }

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

            if (session.IsMix)
            {
                var btnMixBatch = new AvButton
                {
                    Content = LocalizedText.T("fc", "rebuild_config", "Check / rebuild NES configuration"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(12, 9),
                    IsEnabled = session.GameCount > 0,
                };
                btnMixBatch.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(OpenMixBatchNesModalAsync, showProgress: true);
                };
                body.Children.Add(btnMixBatch);
            }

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
                bool hasCustomConfirm = session.RequiresClearWorkspaceConfirm(out string confirmTitle, out string confirmMsg);
                bool ok = await ShowConfirmAsync(
                    hasCustomConfirm ? confirmTitle : TM("clear_ws_title", "Clear Workspace"),
                    hasCustomConfirm ? confirmMsg : TM("clear_ws_msg", "Remove all items from the current workspace?"),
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
        var badge = session.DescribeMenuPreviewState();
        string titleLine = session.HasMenu
            ? TMf("preview_title_fmt", "Menu Preview · {0}", badge.MenuDisplayName) +
              (badge.ShowBadge ? $" [{badge.BadgeText}]" : "")
            : TM("preview_title_default", "Preview");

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
                        DisposeBitmap(MenuPreviewImage);
                        if (session.CanLaunchEmulatorPreview(idx))
                        {
                            PreviewTitleText.Text = titleLine;
                            PreviewHintText.Text = badge.DetailText;
                            PreviewCard.IsVisible = true;
                        }
                        else
                        {
                            PreviewCard.IsVisible = false;
                        }
                        return;
                    }
                    DisposeBitmap(MenuPreviewImage);
                    using var ms = new MemoryStream(png);
                    MenuPreviewImage.Source = new AvBitmap(ms);
                    PreviewTitleText.Text = titleLine;
                    PreviewHintText.Text = badge.DetailText;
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
        BtnSortQueue.IsVisible = session.CanReorder && session.GameCount > 1;
        BtnSortQueue.IsEnabled = !busy && session.CanSortGames;
        BtnSortQueue.Content = session.CanSortGames && session.IsGamesSortedByTitle(ascending: true)
            ? TM("btn_sort_za_short", "Z↑A")
            : TM("btn_sort_az_short", "A↓Z");

        if (session.IsMix)
        {
            var mixSum = session.EvaluateMixWorkspaceSummary();
            WorkspaceBannerCard.IsVisible = mixSum.TotalCount > 0 || mixSum.PlanError is not null;
            WorkspaceBannerText.Text = mixSum.DetailTooltip;
            WorkspaceBannerText.Foreground = mixSum.PlanError is not null
                ? new SolidColorBrush(AvColor.FromRgb(220, 38, 38))
                : new SolidColorBrush(AvColor.FromRgb(71, 85, 105));
        }
        else if (session.IsFixed)
        {
            var banner = session.DescribeFixedSlotBanner();
            WorkspaceBannerCard.IsVisible = banner.Visible;
            WorkspaceBannerText.Text = banner.Text;
            WorkspaceBannerText.Foreground = banner.IsWarning
                ? new SolidColorBrush(AvColor.FromRgb(217, 119, 6))
                : new SolidColorBrush(AvColor.FromRgb(71, 85, 105));
        }
        else
        {
            WorkspaceBannerCard.IsVisible = false;
        }

        static string FmtMiB(long bytes) => $"{bytes / 1048576d:0.##}";
        if (cap.IsOverCapacity)
        {
            QueueCapText.Text = TMf("queue_cap_over", "Over +{0} MiB · {1} / {2} MiB",
                FmtMiB(cap.OverflowBytes), FmtMiB(cap.AllocatedTotalBytes), FmtMiB(cap.CapacityBytes));
            QueueCapText.Classes.Set("over-capacity", true);
        }
        else if (cap.CapacityBytes > 0)
        {
            QueueCapText.Text = session.FormatCapacitySummaryText(cap);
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
                : string.Join(" · ", new[] { row.State, row.Header, row.Patches }.Where(s => !string.IsNullOrWhiteSpace(s)));
            info.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (row.Index >= 0 && !string.IsNullOrWhiteSpace(row.Save))
            {
                info.Children.Add(new TextBlock
                {
                    Text = row.Save,
                    FontSize = row.HasDetailedSaveDistribution ? 9.5 : 10.5,
                    FontFamily = row.HasDetailedSaveDistribution ? new FontFamily("monospace") : FontFamily.Default,
                    Foreground = row.IsEmptySaveSlot
                        ? new SolidColorBrush(AvColor.FromArgb(165, 128, 128, 128))
                        : new SolidColorBrush(AvColor.FromRgb(15, 118, 110)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            if (row.ShowCheck && session.IsMix && row.Index >= 0)
            {
                int mixIdx = row.Index;
                var chk = new AvCheckBox
                {
                    IsChecked = row.IsChecked,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 0,
                    Padding = new Thickness(0),
                };
                chk.IsCheckedChanged += (_, _) =>
                {
                    if (busy) return;
                    try
                    {
                        session.SetMixGameEnabled(mixIdx, chk.IsChecked == true);
                        RenderQueue();
                    }
                    catch (Exception ex) { AddLog(ex.Message); }
                };
                thumb.Child = chk;
            }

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
                    else if (session.IsSingle)
                    {
                        pendingReplaceIndex = -1;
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
                if (session.CanEditMenuHeaderTitle(out int fixedMaxLen, out string fixedTitle, out _))
                {
                    var editFixedTitleBtn = new AvButton
                    {
                        Content = TM("menu_edit_header_title", "Edit menu header title…"),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(12, 10),
                    };
                    editFixedTitleBtn.Click += (_, _) =>
                    {
                        CloseModal();
                        OpenMenuHeaderTitleModal(fixedMaxLen, fixedTitle);
                    };
                    body.Children.Add(editFixedTitleBtn);
                }
                if (session.CanExportFixedMenuSlot())
                {
                    var exportFixedMenuBtn = new AvButton
                    {
                        Content = TM("menu_export_fixed_rom", "Export menu ROM…"),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(12, 10),
                    };
                    exportFixedMenuBtn.Click += (_, _) =>
                    {
                        CloseModal();
                        var (suggested, data) = session.ExportFixedMenuSlot();
                        string fname = $"{SanitizeFileName(suggested)}.gb";
                        RequestFileSave(fname, "application/octet-stream", data, fname);
                    };
                    body.Children.Add(exportFixedMenuBtn);
                }
            },
            (TM("btn_cancel", "Cancel"), "", CloseModal),
            (TM("menu_fixed_pick", "Select Menu ROM"), "primary", () =>
            {
                CloseModal();
                App.Activity?.OpenDocumentPicker(MainActivity.RequestMenuRomCode, "*/*");
            }));
            return;
        }
        if (session.IsSuperChisSession)
        {
            var actions = new List<(string Label, string Style, Action OnClick)>
            {
                (LocalizedText.T("client", "superchis_menu_update_fw", "Update SuperFW firmware…"), "primary", () =>
                {
                    CloseModal();
                    App.Activity?.OpenDocumentPicker(MainActivity.RequestMenuRomCode, "*/*");
                }),
            };
            if (session.HasVerifiedSuperChisHardware && session.Scan?.SuperChisFirmware is not null)
            {
                actions.Add((LocalizedText.T("client", "superchis_menu_export_fw", "Export SuperFW firmware…"), "", () =>
                {
                    CloseModal();
                    _ = RunSafe(ExportSuperChisFirmwareAsync, showProgress: true);
                }));
            }
            if (session.HasVerifiedSuperChisHardware)
            {
                actions.Add((LocalizedText.T("client", "superchis_menu_sdram_test", "SuperChis SDRAM self-test (32 MiB)…"), "", () =>
                {
                    CloseModal();
                    _ = RunSafe(RunSuperChisSdramTestAsync, showProgress: true);
                }));
            }
            if (session.HasSuperChisFirmwareDraft)
            {
                actions.Add((LocalizedText.T("client", "superchis_menu_remove_fw", "Remove pending firmware"), "danger", () =>
                {
                    CloseModal();
                    session.ClearSuperChisDraftFirmware();
                    InvalidateWorkspaceMutation();
                    RenderQueue();
                    RefreshSaveGameList();
                }));
            }
            actions.Add((TM("btn_cancel", "Cancel"), "", CloseModal));
            ShowModal(LocalizedText.T("client", "superchis_menu_update_fw", "Update SuperFW firmware…"), body =>
            {
                body.Children.Add(new TextBlock
                {
                    Text = session.SuperChisDraftFirmwareName ?? session.SuperChisInstalledFirmwareName
                        ?? LocalizedText.T("client", "superchis_fw_row_empty", "Select SuperFW firmware (.fw / .gba / .bin)"),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                });
            }, actions.ToArray());
            return;
        }
        if (!session.CanHaveMenu)
        {
            ShowNoticeModal(TM("menu_cant_add_title", "Cannot Add Menu"), TM("menu_cant_add_msg", "Select a multicart profile first."));
            return;
        }

        var gbaMenus = session.IsGb ? [] : session.AvailableGbaMenus();
        int preferredIndex = session.IsGb ? session.PreferredGbcMenuChoiceIndex : session.GetPreferredGbaMenuIndex(gbaMenus);
        string preferredTag = " · " + TM("menu_preferred_tag", "Default");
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
        for (int i = 0; i < options.Length; i++)
            if (i == preferredIndex) options[i] += preferredTag;
        var bodyActions = new List<(string Label, string Style, Action OnClick)> { (TM("btn_cancel", "Cancel"), "", CloseModal) };
        if (session.HasMenu)
            bodyActions.Add((TM("menu_remove", "Remove Menu"), "danger", () =>
            {
                CloseModal();
                try { session.Remove(-1); InvalidateWorkspaceMutation(); RenderQueue(); RefreshSaveGameList(); }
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
                        bool ack = !session.IsGb && session.HeadAtRisk;
                        if (ack) await ResolveHeadAtRiskAsync();
                        if (session.IsGb)
                            await Task.Run(() => session.ChooseMenu(choice));
                        else
                            await Task.Run(() => session.ChooseGbaMenu(gbaMenus[choice]));
                        if (ack) session.AcknowledgeHead();
                        InvalidateWorkspaceMutation();
                        RenderQueue();
                        RefreshSaveGameList();
                        AddLog(TMf("menu_applied", "Applied menu: {0}", session.MenuName));
                    });
                };
                body.Children.Add(btn);
            }
            if (session.CanEditMenuHeaderTitle(out int maxLen, out string curMenuTitle, out _))
            {
                var editTitleBtn = new AvButton
                {
                    Content = TM("menu_edit_header_title", "Edit menu header title…"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(12, 10),
                };
                editTitleBtn.Click += (_, _) =>
                {
                    CloseModal();
                    OpenMenuHeaderTitleModal(maxLen, curMenuTitle);
                };
                body.Children.Add(editTitleBtn);
            }

            if (session.IsGb && session.HasMenu && !session.IsFixed)
            {
                var gbcPreviewBtn = new AvButton
                {
                    Content = TM("menu_gbc_preview_font", "GBC preview & font…"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(12, 10),
                };
                gbcPreviewBtn.Click += (_, _) =>
                {
                    CloseModal();
                    OpenGbcPreviewSettingsModal();
                };
                body.Children.Add(gbcPreviewBtn);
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

                if (session.CanReplaceLkBackground(out _, out _))
                {
                    var bgBtn = new AvButton { Content = TM("menu_change_bg", "Change LK menu background…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                    bgBtn.Click += (_, _) =>
                    {
                        CloseModal();
                        App.Activity?.OpenDocumentPicker(MainActivity.RequestBgImageCode, "image/*");
                    };
                    body.Children.Add(bgBtn);
                }

                if (session.CanExportCurrentLkBackground())
                {
                    var expBgBtn = new AvButton { Content = TM("menu_export_bg", "Export LK background PNG…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                    expBgBtn.Click += async (_, _) =>
                    {
                        CloseModal();
                        await RunSafe(async () =>
                        {
                            byte[] png = await Task.Run(session.ExportLkBackgroundPng);
                            RequestFileSave("menu_background.png", "image/png", png, "menu_background.png");
                        });
                    };
                    body.Children.Add(expBgBtn);
                }
            }
        }, bodyActions.ToArray());
    }

    private async Task ImportCustomMenuUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, act.GetDisplayName(uri, "menu.gba"), "menus");
        activeWorkspacePaths.Add(path);
        if (session.IsSuperChisSession)
        {
            await Task.Run(() => session.ChooseSuperChisFirmware(path));
            InvalidateWorkspaceMutation();
            RenderQueue();
            RefreshSaveGameList();
            return;
        }
        bool ack = !session.IsGb && !session.IsFixed && session.HeadAtRisk;
        if (ack) await ResolveHeadAtRiskAsync();
        await Task.Run(() => session.ChooseMenu(session.IsFixed ? 0 : 3, path));
        if (ack) session.AcknowledgeHead();
        InvalidateWorkspaceMutation();
        RenderQueue();
        RefreshSaveGameList();
        AddLog(TMf("menu_custom_loaded", "Loaded custom menu: {0}", Path.GetFileName(path)));
    }

    private void OpenMenuHeaderTitleModal(int maxLen, string currentTitle)
    {
        var input = new TextBox { Text = currentTitle, MaxLength = maxLen };
        ShowModal(TM("menu_edit_header_title", "Edit menu header title…"), body =>
        {
            body.Children.Add(new TextBlock
            {
                Text = LocalizedText.Tf("client", "desk_menu_title_hint",
                    "Menu ROM header title (up to {0} printable ASCII characters):", maxLen),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
            });
            body.Children.Add(input);
        },
        (TM("btn_cancel", "Cancel"), "", CloseModal),
        (TM("btn_save", "Save"), "primary", () =>
        {
            CloseModal();
            try
            {
                session.EditMenuHeaderTitle(input.Text ?? "");
                InvalidateWorkspaceMutation();
                RenderQueue();
            }
            catch (Exception ex) { ShowNoticeModal(TM("edit_save_failed", "Save Failed"), ex.Message); }
        }));
    }

    private void OpenGbcPreviewSettingsModal()
    {
        var fonts = session.ListAvailableGbcFonts();
        var langPicker = new ComboBox { ItemsSource = new[] { TM("menu_gbc_en", "English menu"), TM("menu_gbc_zh", "Chinese menu") }, SelectedIndex = session.PreferredGbcMenuChoiceIndex, HorizontalAlignment = HorizontalAlignment.Stretch };
        var fontPicker = new ComboBox { ItemsSource = fonts.Select(f => f.DisplayName).ToArray(), HorizontalAlignment = HorizontalAlignment.Stretch };
        string curFont = session.FontPath ?? "";
        int fIdx = -1;
        for (int i = 0; i < fonts.Count; i++)
        {
            if (string.Equals(fonts[i].FileName, curFont, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fonts[i].FullPath, curFont, StringComparison.OrdinalIgnoreCase))
            { fIdx = i; break; }
        }
        fontPicker.SelectedIndex = fIdx >= 0 ? fIdx : fonts.Count > 0 ? 0 : -1;
        var previewImg = new Avalonia.Controls.Image { Width = 240, Height = 216, Stretch = Stretch.Uniform };
        var hintText = new TextBlock { FontSize = 11, Opacity = 0.78, TextWrapping = TextWrapping.Wrap };
        bool syncing = true;

        void RefreshModalPreview()
        {
            fontPicker.IsEnabled = langPicker.SelectedIndex == 1 && fonts.Count > 0;
            DisposeBitmap(previewImg);
            try
            {
                if (session.PreviewPng(0) is { } png)
                {
                    using var ms = new MemoryStream(png);
                    previewImg.Source = new AvBitmap(ms);
                    hintText.Text = langPicker.SelectedIndex == 1
                        ? LocalizedText.T("ui", "gbc_preview_settings_hint", "Changes are previewed immediately and will be used the next time you burn or update the menu.")
                        : LocalizedText.T("ui", "gbc_preview_english_hint", "The English menu uses its built-in font. The selected language will be used the next time you burn or update the menu.");
                }
                else hintText.Text = TM("font_default", "Built-in default");
            }
            catch (Exception ex) { hintText.Text = ex.Message; }
        }

        langPicker.SelectionChanged += (_, _) =>
        {
            if (syncing || langPicker.SelectedIndex < 0) return;
            session.SetGbcPreviewLanguage(langPicker.SelectedIndex);
            InvalidateWorkspaceMutation();
            RefreshModalPreview();
            RenderQueue();
        };
        fontPicker.SelectionChanged += (_, _) =>
        {
            if (syncing || fontPicker.SelectedIndex < 0 || fontPicker.SelectedIndex >= fonts.Count) return;
            var picked = fonts[fontPicker.SelectedIndex];
            session.SetGbcPreviewFont(picked.FullPath, picked.FileName);
            RefreshModalPreview();
            RenderQueue();
        };

        ShowModal(TM("menu_gbc_preview_font", "GBC preview & font…"), body =>
        {
            body.Children.Add(langPicker);
            body.Children.Add(fontPicker);
            body.Children.Add(new Border { Child = previewImg, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(4) });
            body.Children.Add(hintText);
            syncing = false;
            RefreshModalPreview();
        },
        (TM("btn_close", "Close"), "primary", () =>
        {
            DisposeBitmap(previewImg);
            CloseModal();
        }));
    }

    private async Task ApplyLkBackgroundUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        if (!session.CanReplaceLkBackground(out bool inPlace, out string reason))
            throw new InvalidOperationException(reason);
        string path = await act.CopyUriToCacheAsync(uri, act.GetDisplayName(uri, "bg.png"), "covers");
        activeWorkspacePaths.Add(path);
        if (!inPlace)
        {
            await Task.Run(() => session.SetBackground(path));
            RenderQueue();
            AddLog(TM("menu_bg_updated", "Updated LK menu background."));
            return;
        }
        bool ok = await ShowConfirmAsync(
            TM("menu_change_bg", "Change LK menu background…"),
            LocalizedText.T("client", "desk_bg_inplace_confirm",
                "Write this 240 × 160 background image directly into the LK menu on the cartridge? Game ROMs and saves will not be erased."),
            destructive: true);
        if (!ok) return;
        var ct = activeCts?.Token ?? CancellationToken.None;
        try
        {
            await RunWithForegroundKeepAliveAsync(
                TM("menu_change_bg", "Change LK menu background…"),
                async () =>
                {
                    BeginSessionOperation();
                    await Task.Run(() => session.UpdateInstalledLkBackground(path, ct), ct);
                },
                initialPercent: 0);
            AddLog(TM("menu_bg_updated", "Updated LK menu background."));
        }
        finally
        {
            RenderQueue();
        }
    }

    private void OpenGameActionModal(GameRow row)
    {
        int index = row.Index;
        var bundle = session.ActiveCartridge;
        bool isReadOnly = bundle?.Nor.IsReadOnly == true || session.IsOfficialGba || session.IsOfficialGbc;
        bool canMove = !isReadOnly && session.CanReorder;
        bool editable = session.CanEditWorkspaceGame;
        GameOptions? opts = !editable || session.IsFixed || session.IsMix ? null : session.Options(index);

        TextBox titleBox = new() { Text = row.Title, Watermark = TM("edit_title_watermark", "Game title") };
        AvCheckBox chkWait = new() { Content = TM("edit_waitcnt", "Apply WAITCNT patch"), IsChecked = opts?.Waitcnt == true, IsVisible = opts is not null && !session.IsGb && !row.Installed };
        AvCheckBox chkSram = new()
        {
            Content = opts?.IsFlash1MSram == true
                ? TM("edit_sram_1m", "1 Mbit SRAM patch")
                : TM("edit_sram_normal", "Standard SRAM patch"),
            IsChecked = opts?.Sram == true,
            IsVisible = opts?.CanSram == true,
        };
        AvCheckBox chkFlash = new() { Content = TM("edit_flash", "Convert to FLASH"), IsChecked = opts?.Flash == true, IsVisible = opts?.CanFlash == true };
        AvCheckBox chkBatt = new() { Content = TM("edit_batteryless", "Batteryless patch"), IsChecked = opts?.Batteryless == true, IsVisible = opts?.BatterylessSupported == true };
        AvCheckBox chkDed = new() { Content = TM("edit_dedicated", "Dedicated save banks"), IsChecked = opts?.Dedicated == true, IsVisible = opts?.CanEditSave == true };
        void SyncBattUi()
        {
            if (opts is null || !opts.BatterylessSupported) return;
            bool allow = chkFlash.IsChecked != true && (!opts.BatterylessRequiresSram || chkSram.IsChecked == true);
            chkBatt.IsEnabled = allow;
            if (!allow) chkBatt.IsChecked = false;
        }
        SyncBattUi();
        chkSram.IsCheckedChanged += (_, _) =>
        {
            if (chkSram.IsChecked == true) chkFlash.IsChecked = false;
            SyncBattUi();
        };
        chkFlash.IsCheckedChanged += (_, _) =>
        {
            if (chkFlash.IsChecked == true) chkSram.IsChecked = false;
            SyncBattUi();
        };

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
                    btnUp.Click += (_, _) => { CloseModal(); if (busy) return; InvalidateWorkspaceMutation(); session.Move(index, -1); RenderQueue(); RefreshSaveGameList(); };
                    btnDown.Click += (_, _) => { CloseModal(); if (busy) return; InvalidateWorkspaceMutation(); session.Move(index, 1); RenderQueue(); RefreshSaveGameList(); };
                    moveRow.Children.Add(btnUp);
                    Grid.SetColumn(btnDown, 1); moveRow.Children.Add(btnDown);
                }
                var btnRep = new AvButton { Content = TM("edit_replace_rom", "Replace ROM"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                btnRep.IsEnabled = session.CanImportWorkspaceRom;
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

            if (session.CanLaunchEmulatorPreview(index, preferSelectedGame: true))
            {
                var btnPreviewGame = new AvButton
                {
                    Content = LocalizedText.T("client", "preview_selected_game", "Preview Selected Game…"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                btnPreviewGame.Click += (_, _) =>
                {
                    CloseModal();
                    selectedRowIndex = index;
                    OpenEmulatorPreviewModal(preferSelectedGame: true);
                };
                body.Children.Add(btnPreviewGame);
            }

            if (session.IsMix && index >= 0)
            {
                var mixRow = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Equals(row.Platform, "NES", StringComparison.OrdinalIgnoreCase) ? "*,*,*" : "*,*"), ColumnSpacing = 6 };
                bool curEnabled = session.IsMixGameEnabled(index);
                var btnToggle = new AvButton
                {
                    Content = curEnabled ? TM("mix_skip_game", "Skip") : TM("mix_use_game", "Use"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                btnToggle.Click += (_, _) =>
                {
                    CloseModal();
                    session.SetMixGameEnabled(index, !curEnabled);
                    RenderQueue();
                };
                mixRow.Children.Add(btnToggle);
                var btnPreviewTitle = new AvButton
                {
                    Content = LocalizedText.T("fc", "title_preview", "12px title preview"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                btnPreviewTitle.Click += async (_, _) => { CloseModal(); await RunSafe(() => OpenMixTitlePreviewModalAsync(index)); };
                Grid.SetColumn(btnPreviewTitle, 1);
                mixRow.Children.Add(btnPreviewTitle);
                if (string.Equals(row.Platform, "NES", StringComparison.OrdinalIgnoreCase))
                {
                    var btnNes = new AvButton { Content = TM("edit_nes_cfg", "NES Config…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                    btnNes.Click += async (_, _) => { CloseModal(); await RunSafe(() => OpenNesConfigModalAsync(index)); };
                    Grid.SetColumn(btnNes, 2);
                    mixRow.Children.Add(btnNes);
                }
                body.Children.Add(mixRow);
            }

            if (!isReadOnly && session.CanDeleteMappingOnly(index))
            {
                var btnDelMap = new AvButton
                {
                    Content = TM("edit_delete_mapping", "Delete Mapping Only…"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                btnDelMap.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(async () =>
                    {
                        string msg = session.DescribeDeleteMappingOnly(index);
                        if (!await ShowConfirmAsync(TM("edit_delete_mapping", "Delete Mapping Only…"), msg, destructive: true))
                            return;
                        session.DeleteMappingOnly(index);
                        InvalidateWorkspaceMutation();
                        selectedRowIndex = -1;
                        RenderQueue();
                        RefreshSaveGameList();
                    });
                };
                body.Children.Add(btnDelMap);
            }

            if (row.Installed)
            {
                bool canClearRow = !isReadOnly && session.CanClearEntrySave(index, out _);
                var saveRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6 };
                var btnExpSav = new AvButton { Content = TM("edit_export_save", "Export Save"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                var btnClrSav = new AvButton { Content = TM("edit_clear_save", "Clear Save"), Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = canClearRow };
                btnExpSav.Click += async (_, _) => { CloseModal(); await RunSafe(() => ExportSaveByIndexAsync(index, row.Title)); };
                btnClrSav.Click += async (_, _) => { CloseModal(); await RunSafe(async () => { await Task.Run(() => session.ClearSave(index)); RenderQueue(); RefreshSaveGameList(); AddLog(TMf("edit_save_cleared", "Cleared save: {0}", row.Title)); }); };
                saveRow.Children.Add(btnExpSav);
                Grid.SetColumn(btnClrSav, 1); saveRow.Children.Add(btnClrSav);
                body.Children.Add(saveRow);
            }
            else if (session.HasEmbeddedDCardSave(index))
            {
                var btnExpEmbedded = new AvButton
                {
                    Content = TM("edit_export_embedded_save", "Export Embedded Save"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                btnExpEmbedded.Click += async (_, _) => { CloseModal(); await RunSafe(() => ExportSaveByIndexAsync(index, row.Title)); };
                body.Children.Add(btnExpEmbedded);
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
            return list.OrderBy(x => x.RelativePath, Comparer<string>.Create(GbaMultiMenuBuilder.Services.RomArchiveImportService.CompareNatural))
                .ThenBy(x => x.RelativePath, StringComparer.Ordinal).ToList();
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
                var orderedSelected = found.Where(item => selectedSet.Contains(item)).ToList();
                var paths = new List<string>(orderedSelected.Count);
                var stableKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int copyFailed = 0;
                foreach (var item in orderedSelected)
                {
                    try
                    {
                        string cached = await act.CopyUriToCacheAsync(item.Uri, item.DisplayName, "roms");
                        paths.Add(cached);
                        stableKeys[cached] = item.Uri.ToString() ?? cached;
                        activeWorkspacePaths.Add(cached);
                    }
                    catch (Exception ex)
                    {
                        copyFailed++;
                        AddLog(LocalizedText.Tf("log", "queue_add_file_failed",
                            "Failed to analyze {0}: {1}", item.DisplayName, ex.Message));
                    }
                }
                if (paths.Count == 0)
                    return;
                var report = await Task.Run(() => session.ImportWithReport(paths, null, stableKeys));
                int totalFailed = report.FailedFiles.Count + copyFailed;
                if (report.SkippedDuplicates.Count > 0 || totalFailed > 0)
                    AddLog(TMf("import_summary_fmt", "Import complete: {0} added, {1} duplicate skipped, {2} failed",
                        report.AddedCount, report.SkippedDuplicates.Count, totalFailed));
                InvalidateWorkspaceMutation();
                RenderQueue();
                RefreshSaveGameList();
                if (report.AddedCount > 0)
                    AddLog(TMf("rom_imported_count", "Imported {0} ROM(s) from folder.", report.AddedCount));
                await PromptCoverCsvNormalizationIfNeededAsync();
                StartAutoOnlineCoverFetchIfNeeded();
            });
        }));
    }

    private async Task OpenMixTitlePreviewModalAsync(int index)
    {
        var preview = await Task.Run(() => session.BuildMixTitlePreview(index));
        using var listMs = new MemoryStream(preview.ListPng);
        using var detailMs = new MemoryStream(preview.DetailPng);
        using var scrollMs = new MemoryStream(preview.ScrollPng);
        AvBitmap? listBmp = null;
        AvBitmap? detailBmp = null;
        AvBitmap? scrollBmp = null;
        AvImage? listImg = null;
        AvImage? detailImg = null;
        AvImage? scrollImg = null;
        bool disposed = false;
        void DisposeAll()
        {
            if (disposed) return;
            disposed = true;
            if (listImg is not null) listImg.Source = null;
            if (detailImg is not null) detailImg.Source = null;
            if (scrollImg is not null) scrollImg.Source = null;
            listBmp?.Dispose();
            detailBmp?.Dispose();
            scrollBmp?.Dispose();
            listBmp = null;
            detailBmp = null;
            scrollBmp = null;
        }
        try
        {
            listBmp = new AvBitmap(listMs);
            detailBmp = new AvBitmap(detailMs);
            scrollBmp = new AvBitmap(scrollMs);
        }
        catch
        {
            DisposeAll();
            throw;
        }
        ShowModalWithCleanup(LocalizedText.T("fc", "title_preview", "12px title preview"), body =>
        {
            listImg = new AvImage { Source = listBmp, Stretch = Stretch.Uniform };
            detailImg = new AvImage { Source = detailBmp, Stretch = Stretch.Uniform };
            scrollImg = new AvImage { Source = scrollBmp, Stretch = Stretch.None };
            body.Children.Add(new TextBlock { Text = preview.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = LocalizedText.T("fc", "title_list_preview", "List (208 x 12 px, 4x)"), FontSize = 11 });
            body.Children.Add(new Border { Background = Brushes.White, Padding = new Thickness(4), Child = listImg });
            body.Children.Add(new TextBlock { Text = LocalizedText.T("fc", "title_detail_preview", "Details (two 12px lines, 4x)"), FontSize = 11 });
            body.Children.Add(new Border { Background = Brushes.White, Padding = new Thickness(4), Child = detailImg });
            body.Children.Add(new TextBlock { Text = LocalizedText.T("fc", "title_scroll_preview", "Full title (scroll horizontally)"), FontSize = 11 });
            body.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new Border { Background = Brushes.White, Padding = new Thickness(4), Child = scrollImg },
            });
            body.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(preview.MissingCharacters)
                    ? LocalizedText.T("fc", "title_exact_preview", "These exact 12px bitmaps are written to the card.")
                    : LocalizedText.T("fc", "title_missing", "Missing glyphs:") + " " + preview.MissingCharacters,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            });
        }, DisposeAll, (TM("btn_close", "Close"), "primary", CloseModal));
    }

    private async Task OpenMixBatchNesModalAsync()
    {
        var ct = activeCts?.Token ?? CancellationToken.None;
        var report = await Task.Run(() => session.PreviewBatchRebuildNesConfigurations(ct), ct);
        if (report.Items.Count == 0)
        {
            ShowNoticeModal(LocalizedText.T("fc", "rebuild_config", "Check / rebuild NES configuration"), report.FullText);
            return;
        }
        ShowModal(LocalizedText.T("fc", "rebuild_config", "Check / rebuild NES configuration"), body =>
        {
            body.Children.Add(new TextBox
            {
                Text = report.FullText,
                IsReadOnly = true,
                AcceptsReturn = true,
                MinHeight = 220,
                MaxHeight = 360,
                FontFamily = new FontFamily("monospace"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            });
        },
        (TM("btn_cancel", "Cancel"), "", CloseModal),
        (LocalizedText.T("fc", "apply_config", "Apply to list"), "primary", () =>
        {
            CloseModal();
            session.ApplyBatchRebuildNesConfigurations(report);
            RenderQueue();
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
        int Num(NumericUpDown f) => f.Value is decimal n && decimal.Truncate(n) == n
            ? (int)n : throw new InvalidDataException(TM("nes_bad_int", "Enter a valid integer."));

        NumericUpDown mapper = null!, sub = null!, work = null!, save = null!, chr = null!, chrSave = null!;
        AvCheckBox battery = null!;
        TextBlock desc = new() { FontSize = 11, Opacity = 0.78, TextWrapping = TextWrapping.Wrap };
        NesRomInfo? automatic = info;
        bool syncing = false;
        void LoadFields(NesRomInfo target, NesRomInfo? keepAuto = null)
        {
            syncing = true;
            try
            {
                mapper.Value = Math.Clamp(target.Mapper, 0, 4095);
                sub.Value = Math.Clamp(target.Submapper, 0, 15);
                work.Value = Math.Clamp(target.WorkRamBytes, 0, 60 * 8192);
                save.Value = Math.Clamp(target.SaveRamBytes, 0, 60 * 8192);
                chr.Value = Math.Clamp(target.ChrRamBytes, 0, int.MaxValue);
                chrSave.Value = Math.Clamp(target.SaveChrRamBytes, 0, 60 * 8192);
                battery.IsChecked = target.Battery;
                desc.Text = session.LocalizeMixMetadata(target.MetadataSource) +
                            (target.Error is not null ? "\n" + target.Error :
                             string.IsNullOrWhiteSpace(target.Warning) ? "" : "\n" + session.LocalizeMixMetadata(target.Warning));
                automatic = keepAuto;
            }
            finally { syncing = false; }
        }
        int? suggestedMapper = Form1.DetectNesSuggestedMapper(game);

        ShowModal(TMf("nes_cfg_title", "NES Config · {0}", game.Name), body =>
        {
            body.Children.Add(new TextBlock
            {
                Text = $"{LocalizedText.T("fc", "header_mapper", "Original Mapper")}: {game.HeaderMapperDisplay} · PRG {info.PrgBytes / 1024} KiB · CHR-ROM {info.ChrBytes / 1024} KiB",
                FontSize = 11,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
            });
            mapper = MakeField(body, "Mapper", info.Mapper, 4095);
            sub = MakeField(body, "Submapper", info.Submapper, 15);
            work = MakeField(body, "WRAM (B)", info.WorkRamBytes, 60 * 8192);
            save = MakeField(body, "PRG NVRAM (B)", info.SaveRamBytes, 60 * 8192);
            chr = MakeField(body, "CHR RAM (B)", info.ChrRamBytes, int.MaxValue);
            chrSave = MakeField(body, "CHR NVRAM (B)", info.SaveChrRamBytes, 60 * 8192);
            battery = new AvCheckBox { Content = TM("nes_battery", "Battery-backed save"), IsChecked = info.Battery };
            body.Children.Add(battery);
            body.Children.Add(desc);
            foreach (var n in new[] { mapper, sub, work, save, chr, chrSave })
                n.ValueChanged += (_, _) => { if (!syncing) automatic = null; };
            battery.IsCheckedChanged += (_, _) => { if (!syncing) automatic = null; };
            LoadFields(info, info);

            var helperRow = new WrapPanel { Orientation = AvOrientation.Horizontal };
            var btnAuto = new AvButton { Content = LocalizedText.T("fc", "auto_identify", "Auto-identify"), FontSize = 11, Padding = new Thickness(8, 4), Margin = new Thickness(0, 4, 6, 0) };
            btnAuto.Click += (_, _) => { try { var auto = Form1.ComputeNesAutoIdentify(game); LoadFields(auto, auto); } catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); } };
            var btnDefaults = new AvButton { Content = LocalizedText.T("fc", "mapper_defaults", "Mapper RAM defaults"), FontSize = 11, Padding = new Thickness(8, 4), Margin = new Thickness(0, 4, 6, 0) };
            btnDefaults.Click += (_, _) => { try { LoadFields(Form1.ComputeNesMapperDefaults(game, Num(mapper), Num(sub))); } catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); } };
            helperRow.Children.Add(btnAuto);
            helperRow.Children.Add(btnDefaults);
            if (suggestedMapper is int sugId)
            {
                var btnCand = new AvButton { Content = LocalizedText.T("fc", "use_candidate", "Use candidate board"), FontSize = 11, Padding = new Thickness(8, 4), Margin = new Thickness(0, 4, 6, 0) };
                btnCand.Click += (_, _) => { try { LoadFields(Form1.ComputeNesMapperDefaults(game, sugId, 0)); } catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); } };
                helperRow.Children.Add(btnCand);
            }
            body.Children.Add(helperRow);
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
                var manual = Form1.BuildManualNesConfiguration(game, Num(mapper), Num(sub), Num(work), Num(save), Num(chr), Num(chrSave), battery.IsChecked == true, automatic);
                session.SetNesConfiguration(index, game, manual);
                RenderQueue();
                AddLog(TMf("nes_updated", "Updated NES configuration: {0}", game.Name));
            }
            catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); }
        }));
    }

    private void StartAutoOnlineCoverFetchIfNeeded()
    {
        if (!session.CanBatchMatchCovers) return;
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
        int? replaceIdx = session.IsFlashGbxSession ? 0 : pendingReplaceIndex >= 0 ? pendingReplaceIndex : null;
        pendingReplaceIndex = -1;
        var stableKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [path] = uri.ToString() ?? path,
        };
        var report = await Task.Run(() => session.ImportWithReport([path], replaceIdx, stableKeys));
        InvalidateWorkspaceMutation();
        RenderQueue();
        RefreshSaveGameList();
        if (report.AddedCount > 0)
            AddLog(replaceIdx.HasValue
                ? TMf("rom_replaced_log", "Replaced ROM: {0}", name)
                : TMf("rom_added_log", "Added ROM: {0}", name));
        else if (report.SkippedDuplicates.Count > 0 || report.FailedFiles.Count > 0)
            AddLog(TMf("import_summary_fmt", "Import complete: {0} added, {1} duplicate skipped, {2} failed",
                report.AddedCount, report.SkippedDuplicates.Count, report.FailedFiles.Count));
        await PromptCoverCsvNormalizationIfNeededAsync();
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
        if (coverMgrReturnCallback is { } ret)
            OpenCoverManagerModal(ret);
    }

    private async Task MatchMissingCoversAsync(bool includeCleared)
    {
        if (!session.CanBatchMatchCovers)
        {
            AddLog(TM("cover_unsupported", "Covers require a GBA multicart with NS or NS Lite menu."));
            return;
        }
        await PromptCoverCsvNormalizationIfNeededAsync();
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

    private async Task PromptCoverCsvNormalizationIfNeededAsync()
    {
        if (session.CheckCoverCatalogSchemaIssueOnce() is not { } issue) return;
        bool ok = await ShowConfirmAsync(
            LocalizedText.T("client", "desk_cover_csv_issue_title", "Non-standard Cover Index CSV Detected"),
            LocalizedText.Tf("client", "desk_cover_csv_issue_msg",
                "Detected covers/cover_index.csv is missing standard column(s): {0}.\n\nYour original file will NOT be modified (the app automatically handles it in memory). Would you like to create a new standalone normalized CSV file (game_code, canonical_title, cover_file, primary_for_code) so you can place cover images and replace it yourself?",
                string.Join(", ", issue.MissingColumns)));
        if (!ok) return;
        string csvText = session.BuildNormalizedCoverCsvText(issue);
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(csvText);
        RequestFileSave("cover_index.standard.csv", "text/csv", bytes, "cover_index.standard.csv");
    }

    private Action? coverMgrReturnCallback;

    private async void OpenCoverManagerModal(Action? onClosed = null)
    {
        if (!session.CanBatchMatchCovers)
        {
            ShowNoticeModal(
                TM("cover_mgr_title", "Cover Manager"),
                TM("cover_mgr_unsupported", "Cover manager is only available for GBA multicarts (NS / NS Lite menu)."));
            onClosed?.Invoke();
            return;
        }
        if (onClosed is null)
        {
            try { await PromptCoverCsvNormalizationIfNeededAsync(); }
            catch (Exception ex) { AddLog(ex.Message); }
        }
        coverMgrReturnCallback = onClosed;
        foreach (var bmp in coverMgrThumbBitmaps) bmp.Dispose();
        coverMgrThumbBitmaps.Clear();

        var rows = session.Rows().Where(r => r.Index >= 0 && !r.Empty).ToList();
        ShowModalWithCancel(TMf("cover_mgr_title_fmt", "Cover Manager ({0} games)", rows.Count), body =>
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
                var bTitle = new AvButton { Content = TM("cover_btn_title", "Title"), Padding = new Thickness(6, 3), FontSize = 11 };
                var bPick = new AvButton { Content = TM("cover_btn_pick", "Pick"), Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = session.CanEditCover(idx) };
                var bClr = new AvButton { Content = TM("cover_btn_clear", "Clear"), Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = session.CanEditCover(idx) };
                var bExp = new AvButton { Content = TM("cover_btn_export", "PNG"), Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = (!session.IsMtpSession && session.HasInstalledCartCover(idx)) || !string.IsNullOrWhiteSpace(session.GetCurrentCoverFilePath(idx)) };
                var bUndo = new AvButton { Content = TM("cover_btn_undo", "Undo"), Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = !string.IsNullOrWhiteSpace(session.GetCurrentCoverFilePath(idx)) || session.IsCoverCleared(idx) };
                bTitle.Click += (_, _) =>
                {
                    CloseModal();
                    var titleInput = new TextBox { Text = row.Title };
                    ShowModal(TM("cover_btn_title", "Title"), tb => { tb.Children.Add(titleInput); },
                        (TM("btn_cancel", "Cancel"), "", () => { CloseModal(); OpenCoverManagerModal(coverMgrReturnCallback); }),
                        (TM("btn_save", "Save"), "primary", () =>
                        {
                            CloseModal();
                            try
                            {
                                session.Edit(idx, titleInput.Text ?? row.Title, null);
                                RenderQueue();
                            }
                            catch (Exception ex) { ShowNoticeModal(TM("edit_save_failed", "Save Failed"), ex.Message); }
                            OpenCoverManagerModal(coverMgrReturnCallback);
                        }));
                };
                bPick.Click += (_, _) => { CloseModal(); pendingCoverEditIndex = idx; App.Activity?.OpenDocumentPicker(MainActivity.RequestCoverImageCode, "image/*"); };
                bClr.Click += (_, _) => { try { session.SetCover(idx, null); CloseModal(); RenderQueue(); OpenCoverManagerModal(coverMgrReturnCallback); } catch (Exception ex) { ShowNoticeModal(TM("cover_clear_failed", "Clear Failed"), ex.Message); } };
                bExp.Click += async (_, _) =>
                {
                    await RunSafe(async () =>
                    {
                        byte[]? png = await Task.Run(() => session.ExportCoverPng(idx));
                        if (png is null) return;
                        string fname = $"{SanitizeFileName(row.Title)}.png";
                        RequestFileSave(fname, "image/png", png, fname);
                    });
                };
                bUndo.Click += (_, _) => { try { session.RevertCover(idx); CloseModal(); RenderQueue(); OpenCoverManagerModal(coverMgrReturnCallback); } catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); } };
                ops.Children.Add(bTitle);
                ops.Children.Add(bPick);
                ops.Children.Add(bClr);
                ops.Children.Add(bExp);
                ops.Children.Add(bUndo);
                Grid.SetColumn(ops, 2); g.Children.Add(ops);

                itemCard.Child = g;
                body.Children.Add(itemCard);
            }
        },
        onCancel: () => { var ret = coverMgrReturnCallback; coverMgrReturnCallback = null; ret?.Invoke(); },
        BuildCoverManagerModalButtons());
    }

    private (string Label, string Style, Action OnClick)[] BuildCoverManagerModalButtons()
    {
        var actions = new List<(string Label, string Style, Action OnClick)>
        {
            (TM("btn_close", "Close"), "", () =>
            {
                var ret = coverMgrReturnCallback;
                coverMgrReturnCallback = null;
                CloseModal();
                ret?.Invoke();
            }),
            (TM("cover_btn_match_missing", "Match Missing"), "primary", () =>
            {
                var ret = coverMgrReturnCallback;
                coverMgrReturnCallback = null;
                CloseModal();
                _ = RunSafe(async () =>
                {
                    await MatchMissingCoversAsync(includeCleared: true);
                    ret?.Invoke();
                });
            }),
        };
        if (session.CanCommitCoversInPlace(out _))
        {
            var pendingEdits = session.BuildPendingCoverAndTitleCommitEntries();
            if (pendingEdits.Any(e => e.CoverChanged || e.TitleChanged))
            {
                actions.Add((TM("cover_btn_write_cart", "Write to Cart"), "", () =>
                {
                    var ret = coverMgrReturnCallback;
                    coverMgrReturnCallback = null;
                    CloseModal();
                    _ = RunSafe(async () =>
                    {
                        bool ok = await ShowConfirmAsync(
                            TM("cover_btn_write_cart", "Write to Cart"),
                            LocalizedText.T("client", "desk_cover_inplace_confirm",
                                "Write these cover/title changes directly to the cartridge menu area? ROM data and saves will not be erased."),
                            destructive: true);
                        if (!ok) { ret?.Invoke(); return; }
                        var edits = session.BuildPendingCoverAndTitleCommitEntries();
                        if (!edits.Any(e => e.CoverChanged || e.TitleChanged)) { ret?.Invoke(); return; }
                        var ct = activeCts?.Token ?? CancellationToken.None;
                        try
                        {
                            await RunWithForegroundKeepAliveAsync(
                                TM("cover_btn_write_cart", "Write to Cart"),
                                async () =>
                                {
                                    BeginSessionOperation();
                                    await Task.Run(() => session.CommitCoversAndTitlesInPlace(edits, ct), ct);
                                },
                                initialPercent: 0);
                        }
                        finally
                        {
                            RenderQueue();
                            ret?.Invoke();
                        }
                    });
                }));
            }
        }
        return actions.ToArray();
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
            bool saved = await RequestFileSaveAndWaitAsync(fileName, "application/octet-stream", rom, fileName);
            if (!saved) throw new OperationCanceledException();
        }
    }

    private async Task BurnAsync()
    {
        await EnsureReadyForHardwareAsync();
        session.EnsureWritableGbaRom();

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

        var preflight = session.PrepareBurnPreflight();
        if (!preflight.CanProceed)
        {
            ShowNoticeModal(preflight.BlockedTitle, preflight.BlockedMessage);
            return;
        }
        bool? keepCurrentGbaGame = null;
        if (preflight.GbaConversionChoice is { } conv)
        {
            string convMsg = $"{conv.CurrentGameTitle}\n\n• {conv.KeepDetail}\n• {conv.DiscardDetail}\n\n{conv.SummaryNotice}";
            int choice = await ShowChoiceModalAsync(
                LocalizedText.T("client", "conversion_title", "Convert to Multicart"),
                [TM("conv_keep_btn", "Keep on-cart game"), TM("conv_discard_btn", "Discard old game")],
                0);
            bool keepChoice = choice == 0;
            bool confirmedChoice = await ShowConfirmAsync(
                LocalizedText.T("client", "conversion_title", "Convert to Multicart"),
                convMsg + "\n\n" + (keepChoice ? TM("conv_keep_btn", "Keep on-cart game") : TM("conv_discard_btn", "Discard old game")),
                destructive: true);
            if (!confirmedChoice) return;
            keepCurrentGbaGame = keepChoice;
            preflight = session.PrepareBurnPreflight(keepCurrentGbaGame);
            if (!preflight.CanProceed)
            {
                ShowNoticeModal(preflight.BlockedTitle, preflight.BlockedMessage);
                return;
            }
        }
        if (preflight.RequiresGbcEnglishMenuConfirm)
        {
            bool engOk = await ShowConfirmAsync(preflight.GbcEnglishConfirmTitle, preflight.GbcEnglishConfirmMessage, destructive: true);
            if (!engOk) return;
        }
        bool ok = await ShowConfirmAsync(preflight.ConfirmTitle, preflight.ConfirmMessage, destructive: true);
        if (!ok) return;

        bool skipRescanFor10V = session.ShouldSkipAutoRescanAfterBurn;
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
                    await Task.Run(() => session.Burn(ct, keepCurrentGbaGame), ct);
                }
                catch
                {
                    if (!session.IsMtpSession) session.InvalidateAfterFailedWrite();
                    throw;
                }

                try
                {
                    await TrySyncHapticAfterBurnAsync(ct);
                }
                catch (Exception ex)
                {
                    if (session.BuildDelayedPowerOffBurnNotice() is { } syncFailDelayed)
                    {
                        AddLog(syncFailDelayed);
                        throw new InvalidOperationException($"{ex.Message}\n\n{syncFailDelayed}", ex);
                    }
                    throw;
                }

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
                        if (!session.HasCartResponse)
                            throw new IOException(TM("analyze_no_nor_id", "No valid NOR ID or cartridge response."));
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

        string? delayedMsg = session.BuildDelayedPowerOffBurnNotice();
        string delayedHoldNotice = string.IsNullOrWhiteSpace(delayedMsg) ? "" : "\n\n" + delayedMsg;

        string speedNotice = string.IsNullOrWhiteSpace(speedSummary) ? "" : "\n\n" + speedSummary;
        if (!string.IsNullOrWhiteSpace(speedSummary)) session.Log(speedSummary);

        if (skipRescanFor10V)
        {
            session.CompleteBurnPostStateForSkippedRescan();
            InvalidateWorkspaceMutation();
            UpdateCartInfoText();
            RenderQueue();
            RefreshSaveGameList();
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
        var bundle = session.ActiveCartridge;
        if (bundle?.Nor.IsReadOnly == true || session.IsOfficialGba || session.IsOfficialGbc)
        {
            ShowNoticeModal(TM("maint_title", "Cartridge Maintenance"),
                TM("maint_readonly_blocked", "Read-only official cartridges do not support NOR maintenance."));
            return;
        }
        ShowModal(TM("maint_title", "Cartridge Maintenance"), body =>
        {
            void AddSectionLabel(string text)
            {
                body.Children.Add(new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Opacity = 0.68,
                    Margin = new Thickness(2, 6, 2, 0),
                });
            }

            AddSectionLabel(TM("maint_section_diag", "Diagnostics"));
            if (session.IsSuperChisSession)
            {
                var btnExpFw = new AvButton
                {
                    Content = LocalizedText.T("client", "superchis_menu_export_fw", "Export SuperFW firmware…"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(12, 10),
                    IsEnabled = session.HasVerifiedSuperChisHardware && session.Scan?.SuperChisFirmware is not null,
                };
                btnExpFw.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(ExportSuperChisFirmwareAsync, showProgress: true);
                };
                body.Children.Add(btnExpFw);

                var btnSdram = new AvButton
                {
                    Content = LocalizedText.T("client", "superchis_menu_sdram_test", "SuperChis SDRAM self-test (32 MiB)…"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(12, 10),
                    IsEnabled = session.HasVerifiedSuperChisHardware,
                };
                btnSdram.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(RunSuperChisSdramTestAsync, showProgress: true);
                };
                body.Children.Add(btnSdram);
            }
            var btnMagic = new AvButton
            {
                Content = TM("maint_detect_magic", "Detect Magic support"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 10),
                IsEnabled = session.CanDetectMagicSupport(out string magicBlocked),
            };
            btnMagic.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    await EnsureReadyForHardwareAsync();
                    var ct = activeCts?.Token ?? CancellationToken.None;
                    BeginSessionOperation();
                    var report = await Task.Run(() => session.DetectMagicSupport(ct), ct);
                    RefreshProfiles();
                    UpdateCartInfoText();
                    ShowNoticeModal(TM("maint_detect_magic", "Detect Magic support"), report.Summary);
                }, showProgress: true);
            };
            body.Children.Add(btnMagic);

            var btnFrag = new AvButton
            {
                Content = TM("maint_fragment_test", "Fragmented save test (read-only)"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 10),
                IsEnabled = session.CanRunFragmentedSaveSlotTest(out _),
            };
            btnFrag.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    await EnsureReadyForHardwareAsync();
                    var ct = activeCts?.Token ?? CancellationToken.None;
                    BeginSessionOperation();
                    var report = await Task.Run(() => session.RunFragmentedSaveSlotTest(ct), ct);
                    ShowModal(TM("maint_fragment_test", "Fragmented save test (read-only)"), b =>
                    {
                        b.Children.Add(new TextBox
                        {
                            Text = report.Summary + "\n\n" + string.Join("\n", report.Lines),
                            IsReadOnly = true,
                            AcceptsReturn = true,
                            FontFamily = new FontFamily("monospace"),
                            FontSize = 11,
                            MinHeight = 200,
                            MaxHeight = 380,
                            TextWrapping = TextWrapping.Wrap,
                        });
                    }, (TM("btn_close", "Close"), "primary", CloseModal));
                }, showProgress: true);
            };
            body.Children.Add(btnFrag);

            AddSectionLabel(TM("maint_section_repair", "Menu Repair & Conversion"));
            var primaryRepair = session.ResolvePrimaryRepairAction(out _);
            var btnRepair = new AvButton
            {
                Content = TM("maint_repair_menu", "Repair / recover menu"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 10),
                IsEnabled = primaryRepair != RepairActionKind.None,
            };
            btnRepair.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    await EnsureReadyForHardwareAsync();
                    var kind = session.ResolvePrimaryRepairAction(out string noneReason);
                    if (kind == RepairActionKind.None) throw new InvalidOperationException(noneReason);
                    var ct = activeCts?.Token ?? CancellationToken.None;
                    if (kind == RepairActionKind.Chm1LayoutConvert)
                    {
                        await RunChm1ConversionAndroidAsync(ct);
                        return;
                    }
                    if (kind == RepairActionKind.RebuildBeggarMaxMenu)
                    {
                        await RunRebuildBeggarMaxAndroidAsync(ct);
                        return;
                    }
                    var plan = session.PlanRepair(kind);
                    if (!plan.Allowed) throw new InvalidOperationException(plan.BlockedReason);
                    if (!await ShowConfirmAsync(plan.Title, plan.Message, destructive: plan.IsDestructive)) return;
                    try
                    {
                        await RunWithForegroundKeepAliveAsync(plan.Title, async () =>
                        {
                            BeginSessionOperation();
                            await Task.Run(() => session.ExecuteRepair(kind, ct), ct);
                        });
                    }
                    catch
                    {
                        session.InvalidateAfterFailedWrite();
                        InvalidateWorkspaceMutation();
                        UpdateCartInfoText();
                        RenderQueue();
                        RefreshSaveGameList();
                        throw;
                    }
                    InvalidateWorkspaceMutation();
                    UpdateCartInfoText();
                    RenderQueue();
                    RefreshSaveGameList();
                    AddLog(TM("maint_repair_done", "Menu repair / recovery complete."));
                }, showProgress: true);
            };
            body.Children.Add(btnRepair);

            var btnChm1 = new AvButton
            {
                Content = TM("maint_chm1_convert", "CHM1 01G/02G layout conversion"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 10),
                IsEnabled = session.CanManageChm1(),
            };
            btnChm1.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    await EnsureReadyForHardwareAsync();
                    await RunChm1ConversionAndroidAsync(activeCts?.Token ?? CancellationToken.None);
                }, showProgress: true);
            };
            body.Children.Add(btnChm1);

            var btnMax = new AvButton
            {
                Content = TM("maint_rebuild_max", "Rebuild MAX / MBCX menu"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(12, 10),
                IsEnabled = session.CanRebuildBeggarMaxMenu(out _),
            };
            btnMax.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    await EnsureReadyForHardwareAsync();
                    await RunRebuildBeggarMaxAndroidAsync(activeCts?.Token ?? CancellationToken.None);
                }, showProgress: true);
            };
            body.Children.Add(btnMax);

            AddSectionLabel(TM("maint_section_lowlevel", "Low-level NOR Maintenance"));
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
                bool allowed = session.CanMaintain(task, out string blockedReason);
                var btn = new AvButton
                {
                    Content = label,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(12, 10),
                    IsEnabled = allowed,
                };
                if (!string.IsNullOrEmpty(style)) btn.Classes.Add(style);
                btn.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(async () =>
                    {
                        await EnsureReadyForHardwareAsync();
                        var plan = session.PlanMaintenance(task);
                        if (!plan.Allowed)
                            throw new InvalidOperationException(plan.BlockedReason);
                        bool ok = await ShowConfirmAsync(
                            plan.PrimaryTitle,
                            plan.PrimaryMessage,
                            destructive: plan.IsDestructive);
                        if (!ok) return;
                        if (plan.RequiresFinalConfirm)
                        {
                            bool finalOk = await ShowConfirmAsync(
                                plan.FinalTitle!,
                                plan.FinalMessage!,
                                destructive: true);
                            if (!finalOk) return;
                        }
                        var ct = activeCts?.Token ?? CancellationToken.None;
                        try
                        {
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
                        }
                        catch
                        {
                            session.InvalidateAfterFailedWrite();
                            InvalidateWorkspaceMutation();
                            UpdateCartInfoText();
                            RenderQueue();
                            RefreshSaveGameList();
                            throw;
                        }
                        if (session.BuildPostOperationSpeedSummaryLog() is { } maintSpeed)
                            session.Log(maintSpeed);
                        InvalidateWorkspaceMutation();
                        UpdateCartInfoText();
                        RenderQueue();
                        RefreshSaveGameList();
                        AddLog(TMf("maint_done", "Maintenance complete: {0}", label));
                    }, showProgress: true);
                };
                body.Children.Add(btn);
                if (!allowed && !string.IsNullOrWhiteSpace(blockedReason))
                    body.Children.Add(new TextBlock { Text = blockedReason, FontSize = 11, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, -6, 4, 2) });
            }
        }, (TM("btn_close", "Close"), "", CloseModal));
    }

    private async Task ExportSuperChisFirmwareAsync()
    {
        await EnsureReadyForHardwareAsync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        BeginSessionOperation();
        var data = await Task.Run(() => session.ExportSuperChisFirmware(ct), ct);
        RequestFileSave("superfw.fw", "application/octet-stream", data, "SuperFW");
    }

    private async Task RunSuperChisSdramTestAsync()
    {
        await EnsureReadyForHardwareAsync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        SuperChisSdramTestReport? report = null;
        await RunWithForegroundKeepAliveAsync(
            LocalizedText.T("client", "superchis_sdram_title", "SuperChis SDRAM Self-Test"),
            async () =>
            {
                BeginSessionOperation();
                report = await Task.Run(() => session.RunSuperChisSdramDiagnostic(ct), ct);
            },
            initialPercent: 0);
        if (report is null) return;
        ShowNoticeModal(
            LocalizedText.T("client", "superchis_sdram_title", "SuperChis SDRAM Self-Test"),
            (report.Passed ? "✓ PASS\n\n" : "✗ FAIL\n\n") + string.Join("\n", report.Details));
    }

    private async Task RunChm1ConversionAndroidAsync(CancellationToken ct)
    {
        BeginSessionOperation();
        var prepared = await Task.Run(() => session.PrepareChm1Conversion(ct), ct);
        if (!await ShowConfirmAsync(prepared.ConfirmTitle, prepared.ConfirmMessage, destructive: true)) return;
        try
        {
            await RunWithForegroundKeepAliveAsync(prepared.ConfirmTitle, async () =>
            {
                BeginSessionOperation();
                await Task.Run(() => session.ExecuteChm1Conversion(prepared, ct), ct);
            });
        }
        catch
        {
            session.InvalidateAfterFailedWrite();
            InvalidateWorkspaceMutation();
            UpdateCartInfoText();
            RenderQueue();
            RefreshSaveGameList();
            throw;
        }
        InvalidateWorkspaceMutation();
        UpdateCartInfoText();
        RenderQueue();
        RefreshSaveGameList();
        AddLog(TM("maint_repair_done", "Menu repair / recovery complete."));
    }

    private async Task RunRebuildBeggarMaxAndroidAsync(CancellationToken ct)
    {
        var plan = session.PlanRepair(RepairActionKind.RebuildBeggarMaxMenu);
        if (!plan.Allowed) throw new InvalidOperationException(plan.BlockedReason);
        bool clearConfig;
        if (plan.SupportsChoiceClearVsKeep)
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            ShowModalWithCancel(plan.Title,
                b => b.Children.Add(new TextBlock { Text = plan.Message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20 }),
                () => tcs.TrySetResult(0),
                (TM("btn_cancel", "Cancel"), "", () => { CloseModal(); tcs.TrySetResult(0); }),
                (plan.ClearChoiceLabel ?? TM("maint_max_clear_empty", "Clear & empty menu"), "danger", () => { CloseModal(); tcs.TrySetResult(2); }),
                (plan.KeepChoiceLabel ?? TM("maint_max_keep_rebuild", "Keep & rebuild index"), "primary", () => { CloseModal(); tcs.TrySetResult(1); }));
            int choice = await tcs.Task;
            if (choice is not (1 or 2)) return;
            clearConfig = choice == 2;
        }
        else
        {
            if (!await ShowConfirmAsync(plan.Title, plan.Message, destructive: true)) return;
            clearConfig = true;
        }
        try
        {
            await RunWithForegroundKeepAliveAsync(plan.Title, async () =>
            {
                BeginSessionOperation();
                await Task.Run(() => session.ExecuteRepair(RepairActionKind.RebuildBeggarMaxMenu, ct, clearConfig), ct);
            });
        }
        catch
        {
            session.InvalidateAfterFailedWrite();
            InvalidateWorkspaceMutation();
            UpdateCartInfoText();
            RenderQueue();
            RefreshSaveGameList();
            throw;
        }
        InvalidateWorkspaceMutation();
        UpdateCartInfoText();
        RenderQueue();
        RefreshSaveGameList();
        AddLog(TM("maint_repair_done", "Menu repair / recovery complete."));
    }

    private static string SanitizeFileName(string raw)
    {
        string name = string.IsNullOrWhiteSpace(raw) ? "rom" : raw.Trim();
        foreach (char bad in Path.GetInvalidFileNameChars())
            name = name.Replace(bad, '_');
        return name;
    }
}
