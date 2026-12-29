using SkiaSharp;
using GbaMultiMenuBuilder.Services;

namespace GbaMultiMenuBuilder.Services
{
    internal static partial class GbcFontService
    {
        internal static string? SelectedFont { get; set; }
        private static string ExternalFontBaseDirectory => AppContext.BaseDirectory;
        public static string GetBuiltInFontsDirectory() => Path.Combine(ExternalFontBaseDirectory, "Assets", "Fonts");

        private static IEnumerable<string> EnumerateBuiltInFontDirectories()
        {
            if (SelectedFont is { } path && Path.GetDirectoryName(path) is { Length: > 0 } directory)
                yield return directory;
            yield return GetBuiltInFontsDirectory();
            yield return Path.Combine(ExternalFontBaseDirectory, "fonts");
        }

        public static GbcFontGlyphCacheResult BuildGlyphCacheDetailed(IEnumerable<int> codepoints, string fontPath)
        {
            var format = DetectBitmapFormat(fontPath);
            var glyphs = new Dictionary<int, byte[]>();
            var missing = new List<ushort>();
            var bdf = IsTtfFile(fontPath) ? null : LoadAllBdfGlyphs(fontPath);
            using var typeface = bdf is null ? SKTypeface.FromFile(fontPath)
                ?? throw new InvalidDataException(ChisFlashWaterClient.Services.LocalizedText.Tf("error", "font_open_failed", "Failed to open font: {0}", Path.GetFileName(fontPath))) : null;
            foreach (int code in codepoints.Distinct().Order())
            {
                byte[]? result = null;
                if (code is >= 0 and <= ushort.MaxValue)
                {
                    if (typeface is not null)
                        result = Rasterize(typeface, code, format);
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

        private static byte[] RenderGdiAsciiGlyph(int code, GbcFontBitmapFormat format) =>
            Rasterize(SKTypeface.Default, code, format) ?? CreateFallbackGbcGlyphBitmap(format.GlyphSizePx);

        private static byte[]? Rasterize(SKTypeface face, int code, GbcFontBitmapFormat format)
        {
            int size = format.GlyphSizePx;
            var bits = new byte[format.GlyphBytes];
            if (code == 32) return bits;
            if (!face.ContainsGlyph(code)) return null;
            string text = char.ConvertFromUtf32(code);
#if CHIS_ANDROID
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
            using var pixels = new SKBitmap(size, size);
            using var canvas = new SKCanvas(pixels);
            foreach (float scale in GetCandidateRenderSizes(size))
            {
                using var font = new SKFont(face, scale);
                font.MeasureText(text, out var bounds, paint);
                if (bounds.Width > size || bounds.Height > size) continue;
                canvas.Clear(SKColors.Black);
                canvas.DrawText(text, -bounds.Left, size - bounds.Bottom, SKTextAlign.Left, font, paint);
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    if (pixels.GetPixel(x, y).Red > 128) SetGlyphPixel(bits, format, x, y);
                if (bits.Any(b => b != 0)) return bits;
            }
#else
            using var paint = new SKPaint { Typeface = face, Color = SKColors.White, IsAntialias = false };
            using var pixels = new SKBitmap(size, size);
            using var canvas = new SKCanvas(pixels);
            foreach (float scale in GetCandidateRenderSizes(size))
            {
                paint.TextSize = scale;
                var bounds = new SKRect();
                paint.MeasureText(text, ref bounds);
                if (bounds.Width > size || bounds.Height > size) continue;
                canvas.Clear(SKColors.Black);
                canvas.DrawText(text, -bounds.Left, size - bounds.Bottom, paint);
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    if (pixels.GetPixel(x, y).Red > 128) SetGlyphPixel(bits, format, x, y);
                if (bits.Any(b => b != 0)) return bits;
            }
#endif
            return null;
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
