using System.Buffers.Binary;

namespace ChisFlashWaterClient;

/// <summary>
/// GBA（S3511）16 字节 RTC 存档尾标，兼容 mGBA（GBASavedataRTCBuffer）与 FlashGBX 4.4。
/// 布局：time[7] (BCD: YY MM DD WW HH MM SS) + control[1] + lastLatch[8] (uint64 LE UTC 秒)。
/// </summary>
internal readonly record struct GbaRtcFooter(
    byte YearBcd,
    byte MonthBcd,
    byte DayBcd,
    byte WeekdayBcd,
    byte HourBcd,
    byte MinuteBcd,
    byte SecondBcd,
    byte Control,
    ulong LastLatchUnixSeconds,
    bool IsReset = false)
{
    internal const int ByteLength = 16;
    internal const byte DefaultControl24Hour = 0x40;
    internal const byte PowerLossResetFlag = 0x80;
    internal const byte LegacyFlashGbxPlaceholderControl = 0x01;

    /// <summary>解析出的有效控制字节（旧版 FlashGBX 填入的 0x01 占位符按 mGBA 规则回落为 0x40）。</summary>
    internal byte EffectiveControl => Control == LegacyFlashGbxPlaceholderControl ? DefaultControl24Hour : Control;

    /// <summary>将 7 字节时间字段写入目标缓冲区。</summary>
    internal void CopyTimeBytes(Span<byte> destination)
    {
        destination[0] = YearBcd;
        destination[1] = MonthBcd;
        destination[2] = DayBcd;
        destination[3] = WeekdayBcd;
        destination[4] = HourBcd;
        destination[5] = MinuteBcd;
        destination[6] = SecondBcd;
    }

    /// <summary>按 FlashGBX / mGBA 规范生成 16 字节尾标。</summary>
    internal byte[] ToBytes()
    {
        byte[] result = new byte[ByteLength];
        WriteTo(result);
        return result;
    }

    internal void WriteTo(Span<byte> destination)
    {
        if (destination.Length < ByteLength)
            throw new ArgumentException($"GBA RTC footer buffer requires at least {ByteLength} bytes.", nameof(destination));
        if (IsReset)
        {
            destination[..ByteLength].Fill(0xFF);
            return;
        }
        CopyTimeBytes(destination);
        destination[7] = Control;
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(8, 8), LastLatchUnixSeconds);
    }

    /// <summary>尝试将 BCD 字段转为本地/无时区日历时间（2000~2099）。</summary>
    internal bool TryGetDateTime(out DateTime dateTime)
    {
        dateTime = default;
        if (IsReset) return false;
        if (!RtcSaveFooterCodec.TryDecodeBcd(YearBcd, out int yy) ||
            !RtcSaveFooterCodec.TryDecodeBcd(MonthBcd, out int mm) ||
            !RtcSaveFooterCodec.TryDecodeBcd(DayBcd, out int dd) ||
            !RtcSaveFooterCodec.TryDecodeBcd((byte)(HourBcd & 0x3F), out int hh) ||
            !RtcSaveFooterCodec.TryDecodeBcd((byte)(MinuteBcd & 0x7F), out int mi) ||
            !RtcSaveFooterCodec.TryDecodeBcd((byte)(SecondBcd & 0x7F), out int ss))
            return false;
        if (mm is < 1 or > 12 || dd is < 1 or > 31 || hh > 23 || mi > 59 || ss > 59)
            return false;
        try
        {
            dateTime = new DateTime(2000 + yy, mm, dd, hh, mi, ss);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>从日历时间与控制字构造尾标。</summary>
    internal static GbaRtcFooter FromDateTime(DateTime dateTime, byte control = DefaultControl24Hour, ulong? unixSeconds = null,
        bool setPmBit = false)
    {
        if (dateTime.Year is < 2000 or > 2099)
            throw new ArgumentOutOfRangeException(nameof(dateTime), "GBA S3511 RTC only supports years 2000-2099.");
        byte hourBcd = RtcSaveFooterCodec.EncodeBcd(dateTime.Hour);
        if (setPmBit && dateTime.Hour >= 12)
            hourBcd |= 0x80;
        byte weekday = (byte)dateTime.DayOfWeek;
        ulong ts = unixSeconds ?? (ulong)Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return new GbaRtcFooter(
            YearBcd: RtcSaveFooterCodec.EncodeBcd(dateTime.Year - 2000),
            MonthBcd: RtcSaveFooterCodec.EncodeBcd(dateTime.Month),
            DayBcd: RtcSaveFooterCodec.EncodeBcd(dateTime.Day),
            WeekdayBcd: RtcSaveFooterCodec.EncodeBcd(weekday),
            HourBcd: hourBcd,
            MinuteBcd: RtcSaveFooterCodec.EncodeBcd(dateTime.Minute),
            SecondBcd: RtcSaveFooterCodec.EncodeBcd(dateTime.Second),
            Control: control,
            LastLatchUnixSeconds: ts);
    }

    /// <summary>
    /// 按 (nowUtc - LastLatchUnixSeconds) 推进 RTC 时间；全 0xFF 复位尾标返回 2000-01-01 00:00:00 与 0xC0。
    /// </summary>
    internal GbaRtcFooter Advance(DateTimeOffset nowUtc)
    {
        if (IsReset)
            return FromDateTime(new DateTime(2000, 1, 1, 0, 0, 0), DefaultControl24Hour | PowerLossResetFlag,
                (ulong)Math.Max(0, nowUtc.ToUnixTimeSeconds()), setPmBit: false);

        ulong nowTs = (ulong)Math.Max(0, nowUtc.ToUnixTimeSeconds());
        if (nowTs <= LastLatchUnixSeconds || !TryGetDateTime(out DateTime baseTime))
            return this;

        TimeSpan elapsed = TimeSpan.FromSeconds(nowTs - LastLatchUnixSeconds);
        DateTime next = baseTime + elapsed;
        if (next.Year > 2099) next = new DateTime(2099, 12, 31, 23, 59, 59);
        int daysPassed = (next.Date - baseTime.Date).Days;
        int baseWeekday = RtcSaveFooterCodec.TryDecodeBcd(WeekdayBcd, out int w) ? w : (int)baseTime.DayOfWeek;
        int nextWeekday = ((baseWeekday + daysPassed) % 7 + 7) % 7;
        byte hourBcd = RtcSaveFooterCodec.EncodeBcd(next.Hour);
        if (next.Hour >= 12) hourBcd |= 0x80;

        return new GbaRtcFooter(
            YearBcd: RtcSaveFooterCodec.EncodeBcd(next.Year - 2000),
            MonthBcd: RtcSaveFooterCodec.EncodeBcd(next.Month),
            DayBcd: RtcSaveFooterCodec.EncodeBcd(next.Day),
            WeekdayBcd: RtcSaveFooterCodec.EncodeBcd(nextWeekday),
            HourBcd: hourBcd,
            MinuteBcd: RtcSaveFooterCodec.EncodeBcd(next.Minute),
            SecondBcd: RtcSaveFooterCodec.EncodeBcd(next.Second),
            Control: EffectiveControl,
            LastLatchUnixSeconds: nowTs);
    }
}

/// <summary>
/// GB / GBC（MBC3）48 字节 RTC 存档尾标，兼容 BGB / VBA-M / mGBA（GBMBCRTCSaveBuffer）与 FlashGBX 4.4。
/// 布局：5 个 uint32 LE 当前计数 + 5 个 uint32 LE 锁存寄存器 + 1 个 uint64 LE UTC 秒时间戳。
/// </summary>
internal readonly record struct Mbc3RtcFooter(
    byte Seconds,
    byte Minutes,
    byte Hours,
    ushort Days,
    byte DaysHighFlags,
    byte LatchedSeconds,
    byte LatchedMinutes,
    byte LatchedHours,
    ushort LatchedDays,
    byte LatchedDaysHighFlags,
    ulong UnixTimeSeconds,
    bool IsReset = false)
{
    internal const int ByteLength = 48;
    internal const int LegacyByteLength = 44;
    internal const byte HaltFlag = 0x40;
    internal const byte CarryFlag = 0x80;

    /// <summary>完整 RTC DH 字节（bit0 = 天数第 9 位，bit6 = Halt，bit7 = Carry）。</summary>
    internal byte RegisterDaysHigh => (byte)((DaysHighFlags & (HaltFlag | CarryFlag)) | ((Days >> 8) & 0x01));

    internal byte RegisterLatchedDaysHigh =>
        (byte)((LatchedDaysHighFlags & (HaltFlag | CarryFlag)) | ((LatchedDays >> 8) & 0x01));

    internal byte[] ToBytes()
    {
        byte[] result = new byte[ByteLength];
        WriteTo(result);
        return result;
    }

    internal void WriteTo(Span<byte> destination)
    {
        if (destination.Length < ByteLength)
            throw new ArgumentException($"MBC3 RTC footer buffer requires at least {ByteLength} bytes.", nameof(destination));
        if (IsReset)
        {
            destination[..ByteLength].Clear();
            return;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0, 4), Seconds);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), Minutes);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), Hours);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(12, 4), (uint)(Days & 0xFF));
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(16, 4), RegisterDaysHigh);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(20, 4), LatchedSeconds);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(24, 4), LatchedMinutes);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(28, 4), LatchedHours);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(32, 4), (uint)(LatchedDays & 0xFF));
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(36, 4), RegisterLatchedDaysHigh);
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(40, 8), UnixTimeSeconds);
    }

    /// <summary>生成 5 个 MBC3 RTC 寄存器值（对应 0x08..0x0C）。</summary>
    internal byte[] ToRegisterBytes() =>
    [
        (byte)(Seconds % 60),
        (byte)(Minutes % 60),
        (byte)(Hours % 24),
        (byte)(Days & 0xFF),
        RegisterDaysHigh,
    ];

    /// <summary>从 5 个寄存器值（0x08..0x0C）与当前时间戳构造（锁存区与当前计数同步，对齐 FlashGBX）。</summary>
    internal static Mbc3RtcFooter FromRegisters(ReadOnlySpan<byte> registers, ulong? unixSeconds = null)
    {
        if (registers.Length < 5)
            throw new ArgumentException("MBC3 RTC registers require 5 bytes (0x08..0x0C).", nameof(registers));
        byte sec = registers[0];
        byte min = registers[1];
        byte hour = registers[2];
        ushort days = (ushort)(registers[3] | ((registers[4] & 0x01) << 8));
        byte dhFlags = (byte)(registers[4] & (HaltFlag | CarryFlag));
        ulong ts = unixSeconds ?? (ulong)Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return new Mbc3RtcFooter(sec, min, hour, days, dhFlags, sec, min, hour, days, dhFlags, ts);
    }

    /// <summary>
    /// 按 (nowUtc - UnixTimeSeconds) 推进 RTC 计数；若处于 Halt 或时间戳未前进则保持不变；
    /// 天数达到 512 时自动置位 Carry（0x80）并对 512 取模。
    /// </summary>
    internal Mbc3RtcFooter Advance(DateTimeOffset nowUtc)
    {
        ulong nowTs = (ulong)Math.Max(0, nowUtc.ToUnixTimeSeconds());
        if (IsReset)
            return new Mbc3RtcFooter(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, nowTs);
        if ((DaysHighFlags & HaltFlag) != 0 || nowTs <= UnixTimeSeconds)
            return this;

        long totalSeconds = (Days & 0x1FF) * 86400L + (Hours % 24) * 3600L + (Minutes % 60) * 60L + (Seconds % 60);
        totalSeconds += (long)(nowTs - UnixTimeSeconds);
        long totalDays = totalSeconds / 86400L;
        long rem = totalSeconds % 86400L;
        byte nextHours = (byte)(rem / 3600L);
        byte nextMinutes = (byte)((rem % 3600L) / 60L);
        byte nextSeconds = (byte)(rem % 60L);
        byte flags = (byte)(DaysHighFlags & CarryFlag);
        if (totalDays >= 512)
        {
            flags |= CarryFlag;
            totalDays %= 512;
        }
        ushort nextDays = (ushort)totalDays;
        return new Mbc3RtcFooter(nextSeconds, nextMinutes, nextHours, nextDays, flags,
            nextSeconds, nextMinutes, nextHours, nextDays, flags, nowTs);
    }
}

