using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private bool gbaIncludeCartGameInDraft;

    private bool SupportsGbaCardMode() => GetSelectedBeggarCartMode() == BeggarCartMode.Gba &&
        GetSelectedBurnProfileMode() is not (BurnProfileMode.ChisFlash10 or BurnProfileMode.FcMbcx) &&
        !IsGbcRawImageMode() && !IsGbcProfileUnselected() && !IsMbc5FixedSlotMode() &&
        currentScanResult?.IsBeggarMaxGbcMode != true;

    private static bool IsSingleGameOnlyGbaScan(WaterCartScanResult? scan) => scan is { NoCartridgeDetected: false, IsBeggarMaxGbcMode: false, IsChm1: false, IsChwq: false, StandardWaterLinkId: null } &&
        (scan.IsOfficialMaskRomDetected || WaterCartScanner.IsSingleGameGbaNor(scan.NorId));

    private bool IsGbaConversionDraft() => SupportsGbaCardMode() && !IsGbaMulticartUnavailable() && gbaDraftMenu is not null &&
        (gbaMenuRemoved || !HasScannedGbaMulticart());

    private string GbaCardText(string key, string chinese, string english) =>
        T("gba_card", key, language.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? chinese : english);

    private static int KnownGbaSourceLength(WaterCartEntry? source)
    {
        if (source?.MenuItem is { RomSizeBlocks: > 0 } item)
            return item.RomSizeBlocks * WaterRomImportPlanner.BlockSizeBytes;
        if (source?.WlRecord is { } record)
            return record.LogicalBucketCount * GbaCardWritePlan.HeadBytes;
        return source?.AllocatedSizeBytesOverride ?? 0;
    }

    private int GetGbaPreservationLength()
    {
        var source = GetGbaSingleGame();
        if (source is null) return 0;
        int known = KnownGbaSourceLength(source);
        if (known > 0) return known;
        // 裸 GBA 头没有长度字段。按单游戏寻址窗口预留，到下一游戏头或已知卡尾为止。
        int limit = ChisFlash10Image.CapacityBytes;
        if (currentScanResult is { } scan)
        {
            if (!scan.Geometry.IsCfiWindowBlank && scan.Geometry.DeviceSizeBytes > 0)
                limit = Math.Min(limit, scan.Geometry.DeviceSizeBytes);
            foreach (var game in scan.Games)
                if (game.StartBucket > 0)
                    limit = (int)Math.Min(limit, (long)game.StartBucket * GbaCardWritePlan.HeadBytes);
        }
        return limit;
    }
}
