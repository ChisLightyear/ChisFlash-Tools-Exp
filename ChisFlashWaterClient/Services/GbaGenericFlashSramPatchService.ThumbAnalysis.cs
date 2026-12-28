using System.Buffers.Binary;
using System.Text;

namespace ChisFlashWaterClient.Services;

internal static partial class GbaGenericFlashSramPatchService
{
    private enum ValKind { Unknown, Const, StackSlot, FlashBase, Cmd1, Cmd2 }

    private readonly record struct SymVal(ValKind Kind, uint Value)
    {
        public static SymVal Unknown => new(ValKind.Unknown, 0);
        public static SymVal FromConst(uint v) => new(ValKind.Const, v);
        public static SymVal FromStack(int slot) => new(ValKind.StackSlot, (uint)slot);
        public static SymVal FromCmd1(int poolOff) => new(ValKind.Cmd1, (uint)poolOff);
        public static SymVal FromCmd2(int poolOff) => new(ValKind.Cmd2, (uint)poolOff);
        public static SymVal FlashBase => new(ValKind.FlashBase, GbaGenericFlashSramPatchService.FlashBase);
    }

    private sealed class SymState
    {
        public SymVal[] Regs = new SymVal[16];
        public int[] RegDefPc = new int[16];
        public int[] RegPoolLit = new int[16];
        public Dictionary<int, SymVal> Stack = new();
        public Dictionary<int, int> StackDefPc = new();
        public Stack<int> PushStack = new();

        public SymState()
        {
            Array.Fill(Regs, SymVal.Unknown);
            Array.Fill(RegDefPc, -1);
            Array.Fill(RegPoolLit, -1);
        }

        public SymState Clone()
        {
            var c = new SymState
            {
                Regs = (SymVal[])Regs.Clone(),
                RegDefPc = (int[])RegDefPc.Clone(),
                RegPoolLit = (int[])RegPoolLit.Clone(),
                Stack = new Dictionary<int, SymVal>(Stack),
                StackDefPc = new Dictionary<int, int>(StackDefPc),
                PushStack = new Stack<int>(PushStack.Reverse())
            };
            return c;
        }

        public void SetReg(int r, SymVal v, int defPc, int poolLit = -1)
        {
            if ((uint)r >= 15) return;
            Regs[r] = v;
            RegDefPc[r] = defPc;
            RegPoolLit[r] = poolLit;
        }

        public void MergeFrom(SymState other)
        {
            for (int r = 0; r < 15; r++)
            {
                if (Regs[r] != other.Regs[r])
                {
                    // 保守合并：若一边是 Unknown 而另一边有值，且来自后继回边，保持 Unknown 以防误判；仅保留相同语义值。
                    Regs[r] = SymVal.Unknown;
                    RegDefPc[r] = -1;
                    RegPoolLit[r] = -1;
                }
            }
            var keys = Stack.Keys.ToList();
            foreach (int k in keys)
            {
                if (!other.Stack.TryGetValue(k, out var ov) || ov != Stack[k])
                {
                    Stack.Remove(k);
                    StackDefPc.Remove(k);
                }
            }
        }
    }

