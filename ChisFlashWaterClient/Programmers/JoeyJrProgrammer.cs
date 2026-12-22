namespace ChisFlashWaterClient.Programmers;

internal sealed class JoeyJrProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Gbx,
    new UsbProgrammerId("0483", "5740"))
{
    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        UsbProductIdentity!.Value.Matches(pnpDeviceId) &&
        productName?.Contains("Joey", StringComparison.OrdinalIgnoreCase) == true;

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        LkCapabilities(runtime);

    internal override string DisplayName(string? pnpDeviceId) => "Joey Jr";

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) => protocol.OpenJoeyJr();
}
