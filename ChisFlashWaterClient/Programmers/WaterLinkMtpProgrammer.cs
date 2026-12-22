using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class WaterLinkMtpProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.WaterLink, ProgrammerModeSupport.GbaOnly, ProgrammerProtocol.Mtp, new UsbProgrammerId("CAFE", "4020"))
{
    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        base.DescribeCapabilities(runtime) with { UsesMtpObjectStorage = true };

    internal override string DisplayName(string? pnpDeviceId) =>
        ClientText.T("value", "programmer_waterlink_mtp");

    // 仅由 MtpDeviceDiscovery 打开 WPD 对象存储，不能通过串口确认或建立连接。
    internal override ProgrammerModule ConfirmPort(string portName, Action<ProgrammerRuntimeInfo>? confirmed = null) =>
        throw ObjectStorageOnly();

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) =>
        throw ObjectStorageOnly();

    private static NotSupportedException ObjectStorageOnly() => new(ClientText.T("error", "mtp_wpd_only"));
}
