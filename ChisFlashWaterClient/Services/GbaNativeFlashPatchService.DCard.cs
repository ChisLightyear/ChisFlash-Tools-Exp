using System.Buffers.Binary;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaNativeFlashPatchService
{
    private const int DCardFlash512ArchiveSize = 0x10000;
    private const int DCardTacticsSdkEnd = 0x9A0;
    private static readonly byte[] DCardTacticsTrampoline = Convert.FromHexString("F0BC0249084702BC08470000");
    private static readonly byte[] DCardTacticsSaveReturnLead = Convert.FromHexString("0DB038BC9846A146AA46");
    private static readonly byte[] DCardTacticsOriginalReturn = Convert.FromHexString("F0BC02BC08470000");
    private static readonly (int Offset, ushort Old, ushort Original)[] DCardTacticsSdkEdits =
    [
        (-0x1C, 0x46C0, 0x7019), (-0x16, 0x46C0, 0x7011), (-0x12, 0x46C0, 0x7019),
        (-0xC, 0x46C0, 0x7008), (0xC, 0x1C6D, 0x3501), (0x12, 0x46C0, 0x7010),
        (0x18, 0x46C0, 0x7008), (0x1C, 0x46C0, 0x7010), (0x36, 0x1E40, 0x3801),
        (0x42, 0x46C0, 0xF000), (0x44, 0x20D4, 0xFCA9), (0x4E, 0x46C0, 0xF000),
        (0x50, 0x20BF, 0xFCA3), (0x5C, 0x46C0, 0x7008), (0x62, 0x46C0, 0x7010),
        (0x66, 0x46C0, 0x7008), (0x68, 0x46C0, 0x7008), (0x86, 0x1E40, 0x3801),
        (0xA8, 0x1E40, 0x3801), (0x152, 0x1C92, 0x3202), (0x1B4, 0x1C80, 0x3002),
        (0x1BA, 0x1E80, 0x3802), (0x21C, 0x1C9B, 0x3302), (0x21E, 0x1C92, 0x3202),
        (0x242, 0x1C64, 0x3401), (0x244, 0x1C49, 0x3101), (0x246, 0x1E5B, 0x3B01),
        (0x2B8, 0x1C9B, 0x3302), (0x2BA, 0x1C92, 0x3202), (0x2C8, 0x1C5B, 0x3301),
        (0x304, 0x1C6D, 0x3501), (0x306, 0x1C5B, 0x3301), (0x310, 0x1E64, 0x3C01),
        (0x380, 0x1C9B, 0x3302), (0x382, 0x1C92, 0x3202), (0x390, 0x1C5B, 0x3301),
        (0x418, 0x1C9B, 0x3302), (0x41A, 0x1C92, 0x3202), (0x428, 0x1C5B, 0x3301),
        (0x508, 0x1D12, 0x3204), (0x5AA, 0x46C0, 0x7008), (0x610, 0x4B14, 0x24AA),
        (0x612, 0x46C0, 0x700C), (0x614, 0x21E0, 0x4B13), (0x616, 0x0509, 0x2255),
        (0x618, 0x20FF, 0x701A), (0x61A, 0x2201, 0x2080), (0x61C, 0x0412, 0x7008),
        (0x61E, 0x7008, 0x700C), (0x620, 0x1C49, 0x701A), (0x622, 0x1E52, 0x2010),
        (0x624, 0xD1FB, 0x7008), (0x69E, 0x4B13, 0x25AA), (0x6A0, 0x1C21, 0x700D),
        (0x6A2, 0x0B09, 0x4B12), (0x6A4, 0x0309, 0x2255), (0x6A6, 0x20FF, 0x701A),
        (0x6A8, 0x2210, 0x2080), (0x6AA, 0x0212, 0x7008), (0x6AC, 0x7008, 0x700D),
        (0x6AE, 0x1C49, 0x701A), (0x6B0, 0x1E52, 0x2030), (0x6B2, 0xD1FB, 0x7020),
        (0x70E, 0x46C0, 0x7022), (0x714, 0x46C0, 0x701A), (0x718, 0x46C0, 0x7022),
    ];

    internal static bool CanApplyDCardFlash512(ReadOnlySpan<byte> rom) => LocateDCardFlash512(rom, converted: false) is not null;

    internal static bool TryApplyDCardFlash512(Span<byte> rom)
    {
        if (LocateDCardFlash512(rom, converted: false) is not { } patch) return false;
        BinaryPrimitives.WriteUInt32LittleEndian(rom[(patch.Boot + 0x14)..], 0xEA00000A);
        DCardTacticsOriginalReturn.CopyTo(rom[patch.SaveReturn..]);
        RestoreDCardTacticsSdk(rom[(patch.Identify - InlineSdkLead)..]);
        ApplyInline(rom, patch.Identify, patch.Identify + InlineErase);
        return true;
    }

    internal static byte[]? ExportDCardFlash512Save(ReadOnlySpan<byte> rom)
    {
        if ((LocateDCardFlash512(rom, converted: true) ?? LocateDCardFlash512(rom, converted: false)) is not { } patch) return null;
        byte[] output = new byte[2 * DCardFlash512ArchiveSize];
        output.AsSpan(DCardFlash512ArchiveSize).Fill(0xFF);
        rom.Slice(patch.Embedded, DCardFlash512ArchiveSize).CopyTo(output);
        return output;
    }

    private static DCardFlash512Patch? LocateDCardFlash512(ReadOnlySpan<byte> rom, bool converted)
    {
        if (GbaLegacyFlash1MPatchService.LocateEmbeddedDCardBoot(rom, DCardFlash512ArchiveSize, converted) is not { } boot ||
            boot.Continuation != RomBase + 0xC0 ||
            !rom[(boot.Entry + 0x54)..].StartsWith(DCardTacticsTrampoline) ||
            Word(rom, boot.Entry + 0x60) != RomBase + (uint)boot.Entry + 0x64) return null;

        DCardFlash512Patch? patch = null;
        for (int start = 0xC0; start <= boot.Entry - 8;)
        {
            int relative = rom[start..boot.Entry].IndexOf(DCardTacticsSaveReturnLead);
            if (relative < 0) break;
            int saveReturn = start + relative + DCardTacticsSaveReturnLead.Length;
            start = saveReturn;
            if ((saveReturn & 3) != 0 || saveReturn < 0x17C || saveReturn > boot.Entry - 8 ||
                !MatchesDCardTacticsReturn(rom, saveReturn, boot.Entry, converted)) continue;

            int identify = GbaLegacyFlash1MPatchService.DecodeDCardThumbCall(rom, saveReturn - 0x9A) - 0x320;
            if (identify < 0xE4 || identify > boot.Entry - DCardTacticsSdkEnd || (identify & 3) != 0 ||
                GbaLegacyFlash1MPatchService.DecodeDCardThumbCall(rom, saveReturn - 0xBC) != identify + 0x98C ||
                GbaLegacyFlash1MPatchService.DecodeDCardThumbCall(rom, saveReturn - 0x3A) != identify + 0x988 ||
                Word(rom, identify + 0x988) != 0x46C04708 || Word(rom, identify + 0x98C) != 0x46C04710) continue;
            if (converted ? !MatchesDCardTacticsApplied(rom, identify) : !MatchesDCardTacticsSdk(rom, identify)) continue;

            if (patch.HasValue) return null;
            patch = new(boot.Entry, boot.Embedded, saveReturn, identify);
        }

        return patch;
    }

    private static bool MatchesDCardTacticsReturn(ReadOnlySpan<byte> rom, int saveReturn, int boot, bool converted) =>
        converted ? rom[saveReturn..].StartsWith(DCardTacticsOriginalReturn) :
        Word(rom, saveReturn) == 0x47084900 && Word(rom, saveReturn + 4) == RomBase + (uint)boot + 0x55;

    private static bool MatchesDCardTacticsSdk(ReadOnlySpan<byte> rom, int identify)
    {
        foreach (var (offset, old, _) in DCardTacticsSdkEdits)
            if (Half(rom, identify + offset) != old) return false;

        // 用恢复后的片段检查原设备表和回调关系，实际 ROM 此时仍保留旧驱动。
        Span<byte> sdk = stackalloc byte[InlineSdkLead + DCardTacticsSdkEnd];
        rom.Slice(identify - InlineSdkLead, sdk.Length).CopyTo(sdk);
        RestoreDCardTacticsSdk(sdk);
        return NormalizeAlternateInlineVeneers(rom, identify, sdk[InlineSdkLead..]) && MatchesInlineDriver(rom, identify, sdk);
    }

    private static bool MatchesDCardTacticsApplied(ReadOnlySpan<byte> rom, int identify)
    {
        ReadOnlySpan<byte> payload = Inline512Payload.Value;
        return rom[identify..].StartsWith(payload.Slice((int)Word(payload, 4), (int)Word(payload, 16))) &&
            rom[(identify + InlineErase)..].StartsWith(payload.Slice((int)Word(payload, 8), (int)Word(payload, 20)));
    }

    private static void RestoreDCardTacticsSdk(Span<byte> withLead)
    {
        foreach (var (offset, _, original) in DCardTacticsSdkEdits)
            BinaryPrimitives.WriteUInt16LittleEndian(withLead[(InlineSdkLead + offset)..], original);
    }

    private readonly record struct DCardFlash512Patch(int Boot, int Embedded, int SaveReturn, int Identify);
}

