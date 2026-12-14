using System.Buffers.Binary;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaLegacyFlash1MPatchService
{
    private const int DCardImageSaveSize = 0x10000;
    private const int PokemonSectionBytes = 0x1000;
    private const int PokemonSectionCount = 14;
    private const int DCardFireRedThunkRelocation = 0x4180;

    private static readonly byte[] DCardCopyBody = Convert.FromHexString(
        "0226A0E10030D0E50040D0E5040053E1FBFFFF1A0030C1E5011081E2010080E2012052E2F6FFFF1A");
    private static readonly byte[] DCardSaveWrapper = Convert.FromHexString("F0BC0249084702BC08470000");
    private static readonly byte[] DCardSaveReturn = Convert.FromHexString(
        "601C0004040C0D2CF6D90C480068002808D0FF2507490548008808800749054800680860281C00490847");
    private static readonly byte[] DCardOriginalReturn = Convert.FromHexString("281CF0BC02BC0847");
    private static readonly byte[] FireRedRegisterThunks = Convert.FromHexString("0847C0461047C0461847C0462047C0462847C046");

    private static readonly (int Offset, ushort Before)[] DCardHoennRewrite =
    [
        (-0x598, 0x46C0), (-0x592, 0x46C0), (-0x58E, 0x46C0), (-0x588, 0x46C0),
        (-0x570, 0x1C6D), (-0x56A, 0x46C0), (-0x564, 0x46C0), (-0x560, 0x46C0),
        (-0x546, 0x1E40), (-0x53A, 0x46C0), (-0x538, 0x2013), (-0x52E, 0x46C0),
        (-0x52C, 0x2062), (-0x520, 0x46C0), (-0x51A, 0x46C0), (-0x516, 0x46C0),
        (-0x514, 0x46C0), (-0x4F6, 0x1E40), (-0x4D4, 0x1E40), (-0x42A, 0x1C92),
        (-0x3C8, 0x1C80), (-0x3C2, 0x1E80), (-0x360, 0x1C9B), (-0x35E, 0x1C92),
        (-0x33A, 0x1C64), (-0x338, 0x1C49), (-0x336, 0x1E5B), (-0x2C4, 0x1C9B),
        (-0x2C2, 0x1C92), (-0x2B4, 0x1C5B), (-0x278, 0x1C6D), (-0x276, 0x1C5B),
        (-0x26C, 0x1E64), (-0x1FC, 0x1C9B), (-0x1FA, 0x1C92), (-0x1EC, 0x1C5B),
        (-0x164, 0x1C9B), (-0x162, 0x1C92), (-0x154, 0x1C5B), (-0x74, 0x1D12),
        (0x30, 0x46C0), (0xB8, 0x4B14), (0xBA, 0x46C0), (0xBC, 0x21E0),
        (0xBE, 0x0509), (0xC0, 0x20FF), (0xC2, 0x2201), (0xC4, 0x0412),
        (0xC6, 0x7008), (0xC8, 0x1C49), (0xCA, 0x1E52), (0xCC, 0xD1FB),
        (0x166, 0x4B15), (0x168, 0x1C21), (0x16A, 0x0B09), (0x16C, 0x0309),
        (0x16E, 0x20FF), (0x170, 0x2210), (0x172, 0x0212), (0x174, 0x7008),
        (0x176, 0x1C49), (0x178, 0x1E52), (0x17A, 0xD1FB), (0x232, 0x46C0),
        (0x238, 0x46C0), (0x23C, 0x46C0), (0x27E, 0x46C0), (0x284, 0x46C0),
        (0x288, 0x46C0), (0x32A, 0x1E40), (0x32E, 0x1C7F), (0x330, 0x1C64),
    ];

    private static readonly (int Offset, ushort Before)[] DCardFireRedRewrite =
    [
        (-0x59A, 0x2180), (-0x598, 0x0209), (-0x596, 0x2209), (-0x594, 0x0612),
        (-0x592, 0x449F), (-0x590, 0x8011), (-0x58E, 0x4903), (-0x58C, 0x02C3),
        (-0x58A, 0x18C9), (-0x588, 0x8011), (-0x584, 0xFFFE), (-0x582, 0x01FF),
        (-0x580, 0x0000), (-0x57E, 0x0000), (-0x56A, 0x0000), (-0x564, 0x0000),
        (-0x560, 0x0000), (-0x53A, 0x2013), (-0x538, 0x2013), (-0x52E, 0x2062),
        (-0x52C, 0x2062), (-0x520, 0x0000), (-0x51A, 0x0000), (-0x516, 0x0000),
        (-0x514, 0x0000), (0xB6, 0x210E), (0xB8, 0x0609), (0xBA, 0x24FF),
        (0xBC, 0x2280), (0xBE, 0x4B13), (0xC0, 0x0252), (0xC2, 0x3A01),
        (0xC4, 0x548C), (0xC6, 0xD1FC), (0xC8, 0x0000), (0xCA, 0x0000),
        (0xCC, 0x0000), (0x166, 0x25FF), (0x168, 0x2208), (0x16A, 0x0000),
        (0x16C, 0x0252), (0x16E, 0x3A01), (0x170, 0x54A5), (0x172, 0xD1FC),
        (0x174, 0x0000), (0x176, 0x0000), (0x178, 0x0000), (0x17A, 0x0000),
        (0x232, 0x0000), (0x238, 0x0000), (0x23C, 0x0000), (0x27E, 0x0000),
        (0x284, 0x0000), (0x288, 0x0000),
    ];

    internal static DCardPatch? LocateDCard(ReadOnlySpan<byte> rom)
    {
        if (LocateDCardBoot(rom, converted: false) is not { } boot) return null;
        int saveReturn = LocateDCardReturn(rom, boot.Entry);
        if (saveReturn < 0) return null;

        DCardPatch? result = null;
        for (int start = 0xC0 + 24; start <= rom.Length - 24;)
        {
            int found = rom[start..].IndexOf(Geometry);
            if (found < 0) break;
            int geometry = start + found;
            start = geometry + 1;
            if ((geometry & 3) != 0 || geometry > rom.Length - 24 || Half(rom, geometry + 20) != OldId) continue;
            int descriptor = geometry - 24;
            int driver = RomOffset(rom, Word(rom, descriptor + 16) & ~1u, 1);
            if (driver < DriverStart + 0xC0 || driver > rom.Length - 0xC7C || !MatchesTable(rom, driver, descriptor)) continue;

            if (MatchDCardDriver(rom, driver, fireRed: false))
            {
                if (result.HasValue) return null;
                result = new(driver, geometry + 20, boot.Entry, saveReturn, false);
            }
            else if (MatchDCardDriver(rom, driver, fireRed: true))
            {
                if (result.HasValue) return null;
                result = new(driver, geometry + 20, boot.Entry, saveReturn, true);
            }
        }
        return result;
    }

    private static (int Entry, int Embedded)? LocateDCardBoot(ReadOnlySpan<byte> rom, bool converted)
    {
        if (LocateEmbeddedDCardBoot(rom, DCardImageSaveSize, converted) is not { } boot ||
            !rom[(boot.Entry + 0x54)..].StartsWith(DCardSaveWrapper) || Word(rom, boot.Entry + 0x60) != RomBase + (uint)boot.Entry + 0x64)
            return null;
        return (boot.Entry, boot.Embedded);
    }

    internal static (int Entry, int Embedded, uint Continuation)? LocateEmbeddedDCardBoot(ReadOnlySpan<byte> rom, int size, bool converted)
    {
        if (rom.Length < size) return null;
        int entry = ArmBranchTarget(rom, 0, 0xEA);
        if (entry < 0xC0 || entry > rom.Length - 0x68 ||
            (Word(rom, entry + 4) & 0xFFFFFF00) != 0xE3A00000 || Word(rom, entry + 8) != 0xE1A00800 ||
            Word(rom, entry + 12) != 0xE3A01302 || Word(rom, entry + 16) != 0xE1800001 ||
            Word(rom, entry + 20) != (converted ? 0xEA00000A : 0xE3A0140E) ||
            Word(rom, entry + 24) != (0xE3A02000u | (uint)(size >> 12)) ||
            !rom[(entry + 28)..].StartsWith(DCardCopyBody) || Word(rom, entry + 0x48) != 0xE12FFF10)
            return null;
        int target = Word(rom, entry) switch
        {
            0xE59FD044 when Word(rom, entry + 0x4C) == 0x03007F00 => 0x50,
            0xE59FD048 when size == 0x8000 && Word(rom, entry + 0x50) == 0x03007F00 => 0x54,
            0xE59FD13C when size == 0x8000 && entry <= rom.Length - 0x14C && Word(rom, entry + 0x144) == 0x03007F00 => 0x148,
            0xE92D4000 when size == 0x8000 => 0x4C,
            _ => -1,
        };
        if (target < 0 || Word(rom, entry + 0x44) != (0xE59F0000u | (uint)(target - 0x4C))) return null;
        uint continuation = Word(rom, entry + target);
        if (RomOffset(rom, continuation, 4) < 0) return null;
        int embedded = (int)(Word(rom, entry + 4) & 0xFF) << 16;
        return embedded >= 0x10000 && embedded <= rom.Length - size ? (entry, embedded, continuation) : null;
    }

    private static int LocateDCardReturn(ReadOnlySpan<byte> rom, int entry)
    {
        uint wrapper = RomBase + (uint)entry + 0x55;
        int result = -1;
        for (int start = 0xC0; start <= rom.Length - DCardSaveReturn.Length - 4;)
        {
            int found = rom[start..].IndexOf(DCardSaveReturn);
            if (found < 0) break;
            int position = start + found;
            start = position + 2;
            int literal = position + DCardSaveReturn.Length;
            if ((literal & 3) != 0 || literal > rom.Length - 4 || Word(rom, literal) != wrapper) continue;
            if (result >= 0) return -1;
            result = literal - 6;
        }
        return result;
    }

    private static bool MatchDCardDriver(ReadOnlySpan<byte> rom, int driver, bool fireRed)
    {
        ReadOnlySpan<byte> current = rom.Slice(driver - DriverStart, Driver.Length);
        int selector = DriverStart - SelectionOffset;
        if (!current.Slice(selector, 12).SequenceEqual(Driver.AsSpan(selector, 12))) return false;
        Span<byte> restored = stackalloc byte[Driver.Length];
        current.CopyTo(restored);
        foreach (var (offset, before) in fireRed ? DCardFireRedRewrite : DCardHoennRewrite)
        {
            int position = DriverStart + offset;
            if (Half(current, position) != before) return false;
            Driver.AsSpan(position, 2).CopyTo(restored[position..]);
        }
        if (!fireRed) return MatchesDriver(rom, driver, restored);

        int thunks = driver + 0xC6C + DCardFireRedThunkRelocation;
        if (thunks > rom.Length - FireRedRegisterThunks.Length || !rom[thunks..].StartsWith(FireRedRegisterThunks)) return false;
        // 此版所有寄存器调用跳板整体后移。比较时还原相对位移，实际写入保留原跳板地址。
        ReadOnlySpan<int> relocatedCalls = [-0x29C, -0x1D6, -0x13E, -0x10E, -0xC8, 0x44, 0x68, 0x80, 0xE0, 0x18C, 0x24A, 0x296];
        foreach (int offset in relocatedCalls)
        {
            int position = DriverStart + offset;
            if (DecodeDCardThumbCall(restored, position) != DecodeDCardThumbCall(Driver, position) + DCardFireRedThunkRelocation)
                return false;
            Driver.AsSpan(position, 4).CopyTo(restored[position..]);
        }
        return MatchesDriver(rom, driver, restored, DCardFireRedThunkRelocation);
    }

    internal static int DecodeDCardThumbCall(ReadOnlySpan<byte> bytes, int at)
    {
        int first = Half(bytes, at);
        int second = Half(bytes, at + 2);
        if ((first & 0xF800) != 0xF000 || (second & 0xF800) != 0xF800) return int.MinValue;
        int displacement = ((first & 0x7FF) << 12) | ((second & 0x7FF) << 1);
        return at + 4 + ((displacement << 9) >> 9);
    }

    internal static void ApplyDCard(Span<byte> rom, DCardPatch patch)
    {
        var code = rom[(patch.Driver - DriverStart)..];
        foreach (var (offset, _) in patch.FireRed ? DCardFireRedRewrite : DCardHoennRewrite)
            Driver.AsSpan(DriverStart + offset, 2).CopyTo(code[(DriverStart + offset)..]);
        if (patch.FireRed)
        {
            // 恢复被 SRAM 常量取代的两个调用，其余原调用保持不动。
            foreach (int position in new[] { DriverStart - 0x53A, DriverStart - 0x52E })
            {
                int displacement = DecodeDCardThumbCall(Driver, position) + DCardFireRedThunkRelocation - position - 4;
                BinaryPrimitives.WriteUInt16LittleEndian(code[position..], (ushort)(0xF000 | ((displacement >> 12) & 0x7FF)));
                BinaryPrimitives.WriteUInt16LittleEndian(code[(position + 2)..], (ushort)(0xF800 | ((displacement >> 1) & 0x7FF)));
            }
        }
        BinaryPrimitives.WriteUInt16LittleEndian(rom[patch.DeviceId..], TargetId);
        // 保留启动包装原本的后续处理和内嵌存档地址，让游戏本身接管 FLASH 保存。
        BinaryPrimitives.WriteUInt32LittleEndian(rom[(patch.Boot + 20)..], 0xEA00000A);
        DCardOriginalReturn.CopyTo(rom[patch.SaveReturn..]);
    }

    internal static byte[]? ExportDCardSave(ReadOnlySpan<byte> rom)
    {
        if (FindDCardSavePages(rom) is not { } save) return null;
        byte[] output = new byte[0x20000];
        Array.Fill(output, (byte)0xFF);
        int slot = (int)(save.Counter & 1) * PokemonSectionCount * PokemonSectionBytes;
        for (int i = 0; i < save.Pages.Length; i++)
            rom.Slice(save.Pages[i], PokemonSectionBytes).CopyTo(output.AsSpan(slot + i * PokemonSectionBytes));
        return output;
    }

    private static DCardSavePages? FindDCardSavePages(ReadOnlySpan<byte> rom)
    {
        if ((LocateDCardBoot(rom, converted: false) ?? LocateDCardBoot(rom, converted: true)) is not { } boot) return null;
        var groups = new Dictionary<uint, int[]>();
        for (int at = boot.Embedded; at < boot.Embedded + DCardImageSaveSize; at += PokemonSectionBytes)
        {
            int section = Half(rom, at + 0xFF4);
            if (section >= PokemonSectionCount || Word(rom, at + 0xFF8) != 0x08012025) continue;
            uint counter = Word(rom, at + 0xFFC);
            if (!groups.TryGetValue(counter, out int[]? pages)) groups[counter] = pages = new int[PokemonSectionCount];
            pages[section] = pages[section] == 0 ? at : -1;
        }
        DCardSavePages? latest = null;
        foreach (var (counter, pages) in groups)
        {
            if (Array.Exists(pages, at => at <= 0)) continue;
            if (latest is null || unchecked((int)(counter - latest.Value.Counter)) > 0) latest = new(counter, pages);
        }
        return latest;
    }

    internal readonly record struct DCardPatch(int Driver, int DeviceId, int Boot, int SaveReturn, bool FireRed);
    private readonly record struct DCardSavePages(uint Counter, int[] Pages);
}
