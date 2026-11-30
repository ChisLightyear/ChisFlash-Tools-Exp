using System.Management;
using System.Runtime.InteropServices;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private static DateTime? ReadUsbLastArrival(ManagementObject device)
    {
        try
        {
            using ManagementBaseObject input = device.GetMethodParameters("GetDeviceProperties");
            input["devicePropertyKeys"] = new[] { "DEVPKEY_Device_LastArrivalDate" };
            using ManagementBaseObject output = device.InvokeMethod("GetDeviceProperties", input, null);
            if (Convert.ToUInt32(output["ReturnValue"]) != 0 ||
                output["deviceProperties"] is not ManagementBaseObject[] { Length: 1 } properties)
                return null;

            using ManagementBaseObject property = properties[0];
            return property["Data"] switch
            {
                DateTime time => time,
                string time => ManagementDateTimeConverter.ToDateTime(time),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is ManagementException or COMException or ArgumentException)
        {
            return null;
        }
    }

    private static string ReadUsbProductName(ManagementObject device, string pnpDeviceId)
    {
        var identity = ReadUsbDeviceProperties(device);
        return ResolveUsbProductName(pnpDeviceId, identity.ProductName, identity.ParentId, ReadParentUsbDeviceProperties);
    }

    private static string ResolveUsbProductName(string pnpDeviceId, string? productName, string? parentId,
        Func<string, (string? ProductName, string? ParentId)> readParent)
    {
        string result = productName ?? string.Empty;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pnpDeviceId };
        for (int depth = 0; depth < 3 &&
            ProgrammerModules.HasMatchingUsbProductParent(pnpDeviceId, parentId) && visited.Add(parentId!); depth++)
        {
            var identity = readParent(parentId!);
            if (!string.IsNullOrWhiteSpace(identity.ProductName))
                result = identity.ProductName;
            parentId = identity.ParentId;
        }
        return result;
    }

    private static (string? ProductName, string? ParentId) ReadUsbDeviceProperties(ManagementObject device)
    {
        try
        {
            using ManagementBaseObject input = device.GetMethodParameters("GetDeviceProperties");
            input["devicePropertyKeys"] = new[] { "DEVPKEY_Device_BusReportedDeviceDesc", "DEVPKEY_Device_Parent" };
            using ManagementBaseObject output = device.InvokeMethod("GetDeviceProperties", input, null);
            if (Convert.ToUInt32(output["ReturnValue"]) != 0 ||
                output["deviceProperties"] is not ManagementBaseObject[] properties)
                return default;

            string? productName = null;
            string? parentId = null;
            foreach (ManagementBaseObject property in properties)
            {
                using (property)
                {
                    string? key = property["KeyName"]?.ToString();
                    if (key == "DEVPKEY_Device_BusReportedDeviceDesc")
                        productName = property["Data"] as string;
                    else if (key == "DEVPKEY_Device_Parent")
                        parentId = property["Data"] as string;
                }
            }
            return (productName, parentId);
        }
        catch
        {
            return default;
        }
    }

    private static (string? ProductName, string? ParentId) ReadParentUsbDeviceProperties(string pnpDeviceId)
    {
        try
        {
            string escapedId = pnpDeviceId.Replace("\\", "\\\\").Replace("'", "\\'");
            using var searcher = new ManagementObjectSearcher($"SELECT * FROM Win32_PnPEntity WHERE PNPDeviceID = '{escapedId}'");
            using ManagementObjectCollection devices = searcher.Get();
            foreach (ManagementObject device in devices)
            {
                using (device)
                    return ReadUsbDeviceProperties(device);
            }
        }
        catch
        {
        }
        return default;
    }
}
