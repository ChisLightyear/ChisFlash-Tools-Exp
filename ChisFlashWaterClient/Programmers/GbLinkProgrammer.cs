namespace ChisFlashWaterClient.Programmers;

internal sealed class GbLinkProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.GbLink,
    new UsbProgrammerId("2FE3", "000A"))
{
    private static readonly UsbProgrammerId CurrentId = new("1209", "B011");

    // 早期固件使用 Zephyr 的共享标识，需要同时核对 USB 产品名。
    internal override bool Matches(string? pnpDeviceId, string? productName) =>
        CurrentId.Matches(pnpDeviceId) ||
        (UsbProductIdentity!.Value.Matches(pnpDeviceId) &&
         string.Equals(productName?.Trim(), "GBLink USB", StringComparison.OrdinalIgnoreCase));

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        base.DescribeCapabilities(runtime) with { SupportsGbLinkNative = true };
    internal override FlashGbxProgrammerProfile FlashGbxProfile => FlashGbxProgrammerProfile.GbLink;

    internal override string DisplayName(string? pnpDeviceId) => "GB-Link";

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        protocol.OpenGbLink(allowMultiboot: initializeCartPower);
}
