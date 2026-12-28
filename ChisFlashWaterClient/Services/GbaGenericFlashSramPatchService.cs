using System.Buffers.Binary;
using System.Text;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient.Services;

/// <summary>
/// 泛用 FLASH → SRAM 结构化与 JEDEC 语义流识别/原地改写引擎。
/// - Layer 1：识别现代 GCC / 反编译改版的 t_flash_setup_info_v1/v2 设备表，原地替换擦写驱动并配合语义流改写内联换页/识别。
/// - Layer 2：扫描成对 0x0E005555 / 0x0E002AAA 常量池，通过轻量 Thumb 符号执行识别 JEDEC 事务（Reset/ReadId/ProgramByte/SwitchBank/SectorErase）并原地改写为 128 KiB 分页 SRAM（0x09000000 切页）。
/// </summary>
internal static partial class GbaGenericFlashSramPatchService
{
    private const uint RomBase = 0x08000000;
    private const uint FlashBase = 0x0E000000;
    private const uint SramBankReg = 0x09000000;
    private const uint CmdAddr1 = 0x0E005555;
    private const uint CmdAddr2 = 0x0E002AAA;
    private const ushort ThumbNop = 0x46C0;
    private const ushort ThumbBxLr = 0x4770;
    private const int LiteralBackoffBytes = 1024;
    private const int TablePoolSearchWindow = 0x200;
    private const int DriverNeighborhood = 0x4000;

    // 经 arm-none-eabi-as -mcpu=arm7tdmi -mthumb 汇编并核验的原地替换 Thumb-16 例程。
    private static readonly byte[] StubIdentify128K = Convert.FromHexString("09200002C2307047");
    private static readonly byte[] StubIdentify64K = Convert.FromHexString("1C200002C2307047");
    private static readonly byte[] StubSwitchBank128K = Convert.FromHexString("9021090508707047");
    private static readonly byte[] StubEraseChip128K = Convert.FromHexString(
        "10B49024240500232370E021090501221204FF2008700131013AFBD10133022BF2D10020207010BC7047");
    private static readonly byte[] StubEraseChip64K = Convert.FromHexString(
        "E021090501221204FF2008700131013AFBD100207047");
    private static readonly byte[] StubEraseSector128K = Convert.FromHexString(
        "90231B05010919700007000CE0210905091810221202FF2008700131013AFBD1002018707047");
    private static readonly byte[] StubEraseSector64K4K = Convert.FromHexString(
        "0007000CE0210905091810221202FF2008700131013AFBD100207047");
    private static readonly byte[] StubEraseSector64K128 = Convert.FromHexString(
        "C005000CE021090509188022FF2008700131013AFBD100207047");
    private static readonly byte[] StubProgramSector128K = Convert.FromHexString(
        "10B490242405020922700007000CE0221205121810231B020878107001310132013BF9D10020207010BC7047");
    private static readonly byte[] StubProgramSector64K4K = Convert.FromHexString(
        "0007000CE0221205121810231B020878107001310132013BF9D100207047");
    private static readonly byte[] StubProgramSector64K128 = Convert.FromHexString(
        "C005000CE0221205121880230878107001310132013BF9D100207047");
    private static readonly byte[] StubProgramByte128K = Convert.FromHexString(
        "10B490242405030923700007000CE0231B051B185A540020207010BC7047");
    private static readonly byte[] StubProgramByte64K4K = Convert.FromHexString(
        "0007000CE0231B051B185A5400207047");
    private static readonly byte[] StubProgramByte64K128 = Convert.FromHexString(
        "C005000CE0231B051B185A5400207047");

    private static ReadOnlySpan<byte> CmdAddr1Bytes => [0x55, 0x55, 0x00, 0x0E];
    private static ReadOnlySpan<byte> CmdAddr2Bytes => [0xAA, 0x2A, 0x00, 0x0E];
    private static ReadOnlySpan<byte> SramBankRegBytes => [0x00, 0x00, 0x00, 0x09];

