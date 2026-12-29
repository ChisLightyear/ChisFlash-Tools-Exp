using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;

internal static class NorWriteEngineChecks
{
    private const int SectorSize = 0x20000; // 128 KiB
    private const int ChipSize = SectorSize * 8; // 1 MiB

    private sealed class FakeNorFlashBackend : INorFlashBackend
    {
        public readonly byte[] Memory;
        public readonly List<uint> ErasedAddresses = [];
        public readonly List<int> ErasedSizes = [];
        public readonly List<uint> ProgrammedAddresses = [];
        public readonly List<string> Events = [];
        public readonly Dictionary<uint, int> RemainingCorruptWrites = [];
        public readonly Dictionary<uint, int> RemainingDirtyErases = [];
        public readonly HashSet<uint> PermanentBadSectors = [];
        public long TotalReadBytes;
        public int RestoreCalls;
        public bool? LastRestoreThrowFlag;
        public int CancelAfterReadCount = int.MaxValue;
        public CancellationTokenSource? CancelTarget;
        private int readCount;

        public NorGeometryInfo Geometry { get; }
        public NorSectorMap SectorMap { get; }
        public long AddressableLimitBytes { get; init; }
        public ushort BufferWriteBytes => 512;
        public bool SupportsSmartDiff { get; init; } = true;
        public bool SupportsReadbackVerify { get; init; } = true;
        public int PreferredChunkBytes => 4096;

        public FakeNorFlashBackend(NorSectorMap? sectorMap = null, int chipSize = ChipSize, byte fill = 0xFF)
        {
            Memory = new byte[chipSize];
            Array.Fill(Memory, fill);
            SectorMap = sectorMap ?? NorSectorMap.CreateUniform(SectorSize, chipSize);
            AddressableLimitBytes = chipSize;
            Geometry = new NorGeometryInfo
            {
                DeviceSizeBytes = chipSize,
                SectorSizeBytes = SectorSize,
                BufferWriteBytes = 512,
            };
        }

        public void Read(uint byteAddress, Span<byte> destination, Action<int>? onChunkRead = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            readCount++;
            TotalReadBytes += destination.Length;
            Memory.AsSpan((int)byteAddress, destination.Length).CopyTo(destination);
            onChunkRead?.Invoke(destination.Length);
            if (readCount >= CancelAfterReadCount)
                CancelTarget?.Cancel();
        }

        public void EraseSector(uint sectorAddress, int sectorSize, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 模拟真实物理 NOR：按芯片真实物理扇区擦除，而非盲信入参 sectorSize。
            if (!SectorMap.TryGetSectorAt(sectorAddress, out var phys))
                throw new InvalidOperationException($"Fake erase out of range: 0x{sectorAddress:X6}");
            ErasedAddresses.Add(phys.Offset);
            ErasedSizes.Add(phys.Size);
            Events.Add($"E:0x{phys.Offset:X6}");
            Array.Fill(Memory, (byte)0xFF, (int)phys.Offset, phys.Size);
            if (RemainingDirtyErases.TryGetValue(phys.Offset, out int left) && left > 0)
            {
                RemainingDirtyErases[phys.Offset] = left - 1;
                Memory[phys.Offset + 17] = 0x77;
            }
        }

        public void ProgramSector(uint sectorAddress, ReadOnlySpan<byte> data, Action<int>? onChunkWritten, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProgrammedAddresses.Add(sectorAddress);
            Events.Add($"P:0x{sectorAddress:X6}");
            for (int off = 0; off < data.Length; off += PreferredChunkBytes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int len = Math.Min(PreferredChunkBytes, data.Length - off);
                for (int i = 0; i < len; i++)
                    Memory[sectorAddress + off + i] &= data[off + i];
                onChunkWritten?.Invoke(len);
            }

            if (PermanentBadSectors.Contains(sectorAddress))
                Memory[sectorAddress + 123] ^= 0x04;
            else if (RemainingCorruptWrites.TryGetValue(sectorAddress, out int left) && left > 0)
            {
                RemainingCorruptWrites[sectorAddress] = left - 1;
                Memory[sectorAddress + 77] ^= 0x08;
            }
        }

        public void RestoreDefaultBank(bool throwOnFailure)
        {
            RestoreCalls++;
            LastRestoreThrowFlag = throwOnFailure;
        }
    }

