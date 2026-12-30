using ChisFlash.Rendering;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    internal byte[]? PreviewPng(int selected)
    {
        if (IsSuperChisSession) return null;
        if (IsFixed) return PreviewFixedCard(selected);
        if (!HasMenu) return PreviewSingleCard(selected);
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
        var argb = new uint[240 * 160];
        var colors = new uint[256];
        for (int i = 0; i < colors.Length; i++)
        {
            int color = palette[i * 2] | (palette[i * 2 + 1] << 8);
            uint r = (uint)((color & 31) * 255 / 31);
            uint g = (uint)(((color >> 5) & 31) * 255 / 31);
            uint b = (uint)(((color >> 10) & 31) * 255 / 31);
            colors[i] = 0xFF000000u | (r << 16) | (g << 8) | b;
        }
        for (int i = 0; i < pixels.Length; i++) argb[i] = colors[pixels[i]];
        return SessionGraphics.RequireBackend().EncodePng(240, 160, argb);
    }

    private byte[] PreviewCovers(int selected)
    {
        int clampedSelected = Math.Clamp(selected, 0, Math.Max(0, workspaceRows.Count - 1));
        int first = Math.Clamp(clampedSelected - 2, 0, Math.Max(0, workspaceRows.Count - 4));
        int end = Math.Min(first + 4, workspaceRows.Count);
        var visibleSlots = new List<(string Title, uint[]? Cover56x56Argb)>(end - first);
        for (int i = first; i < end; i++)
        {
            var row = workspaceRows[i];
            string title = GetWorkspaceRowDisplayTitle(row);
            using var cover = ReadCover(row);
            visibleSlots.Add((title, cover?.ArgbPixels));
        }
        return SessionGraphics.RequireBackend().RenderGbaCoverPreviewPng(
            menuSelection == GbaMenuSelection.Simplified,
            workspaceRows.Count,
            clampedSelected,
            first,
            visibleSlots);
    }

    private Bitmap? ReadCover(WorkspaceListRow row)
    {
        if (row.CoverClearedOverride || row.PendingItem?.CoverCleared == true)
            return null;
        if ((row.CoverPathOverride ?? row.PendingItem?.CoverPath ?? (row.CartEntry is { } e ? mtpCoverPaths.GetValueOrDefault(e) : null)) is string path && File.Exists(path))
        {
            try
            {
                using var source = new Bitmap(path);
                return GbaMenuCoverPackBuilder.FitCover(source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException or InvalidOperationException)
            {
                return null;
            }
        }
        if (row.PendingItem is null && row.CartEntry?.MenuItem is { } item &&
            currentScanResult?.GbaMenuFirstScreenPreview is { IsDetected: true } preview)
            return DecodeGbaMenuCover(preview, item, BuildGbaPreviewCoverPalette(preview));
        return null;
    }

    private byte[]? PreviewGameBoy()
    {
        var titles = workspaceRows.Select(GetWorkspaceRowDisplayTitle).ToArray();
        var argb = new uint[160 * 144];
        Array.Fill(argb, 0xFFF7F8F3u);
        const uint ink = 0xFF191F25u;
        if (GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.Chinese)
        {
            if (GbcFontService.FindFontPath(FontPath) is not { } path) return null;
            var pixels = GbcMenuLayerBuilder.BuildFirstPagePreview(titles, path);
            int rows = Math.Min(144, pixels.GetLength(0));
            int cols = Math.Min(160, pixels.GetLength(1));
            for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
                if (pixels[y, x] != 0) argb[y * 160 + x] = ink;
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
                    {
                        int px = left + 8 * i + x;
                        int py = top + y;
                        if ((glyph[y] & (128 >> x)) != 0 && (uint)px < 160u && (uint)py < 144u)
                            argb[py * 160 + px] = ink;
                    }
                }
            }
            Draw("MORI MENU EX", 32, 0);
            for (int i = 0; i < Math.Min(16, titles.Length); i++) Draw($"{i + 1:D2}.{titles[i]}", 16, 8 + i * 8);
            Draw("Ver1.04", 8, 136);
            Draw(titles.Length == 0 ? "00/00" : $"01/{(titles.Length + 15) / 16:D2}", 112, 136);
        }
        return SessionGraphics.RequireBackend().EncodePng(160, 144, argb);
    }

    private byte[]? PreviewSingleCard(int selected)
    {
        if (workspaceRows.Count == 0) return null;
        int idx = Math.Clamp(selected, 0, workspaceRows.Count - 1);
        var row = workspaceRows[idx];
        string title = GetWorkspaceRowDisplayTitle(row);
        string badge = IsGb ? "GB / GBC" : "GBA";
        string sub = row.PendingItem is { } p
            ? $"{p.FileSizeBytes / 1024.0 / 1024.0:F2} MiB"
            : (row.CartEntry is { } ce ? $"{GetCartEntryAllocatedSizeBytes(ce) / 1024.0 / 1024.0:F2} MiB" : "Cartridge ROM");
        return DrawInfoCard(IsGb ? 160 : 240, IsGb ? 144 : 160, badge, title, sub, "Click to launch emulator");
    }

    private byte[]? PreviewFixedCard(int selected)
    {
        var layout = ActiveMbc5Layout;
        int slot = selected >= 0 ? selected + 1 : 0;
        var content = layout.GetContent(slot) ?? layout.GetContent(0);
        if (content is null) return null;
        string badge = slot == 0 ? "MBC5 SLOT 0" : $"MBC5 SLOT {slot}";
        string sub = $"{content.Data.Length / 1024.0 / 1024.0:F2} MiB";
        return DrawInfoCard(160, 144, badge, content.Title, sub, "Click to preview");
    }

    private static byte[] DrawInfoCard(int width, int height, string badge, string title, string subtitle, string footer) =>
        SessionGraphics.RequireBackend().RenderInfoCardPng(width, height, badge, title, subtitle, footer);
}
