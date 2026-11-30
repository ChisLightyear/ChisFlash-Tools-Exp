using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class Dmg02Programmer() : ProgrammerModule(
    ProgrammerWorkflow.Dmg02, ProgrammerModeSupport.GbcOnly, ProgrammerModules.Ag32CommandUsbId)
{
    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        ProgrammerModules.Ag32CommandUsbId.Matches(pnpDeviceId) &&
        (string.Equals(productName?.Trim(), "DMG02 Board Control", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(productName?.Trim(), "DMG02 Clean CDC", StringComparison.OrdinalIgnoreCase));

    internal override string DisplayName(string? pnpDeviceId) => "DMG02";

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        throw new InvalidOperationException(ClientText.T("error", "dmg02_mori_not_connected",
            "DMG02 is recognized and supports GB/GBC only. This desktop branch has not yet connected its Mori transport."));
}
