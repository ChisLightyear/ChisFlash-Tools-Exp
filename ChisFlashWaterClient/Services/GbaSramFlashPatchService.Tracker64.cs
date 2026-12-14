using System.Buffers.Binary;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaSramFlashPatchService
{
    private const uint Tracker64RamBase = 0x02000000;
    private const uint Tracker64ScratchBase = 0x03000000;
    private const int Tracker64ImageCapacity = 0x40000;
    private const int Tracker64HeaderSize = 0xAC;
    private const int Tracker64VeneerSize = 32;
    private static readonly Lazy<byte[]> Tracker64Payload = new(() => LoadPayload("flash_sram_tracker64_patch"));

    private static readonly byte[] Tracker64BootCopy = Convert.FromHexString(
        "2E492F4808602F4840010AD2784640010CD340231B03DA01161C910000F040F8304740210903C80100F030F803200006" +
        "254900F02BF825482549091A00F026F82449254A254C00F02AF82549254A264C00F025F8254A2649531A02D0254A00F0" +
        "1FF82549254A264C00F019F8254A2649531A02D0254A00F013F800200021244B9E46244B18470047C046C04603228918" +
        "914303D0002204C00439FCD17047A31A03201B18834303D001C901C2043BFBD170470000");
    private static readonly byte[] Tracker64Write = Convert.FromHexString(
        "0118A0E121C8A0E10228A0E12138A0E122288CE0020053E1F0402DE94118A0E10060A0E10F0000AA40709FE503E0A0E1" +
        "0C50A0E10240A0E1012081E20228A0E1003097E50E0065E02218A0E100C0D6E70E3083E0040051E101E0A0E140C0C3E5" +
        "4218A0E1F3FFFFBAF040BDE81EFF2FE1");
    private static readonly byte[] Tracker64Read = Convert.FromHexString(
        "0118A0E121C8A0E10228A0E12138A0E122288CE0020053E1F0402DE94118A0E10060A0E10F0000AA40709FE503E0A0E1" +
        "0C50A0E10240A0E1003097E5012081E20228A0E10E3083E02218A0E140C0D3E50E0065E0040051E101E0A0E100C0C6E7" +
        "4218A0E1F3FFFFBAF040BDE81EFF2FE1");
    private static readonly byte[] Tracker64Header = Convert.FromHexString(
        "88009FE5002090E53530E0E30030C2E5001090E50130E0E30130C1E570209FE5003090E50010D2E568209FE50210C3E5" +
        "0010D2E5003090E55CC09FE50310C3E5001090E50220DCE50420C1E5B230DCE1001090E52334A0E10530C1E53C209FE5" +
        "003090E50010D2E534209FE50610C3E50010D2E5003090E50710C3E524309FE500C090E50020D3E50820CCE51EFF2FE1");
    private static readonly byte[] Tracker64Heap = Convert.FromHexString(
        "0DC0A0E100D82DE944209FE5003092E5000053E33C309F0500308205003092E5000083E00D0050E104B04CE20310A0E1" +
        "000082950300009A870000EB0C30A0E30010E0E3003080E50100A0E100681BE91EFF2FE1");

    private static Tracker64Layout? FindTracker64Layout(ReadOnlySpan<byte> rom, bool append = false)
    {
        if (rom.Length is <= Tracker64ImageCapacity / 2 or > Tracker64ImageCapacity ||
            ReadPatchWord(rom, 0) != 0xEA00002E || ReadPatchWord(rom, 0xC0) != 0xEA000006 ||
            !Matches(rom, 0x100, Tracker64BootCopy) || ReadPatchWord(rom, 0x1B8) != 0x03007F00) return null;

        int writer = rom.IndexOf(Tracker64Write);
        int reader = writer + 0x74;
        int header = reader + 0x74;
        if (writer < 0x214 || (writer & 3) != 0 || header > rom.Length - Tracker64HeaderSize ||
            !Matches(rom, reader, Tracker64Read) || !Matches(rom, header, Tracker64Header)) return null;

        // 块读写和档头引用同一个指针。启动将这个指针从 ROM 初值复制到 IWRAM。
        uint pointer = ReadPatchWord(rom, writer + 0x70);
        uint destination = ReadPatchWord(rom, 0x1D8);
        uint destinationEnd = ReadPatchWord(rom, 0x1DC);
        if (pointer != ReadPatchWord(rom, reader + 0x70) || pointer != ReadPatchWord(rom, header + 0x90) ||
            destination < Tracker64ScratchBase || destinationEnd > Tracker64ScratchBase + 0x6000 ||
            destinationEnd < destination || pointer < destination || pointer > destinationEnd - sizeof(uint)) return null;
        uint source = ReadPatchWord(rom, 0x1D4) - Tracker64RamBase;
        if (source >= (uint)rom.Length) return null;
        uint initialPointer = source + (pointer - destination);
        if (initialPointer > (uint)(rom.Length - sizeof(uint)) || ReadPatchWord(rom, (int)initialPointer) != 0x0E000000)
            return null;

        int heapCode = rom.IndexOf(Tracker64Heap);
        int heapLiteral = heapCode + 0x58;
        if (heapCode <= header || (heapCode & 3) != 0 || heapLiteral > rom.Length - sizeof(uint)) return null;
        uint heapStart = ReadPatchWord(rom, heapLiteral) - Tracker64RamBase;
        if (heapStart > (uint)rom.Length || (heapStart & 7) != 0 || heapStart <= (uint)heapLiteral) return null;

        int payload = (int)heapStart;
        int length = (Tracker64Payload.Value.Length + Tracker64VeneerSize + Tracker64HeaderSize + 7) & ~7;
        if (payload + length > Tracker64ImageCapacity) return null;
        if (payload == rom.Length)
            return append ? new(writer, header, heapLiteral, payload, length) : null;
        if (payload + length > rom.Length) return null;
        var padding = rom.Slice(payload, length);
        return !padding.ContainsAnyExcept((byte)0) || !padding.ContainsAnyExcept((byte)0xFF)
            ? new(writer, header, heapLiteral, payload, length) : null;
    }

    private static void ApplyTracker64(Span<byte> rom, Tracker64Layout layout)
    {
        byte[] payload = Tracker64Payload.Value;
        payload.CopyTo(rom[layout.Payload..]);
        int blockStub = layout.Payload + payload.Length;
        int headerStub = blockStub + 12;
        int headerCopy = headerStub + 20;
        uint baseAddress = Tracker64RamBase + (uint)layout.Payload;
        // 启动按原流程搬运整段程序。跳板和载荷用同一 EWRAM 地址，堆从载荷末尾开始。
        WritePatchWords(rom[blockStub..], [0xE59F3000, 0xE12FFF13, baseAddress + ReadPatchWord(payload, 4)]);
        WritePatchWords(rom[headerStub..], [0xE59F0004, 0xE59F3004, 0xE12FFF13,
            Tracker64RamBase + (uint)headerCopy, baseAddress + ReadPatchWord(payload, 8)]);
        rom.Slice(layout.Header, Tracker64HeaderSize).CopyTo(rom[headerCopy..]);
        // 原档头例程改收栈上缓冲区的指针，其余指令及相对常量完整保留。
        BinaryPrimitives.WriteUInt32LittleEndian(rom[headerCopy..], 0xE1A00000);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[layout.Writer..], Tracker64Branch(layout.Writer, blockStub));
        BinaryPrimitives.WriteUInt32LittleEndian(rom[layout.Header..], Tracker64Branch(layout.Header, headerStub));
        BinaryPrimitives.WriteUInt32LittleEndian(rom[layout.Heap..], baseAddress + (uint)layout.Length);
    }

    private static bool IsTracker64Applied(ReadOnlySpan<byte> rom) =>
        rom.Length is > Tracker64ImageCapacity / 2 and <= Tracker64ImageCapacity && rom.IndexOf(Tracker64Payload.Value) >= 0;

    private static uint Tracker64Branch(int site, int target) => 0xEA000000u | ((uint)((target - site - 8) >> 2) & 0xFFFFFF);

    private static uint ReadPatchWord(ReadOnlySpan<byte> rom, int at) => BinaryPrimitives.ReadUInt32LittleEndian(rom[at..]);

    private static void WritePatchWords(Span<byte> bytes, ReadOnlySpan<uint> words)
    {
        for (int index = 0; index < words.Length; index++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[(index * sizeof(uint))..], words[index]);
    }

    private readonly record struct Tracker64Layout(int Writer, int Header, int Heap, int Payload, int Length);
}
