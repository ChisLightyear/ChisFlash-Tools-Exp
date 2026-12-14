using System.Buffers.Binary;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaSramFlashPatchService
{
    private const int EmbeddedSramBytes = 0x8000;
    private static readonly byte[] WarioDCardWrite = Convert.FromHexString("F0B5061C0D1C141C002702E0781C0006070E022F0CD8301C291C221C");
    private static readonly byte[] WarioDCardReturn = Convert.FromHexString("00490847");
    private static readonly byte[] WarioOriginalReturn = Convert.FromHexString("181CF0BC02BC0847");
    private static readonly byte[] WarioDCardReturnWrapper = Convert.FromHexString("181CF0BC02BC02B401B40A48884201D10949084701BC02BC0847");
    private static readonly byte[] WarioProbeStart = Convert.FromHexString("30B584B00025154805701548154C211C1022");
    private static readonly byte[] WarioProbeRead = Convert.FromHexString("41420143CD0F201C69461022");
    private static readonly byte[] WarioProbeUpdate = Convert.FromHexString("00226846811808780130087001320F2AF7DD0A4968461022");
    private static readonly byte[] WarioProbeEnd = Convert.FromHexString("002801D002200543044968422843C00F087004B030BC01BC0047");
    private static readonly byte[] ZeroMissionProbeStart = Convert.FromHexString("30B584B00025164805701648164C211C1022");
    private static readonly byte[] ZeroMissionProbeUpdate = Convert.FromHexString("00226846811808780130087001320F2AF7DD0B4C6846211C1022");
    private static readonly byte[] ZeroMissionProbeCheck = Convert.FromHexString("002801D002200543201C69461022");
    private static readonly byte[] ZeroMissionProbeReadback = Convert.FromHexString("00226846017801480DE0");
    private static readonly byte[] ZeroMissionProbeEnd = Convert.FromHexString(
        "01320F2A0ADC69468818017807481018007801308142F3D004200543002D01D00348057004B030BC01BC0047");
    private static readonly byte[] AriaDCardReturnWrappers = Convert.FromHexString("201CF0BC0349084701B070BC0149084702BC0847");
    private static readonly byte[] SlotWriteVerify = Convert.FromHexString("F0B5061C0D1C141C002702E0781C0006070E022F0ED8301C291C221C");
    private static readonly byte[] AriaSlotWrite = Convert.FromHexString("F0B5051C174FE80040194001401B860015483418281C");
    private static readonly byte[] AriaSecondSlotWrite = Convert.FromHexString(
        "70B581B0061C1248056812482D18002000901148694601604560104981608068F400A4196401A41BA4000D482418301C");
    private static readonly byte[] AriaFirstReturn = Convert.FromHexString("201CF0BC02BC0847");
    private static readonly byte[] AriaSecondReturn = Convert.FromHexString("01B070BC02BC0847");
    private static readonly byte[] MoonDCardReturn = Convert.FromHexString("03B080BC0548B84201D1054800470020B84201D10248004701BC0047");
    private static readonly byte[] MoonOriginalReturn = Convert.FromHexString("03B080BC01BC0047");
    private static readonly byte[] HarmonyDCardReturn = Convert.FromHexString("30BC1549084702BC08470000");
    private static readonly byte[] HarmonyWriteStart = Convert.FromHexString("30B581B0051C0C480C4C0368201C69460122");
    private static readonly byte[] HarmonyWriteBody = Convert.FromHexString("6A4668460121A9400078884310706846211C0122");
    private static readonly byte[] HarmonyOriginalReturn = Convert.FromHexString("30BC02BC08470000");
    private static readonly byte[] KirbyDCardReturn = Convert.FromHexString("9846F0BC0149084702BC0847");
    private static readonly byte[] KirbyWriteStart = Convert.FromHexString("00260F0248020D4944180D488046012541467818211C80225200");
    private static readonly byte[] KirbyWriteEnd = Convert.FromHexString("002800D00136802040002418013D002DEFDA301C08BC");
    private static readonly byte[] KirbyOriginalReturn = Convert.FromHexString("9846F0BC02BC0847");
    private static readonly byte[] SdkWriteDCardTrampoline = Convert.FromHexString("181CF0BC0149084702BC0847");
    private static readonly byte[] SdkDirectWriteDCardTrampoline = Convert.FromHexString("30BC0248004701BC00470000");
    private static readonly byte[] SdkWriteDCardLoop = Convert.FromHexString("301C291C221C");
    private static readonly byte[] SdkWriteVerifyLoopEnd = Convert.FromHexString("031C002BEDD1");
    private static readonly byte[] ZeroMissionDCardTrampoline = Convert.FromHexString("181CF0BC0349A14201D10349084702BC0847000000120000");
    private static readonly byte[] FusionDCardTrampoline = Convert.FromHexString(
        "30BC01BC01B402B40B49814207D00B49814200D00CE00A49A14207D008E00021A14203D00749A14200D001E00648004702BC01BC00470000");
    private static readonly byte[] TranslatedDCardContinuation = Convert.FromHexString("1200A0E300F029E10CD19FE51F00A0E300F029E104D19FE5FF00A0E3000001EF");
    private static readonly byte[] Fantasy4DCardTrampoline = Convert.FromHexString("F0BC0249084702BC08470000");
    private static readonly byte[] Fantasy4DCardSaveTail = Convert.FromHexString("002001B008BC984600490847");
    private static readonly byte[] Fantasy4OriginalReturn = Convert.FromHexString("F0BC02BC08470000");
    private static readonly byte[] Fantasy5DCardTrampolines = Convert.FromHexString("F0BC02BC03B4084888420AD107480047181CF0BC02BC03B40548884201D10348004703BC08470000");
    private static readonly byte[] Fantasy5SlotWrite = Convert.FromHexString(
        "F0B5041C0906090EAB20000148430E494618251D00230D4A0D4F0E4901CD1B18501E0004020C8A42F8D12360201C311CA9221201");
    private static readonly byte[] Fantasy5DCardSaveTail = Convert.FromHexString("0021002800D1012100480047");
    private static readonly byte[] Fantasy5OriginalSlotReturn = Convert.FromHexString("081CF0BC02BC0847");
    private static readonly byte[] Fantasy6DCardTrampoline = Convert.FromHexString("30BC0348A84201D10248004701BC0047001F000E");
    private static readonly byte[] LunarDCardTrampoline = Convert.FromHexString("0348A04201D10348004730BC01BC00470080000E");
    private static readonly byte[] HarvestBoyDCardTrampoline = Convert.FromHexString("9846A146AA46F0BC0149084702BC0847");
    private static readonly byte[] HarvestGirlDCardTrampoline = Convert.FromHexString("0248004701B001BC00470000");
    private static readonly byte[] HarvestBoyOriginalReturn = Convert.FromHexString("9846A146AA46F0BC02BC0847");
    private static readonly byte[] HarvestGirlOriginalReturn = Convert.FromHexString("01B001BC00470000");
    private static readonly byte[] HarvestBoyIntro = Convert.FromHexString(
        "44109FE544009FE50000A1E440009FE540109FE540309FE50420B1E40420A0E4013053E2FBFFFF1A30809FE50060B8E4017016E2");
    private static readonly byte[] HarvestGirlIntro = Convert.FromHexString(
        "50109FE550209FE50020A1E44C109FE54C009FE50010A0E448109FE548009FE50010A0E444109FE544009FE50010A0E440809FE50060B8E43C709FE5070056E10000001AF9FFFFEA08109FE52C209FE50020A1E4");
    private static readonly byte[] HarvestBoySaveTail = Convert.FromHexString("291C8C3103200860281C1830C721");
    private static readonly byte[] HarvestBoyPatchedReturn = Convert.FromHexString("002006B038BC00490847");
    private static readonly byte[] HarvestBoyWriteSlot = Convert.FromHexString("F0B5474680B482B0071C0D1C141CA046074E0096281C211C6A460423");
    private static readonly byte[] HarvestGirlWriteSlot = Convert.FromHexString("00B581B0009124216A460423");
    private static readonly byte[] HarvestWrite = Convert.FromHexString("F0B5071C0C1C151C1A1C0C4900200880002A0FD00126E02109052143281C");
    private static readonly byte[] RhythmDCardContinuation = Convert.FromHexString("1200A0E300F029E128D09FE51F00A0E300F029E118D09FE5");
    private static readonly byte[] RhythmDCardTrampolines = Convert.FromHexString(
        "0320054006D020783070641C761C6D1E002DF8D1F0BC01BC01B402B40749884202D002BC01BC004702BC05480047984670BC0348004701BC00470000");
    private static readonly byte[] RhythmSaveLead = Convert.FromHexString("A060306841462A1C");
    private static readonly byte[] RhythmSavePatchedReturn = Convert.FromHexString("08BC00480047");
    private static readonly byte[] RhythmSaveReturn = Convert.FromHexString("984670BC01BC0047");
    private static readonly byte[] ThumbJumpR2 = Convert.FromHexString("1047C046");
    private static readonly byte[] ThumbJumpR3 = Convert.FromHexString("1847C046");
    private static readonly byte[] ThumbJumpR6 = Convert.FromHexString("3047C046");
    private static readonly byte[] ThumbJumpR7 = Convert.FromHexString("3847C046");
    private static readonly byte[] SacredStonesReturnGroup = Convert.FromHexString(
        "AA46F0BC01BC01B402B40A4988420ED102BC0948004730BC074800479846A14670BC0548004719B010BC0348004702BC01BC0047");
    private static readonly byte[] BindingBladeReturnGroup = Convert.FromHexString(
        "A146F0BC01BC3FB41849814202D10222174800473FBC0047A14670BC01BC3FB41449814202D10322114800473FBC004730BC01BC3FB41149814202D104220C4800473FBC00473FB402D10522084800473FBC9846F0BC01BC00470FB40122044908470FBCF0BC01BC0047");

    private static readonly (int Target, uint Jump, byte[] Context, byte[] Instructions)[] SacredStonesReturns =
    [
        (-0x21, 0x47004800, Convert.FromHexString("6846623004706846FEF71CF8"), Convert.FromHexString("19B010BC01BC0047")),
        (-0x31, 0x47004800, Convert.FromHexString("88716846291CFEF7CBF817B0"), Convert.FromHexString("30BC01BC00470000")),
        (-0x2B, 0x47004800, Convert.FromHexString("68464946FEF7A2F804B018BC"), Convert.FromHexString("9846A14670BC01BC")),
        (-0x47, 0x47004800, Convert.FromHexString("00F018FC10B038BC9846A146"), Convert.FromHexString("AA46F0BC01BC0047")),
    ];

    private static readonly (int Target, uint Jump, byte[] Context, byte[] Instructions)[] BindingBladeReturns =
    [
        (-0x5B, 0x47004800, Convert.FromHexString("88716846291CFFF773FA0CB0"), Convert.FromHexString("30BC01BC00470000")),
        (-0x73, 0x47004800, Convert.FromHexString("4946FFF749FA04B018BC9846"), Convert.FromHexString("A14670BC01BC0047")),
        (-0x31, 0x47004800, Convert.FromHexString("381CFFF743FF0FB008BC9846"), Convert.FromHexString("F0BC01BC00470000")),
        (-0x45, 0x47084900, Convert.FromHexString("A5F94046FFF7F4FE04B008BC"), Convert.FromHexString("9846F0BC01BC0047")),
        (-0x8B, 0x47004800, Convert.FromHexString("047000F03DFB04B018BC9846"), Convert.FromHexString("A146F0BC01BC0047")),
    ];

    internal static bool CanApplyDCardSram(ReadOnlySpan<byte> rom, bool append = false) => FindDCardSram(rom, append) is not null;

    internal static bool TryApplyDCardSram(Span<byte> rom)
    {
        if (FindDCardSram(rom, append: false) is not { } layout) return false;
        ApplyDCardSram(rom, layout);
        return true;
    }

    internal static bool TryPrepareDCardSram(ref byte[] rom)
    {
        if (FindDCardSram(rom, append: true) is not { } layout) return false;
        if (layout.Sdk.Payload >= rom.Length)
        {
            int secondarySize = layout.SecondarySdk is { } secondary ? GetPayload(secondary).Length : 0;
            GbaFlashSavePatchService.ExpandForPayload(ref rom, layout.Sdk.Payload, GetPayload(layout.Sdk).Length + secondarySize);
        }
        ApplyDCardSram(rom, layout);
        return true;
    }

    internal static byte[]? ExportDCardSramSave(ReadOnlySpan<byte> rom)
    {
        int embedded;
        if (GbaLegacyFlash1MPatchService.LocateEmbeddedDCardBoot(rom, EmbeddedSramBytes, converted: true) is { } converted &&
            (Matches(rom, converted.Entry + 0x8C, WarioDCardReturnWrapper) || MatchesAriaDCardReturn(rom, converted.Entry) ||
             Matches(rom, converted.Entry + 0x50, MoonDCardReturn) || MatchesHarmonyDCardReturn(rom, converted.Entry) ||
             MatchesKirbyDCardReturn(rom, converted.Entry) || MatchesSdkWriteDCardTrampoline(rom, converted.Entry) ||
             MatchesDCardTrampolineBeforeBoot(rom, converted.Entry, SdkWriteDCardTrampoline) ||
             MatchesDCardTrampolineBeforeBoot(rom, converted.Entry, SdkDirectWriteDCardTrampoline) ||
             MatchesZeroMissionDCardTrampoline(rom, converted.Entry) || MatchesFusionDCardTrampoline(rom, converted.Entry) ||
             MatchesFinalFantasyDCardReturn(rom, converted.Entry, converted.Continuation) ||
             MatchesLunarDCardTrampoline(rom, converted.Entry) ||
             MatchesHarvestBoyDCardBoot(rom, converted.Entry, converted.Continuation) ||
             MatchesHarvestGirlDCardBoot(rom, converted.Entry, converted.Continuation) ||
             MatchesRhythmDCardBoot(rom, converted.Entry, converted.Continuation) ||
             MatchesDCardEepromBoot(rom, converted.Entry) ||
             Matches(rom, converted.Entry - 0x48, SacredStonesReturnGroup) ||
             Matches(rom, converted.Entry - 0x8C, BindingBladeReturnGroup)) && IsApplied(rom))
            embedded = converted.Embedded;
        else if (FindDCardSram(rom, append: true) is { } original)
            embedded = original.Embedded;
        else return null;

        byte[] output = new byte[0x20000];
        Array.Fill(output, (byte)0xFF);
        for (int i = 0; i < EmbeddedSramBytes; i++) output[i * 4] = rom[embedded + i];
        return output;
    }

    private static DCardSramLayout? FindDCardSram(ReadOnlySpan<byte> rom, bool append)
    {
        if (GbaLegacyFlash1MPatchService.LocateEmbeddedDCardBoot(rom, EmbeddedSramBytes, converted: false) is not { } boot) return null;
        if (MatchesFinalFantasyDCardReturn(rom, boot.Entry, boot.Continuation))
            return FindDCardFinalFantasy(rom, boot.Entry, boot.Embedded, boot.Continuation, append);
        if (MatchesRhythmDCardBoot(rom, boot.Entry, boot.Continuation))
            return FindDCardRhythm(rom, boot.Entry, boot.Embedded, append);
        if (boot.Continuation != RomBase + 0xC0)
            return FindDCardHarvest(rom, boot.Entry, boot.Embedded, boot.Continuation, append);
        if (MatchesDCardEepromBoot(rom, boot.Entry))
            return FindDCardEeprom(rom, boot.Entry, boot.Embedded, append);
        if (MatchesAriaDCardReturn(rom, boot.Entry)) return FindDCardAria(rom, boot.Entry, boot.Embedded, append);
        if (Matches(rom, boot.Entry + 0x50, MoonDCardReturn)) return FindDCardMoon(rom, boot.Entry, boot.Embedded, append);
        if (MatchesHarmonyDCardReturn(rom, boot.Entry)) return FindDCardHarmony(rom, boot.Entry, boot.Embedded, append);
        if (MatchesKirbyDCardReturn(rom, boot.Entry)) return FindDCardKirby(rom, boot.Entry, boot.Embedded, append);
        if (MatchesSdkWriteDCardTrampoline(rom, boot.Entry)) return FindDCardSdkWriteReturn(rom, boot.Entry, boot.Embedded, append);
        if (MatchesDCardTrampolineBeforeBoot(rom, boot.Entry, SdkWriteDCardTrampoline))
            return FindDCardSdkWriteReturn(rom, boot.Entry, boot.Embedded, append, returnOffset: -0x10);
        if (MatchesDCardTrampolineBeforeBoot(rom, boot.Entry, SdkDirectWriteDCardTrampoline))
            return FindDCardSdkDirectWrite(rom, boot.Entry, boot.Embedded, append, returnOffset: -0x10, hasStorageProbe: false);
        if (MatchesZeroMissionDCardTrampoline(rom, boot.Entry)) return FindDCardSdkWriteReturn(rom, boot.Entry, boot.Embedded, append, hasStorageProbe: true);
        if (MatchesFusionDCardTrampoline(rom, boot.Entry))
            return FindDCardSdkDirectWrite(rom, boot.Entry, boot.Embedded, append, returnOffset: 0x54, hasStorageProbe: true);
        if (MatchesLunarDCardTrampoline(rom, boot.Entry))
            return FindDCardSdkDirectWrite(rom, boot.Entry, boot.Embedded, append, returnOffset: -0x18, hasStorageProbe: false);
        if (Matches(rom, boot.Entry - 0x48, SacredStonesReturnGroup))
            return FindDCardEmblem(rom, boot.Entry, boot.Embedded, append, SacredStonesReturns);
        if (Matches(rom, boot.Entry - 0x8C, BindingBladeReturnGroup))
            return FindDCardEmblem(rom, boot.Entry, boot.Embedded, append, BindingBladeReturns);
        return FindDCardWario(rom, boot.Entry, boot.Embedded, append);
    }

    private static DCardSramLayout? FindDCardWario(ReadOnlySpan<byte> rom, int boot, int embedded, bool append)
    {
        if (!Matches(rom, boot + 0x8C, WarioDCardReturnWrapper) ||
            FindSdkLayout(rom, allowDCardReadTiming: true) is not { } sdk) return null;

        int wrapper = sdk.Write + 0xD4;
        int tail = wrapper + 0x30;
        if (tail > rom.Length - 8 || !Matches(rom, wrapper, WarioDCardWrite) ||
            DecodeThumbCall(rom, wrapper + 0x1C) != sdk.Write || DecodeThumbCall(rom, wrapper + 0x26) != sdk.Verify ||
            !Matches(rom, tail, WarioDCardReturn) || ReadPatchWord(rom, tail + 4) != RomBase + (uint)boot + 0x8D)
            return null;

        int probe = FindSimpleDCardStorageProbe(rom, sdk.Read, wrapper, 0x0E000980, 0x03000020);
        if (probe < 0) return null;
        uint marker = ReadPatchWord(rom, probe + 0x60) - RomBase;
        if (marker > (uint)(rom.Length - 16) || !rom[(int)marker..].StartsWith("Wari4_AGB_BackUp"u8) ||
            PlaceLayout(rom, sdk, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;
        return new(placed, boot, embedded, [(tail, WarioOriginalReturn)], Probe: probe);
    }

    private static int FindSimpleDCardStorageProbe(ReadOnlySpan<byte> rom, int read, int writeVerify, uint testAddress, uint errorFlag)
    {
        int probe = rom.IndexOf(WarioProbeStart);
        if (probe < 0xC0 || probe > rom.Length - 0x68 || DecodeThumbCall(rom, probe + 0x12) != writeVerify ||
            DecodeThumbCall(rom, probe + 0x22) != read || DecodeThumbCall(rom, probe + 0x3E) != writeVerify ||
            !Matches(rom, probe + 0x16, WarioProbeRead) || !Matches(rom, probe + 0x26, WarioProbeUpdate) ||
            !Matches(rom, probe + 0x42, WarioProbeEnd) ||
            ReadPatchWord(rom, probe + 0x5C) != errorFlag || ReadPatchWord(rom, probe + 0x64) != testAddress) return -1;
        return probe;
    }

    private static int FindZeroMissionDCardStorageProbe(ReadOnlySpan<byte> rom, int read, int writeVerify)
    {
        int probe = rom.IndexOf(ZeroMissionProbeStart);
        if (probe < 0xC0 || probe > rom.Length - 0xA0 || DecodeThumbCall(rom, probe + 0x12) != writeVerify ||
            DecodeThumbCall(rom, probe + 0x22) != read || DecodeThumbCall(rom, probe + 0x40) != writeVerify ||
            DecodeThumbCall(rom, probe + 0x52) != read || !Matches(rom, probe + 0x16, WarioProbeRead) ||
            !Matches(rom, probe + 0x26, ZeroMissionProbeUpdate) || !Matches(rom, probe + 0x44, ZeroMissionProbeCheck) ||
            !Matches(rom, probe + 0x56, ZeroMissionProbeReadback) || !Matches(rom, probe + 0x6C, ZeroMissionProbeEnd) ||
            ReadPatchWord(rom, probe + 0x60) != 0x03000C1C || ReadPatchWord(rom, probe + 0x9C) != 0x03000C1C ||
            ReadPatchWord(rom, probe + 0x68) != 0x0E007F80 || ReadPatchWord(rom, probe + 0x64) != ReadPatchWord(rom, probe + 0x98))
            return -1;
        return probe;
    }

    private static bool MatchesAriaDCardReturn(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot - 0x1C, AriaDCardReturnWrappers) && ReadPatchWord(rom, boot - 8) == RomBase + (uint)boot + 0x54;

    private static DCardSramLayout? FindDCardAria(ReadOnlySpan<byte> rom, int boot, int embedded, bool append)
    {
        if (ReadPatchWord(rom, boot + 0x54) != 0xE92D00FF || FindLayout(rom, append) is not { Kind: DriverKind.Sdk } sdk ||
            !KeepsDCardArchive(sdk, embedded)) return null;
        int adapter = sdk.Write + 0x124;
        if (!Matches(rom, adapter, SlotWriteVerify) || DecodeThumbCall(rom, adapter + 0x1C) != sdk.Write) return null;
        int first = rom.IndexOf(AriaSlotWrite);
        int second = first + 0x78;
        if (first < 0xC0 || second > rom.Length - 0x50 || !Matches(rom, second, AriaSecondSlotWrite) ||
            DecodeThumbCall(rom, first + 0x26) != adapter || DecodeThumbCall(rom, first + 0x3A) != adapter ||
            DecodeThumbCall(rom, first + 0x50) != adapter || DecodeThumbCall(rom, second + 0x3A) != adapter) return null;
        int firstTail = first + 0x5C;
        int secondTail = second + 0x48;
        if (!Matches(rom, firstTail, WarioDCardReturn) || !Matches(rom, secondTail, WarioDCardReturn) ||
            ReadPatchWord(rom, firstTail + 4) != RomBase + (uint)(boot - 0x1B) ||
            ReadPatchWord(rom, secondTail + 4) != RomBase + (uint)(boot - 0x13)) return null;
        return new(sdk, boot, embedded, [(firstTail, AriaFirstReturn), (secondTail, AriaSecondReturn)]);
    }

    private static DCardSramLayout? FindDCardMoon(ReadOnlySpan<byte> rom, int boot, int embedded, bool append)
    {
        uint wrapper = RomBase + (uint)boot + 0x51;
        if (FindEarlyLayout(rom, wrapper) is not { } sdk) return null;
        int tail = sdk.Write + 0x50;
        if (tail > rom.Length - 8 || ReadPatchWord(rom, tail) != 0x47004800 || ReadPatchWord(rom, tail + 4) != wrapper ||
            PlaceLayout(rom, sdk, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;
        return new(placed, boot, embedded, [(tail, MoonOriginalReturn)]);
    }

    private static bool MatchesHarmonyDCardReturn(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot - 0xC, HarmonyDCardReturn) && ReadPatchWord(rom, boot + 0x4C) == RomBase + (uint)boot + 0x58;

    private static DCardSramLayout? FindDCardHarmony(ReadOnlySpan<byte> rom, int boot, int embedded, bool append)
    {
        if (FindLayout(rom, append) is not { Kind: DriverKind.Sdk } sdk || !KeepsDCardArchive(sdk, embedded)) return null;
        int adapter = sdk.Write + 0x124;
        if (!Matches(rom, adapter, SlotWriteVerify) || DecodeThumbCall(rom, adapter + 0x1C) != sdk.Write) return null;
        int action = rom.IndexOf(HarmonyWriteBody) - 0x16;
        int tail = action + 0x30;
        if (action < 0xC0 || action > rom.Length - 0x40 || !Matches(rom, action, HarmonyWriteStart) ||
            DecodeThumbCall(rom, action + 0x2A) != adapter || !Matches(rom, tail, WarioDCardReturn) ||
            ReadPatchWord(rom, tail + 4) != RomBase + (uint)(boot - 0xB) || ReadPatchWord(rom, action + 0x3C) != 0x0E00000F)
            return null;
        return new(sdk, boot, embedded, [(tail, HarmonyOriginalReturn)]);
    }

    private static bool KeepsDCardArchive(Layout layout, int embedded) =>
        layout.Payload >= embedded + EmbeddedSramBytes || layout.Payload + GetPayload(layout).Length <= embedded;

    private static bool MatchesKirbyDCardReturn(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot + 0x54, KirbyDCardReturn) && ReadPatchWord(rom, boot + 0x60) == RomBase + (uint)boot + 0x64;

    private static DCardSramLayout? FindDCardKirby(ReadOnlySpan<byte> rom, int boot, int embedded, bool append)
    {
        if (FindLayout(rom, append) is not { Kind: DriverKind.Sdk } sdk || !KeepsDCardArchive(sdk, embedded)) return null;
        int adapter = sdk.Write + 0xD4;
        if (!Matches(rom, adapter, WarioDCardWrite) || DecodeThumbCall(rom, adapter + 0x1C) != sdk.Write ||
            DecodeThumbCall(rom, adapter + 0x26) != sdk.Verify) return null;
        int action = rom.IndexOf(KirbyWriteStart);
        int tail = action + 0x34;
        if (action < 0xC0 || action > rom.Length - 0x44 || DecodeThumbCall(rom, action + 0x1A) != adapter ||
            !Matches(rom, action + 0x1E, KirbyWriteEnd) || !Matches(rom, tail, WarioDCardReturn) ||
            ReadPatchWord(rom, tail + 4) != RomBase + (uint)boot + 0x55 || ReadPatchWord(rom, tail + 8) != 0x0E000200)
            return null;
        return new(sdk, boot, embedded, [(tail, KirbyOriginalReturn)]);
    }

    private static bool MatchesSdkWriteDCardTrampoline(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot + 0x54, SdkWriteDCardTrampoline) && ReadPatchWord(rom, boot + 0x60) == RomBase + (uint)boot + 0x64;

    private static bool MatchesDCardTrampolineBeforeBoot(ReadOnlySpan<byte> rom, int boot, byte[] instructions) =>
        Matches(rom, boot - 0x10, instructions) && ReadPatchWord(rom, boot - 4) == RomBase + (uint)boot + 0x54;

    private static bool MatchesZeroMissionDCardTrampoline(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot + 0x54, ZeroMissionDCardTrampoline) && ReadPatchWord(rom, boot + 0x6C) == RomBase + (uint)boot + 0x70;

    private static bool MatchesFusionDCardTrampoline(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot + 0x54, FusionDCardTrampoline) && ReadPatchWord(rom, boot + 0x9C) == RomBase + (uint)boot + 0xA0;

    private static bool MatchesLunarDCardTrampoline(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot - 0x18, LunarDCardTrampoline) && ReadPatchWord(rom, boot - 4) == RomBase + (uint)boot + 0x54;

    private static bool MatchesRhythmDCardBoot(ReadOnlySpan<byte> rom, int boot, uint continuation) =>
        Matches(rom, (int)(continuation - RomBase), RhythmDCardContinuation) && boot <= rom.Length - 0x98 &&
        Matches(rom, boot + 0x54, RhythmDCardTrampolines) && ReadPatchWord(rom, boot + 0x94) == RomBase + (uint)boot + 0x9C;

    private static DCardSramLayout? FindDCardRhythm(ReadOnlySpan<byte> rom, int boot, int embedded, bool append)
    {
        uint wordReturn = RomBase + (uint)boot + 0x55;
        if (FindSdkLayout(rom, dCardWordWriteReturn: wordReturn) is not { } sdk ||
            !MatchesWordWriteReturn(rom, sdk.Write + 0x4A, wordReturn) ||
            PlaceLayout(rom, sdk, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;

        int caller = (int)(ReadPatchWord(rom, boot + 0x90) - RomBase - 5);
        if (caller < 0xC0 || caller > boot - 4 || (caller & 1) != 0 || DecodeThumbCall(rom, caller) != sdk.Write) return null;

        int action = rom.IndexOf(RhythmSaveLead);
        int tail = action + 0xE;
        if (action < 0xC0 || action > boot - 0x16 || DecodeThumbCall(rom, action + 8) != sdk.Write ||
            !Matches(rom, action + 0xC, RhythmSavePatchedReturn) ||
            ReadPatchWord(rom, tail + 4) != RomBase + (uint)boot + 0x83) return null;
        return new(placed, boot, embedded, [(sdk.Write + 0x54, WordWriteReturn.AsSpan(0xA, 8).ToArray()), (tail, RhythmSaveReturn)]);
    }

    private static bool MatchesHarvestBoyDCardBoot(ReadOnlySpan<byte> rom, int boot, uint continuation)
    {
        int start = (int)(continuation - RomBase);
        int intro = start + 0xBC;
        return Matches(rom, boot - 0x14, HarvestBoyDCardTrampoline) &&
            ReadPatchWord(rom, boot - 4) == RomBase + (uint)boot + 0x54 &&
            start >= 0xC0 && intro <= rom.Length - 0x64 && Matches(rom, intro, HarvestBoyIntro) &&
            !rom[start..intro].ContainsAnyExcept((byte)0) && ReadPatchWord(rom, intro + 0x60) == 0x04000130 &&
            GbaLegacyFlash1MPatchService.ArmBranchTarget(rom, intro + 0x34, 0x0A) == 0xC0 &&
            GbaLegacyFlash1MPatchService.ArmBranchTarget(rom, intro + 0x3C, 0x0A) == 0xC0 &&
            GbaLegacyFlash1MPatchService.ArmBranchTarget(rom, intro + 0x44, 0x0A) == 0xC0;
    }

    private static bool MatchesHarvestGirlDCardBoot(ReadOnlySpan<byte> rom, int boot, uint continuation)
    {
        int intro = (int)(continuation - RomBase);
        return Matches(rom, boot - 0x10, HarvestGirlDCardTrampoline) &&
            ReadPatchWord(rom, boot - 4) == RomBase + (uint)boot + 0x4C &&
            intro >= 0xC0 && intro <= rom.Length - 0x7C && Matches(rom, intro, HarvestGirlIntro) &&
            ReadPatchWord(rom, intro + 0x78) == 0x04000130 &&
            GbaLegacyFlash1MPatchService.ArmBranchTarget(rom, intro + 0x54, 0xEA) == 0xC0;
    }

    private static DCardSramLayout? FindDCardHarvest(ReadOnlySpan<byte> rom, int boot, int embedded, uint continuation, bool append)
    {
        bool boy = MatchesHarvestBoyDCardBoot(rom, boot, continuation);
        if (!boy && !MatchesHarvestGirlDCardBoot(rom, boot, continuation)) return null;
        if (FindSdkLayout(rom, allowDCardReadTiming: true) is not { } sdk ||
            PlaceLayout(rom, sdk, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;

        int tail;
        int writer;
        if (boy)
        {
            int result = rom.IndexOf(HarvestBoySaveTail);
            tail = result + 0x18;
            if (result < 0x1A0 || result > rom.Length - 0x24 || !Matches(rom, tail - 6, HarvestBoyPatchedReturn) ||
                ReadPatchWord(rom, tail + 4) != RomBase + (uint)(boot - 0x13)) return null;
            int slot = DecodeThumbCall(rom, tail - 0x8E);
            if (!Matches(rom, slot, HarvestBoyWriteSlot) || slot > rom.Length - 0x76) return null;
            writer = DecodeThumbCall(rom, slot + 0x1C);
            if (DecodeThumbCall(rom, slot + 0x42) != writer || DecodeThumbCall(rom, slot + 0x72) != writer) return null;
        }
        else
        {
            int slot = rom.IndexOf(HarvestGirlWriteSlot);
            tail = slot + 0x10;
            if (slot < 0xC0 || slot > rom.Length - 0x18 || ReadPatchWord(rom, tail) != 0x47004800 ||
                ReadPatchWord(rom, tail + 4) != RomBase + (uint)(boot - 0xF)) return null;
            writer = DecodeThumbCall(rom, slot + 0xC);
        }
        int wrapper = sdk.Write + 0xD4;
        if (!Matches(rom, writer, HarvestWrite) || writer > rom.Length - 0x22 || DecodeThumbCall(rom, writer + 0x1E) != wrapper ||
            !MatchesSdkWriteVerifyLoop(rom, sdk, wrapper) || !Matches(rom, wrapper + 0x30, WarioOriginalReturn)) return null;
        return new(placed, boot, embedded, [(tail, boy ? HarvestBoyOriginalReturn : HarvestGirlOriginalReturn)]);
    }

    private static bool MatchesFinalFantasyDCardReturn(ReadOnlySpan<byte> rom, int boot, uint continuation)
    {
        if (continuation == RomBase + 0xC0)
            return boot <= rom.Length - 0x6C && Matches(rom, boot + 0x54, Fantasy6DCardTrampoline) &&
                ReadPatchWord(rom, boot + 0x68) == RomBase + (uint)boot + 0x6C;
        return Matches(rom, (int)(continuation - RomBase), TranslatedDCardContinuation) &&
            ((Matches(rom, boot + 0x54, Fantasy4DCardTrampoline) && ReadPatchWord(rom, boot + 0x60) == RomBase + (uint)boot + 0x64) ||
             (Matches(rom, boot - 0x38, Fantasy5DCardTrampolines) && ReadPatchWord(rom, boot - 0xC) == RomBase + (uint)boot + 0x54));
    }

    private static DCardSramLayout? FindDCardFinalFantasy(ReadOnlySpan<byte> rom, int boot, int embedded, uint continuation, bool append)
    {
        if (continuation == RomBase + 0xC0)
            return FindDCardSdkDirectWrite(rom, boot, embedded, append, returnOffset: 0x54, hasStorageProbe: false);
        if (FindSdkLayout(rom, allowDCardReadTiming: true) is not { } sdk ||
            PlaceLayout(rom, sdk, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;

        if (Matches(rom, boot + 0x54, Fantasy4DCardTrampoline))
        {
            int result = rom.IndexOf(Fantasy4DCardSaveTail);
            if (result < 0xF8 || result > rom.Length - 0x10 || ReadPatchWord(rom, result + 0xC) != RomBase + (uint)boot + 0x55 ||
                ReadPatchWord(rom, result - 8) != RomBase + (uint)sdk.Write + 1 ||
                ReadPatchWord(rom, result - 4) != RomBase + (uint)sdk.Verify + 1) return null;
            int thunk = DecodeThumbCall(rom, result - 0x30);
            if (!Matches(rom, thunk, ThumbJumpR3) || DecodeThumbCall(rom, result - 0x22) != thunk) return null;
            return new(placed, boot, embedded, [(result + 8, Fantasy4OriginalReturn)]);
        }

        int sdkWrapper = sdk.Write + 0xD4;
        int sdkTail = sdkWrapper + 0x30;
        if (!MatchesSdkWriteVerifyLoop(rom, sdk, sdkWrapper) || sdkTail > rom.Length - 8 ||
            ReadPatchWord(rom, sdkTail) != 0x47004800 || ReadPatchWord(rom, sdkTail + 4) != RomBase + (uint)(boot - 0x27)) return null;

        int slotReturn = (int)(ReadPatchWord(rom, boot - 0x10) - RomBase - 1);
        int quickReturn = (int)(ReadPatchWord(rom, boot - 8) - RomBase - 1);
        if (((slotReturn | quickReturn) & 1) != 0 || slotReturn < 0xC4 || slotReturn > rom.Length - 0x46 ||
            quickReturn < 0xC4 || quickReturn > rom.Length - 0x16 ||
            !Matches(rom, DecodeThumbCall(rom, slotReturn - 4), ThumbJumpR2) ||
            !Matches(rom, DecodeThumbCall(rom, quickReturn - 4), ThumbJumpR6) ||
            ReadPatchWord(rom, quickReturn + 0x12) != RomBase + (uint)sdkWrapper + 1) return null;

        int slot = (int)(ReadPatchWord(rom, slotReturn + 0x42) - RomBase - 1);
        if (slot < 0xC0 || slot > rom.Length - 0x54 || !Matches(rom, slot, Fantasy5SlotWrite) ||
            !Matches(rom, DecodeThumbCall(rom, slot + 0x34), ThumbJumpR7) || !Matches(rom, slot + 0x38, Fantasy5DCardSaveTail) ||
            ReadPatchWord(rom, slot + 0x44) != RomBase + (uint)(boot - 0x37) ||
            ReadPatchWord(rom, slot + 0x50) != RomBase + (uint)sdkWrapper + 1) return null;
        return new(placed, boot, embedded, [(slot + 0x40, Fantasy5OriginalSlotReturn), (sdkTail, WarioOriginalReturn)]);
    }

    private static DCardSramLayout? FindDCardSdkWriteReturn(ReadOnlySpan<byte> rom, int boot, int embedded, bool append,
        int returnOffset = 0x54, bool hasStorageProbe = false)
    {
        if (FindSdkLayout(rom, allowDCardReadTiming: true) is not { } sdk) return null;
        int wrapper = sdk.Write + 0xD4;
        int tail = wrapper + 0x30;
        if (!MatchesSdkWriteVerifyLoop(rom, sdk, wrapper) || !Matches(rom, tail, WarioDCardReturn) ||
            ReadPatchWord(rom, tail + 4) != RomBase + (uint)(boot + returnOffset) + 1 ||
            PlaceLayout(rom, sdk, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;
        int probe = hasStorageProbe ? FindZeroMissionDCardStorageProbe(rom, sdk.Read, wrapper) : -1;
        if (hasStorageProbe && probe < 0) return null;
        return new(placed, boot, embedded, [(tail, WarioOriginalReturn)], Probe: probe, ProbeBranch: 0xE03D);
    }

    private static bool MatchesSdkWriteVerifyLoop(ReadOnlySpan<byte> rom, Layout sdk, int wrapper) =>
        Matches(rom, wrapper, WarioDCardWrite) && DecodeThumbCall(rom, wrapper + 0x1C) == sdk.Write &&
        Matches(rom, wrapper + 0x20, SdkWriteDCardLoop) && DecodeThumbCall(rom, wrapper + 0x26) == sdk.Verify &&
        Matches(rom, wrapper + 0x2A, SdkWriteVerifyLoopEnd);

    private static DCardSramLayout? FindDCardSdkDirectWrite(ReadOnlySpan<byte> rom, int boot, int embedded, bool append,
        int returnOffset, bool hasStorageProbe)
    {
        ReadOnlySpan<byte> writeBody = Copy.AsSpan(0, 0x30);
        Layout? driver = null;
        for (int start = 0xC0; start <= boot - 0x38;)
        {
            int relative = rom[start..boot].IndexOf(writeBody);
            if (relative < 0) break;
            int write = start + relative;
            start = write + writeBody.Length;
            int tail = write + 0x30;
            if ((write & 3) != 0 || !MatchesTiming(rom, write + 0x38) || ReadPatchWord(rom, tail) != 0x47004800 ||
                ReadPatchWord(rom, tail + 4) != RomBase + (uint)(boot + returnOffset) + 1) continue;
            int read = write - 0x64;
            int verify = write + 0x70;
            if (!MatchesRamWrapper(rom, read, 0xB0A0B570, read - RamReadBody.Length, RamReadBody) ||
                !MatchesRamWrapper(rom, verify, 0xB0B0B570, verify - RamVerifyBody.Length, RamVerifyBody)) continue;
            if (driver.HasValue) return null;
            driver = new(read, write, verify);
        }
        if (driver is not { } sdk || PlaceLayout(rom, sdk, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;
        var returns = new[] { (sdk.Write + 0x30, Copy[^8..]) };
        if (!hasStorageProbe) return new(placed, boot, embedded, returns);
        int wrapper = sdk.Write + 0xD4;
        if (!MatchesSdkWriteVerifyLoop(rom, sdk, wrapper) || !Matches(rom, wrapper + 0x30, WarioOriginalReturn)) return null;
        int probe = FindSimpleDCardStorageProbe(rom, sdk.Read, wrapper, 0x0E007FE0, 0x03000BC2);
        return probe >= 0 ? new(placed, boot, embedded, returns, Probe: probe) : null;
    }

    private static DCardSramLayout? FindDCardEmblem(ReadOnlySpan<byte> rom, int boot, int embedded, bool append,
        ReadOnlySpan<(int Target, uint Jump, byte[] Context, byte[] Instructions)> expectedReturns)
    {
        if (FindLayout(rom, append) is not { Kind: DriverKind.Sdk } sdk || !KeepsDCardArchive(sdk, embedded)) return null;
        var returns = new (int At, byte[] Instructions)[expectedReturns.Length];
        for (int i = 0; i < expectedReturns.Length; i++)
        {
            var (target, jump, context, instructions) = expectedReturns[i];
            int tail = -1;
            for (int at = 0xC0; at <= boot - 8;)
            {
                int match = rom[at..boot].IndexOf(context);
                if (match < 0) break;
                int candidate = at + match + context.Length;
                at = candidate;
                if ((candidate & 3) != 0 || candidate > boot - 8 || ReadPatchWord(rom, candidate) != jump ||
                    ReadPatchWord(rom, candidate + 4) != RomBase + (uint)(boot + target)) continue;
                if (tail >= 0) return null;
                tail = candidate;
            }
            if (tail < 0) return null;
            returns[i] = (tail, instructions);
        }
        return new(sdk, boot, embedded, returns);
    }

    private static void ApplyDCardSram(Span<byte> rom, DCardSramLayout layout)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(rom[(layout.Boot + 20)..], 0xEA00000A);
        foreach (var (at, instructions) in layout.Returns) instructions.CopyTo(rom[at..]);
        if (layout.Probe >= 0)
        {
            // SRAM 物理探测会写两个测试值，FLASH 驱动走原先的成功出口。
            BinaryPrimitives.WriteUInt16LittleEndian(rom[(layout.Probe + 0xA)..], layout.ProbeBranch);
        }
        Apply(rom, layout.Sdk);
        if (layout.SecondarySdk is { } secondary) Apply(rom, secondary);
    }

    private readonly record struct DCardSramLayout(Layout Sdk, int Boot, int Embedded, (int At, byte[] Instructions)[] Returns,
        int Probe = -1, ushort ProbeBranch = 0xE01E, Layout? SecondarySdk = null);
}
