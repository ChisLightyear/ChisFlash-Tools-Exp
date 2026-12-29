using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Desktop;

internal static class SuperChisChecks
{
    internal static void Run(Action<bool, string> check, string tempDir)
    {
        CheckSuperFwCodec(check);
        CheckTocCodecAndAllocation(check);
        CheckProtocolAndSdramMock(check);
        CheckCrossPageTocAppendMock(check);
        CheckMixedPendingBeforeExistingAllocation(check, tempDir);
        CheckZeroMiBScanDoesNotTouchBankRestore(check);
        CheckSuperChis01GScanPriority(check);
        CheckDeclarativeProfileAndUi(check, tempDir);
    }

    private static byte[] BuildValidFirmware(int size = 512, uint version = 24, string hw = "Chis", string fw = "WRLD", uint git = 0x24000001u)
    {
        byte[] img = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(0xC0, 4), 0xEA00000Eu);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(0xC4, 4), version);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(0xC8, 4), git);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(0xCC, 4), (uint)size);
        Encoding.ASCII.GetBytes(hw).CopyTo(img, 0xD0);
        Encoding.ASCII.GetBytes(fw).CopyTo(img, 0xD4);
        Encoding.ASCII.GetBytes("SUPERFW~DAVIDGF").CopyTo(img, 0xF0);
        byte[] hash = SHA256.HashData(img);
        hash.AsSpan(0, 16).CopyTo(img.AsSpan(0xE0, 16));
        return img;
    }

    private static void CheckSuperFwCodec(Action<bool, string> check)
    {
        byte[] valid = BuildValidFirmware();
        check(SuperFwCodec.ValidateFirmwareImage(valid, out var info, out string err) && info is not null,
            $"合法 SuperFW 固件应通过校验: {err}");
        check(info!.VersionText == "v0.24" && info.HardwareVariant == "Chis" && info.FirmwareVariant == "WRLD",
            $"SuperFW 版本摘要错误: {info.ShortSummary}");

        byte[] wrongVariant = BuildValidFirmware(hw: "SCSD");
        check(!SuperFwCodec.ValidateFirmwareImage(wrongVariant, out _, out _),
            "非 Chis 变体固件应被拒绝。");

        byte[] badSha = (byte[])valid.Clone();
        badSha[10] ^= 0xFF;
        check(!SuperFwCodec.ValidateFirmwareImage(badSha, out _, out _),
            "篡改 SHA-256 的固件应被拒绝。");

        byte[] tooBig = new byte[SuperChisLayout.FirmwareMaxBytes + 4];
        check(!SuperFwCodec.ValidateFirmwareImage(tooBig, out _, out _),
            "超过 2 MiB 的固件应被拒绝。");

        byte[] entryRom = new byte[16];
        // ARM branch to 0x080000C0 from 0x08000000: (0xC0 - 8) / 4 = 0x2E
        BinaryPrimitives.WriteUInt32LittleEndian(entryRom.AsSpan(0, 4), 0xEA00002Eu);
        check(SuperChisTocCodec.ComputeEntryAddressFromGbaRom(entryRom) == 0x080000C0u,
            "GBA ROM 入口跳转解码错误。");
    }

    private static void CheckTocCodecAndAllocation(Action<bool, string> check)
    {
        var toc = new SuperChisToc();
        toc.WriteCycles[1] = 5;
        toc.WriteCycles[2] = 5;
        var b1 = SuperChisTocCodec.AllocateBlocks(toc, 2);
        check(b1[0] == 3 && b1[1] == 4, $"磨损均衡应优先分配低擦写块 3/4，实际 [{b1[0]},{b1[1]}]。");
        check(toc.WriteCycles[3] == 1 && toc.WriteCycles[4] == 1, "分配块后应递增 WriteCycles。");

        string path = "/GBA中文汉化/马里奥赛车[Chrono].gba";
        byte bn = SuperChisTocCodec.ComputeBaseNameOffset(path);
        toc.Games.Add(new SuperChisGameEntry("AMKE", 0, 2,
            SuperChisGameEntry.AttrInGameMenu | (byte)SuperChisSaveMode.Flash512K, bn, 0x080000C0u, b1, path));

        byte[] rec1 = SuperChisTocCodec.EncodeRecord(toc);
        byte[] meta = new byte[rec1.Length * 2 + 64];
        meta.AsSpan().Fill(0xFF);
        rec1.CopyTo(meta, 0);

        check(SuperChisTocCodec.TryDecodeLatest(meta, out var parsed1) && parsed1 is not null && !parsed1.TrailingCorrupted,
            "单条 SuperChis TOC 解码失败。");
        check(parsed1!.Games.Count == 1 && parsed1.Games[0].DisplayBaseName == "马里奥赛车[Chrono].gba",
            $"中文文件名 bnoffset 切片错误: {parsed1.Games[0].DisplayBaseName}");
        check(parsed1.NextAppendOffset == rec1.Length, "NextAppendOffset 计算错误。");

        // 模拟末尾追加一条损坏记录：应回退到前一条有效记录并置 TrailingCorrupted=true
        rec1.CopyTo(meta, rec1.Length);
        meta[rec1.Length + 4] ^= 0xAA; // 破坏 CRC
        check(SuperChisTocCodec.TryDecodeLatest(meta, out var fallback) && fallback is not null && fallback.TrailingCorrupted,
            "末尾损坏记录应回退到前一条有效 TOC 并标记 TrailingCorrupted。");
        check(fallback!.ActiveOffset == 0 && fallback.RecordCount == 1, "回退 TOC 偏移错误。");

        // 验证重复块会被拒绝
        var dupToc = new SuperChisToc();
        dupToc.Games.Add(new SuperChisGameEntry("AAA1", 0, 1, 0, 0, 0x080000C0u, [1, 0, 0, 0, 0, 0, 0, 0], "/a.gba"));
        dupToc.Games.Add(new SuperChisGameEntry("BBB2", 0, 1, 0, 0, 0x080000C0u, [1, 0, 0, 0, 0, 0, 0, 0], "/b.gba"));
        byte[] dupRaw = SuperChisTocCodec.EncodeRecord(dupToc);
        check(!SuperChisTocCodec.TryDecodeLatest(dupRaw, out _), "含重复物理块的 TOC 应被拒绝。");

        // 验证 Flash512 / Flash1M 枚举映射正确
        check(SuperChisTocCodec.FromDetectedSaveType(new DetectedSaveTypeInfo(DetectedSaveTypeKind.Flash512, "FLASH512")) == SuperChisSaveMode.Flash512K,
            "Flash512 应映射为 SuperChisSaveMode.Flash512K。");
        check(SuperChisTocCodec.FromDetectedSaveType(new DetectedSaveTypeInfo(DetectedSaveTypeKind.Flash1M, "FLASH1M")) == SuperChisSaveMode.Flash1024K,
            "Flash1M 应映射为 SuperChisSaveMode.Flash1024K。");

        // 验证畸形 BlockCount/BlockMap 记录被拒绝并安全回退到前一条有效 TOC
        var badCountToc = new SuperChisToc();
        badCountToc.Games.Add(new SuperChisGameEntry("BAD0", 0, 0, 0, 0, 0x080000C0u, [3, 0, 0, 0, 0, 0, 0, 0], "/bad0.gba"));
        byte[] badCountRaw = SuperChisTocCodec.EncodeRecord(badCountToc);
        byte[] combined0 = [.. rec1, .. badCountRaw];
        check(SuperChisTocCodec.TryDecodeLatest(combined0, out var fb0) && fb0 is not null && fb0.TrailingCorrupted && fb0.Games[0].GameCode == "AMKE",
            "BlockCount==0 且含非零 BlockMap 的 TOC 应被拒绝并回退。");

        var badTailToc = new SuperChisToc();
        badTailToc.Games.Add(new SuperChisGameEntry("BAD1", 0, 1, 0, 0, 0x080000C0u, [3, 4, 0, 0, 0, 0, 0, 0], "/bad1.gba"));
        byte[] badTailRaw = SuperChisTocCodec.EncodeRecord(badTailToc);
        byte[] combined1 = [.. rec1, .. badTailRaw];
        check(SuperChisTocCodec.TryDecodeLatest(combined1, out var fb1) && fb1 is not null && fb1.TrailingCorrupted && fb1.Games[0].GameCode == "AMKE",
            "BlockMap 超出 BlockCount 槽位含非零块的 TOC 应被拒绝并回退。");
    }

    private sealed class MockSuperChisBus(bool isSuperChis, bool hideNorWhenReadOnly = false) : ISuperChisBus
    {
        private readonly byte[] nor = Enumerable.Repeat((byte)0xFF, 8 * SuperChisLayout.BlockSizeBytes).ToArray();
        private readonly byte[] fram = new byte[SuperChisLayout.FramCapacityBytes];
        private readonly Dictionary<uint, ushort> sdram = [];
        private readonly byte[] flashMap = new byte[8];
        private ushort mode;
        private int magicStep;

        internal bool IsFlashMapZero => flashMap.All(b => b == 0);
        internal void SeedFirmware(byte[] fw) => fw.CopyTo(nor, 0);
        internal void SeedBlock(byte blk, byte[] data) => data.CopyTo(nor, blk * SuperChisLayout.BlockSizeBytes);

        public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
        {
            if (buffer.Length > 4096)
                throw new InvalidOperationException($"TryReadRom chunk {buffer.Length} exceeds 4096 B limit.");
            if (isSuperChis && magicStep == 2 && byteAddress == SuperChisProtocol.MagicByteAddress)
            {
                BitConverter.GetBytes((ushort)(mode & 0x0F)).CopyTo(buffer, 0);
                return true;
            }
            if ((mode & 1) != 0)
            {
                for (int i = 0; i < buffer.Length; i += 2)
                {
                    uint addr = (uint)(byteAddress + i);
                    ushort v = sdram.TryGetValue(addr, out var val) ? val : (ushort)0x0000;
                    BitConverter.GetBytes(v).CopyTo(buffer, i);
                }
                return true;
            }
            if (hideNorWhenReadOnly && (mode & 4) == 0)
            {
                buffer.AsSpan().Fill(0xFF);
                return true;
            }
            int slot = (int)((byteAddress >> 22) & 7);
            byte phys = flashMap[slot];
            int off = (int)(byteAddress & 0x3FFFFF);
            int src = phys * SuperChisLayout.BlockSizeBytes + off;
            if (src < 0 || src + buffer.Length > nor.Length)
            {
                buffer.AsSpan().Fill(0xFF);
                return true;
            }
            Buffer.BlockCopy(nor, src, buffer, 0, buffer.Length);
            return true;
        }

        public bool TryWriteRomWord(uint wordAddress, ushort value, int timeoutMs = Timeout.Infinite)
        {
            if (isSuperChis && wordAddress == SuperChisProtocol.MagicWordAddress)
            {
                if (value == SuperChisProtocol.ExitUnlockValue && magicStep == 2)
                {
                    magicStep = 0;
                    return true;
                }
                if (magicStep == 0 && value == SuperChisProtocol.MagicUnlockValue) { magicStep = 1; return true; }
                if (magicStep == 1 && value == SuperChisProtocol.MagicUnlockValue) { magicStep = 2; return true; }
                if (magicStep == 2)
                {
                    if ((value & 0x0300) == 0x0000)
                    {
                        if ((value & 0x10) == 0) mode = (ushort)((mode & ~1) | (value & 1));
                        if ((value & 0x20) == 0) mode = (ushort)((mode & ~2) | (value & 2));
                        if ((value & 0x40) == 0) mode = (ushort)((mode & ~4) | (value & 4));
                        if ((value & 0x80) == 0) mode = (ushort)((mode & ~8) | (value & 8));
                    }
                    else if ((value & 0x0300) == 0x0100)
                    {
                        Array.Copy(flashMap, 1, flashMap, 0, 7);
                        flashMap[7] = (byte)(value & 0x1F);
                    }
                    // 对齐 superchis.vhd:224：magic_write_count=="10" 时任意写入 magic_address 后立即归 "00"。
                    magicStep = 0;
                    return true;
                }
                magicStep = 0;
                return true;
            }
            if ((mode & 1) != 0 && (mode & 4) != 0)
            {
                sdram[wordAddress << 1] = value;
                return true;
            }
            if ((mode & 1) == 0 && (mode & 4) != 0 && value == 0x30)
            {
                int slot = (int)(((wordAddress << 1) >> 22) & 7);
                byte phys = flashMap[slot];
                int secOff = (int)((wordAddress << 1) & 0x3E0000);
                nor.AsSpan(phys * SuperChisLayout.BlockSizeBytes + secOff, SuperChisLayout.DefaultSectorSizeBytes).Fill(0xFF);
            }
            return true;
        }

        public bool TryProgramRom(uint byteAddress, byte[] data, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite)
        {
            if ((mode & 4) == 0) return false;
            if (data.Length > 4096)
                throw new InvalidOperationException($"TryProgramRom chunk {data.Length} exceeds 4096 B limit.");
            if ((byteAddress & 1u) != 0 || (data.Length & 1) != 0)
                throw new InvalidOperationException($"TryProgramRom unaligned addr=0x{byteAddress:X6}, len={data.Length}.");
            if (bufferWriteBytes > 0 && data.Length > 0)
            {
                if (data.Length <= bufferWriteBytes)
                {
                    if ((byteAddress / bufferWriteBytes) != ((byteAddress + (uint)data.Length - 1) / bufferWriteBytes))
                        throw new InvalidOperationException($"TryProgramRom crossed {bufferWriteBytes} B page boundary: addr=0x{byteAddress:X6}, len={data.Length}.");
                }
                else if (byteAddress % bufferWriteBytes != 0 || data.Length % bufferWriteBytes != 0)
                {
                    throw new InvalidOperationException($"TryProgramRom unaligned multi-page write: addr=0x{byteAddress:X6}, len={data.Length}, page={bufferWriteBytes}.");
                }
            }
            int slot = (int)((byteAddress >> 22) & 7);
            byte phys = flashMap[slot];
            int src = phys * SuperChisLayout.BlockSizeBytes + (int)(byteAddress & 0x3FFFFF);
            for (int i = 0; i < data.Length; i++)
                nor[src + i] &= data[i];
            return true;
        }

        public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
        {
            int bank = (mode & 8) != 0 ? 1 : 0;
            Buffer.BlockCopy(fram, bank * SuperChisLayout.FramBankBytes + (int)byteAddress, buffer, 0, buffer.Length);
            return true;
        }

        public bool TryWriteRam(uint byteAddress, byte[] data, int timeoutMs = Timeout.Infinite)
        {
            int bank = (mode & 8) != 0 ? 1 : 0;
            Buffer.BlockCopy(data, 0, fram, bank * SuperChisLayout.FramBankBytes + (int)byteAddress, data.Length);
            return true;
        }

        public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite)
        {
            id = hideNorWhenReadOnly && (mode & 4) == 0
                ? [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]
                : [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22];
            return true;
        }

        public string DescribeLastFailure() => "mock failure";
        public void MarkWriteActivity() { }
    }

    private static void CheckProtocolAndSdramMock(Action<bool, string> check)
    {
        var nonSc = new MockSuperChisBus(isSuperChis: false);
        check(!SuperChisProtocol.TryProbe(nonSc, out _), "非 SuperChis 卡带不应通过 TryProbe。");

        var sc = new MockSuperChisBus(isSuperChis: true);
        check(SuperChisProtocol.TryProbe(sc, out ushort st) && st == 0, "SuperChis 应无损通过 TryProbe 且状态为 0。");

        // 双 Bank FRAM 往返
        byte[] save = new byte[SuperChisLayout.FramCapacityBytes];
        Random.Shared.NextBytes(save);
        SuperChisCartridgeService.WriteFram(sc, save);
        byte[] readBack = SuperChisCartridgeService.ReadFram(sc, save.Length);
        check(readBack.AsSpan().SequenceEqual(save), "SuperChis 128 KiB 双 Bank FRAM 读写不一致。");

        // 固件写入 + 目录追加 + 读回校验
        byte[] fw = BuildValidFirmware(1024);
        var geo = new NorGeometryInfo { DeviceSizeBytes = SuperChisLayout.TotalCapacityBytes, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 };
        SuperChisCartridgeService.WriteFirmware(sc, fw, geo);
        var toc = new SuperChisToc();
        SuperChisCartridgeService.CommitToc(sc, toc, geo);
        int firstOffset = toc.ActiveOffset;
        toc.Games.Add(new SuperChisGameEntry("TEST", 0, 1, (byte)SuperChisSaveMode.Sram, 0, 0x080000C0u, [3, 0, 0, 0, 0, 0, 0, 0], "/Test.gba"));
        SuperChisCartridgeService.CommitToc(sc, toc, geo);
        check(toc.ActiveOffset > firstOffset && toc.RecordCount == 2, "SuperChis 目录应支持零擦除追加写入。");

        SuperChisCartridgeService.ScanBlock0(sc, scanDirectory: true, out var fwInfo, out var scannedToc);
        check(fwInfo?.VersionText == "v0.24" && scannedToc?.Games.Count == 1, "ScanBlock0 应同时解析固件头与最新目录。");

        // SDRAM 自检并恢复 Flash 模式
        var sdramReport = SuperChisCartridgeService.RunSdramSelfTest(sc);
        check(sdramReport.Passed && sdramReport.WriteProtectVerified && sdramReport.FlashModeRestored,
            $"SDRAM 自检应全部通过: {string.Join("; ", sdramReport.Details)}");

        // 导出多块游戏途中取消必须通过 finally 复位 NOR map
        using var cancelCts = new CancellationTokenSource();
        bool canceled = false;
        try
        {
            SuperChisCartridgeService.ReadMappedGameRom(sc, [1, 2], trimToBytes: SuperChisLayout.BlockSizeBytes + 8192,
                onProgress: (_, label) => { if (label.Contains("B02")) cancelCts.Cancel(); },
                token: cancelCts.Token);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        check(canceled && sc.IsFlashMapZero, "ReadMappedGameRom 取消后必须通过 finally 恢复 NOR map 全 0。");
    }

    private static void CheckCrossPageTocAppendMock(Action<bool, string> check)
    {
        var sc = new MockSuperChisBus(isSuperChis: true);
        var geo = new NorGeometryInfo
        {
            DeviceSizeBytes = SuperChisLayout.TotalCapacityBytes,
            SectorSizeBytes = 128 * 1024,
            BufferWriteBytes = 512,
        };
        byte[] fw = BuildValidFirmware(1024);
        SuperChisCartridgeService.WriteFirmware(sc, fw, geo);

        // 构造恰好推进到 0x3DC8（距 0x203E00 仅 56 B、距 0x204000 仅 568 B）的历史 TOC 序列
        var initToc = new SuperChisToc();
        initToc.Games.Add(new SuperChisGameEntry("AMKE", 0, 2, 0x44, 1, 0x080000C0u, [1, 2, 0, 0, 0, 0, 0, 0], "/MK.gba"));
        byte[] rec = SuperChisTocCodec.EncodeRecord(initToc); // 416 B
        byte[] metaSeed = new byte[SuperChisLayout.MetadataAreaBytes];
        metaSeed.AsSpan().Fill(0xFF);
        var fillerToc = new SuperChisToc();
        int pos = 0;
        for (int i = 0; i < 110; i++)
        {
            byte[] e = SuperChisTocCodec.EncodeRecord(fillerToc); // 140 B
            e.CopyTo(metaSeed, pos);
            pos += e.Length;
        }
        rec.CopyTo(metaSeed, pos);
        pos += rec.Length;
        // pos = 15816 = 0x3DC8，追加 1 条 2 游戏记录 (692 B) = 0x407C，严格跨越 0x203E00 与 0x204000 两条 512 B 页边界！
        byte[] block0 = new byte[SuperChisLayout.BlockSizeBytes];
        block0.AsSpan().Fill(0xFF);
        fw.CopyTo(block0, 0);
        metaSeed.CopyTo(block0, (int)SuperChisLayout.MetadataOffsetBytes);
        sc.SeedBlock(0, block0);

        SuperChisCartridgeService.ScanBlock0(sc, scanDirectory: true, out _, out var scanned);
        check(scanned is not null && scanned.NextAppendOffset == pos,
            $"跨页前 ScanBlock0 应定位到 0x{pos:X4}，实际 0x{scanned?.NextAppendOffset:X4}。");

        scanned!.Games.Add(new SuperChisGameEntry("SC99", 0, 1, 0x01, 1, 0x080000C0u, [3, 0, 0, 0, 0, 0, 0, 0], "/Test.gba"));
        SuperChisCartridgeService.CommitToc(sc, scanned, geo);
        check(scanned.ActiveOffset == pos, "跨 512 B 页边界 TOC 应零擦除追加到原 NextAppendOffset。");

        SuperChisCartridgeService.ScanBlock0(sc, scanDirectory: true, out _, out var after);
        check(after is not null && after.Games.Count == 2 && after.Games[0].GameCode == "AMKE" && after.Games[1].GameCode == "SC99",
            "跨 512 B 页边界追加 TOC 后回读应完整保留全部 2 个游戏。");
    }

    private static byte[] BuildSyntheticGbaRom(int sizeBytes, string title, string code)
    {
        byte[] rom = new byte[sizeBytes];
        rom.AsSpan().Fill(0xFF);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0, 4), 0xEA00002Eu);
        byte[] logo =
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
        logo.CopyTo(rom, 0x04);
        rom.AsSpan(0xA0, 12).Clear();
        Encoding.ASCII.GetBytes(title.Length > 12 ? title[..12] : title).CopyTo(rom, 0xA0);
        Encoding.ASCII.GetBytes(code.Length > 4 ? code[..4] : code.PadRight(4, '0')).CopyTo(rom, 0xAC);
        rom[0xB0] = (byte)'0';
        rom[0xB1] = (byte)'1';
        rom[0xB2] = 0x96;
        rom[0xBC] = 0x00;
        int sum = 0;
        for (int i = 0xA0; i <= 0xBC; i++) sum += rom[i];
        rom[0xBD] = (byte)(-(sum + 0x19) & 0xFF);
        return rom;
    }

    private static void CheckMixedPendingBeforeExistingAllocation(Action<bool, string> check, string tempDir)
    {
        // 1. 直接验证 allocToc 在 [PendingGame, ExistingGame] 顺序下不会占用已有块 [1, 2]
        var source = new SuperChisToc
        {
            Games = [new SuperChisGameEntry("AMKE", 0, 2, 0x44, 1, 0x080000C0u, [1, 2, 0, 0, 0, 0, 0, 0], "/MK.gba")]
        };
        var allocToc = source.Clone();
        var pendingBlocks = SuperChisTocCodec.AllocateBlocks(allocToc, 1);
        check(pendingBlocks[0] != 0 && pendingBlocks[0] != 1 && pendingBlocks[0] != 2,
            $"混合队列分配的新块不得占用 0/1/2，实际分配到块 {pendingBlocks[0]}。");

        // 2. 通过真实 Form1 会话验证将待写入游戏移到已有 AMKE 前面的写入计划
        string romPath = Path.Combine(tempDir, "sc_pending_top.gba");
        File.WriteAllBytes(romPath, BuildSyntheticGbaRom(256 * 1024, "SUPERCHISTST", "SC99"));
        var window = new MainWindow(discover: false, themeConfigPath: Path.Combine(tempDir, "sc-mix.json"));
        try
        {
            var session = window.Session;
            var existingGame = new DetectedNorGameInfo
            {
                StartBucket = 1,
                EndBucket = 2,
                Title = "MK.gba",
                GameCode = "AMKE",
                IsMenu = false,
            };
            var existingEntry = new WaterCartEntry
            {
                HeaderGame = existingGame,
                EntrySlotOverride = 0,
                PhysicalBucketsOverride = [1, 2],
                AllocatedSizeBytesOverride = 2 * SuperChisLayout.BlockSizeBytes,
                DirectoryTitleOverride = "MK.gba",
            };
            session.ApplyScanForPreview(new WaterCartScanResult
            {
                IsSuperChis = true,
                ChipName = "S29GL01GS",
                Geometry = new NorGeometryInfo { DeviceSizeBytes = SuperChisLayout.TotalCapacityBytes, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
                SuperChisFirmware = new SuperFwHeaderInfo(0xEA00000E, 24, 0x24000001, 1673216, "Chis", "WRLD", new byte[16], "SUPERFW~DAVIDGF"),
                SuperChisDirectory = source.Clone(),
                Games = [existingGame],
                Entries = [existingEntry],
            });
            session.Import([romPath]);
            session.Move(1, -1); // 将 PendingGame 移至 ExistingGame (AMKE) 之前
            session.Edit(0, "SC_RENAMED.gba", null);
            string desc = session.DescribeSuperChisWrite();
            check(!desc.Contains("[1]") && !desc.Contains("[2]") && !desc.Contains("[0]") && desc.Contains("块 [3]"),
                $"[PendingGame, ExistingGame] 计划不应占用块 0/1/2，实际计划:\n{desc}");
            check(!desc.Contains("移除游戏"),
                $"[PendingGame, ExistingGame] 不应误判移除已有游戏，实际计划:\n{desc}");
            check(desc.Contains("SC_RENAMED.gba"),
                $"SuperChis 应保留超过 12 字节的文件名编辑，实际计划:\n{desc}");

            var prevLang = ChisFlashWaterClient.Services.LocalizedText.CurrentLanguage;
            try
            {
                ChisFlashWaterClient.Services.LocalizedText.Initialize(ChisFlashWaterClient.Services.LanguageService.Load("en_US"));
                string enDesc = session.DescribeSuperChisWrite();
                check(enDesc.Contains("blocks [3]", StringComparison.Ordinal) &&
                      !System.Text.RegularExpressions.Regex.IsMatch(enDesc, @"[\u4e00-\u9fff]"),
                    $"英文界面下 SuperChis 写入计划不应含硬编码中文，实际计划:\n{enDesc}");
            }
            finally
            {
                ChisFlashWaterClient.Services.LocalizedText.Initialize(prevLang);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class EmptyBusTransport : ICartridgeBusTransport
    {
        public int BucketWrites;
        public ChisFlashWaterClient.Programmers.ProgrammerModule? Programmer => null;
        public byte? LastAckByte => WaterDeviceProtocol.AckOk;
        public bool LastAckTimedOut => false;
        public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null) => false;
        public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite) { id = [0x09, 0x0C, 0x09, 0x0C, 0x09, 0x0C, 0x09, 0x0C]; return true; }
        public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) { buffer.AsSpan().Fill(0x09); return true; }
        public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs = Timeout.Infinite) => true;
        public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs = Timeout.Infinite) => true;
        public bool TryEraseLegacyRomChip(int timeoutMs = Timeout.Infinite) => true;
        public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite) => true;
        public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) { buffer.AsSpan().Fill(0xFF); return true; }
        public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite) => true;
        public bool TryProgramFlashSave(uint byteAddress, byte[] data) => true;
        public bool TryWriteFramSave(uint byteAddress, byte[] data) => true;
        public bool TryReadFramSave(uint byteAddress, byte[] buffer) { buffer.AsSpan().Fill(0xFF); return true; }
        public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite) => true;
        public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) { buffer.AsSpan().Fill(0xFF); return true; }
        public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite) => true;
        public bool WriteLegacyRomBucket(int bucket, int timeoutMs = Timeout.Infinite) { BucketWrites++; return true; }
        public void Open(bool carbonateFlashGbxCompatibility = false, bool initializeCartPower = false, bool useOriginalBeggarBufferHandling = false) { }
        public void Close() { }
        public string DescribeLastAckFailure() => "";
    }

    private static void CheckZeroMiBScanDoesNotTouchBankRestore(Action<bool, string> check)
    {
        var transport = new EmptyBusTransport();
        using var protocol = new WaterDeviceProtocol(transport);
        string marker = Path.Combine(Path.GetTempPath(), $"chis_bank_marker_{Guid.NewGuid():N}.txt");
        protocol.BankSaveRestore = new LegacySramRestore(marker, _ => throw new InvalidOperationException("0 MiB 扫卡不应触发断电确认弹窗。"), _ => { });
        var result = WaterCartScanner.ScanLegacyBeggar(protocol, scanContent: true);
        check(transport.BucketWrites == 0 && !File.Exists(marker) && result.Geometry.DeviceSizeBytes == 0,
            $"0 MiB 扫卡不应切桶或写锁页标记（BucketWrites={transport.BucketWrites}）。");
    }

    private sealed class SuperChis01GTransport : ICartridgeBusTransport
    {
        private readonly byte[] block0;
        private int magicStep;
        private ushort status;
        private bool statusReadable;

        public SuperChis01GTransport()
        {
            block0 = new byte[0x400];
            block0.AsSpan().Fill(0xFF);
            // Valid bootable GBA header + Nintendo logo + SuperFW signature
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_NS.gba"))
                .AsSpan(0, 0xC0).CopyTo(block0);
            "SUPERFW"u8.CopyTo(block0.AsSpan(0xA0));
            "SFW0"u8.CopyTo(block0.AsSpan(0xAC));
            byte chk = 0;
            for (int i = 0xA0; i <= 0xBC; i++) chk = unchecked((byte)(chk - block0[i]));
            block0[0xBD] = unchecked((byte)(chk - 0x19));
            BinaryPrimitives.WriteUInt32LittleEndian(block0.AsSpan(0xC0, 4), 0xEA00000Eu);
            BinaryPrimitives.WriteUInt32LittleEndian(block0.AsSpan(0xC4, 4), 24u);
            BinaryPrimitives.WriteUInt32LittleEndian(block0.AsSpan(0xC8, 4), 0x24000001u);
            BinaryPrimitives.WriteUInt32LittleEndian(block0.AsSpan(0xCC, 4), 512u);
            "Chis"u8.CopyTo(block0.AsSpan(0xD0));
            "WRLD"u8.CopyTo(block0.AsSpan(0xD4));
            "SUPERFW~DAVIDGF"u8.CopyTo(block0.AsSpan(0xF0));
            block0[0xFF] = 0;
        }

        public ChisFlashWaterClient.Programmers.ProgrammerModule? Programmer => null;
        public byte? LastAckByte => WaterDeviceProtocol.AckOk;
        public bool LastAckTimedOut => false;
        public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null) => false;
        public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite)
        {
            if ((status & SuperChisProtocol.ModeFlashWrite) != 0)
                id = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22];
            else
                id = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
            return true;
        }
        public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
        {
            if (byteAddress == SuperChisProtocol.MagicByteAddress && statusReadable)
            {
                buffer.AsSpan().Clear();
                if (buffer.Length >= 2) BinaryPrimitives.WriteUInt16LittleEndian(buffer, status);
                return true;
            }
            if (byteAddress < block0.Length)
            {
                buffer.AsSpan().Fill(0xFF);
                int copy = Math.Min(buffer.Length, block0.Length - (int)byteAddress);
                block0.AsSpan((int)byteAddress, copy).CopyTo(buffer);
                return true;
            }
            buffer.AsSpan().Fill(0xFF);
            return true;
        }
        public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
        {
            if (wordAddress != SuperChisProtocol.MagicWordAddress || bytes.Length < 2)
                return true;
            ushort val = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
            if (val == SuperChisProtocol.ExitUnlockValue && magicStep == 0)
            {
                statusReadable = false;
                return true;
            }
            if (magicStep == 0)
            {
                if (val == SuperChisProtocol.MagicUnlockValue) magicStep = 1;
                return true;
            }
            if (magicStep == 1)
            {
                magicStep = val == SuperChisProtocol.MagicUnlockValue ? 2 : 0;
                statusReadable = magicStep == 2;
                return true;
            }
            // magicStep == 2: control write per superchis.vhd:224
            if ((val & 0x0040) == 0) status = (ushort)((status & ~0x0004) | (val & 0x0004));
            if ((val & 0x0080) == 0) status = (ushort)((status & ~0x0008) | (val & 0x0008));
            magicStep = 0;
            return true;
        }
        public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs = Timeout.Infinite) => true;
        public bool TryEraseLegacyRomChip(int timeoutMs = Timeout.Infinite) => true;
        public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite) => true;
        public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) { buffer.AsSpan().Fill(0xFF); return true; }
        public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite) => true;
        public bool TryProgramFlashSave(uint byteAddress, byte[] data) => true;
        public bool TryWriteFramSave(uint byteAddress, byte[] data) => true;
        public bool TryReadFramSave(uint byteAddress, byte[] buffer) { buffer.AsSpan().Fill(0xFF); return true; }
        public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite) => true;
        public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) { buffer.AsSpan().Fill(0xFF); return true; }
        public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite) => true;
        public bool WriteLegacyRomBucket(int bucket, int timeoutMs = Timeout.Infinite) => true;
        public void Open(bool carbonateFlashGbxCompatibility = false, bool initializeCartPower = false, bool useOriginalBeggarBufferHandling = false) { }
        public void Close() { }
        public string DescribeLastAckFailure() => "";
    }

    private static void CheckSuperChis01GScanPriority(Action<bool, string> check)
    {
        var transport = new SuperChis01GTransport();
        using var protocol = new WaterDeviceProtocol(transport);
        var result = WaterCartScanner.ScanLegacyBeggar(protocol, scanContent: true);
        check(result.IsSuperChis && !result.IsOfficialMaskRomDetected,
            $"superchis-01g 关写使能扫卡必须识别为 SuperChis 而非正版卡（IsSuperChis={result.IsSuperChis}, IsOfficial={result.IsOfficialMaskRomDetected}）。");
    }

    private static void CheckDeclarativeProfileAndUi(Action<bool, string> check, string tempDir)
    {
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(nameof(Form1.BurnProfileMode.SuperChis));
        check(bundle is not null && bundle.Nor.Strategy == CartridgeWriteStrategy.SuperChisNor &&
              bundle.SaveIo.Strategy == CartridgeSaveIoStrategy.SuperChisFramDualBank,
            "SuperChis 声明式目录装配失败。");
        check(!Form1.Requires01GScanSaveBackup(new WaterCartScanResult { IsSuperChis = true, NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22] }, Form1.BurnProfileMode.SuperChis),
            "已识别 SuperChis 不应触发 1.0G 扫描前 SRAM 备份。");
        check(Form1.Requires01GScanSaveBackup(new WaterCartScanResult { IsSuperChis = false, NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22], Geometry = new NorGeometryInfo { DeviceSizeBytes = 0x08000000 } }, Form1.BurnProfileMode.SuperChis),
            "误选 SuperChis Profile 但实卡为非 SuperChis 1.0G 时必须保留 1.0G 备份保护。");

        var window = new MainWindow(discover: false, themeConfigPath: Path.Combine(tempDir, "sc-ui.json"));
        try
        {
            var session = window.Session;
            // 先验证：手动选 SuperChis 但实卡为非 SuperChis 时硬件门控必须拒绝
            var nonSc10G = new WaterCartScanResult
            {
                IsSuperChis = false,
                ChipName = "S29GL01GS",
                IsChipRecognized = true,
                NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
                Geometry = new NorGeometryInfo { DeviceSizeBytes = 0x08000000, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
            };
            session.SelectDevice(new DeviceChoice("COM1", "TEST-HW", ChisFlashWaterClient.Programmers.ProgrammerModules.Beggar, "TEST"));
            session.SelectProfile(Form1.BurnProfileMode.SuperChis);
            session.ApplyScanForPreview(nonSc10G);
            typeof(Form1).GetField("lastScannedPortName", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(session, "COM1");
            check(!session.HasVerifiedSuperChisHardware && !session.DescribeChipSave().CanExport &&
                  !session.CanMaintain(Maintenance.EraseConfiguration, out _),
                "手动选 SuperChis 但扫描非 SuperChis 硬件时必须拦截 FRAM 与目录清空。");

            var amkeGame = new DetectedNorGameInfo { StartBucket = 1, EndBucket = 2, Title = "MK.gba", GameCode = "AMKE", IsMenu = false };
            var amkeEntry = new WaterCartEntry
            {
                HeaderGame = amkeGame,
                EntrySlotOverride = 0,
                PhysicalBucketsOverride = [1, 2],
                AllocatedSizeBytesOverride = 2 * SuperChisLayout.BlockSizeBytes,
                DirectoryTitleOverride = "MK.gba",
                SourceTextOverride = "IGM",
                SaveTypeTextOverride = "FLASH 512K",
            };
            var scan = new WaterCartScanResult
            {
                IsSuperChis = true,
                ChipName = "S29GL01GS",
                IsChipRecognized = true,
                NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
                RawNorIdHex = "01 00 7E 22 28 22 01 22",
                Geometry = new NorGeometryInfo { DeviceSizeBytes = SuperChisLayout.TotalCapacityBytes, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
                SuperChisFirmware = new SuperFwHeaderInfo(0xEA00000E, 24, 0x24000001, 1673216, "Chis", "WRLD", new byte[16], "SUPERFW~DAVIDGF"),
                SuperChisDirectory = new SuperChisToc
                {
                    Games = [new SuperChisGameEntry("AMKE", 0, 2, SuperChisGameEntry.AttrInGameMenu | 4, 1, 0x080000C0, [1, 2, 0, 0, 0, 0, 0, 0], "/MK.gba")]
                },
                Games = [amkeGame],
                Entries = [amkeEntry],
            };
            session.Clear();
            session.ApplyScanForPreview(scan);
            typeof(Form1).GetField("lastScannedPortName", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(session, "COM1");
            check(session.Profile == Form1.BurnProfileMode.SuperChis && session.IsSuperChisSession && session.HasVerifiedSuperChisHardware,
                "ApplyScanForPreview 应自动切换至 SuperChis 并通过硬件确认。");
            var rows = session.Rows().ToList();
            check(rows[0].Index == -1 && rows[0].Title.Contains("SuperFW v0.24"),
                "SuperChis 列表首行应展示当前 SuperFW 固件。");
            check(rows[1].Save == "FLASH 512K" && rows[1].Patches.Contains("IGM"),
                $"SuperChis 卡内游戏应展示存档类型与属性徽章，实际 Save='{rows[1].Save}', Patches='{rows[1].Patches}'。");
            var opts0 = session.Options(0);
            check(!opts0.Sram && !opts0.Flash && !opts0.Waitcnt && !opts0.Batteryless && !opts0.CanSram && !opts0.CanFlash,
                "SuperChis 会话不应开放传统 SRAM/FLASH/WAITCNT/免电池补丁项。");
            check(session.DescribeChipSave() is { CanExport: true, SaveSizeBytes: SuperChisLayout.FramCapacityBytes },
                "SuperChis 应支持 128 KiB FRAM 芯片级存档导出。");
            check(session.CanMaintain(Maintenance.EraseConfiguration, out _) && session.CanMaintain(Maintenance.EraseNor, out _),
                "SuperChis 应支持清空目录与全片擦除维护操作。");
            bool exportRejected = false;
            try { session.ExportImage(Path.Combine(tempDir, "sc_out.gba"), default); }
            catch (NotSupportedException) { exportRejected = true; }
            check(exportRejected, "SuperChis 会话调用 ExportImage 应显式抛 NotSupportedException。");

            // P0-3: 修复工作流与 Magic 检测必须排除 SuperChis
            check(!session.CanInstallOrRecoverMenuSafe(out _) && !session.CanRepairLegacyMenuSafe(out _) &&
                  !session.CanRepairMagicMetadataSafe(out _) && !session.CanDetectMagicSupport(out _),
                "SuperChis 会话必须拦截菜单修复、Magic 升级与 Magic 能力检测。");

            // P1-3: 静态预览、合卡菜单模拟器预览与封面编辑必须隔离 SuperChis
            check(session.PreviewPng(-1) is null && !session.CanLaunchEmulatorPreview(-1, preferSelectedGame: false) &&
                  !session.CanEditCover(0) && !session.CanBatchMatchCovers,
                "SuperChis 会话必须隔离静态预览、合卡菜单模拟器预览与封面编辑。");

            // P0-1: PrepareBurnPreflight 支持 SuperChis 新增游戏 / 确认文案走 DescribeSuperChisWrite / 超容拦截
            string scRomPath = Path.Combine(tempDir, "sc_preflight_add.gba");
            byte[] scRom = new byte[0x40000];
            scRom[0x03] = 0xEA;
            "TEST"u8.CopyTo(scRom.AsSpan(0xA0));
            "ATST"u8.CopyTo(scRom.AsSpan(0xAC));
            "01"u8.CopyTo(scRom.AsSpan(0xB0));
            scRom[0xB2] = 0x96;
            // Fill valid GBA header Nintendo logo from menu_NS.gba
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_NS.gba")).AsSpan(0x04, 0x9C).CopyTo(scRom.AsSpan(0x04));
            byte chk = 0;
            for (int i = 0xA0; i <= 0xBC; i++) chk = unchecked((byte)(chk - scRom[i]));
            scRom[0xBD] = unchecked((byte)(chk - 0x19));
            File.WriteAllBytes(scRomPath, scRom);

            session.Import([scRomPath]);
            var pfAdd = session.PrepareBurnPreflight();
            check(pfAdd.CanProceed && pfAdd.ConfirmMessage.Contains("SuperChis") && pfAdd.ConfirmMessage.Contains("sc_preflight_add"),
                $"SuperChis PrepareBurnPreflight 新增游戏应放行并展示 SuperChis 确认文案，实际 ok={pfAdd.CanProceed}, err={pfAdd.BlockedMessage}, msg={pfAdd.ConfirmMessage}");
            check(session.CanLaunchEmulatorPreview(1, preferSelectedGame: true),
                "SuperChis 待写入本地 GBA ROM 应允许单游戏离线预览。");

            // P1-7: ReadGame(-1, ...) 不得抛 ArgumentOutOfRangeException，应走导出固件校验
            bool readGameIdxOk = false;
            try { session.ReadGame(-1, default); }
            catch (ArgumentOutOfRangeException) { readGameIdxOk = false; }
            catch { readGameIdxOk = true; }
            check(readGameIdxOk, "SuperChis ReadGame(-1) 不得抛 ArgumentOutOfRangeException。");

            // P0-1: 超容拦截（已占 30 块 + 再导入 2 块 = 32 > 31）
            scan.SuperChisDirectory!.Games.Clear();
            scan.SuperChisDirectory.Games.Add(
                new SuperChisGameEntry("FULL", 0, 30, 0, 1, 0x080000C0, Enumerable.Range(1, 30).Select(i => (byte)i).ToArray(), "/FULL.gba"));
            byte[] overRom = new byte[0x500000]; // 5 MiB -> needs 2 blocks
            scRom.AsSpan(0, 0xC0).CopyTo(overRom);
            string overRomPath = Path.Combine(tempDir, "sc_over_cap.gba");
            File.WriteAllBytes(overRomPath, overRom);
            session.Import([overRomPath]);
            var pfOver = session.PrepareBurnPreflight();
            check(!pfOver.CanProceed && pfOver.BlockedMessage.Length > 0,
                $"SuperChis PrepareBurnPreflight 超出 31 块时必须拦截，实际 ok={pfOver.CanProceed}");
        }
        finally
        {
            window.Close();
        }
    }
}