    private static int StepSimpleInstruction(
        ReadOnlySpan<byte> rom,
        int pc,
        ushort ins,
        SymState st,
        List<CmdPool> pools,
        out CmdWrite? cmdWrite,
        out bool isFlashStore,
        out int flashStoreBase,
        out int flashStoreOffOrImm,
        out bool flashStoreIsReg,
        out (int DstReg, int BaseReg, int ImmOff, SymVal BaseSym)? flashLoad)
    {
        cmdWrite = null;
        isFlashStore = false;
        flashStoreBase = -1;
        flashStoreOffOrImm = 0;
        flashStoreIsReg = false;
        flashLoad = null;
        int usedPoolOff = -1;

        // LDR Rd, [PC, #imm*4]
        if ((ins & 0xF800) == 0x4800)
        {
            int rd = (ins >> 8) & 7;
            int litOff = ((pc + 4) & ~3) + (ins & 0xFF) * 4;
            if (litOff + 4 <= rom.Length)
            {
                uint val = ReadU32(rom, litOff);
                usedPoolOff = litOff;
                if (val == CmdAddr1 && pools.Any(p => p.Pool5555 == litOff))
                    st.SetReg(rd, SymVal.FromCmd1(litOff), pc, litOff);
                else if (val == CmdAddr2 && pools.Any(p => p.Pool2AAA == litOff))
                    st.SetReg(rd, SymVal.FromCmd2(litOff), pc, litOff);
                else if (val == FlashBase)
                    st.SetReg(rd, SymVal.FlashBase, pc, litOff);
                else if (val == FlashBase + 1)
                    st.SetReg(rd, new SymVal(ValKind.FlashBase, FlashBase + 1), pc, litOff);
                else
                    st.SetReg(rd, SymVal.FromConst(val), pc, litOff);
            }
            else st.SetReg(rd, SymVal.Unknown, pc);
            return usedPoolOff;
        }

        // MOVS Rd, #imm8
        if ((ins & 0xF800) == 0x2000)
        {
            int rd = (ins >> 8) & 7;
            st.SetReg(rd, SymVal.FromConst((uint)(ins & 0xFF)), pc);
            return -1;
        }

        // ADDS Rd, #imm8 / SUBS Rd, #imm8
        if ((ins & 0xF000) == 0x3000)
        {
            int rd = (ins >> 8) & 7;
            uint imm = (uint)(ins & 0xFF);
            if (st.Regs[rd].Kind == ValKind.Const)
            {
                uint v = (ins & 0x0800) == 0 ? st.Regs[rd].Value + imm : st.Regs[rd].Value - imm;
                st.SetReg(rd, SymVal.FromConst(v), pc);
            }
            else if (st.Regs[rd].Kind == ValKind.FlashBase)
            {
                uint v = (ins & 0x0800) == 0 ? st.Regs[rd].Value + imm : st.Regs[rd].Value - imm;
                if (v is >= FlashBase and < FlashBase + 0x10000)
                    st.SetReg(rd, new SymVal(ValKind.FlashBase, v), pc);
                else
                    st.SetReg(rd, SymVal.Unknown, pc);
            }
            else st.SetReg(rd, SymVal.Unknown, pc);
            return -1;
        }

        // LSLS / LSRS Rd, Rm, #imm5 (注意：lsls rd, rm, #0 即 movs rd, rm！)
        if ((ins & 0xF000) == 0x0000)
        {
            int rd = ins & 7;
            int rm = (ins >> 3) & 7;
            int imm = (ins >> 6) & 0x1F;
            bool isLsr = (ins & 0x0800) != 0;
            if (!isLsr && imm == 0)
            {
                st.SetReg(rd, st.Regs[rm], st.RegDefPc[rm], st.RegPoolLit[rm]);
            }
            else if (st.Regs[rm].Kind == ValKind.Const)
            {
                uint v = isLsr ? (imm == 0 ? 0 : st.Regs[rm].Value >> imm) : (st.Regs[rm].Value << imm);
                if (v == FlashBase)
                    st.SetReg(rd, SymVal.FlashBase, st.RegDefPc[rm]); // 保留 movs #0xE0 的起始 PC
                else
                    st.SetReg(rd, SymVal.FromConst(v), pc);
            }
            else st.SetReg(rd, SymVal.Unknown, pc);
            return -1;
        }

        // ADDS/SUBS Rd, Rn, Rm
        if ((ins & 0xF800) == 0x1800)
        {
            int rd = ins & 7;
            int rn = (ins >> 3) & 7;
            int rm = (ins >> 6) & 7;
            if ((ins & 0x0400) == 0 && (st.Regs[rn].Kind == ValKind.FlashBase || st.Regs[rm].Kind == ValKind.FlashBase))
                st.SetReg(rd, SymVal.FlashBase, pc);
            else
                st.SetReg(rd, SymVal.Unknown, pc);
            return -1;
        }

        // ADD Rd, Rn, #imm3 / SUB Rd, Rn, #imm3
        if ((ins & 0xF800) == 0x1C00)
        {
            int rd = ins & 7;
            int rn = (ins >> 3) & 7;
            uint imm = (uint)((ins >> 6) & 7);
            if (imm == 0)
            {
                // MOV Rd, Rn (Thumb-1 adds rd, rn, #0)
                st.SetReg(rd, st.Regs[rn], st.RegDefPc[rn], st.RegPoolLit[rn]);
            }
            else if (st.Regs[rn].Kind == ValKind.Const)
            {
                uint v = (ins & 0x0200) == 0 ? st.Regs[rn].Value + imm : st.Regs[rn].Value - imm;
                st.SetReg(rd, SymVal.FromConst(v), pc);
            }
            else if (st.Regs[rn].Kind == ValKind.FlashBase)
            {
                uint v = (ins & 0x0200) == 0 ? st.Regs[rn].Value + imm : st.Regs[rn].Value - imm;
                if (v is >= FlashBase and < FlashBase + 0x10000)
                    st.SetReg(rd, new SymVal(ValKind.FlashBase, v), pc);
                else
                    st.SetReg(rd, SymVal.Unknown, pc);
            }
            else st.SetReg(rd, SymVal.Unknown, pc);
            return -1;
        }

        // High-register MOV Rd, Rm (0x4600..0x46FF)
        if ((ins & 0xFF00) == 0x4600)
        {
            int rd = (ins & 7) | ((ins & 0x80) >> 4);
            int rm = ((ins >> 3) & 7) | ((ins & 0x40) >> 3);
            if (rd != rm)
                st.SetReg(rd, st.Regs[rm], st.RegDefPc[rm], st.RegPoolLit[rm]);
            return -1;
        }

        // High-register ADD Rd, Rm (0x4400..0x44FF)
        if ((ins & 0xFF00) == 0x4400)
        {
            int rd = (ins & 7) | ((ins & 0x80) >> 4);
            int rm = ((ins >> 3) & 7) | ((ins & 0x40) >> 3);
            if (st.Regs[rd].Kind == ValKind.FlashBase || st.Regs[rm].Kind == ValKind.FlashBase)
                st.SetReg(rd, SymVal.FlashBase, pc);
            else
                st.SetReg(rd, SymVal.Unknown, pc);
            return -1;
        }

        // STR Rd, [sp, #imm*4]
        if ((ins & 0xF800) == 0x9000)
        {
            int rd = (ins >> 8) & 7;
            int slot = (ins & 0xFF) * 4;
            st.Stack[slot] = st.Regs[rd];
            st.StackDefPc[slot] = pc;
            return -1;
        }

        // LDR Rd, [sp, #imm*4]
        if ((ins & 0xF800) == 0x9800)
        {
            int rd = (ins >> 8) & 7;
            int slot = (ins & 0xFF) * 4;
            if (st.Stack.TryGetValue(slot, out var sv))
                st.SetReg(rd, sv, pc);
            else
                st.SetReg(rd, SymVal.Unknown, pc);
            return -1;
        }

        // PUSH {rlist} (忽略 LR 位)
        if ((ins & 0xFE00) == 0xB400)
        {
            for (int r = 7; r >= 0; r--)
                if ((ins & (1 << r)) != 0) st.PushStack.Push(r);
            return -1;
        }

        // POP {rlist} (单寄存器拷贝如 push {r5}; pop {r2}!)
        if ((ins & 0xFE00) == 0xBC00)
        {
            int poppedRegs = ins & 0xFF;
            if (System.Numerics.BitOperations.PopCount((uint)poppedRegs) == 1 && st.PushStack.Count > 0)
            {
                int srcR = st.PushStack.Pop();
                int dstR = System.Numerics.BitOperations.TrailingZeroCount((uint)poppedRegs);
                st.SetReg(dstR, st.Regs[srcR], st.RegDefPc[srcR], st.RegPoolLit[srcR]);
            }
            else
            {
                for (int r = 0; r < 8; r++)
                {
                    if ((poppedRegs & (1 << r)) != 0)
                    {
                        if (st.PushStack.Count > 0) st.PushStack.Pop();
                        st.SetReg(r, SymVal.Unknown, pc);
                    }
                }
            }
            return -1;
        }

        // STRB Rd, [Rn, #imm5]
        if ((ins & 0xF800) == 0x7000)
        {
            int rd = ins & 7;
            int rn = (ins >> 3) & 7;
            int imm = (ins >> 6) & 0x1F;
            var baseVal = st.Regs[rn];
            if (imm == 0 && baseVal.Kind is ValKind.Cmd1 or ValKind.Cmd2 && st.Regs[rd].Kind == ValKind.Const)
            {
                bool isCmd1 = baseVal.Kind == ValKind.Cmd1;
                cmdWrite = new CmdWrite(
                    pc, isCmd1, (byte)st.Regs[rd].Value, rn, (int)baseVal.Value,
                    st.RegDefPc[rn], rd, st.RegDefPc[rd], -1, false);
            }
            else if (baseVal.Kind == ValKind.FlashBase)
            {
                isFlashStore = true;
                flashStoreBase = rn;
                flashStoreOffOrImm = imm;
                flashStoreIsReg = false;
            }
            return -1;
        }

        // STRB Rd, [Rn, Rm]
        if ((ins & 0xFE00) == 0x5400)
        {
            int rd = ins & 7;
            int rn = (ins >> 3) & 7;
            int rm = (ins >> 6) & 7;
            if (st.Regs[rn].Kind == ValKind.FlashBase)
            {
                isFlashStore = true;
                flashStoreBase = rn;
                flashStoreOffOrImm = rm;
                flashStoreIsReg = true;
            }
            else if (st.Regs[rm].Kind == ValKind.FlashBase)
            {
                isFlashStore = true;
                flashStoreBase = rm;
                flashStoreOffOrImm = rn;
                flashStoreIsReg = true;
            }
            return -1;
        }

        // LDRB Rd, [Rn, #imm5]（在覆盖 Rd 之前记录对 FlashBase 的读取，以支持 ldrb r0, [r0, #1]！）
        if ((ins & 0xF800) == 0x7800)
        {
            int rd = ins & 7;
            int rn = (ins >> 3) & 7;
            int imm = (ins >> 6) & 0x1F;
            if (st.Regs[rn].Kind == ValKind.FlashBase)
                flashLoad = (rd, rn, imm, st.Regs[rn]);
            st.SetReg(rd, SymVal.Unknown, pc);
            return -1;
        }

        // 其余常见会写低寄存器的指令：保守置 Unknown。
        if ((ins & 0xF800) is 0x4000 or 0x5800 or 0x5C00 or 0x6800 or 0x8800)
        {
            st.SetReg(ins & 7, SymVal.Unknown, pc);
        }
        else if ((ins & 0xF800) == 0xA000 || (ins & 0xF800) == 0xA800)
        {
            st.SetReg((ins >> 8) & 7, SymVal.Unknown, pc);
        }

        return -1;
    }

