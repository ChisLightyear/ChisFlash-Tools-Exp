using System.Buffers.Binary;
using System.Numerics;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaNativeFlashPatchService
{
    private const uint RomBase = 0x08000000;
    private static readonly byte[] Geometry512 = Convert.FromHexString("00000100001000000C00100000000000");
    private static readonly byte[] Geometry1M = Convert.FromHexString("00000200001000000C00200000000000");
    private static readonly byte[] Classic = Convert.FromHexString("30B591B06846");
    private static readonly byte[] Early = Convert.FromHexString("90B593B06F46391D081C");
    private static readonly byte[] Modern = Convert.FromHexString("30B591B06B4601225C1D");
    private static readonly byte[] V133MenuTail = Convert.FromHexString("00F069E11EFF2FE100020004C0400003C2200000");
    private static readonly byte[] V133Bank = Convert.FromHexString("0006000E054BAA211970054A55211170B0211970E0210905087070475555000EAA2A000E");
    private static readonly byte[] V133Read = Convert.FromHexString("F0B5A0B00D1C161C1F1C03041C0C0F4A10880F4908400321084310800D4800680168802080028142");
    private static readonly byte[] V133Selector = Convert.FromHexString("10B5074A108807490840032108431080FFF788FD0004030C034A012407E00000");
    private static readonly byte[] V133Erase = Convert.FromHexString("70B590B0154D2988154E314015480068008A014329801449AA240C70134B55221A70802008700C701A70102008706846FFF7DCFD0E48");
    private static readonly byte[] V133Program = Convert.FromHexString("F0B590B00F1C0004040C034800684089844205D3014841E0");
    private const int InlineErase = 0x5F8;
    private const int InlineSector = 0x66C;
    private const int InlineSdkLead = 0x24;
    private const int EarlyInlineErase = 0x580;
    private const int LegacyEarlyInlineErase = 0x464;
    private const int V124InlineErase = 0x4A8;
    private const int SectorRoutineAfterChipErase = 0x74;
    private static readonly byte[] InlineDeviceSelection = Convert.FromHexString(
        "04321168081C28300078002803D0088D8342F5D100240E491068006808600D491068406808600C49106880680860" +
        "0B491068C06808600A491068006908600949106814300860201C10BC02BC08470000");
    private static readonly byte[] InlineFlashUnlockAddresses = Convert.FromHexString("5555000EAA2A000E");
    private static readonly (int Relative, byte[] Signature)[] InlineSdk =
    [
        (-0x24, V133Bank),
        (0, Convert.FromHexString(
            "30B591B0684600F0F3F86D460135064AAA2010700549552008709020107010A9034A101C08E000005555000EAA2A" +
            "000E204E000008880138088008880028F9D10C4800F08DFC0006040CE020000500F087FC0006000E04430749AA20" +
            "0870074A55201070F0200870087010A9044A101C0AE000000100000E5555000EAA2A000E204E0000088801380880" +
            "08880028F9D1201C11B030BC02BC08470000")),
        (0x4DC, V133Selector),
        (0x508, InlineDeviceSelection),
        (InlineErase, Convert.FromHexString(
            "70B590B0154D2988154E314015480068008A014329801449AA240C70134B55221A70802008700C701A7010200870" +
            "6846FFF7E2FD0E48E021090503680320FF2200F08EF90004000C2988314003221143298010B070BC02BC08470000")),
        (0x660, InlineFlashUnlockAddresses),
        (InlineSector, Convert.FromHexString(
            "70B5464640B490B00004030C0F2B3BD8174E318817488046014017480268108A01433180147AA3401C1CE0221205" +
            "A4181249AA250D70124B55221A70802008700D701A70302020706846FFF79BFD0D4803680220211CFF2200F048F9" +
            "0004000C3188424611400322114331800DE00000")),
        (0x6E8, InlineFlashUnlockAddresses),
        (0x6F4, Convert.FromHexString(
            "034810B008BC984670BC02BC08470000FF80000010B50A4CAA222270094B55221A70A022227002780A70074B0278" +
            "1B68012000F017F90004000C10BC02BC08475555000EAA2A000E")),
        (0x8A0, V133Program),
    ];
    private static readonly (int Relative, byte[] Signature)[] EarlyInlineSdk =
    [
        (0, Convert.FromHexString(
            "30B591B0684600F037F96D460135064AAA2010700549552008709020107010A9034A101C08E000005555000EAA2A" +
            "000E204E000008880138088008880028F9D10B480BF049FE0006040CE02000050BF043FE0006000E0443064AAA20" +
            "1070064955200870F020107010A9044A101C09E00100000E5555000EAA2A000E204E000008880138088008880028" +
            "F9D1201C11B030BC02BC08470000")),
        (0x98, Convert.FromHexString("10B5074A108807490840032108431080FFF7AAFF0004030C034A012407E00000")),
        (0xC4, InlineDeviceSelection),
        (EarlyInlineErase, Convert.FromHexString(
            "70B590B0154D2988154E314015480068008A014329801449AA240C70134B55221A70802008700C701A7010200870" +
            "6846FFF762FE0E48E021090503680320FF220BF086FB0004000C2988314003221143298010B070BC02BC08470000")),
        (0x5E8, InlineFlashUnlockAddresses),
        (EarlyInlineErase + SectorRoutineAfterChipErase, Convert.FromHexString(
            "70B5464640B490B00004030C0F2B3BD8174E318817488046014017480268108A01433180147AA3401C1CE0221205" +
            "A4181249AA250D70124B55221A70802008700D701A70302020706846FFF71BFE0D4803680220211CFF220BF040FB" +
            "0004000C3188424611400322114331800DE00000")),
        (0x670, InlineFlashUnlockAddresses),
        (0x67C, Convert.FromHexString(
            "034810B008BC984670BC02BC08470000FF80000010B50A4CAA222270094B55221A70A022227002780A70074B0278" +
            "1B6801200BF00FFB0004000C10BC02BC08475555000EAA2A000E")),
        (0x828, Convert.FromHexString(
            "F0B590B00F1C0004040C0F2C04D9014840E00000FF800000201CFFF7D7FE0004050C002D35D16846FFF712FD094B" +
            "19880948014009480268108A01431980084950680880107A8440E020000524180E1C0DE00000")),
        (0x88C, Convert.FromHexString(
            "308801383080013701343088002807D0381C211CFFF7F6FE0004050C002DEFD0054A108805490840032108431080" +
            "281C10B0F0BC02BC0847")),
        (0xBCCC, Convert.FromHexString("1047C0461847C046")),
    ];
    private static readonly (int Offset, byte[] Sram, byte[] Flash)[] InlineSramRewrite =
    [
        (0x254, Convert.FromHexString("70B5A0B000034018E0210905091808781070013B01320131002BF8D1002020B070BC02BC0847"),
            Convert.FromHexString("F0B5A0B00D1C161C1F1C03041C0C0F4A10880F4908400321084310800D480068016880208002")),
        (0x4EC, Convert.FromHexString("1B231B0232200343"), Convert.FromHexString("FFF788FD0004030C")),
        (InlineErase, Convert.FromHexString("00B5002002BC0847"), Convert.FromHexString("70B590B0154D2988")),
        (InlineSector, Convert.FromHexString("00B5002002BC0847"), Convert.FromHexString("70B5464640B490B0")),
        (0x8A0, Convert.FromHexString("7CB590B000030A1CE0210905091801231B0310780870013B01320131002BF8D1002010B07CBC02BC0847"),
            Convert.FromHexString("F0B590B00F1C0004040C034800684089844205D3014841E000000000FF800000201CFFF7D3FE0004050C")),
    ];
    private static readonly (int Offset, byte[] Signature)[] RestoredInlineReadWrite =
    [
        (0x27A, Convert.FromHexString("814206D1180D0006000EFFF7AAFE0F200440074B0120")),
        (0x294, Convert.FromHexString("06480549401AC00310E00000")),
        (0x2B4, Convert.FromHexString("1888108002330232481E0004010C0029F6D16B46013308480068007A8440201CE0221205A9184018311C3A1C00F03AFB20B0F0BC01BC0047")),
        (0x8CA, Convert.FromHexString("002D35D16846FFF78EFC094B19880948014009480268108A01431980084950680880107A8440E020000524180E1C0DE00000")),
        (0x90C, Convert.FromHexString("308801383080013701343088002807D0381C211CFFF7F2FE0004050C002DEFD0054A108805490840032108431080281C10B0F0BC02BC0847")),
    ];
    private static readonly (int Offset, ushort Linked, ushort Reference)[] AlternateInlineCalls =
    [
        (0x44, 0xFCA9, 0xFC8D), (0x50, 0xFCA3, 0xFC87), (0x2E2, 0xFB56, 0xFB3A),
        (0x63A, 0xF9AA, 0xF98E), (0x6C6, 0xF964, 0xF948), (0x728, 0xF933, 0xF917),
    ];
    private static readonly (int Offset, byte[] Sram, byte[] Flash)[] EarlySramRewrite =
    [
        (0xA8, Convert.FromHexString("1B231B0232200343"), Convert.FromHexString("FFF7AAFF0004030C")),
        (LegacyEarlyInlineErase, Convert.FromHexString("00207047"), Convert.FromHexString("70B590B0")),
        (LegacyEarlyInlineErase + SectorRoutineAfterChipErase, Convert.FromHexString("00207047"), Convert.FromHexString("70B54646")),
        (0x70C, Convert.FromHexString("70B500030A1CE0210905411801231B0310780870013B01320131002BF8D1002070BC02BC0847"),
            Convert.FromHexString("F0B590B00F1C0004040C0F2C04D9014840E00000FF800000201CFFF7D7FE0004050C002D35D1")),
    ];
    private static readonly (int Offset, byte[] Signature)[] RestoredEarlyReadWrite =
    [
        (0, Convert.FromHexString(
            "30B591B0684600F01FF96D460135064AAA2010700549552008709020107010A9034A101C08E000005555000EAA2A" +
            "000E204E000008880138088008880028F9D10B4800F01DFD0006040CE020000500F017FD0006000E0443064AAA20" +
            "1070064955200870F020107010A9044A101C09E00100000E5555000EAA2A000E204E000008880138088008880028" +
            "F9D1201C11B030BC02BC08470000")),
        (0x98, Convert.FromHexString("10B5074A108807490840032108431080FFF7AAFF0004030C034A012407E00000")),
        (0xC4, InlineDeviceSelection),
        (0x280, Convert.FromHexString("F0B5474680B4041C0D1C2406240E1206160E00208046201CFFF776FF024FC02000020443240413E0")),
        (0x2AC, Convert.FromHexString("054801680548898A814202D10449F0200870240CA04619E0")),
        (0x2C8, Convert.FromHexString(
            "C21C00005555000E3968281C00F0CCFB0006000EB0420BD0094800780028F3D03968281C00F0C0FB0006000EB042" +
            "D9D1FFF782FF404608BC9846F0BC02BC0847")),
        (0x30C, Convert.FromHexString("10B5041C531E002A08D0012252422078087001340131013B9342F8D110BC01BC00470000")),
        (0x330, Convert.FromHexString("F0B5A0B00D1C161C1F1C0004040C084A108808490840032108431080064B012043406A4605480449401AC0030EE00000")),
        (0x370, Convert.FromHexString("1888108002330232481E0004010C0029F6D16B4601330848007F8440201CE0221205A9184018311C3A1C00F06DFB20B0F0BC01BC00470000")),
        (LegacyEarlyInlineErase, Convert.FromHexString(
            "70B590B0154D2988154E314015480068008A084328801449AA240C70134B55221A70802008700C701A7010200870" +
            "6846FFF7D8FE0E48E021090503680320FF2200F0E8FA0004000C2988314003221143298010B070BC02BC08470000")),
        (0x4CC, InlineFlashUnlockAddresses),
        (LegacyEarlyInlineErase + SectorRoutineAfterChipErase, Convert.FromHexString(
            "70B5464640B490B00004030C0F2B3BD8174E318817488046014017480268108A08433080147AA3401C1CE0221205" +
            "A4181249AA250D70124B55221A70802008700D701A70302020706846FFF791FE0D4803680220211CFF2200F0A2FA" +
            "0004000C3188424611400322114331800DE00000")),
        (0x554, InlineFlashUnlockAddresses),
        (0x560, Convert.FromHexString(
            "034810B008BC984670BC02BC08470000FF80000010B50A4CAA222270094B55221A70A022227002780A70074B0278" +
            "1B68012000F071FA0004000C10BC02BC08475555000EAA2A000E")),
        (0x70C, Convert.FromHexString(
            "F0B590B00F1C0004040C0F2C04D9014840E00000FF800000201CFFF7D7FE0004050C002D35D16846FFF788FD094B" +
            "19880948014009480268108A08431880084950680880107A8440E020000524180E1C0DE00000")),
        (0x770, Convert.FromHexString(
            "308801383080013701343088002807D0381C211CFFF7F6FE0004050C002DEFD0054A108805490840032108431080" +
            "281C10B0F0BC02BC0847")),
    ];
    private static readonly byte[] LegacyEarlyArmBoot = Convert.FromHexString(
        "1200A0E300F029E128D09FE51F00A0E300F029E118D09FE51C109FE5E30F8FE2000081E514109FE50FE0A0E111FF2FE1F2FFFFEA");
    private static readonly byte[] LegacyEarlyMappedBoot = Convert.FromHexString(
        "1200A0E300F029E140D09FE51F00A0E300F029E130D09FE50113A0E3042011E5003291E528008FE2040001E5324191E5081291E5" +
        "0204A0E31E00A0E8D4109FE50FE0A0E111FF2FE1ECFFFFEA007C0003907F0003");
    private static readonly (int Offset, byte[] Signature)[] V124InlineSdk =
    [
        (0x0, Convert.FromHexString(
            "30B591B0684600F01FF96D460135064AAA2010700549552008709020107010A9034A101C08E000005555000EAA2A000E" +
            "204E000008880138088008880028F9D10B48")),
        (0x46, Convert.FromHexString("0006040CE0200005")),
        (0x52, Convert.FromHexString(
            "0006000E0443064AAA201070064955200870F020107010A9044A101C09E00100000E5555000EAA2A000E204E00000888" +
            "0138088008880028F9D1201C11B030BC02BC08470000")),
        (0x98, Convert.FromHexString("10B5074A108807490840032108431080FFF7AAFF0004030C034A012407E00000")),
        (0x280, Convert.FromHexString("F0B5474680B4041C0D1C2406240E1206160E00208046201CFFF776FF024FC02000020443240413E0")),
        (0x2AC, Convert.FromHexString("054801680548898A814202D10449F0200870240CA04619E0")),
        (0x2C8, Convert.FromHexString("C21C00005555000E3968281C")),
        (0x2D8, Convert.FromHexString("0006000EB0420BD0094800780028F3D03968281C")),
        (0x2F0, Convert.FromHexString("0006000EB042D9D1FFF782FF404608BC9846F0BC02BC0847")),
        (0x30C, Convert.FromHexString("10B5041C531E002A08D0012252422078087001340131013B9342F8D110BC01BC00470000")),
        (0x330, Convert.FromHexString("F0B5A0B00D1C161C1F1C0004040C084A108808490840032108431080064B012043406A4605480449401AC0030EE00000")),
        (0x370, Convert.FromHexString("1888108002330232481E0004010C0029F6D16B4601330848007F8440201CE0221205A9184018311C3A1C")),
        (0x39E, Convert.FromHexString("20B0F0BC01BC00470000")),
        (0x3AC, Convert.FromHexString(
            "30B5041C0B1C120407481218120C0748824212D0051C1978207801340133814206D0581E0AE000000000FFFFFFFF0000" +
            "501E0004020CAA42EDD1002030BC02BC08470000")),
        (0x3F0, Convert.FromHexString("30B5C0B00D1C0004040C084A108808490840032108431080064B012043406A4605480449401AC0030EE00000")),
        (0x42C, Convert.FromHexString("1888108002330232481E0004010C0029F6D16B4601330748017F8C40211CE02212058918028B281C")),
        (0x458, Convert.FromHexString("40B030BC02BC0847")),
        (0x4A8, Convert.FromHexString(
            "70B590B0154D2988154E314015480068008A084328801449AA240C70134B55221A70802008700C701A70102008706846" +
            "FFF7B6FE0E48E021090503680320FF22")),
        (0x4EC, Convert.FromHexString("0004000C2988314003221143298010B070BC02BC08470000")),
        (0x51C, Convert.FromHexString(
            "70B5464640B490B00004030C0F2B3BD8174E318817488046014017480268108A08433080147AA3401C1CE0221205A418" +
            "1249AA250D70124B55221A70802008700D701A70302020706846FFF76FFE0D4803680220211CFF22")),
        (0x578, Convert.FromHexString("0004000C3188424611400322114331800DE00000")),
        (0x5A4, Convert.FromHexString("034810B008BC984670BC02BC08470000FF80000010B50A4CAA222270094B55221A70A022227002780A70074B02781B680120")),
        (0x5DA, Convert.FromHexString("0004000C10BC02BC08475555000EAA2A000E")),
        (0x750, Convert.FromHexString(
            "F0B590B00F1C0004040C0F2C04D9014840E00000FF800000201CFFF7D7FE0004050C002D35D16846FFF766FD094B1988" +
            "0948014009480268108A08431880084950680880107A8440E020000524180E1C0DE00000")),
        (0x7B4, Convert.FromHexString(
            "308801383080013701343088002807D0381C211CFFF7F6FE0004050C002DEFD0054A108805490840032108431080281C" +
            "10B0F0BC02BC0847")),
        (0xC4, InlineDeviceSelection),
        (0x510, InlineFlashUnlockAddresses),
        (0x598, InlineFlashUnlockAddresses),
    ];
    private static readonly (int Offset, int Jump)[] V124InlineCalls =
    [
        (0x42, 16), (0x4E, 16), (0x2EC, 0), (0x39A, 8), (0x454, 8), (0x4E8, 8), (0x574, 8), (0x5D6, 8),
    ];
    private static readonly byte[] V124LinkedJumps = Convert.FromHexString("0847C0461047C0461847C0462047C0462847C046");
    private static readonly byte[] V124InactiveData = Convert.FromHexString("FF4FFF0F3F54340FF06FFF00");
    private static readonly (int Relative, byte[] Signature)[] Og2LanguageMenu =
    [
        (0x0, Convert.FromHexString(
            "1200A0E300F021E160D09FE51F00A0E300F021E150D09FE518019FE518119FE518319FE5010050E10300000A030051E1" +
            "0420903404208134FBFFFF3A00119FE50020A0E3010053E104208334FCFFFF3AF0109FE518008FE2000081E5E8109FE5" +
            "0FE0A0E111FF2FE1E4FFFFEA007F0003A07F0003")),
        (0x8D4, Convert.FromHexString(
            "04E02DE5DC021FE5180090E5010050E3CC00001BFFFFFFEAC325FEEA")),
        (0x914, Convert.FromHexString(
            "08529FE50110A0E30000D5E500829FE500429FE57F00C0E3050080E30000C5E5040095E59690A0E30104C0E3")),
        (0xAC4, Convert.FromHexString(
            "040095E58003A0E1A00B56E10300001A0110A0E3001084E57CFFFFEBBCFFFFEA040095E58003A0E1A00B5AE10300001A" +
            "0010A0E3001084E574FFFFEBB4FFFFEA040095E58003A0E1A00B57E1B0FFFF1A050000EBAEFFFFEA1C33080844330808" +
            "B82D00032C2C0003")),
        (0xC1C, Convert.FromHexString(
            "30402DE97D1DA0E30103A0E3B010C0E1A5FDFFEB0C011FE50010A0E338561FE540461FE5001080E5B001D4E1")),
    ];
    private static readonly byte[] Og2GameStartup = Convert.FromHexString(
            "F0B5474680B481B03349344A101C08800023009332486D46056080218904416030498160816800930560C02189044160" +
            "2D498160816800930560C021C90441602A49816081688021890000910560E021C9044160264A8260816800930560A021" +
            "C90441608260816822490160224A426022498160816822490A602249016022494160224981608068214B");
    private static readonly byte[] Og2FontSwitch = Convert.FromHexString(
            "40BC4018024F00F004F800000000F0FF000E3F68002F04D00BE00000000000000000024FC01974F72BFE000000004052" +
            "1109024FC01974F723FE00000000B0D40F09");
    private static readonly byte[] Og2ArmHandoff = Convert.FromHexString(
            "28D09FE51F00A0E300F029E118D09FE5FC109FE518008FE2000081E5F4109FE50FE0A0E111FF2FE1F2FFFFEA");
    private const uint Og2LanguageRam = 0x0203FFFC;
    private static readonly Lazy<byte[]> Native512Payload = new(() => LoadPayload("flash_native_patch"));
    private static readonly Lazy<byte[]> Inline512Payload = new(() => LoadPayload("flash_native_inline_patch"));

    private static byte[] LoadPayload(string name)
    {
        using var resource = typeof(GbaNativeFlashPatchService).Assembly.GetManifestResourceStream(
            $"ChisFlashWaterClient.{name}.bin")!;
        using var data = new MemoryStream();
        resource.CopyTo(data);
        return data.ToArray();
    }

    public static bool CanApply(ReadOnlySpan<byte> rom) => LocateLegacy1M(rom) is not null || Locate(rom) is not null;

    internal static bool CanPrepare(ReadOnlySpan<byte> rom) => LocateLegacy1M(rom) is not null || Locate(rom, append: true) is not null;

    public static bool TryApply(Span<byte> rom)
    {
        if (LocateLegacy1M(rom) is { } legacy)
        {
            GbaLegacyFlash1MPatchService.Apply(rom, legacy);
            return true;
        }
        if (Locate(rom) is not { } layout) return false;
        Apply(rom, layout);
        return true;
    }

    internal static bool TryPrepare(ref byte[] rom)
    {
        if (LocateLegacy1M(rom) is { } legacy)
        {
            GbaLegacyFlash1MPatchService.Apply(rom, legacy);
            return true;
        }
        if (Locate(rom, append: true) is not { } layout) return false;
        if (layout.Payload >= rom.Length)
            GbaFlashSavePatchService.ExpandForPayload(ref rom, layout.Payload, Native512Payload.Value.Length);
        Apply(rom, layout);
        return true;
    }

    private static void Apply(Span<byte> rom, Layout layout)
    {
        if (layout.Payload < 0)
        {
            int identifyEntry = layout.IdentifyEntries[0];
            int eraseEntry = layout.EraseChipEntries.Single();
            if (layout.RestoreFlashDriver)
            {
                if (eraseEntry - identifyEntry == LegacyEarlyInlineErase)
                    CopyFlashRoutines(rom[identifyEntry..], EarlySramRewrite);
                else RestoreInlineFlashDriver(rom[identifyEntry..]);
            }
            if (layout.LanguageLatch is { } language)
            {
                // 启动 DMA 少清最后一个字，保留刚由语言菜单写入的会话标志。
                BinaryPrimitives.WriteUInt32LittleEndian(rom[language.DmaCount..], 0x8500FFFF);
                BinaryPrimitives.WriteUInt32LittleEndian(rom[language.MenuFlag..], Og2LanguageRam);
                BinaryPrimitives.WriteUInt32LittleEndian(rom[language.FontFlag..], Og2LanguageRam);
            }
            ApplyInline(rom, identifyEntry, eraseEntry);
            return;
        }
        ReadOnlySpan<byte> payload = Native512Payload.Value;
        payload.CopyTo(rom[layout.Payload..]);
        uint address = RomBase + (uint)layout.Payload;
        uint identify = address + BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
        foreach (int entry in layout.IdentifyEntries)
            WriteJump(rom, entry, identify);
        uint erase = address + BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]);
        foreach (int entry in layout.EraseChipEntries)
            WriteJump(rom, entry, erase);
    }

    private static GbaLegacyFlash1MPatchService.Patch? LocateLegacy1M(ReadOnlySpan<byte> rom) =>
        GbaLegacyFlash1MPatchService.Locate(rom) is { } legacy && FindMacronixDrivers(rom, Geometry1M, 0x09C2).Count == 0
            ? legacy : null;

    private static Layout? Locate(ReadOnlySpan<byte> rom, bool append = false)
    {
        // 已知二合一菜单须同时匹配两条分派。任一子驱动未匹配时，不走单游戏路径。
        if (rom.Length >= 0x228 && rom[0xA0..].StartsWith("2IN1_"u8) &&
            rom.IndexOf("FLASH512_V133"u8) >= 0)
            return LocateV133(rom, append);

        int identify = FindIdentify(rom);
        if (identify < 0) return null;

        var erase512 = FindMacronixDrivers(rom, Geometry512, 0x1CC2);
        // 原生 C2 09 的双 bank 驱动可直接用。混合库也不能强制选 512 Kbit 驱动。
        if (erase512.Count == 0 || FindMacronixDrivers(rom, Geometry1M, 0x09C2).Count != 0) return null;
        if (erase512.Count > 1 && erase512.Contains(identify + V124InlineErase) &&
            MatchesV124InlineDriver(rom, identify, erase512))
            return new Layout([identify], -1, [identify + V124InlineErase]);
        if (erase512.Count == 1)
        {
            int chipErase = erase512.Single() - identify;
            if (chipErase == InlineErase && HasSramRewrite(rom[identify..], chipErase, InlineSramRewrite))
            {
                var language = LocateOg2Language(rom);
                return MatchesInlineSramRewrite(rom, identify, language is not null)
                    ? new Layout([identify], -1, erase512, RestoreFlashDriver: true, LanguageLatch: language)
                    : null;
            }
            if (chipErase == LegacyEarlyInlineErase && HasSramRewrite(rom[identify..], chipErase, EarlySramRewrite))
                return MatchesEarlySramRewrite(rom, identify) ? new Layout([identify], -1, erase512, RestoreFlashDriver: true) : null;
        }
        foreach (int entry in erase512)
        {
            // 其他旧 SRAM 补丁会保留设备表，但把全片擦除替换为立即返回成功。
            if (rom[entry..].StartsWith(new byte[] { 0x00, 0x20, 0x70, 0x47 }) ||
                rom[entry..].StartsWith(new byte[] { 0x00, 0xB5, 0x00, 0x20, 0x02, 0xBC, 0x08, 0x47 })) return null;
        }

        int earliestPayload = Math.Max(identify + 0x101, erase512.Max() + 10);
        int payload = FindPayload(rom, earliestPayload, append);
        if (payload >= 0) return new Layout([identify], payload, erase512);

        // 满容量镜像可改写已验证的两个 SDK 入口本身。可追补的镜像继续使用原放置流程。
        if (GbaFlashSavePatchService.FindAppendOffset(rom.Length, Native512Payload.Value.Length) >= 0 || erase512.Count != 1)
            return null;
        bool inline = (erase512.Single() - identify) switch
        {
            InlineErase => MatchesInlineDriver(rom, identify),
            EarlyInlineErase => MatchesEarlyInlineDriver(rom, identify),
            V124InlineErase => MatchesV124InlineDriver(rom, identify, erase512),
            _ => false,
        };
        return inline ? new Layout([identify], -1, erase512) : null;
    }

    private static bool MatchesInlineDriver(ReadOnlySpan<byte> rom, int identify, ReadOnlySpan<byte> sdk = default)
    {
        if (identify < 0xE4 || identify > rom.Length - 0x8BC || (identify & 3) != 0) return false;
        if (sdk.IsEmpty) sdk = rom[(identify - InlineSdkLead)..];
        foreach (var (relative, signature) in InlineSdk)
            if (!sdk[(InlineSdkLead + relative)..].StartsWith(signature)) return false;
        var code = sdk[InlineSdkLead..];

        if (!MatchesInlineTiming(code, 0, [0x4FC, 0x654, 0x6DC])) return false;

        // 扇区擦除和等待函数沿用原设备选择流程装入同一块 RAM 的引用。
        uint config = Word(code, 0x56C);
        uint wait = Word(code, 0x564);
        if (!IsInlineSdkRamWord(config) || !IsInlineSdkRamWord(wait) || (config >> 24) != (wait >> 24) ||
            Word(code, 0x65C) != config || Word(code, 0x6E4) != config ||
            Word(code, 0x8B8) != config || Word(code, 0x668) != wait ||
            Word(code, 0x6F0) != wait || Word(code, 0x73C) != wait) return false;

        return MatchesInlineDeviceTable(rom, identify, 0x504, [0xD4BF, 0x1B32, 0x1CC2, 0],
            program: 0x8A0, erase: InlineErase, wait: 0x570);
    }

    private static bool MatchesInlineSramRewrite(ReadOnlySpan<byte> rom, int identify, bool standardEwramVeneers)
    {
        if (identify < 0xE4 || identify > rom.Length - 0x94C || (identify & 3) != 0 || Word(rom, 0) != 0xEA00002E)
            return false;
        uint ramRegion = Word(rom, identify + 0x56C) >> 24;
        if (ramRegion is not (0x02 or 0x03)) return false;
        foreach (var (offset, sram, _) in InlineSramRewrite)
            if (!rom[(identify + offset)..].StartsWith(sram)) return false;

        Span<byte> sdk = stackalloc byte[InlineSdkLead + 0x94C];
        rom.Slice(identify - InlineSdkLead, sdk.Length).CopyTo(sdk);
        Span<byte> code = sdk[InlineSdkLead..];
        RestoreInlineFlashDriver(code);
        if (ramRegion == 0x02 && !standardEwramVeneers && !NormalizeAlternateInlineVeneers(rom, identify, code)) return false;
        if (!MatchesInlineDriver(rom, identify, sdk) || !MatchesInlineTiming(code, 0, [0x2A0, 0x8FC, 0x944])) return false;

        foreach (var (offset, signature) in RestoredInlineReadWrite)
            if (!code[offset..].StartsWith(signature)) return false;

        uint config = Word(code, 0x56C);
        uint address = RomBase + (uint)identify;
        return Word(code, 0x290) is (0x466A4043 or 0x466A4383) &&
            Word(code, 0x2AC) == address + 0x231 && Word(code, 0x2B0) == address + 0x255 &&
            Word(code, 0x2A8) == config && Word(code, 0x2EC) == config && Word(code, 0x904) == config &&
            IsInlineSdkRamWord(config + 4) && Word(code, 0x908) == config + 4;
    }

    private static InlineLanguage? LocateOg2Language(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < 0x1E4 || !rom[0xC8..].StartsWith(Og2ArmHandoff)) return null;
        uint branch = Word(rom, 0xC0);
        if ((branch >> 24) != 0xEA) return null;
        int menu = ((int)(branch << 8) >> 6) + 0xC8;
        if (menu < 0xC0 || menu > rom.Length - 0xC48) return null;
        foreach (var (relative, signature) in Og2LanguageMenu)
            if (!rom[(menu + relative)..].StartsWith(signature)) return null;
        if (ReadChildPointer(rom, menu + 0x138, 0xC0, rom.Length, 0x1B8) < 0 ||
            Word(rom, menu + 0x13C) != 0x03002BD0 || Word(rom, menu + 0x140) != 0x03002D88 ||
            Word(rom, menu + 0x144) != 0x03003A14 || Word(rom, menu + 0x148) != 0x03007FFC ||
            Word(rom, menu + 0x14C) != RomBase + (uint)(menu + 0x8D4)) return null;
        int menuFlag = menu + 0xB2C;
        if (Word(rom, menuFlag) != 0x0E00FFF0) return null;

        int game = ThumbOffset(rom, 0x1E0);
        if (game < 0 || game > rom.Length - 0xF4 || !rom[game..].StartsWith(Og2GameStartup)) return null;
        int dma = game + 0xE4;
        if (Word(rom, game + 0xE0) != 0x040000D4 || Word(rom, dma) != 0x85010000 ||
            Word(rom, game + 0xE8) != 0x85001F80 || Word(rom, game + 0xEC) != 0x85006000 ||
            Word(rom, game + 0xF0) != 0x85000100) return null;

        int font = rom[menu..].IndexOf(Og2FontSwitch);
        if (font < 0) return null;
        font += menu;
        int fontFlag = font + 0xE;
        if ((fontFlag & 3) != 0 || rom[(font + Og2FontSwitch.Length)..].IndexOf(Og2FontSwitch) >= 0) return null;
        return new InlineLanguage(dma, menuFlag, fontFlag);
    }

    private static bool NormalizeAlternateInlineVeneers(ReadOnlySpan<byte> rom, int identify, Span<byte> code)
    {
        // 这组 EWRAM SDK 的 BX 跳板后移 0x38。只改比对副本，保留产物的实际 BL 目标。
        if (identify > rom.Length - 0x99C || !rom[(identify + 0x990)..].StartsWith(
            new byte[] { 0x18, 0x47, 0xC0, 0x46, 0x20, 0x47, 0xC0, 0x46, 0x28, 0x47, 0xC0, 0x46 })) return false;
        foreach (var (offset, linked, reference) in AlternateInlineCalls)
        {
            if (Half(code, offset) != linked) return false;
            BinaryPrimitives.WriteUInt16LittleEndian(code[offset..], reference);
        }
        return true;
    }

    private static bool HasSramRewrite(ReadOnlySpan<byte> code, int erase, (int Offset, byte[] Sram, byte[] Flash)[] edits)
    {
        // 原识别仍存在，已改写的读写或设备选择不能落回普通 FLASH 适配。
        foreach (var (offset, sram, _) in edits)
            if (offset != erase && offset != erase + SectorRoutineAfterChipErase && offset < code.Length && code[offset..].StartsWith(sram))
                return true;
        return false;
    }

    private static void RestoreInlineFlashDriver(Span<byte> code)
    {
        CopyFlashRoutines(code, InlineSramRewrite);
        // 原 SRAM 写入循环覆盖了此字面量。从原设备选择回调取回实际工作区地址。
        BinaryPrimitives.WriteUInt32LittleEndian(code[0x8B8..], Word(code, 0x56C));
    }

    private static void CopyFlashRoutines(Span<byte> code, (int Offset, byte[] Sram, byte[] Flash)[] edits)
    {
        foreach (var (offset, _, flash) in edits)
            flash.CopyTo(code[offset..]);
    }

    private static bool MatchesEarlySramRewrite(ReadOnlySpan<byte> rom, int identify)
    {
        if (identify < 0xC0 || identify > rom.Length - 0x7B0 || (identify & 3) != 0 || !MatchesLegacyEarlyBoot(rom))
            return false;
        foreach (var (offset, sram, _) in EarlySramRewrite)
            if (!rom[(identify + offset)..].StartsWith(sram)) return false;

        Span<byte> code = stackalloc byte[0x7B0];
        rom.Slice(identify, code.Length).CopyTo(code);
        CopyFlashRoutines(code, EarlySramRewrite);
        foreach (var (offset, signature) in RestoredEarlyReadWrite)
            if (!code[offset..].StartsWith(signature)) return false;
        if (!MatchesInlineTiming(code, 0, [0xB8, 0x360, 0x4C0, 0x548, 0x760, 0x7A8])) return false;

        uint config = Word(code, 0x128);
        uint wait = Word(code, 0x120);
        uint address = RomBase + (uint)identify;
        if (!IsInlineSdkRamWord(config) || !IsInlineSdkRamWord(config + 0x14) || !IsInlineSdkRamWord(wait) ||
            (config >> 24) != (wait >> 24) || Word(code, 0x2A8) != config + 0x14 || Word(code, 0x2C4) != config ||
            Word(code, 0x368) != address + 0x30D || Word(code, 0x36C) != address + 0x331 ||
            Word(code, 0x4C8) != config || Word(code, 0x550) != config || Word(code, 0x768) != config ||
            Word(code, 0x76C) != config + 4 || Word(code, 0x4D4) != wait || Word(code, 0x55C) != wait || Word(code, 0x5A8) != wait)
            return false;

        int table = ReadChildPointer(rom, identify + 0xC0, 0xC0, rom.Length, 20);
        return table >= 0 && Word(code, 0x3A8) == Word(rom, table + 16) &&
            MatchesInlineDeviceTable(rom, identify, 0xC0, [0xD4BF, 0x3D1F, 0x1CC2, 0x1B32, 0],
                program: 0x70C, erase: LegacyEarlyInlineErase, wait: 0x280);
    }

    private static bool MatchesLegacyEarlyBoot(ReadOnlySpan<byte> rom)
    {
        uint branch = Word(rom, 0);
        if ((branch >> 24) != 0xEA) return false;
        int entry = ((int)(branch << 8) >> 6) + 8;
        if (entry < 0xC0 || entry >= rom.Length) return false;
        if (rom[entry..].StartsWith(LegacyEarlyArmBoot)) return true;
        // 另一组已验证的启动路径先进入内嵌头，再运行普通 ARM 初始化。
        return entry <= rom.Length - 0x134 && Word(rom, entry) == 0xEA00002E &&
            rom.Slice(entry + 4, 0x9C).SequenceEqual(rom.Slice(4, 0x9C)) && Word(rom, entry + 0xC0) == 0xEA000006 &&
            rom[(entry + 0xE0)..].StartsWith(LegacyEarlyMappedBoot);
    }

    private static bool MatchesEarlyInlineDriver(ReadOnlySpan<byte> rom, int identify)
    {
        if (identify < 0xC0 || identify > rom.Length - 0xBCD4 || (identify & 3) != 0) return false;
        foreach (var (relative, signature) in EarlyInlineSdk)
            if (!rom[(identify + relative)..].StartsWith(signature)) return false;
        if (!MatchesInlineTiming(rom, identify, [0xB8, 0x5DC, 0x664, 0x87C, 0x8C4])) return false;

        uint config = Word(rom, identify + 0x128);
        uint wait = Word(rom, identify + 0x120);
        if (!IsInlineSdkRamWord(config) || !IsInlineSdkRamWord(config + 4) || !IsInlineSdkRamWord(wait) ||
            (config >> 24) != (wait >> 24) || Word(rom, identify + 0x5E4) != config || Word(rom, identify + 0x66C) != config ||
            Word(rom, identify + 0x884) != config || Word(rom, identify + 0x888) != config + 4 ||
            Word(rom, identify + 0x5F0) != wait || Word(rom, identify + 0x678) != wait || Word(rom, identify + 0x6C4) != wait)
            return false;

        return MatchesInlineDeviceTable(rom, identify, 0xC0, [0xD4BF, 0x3D1F, 0x1CC2, 0x1B32, 0],
            program: 0x828, erase: EarlyInlineErase, wait: 0x2B0);
    }

    private static bool MatchesV124InlineDriver(ReadOnlySpan<byte> rom, int identify, HashSet<int> eraseEntries)
    {
        if (identify < 0xC0 || identify > rom.Length - 0x7F4 || (identify & 3) != 0) return false;
        foreach (var (offset, signature) in V124InlineSdk)
            if (!rom[(identify + offset)..].StartsWith(signature)) return false;
        if (!MatchesInlineTiming(rom, identify, [0xB8, 0x360, 0x41C, 0x504, 0x58C, 0x7A4, 0x7EC])) return false;

        // 一些完整镜像还有指向图像数据的副本，设备选择使用的表只有下面的实际回调。
        foreach (int entry in eraseEntries)
            if (entry != identify + V124InlineErase && !rom[entry..].StartsWith(V124InactiveData)) return false;

        uint config = Word(rom, identify + 0x128);
        uint wait = Word(rom, identify + 0x120);
        uint timer = Word(rom, identify + 0x124);
        uint address = RomBase + (uint)identify;
        if (!IsInlineSdkRamWord(config - 8) || !IsInlineSdkRamWord(config + 12) || !IsInlineSdkRamWord(timer + 12) ||
            (config >> 24) != (timer >> 24) || wait != config - 8 ||
            Word(rom, identify + 0x114) != config - 4 || Word(rom, identify + 0x118) != config + 8 ||
            Word(rom, identify + 0x11C) != config + 12 || Word(rom, identify + 0x2A8) != timer + 4 ||
            Word(rom, identify + 0x2C4) != config || Word(rom, identify + 0x308) != timer + 12 ||
            Word(rom, identify + 0x368) != address + 0x30D || Word(rom, identify + 0x36C) != address + 0x331 ||
            Word(rom, identify + 0x424) != address + 0x3AD || Word(rom, identify + 0x428) != address + 0x3F1 ||
            Word(rom, identify + 0x4A4) != config - 4 || Word(rom, identify + 0x50C) != config ||
            Word(rom, identify + 0x594) != config || Word(rom, identify + 0x7AC) != config ||
            Word(rom, identify + 0x7B0) != config + 4 || Word(rom, identify + 0x518) != wait ||
            Word(rom, identify + 0x5A0) != wait || Word(rom, identify + 0x5EC) != wait)
            return false;

        int linkedJumps = ReadV124ThumbCall(rom, identify + 0x2D4);
        if (linkedJumps < 0xC0 || linkedJumps > rom.Length - V124LinkedJumps.Length ||
            !rom[linkedJumps..].StartsWith(V124LinkedJumps)) return false;
        foreach (var (offset, jump) in V124InlineCalls)
            if (ReadV124ThumbCall(rom, identify + offset) != linkedJumps + jump) return false;

        int table = ReadChildPointer(rom, identify + 0xC0, 0xC0, rom.Length, 20);
        return table >= 0 && Word(rom, identify + 0x3A8) == Word(rom, table + 16) &&
            Word(rom, identify + 0x460) == Word(rom, table + 16) &&
            MatchesInlineDeviceTable(rom, identify, 0xC0, [0xD4BF, 0x3D1F, 0x1CC2, 0x1B32, 0],
                program: 0x750, erase: V124InlineErase, wait: 0x280);
    }

    private static int ReadV124ThumbCall(ReadOnlySpan<byte> rom, int at)
    {
        int first = Half(rom, at);
        int second = Half(rom, at + 2);
        if ((first & 0xF800) != 0xF000 || (second & 0xF800) != 0xF800) return -1;
        int displacement = ((first & 0x03FF) - (first & 0x0400)) << 12;
        return at + 4 + displacement + ((second & 0x07FF) << 1);
    }

    private static bool MatchesInlineTiming(ReadOnlySpan<byte> rom, int identify, ReadOnlySpan<int> offsets)
    {
        foreach (int offset in offsets)
            if (Word(rom, identify + offset) is not (0 or 0x04000204) ||
                Word(rom, identify + offset + 4) != 0xFFFC) return false;
        return true;
    }

    private static bool MatchesInlineDeviceTable(ReadOnlySpan<byte> rom, int identify, int tableOffset,
        ReadOnlySpan<ushort> ids, int program, int erase, int wait)
    {
        int table = ReadChildPointer(rom, identify + tableOffset, 0xC0, rom.Length, ids.Length * 4);
        if (table < 0) return false;
        for (int i = 0; i < ids.Length; i++)
        {
            int device = ReadChildPointer(rom, table + i * 4, 0xC0, rom.Length, 44);
            if (device < 0 || Half(rom, device + 40) != ids[i]) return false;
            if (ids[i] is 0x1B32 or 0x1CC2 && (!rom[(device + 20)..].StartsWith(Geometry512) ||
                ThumbOffset(rom, device) != identify + program || ThumbOffset(rom, device + 4) != identify + erase ||
                ThumbOffset(rom, device + 8) != identify + erase + SectorRoutineAfterChipErase || ThumbOffset(rom, device + 12) != identify + wait))
                return false;
        }
        return true;
    }

    private static bool IsInlineSdkRamWord(uint address) => (address & 3) == 0 &&
        address is >= 0x02000000 and < 0x02040000 or >= 0x03000000 and < 0x03008000;

    private static void ApplyInline(Span<byte> rom, int identify, int erase)
    {
        ReadOnlySpan<byte> payload = Inline512Payload.Value;
        int identifyStart = (int)Word(payload, 4);
        int eraseStart = (int)Word(payload, 8);
        payload[identifyStart..eraseStart].CopyTo(rom[identify..]);
        payload[eraseStart..].CopyTo(rom[erase..]);
        int bank = identify - 0x20;
        if (erase - identify is EarlyInlineErase or LegacyEarlyInlineErase or V124InlineErase)
        {
            // 早期驱动没有换页入口。在原 ID 函数剩余空间装入与后期 SDK 相同的指令。
            bank = identify + eraseStart - identifyStart;
            V133Bank.AsSpan(4).CopyTo(rom[bank..]);
        }
        WriteThumbCall(rom, identify + (int)Word(payload, 16), bank);
        WriteThumbCall(rom, erase + (int)Word(payload, 20), identify + (int)Word(payload, 12));
        WriteThumbCall(rom, erase + (int)Word(payload, 24), erase + SectorRoutineAfterChipErase);
    }

    private static void WriteThumbCall(Span<byte> rom, int at, int target)
    {
        int delta = target - at - 4;
        BinaryPrimitives.WriteUInt16LittleEndian(rom[at..], (ushort)(0xF000 | ((delta >> 12) & 0x07FF)));
        BinaryPrimitives.WriteUInt16LittleEndian(rom[(at + 2)..], (ushort)(0xF800 | ((delta >> 1) & 0x07FF)));
    }

    private static int FindPayload(ReadOnlySpan<byte> rom, int earliestPayload, bool append)
    {
        int payload = (rom.Length - Native512Payload.Value.Length) & ~3;
        if (payload < earliestPayload ||
            (rom[payload..].ContainsAnyExcept((byte)0xFF) && rom[payload..].ContainsAnyExcept((byte)0)))
            payload = GbaFlashSavePatchService.FindAlignedFlashPadding(rom, earliestPayload);
        if (payload < 0 && append)
            payload = GbaFlashSavePatchService.FindAppendOffset(rom.Length, Native512Payload.Value.Length);
        return payload;
    }

    private static Layout? LocateV133(ReadOnlySpan<byte> rom, bool append)
    {
        if (!rom[0x200..].StartsWith(V133MenuTail)) return null;
        int stub = 0x214;
        int left = ReadChildDestination(rom, ref stub);
        int right = ReadChildDestination(rom, ref stub);
        if (left < 0 || right < 0 || left == right) return null;
        int first = Math.Min(left, right);
        int second = Math.Max(left, right);
        if (LocateV133Driver(rom, first, second) is not { } a ||
            LocateV133Driver(rom, second, rom.Length) is not { } b) return null;

        // 两款游戏保留原有 64 KiB 内的扇区分配，共用物理 bank 0。
        // 原设备表的全片擦除命令是物理全片 0x10，由同一载荷替换为只擦 bank 0。
        int payload = FindPayload(rom, Math.Max(a.Erase, b.Erase) + 10, append);
        return payload < 0 ? null : new Layout([a.Identify, b.Identify], payload, [a.Erase, b.Erase]);
    }

    private static int ReadChildDestination(ReadOnlySpan<byte> rom, ref int stub)
    {
        if (stub > rom.Length - 8 || Word(rom, stub + 4) != 0xE12FFF10) return -1;
        uint instruction = Word(rom, stub);
        uint destination;
        if ((instruction & 0xFFFFF000) == 0xE3A00000)
        {
            destination = BitOperations.RotateRight(instruction & 0xFF, (int)((instruction >> 7) & 30));
            stub += 8;
        }
        else if (instruction == 0xE59F0000 && stub <= rom.Length - 12)
        {
            destination = Word(rom, stub + 8);
            stub += 12;
        }
        else return -1;

        uint child = destination - RomBase;
        if (child < 0x240 || child > (uint)(rom.Length - 0xC0) || (child & 3) != 0) return -1;
        int offset = (int)child;
        return Word(rom, offset) == 0xEA00002E && rom[offset + 0xB2] == 0x96 &&
            rom.Slice(offset + 4, 0x9C).SequenceEqual(rom.Slice(4, 0x9C)) ? offset : -1;
    }

    private static (int Identify, int Erase)? LocateV133Driver(ReadOnlySpan<byte> rom, int start, int end)
    {
        var child = rom[start..end];
        int relative = child.IndexOf(V133Bank);
        if (relative < 0 || relative > child.Length - 0x984 || (relative & 3) != 0 ||
            child[(relative + V133Bank.Length)..].IndexOf(V133Bank) >= 0) return null;
        int bank = start + relative;
        int identify = bank + 0x24;
        int erase = bank + 0x628;
        int program = bank + 0x96C;
        int selector = bank + 0x500;

        if (!rom[identify..].StartsWith(Classic) || !HasIdCommand(rom, identify, Classic) ||
            !rom[(bank + 0x278)..].StartsWith(V133Read) || !rom[selector..].StartsWith(V133Selector) ||
            !rom[erase..].StartsWith(V133Erase) || !rom[program..].StartsWith(V133Program)) return null;

        // 只读实际设备选择循环使用的指针表。某些合卡混有未被菜单选择的第三套设备表。
        int table = ReadChildPointer(rom, selector + 0x28, start, end, 16);
        if (table < 0) return null;
        ReadOnlySpan<ushort> ids = [0xD4BF, 0x1B32, 0x1CC2, 0];
        for (int i = 0; i < ids.Length; i++)
        {
            int device = ReadChildPointer(rom, table + i * 4, start, end, 48);
            if (device < 0 || Half(rom, device + 44) != ids[i]) return null;
            if (i is 1 or 2 && (!rom[(device + 24)..].StartsWith(Geometry512) ||
                ThumbOffset(rom, device + 4) != program || ThumbOffset(rom, device + 8) != erase ||
                ThumbOffset(rom, device + 12) != bank + 0x69C || ThumbOffset(rom, device + 16) != bank + 0x5A0))
                return null;
        }
        return (identify, erase);
    }

    private static int ReadChildPointer(ReadOnlySpan<byte> rom, int at, int start, int end, int size)
    {
        uint pointer = Word(rom, at) - RomBase;
        return (pointer & 3) == 0 && pointer >= (uint)start && pointer <= (uint)(end - size) ? (int)pointer : -1;
    }

    private static HashSet<int> FindMacronixDrivers(ReadOnlySpan<byte> rom, byte[] geometry, ushort id)
    {
        var entries = new HashSet<int>();
        for (int start = 0xC0 + 24; start <= rom.Length - 24;)
        {
            int relative = rom[start..].IndexOf(geometry);
            if (relative < 0) break;
            int position = start + relative;
            start = position + 1;
            if ((position & 3) != 0 || position > rom.Length - 24 ||
                BinaryPrimitives.ReadUInt16LittleEndian(rom[(position + 20)..]) != id) continue;
            int program = ThumbOffset(rom, position - 20);
            int eraseChip = ThumbOffset(rom, position - 16);
            int eraseSector = ThumbOffset(rom, position - 12);
            int wait = ThumbOffset(rom, position - 8);
            if (program < 0 || eraseChip < 0 || eraseSector < 0 || wait < 0) continue;

            // SDK 的设备表保存的是描述结构起点。不同版本在结构前面可能多一个字节编程入口。
            if (!References(rom, position - 20) && !References(rom, position - 24)) continue;
            entries.Add(eraseChip);
        }
        return entries;
    }

    private static int ThumbOffset(ReadOnlySpan<byte> rom, int at)
    {
        uint address = BinaryPrimitives.ReadUInt32LittleEndian(rom[at..]);
        uint offset = (address & ~1u) - RomBase;
        return (address & 1) != 0 && offset >= 0xC0 && offset <= (uint)(rom.Length - 10)
            ? (int)offset : -1;
    }

    private static bool References(ReadOnlySpan<byte> rom, int offset)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(word, RomBase + (uint)offset);
        for (int start = 0xC0; start <= rom.Length - 4;)
        {
            int found = rom[start..].IndexOf(word);
            if (found < 0) return false;
            int at = start + found;
            if ((at & 3) == 0) return true;
            start = at + 1;
        }
        return false;
    }

    private static int FindIdentify(ReadOnlySpan<byte> rom)
    {
        int result = -1;
        foreach (var prefix in new[] { Classic, Early, Modern })
        {
            for (int start = 0xC0; start <= rom.Length - 112;)
            {
                int found = rom[start..].IndexOf(prefix);
                if (found < 0) break;
                int at = start + found;
                start = at + 2;
                if ((at & 1) != 0 || at > rom.Length - 112 || !HasIdCommand(rom, at, prefix)) continue;
                if (result >= 0) return -1;
                result = at;
            }
        }

        return result;
    }

    private static bool HasIdCommand(ReadOnlySpan<byte> rom, int entry, byte[] prefix)
    {
        if (prefix == Classic)
        {
            ReadOnlySpan<byte> suffix = [0x6D, 0x46, 0x01, 0x35, 0x06, 0x4A, 0xAA, 0x20, 0x10, 0x70,
                0x05, 0x49, 0x55, 0x20, 0x08, 0x70, 0x90, 0x20, 0x10, 0x70];
            return rom[(entry + 10)..].StartsWith(suffix) &&
                ReadLiteral(rom, entry + 14) == 0x0E005555 && ReadLiteral(rom, entry + 20) == 0x0E002AAA;
        }

        if (prefix == Early)
        {
            ReadOnlySpan<byte> commands = [0x09, 0x48, 0xAA, 0x21, 0x01, 0x70, 0x09, 0x48, 0x55, 0x21, 0x01, 0x70,
                0x06, 0x48, 0x90, 0x21, 0x01, 0x70];
            return rom[(entry + 20)..].StartsWith(commands) &&
                ReadLiteral(rom, entry + 20) == 0x0E005555 &&
                ReadLiteral(rom, entry + 26) == 0x0E002AAA &&
                ReadLiteral(rom, entry + 32) == 0x0E005555;
        }

        ReadOnlySpan<byte> commandStart = [0xAA, 0x22, 0x55, 0x21];
        int relative = rom.Slice(entry + Modern.Length, 72).IndexOf(commandStart);
        if (relative < 0 || (relative & 1) != 0) return false;
        int command = entry + Modern.Length + relative;
        ReadOnlySpan<byte> idWrite = [0x11, 0x70, 0x90, 0x22, 0x1A, 0x70];
        return ((Half(rom, command + 4) & 0xFF00) == 0x4B00) &&
            Half(rom, command + 6) == 0x701A &&
            ((Half(rom, command + 8) & 0xFF00) == 0x4A00) &&
            rom[(command + 10)..].StartsWith(idWrite) &&
            ReadLiteral(rom, command + 4) == 0x0E005555 && ReadLiteral(rom, command + 8) == 0x0E002AAA;
    }

    private static ushort Half(ReadOnlySpan<byte> rom, int at) =>
        BinaryPrimitives.ReadUInt16LittleEndian(rom[at..]);

    private static uint Word(ReadOnlySpan<byte> rom, int at) =>
        BinaryPrimitives.ReadUInt32LittleEndian(rom[at..]);

    private static uint ReadLiteral(ReadOnlySpan<byte> rom, int instruction)
    {
        int at = ((instruction + 4) & ~3) + (Half(rom, instruction) & 0xFF) * 4;
        return at <= rom.Length - 4 ? BinaryPrimitives.ReadUInt32LittleEndian(rom[at..]) : 0;
    }

    private static void WriteJump(Span<byte> rom, int entry, uint target)
    {
        int literal = (entry + 7) & ~3;
        int pc = (entry + 4) & ~3;
        BinaryPrimitives.WriteUInt16LittleEndian(rom[entry..], (ushort)(0x4B00 | (literal - pc) / 4));
        BinaryPrimitives.WriteUInt16LittleEndian(rom[(entry + 2)..], 0x4718);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[literal..], target);
    }

    private readonly record struct InlineLanguage(int DmaCount, int MenuFlag, int FontFlag);
    private sealed record Layout(int[] IdentifyEntries, int Payload, HashSet<int> EraseChipEntries,
        bool RestoreFlashDriver = false, InlineLanguage? LanguageLatch = null);
}
