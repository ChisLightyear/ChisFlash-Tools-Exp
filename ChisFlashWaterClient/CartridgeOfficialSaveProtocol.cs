using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>GBA 正版串行 EEPROM（4Kbit 512B / 64Kbit 8KiB）最小总线抽象。</summary>
internal interface IGbaEepromBus
{
    void ReadBlocks(bool is64K, uint startBlock, Span<byte> destination);
    void WriteBlocks(bool is64K, uint startBlock, ReadOnlySpan<byte> data);
}

/// <summary>GB 正版 MBC2 内置 512×4-bit RAM 最小总线抽象。</summary>
internal interface IGbcMbc2Bus
{
    void WriteByte(uint address, byte value);
    void ReadBytes(uint address, Span<byte> destination);
    void WriteBytes(uint address, ReadOnlySpan<byte> data);
}

/// <summary>GBC 正版 MBC7 串行 EEPROM（256 B / 512 B）最小总线抽象。</summary>
internal interface IGbcMbc7EepromBus
{
    void ReadBytes(uint address, Span<byte> destination);
    void WriteBytes(uint address, ReadOnlySpan<byte> data);
}

/// <summary>
/// 正版卡专属存档读写协议（参考 FlashGBX LK_Device.py 与 ChisFlash-Carbonate gba_save.c）：
/// 1. GBA 串行 EEPROM：4Kbit (512 B = 64×8B, 6-bit 地址) / 64Kbit (8 KiB = 1024×8B, 14-bit 地址)；
///    LK 烧录器（GBFlash / GBxCart RW / Joey Jr）走 0xC5 / 0xC6。
/// 2. GB MBC2：512×4-bit 内置 RAM（0x0000 写 0x0A 使能，bit8=0；读写 0xA000..0xA1FF，每字节保留低 4 位 & 0x0F）。
/// </summary>
internal static class CartridgeOfficialSaveProtocol
{
    internal const int Eeprom4KBytes = 512;
    internal const int Eeprom64KBytes = 8192;
    internal const int EepromBlockBytes = 8;
    internal const int Mbc2RamBytes = 512;
    internal const int Mbc7Eeprom2KBytes = 256;
    internal const int Mbc7Eeprom4KBytes = 512;
    internal const uint GbaDacs8MOffset = 0x1F00000u;
    internal const int GbaDacs8MBytes = 0x100000; // 1 MiB

    internal static byte[] ReadGbaEeprom(WaterDeviceProtocol protocol, bool is64K) =>
        ReadGbaEeprom(new OfficialGbaBus(protocol), is64K);

    internal static byte[] ReadGbaEeprom(IGbaEepromBus bus, bool is64K)
    {
        int totalBytes = is64K ? Eeprom64KBytes : Eeprom4KBytes;
        byte[] result = new byte[totalBytes];
        const int chunkBytes = 64;
        for (int offset = 0; offset < totalBytes; offset += chunkBytes)
        {
            int count = Math.Min(chunkBytes, totalBytes - offset);
            bus.ReadBlocks(is64K, (uint)(offset / EepromBlockBytes), result.AsSpan(offset, count));
        }
        return result;
    }

    internal static void WriteGbaEeprom(WaterDeviceProtocol protocol, ReadOnlySpan<byte> data) =>
        WriteGbaEeprom(new OfficialGbaBus(protocol), data);

    internal static void WriteGbaEeprom(IGbaEepromBus bus, ReadOnlySpan<byte> data)
    {
        if (data.Length != Eeprom4KBytes && data.Length != Eeprom64KBytes)
            throw new ArgumentException(ClientText.Tf("client", "official_eeprom_size_err",
                "GBA EEPROM save must be 512 B (4K) or 8 KiB (64K), got {0} B.", data.Length), nameof(data));

        bool is64K = data.Length == Eeprom64KBytes;
        const int chunkBytes = 64;
        for (int offset = 0; offset < data.Length; offset += chunkBytes)
        {
            int count = Math.Min(chunkBytes, data.Length - offset);
            bus.WriteBlocks(is64K, (uint)(offset / EepromBlockBytes), data.Slice(offset, count));
        }
    }

    internal static byte[] ReadGbcMbc2Ram(WaterDeviceProtocol protocol) =>
        ReadGbcMbc2Ram(new WaterGbcMbc2Bus(protocol));