    #region 辅助函数：常量池搜索、活跃性分析、指令编码

    private static List<int> FindAllLdrRefsToPool(ReadOnlySpan<byte> rom, int pool5555, int pool2AAA)
    {
        var list = new List<int>();
        list.AddRange(FindLdrRefsToSingleWord(rom, pool5555));
        list.AddRange(FindLdrRefsToSingleWord(rom, pool2AAA));
        list.Sort();
        return list;
    }

    private static List<int> FindLdrRefsToSingleWord(ReadOnlySpan<byte> rom, int poolWordOff)
    {
        var list = new List<int>();
        int start = Math.Max(0xC0, poolWordOff - LiteralBackoffBytes);
        for (int p = start; p < poolWordOff; p += 2)
        {
            ushort ins = ReadU16(rom, p);
            if ((ins & 0xF800) != 0x4800) continue;
            int target = ((p + 4) & ~3) + (ins & 0xFF) * 4;
            if (target == poolWordOff && !IsLikelyArm32Code(rom, p)) list.Add(p);
        }
        return list;
    }

    private static bool IsLikelyArm32Code(ReadOnlySpan<byte> rom, int pc)
    {
        // ARMv4T Thumb-16 中 0xE800..0xEFFF 是未定义编码；在 ARM-32 中对应 LDM/STM/B/BL，不可能紧跟在合法 Thumb LDR 后。
        if ((pc & 3) == 0 && pc + 4 <= rom.Length)
        {
            uint w = ReadU32(rom, pc);
            if ((w >> 24) is >= 0xE8 and <= 0xEF) return true;
        }

        // 若附近 4 字节对齐字密集出现 0xE0xxxxxx..0xEBxxxxxx（ARM-32 无条件指令），判定为 ARM-32 代码区。
        int aligned = pc & ~3;
        int lo = Math.Max(0xC0, aligned - 8);
        int hi = Math.Min(rom.Length - 4, aligned + 12);
        int armLikeCount = 0;
        for (int q = lo; q <= hi; q += 4)
        {
            if ((ReadU32(rom, q) >> 24) is >= 0xE0 and <= 0xEB)
                armLikeCount++;
        }
        return armLikeCount >= 4;
    }