    private sealed class ScriptedBusTransport(Func<int, bool> onBucketCall, bool throwOnRestore) : ICartridgeBusTransport
    {
        public int BucketCalls;
        public readonly List<int> BucketArgs = [];
        public ProgrammerModule? Programmer => null;
        public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs) => true;
        public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs) => true;
        public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs) => true;
        public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs) => true;
        public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs) => true;
        public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs) => true;
        public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs) => true;
        public bool TryReadLegacyNorId(out byte[] id, int timeoutMs) { id = new byte[8]; return true; }
        public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs) => true;
        public bool TryProgramFlashSave(uint byteAddress, byte[] data) => true;
        public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs) => true;
        public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null) => true;
        public void Close() { }
        public bool WriteLegacyRomBucket(int bucket, int timeout)
        {
            BucketCalls++;
            BucketArgs.Add(bucket);
            if (bucket == 0 && throwOnRestore)
                throw new IOException("restore-boom");
            return onBucketCall(BucketCalls);
        }
    }

    private static byte[] MakePattern(int length, int seed)
    {
        var buf = new byte[length];
        new Random(seed).NextBytes(buf);
        return buf;
    }

    private static byte[] BuildGbaCfiWindow(int deviceExp, GbcEraseRegionInfo[] regions, byte bootFlag)
    {
        byte[] w = new byte[0x100];
        w[0x20] = (byte)'Q';
        w[0x22] = (byte)'R';
        w[0x24] = (byte)'Y';
        w[0x4E] = (byte)deviceExp;
        w[0x54] = 9; // 512 B buffer write
        w[0x58] = (byte)regions.Length;
        for (int i = 0; i < regions.Length; i++)
        {
            int countMinus1 = regions[i].SectorCount - 1;
            int sizeUnits = regions[i].SectorSizeBytes / 256;
            int b = 0x5A + i * 8;
            w[b] = (byte)(countMinus1 & 0xFF);
            w[b + 2] = (byte)((countMinus1 >> 8) & 0xFF);
            w[b + 4] = (byte)(sizeUnits & 0xFF);
            w[b + 6] = (byte)((sizeUnits >> 8) & 0xFF);
        }
        w[0x9E] = bootFlag;
        return w;
    }

    internal static void Run(Action<bool, string> check)
    {
        // 1. 全相同 ROM：0 擦 0 写，全部 SkipIdentical
        {
            var fake = new FakeNorFlashBackend();
            byte[] rom = MakePattern(SectorSize * 4, 1);
            rom.CopyTo(fake.Memory, 0);
            var r = NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                [new NorWriteStage("GBA", [new NorWritePatch(0, rom)])],
                new NorWriteOptions(SmartDiff: true)));
            check(r.TotalSectors == 4 && r.SkippedIdenticalSectors == 4 && r.ErasedSectors == 0 && r.ProgrammedSectors == 0 &&
                fake.RestoreCalls == 1 && fake.LastRestoreThrowFlag == true,
                "全相同 ROM 应 0 擦 0 写并全部跳过。");
        }

        // 2. 尾扇区最后 1 字节改动：一级命中 → 二级全读抓出差异 → 仅擦写该 1 个扇区
        {
            var fake = new FakeNorFlashBackend();
            byte[] rom = MakePattern(SectorSize * 4, 2);
            rom.CopyTo(fake.Memory, 0);
            byte[] patched = (byte[])rom.Clone();
            patched[^1] ^= 0x01;
            var r = NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                [new NorWriteStage("GBA", [new NorWritePatch(0, patched)])],
                new NorWriteOptions(SmartDiff: true)));
            check(r.SkippedIdenticalSectors == 3 && r.ErasedSectors == 1 && r.ProgrammedSectors == 1 &&
                fake.ErasedAddresses.SequenceEqual([SectorSize * 3u]) &&
                fake.Memory.AsSpan(0, patched.Length).SequenceEqual(patched),
                "扇区末尾 1 字节改动必须被二级精确检查抓出且仅擦写该扇区。");
        }

        // 3. 全新不同 ROM：一级 4 KiB 立刻否决，不读剩余 124 KiB
        {
            var fake = new FakeNorFlashBackend();
            MakePattern(SectorSize * 4, 10).CopyTo(fake.Memory, 0);
            byte[] newRom = MakePattern(SectorSize * 4, 20);
            var r = NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                [new NorWriteStage("GBA", [new NorWritePatch(0, newRom)])],
                new NorWriteOptions(SmartDiff: true, QuickProbeBytes: 4096)));
            check(r.ReadBytes == 4 * 4096 && r.ErasedSectors == 4 && r.ProgrammedSectors == 4 &&
                fake.Memory.AsSpan(0, newRom.Length).SequenceEqual(newRom),
                $"全新不同 ROM 应在一级 4 KiB 立即否决（实际 ReadBytes={r.ReadBytes}）。");
        }

        // 4. 空 NOR（全 0xFF）：0 擦除，直接写入
        {
            var fake = new FakeNorFlashBackend(fill: 0xFF);
            byte[] newRom = MakePattern(SectorSize * 3, 30);
            var r = NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                [new NorWriteStage("GBA", [new NorWritePatch(0, newRom)])],
                new NorWriteOptions(SmartDiff: true)));
            check(r.SkippedEraseBlankSectors == 3 && r.ErasedSectors == 0 && r.ProgrammedSectors == 3 &&
                fake.Memory.AsSpan(0, newRom.Length).SequenceEqual(newRom),
                "空 NOR 应跳过全部擦除并直接写入。");
        }

        // 5. Top/Bottom Boot 混合扇区（P0 #1）：真实 CFI 解析 + 仅改前 8 KiB 不擦丢后 56 KiB + 缺失明细拒绝盲擦
        {
            const int cap = 0x40000; // 256 KiB = 3×64K + 8×8K
            GbcEraseRegionInfo[] regions = [new(8, 0x2000), new(3, 0x10000)];
            byte[] topBootCfi = BuildGbaCfiWindow(18, regions, GbcCfiSectorMap.TopBootFlag);
            var topGeo = WaterCartScanner.ParseGbaCfiGeometryForTest(topBootCfi);
            var topMap = NorSectorMap.FromGeometry(topGeo);
            check(topMap.IsExplicitTable && topMap.TryGetSectorAt(0, out var firstTop) && firstTop.Size == 0x10000 &&
                topMap.TryGetSectorAt(0x30000, out var tailTop) && tailTop.Size == 0x2000,
                "GBA Top Boot CFI 必须解析出 64 KiB 首扇区和 8 KiB 尾扇区。");

            var fakeTop = new FakeNorFlashBackend(topMap, cap);
            byte[] orig = MakePattern(cap, 111);
            orig.CopyTo(fakeTop.Memory, 0);
            byte[] headPatch = orig.AsSpan(0, 0x2000).ToArray();
            headPatch[0xA0] ^= 0x55;
            var rTop = NorFlashWriteEngine.Execute(fakeTop, new NorWritePlan(
                [new NorWriteStage("HEAD", [new NorWritePatch(0, headPatch)])],
                new NorWriteOptions(SmartDiff: true, VerifyAfterWrite: true)));
            byte[] expected = (byte[])orig.Clone();
            headPatch.CopyTo(expected, 0);
            check(rTop.ErasedSectors == 1 && fakeTop.ErasedSizes.SequenceEqual([0x10000]) &&
                fakeTop.Memory.SequenceEqual(expected) && rTop.ReadBytes == 0x10000 + 0x10000,
                $"Top Boot 只改前 8 KiB 必须按真实 64 KiB 首扇区 RMW 且不重读（ReadBytes={rTop.ReadBytes}）。");

            byte[] bottomBootCfi = BuildGbaCfiWindow(18, regions, GbcCfiSectorMap.BottomBootFlag);
            var botMap = NorSectorMap.FromGeometry(WaterCartScanner.ParseGbaCfiGeometryForTest(bottomBootCfi));
            check(botMap.TryGetSectorAt(0, out var firstBot) && firstBot.Size == 0x2000 &&
                botMap.TryGetSectorAt(0x10000, out var bigBot) && bigBot.Size == 0x10000,
                "GBA Bottom Boot CFI 必须解析出 8 KiB 首扇区和 64 KiB 大扇区。");

            bool refusedBlind = false;
            try
            {
                _ = NorSectorMap.FromGeometry(new NorGeometryInfo
                {
                    DeviceSizeBytes = cap,
                    SectorSizeBytes = 0x2000,
                    LargestSectorSizeBytes = 0x10000,
                    RegionCount = 2,
                    EraseRegions = [],
                });
            }
            catch (InvalidOperationException) { refusedBlind = true; }
            check(refusedBlind, "缺少 EraseRegions 的混合几何必须拒绝退回最小扇区。");
        }

        // 6. 地址越界拦截（P0 #3）：BeggarBucket 超过 512 MiB 与 BeggarDirect 超过 32 MiB 必须 0 擦 0 写拒绝
        {
            var fakeBucket = new FakeNorFlashBackend(NorSectorMap.CreateUniform(SectorSize, 0x28000000), SectorSize)
            {
                AddressableLimitBytes = 128L * 0x400000,
            };
            bool bucketBlocked = false;
            try
            {
                NorFlashWriteEngine.Execute(fakeBucket, new NorWritePlan(
                    [new NorWriteStage("OVER", [new NorWritePatch(128u * 0x400000, new byte[SectorSize])])],
                    new NorWriteOptions()));
            }
            catch (ArgumentOutOfRangeException) { bucketBlocked = true; }
            check(bucketBlocked && fakeBucket.ErasedAddresses.Count == 0 && fakeBucket.ProgrammedAddresses.Count == 0,
                "超过 512 MiB（bucket 128）必须在擦写前被拦截。");

            var fakeDirect = new FakeNorFlashBackend(NorSectorMap.CreateUniform(SectorSize, 0x04000000), SectorSize)
            {
                AddressableLimitBytes = 0x2000000L,
            };
            bool directBlocked = false;
            try
            {
                NorFlashWriteEngine.Execute(fakeDirect, new NorWritePlan(
                    [new NorWriteStage("OVER", [new NorWritePatch(0x2000000u - 16, new byte[32])])],
                    new NorWriteOptions()));
            }
            catch (ArgumentOutOfRangeException) { directBlocked = true; }
            check(directBlocked && fakeDirect.ErasedAddresses.Count == 0,
                "超过 32 MiB 的直连写入必须在擦写前被拦截。");
        }

        // 7. 4 态切桶故障与异常不覆盖（P1 #5）
        {
            var bus = new ScriptedBusTransport(call => call == 1 ? false : true, throwOnRestore: true);
            using var protocol = new WaterDeviceProtocol(bus);
            var geo = new NorGeometryInfo { DeviceSizeBytes = 0x08000000, SectorSizeBytes = SectorSize, BufferWriteBytes = 512 };
            var backend = GbaNorBackends.Create(protocol, geo, isWaterLink: false, directLinear: false, bufferWriteBytes: 512);
            bool mainFailed = false;
            try { backend.EraseSector(0x400000, SectorSize); }
            catch (IOException ex) when (ex.Message.Contains("bucket 1", StringComparison.OrdinalIgnoreCase)) { mainFailed = true; }
            // 切桶失败进入 UnknownDirty 后，静默恢复必须尝试发 bucket 0，且吞掉恢复异常。
            backend.RestoreDefaultBank(throwOnFailure: false);
            check(mainFailed && bus.BucketArgs.SequenceEqual([1, 0]),
                "切桶失败应进入 UnknownDirty 并在 RestoreDefaultBank(false) 时静默发回零命令。");
        }

        // 8. EraseOnly × SmartDiff × SkipBlankProgram 组合 + 非对齐拒绝 + EraseOnly 写后校验与定向重擦（P1 #8）
        {
            foreach (bool smartDiff in new[] { false, true })
            foreach (bool skipBlank in new[] { false, true })
            {
                var fake = new FakeNorFlashBackend(fill: 0xFF);
                fake.Memory[0x123] = 0x5A; // 扇区 0 脏，扇区 1 已空
                byte[] blank = new byte[SectorSize * 2];
                Array.Fill(blank, (byte)0xFF);
                var r = NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                    [new NorWriteStage("ERASE", [new NorWritePatch(0, blank)], EraseOnly: true)],
                    new NorWriteOptions(SmartDiff: smartDiff, SkipBlankProgram: skipBlank)));
                int expectedErases = smartDiff ? 1 : 2;
                check(r.ProgrammedSectors == 0 && r.ErasedSectors == expectedErases && fake.Memory[0x123] == 0xFF,
                    $"EraseOnly (diff={smartDiff}, skip={skipBlank}) 绝不应发送 FF 编程包。");
            }

            var fakeBadAlign = new FakeNorFlashBackend();
            bool alignRejected = false;
            try
            {
                NorFlashWriteEngine.Execute(fakeBadAlign, new NorWritePlan(
                    [new NorWriteStage("BAD-ERASE", [new NorWritePatch(0x100, new byte[0x1000])], EraseOnly: true)],
                    new NorWriteOptions()));
            }
            catch (InvalidOperationException) { alignRejected = true; }
            check(alignRejected, "非对齐 EraseOnly 必须被拒绝。");

            var fakeDirtyErase = new FakeNorFlashBackend(fill: 0xFF);
            fakeDirtyErase.Memory[0x20] = 0x11;
            fakeDirtyErase.RemainingDirtyErases[0] = 1;
            var re = NorFlashWriteEngine.Execute(fakeDirtyErase, new NorWritePlan(
                [new NorWriteStage("ERASE-VERIFY", [new NorWritePatch(0, new byte[SectorSize])], EraseOnly: true)],
                new NorWriteOptions(SmartDiff: true, VerifyAfterWrite: true, MaxVerifyRetries: 1)));
            check(re.RetriedSectors == 1 && re.ErasedSectors == 2 && fakeDirtyErase.Memory[0x20] == 0xFF,
                "EraseOnly 开启写后校验时，未擦净扇区必须自动定向重擦并通过。");
        }

        // 9. 非对齐 RMW 零重复读 + 保留未改字节
        {
            var fake = new FakeNorFlashBackend(fill: 0xFF);
            byte[] baseSector = MakePattern(SectorSize, 40);
            baseSector.CopyTo(fake.Memory, SectorSize);
            byte[] sameSlice = baseSector.AsSpan(0x100, 32).ToArray();
            var noOp = NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                [new NorWriteStage("RMW-NOOP", [new NorWritePatch(SectorSize + 0x100, sameSlice)])],
                new NorWriteOptions(SmartDiff: true)));
            check(noOp.ErasedSectors == 0 && noOp.ProgrammedSectors == 0 && noOp.SkippedIdenticalSectors == 1 &&
                fake.TotalReadBytes == SectorSize,
                $"RMW 无变化时应只读 1 次整扇区（实际 ReadBytes={fake.TotalReadBytes}）。");
        }

        // 10. 多 Stage 顺序 + Pass 4 重刷计时回调 + 混合跳过不误报全 FF（P2 #12/#13）
        {
            var fake = new FakeNorFlashBackend(fill: 0xFF);
            byte[] game = MakePattern(SectorSize, 50);
            byte[] menu = MakePattern(SectorSize, 51);
            NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                [
                    new NorWriteStage("Games", [new NorWritePatch(SectorSize * 2, game)]),
                    new NorWriteStage("Menu", [new NorWritePatch(0, menu)]),
                ],
                new NorWriteOptions(SmartDiff: false)));
            check(fake.Events.SequenceEqual(["E:0x040000", "P:0x040000", "E:0x000000", "P:0x000000"]),
                "多 Stage 必须严格按声明顺序先写游戏区再写菜单区。");

            var fakeRetry = new FakeNorFlashBackend(fill: 0xFF);
            byte[] rom = MakePattern(SectorSize * 3, 60);
            fakeRetry.RemainingCorruptWrites[SectorSize] = 1;
            int eraseStageCalls = 0;
            int programStageCalls = 0;
            var cb = new NorWriteCallbacks
            {
                FinishEraseStage = _ => eraseStageCalls++,
                FinishProgramStage = (_, _, _) => programStageCalls++,
            };
            var rr = NorFlashWriteEngine.Execute(fakeRetry, new NorWritePlan(
                [new NorWriteStage("VERIFY", [new NorWritePatch(0, rom)])],
                new NorWriteOptions(SmartDiff: true, VerifyAfterWrite: true, MaxVerifyRetries: 1)), cb);
            check(rr.RetriedSectors == 1 && eraseStageCalls >= 1 && programStageCalls >= 2 &&
                fakeRetry.Memory.AsSpan(0, rom.Length).SequenceEqual(rom),
                $"Pass 4 重刷必须触发计时回调并仅重刷故障扇区（eraseStage={eraseStageCalls}, programStage={programStageCalls}）。");
        }

        // 11. 永久坏块抛出精确地址 + 中途取消复原 Bank 0 + 双语 segment_program_failed 格式化无异常
        {
            var fake = new FakeNorFlashBackend(fill: 0xFF);
            fake.PermanentBadSectors.Add(SectorSize);
            bool threw = false;
            string msg = "";
            try
            {
                NorFlashWriteEngine.Execute(fake, new NorWritePlan(
                    [new NorWriteStage("BAD", [new NorWritePatch(0, MakePattern(SectorSize * 2, 70))])],
                    new NorWriteOptions(SmartDiff: true, VerifyAfterWrite: true, MaxVerifyRetries: 1)));
            }
            catch (IOException ex) { threw = true; msg = ex.Message; }
            check(threw && msg.Contains("02007B", StringComparison.OrdinalIgnoreCase) &&
                fake.RestoreCalls == 1 && fake.LastRestoreThrowFlag == false,
                $"永久坏块校验失败应抛出精确地址 0x02007B 并静默复原 Bank 0（实际: {msg}）。");

            var fakeCancel = new FakeNorFlashBackend(fill: 0xFF);
            using var cts = new CancellationTokenSource();
            fakeCancel.CancelTarget = cts;
            fakeCancel.CancelAfterReadCount = 1;
            bool canceled = false;
            try
            {
                NorFlashWriteEngine.Execute(fakeCancel, new NorWritePlan(
                    [new NorWriteStage("CANCEL", [new NorWritePatch(0, MakePattern(SectorSize * 2, 80))])],
                    new NorWriteOptions(SmartDiff: true)), cancellationToken: cts.Token);
            }
            catch (OperationCanceledException) { canceled = true; }
            check(canceled && fakeCancel.RestoreCalls == 1 && fakeCancel.LastRestoreThrowFlag == false,
                "中途取消必须抛出 OperationCanceledException 并静默复原 Bank 0。");

            // 验证双语 segment_program_failed 按 2 参数格式化不炸 FormatException
            string zhErr = LocalizedText.Tf("error", "segment_program_failed", "Failed to program {0} at offset 0x{1:X}.", "0x020000", 0x1000);
            check(zhErr.Contains("0x020000", StringComparison.Ordinal) && zhErr.Contains("1000", StringComparison.OrdinalIgnoreCase),
                $"segment_program_failed 格式化异常: {zhErr}");
        }

        // 12. ≤ 32 MiB 合卡镜像自动拆包与普通 8 MiB 单 ROM 快速跳过（桌面新 Session 与 Android 共用）
        RunMulticartUnpackChecks(check);

        // 13. 三项细节修复回归：免电池尾部清 0xFF、CompilationBuilder None=>0、WL 同步双语日志
        RunDetailFixesChecks(check);
    }

    private static readonly byte[] GbaNintendoLogo =
    [
        0x24, 0xFF, 0xAE, 0x51, 0x69, 0x9A, 0xA2, 0x21, 0x3D, 0x84, 0x82, 0x0A, 0x84, 0xE4, 0x09, 0xAD,
        0x11, 0x24, 0x8B, 0x98, 0xC0, 0x81, 0x7F, 0x21, 0xA3, 0x52, 0xBE, 0x19, 0x93, 0x09, 0xCE, 0x20,
        0x10, 0x46, 0x4A, 0x4A, 0xF8, 0x27, 0x31, 0xEC, 0x58, 0xC7, 0xE8, 0x33, 0x82, 0xE3, 0xCE, 0xBF,
        0x85, 0xF4, 0xDF, 0x94, 0xCE, 0x4B, 0x09, 0xC1, 0x94, 0x56, 0x8A, 0xC0, 0x13, 0x72, 0xA7, 0xFC,
        0x9F, 0x84, 0x4D, 0x73, 0xA3, 0xCA, 0x9A, 0x61, 0x58, 0x97, 0xA3, 0x27, 0xFC, 0x03, 0x98, 0x76,
        0x23, 0x1D, 0xC7, 0x61, 0x03, 0x04, 0xAE, 0x56, 0xBF, 0x38, 0x84, 0x00, 0x40, 0xA7, 0x0E, 0xFD,
        0xFF, 0x52, 0xFE, 0x03, 0x6F, 0x95, 0x30, 0xF1, 0x97, 0xFB, 0xC0, 0x85, 0x60, 0xD6, 0x80, 0x25,
        0xA9, 0x63, 0xBE, 0x03, 0x01, 0x4E, 0x38, 0xE2, 0xF9, 0xA2, 0x34, 0xFF, 0xBB, 0x3E, 0x03, 0x44,
        0x78, 0x00, 0x90, 0xCB, 0x88, 0x11, 0x3A, 0x94, 0x65, 0xC0, 0x7C, 0x63, 0x87, 0xF0, 0x3C, 0xAF,
        0xD6, 0x25, 0xE4, 0x8B, 0x38, 0x0A, 0xAC, 0x72, 0x21, 0xD4, 0xF8, 0x07
    ];

    private static byte[] MakeSyntheticGbaRom(int sizeBytes, string title, string code)
    {
        byte[] rom = new byte[sizeBytes];
        Array.Fill(rom, (byte)0xFF);
        rom[0] = 0x2E; rom[1] = 0x00; rom[2] = 0x00; rom[3] = 0xEA;
        Array.Copy(GbaNintendoLogo, 0, rom, 4, GbaNintendoLogo.Length);
        byte[] t = System.Text.Encoding.ASCII.GetBytes(title);
        for (int i = 0; i < 12; i++) rom[0xA0 + i] = i < t.Length ? t[i] : (byte)0;
        byte[] c = System.Text.Encoding.ASCII.GetBytes(code);
        for (int i = 0; i < 4; i++) rom[0xAC + i] = i < c.Length ? c[i] : (byte)'A';
        rom[0xB0] = (byte)'0'; rom[0xB1] = (byte)'1';
        rom[0xB2] = 0x96;
        int sum = 0;
        for (int i = 0xA0; i <= 0xBC; i++) sum += rom[i];
        rom[0xBD] = (byte)(-(sum + 0x19) & 0xFF);
        return rom;
    }

    private static void RunMulticartUnpackChecks(Action<bool, string> check)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"cf-multicart-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string rom1 = Path.Combine(tempDir, "game_one.gba");
            string rom2 = Path.Combine(tempDir, "game_two.gba");
            string single8m = Path.Combine(tempDir, "single_8m.gba");
            string multicartPath = Path.Combine(tempDir, "exported_12m.gba");
            File.WriteAllBytes(rom1, MakeSyntheticGbaRom(1024 * 1024, "SYNTH_ONE", "AONE"));
            File.WriteAllBytes(rom2, MakeSyntheticGbaRom(1024 * 1024, "SYNTH_TWO", "ATWO"));
            File.WriteAllBytes(single8m, MakeSyntheticGbaRom(8 * 1024 * 1024, "PLAIN_8M", "AP8M"));

            using (var exportSession = new Form1 { Confirm = _ => true })
            {
                exportSession.SetMode(false);
                exportSession.SelectProfile(Form1.BurnProfileMode.BeggarFram);
                exportSession.ChooseMenu(0);
                exportSession.Import([rom1, rom2]);
                exportSession.ExportImage(multicartPath, default);
            }

            long multiLen = new FileInfo(multicartPath).Length;
            check(multiLen == 12 * 1024 * 1024, $"导出的双游戏合卡镜像应为 12 MiB（实际 {multiLen} B）。");

            var logs = new List<string>();
            using (var importSession = new Form1 { Confirm = _ => true, Log = logs.Add })
            {
                importSession.SetMode(false);
                importSession.SelectProfile(Form1.BurnProfileMode.Chm1);
                importSession.ChooseMenu(0);
                importSession.Import([multicartPath]);
                check(importSession.GameCount == 2,
                    $"导入 12 MiB 合卡镜像应自动拆包为 2 个游戏（实际 {importSession.GameCount}）。");
                check(logs.Any(m => m.Contains("exported_12m.gba", StringComparison.OrdinalIgnoreCase)),
                    "导入 12 MiB 合卡镜像应输出拆包识别日志。");
            }

            check(WaterMulticartRomAnalyzer.TryAnalyze(single8m) is null,
                "普通 8 MiB 单游戏 ROM（无菜单头）必须快速跳过不误拆。");
            using (var singleSession = new Form1 { Confirm = _ => true })
            {
                singleSession.SetMode(false);
                singleSession.SelectProfile(Form1.BurnProfileMode.Chm1);
                singleSession.Import([single8m]);
                check(singleSession.GameCount == 1,
                    $"导入普通 8 MiB 单游戏 ROM 应保持 1 个游戏（实际 {singleSession.GameCount}）。");
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void RunDetailFixesChecks(Action<bool, string> check)
    {
        // 细节 ②：原 ROM 末尾全 0x00 时，免电池补丁必须将 payload 之后的 AlignmentSize 存档区清为 0xFF
        {
            byte[] rom = MakeSyntheticGbaRom(4 * 1024 * 1024, "ZERO_TAIL", "AZTL");
            Array.Fill(rom, (byte)0x00, rom.Length - 0x40000, 0x40000);
            byte[] oldIrq = [0xFC, 0x7F, 0x00, 0x03];
            byte[] eepromSig = [0x70, 0xB5, 0x00, 0x04, 0x0A, 0x1C, 0x40, 0x0B, 0xE0, 0x21, 0x09, 0x05, 0x41, 0x18, 0x07, 0x31, 0x00, 0x23, 0x10, 0x78];
            Array.Copy(oldIrq, 0, rom, 0x200, oldIrq.Length);
            Array.Copy(eepromSig, 0, rom, 0x300, eepromSig.Length);

            var patcher = new GbaMultiMenuBuilder.Services.BatterylessPatchService();
            var cart = new GbaMultiMenuBuilder.Models.CartridgeDefinition(
                GbaMultiMenuBuilder.Models.CartridgeDefinition.WaterlineCompatibleId,
                "S29GL01GS", 128 * 1024 * 1024, 128 * 1024, 0x80000);
            var res = patcher.TryApply(rom, cart);
            check(res.Patched && res.DebugInfo is not null,
                "细节 ②：合成全 0x00 尾部 EEPROM ROM 应成功应用免电池补丁。");
            check(res.RomData.Length == 4 * 1024 * 1024,
                $"细节 ②：应复用原尾部全 0x00 空间不扩容（实际 {res.RomData.Length} B）。");
            var dbg = res.DebugInfo!;
            int saveStart = dbg.PayloadBase + dbg.PayloadLength;
            bool allFf = true;
            for (int i = 0; i < 0x40000; i++)
            {
                if (res.RomData[saveStart + i] != 0xFF) { allFf = false; break; }
            }
            check(allFf, $"细节 ②：payload 后 0x40000 字节存档区必须全部清为 0xFF（start=0x{saveStart:X}）。");
        }

        // 细节 ①：ResolvePreparedMenuSaveType 必须对 DetectedSaveTypeKind.None 与 MenuSaveType=0 返回 0，Unknown 仍兜底返回 2
        {
            var mi = typeof(GbaMultiMenuBuilder.Services.CompilationBuilder).GetMethod(
                "ResolvePreparedMenuSaveType",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            check(mi is not null, "细节 ①：未找到 CompilationBuilder.ResolvePreparedMenuSaveType。");
            if (mi is not null)
            {
                GbaMultiMenuBuilder.Models.BuildGameEntry MakeEntry(GbaMultiMenuBuilder.Models.DetectedSaveTypeKind kind, byte? menuSave) =>
                    new(true, "T", "t.gba", 1, 0, false, false, false, false, false, kind, false, false, 1, null, false, menuSave);
                int noneVal = (int)mi.Invoke(null, [MakeEntry(GbaMultiMenuBuilder.Models.DetectedSaveTypeKind.None, null), null, true, 0])!;
                int zeroOverride = (int)mi.Invoke(null, [MakeEntry(GbaMultiMenuBuilder.Models.DetectedSaveTypeKind.Sram, 0), null, true, 0])!;
                int unknownVal = (int)mi.Invoke(null, [MakeEntry(GbaMultiMenuBuilder.Models.DetectedSaveTypeKind.Unknown, null), null, true, 0])!;
                check(noneVal == 0, $"细节 ①：DetectedSaveTypeKind.None 应返回 0（实际 {noneVal}）。");
                check(zeroOverride == 0, $"细节 ①：显式 MenuSaveType=0 应返回 0（实际 {zeroOverride}）。");
                check(unknownVal == 2, $"细节 ①：Unknown 应保留兜底返回 2（实际 {unknownVal}）。");
            }
        }

        // 细节 ③：中/英文语言包均已包含 retained_wl_mapping_synced
        {
            var prev = LocalizedText.CurrentLanguage;
            try
            {
                LocalizedText.SetCurrent(LanguageService.Load("zh_CN"));
                string zh = LocalizedText.T("log", "retained_wl_mapping_synced", "");
                LocalizedText.SetCurrent(LanguageService.Load("en_US"));
                string en = LocalizedText.T("log", "retained_wl_mapping_synced", "");
                check(!string.IsNullOrWhiteSpace(zh) && zh.Contains("WL 映射区", StringComparison.Ordinal),
                    $"细节 ③：zh_CN 缺少 retained_wl_mapping_synced（实际 '{zh}'）。");
                check(!string.IsNullOrWhiteSpace(en) && en.Contains("WL mapping", StringComparison.OrdinalIgnoreCase),
                    $"细节 ③：en_US 缺少 retained_wl_mapping_synced（实际 '{en}'）。");
            }
            finally
            {
                LocalizedText.SetCurrent(prev);
            }
        }
    }
}
