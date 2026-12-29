using System.IO;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

public readonly record struct GbcRtcRomInspection(byte CartridgeType, bool HasMbc3Rtc, bool IsMbc30 = false);

public static class GbcRtcRomValidator
{
    public const int MaximumGameBytes = 0x400000;

    public static GbcRtcRomInspection Inspect(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x8000 || data.Length > MaximumGameBytes)
            throw new InvalidDataException("RTC_ROM_SIZE");
        if (data[0x148] is not (<= 8 or 0x52 or 0x53 or 0x54))
            throw new InvalidDataException("RTC_ROM_HEADER");
        var metadata = GameBoyRomHeaderService.Read("rtc.gb", data);
        if (!metadata.HasValidNintendoLogo)
            throw new InvalidDataException("RTC_ROM_HEADER");
        if (metadata.EffectiveRomSizeBytes > MaximumGameBytes)
            throw new InvalidDataException("RTC_ROM_SIZE");
        byte cartridgeType = data[0x147];
        bool isMbc30 = data.Length > 0x200000 ||
                       metadata.EffectiveRomSizeBytes > 0x200000 ||
                       (cartridgeType == 0x10 && data[0x149] == 0x05);
        return new(cartridgeType, cartridgeType is 0x0F or 0x10, isMbc30);
    }

    public static bool IsValid(ReadOnlySpan<byte> data)
    {
        try { Inspect(data); return true; }
        catch (InvalidDataException) { return false; }
    }

    public static (IReadOnlyList<(int Offset, int Size)> Sectors, int WriteLengthBytes) ResolveRtcWriteWindow(
        IReadOnlyList<(int Offset, int Size)> allSectors,
        int deviceSizeBytes,
        int sourceRomBytes,
        int imageLengthBytes)
    {
        int maxWindow = Math.Min(
            deviceSizeBytes > 0 ? deviceSizeBytes : MaximumGameBytes,
            MaximumGameBytes);
        int romLimit = Math.Clamp(sourceRomBytes, GbcNorImageWriter.BankBytes, maxWindow);
        List<(int Offset, int Size)> filtered = allSectors.Where(s => s.Offset >= 0 && s.Offset < romLimit).ToList();
        int coveredEnd = filtered.Count > 0 ? filtered.Max(s => s.Offset + Math.Max(0, s.Size)) : romLimit;
        int alignedEnd = checked((Math.Max(romLimit, coveredEnd) + GbcNorImageWriter.BankBytes - 1) / GbcNorImageWriter.BankBytes * GbcNorImageWriter.BankBytes);
        int writeLength = Math.Min(imageLengthBytes, Math.Min(maxWindow, alignedEnd));
        if (writeLength > GbcNorImageWriter.BankBytes)
            writeLength = writeLength / GbcNorImageWriter.BankBytes * GbcNorImageWriter.BankBytes;
        return (filtered, writeLength);
    }
}