    private static int FindThumbFunctionStart(ReadOnlySpan<byte> rom, int fromPc, int maxBack)
    {
        int limit = Math.Max(0xC0, fromPc - maxBack);
        for (int p = fromPc & ~1; p >= limit; p -= 2)
        {
            ushort ins = ReadU16(rom, p);
            if ((ins & 0xFF00) == 0xB500) // push {..., lr}
                return p;
        }
        return -1;
    }

    private static int? TryFindLeafFunctionStart(ReadOnlySpan<byte> rom, int fromPc)
    {
        // GCC -O2 常生成无 push 的叶子函数（如 SwitchFlashBank），紧跟在前一函数的 bx rX / 0x0000 / 0x46C0 之后。
        int limit = Math.Max(0xC0, fromPc - 0x20);
        for (int p = (fromPc & ~1) - 2; p >= limit; p -= 2)
        {
            ushort ins = ReadU16(rom, p);
            if (ins is 0x0000 or ThumbNop)
            {
                if (p >= 2 && (ReadU16(rom, p - 2) & 0xFF87) == 0x4700)
                    return p + 2;
            }
            else if (IsThumbReturn(rom, p))
            {
                return p + 2;
            }
        }
        return null;
    }

    private static int FindFunctionCodeEnd(ReadOnlySpan<byte> rom, int fnStart, int maxPoolOff, List<CmdPool> pools)
    {
        int firstPool = pools.Min(x => Math.Min(x.Pool5555, x.Pool2AAA));
        int lastPoolRef = fnStart;
        foreach (var pool in pools)
        {
            foreach (int r in FindAllLdrRefsToPool(rom, pool.Pool5555, pool.Pool2AAA))
            {
                if (r >= fnStart && r < firstPool && r > lastPoolRef)
                    lastPoolRef = r;
            }
        }

        int minEnd = maxPoolOff + 4;
        int hardLimit = Math.Min(rom.Length, maxPoolOff + 0x200);
        int end = minEnd;
        int maxFwdTarget = fnStart;

        for (int p = fnStart; p < hardLimit - 2; p += 2)
        {
            if (IsInsidePool(p, pools)) { p += 2; continue; }
            ushort ins = ReadU16(rom, p);
            if (TryGetLocalBranchTarget(p, ins, fnStart, hardLimit, out int tgt, out _) && tgt > maxFwdTarget)
                maxFwdTarget = tgt;

            if (IsThumbReturn(rom, p) && maxFwdTarget <= p)
            {
                if (p >= lastPoolRef && p < firstPool)
                    return Math.Min(rom.Length, p + 2);
                if (p + 2 >= maxPoolOff)
                {
                    end = p + 2;
                    break;
                }
            }
        }
        return Math.Min(rom.Length, end);
    }

