using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

// 只描述正版卡的存档介质和长度，不负责打开端口或发送命令。
internal sealed record OfficialGbaSavePlan(ICartridgeSaveIoStrategy Io, byte[] Header,
    ushort? FlashId, int? DetectedBytes)
{
    internal bool PreserveCalibration => Io.UsesFlashSaveProtocol && (
        Header.AsSpan(0xAC, 4).SequenceEqual("PEAJ"u8) ||
        Header.AsSpan(0xAC, 4).SequenceEqual("PSAJ"u8) ||
        Header.AsSpan(0xAC, 4).SequenceEqual("PSAE"u8));

    internal static OfficialGbaSavePlan Create(WaterCartScanResult scan, string mode)
    {
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(mode);
        if (bundle is not { Nor.IsReadOnly: true, Entry.Platform: CartridgePlatform.GBA } ||
            scan.OfficialGbaHeader is not { Length: 0xC0 } header || !scan.IsOfficialMaskRomDetected)
            throw new InvalidOperationException(ClientText.T("client", "official_select_gba",
                "Analyze the cartridge and select its official GBA save type."));
        if (scan.DetectedGbaSaveFlashId.HasValue && !bundle.SaveIo.UsesFlashSaveProtocol)
            throw new InvalidOperationException(ClientText.T("client", "official_flash_conflict",
                "Save FLASH detected. Select a FLASH save profile."));
        if (scan.DetectedGbaEepromBytes.HasValue && !bundle.SaveIo.UsesEepromProtocol)
            throw new InvalidOperationException(ClientText.T("client", "official_eeprom_conflict",
                "EEPROM detected. Select an EEPROM save profile."));
        return new(bundle.SaveIo, header, scan.DetectedGbaSaveFlashId,
            scan.DetectedGbaSaveFlashBytes ?? scan.DetectedGbaEepromBytes);
    }

    internal void CheckHeader(ReadOnlySpan<byte> current)
    {
        if (!current.SequenceEqual(Header)) throw Changed();
    }

    internal static IOException Changed() => new(ClientText.T("client", "official_changed",
        "The cartridge or save chip changed. Analyze the cartridge again."));

    internal void CheckSize(int bytes, int? measured = null)
    {
        bool valid = Io.Strategy switch
        {
            CartridgeSaveIoStrategy.DirectChipFlash or CartridgeSaveIoStrategy.GbaEeprom =>
                Io.ValidateImportLength(bytes).IsValid,
            CartridgeSaveIoStrategy.DirectChipRam or CartridgeSaveIoStrategy.GbaDacs8M => bytes == Io.DefaultSaveLengthBytes,
            _ => false,
        };
        if (!valid || measured.HasValue && measured != bytes || DetectedBytes.HasValue && DetectedBytes != bytes)
        {
            string expected = (DetectedBytes ?? measured)?.ToString() ?? Io.Strategy switch
            {
                CartridgeSaveIoStrategy.DirectChipFlash => "65536 / 131072",
                CartridgeSaveIoStrategy.GbaEeprom => "512 / 8192",
                _ => Io.DefaultSaveLengthBytes?.ToString() ?? "?",
            };
            throw new InvalidDataException(ClientText.Tf("client", "official_length_mismatch",
                "Save length mismatch. Expected {0} bytes, got {1}.", expected, bytes));
        }
    }
}
