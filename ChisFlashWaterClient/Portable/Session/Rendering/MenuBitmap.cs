global using Bitmap = ChisFlash.Rendering.MenuBitmap;
global using Image = ChisFlash.Rendering.MenuBitmap;
global using Graphics = ChisFlash.Rendering.MenuCanvas;
global using Color = System.Drawing.Color;

namespace ChisFlash.Rendering
{
    // 合卡器使用逐像素 RGB 值生成调色板，通过 ISessionGraphicsBackend 与具体宿主 Skia 版本解耦。
    public sealed class MenuBitmap : IDisposable
    {
        internal uint[] ArgbPixels { get; }
        public int Width { get; }
        public int Height { get; }

        public MenuBitmap(string path)
        {
            var decoded = SessionGraphics.RequireBackend().DecodeImageFile(path);
            Width = decoded.Width;
            Height = decoded.Height;
            ArgbPixels = decoded.ArgbPixels;
        }

        public MenuBitmap(MenuBitmap source)
        {
            Width = source.Width;
            Height = source.Height;
            ArgbPixels = (uint[])source.ArgbPixels.Clone();
        }

        public MenuBitmap(int width, int height)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(width);
            ArgumentOutOfRangeException.ThrowIfNegative(height);
            Width = width;
            Height = height;
            ArgbPixels = new uint[checked(width * height)];
        }

        internal MenuBitmap(int width, int height, uint[] argbPixels)
        {
            Width = width;
            Height = height;
            ArgbPixels = argbPixels;
        }

        public static MenuBitmap FromFile(string path) => new(path);

        internal static uint PackArgb(Color color) =>
            ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

        internal static Color UnpackArgb(uint argb) =>
            Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        public void SetPixel(int x, int y, Color color)
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
                throw new ArgumentOutOfRangeException(x < 0 || x >= Width ? nameof(x) : nameof(y));
            ArgbPixels[y * Width + x] = PackArgb(color);
        }

        public Color GetPixel(int x, int y)
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
                throw new ArgumentOutOfRangeException(x < 0 || x >= Width ? nameof(x) : nameof(y));
            return UnpackArgb(ArgbPixels[y * Width + x]);
        }

        public MenuBitmap Fit(int width, int height)
        {
            uint[] fitted = SessionGraphics.RequireBackend().FitOnWhiteCanvas(Width, Height, ArgbPixels, width, height);
            return new MenuBitmap(width, height, fitted);
        }

        internal byte[] EncodePng() =>
            SessionGraphics.RequireBackend().EncodePng(Width, Height, ArgbPixels);

        public void Dispose()
        {
        }
    }

    internal sealed class MenuCanvas : IDisposable
    {
        private readonly MenuBitmap image;
        private MenuCanvas(MenuBitmap image) => this.image = image;
        internal static MenuCanvas FromImage(MenuBitmap image) => new(image);
        internal void Clear(Color color) => Array.Fill(image.ArgbPixels, MenuBitmap.PackArgb(color));
        public void Dispose()
        {
        }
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
