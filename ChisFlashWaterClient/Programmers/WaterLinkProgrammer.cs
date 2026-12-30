using System.Text.RegularExpressions;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class WaterLinkProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.WaterLink, ProgrammerModeSupport.GbaOnly, ProgrammerProtocol.Chis, ProgrammerModules.Ag32CommandUsbId)
{
    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        ProgrammerModules.Ag32CommandUsbId.Matches(pnpDeviceId) && !string.IsNullOrWhiteSpace(productName) &&
        Regex.IsMatch(productName, @"(?<![\p{L}\p{N}])Water[\s_-]*Link(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        ChisCapabilities(runtime);
    internal override FlashGbxProgrammerProfile FlashGbxProfile => FlashGbxProgrammerProfile.WaterLinkCdc;

    internal override string DisplayName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_waterlink", "ChisFlash WaterLink");

    internal override string LogName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_waterlink", "WaterLink");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) => protocol.OpenChis(this);
}