/// <summary>
/// 通用 RTC 存档尾标编解码器（GBA 16 字节 / GBC MBC3 48 字节及兼容 44 字节）。
/// 用于在导出/导入存档时与 mGBA、BGB、VBA-M、FlashGBX 互通时钟，同时防止尾标被误写入 SRAM/FLASH。
/// </summary>
internal static class RtcSaveFooterCodec
{
    /// <summary>识别并剥离 GBA 16 字节 RTC 尾标（按 mGBA 规则仅在 length &amp; 0xFF == 16 时匹配）。</summary>
    internal static bool TryParseGba(ReadOnlySpan<byte> saveBytes, out int rawSaveLength, out GbaRtcFooter footer)
    {
        rawSaveLength = saveBytes.Length;
        footer = default;
        if (saveBytes.Length <= GbaRtcFooter.ByteLength || (saveBytes.Length & 0xFF) != GbaRtcFooter.ByteLength)
            return false;

        int rawLen = saveBytes.Length - GbaRtcFooter.ByteLength;
        ReadOnlySpan<byte> tail = saveBytes.Slice(rawLen, GbaRtcFooter.ByteLength);
        bool allFf = true;
        for (int i = 0; i < tail.Length; i++)
        {
            if (tail[i] != 0xFF) { allFf = false; break; }
        }
        if (allFf)
        {
            rawSaveLength = rawLen;
            footer = new GbaRtcFooter(0, 1, 1, 0, 0, 0, 0,
                GbaRtcFooter.DefaultControl24Hour | GbaRtcFooter.PowerLossResetFlag, 0, IsReset: true);
            return true;
        }

        rawSaveLength = rawLen;
        footer = new GbaRtcFooter(
            YearBcd: tail[0],
            MonthBcd: tail[1],
            DayBcd: tail[2],
            WeekdayBcd: tail[3],
            HourBcd: tail[4],
            MinuteBcd: tail[5],
            SecondBcd: tail[6],
            Control: tail[7],
            LastLatchUnixSeconds: BinaryPrimitives.ReadUInt64LittleEndian(tail.Slice(8, 8)));
        return true;
    }

