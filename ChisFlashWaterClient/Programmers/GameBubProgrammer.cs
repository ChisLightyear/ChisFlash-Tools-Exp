using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class GameBubProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Gbx,
    new UsbProgrammerId("1209", "B010"))
{
    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        UsbProductIdentity!.Value.Matches(pnpDeviceId);

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        LkCapabilities(runtime);

    internal override string DisplayName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_gamebub", "Game Bub");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) => protocol.OpenGameBub();
}
