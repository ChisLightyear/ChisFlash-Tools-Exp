using System.IO.Ports;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

public sealed record ProgrammerPort(string PortName, string DeviceId, string ProductName, string SystemName)
{
    internal ProgrammerModule? Module { get; init; }
    internal string? FirmwareBadge { get; init; }
    internal ProgrammerRuntimeInfo? RuntimeInfo { get; init; }
    public string? ProgrammerName => Module?.DisplayName(DeviceId);
    public DateTime? UsbLastArrival { get; init; }
}

public static partial class ProgrammerPorts
{
    public static Func<IEnumerable<ProgrammerPort>>? CustomEnumerator { get; set; }

    // 只枚举系统信息。需要主动握手的设备由上位机在用户刷新时识别。
    public static IEnumerable<ProgrammerPort> EnumerateMetadata()
    {
        if (CustomEnumerator is { } custom)
            return custom();
        if (OperatingSystem.IsWindows())
            return EnumerateWindows();

        var ports = SerialLinkFactory.GetPortNames();
        if (OperatingSystem.IsMacOS()) return EnumerateMac(ports);
        return ports.Select(name => OperatingSystem.IsLinux() ? ReadLinuxPort(name, "/sys/class/tty")
            : new ProgrammerPort(name, "", "", name));
    }

    internal static ProgrammerPort ReadLinuxPort(string portName, string ttyDirectory)
    {
        var unknown = new ProgrammerPort(portName, "", "", portName);
        try
        {
            // ttyACM 和 ttyUSB 的父目录层数不同。沿实际设备路径找到最近的 USB 接口和设备。
            var tty = new DirectoryInfo(Path.Combine(ttyDirectory, Path.GetFileName(portName)));
            var target = tty.ResolveLinkTarget(returnFinalTarget: true) as DirectoryInfo;
            string? usbInterface = null;
            for (var current = target?.Parent; current is not null; current = current.Parent)
            {
                usbInterface ??= ReadAttribute(current, "bInterfaceNumber");
                string? vendor = ReadAttribute(current, "idVendor");
                if (vendor is null) continue;
                string? product = ReadAttribute(current, "idProduct");
                if (vendor.Length != 4 || product?.Length != 4 ||
                    !vendor.All(Uri.IsHexDigit) || !product.All(Uri.IsHexDigit))
                    return unknown;

                // 复用现有 USB 匹配规则，复合设备只匹配实际报告的接口号。
                string id = $@"USB\VID_{vendor}&PID_{product}";
                if (usbInterface is { Length: 2 } && usbInterface.All(Uri.IsHexDigit))
                    id += $"&MI_{usbInterface}";
                id = id.ToUpperInvariant() + "\\" + (ReadAttribute(current, "serial") ?? current.Name);
                string name = ReadAttribute(current, "product") ?? "";
                return new ProgrammerPort(portName, id, name, portName)
                {
                    Module = ProgrammerModules.Resolve(id, name),
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 拔线或无权读取属性时，仍允许用户看到系统枚举出的端口。
        }
        return unknown;
    }

    private static string? ReadAttribute(DirectoryInfo directory, string attribute)
    {
        string path = Path.Combine(directory.FullName, attribute);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }
}
