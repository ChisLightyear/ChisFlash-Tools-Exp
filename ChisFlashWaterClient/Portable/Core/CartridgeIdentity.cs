using System.Text;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal enum CartridgeConfidence
{
    Unknown,
    Inferred,
    Manual,
    Confirmed,
}

internal enum CartridgeCategory
{
    None,
    Unknown,
    ProprietaryFlashCart,
    WritableNorFlashCart,
    OfficialGbaCandidate,
    OfficialGbcCandidate,
}

/// <summary>GB/GBC 精确原厂 Mapper 分类（区分 ROM ONLY、MBC1/MBC1M、MBC3 无RTC/带RTC/MBC30、未知等，对齐 FlashGBX 5.2.1）。</summary>
internal enum GbcMapperSubtype
{
    Unknown,
    RomOnly,
    Mbc1,
    Mbc1M,
    Mbc2,
    Mbc3,
    Mbc3Rtc,
    Mbc30Rtc,
    Mbc5,
    Mbc5Rumble,
    Mbc6,
    Mbc7,
    Mmm01,
    Huc1,
    Huc3,
    Tama5,
    PocketCamera,
}

/// <summary>Step 0：烧录器通信协议与外设能力画像（与卡带自身能力严格分离）。</summary>
internal sealed record ProgrammerCapabilities(
    string Name,
    bool SupportsGba,
    bool SupportsGb,
    bool SupportsLkCommands,
    bool UsesMtpObjectStorage,
    bool SupportsGbaEepromRead,
    bool SupportsGbaEepromWrite,
    bool SupportsGbaAtmelFlash,
    bool SupportsGbaDacsWrite,
    bool SupportsGbcMbc7Eeprom,
    bool SupportsGbcMbc6FlashWrite,
    bool SupportsCameraLiveView,
    bool SupportsWaterLinkVendorCommands,
    bool SupportsPowerControl,
    bool SupportsGbLinkNative,
    int? FirmwareVersion = null)
{
    internal bool SupportsGbaEeprom => SupportsGbaEepromRead;

    // 旧调用方的单一 EEPROM 标志同时代表读写。
    internal ProgrammerCapabilities(string Name, bool SupportsGba, bool SupportsGb, bool SupportsLkCommands,
        bool SupportsGbaEeprom, bool SupportsGbaAtmelFlash, bool SupportsGbaDacsWrite,
        bool SupportsGbcMbc7Eeprom, bool SupportsGbcMbc6FlashWrite, bool SupportsGbLinkNative)
        : this(Name, SupportsGba, SupportsGb, SupportsLkCommands, false, SupportsGbaEeprom, SupportsGbaEeprom,
            SupportsGbaAtmelFlash, SupportsGbaDacsWrite, SupportsGbcMbc7Eeprom, SupportsGbcMbc6FlashWrite,
            SupportsLkCommands, false, false, SupportsGbLinkNative) { }

    internal static ProgrammerCapabilities Unknown { get; } = new(
        "Unknown", true, true, false, false, false, false, false, false, false);

    internal static ProgrammerCapabilities FromWorkflowAndName(string? name, bool isLk, bool isGbLink, bool gbaOnly, bool gbcOnly, bool isChis = false) => new(
        string.IsNullOrWhiteSpace(name) ? "Unknown" : name,
        SupportsGba: !gbcOnly,
        SupportsGb: !gbaOnly,
        SupportsLkCommands: isLk,
        UsesMtpObjectStorage: false,
        SupportsGbaEepromRead: isLk || isChis,
        SupportsGbaEepromWrite: isLk || isChis,
        SupportsGbaAtmelFlash: isLk || (isChis && !gbaOnly),
        SupportsGbaDacsWrite: isLk || isChis,
        SupportsGbcMbc7Eeprom: isLk || (isChis && !gbaOnly),
        SupportsGbcMbc6FlashWrite: isLk || (isChis && !gbaOnly),
        SupportsCameraLiveView: isLk,
        SupportsWaterLinkVendorCommands: isChis,
        SupportsPowerControl: isChis || isLk,
        SupportsGbLinkNative: isGbLink);
}

/// <summary>
/// 统一卡带识别画像（Core 层单一事实来源）。
/// 顶部硬件信息卡片、ROM 导出、存档读写与只读保护统一消费此画像。
/// </summary>
internal sealed record CartridgeIdentity(
    CartridgeCategory Category,
    CartridgePlatform Platform,
    CartridgeConfidence Confidence,
    bool IsReadOnlyMaskRom,
    string? LegacyMode,
    string? GameTitle,
    string? GameCode,
    string RomTypeLabel,
    int? RomSizeBytes,
    GbcMapperSubtype GbcMapper,
    byte? RawGbcCartridgeType,
    string? SaveMediumLabel,
    int? SaveSizeBytes,
    string? PeripheralsLabel)
{
    internal bool IsOfficial => Category is CartridgeCategory.OfficialGbaCandidate or CartridgeCategory.OfficialGbcCandidate;
}

