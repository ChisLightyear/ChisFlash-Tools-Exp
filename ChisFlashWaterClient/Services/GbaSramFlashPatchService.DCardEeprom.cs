namespace ChisFlashWaterClient.Services;

internal static partial class GbaSramFlashPatchService
{
    private static readonly byte[] DCardEepromRead = Convert.FromHexString(
        "70B500040A1C400BE021090541180731002308781070013301320139072BF8D9002070BC02BC0847");
    private static readonly byte[] DCardEepromWriteBody = Convert.FromHexString(
        "70B500040A1C400BE021090541180731002310780870013301320139072BF8D9");
    private static readonly byte[] DCardEepromWriteReturn = Convert.FromHexString("002070BC02BC0847");
    private static readonly byte[] DCardEepromWriteWrapper = Convert.FromHexString("00B50004000C0122");
    private static readonly byte[] DCardEepromVerifyWrapper = Convert.FromHexString("30B582B00C1C0004010C0025034800688088814206D3024819E00000");
    private static readonly byte[] DCardEepromRetry = Convert.FromHexString("70B50D1C0004040C002602E0701C0006060E022E0FD8201C291C");

    private static readonly byte[] DCardEepromSavedR10Trampoline = Convert.FromHexString("AA46F0BC0149084702BC0847");
    private static readonly byte[] DCardEepromSavedR10Tail = Convert.FromHexString("084908401060002002B038BC9846A14600490847");
    private static readonly byte[] DCardEepromSavedR10Return = Convert.FromHexString("AA46F0BC02BC0847");
    private static readonly byte[] DCardEepromRestoredRegistersTrampoline = Convert.FromHexString("F0BC0249084702BC08470000");
    private static readonly byte[] DCardEepromRestoredRegistersTail = Convert.FromHexString("012000E0002043B038BC9846A146AA4600490847");
    private static readonly byte[] DCardEepromRestoredRegistersReturn = Convert.FromHexString("F0BC02BC08470000");
    private static readonly byte[] DCardEepromDirectTrampoline = Convert.FromHexString("0FB40549914201D1044908470FBC002070BC02BC08470000");
    private static readonly byte[] DCardEepromCombinedTrampoline = Convert.FromHexString("0AB0B0BC0149084702BC0847");
    private static readonly byte[] DCardEepromCombinedTail = Convert.FromHexString("381D0188002904D0012004E00000814200030020FFE7");
    private static readonly byte[] DCardEepromCombinedReturn = Convert.FromHexString("0AB0B0BC02BC0847");
    private static readonly byte[] DCardEepromCombinedWriter = Convert.FromHexString("80B585B06F46031C7960101C391C1A1C0A80391C08310880381C0A30391C08310A88");
    private static readonly byte[] DCardEepromStackTrampoline = Convert.FromHexString("02B0F0BC0149084702BC0847");
    private static readonly byte[] DCardEepromStackTail = Convert.FromHexString("064A00201080064968460088088001201080181C");
    private static readonly byte[] DCardEepromStackReturn = Convert.FromHexString("02B0F0BC02BC0847");
    private static readonly byte[] DCardEepromPopR0Trampoline = Convert.FromHexString("70BC0248004701BC00470000");
    private static readonly byte[] DCardEepromPopR0Tail = Convert.FromHexString("08350136013C002CF5D100F01CF800480047");
    private static readonly byte[] DCardEepromPopR0Return = Convert.FromHexString("70BC01BC00470000");
    private static readonly byte[] DCardEepromPopR0WriteBridge = Convert.FromHexString("00B50B1C0004020C0748006801688020800081420AD0101C191C0022");

    private static bool MatchesDCardEepromDirect(ReadOnlySpan<byte> rom, int boot) =>
        Matches(rom, boot - 0x20, DCardEepromDirectTrampoline) && ReadPatchWord(rom, boot - 4) == RomBase + (uint)boot + 0x54;

