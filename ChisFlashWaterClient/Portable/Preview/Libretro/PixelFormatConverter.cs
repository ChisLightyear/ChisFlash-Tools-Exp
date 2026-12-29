namespace ChisFlash.Preview.Libretro;

public static unsafe class PixelFormatConverter
{
    public static int GetBytesPerPixel(PreviewPixelFormat format) => format switch
    {
        PreviewPixelFormat.Xrgb8888 => 4,
        _ => 2,
    };

    /// <summary>
    /// 按字节 pitch 逐行把 libretro 帧缓冲转换为紧致 BGRA8888。
    /// XRGB8888 强制把 Alpha 通道写为 0xFF，避免 Avalonia 当成透明画面。
    /// </summary>
    public static void ConvertToBgra8888(
        nint sourcePtr,
        int width,
        int height,
        int pitchBytes,
        PreviewPixelFormat format,
        Span<byte> destination)
    {
        if (sourcePtr == 0 || width <= 0 || height <= 0)
            return;

        int minRowBytes = width * GetBytesPerPixel(format);
        if (pitchBytes < minRowBytes)
            pitchBytes = minRowBytes;

        int required = checked(width * height * 4);
        if (destination.Length < required)
            throw new ArgumentException($"Destination buffer too small: {destination.Length} < {required}", nameof(destination));

        byte* srcBase = (byte*)sourcePtr;
        fixed (byte* dstBase = destination)
        {
            switch (format)
            {
                case PreviewPixelFormat.Xrgb8888:
                    ConvertXrgb8888(srcBase, dstBase, width, height, pitchBytes);
                    break;
                case PreviewPixelFormat.Rgb565:
                    ConvertRgb565(srcBase, dstBase, width, height, pitchBytes);
                    break;
                default:
                    ConvertXrgb1555(srcBase, dstBase, width, height, pitchBytes);
                    break;
            }
        }
    }

    private static void ConvertXrgb8888(byte* srcBase, byte* dstBase, int width, int height, int pitchBytes)
    {
        int dstStride = width * 4;
        for (int y = 0; y < height; y++)
        {
            uint* src = (uint*)(srcBase + y * pitchBytes);
            uint* dst = (uint*)(dstBase + y * dstStride);
            for (int x = 0; x < width; x++)
            {
                // 小端内存下 0x00RRGGBB 本身字节序即为 B,G,R,0x00，补上 Alpha=0xFF 即为 BGRA8888。
                dst[x] = src[x] | 0xFF000000u;
            }
        }
    }

    private static void ConvertRgb565(byte* srcBase, byte* dstBase, int width, int height, int pitchBytes)
    {
        int dstStride = width * 4;
        for (int y = 0; y < height; y++)
        {
            ushort* src = (ushort*)(srcBase + y * pitchBytes);
            byte* dst = dstBase + y * dstStride;
            for (int x = 0; x < width; x++)
            {
                uint p = src[x];
                uint r = (p >> 11) & 0x1Fu;
                uint g = (p >> 5) & 0x3Fu;
                uint b = p & 0x1Fu;
                dst[x * 4 + 0] = (byte)((b << 3) | (b >> 2));
                dst[x * 4 + 1] = (byte)((g << 2) | (g >> 4));
                dst[x * 4 + 2] = (byte)((r << 3) | (r >> 2));
                dst[x * 4 + 3] = 0xFF;
            }
        }
    }

    private static void ConvertXrgb1555(byte* srcBase, byte* dstBase, int width, int height, int pitchBytes)
    {
        int dstStride = width * 4;
        for (int y = 0; y < height; y++)
        {
            ushort* src = (ushort*)(srcBase + y * pitchBytes);
            byte* dst = dstBase + y * dstStride;
            for (int x = 0; x < width; x++)
            {
                uint p = src[x];
                uint r = (p >> 10) & 0x1Fu;
                uint g = (p >> 5) & 0x1Fu;
                uint b = p & 0x1Fu;
                dst[x * 4 + 0] = (byte)((b << 3) | (b >> 2));
                dst[x * 4 + 1] = (byte)((g << 3) | (g >> 2));
                dst[x * 4 + 2] = (byte)((r << 3) | (r >> 2));
                dst[x * 4 + 3] = 0xFF;
            }
        }
    }
}
