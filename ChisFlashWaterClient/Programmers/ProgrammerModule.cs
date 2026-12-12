using System.IO.Ports;

namespace ChisFlashWaterClient.Programmers;

internal enum ProgrammerWorkflow
{
    BeggarCompatible,
    WaterLink,
    Dmg02,
}

internal enum ProgrammerModeSupport
{
    GbaAndGbc,
    GbaOnly,
    GbcOnly,
}

internal enum ProgrammerProtocol
{
    Chis,
    Gbx,
    GbLink,
    Mori,
}

internal abstract class ProgrammerModule(
    ProgrammerWorkflow workflow,
    ProgrammerModeSupport modeSupport,
    ProgrammerProtocol protocol,
    UsbProgrammerId? usbProductIdentity = null)
{
    internal ProgrammerWorkflow Workflow { get; } = workflow;
    internal ProgrammerModeSupport ModeSupport { get; } = modeSupport;
    internal UsbProgrammerId? UsbProductIdentity { get; } = usbProductIdentity;
    internal ProgrammerProtocol Protocol { get; } = protocol;
    internal virtual bool UsesGenericGbaProfileFallback => true;

    internal virtual bool Matches(string? pnpDeviceId, string? productName) => false;
    internal abstract string DisplayName(string? pnpDeviceId);
    internal virtual string LogName(string? pnpDeviceId) => DisplayName(pnpDeviceId);

    internal virtual ProgrammerModule ConfirmPort(string portName)
    {
        using var connection = new SerialPort(portName);
        connection.Open();
        return this;
    }

    internal abstract void Open(WaterDeviceProtocol protocol, bool initializeCartPower);
}

internal readonly record struct UsbProgrammerId(string Vid, string Pid, string? Interface = null)
{
    internal bool Matches(string? pnpDeviceId, bool ignoreInterface = false)
    {
        string[] parts = (pnpDeviceId ?? string.Empty).Split('\\');
        if (parts.Length < 2 || !string.Equals(parts[0], "USB", StringComparison.OrdinalIgnoreCase))
            return false;

        string[] identifiers = parts[1].Split('&');
        return identifiers.Contains("VID_" + Vid, StringComparer.OrdinalIgnoreCase) &&
            identifiers.Contains("PID_" + Pid, StringComparer.OrdinalIgnoreCase) &&
            (ignoreInterface || Interface is null || identifiers.Contains(Interface, StringComparer.OrdinalIgnoreCase));
    }
}
