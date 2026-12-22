using System.Buffers.Binary;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal interface IOfficialGbcBus
{
    byte[] ReadRom(uint address, int length);
    void WriteBusByte(uint address, byte value);
    void WriteSramByte(uint address, byte value);
    byte ReadSramByte(uint address);
    void ReadSram(uint address, Span<byte> destination);
    void WriteSram(uint address, ReadOnlySpan<byte> data);
    void ResetMbc();
    void SetCsPulse(bool readPulse, bool writePulse);
    bool SupportsMbc7Eeprom { get; }
    void ReadMbc7Eeprom(uint address, Span<byte> destination);
    void WriteMbc7Eeprom(uint address, ReadOnlySpan<byte> data);
    bool SupportsMbc6FlashWrite { get; }
    void BeginMbc6FlashWrite();
    void WriteMbc6FlashBlock(uint address, byte[] data);
    byte[]? TransferByLink(byte[]? input);
}

/// <summary>
/// 正版 GB/GBC 全系列 Mapper 存档与 RTC 读写引擎（逐字节对齐 FlashGBX 5.2.1 LK_Device.py &amp; Mapper.py）。
/// 支持 MBC1、MBC2、MBC3/MBC30+RTC、MBC5、MBC6(SRAM+1MiB Flash)、MBC7(EEPROM)、MMM01、HuC-1、HuC-3(+RTC)、TAMA5(+RTC)、MAC-GBD。
/// </summary>
internal static class OfficialGbcSaveTransfer
{
    internal sealed record ExportResult(byte[] RawSave, byte[]? ExtraRtcFooter, Mbc3RtcFooter? Mbc3Rtc);

    internal static ExportResult Export(WaterDeviceProtocol device, OfficialGbcSavePlan plan, int? requestedBytes) =>
        Export(new OfficialGbcBus(device), plan, requestedBytes);

    internal static ExportResult Export(IOfficialGbcBus bus, OfficialGbcSavePlan plan, int? requestedBytes)
    {
        int length = plan.ResolveExportLength(requestedBytes);
        plan.CheckHeader(bus.ReadRom(0, 0x150));

        // GB-Link 仅用于标准 SRAM/MBC3 直传；特殊 Mapper 需总线命令或 LK 后端。
        if (plan.Mapper is OfficialGbcMapperKind.Mbc1 or OfficialGbcMapperKind.Mbc3 or OfficialGbcMapperKind.Mbc5
            or OfficialGbcMapperKind.Mmm01 or OfficialGbcMapperKind.Camera &&
            bus.TransferByLink(null) is { } linkDump)
            return new(linkDump, null, null);

        bus.ResetMbc();
        byte[] raw = plan.Mapper switch
        {
            OfficialGbcMapperKind.Mbc2 => ReadMbc2(bus),
            OfficialGbcMapperKind.Mbc6 => ReadMbc6(bus),
            OfficialGbcMapperKind.Mbc7 => ReadMbc7(bus, length),
            OfficialGbcMapperKind.Tama5 => ReadTama5(bus),
            _ => ReadBankedSram(bus, plan.Mapper, length),
        };

        // 读取对应硬件 RTC 尾标（失败时不丢弃已读出的游戏存档）
        if (plan.RtcKind == OfficialGbcRtcKind.Huc3)
        {
            try { return new(raw, ReadHuc3RtcFooter(bus), null); }
            catch (Exception ex) when (ex is IOException or TimeoutException) { return new(raw, null, null); }
        }
        if (plan.RtcKind == OfficialGbcRtcKind.Tama5)
        {
            try { return new(raw, ReadTama5RtcFooter(bus), null); }
            catch (Exception ex) when (ex is IOException or TimeoutException) { return new(raw, null, null); }
        }
        return new(raw, null, null);
    }

    internal static void Import(WaterDeviceProtocol device, OfficialGbcSavePlan plan, byte[] data,
        byte[]? extraRtcFooter = null, bool advanceRtc = true) =>
        Import(new OfficialGbcBus(device), plan, data, extraRtcFooter, advanceRtc);

