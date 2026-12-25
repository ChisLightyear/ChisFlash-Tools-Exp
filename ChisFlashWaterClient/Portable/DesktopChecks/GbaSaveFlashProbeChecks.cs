using ChisFlashWaterClient;

internal static class GbaSaveFlashProbeChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // GBA 存档 FLASH ID 硬件探测（JEDEC 0x5555=0xAA -> 0x2AAA=0x55 -> 0x5555=0x90 -> 退出 0xF0）
        var mxFlashBus = new FakeGbaSaveFlashProbeBus(0xC2, 0x09);
        var mxProbe = new GbaSaveFlashProbe(mxFlashBus).Detect();
        check(mxProbe is { FlashId: 0xC209, SizeBytes: 0x20000 } && !mxFlashBus.InIdMode,
            "GBA Macronix 128K FLASH ID 探测或退出 ID 模式异常。");
        var sstFlashBus = new FakeGbaSaveFlashProbeBus(0xBF, 0xD4);
        var sstProbe = new GbaSaveFlashProbe(sstFlashBus).Detect();
        check(sstProbe is { FlashId: 0xBFD4, SizeBytes: 0x10000 } && !sstFlashBus.InIdMode,
            "GBA SST 64K FLASH ID 探测或退出 ID 模式异常。");

        foreach (string code in new[] { "BPEE", "BPRE", "AX4E", "V49E", "RZWE", "U3IE", "B69J" })
            check(!OfficialCartridgeDetector.ShouldProbeGbaSaveFlash(false, code), $"快速识别不应探测存档：{code}");
        foreach (string code in new[] { "V49E", "RZWE", "U3IE", "B69J" })
            check(!OfficialCartridgeDetector.ShouldProbeGbaSaveFlash(true, code), $"非 FLASH 策略不应探测存档：{code}");
        foreach (string code in new[] { "BPEE", "BPRE", "AX4E" })
            check(OfficialCartridgeDetector.ShouldProbeGbaSaveFlash(true, code), $"完整分析应保留硬件识别：{code}");

        foreach (byte value in new byte[] { 0, 0xFF, 0x5A })
        {
            var ram = new RamBus();
            ram.Data[4] = value;
            // 即使原存档开头恰好像 FLASH ID，也必须先识别可直接写入的 RAM。
            ram.Data[0] = 0xC2;
            ram.Data[1] = 0x09;
            byte[] before = ram.Data.ToArray();
            check(new GbaSaveFlashProbe(ram).Detect() is null && ram.Data.SequenceEqual(before) &&
                ram.Writes.SequenceEqual(new uint[] { 4, 4 }), $"SRAM/FRAM 原值 {value:X2} 恢复失败或收到 FLASH 命令。");
        }

        var missing = new RamBus { FailRead = 1 };
        check(new GbaSaveFlashProbe(missing).Detect() is null && missing.Writes.Count == 0, "原值读取失败后仍写入。");
        foreach (var ram in new[] { new RamBus { FailRead = 2 }, new RamBus { FailWrite = 1 } })
        {
            byte[] before = ram.Data.ToArray();
            check(new GbaSaveFlashProbe(ram).Detect() is null && ram.Data.SequenceEqual(before) &&
                ram.Writes.Count == 2, "测试读失败或写入丢 ACK 后未恢复原值。");
        }
        var interrupted = new RamBus { ThrowRead = 2 };
        byte original = interrupted.Data[4];
        try { new GbaSaveFlashProbe(interrupted).Detect(); }
        catch (TimeoutException) { }
        check(interrupted.Writes.Count == 2 && interrupted.Data[4] == original, "通信异常后测试字节未恢复。");

        // 地址 4 忽略写入，其他地址仍像 RAM 一样响应。覆盖误入 JEDEC 流程的情况。
        foreach (int failRead in new[] { 0, 3, 4, 5, 6 })
        {
            var ram = new RamBus { IgnoreTestWrite = true, FailRead = failRead };
            byte[] before = ram.Data.ToArray();
            check(new GbaSaveFlashProbe(ram).Detect() is null && ram.Data.SequenceEqual(before) &&
                (failRead is 0 or 6 ? ram.Writes.Count > 2 : ram.Writes.Count == 2),
                $"未知 ID 或第 {failRead} 次读取失败时未保护命令地址。");
        }
        foreach (int failWrite in new[] { 3, 4, 5 })
        {
            var ram = new RamBus { IgnoreTestWrite = true, FailWrite = failWrite };
            byte[] before = ram.Data.ToArray();
            check(new GbaSaveFlashProbe(ram).Detect() is null && ram.Data.SequenceEqual(before),
                $"第 {failWrite} 次写命令丢 ACK 时未恢复。");
        }
        foreach (int failWrite in new[] { 2, 6, 10 })
        {
            var ram = new RamBus { IgnoreTestWrite = true, FailWrite = failWrite };
            bool reported = false;
            try { new GbaSaveFlashProbe(ram).Detect(); }
            catch (GbaSaveRestoreException) { reported = true; }
            check(reported && ram.Writes.Count == (failWrite == 2 ? 2 : 12), "恢复失败被吞掉或后续恢复被短路。");
        }

        var wrongType = new RamBus();
        byte[] saved = wrongType.Data.ToArray();
        bool refused = false;
        try { new GbaSaveFlashProbe(wrongType).RequireFlashForTransfer(0xC209); }
        catch (IOException) { refused = true; }
        check(refused && wrongType.Data.SequenceEqual(saved) && wrongType.Writes.Count == 2,
            "误选 FLASH 时未在切页和擦除前停止。");
        var flash = new FakeGbaSaveFlashProbeBus(0xC2, 0x09);
        var chip = new GbaSaveFlashProbe(flash).RequireFlashForTransfer(null);
        check(chip.FlashId == 0xC209 && chip.SizeBytes == 0x20000 && !flash.InIdMode, "传输前未确认 FLASH。");
        refused = false;
        try { new GbaSaveFlashProbe(flash).RequireFlashForTransfer(0xBFD4); }
        catch (IOException) { refused = true; }
        check(refused && !flash.InIdMode, "换卡后仍接受旧 FLASH ID。");
    }

    private sealed class RamBus : IGbaSaveFlashProbeBus
    {
        internal byte[] Data { get; } = Enumerable.Range(0, 32768).Select(i => (byte)(i * 7 + 19)).ToArray();
        internal List<uint> Writes { get; } = [];
        internal bool IgnoreTestWrite { get; init; }
        internal int FailRead { get; init; }
        internal int ThrowRead { get; init; }
        internal int FailWrite { get; init; }
        private int reads;

        public bool TryReadRamBytes(uint address, Span<byte> destination)
        {
            reads++;
            if (reads == ThrowRead) throw new TimeoutException();
            if (reads == FailRead) return false;
            Data.AsSpan((int)address, destination.Length).CopyTo(destination);
            return true;
        }

        public bool TryWriteRamByte(uint address, byte value)
        {
            Writes.Add(address);
            if (!IgnoreTestWrite || address != 4) Data[address] = value;
            return Writes.Count != FailWrite;
        }
    }

    private sealed class FakeGbaSaveFlashProbeBus(byte manufacturer, byte device) : IGbaSaveFlashProbeBus
    {
        private int step;
        public bool InIdMode { get; private set; }

        public bool TryWriteRamByte(uint address, byte value)
        {
            if (value == 0xF0) { InIdMode = false; step = 0; return true; }
            if (address == 0x5555 && value == 0xAA) { step = 1; return true; }
            if (step == 1 && address == 0x2AAA && value == 0x55) { step = 2; return true; }
            if (step == 2 && address == 0x5555 && value == 0x90) { InIdMode = true; step = 0; return true; }
            step = 0;
            return true;
        }

        public bool TryReadRamBytes(uint address, Span<byte> destination)
        {
            if (!InIdMode || address != 0 || destination.Length < 2) { destination.Fill(0xFF); return true; }
            destination[0] = manufacturer;
            destination[1] = device;
            return true;
        }
    }
}
