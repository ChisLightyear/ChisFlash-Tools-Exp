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
    Mtp,
    BaconBeggar,
    BaconChisBread,
}

internal readonly record struct ProgrammerRuntimeInfo(
    int? FirmwareVersion = null, bool? CanControlPower = null, int? PcbBoard = null);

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
    internal virtual FlashGbxProgrammerProfile FlashGbxProfile =>
        Protocol == ProgrammerProtocol.Gbx
            ? FlashGbxProgrammerProfile.LkNative
            : FlashGbxProgrammerProfile.Unsupported;

    internal virtual ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        ProgrammerCapabilities.Unknown with
        {
            Name = DisplayName(null),
            SupportsGba = ModeSupport != ProgrammerModeSupport.GbcOnly,
            SupportsGb = ModeSupport != ProgrammerModeSupport.GbaOnly,
            FirmwareVersion = runtime?.FirmwareVersion,
        };

    // 两组协议共用存档指令，具体板型声明写入限制和可用外设。
    protected ProgrammerCapabilities ChisCapabilities(ProgrammerRuntimeInfo? runtime, bool eepromWrite = true) =>
        ProgrammerCapabilities.FromWorkflowAndName(DisplayName(null), isLk: false, isGbLink: false,
            gbaOnly: ModeSupport == ProgrammerModeSupport.GbaOnly, gbcOnly: false, isChis: true) with
        {
            SupportsGbaEepromWrite = eepromWrite,
            FirmwareVersion = runtime?.FirmwareVersion,
        };

    protected ProgrammerCapabilities LkCapabilities(ProgrammerRuntimeInfo? runtime, bool cameraClock = true, bool power = true) =>
        ProgrammerCapabilities.FromWorkflowAndName(DisplayName(null), isLk: true, isGbLink: false,
            gbaOnly: false, gbcOnly: false) with
        {
            SupportsCameraLiveView = cameraClock && runtime?.FirmwareVersion is null or >= 16,
            SupportsPowerControl = power && (runtime?.CanControlPower ?? true),
            FirmwareVersion = runtime?.FirmwareVersion,
        };

    internal virtual bool Matches(string? pnpDeviceId, string? productName) => false;
    internal abstract string DisplayName(string? pnpDeviceId);
    internal virtual string LogName(string? pnpDeviceId) => DisplayName(pnpDeviceId);

    internal virtual ProgrammerModule ConfirmPort(string portName, Action<ProgrammerRuntimeInfo>? confirmed = null)
    {
        if (Ch347DeviceDiscovery.IsCh347Port(portName))
            throw new NotSupportedException(Services.LocalizedText.T("client", "ch347_serial_protocol_unsupported",
                "CH347 USB SPI ports only support Bacon programmers and cannot use serial protocols."));
        if (Protocol == ProgrammerProtocol.Gbx)
        {
            using var protocol = new WaterDeviceProtocol(portName);
            Open(protocol, initializeCartPower: false);
            confirmed?.Invoke(protocol.RuntimeInfo);
            return this;
        }
        using var connection = SerialLinkFactory.Create(portName);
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
