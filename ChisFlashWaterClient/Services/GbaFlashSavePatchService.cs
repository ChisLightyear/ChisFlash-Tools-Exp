using System.Buffers.Binary;
using System.Numerics;

namespace ChisFlashWaterClient.Services;

internal static class GbaFlashSavePatchService
{
    private const uint RomBase = 0x08000000;
    private const int DriverWindow = 0x400;
    private const int LargestThunk = 16;
    private const int LegacyContiguousPayloadSize = 568;
    private const int FixedDescriptorSize = 2 * sizeof(uint);
    private const int EarlyWriteDistance = 0x154;
    private const uint EarlyCapacity = 512;
    private const int SharedRomHalf = 0x1000000;
    private const int V125WriteDistance = 0xC4;
    private const uint SharedEepromAddress = 0x0DFFFF00;
    internal const string EepromFlashCode = "EEPROM_FLASH_PATCH";
    internal const string SramFlashCode = "SRAM_FLASH_PATCH";

    private static readonly byte[] LegacyContiguousPrefix = Convert.FromHexString(
        "434546313D0000005501000010B52024027813004B401B060ED52242F8D00378");
    private static readonly byte[] EarlyRead = Convert.FromHexString(
        "B0B5AAB06F467960391C0880381C01883F2903D9004899E0FF800000381C1430011C0E31F960381C08300021");
    private static readonly byte[] EarlyWrite = Convert.FromHexString(
        "80B5AAB06F467960391C0880381C01883F2903D90048BFE0FF800000381C1430011C9031F960381C0C300168");
    private static readonly byte[] ReadSignature = Convert.FromHexString("70B5A2B00D1C0004030C034800688088834205D3");
    private static readonly byte[] V125InitSmall = Convert.FromHexString("00B50004000C0022042807D101490248086011E0");
    private static readonly byte[] V125SmallDescriptor = Convert.FromHexString("000200004000000306000000");
    private static readonly byte[] DCardSramCopyLoop = Convert.FromHexString(
        "0226A0E10030D0E50040D0E5040053E1FBFFFF1A0030C1E5011081E2010080E2012052E2F6FFFF1A");
    private static readonly (byte[] Signature, int ConfigLoad)[] WriteSignatures =
    [
        (Convert.FromHexString("30B5A9B00D1C0004040C034800688088844205D3"), 10),
        (Convert.FromHexString("F0B5ACB00D1C0004010C1206170E034800688088814205D3"), 14),
        (Convert.FromHexString("F0B5474680B4ACB00E1C0004050C1206120E904603480068"), 20),
    ];
    private static readonly Lazy<byte[]> Payload = new(() =>
    {
        using var source = typeof(GbaFlashSavePatchService).Assembly.GetManifestResourceStream(
            "ChisFlashWaterClient.flash_eeprom_patch.bin")!;
        using var data = new MemoryStream();
        source.CopyTo(data);
        return data.ToArray();
    });

    public static bool CanApply(ReadOnlySpan<byte> rom) => GbaLegacyFlash1MPatchService.LocateDCard(rom) is not null ||
        (UsesDCardSramBootstrap(rom) ? GbaNativeFlashPatchService.CanApplyDCardFlash512(rom) || GbaSramFlashPatchService.CanApplyDCardSram(rom) :
         FindLayout(rom) is not null || GbaNativeFlashPatchService.CanApply(rom) || GbaSramFlashPatchService.CanApply(rom));

    public static bool CanPrepare(ReadOnlySpan<byte> rom) => GbaLegacyFlash1MPatchService.LocateDCard(rom) is not null ||
        (UsesDCardSramBootstrap(rom) ? GbaNativeFlashPatchService.CanApplyDCardFlash512(rom) || GbaSramFlashPatchService.CanApplyDCardSram(rom, append: true) :
         FindLayout(rom, append: true) is not null || GbaNativeFlashPatchService.CanPrepare(rom) ||
         GbaSramFlashPatchService.CanPrepare(rom));

    internal static byte[]? ExportEmbeddedDCardSave(ReadOnlySpan<byte> rom) =>
        GbaLegacyFlash1MPatchService.ExportDCardSave(rom) ?? GbaNativeFlashPatchService.ExportDCardFlash512Save(rom) ??
        GbaSramFlashPatchService.ExportDCardSramSave(rom);