internal static class CartridgeIdentityBuilder
{
    /// <summary>解析 GB/GBC ROM Header 0x0148 容量字节；未知编码返回 null，绝不瞎填 32 KiB。</summary>
    internal static int? TryDecodeGbcRomSizeBytes(byte romSizeCode) => romSizeCode switch
    {
        <= 8 => 32768 << romSizeCode,
        0x52 => 72 * 0x4000,
        0x53 => 80 * 0x4000,
        0x54 => 96 * 0x4000,
        _ => null,
    };

    /// <summary>按 FlashGBX 5.2.1 Mapper.py 精确解码 GB/GBC 0x0147 + 0x0149 字节。</summary>
    internal static GbcMapperSubtype DecodeGbcMapper(byte cartType, byte ramCode, bool isMbc1M = false) => cartType switch
    {
        0x00 or 0x08 or 0x09 => GbcMapperSubtype.RomOnly,
        0x01 or 0x02 or 0x03 => isMbc1M ? GbcMapperSubtype.Mbc1M : GbcMapperSubtype.Mbc1,
        0x05 or 0x06 => GbcMapperSubtype.Mbc2,
        0x0B or 0x0C or 0x0D => GbcMapperSubtype.Mmm01,
        0x0F or 0x10 => ramCode == 0x05 ? GbcMapperSubtype.Mbc30Rtc : GbcMapperSubtype.Mbc3Rtc,
        0x11 or 0x12 or 0x13 => GbcMapperSubtype.Mbc3,
        0x19 or 0x1A or 0x1B => GbcMapperSubtype.Mbc5,
        0x1C or 0x1D or 0x1E => GbcMapperSubtype.Mbc5Rumble,
        0x20 => GbcMapperSubtype.Mbc6,
        0x22 => GbcMapperSubtype.Mbc7,
        0xFC => GbcMapperSubtype.PocketCamera,
        0xFD => GbcMapperSubtype.Tama5,
        0xFE => GbcMapperSubtype.Huc3,
        0xFF => GbcMapperSubtype.Huc1,
        _ => GbcMapperSubtype.Unknown,
    };

    internal static string FormatGbcMapperName(GbcMapperSubtype mapper, byte? rawType) => mapper switch
    {
        GbcMapperSubtype.RomOnly => "ROM ONLY",
        GbcMapperSubtype.Mbc1 => "MBC1",
        GbcMapperSubtype.Mbc1M => "MBC1M",
        GbcMapperSubtype.Mbc2 => "MBC2",
        GbcMapperSubtype.Mbc3 => "MBC3",
        GbcMapperSubtype.Mbc3Rtc => "MBC3 + RTC",
        GbcMapperSubtype.Mbc30Rtc => "MBC30 + RTC",
        GbcMapperSubtype.Mbc5 => "MBC5",
        GbcMapperSubtype.Mbc5Rumble => "MBC5 + Rumble",
        GbcMapperSubtype.Mbc6 => "MBC6",
        GbcMapperSubtype.Mbc7 => "MBC7",
        GbcMapperSubtype.Mmm01 => "MMM01",
        GbcMapperSubtype.Huc1 => "HuC-1",
        GbcMapperSubtype.Huc3 => "HuC-3",
        GbcMapperSubtype.Tama5 => "TAMA5",
        GbcMapperSubtype.PocketCamera => "MAC-GBD",
        _ => rawType.HasValue ? $"0x{rawType.Value:X2}" : LocalizedText.T("client", "id_unknown", "Unknown"),
    };

