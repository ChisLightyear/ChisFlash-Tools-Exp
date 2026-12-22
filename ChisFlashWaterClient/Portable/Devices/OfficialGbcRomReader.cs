using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>
/// 正版 GB/GBC 原厂 Mapper ROM 线性/分 Bank 读取器（逐字节对齐 FlashGBX 5.2.1 Mapper.py）。
/// 绝不向正版卡发送自制 MAX 合卡映射命令。
/// </summary>
internal static class OfficialGbcRomReader
{
    internal static byte[] Read(WaterDeviceProtocol device, GbcMapperSubtype mapper, int romSizeBytes, Action<int, int>? onProgress = null) =>
        Read(new OfficialGbcBus(device), mapper, romSizeBytes, onProgress);

    internal static byte[] Read(IOfficialGbcBus bus, GbcMapperSubtype mapper, int romSizeBytes, Action<int, int>? onProgress = null)
    {
        if (romSizeBytes <= 0)
            throw new InvalidDataException(ClientText.T("client", "official_gbc_rom_size_unknown",
                "Unknown GB/GBC ROM size. Please select a read length."));

        // GB-Link 在普通单卡上支持整卡直读；特殊 Mapper 走精确总线切页。
        if (mapper is GbcMapperSubtype.RomOnly or GbcMapperSubtype.Mbc1 or GbcMapperSubtype.Mbc2
            or GbcMapperSubtype.Mbc3 or GbcMapperSubtype.Mbc3Rtc or GbcMapperSubtype.Mbc30Rtc
            or GbcMapperSubtype.Mbc5 or GbcMapperSubtype.Mbc5Rumble &&
            bus.TransferByLink(null) is not null)
        {
            // GB-Link 整卡 ROM 导出仍由外层 gbc.DumpRom() 处理，此处仅在非 GB-Link 或特殊 Mapper 时走精确切页。
        }

        byte[] result = new byte[romSizeBytes];

        // 1. ROM ONLY（0x00/0x08/0x09）：无 Mapper，直接读取 0x0000 起步，绝不发切页写命令
        if (mapper == GbcMapperSubtype.RomOnly)
        {
            ReadChunked(bus, 0, result.AsSpan(), 0, onProgress);
            return result;
        }

        // 2. TAMA5 需要先启用 Mapper
        if (mapper == GbcMapperSubtype.Tama5)
            EnableTama5ForRom(bus);

        try
        {
            int bankSize = mapper == GbcMapperSubtype.Mbc6 ? 0x2000 : 0x4000;
            int bankCount = (romSizeBytes + bankSize - 1) / bankSize;
            for (int bank = 0; bank < bankCount; bank++)
            {
                uint baseAddress = SelectRomBank(bus, mapper, bank);
                int offset = bank * bankSize;
                int count = Math.Min(bankSize, romSizeBytes - offset);
                ReadChunked(bus, baseAddress, result.AsSpan(offset, count), bank, onProgress);
            }
            return result;
        }
        finally
        {
            if (mapper == GbcMapperSubtype.Tama5)
            {
                try { SelectRomBank(bus, GbcMapperSubtype.Tama5, 0); } catch { }
                try { bus.SetCsPulse(readPulse: false, writePulse: false); } catch { }
            }
            else if (mapper is GbcMapperSubtype.Mbc1 or GbcMapperSubtype.Mbc1M)
            {
                try { bus.WriteBusByte(0x6000, 0x00); } catch { }
            }
        }
    }