    private static bool IsInsidePool(int pc, List<CmdPool> pools)
    {
        foreach (var p in pools)
            if (pc == p.Pool5555 || pc == p.Pool2AAA) return true;
        return false;
    }

    private static bool TryGetLocalBranchTarget(
        int pc, ushort ins, int fnStart, int codeEnd, out int target, out bool isConditional)
    {
        target = -1;
        isConditional = false;
        if ((ins & 0xF800) == 0xE000) // B imm11
        {
            int imm = ins & 0x7FF;
            if ((imm & 0x400) != 0) imm -= 0x800;
            target = pc + 4 + imm * 2;
            isConditional = false;
            return target >= fnStart && target < codeEnd;
        }
        if ((ins & 0xF000) == 0xD000 && (ins & 0xFF00) is not (0xDF00 or 0xDE00)) // Bcc imm8
        {
            int imm = (sbyte)(ins & 0xFF);
            target = pc + 4 + imm * 2;
            isConditional = true;
            return target >= fnStart && target < codeEnd;
        }
        return false;
    }

    private static bool IsRegUnchangedBetween(ReadOnlySpan<byte> rom, int fromPc, int toPc, int reg, HashSet<int> nopPcs)
    {
        for (int p = fromPc; p < toPc; p += 2)
        {
            if (nopPcs.Contains(p)) continue;
            ushort ins = ReadU16(rom, p);
            if (DoesInstructionWriteReg(ins, reg)) return false;
        }
        return true;
    }