    internal static void Import(IOfficialGbcBus bus, OfficialGbcSavePlan plan, byte[] data,
        byte[]? extraRtcFooter = null, bool advanceRtc = true)
    {
        plan.CheckSize(data.Length);
        plan.CheckHeader(bus.ReadRom(0, 0x150));

        if (plan.Mapper is OfficialGbcMapperKind.Mbc1 or OfficialGbcMapperKind.Mbc3 or OfficialGbcMapperKind.Mbc5
            or OfficialGbcMapperKind.Mmm01 or OfficialGbcMapperKind.Camera &&
            bus.TransferByLink(data) is not null)
            return;

        bus.ResetMbc();
        switch (plan.Mapper)
        {
            case OfficialGbcMapperKind.Mbc2:
                WriteMbc2(bus, data);
                break;
            case OfficialGbcMapperKind.Mbc6:
                WriteMbc6(bus, data);
                break;
            case OfficialGbcMapperKind.Mbc7:
                WriteMbc7(bus, data);
                break;
            case OfficialGbcMapperKind.Tama5:
                WriteTama5(bus, data);
                break;
            default:
                WriteBankedSram(bus, plan.Mapper, data);
                break;
        }

        if (extraRtcFooter is { Length: > 0 })
        {
            if (plan.RtcKind == OfficialGbcRtcKind.Huc3 && extraRtcFooter.Length == OfficialGbcSavePlan.Huc3RtcFooterBytes)
                WriteHuc3RtcFooter(bus, extraRtcFooter, advanceRtc);
            else if (plan.RtcKind == OfficialGbcRtcKind.Tama5 && extraRtcFooter.Length == OfficialGbcSavePlan.Tama5RtcFooterBytes)
                WriteTama5RtcFooter(bus, extraRtcFooter, advanceRtc);
        }
    }

    // ──────────────────── 1. 标准分 Bank SRAM（MBC1 / MBC3 / MBC30 / MBC5 / MMM01 / HuC-1 / HuC-3 / MAC-GBD）────────────────────

    private static void EnableStandardRam(IOfficialGbcBus bus, OfficialGbcMapperKind mapper, bool enable)
    {
        switch (mapper)
        {
            case OfficialGbcMapperKind.Mbc1:
                // 对齐 FlashGBX Mapper.py:379-391
                if (enable) { bus.WriteBusByte(0x6000, 0x01); bus.WriteBusByte(0x0000, 0x0A); }
                else { bus.WriteBusByte(0x0000, 0x00); bus.WriteBusByte(0x6000, 0x00); }
                break;
            case OfficialGbcMapperKind.Huc1:
                // 对齐 FlashGBX Mapper.py:1041-1046：HuC-1 关闭 RAM 必须写 0x0E（切回 IR/锁 RAM）
                bus.WriteBusByte(0x0000, enable ? (byte)0x0A : (byte)0x0E);
                break;
            default:
                bus.WriteBusByte(0x0000, enable ? (byte)0x0A : (byte)0x00);
                break;
        }
    }

    private static byte[] ReadBankedSram(IOfficialGbcBus bus, OfficialGbcMapperKind mapper, int totalBytes)
    {
        const int bankSize = 0x2000;
        byte[] result = new byte[totalBytes];
        EnableStandardRam(bus, mapper, true);
        try
        {
            int bankCount = (totalBytes + bankSize - 1) / bankSize;
            for (int bank = 0; bank < bankCount; bank++)
            {
                bus.WriteBusByte(0x4000, (byte)bank);
                int count = Math.Min(bankSize, totalBytes - bank * bankSize);
                ReadSramChunked(bus, 0xA000, result.AsSpan(bank * bankSize, count));
            }
            return result;
        }
        finally
        {
            try { bus.WriteBusByte(0x4000, 0x00); } catch { }
            try { EnableStandardRam(bus, mapper, false); } catch { }
        }
    }

    private static void WriteBankedSram(IOfficialGbcBus bus, OfficialGbcMapperKind mapper, ReadOnlySpan<byte> data)
    {
        const int bankSize = 0x2000;
        EnableStandardRam(bus, mapper, true);
        try
        {
            int bankCount = (data.Length + bankSize - 1) / bankSize;
            for (int bank = 0; bank < bankCount; bank++)
            {
                bus.WriteBusByte(0x4000, (byte)bank);
                int count = Math.Min(bankSize, data.Length - bank * bankSize);
                WriteSramChunked(bus, 0xA000, data.Slice(bank * bankSize, count));
            }
        }
        finally
        {
            try { bus.WriteBusByte(0x4000, 0x00); } catch { }
            try { EnableStandardRam(bus, mapper, false); } catch { }
        }
    }

