using SkiaSharp;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    internal byte[]? PreviewPng(int selected)
    {
        if (!HasMenu || IsFixed) return null;
        if (IsGb) return PreviewGameBoy();
        if (menuSelection != GbaMenuSelection.Legacy) return PreviewCovers(selected);
        ReadOnlySpan<byte> pixels = currentScanResult?.MenuBackgroundBitmapData;
        ReadOnlySpan<byte> palette = currentScanResult?.MenuBackgroundPaletteData;
        if (gbaDraftMenu is not null)
        {
            if (!GbaMenuBackgroundLocator.TryFind(gbaDraftMenu, out int start)) return null;
            pixels = gbaDraftMenu.AsSpan(start, GbaMenuBackgroundLocator.BitmapBytes);
            palette = gbaDraftMenu.AsSpan(start + pixels.Length, GbaMenuBackgroundLocator.PaletteBytes);
        }
        if (pixels.Length != 240 * 160 || palette.Length != 512) return null;
        using var bitmap = new SKBitmap(240, 160);
        var colors = new SKColor[256];
        for (int i = 0; i < colors.Length; i++)
        {
            int color = palette[i * 2] | palette[i * 2 + 1] << 8;
            colors[i] = new SKColor((byte)((color & 31) * 255 / 31), (byte)(((color >> 5) & 31) * 255 / 31),
                (byte)(((color >> 10) & 31) * 255 / 31));
        }
        for (int i = 0; i < pixels.Length; i++) bitmap.SetPixel(i % 240, i / 240, colors[pixels[i]]);
        return Encode(bitmap);
    }

    private byte[] PreviewCovers(int selected)
    {
        using var image = new SKBitmap(240, 160);
        using var canvas = new SKCanvas(image);
#if CHIS_ANDROID
        using var font = new SKFont(SKTypeface.Default, 10);
        using var ink = new SKPaint { Color = new SKColor(24, 26, 30), IsAntialias = true };
        canvas.Clear(new SKColor(247, 248, 250));
        canvas.DrawText(menuSelection == GbaMenuSelection.Simplified ? "CHIS" : "ChisFlash", 9, 14, SKTextAlign.Left, font, ink);
        selected = Math.Clamp(selected, 0, Math.Max(0, workspaceRows.Count - 1));
        canvas.DrawText($"{(workspaceRows.Count == 0 ? 0 : selected + 1):000}/{workspaceRows.Count:000}", 189, 14, SKTextAlign.Left, font, ink);
        int first = Math.Clamp(selected - 2, 0, Math.Max(0, workspaceRows.Count - 4));
        uint[] colors = [0xffe74c5b, 0xfff08c46, 0xffe3b341, 0xff42a96b, 0xff2fa9b8];
        for (int i = first; i < Math.Min(first + 4, workspaceRows.Count); i++)
        {
            var row = workspaceRows[i];
            string title = GetWorkspaceRowDisplayTitle(row);
            int x = 7 + (i - first) * 57;
            if (i == selected)
            {
                ink.Color = new SKColor(24, 154, 211);
                canvas.DrawRect(x - 2, 42, 60, 60, ink);
                canvas.DrawText(title, 9, 31, SKTextAlign.Left, font, ink);
            }
            ink.Color = new SKColor(colors[i % colors.Length]);
            canvas.DrawRect(x, 44, 56, 56, ink);
            using var cover = ReadCover(row);
            if (cover is not null) canvas.DrawBitmap(cover.Pixels, x, 44);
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
        canvas.DrawText(menuSelection == GbaMenuSelection.Simplified ? "CHIS" : "ChisFlash", 9, 14, ink);
        selected = Math.Clamp(selected, 0, Math.Max(0, workspaceRows.Count - 1));
        canvas.DrawText($"{(workspaceRows.Count == 0 ? 0 : selected + 1):000}/{workspaceRows.Count:000}", 189, 14, ink);
        int first = Math.Clamp(selected - 2, 0, Math.Max(0, workspaceRows.Count - 4));
        uint[] colors = [0xffe74c5b, 0xfff08c46, 0xffe3b341, 0xff42a96b, 0xff2fa9b8];
        for (int i = first; i < Math.Min(first + 4, workspaceRows.Count); i++)
        {
            var row = workspaceRows[i];
            string title = GetWorkspaceRowDisplayTitle(row);
            int x = 7 + (i - first) * 57;
            if (i == selected)
            {
                ink.Color = new SKColor(24, 154, 211);
                canvas.DrawRect(x - 2, 42, 60, 60, ink);
                canvas.DrawText(title, 9, 31, ink);
            }
            ink.Color = new SKColor(colors[i % colors.Length]);
            canvas.DrawRect(x, 44, 56, 56, ink);
            using var cover = ReadCover(row);
            if (cover is not null) canvas.DrawBitmap(cover.Pixels, x, 44);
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
        return Encode(image);
    }

    private Bitmap? ReadCover(WorkspaceListRow row)
    {
        if (row.CoverClearedOverride || row.PendingItem?.CoverCleared == true)
            return null;
        if ((row.CoverPathOverride ?? row.PendingItem?.CoverPath ?? (row.CartEntry is { } e ? mtpCoverPaths.GetValueOrDefault(e) : null)) is string path && File.Exists(path))
        {
            using var source = new Bitmap(path);
            return GbaMenuCoverPackBuilder.FitCover(source);
        }
        if (row.PendingItem is null && row.CartEntry?.MenuItem is { } item &&
            currentScanResult?.GbaMenuFirstScreenPreview is { IsDetected: true } preview)
            return DecodeGbaMenuCover(preview, item, BuildGbaPreviewCoverPalette(preview));
        return null;
    }

    private byte[]? PreviewGameBoy()
    {
        var titles = workspaceRows.Select(GetWorkspaceRowDisplayTitle).ToArray();
        using var image = new SKBitmap(160, 144);
        image.Erase(new SKColor(247, 248, 243));
        var ink = new SKColor(25, 31, 37);
        if (GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.Chinese)
        {
            if (GbcFontService.FindFontPath(FontPath) is not { } path) return null;
            var pixels = GbcMenuLayerBuilder.BuildFirstPagePreview(titles, path);
            for (int y = 0; y < pixels.GetLength(0); y++)
            for (int x = 0; x < pixels.GetLength(1); x++)
                if (pixels[y, x] != 0) image.SetPixel(x, y, ink);
        }
        else
        {
            var glyphs = GbcFontService.GetGbdkDefaultAsciiGlyphs();
            void Draw(string text, int left, int top)
            {
                for (int i = 0; i < text.Length && left + i * 8 < 160; i++)
                {
                    if (!glyphs.TryGetValue(text[i] < 128 ? text[i] : '?', out var glyph)) continue;
                    for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                        if ((glyph[y] & (128 >> x)) != 0) image.SetPixel(left + 8 * i + x, top + y, ink);
                }
            }
            Draw("MORI MENU EX", 32, 0);
            for (int i = 0; i < Math.Min(16, titles.Length); i++) Draw($"{i + 1:D2}.{titles[i]}", 16, 8 + i * 8);
            Draw("Ver1.04", 8, 136);
            Draw(titles.Length == 0 ? "00/00" : $"01/{(titles.Length + 15) / 16:D2}", 112, 136);
        }
        return Encode(image);
    }

    private static byte[] Encode(SKBitmap bitmap)
    {
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