    internal static CartridgeIdentity Build(WaterCartScanResult? scan, string? selectedLegacyMode, bool manualProfile = false)
    {
        if (scan is null || scan.NoCartridgeDetected)
            return new(CartridgeCategory.None, CartridgePlatform.GBA, CartridgeConfidence.Unknown,
                false, selectedLegacyMode, null, null, "—", null, GbcMapperSubtype.Unknown, null, null, null, null);

        // 0. SuperChis（SuperFW 128 MiB NOR + 128 KiB 双 Bank FRAM）
        if (scan.IsSuperChis)
        {
            return new(
                CartridgeCategory.ProprietaryFlashCart,
                CartridgePlatform.GBA,
                CartridgeConfidence.Confirmed,
                IsReadOnlyMaskRom: false,
                LegacyMode: selectedLegacyMode ?? "SuperChis",
                GameTitle: scan.SuperChisFirmware?.ShortSummary,
                GameCode: scan.SuperChisFirmware?.HardwareVariant,
                RomTypeLabel: string.IsNullOrWhiteSpace(scan.ChipName) ? "S29GL01GS" : scan.ChipName,
                RomSizeBytes: scan.Geometry.DeviceSizeBytes > 0 ? scan.Geometry.DeviceSizeBytes : SuperChisLayout.TotalCapacityBytes,
                GbcMapper: GbcMapperSubtype.Unknown,
                RawGbcCartridgeType: null,
                SaveMediumLabel: "FRAM (Dual Bank)",
                SaveSizeBytes: SuperChisLayout.FramCapacityBytes,
                PeripheralsLabel: "SDRAM 32M · TF");
        }

        // 1. 正版 GB/GBC 卡带画像
        if (scan.IsBeggarMaxGbcMode && scan.IsOfficialMaskRomDetected && scan.OfficialGbcHeader is { Length: >= 0x150 } gbcHeader)
        {
            byte cartType = gbcHeader[0x147];
            byte romCode = gbcHeader[0x148];
            byte ramCode = gbcHeader[0x149];
            var mapper = DecodeGbcMapper(cartType, ramCode);
            int? romSize = TryDecodeGbcRomSizeBytes(romCode);
            int? saveSize = OfficialGbcSavePlan.ResolveHeaderSramBytes(cartType, ramCode);
            string title = scan.Games.FirstOrDefault()?.Title ?? Encoding.ASCII.GetString(gbcHeader, 0x134, 11).Trim('\0', ' ');

            string saveMedium = mapper switch
            {
                GbcMapperSubtype.Mbc2 => "MBC2 RAM",
                GbcMapperSubtype.Mbc6 => "SRAM + Flash",
                GbcMapperSubtype.Mbc7 => "EEPROM",
                GbcMapperSubtype.Tama5 => "TAMA5 EEPROM",
                GbcMapperSubtype.PocketCamera => "SRAM",
                _ => saveSize is > 0 ? "SRAM" : LocalizedText.T("client", "id_none", "None"),
            };

            string peripherals = mapper switch
            {
                GbcMapperSubtype.Mbc3Rtc or GbcMapperSubtype.Mbc30Rtc => "RTC",
                GbcMapperSubtype.Mbc5Rumble => LocalizedText.T("client", "id_periph_rumble", "Rumble"),
                GbcMapperSubtype.Mbc7 => LocalizedText.T("client", "id_periph_accel", "Accelerometer"),
                GbcMapperSubtype.Huc1 => LocalizedText.T("client", "id_periph_ir", "IR"),
                GbcMapperSubtype.Huc3 => LocalizedText.T("client", "id_periph_ir_rtc", "IR + RTC"),
                GbcMapperSubtype.Tama5 => "RTC",
                GbcMapperSubtype.PocketCamera => LocalizedText.T("client", "id_periph_camera", "Camera"),
                _ => "—",
            };

            var confidence = manualProfile
                ? CartridgeConfidence.Manual
                : mapper == GbcMapperSubtype.Unknown ? CartridgeConfidence.Unknown : CartridgeConfidence.Inferred;

            return new(
                CartridgeCategory.OfficialGbcCandidate,
                CartridgePlatform.GB_GBC,
                confidence,
                IsReadOnlyMaskRom: true,
                LegacyMode: selectedLegacyMode ?? scan.DetectedOfficialLegacyMode,
                GameTitle: string.IsNullOrWhiteSpace(title) ? null : title,
                GameCode: $"0x{cartType:X2}",
                RomTypeLabel: "Mask ROM",
                RomSizeBytes: romSize,
                GbcMapper: mapper,
                RawGbcCartridgeType: cartType,
                SaveMediumLabel: saveMedium,
                SaveSizeBytes: mapper == GbcMapperSubtype.Mbc7 ? null : saveSize, // MBC7 无法从头字节区分 2K/4K
                PeripheralsLabel: peripherals);
        }

        // 2. 正版 GBA 卡带画像
        if (!scan.IsBeggarMaxGbcMode && scan.IsOfficialMaskRomDetected)
        {
            var game = scan.Games.FirstOrDefault(g => !g.IsMenu);
            string activeMode = selectedLegacyMode ?? scan.DetectedOfficialLegacyMode ?? string.Empty;
            var bundle = CartridgeModuleResolver.ResolveByLegacyMode(activeMode);

            string? saveChip = null;
            int? saveBytes = null;
            var confidence = manualProfile ? CartridgeConfidence.Manual : CartridgeConfidence.Inferred;

            if (scan.DetectedGbaSaveFlashId is { } fid)
            {
                confidence = CartridgeConfidence.Confirmed;
                saveBytes = scan.DetectedGbaSaveFlashBytes;
                saveChip = DescribeGbaFlashShortName(fid);
            }
            else if (scan.DetectedGbaEepromBytes is { } eeBytes)
            {
                confidence = CartridgeConfidence.Confirmed;
                saveBytes = eeBytes;
                saveChip = "EEPROM";
            }
            else if (bundle?.SaveIo.Strategy == CartridgeSaveIoStrategy.GbaDacs8M)
            {
                saveChip = "8M DACS";
                saveBytes = 0x100000; // 1 MiB (8M DACS)
            }
            else if (bundle?.SaveIo.Strategy == CartridgeSaveIoStrategy.GbaEeprom)
            {
                saveChip = "EEPROM";
            }
            else if (bundle?.SaveIo.Strategy == CartridgeSaveIoStrategy.DirectChipFlash)
            {
                saveChip = "FLASH";
            }
            else if (bundle?.SaveIo.Strategy == CartridgeSaveIoStrategy.DirectChipRam)
            {
                saveChip = "SRAM";
                saveBytes = 0x8000;
            }

            List<string> periphs = [];
            if (scan.DetectedGbaHardwareRtc || bundle?.Gpio.Clock == GbaClockKind.RealTime) periphs.Add("RTC");
            if (activeMode == "OfficialGbaSolarRtc") periphs.Add(LocalizedText.T("client", "id_periph_solar", "Solar"));
            if (activeMode == "OfficialGbaTilt") periphs.Add(LocalizedText.T("client", "id_periph_tilt", "Tilt"));
            else if (bundle?.Gpio.Gyro == CartridgeGyroKind.Present) periphs.Add(LocalizedText.T("client", "id_periph_gyro", "Gyro"));
            if (bundle?.Gpio.Rumble is CartridgeRumbleKind.Standard or CartridgeRumbleKind.Linear)
                periphs.Add(LocalizedText.T("client", "id_periph_rumble", "Rumble"));

            return new(
                CartridgeCategory.OfficialGbaCandidate,
                CartridgePlatform.GBA,
                confidence,
                IsReadOnlyMaskRom: true,
                LegacyMode: activeMode,
                GameTitle: string.IsNullOrWhiteSpace(game?.Title) ? null : game.Title,
                GameCode: string.IsNullOrWhiteSpace(game?.GameCode) ? null : game.GameCode,
                RomTypeLabel: "Mask ROM",
                RomSizeBytes: null, // GBA ROM 头不包含容量字段，诚实标未知
                GbcMapper: GbcMapperSubtype.Unknown,
                RawGbcCartridgeType: null,
                SaveMediumLabel: saveChip ?? LocalizedText.T("client", "id_unknown", "Unknown"),
                SaveSizeBytes: saveBytes,
                PeripheralsLabel: periphs.Count > 0 ? string.Join(" + ", periphs) : "—");
        }

        // 3. 专有硬件 / 可擦写烧录卡 / 未知卡带
        bool proprietary = scan.IsChm1 || scan.IsChwq || scan.IsVfhram || !string.IsNullOrWhiteSpace(scan.StandardWaterLinkId);
        var cat = proprietary ? CartridgeCategory.ProprietaryFlashCart
            : scan.IsChipRecognized ? CartridgeCategory.WritableNorFlashCart
            : CartridgeCategory.Unknown;
        return new(
            cat,
            scan.IsBeggarMaxGbcMode ? CartridgePlatform.GB_GBC : CartridgePlatform.GBA,
            cat == CartridgeCategory.Unknown ? CartridgeConfidence.Unknown : CartridgeConfidence.Confirmed,
            IsReadOnlyMaskRom: false,
            LegacyMode: selectedLegacyMode,
            GameTitle: scan.Games.FirstOrDefault(g => !g.IsMenu)?.Title,
            GameCode: scan.Games.FirstOrDefault(g => !g.IsMenu)?.GameCode,
            RomTypeLabel: string.IsNullOrWhiteSpace(scan.ChipName) ? "NOR" : scan.ChipName,
            RomSizeBytes: scan.Geometry.DeviceSizeBytes > 0 ? scan.Geometry.DeviceSizeBytes : null,
            GbcMapper: scan.DetectedGbcHardwareRtc ? GbcMapperSubtype.Mbc3Rtc : GbcMapperSubtype.Unknown,
            RawGbcCartridgeType: scan.DetectedGbcCartridgeType,
            SaveMediumLabel: null,
            SaveSizeBytes: null,
            PeripheralsLabel: scan.DetectedGbcHardwareRtc ? "RTC" : null);
    }

    private static string DescribeGbaFlashShortName(ushort flashId) => flashId switch
    {
        0xC209 => "MX29L010 (1M)",
        0x6213 => "LE26FV10N1TS (1M)",
        0xBFD4 => "SST39VF512 (512K)",
        0x321B => "MN63F805MNP (512K)",
        0x1F3D => "AT29LV512 (512K)",
        0xC21C => "MX29L512 (512K)",
        _ => $"FLASH 0x{flashId:X4}",
    };
}