    /// <summary>按 FlashGBX 5.2.1 Mapper.py 切换指定 ROM Bank 并返回映射窗口起始地址（0x0000 或 0x4000）。</summary>
    internal static uint SelectRomBank(IOfficialGbcBus bus, GbcMapperSubtype mapper, int bank)
    {
        switch (mapper)
        {
            case GbcMapperSubtype.Mbc1:
                bus.WriteBusByte(0x6000, 0x01);
                bus.WriteBusByte(0x2000, (byte)(bank & 0xFF));
                bus.WriteBusByte(0x4000, (byte)((bank >> 5) & 0xFF));
                return (bank & 0x1F) != 0 ? 0x4000u : 0x0000u;

            case GbcMapperSubtype.Mbc1M:
                bus.WriteBusByte(0x6000, 0x01);
                bus.WriteBusByte(0x2000, (byte)(bank & 0xFF));
                bus.WriteBusByte(0x4000, (byte)((bank >> 4) & 0xFF));
                return (bank & 0x0F) != 0 ? 0x4000u : 0x0000u;

            case GbcMapperSubtype.Mbc5:
            case GbcMapperSubtype.Mbc5Rumble:
            case GbcMapperSubtype.Mbc7:
                bus.WriteBusByte(0x3000, (byte)((bank >> 8) & 0xFF));
                bus.WriteBusByte(0x2100, (byte)(bank & 0xFF));
                return bank == 0 ? 0x0000u : 0x4000u;

            case GbcMapperSubtype.PocketCamera:
                bus.WriteBusByte(0x2000, (byte)(bank & 0xFF));
                return bank == 0 ? 0x0000u : 0x4000u;

            case GbcMapperSubtype.Mbc6:
                bus.WriteBusByte(0x2800, 0x00);
                bus.WriteBusByte(0x3800, 0x00);
                bus.WriteBusByte(0x2000, (byte)(bank & 0xFF));
                bus.WriteBusByte(0x3000, (byte)(bank & 0xFF));
                return bank == 0 ? 0x0000u : 0x4000u;

            case GbcMapperSubtype.Mmm01:
                if (bank % 0x20 == 0)
                {
                    bus.ResetMbc();
                    bus.WriteBusByte(0x2000, (byte)(bank & 0xFF));
                    bus.WriteBusByte(0x6000, 0x00);
                    bus.WriteBusByte(0x4000, 0x40);
                    bus.WriteBusByte(0x0000, 0x00);
                    bus.WriteBusByte(0x0000, 0x40);
                    bus.WriteBusByte(0x2100, 0x00);
                    return 0x0000u;
                }
                bus.WriteBusByte(0x2100, (byte)(bank % 0x20));
                return 0x4000u;

            case GbcMapperSubtype.Tama5:
                bus.WriteSramByte(0xA001, 0x00);
                bus.WriteSramByte(0xA000, (byte)(bank & 0x0F));
                bus.WriteSramByte(0xA001, 0x01);
                bus.WriteSramByte(0xA000, (byte)((bank >> 4) & 0x0F));
                return bank == 0 ? 0x0000u : 0x4000u;

            // MBC2 / MBC3 / MBC30 / HuC-1 / HuC-3 / 未知回退：写 0x2100（bit8=1 兼容 MBC2）
            default:
                bus.WriteBusByte(0x2100, (byte)(bank & 0xFF));
                return bank == 0 ? 0x0000u : 0x4000u;
        }
    }

    private static void EnableTama5ForRom(IOfficialGbcBus bus)
    {
        bus.SetCsPulse(readPulse: true, writePulse: true);
        byte check = bus.ReadSramByte(0xA000);
        for (int tries = 0; (check & 3) != 1 && tries <= 20; tries++)
        {
            bus.WriteSramByte(0xA001, 0x0A);
            check = bus.ReadSramByte(0xA000);
        }
        if ((check & 3) != 1)
            throw new IOException(ClientText.T("client", "official_tama5_enable_err",
                "Failed to enable the Bandai TAMA5 mapper."));
        bus.SetCsPulse(readPulse: false, writePulse: true);
    }

    private static void ReadChunked(IOfficialGbcBus bus, uint baseAddress, Span<byte> destination, int bank, Action<int, int>? onProgress)
    {
        const int chunkSize = 0x1000;
        for (int offset = 0; offset < destination.Length; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, destination.Length - offset);
            byte[] chunk = bus.ReadRom(baseAddress + (uint)offset, count);
            chunk.AsSpan(0, count).CopyTo(destination.Slice(offset, count));
            onProgress?.Invoke(bank, count);
        }
    }
}
