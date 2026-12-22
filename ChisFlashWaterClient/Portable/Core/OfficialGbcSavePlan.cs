using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal enum OfficialGbcMapperKind
{
    Mbc1,
    Mbc2,
    Mbc3,
    Mbc5,
    Mbc6,
    Mbc7,
    Mmm01,
    Huc1,
    Huc3,
    Tama5,
    Camera,
}

internal enum OfficialGbcRtcKind
{
    None,
    Mbc3,
    Huc3,
    Tama5,
}

/// <summary>
/// 正版 GB/GBC 卡带存档传输规划（对齐 FlashGBX 5.2.1 Mapper.py / CartridgeTypes.py）。
/// 仅描述介质、Mapper、存档长度与 RTC 尾标规则，不负责打开串口或发送命令。
/// </summary>
internal sealed record OfficialGbcSavePlan(
    ICartridgeSaveIoStrategy Io,
    OfficialGbcMapperKind Mapper,
    OfficialGbcRtcKind RtcKind,
    byte[] Header,
    int DefaultSaveBytes,
    int? HeaderSaveBytes)
{
    internal const int Mbc2Bytes = 0x200;
    internal const int Mbc6SramBytes = 0x8000;
    internal const int Mbc6FlashBytes = 0x100000;
    internal const int Mbc6TotalBytes = Mbc6SramBytes + Mbc6FlashBytes; // 0x108000
    internal const int Mbc7_2KBytes = 0x100;
    internal const int Mbc7_4KBytes = 0x200;
    internal const int Tama5Bytes = 0x20;
    internal const int CameraBytes = 0x20000;

    internal const int Mbc3RtcFooterBytes = 0x30;
    internal const int Huc3RtcFooterBytes = 0x0C;
    internal const int Tama5RtcFooterBytes = 0x28;

    internal int RtcFooterLength => RtcKind switch
    {
        OfficialGbcRtcKind.Mbc3 => Mbc3RtcFooterBytes,
        OfficialGbcRtcKind.Huc3 => Huc3RtcFooterBytes,
        OfficialGbcRtcKind.Tama5 => Tama5RtcFooterBytes,
        _ => 0,
    };

    internal bool SupportsSizeChoice => Mapper is OfficialGbcMapperKind.Mbc7;

    internal static OfficialGbcSavePlan Create(WaterCartScanResult scan, string mode)
    {
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(mode);
        if (bundle is not { Nor.IsReadOnly: true, Entry.Platform: CartridgePlatform.GB_GBC } ||
            scan.OfficialGbcHeader is not { Length: >= 0x150 } header || !scan.IsOfficialMaskRomDetected)
            throw new InvalidOperationException(ClientText.T("client", "official_select_gbc",
                "Analyze the cartridge and select its official GB/GBC mapper type."));

        OfficialGbcMapperKind mapper = ParseMapper(mode);
        byte cartType = header[0x147];
        byte ramCode = header[0x149];
        int? headerSave = ResolveHeaderSramBytes(cartType, ramCode);
        int defaultBytes = mapper switch
        {
            OfficialGbcMapperKind.Mbc2 => Mbc2Bytes,
            OfficialGbcMapperKind.Mbc6 => Mbc6TotalBytes,
            OfficialGbcMapperKind.Mbc7 => Mbc7_2KBytes,
            OfficialGbcMapperKind.Tama5 => Tama5Bytes,
            OfficialGbcMapperKind.Camera => CameraBytes,
            _ => headerSave is > 0 ? headerSave.Value : 0x8000,
        };

        OfficialGbcRtcKind rtc = mapper switch
        {
            // 仅 0x0F/0x10 真正具备 MBC3 RTC；0x11~0x13 是无 RTC 的普通 MBC3（对齐 FlashGBX 5.2.1）
            OfficialGbcMapperKind.Mbc3 when cartType is 0x0F or 0x10 => OfficialGbcRtcKind.Mbc3,
            OfficialGbcMapperKind.Huc3 => OfficialGbcRtcKind.Huc3,
            OfficialGbcMapperKind.Tama5 => OfficialGbcRtcKind.Tama5,
            _ => OfficialGbcRtcKind.None,
        };

        return new(bundle.SaveIo, mapper, rtc, header[..0x150], defaultBytes, headerSave);
    }

    internal static OfficialGbcMapperKind ParseMapper(string mode) => mode switch
    {
        "OfficialGbcMbc1" => OfficialGbcMapperKind.Mbc1,
        "OfficialGbcMbc2" => OfficialGbcMapperKind.Mbc2,
        "OfficialGbcMbc3Rtc" => OfficialGbcMapperKind.Mbc3,
        "OfficialGbcMbc5" => OfficialGbcMapperKind.Mbc5,
        "OfficialGbcMbc6" => OfficialGbcMapperKind.Mbc6,
        "OfficialGbcMbc7" => OfficialGbcMapperKind.Mbc7,
        "OfficialGbcMmm01" => OfficialGbcMapperKind.Mmm01,
        "OfficialGbcHuc1" => OfficialGbcMapperKind.Huc1,
        "OfficialGbcHuc3" => OfficialGbcMapperKind.Huc3,
        "OfficialGbcTama5" => OfficialGbcMapperKind.Tama5,
        "OfficialGbcCamera" => OfficialGbcMapperKind.Camera,
        _ => OfficialGbcMapperKind.Mbc5,
    };

    /// <summary>按 GB/GBC ROM Header 0x0149 RAM Size 字节推算 SRAM 容量（对齐 FlashGBX CartridgeTypes.DmgSaveTypes）。</summary>
    internal static int? ResolveHeaderSramBytes(byte cartType, byte ramCode)
    {
        if (cartType is 0x05 or 0x06) return Mbc2Bytes;
        if (cartType == 0x20) return Mbc6TotalBytes;
        if (cartType == 0x22) return Mbc7_2KBytes;
        if (cartType == 0xFD) return Tama5Bytes;
        if (cartType == 0xFC) return CameraBytes;
        return ramCode switch
        {
            0x01 => 0x800,   // 2 KiB (16 Kbit)
            0x02 => 0x2000,  // 8 KiB (64 Kbit)
            0x03 => 0x8000,  // 32 KiB (256 Kbit)
            0x04 => 0x20000, // 128 KiB (1 Mbit)
            0x05 => 0x10000, // 64 KiB (512 Kbit, MBC30)
            _ => null,
        };
    }

    internal void CheckHeader(ReadOnlySpan<byte> current)
    {
        if (current.Length < 0x150 || !current.Slice(0x100, 0x50).SequenceEqual(Header.AsSpan(0x100, 0x50)))
            throw OfficialGbaSavePlan.Changed();
    }

    internal int ResolveExportLength(int? requested)
    {
        int length = requested is > 0 ? requested.Value : DefaultSaveBytes;
        CheckSize(length);
        return length;
    }

    internal void CheckSize(int bytes)
    {
        bool valid = Mapper switch
        {
            OfficialGbcMapperKind.Mbc2 => bytes == Mbc2Bytes,
            OfficialGbcMapperKind.Mbc6 => bytes == Mbc6TotalBytes,
            OfficialGbcMapperKind.Mbc7 => bytes is Mbc7_2KBytes or Mbc7_4KBytes,
            OfficialGbcMapperKind.Tama5 => bytes == Tama5Bytes,
            OfficialGbcMapperKind.Camera => bytes == CameraBytes,
            _ => bytes is 0x800 or 0x2000 or 0x8000 or 0x10000 or 0x20000,
        };
        if (!valid)
        {
            string expected = Mapper switch
            {
                OfficialGbcMapperKind.Mbc2 => "512",
                OfficialGbcMapperKind.Mbc6 => "1081344 (1.03 MiB)",
                OfficialGbcMapperKind.Mbc7 => "256 / 512",
                OfficialGbcMapperKind.Tama5 => "32",
                OfficialGbcMapperKind.Camera => "131072",
                _ => "2048 / 8192 / 32768 / 65536 / 131072",
            };
            throw new InvalidDataException(ClientText.Tf("client", "official_length_mismatch",
                "Save length mismatch. Expected {0} bytes, got {1}.", expected, bytes));
        }
    }

    /// <summary>按 FlashGBX 5.2.1 格式从导入 .sav 尾部拆分 MBC3(48/44B)、HuC-3(12B) 或 TAMA5(40B) RTC 尾标。</summary>
    internal bool TrySplitRtcFooter(byte[] source, out byte[] rawSave, out Mbc3RtcFooter? mbc3Rtc, out byte[]? rawRtcFooter)
    {
        mbc3Rtc = null;
        rawRtcFooter = null;
        switch (RtcKind)
        {
            case OfficialGbcRtcKind.Mbc3:
                if (RtcSaveFooterCodec.TryParseMbc3(source, out int mbc3RawLen, out var parsedMbc3))
                {
                    rawSave = source[..mbc3RawLen];
                    mbc3Rtc = parsedMbc3;
                    return true;
                }
                break;

            case OfficialGbcRtcKind.Huc3:
                if (source.Length > Huc3RtcFooterBytes)
                {
                    int rawLen = source.Length - Huc3RtcFooterBytes;
                    if (rawLen is 0x800 or 0x2000 or 0x8000 or 0x10000 or 0x20000)
                    {
                        rawSave = source[..rawLen];
                        rawRtcFooter = source[rawLen..];
                        return true;
                    }
                }
                break;

            case OfficialGbcRtcKind.Tama5:
                if (source.Length == Tama5Bytes + Tama5RtcFooterBytes)
                {
                    rawSave = source[..Tama5Bytes];
                    rawRtcFooter = source[Tama5Bytes..];
                    return true;
                }
                break;
        }
        rawSave = source;
        return false;
    }
}
