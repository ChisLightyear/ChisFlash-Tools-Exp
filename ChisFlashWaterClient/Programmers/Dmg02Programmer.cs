using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class Dmg02Programmer() : ProgrammerModule(
    ProgrammerWorkflow.Dmg02, ProgrammerModeSupport.GbcOnly, ProgrammerProtocol.Mori, ProgrammerModules.Ag32CommandUsbId)
{
    private static readonly UsbProgrammerId CompatibleUsbId = BeggarProgrammer.UsbId with { Interface = "MI_00" };

    internal override bool Matches(string? pnpDeviceId, string? productName)
    {
        string? name = productName?.Trim();
        if (CompatibleUsbId.Matches(pnpDeviceId))
        {
            return string.Equals(name, "ChisFlash Beggar DMG02", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "ChisBOY USB DAC", StringComparison.OrdinalIgnoreCase);
        }

        return ProgrammerModules.Ag32CommandUsbId.Matches(pnpDeviceId) &&
               (string.Equals(name, "DMG02 Board Control", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "DMG02 Clean CDC", StringComparison.OrdinalIgnoreCase));
    }

    internal override string DisplayName(string? pnpDeviceId) => "CHISBOY-DMG02";

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        throw new InvalidOperationException(ClientText.T("error", "dmg02_mori_not_connected",
            "DMG02 is recognized and supports GB/GBC only. This desktop branch has not yet connected its Mori transport."));
}
