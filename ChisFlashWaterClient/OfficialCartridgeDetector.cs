using System.Linq;

namespace ChisFlashWaterClient;

/// <summary>
/// 正版只读卡带（Mask ROM）自动识别器（对齐 FlashGBX 4.4 分类）。
/// 仅在扫卡未命中已知烧录卡 NOR Flash 且读出合法游戏头时触发，用于自动切换并展开正版卡选项。
/// </summary>
internal static class OfficialCartridgeDetector
{
    internal static readonly string[] GbaOfficialLegacyModes =
    [
        "OfficialGbaSram",
        "OfficialGbaEeprom",
        "OfficialGbaFlash",
        "OfficialGbaFlashRtc",
        "OfficialGbaDacs8M",
        "OfficialGbaGyroRumble",
        "OfficialGbaTilt",
        "OfficialGbaSolarRtc",
        "OfficialGbaRumbleSram",
    ];

    internal static readonly string[] GbcOfficialLegacyModes =
    [
        "OfficialGbcMbc1",
        "OfficialGbcMbc2",
        "OfficialGbcMbc3Rtc",
        "OfficialGbcMbc5",
        "OfficialGbcMbc6",
        "OfficialGbcMbc7",
        "OfficialGbcMmm01",
        "OfficialGbcHuc1",
        "OfficialGbcHuc3",
        "OfficialGbcTama5",
        "OfficialGbcCamera",
    ];

    internal static bool IsOfficialLegacyMode(string? legacyMode) =>
        !string.IsNullOrEmpty(legacyMode) &&
        legacyMode.StartsWith("Official", StringComparison.Ordinal);

    internal static bool TryDetectOfficialLegacyMode(WaterCartScanResult? scan, out string legacyMode)
    {
        legacyMode = string.Empty;
        if (scan is null || scan.NoCartridgeDetected || scan.IsChipRecognized)
            return false;

        // 命中任意烧录卡/合卡/专有固件特征时，绝不误判为正版卡
        if (scan.IsChm1 || scan.IsChwq || scan.IsVfhram ||
            !string.IsNullOrWhiteSpace(scan.StandardWaterLinkId) ||
            scan.WlMapping.IsDetected || scan.HasBeggarMaxDirectoryHeaders ||
            scan.IsFcMbcxContent || scan.IsMdMbcxContent ||
            scan.IsUniversalGbaMenuDetected || scan.IsSimplifiedNsGbaMenuDetected)
            return false;

        if (scan.IsBeggarMaxGbcMode)
        {
            byte? cartType = scan.DetectedGbcCartridgeType
                ?? scan.Entries.FirstOrDefault()?.MbcTypeOverride;
            if (cartType is { } ct)
            {
                if (TryMapGbcCartridgeType(ct, out legacyMode))
                    return true;
                // 未知 0x0147 字节不瞎猜成 MBC5，保留给未知卡带分支（用户仍可在界面手动选择）
                return false;
            }
            return false;
        }

        if (scan.MenuConfig.IsDetected)
            return false;

        var game = scan.Games.FirstOrDefault(g =>
            !g.IsMenu && (!string.IsNullOrWhiteSpace(g.GameCode) || !string.IsNullOrWhiteSpace(g.Title)));
        if (game is null)
            return false;

        legacyMode = ResolveGbaOfficialMode(scan, game.GameCode);
        return true;
    }

    /// <summary>按 GB/GBC ROM Header 0x0147 Cartridge Type 字节映射正版卡类型（对齐 FlashGBX 5.2.1；未知字节返回 false，不瞎猜）。</summary>
    internal static bool TryMapGbcCartridgeType(byte cartridgeType, out string legacyMode)
    {
        legacyMode = cartridgeType switch
        {
            0x00 or 0x01 or 0x02 or 0x03 or 0x08 or 0x09 => "OfficialGbcMbc1",
            0x05 or 0x06 => "OfficialGbcMbc2",
            0x0B or 0x0C or 0x0D => "OfficialGbcMmm01",
            0x0F or 0x10 or 0x11 or 0x12 or 0x13 => "OfficialGbcMbc3Rtc",
            0x19 or 0x1A or 0x1B or 0x1C or 0x1D or 0x1E => "OfficialGbcMbc5",
            0x20 => "OfficialGbcMbc6",
            0x22 => "OfficialGbcMbc7",
            0xFC => "OfficialGbcCamera",
            0xFD => "OfficialGbcTama5",
            0xFE => "OfficialGbcHuc3",
            0xFF => "OfficialGbcHuc1",
            _ => string.Empty,
        };
        return legacyMode.Length > 0;
    }

