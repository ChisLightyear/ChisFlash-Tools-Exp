using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private void FinishLegacyRomSectorErase(long start, int bytes)
    {
        FinishLandscapeErase(start, bytes);
        AdvanceMeasuredProgress(bytes, 1);
    }

    private static int GetProgressSectorSize(NorGeometryInfo geometry) =>
        geometry.SectorSizeBytes > 0
            ? geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;

    private static int CountRewriteSectorProgressUnits(byte[] sectorData) =>
        IsAllBytes(sectorData, 0xFF) ? 1 : 2;

    private static long CountRewriteSectorProgressWorkBytes(byte[] sectorData, NorGeometryInfo geometry) =>
        (long)GetProgressSectorSize(geometry) * CountRewriteSectorProgressUnits(sectorData);

    private static int CountRewriteRangeProgressUnits(byte[] rangeData, NorGeometryInfo geometry)
    {
        int sectorSize = GetProgressSectorSize(geometry);
        if (rangeData.Length == 0 || rangeData.Length % sectorSize != 0)
        {
            return 0;
        }

        int totalUnits = 0;
        for (int offset = 0; offset < rangeData.Length; offset += sectorSize)
        {
            byte[] sectorData = rangeData.AsSpan(offset, sectorSize).ToArray();
            totalUnits += CountRewriteSectorProgressUnits(sectorData);
        }

        return totalUnits;
    }

    private static long CountRewriteRangeProgressWorkBytes(byte[] rangeData, NorGeometryInfo geometry)
    {
        int sectorSize = GetProgressSectorSize(geometry);
        if (rangeData.Length == 0 || rangeData.Length % sectorSize != 0)
        {
            return 0;
        }

        long totalBytes = 0;
        for (int offset = 0; offset < rangeData.Length; offset += sectorSize)
        {
            byte[] sectorData = rangeData.AsSpan(offset, sectorSize).ToArray();
            totalBytes += CountRewriteSectorProgressWorkBytes(sectorData, geometry);
        }

        return totalBytes;
    }

    private static int CountSegmentProgressUnits(WaterNorWriteSegment segment, NorGeometryInfo geometry)
    {
        int sectorSize = GetProgressSectorSize(geometry);
        if (segment.Data.Length == 0 || segment.Data.Length % sectorSize != 0)
        {
            return 0;
        }

        int sectorCount = segment.Data.Length / sectorSize;
        return segment.EraseOnly
            ? sectorCount
            : sectorCount * 2;
    }

    private static long CountSegmentProgressWorkBytes(WaterNorWriteSegment segment, NorGeometryInfo geometry) =>
        (long)GetProgressSectorSize(geometry) * CountSegmentProgressUnits(segment, geometry);

    private string BuildProgressDetailText(string label, string phaseKey, string phaseFallback)
    {
        string phaseText = T("value", phaseKey, phaseFallback);
        return string.Format(CultureInfo.CurrentCulture, "{0} | {1}", phaseText, label);
    }
}
