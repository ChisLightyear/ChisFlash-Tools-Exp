using System.Buffers.Binary;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaSramFlashPatchService
{
    private const int SerialRomCapacity = 0x100000;
    private const int SerialArmEntries = 0x300;
    private const int SerialStartupPointer = 0x108;
    private const uint SerialShadowAddress = 0x02038000;

    private static readonly byte[] SerialStartupArm = Convert.FromHexString(
        "1200A0E300F029E128D09FE51F00A0E300F029E118D09FE524109FE508004FE2000081E51C109FE50FE0A0E111FF" +
        "2FE1F2FFFFEA007F0003A07F000308009FE510FF2FE1FC7F0003");
    private static readonly byte[] SerialArmAccess = Convert.FromHexString(
        "0E34A0E30010C3E71EFF2FE10E34A0E30000D3E71EFF2FE10000A0E10000A0E1");
    private static readonly byte[] SerialStartupThumb = Convert.FromHexString(
        "F0B557464646C0B41148124E84B080460E4A114B40461A80FCF716FC0F48FCF757FF301CFDF78EFC0D4B0E4800F0" +
        "00FA0D48");
    private static readonly byte[] SerialStartupContinuation = Convert.FromHexString(
        "F7F7D5FBFAF7AFFB0B4A0B4B301C1A60FDF77DFC13E014400000F4130003D8540003");
    private static readonly byte[] SerialStartupReferences = Convert.FromHexString("A454000349BB0008E4540003CC540003F80900035C660003");
    private static readonly byte[] SerialInitialize = Convert.FromHexString(
        "F0B5164B1B7882B003810021144B051C03F062F8134F00246E46281C03F064F830550134042CF8DD33784D2B09D0" +
        "FFF70BFF281C0C4B03F04FF802B0F0BC01BC00477378302BF2D1B378452BEFD1F3784B2BECD13379312BE9D1EAE7");
    private static readonly byte[] SerialInitializeReferences = Convert.FromHexString("C56100088162000815650008");
    private static readonly byte[] SerialInitialSaveTail = Convert.FromHexString(
        "281C002103F087F8281C002103F083F8281C002103F07FF8013F281C002103F07AF8002F9CDAF0BC01BC00470000" +
        "CC540003C561000801620008");
    private static readonly byte[] SerialClear = Convert.FromHexString(
        "70B50021051C074CFFF7F4FF064E281C0021013C03F02AF8002CF8DA70BC01BC00470000FF7F00000162000870470000");
    private static readonly byte[] SerialWriteByte = Convert.FromHexString("00B543688288013309064360090E101C024B03F00DF801BC0047000000030008");
    private static readonly byte[] SerialReadByte = Convert.FromHexString("00B54368828801334360101C034B02F0CFFF0006000E02BC084700000C030008");
    private static readonly byte[] SerialRegularSaveHead = Convert.FromHexString("F0B557464646C0B4061C0021FFF754FF");
    private static readonly byte[] SerialRegularSaveTail = Convert.FromHexString(
        "FFF799FE1435217D301CFFF794FE6978301CFFF790FEA978301CFFF78CFE0137E978301CFFF787FE0F2F8EDD18BC" +
        "9846A246F0BC01BC004700000408000300000002D02F000078080003");
    private static readonly byte[] SerialLoadProject = Convert.FromHexString(
        "F0B557464646C0B481B0071C0021FFF74FFE1021381CFFF74BFE381C774CFFF7A5FE2070381CFFF7A1FE6070");
    private static readonly Lazy<byte[]> SerialShadowPayload = new(() => LoadPayload("flash_sram_serial_patch"));

    private static SerialShadowLayout? FindSerialShadowLayout(ReadOnlySpan<byte> rom, bool append = false)
    {
        // 影子 SRAM 使用 EWRAM 顶端 32 KiB。只匹配已确认该区没有工作区写入的启动及串行布局。
        if (rom.Length is <= SerialRomCapacity / 2 or > SerialRomCapacity ||
            BinaryPrimitives.ReadUInt32LittleEndian(rom) != 0xEA00002E ||
            !Matches(rom, 0xC0, SerialStartupArm) || !Matches(rom, SerialArmEntries, SerialArmAccess)) return null;

        int main = ToSerialRomOffset(BinaryPrimitives.ReadUInt32LittleEndian(rom[SerialStartupPointer..]));
        if (!Matches(rom, main, SerialStartupThumb) || !Matches(rom, main + 0x36, SerialStartupContinuation) ||
            !Matches(rom, main + 0x5C, SerialStartupReferences) || !MatchesSerialWaitcnt(rom, main + 0x58)) return null;

        int bootCall = main + SerialStartupThumb.Length;
        int init = DecodeThumbCall(rom, bootCall);
        if (!Matches(rom, init, SerialInitialize) || !Matches(rom, init + 0x60, SerialInitializeReferences) ||
            !MatchesSerialWaitcnt(rom, init + 0x5C) || !Matches(rom, init - 0x3A, SerialInitialSaveTail) ||
            !Matches(rom, init + 0x78, SerialClear) || !Matches(rom, init + 0xA8, SerialWriteByte) ||
            !Matches(rom, init + 0x128, SerialReadByte) || !Matches(rom, init + 0x1B4, SerialRegularSaveHead) ||
            !Matches(rom, init + 0x372, SerialRegularSaveTail) || !Matches(rom, init + 0x3BC, SerialLoadProject)) return null;

        int size = SerialShadowPayload.Value.Length;
        int tail = (rom.Length - size) & ~3;
        var padding = rom[tail..];
        if (padding.ContainsAnyExcept((byte)0xFF) && padding.ContainsAnyExcept((byte)0))
            tail = append ? GbaFlashSavePatchService.FindAppendOffset(rom.Length, size) : -1;
        return tail < 0 ? null : new(bootCall, init, tail);
    }

    private static void ApplySerialShadow(Span<byte> rom, SerialShadowLayout layout)
    {
        SerialShadowPayload.Value.CopyTo(rom[layout.Payload..]);
        var installed = rom[layout.Payload..];
        int relocation = (int)BinaryPrimitives.ReadUInt32LittleEndian(installed[16..]);
        BinaryPrimitives.WriteUInt32LittleEndian(installed[relocation..], RomBase + (uint)layout.Initialize + 1);

        // 原 ARM 字节接口改用影子。项目正常保存和清空在原序列化完成后提交到 FLASH。
        BinaryPrimitives.WriteUInt32LittleEndian(rom[SerialArmEntries..], 0xE59F3010);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[(SerialArmEntries + 0xC)..], 0xE59F3004);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[(SerialArmEntries + 0x18)..], SerialShadowAddress);
        WriteSerialCall(rom, layout.BootCall, layout.Payload + (int)BinaryPrimitives.ReadUInt32LittleEndian(installed[4..]));
        int save = layout.Payload + (int)BinaryPrimitives.ReadUInt32LittleEndian(installed[8..]);
        WriteSerialCall(rom, layout.Initialize - 0x14, save);
        WriteSerialCall(rom, layout.Initialize + 0x3A4, save);
        WriteSerialCall(rom, layout.Initialize + 0x94, layout.Payload + (int)BinaryPrimitives.ReadUInt32LittleEndian(installed[12..]));
    }

    private static bool IsSerialShadowApplied(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < SerialArmEntries + 0x20 || rom.Length > SerialRomCapacity ||
            BinaryPrimitives.ReadUInt32LittleEndian(rom[(SerialArmEntries + 0x18)..]) != SerialShadowAddress) return false;
        var payload = SerialShadowPayload.Value.AsSpan();
        int relocation = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload[16..]);
        int position = rom.IndexOf(payload[..relocation]);
        if (position < 0 || position > rom.Length - payload.Length) return false;
        var installed = rom[position..];
        return installed[(relocation + sizeof(uint))..].StartsWith(payload[(relocation + sizeof(uint))..]) &&
            Matches(rom, ToSerialRomOffset(BinaryPrimitives.ReadUInt32LittleEndian(installed[relocation..])), SerialInitialize);
    }

    private static int ToSerialRomOffset(uint pointer) =>
        pointer >= RomBase + 0xC1 && pointer < RomBase + SerialRomCapacity && (pointer & 1) != 0
            ? (int)(pointer - RomBase - 1) : -1;

    private static bool MatchesSerialWaitcnt(ReadOnlySpan<byte> rom, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(rom[offset..]) is 0 or 0x04000204;

    private static void WriteSerialCall(Span<byte> rom, int offset, int target)
    {
        int delta = (target & ~1) - (offset + 4);
        BinaryPrimitives.WriteUInt16LittleEndian(rom[offset..], (ushort)(0xF000 | ((delta >> 12) & 0x07FF)));
        BinaryPrimitives.WriteUInt16LittleEndian(rom[(offset + 2)..], (ushort)(0xF800 | ((delta >> 1) & 0x07FF)));
    }

    private readonly record struct SerialShadowLayout(int BootCall, int Initialize, int Payload);
}
