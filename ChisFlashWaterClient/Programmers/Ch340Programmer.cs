namespace ChisFlashWaterClient.Programmers;

internal static class Ch340Programmer
{
    private static readonly UsbProgrammerId UsbId = new("1A86", "7523");

    internal static bool MatchesUsbId(string? pnpDeviceId) => UsbId.Matches(pnpDeviceId);

    internal static ProgrammerModule Identify(string portName) => Identify(portName, out _);

    internal static ProgrammerModule Identify(string portName, out ProgrammerRuntimeInfo runtime)
    {
        using var connection = new WaterDeviceProtocol(portName);
        if (!connection.TryOpenGbFlash()) return connection.IdentifyGbXCart(out runtime);
        runtime = connection.RuntimeInfo;
        return ProgrammerModules.GbFlash;
    }
}
