using Android.Hardware.Usb;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Usb;

/// <summary>
/// Android 原生 USB Host PTP/MTP 管理器：直连 WaterLink Chimera (CAFE:4020)，注册到 MtpDeviceDiscovery。
/// </summary>
internal static class AndroidUsbMtpManager
{
    public const int ChimeraVendorId = 0xCAFE;
    public const int ChimeraProductId = 0x4020;

    private static UsbManager? usbManager;
    private static readonly Dictionary<string, UsbDevice> MtpDeviceMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    public static void Initialize(UsbManager? manager)
    {
        usbManager = manager;
        MtpDeviceDiscovery.CustomEnumerator = EnumerateMtpDevices;
        MtpDeviceDiscovery.CustomOpener = OpenMtpClient;
        RefreshMtpDevices();
    }

    public static bool IsChimeraMtpDevice(UsbDevice device)
    {
        if (device.VendorId == ChimeraVendorId && device.ProductId == ChimeraProductId)
            return true;
        for (int i = 0; i < device.InterfaceCount; i++)
        {
            var iface = device.GetInterface(i);
            if (iface.InterfaceClass == UsbClass.StillImage && (int)iface.InterfaceSubclass == 1)
            {
                string product = "";
                try { product = (device.ProductName ?? "").Trim(); } catch { }
                string mfg = "";
                try { mfg = (device.ManufacturerName ?? "").Trim(); } catch { }
                if (MtpDeviceDiscovery.Matches(new MtpDeviceInfo("", product, mfg, product, null)))
                    return true;
            }
        }
        return false;
    }

    public static IReadOnlyList<UsbDevice> RefreshMtpDevices()
    {
        var result = new List<UsbDevice>();
        if (usbManager?.DeviceList is not { } list) return result;
        lock (Sync)
        {
            MtpDeviceMap.Clear();
            foreach (var device in list.Values)
            {
                if (device is null || !IsChimeraMtpDevice(device)) continue;
                string key = BuildDeviceKey(device);
                MtpDeviceMap[key] = device;
                result.Add(device);
            }
        }
        return result;
    }

    public static UsbDevice? FindMtpDevice(string deviceKey)
    {
        lock (Sync)
        {
            if (MtpDeviceMap.TryGetValue(deviceKey, out var device)) return device;
        }
        RefreshMtpDevices();
        lock (Sync)
        {
            return MtpDeviceMap.TryGetValue(deviceKey, out var device) ? device : null;
        }
    }

    public static string BuildDeviceKey(UsbDevice device)
    {
        string vid = device.VendorId.ToString("X4");
        string pid = device.ProductId.ToString("X4");
        string serial = device.DeviceId.ToString();
        if (usbManager?.HasPermission(device) == true)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(device.SerialNumber))
                    serial = device.SerialNumber!;
            }
            catch { }
        }
        return $"USB\\VID_{vid}&PID_{pid}\\{serial}";
    }

    private static IReadOnlyList<MtpDeviceInfo> EnumerateMtpDevices()
    {
        var devices = RefreshMtpDevices();
        var list = new List<MtpDeviceInfo>(devices.Count);
        foreach (var device in devices)
        {
            string key = BuildDeviceKey(device);
            string product = "";
            string mfg = "Chis";
            try { product = (device.ProductName ?? "").Trim(); } catch { }
            try
            {
                string rawMfg = (device.ManufacturerName ?? "").Trim();
                if (rawMfg.Length > 0) mfg = rawMfg;
            }
            catch { }
            string friendly = product.Length > 0 ? product : "WaterLink Chimera";
            list.Add(new MtpDeviceInfo(key, friendly, mfg, friendly, null));
        }
        return list;
    }

    private static IMtpCartridgeClient OpenMtpClient(string deviceKey)
    {
        if (usbManager is null)
            throw new InvalidOperationException(LocalizedText.T("mobile", "usb_mgr_not_init", "USB manager is not initialized."));

        UsbDevice? device = FindMtpDevice(deviceKey);
        if (device is null)
            throw new IOException(LocalizedText.Tf("mobile", "usb_device_missing", "Connected USB programmer not found: {0}", deviceKey));
        if (!usbManager.HasPermission(device))
            throw new UnauthorizedAccessException(LocalizedText.Tf("mobile", "usb_no_perm_port", "USB permission not granted for {0}", deviceKey));

        var connection = usbManager.OpenDevice(device)
            ?? throw new IOException(LocalizedText.Tf("mobile", "usb_open_failed", "Could not open USB device: {0}", deviceKey));

        UsbInterface? mtpInterface = null;
        UsbEndpoint? epIn = null;
        UsbEndpoint? epOut = null;
        for (int i = 0; i < device.InterfaceCount; i++)
        {
            var iface = device.GetInterface(i);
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
            {
                if (iface.InterfaceClass == UsbClass.StillImage || mtpInterface is null)
                {
                    mtpInterface = iface;
                    epIn = candidateIn;
                    epOut = candidateOut;
                    if (iface.InterfaceClass == UsbClass.StillImage) break;
                }
            }
        }

        if (mtpInterface is null || epIn is null || epOut is null)
        {
            connection.Close();
            throw new IOException(LocalizedText.Tf("mobile", "usb_no_bulk_ep", "No compatible USB bulk serial endpoints found on {0}", deviceKey));
        }

        if (!connection.ClaimInterface(mtpInterface, true))
        {
            connection.Close();
            throw new IOException(LocalizedText.Tf("mobile", "usb_claim_failed", "Could not claim USB data interface on {0}", deviceKey));
        }

        string product = "";
        try { product = (device.ProductName ?? "").Trim(); } catch { }
        var pipe = new AndroidUsbBulkPipe(connection, mtpInterface, epIn, epOut);
        return new UsbBulkMtpClient(pipe, deviceKey, product.Length > 0 ? product : "WaterLink Chimera");
    }

    private sealed class AndroidUsbBulkPipe(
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
