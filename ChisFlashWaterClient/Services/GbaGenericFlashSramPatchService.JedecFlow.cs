using System.Buffers.Binary;
using System.Text;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaGenericFlashSramPatchService
{
    private static PatchPlan? TryPlanJedecFlowDriver(ReadOnlySpan<byte> rom)
    {
        var pools = FindPairedCmdPools(rom, 0xC0, rom.Length);
        if (pools.Count == 0) return null;

        // 判断目标容量：优先看 ROM 标签，其次看是否含 SwitchBank (AA/55/B0) 事务。
        string? tag = FindFlashTag(rom);
        bool is128K = tag is not null && tag.StartsWith("FLASH1M", StringComparison.OrdinalIgnoreCase);

        var edits = PlanJedecEditsForPools(
            rom, pools, is128K, is128K ? (ushort)0x09C2 : (ushort)0x1CC2, coveredRanges: [],
            allowStandaloneSwitchBankStub: false,
            requireAllPoolsHandled: true,
            requireWriteOps: true,
            out bool allSwitchesOk,
            out bool allReadIdsOk);

        // 若 ROM 无 FLASH1M 标签但实际包含 SwitchBank，按 128K 重新规划（保证 ReadId 返回 0x09C2）。
        if (edits is null && !is128K && !allSwitchesOk)
        {
            edits = PlanJedecEditsForPools(
                rom, pools, is128K: true, targetDeviceId: 0x09C2, coveredRanges: [],
                allowStandaloneSwitchBankStub: false,
                requireAllPoolsHandled: true,
                requireWriteOps: true,
                out allSwitchesOk,
                out allReadIdsOk);
            if (edits is not null) is128K = true;
        }

        if (edits is null || !allSwitchesOk || !allReadIdsOk) return null;

        // 防止把含未处理 0x0E005555 的半成品或普通数据表误判为成功。
        var merged = MergeAndValidateEdits(rom, edits);
        if (merged is null || merged.Count == 0) return null;

        string id = tag ?? (is128K ? "FLASH1M_V103" : "FLASH512_V130");
        return new PatchPlan(id, merged);
    }

    private static bool HasNativeTableCmdUsage(ReadOnlySpan<byte> rom, TableGroup group)
    {
        var sorted = group.AllEntries.OrderBy(x => x).ToList();
        var targets = new HashSet<int>();
        foreach (int e in group.EraseChipEntries) targets.Add(e);
        foreach (int e in group.EraseSectorEntries) targets.Add(e);
        foreach (int e in group.ProgramSectorEntries) targets.Add(e);
        foreach (int e in group.ProgramByteEntries) targets.Add(e);

        int nativeCount = 0;
        foreach (int raw in targets)
        {
            int entry = raw;
            if (TryFollowSimpleBlWrapper(rom, entry) is { } wrapped)
                entry = wrapped;
            int fnEnd = Math.Min(FindFunctionEnd(rom, entry, sorted), entry + TablePoolSearchWindow);
            // 跳过明显的旧补丁（如 movs r0,#0; bx lr 或 EZ4 "JY"/"KO" 魔数）。
            if (IsTrivialReturnZero(rom, entry)) continue;
            if (HasEz4MagicInWindow(rom, entry, fnEnd)) return false;

            bool loads5555 = false, loads2AAA = false;
            for (int pc = entry; pc + 2 <= fnEnd; pc += 2)
            {
                ushort ins = ReadU16(rom, pc);
                if (IsThumbReturn(rom, pc)) break;
                if ((ins & 0xF800) != 0x4800) continue;
                int litOff = ((pc + 4) & ~3) + (ins & 0xFF) * 4;
                if (litOff + 4 > rom.Length) continue;
                uint w = ReadU32(rom, litOff);
                if (w == CmdAddr1) loads5555 = true;
                else if (w == CmdAddr2) loads2AAA = true;
            }
            if (loads5555 && loads2AAA) nativeCount++;
        }
        return nativeCount >= 2;
    }

    private static bool HasEz4MagicInWindow(ReadOnlySpan<byte> rom, int start, int end)
    {
        int lim = Math.Min(rom.Length - 4, end);
        for (int p = (start + 3) & ~3; p <= lim; p += 4)
        {
            uint w = ReadU32(rom, p);
            if (w is 0x00004A59u or 0x00004F4Bu) return true;
        }
        return false;
    }

    private static bool HasPairedCmdLiterals(ReadOnlySpan<byte> rom, int start, int end)
    {
        start = (start + 3) & ~3;
        end = Math.Min(rom.Length, end);
        for (int off = start; off <= end - 4; off += 4)
        {
            uint w = ReadU32(rom, off);
            if (w != CmdAddr1) continue;
            if (HasNearbyWord(rom, off, CmdAddr2, 16, start, end))
                return true;
        }
        return false;
    }

    private static List<CmdPool> FindPairedCmdPools(ReadOnlySpan<byte> rom, int start, int end)
    {
        var result = new List<CmdPool>();
        var used5555 = new HashSet<int>();
        start = Math.Max(0xC0, (start + 3) & ~3);
        end = Math.Min(rom.Length, end);

        for (int off = start; off <= end - 4; off += 4)
        {
            if (ReadU32(rom, off) != CmdAddr1) continue;
            int addr2 = FindNearbyWord(rom, off, CmdAddr2, 16, Math.Max(0xC0, off - 16), Math.Min(rom.Length, off + 20));
            if (addr2 >= 0 && used5555.Add(off))
            {
                result.Add(new CmdPool(off, addr2));
            }
        }
        return result;
    }

    private static bool HasNearbyWord(ReadOnlySpan<byte> rom, int center, uint target, int radius, int minOff, int maxOff) =>
        FindNearbyWord(rom, center, target, radius, minOff, maxOff) >= 0;

    private static int FindNearbyWord(ReadOnlySpan<byte> rom, int center, uint target, int radius, int minOff, int maxOff)
    {
        int lo = Math.Max(minOff, (center - radius) & ~3);
        int hi = Math.Min(maxOff - 4, center + radius);
        for (int p = lo; p <= hi; p += 4)
        {
            if (p != center && ReadU32(rom, p) == target) return p;
        }
        return -1;
    }

    private sealed record CmdWrite(int Pc, bool IsCmd1, byte Value, int BaseReg, int PoolOff, int DefPc, int ValReg, int ValDefPc, int ValDefLitOrSlot, bool ValFromStack);

    private sealed class JedecFuncResult
    {
        public bool HasProgramByte;
        public bool HasSectorErase;
        public bool HasChipErase;
        public bool HasSwitchBank;
        public bool HasReadId;
        public bool SwitchBankFailed;
        public bool ReadIdFailed;
        public List<ByteEdit> Edits = new();
        public HashSet<int> HandledCmdWritePcs = new();
        public HashSet<int> PoolsToRewriteToBankReg = new();
        public HashSet<int> AllCmdLoadPcs = new();
    }

    private static List<ByteEdit>? PlanJedecEditsForPools(
        ReadOnlySpan<byte> rom,
        List<CmdPool> pools,
        bool is128K,
        ushort targetDeviceId,
        List<(int Start, int End)> coveredRanges,
        bool allowStandaloneSwitchBankStub,
        bool requireAllPoolsHandled,
        bool requireWriteOps,
        out bool allSwitchesOk,
        out bool allReadIdsOk)
    {
        allSwitchesOk = true;
        allReadIdsOk = true;
        var allEdits = new List<ByteEdit>();
        var poolsToRewrite = new HashSet<int>();
        var allReferencedLdrPcs = new HashSet<int>();

        bool hasProgramByte = false;
        bool hasErase = false;
        bool hasSwitchBank = false;
        bool detected128K = is128K;

        // 将所有未被 coveredRanges 覆盖的常量池按所属函数合并。
        var activePools = new List<CmdPool>();
        foreach (var pool in pools)
        {
            bool insideCovered = coveredRanges.Any(r => pool.Pool5555 >= r.Start && pool.Pool5555 < r.End);
            if (!insideCovered) activePools.Add(pool);
        }

        if (activePools.Count == 0)
        {
            return requireWriteOps ? null : allEdits;
        }

        // 先按函数入口分组（同一函数可能拥有多个常量池，如 Diablo commit_save 在一个大函数里只有一个池，而现代 GCC 可能有多个）。
        var funcBuckets = new Dictionary<int, (int End, List<CmdPool> Pools)>();
        foreach (var pool in activePools)
        {
            var refs = FindAllLdrRefsToPool(rom, pool.Pool5555, pool.Pool2AAA);
            if (refs.Count == 0) continue;

            // 严格过滤掉跨过函数边界的假阳性 LDR 引用：从常量池向前定位最近包含真实引用的函数起点。
            var liveRefs = refs.Where(r => !coveredRanges.Any(cr => r >= cr.Start && r < cr.End)).ToList();
            if (liveRefs.Count == 0) continue;

            int poolFloor = Math.Min(pool.Pool5555, pool.Pool2AAA);
            int nearestFn = FindThumbFunctionStart(rom, poolFloor - 2, 0x400);
            if (nearestFn >= 0)
            {
                var inNearestFn = liveRefs.Where(r => r >= nearestFn).ToList();
                if (inNearestFn.Count > 0) liveRefs = inNearestFn;
            }

            int earliestRef = liveRefs.Min();
            int fnStart = FindThumbFunctionStart(rom, earliestRef, 0x400);
            if (allowStandaloneSwitchBankStub && TryFindLeafFunctionStart(rom, earliestRef) is int leafStart && leafStart > fnStart)
                fnStart = leafStart;
            if (fnStart < 0) fnStart = earliestRef;
            // 若该位置已经被 Layer 1 替换，跳过。
            if (coveredRanges.Any(cr => fnStart >= cr.Start && fnStart < cr.End)) continue;

            int fnEnd = Math.Max(pool.Pool5555, pool.Pool2AAA);
            if (funcBuckets.TryGetValue(fnStart, out var existing))
            {
                existing.Pools.Add(pool);
                funcBuckets[fnStart] = (Math.Max(existing.End, fnEnd), existing.Pools);
            }
            else
            {
                funcBuckets[fnStart] = (fnEnd, [pool]);
            }
        }

        foreach (var (fnStart, bucket) in funcBuckets)
        {
            // 若在 Layer 1 模式下遇到独立的 SwitchFlashBank 函数（≤ 80 B），直接用 8 B stub 覆写。
            if (allowStandaloneSwitchBankStub && TryMatchStandaloneSwitchBank(rom, fnStart, bucket.End, bucket.Pools, out int swLen) && swLen >= StubSwitchBank128K.Length)
            {
                allEdits.Add(new ByteEdit(fnStart, StubSwitchBank128K));
                hasSwitchBank = true;
                continue;
            }

            var res = AnalyzeAndPlanFunction(rom, fnStart, bucket.End, bucket.Pools, detected128K, targetDeviceId);
            if (res is null)
            {
                if (requireAllPoolsHandled) return null;
                continue;
            }
            if (res.ReadIdFailed)
            {
                allReadIdsOk = false;
                if (requireAllPoolsHandled) return null;
                continue;
            }
            if (res.SwitchBankFailed)
            {
                allSwitchesOk = false;
                if (requireAllPoolsHandled) return null;
                continue;
            }
            if (res.HasSwitchBank) { hasSwitchBank = true; detected128K = true; }
            if (res.HasProgramByte) hasProgramByte = true;
            if (res.HasSectorErase || res.HasChipErase) hasErase = true;

            allEdits.AddRange(res.Edits);
            poolsToRewrite.UnionWith(res.PoolsToRewriteToBankReg);
            allReferencedLdrPcs.UnionWith(res.AllCmdLoadPcs);
        }

        // 若在无标签模式下发现了 SwitchBank，说明是 128K，须通知调用方重新以 128K 运行 ReadId。
        if (!is128K && hasSwitchBank && requireAllPoolsHandled)
        {
            allSwitchesOk = false;
            return null;
        }

        if (requireWriteOps && (!hasProgramByte || !hasErase))
            return null;

        // 严格守卫：所有被改写为 0x09000000 的常量池字，其前 1024 B 内的全部 LDR 引用都必须已归属本计划处理的事务！
        foreach (int poolWordOff in poolsToRewrite)
        {
            var ldrs = FindLdrRefsToSingleWord(rom, poolWordOff);
            foreach (int ldrPc in ldrs)
            {
                bool inCovered = coveredRanges.Any(cr => ldrPc >= cr.Start && ldrPc < cr.End);
                if (!inCovered && !allReferencedLdrPcs.Contains(ldrPc))
                    return null;
            }
            allEdits.Add(new ByteEdit(poolWordOff, SramBankRegBytes.ToArray()));
        }

        return allEdits;
    }

    private static bool TryMatchStandaloneSwitchBank(
        ReadOnlySpan<byte> rom, int fnStart, int poolEnd, List<CmdPool> pools, out int fnByteLen)
    {
        fnByteLen = 0;
        if (pools.Count != 1) return false;
        int len = poolEnd + 4 - fnStart;
        if (len is < 8 or > 88) return false;

        bool hasB0 = false;
        bool hasBankWrite = false;
        var st = new SymState();
        st.SetReg(0, SymVal.Unknown, -1); // r0 = bankNum
        int scanLimit = Math.Min(pools[0].Pool5555, pools[0].Pool2AAA);
        for (int pc = fnStart; pc < scanLimit; pc += 2)
        {
            ushort ins = ReadU16(rom, pc);
            if (IsThumbReturn(rom, pc))
            {
                fnByteLen = pc + 2 - fnStart;
                break;
            }
            StepSimpleInstruction(rom, pc, ins, st, pools, out CmdWrite? cw, out bool isFlashStore, out _, out _, out _, out _);
            if (cw is { IsCmd1: true, Value: 0xB0 }) hasB0 = true;
            if (isFlashStore) hasBankWrite = true;
        }
        return hasB0 && hasBankWrite && fnByteLen >= StubSwitchBank128K.Length;
    }

    private static JedecFuncResult? AnalyzeAndPlanFunction(
        ReadOnlySpan<byte> rom, int fnStart, int maxPoolOff, List<CmdPool> pools, bool is128K, ushort targetDeviceId)
    {
        var pool5555Set = pools.Select(p => p.Pool5555).ToHashSet();
        var pool2AAASet = pools.Select(p => p.Pool2AAA).ToHashSet();

        // 计算函数代码的合理上限（常量池本身可能是函数的末尾，也可能是函数中间的 literal pool）。
        // 向前/向后扫描到包含全部常量池引用后的第一个安全返回点。
        int codeEnd = FindFunctionCodeEnd(rom, fnStart, maxPoolOff, pools);
        if (codeEnd <= fnStart) return null;

        var result = new JedecFuncResult();
        var statesAtPc = new Dictionary<int, SymState>();
        var cmdWrites = new List<CmdWrite>();
        var flashStores = new List<(int Pc, int BaseReg, int OffsetReg, int ImmOff, int ValReg, SymVal Val, SymVal BaseSym, bool IsIdxReg, int BaseDefPc, int BasePoolLit, int BaseStackSlot)>();
        var flashLoads = new List<(int Pc, int DstReg, int BaseReg, int ImmOff, SymVal BaseSym)>();
        var blCalls = new List<(int Pc, int Target, SymVal R0Arg, int R0DefPc)>();
        var branchSources = new Dictionary<int, List<int>>();
        var cmdLoadPcs = new HashSet<int>();

        // 两轮线性+分支传播符号执行，足以覆盖函数内前向分支与局部循环。
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
            {
                cmdWrites.Clear();
                flashStores.Clear();
                flashLoads.Clear();
                blCalls.Clear();
                cmdLoadPcs.Clear();
                branchSources.Clear();
            }

            var st = new SymState();
            bool reachable = true;
            for (int pc = fnStart; pc < codeEnd; pc += 2)
            {
                // 跳过嵌在函数中间的常量池字。
                if (IsInsidePool(pc, pools))
                {
                    pc += 2;
                    continue;
                }

                if (statesAtPc.TryGetValue(pc, out var incoming))
                {
                    if (!reachable)
                    {
                        st = incoming.Clone();
                        reachable = true;
                    }
                    else
                    {
                        st.MergeFrom(incoming);
                    }
                }
                else if (!reachable)
                {
                    continue;
                }

                ushort ins = ReadU16(rom, pc);

                // 记录分支目标与来源（用于死区跳转检查，区分内部回边与外部跳入）。
                if (TryGetLocalBranchTarget(pc, ins, fnStart, codeEnd, out int target, out bool isConditional))
                {
                    if (!branchSources.TryGetValue(target, out var srcs))
                    {
                        srcs = [];
                        branchSources[target] = srcs;
                    }
                    srcs.Add(pc);
                    if (target > pc)
                    {
                        if (!statesAtPc.TryGetValue(target, out var existing))
                            statesAtPc[target] = st.Clone();
                        else
                            existing.MergeFrom(st);
                    }
                    if (!isConditional)
                    {
                        reachable = false;
                        continue;
                    }
                }

                // 跟踪 BL 调用（用于 ReadFlashByte 间接读 ID 模式）。
                if ((ins & 0xF800) == 0xF000 && pc + 4 <= codeEnd)
                {
                    ushort low = ReadU16(rom, pc + 2);
                    if ((low & 0xF800) == 0xF800)
                    {
                        int blTgt = DecodeThumbBl(pc, ins, low);
                        blCalls.Add((pc, blTgt, st.Regs[0], st.RegDefPc[0]));
                        st.SetReg(0, SymVal.Unknown, pc);
                        st.SetReg(1, SymVal.Unknown, pc);
                        st.SetReg(2, SymVal.Unknown, pc);
                        st.SetReg(3, SymVal.Unknown, pc);
                        pc += 2;
                        continue;
                    }
                }

                int usedPoolOff = StepSimpleInstruction(
                    rom, pc, ins, st, pools,
                    out CmdWrite? cw, out bool isFlashStore,
                    out int flashStoreBase, out int flashStoreOffOrImm, out bool flashStoreIsReg,
                    out (int DstReg, int BaseReg, int ImmOff, SymVal BaseSym)? flashLoad);

                if (usedPoolOff >= 0 && (pool5555Set.Contains(usedPoolOff) || pool2AAASet.Contains(usedPoolOff)))
                    cmdLoadPcs.Add(pc);

                if (cw is not null)
                    cmdWrites.Add(cw);

                if (isFlashStore)
                {
                    int valReg = ins & 7;
                    int stackSlot = -1;
                    int defPc = st.RegDefPc[flashStoreBase];
                    if (defPc >= fnStart && defPc < codeEnd)
                    {
                        ushort defIns = ReadU16(rom, defPc);
                        if ((defIns & 0xF800) == 0x9800) // ldr rD, [sp, #imm*4]
                            stackSlot = (defIns & 0xFF) * 4;
                    }
                    flashStores.Add((pc, flashStoreBase, flashStoreIsReg ? flashStoreOffOrImm : -1,
                        flashStoreIsReg ? 0 : flashStoreOffOrImm, valReg, st.Regs[valReg], st.Regs[flashStoreBase], flashStoreIsReg,
                        defPc, st.RegPoolLit[flashStoreBase], stackSlot));
                }

                if (flashLoad is { } fl)
                    flashLoads.Add((pc, fl.DstReg, fl.BaseReg, fl.ImmOff, fl.BaseSym));
            }
        }

        result.AllCmdLoadPcs.UnionWith(cmdLoadPcs);
        if (cmdWrites.Count == 0) return result;

        // 预处理：先将所有已识别的 JEDEC 命令写入 PC 加入 nopStrbPcs，
        // 这样活跃性分析在方案 4a/4b/4d 中能正确忽略函数后方同样将被 NOP 的命令写入。
        var nopStrbPcs = new HashSet<int>();
        var editedPcs = new HashSet<int>();
        var rewrittenB0Defs = new Dictionary<int, (int Reg, int PoolOff)>();
        for (int i = 0; i < cmdWrites.Count; i++)
        {
            var cw0 = cmdWrites[i];
            if (i + 4 < cmdWrites.Count &&
                IsSeq(cmdWrites, i, (true, 0xAA), (false, 0x55), (true, 0x80), (true, 0xAA), (false, 0x55)))
            {
                for (int k = 0; k < 5; k++) nopStrbPcs.Add(cmdWrites[i + k].Pc);
                if (i + 5 < cmdWrites.Count && cmdWrites[i + 5] is { IsCmd1: true, Value: 0x10 } cw5 && cw5.Pc - cmdWrites[i + 4].Pc <= 0x20)
                {
                    nopStrbPcs.Add(cw5.Pc);
                    i += 5;
                }
                else i += 4;
            }
            else if (i + 2 < cmdWrites.Count && cw0 is { IsCmd1: true, Value: 0xAA } &&
                     cmdWrites[i + 1] is { IsCmd1: false, Value: 0x55 } && cmdWrites[i + 2].IsCmd1 &&
                     cmdWrites[i + 2].Value is 0xF0 or 0x90 or 0xA0 or 0xB0)
            {
                nopStrbPcs.Add(cw0.Pc);
                nopStrbPcs.Add(cmdWrites[i + 1].Pc);
                nopStrbPcs.Add(cmdWrites[i + 2].Pc);
                if (cmdWrites[i + 2].Value == 0xF0)
                {
                    while (i + 3 < cmdWrites.Count && cmdWrites[i + 3] is { IsCmd1: true, Value: 0xF0 } wr && wr.Pc - cmdWrites[i + 2].Pc <= 12)
                    {
                        nopStrbPcs.Add(wr.Pc);
                        i++;
                    }
                }
                i += 2;
            }
        }

        // 按顺序识别 JEDEC 事务。

        for (int i = 0; i < cmdWrites.Count; i++)
        {
            var w0 = cmdWrites[i];
            if (result.HandledCmdWritePcs.Contains(w0.Pc)) continue;

            // 1) 扇区擦除 / 全片擦除：AA / 55 / 80 / AA / 55
            if (i + 4 < cmdWrites.Count &&
                IsSeq(cmdWrites, i, (true, 0xAA), (false, 0x55), (true, 0x80), (true, 0xAA), (false, 0x55)))
            {
                var w4 = cmdWrites[i + 4];
                // 1a) 全片擦除：下一条写命令是 (true, 0x10)
                if (i + 5 < cmdWrites.Count && cmdWrites[i + 5] is { IsCmd1: true, Value: 0x10 } w5 &&
                    w5.Pc - w4.Pc <= 0x20)
                {
                    for (int k = 0; k < 6; k++)
                    {
                        nopStrbPcs.Add(cmdWrites[i + k].Pc);
                        result.HandledCmdWritePcs.Add(cmdWrites[i + k].Pc);
                    }
                    result.HasChipErase = true;
                    i += 5;
                    continue;
                }

                // 1b) 扇区擦除：随后向 [rBase, rOff] 或 [rBase, #0] 写入 0x30 并轮询 == 0xFF。
                var eraseStore = flashStores.FirstOrDefault(s =>
                    s.Pc > w4.Pc && s.Pc - w4.Pc <= 0x30 &&
                    s.Val.Kind == ValKind.Const && s.Val.Value == 0x30);
                if (eraseStore.Pc != 0)
                {
                    for (int k = 0; k < 5; k++)
                        result.HandledCmdWritePcs.Add(cmdWrites[i + k].Pc);

                    var eraseEdits = TryBuildSectorErasePatch(
                        rom, fnStart, codeEnd, w0.Pc, eraseStore.Pc, eraseStore.BaseReg,
                        eraseStore.OffsetReg, eraseStore.IsIdxReg, branchSources);
                    if (eraseEdits is null)
                    {
                        return null;
                    }
                    result.Edits.AddRange(eraseEdits);
                    foreach (var e in eraseEdits)
                        for (int off = 0; off < e.Data.Length; off += 2)
                            editedPcs.Add(e.Offset + off);
                    result.HasSectorErase = true;
                    i += 4;
                    continue;
                }
                return null;
            }

            // 2) 三步命令：AA / 55 / cmd
            if (i + 2 < cmdWrites.Count && w0 is { IsCmd1: true, Value: 0xAA } &&
                cmdWrites[i + 1] is { IsCmd1: false, Value: 0x55 } &&
                cmdWrites[i + 2].IsCmd1)
            {
                var w1 = cmdWrites[i + 1];
                var w2 = cmdWrites[i + 2];
                byte cmd = w2.Value;

                if (cmd == 0xF0) // Reset
                {
                    nopStrbPcs.Add(w0.Pc); nopStrbPcs.Add(w1.Pc); nopStrbPcs.Add(w2.Pc);
                    result.HandledCmdWritePcs.Add(w0.Pc);
                    result.HandledCmdWritePcs.Add(w1.Pc);
                    result.HandledCmdWritePcs.Add(w2.Pc);
                    // 若紧接着还有重复的 0xF0 写入到 0x0E005555，一并 NOP。
                    while (i + 3 < cmdWrites.Count && cmdWrites[i + 3] is { IsCmd1: true, Value: 0xF0 } wr && wr.Pc - w2.Pc <= 12)
                    {
                        nopStrbPcs.Add(wr.Pc);
                        result.HandledCmdWritePcs.Add(wr.Pc);
                        i++;
                    }
                    i += 2;
                    continue;
                }

                if (cmd == 0x90) // ReadId
                {
                    nopStrbPcs.Add(w0.Pc); nopStrbPcs.Add(w1.Pc); nopStrbPcs.Add(w2.Pc);
                    result.HandledCmdWritePcs.Add(w0.Pc);
                    result.HandledCmdWritePcs.Add(w1.Pc);
                    result.HandledCmdWritePcs.Add(w2.Pc);
                    result.HasReadId = true;

                    int nextBoundary = i + 3 < cmdWrites.Count ? cmdWrites[i + 3].Pc : codeEnd;
                    byte mfgByte = (byte)(targetDeviceId & 0xFF);
                    byte devByte = (byte)(targetDeviceId >> 8);
                    bool patchedMfg = false, patchedDev = false;

                    // 情况 A：直接 ldrb Rd, [base, #imm]（按精确地址映射到厂商/设备字节）
                    foreach (var ld in flashLoads)
                    {
                        if (ld.Pc <= w2.Pc || ld.Pc >= nextBoundary) continue;
                        uint effAddr = ld.BaseSym.Value + (uint)ld.ImmOff;
                        if (effAddr == FlashBase && !patchedMfg)
                        {
                            result.Edits.Add(new ByteEdit(ld.Pc, EncodeMovsImm(ld.DstReg, mfgByte)));
                            editedPcs.Add(ld.Pc);
                            patchedMfg = true;
                        }
                        else if (effAddr == FlashBase + 1 && !patchedDev)
                        {
                            result.Edits.Add(new ByteEdit(ld.Pc, EncodeMovsImm(ld.DstReg, devByte)));
                            editedPcs.Add(ld.Pc);
                            patchedDev = true;
                        }
                    }

                    // 情况 B：通过 bl ReadByte(0x0E000000 / 0x0E000001) 读取（严格按精确地址映射，避免顺序颠倒）
                    if (!patchedMfg || !patchedDev)
                    {
                        foreach (var call in blCalls)
                        {
                            if (call.Pc <= w2.Pc || call.Pc >= nextBoundary) continue;
                            if (call.R0Arg.Kind is not (ValKind.FlashBase or ValKind.Const)) continue;
                            if (call.R0Arg.Value == FlashBase && !patchedMfg)
                            {
                                result.Edits.Add(new ByteEdit(call.Pc, [mfgByte, 0x20, 0xC0, 0x46])); // movs r0, #mfgByte; nop
                                editedPcs.Add(call.Pc); editedPcs.Add(call.Pc + 2);
                                patchedMfg = true;
                            }
                            else if (call.R0Arg.Value == FlashBase + 1 && !patchedDev)
                            {
                                result.Edits.Add(new ByteEdit(call.Pc, [devByte, 0x20, 0xC0, 0x46])); // movs r0, #devByte; nop
                                editedPcs.Add(call.Pc); editedPcs.Add(call.Pc + 2);
                                patchedDev = true;
                            }
                        }
                    }

                    if (!patchedMfg || !patchedDev)
                    {
                        result.ReadIdFailed = true;
                        return result;
                    }
                    i += 2;
                    continue;
                }

                if (cmd == 0xA0) // ProgramByte
                {
                    nopStrbPcs.Add(w0.Pc); nopStrbPcs.Add(w1.Pc); nopStrbPcs.Add(w2.Pc);
                    result.HandledCmdWritePcs.Add(w0.Pc);
                    result.HandledCmdWritePcs.Add(w1.Pc);
                    result.HandledCmdWritePcs.Add(w2.Pc);
                    result.HasProgramByte = true;
                    i += 2;
                    continue;
                }

                if (cmd == 0xB0) // SwitchBank
                {
                    result.HasSwitchBank = true;
                    nopStrbPcs.Add(w0.Pc); nopStrbPcs.Add(w1.Pc); nopStrbPcs.Add(w2.Pc);
                    result.HandledCmdWritePcs.Add(w0.Pc);
                    result.HandledCmdWritePcs.Add(w1.Pc);
                    result.HandledCmdWritePcs.Add(w2.Pc);

                    int nextBoundary = i + 3 < cmdWrites.Count ? cmdWrites[i + 3].Pc : codeEnd;
                    var bankStore = flashStores.FirstOrDefault(s =>
                        s.Pc > w2.Pc && s.Pc < nextBoundary && s.OffsetReg < 0 && s.ImmOff == 0 && s.BaseSym.Value == FlashBase);
                    if (bankStore.Pc == 0)
                    {
                        result.SwitchBankFailed = true;
                        return result;
                    }

                    bool rewritten = TryRewriteSwitchBankStore(
                        rom, fnStart, codeEnd, w0, w1, w2, bankStore, pools,
                        nopStrbPcs, editedPcs, branchSources, rewrittenB0Defs, result);
                    if (!rewritten)
                    {
                        result.SwitchBankFailed = true;
                        return result;
                    }
                    i += 2;
                    continue;
                }
            }

            // 存在无法识别的 0x0E005555/0x0E002AAA 写入，出于安全整体拒绝。
            return null;
        }

        // 将所有被标记 NOP 的 cmd strb 写入编辑列表。
        foreach (int pc in nopStrbPcs)
        {
            if (!editedPcs.Contains(pc))
            {
                result.Edits.Add(new ByteEdit(pc, EncodeNop()));
                editedPcs.Add(pc);
            }
        }

        return result;
    }

    private static bool TryRewriteSwitchBankStore(
        ReadOnlySpan<byte> rom,
        int fnStart,
        int codeEnd,
        CmdWrite w0,
        CmdWrite w1,
        CmdWrite w2,
        (int Pc, int BaseReg, int OffsetReg, int ImmOff, int ValReg, SymVal Val, SymVal BaseSym, bool IsIdxReg, int BaseDefPc, int BasePoolLit, int BaseStackSlot) bankStore,
        List<CmdPool> pools,
        HashSet<int> nopStrbPcs,
        HashSet<int> editedPcs,
        Dictionary<int, List<int>> branchSources,
        Dictionary<int, (int Reg, int PoolOff)> rewrittenB0Defs,
        JedecFuncResult result)
    {
        int storePc = bankStore.Pc;
        int baseReg = bankStore.BaseReg;
        int valReg = bankStore.ValReg;
        int pool5555 = w0.PoolOff;

        // 方案 4a：bankStore 的 baseReg 由独占的 movs rBase, #0xE0; lsls rBase, #20 加载，
        // 且从定义到 storePc 之后该寄存器再无其他读作 0x0E000000 的用途 → 直接改 #0xE0 为 #0x90。
        if (bankStore.BaseDefPc >= fnStart && bankStore.BaseDefPc + 4 <= codeEnd)
        {
            int movPc = bankStore.BaseDefPc;
            ushort movIns = ReadU16(rom, movPc);
            ushort lslIns = ReadU16(rom, movPc + 2);
            if (!editedPcs.Contains(movPc) &&
                movIns == (0x2000 | (baseReg << 8) | 0xE0) &&
                lslIns == (0x0500 | (baseReg << 3) | baseReg) &&
                !HasIncomingBranchInto(branchSources, movPc, storePc) &&
                !IsRegReadAfterStoreBeforeRedef(rom, storePc + 2, codeEnd, baseReg, pools, nopStrbPcs) &&
                !IsRegReadBetween(rom, movPc + 4, storePc, baseReg, nopStrbPcs))
            {
                ushort newMov = (ushort)(0x2000 | (baseReg << 8) | 0x90);
                result.Edits.Add(new ByteEdit(movPc, U16Bytes(newMov)));
                editedPcs.Add(movPc);
                return true;
            }
        }

        // 方案 4b：bankStore 的 baseReg 由 ldr rBase, [sp, #slot] 加载，
        // 且在 storePc 之后被重定义（不再作 0x0E000000 使用）→ 改写为 ldr rBase, [pc, #imm] 指向 pool5555 (0x09000000)。
        if (bankStore.BaseStackSlot >= 0 && bankStore.BaseDefPc >= fnStart &&
            !editedPcs.Contains(bankStore.BaseDefPc) &&
            !HasIncomingBranchInto(branchSources, bankStore.BaseDefPc, storePc) &&
            !IsRegReadBetween(rom, bankStore.BaseDefPc + 2, storePc, baseReg, nopStrbPcs) &&
            !IsRegReadAfterStoreBeforeRedef(rom, storePc + 2, codeEnd, baseReg, pools, nopStrbPcs) &&
            TryEncodeThumbLdrPc(bankStore.BaseDefPc, baseReg, pool5555, out ushort ldrPcIns))
        {
            result.Edits.Add(new ByteEdit(bankStore.BaseDefPc, U16Bytes(ldrPcIns)));
            editedPcs.Add(bankStore.BaseDefPc);
            result.PoolsToRewriteToBankReg.Add(pool5555);
            return true;
        }

        // 方案 4c：在 storePc 处仍有某个已释放的命令基址寄存器 rCmd（!= valReg）存活着 0x0E005555 / 0x0E002AAA →
        // 将对应常量池字改写为 0x09000000，把 strb rVal, [rBase, #0] 改成 strb rVal, [rCmd, #0]。
        foreach (var cand in new[] { w2, w1, w0 })
        {
            int rCmd = cand.BaseReg;
            if (rCmd == valReg || rCmd < 0 || rCmd > 7) continue;
            if (!HasIncomingBranchInto(branchSources, cand.Pc, storePc) &&
                IsRegUnchangedBetween(rom, cand.Pc + 2, storePc, rCmd, nopStrbPcs))
            {
                ushort newStrb = (ushort)(0x7000 | (rCmd << 3) | valReg);
                result.Edits.Add(new ByteEdit(storePc, U16Bytes(newStrb)));
                editedPcs.Add(storePc);
                result.PoolsToRewriteToBankReg.Add(cand.PoolOff);
                return true;
            }
        }

        // 方案 4d：被 NOP 的 0xB0 值的源寄存器 rB0（!= valReg）由 movs rB0, #0xB0 定义，
        // 且从 w2.Pc 之后到 storePc 之间未改写、在 storePc 之后不再用作常量 0xB0 →
        // 把 movs rB0, #0xB0 改为 ldr rB0, [pc, #imm] 指向 pool5555 (0x09000000)，把 strb rVal, [rBase] 改为 strb rVal, [rB0]。
        // 若 b0DefPc 已在前一个 SwitchBank 中被方案 4d 改写为同一寄存器的 ldr rB0, =0x09000000，则直接复用。
        int rB0 = w2.ValReg;
        int b0DefPc = w2.ValDefPc;
        if (rB0 != valReg && rB0 >= 0 && rB0 <= 7 && b0DefPc >= fnStart &&
            !HasIncomingBranchInto(branchSources, b0DefPc, storePc) &&
            IsRegUnchangedBetween(rom, b0DefPc + 2, storePc, rB0, nopStrbPcs) &&
            !IsRegReadBetweenExcept(rom, b0DefPc + 2, storePc, rB0, w2.Pc, nopStrbPcs) &&
            !IsRegReadAfterStoreBeforeRedef(rom, storePc + 2, codeEnd, rB0, pools, nopStrbPcs))
        {
            if (rewrittenB0Defs.TryGetValue(b0DefPc, out var prev) && prev.Reg == rB0)
            {
                ushort newStrb = (ushort)(0x7000 | (rB0 << 3) | valReg);
                result.Edits.Add(new ByteEdit(storePc, U16Bytes(newStrb)));
                editedPcs.Add(storePc);
                return true;
            }

            ushort b0DefIns = ReadU16(rom, b0DefPc);
            if (!editedPcs.Contains(b0DefPc) &&
                b0DefIns == (0x2000 | (rB0 << 8) | 0xB0) &&
                TryEncodeThumbLdrPc(b0DefPc, rB0, pool5555, out ushort ldrB0))
            {
                ushort newStrb = (ushort)(0x7000 | (rB0 << 3) | valReg);
                result.Edits.Add(new ByteEdit(b0DefPc, U16Bytes(ldrB0)));
                result.Edits.Add(new ByteEdit(storePc, U16Bytes(newStrb)));
                editedPcs.Add(b0DefPc);
                editedPcs.Add(storePc);
                rewrittenB0Defs[b0DefPc] = (rB0, pool5555);
                result.PoolsToRewriteToBankReg.Add(pool5555);
                return true;
            }
        }

        // 方案 4e：利用支配 storePc 的已释放命令 NOP 槽就地写入 ldr rBase, [pc, #imm] 指向 pool5555 (0x09000000)。
        if (baseReg != valReg && baseReg >= 0 && baseReg <= 7)
        {
            foreach (int slotPc in new[] { w2.Pc, w1.Pc, w0.Pc })
            {
                if (!editedPcs.Contains(slotPc) &&
                    !HasIncomingBranchInto(branchSources, slotPc, storePc) &&
                    IsRegUnchangedBetween(rom, slotPc + 2, storePc, baseReg, nopStrbPcs) &&
                    !IsRegReadBetween(rom, slotPc + 2, storePc, baseReg, nopStrbPcs) &&
                    !IsRegReadAfterStoreBeforeRedef(rom, storePc + 2, codeEnd, baseReg, pools, nopStrbPcs) &&
                    TryEncodeThumbLdrPc(slotPc, baseReg, pool5555, out ushort ldrBase))
                {
                    result.Edits.Add(new ByteEdit(slotPc, U16Bytes(ldrBase)));
                    editedPcs.Add(slotPc);
                    result.PoolsToRewriteToBankReg.Add(pool5555);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasIncomingBranchInto(Dictionary<int, List<int>> branchSources, int defPc, int storePc)
    {
        foreach (var (tgt, srcs) in branchSources)
        {
            if (tgt > defPc && tgt <= storePc && srcs.Any(src => src < defPc || src >= storePc))
                return true;
        }
        return false;
    }

    private static List<ByteEdit>? TryBuildSectorErasePatch(
        ReadOnlySpan<byte> rom,
        int fnStart,
        int codeEnd,
        int startPc,
        int eraseStorePc,
        int baseReg,
        int offsetReg,
        bool isIdxReg,
        Dictionary<int, List<int>> branchSources)
    {
        // 找到 eraseStorePc 之后的轮询循环末尾（ldr/ldrb -> cmp #0xFF -> beq -> subs -> bne -> [b timeout]）。
        int endPc = eraseStorePc + 2;
        if (endPc + 2 <= codeEnd)
        {
            // 若紧跟 movs rCnt, rTimeout; ldrb rTmp, [rBase, rOff]; cmp rTmp, #0xFF; beq +n; subs rCnt, #1; bne -n; [b timeout]
            int p = endPc;
            int scanLimit = Math.Min(codeEnd, eraseStorePc + 0x20);
            int pollBranchEnd = -1;
            while (p + 2 <= scanLimit)
            {
                ushort ins = ReadU16(rom, p);
                // beq.n forward（轮询成功出口）
                if ((ins & 0xFF00) == 0xD000)
                {
                    int target = p + 4 + ((sbyte)(ins & 0xFF) * 2);
                    if (target > p && target <= scanLimit + 8)
                    {
                        pollBranchEnd = target;
                        break;
                    }
                }
                p += 2;
            }
            if (pollBranchEnd > endPc) endPc = pollBranchEnd;
        }

        // 守卫：不允许外部跳转直接跳进将被覆写的区间内部（内部轮询回边允许）。
        foreach (var (tgt, srcs) in branchSources)
        {
            if (tgt > startPc && tgt < endPc && srcs.Any(src => src < startPc || src >= endPc))
                return null;
        }

        // 识别从 startPc 到 eraseStorePc 之间的穿插指令（非 0x0E005555/0x0E002AAA/0xAA/0x55/0x80/0x30 相关指令），
        // 决定哪些必须在 4K 填充循环之前执行（例如加载 SRAM 基址 baseReg）、哪些在之后执行（例如加载外部后续需要的寄存器）。
        var preIns = new List<ushort>();
        var postIns = new List<ushort>();
        int writtenRegs = 0;

        for (int p = startPc; p < eraseStorePc; p += 2)
        {
            ushort ins = ReadU16(rom, p);
            // 跳过对 0x0E005555/0x0E002AAA 的 strb（cmd write）
            if ((ins & 0xF800) == 0x7000) continue;
            // ldr rD, [pc, #imm]：若目标是 0x0E005555/0x0E002AAA，丢弃
            if ((ins & 0xF800) == 0x4800)
            {
                int rd = (ins >> 8) & 7;
                int litOff = ((p + 4) & ~3) + (ins & 0xFF) * 4;
                if (litOff + 4 <= rom.Length)
                {
                    uint val = ReadU32(rom, litOff);
                    if (val is CmdAddr1 or CmdAddr2) continue;
                }
                if (rd == baseReg)
                {
                    preIns.Add(ins);
                    writtenRegs |= 1 << rd;
                }
                else if (IsRegReadAfterStoreBeforeRedef(rom, endPc, codeEnd, rd, []))
                {
                    postIns.Add(ins);
                    writtenRegs |= 1 << rd;
                }
                continue;
            }
            // ldr rD, [sp, #imm]
            if ((ins & 0xF800) == 0x9800)
            {
                int rd = (ins >> 8) & 7;
                if (rd == baseReg)
                {
                    preIns.Add(ins);
                    writtenRegs |= 1 << rd;
                }
                else if (IsRegReadAfterStoreBeforeRedef(rom, endPc, codeEnd, rd, []))
                {
                    postIns.Add(ins);
                    writtenRegs |= 1 << rd;
                }
            }
        }

        // 选取 3 个不与 baseReg 和 offsetReg 冲突的低寄存器作 scratch。
        var scratch = new List<int>();
        for (int r = 0; r <= 7 && scratch.Count < 3; r++)
        {
            if (r == baseReg || (isIdxReg && r == offsetReg)) continue;
            scratch.Add(r);
        }
        if (scratch.Count < 3) return null;

        int rPtr = scratch[0];
        int rCnt = scratch[1];
        int rVal = scratch[2];

        // 组装 20 B 4 KiB 填 0xFF 循环（含 push/pop 保护 scratch）。
        ushort pushMask = (ushort)(0xB400 | (1 << rPtr) | (1 << rCnt) | (1 << rVal));
        ushort popMask = (ushort)(0xBC00 | (1 << rPtr) | (1 << rCnt) | (1 << rVal));
        ushort initPtr = isIdxReg
            ? (ushort)(0x1800 | (offsetReg << 6) | (baseReg << 3) | rPtr) // adds rPtr, rBase, rOff
            : (ushort)(0x0000 | (baseReg << 3) | rPtr);                    // movs rPtr, rBase
        ushort mov10 = (ushort)(0x2000 | (rCnt << 8) | 0x10);              // movs rCnt, #0x10
        ushort lsl8 = (ushort)(0x0200 | (rCnt << 3) | rCnt);               // lsls rCnt, rCnt, #8
        ushort movFF = (ushort)(0x2000 | (rVal << 8) | 0xFF);              // movs rVal, #0xFF
        ushort strb = (ushort)(0x7000 | (rPtr << 3) | rVal);               // strb rVal, [rPtr]
        ushort add1 = (ushort)(0x3000 | (rPtr << 8) | 1);                  // adds rPtr, #1
        ushort sub1 = (ushort)(0x3800 | (rCnt << 8) | 1);                  // subs rCnt, #1
        ushort bne = 0xD1FB;                                                // bne -6 (to strb)

        // 若 preIns 中含有 PC-relative ldr，需要按新位置重编码，当前仅 Diablo 等使用 sp-relative ldr，直接校验。
        int totalBytes = (preIns.Count + 10 + postIns.Count) * 2;
        int availBytes = endPc - startPc;
        if (totalBytes > availBytes) return null;

        byte[] patch = new byte[availBytes];
        int cur = 0;
        void Emit(ushort h)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan(cur), h);
            cur += 2;
        }

        // preIns（必须在填充循环前执行，如 ldr rBase, [sp, #88]）
        foreach (ushort h in preIns) Emit(h);
        // 20 B 4 KiB 填 0xFF 循环
        Emit(pushMask);
        Emit(initPtr);
        Emit(mov10);
        Emit(lsl8);
        Emit(movFF);
        Emit(strb);
        Emit(add1);
        Emit(sub1);
        Emit(bne);
        Emit(popMask);
        // postIns（在循环后恢复被擦除命令区间穿插加载的外部存活寄存器，如 ldr r5, [sp, #68]）
        foreach (ushort h in postIns) Emit(h);
        // 剩余全部填 Thumb NOP
        while (cur < availBytes) Emit(ThumbNop);

        return [new ByteEdit(startPc, patch)];
    }

    private static bool IsSeq(List<CmdWrite> writes, int start, params (bool IsCmd1, byte Val)[] expected)
    {
        for (int k = 0; k < expected.Length; k++)
        {
            if (writes[start + k].IsCmd1 != expected[k].IsCmd1 || writes[start + k].Value != expected[k].Val)
                return false;
        }
        return true;
    }

    private static bool HasAppliedLayer2Signature(ReadOnlySpan<byte> rom)
    {
        // 检测本引擎生成的 4 KiB 0xFF 填充特征：movs rCnt, #0x10; lsls rCnt, #8; movs rVal, #0xFF; strb rVal, [rPtr]; adds rPtr, #1; subs rCnt, #1; bne -6
        // 外加邻近存在被改写为 0x09000000 的常量池或 movs rX, #0x90; lsls rX, #20。
        for (int p = 0xC0; p <= rom.Length - 16; p += 2)
        {
            ushort i0 = ReadU16(rom, p);
            if ((i0 & 0xF8FF) != 0x2010) continue; // movs rCnt, #0x10
            int rCnt = (i0 >> 8) & 7;
            if (ReadU16(rom, p + 2) != (0x0200 | (rCnt << 3) | rCnt)) continue; // lsls rCnt, #8
            ushort i2 = ReadU16(rom, p + 4);
            if ((i2 & 0xF8FF) != 0x20FF) continue; // movs rVal, #0xFF
            int rVal = (i2 >> 8) & 7;
            ushort i3 = ReadU16(rom, p + 6);
            if ((i3 & 0xFFC7) != (0x7000 | rVal)) continue; // strb rVal, [rPtr]
            int rPtr = (i3 >> 3) & 7;
            if (ReadU16(rom, p + 8) != (0x3000 | (rPtr << 8) | 1)) continue;  // adds rPtr, #1
            if (ReadU16(rom, p + 10) != (0x3800 | (rCnt << 8) | 1)) continue; // subs rCnt, #1
            if (ReadU16(rom, p + 12) != 0xD1FB) continue;                     // bne -6

            int winStart = Math.Max(0xC0, p - 0x400);
            int winEnd = Math.Min(rom.Length - 4, p + 0x400);
            for (int q = (winStart + 3) & ~3; q <= winEnd; q += 4)
            {
                if (ReadU32(rom, q) == SramBankReg) return true;
            }
        }
        return false;
    }

}
