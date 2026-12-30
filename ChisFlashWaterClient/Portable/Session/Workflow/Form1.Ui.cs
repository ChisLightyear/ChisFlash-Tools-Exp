using System.Globalization;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;
using ClientAppConfigService = ChisFlashWaterClient.Services.AppConfigService;
using ClientUiLanguage = ChisFlashWaterClient.Services.UiLanguage;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private static Bitmap? DecodeGbaMenuCover(
        GbaMenuFirstScreenPreviewInfo preview,
        MenuItemConfigInfo item,
        Color[] palette)
    {
        const int coverWidth = 56;
        const int coverHeight = 56;
        if ((item.CoverFlags & 1) == 0 ||
            !preview.CoverPixelsByIndex.TryGetValue(item.CoverIndex, out byte[]? pixels) ||
            pixels.Length != coverWidth * coverHeight)
        {
            return null;
        }

        Bitmap cover = new(coverWidth, coverHeight);
        for (int y = 0; y < coverHeight; y++)
        {
            for (int x = 0; x < coverWidth; x++)
            {
                cover.SetPixel(x, y, palette[pixels[y * coverWidth + x]]);
            }
        }

        return cover;
    }

    private static Color[] BuildGbaPreviewCoverPalette(GbaMenuFirstScreenPreviewInfo preview)
    {
        Color[] palette = Enumerable.Repeat(Color.White, 256).ToArray();
        int colorCount = Math.Min(preview.PaletteData.Length / 2, 256 - preview.PaletteBase);
        for (int index = 0; index < colorCount; index++)
        {
            int offset = index * 2;
            ushort rgb555 = (ushort)(preview.PaletteData[offset] | (preview.PaletteData[offset + 1] << 8));
            palette[preview.PaletteBase + index] = Color.FromArgb(
                ExpandRgb555Component(rgb555 & 0x1F),
                ExpandRgb555Component((rgb555 >> 5) & 0x1F),
                ExpandRgb555Component((rgb555 >> 10) & 0x1F));
        }

        return palette;
    }

    private static int ExpandRgb555Component(int value) => (value << 3) | (value >> 2);

    private static GbaMenuCoverPackBuildResult BuildStagedGbaCoverPack(
        IReadOnlyList<MenuItemConfigInfo> items,
        IReadOnlyList<Bitmap?> covers,
        IReadOnlyDictionary<int, string> gameCodesByBucket)
    {
        List<GbaMenuCoverSource> sources = [];
        for (int index = 0; index < items.Count; index++)
        {
            if (covers[index] is not Bitmap cover)
            {
                continue;
            }
            if (sources.Count >= GbaMenuCoverPackBuilder.MaxCoverCount)
            {
                break;
            }
            string gameCode = gameCodesByBucket.TryGetValue(items[index].StartBucket, out string? code)
                ? code
                : "UNKN";
            sources.Add(new GbaMenuCoverSource(gameCode, cover));
        }

        if (sources.Count == 0)
        {
            Bitmap placeholder = new(GbaMenuCoverPackBuilder.CoverWidth, GbaMenuCoverPackBuilder.CoverHeight);
            using (Graphics graphics = Graphics.FromImage(placeholder))
            {
                graphics.Clear(Color.White);
            }
            sources.Add(new GbaMenuCoverSource("UNKN", placeholder));
            try
            {
                return GbaMenuCoverPackBuilder.Build(sources);
            }
            finally
            {
                placeholder.Dispose();
            }
        }
        return GbaMenuCoverPackBuilder.Build(sources);
    }

    private static void AssignPackedCoverIndexes(
        IReadOnlyList<MenuItemConfigInfo> items,
        IReadOnlyList<Bitmap?> covers)
    {
        byte packedIndex = 0;
        for (int index = 0; index < items.Count; index++)
        {
            if (covers[index] is null || packedIndex >= GbaMenuCoverPackBuilder.MaxCoverCount)
            {
                items[index].CoverIndex = 0xFF;
                items[index].CoverFlags = 0;
                continue;
            }

            items[index].CoverIndex = packedIndex++;
            items[index].CoverFlags = 1;
        }
    }
}
