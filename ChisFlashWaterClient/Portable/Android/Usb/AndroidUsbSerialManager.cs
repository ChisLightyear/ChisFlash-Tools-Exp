using System.Collections.Concurrent;
using System.Threading;
using Android.App;
using Android.Content;
using Android.Hardware.Usb;
using Android.OS;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Usb;

internal sealed record AndroidUsbPortEntry(
    string PortKey,
    string DeviceId,
    string ProductName,
    ProgrammerModule? Module,
    bool HasPermission,
    UsbDevice Device);

/// <summary>
/// 管理 Android USB Host 烧录器枚举、权限请求与插拔监听，并注册到 ChisFlash.Devices 工厂。
/// </summary>
internal static class AndroidUsbSerialManager
{
    public const string ActionUsbPermission = "com.chislightyear.chisflash.water.USB_PERMISSION";

    private static Context? appContext;
    private static UsbManager? usbManager;
    private static readonly Dictionary<string, UsbDevice> DeviceMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> PendingPermissions = new(StringComparer.OrdinalIgnoreCase);
    private static int nextPermissionRequestCode = 1000;
    private static UsbEventReceiver? receiver;

    public static event Action? DevicesChanged;

    public static void Initialize(Context context)
    {
        appContext = context.ApplicationContext ?? context;
        usbManager = (UsbManager?)appContext.GetSystemService(Context.UsbService);

        ProgrammerPorts.CustomEnumerator = EnumerateProgrammerPorts;
        AndroidUsbCh347Manager.Initialize(usbManager);
        AndroidUsbMtpManager.Initialize(usbManager);
        SerialLinkFactory.GetPortNamesOverride = () =>
        {
            lock (Sync) return DeviceMap.Keys.ToArray();
        };
        SerialLinkFactory.Create = CreateLink;

        if (receiver is null)
        {
            receiver = new UsbEventReceiver();
            var filter = new IntentFilter();
            filter.AddAction(ActionUsbPermission);
            filter.AddAction(UsbManager.ActionUsbDeviceAttached);
            filter.AddAction(UsbManager.ActionUsbDeviceDetached);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                appContext.RegisterReceiver(receiver, filter, ReceiverFlags.NotExported);
            else
                appContext.RegisterReceiver(receiver, filter);
        }

        RefreshDevices();
    }

    public static IReadOnlyList<AndroidUsbPortEntry> RefreshDevices()
    {
        var result = new List<AndroidUsbPortEntry>();
        if (usbManager?.DeviceList is not { } list) return result;

        lock (Sync)
        {
            DeviceMap.Clear();
            foreach (var device in list.Values)
            {
                if (device is null) continue;
                if (AndroidUsbCh347Manager.IsCh347Device(device)) continue;
                string vid = device.VendorId.ToString("X4");
                string pid = device.ProductId.ToString("X4");
                bool hasPermission = usbManager.HasPermission(device);
                string? rawSerial = null;
                if (hasPermission)
                {
                    try { rawSerial = device.SerialNumber; }
                    catch (Java.Lang.SecurityException) { rawSerial = null; }
                    catch { rawSerial = null; }
                }
                string serial = !string.IsNullOrWhiteSpace(rawSerial)
                    ? rawSerial
                    : device.DeviceName ?? $"{vid}-{pid}";
                string product = "";
                try { product = (device.ProductName ?? "").Trim(); }
                catch { product = ""; }

                // 按 USB\VID_XXXX&PID_YYYY(&MI_ZZ)\SERIAL 构造与桌面端完全一致的识别串
                string id = $"USB\\VID_{vid}&PID_{pid}\\{serial}";
                ProgrammerModule? module = ProgrammerModules.Resolve(id, product);
                if (module is null)
                {
                    for (int i = 0; i < device.InterfaceCount; i++)
                    {
                        var iface = device.GetInterface(i);
                        string miId = $"USB\\VID_{vid}&PID_{pid}&MI_{iface.Id:X2}\\{serial}";
                        module = ProgrammerModules.Resolve(miId, product);
                        if (module is not null) { id = miId; break; }
                    }
                }
                if (module is null)
                {
                    bool isCh340 = device.VendorId == 0x1A86 && device.ProductId == 0x7523;
                    bool hasComm = false;
                    for (int i = 0; i < device.InterfaceCount; i++)
                    {
                        if (device.GetInterface(i).InterfaceClass == UsbClass.Comm) { hasComm = true; break; }
                    }
                    if (!isCh340 && !hasComm) continue;
                }

                string portKey = $"USB:{device.DeviceId}";
                DeviceMap[portKey] = device;
                result.Add(new AndroidUsbPortEntry(
                    portKey,
                    id,
                    product.Length > 0 ? product : module?.DisplayName(id) ?? LocalizedText.T("mobile", "usb_generic_serial", "USB serial device (select model)"),
                    module,
                    hasPermission,
                    device));
            }
        }
        return result;
    }

