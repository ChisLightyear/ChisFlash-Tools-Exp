using System.Buffers.Binary;

namespace ChisFlashWaterClient;

/// <summary>GBA 宝可梦 Gen 3（红/蓝/绿宝石）SaveBlock2 的 struct Time（s16 days, s8 h/m/s）。</summary>
internal readonly record struct Gen3ClockTime(short Days, sbyte Hours, sbyte Minutes, sbyte Seconds)
{
    internal TimeSpan ToTimeSpan() =>
        TimeSpan.FromDays(Days) + TimeSpan.FromHours(Hours) + TimeSpan.FromMinutes(Minutes) + TimeSpan.FromSeconds(Seconds);

    internal static Gen3ClockTime ReadFrom(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadInt16LittleEndian(bytes[..2]),
        unchecked((sbyte)bytes[2]),
        unchecked((sbyte)bytes[3]),
        unchecked((sbyte)bytes[4]));

    internal string FormatSigned()
    {
        var ts = ToTimeSpan();
        string sign = ts < TimeSpan.Zero ? "-" : "+";
        var abs = ts.Duration();
        return $"{sign}{abs.Days}d {abs.Hours:00}:{abs.Minutes:00}:{abs.Seconds:00}";
    }
}

/// <summary>GBA Gen 3 存档 RTC 偏置信息（SaveBlock2 / Section 0）。</summary>
internal sealed record Gen3RtcSaveInfo(
    string SlotName,
    uint SaveIndex,
    string GameHint,
    Gen3ClockTime LocalTimeOffset,
    Gen3ClockTime LastBerryTreeUpdate);

/// <summary>GBC 宝可梦 Gen 2（金/银/水晶）存档起始时间偏置。</summary>
internal sealed record Gen2RtcSaveInfo(
    string EditionHint,
    byte StartDay,
    byte StartHour,
    byte StartMinute,
    byte StartSecond);

/// <summary>
/// 存档 RTC 偏置解析与反算引擎（纯离线算法，不修改存档内容，仅用于反算卡带硬件 RTC）。
/// GBA Gen 3 对齐 pret/pokeemerald (src/rtc.c, include/global.h)：
///   - Section 0 footer: +0xFF4 sectionId(0), +0xFF6 checksum, +0xFF8 signature(0x08012025), +0xFFC saveIndex
///   - SaveBlock2: +0x98 localTimeOffset (8B), +0xA0 lastBerryTreeUpdate (8B)
///   - 公式：gLocalTime = (hwRtc - 2000-01-01) - localTimeOffset  =>  hwRtc = 2000-01-01 + targetLocal + localTimeOffset
/// </summary>
internal static class RtcSaveOffsetCodec
{
    internal static readonly DateTime Gen3RtcEpoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
    internal const uint Gen3SectionSignature = 0x08012025u;
    private const int Gen3SectorSize = 0x1000;
    private const int Gen3SlotSectors = 14;
    private const int Gen3SlotBytes = Gen3SectorSize * Gen3SlotSectors; // 0xE000
    private const int Gen3RsSection0Size = 3884;
    private const int Gen3EmeraldSection0Size = 3968;

