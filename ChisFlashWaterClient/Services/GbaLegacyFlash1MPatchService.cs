using System.Buffers.Binary;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaLegacyFlash1MPatchService
{
    private const uint RomBase = 0x08000000;
    private const int DriverStart = 0x59C;
    private const int SelectionOffset = 0x6C;
    private const int TableOffset = 0x78;
    private const int DescriptorSize = 48;
    private const ushort OldId = 0xD4BF;
    private const ushort TargetId = 0x09C2;
    private const int TimingRewriteOffset = -0x94;
    private const int FixedSramPrefixOffset = -0x5A0;

    // 已核对的 FLASH1M 驱动指令组。比较时按链接关系重定位地址常量。
    // 函数组包含读、比较、换页、字节编程、扇区擦除、全片擦除及状态等待。
    private static readonly byte[] Driver = Convert.FromHexString("""
        054BAA211970054A55211170B0211970E0210905087070475555000EAA2A000E30B591B0684600F0F3F86D460135064A
        AA2010700549552008709020107010A9034A101C08E000005555000EAA2A000E204E000008880138088008880028F9D1
        0C4801F0D9F80006040CE020000501F0D3F80006000E04430749AA200870074A55201070F0200870087010A9044A101C
        0AE000000100000E5555000EAA2A000E204E000008880138088008880028F9D1201C11B030BC02BC0847000000B50749
        0888002808D00888013808800004002802D103490120087001BC00472A0F00039074000300B50A1C0006010E032913D8
        05480170054900788000054BC018086004481060002008E0280F00032C0F00030001000421FBFFFF012002BC08470000
        70B556464D46444670B40006000E1D49420012185200086812181B491B48814600880880002349460B80194880460468
        6380184E18498A4609780825281C8840011C30880843308014480370144910880880023210882080A01C414608605088
        60800C600F495246107885400D8001204B46188038BC9846A146AA4670BC01BC00470000B4740003300F000308020004
        2C0F000300020004280F0003907400032A0F0003020200040B4B002119800B4A1068018002301060018002381060084A
        084800780821814010888843108006480088188070470000080200042C0F000300020004280F0003300F000300787047
        00B5021C0549501C0860054B0120434004480349401AC0030CE000009474000371FCFFFF75FCFFFF1888108002330232
        481E0004010C0029F6D101BC0047000010B5041C531E002A08D0012252422078087001340131013B9342F8D110BC01BC
        00470000F0B5A0B00D1C161C1F1C03041C0C0F4A10880F4908400321084310800D480068016880208002814206D1180D
        0006000EFFF7AAFE0F200440074B012043406A4606480549401AC00310E0000004020004FCFF0000A0740003B5FCFFFF
        D9FCFFFF1888108002330232481E0004010C0029F6D16B46013308480068007A8440201CE0221205A9184018311C3A1C
        00F086FF20B0F0BC01BC0047A074000330B5051C0B1C541E002A0CD0012252421978287801350133814201D0581E03E0
        013C9442F4D1002030BC02BC0847000030B5C0B00D1C03041C0C0F4A10880F4908400321084310800D48006801688020
        8002814206D1180D0006000EFFF746FE0F200440074B012043406A4606480549401AC00310E0000004020004FCFF0000
        A074000375FDFFFFA5FDFFFF1888108002330232481E0004010C0029F6D16B46013308480068017A8C40211CE0221205
        89188288281C00F023FF40B030BC02BC08470000A074000370B5C0B00D1C161C0204140C0E4800680168802080028142
        06D1100D0006000EFFF700FE0F200440084A108808490840032108431080074B012043406A4606480449401AC0030FE0
        A074000304020004FCFF000075FDFFFFA5FDFFFF1888108002330232481E0004010C0029F6D16B46013308480068017A
        8C40211CE02000050918281C321C00F0D7FE40B070BC02BC08470000A074000370B50D1C0004040C002602E0701C0006
        060E022E10D80A480268201C291C00F0BDFE0004020C002AF0D1201C291CFFF74FFF021C002AE9D1101C70BC02BC0847
        9C740003F0B50D1C171C0004040C002602E0701C0006060E022E11D80A480268201C291C00F09AFE0004030C002BF0D1
        201C291C3A1CFFF777FF031C002BE8D1181CF0BC02BC08479C74000310B5074A108807490840032108431080FFF788FD
        0004030C034A012407E0000004020004FCFF0000A8076B0804321168081C2C300078002803D0888D8342F5D100241049
        1068006808600F491068406808600E491068806808600D491068C06808600C491068006908600B491068406908600A49
        106818300860201C10BC02BC08470000A47400039C740003AC740003B074000398740003B4740003A0740003F0B54F46
        4646C0B40C1C0006070E1206150E00208046381CFFF7B4FD014E024989461FE0947400035555000EF02049460870A020
        000210E009480078002811D03168201C00F012FE0006000EA8421DD0F02049460870C02000020743B84615E090740003
        3168201C00F000FE0006010EA9420BD0202008400028DDD03168201C00F0F4FD0006000EA842CFD1FFF7CEFD404618BC
        9846A146F0BC02BC0847000070B590B0154D2988154E314015480068008A014329801449AA240C70134B55221A708020
        08700C701A70102008706846FFF7D0FD0E48E021090503680320FF2200F0C8FD0004000C2988314003221143298010B0
        70BC02BC0847000004020004FCFF0000A07400035555000EAA2A000E98740003F0B590B00004060C0348006840898642
        06D3024854E00000A0740003FF80000030090006000EFFF791FC0F2006400027194B19881948014019480268108A0143
        1980147A301CA040041CE020000524181449AA250D70144B55221A70802008700D701A70302020706846FFF779FD0F48
        03680220211CFF2200F072FD0004030CA02000021840002812D0032F10D8781C0004070CCCE7000004020004FCFF0000
        A07400035555000EAA2A000E98740003054A108805490840032108431080181C10B0F0BC02BC084704020004FCFF0000
        F0B590B00E1C01040C0C1206170E184D28684068864237D2080D0006000EFFF72DFC0F2029680440097A8C40E0210905
        701824186846FFF72BFD0E4A10880E4908402968098A084310800C4AAA2010700B4955200870A0201070277009480368
        0120211C3A1C00F013FD0004000C0DE0A074000304020004FCFF00005555000EAA2A000E987400038020000210B0F0BC
        02BC084710B50A4CAA222270094B55221A70A022227002780A70074B02781B68012000F0EDFC0004000C10BC02BC0847
        5555000EAA2A000E98740003F0B590B00F1C0004040C034800684089844205D3014840E0A0740003FF800000201CFFF7
        1FFF0004050C002D34D120090006000EFFF7BCFB0F2004406846FFF7C1FC094B19880948014009480268108A01431980
        074950680880107A8440E020000524180E1C0CE004020004FCFF0000A0740003A8740003308801383080013701343088
        002807D0381C211CFFF79CFF0004050C002DEFD0281C10B0F0BC02BC08470000
        """.Replace("\r", "").Replace("\n", ""));

    private static ReadOnlySpan<byte> Geometry => [0x00, 0x00, 0x02, 0x00, 0x00, 0x10, 0x00, 0x00,
        0x0C, 0x00, 0x20, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x00, 0x01, 0x00];

    private static ReadOnlySpan<byte> SwitchHardware => [
        0x0D, 0x40, 0xA0, 0xE1, 0x01, 0xDC, 0x4D, 0xE2, 0x0D, 0x00, 0xA0, 0xE1, 0x3C, 0x10, 0x9F, 0xE5,
        0x04, 0x00, 0x50, 0xE1, 0x04, 0x30, 0x91, 0x34, 0x04, 0x30, 0x80, 0x34, 0xFB, 0xFF, 0xFF, 0x3A,
        0x1D, 0xFF, 0x2F, 0xE1, 0x30, 0x00, 0xA0, 0xE3, 0xD1, 0x16, 0xA0, 0xE3, 0x00, 0x00, 0xC1, 0xE5,
        0x1C, 0x10, 0x9F, 0xE5, 0x00, 0x40, 0x91, 0xE5, 0x00, 0x00, 0xA0, 0xE3, 0xD1, 0x16, 0xA0, 0xE3,
        0x00, 0x00, 0xC1, 0xE5, 0x01, 0xDC, 0x8D, 0xE2, 0x14, 0xFF, 0x2F, 0xE1, 0x00, 0x00, 0x00, 0x08
    ];

    // 旧 SRAM 改版把 FLASH 命令换成 SRAM 窗口写入或填充。位置相对于 SDK 的等待入口。
    // 逐项识别这些旧指令，才能在验算原生函数组时恢复对应半字。
    private static readonly (int Offset, ushort Before, ushort After)[] SramRewrite =
    [
        (-0x59A, 0x2180, 0x21AA), (-0x598, 0x0209, 0x7019), (-0x596, 0x2209, 0x4A05),
        (-0x594, 0x0612, 0x2155), (-0x592, 0x449F, 0x7011), (-0x590, 0x8011, 0x21B0),
        (-0x58E, 0x4903, 0x7019), (-0x58C, 0x02C3, 0x21E0), (-0x58A, 0x18C9, 0x0509),
        (-0x588, 0x8011, 0x7008), (-0x584, 0xFFFE, 0x5555), (-0x582, 0x01FF, 0x0E00),
        (-0x580, 0x0000, 0x2AAA), (-0x57E, 0x0000, 0x0E00), (-0x56A, 0x0000, 0x7010),
        (-0x564, 0x0000, 0x7008), (-0x560, 0x0000, 0x7010), (-0x53A, 0x2013, 0xF001),
        (-0x538, 0x2013, 0xF8D9), (-0x52E, 0x2062, 0xF001), (-0x52C, 0x2062, 0xF8D3),
        (-0x520, 0x0000, 0x7008), (-0x51A, 0x0000, 0x7010), (-0x516, 0x0000, 0x7008),
        (-0x514, 0x0000, 0x7008), (0xB6, 0x210E, 0x4914), (0xB8, 0x0609, 0x24AA),
        (0xBA, 0x24FF, 0x700C), (0xBC, 0x2280, 0x4B13), (0xBE, 0x4B13, 0x2255),
        (0xC0, 0x0252, 0x701A), (0xC2, 0x3A01, 0x2080), (0xC4, 0x548C, 0x7008),
        (0xC6, 0xD1FC, 0x700C), (0xC8, 0x0000, 0x701A), (0xCA, 0x0000, 0x2010),
        (0xCC, 0x0000, 0x7008), (0x166, 0x25FF, 0x25AA), (0x168, 0x2208, 0x700D),
        (0x16A, 0x0000, 0x4B14), (0x16C, 0x0252, 0x2255), (0x16E, 0x3A01, 0x701A),
        (0x170, 0x54A5, 0x2080), (0x172, 0xD1FC, 0x7008), (0x174, 0x0000, 0x700D),
        (0x176, 0x0000, 0x701A), (0x178, 0x0000, 0x2030), (0x17A, 0x0000, 0x7020),
        (0x232, 0x0000, 0x7010), (0x238, 0x0000, 0x7008), (0x23C, 0x0000, 0x7010),
        (0x27E, 0x0000, 0x7022), (0x284, 0x0000, 0x701A), (0x288, 0x0000, 0x7022),
    ];

    private static readonly byte[] SramLauncherEntry = Convert.FromHexString(
        "80D79FE5650100EBF00000EBB10000EBB70100EBBC0100EBBF0100EB340000EBFC0000EBF50000EBA70000EB");
    private static readonly byte[] SramLauncherInit = Convert.FromHexString(
        "00402DE90A0000EB0314A0E30010D1E5000051E30100000A300000EB020000EA7D0000EB600000EB3B0000EB0040BDE80EF0A0E1");
    private static readonly byte[] SramLauncherProbe = Convert.FromHexString(
        "07402DE90E04A0E30214A0E358369FE50020D0E50020C1E5010080E2011081E2030050E1F9FFFF1A5A20A0E3A530" +
        "A0E334169FE50E04A0E30020C0E50040D0E5020054E10000000A150000EA0030C0E50040D0E5030054E10000000A" +
        "100000EA010080E2010050E1F2FFFF1AF8359FE50E04A0E30214A0E30020D1E50020C0E5010080E2011081E20300" +
        "50E1F9FFFF1A0000A0E30314A0E30000C1E50740BDE80EF0A0E1FF00A0E3F9FFFFEA");
    private static readonly byte[] SramLauncherReferences = Convert.FromHexString("007F000310000003D00000080000010E");

    // 这组旧驱动从原 ARM 启动进入游戏，在 SDK 内固定选择设备表首项并直接存取 SRAM。
    private static readonly byte[] SramFixedSelection = Convert.FromHexString("002000200000002000200000");
    private static readonly byte[] SramAliasedBank = Convert.FromHexString(
        "054B80210902092212069F4411800349C302C91811807047FEFFFF0100000000");
    private static readonly byte[] StandardBoot = Convert.FromHexString(
        "1200A0E300F029E128D09FE51F00A0E300F029E118D09FE550119FE518008FE2000081E548119FE50FE0A0E111FF2FE1F2FFFFEA" +
        "507E0003A07F00030133A0E3023C83E2002093E5");
    private static readonly (int Offset, byte[] Bytes)[] FixedSramRewrite =
    [
        (-0x57C, Convert.FromHexString(
            "0020704710B5FFB40C4C084B0C492380074B084A0B800B4B00041A80400B043B1880054B0B802380FFBC0DE04A590000" +
            "4B4F000001000000000000000000FE090400FE092400FE0910BD")),
        (-0x326, Convert.FromHexString(
            "0C1C1E1C24043604171C24143614FFB40004050C2405000D0000FFF7B4FE2D03240DE02336042D191B05360CED18002E" +
            "06D02B78013E3B7001350137002EF8D1FFBCF0BD")),
        (-0x1C4, Convert.FromHexString("00207047")),
        (-0x90, Convert.FromHexString("00200020")),
        (-0x70, Convert.FromHexString("00200020")),
        (-0x60, Convert.FromHexString("0020")),
        (-0x26, Convert.FromHexString("0020")),
        (0xA0, Convert.FromHexString("00B5FFB40004000DFFF7DAFCE02280231205FF215B02013B11700132002BFAD1FFBC002000BD")),
        (0x114, Convert.FromHexString("10B5FFB40004040C000D0000FFF79EFCE0231B052403E4188023FF225B01013B22700134002BFAD1FFBC002010BD")),
        (0x1E4, Convert.FromHexString("70B50D1C161C2D0436062D14360EFFB40004040C2D05000DFFF730FC2D0D2403E02364191B05E4182670FFBC002070BD")),
        (0x2B0, Convert.FromHexString("30B50D1CFFB40004040C000DFFF7D0FBE02324031B058022E41852012B78013A237001350134002AF8D1FFBC002030BD")),
    ];

    public static Patch? Locate(ReadOnlySpan<byte> rom)
    {
        Patch? result = null;
        for (int start = 0xD8; start <= rom.Length - 24;)
        {
            int found = rom[start..].IndexOf(Geometry);
            if (found < 0) break;
            int geometry = start + found;
            start = geometry + 1;
            if ((geometry & 3) != 0 || geometry > rom.Length - 24 ||
                Half(rom, geometry + 20) != OldId) continue;
            int descriptor = geometry - 24;
            int driver = RomOffset(rom, Word(rom, descriptor + 16) & ~1u, 1);
            if (driver < DriverStart + 0xC0 || driver > rom.Length - 0xC7C ||
                !MatchesTable(rom, driver, descriptor)) continue;
            var code = rom.Slice(driver - DriverStart, Driver.Length);
            int probe = -1;
            LegacyDriverKind kind;
            if (MatchesHardwareJump(rom, driver - SelectionOffset))
            {
                kind = MatchesDriver(rom, driver, code) ? LegacyDriverKind.Native : LegacyDriverKind.Sram;
                if (kind == LegacyDriverKind.Sram && !MatchesSramRewrite(rom, driver, code))
                {
                    if (Half(rom, driver + TimingRewriteOffset) != 0x2003) continue;
                    probe = LocateSramLauncherProbe(rom);
                    if (probe < 0 || !MatchesSramRewrite(rom, driver, code, restoreTiming: true)) continue;
                }
            }
            else
            {
                if (LocateFixedSramRewrite(rom, driver, code) is not { } fixedKind) continue;
                kind = fixedKind;
            }

            if (result is not null) return null;
            result = new Patch(driver, geometry + 20, kind, probe);
        }
        return result;
    }

    public static void Apply(Span<byte> rom, Patch layout)
    {
        if (layout.Kind == LegacyDriverKind.Sram)
            foreach (var (offset, _, after) in SramRewrite)
                BinaryPrimitives.WriteUInt16LittleEndian(rom[(layout.DriverOffset + offset)..], after);
        if (layout.Kind is LegacyDriverKind.FixedSram or LegacyDriverKind.FixedSramAliasedBank)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(rom[(layout.DriverOffset + FixedSramPrefixOffset)..], 0x0E000600);
            RestoreFixedSram(rom[(layout.DriverOffset - DriverStart)..], layout.Kind == LegacyDriverKind.FixedSramAliasedBank);
            WriteGbaHeaderComplement(rom);
        }
        if (layout.SramProbe >= 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(rom[(layout.DriverOffset + TimingRewriteOffset)..], 0x4308);
            // 保留启动器的原成功出口和菜单。FLASH 的擦写由原游戏驱动负责。
            BinaryPrimitives.WriteUInt32LittleEndian(rom[(layout.SramProbe + 4)..], 0xEA000021);
        }
        // 恢复设备识别循环，仍由游戏原有代码识别芯片并装载整套驱动。
        Driver.AsSpan(DriverStart - SelectionOffset, 12).CopyTo(rom[(layout.DriverOffset - SelectionOffset)..]);
        BinaryPrimitives.WriteUInt16LittleEndian(rom[layout.DeviceId..], TargetId);
    }

    private static void WriteGbaHeaderComplement(Span<byte> rom)
    {
        // 这组旧 ROM 包含补码过期的头部。按 WaterCartScanner 使用的 GBA 格式规则填写输出字段。
        int complement = -0x19;
        for (int offset = 0xA0; offset < 0xBD; offset++)
            complement -= rom[offset];
        rom[0xBD] = unchecked((byte)complement);
    }

    private static bool MatchesTable(ReadOnlySpan<byte> rom, int driver, int descriptor)
    {
        int table = RomOffset(rom, Word(rom, driver - TableOffset), 12);
        if (table < 0 || Word(rom, table) != RomBase + (uint)descriptor) return false;
        var callbacks = rom.Slice(descriptor, 20);
        ReadOnlySpan<int> offsets = [0x1E4, 0x2B0, 0xA0, 0x114, 0];
        for (int index = 0; index < offsets.Length; index++)
            if (Word(callbacks, index * 4) != (RomBase + (uint)(driver + offsets[index]) | 1u))
                return false;
        for (int index = 1; index <= 2; index++)
        {
            int entry = RomOffset(rom, Word(rom, table + index * 4), DescriptorSize);
            if (entry < 0 || !rom.Slice(entry, 20).SequenceEqual(callbacks) ||
                !rom[(entry + 24)..].StartsWith(Geometry) ||
                Half(rom, entry + 44) != (index == 1 ? 0x1362 : 0)) return false;
        }
        return true;
    }

    private static bool MatchesSramRewrite(ReadOnlySpan<byte> rom, int driver, ReadOnlySpan<byte> code, bool restoreTiming = false)
    {
        Span<byte> restored = stackalloc byte[Driver.Length];
        code.CopyTo(restored);
        foreach (var (offset, before, after) in SramRewrite)
        {
            int relative = DriverStart + offset;
            if (Half(code, relative) != before) return false;
            BinaryPrimitives.WriteUInt16LittleEndian(restored[relative..], after);
        }
        if (restoreTiming) BinaryPrimitives.WriteUInt16LittleEndian(restored[(DriverStart + TimingRewriteOffset)..], 0x4308);
        return MatchesDriver(rom, driver, restored);
    }

    private static int LocateSramLauncherProbe(ReadOnlySpan<byte> rom)
    {
        int entry = ArmBranchTarget(rom, 0, 0xEA);
        if (entry < 0xC0 || entry > rom.Length - SramLauncherEntry.Length ||
            !rom[entry..].StartsWith(SramLauncherEntry)) return -1;
        int initialize = ArmBranchTarget(rom, entry + 0x1C, 0xEB);
        if (initialize < 0xC0 || initialize > rom.Length - SramLauncherInit.Length ||
            !rom[initialize..].StartsWith(SramLauncherInit)) return -1;
        int probe = ArmBranchTarget(rom, initialize + 4, 0xEB);
        int references = probe + 0x660;
        return probe >= 0xC0 && references <= rom.Length - SramLauncherReferences.Length &&
            rom[probe..].StartsWith(SramLauncherProbe) && rom[references..].StartsWith(SramLauncherReferences) ? probe : -1;
    }

    private static LegacyDriverKind? LocateFixedSramRewrite(ReadOnlySpan<byte> rom, int driver, ReadOnlySpan<byte> code)
    {
        uint opcode = Word(rom, 0) >> 24;
        int entry = opcode is 0xEA or 0xAA ? ArmBranchTarget(rom, 0, opcode) : -1;
        if (entry < 0xC0 || entry > rom.Length - StandardBoot.Length || !rom[entry..].StartsWith(StandardBoot) ||
            Word(rom, driver + FixedSramPrefixOffset) != 0x0000E012 || !rom[(driver - SelectionOffset)..].StartsWith(SramFixedSelection))
            return null;

        // 条件启动版本通过 ROM 别名写 SRAM 分页寄存器，入口必须同时匹配完整换页指令组。
        bool restoreBank = opcode == 0xAA;
        if (restoreBank && !code.StartsWith(SramAliasedBank)) return null;

        foreach (var (offset, bytes) in FixedSramRewrite)
            if (!code[(DriverStart + offset)..].StartsWith(bytes)) return null;

        Span<byte> restored = stackalloc byte[Driver.Length];
        code.CopyTo(restored);
        RestoreFixedSram(restored, restoreBank);
        if (!MatchesDriver(rom, driver, restored)) return null;
        return restoreBank ? LegacyDriverKind.FixedSramAliasedBank : LegacyDriverKind.FixedSram;
    }

    private static void RestoreFixedSram(Span<byte> code, bool restoreBank)
    {
        uint work = Word(code, DriverStart + 0x104);
        if (restoreBank) Driver.AsSpan(0, SramAliasedBank.Length).CopyTo(code);
        foreach (var (offset, bytes) in FixedSramRewrite)
        {
            int relative = DriverStart + offset;
            Driver.AsSpan(relative, bytes.Length).CopyTo(code[relative..]);
        }
        // 两处被 SRAM 指令覆盖的字面量仍引用本 ROM 的 FLASH 工作区。
        BinaryPrimitives.WriteUInt32LittleEndian(code[(DriverStart + 0x12C)..], work);
        BinaryPrimitives.WriteUInt32LittleEndian(code[(DriverStart + 0x2C8)..], work);
    }

    internal static int ArmBranchTarget(ReadOnlySpan<byte> rom, int at, uint opcode)
    {
        uint instruction = Word(rom, at);
        return (instruction >> 24) == opcode ? at + 8 + ((int)(instruction << 8) >> 6) : -1;
    }

    private static bool MatchesDriver(ReadOnlySpan<byte> rom, int driver, ReadOnlySpan<byte> code, int thunkRelocation = 0)
    {
        int? timerDelta = null;
        int? callbackDelta = null;
        for (int word = 0; word < Driver.Length; word += 4)
        {
            if (word is >= DriverStart - SelectionOffset and < DriverStart - SelectionOffset + 12 ||
                word == DriverStart - TableOffset) continue;
            uint expected = Word(Driver, word);
            uint actual = Word(code, word);
            if (expected is >= 0x03000000 and < 0x03008000)
            {
                if (actual is < 0x03000000 or >= 0x03008000) return false;
                int difference = (int)actual - (int)expected;
                ref int? relocation = ref (expected < 0x03001000 ? ref timerDelta : ref callbackDelta);
                relocation ??= difference;
                if (relocation != difference) return false;
            }
            else if (word - DriverStart is -0x488 or -0x36C or -0x368 or -0x2D0 or -0x2CC or -0x208 or -0x204 or -0x170 or -0x16C)
            {
                if (actual != RomBase + driver + (int)expected) return false;
            }
            else if (expected != actual && !(expected == 0x04000204 && actual == 0))
                return false;
        }

        // 编程和等待函数通过同一组 Thumb 寄存器跳转入口调用。
        int thunks = driver + 0xC6C + thunkRelocation;
        return thunks <= rom.Length - 8 && rom[thunks..].StartsWith(new byte[] { 0x08, 0x47, 0xC0, 0x46, 0x10, 0x47, 0xC0, 0x46 });
    }

    private static bool MatchesHardwareJump(ReadOnlySpan<byte> rom, int selector)
    {
        if (Word(rom, selector) != 0x47004800 || Word(rom, selector + 8) != 0x00004283) return false;
        uint jump = Word(rom, selector + 4);
        int arm = (jump & 3) == 0 ? RomOffset(rom, jump, 0x5C) : -1;
        if (arm < 0 || !rom[arm..].StartsWith(SwitchHardware) || Word(rom, arm + 0x50) != jump + 0x24)
            return false;
        uint resume = Word(rom, arm + 0x58);
        uint expected = RomBase + (uint)(selector + 12) | 1u;
        // 有一组旧补丁移植了 ARM 跳板，但仍沿用相差 0x70 的旧返回地址。
        return resume == expected || resume == expected - 0x70;
    }

    private static int RomOffset(ReadOnlySpan<byte> rom, uint value, int size)
    {
        uint offset = value - RomBase;
        return rom.Length >= size && offset >= 0xC0 && offset <= (uint)(rom.Length - size)
            ? (int)offset : -1;
    }

    private static ushort Half(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    private static uint Word(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    public enum LegacyDriverKind { Native, Sram, FixedSram, FixedSramAliasedBank }

    public readonly record struct Patch(int DriverOffset, int DeviceId, LegacyDriverKind Kind, int SramProbe);
}
