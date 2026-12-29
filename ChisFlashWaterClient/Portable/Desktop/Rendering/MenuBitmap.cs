global using Bitmap = ChisFlash.Rendering.MenuBitmap;
global using Image = ChisFlash.Rendering.MenuBitmap;
global using Graphics = ChisFlash.Rendering.MenuCanvas;
global using Color = System.Drawing.Color;
using SkiaSharp;

namespace ChisFlash.Rendering
{
    // 合卡器使用逐像素 RGB 值生成调色板，桌面平台统一由 Skia 解码。
    public sealed class MenuBitmap : IDisposable
    {
        internal SKBitmap Pixels { get; }
        public int Width => Pixels.Width;
        public int Height => Pixels.Height;

        public MenuBitmap(string path) => Pixels = SKBitmap.Decode(path)
            ?? throw new InvalidDataException(ChisFlashWaterClient.Services.LocalizedText.Tf("error", "image_decode_failed", "Failed to decode image file: {0}", Path.GetFileName(path)));
        public MenuBitmap(MenuBitmap source) => Pixels = source.Pixels.Copy();
        public MenuBitmap(int width, int height) => Pixels = new SKBitmap(width, height);
        public static MenuBitmap FromFile(string path) => new(path);
        public void SetPixel(int x, int y, Color color) =>
            Pixels.SetPixel(x, y, new SKColor(color.R, color.G, color.B, color.A));

        public Color GetPixel(int x, int y)
        {
            var color = Pixels.GetPixel(x, y);
            return Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);
        }

        public MenuBitmap Fit(int width, int height)
        {
            var output = new MenuBitmap(width, height);
            using var canvas = new SKCanvas(output.Pixels);
            canvas.Clear(SKColors.White);
            float scale = Math.Min((float)width / Width, (float)height / Height);
            int w = Math.Max(1, (int)Math.Round(Width * scale));
            int h = Math.Max(1, (int)Math.Round(Height * scale));
#if CHIS_ANDROID
            using var image = SKImage.FromBitmap(Pixels);
            canvas.DrawImage(image, SKRect.Create((width - w) / 2, (height - h) / 2, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
#else
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
            canvas.DrawBitmap(Pixels, SKRect.Create((width - w) / 2, (height - h) / 2, w, h), paint);
#endif
            return output;
        }

        public void Dispose() => Pixels.Dispose();
    }

    internal sealed class MenuCanvas : IDisposable
    {
        private readonly SKCanvas canvas;
        private MenuCanvas(MenuBitmap image) => canvas = new SKCanvas(image.Pixels);
        internal static MenuCanvas FromImage(MenuBitmap image) => new(image);
        internal void Clear(Color color) => canvas.Clear(new SKColor(color.R, color.G, color.B, color.A));
        public void Dispose() => canvas.Dispose();
    }
}

namespace ChisFlashWaterClient
{
    public static partial class GbaMenuCoverPackBuilder
    {
        public static Bitmap FitCover(Image source) => source.Fit(CoverWidth, CoverHeight);
    }
}

namespace GbaMultiMenuBuilder.Services
{
    public static partial class GbaMenuCoverPackBuilder
    {
        public static Bitmap FitCover(Image source) => source.Fit(CoverWidth, CoverHeight);
    }
}