    private static bool IsRegReadBetween(ReadOnlySpan<byte> rom, int fromPc, int toPc, int reg, HashSet<int> nopPcs) =>
        IsRegReadBetweenExcept(rom, fromPc, toPc, reg, -1, nopPcs);

    private static bool IsRegReadBetweenExcept(ReadOnlySpan<byte> rom, int fromPc, int toPc, int reg, int exceptPc, HashSet<int> nopPcs)
    {
        for (int p = fromPc; p < toPc; p += 2)
        {
            if (p == exceptPc || nopPcs.Contains(p)) continue;
            ushort ins = ReadU16(rom, p);
            if (DoesInstructionReadReg(ins, reg)) return true;
            if (DoesInstructionWriteReg(ins, reg)) return false;
        }
        return false;
    }

    private static bool IsRegReadAfterStoreBeforeRedef(
        ReadOnlySpan<byte> rom, int fromPc, int codeEnd, int reg, List<CmdPool> pools, HashSet<int>? skipPcs = null)
    {
        // 通过 CFG 工作表覆盖条件分支与提前返回分支，避免在 `if (!ok) goto err;` 的无条件跳转处误判为死寄存器。
        var visited = new HashSet<int>();
        var work = new Queue<int>();
        work.Enqueue(fromPc);

        while (work.Count > 0)
        {
            int p = work.Dequeue();
            while (p >= fromPc && p < codeEnd)
            {
                if (!visited.Add(p)) break;
                if (IsInsidePool(p, pools)) { p += 4; continue; }
                if (skipPcs is not null && skipPcs.Contains(p)) { p += 2; continue; }

                ushort ins = ReadU16(rom, p);
                if (IsThumbReturn(rom, p))
                {
                    if (reg == 0) return true;
                    break;
                }
                if (TryGetLocalBranchTarget(p, ins, fromPc, codeEnd, out int target, out bool isConditional))
                {
                    if (isConditional)
                    {
                        if (target > p) work.Enqueue(target);
                        p += 2;
                        continue;
                    }
                    p = target;
                    continue;
                }
                if ((ins & 0xF800) == 0xE000) break; // 跳出 [fromPc, codeEnd) 范围
                // 跨过 BL 指令（32 位，调用后 r0-r3 被破坏）
                if ((ins & 0xF800) == 0xF000 && p + 4 <= codeEnd && (ReadU16(rom, p + 2) & 0xF800) == 0xF800)
                {
                    if (reg < 4) break;
                    p += 4;
                    continue;
                }
                if (DoesInstructionReadReg(ins, reg)) return true;
                if (DoesInstructionWriteReg(ins, reg)) break;
                p += 2;
            }
        }
        return false;
    }

    private static bool DoesInstructionWriteReg(ushort ins, int reg)
    {
        // MOVS/ADDS/SUBS/LDR PC/LDR SP/STR SP/ADR
        if ((ins & 0xF000) is 0x2000 or 0x3000) return ((ins >> 8) & 7) == reg;
        if ((ins & 0xF800) is 0x4800 or 0x9800 or 0xA000 or 0xA800) return ((ins >> 8) & 7) == reg;
        if ((ins & 0xF800) == 0x9000) return false; // STR [sp]
        // Shifts / Add / Sub / ALU / Loads
        if ((ins & 0xE000) == 0x0000) return (ins & 7) == reg;
        if ((ins & 0xF800) is 0x4000 or 0x5800 or 0x5C00 or 0x6800 or 0x7800 or 0x8800) return (ins & 7) == reg;
        if ((ins & 0xFF00) is 0x4600 or 0x4400) return ((ins & 7) | ((ins & 0x80) >> 4)) == reg;
        if ((ins & 0xFE00) == 0xBC00) return (ins & (1 << reg)) != 0; // POP
        return false;
    }

