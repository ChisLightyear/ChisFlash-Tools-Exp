using Android.Hardware.Usb;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Usb;

/// <summary>
/// Android 原生 USB Host CH347 SPI 管理器：支持两种 Bacon 烧录器（ChisBread 主线 / 叫花培根）OTG 直连。
/// </summary>
internal static class AndroidUsbCh347Manager
{
    public const int WchVendorId = 0x1A86;

    private static UsbManager? usbManager;
    private static readonly Dictionary<string, UsbDevice> DeviceMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    public static void Initialize(UsbManager? manager)
    {
        usbManager = manager;
        Ch347DeviceDiscovery.CustomEnumerator = EnumerateDevices;
        Ch347DeviceDiscovery.CustomOpener = OpenSpiDevice;
        RefreshDevices();
    }

    public static bool IsCh347Device(UsbDevice device) =>
        device.VendorId == WchVendorId &&
        device.ProductId is 0x55DB or 0x55DC or 0x55DD or 0x55DE;

    public static IReadOnlyList<UsbDevice> RefreshDevices()
    {
        var result = new List<UsbDevice>();
        if (usbManager?.DeviceList is not { } list) return result;
        lock (Sync)
        {
            DeviceMap.Clear();
            foreach (var device in list.Values)
            {
                if (device is null || !IsCh347Device(device)) continue;
                string key = BuildLocator(device);
                DeviceMap[key] = device;
                result.Add(device);
            }
        }
        return result;
    }

    public static UsbDevice? FindDevice(string portOrLocator)
    {
        string locator = Ch347DeviceDiscovery.ExtractLocator(portOrLocator);
        lock (Sync)
        {
            if (DeviceMap.TryGetValue(locator, out var device)) return device;
        }
        RefreshDevices();
        lock (Sync)
        {
            return DeviceMap.TryGetValue(locator, out var device) ? device : null;
        }
    }

    public static string BuildLocator(UsbDevice device)
    {
        // 整个 USB 插入周期内保持定位符恒定（不依赖授权状态或可能重复的 SerialNumber）。
        string vid = device.VendorId.ToString("X4");
        string pid = device.ProductId.ToString("X4");
        return $"{vid}_{pid}_{device.DeviceId}";
    }