    public static string? DetectPatchTarget(ReadOnlySpan<byte> rom)
    {
        var plan = TryBuildPlan(rom);
        return plan?.Identifier;
    }

    public static string? DetectAppliedPatchTarget(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < 0x100) return null;

        // Layer 1 反向识别：存在合法设备表且目标函数入口已经是我们写入的 SRAM stub。
        var tables = FindFlashSetupTables(rom);
        if (tables.Count > 0)
        {
            var group = ClassifyTableGroup(tables);
            if (group is not null && IsTableGroupPatched(rom, group))
                return ResolveIdentifier(rom, group.Is128K);
        }

        // Layer 2 反向识别：含 FLASH 标签、未匹配待补丁，且出现本引擎写入的 20 B 4 KiB 0xFF 填充核心循环 + 0x09000000 切页特征。
        string? tag = FindFlashTag(rom);
        if (tag is not null && DetectPatchTarget(rom) is null && HasAppliedLayer2Signature(rom))
            return tag;

        return null;
    }

    public static SramPatchResult TryApply(byte[] romData)
    {
        ArgumentNullException.ThrowIfNull(romData);
        var plan = TryBuildPlan(romData);
        if (plan is null)
            return new SramPatchResult(romData, false, null);

        byte[] patched = (byte[])romData.Clone();
        foreach (var edit in plan.Edits)
        {
            edit.Data.CopyTo(patched, edit.Offset);
        }
        return new SramPatchResult(patched, true, plan.Identifier);
    }

    private static PatchPlan? TryBuildPlan(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < 0x100 || rom.Length > 0x02000000) return null;
        var tablePlan = TryPlanTableDriver(rom, out bool tableAlreadyPatched);
        if (tablePlan is not null) return tablePlan;
        if (tableAlreadyPatched) return null;
        return TryPlanJedecFlowDriver(rom);
    }

    #region Layer 1: t_flash_setup_info_v1 / v2 结构化驱动

    private sealed record FlashSetupEntry(
        int Offset,
        bool IsV2,
        int ProgramByte,
        int ProgramSector,
        int EraseChip,
        int EraseSector,
        int WaitFlashWrite,
        uint FlashSize,
        uint SectorSize,
        ushort DeviceId);

    private sealed record TableGroup(
        bool Is128K,
        bool Is128ByteSector,
        ushort PreferredDeviceId,
        HashSet<int> ProgramByteEntries,
        HashSet<int> ProgramSectorEntries,
        HashSet<int> EraseChipEntries,
        HashSet<int> EraseSectorEntries,
        HashSet<int> AllEntries);

    private static PatchPlan? TryPlanTableDriver(ReadOnlySpan<byte> rom, out bool alreadyPatched)
    {
        alreadyPatched = false;
        var tables = FindFlashSetupTables(rom);
        if (tables.Count == 0) return null;

        var group = ClassifyTableGroup(tables);
        if (group is null) return null;

        // 已打补丁的设备表直接拒绝，避免重复改写或落入 Layer 2 误扫残余常量池。
        if (IsTableGroupPatched(rom, group))
        {
            alreadyPatched = true;
            return null;
        }

        // 原生性守卫：至少有 2 个表目标函数在其自身指令流里通过 LDR PC 真正引用成对 0x0E005555 / 0x0E002AAA，
        // 且不包含 EZ4/GBATA 等旧补丁特征（避免仅因常量池残留而误改已打补丁 ROM）。
        if (!HasNativeTableCmdUsage(rom, group)) return null;

        // 排除已经被旧补丁改成立即返回 0 的 EraseChip 函数。
        foreach (int entry in group.EraseChipEntries)
        {
            if (IsTrivialReturnZero(rom, entry)) return null;
        }

        // 收集所有已知函数入口边界，用于计算安全可覆写空间。
        var sortedEntries = group.AllEntries.OrderBy(x => x).ToList();
        var edits = new List<ByteEdit>();
        var replacedRanges = new List<(int Start, int End)>();

        // 决定每个表目标函数的替换 stub（若遇短 wrapper 仅 BL 至唯一实现，则跟随 BL）。
        var resolvedTargets = new HashSet<int>();
        static bool TryReplaceRole(
            ReadOnlySpan<byte> data,
            HashSet<int> entries,
            byte[] stub,
            List<int> allSortedEntries,
            HashSet<int> resolved,
            List<ByteEdit> outEdits,
            List<(int Start, int End)> outReplacedRanges)
        {
            foreach (int rawEntry in entries)
            {
                int target = rawEntry;
                int avail = MeasureAvailableSpace(data, target, allSortedEntries, stub.Length);
                if (avail < stub.Length)
                {
                    int? wrapped = TryFollowSimpleBlWrapper(data, target);
                    if (wrapped is null) return false;
                    target = wrapped.Value;
                    avail = MeasureAvailableSpace(data, target, allSortedEntries, stub.Length);
                    if (avail < stub.Length) return false;
                }
                if (resolved.Add(target))
                {
                    outEdits.Add(new ByteEdit(target, stub));
                    outReplacedRanges.Add((target, target + stub.Length));
                }
            }
            return true;
        }

        byte[] eraseChipStub = group.Is128K ? StubEraseChip128K : StubEraseChip64K;
        byte[] eraseSectorStub = group.Is128K ? StubEraseSector128K :
            (group.Is128ByteSector ? StubEraseSector64K128 : StubEraseSector64K4K);
        byte[] programSectorStub = group.Is128K ? StubProgramSector128K :
            (group.Is128ByteSector ? StubProgramSector64K128 : StubProgramSector64K4K);
        byte[] programByteStub = group.Is128K ? StubProgramByte128K :
            (group.Is128ByteSector ? StubProgramByte64K128 : StubProgramByte64K4K);

        if (!TryReplaceRole(rom, group.EraseChipEntries, eraseChipStub, sortedEntries, resolvedTargets, edits, replacedRanges)) return null;
        if (!TryReplaceRole(rom, group.EraseSectorEntries, eraseSectorStub, sortedEntries, resolvedTargets, edits, replacedRanges)) return null;
        if (!TryReplaceRole(rom, group.ProgramSectorEntries, programSectorStub, sortedEntries, resolvedTargets, edits, replacedRanges)) return null;
        if (!TryReplaceRole(rom, group.ProgramByteEntries, programByteStub, sortedEntries, resolvedTargets, edits, replacedRanges)) return null;

        // 定位驱动邻域内的全部成对 0x0E005555 / 0x0E002AAA 常量池，对未被整函数替换的函数执行 Layer 2 语义流改写。
        int minEntry = sortedEntries[0];
        int maxEntry = sortedEntries[^1];
        int scanStart = Math.Max(0xC0, minEntry - DriverNeighborhood);
        int scanEnd = Math.Min(rom.Length, maxEntry + DriverNeighborhood);
        var pools = FindPairedCmdPools(rom, scanStart, scanEnd);

        // 也记录哪些函数范围本身已被整个表函数覆盖（覆盖范围扩展到整个被替换的函数体）。
        var coveredRanges = new List<(int Start, int End)>();
        foreach (var target in resolvedTargets)
        {
            int fnEnd = FindFunctionEnd(rom, target, sortedEntries);
            coveredRanges.Add((target, fnEnd));
        }

        if (pools.Count > 0)
        {
            var flowEdits = PlanJedecEditsForPools(
                rom, pools, group.Is128K, group.PreferredDeviceId, coveredRanges,
                allowStandaloneSwitchBankStub: group.Is128K,
                requireAllPoolsHandled: false,
                requireWriteOps: false,
                out bool allSwitchesOk,
                out bool allReadIdsOk);
            if (!allReadIdsOk) return null;
            if (group.Is128K && !allSwitchesOk) return null;
            if (flowEdits is not null)
                edits.AddRange(flowEdits);
        }

        // 检查合并后编辑无冲突。
        var merged = MergeAndValidateEdits(rom, edits);
        if (merged is null) return null;

        string id = ResolveIdentifier(rom, group.Is128K);
        return new PatchPlan(id, merged);
    }

    private static List<FlashSetupEntry> FindFlashSetupTables(ReadOnlySpan<byte> rom)
    {
        var results = new List<FlashSetupEntry>();
        int romLen = rom.Length;
        for (int off = 0xC0; off <= romLen - 44; off += 4)
        {
            // 先尝试 v2 (48 B)
            if (off <= romLen - 48 && TryParseFlashSetup(rom, off, isV2: true, out var v2))
            {
                results.Add(v2);
                off += 40;
                continue;
            }
            if (TryParseFlashSetup(rom, off, isV2: false, out var v1))
            {
                results.Add(v1);
                off += 36;
            }
        }
        return results;
    }

    private static bool TryParseFlashSetup(ReadOnlySpan<byte> rom, int off, bool isV2, out FlashSetupEntry entry)
    {
        entry = null!;
        int baseOff = isV2 ? off + 4 : off;
        uint pByteRaw = isV2 ? ReadU32(rom, off) : 0;
        uint pSecRaw = ReadU32(rom, baseOff);
        uint eChipRaw = ReadU32(rom, baseOff + 4);
        uint eSecRaw = ReadU32(rom, baseOff + 8);
        uint waitRaw = ReadU32(rom, baseOff + 12);
        uint lutRaw = ReadU32(rom, baseOff + 16);
        uint flashSize = ReadU32(rom, baseOff + 20);
        uint sectorSize = ReadU32(rom, baseOff + 24);
        byte shift = rom[baseOff + 28];
        byte zeroPad1 = rom[baseOff + 29];
        ushort sectorCount = ReadU16(rom, baseOff + 30);
        ushort zeroPad2 = ReadU16(rom, baseOff + 34);
        ushort ws0 = ReadU16(rom, baseOff + 36);
        ushort ws1 = ReadU16(rom, baseOff + 38);
        ushort deviceId = ReadU16(rom, baseOff + 40);

        if (zeroPad1 != 0 || zeroPad2 != 0) return false;
        if (flashSize is not (0x10000 or 0x20000)) return false;
        if (sectorSize is not (0x80 or 0x1000)) return false;
        if (shift != (sectorSize == 0x1000 ? 12 : 7)) return false;
        if ((uint)sectorCount * sectorSize != flashSize) return false;
        if (ws0 >= 4 || ws1 >= 4) return false;
        if (!IsValidFlashDeviceId(deviceId)) return false;
        if (!IsValidRomRamPtr(lutRaw, rom.Length)) return false;

        int pByte = -1;
        if (isV2)
        {
            pByte = ToThumbRomOffset(pByteRaw, rom.Length);
            if (pByte < 0) return false;
        }
        int pSec = ToThumbRomOffset(pSecRaw, rom.Length);
        int eChip = ToThumbRomOffset(eChipRaw, rom.Length);
        int eSec = ToThumbRomOffset(eSecRaw, rom.Length);
        int wait = ToThumbRomOffset(waitRaw, rom.Length);
        if (pSec < 0 || eChip < 0 || eSec < 0 || wait < 0) return false;

        entry = new FlashSetupEntry(off, isV2, pByte, pSec, eChip, eSec, wait, flashSize, sectorSize, deviceId);
        return true;
    }

    private static bool IsValidFlashDeviceId(ushort id) =>
        id is 0x0000 or 0x3D1F or 0xD4BF or 0x1B32 or 0x1CC2 or 0x09C2 or 0x1362;

    private static bool IsFlash128KId(ushort id) => id is 0x09C2 or 0x1362;

    private static int ToThumbRomOffset(uint addr, int romLen)
    {
        if ((addr >> 24) is not (8 or 9)) return -1;
        if ((addr & 1) == 0) return -1;
        int off = (int)((addr & 0x01FFFFFEu));
        return off >= 0xC0 && off <= romLen - 8 ? off : -1;
    }

    private static bool IsValidRomRamPtr(uint addr, int romLen)
    {
        uint hi = addr >> 24;
        if (hi is 8 or 9) return (addr & 0x01FFFFFFu) < (uint)romLen;
        if (hi == 2) return (addr & 0x00FFFFFFu) < 0x40000u;
        if (hi == 3) return (addr & 0x00FFFFFFu) < 0x8000u;
        return false;
    }

    private static TableGroup? ClassifyTableGroup(List<FlashSetupEntry> tables)
    {
        var nonZero = tables.Where(t => t.DeviceId != 0).ToList();
        if (nonZero.Count == 0) return null;

        var list128 = nonZero.Where(t => IsFlash128KId(t.DeviceId) && t.FlashSize == 0x20000).ToList();
        var list64 = nonZero.Where(t => !IsFlash128KId(t.DeviceId) && t.FlashSize == 0x10000).ToList();

        List<FlashSetupEntry> chosen;
        bool is128K;
        if (list128.Count > 0)
        {
            chosen = list128;
            is128K = true;
        }
        else if (list64.Count > 0)
        {
            chosen = list64;
            is128K = false;
        }
        else
        {
            return null;
        }

        // 防止混合 4K / 128B 扇区造成单一补丁破坏。
        bool is128ByteSector = !is128K && chosen.All(t => t.SectorSize == 0x80);
        if (!is128K && !is128ByteSector && !chosen.All(t => t.SectorSize == 0x1000))
            return null;
        if (is128K && !chosen.All(t => t.SectorSize == 0x1000))
            return null;

        var pBytes = new HashSet<int>();
        var pSecs = new HashSet<int>();
        var eChips = new HashSet<int>();
        var eSecs = new HashSet<int>();
        var all = new HashSet<int>();

        foreach (var t in chosen)
        {
            if (t.IsV2 && t.ProgramByte >= 0) { pBytes.Add(t.ProgramByte); all.Add(t.ProgramByte); }
            pSecs.Add(t.ProgramSector); all.Add(t.ProgramSector);
            eChips.Add(t.EraseChip); all.Add(t.EraseChip);
            eSecs.Add(t.EraseSector); all.Add(t.EraseSector);
            all.Add(t.WaitFlashWrite);
        }

        ushort preferredDeviceId = is128K
            ? (chosen.Any(t => t.DeviceId == 0x09C2) ? (ushort)0x09C2 : chosen[0].DeviceId)
            : (chosen.Any(t => t.DeviceId == 0x1CC2) ? (ushort)0x1CC2 : chosen[0].DeviceId);

        return new TableGroup(is128K, is128ByteSector, preferredDeviceId, pBytes, pSecs, eChips, eSecs, all);
    }

    private static bool IsTableGroupPatched(ReadOnlySpan<byte> rom, TableGroup group)
    {
        byte[] eraseChipStub = group.Is128K ? StubEraseChip128K : StubEraseChip64K;
        byte[] eraseSectorStub = group.Is128K ? StubEraseSector128K :
            (group.Is128ByteSector ? StubEraseSector64K128 : StubEraseSector64K4K);
        byte[] programSectorStub = group.Is128K ? StubProgramSector128K :
            (group.Is128ByteSector ? StubProgramSector64K128 : StubProgramSector64K4K);
        byte[] programByteStub = group.Is128K ? StubProgramByte128K :
            (group.Is128ByteSector ? StubProgramByte64K128 : StubProgramByte64K4K);

        static bool MatchesEntryOrWrapper(ReadOnlySpan<byte> rom, int entry, byte[] stub)
        {
            if (entry >= 0 && entry + stub.Length <= rom.Length &&
                rom.Slice(entry, stub.Length).SequenceEqual(stub)) return true;
            if (TryFollowSimpleBlWrapper(rom, entry) is { } target &&
                target + stub.Length <= rom.Length &&
                rom.Slice(target, stub.Length).SequenceEqual(stub)) return true;
            return false;
        }

        static bool AllMatch(ReadOnlySpan<byte> data, HashSet<int> entries, byte[] stub)
        {
            foreach (int e in entries)
                if (!MatchesEntryOrWrapper(data, e, stub)) return false;
            return true;
        }

        return AllMatch(rom, group.EraseChipEntries, eraseChipStub) &&
               AllMatch(rom, group.EraseSectorEntries, eraseSectorStub) &&
               AllMatch(rom, group.ProgramSectorEntries, programSectorStub) &&
               AllMatch(rom, group.ProgramByteEntries, programByteStub);
    }

    private static bool IsTrivialReturnZero(ReadOnlySpan<byte> rom, int off)
    {
        if (off + 4 > rom.Length) return false;
        // movs r0, #0; bx lr
        if (ReadU32(rom, off) == 0x47702000u) return true;
        // push {lr}; movs r0, #0; pop {pc} 或 pop {r1}; bx r1
        if (off + 8 <= rom.Length &&
            ReadU16(rom, off) == 0xB500 &&
            ReadU16(rom, off + 2) == 0x2000 &&
            (ReadU16(rom, off + 4) == 0xBD00 || (ReadU16(rom, off + 4) == 0xBC02 && ReadU16(rom, off + 6) == 0x4708)))
            return true;
        return false;
    }

    private static int MeasureAvailableSpace(ReadOnlySpan<byte> rom, int fnStart, List<int> sortedEntries, int needed)
    {
        int nextEntry = rom.Length;
        foreach (int e in sortedEntries)
        {
            if (e > fnStart)
            {
                nextEntry = e;
                break;
            }
        }
        int hardLimit = Math.Min(nextEntry, Math.Min(rom.Length, fnStart + 0x400));
        return Math.Max(0, hardLimit - fnStart);
    }

    private static int FindFunctionEnd(ReadOnlySpan<byte> rom, int fnStart, List<int> sortedEntries)
    {
        int nextEntry = rom.Length;
        foreach (int e in sortedEntries)
        {
            if (e > fnStart)
            {
                nextEntry = e;
                break;
            }
        }
        int hardLimit = Math.Min(nextEntry, Math.Min(rom.Length, fnStart + 0x400));
        int maxFwdTarget = fnStart;
        int maxLitEnd = fnStart;

        for (int p = fnStart; p + 2 <= hardLimit; p += 2)
        {
            ushort ins = ReadU16(rom, p);
            if ((ins & 0xF800) == 0x4800)
            {
                int litOff = ((p + 4) & ~3) + (ins & 0xFF) * 4;
                if (litOff + 4 <= hardLimit && litOff + 4 > maxLitEnd)
                    maxLitEnd = litOff + 4;
            }
            else if (TryGetLocalBranchTarget(p, ins, fnStart, hardLimit, out int tgt, out _) && tgt > maxFwdTarget)
            {
                maxFwdTarget = tgt;
            }

            if (IsThumbReturn(rom, p) && maxFwdTarget <= p)
            {
                int retEnd = p + 2;
                int actualEnd = Math.Max(retEnd, maxLitEnd);
                // 跳过紧随返回指令后的 2 字节对齐填充（0x0000 / 0x46C0）
                if (actualEnd + 2 <= hardLimit && ReadU16(rom, actualEnd) is 0x0000 or ThumbNop)
                    actualEnd += 2;
                return actualEnd;
            }
        }
        return hardLimit;
    }

    private static int? TryFollowSimpleBlWrapper(ReadOnlySpan<byte> rom, int off)
    {
        // 只跟随短小且仅含一次 BL 的 wrapper（例如检查参数范围后 BL 到真实实现）。
        int limit = Math.Min(rom.Length - 4, off + 40);
        int? blTarget = null;
        for (int p = off; p <= limit; p += 2)
        {
            ushort ins = ReadU16(rom, p);
            if ((ins & 0xF800) == 0xF000 && p + 4 <= rom.Length)
            {
                ushort low = ReadU16(rom, p + 2);
                if ((low & 0xF800) == 0xF800)
                {
                    if (blTarget is not null) return null;
                    int target = DecodeThumbBl(p, ins, low);
                    if (target < 0xC0 || target >= rom.Length - 8) return null;
                    blTarget = target;
                    p += 2;
                }
            }
        }
        return blTarget;
    }

    #endregion

    #region 公共类型、编辑合并与标识符解析

    private sealed record CmdPool(int Pool5555, int Pool2AAA);

    private readonly record struct ByteEdit(int Offset, byte[] Data);

    private sealed record PatchPlan(string Identifier, List<ByteEdit> Edits);


    private static List<ByteEdit>? MergeAndValidateEdits(ReadOnlySpan<byte> rom, List<ByteEdit> edits)
    {
        // 去重并校验同一字节不被写成不同值。
        var map = new SortedDictionary<int, byte>();
        foreach (var edit in edits)
        {
            if (edit.Offset < 0 || edit.Offset + edit.Data.Length > rom.Length) return null;
            for (int i = 0; i < edit.Data.Length; i++)
            {
                int pos = edit.Offset + i;
                byte val = edit.Data[i];
                if (map.TryGetValue(pos, out byte existing) && existing != val)
                    return null;
                map[pos] = val;
            }
        }
        if (map.Count == 0) return null;

        var merged = new List<ByteEdit>();
        int runStart = -1;
        var runBytes = new List<byte>();
        foreach (var (pos, val) in map)
        {
            if (runStart < 0)
            {
                runStart = pos;
                runBytes.Add(val);
            }
            else if (pos == runStart + runBytes.Count)
            {
                runBytes.Add(val);
            }
            else
            {
                merged.Add(new ByteEdit(runStart, runBytes.ToArray()));
                runStart = pos;
                runBytes.Clear();
                runBytes.Add(val);
            }
        }
        if (runStart >= 0) merged.Add(new ByteEdit(runStart, runBytes.ToArray()));
        return merged;
    }

    private static string ResolveIdentifier(ReadOnlySpan<byte> rom, bool is128K)
    {
        string? tag = FindFlashTag(rom);
        if (tag is not null)
        {
            if (is128K && tag.StartsWith("FLASH1M", StringComparison.OrdinalIgnoreCase)) return tag;
            if (!is128K && !tag.StartsWith("FLASH1M", StringComparison.OrdinalIgnoreCase)) return tag;
        }
        return is128K ? "FLASH1M_V103" : "FLASH512_V130";
    }

    private static string? FindFlashTag(ReadOnlySpan<byte> rom)
    {
        return FindTagWithPrefix(rom, "FLASH1M_V"u8)
            ?? FindTagWithPrefix(rom, "FLASH512_V"u8)
            ?? FindTagWithPrefix(rom, "FLASH_V"u8);
    }

    private static string? FindTagWithPrefix(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> prefix)
    {
        int start = 0;
        while (start <= rom.Length - prefix.Length - 3)
        {
            int found = rom[start..].IndexOf(prefix);
            if (found < 0) break;
            int pos = start + found;
            start = pos + 1;
            if (pos + prefix.Length + 3 > rom.Length) break;
            if (IsAsciiDigit(rom[pos + prefix.Length]) &&
                IsAsciiDigit(rom[pos + prefix.Length + 1]) &&
                IsAsciiDigit(rom[pos + prefix.Length + 2]))
            {
                return Encoding.ASCII.GetString(rom.Slice(pos, prefix.Length + 3));
            }
        }
        return null;
    }

    private static bool IsAsciiDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';
    private static ushort ReadU16(ReadOnlySpan<byte> b, int off) => BinaryPrimitives.ReadUInt16LittleEndian(b[off..]);
    private static uint ReadU32(ReadOnlySpan<byte> b, int off) => BinaryPrimitives.ReadUInt32LittleEndian(b[off..]);

    #endregion
}
