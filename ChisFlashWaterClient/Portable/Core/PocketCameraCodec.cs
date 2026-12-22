using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal static class CameraText
{
    internal static string Get(string key) => LocalizedText.T("camera", key);
}

internal sealed record CameraPhoto(int Slot, bool Deleted, byte[] Pixels)
{
    internal bool Empty { get; } = !Pixels.AsSpan().ContainsAnyExcept(Pixels[0]) ||
        Convert.ToHexString(SHA1.HashData(Pixels)) == "EF58A812A81AB14549D8F4FB86E9ECB54A5FB723";
}

internal static class PocketCameraCodec
{
    internal const int SaveSize = 0x20000, Width = 128, Height = 112, Face = 30, Last = 31;
    private const int Order = 0x11D7;
    private static readonly int[][] Palettes =
    [
        [0xFFFFFF, 0xB0B0B0, 0x686868, 0x000000],
        [0xD0D93C, 0x78A46A, 0x545854, 0x244624],
        [0xFFFFFF, 0xB5B3BD, 0x545367, 0x090713],
        [0xF0F0F0, 0xDAC46A, 0x705834, 0x1E1E1E],
        [0xF0F0F0, 0xDCA0A0, 0x884E4E, 0x1E1E1E],
        [0xF0F0F0, 0x86C864, 0x3A6084, 0x1E1E1E],
    ];

    private static int Offset(int slot) => slot switch
    {
        Face => 0x11FC, Last => 0, >= 0 and < Face => 0x2000 + slot * 0x1000,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    // 顺序表按物理槽存放显示序号。重复序号只保留第一次出现的槽。
    private static IEnumerable<(int Slot, bool Deleted)> Slots(byte[] save)
    {
        if (save.Length != SaveSize) throw new InvalidDataException(CameraText.Get("size"));
        var seen = new HashSet<byte>();
        return Enumerable.Range(0, Face).Select(slot =>
        {
            byte index = save[Order + slot];
            return (slot, rank: index < Face && seen.Add(index) ? index : Face);
        }).OrderBy(s => s.rank).Select(s => (s.slot, s.rank == Face));
    }

    internal static CameraPhoto[] Parse(byte[] save) =>
        Slots(save).Append((Slot: Face, Deleted: false)).Append((Slot: Last, Deleted: false))
            .Select(s => new CameraPhoto(s.Slot, s.Deleted,
                Decode(save.AsSpan(Offset(s.Slot)), s.Slot == Last ? 123 : Height))).ToArray();

    private static int TileRow(int x, int y) => ((y / 8 * 16 + x / 8) * 8 + y % 8) * 2;

    internal static byte[] Decode(ReadOnlySpan<byte> tiles, int height)
    {
        byte[] pixels = new byte[Width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < Width; x++)
        {
            int p = TileRow(x, y), shift = 7 - x % 8;
            pixels[y * Width + x] = (byte)(((tiles[p] >> shift) & 1) | (((tiles[p + 1] >> shift) & 1) << 1));
        }
        return pixels;
    }

    internal static void Import(byte[] save, int slot, ReadOnlySpan<byte> luminance)
    {
        if (luminance.Length != Width * Height) throw new InvalidDataException(CameraText.Get("image"));
        ReadOnlySpan<byte> bayer = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
        byte[] pixels = new byte[luminance.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            int rank = bayer[i / Width % 4 * 4 + i % 4];
            pixels[i] = (byte)(3 - (luminance[i] * 16 + rank * 85 + 42) / (85 * 16));
        }
        Store(save, slot, pixels);
    }

    internal static void Store(byte[] save, int slot, ReadOnlySpan<byte> pixels)
    {
        if (slot is < 0 or > Face || pixels.Length != Width * Height || pixels.ContainsAnyExceptInRange((byte)0, (byte)3))
            throw new InvalidDataException(CameraText.Get("image"));
        var slots = Slots(save).ToArray();
        var tiles = save.AsSpan(Offset(slot), 0xE00);
        tiles.Clear();
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int p = TileRow(x, y), shift = 7 - x % 8, color = pixels[y * Width + x];
            tiles[p] |= (byte)((color & 1) << shift);
            tiles[p + 1] |= (byte)((color >> 1) << shift);
        }
        if (slots.Any(s => s.Slot == slot && s.Deleted)) Restore(save, slot);
    }

    internal static void Restore(byte[] save, int slot)
    {
        var active = Slots(save).Where(s => !s.Deleted).Select(s => s.Slot).ToList();
        if (slot is < 0 or >= Face || active.Contains(slot)) return;
        active.Add(slot);
        var table = save.AsSpan(Order, 37);
        table[..30].Fill(0xFF);
        for (int i = 0; i < active.Count; i++) table[active[i]] = (byte)i;
        "Magic"u8.CopyTo(table[30..]);
        // 种子已包含 Magic，空相册的校验字节为 11 15。
        int sum = 0x2F, xor = 0x15;
        foreach (byte value in table[..30]) { sum += value; xor ^= value; }
        table[35] = (byte)sum;
        table[36] = (byte)xor;
        table.CopyTo(save.AsSpan(0x11B2));
    }

    internal static CameraBitmap Render(byte[] pixels, int palette, int scale = 1, int rotation = 0)
    {
        if (scale is not (1 or 2 or 4) || rotation is not (0 or 90 or 180 or 270) ||
            (uint)palette >= Palettes.Length || pixels.Length % Width != 0 || pixels.Length == 0)
            throw new InvalidDataException(CameraText.Get("image"));
        int h = pixels.Length / Width;
        bool swap = rotation is 90 or 270;
        int wOut = (swap ? h : Width) * scale, hOut = (swap ? Width : h) * scale;
        byte[] bgra = new byte[wOut * hOut * 4];
        for (int y = 0; y < hOut; y++)
        for (int x = 0; x < wOut; x++)
        {
            int u = x / scale, v = y / scale;
            int source = rotation switch
            {
                90 => (h - 1 - u) * Width + v,
                180 => pixels.Length - 1 - (v * Width + u),
                270 => u * Width + Width - 1 - v,
                _ => v * Width + u,
            };
            int rgb = Palettes[palette][pixels[source]];
            BinaryPrimitives.WriteUInt32LittleEndian(bgra.AsSpan((y * wOut + x) * 4), 0xFF000000u | (uint)rgb);
        }
        return new(wOut, hOut, bgra);
    }
}

internal sealed record CameraBitmap(int Width, int Height, byte[] Bgra)
{
    internal byte[] Bmp()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("BM"u8);
        writer.Write(54 + Bgra.Length);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(Width);
        writer.Write(-Height);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(new byte[24]);
        writer.Write(Bgra);
        return output.ToArray();
    }

    internal byte[] Png()
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            output.Write(number);
            int start = (int)output.Position;
            output.Write(type);
            output.Write(data);
            uint crc = uint.MaxValue;
            foreach (byte value in output.GetBuffer().AsSpan(start, data.Length + 4))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xEDB88320u);
            }
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            output.Write(number);
        }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        header[8] = 8;
        header[9] = 2;
        Chunk("IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            byte[] row = new byte[1 + Width * 3];
            int p = 0;
            for (int y = 0; y < Height; y++)
            {
                for (int i = 1; i < row.Length; i += 3, p += 4)
                {
                    row[i] = Bgra[p + 2];
                    row[i + 1] = Bgra[p + 1];
                    row[i + 2] = Bgra[p];
                }
                z.Write(row);
            }
        }
        Chunk("IDAT"u8, compressed.ToArray());
        Chunk("IEND"u8, []);
        return output.ToArray();
    }
}