    // ──────────────────── 2. MBC2（512 × 4-bit 内置 RAM）────────────────────

    private static byte[] ReadMbc2(IOfficialGbcBus bus)
    {
        byte[] result = new byte[OfficialGbcSavePlan.Mbc2Bytes];
        bus.WriteBusByte(0x0000, 0x0A); // bit8 = 0
        try
        {
            ReadSramChunked(bus, 0xA000, result);
            for (int i = 0; i < result.Length; i++) result[i] &= 0x0F;
            return result;
        }
        finally
        {
            try { bus.WriteBusByte(0x0000, 0x00); } catch { }
        }
    }

    private static void WriteMbc2(IOfficialGbcBus bus, ReadOnlySpan<byte> data)
    {
        byte[] masked = new byte[OfficialGbcSavePlan.Mbc2Bytes];
        for (int i = 0; i < masked.Length; i++) masked[i] = (byte)(data[i] & 0x0F);
        bus.WriteBusByte(0x0000, 0x0A);
        try
        {
            WriteSramChunked(bus, 0xA000, masked);
        }
        finally
        {
            try { bus.WriteBusByte(0x0000, 0x00); } catch { }
        }
    }

    // ──────────────────── 3. MBC6（32 KiB SRAM + 1 MiB Flash，对齐 FlashGBX 5.2.1 Mapper.py:653-766 & LK_Device.py:1995-2065）────────────────────

    private static void EnableMbc6Flash(IOfficialGbcBus bus, bool enable, bool enableWrite)
    {
        if (enable)
        {
            bus.WriteBusByte(0x1000, 0x01);
            bus.WriteBusByte(0x0C00, 0x01);
            bus.WriteBusByte(0x1000, enableWrite ? (byte)0x01 : (byte)0x00);
            bus.WriteBusByte(0x2800, 0x08);
            bus.WriteBusByte(0x3800, 0x08);
        }
        else
        {
            bus.WriteBusByte(0x1000, 0x01);
            bus.WriteBusByte(0x0C00, 0x00);
            bus.WriteBusByte(0x1000, 0x00);
            bus.WriteBusByte(0x2800, 0x00);
            bus.WriteBusByte(0x3800, 0x00);
        }
    }

    private static void SelectMbc6FlashBank(IOfficialGbcBus bus, int flashBank)
    {
        bus.WriteBusByte(0x2800, 0x08);
        bus.WriteBusByte(0x3800, 0x08);
        bus.WriteBusByte(0x2000, (byte)flashBank);
        bus.WriteBusByte(0x3000, (byte)flashBank);
    }

    private static byte[] ReadMbc6(IOfficialGbcBus bus)
    {
        byte[] result = new byte[OfficialGbcSavePlan.Mbc6TotalBytes];
        EnableMbc6Flash(bus, enable: true, enableWrite: false);
        bus.WriteBusByte(0x0000, 0x0A);
        try
        {
            // 前 32 KiB：8 × 4 KiB SRAM bank
            for (int bank = 0; bank < 8; bank++)
            {
                bus.WriteBusByte(0x0400, (byte)bank);
                bus.WriteBusByte(0x0800, (byte)bank);
                ReadSramChunked(bus, 0xA000, result.AsSpan(bank * 0x1000, 0x1000));
            }
            // 后 1 MiB：128 × 8 KiB Flash bank（映射到 0x4000..0x5FFF）
            for (int flashBank = 0; flashBank < 128; flashBank++)
            {
                SelectMbc6FlashBank(bus, flashBank);
                byte[] chunk = bus.ReadRom(0x4000, 0x2000);
                chunk.CopyTo(result, OfficialGbcSavePlan.Mbc6SramBytes + flashBank * 0x2000);
            }
            return result;
        }
        finally
        {
            try { bus.WriteBusByte(0x0000, 0x00); } catch { }
            try { EnableMbc6Flash(bus, enable: false, enableWrite: false); } catch { }
        }
    }

