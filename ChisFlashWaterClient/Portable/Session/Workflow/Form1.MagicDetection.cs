namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private string StandardWaterLinkName(string id) => id == "CHW1"
        ? T("value", "waterlink_chw1", "CHW1 · Original WaterLink")
        : T("value", "waterlink_chw2", "CHW2 · New WaterLink");

    private bool ReadDeclaredMagicSupport(WaterDeviceProtocol protocol, ProgrammerKind kind, out string? waterLinkId)
    {
        waterLinkId = null;
        if (kind is ProgrammerKind.BeggarLegacy or ProgrammerKind.WaterLink)
        {
            if (!protocol.TryReadLocalMagicId(out byte[] identifier))
            {
                throw new IOException(T("error", "magic_capability_read_failed", "Unable to read the device capability report."));
            }
            waterLinkId = WaterDeviceProtocol.IsChwqIdentifier(identifier) ? "CHWQ" : WaterDeviceProtocol.GetStandardWaterLinkId(identifier);
            if (waterLinkId is not null) return true;
            if (kind == ProgrammerKind.BeggarLegacy)
                return identifier.AsSpan().SequenceEqual(new byte[] { 0x43, 0x48, 0x4D, 0x31, 1, 3, 63, 8 });
        }

        if (kind != ProgrammerKind.WaterLink) return false;
        if (!protocol.TryReadExtendedId(out byte[] payload))
        {
            throw new IOException(T("error", "magic_capability_read_failed", "Unable to read the device capability report."));
        }

        WaterRuntimeStatusInfo status = WaterCartScanner.ParseExtendedRuntimeStatus(payload);
        return status.IsAvailable && status.SupportsWaterLinkFixedLayout;
    }
}