    /// <summary>在纯 GBA 存档末尾追加 16 字节 RTC 尾标。</summary>
    internal static byte[] AppendGba(ReadOnlySpan<byte> rawSave, GbaRtcFooter footer)
    {
        byte[] result = new byte[rawSave.Length + GbaRtcFooter.ByteLength];
        rawSave.CopyTo(result);
        footer.WriteTo(result.AsSpan(rawSave.Length, GbaRtcFooter.ByteLength));
        return result;
    }

    /// <summary>识别并剥离 GB/GBC MBC3 48 字节（或旧 44 字节）RTC 尾标。</summary>
    internal static bool TryParseMbc3(ReadOnlySpan<byte> saveBytes, out int rawSaveLength, out Mbc3RtcFooter footer)
    {
        rawSaveLength = saveBytes.Length;
        footer = default;
        int footerLen = saveBytes.Length & 0xFF;
        if (footerLen is not (Mbc3RtcFooter.ByteLength or Mbc3RtcFooter.LegacyByteLength) || saveBytes.Length <= footerLen)
            return false;

        int rawLen = saveBytes.Length - footerLen;
        ReadOnlySpan<byte> tail = saveBytes.Slice(rawLen, footerLen);
        bool allZero = true;
        for (int i = 0; i < tail.Length; i++)
        {
            if (tail[i] != 0) { allZero = false; break; }
        }
        if (allZero)
        {
            rawSaveLength = rawLen;
            footer = new Mbc3RtcFooter(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, IsReset: true);
            return true;
        }

        uint sec = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(0, 4));
        uint min = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(4, 4));
        uint hour = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(8, 4));
        uint daysLow = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(12, 4));
        uint daysHi = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(16, 4));
        uint lSec = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(20, 4));
        uint lMin = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(24, 4));
        uint lHour = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(28, 4));
        uint lDaysLow = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(32, 4));
        uint lDaysHi = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(36, 4));
        ulong ts = footerLen == Mbc3RtcFooter.ByteLength
            ? BinaryPrimitives.ReadUInt64LittleEndian(tail.Slice(40, 8))
            : BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(40, 4));

        rawSaveLength = rawLen;
        footer = new Mbc3RtcFooter(
            Seconds: (byte)(sec & 0x3F),
            Minutes: (byte)(min & 0x3F),
            Hours: (byte)(hour & 0x1F),
            Days: (ushort)((daysLow & 0xFF) | ((daysHi & 0x01) << 8)),
            DaysHighFlags: (byte)(daysHi & (Mbc3RtcFooter.HaltFlag | Mbc3RtcFooter.CarryFlag)),
            LatchedSeconds: (byte)(lSec & 0x3F),
            LatchedMinutes: (byte)(lMin & 0x3F),
            LatchedHours: (byte)(lHour & 0x1F),
            LatchedDays: (ushort)((lDaysLow & 0xFF) | ((lDaysHi & 0x01) << 8)),
            LatchedDaysHighFlags: (byte)(lDaysHi & (Mbc3RtcFooter.HaltFlag | Mbc3RtcFooter.CarryFlag)),
            UnixTimeSeconds: ts);
        return true;
    }

    /// <summary>在纯 GBC 存档末尾追加 48 字节 MBC3 RTC 尾标。</summary>
    internal static byte[] AppendMbc3(ReadOnlySpan<byte> rawSave, Mbc3RtcFooter footer)
    {
        byte[] result = new byte[rawSave.Length + Mbc3RtcFooter.ByteLength];
        rawSave.CopyTo(result);
        footer.WriteTo(result.AsSpan(rawSave.Length, Mbc3RtcFooter.ByteLength));
        return result;
    }

    internal static byte EncodeBcd(int value)
    {
        if (value is < 0 or > 99)
            throw new ArgumentOutOfRangeException(nameof(value), $"BCD value must be between 0 and 99, got {value}.");
        return (byte)(((value / 10) << 4) | (value % 10));
    }

    internal static bool TryDecodeBcd(byte bcd, out int value)
    {
        int hi = (bcd >> 4) & 0x0F;
        int lo = bcd & 0x0F;
        if (hi > 9 || lo > 9)
        {
            value = 0;
            return false;
        }
        value = hi * 10 + lo;
        return true;
    }
}