    public static string? DetectAppliedCode(ReadOnlySpan<byte> rom)
    {
        if (GbaSramFlashPatchService.IsApplied(rom)) return SramFlashCode;
        var payload = Payload.Value.AsSpan();
        int tail = (rom.Length - payload.Length) & ~3;
        int fixedTail = tail - FixedDescriptorSize;
        int descriptor = fixedTail + payload.Length;
        int legacyTail = (rom.Length - LegacyContiguousPayloadSize) & ~3;
        if ((tail >= 0xC0 && rom[tail..].StartsWith(payload)) ||
            (HasSharedRomHeaders(rom) && rom[((SharedRomHalf - payload.Length) & ~3)..].StartsWith(payload)) ||
            (fixedTail >= 0xC0 && rom[fixedTail..].StartsWith(payload) &&
             BinaryPrimitives.ReadUInt32LittleEndian(rom[descriptor..]) == RomBase + (uint)descriptor + sizeof(uint) &&
             BinaryPrimitives.ReadUInt32LittleEndian(rom[(descriptor + sizeof(uint))..]) == EarlyCapacity) ||
            (legacyTail >= 0xC0 && rom[legacyTail..].StartsWith(LegacyContiguousPrefix)))
            return EepromFlashCode;
        return null;
    }

    public static bool TryApply(Span<byte> rom)
    {
        if (GbaLegacyFlash1MPatchService.LocateDCard(rom) is { } dcard)
        {
            GbaLegacyFlash1MPatchService.ApplyDCard(rom, dcard);
            return true;
        }
        return UsesDCardSramBootstrap(rom)
            ? GbaNativeFlashPatchService.TryApplyDCardFlash512(rom) || GbaSramFlashPatchService.TryApplyDCardSram(rom)
            : TryApplyKnownDriver(rom);
    }

    private static bool TryApplyKnownDriver(Span<byte> rom)
    {
        if (FindLayout(rom) is not { } layout)
            return GbaNativeFlashPatchService.TryApply(rom) || GbaSramFlashPatchService.TryApply(rom);
        Apply(rom, layout);
        return true;
    }

    public static bool TryPrepare(ref byte[] rom)
    {
        // 优先沿用已经能原位处理的驱动，只有确实缺少载荷位置时才追补尾部。
        if (TryApply(rom)) return true;
        if (UsesDCardSramBootstrap(rom)) return GbaSramFlashPatchService.TryPrepareDCardSram(ref rom);
        if (FindLayout(rom, append: true) is not { } layout)
            return GbaNativeFlashPatchService.TryPrepare(ref rom) || GbaSramFlashPatchService.TryPrepare(ref rom);
        if (layout.PayloadOffset >= rom.Length)
            ExpandForPayload(ref rom, layout.PayloadOffset, Payload.Value.Length + (layout.ConfigAddress == 0 ? FixedDescriptorSize : 0));
        Apply(rom, layout);
        return true;
    }

    private static bool UsesDCardSramBootstrap(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < 0xC0) return false;
        uint branch = BinaryPrimitives.ReadUInt32LittleEndian(rom);
        if ((branch & 0xFF000000) != 0xEA000000) return false;
        int entry = (int)(((branch & 0x00FFFFFF) << 2) + 8);
        if (entry < 0xC0 || entry >= rom.Length) return false;

