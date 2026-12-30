using System.Runtime.CompilerServices;
using SkiaSharp;

namespace ChisFlash.Rendering;

internal static class SkiaSessionGraphicsInitializer
{
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Init() => SessionGraphics.Backend = SkiaSessionGraphicsBackend.Instance;
#pragma warning restore CA2255
}

// 统一封装 SkiaSharp 2.88（Desktop）与 3.119（Android 16 KB 页对齐）的差异，供 ChisFlash.Session 调用。
internal sealed class SkiaSessionGraphicsBackend : ISessionGraphicsBackend
{
    internal static SkiaSessionGraphicsBackend Instance { get; } = new();

    private SkiaSessionGraphicsBackend()
    {
    }

    public (int Width, int Height, uint[] ArgbPixels) DecodeImageFile(string path)
    {
        using var bitmap = SKBitmap.Decode(path)
            ?? throw new InvalidDataException(
                ChisFlashWaterClient.Services.LocalizedText.Tf(
                    "error",
                    "image_decode_failed",
                    "Failed to decode image file: {0}",
                    Path.GetFileName(path)));
        return (bitmap.Width, bitmap.Height, ExtractArgb(bitmap));
    }

    public uint[] FitOnWhiteCanvas(int srcWidth, int srcHeight, uint[] srcArgb, int dstWidth, int dstHeight)
    {
        using var src = CreateBitmap(srcWidth, srcHeight, srcArgb);
        using var dst = new SKBitmap(dstWidth, dstHeight);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.White);
        float scale = Math.Min((float)dstWidth / srcWidth, (float)dstHeight / srcHeight);
        int w = Math.Max(1, (int)Math.Round(srcWidth * scale));
        int h = Math.Max(1, (int)Math.Round(srcHeight * scale));
#if CHIS_ANDROID
        using var image = SKImage.FromBitmap(src);
        canvas.DrawImage(image, SKRect.Create((dstWidth - w) / 2, (dstHeight - h) / 2, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
#else
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(src, SKRect.Create((dstWidth - w) / 2, (dstHeight - h) / 2, w, h), paint);
#endif
        return ExtractArgb(dst);
    }

    public byte[] EncodePng(int width, int height, uint[] argbPixels)
    {
        using var bitmap = CreateBitmap(width, height, argbPixels);
        return EncodeBitmapPng(bitmap);
    }

    public bool CanOpenFontFile(string fontPath)
    {
        using var tf = SKTypeface.FromFile(fontPath);
        return tf is not null;
    }

    public Dictionary<int, byte[]?> RasterizeFontGlyphs(
        string? fontPath,
        IReadOnlyList<int> codepoints,
        int glyphSizePx,
        int glyphBytes,
        int rowBytes,
        float[] candidateSizes)
    {
        using var loadedFace = fontPath is not null
            ? SKTypeface.FromFile(fontPath)
                ?? throw new InvalidDataException(
                    ChisFlashWaterClient.Services.LocalizedText.Tf(
                        "error",
                        "font_open_failed",
                        "Failed to open font: {0}",
                        Path.GetFileName(fontPath)))
            : null;
        var face = loadedFace ?? SKTypeface.Default;
        var result = new Dictionary<int, byte[]?>(codepoints.Count);
        foreach (int code in codepoints)
        {
            if (code is >= 0 and <= ushort.MaxValue)
            {
                result[code] = RasterizeSingleGlyph(face, code, glyphSizePx, glyphBytes, rowBytes, candidateSizes);
            }
        }
        return result;
    }

    private static byte[]? RasterizeSingleGlyph(
        SKTypeface face,
        int code,
        int size,
        int glyphBytes,
        int rowBytes,
        float[] candidateSizes)
    {
        var bits = new byte[glyphBytes];
        if (code == 32) return bits;
        if (!face.ContainsGlyph(code)) return null;
        string text = char.ConvertFromUtf32(code);
#if CHIS_ANDROID
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
        using var pixels = new SKBitmap(size, size);
        using var canvas = new SKCanvas(pixels);
        foreach (float scale in candidateSizes)
        {
            using var font = new SKFont(face, scale);
            font.MeasureText(text, out var bounds, paint);
            if (bounds.Width > size || bounds.Height > size) continue;
            canvas.Clear(SKColors.Black);
            canvas.DrawText(text, -bounds.Left, size - bounds.Bottom, SKTextAlign.Left, font, paint);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (pixels.GetPixel(x, y).Red > 128) SetGlyphPixel(bits, size, rowBytes, x, y);
            if (bits.Any(b => b != 0)) return bits;
        }
#else
        using var paint = new SKPaint { Typeface = face, Color = SKColors.White, IsAntialias = false };
        using var pixels = new SKBitmap(size, size);
        using var canvas = new SKCanvas(pixels);
        foreach (float scale in candidateSizes)
        {
            paint.TextSize = scale;
            var bounds = new SKRect();
            paint.MeasureText(text, ref bounds);
            if (bounds.Width > size || bounds.Height > size) continue;
            canvas.Clear(SKColors.Black);
            canvas.DrawText(text, -bounds.Left, size - bounds.Bottom, paint);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (pixels.GetPixel(x, y).Red > 128) SetGlyphPixel(bits, size, rowBytes, x, y);
            if (bits.Any(b => b != 0)) return bits;
        }
#endif
        return null;
    }

    private static void SetGlyphPixel(byte[] glyph, int glyphSizePx, int rowBytes, int x, int y)
    {
        if (x < 0 || y < 0 || x >= glyphSizePx || y >= glyphSizePx) return;
        int offset = (y * rowBytes) + (x >> 3);
        glyph[offset] |= (byte)(0x80 >> (x & 0x07));
    }

    public byte[] RenderGbaCoverPreviewPng(
        bool simplifiedHeader,
        int totalCount,
        int selectedIndex,
        int firstIndex,
        IReadOnlyList<(string Title, uint[]? Cover56x56Argb)> visibleSlots)
    {
        using var image = new SKBitmap(240, 160);
        using var canvas = new SKCanvas(image);
        uint[] colors = [0xffe74c5b, 0xfff08c46, 0xffe3b341, 0xff42a96b, 0xff2fa9b8];
        string header = simplifiedHeader ? "CHIS" : "ChisFlash";
        string counter = $"{(totalCount == 0 ? 0 : selectedIndex + 1):000}/{totalCount:000}";
#if CHIS_ANDROID
        using var font = new SKFont(SKTypeface.Default, 10);
        using var ink = new SKPaint { Color = new SKColor(24, 26, 30), IsAntialias = true };
        canvas.Clear(new SKColor(247, 248, 250));
        canvas.DrawText(header, 9, 14, SKTextAlign.Left, font, ink);
        canvas.DrawText(counter, 189, 14, SKTextAlign.Left, font, ink);
        for (int offset = 0; offset < visibleSlots.Count; offset++)
        {
            int i = firstIndex + offset;
            var (title, coverArgb) = visibleSlots[offset];
            int x = 7 + offset * 57;
            if (i == selectedIndex)
            {
                ink.Color = new SKColor(24, 154, 211);
                canvas.DrawRect(x - 2, 42, 60, 60, ink);
                canvas.DrawText(title, 9, 31, SKTextAlign.Left, font, ink);
            }
            ink.Color = new SKColor(colors[i % colors.Length]);
            canvas.DrawRect(x, 44, 56, 56, ink);
            if (coverArgb is not null)
            {
                using var coverBmp = CreateBitmap(56, 56, coverArgb);
                using var coverImg = SKImage.FromBitmap(coverBmp);
                canvas.DrawImage(coverImg, x, 44);
            }
            else
            {
                ink.Color = SKColors.White;
                canvas.DrawText(title[..Math.Min(8, title.Length)], x + 28, 75, SKTextAlign.Center, font, ink);
            }
        }
        ink.Color = new SKColor(216, 219, 224);
        canvas.DrawRect(7, 143, 226, 1, ink);
        ink.Color = new SKColor(45, 66, 80);
        canvas.DrawText("L / R", 10, 155, SKTextAlign.Left, font, ink);
        canvas.DrawText("A   START", 182, 155, SKTextAlign.Left, font, ink);
#else
        using var ink = new SKPaint { Color = new SKColor(24, 26, 30), TextSize = 10, IsAntialias = true };
        canvas.Clear(new SKColor(247, 248, 250));
        canvas.DrawText(header, 9, 14, ink);
        canvas.DrawText(counter, 189, 14, ink);
        for (int offset = 0; offset < visibleSlots.Count; offset++)
        {
            int i = firstIndex + offset;
            var (title, coverArgb) = visibleSlots[offset];
            int x = 7 + offset * 57;
            if (i == selectedIndex)
            {
                ink.Color = new SKColor(24, 154, 211);
                canvas.DrawRect(x - 2, 42, 60, 60, ink);
                canvas.DrawText(title, 9, 31, ink);
            }
            ink.Color = new SKColor(colors[i % colors.Length]);
            canvas.DrawRect(x, 44, 56, 56, ink);
            if (coverArgb is not null)
            {
                using var coverBmp = CreateBitmap(56, 56, coverArgb);
                canvas.DrawBitmap(coverBmp, x, 44);
            }
            else
            {
                ink.Color = SKColors.White;
                ink.TextAlign = SKTextAlign.Center;
                canvas.DrawText(title[..Math.Min(8, title.Length)], x + 28, 75, ink);
                ink.TextAlign = SKTextAlign.Left;
            }
        }
        ink.Color = new SKColor(216, 219, 224);
        canvas.DrawRect(7, 143, 226, 1, ink);
        ink.Color = new SKColor(45, 66, 80);
        canvas.DrawText("L / R", 10, 155, ink);
        canvas.DrawText("A   START", 182, 155, ink);
#endif
        return EncodeBitmapPng(image);
    }

    public byte[] RenderInfoCardPng(
        int width,
        int height,
        string badge,
        string title,
        string subtitle,
        string footer)
    {
        using var image = new SKBitmap(width, height);
        using var canvas = new SKCanvas(image);
        canvas.Clear(new SKColor(24, 32, 44));
        using var paint = new SKPaint { IsAntialias = true };

        paint.Color = new SKColor(38, 128, 196);
        canvas.DrawRect(0, 0, width, 24, paint);

        paint.Color = new SKColor(68, 86, 108);
        canvas.DrawRect(10, 38, width - 20, height - 68, paint);
        paint.Color = new SKColor(32, 43, 58);
        canvas.DrawRect(11, 39, width - 22, height - 70, paint);

        string safeTitle = title.Length > 20 ? title[..19] + "…" : title;
#if CHIS_ANDROID
        using var smallFont = new SKFont(SKTypeface.Default, 10);
        using var titleFont = new SKFont(SKTypeface.Default, 12);
        paint.Color = SKColors.White;
        canvas.DrawText(badge, 8, 16, SKTextAlign.Left, smallFont, paint);
        canvas.DrawText(safeTitle, width / 2f, height / 2f - 2, SKTextAlign.Center, titleFont, paint);
        paint.Color = new SKColor(168, 186, 208);
        canvas.DrawText(subtitle, width / 2f, height / 2f + 16, SKTextAlign.Center, smallFont, paint);
        paint.Color = new SKColor(110, 200, 160);
        canvas.DrawText(footer, width / 2f, height - 10, SKTextAlign.Center, smallFont, paint);
#else
        paint.TextSize = 10;
        paint.Color = SKColors.White;
        paint.TextAlign = SKTextAlign.Left;
        canvas.DrawText(badge, 8, 16, paint);
        paint.TextSize = 12;
        paint.TextAlign = SKTextAlign.Center;
        canvas.DrawText(safeTitle, width / 2f, height / 2f - 2, paint);
        paint.TextSize = 10;
        paint.Color = new SKColor(168, 186, 208);
        canvas.DrawText(subtitle, width / 2f, height / 2f + 16, paint);
        paint.Color = new SKColor(110, 200, 160);
        canvas.DrawText(footer, width / 2f, height - 10, paint);
#endif
        return EncodeBitmapPng(image);
    }

    private static uint[] ExtractArgb(SKBitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        var result = new uint[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                var c = bitmap.GetPixel(x, y);
                result[row + x] = ((uint)c.Alpha << 24) | ((uint)c.Red << 16) | ((uint)c.Green << 8) | c.Blue;
            }
        }
        return result;
    }

    private static SKBitmap CreateBitmap(int width, int height, uint[] argbPixels)
    {
        var bitmap = new SKBitmap(width, height);
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                uint px = argbPixels[row + x];
                bitmap.SetPixel(x, y, new SKColor(
                    (byte)(px >> 16),
                    (byte)(px >> 8),
                    (byte)px,
                    (byte)(px >> 24)));
            }
        }
        return bitmap;
    }

    private static byte[] EncodeBitmapPng(SKBitmap bitmap)
    {
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