    private static void WriteMbc6(IOfficialGbcBus bus, ReadOnlySpan<byte> data)
    {
        if (!bus.SupportsMbc6FlashWrite)
            throw new NotSupportedException(ClientText.T("client", "official_mbc6_lk_only",
                "MBC6 Flash save writes require an LK-protocol programmer (GBFlash / GBxCart RW / Joey Jr)."));

        bus.BeginMbc6FlashWrite();
        EnableMbc6Flash(bus, enable: true, enableWrite: true);
        bus.WriteBusByte(0x0000, 0x0A);
        try
        {
            // 1. 写入前 32 KiB SRAM（8 × 4 KiB）
            for (int bank = 0; bank < 8; bank++)
            {
                bus.WriteBusByte(0x0400, (byte)bank);
                bus.WriteBusByte(0x0800, (byte)bank);
                WriteSramChunked(bus, 0xA000, data.Slice(bank * 0x1000, 0x1000));
            }

            // 2. 擦写后 1 MiB Flash（128 × 8 KiB，每 16 个 bank = 128 KiB 扇区擦除一次，按 128 B 编程）
            for (int flashBank = 0; flashBank < 128; flashBank++)
            {
                SelectMbc6FlashBank(bus, flashBank);
                if (flashBank % 16 == 0)
                    EraseMbc6FlashSector(bus, flashBank);

                ReadOnlySpan<byte> bankSlice = data.Slice(OfficialGbcSavePlan.Mbc6SramBytes + flashBank * 0x2000, 0x2000);
                WriteMbc6FlashBank(bus, flashBank, bankSlice);
            }
        }
        finally
        {
            try { bus.WriteBusByte(0x0000, 0x00); } catch { }
            try { EnableMbc6Flash(bus, enable: false, enableWrite: false); } catch { }
        }
    }

    private static void EraseMbc6FlashSector(IOfficialGbcBus bus, int flashBank)
    {
        bus.WriteBusByte(0x2000, 0x01);
        bus.WriteBusByte(0x3000, 0x02);
        bus.WriteBusByte(0x7555, 0xAA);
        bus.WriteBusByte(0x4AAA, 0x55);
        bus.WriteBusByte(0x7555, 0x80);
        bus.WriteBusByte(0x7555, 0xAA);
        bus.WriteBusByte(0x4AAA, 0x55);
        SelectMbc6FlashBank(bus, flashBank);
        bus.WriteBusByte(0x4000, 0x30);

        for (int poll = 0; poll < 500; poll++)
        {
            byte sr = bus.ReadRom(0x4000, 1)[0];
            if (sr == 0x80) return;
            Thread.Sleep(10);
        }
        throw new IOException(ClientText.Tf("client", "official_mbc6_erase_timeout",
            "MBC6 Flash sector erase timed out at bank {0}.", flashBank));
    }

    private static void WriteMbc6FlashBank(IOfficialGbcBus bus, int flashBank, ReadOnlySpan<byte> bankData)
    {
        const int blockSize = 128;
        uint lastAddr = 0x4000;
        for (int offset = 0; offset < bankData.Length; offset += blockSize)
        {
            uint addr = (uint)(0x4000 + offset);
            ReadOnlySpan<byte> block = bankData.Slice(offset, blockSize);
            if (block.IndexOfAnyExcept((byte)0xFF) < 0)
            {
                lastAddr = addr + blockSize;
                continue;
            }

            bus.WriteBusByte(0x2000, 0x01);
            bus.WriteBusByte(0x3000, 0x02);
            bus.WriteBusByte(0x7555, 0xAA);
            bus.WriteBusByte(0x4AAA, 0x55);
            bus.WriteBusByte(0x7555, 0xA0);
            SelectMbc6FlashBank(bus, flashBank);
            bus.WriteMbc6FlashBlock(addr, block.ToArray());

            uint tail = addr + blockSize - 1;
            bus.WriteBusByte(tail, 0x00);
            bool ready = false;
            for (int poll = 0; poll < 100; poll++)
            {
                if (bus.ReadRom(tail, 1)[0] == 0x80) { ready = true; break; }
                Thread.Sleep(1);
            }
            if (!ready)
                throw new IOException(ClientText.Tf("client", "official_mbc6_write_timeout",
                    "MBC6 Flash write timed out at bank {0} offset 0x{1:X4}.", flashBank, offset));
            lastAddr = addr + blockSize;
        }
        bus.WriteBusByte(lastAddr > 0x4000 ? lastAddr - 1 : 0x4000, 0xF0);
    }

    // ──────────────────── 4. MBC7（256B / 512B 串行 EEPROM，对齐 FlashGBX 5.2.1 Mapper.py:767-783 & LK_Device.py:1894,2066）────────────────────

