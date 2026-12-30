using System.IO;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private byte[]? gbcImageData;

    private string RtcText(string key, string chinese, string english) =>
        T("rtc", key, language.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? chinese : english);

    private GbcRtcRomInspection InspectRtcGame(byte[]? data)
    {
        try { return GbcRtcRomValidator.Inspect(data ?? []); }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException(exception.Message == "RTC_ROM_SIZE"
                ? RtcText("size_error", "RTC模式只允许一个32K～4M的GB/GBC游戏（标准MBC3最大2M，MBC30最大4M）；文件大小和头部声明的寻址大小均不能超过4M。", "RTC mode accepts one 32 KiB–4 MiB GB/GBC game (standard MBC3 up to 2 MiB, MBC30 up to 4 MiB). Neither the file nor its declared addressable size may exceed 4 MiB.")
                : RtcText("header_error", "未找到有效GB/GBC头部，请检查ROM文件。", "The GB/GBC ROM header is invalid; check the ROM file."));
        }
    }

    private string RtcHeaderNotice(GbcRtcRomInspection inspection)
    {
        if (inspection.HasMbc3Rtc)
        {
            string label = inspection.IsMbc30
                ? RtcText("detected_mbc30", "头部已识别为MBC30 RTC游戏（支持4M ROM / 64K SRAM）", "Header identifies an MBC30 RTC game (up to 4 MiB ROM / 64 KiB SRAM)")
                : RtcText("detected", "头部已识别为MBC3 RTC游戏", "Header identifies an MBC3 RTC game");
            return label + $" (0x{inspection.CartridgeType:X2})";
        }
        return RtcText("not_rtc", "提示：头部未标记当前卡型使用的MBC3 RTC（0x0F/0x10），请确认所选游戏；仍可继续导出或烧录。", "Warning: the header does not identify MBC3 RTC (0x0F/0x10) for this cartridge profile. Check the game; export/programming remain available.") + $" (0x{inspection.CartridgeType:X2})";
    }

    private byte[] BuildGbcImage()
    {
        int capacity = SelectedGbcImageCapacity();
        InspectRtcGame(gbcImageData);
        byte[] image = new byte[capacity];
        Array.Fill(image, (byte)255);
        gbcImageData!.CopyTo(image, 0);
        return image;
    }
}
