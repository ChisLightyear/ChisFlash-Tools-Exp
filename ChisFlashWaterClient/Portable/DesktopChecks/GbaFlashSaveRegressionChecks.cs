using System.Reflection;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class GbaFlashSaveRegressionChecks
{
    private sealed class FakeFlash128KTransport : ICartridgeBusTransport
    {
        public readonly byte[] Memory = new byte[0x20000];
        public readonly List<string> Events = [];
        public int CurrentBank;
        public int FlashProgramCalls;
        public int EraseStep; // 0 idle, 1 AA@5555, 2 55@2AAA, 3 cmd@5555
        public byte PendingCmd;
        public bool SkipBlankOnErase;
        public int CorruptVerifyAt = -1;
        public bool CorruptVerifyDone;

        public FakeFlash128KTransport()
        {
            Array.Fill(Memory, (byte)0x5A);
        }

        public ProgrammerModule? Programmer => ProgrammerModules.Beggar;
        public bool FramUsesRam => false;
        public bool SupportsWaterLinkCommands => false;
        public bool SupportsGbaEeprom => false;
        public bool SupportsGbaAtmelFlash => false;
        public bool SupportsGbaDacsWrite => false;
        public bool SupportsGbcMbc7Eeprom => false;
        public bool SupportsGbcMbc6FlashWrite => false;
        public byte? LastAckByte => WaterDeviceProtocol.AckOk;
        public bool LastAckTimedOut => false;
        public string DescribeLastAckFailure() => "OK";
        public void Open(bool c = false, bool p = false, bool b = false) { }
        public void Close() { }
        public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null) => true;
        public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = -1) { id = new byte[8]; return true; }
        public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs = -1)
        {
            if (wordAddress == 0x800000 && bytes.Length >= 2)
            {
                CurrentBank = bytes[0] & 1;
                Events.Add($"ROM_BANK:{CurrentBank}");
            }
            return true;
        }
        public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs) => true;
        public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = -1) => true;
        public bool TryEraseLegacyRomChip(int timeoutMs = -1) => true;
        public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = -1) => true;

        public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs)
        {
            if (bytes.Length == 1)
            {
                byte v = bytes[0];
                if (PendingCmd == 0xB0 && byteAddress == 0)
                {
                    CurrentBank = v & 1;
                    Events.Add($"BANK:{CurrentBank}");
                    PendingCmd = 0;
                    EraseStep = 0;
                    return true;
                }
                if (EraseStep == 0 && byteAddress == 0x5555 && v == 0xAA) { EraseStep = 1; return true; }
                if (EraseStep == 1 && byteAddress == 0x2AAA && v == 0x55) { EraseStep = 2; return true; }
                if (EraseStep == 2 && byteAddress == 0x5555)
                {
                    EraseStep = 0;
                    if (v == 0xF0) Events.Add("CMD:F0");
                    else if (v == 0x80) Events.Add("CMD:80");
                    else if (v == 0x10)
                    {
                        Events.Add("CMD:10");
                        if (!SkipBlankOnErase)
                            Array.Fill(Memory, (byte)0xFF);
                    }
                    else if (v == 0xB0)
                    {
                        PendingCmd = 0xB0;
                        Events.Add("CMD:B0");
                    }
                    return true;
                }
                else
                {
                    int offset = CurrentBank * 0x10000 + (int)byteAddress;
                    bytes.CopyTo(Memory.AsSpan(offset));
                }
                EraseStep = 0;
            }
            else
            {
                int offset = CurrentBank * 0x10000 + (int)byteAddress;
                bytes.CopyTo(Memory.AsSpan(offset));
            }
            return true;
        }

        public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = -1)
        {
            int offset = CurrentBank * 0x10000 + (int)byteAddress;
            Memory.AsSpan(offset, buffer.Length).CopyTo(buffer);
            if (CorruptVerifyAt >= offset && CorruptVerifyAt < offset + buffer.Length && !CorruptVerifyDone && FlashProgramCalls > 0)
            {
                CorruptVerifyDone = true;
                buffer[CorruptVerifyAt - offset] ^= 0xFF;
            }
            return true;
        }

        public bool TryProgramFlashSave(uint byteAddress, byte[] data)
        {
            FlashProgramCalls++;
            int offset = CurrentBank * 0x10000 + (int)byteAddress;
            for (int i = 0; i < data.Length; i++)
                Memory[offset + i] &= data[i];
            Events.Add($"PROG:{CurrentBank}:{byteAddress:X4}:{data.Length}");
            return true;
        }

        public bool TryWriteFramSave(uint byteAddress, byte[] data) => throw new NotSupportedException();
        public bool TryReadFramSave(uint byteAddress, byte[] buffer) => throw new NotSupportedException();
        public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs = -1) => true;
        public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs = -1) => true;
        public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = -1) => true;
        public void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination) => throw new NotSupportedException();
        public void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data) => throw new NotSupportedException();
        public void WriteGbaAtmelSavePage(uint address, byte[] data) => throw new NotSupportedException();
        public void BeginGbaDacsWrite() { }
        public void ProgramGbaDacs(uint address, byte[] data) => throw new NotSupportedException();
        public void EndGbaDacsWrite() { }
        public void ReadGbcMbc7Eeprom(uint address, byte[] destination) => throw new NotSupportedException();
        public void WriteGbcMbc7Eeprom(uint address, byte[] data) => throw new NotSupportedException();
        public void BeginGbcMbc6FlashWrite() { }
        public void WriteGbcMbc6FlashBlock(uint address, byte[] data) => throw new NotSupportedException();
    }

    private static WaterCartScanResult MakeSingleGbaScan()
    {
        var scan = new WaterCartScanResult
        {
            NorId = [0xC2, 0x00, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22],
            IsChipRecognized = true,
            ChipName = "MX29GL256",
            CapacitySummary = "32 MiB",
            Geometry = new NorGeometryInfo { DeviceSizeBytes = 32 << 20, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 64 },
        };
        var game = new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "EMERALD SEA", GameCode = "BPEE" };
        scan.Games.Add(game);
        scan.Entries.Add(new WaterCartEntry { HeaderGame = game, EntrySlotOverride = 0 });
        return scan;
    }

    public static void Run(Action<bool, string> check, string tempDir)
    {
        var scanField = typeof(Form1).GetField("currentScanResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var lastPortField = typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var transferMethod = typeof(Form1).GetMethod("TransferGbaNativeSave", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var storageKindType = typeof(Form1).GetNestedType("SelectedSaveStorageKind", BindingFlags.NonPublic)!;
        object beggarFlashKind = Enum.Parse(storageKindType, "BeggarFlash");

        // 1. DirectChipFlash 默认长度必须为 128 KiB (0x20000)
        foreach (string flashId in new[] { "chisflash.1.1.flash", "chisflash.1.1.flash-rtc", "chisflash.1.1v.real-clock", "chisflash.1.1v.virtual-clock" })
        {
            var io = CartridgeModuleResolver.ResolveById(flashId)!.SaveIo;
            check(io.DefaultSaveLengthBytes == 0x20000 && io.MaximumSaveLengthBytes == 0x20000,
                $"V1.1-SAVE: {flashId} 默认导出容量必须为 128 KiB (0x20000)。");
        }

        // 2. GetExportSaveLengthChoices: 1.1 RTC 默认显示 128 KiB，且过滤 8/32 KiB
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectDevice(new DeviceChoice("COM31", "FLASH-11", ProgrammerModules.Beggar, "FLASH-11"));
            s.SelectProfile(Mode.ChisFlashFlash11Rtc);
            scanField.SetValue(s, MakeSingleGbaScan());
            lastPortField.SetValue(s, "COM31");
            s.ApplyScanForPreview(MakeSingleGbaScan());
            s.SelectProfile(Mode.ChisFlashFlash11Rtc);

            var choices = s.GetExportSaveLengthChoices(0);
            check(choices.Count == 3 &&
                  choices[0].Bytes is null && choices[0].Label.Contains("128 KiB") &&
                  choices[1].Bytes == 0x10000 &&
                  choices[2].Bytes == 0x20000,
                $"V1.1-SAVE: FLASH 导出选项应为 Auto (128 KiB) / 64 KiB / 128 KiB。actual={string.Join(", ", choices.Select(c => c.Label))}");
        }

        // 3. GbaSingle 禁止静默回落 SRAM
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectDevice(new DeviceChoice("COM32", "GENERIC-SINGLE", ProgrammerModules.Beggar, "GENERIC-SINGLE"));
            s.ApplyScanForPreview(MakeSingleGbaScan());
            s.SelectProfile(Mode.GbaSingle);

            string dummySav = Path.Combine(tempDir, "dummy_128k.sav");
            File.WriteAllBytes(dummySav, new byte[0x20000]);

            bool blockedChoices = false;
            try { _ = s.GetExportSaveLengthChoices(0); } catch (InvalidOperationException) { blockedChoices = true; }
            bool blockedExport = false;
            try { _ = s.ExportSave(0, null, CancellationToken.None); } catch (InvalidOperationException) { blockedExport = true; }
            bool blockedImport = false;
            try { s.ImportSave(0, dummySav, CancellationToken.None); } catch (InvalidOperationException) { blockedImport = true; }
            check(blockedChoices && blockedExport && blockedImport,
                "V1.1-SAVE: GbaSingle 未知存档芯片时必须拒绝导出/导入并提示选择具体卡带型号。");
        }

        // 4. TransferGbaNativeSave 128 KiB 写入/校验/导出与异常拦截
        using (var s = new Form1 { Confirm = _ => true })
        {
            byte[] payload = new byte[0x20000];
            for (int i = 0; i < payload.Length; i++)
                payload[i] = (byte)((i * 37 + (i >> 8) * 13) & 0xFF);

            // 4a. 正常 128 KiB 写入 + 回读校验 + 切回 Bank 0
            var okBus = new FakeFlash128KTransport();
            using (var proto = new WaterDeviceProtocol(okBus) { DelayAction = _ => { } })
            {
                _ = transferMethod.Invoke(s, [proto, beggarFlashKind, payload.Length, payload, false]);
            }
            check(okBus.Memory.SequenceEqual(payload), "V1.1-SAVE: 128 KiB FLASH 写入后两个 Bank 必须完全一致。");
            check(okBus.FlashProgramCalls == 32 && okBus.CurrentBank == 0 &&
                  okBus.Events.IndexOf("CMD:F0") >= 0 &&
                  okBus.Events.IndexOf("CMD:F0") < okBus.Events.IndexOf("CMD:80") &&
                  okBus.Events.IndexOf("CMD:80") < okBus.Events.IndexOf("CMD:10"),
                "V1.1-SAVE: FLASH 写入应先发 0xF0 复位、再发 0x80/0x10 擦除、写 32 块 0xF9 并最终切回 Bank 0。");

            // 4b. 正常 128 KiB 导出 + 结束切回 Bank 0
            byte[] exported;
            using (var proto = new WaterDeviceProtocol(okBus) { DelayAction = _ => { } })
            {
                exported = (byte[])transferMethod.Invoke(s, [proto, beggarFlashKind, 0x20000, null, false])!;
            }
            check(exported.SequenceEqual(payload) && okBus.CurrentBank == 0,
                "V1.1-SAVE: 128 KiB FLASH 导出必须完整读出双 Bank 并切回 Bank 0。");

            // 4c. 擦除失败（未变 0xFF）必须立即中止且零 0xF9 写入
            var badEraseBus = new FakeFlash128KTransport { SkipBlankOnErase = true };
            Array.Fill(badEraseBus.Memory, (byte)0x55);
            badEraseBus.Memory[0] = 0xFF; // 故意制造首字节已是 0xFF 但实际未擦除的陷阱
            bool eraseVerifyThrew = false;
            try
            {
                using var proto = new WaterDeviceProtocol(badEraseBus) { DelayAction = _ => { } };
                _ = transferMethod.Invoke(s, [proto, beggarFlashKind, payload.Length, payload, false]);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException)
            {
                eraseVerifyThrew = true;
            }
            check(eraseVerifyThrew && badEraseBus.FlashProgramCalls == 0,
                "V1.1-SAVE: 擦除后前 16 字节非全 FF 时必须抛 IOException 且不得执行任何 0xF9 写入。");

            // 4d. 写后回读 1 字节翻转必须抛 IOException 并报告偏移
            var badVerifyBus = new FakeFlash128KTransport { CorruptVerifyAt = 0x12345 };
            string? verifyMsg = null;
            try
            {
                using var proto = new WaterDeviceProtocol(badVerifyBus) { DelayAction = _ => { } };
                _ = transferMethod.Invoke(s, [proto, beggarFlashKind, payload.Length, payload, false]);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException ioEx)
            {
                verifyMsg = ioEx.Message;
            }
            check(verifyMsg is not null && verifyMsg.Contains("12345"),
                $"V1.1-SAVE: 写后回读位翻转必须抛 IOException 并标出偏移 0x12345。actual={verifyMsg}");
        }

        // 5. LegacyCommandFraming 碳酸丐模式支持 0xF9 分包且每包满足 SafeLead (<0x44)
        {
            byte[] cmd = new byte[5 + 0x50]; // 总包长 = 5 + 80 + 4 = 89 (0x59 >= 0x44，触发拆包)
            cmd[0] = 0xF9;
            BitConverter.GetBytes(0x0100u).CopyTo(cmd, 1);
            for (int i = 0; i < 0x50; i++) cmd[5 + i] = (byte)i;
            var frames = LegacyCommandFraming.BuildFrames(cmd, carbonateFlashGbx: true);
            check(frames.Count >= 2 && frames.All(f => (f.Length & 0xFF) < 0x44 && f[2] == 0xF9),
                "V1.1-SAVE: 碳酸丐模式下 0xF9 不安全长度包必须正确拆包并满足 SafeLead。");
            var reassembled = new List<byte>();
            uint expectedAddr = 0x0100u;
            foreach (var f in frames)
            {
                uint addr = BitConverter.ToUInt32(f, 3);
                check(addr == expectedAddr, $"V1.1-SAVE: 0xF9 分包地址应递增。expected=0x{expectedAddr:X}, actual=0x{addr:X}");
                int dataLen = f.Length - 9;
                reassembled.AddRange(f.AsSpan(7, dataLen).ToArray());
                expectedAddr += (uint)dataLen;
            }
            check(reassembled.SequenceEqual(cmd.AsSpan(5).ToArray()), "V1.1-SAVE: 0xF9 分包重组数据必须与原始载荷一致。");
        }

        // 6. ChisFlash 1.0V 默认 Auto (128 KiB) + 512 B 选项，且线性 0x800000 切页读写 128 KiB 后自动复位回 Bank 0
        using (var s = new Form1 { Confirm = _ => true })
        {
            s.SelectDevice(new DeviceChoice("COM33", "CHIS-10V", ProgrammerModules.Beggar, "CHIS-10V"));
            scanField.SetValue(s, MakeSingleGbaScan());
            lastPortField.SetValue(s, "COM33");
            s.ApplyScanForPreview(MakeSingleGbaScan());
            s.SelectProfile(Mode.ChisFlash10);

            var choices10v = s.GetExportSaveLengthChoices(0);
            check(choices10v.Count == 6 &&
                  choices10v[0].Bytes is null && choices10v[0].Label.Contains("128 KiB") &&
                  choices10v[1].Bytes == 0x200 && choices10v[1].Label == "512 B" &&
                  choices10v[5].Bytes == 0x20000,
                $"1.0V-SAVE: 导出容量选项应包含 Auto (128 KiB) 与 512 B..128 KiB。actual={string.Join(", ", choices10v.Select(c => c.Label))}");

            object chipRamKind = Enum.Parse(storageKindType, "BeggarChipRam");
            byte[] ramPayload = new byte[0x20000];
            for (int i = 0; i < ramPayload.Length; i++)
                ramPayload[i] = (byte)((i * 19 + (i >> 9) * 7) & 0xFF);

            var ramBus = new FakeFlash128KTransport();
            using (var proto = new WaterDeviceProtocol(ramBus) { DelayAction = _ => { } })
            {
                _ = transferMethod.Invoke(s, [proto, chipRamKind, ramPayload.Length, ramPayload, false]);
            }
            check(ramBus.Memory.SequenceEqual(ramPayload) && ramBus.CurrentBank == 0 &&
                  ramBus.Events.Contains("ROM_BANK:1") && ramBus.Events[^1] == "ROM_BANK:0",
                "1.0V-SAVE: 128 KiB 线性 RAM 写入应通过 0x800000 切换双 Bank 并在结束时复位回 Bank 0。");

            ramBus.Events.Clear();
            byte[] ramExported;
            using (var proto = new WaterDeviceProtocol(ramBus) { DelayAction = _ => { } })
            {
                ramExported = (byte[])transferMethod.Invoke(s, [proto, chipRamKind, 0x20000, null, false])!;
            }
            check(ramExported.SequenceEqual(ramPayload) && ramBus.CurrentBank == 0 &&
                  ramBus.Events.Contains("ROM_BANK:1") && ramBus.Events[^1] == "ROM_BANK:0",
                "1.0V-SAVE: 128 KiB 线性 RAM 导出应完整读出双 Bank 并在结束时复位回 Bank 0。");
        }

        // 7. GbaFlashSave.Transfer (正版 128 KiB FLASH 对齐 FlashGBX 切页 [0, 1]) 且拒绝过短输入
        {
            var officialBus = new FakeFlash128KTransport();
            using var proto = new WaterDeviceProtocol(officialBus) { DelayAction = _ => { } };
            var gbaBus = new OfficialGbaBus(proto);
            byte[] dumped = GbaFlashSave.Transfer(gbaBus, 0xC209, 0x20000, null, false);
            check(dumped.Length == 0x20000 && officialBus.Events.Contains("BANK:0") && officialBus.Events.Contains("BANK:1"),
                "OFFICIAL-FLASH: GbaFlashSave.Transfer 必须完整读取双 Bank。");

            bool rejectedShort = false;
            try { _ = GbaFlashSave.Transfer(gbaBus, 0xC209, 0x20000, new byte[0x10000], false); }
            catch (InvalidDataException) { rejectedShort = true; }
            check(rejectedShort, "OFFICIAL-FLASH: GbaFlashSave.Transfer 传入过短数组时应抛 InvalidDataException。");
        }
    }
}