    private static void EnableMbc7Ram(IOfficialGbcBus bus, bool enable)
    {
        bus.WriteBusByte(0x0000, enable ? (byte)0x0A : (byte)0x00);
        bus.WriteBusByte(0x4000, 0x40);
    }

    private static byte[] ReadMbc7(IOfficialGbcBus bus, int totalBytes)
    {
        if (!bus.SupportsMbc7Eeprom)
            throw new NotSupportedException(ClientText.T("client", "official_mbc7_lk_only",
                "GBC MBC7 serial EEPROM requires an LK-protocol programmer (GBFlash / GBxCart RW / Joey Jr)."));

        byte[] result = new byte[totalBytes];
        EnableMbc7Ram(bus, true);
        try
        {
            bus.ReadMbc7Eeprom(0, result);
            return result;
        }
        finally
        {
            try { EnableMbc7Ram(bus, false); } catch { }
        }
    }

    private static void WriteMbc7(IOfficialGbcBus bus, ReadOnlySpan<byte> data)
    {
        if (!bus.SupportsMbc7Eeprom)
            throw new NotSupportedException(ClientText.T("client", "official_mbc7_lk_only",
                "GBC MBC7 serial EEPROM requires an LK-protocol programmer (GBFlash / GBxCart RW / Joey Jr)."));

        EnableMbc7Ram(bus, true);
        try
        {
            bus.WriteMbc7Eeprom(0, data);
        }
        finally
        {
            try { EnableMbc7Ram(bus, false); } catch { }
        }
    }

    // ──────────────────── 5. TAMA5（32B 寄存器型 EEPROM + 40B RTC，对齐 FlashGBX 5.2.1 LK_Device.py:1915,2082 & Mapper.py:1247-1430）────────────────────