    public static bool HasPermission(UsbDevice device) => usbManager?.HasPermission(device) == true;

    public static async Task<bool> RequestPermissionAsync(UsbDevice device)
    {
        if (usbManager is null || appContext is null) return false;
        if (usbManager.HasPermission(device)) return true;

        string key = device.DeviceName ?? $"{device.VendorId:X4}:{device.ProductId:X4}";
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (PendingPermissions.TryGetValue(key, out var previous))
            previous.TrySetCanceled();
        PendingPermissions[key] = tcs;

        var flags = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent
            : PendingIntentFlags.UpdateCurrent;
        var intent = new Intent(ActionUsbPermission);
        intent.SetPackage(appContext.PackageName);
        int reqCode = Interlocked.Increment(ref nextPermissionRequestCode);
        var pendingIntent = PendingIntent.GetBroadcast(appContext, reqCode, intent, flags);
        usbManager.RequestPermission(device, pendingIntent);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var reg = cts.Token.Register(() =>
        {
            PendingPermissions.TryRemove(new KeyValuePair<string, TaskCompletionSource<bool>>(key, tcs));
            tcs.TrySetResult(false);
        });
        try
        {
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (System.OperationCanceledException)
        {
            return false;
        }
        finally
        {
            PendingPermissions.TryRemove(new KeyValuePair<string, TaskCompletionSource<bool>>(key, tcs));
        }
    }

    private static IEnumerable<ProgrammerPort> EnumerateProgrammerPorts()
    {
        foreach (var entry in RefreshDevices())
        {
            yield return new ProgrammerPort(entry.PortKey, entry.DeviceId, entry.ProductName, entry.Device.DeviceName ?? entry.PortKey)
            {
                Module = entry.Module,
            };
        }
    }

    private static ISerialLink CreateLink(string portName)
    {
        if (usbManager is null) throw new InvalidOperationException(LocalizedText.T("mobile", "usb_mgr_not_init", "USB manager is not initialized."));
        lock (Sync)
        {
            if (!DeviceMap.TryGetValue(portName, out var device))
                throw new IOException(LocalizedText.Tf("mobile", "usb_device_missing", "Connected USB programmer not found: {0}", portName));
            return new AndroidUsbSerialLink(portName, usbManager, device);
        }
    }

    private sealed class UsbEventReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action is null) return;
            if (intent.Action == ActionUsbPermission)
            {
                bool granted = intent.GetBooleanExtra(UsbManager.ExtraPermissionGranted, false);
                UsbDevice? target = OperatingSystem.IsAndroidVersionAtLeast(33)
                    ? (UsbDevice?)intent.GetParcelableExtra(UsbManager.ExtraDevice, Java.Lang.Class.FromType(typeof(UsbDevice)))
                    : (UsbDevice?)intent.GetParcelableExtra(UsbManager.ExtraDevice);
                if (target?.DeviceName is { } devName && PendingPermissions.TryRemove(devName, out var exact))
                {
                    exact.TrySetResult(granted);
                }
                else if (PendingPermissions.Count == 1)
                {
                    var onlyKey = PendingPermissions.Keys.FirstOrDefault();
                    if (onlyKey is not null && PendingPermissions.TryRemove(onlyKey, out var fallback))
                        fallback.TrySetResult(granted);
                }
                DevicesChanged?.Invoke();
            }
            else if (intent.Action is UsbManager.ActionUsbDeviceAttached or UsbManager.ActionUsbDeviceDetached)
            {
                if (intent.Action == UsbManager.ActionUsbDeviceDetached)
                {
                    UsbDevice? detached = OperatingSystem.IsAndroidVersionAtLeast(33)
                        ? (UsbDevice?)intent.GetParcelableExtra(UsbManager.ExtraDevice, Java.Lang.Class.FromType(typeof(UsbDevice)))
                        : (UsbDevice?)intent.GetParcelableExtra(UsbManager.ExtraDevice);
                    if (detached?.DeviceName is { } devName && PendingPermissions.TryRemove(devName, out var tcs))
                        tcs.TrySetResult(false);
                }
                RefreshDevices();
                AndroidUsbCh347Manager.RefreshDevices();
                AndroidUsbMtpManager.RefreshMtpDevices();
                DevicesChanged?.Invoke();
            }
        }
    }
}