    private static bool MatchesDCardEepromBoot(ReadOnlySpan<byte> rom, int boot) =>
        MatchesDCardEepromLaterTrampoline(rom, boot, DCardEepromSavedR10Trampoline) || MatchesDCardEepromDirect(rom, boot) ||
        MatchesDCardTrampolineBeforeBoot(rom, boot, DCardEepromRestoredRegistersTrampoline) ||
        MatchesDCardTrampolineBeforeBoot(rom, boot, DCardEepromStackTrampoline) ||
        MatchesDCardEepromLaterTrampoline(rom, boot, DCardEepromPopR0Trampoline) ||
        MatchesDCardEepromLaterTrampoline(rom, boot, DCardEepromCombinedTrampoline);

    private static bool MatchesDCardEepromLaterTrampoline(ReadOnlySpan<byte> rom, int boot, byte[] instructions) =>
        Matches(rom, boot + 0x54, instructions) && ReadPatchWord(rom, boot + 0x60) == RomBase + (uint)boot + 0x64;

    private static DCardSramLayout? FindDCardEeprom(ReadOnlySpan<byte> rom, int boot, int embedded, bool append)
    {
        bool direct = MatchesDCardEepromDirect(rom, boot);
        int read = rom[..boot].IndexOf(DCardEepromRead);
        int write = read + 0xB0;
        if (!Matches(rom, write, DCardEepromWriteBody)) write = read + 0xC4;
        if (read < 0xC0 || write > boot - 0x28 || !Matches(rom, write, DCardEepromWriteBody)) return null;
        var driver = new Layout(read, write, -1, Kind: DriverKind.DCardEeprom);
        if (MatchesDCardEepromLaterTrampoline(rom, boot, DCardEepromCombinedTrampoline))
            return FindCombinedDCardEeprom(rom, boot, embedded, append, driver);
        if (PlaceLayout(rom, driver, append) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;

        if (direct)
        {
            int tail = write + DCardEepromWriteBody.Length;
            if (ReadPatchWord(rom, tail) != 0x47084900 || ReadPatchWord(rom, tail + 4) != RomBase + (uint)(boot - 0x1F)) return null;
            return new(placed, boot, embedded, [(tail, DCardEepromWriteReturn)]);
        }

        if (MatchesDCardTrampolineBeforeBoot(rom, boot, DCardEepromStackTrampoline))
            return FindDCardEepromStackReturn(rom, boot, embedded, placed);
        if (MatchesDCardEepromLaterTrampoline(rom, boot, DCardEepromPopR0Trampoline))
            return FindDCardEepromPopR0Return(rom, boot, embedded, placed);

        int verify = write + 0x160;
        if (!Matches(rom, write - 0x14, DCardEepromWriteWrapper) || DecodeThumbCall(rom, write - 0xC) != write ||
            !Matches(rom, write + 0x20, DCardEepromWriteReturn) || verify > boot - 0x2C ||
            !Matches(rom, verify, DCardEepromVerifyWrapper) || DecodeThumbCall(rom, verify + 0x28) != read) return null;

        bool savedR10 = MatchesDCardEepromLaterTrampoline(rom, boot, DCardEepromSavedR10Trampoline);
        int at = rom[..boot].IndexOf(savedR10 ? DCardEepromSavedR10Tail : DCardEepromRestoredRegistersTail);
        int result = at + 0x10;
        if (at < 0x140 || at > boot - 0x18) return null;
        if (savedR10)
        {
            int retry = write + 0x1B8;
            if (ReadPatchWord(rom, result + 4) != RomBase + (uint)boot + 0x55 || retry > boot - 0x2E ||
                !Matches(rom, retry, DCardEepromRetry) || DecodeThumbCall(rom, result - 0x44) != retry ||
                DecodeThumbCall(rom, retry + 0x1A) != write - 0x14 || DecodeThumbCall(rom, retry + 0x2A) != verify) return null;
        }
        else if (ReadPatchWord(rom, result + 4) != RomBase + (uint)(boot - 0xF) ||
            DecodeThumbCall(rom, result - 0x8C) != write - 0x14 || DecodeThumbCall(rom, result - 0x3C) != verify) return null;

        return new(placed, boot, embedded, [(result, savedR10 ? DCardEepromSavedR10Return : DCardEepromRestoredRegistersReturn)]);
    }

    private static DCardSramLayout? FindCombinedDCardEeprom(ReadOnlySpan<byte> rom, int boot, int embedded, bool append, Layout driver)
    {
        int at = rom[..boot].IndexOf(DCardEepromCombinedTail);
        int tail = at + DCardEepromCombinedTail.Length;
        if (tail < 0x114 || (tail & 3) != 0 || tail > boot - 8 || ReadPatchWord(rom, tail) != 0x47084900 ||
            ReadPatchWord(rom, tail + 4) != RomBase + (uint)boot + 0x55 || !Matches(rom, driver.Write + 0x20, DCardEepromWriteReturn)) return null;
        int manager = DecodeThumbCall(rom, tail - 0x54);
        if (!Matches(rom, manager, DCardEepromCombinedWriter) || manager > boot - 0x6E ||
            DecodeThumbCall(rom, manager + 0x6A) != driver.Write || FindSdkLayout(rom, allowDCardReadTiming: true) is not { } primary ||
            PlaceLayout(rom, primary, append, GetPayload(driver).Length) is not { } placed || !KeepsDCardArchive(placed, embedded)) return null;

        var secondary = driver with { Payload = placed.Payload + GetPayload(placed).Length };
        return KeepsDCardArchive(secondary, embedded)
            ? new(placed, boot, embedded, [(tail, DCardEepromCombinedReturn)], SecondarySdk: secondary) : null;
    }

    private static DCardSramLayout? FindDCardEepromStackReturn(ReadOnlySpan<byte> rom, int boot, int embedded, Layout driver)
    {
        int at = rom[..boot].IndexOf(DCardEepromStackTail);
        int tail = at + DCardEepromStackTail.Length;
        int retry = driver.Write + 0x134;
        int verify = driver.Write + 0xDC;
        if (tail < 0xE0 || (tail & 3) != 0 || tail > boot - 8 || ReadPatchWord(rom, tail) != 0x47084900 ||
            ReadPatchWord(rom, tail + 4) != RomBase + (uint)(boot - 0xF) || DecodeThumbCall(rom, tail - 0x20) != retry ||
            !MatchesDCardEepromRetry(rom, boot, driver, retry, driver.Write, verify)) return null;
        return new(driver, boot, embedded, [(tail, DCardEepromStackReturn)]);
    }

    private static DCardSramLayout? FindDCardEepromPopR0Return(ReadOnlySpan<byte> rom, int boot, int embedded, Layout driver)
    {
        int at = rom[..boot].IndexOf(DCardEepromPopR0Tail);
        int tail = at + 0xE;
        int bridge = driver.Write + 0x1F8;
        int retry = driver.Write + 0x230;
        if (tail < 0x102 || (tail & 3) != 0 || tail > boot - 8 || ReadPatchWord(rom, tail) != 0x47004800 ||
            ReadPatchWord(rom, tail + 4) != RomBase + (uint)boot + 0x55 || DecodeThumbCall(rom, tail - 0x42) != driver.Read ||
            DecodeThumbCall(rom, tail - 0x12) != retry || !Matches(rom, bridge, DCardEepromPopR0WriteBridge) ||
            bridge > boot - 0x20 || DecodeThumbCall(rom, bridge + 0x1C) != driver.Write ||
            !MatchesDCardEepromRetry(rom, boot, driver, retry, bridge, driver.Write + 0x160)) return null;
        return new(driver, boot, embedded, [(tail, DCardEepromPopR0Return)]);
    }

    private static bool MatchesDCardEepromRetry(ReadOnlySpan<byte> rom, int boot, Layout driver, int retry, int writer, int verify) =>
        Matches(rom, driver.Write + 0x20, DCardEepromWriteReturn) && retry <= boot - 0x2E && verify <= boot - 0x2C &&
        Matches(rom, retry, DCardEepromRetry) && DecodeThumbCall(rom, retry + 0x1A) == writer &&
        DecodeThumbCall(rom, retry + 0x2A) == verify && Matches(rom, verify, DCardEepromVerifyWrapper) &&
        DecodeThumbCall(rom, verify + 0x28) == driver.Read;
}

