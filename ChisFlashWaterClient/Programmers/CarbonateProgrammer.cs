using System.IO.Ports;
using System.Text.RegularExpressions;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class CarbonateProgrammer(bool flashGbxCompatibility) : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible,
    ProgrammerModeSupport.GbaAndGbc,
    ProgrammerProtocol.Chis,
    flashGbxCompatibility ? new UsbProgrammerId("0483", "5740") : BeggarProgrammer.UsbId)
{
    internal override bool UsesGenericGbaProfileFallback => false;
    internal override FlashGbxProgrammerProfile FlashGbxProfile => FlashGbxProgrammerProfile.CarbonateDualMode;

    internal static string? ReadFirmwareVersion(string portName)
    {
        using var port = SerialLinkFactory.Create(portName);
        port.DtrEnable = true;
        port.ReadTimeout = 1000;
        port.WriteTimeout = 1000;
        port.Open();
        port.Write([0x55, 0xAA], 0, 2);
        string banner = port.ReadTo("\r\n");
        var match = Regex.Match(banner, @"\A\x01ChisFlash(?: Original)? FW C[0-9]+ (RC[!-~]+)\z");
        return match.Success ? match.Groups[1].Value : null;
    }

    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        UsbProductIdentity!.Value.Matches(pnpDeviceId) && !string.IsNullOrWhiteSpace(productName) &&
        Regex.IsMatch(productName, flashGbxCompatibility
            ? @"^\s*GBA\s+Burner\s+for\s+ChisFlash\s*$"
            : @"^\s*ChisFlash\s+Carbonate(?:\s+Original)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        ChisCapabilities(runtime, eepromWrite: !flashGbxCompatibility) with { SupportsCameraLiveView = true };

    internal override string DisplayName(string? pnpDeviceId) => flashGbxCompatibility
        ? ClientText.T("value", "programmer_carbonate_flashgbx", "ChisFlash Carbonate (FlashGBX compatible)")
        : ClientText.T("value", "programmer_carbonate", "chisflash newflasher");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.OpenChis(this, carbonateFlashGbxCompatibility: flashGbxCompatibility, initializeCartPower: initializeCartPower,
            useOriginalBeggarBufferHandling: !flashGbxCompatibility);
}