    internal static string MapGbcCartridgeType(byte cartridgeType) =>
        TryMapGbcCartridgeType(cartridgeType, out string mode) ? mode : string.Empty;

    /// <summary>
    /// 综合 GBA 硬件探测（FLASH ID + S3511 GPIO RTC）与 4 字节游戏码判定正版 GBA 卡类型。
    /// 优先级：特殊外设 GameCode → 实测 FLASH ID / 实测 S3511 RTC → 知名游戏码 → 默认 SRAM（下拉可微调）。
    /// </summary>
    internal static string ResolveGbaOfficialMode(WaterCartScanResult scan, string? gameCode)
    {
        if (IsGbaDacsHeader(scan.OfficialGbaHeader)) return "OfficialGbaDacs8M";
        string? hint = GbaGameCodeHint(gameCode);
        if (hint is not (null or "OfficialGbaFlash" or "OfficialGbaFlashRtc"))
            return hint;
        if (scan.DetectedGbaEepromBytes.HasValue) return "OfficialGbaEeprom";
        if (scan.DetectedGbaHardwareRtc || hint == "OfficialGbaFlashRtc")
            return "OfficialGbaFlashRtc";
        return scan.DetectedGbaSaveFlashId.HasValue ? "OfficialGbaFlash" : hint ?? "OfficialGbaSram";
    }

    // 未知游戏码保留为未知，不能把界面的默认 SRAM 选项当作已确认的芯片类型。
    private static string? GbaGameCodeHint(string? gameCode)
    {
        string code = (gameCode ?? string.Empty).Trim().ToUpperInvariant();
        string prefix3 = code.Length >= 3 ? code[..3] : string.Empty;

        // 特殊外设卡优先（陀螺仪/倾斜/太阳传感器/震动/8M DACS 无法单靠 FLASH ID 区分）
        switch (prefix3)
        {
            case "RZW": return "OfficialGbaGyroRumble";             // 瓦力欧制造 旋转
            case "KYG":
            case "KHP": return "OfficialGbaTilt";                   // 耀西万有引力 / 滚滚刺猬
            case "U3I":
            case "U32":
            case "U33": return "OfficialGbaSolarRtc";               // 我们的太阳 1/2/3
            case "V49": return "OfficialGbaRumbleSram";             // 钻地小子 Drill Dozer
            case "B69":
            case "B4K": return "OfficialGbaDacs8M";                 // 8M DACS 特殊卡
        }

        if (prefix3 is "AXV" or "AXP" or "BPE" or "B24" or "BKA")
            return "OfficialGbaFlashRtc";
        if (prefix3 is "BPR" or "BPG" || code is "PEAJ" or "PSAJ" or "PSAE")
            return "OfficialGbaFlash";
        return null;
    }

    internal static string MapGbaGameCode(string? gameCode) =>
        GbaGameCodeHint(gameCode) ?? "OfficialGbaSram";

    private static bool IsGbaDacsHeader(byte[]? header) => header is { Length: 0xC0 } &&
        header.AsSpan(0xA0, 11).SequenceEqual("NGC-HIKARU3"u8) &&
        header.AsSpan(0xAC, 4).SequenceEqual("GHTJ"u8) && header[0xBD] == 0xB3;

    internal static bool ShouldProbeGbaSaveFlash(bool scanContent, string? gameCode, byte[]? header = null)
    {
        if (!scanContent || IsGbaDacsHeader(header)) return false;
        string? hint = GbaGameCodeHint(gameCode);
        return hint is null || CartridgeModuleResolver.ResolveByLegacyMode(hint)?.SaveIo.UsesFlashSaveProtocol == true;
    }
}
