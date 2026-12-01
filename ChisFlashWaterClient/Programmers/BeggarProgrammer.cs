using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class BeggarProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Chis)
{
    internal static readonly UsbProgrammerId UsbId = new("0483", "0721");

    internal override bool Matches(string? pnpDeviceId, string? productName) => UsbId.Matches(pnpDeviceId);

    internal override string DisplayName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_beggar", "ChisFlash Beggar");

    internal override string LogName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_beggar", "Beggar");

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.Open(useOriginalBeggarBufferHandling: true);
}
