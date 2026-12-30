using ChisFlash.Rendering;
using GbaMultiMenuBuilder.Services;

namespace GbaMultiMenuBuilder.Services
{
    internal static partial class GbcFontService
    {
        internal static string? SelectedFont { get; set; }
        private static string ExternalFontBaseDirectory =>
            ChisFlashWaterClient.Services.AppAssetPaths.IsMacAppBundle
                ? ChisFlashWaterClient.Services.AppAssetPaths.UserMutableDataDirectory
                : AppContext.BaseDirectory;
        public static string GetBuiltInFontsDirectory() => Path.Combine(ExternalFontBaseDirectory, "Assets", "Fonts");

        private static IEnumerable<string> EnumerateBuiltInFontDirectories()
        {
            if (SelectedFont is { } path && Path.GetDirectoryName(path) is { Length: > 0 } directory)
                yield return directory;
            yield return GetBuiltInFontsDirectory();
            yield return Path.Combine(ExternalFontBaseDirectory, "fonts");
            if (ChisFlashWaterClient.Services.AppAssetPaths.IsMacAppBundle)
            {
                yield return ChisFlashWaterClient.Services.AppAssetPaths.ResolveBundledPath("Assets", "Fonts");
                yield return Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
            }
        }

        public static GbcFontGlyphCacheResult BuildGlyphCacheDetailed(IEnumerable<int> codepoints, string fontPath)
        {
            var format = DetectBitmapFormat(fontPath);
            var ordered = codepoints.Distinct().Order().ToArray();
            var glyphs = new Dictionary<int, byte[]>(ordered.Length);
            var missing = new List<ushort>();
            bool isTtf = IsTtfFile(fontPath);
            var bdf = isTtf ? null : LoadAllBdfGlyphs(fontPath);
            Dictionary<int, byte[]?>? ttfRendered = isTtf
                ? SessionGraphics.RequireBackend().RasterizeFontGlyphs(
                    fontPath,
                    ordered,
                    format.GlyphSizePx,
                    format.GlyphBytes,
                    format.RowBytes,
                    GetCandidateRenderSizes(format.GlyphSizePx))
                : null;

            foreach (int code in ordered)
            {
                byte[]? result = null;
                if (code is >= 0 and <= ushort.MaxValue)
                {
                    if (ttfRendered is not null)
                        ttfRendered.TryGetValue(code, out result);
                    else if (bdf!.TryGetValue((ushort)code, out var glyph))
                        result = RenderBdfGlyphBitmapBytes(glyph, format);
                    else if (code is >= 32 and <= 126)
                        result = RenderGdiAsciiGlyph(code, format);
                    if (result is null) missing.Add((ushort)code);
                }
                glyphs[code] = result ?? CreateFallbackGbcGlyphBitmap(format.GlyphSizePx);
            }
            return new(glyphs, format, missing.ToArray());
        }

        private static byte[] RenderGdiAsciiGlyph(int code, GbcFontBitmapFormat format)
        {
            var rendered = SessionGraphics.RequireBackend().RasterizeFontGlyphs(
                fontPath: null,
                [code],
                format.GlyphSizePx,
                format.GlyphBytes,
                format.RowBytes,
                GetCandidateRenderSizes(format.GlyphSizePx));
            return rendered.TryGetValue(code, out var bits) && bits is not null
                ? bits
                : CreateFallbackGbcGlyphBitmap(format.GlyphSizePx);
        }
    }
}

namespace GbaMultiMenuBuilder.Fc
{
    public static partial class FcTitleRenderer
    {
        private static void CacheOutlineGlyphs(string path, int[] needed, GbcFontGlyphCacheResult rendered)
        {
            foreach (int code in needed)
            {
                Glyphs[code] = rendered.Glyphs[code];
                if (code != 0xB7 && (code > ushort.MaxValue || rendered.MissingCodepoints.Contains((ushort)code)))
                    Missing.Add(code);
            }
        }
    }
}
