using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class BeggarProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Chis)
{
    internal static readonly UsbProgrammerId UsbId = new("0483", "0721");

    internal override bool Matches(string? pnpDeviceId, string? productName)
    {
        string? name = productName?.Trim();
        return UsbId.Matches(pnpDeviceId) &&
            (string.Equals(name, "GBA Burner for ChisFlash", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(name, "ChisFlash Beggar", StringComparison.OrdinalIgnoreCase));
    }

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        ChisCapabilities(runtime);
    internal override FlashGbxProgrammerProfile FlashGbxProfile => FlashGbxProgrammerProfile.BeggarChis;

    internal override string DisplayName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_beggar", "chisburner");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.OpenChis(this, useOriginalBeggarBufferHandling: true);
}