    private static bool DoesInstructionReadReg(ushort ins, int reg)
    {
        // MOVS / LDR PC / LDR SP 不读低寄存器
        if ((ins & 0xF800) is 0x2000 or 0x4800 or 0x9800 or 0xA000 or 0xA800) return false;
        // ADDS/SUBS Rd, #imm8 读 Rd
        if ((ins & 0xF000) == 0x3000) return ((ins >> 8) & 7) == reg;
        // STR Rd, [sp, #imm] 读 Rd
        if ((ins & 0xF800) == 0x9000) return ((ins >> 8) & 7) == reg;
        // Shifts / ADD Rd, Rn, Rm / ADD/SUB Rd, Rn, #imm3
        if ((ins & 0xF000) == 0x0000) return ((ins >> 3) & 7) == reg;
        if ((ins & 0xF800) == 0x1800) return ((ins >> 3) & 7) == reg || ((ins >> 6) & 7) == reg;
        if ((ins & 0xF800) == 0x1C00) return ((ins >> 3) & 7) == reg;
        // ALU reg-reg (0x4000..0x43FF)
        if ((ins & 0xFC00) == 0x4000) return (ins & 7) == reg || ((ins >> 3) & 7) == reg;
        // High-reg ADD / CMP / MOV
        if ((ins & 0xFF00) is 0x4400 or 0x4500)
            return ((ins & 7) | ((ins & 0x80) >> 4)) == reg || (((ins >> 3) & 7) | ((ins & 0x40) >> 3)) == reg;
        if ((ins & 0xFF00) == 0x4600)
            return (((ins >> 3) & 7) | ((ins & 0x40) >> 3)) == reg;
        // LDR/STR/LDRB/STRB/LDRH/STRH reg-offset
        if ((ins & 0xF000) == 0x5000)
            return ((ins >> 3) & 7) == reg || ((ins >> 6) & 7) == reg || ((ins & 0x0200) == 0 && (ins & 7) == reg);
        // LDR/STR/LDRB/STRB/LDRH/STRH imm-offset
        if ((ins & 0xE000) == 0x6000 || (ins & 0xF000) == 0x8000)
        {
            bool isStore = (ins & 0x0800) == 0;
            return ((ins >> 3) & 7) == reg || (isStore && (ins & 7) == reg);
        }
        // PUSH
        if ((ins & 0xFE00) == 0xB400) return (ins & (1 << reg)) != 0;
        // CMP #imm8
        if ((ins & 0xF800) == 0x2800) return ((ins >> 8) & 7) == reg;
        return false;
    }

    private static bool TryEncodeThumbLdrPc(int pc, int rd, int targetWordOff, out ushort ins)
    {
        ins = 0;
        int alignedPc = (pc + 4) & ~3;
        int delta = targetWordOff - alignedPc;
        if (delta < 0 || (delta & 3) != 0 || delta > 1020) return false;
        ins = (ushort)(0x4800 | (rd << 8) | (delta >> 2));
        return true;
    }

    private static int DecodeThumbBl(int pc, ushort high, ushort low)
    {
        int disp = ((high & 0x03FF) - (high & 0x0400)) * 4096 + (low & 0x07FF) * 2;
        return pc + 4 + disp;
    }

    private static bool IsBxLr(ushort ins) => ins == ThumbBxLr;
    private static bool IsPopPc(ushort ins) => (ins & 0xFF00) == 0xBD00;

    private static bool IsThumbReturn(ReadOnlySpan<byte> rom, int pc)
    {
        ushort ins = ReadU16(rom, pc);
        if (IsBxLr(ins) || IsPopPc(ins)) return true;
        if (pc >= 2 && (ins & 0xFF87) == 0x4700)
        {
            int reg = (ins >> 3) & 15;
            if (reg < 8)
            {
                ushort prev = ReadU16(rom, pc - 2);
                if ((prev & 0xFF00) == 0xBC00 && (prev & (1 << reg)) != 0)
                    return true;
            }
        }
        return false;
    }

    private static byte[] EncodeNop() => U16Bytes(ThumbNop);
    private static byte[] EncodeMovsImm(int rd, byte imm) => U16Bytes((ushort)(0x2000 | (rd << 8) | imm));
    private static byte[] U16Bytes(ushort v) => [(byte)(v & 0xFF), (byte)(v >> 8)];

    #endregion
}
