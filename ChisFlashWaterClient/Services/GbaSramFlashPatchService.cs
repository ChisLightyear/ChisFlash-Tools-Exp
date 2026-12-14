using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaSramFlashPatchService
{
    private const uint RomBase = 0x08000000;
    private const int CopyStride = 0x40;

    private static readonly byte[] Copy = Convert.FromHexString(
        "30B5051C0C1C131C0B4A10880B490840032108431080013B01204042834207D0011C2878207001350134013B8B42F8D130BC01BC00470000");
    private static readonly byte[] Verify = Convert.FromHexString(
        "30B5051C0C1C131C0A4A10880A490840032108431080013B01204042834210D0021C2178287801350134814206D0601E08E00000");
    private static readonly byte[] VerifyReturn = Convert.FromHexString("013B9342EFD1002030BC02BC0847");
    private static readonly byte[] RamReadBody = Convert.FromHexString(
        "10B5041C531E002A08D0012252422078087001340131013B9342F8D110BC01BC00470000");
    private static readonly byte[] RamVerifyBody = Convert.FromHexString(
        "30B5051C0B1C541E002A0CD0012252421978287801350133814201D0581E03E0013C9442F4D1002030BC02BC08470000");
    private static readonly byte[] RamTransfer = Convert.FromHexString(
        "041C0D1C161C084A108808490840032108431080064B012083436A4605480449401AC0030EE00000");
    private static readonly byte[] RamTransferLoop = Convert.FromHexString(
        "1888108002330232481E0004010C0029F6D16B460133201C291C321C");
    private static readonly byte[] EarlyCopy = Convert.FromHexString(
        "80B583B06F4638607960BA60094809490A88094B111C19400A1C0323111C19430A1C0280B868411E081CB8600121C84204D10DE0");
    private static readonly byte[] EarlyCopyLoop = Convert.FromHexString("381D01683A6813780B7001323A6001310160E9E703B080BC01BC0047");
    private static readonly byte[] EarlyTimedVerifyLoop = Convert.FromHexString(
        "381D01683C680A78237801343C60013101609A4203D07868411E081C02E0E3E70020FFE703B090BC02BC0847");
    private static readonly byte[] EarlyReadBody = Convert.FromHexString(
        "80B583B06F4638607960BA60B868411E081CB8600121C84200D109E0381D01683A6813780B7001323A6001310160EDE703B080BC01BC0047");
    private static readonly byte[] EarlyVerifyBody = Convert.FromHexString(
        "90B583B06F4638607960BA60B868411E081CB8600121C84200D10FE0381D01683C680A78237801343C60013101609A4203D07868411E081C02E0E7E70020FFE703B090BC02BC0847");
    private static readonly byte[] EarlyRamWrapper = Convert.FromHexString(
        "6F4638607960BA60174817490A88174B111C19400A1C0323111C19430A1C0280381C391C");
    private static readonly byte[] EarlyShortRamWrapper = Convert.FromHexString(
        "6F4638607960BA60114811490A88114B111C19400A1C0323111C19430A1C0280");
    private static readonly byte[] WordWrite = Convert.FromHexString("F0B5041C0E1C151C034A1088034908400321084310800AE0");
    private static readonly byte[] WordWriteLoop = Convert.FromHexString(
        "2078307001340136013D002D1BD0201C08400028F4D1AF08002F09D00B480368201C311C3A1C");
    private static readonly byte[] WordWriteReturn = Convert.FromHexString("B8002418361803200540002D06D02078307001340136013D002DF8D1F0BC01BC0047");
    private static readonly byte[] ArmWordWriter = Convert.FromHexString("04C090E401C0C1E42CC4A0E101C0C1E42CC4A0E101C0C1E42CC4A0E101C0C1E4012052E2F5FFFF1A1EFF2FE1");
    private static readonly byte[] RelocatedCopy = Convert.FromHexString("90B40A4F0A4BBC881C4003232343BB80531E002A07D0027801300A701A1C013B0131002AF7D190BC70470000");
    private static readonly byte[] RelocatedVerify = Convert.FromHexString(
        "90B40C4F0C4BBC881C4003232343BB80531E002A0CD00F78027801300131974202D0481E90BC70471A1C013B002AF2D10020F7E7");
    private static readonly byte[] CustomCopyAndReadWord = Convert.FromHexString(
        "10B58C18002A05DD0B78013103700130A142F9D110BC01BC0047C046002382B0019301AA011D03780130137001328842F9D1019802B07047");

    // 这套内联驱动的校验续接与空槽初始化都回到原 ROM。四组代码和引用必须出现在同一已验证布局中。
    private const int DemoSaveEntry = 0x5664;
    private const int DemoWriteCopy = 0x56C6;
    private const int DemoProbeEntry = 0x579C;
    private const int DemoValidateEntry = 0x5818;
    private const int DemoInitEntry = 0x5904;
    private const int DemoLoadEntry = 0x5960;
    private static readonly byte[] DemoSave = Convert.FromHexString(
        "F0B54746CE462A4B98461B6880B55A1C4AD0012253409A02944642461360254B99464A465B7C013353741379DB43" +
        "224C1B069B0DE258214B802053404A464F46FF25C000053248441678190A2B4073409B00E35801324B408242F5D1" +
        "4A465B42136063464E46164CA41AE11833788A19013613708642F9D1124D2B78002B0DD0434601211B6859408902" +
        "09193B78CA19013713708742F9D100232B70C0BCB946B046F0BC01BC004700239C46B5E7C046E873000330740002" +
        "9C75C108FFFFFF008000000E10250003");
    private static readonly byte[] DemoProbe = Convert.FromHexString(
        "F0B51748174E0378174D3278174C29781202134322780904154F12060B431343BB421BD0CE2303702C333370A53B" +
        "2B70653323700F4A0078337810401B022A781843237812041B06104318430A4B9C46604443425841F0BC02BC0847" +
        "0120FAE78008000E8108000E8208000E8308000ECEFA55BAFF00FFFF3205AA45");
    private static readonly byte[] DemoValidate = Convert.FromHexString(
        "F0B583B0002305006A46019313802B0001A904301A7801330A7001319842F9D1019B9C462B79DB438021FF27124C" +
        "1B069B0DE258114BC90053406E186A1D1078190A3B4043409B00E35801324B409642F5D15B429C4504D101236A46" +
        "13706B7C53706B466A461B8810781B0A1B02184303B0F0BC02BC08479C75C108FFFFFF0010B5134882B0FFF7BBFF" +
        "6B46040618801048FFF7B5FF6B4698800006240E000E002C0DD0002811D058795B78C01A00060316C017C01AC00F" +
        "02B010BC02BC084743425841434201201843F5E70020F3E78000000E8004000E10B5FFF7D1FF024B186010BC01BC" +
        "0047E8730003");
    private static readonly byte[] DemoLoad = Convert.FromHexString(
        "802270B5114C0021D200200035F098FA0F4B221D03CB03C218230E4A01211500012063821388E3189D3319701035" +
        "5388E3189D331978023201431970AA42F6D10122054B1A7070BC01BC004730740002F8D2C708F073C10810250003" +
        "0C4B196810B54B1C11D080220A4BD20098180A4A94468902C91A6144CA1812781A7001338342F9D110BC01BC0047" +
        "FFF7B9FFF9E7E8730003307400028000000E");

    private static readonly byte[] BaseSramRead = Convert.FromHexString(
        "30B5051C0C1C0022A2420DDAA918E0231B05D018531C0322013A002AFCDA007808701A1CA242F1DB30BC01BC00470000");
    private static readonly byte[] BaseSramWriteLoop = Convert.FromHexString(
        "0021A1420DDAE02000050B1868184A1C032101390029FCDA00781870111CA142F1DB30BC01BC00470000");
    private static readonly byte[] SumSaveBytes = Convert.FromHexString("0548064B021D0649107801321B1801390029F9D1181C7047");
    private static readonly byte[] StoreSaveSum = Convert.FromHexString("0149086070470000");
    private static readonly byte[] ReadBaseSramThunk = Convert.FromHexString("0A1C011CE0200005004B1847");
    private static readonly byte[] WriteBaseSramThunk = Convert.FromHexString("281C221CE0210905034B00F002F808E0C0461847C046");
    private const int BaseSramWriteLoopOffset = 0x12;

    private static readonly byte[] InlineSlotRead = Convert.FromHexString(
        "10B5022803D9002010BC02BC0847EC24E02344431B05E218154B9C4603061B1A1B011B189B001B18F22000066444" +
        "84469B006344CB18107898540132A242FAD10C4B4A689A42DED10C000B000022EA34187801331218A342FAD1130C" +
        "5340EA221B04885A1B0CC01A43425841CCE7C046EC00000E31414F44");
    private static readonly byte[] InlineSlotWrite = Convert.FromHexString(
        "23000022400060441978013352189842FAD1130C5340EA22A352022E00D9F9E6EC21E02371431B05CA181F4BF220" +
        "9C4600066144844633069B1B1B019B199B009B199B006344E418A35C137001329142FAD1DFE6");
    private static readonly byte[] InlineSlotWriteReturn = Convert.FromHexString("89239B009D44F0BCBB46B246A946A046F0BC01BC0047");
    private static readonly byte[] ReadInlineSlotThunk = Convert.FromHexString("0AB4101CEC22034B00F002F80ABC0BE01847C046");
    private static readonly byte[] WriteInlineSlotThunk = Convert.FromHexString("201C111CEC22024B00F001F80CE01847C046");
    private const int InlineSlotWriteOffset = 0x488;

    private static readonly Lazy<byte[]> Payload = new(() => LoadPayload("flash_sram_patch"));
    private static readonly Lazy<byte[]> CustomPayload = new(() => LoadPayload("flash_sram_custom_patch"));
    private static readonly Lazy<byte[]> DemoPayload = new(() => LoadPayload("flash_sram_demo_patch"));
    private static readonly Lazy<byte[]> DCardEepromPayload = new(() => LoadPayload("flash_sram_dcard_eeprom_patch"));

    private static byte[] LoadPayload(string name)
    {
        using var source = typeof(GbaSramFlashPatchService).Assembly.GetManifestResourceStream(
            $"ChisFlashWaterClient.{name}.bin")!;
        using var data = new MemoryStream();
        source.CopyTo(data);
        return data.ToArray();
    }

    public static bool CanApply(ReadOnlySpan<byte> rom) => FindSerialShadowLayout(rom) is not null ||
        FindTracker64Layout(rom) is not null || FindM4gPayload(rom) >= 0 || FindLayout(rom) is not null;

    internal static bool CanPrepare(ReadOnlySpan<byte> rom) =>
        FindSerialShadowLayout(rom, append: true) is not null || FindTracker64Layout(rom, append: true) is not null ||
        FindM4gPayload(rom, append: true) >= 0 || FindLayout(rom, append: true) is not null;

    public static bool IsApplied(ReadOnlySpan<byte> rom)
    {
        var payload = Payload.Value.AsSpan();
        return rom.IndexOf(payload) >= 0 || rom.IndexOf(CustomPayload.Value) >= 0 || rom.IndexOf(DemoPayload.Value) >= 0 ||
            rom.IndexOf(DCardEepromPayload.Value) >= 0 || IsSerialShadowApplied(rom) || IsTracker64Applied(rom) || IsM4gApplied(rom);
    }

    public static bool TryApply(Span<byte> rom)
    {
        if (FindSerialShadowLayout(rom) is { } shadow)
        {
            ApplySerialShadow(rom, shadow);
            return true;
        }
        if (FindTracker64Layout(rom) is { } tracker)
        {
            ApplyTracker64(rom, tracker);
            return true;
        }
        int m4g = FindM4gPayload(rom);
        if (m4g >= 0)
        {
            ApplyM4g(rom, m4g);
            return true;
        }
        if (FindLayout(rom) is not { } layout) return false;
        Apply(rom, layout);
        return true;
    }

    internal static bool TryPrepare(ref byte[] rom)
    {
        if (FindSerialShadowLayout(rom, append: true) is { } shadow)
        {
            if (shadow.Payload >= rom.Length)
                GbaFlashSavePatchService.ExpandForPayload(ref rom, shadow.Payload, SerialShadowPayload.Value.Length);
            ApplySerialShadow(rom, shadow);
            return true;
        }
        if (FindTracker64Layout(rom, append: true) is { } tracker)
        {
            if (tracker.Payload == rom.Length)
                GbaFlashSavePatchService.ExpandForPayload(ref rom, tracker.Payload, tracker.Length);
            ApplyTracker64(rom, tracker);
            return true;
        }
        int m4g = FindM4gPayload(rom, append: true);
        if (m4g >= 0)
        {
            if (m4g >= rom.Length)
                GbaFlashSavePatchService.ExpandForPayload(ref rom, m4g, M4gPayload.Value.Length);
            ApplyM4g(rom, m4g);
            return true;
        }
        if (FindLayout(rom, append: true) is not { } layout) return false;
        if (layout.Payload >= rom.Length)
            GbaFlashSavePatchService.ExpandForPayload(ref rom, layout.Payload, GetPayload(layout).Length);
        Apply(rom, layout);
        return true;
    }

    private static byte[] GetPayload(Layout layout) => layout.Kind switch
    {
        DriverKind.InlineDemo => DemoPayload.Value,
        DriverKind.CustomCopy => CustomPayload.Value,
        DriverKind.DCardEeprom => DCardEepromPayload.Value,
        _ => Payload.Value,
    };

    private static void Apply(Span<byte> rom, Layout layout)
    {
        int tail = layout.Payload;
        var payload = GetPayload(layout).AsSpan();
        payload.CopyTo(rom[tail..]);
        uint installedBase = RomBase + (uint)tail;
        uint copy = installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
        uint secondary = installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]);
        if (layout.Kind == DriverKind.DCardEeprom)
        {
            WriteJump(rom, layout.Read, copy);
            WriteJump(rom, layout.Write, secondary);
            return;
        }
        if (layout.Kind == DriverKind.InlineDemo)
        {
            WriteJump(rom, DemoProbeEntry, copy);
            WriteJump(rom, layout.Verify, secondary);
            WriteJump(rom, layout.Read, installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[12..]));
            WriteJump(rom, layout.Write, installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[16..]));
            return;
        }
        if (layout.Kind is DriverKind.BaseCopy or DriverKind.InlineSlots)
        {
            var (readThunk, writeThunk) = layout.Kind == DriverKind.BaseCopy
                ? (ReadBaseSramThunk, WriteBaseSramThunk) : (ReadInlineSlotThunk, WriteInlineSlotThunk);
            // 只接管原 SRAM 拷贝，按各自 ABI 调用共用载荷，然后从原位置继续执行。
            WriteCopyThunk(rom[layout.Read..], readThunk, copy);
            WriteCopyThunk(rom[layout.Write..], writeThunk, copy);
            return;
        }
        WriteJump(rom, layout.Read, layout.Kind == DriverKind.CustomCopy ? secondary : copy);
        WriteJump(rom, layout.Write, copy);
        if (layout.Kind == DriverKind.Sdk) WriteJump(rom, layout.Verify, secondary);
    }

    private static Layout? FindLayout(ReadOnlySpan<byte> rom, bool append = false)
    {
        if (rom.Length < 0xC0 + Payload.Value.Length || rom.Length > 0x2000000) return null;
        Layout? layout = FindDemoLayout(rom) ?? FindSdkLayout(rom) ?? FindCustomLayout(rom) ??
            FindBaseCopyLayout(rom) ?? FindInlineSlotLayout(rom);
        return layout.HasValue ? PlaceLayout(rom, layout.Value, append) : null;
    }

    private static Layout? PlaceLayout(ReadOnlySpan<byte> rom, Layout layout, bool append, int additionalBytes = 0)
    {
        int size = GetPayload(layout).Length + additionalBytes;
        int tail = (rom.Length - size) & ~3;
        var padding = rom[tail..];
        if (!padding.ContainsAnyExcept((byte)0xFF) || !padding.ContainsAnyExcept((byte)0))
            return layout with { Payload = tail };
        if (layout.Kind == DriverKind.CustomCopy && tail >= 0x10000 &&
            !rom[(tail - 0x10000)..].ContainsAnyExcept((byte)0x30))
            return layout with { Payload = tail };

        int paddingOffset = GbaFlashSavePatchService.FindAlignedFlashPadding(rom, 0xC0);
        if (paddingOffset < 0)
            paddingOffset = FindPaddingBeforeBuildStamp(rom);
        if (paddingOffset < 0 && append)
            paddingOffset = GbaFlashSavePatchService.FindAppendOffset(rom.Length, size);
        return paddingOffset < 0 ? null : layout with { Payload = paddingOffset };
    }

    private static int FindPaddingBeforeBuildStamp(ReadOnlySpan<byte> rom)
    {
        const int blockSize = 0x10000;
        const int stampSize = 25;
        int padding = rom.Length - 2 * blockSize;
        if (padding < 0xC0 || (rom.Length & (blockSize - 1)) != 0 || rom[^1] != '\n' ||
            rom[padding..^stampSize].ContainsAnyExcept((byte)0xFF)) return -1;

        // 部分 ROM 在尾部填充后附有构建时间。载荷放在前面的空白区，保留原时间戳。
        var stamp = Encoding.ASCII.GetString(rom[^stampSize..^1]);
        return DateTime.TryParseExact(stamp, "ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _) ? rom.Length - blockSize : -1;
    }

    private static Layout? FindCustomLayout(ReadOnlySpan<byte> rom)
    {
        int copy = rom.IndexOf(CustomCopyAndReadWord);
        return copy >= 0xC0 && (copy & 3) == 0 && rom[(copy + 4)..].IndexOf(CustomCopyAndReadWord) < 0
            ? new(copy + 0x1C, copy, -1, Kind: DriverKind.CustomCopy) : null;
    }

    private static Layout? FindDemoLayout(ReadOnlySpan<byte> rom) =>
        rom.Length is > 0x800000 and <= 0x1000000 &&
        Matches(rom, DemoSaveEntry, DemoSave) && Matches(rom, DemoProbeEntry, DemoProbe) &&
        Matches(rom, DemoValidateEntry, DemoValidate) && Matches(rom, DemoInitEntry, DemoLoad)
            ? new(DemoLoadEntry, DemoWriteCopy, DemoValidateEntry, Kind: DriverKind.InlineDemo) : null;

    private static Layout? FindBaseCopyLayout(ReadOnlySpan<byte> rom)
    {
        Layout? layout = null;
        for (int start = 0xC0; start < rom.Length;)
        {
            int relative = rom[start..].IndexOf(BaseSramRead);
            if (relative < 0) break;
            int read = start + relative;
            int write = read + BaseSramRead.Length;
            start = write;
            int loop = write + BaseSramWriteLoopOffset;
            if ((read & 3) != 0 || !Matches(rom, loop, BaseSramWriteLoop) ||
                !rom[write..].StartsWith(BaseSramRead.AsSpan(0, 6))) continue;

            int sum = DecodeThumbCall(rom, write + 6);
            int store = DecodeThumbCall(rom, write + 10);
            if (sum < 0xC0 || sum > rom.Length - 0x24 || store < 0xC0 || store > rom.Length - 0xC ||
                sum != DecodeThumbCall(rom, write + 14) || !Matches(rom, sum, SumSaveBytes) ||
                !Matches(rom, store, StoreSaveSum)) continue;

            // 求和时读与写回时用的是同一工作区，调用使用 ROM 内相对地址。
            uint work = BinaryPrimitives.ReadUInt32LittleEndian(rom[(sum + 0x18)..]);
            if (work is < 0x02000000 or > 0x0203FFFC || (work & 3) != 0 ||
                work != BinaryPrimitives.ReadUInt32LittleEndian(rom[(store + 8)..])) continue;

            if (layout is not null) return null;
            layout = new(read, loop, -1, Kind: DriverKind.BaseCopy);
        }
        return layout;
    }

    private static int DecodeThumbCall(ReadOnlySpan<byte> rom, int offset)
    {
        ushort high = BinaryPrimitives.ReadUInt16LittleEndian(rom[offset..]);
        ushort low = BinaryPrimitives.ReadUInt16LittleEndian(rom[(offset + 2)..]);
        if ((high & 0xF800) != 0xF000 || (low & 0xF800) != 0xF800) return -1;
        int displacement = ((high & 0x03FF) - (high & 0x0400)) * 4096 + (low & 0x07FF) * 2;
        return offset + 4 + displacement;
    }

    private static Layout? FindInlineSlotLayout(ReadOnlySpan<byte> rom)
    {
        Layout? layout = null;
        for (int start = 0xC0; start < rom.Length;)
        {
            int relative = rom[start..].IndexOf(InlineSlotRead);
            if (relative < 0) break;
            int read = start + relative;
            int write = read + InlineSlotWriteOffset;
            start = read + InlineSlotRead.Length;
            if ((read & 3) != 0 || write > rom.Length - 0xAC || !Matches(rom, write, InlineSlotWrite) ||
                !Matches(rom, read + 0x29C, InlineSlotWriteReturn)) continue;

            // 核对写入端同一槽长及存档签名。从原分支继续执行读后校验和写后返回。
            if (BinaryPrimitives.ReadUInt32LittleEndian(rom[(write + 0x9C)..]) != 0x444F4131 ||
                BinaryPrimitives.ReadUInt32LittleEndian(rom[(write + 0xA8)..]) != 0x0E0000EC) continue;

            if (layout is not null) return null;
            layout = new(read + 0x18, write + 0x2A, -1, Kind: DriverKind.InlineSlots);
        }
        return layout;
    }

    private static Layout? FindSdkLayout(ReadOnlySpan<byte> code, bool allowDCardReadTiming = false, uint dCardWordWriteReturn = 0)
    {
        Layout? result = null;
        for (int start = 0xC0; start <= code.Length - Copy.Length;)
        {
            int relative = code[start..].IndexOf(Copy);
            if (relative < 0) break;
            int copy = start + relative;
            start = copy + Copy.Length;
            if ((copy & 3) != 0 || !MatchesTiming(code, copy + 0x38)) continue;

            // 直接型 SDK 的读写逐字节拷贝同码，随后是返回首个不符地址的校验函数。
            int write = copy + CopyStride;
            int verify = write + CopyStride;
            Layout layout;
            if (Matches(code, write, Copy) && MatchesTiming(code, write + 0x38) &&
                Matches(code, verify, Verify) && MatchesTiming(code, verify + 0x34) &&
                Matches(code, verify + 0x3C, VerifyReturn))
            {
                layout = new(copy, write, verify);
                start = verify + Verify.Length;
            }
            else if (MatchesWordDriver(code, copy, write, copy + 0xB0, dCardWordWriteReturn))
            {
                layout = new(copy, write, copy + 0xB0);
                start = copy + 0xB0 + Verify.Length;
            }
            else
            {
                // 搬运型 SDK 从 ROM 复制读和校验例程到栈上。接管外层入口，核对内部例程的引用。
                int read = copy - 0x64;
                verify = copy + 0x70;
                if (!MatchesRamWrapper(code, read, 0xB0A0B570, read - RamReadBody.Length, RamReadBody, allowDCardReadTiming) ||
                    !MatchesRamWrapper(code, verify, 0xB0B0B570, verify - RamVerifyBody.Length, RamVerifyBody))
                    continue;
                layout = new(read, copy, verify);
            }
            if (result.HasValue) return null;
            result = layout;
        }
        if (result.HasValue) return result;
        return FindEarlyLayout(code) ?? FindRelocatedLayout(code);
    }

    private static bool MatchesRamWrapper(ReadOnlySpan<byte> rom, int entry, uint prologue, int body, byte[] signature,
        bool allowDCardReadTiming = false) =>
        entry >= 0xC0 && entry <= rom.Length - 0x5C &&
        BinaryPrimitives.ReadUInt32LittleEndian(rom[entry..]) == prologue &&
        MatchesRamTransfer(rom[(entry + 4)..], allowDCardReadTiming) && MatchesTiming(rom, entry + 0x2C) &&
        Matches(rom, body, signature) &&
        BinaryPrimitives.ReadUInt32LittleEndian(rom[(entry + 0x34)..]) == (RomBase + (uint)body + 1) &&
        BinaryPrimitives.ReadUInt32LittleEndian(rom[(entry + 0x38)..]) == (RomBase + (uint)entry + 1) &&
        Matches(rom, entry + 0x3C, RamTransferLoop);

    private static bool MatchesRamTransfer(ReadOnlySpan<byte> rom, bool allowDCardReadTiming)
    {
        const int pointerOpcode = 24;
        const int dcardTimingOpcode = 16;
        var signature = RamTransfer.AsSpan();
        if (allowDCardReadTiming && BinaryPrimitives.ReadUInt16LittleEndian(rom[dcardTimingOpcode..]) == 0x2003 &&
            rom[..dcardTimingOpcode].SequenceEqual(signature[..dcardTimingOpcode]) &&
            rom[(dcardTimingOpcode + 2)..].StartsWith(signature[(dcardTimingOpcode + 2)..])) return true;
        return rom.StartsWith(signature) ||
            (rom[..pointerOpcode].SequenceEqual(signature[..pointerOpcode]) &&
             BinaryPrimitives.ReadUInt16LittleEndian(rom[pointerOpcode..]) == 0x4043 &&
             rom[(pointerOpcode + 2)..].StartsWith(signature[(pointerOpcode + 2)..]));
    }

    private static bool MatchesWordDriver(ReadOnlySpan<byte> rom, int read, int write, int verify, uint dCardWriteReturn) =>
        Matches(rom, write, WordWrite) && MatchesTiming(rom, write + 0x18) &&
        Matches(rom, write + 0x20, WordWriteLoop) && MatchesWordWriteReturn(rom, write + 0x4A, dCardWriteReturn) &&
        Matches(rom, verify, Verify) && MatchesTiming(rom, verify + 0x34) &&
        Matches(rom, verify + 0x3C, VerifyReturn) && rom[..read].IndexOf(ArmWordWriter) >= 0;

    private static bool MatchesWordWriteReturn(ReadOnlySpan<byte> rom, int at, uint dCardWriteReturn)
    {
        if (dCardWriteReturn == 0) return Matches(rom, at, WordWriteReturn);
        ReadOnlySpan<byte> original = WordWriteReturn;
        return at <= rom.Length - original.Length && rom[at..].StartsWith(original[..0xA]) &&
            ReadPatchWord(rom, at + 0xA) == 0x47004800 && ReadPatchWord(rom, at + 0xE) == dCardWriteReturn &&
            rom[(at + 0x12)..].StartsWith(original[0x12..]);
    }

    private static Layout? FindEarlyLayout(ReadOnlySpan<byte> rom, uint dCardReturn = 0)
    {
        Layout? layout = null;
        for (int start = 0xC0; start < rom.Length;)
        {
            int relative = rom[start..].IndexOf(EarlyCopy);
            if (relative < 0) break;
            int copy = start + relative;
            start = copy + EarlyCopy.Length;
            if ((copy & 3) != 0 || !MatchesTiming(rom, copy + 0x34) || !MatchesEarlyCopyLoop(rom, copy + 0x3C, dCardReturn)) continue;

            int second = copy + 0x58;
            int verify = second + 0x58;
            Layout match;
            if (Matches(rom, second, EarlyCopy) && MatchesTiming(rom, second + 0x34) &&
                Matches(rom, second + 0x3C, EarlyCopyLoop) && MatchesTiming(rom, verify + 0x34) &&
                Matches(rom, verify + 0x3C, EarlyTimedVerifyLoop))
            {
                match = new(copy, second, verify);
                start = verify + 0x3C + EarlyTimedVerifyLoop.Length;
            }
            else
            {
                verify = copy + 0xA0;
                int read = copy - 0xD8;
                if (MatchesEarlyWrapper(rom, read, 0xB0A7B590, read - 0x38, EarlyReadBody) &&
                    MatchesEarlyWrapper(rom, verify, 0xB0B7B590, second, EarlyVerifyBody))
                    match = new(read, copy, verify);
                else
                {
                    read = copy - 0xB0;
                    if (!MatchesEarlyWrapper(rom, read, 0xB097B590, read - 0x38, EarlyReadBody, shortWrapper: true) ||
                        !MatchesEarlyWrapper(rom, verify, 0xB09FB590, second, EarlyVerifyBody, shortWrapper: true)) continue;
                    match = new(read, copy, verify);
                }
            }
            if (layout.HasValue) return null;
            layout = match;
        }
        return layout;
    }

    private static bool MatchesEarlyCopyLoop(ReadOnlySpan<byte> rom, int loop, uint dCardReturn)
    {
        if (Matches(rom, loop, EarlyCopyLoop)) return true;
        if (dCardReturn == 0 || loop > rom.Length - EarlyCopyLoop.Length) return false;
        int tail = loop + EarlyCopyLoop.Length - 8;
        return rom[loop..tail].SequenceEqual(EarlyCopyLoop.AsSpan(0, EarlyCopyLoop.Length - 8)) &&
            ReadPatchWord(rom, tail) == 0x47004800 && ReadPatchWord(rom, tail + 4) == dCardReturn;
    }

    private static bool MatchesEarlyWrapper(ReadOnlySpan<byte> rom, int entry, uint prologue, int body, byte[] signature,
        bool shortWrapper = false)
    {
        int timing = entry + (shortWrapper ? 0x54 : 0x6C);
        return entry >= 0xC0 && timing <= rom.Length - 16 &&
            BinaryPrimitives.ReadUInt32LittleEndian(rom[entry..]) == prologue &&
            Matches(rom, entry + 4, shortWrapper ? EarlyShortRamWrapper : EarlyRamWrapper) &&
            MatchesTiming(rom, timing) && Matches(rom, body, signature) &&
            BinaryPrimitives.ReadUInt32LittleEndian(rom[(timing + 8)..]) == (RomBase + (uint)body + 1) &&
            BinaryPrimitives.ReadUInt32LittleEndian(rom[(timing + 12)..]) == (RomBase + (uint)entry + 1);
    }

    private static Layout? FindRelocatedLayout(ReadOnlySpan<byte> rom)
    {
        int read = rom.IndexOf(RelocatedCopy);
        if (read < 0xC0 || (read & 3) != 0) return null;
        int write = read + 0x34;
        int verify = write + 0x34;
        return Matches(rom, write, RelocatedCopy) && Matches(rom, verify, RelocatedVerify) &&
            MatchesTiming(rom, read + 0x2C, 0x04000200) && MatchesTiming(rom, write + 0x2C, 0x04000200) &&
            MatchesTiming(rom, verify + 0x34, 0x04000200)
            ? new(read, write, verify) : null;
    }

    private static bool MatchesTiming(ReadOnlySpan<byte> rom, int at, uint address = 0x04000204) =>
        at <= rom.Length - 8 &&
        (BinaryPrimitives.ReadUInt32LittleEndian(rom[at..]) == address ||
         (address == 0x04000204 && BinaryPrimitives.ReadUInt32LittleEndian(rom[at..]) == 0)) &&
        BinaryPrimitives.ReadUInt32LittleEndian(rom[(at + 4)..]) == 0x0000FFFC;

    private static bool Matches(ReadOnlySpan<byte> rom, int at, byte[] signature) =>
        at >= 0 && at <= rom.Length - signature.Length && rom[at..].StartsWith(signature);

    private static void WriteJump(Span<byte> rom, int at, uint target)
    {
        int literal = (at + 7) & ~3;
        int displacement = (literal - ((at + 4) & ~3)) / 4;
        BinaryPrimitives.WriteUInt32LittleEndian(rom[at..], 0x47184B00u | (uint)displacement);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[literal..], target);
    }

    private static void WriteCopyThunk(Span<byte> rom, byte[] thunk, uint target)
    {
        thunk.CopyTo(rom);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[thunk.Length..], target);
    }

    private enum DriverKind { Sdk, CustomCopy, InlineDemo, BaseCopy, InlineSlots, DCardEeprom }

    private readonly record struct Layout(int Read, int Write, int Verify, int Payload = -1, DriverKind Kind = DriverKind.Sdk);
}