        // 这类启动代码把 ROM 自带的 32/64 KiB 存档装入 SRAM，入口早于游戏中的 SDK 驱动。
        int last = Math.Min(entry + 0x40, rom.Length - 8 - DCardSramCopyLoop.Length);
        for (int at = entry; at <= last; at += 4)
        {
            uint address = BinaryPrimitives.ReadUInt32LittleEndian(rom[at..]);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(rom[(at + 4)..]);
            if (address == 0xE3A0140E && (count & 0xFFFFFF00) == 0xE3A02000 &&
                rom[(at + 8)..].StartsWith(DCardSramCopyLoop)) return true;
        }
        return false;
    }

    private static void Apply(Span<byte> rom, PatchLayout layout)
    {
        var payload = Payload.Value.AsSpan();
        payload.CopyTo(rom[layout.PayloadOffset..]);
        uint installedBase = RomBase + (uint)layout.PayloadOffset;
        uint configAddress = layout.ConfigAddress;
        if (configAddress == 0)
        {
            // 早期 SDK 的容量固定为 512 字节。把等价描述指针放在载荷后面，共用同一套读写函数。
            int descriptor = layout.PayloadOffset + payload.Length;
            configAddress = RomBase + (uint)descriptor;
            BinaryPrimitives.WriteUInt32LittleEndian(rom[descriptor..], configAddress + sizeof(uint));
            BinaryPrimitives.WriteUInt32LittleEndian(rom[(descriptor + sizeof(uint))..], EarlyCapacity);
        }
        WriteThunk(rom, layout.ReadEntry, configAddress,
            installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]));
        WriteThunk(rom, layout.WriteEntry, configAddress,
            installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]));
        if (layout.SecondDriver is { } second)
        {
            WriteThunk(rom, second.Read, second.ConfigAddress,
                installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]));
            WriteThunk(rom, second.Write, second.ConfigAddress,
                installedBase + BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]));
        }
    }

    private static PatchLayout? FindLayout(ReadOnlySpan<byte> rom, bool append = false)
    {
        if (rom.Length < 0xC0 || rom.Length > 0x2000000) return null;
        if (FindSharedEepromLayout(rom) is { } shared) return shared;
        int tail = FindEepromPayload(rom, Payload.Value.Length, append);
        int fixedTail = FindEepromPayload(rom, Payload.Value.Length + FixedDescriptorSize, append);
        if (tail < 0) return FindEarlyLayout(rom, fixedTail);

        PatchLayout? layout = null;
        ReadOnlySpan<byte> code = rom[..Math.Min(tail, rom.Length)];
        int start = 0xC0;
        while (start <= code.Length - ReadSignature.Length)
        {
            int match = code[start..].IndexOf(ReadSignature);
            if (match < 0) break;
            int read = start + match;
            start = read + ReadSignature.Length;
            if ((read & 1) != 0 || !TryReadConfigAddress(code, read + 10, out uint address)) continue;

            int end = Math.Min(code.Length, read + DriverWindow);
            foreach (var (signature, configLoad) in WriteSignatures)
            {
                for (int next = start; next <= end - signature.Length;)
                {
                    int relative = code[next..end].IndexOf(signature);
                    if (relative < 0) break;
                    int write = next + relative;
                    next = write + signature.Length;
                    if ((write & 1) != 0 || write > tail - LargestThunk ||
                        !TryReadConfigAddress(code, write + configLoad, out uint writeAddress) || writeAddress != address) continue;
                    // 一对读写入口必须引用同一个 SDK 描述指针。
                    if (layout.HasValue) return null;
                    layout = new PatchLayout(read, write, address, tail);
                }
            }
        }
        return layout ?? FindEarlyLayout(rom, fixedTail);
    }

    private static bool HasSharedRomHeaders(ReadOnlySpan<byte> rom) => rom.Length == 2 * SharedRomHalf &&
        rom.Slice(4, 0x9C).SequenceEqual(rom.Slice(SharedRomHalf + 4, 0x9C));

    private static PatchLayout? FindSharedEepromLayout(ReadOnlySpan<byte> rom)
    {
        if (!HasSharedRomHeaders(rom)) return null;
        int payloadOffset = FindEepromPayload(rom[..SharedRomHalf], Payload.Value.Length, append: false);
        if (payloadOffset < 0 || FindV125Driver(rom, 0, payloadOffset) is not { } first ||
            FindV125Driver(rom, SharedRomHalf, rom.Length) is not { } second) return null;

        // 两段代码对同一 512 字节 EEPROM 寻址，保留游戏传入的原块号，两套入口共用载荷。
        return new PatchLayout(first.Read, first.Write, first.ConfigAddress, payloadOffset, second);
    }

    private static EepromDriver? FindV125Driver(ReadOnlySpan<byte> rom, int start, int end)
    {
        EepromDriver? driver = null;
        var (writeSignature, configLoad) = WriteSignatures[1];
        for (int next = start + 0xC0; next <= end - V125WriteDistance - 0x130;)
        {
            int match = rom[next..end].IndexOf(ReadSignature);
            if (match < 0) break;
            int read = next + match;
            next = read + ReadSignature.Length;
            int write = read + V125WriteDistance;
            if ((read & 3) != 0 || read - 0xC8 < start + 0xC0 || write > end - 0x130 ||
                !rom[write..end].StartsWith(writeSignature) ||
                BinaryPrimitives.ReadUInt32LittleEndian(rom[(read + 0xAC)..]) != SharedEepromAddress ||
                BinaryPrimitives.ReadUInt32LittleEndian(rom[(write + 0xE8)..]) != SharedEepromAddress ||
                BinaryPrimitives.ReadUInt32LittleEndian(rom[(write + 0x12C)..]) != SharedEepromAddress ||
                !TryReadConfigAddress(rom, read + 10, out uint config) ||
                !TryReadConfigAddress(rom, write + configLoad, out uint writeConfig) || writeConfig != config ||
                !HasV125SmallInit(rom, start, end, read - 0xC8, config)) continue;
            if (driver.HasValue) return null;
            driver = new EepromDriver(read, write, config);
        }
        return driver;
    }

    private static bool HasV125SmallInit(ReadOnlySpan<byte> rom, int start, int end, int init, uint config)
    {
        if (!rom[init..].StartsWith(V125InitSmall) ||
            BinaryPrimitives.ReadUInt32LittleEndian(rom[(init + 20)..]) != config) return false;
        long descriptor = (long)BinaryPrimitives.ReadUInt32LittleEndian(rom[(init + 24)..]) - RomBase;
        return descriptor >= start + 12 && descriptor <= end - V125SmallDescriptor.Length &&
            rom[((int)descriptor - 12)..].StartsWith("EEPROM_V125\0"u8) &&
            rom[(int)descriptor..].StartsWith(V125SmallDescriptor);
    }

    private static int FindEepromPayload(ReadOnlySpan<byte> rom, int size, bool append)
    {
        int tail = (rom.Length - size) & ~3;
        if (tail >= 0xC0 && (!rom[tail..].ContainsAnyExcept((byte)0xFF) || !rom[tail..].ContainsAnyExcept((byte)0)))
            return tail;
        return append ? FindAppendOffset(rom.Length, size) : -1;
    }

    private static PatchLayout? FindEarlyLayout(ReadOnlySpan<byte> rom, int tail)
    {
        if (tail < 0xC0) return null;

        PatchLayout? layout = null;
        var code = rom[..Math.Min(tail, rom.Length)];
        for (int start = 0xC0; start <= code.Length - EarlyRead.Length;)
        {
            int found = code[start..].IndexOf(EarlyRead);
            if (found < 0) break;
            int read = start + found;
            start = read + EarlyRead.Length;
            int write = read + EarlyWriteDistance;
            if ((read & 3) != 0 || write > code.Length - EarlyWrite.Length ||
                !code[write..].StartsWith(EarlyWrite)) continue;
            if (layout.HasValue) return null;
            layout = new PatchLayout(read, write, 0, tail);
        }
        return layout;
    }

    private static bool TryReadConfigAddress(ReadOnlySpan<byte> rom, int instruction, out uint address)
    {
        ushort ldr = BinaryPrimitives.ReadUInt16LittleEndian(rom[instruction..]);
        int literal = ((instruction + 4) & ~3) + (ldr & 0xFF) * 4;
        address = literal <= rom.Length - sizeof(uint)
            ? BinaryPrimitives.ReadUInt32LittleEndian(rom[literal..])
            : 0;
        return (address & 3) == 0 &&
            (address is >= 0x02000000 and < 0x02040000 || address is >= 0x03000000 and < 0x03008000);
    }

    private static void WriteThunk(Span<byte> rom, int entry, uint config, uint target)
    {
        int literal = (entry + 9) & ~3;
        int firstPc = (entry + 4) & ~3;
        int secondPc = (entry + 6) & ~3;
        BinaryPrimitives.WriteUInt16LittleEndian(rom[entry..], (ushort)(0x4A00 | (literal - firstPc) / 4));
        BinaryPrimitives.WriteUInt16LittleEndian(rom[(entry + 2)..], (ushort)(0x4B00 | (literal + 4 - secondPc) / 4));
        BinaryPrimitives.WriteUInt16LittleEndian(rom[(entry + 4)..], 0x4718);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[literal..], config);
        BinaryPrimitives.WriteUInt32LittleEndian(rom[(literal + 4)..], target);
    }

    internal static int FindAlignedFlashPadding(ReadOnlySpan<byte> rom, int earliestOffset)
    {
        // 完整镜像的长 FF 填充按 NOR 边界辨认，载荷占用最后一个块的开头。
        const int block = 0x10000;
        for (int end = rom.Length & ~(block - 1); end > 4 * block && end - block >= earliestOffset; end -= block)
            if (!rom.Slice(end - 4 * block, 4 * block).ContainsAnyExcept((byte)0xFF))
                return end - block;
        return -1;
    }

    internal static int FindAppendOffset(int romLength, int payloadSize)
    {
        if (romLength < 0xC0 || romLength >= 0x2000000) return -1;
        int offset = (romLength + 3) & ~3;
        // 裁剪版只补回原逻辑容量内必需的字节，不改变 ROM 的地址镜像范围。
        return offset + payloadSize <= BitOperations.RoundUpToPowerOf2((uint)romLength) ? offset : -1;
    }

    internal static void ExpandForPayload(ref byte[] rom, int offset, int size)
    {
        int originalLength = rom.Length;
        Array.Resize(ref rom, offset + size);
        rom.AsSpan(originalLength).Fill(0xFF);
    }

    private readonly record struct EepromDriver(int Read, int Write, uint ConfigAddress);
    private readonly record struct PatchLayout(int ReadEntry, int WriteEntry, uint ConfigAddress, int PayloadOffset,
        EepromDriver? SecondDriver = null);
}
