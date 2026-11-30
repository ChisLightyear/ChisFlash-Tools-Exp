namespace ChisFlashWaterClient.Programmers;

internal static class Ch340Programmer
{
    private static readonly UsbProgrammerId UsbId = new("1A86", "7523");

    internal static bool MatchesUsbId(string? pnpDeviceId) => UsbId.Matches(pnpDeviceId);

    internal static ProgrammerModule Identify(string portName)
    {
        using var connection = new WaterDeviceProtocol(portName);
        return connection.TryOpenGbFlash() ? ProgrammerModules.GbFlash : connection.IdentifyGbXCart();
    }
}
