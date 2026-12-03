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

    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        UsbProductIdentity!.Value.Matches(pnpDeviceId) && !string.IsNullOrWhiteSpace(productName) &&
        Regex.IsMatch(productName, flashGbxCompatibility
            ? @"^\s*GBA\s+Burner\s+for\s+ChisFlash\s*$"
            : @"^\s*(?:GBA\s+Burner\s+for\s+ChisFlash|ChisFlash\s+Carbonate)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal override string DisplayName(string? pnpDeviceId) => flashGbxCompatibility
        ? ClientText.T("value", "programmer_carbonate_flashgbx", "ChisFlash Carbonate (FlashGBX compatible)")
        : ClientText.T("value", "programmer_carbonate", "chisflash newflasher");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.Open(carbonateFlashGbxCompatibility: flashGbxCompatibility, initializeCartPower: initializeCartPower,
            useOriginalBeggarBufferHandling: !flashGbxCompatibility);
}
