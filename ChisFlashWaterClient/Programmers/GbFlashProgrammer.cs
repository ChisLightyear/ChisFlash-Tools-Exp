namespace ChisFlashWaterClient.Programmers;

internal sealed class GbFlashProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Gbx)
{
    private static readonly UsbProgrammerId Cdc = new("16C0", "27DD");

    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        Cdc.Matches(pnpDeviceId);

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        LkCapabilities(runtime);

    internal override string DisplayName(string? pnpDeviceId) => "GBFlash";

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.OpenGbFlash();
}