    /// <summary>计算 GBA Gen 3 单个 Sector 的 16-bit 校验和。</summary>
    internal static ushort ComputeGen3Checksum(ReadOnlySpan<byte> sector, int dataLength)
    {
        uint sum = 0;
        int aligned = dataLength & ~3;
        for (int i = 0; i < aligned; i += 4)
            sum += BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(i, 4));
        return (ushort)(((sum >> 16) + sum) & 0xFFFFu);
    }

    /// <summary>从 128 KiB（或 64 KiB / 带 16B RTC 尾标）GBA 存档解析 Gen 3 最新有效 Section 0 的 RTC 偏置。</summary>
    internal static bool TryParseGen3Save(ReadOnlySpan<byte> saveBytes, out Gen3RtcSaveInfo? info)
    {
        info = null;
        if (saveBytes.Length < Gen3SlotBytes) return false;

        int rawLen = saveBytes.Length;
        if (RtcSaveFooterCodec.TryParseGba(saveBytes, out int strippedLen, out _))
            rawLen = strippedLen;
        if (rawLen < Gen3SlotBytes) return false;

        int slotCount = rawLen >= Gen3SlotBytes * 2 ? 2 : 1;
        Gen3RtcSaveInfo? best = null;

        for (int slot = 0; slot < slotCount; slot++)
        {
            int slotOffset = slot * Gen3SlotBytes;
            for (int sec = 0; sec < Gen3SlotSectors; sec++)
            {
                var sector = saveBytes.Slice(slotOffset + sec * Gen3SectorSize, Gen3SectorSize);
                ushort sectionId = BinaryPrimitives.ReadUInt16LittleEndian(sector.Slice(0xFF4, 2));
                if (sectionId != 0) continue;
                uint signature = BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(0xFF8, 4));
                if (signature != Gen3SectionSignature) continue;

                ushort expectedChecksum = BinaryPrimitives.ReadUInt16LittleEndian(sector.Slice(0xFF6, 2));
                bool isEmerald = ComputeGen3Checksum(sector, Gen3EmeraldSection0Size) == expectedChecksum;
                bool isRs = !isEmerald && ComputeGen3Checksum(sector, Gen3RsSection0Size) == expectedChecksum;
                if (!isEmerald && !isRs) continue;

                uint saveIndex = BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(0xFFC, 4));
                var localOffset = Gen3ClockTime.ReadFrom(sector.Slice(0x98, 8));
                var lastBerry = Gen3ClockTime.ReadFrom(sector.Slice(0xA0, 8));
                string gameHint = isEmerald ? "Emerald" : "Ruby/Sapphire";
                var candidate = new Gen3RtcSaveInfo(slot == 0 ? "Slot A" : "Slot B", saveIndex, gameHint, localOffset, lastBerry);

                if (best is null || candidate.SaveIndex > best.SaveIndex)
                    best = candidate;
            }
        }

        if (best is null) return false;
        info = best;
        return true;
    }

    /// <summary>根据硬件 S3511 时间与存档偏置，推算游戏内当前本地时间及是否落后于上次树果刷新时间。</summary>
    internal static (TimeSpan LocalTime, bool IsBehindBerryUpdate) ComputeGen3LocalTime(DateTime hwRtc, Gen3RtcSaveInfo info)
    {
        TimeSpan hwElapsed = hwRtc - Gen3RtcEpoch;
        TimeSpan local = hwElapsed - info.LocalTimeOffset.ToTimeSpan();
        bool behind = local < info.LastBerryTreeUpdate.ToTimeSpan();
        return (local, behind);
    }

    /// <summary>由目标游戏内本地时间反算应写入卡带的硬件 S3511 日期时间。</summary>
    internal static DateTime ComputeGen3HardwareRtcForLocalTime(TimeSpan targetLocal, Gen3RtcSaveInfo info)
    {
        DateTime hw = Gen3RtcEpoch + targetLocal + info.LocalTimeOffset.ToTimeSpan();
        if (hw.Year < 2000) return new DateTime(2000, 1, 1, hw.Hour, hw.Minute, hw.Second);
        if (hw.Year > 2099) return new DateTime(2099, 12, 31, hw.Hour, hw.Minute, hw.Second);
        return hw;
    }

    /// <summary>
    /// 按目标游戏内时分秒 + 安全天数裕量，自动反算不会触发树果/时钟停滞的硬件 S3511 日期时间。
    /// </summary>
    internal static DateTime ComputeGen3SafeHardwareRtc(
        Gen3RtcSaveInfo info,
        DateTime currentHwRtc,
        int targetHour,
        int targetMinute,
        int targetSecond,
        int extraDaysAfterBerry = 1)
    {
        var (currentLocal, _) = ComputeGen3LocalTime(currentHwRtc, info);
        int currentLocalDays = (int)Math.Floor(currentLocal.TotalDays);
        int minSafeDays = Math.Max(currentLocalDays, info.LastBerryTreeUpdate.Days + Math.Max(0, extraDaysAfterBerry));
        if (minSafeDays < 0) minSafeDays = 0;

        TimeSpan targetLocal = TimeSpan.FromDays(minSafeDays)
            + TimeSpan.FromHours(Math.Clamp(targetHour, 0, 23))
            + TimeSpan.FromMinutes(Math.Clamp(targetMinute, 0, 59))
            + TimeSpan.FromSeconds(Math.Clamp(targetSecond, 0, 59));

        // 若目标本地时间仍略早于上次树果更新时间（例如 extraDaysAfterBerry==0 且时分更早），自动再加 1 天
        if (targetLocal < info.LastBerryTreeUpdate.ToTimeSpan())
            targetLocal += TimeSpan.FromDays(1);

        return ComputeGen3HardwareRtcForLocalTime(targetLocal, info);
    }

    /// <summary>计算 GBC Gen 2 主存档块 16-bit 累加校验和。</summary>
    internal static ushort ComputeGen2Checksum(ReadOnlySpan<byte> saveBytes, int startOffset, int endInclusiveOffset)
    {
        uint sum = 0;
        for (int i = startOffset; i <= endInclusiveOffset; i++)
            sum += saveBytes[i];
        return (ushort)(sum & 0xFFFFu);
    }

    /// <summary>
    /// 从 32 KiB（或带 48/44B RTC 尾标）GBC 存档解析已知国际版 Gen 2（GS / Crystal）的起始时间偏置。
    /// 仅在校验和匹配且字段在合法范围时返回 true，不盲猜未知改版偏移。
    /// </summary>
    internal static bool TryParseGen2Save(ReadOnlySpan<byte> saveBytes, out Gen2RtcSaveInfo? info)
    {
        info = null;
        if (saveBytes.Length < 0x8000) return false;

        // 国际版 Gold/Silver: 校验区间 0x2009..0x2D68 -> 0x2D69，StartDay 在 0x2043..0x2046（紧跟 0x2042 DST）
        if (TryMatchGen2Layout(saveBytes, "Gold/Silver (Intl)", 0x2009, 0x2D68, 0x2D69, 0x2043, out info))
            return true;

        // 国际版 Crystal: 校验区间 0x2009..0x2B82 -> 0x2D0D，StartDay 在 0x202A..0x202D（紧跟 0x2029 DST）
        if (TryMatchGen2Layout(saveBytes, "Crystal (Intl)", 0x2009, 0x2B82, 0x2D0D, 0x202A, out info))
            return true;

        return false;
    }

    private static bool TryMatchGen2Layout(
        ReadOnlySpan<byte> saveBytes,
        string edition,
        int sumStart,
        int sumEndInclusive,
        int checksumOffset,
        int startTimeOffset,
        out Gen2RtcSaveInfo? info)
    {
        info = null;
        if (saveBytes.Length <= checksumOffset + 1 || saveBytes.Length <= startTimeOffset + 3)
            return false;

        ushort expected = BinaryPrimitives.ReadUInt16LittleEndian(saveBytes.Slice(checksumOffset, 2));
        ushort actual = ComputeGen2Checksum(saveBytes, sumStart, sumEndInclusive);
        if (expected == 0 || expected != actual) return false;

        byte day = saveBytes[startTimeOffset];
        byte hour = saveBytes[startTimeOffset + 1];
        byte minute = saveBytes[startTimeOffset + 2];
        byte second = saveBytes[startTimeOffset + 3];
        if (day > 6 || hour > 23 || minute > 59 || second > 59) return false;

        info = new Gen2RtcSaveInfo(edition, day, hour, minute, second);
        return true;
    }

    /// <summary>由 GBC Gen 2 存档起始偏置与目标游戏内「星期(0=日..6=六) + 时分秒」，反算 MBC3 RTC 的天数与时分秒。</summary>
    internal static (ushort Days, byte Hours, byte Minutes, byte Seconds) ComputeGen2Mbc3ForTarget(
        Gen2RtcSaveInfo info,
        int targetWeekday,
        int targetHour,
        int targetMinute,
        int targetSecond,
        int currentDays)
    {
        int startSecOfWeek = ((info.StartDay % 7) * 86400) + (info.StartHour * 3600) + (info.StartMinute * 60) + info.StartSecond;
        int targetSecOfWeek = ((Math.Clamp(targetWeekday, 0, 6)) * 86400) + (Math.Clamp(targetHour, 0, 23) * 3600)
            + (Math.Clamp(targetMinute, 0, 59) * 60) + Math.Clamp(targetSecond, 0, 59);

        int delta = targetSecOfWeek - startSecOfWeek;
        if (delta < 0) delta += 7 * 86400;

        int baseDays = delta / 86400;
        int rem = delta % 86400;
        int h = rem / 3600;
        int m = (rem % 3600) / 60;
        int s = rem % 60;

        // 保持天数不低于当前周数（避免倒流），并限制在 MBC3 9-bit 上限 511 内
        int weeks = Math.Max(0, currentDays) / 7;
        int candidateDays = weeks * 7 + baseDays;
        if (candidateDays < currentDays && candidateDays + 7 <= 511)
            candidateDays += 7;
        candidateDays = Math.Clamp(candidateDays, 0, 511);

        return ((ushort)candidateDays, (byte)h, (byte)m, (byte)s);
    }
}