    internal static byte[] ReadGbcMbc2Ram(IGbcMbc2Bus bus)
    {
        byte[] buffer = new byte[Mbc2RamBytes];
        bus.WriteByte(0x0000, 0x0A); // bit8 == 0: 使能 MBC2 内置 RAM
        try
        {
            bus.ReadBytes(0xA000, buffer);
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] &= 0x0F; // MBC2 仅低 4 位有效（对齐 FlashGBX LK_Device.py:3314）
            return buffer;
        }
        finally
        {
            try { bus.WriteByte(0x0000, 0x00); } catch { }
        }
    }

    internal static void WriteGbcMbc2Ram(WaterDeviceProtocol protocol, ReadOnlySpan<byte> data) =>
        WriteGbcMbc2Ram(new WaterGbcMbc2Bus(protocol), data);

    internal static void WriteGbcMbc2Ram(IGbcMbc2Bus bus, ReadOnlySpan<byte> data)
    {
        if (data.Length < Mbc2RamBytes)
            throw new ArgumentException(ClientText.Tf("client", "official_mbc2_size_err",
                "GB MBC2 save must be at least 512 B, got {0} B.", data.Length), nameof(data));

        byte[] masked = new byte[Mbc2RamBytes];
        for (int i = 0; i < Mbc2RamBytes; i++)
            masked[i] = (byte)(data[i] & 0x0F);

        bus.WriteByte(0x0000, 0x0A);
        try
        {
            bus.WriteBytes(0xA000, masked);
        }
        finally
        {
            try { bus.WriteByte(0x0000, 0x00); } catch { }
        }
    }

    internal static byte[] ReadGbcMbc7Eeprom(WaterDeviceProtocol protocol, bool is4K = false) =>
        ReadGbcMbc7Eeprom(new WaterGbcMbc7EepromBus(protocol), is4K);

    internal static byte[] ReadGbcMbc7Eeprom(IGbcMbc7EepromBus bus, bool is4K = false)
    {
        int totalBytes = is4K ? Mbc7Eeprom4KBytes : Mbc7Eeprom2KBytes;
        byte[] result = new byte[totalBytes];
        bus.ReadBytes(0, result);
        return result;
    }

    internal static void WriteGbcMbc7Eeprom(WaterDeviceProtocol protocol, ReadOnlySpan<byte> data) =>
        WriteGbcMbc7Eeprom(new WaterGbcMbc7EepromBus(protocol), data);

    internal static void WriteGbcMbc7Eeprom(IGbcMbc7EepromBus bus, ReadOnlySpan<byte> data)
    {
        if (data.Length != Mbc7Eeprom2KBytes && data.Length != Mbc7Eeprom4KBytes)
            throw new ArgumentException(ClientText.Tf("client", "official_mbc7_size_err",
                "GBC MBC7 EEPROM save must be 256 B (2K) or 512 B (4K), got {0} B.", data.Length), nameof(data));
        bus.WriteBytes(0, data);
    }

    internal static byte[] ReadGbaDacs8M(WaterDeviceProtocol protocol) =>
        GbaDacsSave.Transfer(new OfficialGbaBus(protocol), null);

    private sealed class WaterGbcMbc2Bus(WaterDeviceProtocol protocol) : IGbcMbc2Bus
    {
        public void WriteByte(uint address, byte value)
        {
            if (!protocol.TryWriteGbc(address, [value], 2000))
                throw new IOException(ClientText.Tf("client", "official_mbc2_write_err",
                    "Failed to write MBC2 address 0x{0:X4}: {1}", address, protocol.DescribeLastAckFailure()));
        }

        public void ReadBytes(uint address, Span<byte> destination)
        {
            byte[] buf = new byte[destination.Length];
            if (!protocol.TryReadGbc(address, buf, 2000))
                throw new IOException(ClientText.Tf("client", "official_mbc2_read_err",
                    "Failed to read MBC2 RAM 0x{0:X4}: {1}", address, protocol.DescribeLastAckFailure()));
            buf.CopyTo(destination);
        }

        public void WriteBytes(uint address, ReadOnlySpan<byte> data)
        {
            if (!protocol.TryWriteGbc(address, data.ToArray(), 2000))
                throw new IOException(ClientText.Tf("client", "official_mbc2_write_err",
                    "Failed to write MBC2 address 0x{0:X4}: {1}", address, protocol.DescribeLastAckFailure()));
        }
    }

    private sealed class WaterGbcMbc7EepromBus(WaterDeviceProtocol protocol) : IGbcMbc7EepromBus
    {
        public void ReadBytes(uint address, Span<byte> destination)
        {
            byte[] buf = new byte[destination.Length];
            protocol.ReadGbcMbc7Eeprom(address, buf);
            buf.CopyTo(destination);
        }

        public void WriteBytes(uint address, ReadOnlySpan<byte> data)
        {
            protocol.WriteGbcMbc7Eeprom(address, data.ToArray());
        }
    }
}