    private static void EnableTama5Mapper(IOfficialGbcBus bus)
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
    }

    private static byte ReadTama5Stable(IOfficialGbcBus bus)
    {
        int prev = -1;
        for (int guard = 0; guard < 64; guard++)
        {
            int cur = bus.ReadSramByte(0xA000);
            if (cur == prev) return (byte)cur;
            prev = cur;
        }
        return (byte)Math.Max(0, prev);
    }

    private static byte[] ReadTama5(IOfficialGbcBus bus)
    {
        byte[] result = new byte[OfficialGbcSavePlan.Tama5Bytes];
        EnableTama5Mapper(bus);
        try
        {
            for (int i = 0; i < result.Length; i++)
            {
                bus.WriteSramByte(0xA001, 0x06);
                bus.WriteSramByte(0xA000, (byte)((i >> 4) | 0x02)); // read command
                bus.WriteSramByte(0xA001, 0x07);
                bus.WriteSramByte(0xA000, (byte)(i & 0x0F));

                bus.WriteSramByte(0xA001, 0x0D); // data out (high)
                byte hi = ReadTama5Stable(bus);
                bus.WriteSramByte(0xA001, 0x0C); // data out (low)
                byte lo = ReadTama5Stable(bus);
                result[i] = (byte)(((hi & 0x0F) << 4) | (lo & 0x0F));
            }
            return result;
        }
        finally
        {
            try { bus.SetCsPulse(readPulse: false, writePulse: false); } catch { }
        }
    }

    private static void WriteTama5(IOfficialGbcBus bus, ReadOnlySpan<byte> data)
    {
        EnableTama5Mapper(bus);
        try
        {
            for (int i = 0; i < OfficialGbcSavePlan.Tama5Bytes; i++)
            {
                bus.WriteSramByte(0xA001, 0x05); // data in (high)
                bus.WriteSramByte(0xA000, (byte)(data[i] >> 4));
                bus.WriteSramByte(0xA001, 0x04); // data in (low)
                bus.WriteSramByte(0xA000, (byte)(data[i] & 0x0F));
                bus.WriteSramByte(0xA001, 0x06); // addr high + write cmd (0)
                bus.WriteSramByte(0xA000, (byte)(i >> 4));
                bus.WriteSramByte(0xA001, 0x07); // addr low
                bus.WriteSramByte(0xA000, (byte)(i & 0x0F));
                _ = ReadTama5Stable(bus);
            }
        }
        finally
        {
            try { bus.SetCsPulse(readPulse: false, writePulse: false); } catch { }
        }
    }

    // ──────────────────── 6. HuC-3 RTC 尾标（12 B，对齐 FlashGBX 5.2.1 Mapper.py:1061-1220）────────────────────

    internal static byte[] ReadHuc3RtcFooter(IOfficialGbcBus bus, long? unixNow = null)
    {
        void PulseCmd(byte val)
        {
            bus.WriteBusByte(0x0000, 0x0B);
            bus.WriteSramByte(0xA000, val);
            bus.WriteBusByte(0x0000, 0x0D);
            bus.WriteSramByte(0xA000, 0xFE);
            Thread.Sleep(10);
            bus.WriteBusByte(0x0000, 0x0C);
        }

        PulseCmd(0x60);
        bus.WriteBusByte(0x0000, 0x00);
        PulseCmd(0x40);
        bus.WriteBusByte(0x0000, 0x00);

        uint rtc = 0;
        for (int i = 0; i < 6; i++)
        {
            PulseCmd(0x10);
            rtc |= (uint)(bus.ReadSramByte(0xA000) & 0x0F) << (i * 4);
            bus.WriteBusByte(0x0000, 0x00);
            Thread.Sleep(10);
        }

        byte[] footer = new byte[OfficialGbcSavePlan.Huc3RtcFooterBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(0, 4), rtc);
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(4, 8), (ulong)(unixNow ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        return footer;
    }

    internal static void WriteHuc3RtcFooter(IOfficialGbcBus bus, ReadOnlySpan<byte> footer, bool advance, long? unixNow = null)
    {
        uint raw = BinaryPrimitives.ReadUInt32LittleEndian(footer[..4]);
        int totalMinutes = (int)(raw & 0xFFF);
        int days = (int)((raw >> 12) & 0xFFF);
        if (advance)
        {
            bool allZero = footer.IndexOfAnyExcept((byte)0) < 0;
            if (allZero)
            {
                totalMinutes = 0;
                days = 0;
            }
            else
            {
                ulong tsThen = BinaryPrimitives.ReadUInt64LittleEndian(footer.Slice(4, 8));
                long now = unixNow ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (now > (long)tsThen)
                {
                    long deltaMinutes = (now - (long)tsThen) / 60;
                    long sum = (long)days * 1440 + totalMinutes + deltaMinutes;
                    days = (int)((sum / 1440) & 0xFFF);
                    totalMinutes = (int)(sum % 1440);
                }
            }
        }

        uint packed = ((uint)(totalMinutes & 0xFFF)) | ((uint)(days & 0xFFF) << 12);
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, packed);

        bus.WriteBusByte(0x0000, 0x0A);
        try
        {
            void Latch(byte cmd)
            {
                bus.WriteBusByte(0x0000, 0x0B);
                bus.WriteSramByte(0xA000, cmd);
                bus.WriteBusByte(0x0000, 0x0D);
                bus.WriteSramByte(0xA000, 0xFE);
                bus.WriteBusByte(0x0000, 0x0C);
                bus.WriteBusByte(0x0000, 0x00);
            }

            Latch(0x60);
            Latch(0x40);
            for (int i = 0; i < 3; i++)
            {
                WriteHuc3Nibble(bus, (byte)(0x30 | (bytes[i] & 0x0F)));
                WriteHuc3Nibble(bus, (byte)(0x30 | ((bytes[i] >> 4) & 0x0F)));
            }
            WriteHuc3Nibble(bus, 0x31);
            bus.WriteBusByte(0x0000, 0x0B);
            bus.WriteSramByte(0xA000, 0x61);
            bus.WriteBusByte(0x0000, 0x0D);
            bus.WriteSramByte(0xA000, 0xFE);
            bus.WriteBusByte(0x0000, 0x00);
        }
        finally
        {
            try { bus.WriteBusByte(0x0000, 0x00); } catch { }
        }
    }

    private static void WriteHuc3Nibble(IOfficialGbcBus bus, byte value)
    {
        bus.WriteBusByte(0x0000, 0x0B);
        bus.WriteSramByte(0xA000, value);
        bus.WriteBusByte(0x0000, 0x0D);
        bus.WriteSramByte(0xA000, 0xFE);
        bus.WriteBusByte(0x0000, 0x00);
        bus.WriteBusByte(0x0000, 0x0D);
    }

    // ──────────────────── 7. TAMA5 RTC 尾标（40 B，对齐 FlashGBX 5.2.1 Mapper.py:1284-1396）────────────────────

    internal static byte[] ReadTama5RtcFooter(IOfficialGbcBus bus, long? unixNow = null)
    {
        EnableTama5Mapper(bus);
        byte[] footer = new byte[OfficialGbcSavePlan.Tama5RtcFooterBytes];
        try
        {
            for (int page = 0; page < 4; page++)
            {
                for (int reg = 0; reg < 0x10; reg++)
                {
                    bus.WriteSramByte(0xA001, 0x06);
                    bus.WriteSramByte(0xA000, 0x08);
                    bus.WriteSramByte(0xA001, 0x04);
                    bus.WriteSramByte(0xA000, (byte)reg);
                    bus.WriteSramByte(0xA001, 0x07);
                    bus.WriteSramByte(0xA000, (byte)((page << 1) + 1));
                    bus.WriteSramByte(0xA001, 0x0C);
                    _ = ReadTama5Stable(bus);
                    byte nibble = (byte)(bus.ReadSramByte(0xA000) & 0x0F);
                    int idx = page * 8 + (reg >> 1);
                    if ((reg & 1) == 0) footer[idx] = nibble;
                    else footer[idx] |= (byte)(nibble << 4);
                }
            }
            BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(32, 8), (ulong)(unixNow ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            bus.WriteSramByte(0xA001, 0x00);
            return footer;
        }
        finally
        {
            try { bus.SetCsPulse(readPulse: false, writePulse: false); } catch { }
        }
    }

    internal static void WriteTama5RtcFooter(IOfficialGbcBus bus, ReadOnlySpan<byte> footer, bool advance, long? unixNow = null)
    {
        byte[] buffer = footer.ToArray();
        if (advance && buffer.AsSpan(0, 32).IndexOfAnyExcept((byte)0) >= 0)
        {
            ulong tsThen = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(32, 8));
            long now = unixNow ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (now > (long)tsThen)
            {
                int sec = FromBcd(buffer[0x00]);
                int min = FromBcd(buffer[0x01]);
                int hour = FromBcd(buffer[0x02]);
                int day = FromBcd((byte)((buffer[0x03] >> 4) | ((buffer[0x04] & 0x0F) << 4)));
                int month = FromBcd((byte)((buffer[0x04] >> 4) | ((buffer[0x05] & 0x0F) << 4)));
                int year = FromBcd((byte)((buffer[0x05] >> 4) | ((buffer[0x06] & 0x0F) << 4)));
                if (month is >= 1 and <= 12 && day is >= 1 and <= 31 && hour < 24 && min < 60 && sec < 60)
                {
                    int safeYear = 2000 + Math.Clamp(year, 0, 99);
                    int safeDay = Math.Min(day, DateTime.DaysInMonth(safeYear, month));
                    var advanced = new DateTime(safeYear, month, safeDay, hour, min, sec, DateTimeKind.Utc)
                        .AddSeconds(now - (long)tsThen);
                    byte bcdDay = ToBcd(advanced.Day);
                    byte bcdMonth = ToBcd(advanced.Month);
                    byte bcdYear = ToBcd(advanced.Year % 100);
                    buffer[0x00] = ToBcd(advanced.Second);
                    buffer[0x01] = ToBcd(advanced.Minute);
                    buffer[0x02] = ToBcd(advanced.Hour);
                    buffer[0x03] = (byte)(((bcdDay & 0x0F) << 4) | ((int)advanced.DayOfWeek & 0x0F));
                    buffer[0x04] = (byte)((bcdDay >> 4) | ((bcdMonth & 0x0F) << 4));
                    buffer[0x05] = (byte)((bcdMonth >> 4) | ((bcdYear & 0x0F) << 4));
                    buffer[0x06] = (byte)(bcdYear >> 4);
                    buffer[0x0D] = (byte)(((advanced.Year % 4) << 4) | 1);
                }
            }
        }

        EnableTama5Mapper(bus);
        try
        {
            for (int page = 0; page < 4; page++)
            {
                if (page == 0)
                {
                    bus.WriteSramByte(0xA001, 0x06);
                    bus.WriteSramByte(0xA000, 0x04);
                    bus.WriteSramByte(0xA001, 0x07);
                    bus.WriteSramByte(0xA000, 0x01);
                }
                for (int reg = 0; reg < 0x0D; reg++)
                {
                    byte b = buffer[page * 8 + (reg >> 1)];
                    byte nibble = (reg & 1) == 0 ? (byte)(b & 0x0F) : (byte)(b >> 4);
                    bus.WriteSramByte(0xA001, 0x06);
                    bus.WriteSramByte(0xA000, 0x08);
                    bus.WriteSramByte(0xA001, 0x04);
                    bus.WriteSramByte(0xA000, (byte)reg);
                    bus.WriteSramByte(0xA001, 0x05);
                    bus.WriteSramByte(0xA000, nibble);
                    bus.WriteSramByte(0xA001, 0x07);
                    bus.WriteSramByte(0xA000, (byte)(page << 1));
                    bus.WriteSramByte(0xA001, 0x0C);
                    _ = ReadTama5Stable(bus);
                }
            }
        }
        finally
        {
            try { bus.SetCsPulse(readPulse: false, writePulse: false); } catch { }
        }
    }

    private static int FromBcd(byte v) => ((v >> 4) * 10) + (v & 0x0F);
    private static byte ToBcd(int v) => (byte)(((v / 10) << 4) | (v % 10));

    // ──────────────────── 分块读写辅助 ────────────────────

    private static void ReadSramChunked(IOfficialGbcBus bus, uint startAddress, Span<byte> destination)
    {
        const int chunkSize = 0x200;
        for (int offset = 0; offset < destination.Length; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, destination.Length - offset);
            bus.ReadSram(startAddress + (uint)offset, destination.Slice(offset, count));
        }
    }

    private static void WriteSramChunked(IOfficialGbcBus bus, uint startAddress, ReadOnlySpan<byte> data)
    {
        const int chunkSize = 0x100;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, data.Length - offset);
            bus.WriteSram(startAddress + (uint)offset, data.Slice(offset, count));
        }
    }
}

