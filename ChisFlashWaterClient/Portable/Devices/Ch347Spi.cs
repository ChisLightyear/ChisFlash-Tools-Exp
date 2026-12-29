using System.Runtime.InteropServices;

namespace ChisFlashWaterClient;

internal readonly record struct Ch347SpiSettings(
    byte Mode,
    byte ClockDivisor,
    bool MsbFirst = true,
    bool AutoDeassertCs1 = false,
    byte DefaultOutData = 0xFF);

internal enum Ch347ChipSelectMode
{
    None,
    Cs1,
    Cs2,
    Cs1AndCs2,
}

internal sealed record Ch347DeviceInfo(
    string Locator,
    string DeviceId,
    string ProductName,
    byte ChipMode,
    byte FuncType,
    bool IsHid);

internal interface ICh347SpiDevice : IDisposable
{
    string DeviceKey { get; }
    void Configure(Ch347SpiSettings settings);
    void Transfer(Ch347ChipSelectMode chipSelect, ReadOnlySpan<byte> tx, Span<byte> rx);
}

/// <summary>
/// 统一 CH347 USB-SPI 设备发现与打开入口（Windows 官方 DLL / Android USB Bulk / 离线伪设备）。
/// </summary>
internal static class Ch347DeviceDiscovery
{
    internal const string PortPrefix = "CH347::";

    internal static Func<Action<string>?, IReadOnlyList<Ch347DeviceInfo>>? TestEnumerator { get; set; }
    internal static Func<string, ICh347SpiDevice>? TestOpener { get; set; }
    internal static Func<Action<string>?, IReadOnlyList<Ch347DeviceInfo>>? CustomEnumerator { get; set; }
    internal static Func<string, ICh347SpiDevice>? CustomOpener { get; set; }

    internal static bool IsCh347Port(string? portName) =>
        !string.IsNullOrEmpty(portName) && portName.StartsWith(PortPrefix, StringComparison.OrdinalIgnoreCase);

    internal static string FormatPortName(string locator) =>
        IsCh347Port(locator) ? locator : PortPrefix + locator;

    internal static string ExtractLocator(string portNameOrLocator) =>
        IsCh347Port(portNameOrLocator) ? portNameOrLocator[PortPrefix.Length..] : portNameOrLocator;

    internal static IReadOnlyList<Ch347DeviceInfo> EnumerateDevices(Action<string>? log = null)
    {
        if (TestEnumerator is { } test) return test(log);
        if (CustomEnumerator is { } custom) return custom(log);
        if (OperatingSystem.IsWindows()) return WindowsCh347Dll.Enumerate(log);
        return [];
    }

    internal static ICh347SpiDevice Open(string portNameOrLocator)
    {
        string locator = ExtractLocator(portNameOrLocator);
        if (TestOpener is { } test) return test(locator);
        if (CustomOpener is { } custom) return custom(locator);
        if (OperatingSystem.IsWindows()) return WindowsCh347Dll.Open(locator);
        throw new PlatformNotSupportedException("CH347 USB SPI is only supported on Windows (via CH347DLL) or Android USB Host.");
    }

    internal static bool IsDevicePresent(string portName)
    {
        if (!IsCh347Port(portName)) return false;
        string locator = ExtractLocator(portName);
        return EnumerateDevices().Any(d => string.Equals(d.Locator, locator, StringComparison.OrdinalIgnoreCase));
    }
}
