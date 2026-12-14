using System.Buffers.Binary;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaSramFlashPatchService
{
    private const int M4gMainOffset = 0x122D4;
    private const int M4gInitializePointer = M4gMainOffset + 0x3C;
    private const int M4gTickPointer = M4gMainOffset + 0x48;
    private const int M4gUiPointer = M4gMainOffset + 0x50;
    private static readonly Lazy<byte[]> M4gPayload = new(() => LoadPayload("flash_sram_m4g_patch"));

    private static readonly byte[] M4gMain = Convert.FromHexString(
        "70B50C4B0C4A13800C4B00F0A1F90C4E0C4D0D4C00F09EF901200C4B00F098F90B4B00F095F9002333702B78002BF1D002DFEFE7");
    private static readonly byte[] M4gInit = Convert.FromHexString(
        "30B5254B11F048FE244B11F045FE244B11F042FE234B11F03FFE234B11F03CFE224B11F039FE224C002011F037FE0120" +
        "11F034FE1F4C0021201C1F4B11F02CFE0421201C01221D4B11F026FE201C1C4B11F022FE1B4B");
    private static readonly byte[] M4gTick = Convert.FromHexString("00B5054B11F0D8FB044B11F0D5FBFFF749FE01BC004700004D5800088D280008");
    private static readonly byte[] M4gUi = Convert.FromHexString(
        "70B5364B1B780024002B03D1344B1B78002B00D0012480208000324B01F0A8FD0006002849D1802040002E4B01F0A0FD" +
        "0006002830D1002C0DD02B4B191C2B4B01204E3114330322013A1870087018335031");
    private static readonly byte[] M4gByteWrite = Convert.FromHexString(
        "10B5154C2368010601332088090E2360124B11F09BF9124B1B78002B12D12378802B0ADD802302201D2100225B000D4C" +
        "11F08EF910BC01BC00470B4B02201D210022F4E7094B197801310906090E1C200322FFF767FFE2E77845000300030008");
    private static readonly byte[] M4gByteRead = Convert.FromHexString(
        "10B5164B1B78802B23DD802302201D2100225B00124C11F039F9104A13680133108813600F4B11F02FF90F4B1B780006" +
        "040E002B03D1201C10BC02BC08470B4B197801310906090E1C200C22FFF708FFF1E7074B02201D210022DBE778450003" +
        "893B00080C0300087E450003");
    private static readonly byte[] M4gFormat = Convert.FromHexString(
        "70B5051C1E1C002806D00D4B07F026FC0C4B1B78002B0FD00B4B07F01FFC281C00210022331C094C07F01AFC281C0021" +
        "0022331CFFF77AFE70BC01BC0047000041020108706F00038D11000819AE0008");

    private static int FindM4gPayload(ReadOnlySpan<byte> rom, bool append = false)
    {
        if (rom.Length is <= SerialRomCapacity / 2 or > SerialRomCapacity ||
            ReadPatchWord(rom, 0) != 0xEA00002E || !Matches(rom, 0xC0, SerialStartupArm) ||
            !Matches(rom, SerialArmEntries, SerialArmAccess) || ReadPatchWord(rom, SerialStartupPointer) != RomBase + M4gMainOffset + 1)
            return -1;

        // 原初始化、主循环的两个调度回调，以及 SRAM 串行包装一起决定写入的提交边界。
        if (!Matches(rom, M4gMainOffset, M4gMain) || ReadPatchWord(rom, M4gInitializePointer) != 0x0800098D ||
            ReadPatchWord(rom, M4gTickPointer) != 0x08000E6D || ReadPatchWord(rom, M4gUiPointer) != 0x08010AB5 ||
            !Matches(rom, 0x98C, M4gInit) || !Matches(rom, 0xE6C, M4gTick) || !Matches(rom, 0x10AB4, M4gUi) ||
            !Matches(rom, 0x12D8, M4gByteWrite) || !Matches(rom, 0x139C, M4gByteRead) || !Matches(rom, 0xADC8, M4gFormat))
            return -1;

        int size = M4gPayload.Value.Length;
        int payload = (rom.Length - size) & ~3;
        var padding = rom[payload..];
        if (!padding.ContainsAnyExcept((byte)0) || !padding.ContainsAnyExcept((byte)0xFF)) return payload;
        return append ? GbaFlashSavePatchService.FindAppendOffset(rom.Length, size) : -1;
    }

    private static void ApplyM4g(Span<byte> rom, int at)
    {
        var payload = M4gPayload.Value;
        payload.CopyTo(rom[at..]);
        uint address = RomBase + (uint)at;
        BinaryPrimitives.WriteUInt32LittleEndian(rom[M4gInitializePointer..], address + ReadPatchWord(payload, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(rom[M4gTickPointer..], address + ReadPatchWord(payload, 8));
        BinaryPrimitives.WriteUInt32LittleEndian(rom[M4gUiPointer..], address + ReadPatchWord(payload, 12));
        WritePatchWords(rom[SerialArmEntries..], [0xE59F3000, 0xE12FFF13, address + ReadPatchWord(payload, 16)]);
        WritePatchWords(rom[(SerialArmEntries + 12)..], [0xE59F3000, 0xE12FFF13, address + ReadPatchWord(payload, 20)]);
    }

    private static bool IsM4gApplied(ReadOnlySpan<byte> rom) =>
        rom.Length is > SerialRomCapacity / 2 and <= SerialRomCapacity && rom.IndexOf(M4gPayload.Value) >= 0;
}
