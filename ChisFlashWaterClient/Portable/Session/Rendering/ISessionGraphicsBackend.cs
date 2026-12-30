using System.Reflection;

namespace ChisFlash.Rendering;

internal interface ISessionGraphicsBackend
{
    (int Width, int Height, uint[] ArgbPixels) DecodeImageFile(string path);
    uint[] FitOnWhiteCanvas(int srcWidth, int srcHeight, uint[] srcArgb, int dstWidth, int dstHeight);
    byte[] EncodePng(int width, int height, uint[] argbPixels);
    bool CanOpenFontFile(string fontPath);
    Dictionary<int, byte[]?> RasterizeFontGlyphs(
        string? fontPath,
        IReadOnlyList<int> codepoints,
        int glyphSizePx,
        int glyphBytes,
        int rowBytes,
        float[] candidateSizes);
    byte[] RenderGbaCoverPreviewPng(
        bool simplifiedHeader,
        int totalCount,
        int selectedIndex,
        int firstIndex,
        IReadOnlyList<(string Title, uint[]? Cover56x56Argb)> visibleSlots);
    byte[] RenderInfoCardPng(
        int width,
        int height,
        string badge,
        string title,
        string subtitle,
        string footer);
}

internal static class SessionGraphics
{
    private static ISessionGraphicsBackend? backend;

    internal static ISessionGraphicsBackend? Backend
    {
        get => backend;
        set => backend = value;
    }

    internal static ISessionGraphicsBackend RequireBackend()
    {
        if (backend is not null) return backend;

        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = asm.GetType("ChisFlash.Rendering.SkiaSessionGraphicsBackend", throwOnError: false);
            if (type?.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is ISessionGraphicsBackend resolved)
            {
                backend = resolved;
                return resolved;
            }
        }

        foreach (string asmName in new[] { "ChisFlash.Desktop", "ChisFlash.Android" })
        {
            try
            {
                var type = Type.GetType($"ChisFlash.Rendering.SkiaSessionGraphicsBackend, {asmName}", throwOnError: false);
                if (type?.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is ISessionGraphicsBackend resolved)
                {
                    backend = resolved;
                    return resolved;
                }
            }
            catch
            {
                // Ignore unloaded host assembly probes.
            }
        }

        throw new InvalidOperationException("No ISessionGraphicsBackend is registered.");
    }
}