    private static string BuildDeviceIdString(UsbDevice device, string locator)
    {
        string vid = device.VendorId.ToString("X4");
        string pid = device.ProductId.ToString("X4");
        string suffix = locator;
        if (usbManager?.HasPermission(device) == true)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(device.SerialNumber))
                    suffix = $"{device.SerialNumber}_{device.DeviceId}";
            }
            catch { }
        }
        return $"USB\\VID_{vid}&PID_{pid}\\{suffix}";
    }

    private static IReadOnlyList<Ch347DeviceInfo> EnumerateDevices(Action<string>? log)
    {
        var devices = RefreshDevices();
        var list = new List<Ch347DeviceInfo>(devices.Count);
        foreach (var device in devices)
        {
            // CH347T Mode 3 (0x55DD) 为 JTAG/I2C 模式，不支持 SPI
            if (device.ProductId == 0x55DD)
            {
                log?.Invoke(LocalizedText.T("mobile", "ch347_jtag_unsupported",
                    "Detected CH347 in JTAG mode (Mode 3, PID 55DD), which does not support SPI. Switch it to Vendor SPI mode (Mode 1)."));
                continue;
            }
            string locator = BuildLocator(device);
            string product = "";
            try { product = (device.ProductName ?? "").Trim(); } catch { }
            bool isHid = device.ProductId == 0x55DC;
            byte chipMode = device.ProductId switch
            {
                0x55DB => 1,
                0x55DC => 2,
                0x55DE => 4,
                _ => 1,
            };
            list.Add(new Ch347DeviceInfo(
                Locator: locator,
                DeviceId: BuildDeviceIdString(device, locator),
                ProductName: product.Length > 0 ? product : "CH347 USB-SPI",
                ChipMode: chipMode,
                FuncType: 1,
                IsHid: isHid));
        }
        return list;
    }

    private static ICh347SpiDevice OpenSpiDevice(string locator)
    {
        if (usbManager is null)
            throw new InvalidOperationException(LocalizedText.T("mobile", "usb_mgr_not_init", "USB manager is not initialized."));

        UsbDevice? device = FindDevice(locator);
        if (device is null)
            throw new IOException(LocalizedText.Tf("mobile", "usb_device_missing", "Connected USB programmer not found: {0}", locator));
        if (!usbManager.HasPermission(device))
            throw new UnauthorizedAccessException(LocalizedText.Tf("mobile", "usb_no_perm_port", "USB permission not granted for {0}", locator));

        if (device.ProductId == 0x55DD)
            throw new NotSupportedException(LocalizedText.T("mobile", "ch347_jtag_unsupported",
                "Detected CH347 in JTAG mode (Mode 3, PID 55DD), which does not support SPI. Switch it to Vendor SPI mode (Mode 1)."));

        UsbInterface? spiInterface = null;
        UsbEndpoint? epIn = null;
        UsbEndpoint? epOut = null;
        bool hasHidOnly = false;
        int preferredIfNum = device.ProductId switch
        {
            0x55DB => 2, // CH347T Mode 1: IF0=UART, IF2=SPI/I2C
            0x55DE => 4, // CH347F: IF0=UART0, IF2=UART1, IF4=SPI/I2C/JTAG
            _ => -1,
        };
        var candidates = new List<(UsbInterface Iface, UsbEndpoint EpIn, UsbEndpoint EpOut)>();

        for (int i = 0; i < device.InterfaceCount; i++)
        {
            var iface = device.GetInterface(i);
            if (iface.InterfaceClass == UsbClass.Hid)
            {
                hasHidOnly = true;
                continue;
            }
            if (iface.InterfaceClass != UsbClass.VendorSpec) continue;

            UsbEndpoint? candidateIn = null;
            UsbEndpoint? candidateOut = null;
            for (int e = 0; e < iface.EndpointCount; e++)
            {
                var ep = iface.GetEndpoint(e);
                if (ep?.Type != UsbAddressing.XferBulk) continue;
                if (ep.Direction == UsbAddressing.In) candidateIn ??= ep;
                else if (ep.Direction == UsbAddressing.Out) candidateOut ??= ep;
            }
            if (candidateIn is not null && candidateOut is not null)
                candidates.Add((iface, candidateIn, candidateOut));
        }

        // 优先匹配标准 CH347 SPI Bulk 端点 (0x86 IN / 0x06 OUT)，其次按 PID 指定接口号，绝不盲选 IF0 UART。
        var picked = candidates.FirstOrDefault(c =>
                (byte)c.EpIn.Address == 0x86 && (byte)c.EpOut.Address == 0x06);
        if (picked.Iface is null && preferredIfNum >= 0)
            picked = candidates.FirstOrDefault(c => c.Iface.Id == preferredIfNum);
        if (picked.Iface is null && device.InterfaceCount == 1 && candidates.Count == 1)
            picked = candidates[0];

        if (picked.Iface is not null)
        {
            spiInterface = picked.Iface;
            epIn = picked.EpIn;
            epOut = picked.EpOut;
        }

        if (spiInterface is null || epIn is null || epOut is null)
        {
            if (hasHidOnly)
                throw new NotSupportedException(LocalizedText.T("mobile", "ch347_hid_unsupported",
                    "CH347 HID mode (Mode 2) is not yet supported on Android. Switch the CH347 to Vendor SPI mode (Mode 1)."));
            throw new IOException(LocalizedText.Tf("mobile", "usb_no_bulk_ep", "No compatible USB bulk serial endpoints found on {0}", locator));
        }

        var connection = usbManager.OpenDevice(device)
            ?? throw new IOException(LocalizedText.Tf("mobile", "usb_open_failed", "Could not open USB device: {0}", locator));

        if (!connection.ClaimInterface(spiInterface, true))
        {
            connection.Close();
            throw new IOException(LocalizedText.Tf("mobile", "usb_claim_failed", "Could not claim USB data interface on {0}", locator));
        }

        var pipe = new AndroidCh347BulkPipe(connection, spiInterface, epIn, epOut);
        return new Ch347UsbBulkSpiDevice(pipe, Ch347DeviceDiscovery.FormatPortName(locator));
    }

    private sealed class AndroidCh347BulkPipe(
        UsbDeviceConnection connection,
        UsbInterface usbInterface,
        UsbEndpoint epIn,
        UsbEndpoint epOut) : IUsbBulkPipe
    {
        private bool disposed;

        public int MaxPacketSizeIn => epIn.MaxPacketSize;
        public int MaxPacketSizeOut => epOut.MaxPacketSize;

        public int BulkRead(byte[] buffer, int offset, int count, int timeoutMs)
        {
            if (count == 0) return connection.BulkTransfer(epIn, [], 0, timeoutMs);
            return connection.BulkTransfer(epIn, buffer, offset, count, timeoutMs);
        }

        public int BulkWrite(byte[] buffer, int offset, int count, int timeoutMs)
        {
            if (count == 0) return connection.BulkTransfer(epOut, [], 0, timeoutMs);
            return connection.BulkTransfer(epOut, buffer, offset, count, timeoutMs);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { connection.ReleaseInterface(usbInterface); } catch { }
            try { connection.Close(); } catch { }
        }
    }
}