internal sealed class OfficialGbcBus(WaterDeviceProtocol device) : IOfficialGbcBus
{
    private void Require(bool ok)
    {
        if (!ok) throw new IOException(device.DescribeLastAckFailure());
    }

    public byte[] ReadRom(uint address, int length)
    {
        byte[] buf = new byte[length];
        Require(device.TryReadGbc(address, buf, 2000));
        return buf;
    }

    public void WriteBusByte(uint address, byte value) =>
        Require(device.TryWriteGbc(address, [value], 2000));

    public void WriteSramByte(uint address, byte value)
    {
        device.Bus.WriteGbcSramByte(address, value);
    }

    public byte ReadSramByte(uint address)
    {
        byte[] buf = new byte[1];
        Require(device.TryReadGbc(address, buf, 2000));
        return buf[0];
    }

    public void ReadSram(uint address, Span<byte> destination)
    {
        byte[] buf = new byte[destination.Length];
        Require(device.TryReadGbc(address, buf, 2000));
        buf.CopyTo(destination);
    }

    public void WriteSram(uint address, ReadOnlySpan<byte> data) =>
        Require(device.TryWriteGbc(address, data.ToArray(), 2000));

    public void ResetMbc() => device.Bus.ResetGbcMbc();

    public void SetCsPulse(bool readPulse, bool writePulse) =>
        device.Bus.SetGbCsPulse(readPulse, writePulse);

    public bool SupportsMbc7Eeprom => device.Bus.SupportsGbcMbc7Eeprom;

    public void ReadMbc7Eeprom(uint address, Span<byte> destination)
    {
        byte[] buf = new byte[destination.Length];
        device.ReadGbcMbc7Eeprom(address, buf);
        buf.CopyTo(destination);
    }

    public void WriteMbc7Eeprom(uint address, ReadOnlySpan<byte> data) =>
        device.WriteGbcMbc7Eeprom(address, data.ToArray());

    public bool SupportsMbc6FlashWrite => device.Bus.SupportsGbcMbc6FlashWrite;

    public void BeginMbc6FlashWrite() => device.Bus.BeginGbcMbc6FlashWrite();

    public void WriteMbc6FlashBlock(uint address, byte[] data) =>
        device.Bus.WriteGbcMbc6FlashBlock(address, data);

    public byte[]? TransferByLink(byte[]? input) => device.GbLinkGbc?.TransferSave(input);
}
