using ChisFlashWaterClient;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class OfficialGbaSaveChecks
{
    internal static void Run(Action<bool, string> check)
    {
        static OfficialGbaSavePlan Plan(string mode, ushort? id = null, int? bytes = null) =>
            OfficialGbaSavePlan.Create(new WaterCartScanResult
            {
                OfficialGbaHeader = new byte[192], DetectedOfficialLegacyMode = mode,
                DetectedGbaSaveFlashId = id, DetectedGbaSaveFlashBytes = bytes,
            }, mode);

        static byte[] RunIo(Bus bus, OfficialGbaSavePlan plan, byte[]? input = null, int size = 0) =>
            OfficialGbaSaveTransfer.Transfer(bus, plan, size, input);
        static bool Reject(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException)
            { return true; }
            return false;
        }

        var session = new Form1 { Confirm = _ => true };
        session.SelectProfile(Mode.OfficialGbaSram);
        check(Reject(session.EnsureWritableGbaRom), "正版 GBA 不应放行 NOR 写入或维护。");
        session.SelectProfile(Mode.BeggarFram);
        session.EnsureWritableGbaRom();

        var flash = Plan("OfficialGbaFlash");
        var rtc = Plan("OfficialGbaFlashRtc", 0xC209, 131072);
        check(rtc.Io.SupportsRtcFooter && !flash.Io.SupportsRtcFooter, "正版时钟卡的尾标策略不符。");
        foreach (int size in new[] { 0, 128, 65535, 65537, 131073, 262144 })
        {
            var bad = new Bus();
            check(Reject(() => RunIo(bad, flash, new byte[size])) && bad.RomReads == 0 && bad.Writes == 0,
                $"不合规 FLASH 文件 {size} 字节未在通信前拒绝。");
        }
        var changed = new Bus { DifferentHeader = true };
        check(Reject(() => RunIo(changed, flash, new byte[131072])) && changed.Writes == 0,
            "换卡后存档地址仍被写入。");
        var wrong = new Bus { Id = 0xBFD4 };
        check(Reject(() => RunIo(wrong, rtc)) && wrong.Erases == 0 && wrong.Banks.Count == 0,
            "换成另一种 FLASH 后仍切页。");
        check(Reject(() => RunIo(wrong, flash, new byte[131072])) && wrong.Erases == 0 && wrong.Banks.Count == 0,
            "快速识别后 128 KiB 文件写入 64 KiB 卡未被拦截。");
        check(Reject(() => RunIo(wrong, rtc, new byte[65536])), "实测容量优先级错误。");

        foreach (var (id, size) in new (ushort, int)[] { (0xBFD4, 65536), (0xC209, 131072), (0x1F3D, 65536) })
        {
            var bus = new Bus { Id = id };
            byte[] expected = bus.Memory[..size];
            byte[] actual = RunIo(bus, flash);
            check(actual.SequenceEqual(expected) && !bus.IdMode, $"FLASH {id:X4} 自动导出长度或内容错误。");
            check(size == 65536 ? bus.Banks.Count == 0 : bus.Banks.SequenceEqual(new[] { 0, 1 }), "FLASH 导出切页错误。");
            var input = Enumerable.Range(0, size).Select(i => (byte)(i / 4096 + 32)).ToArray();
            RunIo(bus, flash, input);
            check(bus.Memory.AsSpan(0, size).SequenceEqual(input), $"FLASH {id:X4} 写入内容不符。");
            check(id == 0x1F3D ? bus.Erases == 0 && bus.AtmelPages == 512 : bus.Erases == size / 4096,
                $"FLASH {id:X4} 擦除或页编程方式不符。");
        }

        var reader = Plan("OfficialGbaFlash");
        "PSAE"u8.CopyTo(reader.Header.AsSpan(0xAC));
        var readerBus = new Bus { Header = reader.Header };
        byte[] calibration = readerBus.Memory[0xD000..0xF000];
        RunIo(readerBus, reader, new byte[131072]);
        check(readerBus.Erases == 30 && readerBus.Memory.AsSpan(0xD000, 8192).SequenceEqual(calibration)
            && readerBus.Memory[0x1D000] == 0, "e-Reader 必须只保留 bank 0 的校准区。");
        var failed = new Bus { FailEraseStatus = true };
        check(Reject(() => RunIo(failed, flash, new byte[131072])) && failed.Erases == 1 &&
            failed.Memory[0] == 0xFF, "擦除状态读取失败后仍然编程或继续擦除。");
        var sram = Plan("OfficialGbaSram");
        var memory = new Bus { IsRam = true };
        check(RunIo(memory, sram).SequenceEqual(memory.Memory[..32768]) && memory.Writes == 0,
            "SRAM 导出应直接读 32 KiB。");
        byte[] saved = new byte[32768];
        RunIo(memory, sram, saved);
        check(memory.Memory.AsSpan(0, 32768).SequenceEqual(saved) && memory.Banks.Count == 0, "SRAM 导入不应切页。");
        check(Reject(() => RunIo(memory, sram, new byte[32769])), "超长 SRAM 存档未拒绝。");

        var eeprom = Plan("OfficialGbaEeprom");
        foreach (int bytes in new[] { 512, 8192 })
        {
            var bus = new Bus { SmallEeprom = bytes == 512 };
            check(RunIo(bus, eeprom).Length == bytes, "EEPROM 位宽判定错误。");
            check(Reject(() => RunIo(bus, eeprom, new byte[bytes == 512 ? 8192 : 512])) && bus.Writes == 0,
                "与 EEPROM 容量不符时仍下发写命令。");
            byte[] data = Enumerable.Repeat((byte)0x37, bytes).ToArray();
            RunIo(bus, eeprom, data);
            check(RunIo(bus, eeprom, size: bytes).SequenceEqual(data), "EEPROM 读写内容不符。");
        }
        var empty = new Bus();
        Array.Fill(empty.Eeprom, (byte)0xFF);
        check(Reject(() => RunIo(empty, eeprom)) && RunIo(empty, eeprom, size: 512).Length == 512,
            "空白 EEPROM 未保留手选容量的导出路径。");
        var eeScan = new WaterCartScanResult
        {
            DetectedOfficialLegacyMode = "OfficialGbaEeprom",
            OfficialGbaHeader = new byte[192], DetectedGbaEepromBytes = 512,
        };
        var eePlan = OfficialGbaSavePlan.Create(eeScan, "OfficialGbaEeprom");
        check(OfficialCartridgeDetector.ResolveGbaOfficialMode(eeScan, "TEST") == "OfficialGbaEeprom" &&
            Reject(() => OfficialGbaSavePlan.Create(eeScan, "OfficialGbaSram")), "EEPROM 实测类型未参与策略选择。");
        check(Reject(() => RunIo(empty, eePlan, new byte[512])) && empty.Writes == 0,
            "原本可识别的 EEPROM 换成空白卡后仍执行写入。");
        check(Reject(() => RunIo(empty, eePlan, new byte[8192])) && empty.Writes == 0,
            "EEPROM 实测容量不一致时仍执行写入。");

        var dacs = Plan("OfficialGbaDacs8M");
        "NGC-HIKARU3"u8.CopyTo(dacs.Header.AsSpan(0xA0));
        "GHTJ"u8.CopyTo(dacs.Header.AsSpan(0xAC));
        dacs.Header[0xBD] = 0xB3;
        check(!OfficialCartridgeDetector.ShouldProbeGbaSaveFlash(true, "GHTJ", dacs.Header) &&
            OfficialCartridgeDetector.ResolveGbaOfficialMode(new WaterCartScanResult { OfficialGbaHeader = dacs.Header }, "GHTJ")
                == "OfficialGbaDacs8M", "DACS 不应进入存档 FLASH 探测。");
        dacs = Plan("OfficialGbaDacs8M");
        var dev = new Bus();
        check(RunIo(dev, dacs).Length == 0x100000, "DACS 导出应为完整 1 MiB。");
        var image = new byte[0x100000];
        RunIo(dev, dacs, image);
        check(dev.DacsErases.Count == 22 && dev.DacsErases[^1] == 0x1FFC000 &&
            dev.DacsPages == 127 && dev.DacsEnd == 0x1FFE000 && dev.DacsClosed, "DACS 扇区或只读尾区错误。");
        var unknown = new Bus { BadDacs = true };
        check(Reject(() => RunIo(unknown, dacs, image)) && unknown.DacsErases.Count == 0,
            "DACS 芯片 ID 不符时仍擦除。");
    }

    private sealed class Bus : IOfficialGbaBus
    {
        internal readonly byte[] Memory = Enumerable.Range(0, 131072).Select(i => (byte)(i / 4096 + 1)).ToArray();
        internal readonly byte[] Eeprom = Enumerable.Repeat((byte)0x5B, 8192).ToArray();
        internal bool IsRam, SmallEeprom, DifferentHeader, BadDacs, IdMode, DacsClosed, FailEraseStatus;
        internal byte[]? Header;
        internal ushort Id = 0xC209;
        internal int RomReads, Writes, Erases, AtmelPages, DacsPages;
        internal uint DacsEnd;
        internal List<int> Banks = [];
        internal List<uint> DacsErases = [];
        private bool selecting;
        private int bank;
        public bool SupportsAtmel => true;
        public bool SupportsDacsWrite => true;
        public byte[]? TransferByLink(byte[]? input, int expectedBytes, bool preserveCalibration) => null;

        public byte[] ReadRom(uint address, int length)
        {
            RomReads++;
            if (address == 0 && length == 192 && Header is not null) return Header.ToArray();
            if (address == 0 && length == 4 && !BadDacs) return [0xB0, 0, 0x9F, 0];
            if (length == 2) return [0x80, 0];
            var bytes = new byte[length];
            if (DifferentHeader) bytes[0] = 1;
            return bytes;
        }

        public bool TryWriteRamByte(uint address, byte value)
        {
            Writes++;
            if (IsRam) Memory[address] = value;
            else if (address == 0x5555 && value == 0x90) IdMode = true;
            else if (value == 0xF0) IdMode = false;
            else if (address == 0x5555 && value == 0xB0) selecting = true;
            else if (address == 0 && selecting) { Banks.Add(bank = value); selecting = false; }
            else if (value == 0x30 && address % 4096 == 0)
            {
                Erases++;
                Memory.AsSpan(bank * 65536 + (int)address, 4096).Fill(0xFF);
            }
            return true;
        }

        public bool TryReadRamBytes(uint address, Span<byte> destination)
        {
            if (FailEraseStatus && Erases > 0) return false;
            if (IdMode) { destination[0] = (byte)(Id >> 8); destination[1] = (byte)Id; }
            else Memory.AsSpan((int)address + bank * 65536, destination.Length).CopyTo(destination);
            return true;
        }

        public void WriteSram(uint address, ReadOnlySpan<byte> data) => data.CopyTo(Memory.AsSpan((int)address));
        public void ProgramFlash(uint address, byte[] data, bool atmel)
        {
            if (atmel && data.Length == 128) AtmelPages++;
            data.CopyTo(Memory, (int)address + bank * 65536);
        }
        public void ReadBlocks(bool is64K, uint startBlock, Span<byte> destination)
        {
            if (SmallEeprom && is64K) destination.Fill(0x11);
            else Eeprom.AsSpan((int)startBlock * 8, destination.Length).CopyTo(destination);
        }
        public void WriteBlocks(bool is64K, uint startBlock, ReadOnlySpan<byte> data)
        {
            Writes++;
            data.CopyTo(Eeprom.AsSpan((int)startBlock * 8));
        }

        public void RomCommands(params (uint Address, ushort Value)[] commands)
        {
            foreach (var command in commands)
                if (command.Value == 0x20) DacsErases.Add(command.Address);
        }
        public void BeginDacsWrite() { }
        public void ProgramDacs(uint address, byte[] data)
        {
            DacsPages++;
            DacsEnd = address + (uint)data.Length;
        }
        public void EndDacsWrite() => DacsClosed = true;
    }
}
