using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal abstract class BaconProgrammerBase(ProgrammerModeSupport modeSupport, ProgrammerProtocol protocol)
    : ProgrammerModule(ProgrammerWorkflow.BeggarCompatible, modeSupport, protocol)
{
    internal override ProgrammerModule ConfirmPort(string portName, Action<ProgrammerRuntimeInfo>? confirmed = null)
    {
        if (!Ch347DeviceDiscovery.IsCh347Port(portName))
            throw new NotSupportedException(ClientText.T("client", "bacon_requires_ch347_port",
                "Bacon programmers require a CH347 USB SPI device port, not a standard serial port."));
        using var device = Ch347DeviceDiscovery.Open(portName);
        BaconFirmwareProbe.EnsureExpectedFirmware(device, this);
        return this;
    }
}

internal sealed class BeggarBaconProgrammer()
    : BaconProgrammerBase(ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.BaconBeggar)
{
    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        new ProgrammerCapabilities(
            Name: DisplayName(null),
            SupportsGba: true,
            SupportsGb: true,
            SupportsLkCommands: false,
            UsesMtpObjectStorage: false,
            SupportsGbaEepromRead: true,
            SupportsGbaEepromWrite: true,
            SupportsGbaAtmelFlash: true,
            SupportsGbaDacsWrite: true,
            SupportsGbcMbc7Eeprom: true,
            SupportsGbcMbc6FlashWrite: true,
            SupportsCameraLiveView: false,
            SupportsWaterLinkVendorCommands: false,
            SupportsPowerControl: true,
            SupportsGbLinkNative: false,
            FirmwareVersion: runtime?.FirmwareVersion);

    internal override FlashGbxProgrammerProfile FlashGbxProfile => FlashGbxProgrammerProfile.BeggarBacon;

    internal override string DisplayName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_bacon_beggar", "Beggar Bacon (GBA / GBC)");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.OpenBeggarBacon(this, initializeCartPower);
}

internal sealed class ChisBreadBaconProgrammer()
    : BaconProgrammerBase(ProgrammerModeSupport.GbaOnly, ProgrammerProtocol.BaconChisBread)
{
    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        new ProgrammerCapabilities(
            Name: DisplayName(null),
            SupportsGba: true,
            SupportsGb: false,
            SupportsLkCommands: false,
            UsesMtpObjectStorage: false,
            SupportsGbaEepromRead: true,
            SupportsGbaEepromWrite: true,
            SupportsGbaAtmelFlash: true,
            SupportsGbaDacsWrite: true,
            SupportsGbcMbc7Eeprom: false,
            SupportsGbcMbc6FlashWrite: false,
            SupportsCameraLiveView: false,
            SupportsWaterLinkVendorCommands: false,
            SupportsPowerControl: true,
            SupportsGbLinkNative: false,
            FirmwareVersion: runtime?.FirmwareVersion);

    internal override FlashGbxProgrammerProfile FlashGbxProfile => FlashGbxProgrammerProfile.ChisBreadBacon;

    internal override string DisplayName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_bacon_chisbread", "Bacon (ChisBread mainline · GBA only)");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.OpenChisBreadBacon(this, initializeCartPower);
}
