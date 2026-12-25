using System.Buffers.Binary;
using ChisFlashWaterClient;

internal static class OfficialGbcSaveChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckMbc1And2KiB(check);
        CheckMbc2(check);
        CheckMbc30AndRtcFooter(check);
        CheckMbc5Mmm01AndCamera(check);
        CheckHuc1DisableByte0E(check);
        CheckHuc3And12ByteRtc(check);
        CheckMbc6SramAnd1MiBFlash(check);
        CheckMbc7Eeprom(check);
        CheckTama5And40ByteRtc(check);
        CheckHeaderSwapAndSessionReadOnly(check);
        CheckIdentityFixesAndMapperRomReader(check);
    }

    private static byte[] MakeHeader(string title, byte cartType, byte ramCode)
    {
        byte[] header = new byte[0x150];
        // 标准 GB Nintendo Logo
        byte[] logo =
        [
            0xCE, 0xED, 0x66, 0x66, 0xCC, 0x0D, 0x00, 0x0B, 0x03, 0x73, 0x00, 0x83, 0x00, 0x0C, 0x00, 0x0D,
            0x00, 0x08, 0x11, 0x1F, 0x88, 0x89, 0x00, 0x0E, 0xDC, 0xCC, 0x6E, 0xE6, 0xDD, 0xDD, 0xD9, 0x99,
            0xBB, 0xBB, 0x67, 0x63, 0x6E, 0x0E, 0xEC, 0xCC, 0xDD, 0xDC, 0x99, 0x9F, 0xBB, 0xB9, 0x33, 0x3E
        ];
        logo.CopyTo(header, 0x104);
        System.Text.Encoding.ASCII.GetBytes(title.PadRight(11)[..11]).CopyTo(header, 0x134);
        header[0x147] = cartType;
        header[0x148] = 0x05; // 1 MiB
        header[0x149] = ramCode;
        return header;
    }

    private static WaterCartScanResult MakeScan(byte[] header, string legacyMode) => new()
    {
        IsChipRecognized = false,
        IsBeggarMaxGbcMode = true,
        DetectedGbcCartridgeType = header[0x147],
        OfficialGbcHeader = header.ToArray(),
        DetectedOfficialLegacyMode = legacyMode,
    };

    private static void CheckMbc1And2KiB(Action<bool, string> check)
    {
        byte[] hdr32 = MakeHeader("ZELDA DX", 0x03, 0x03);
        var plan32 = OfficialGbcSavePlan.Create(MakeScan(hdr32, "OfficialGbcMbc1"), "OfficialGbcMbc1");
        var bus = new FakeOfficialGbcBus(hdr32, sramBytes: 0x8000);
        byte[] payload = Enumerable.Range(0, 0x8000).Select(i => (byte)((i * 31 + 7) & 0xFF)).ToArray();

        OfficialGbcSaveTransfer.Import(bus, plan32, payload);
        check(!bus.RamEnabled && bus.Mbc1BankingMode == 0, "MBC1 写完后必须关闭 RAM 并恢复模式 0。");
        check(bus.SawMbc1BankingEnable, "MBC1 开启 RAM 前必须写 0x6000=0x01。");
        var dump = OfficialGbcSaveTransfer.Export(bus, plan32, null);
        check(dump.RawSave.SequenceEqual(payload), "MBC1 32 KiB 4-bank 往返不一致。");

        byte[] hdr2k = MakeHeader("MINI2K", 0x03, 0x01);
        var plan2k = OfficialGbcSavePlan.Create(MakeScan(hdr2k, "OfficialGbcMbc1"), "OfficialGbcMbc1");
        check(plan2k.DefaultSaveBytes == 0x800, "MBC1 0x01 头应解析为 2 KiB。");
        var bus2k = new FakeOfficialGbcBus(hdr2k, sramBytes: 0x2000);
        byte[] p2k = Enumerable.Range(0, 0x800).Select(i => (byte)(i ^ 0x5A)).ToArray();
        OfficialGbcSaveTransfer.Import(bus2k, plan2k, p2k);
        check(OfficialGbcSaveTransfer.Export(bus2k, plan2k, null).RawSave.SequenceEqual(p2k), "MBC1 2 KiB 往返不一致。");
    }

    private static void CheckMbc2(Action<bool, string> check)
    {
        byte[] hdr = MakeHeader("KIRBY2", 0x06, 0x00);
        var plan = OfficialGbcSavePlan.Create(MakeScan(hdr, "OfficialGbcMbc2"), "OfficialGbcMbc2");
        var bus = new FakeOfficialGbcBus(hdr, sramBytes: 0x200, isMbc2: true);
        byte[] raw = Enumerable.Range(0, 512).Select(i => (byte)(0xF0 | (i & 0x0F))).ToArray();

        OfficialGbcSaveTransfer.Import(bus, plan, raw);
        check(!bus.RamEnabled, "MBC2 写完后必须关 RAM。");
        var dump = OfficialGbcSaveTransfer.Export(bus, plan, null);
        check(dump.RawSave.Length == 512 && dump.RawSave.All(b => (b & 0xF0) == 0) && dump.RawSave[35] == 3,
            "MBC2 512×4-bit 往返与高 4 位清零异常。");
    }

    private static void CheckMbc30AndRtcFooter(Action<bool, string> check)
    {
        byte[] hdr = MakeHeader("PM_CRYSTAL", 0x10, 0x05); // MBC30 64 KiB + RTC
        var plan = OfficialGbcSavePlan.Create(MakeScan(hdr, "OfficialGbcMbc3Rtc"), "OfficialGbcMbc3Rtc");
        check(plan.DefaultSaveBytes == 0x10000 && plan.RtcKind == OfficialGbcRtcKind.Mbc3,
            "MBC30 应识别为 64 KiB + MBC3 RTC。");

        var bus = new FakeOfficialGbcBus(hdr, sramBytes: 0x10000);
        byte[] raw = Enumerable.Range(0, 0x10000).Select(i => (byte)((i * 19 + 3) & 0xFF)).ToArray();
        OfficialGbcSaveTransfer.Import(bus, plan, raw);
        check(OfficialGbcSaveTransfer.Export(bus, plan, null).RawSave.SequenceEqual(raw),
            "MBC30 64 KiB (8 banks) 往返不一致。");

        var rtc = Mbc3RtcFooter.FromRegisters([12, 34, 15, 200, 0], 1700000000);
        byte[] withFooter = RtcSaveFooterCodec.AppendMbc3(raw, rtc);
        check(plan.TrySplitRtcFooter(withFooter, out byte[] splitRaw, out var splitMbc3, out _) &&
              splitRaw.Length == 0x10000 && splitMbc3 is { Days: 200, Hours: 15, Minutes: 34, Seconds: 12 },
            "MBC30 48 B RTC 尾标拆分异常。");
    }

    private static void CheckMbc5Mmm01AndCamera(Action<bool, string> check)
    {
        byte[] hdrCam = MakeHeader("GAMEBOYCAM", 0xFC, 0x04);
        var planCam = OfficialGbcSavePlan.Create(MakeScan(hdrCam, "OfficialGbcCamera"), "OfficialGbcCamera");
        check(planCam.DefaultSaveBytes == 0x20000, "口袋相机 MAC-GBD 应固定为 128 KiB。");
        var busCam = new FakeOfficialGbcBus(hdrCam, sramBytes: 0x20000);
        byte[] photos = Enumerable.Range(0, 0x20000).Select(i => (byte)((i * 7 + (i >> 13)) & 0xFF)).ToArray();
        OfficialGbcSaveTransfer.Import(busCam, planCam, photos);
        check(OfficialGbcSaveTransfer.Export(busCam, planCam, null).RawSave.SequenceEqual(photos),
            "口袋相机 MAC-GBD 128 KiB (16 banks) 往返不一致。");

        byte[] hdrMmm = MakeHeader("MOMOTARO", 0x0D, 0x03);
        var planMmm = OfficialGbcSavePlan.Create(MakeScan(hdrMmm, "OfficialGbcMmm01"), "OfficialGbcMmm01");
        var busMmm = new FakeOfficialGbcBus(hdrMmm, sramBytes: 0x8000);
        byte[] mmmData = Enumerable.Range(0, 0x8000).Select(i => (byte)(i * 3)).ToArray();
        OfficialGbcSaveTransfer.Import(busMmm, planMmm, mmmData);
        check(OfficialGbcSaveTransfer.Export(busMmm, planMmm, null).RawSave.SequenceEqual(mmmData),
            "MMM01 32 KiB 往返不一致。");
    }

    private static void CheckHuc1DisableByte0E(Action<bool, string> check)
    {
        byte[] hdr = MakeHeader("BOMBERMAN", 0xFF, 0x03);
        var plan = OfficialGbcSavePlan.Create(MakeScan(hdr, "OfficialGbcHuc1"), "OfficialGbcHuc1");
        var bus = new FakeOfficialGbcBus(hdr, sramBytes: 0x8000);
        byte[] data = Enumerable.Range(0, 0x8000).Select(i => (byte)(i * 5 + 1)).ToArray();
        OfficialGbcSaveTransfer.Import(bus, plan, data);
        check(bus.LastReg0000Value == 0x0E, "HuC-1 关闭 RAM 必须写入 0x0000=0x0E（对齐 FlashGBX 5.2.1）。");
        check(OfficialGbcSaveTransfer.Export(bus, plan, null).RawSave.SequenceEqual(data) && bus.LastReg0000Value == 0x0E,
            "HuC-1 32 KiB 往返或关 RAM 序列异常。");
    }

    private static void CheckHuc3And12ByteRtc(Action<bool, string> check)
    {
        byte[] hdr = MakeHeader("ROBOPON", 0xFE, 0x03);
        var plan = OfficialGbcSavePlan.Create(MakeScan(hdr, "OfficialGbcHuc3"), "OfficialGbcHuc3");
        check(plan.RtcKind == OfficialGbcRtcKind.Huc3 && plan.RtcFooterLength == 12,
            "HuC-3 应启用 12 B RTC 尾标。");

        var bus = new FakeOfficialGbcBus(hdr, sramBytes: 0x8000, huc3PackedRtc: (uint)((10 * 60 + 25) | (42 << 12)));
        byte[] sram = Enumerable.Range(0, 0x8000).Select(i => (byte)(i * 11)).ToArray();
        OfficialGbcSaveTransfer.Import(bus, plan, sram);
        var exp = OfficialGbcSaveTransfer.Export(bus, plan, null);
        check(exp.RawSave.SequenceEqual(sram) && exp.ExtraRtcFooter is { Length: 12 },
            "HuC-3 导出应返回 32 KiB SRAM + 12 B RTC 尾标。");
        uint packed = BinaryPrimitives.ReadUInt32LittleEndian(exp.ExtraRtcFooter!.AsSpan(0, 4));
        check((packed & 0xFFF) == 10 * 60 + 25 && ((packed >> 12) & 0xFFF) == 42,
            "HuC-3 12 B RTC 尾标解包数值错误。");

        // 构造带 12 B 尾标的 .sav，并推进 90 分钟写入
        byte[] footer = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(0, 4), (uint)((10 * 60 + 25) | (42 << 12)));
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(4, 8), 1_700_000_000UL);
        byte[] combined = [.. sram, .. footer];
        check(plan.TrySplitRtcFooter(combined, out byte[] splitRaw, out _, out byte[]? splitHuc3) &&
              splitRaw.Length == 0x8000 && splitHuc3 is { Length: 12 },
            "HuC-3 12 B RTC 尾标拆分失败。");

        OfficialGbcSaveTransfer.WriteHuc3RtcFooter(bus, splitHuc3!, advance: true, unixNow: 1_700_000_000L + 90 * 60);
        uint expectedAdvanced = (uint)((11 * 60 + 55) | (42 << 12));
        check(bus.Huc3PackedRtc == expectedAdvanced,
            $"HuC-3 RTC 推进 90 分钟结果不符：期望 0x{expectedAdvanced:X6}，实际 0x{bus.Huc3PackedRtc:X6}。");
    }

    private static void CheckMbc6SramAnd1MiBFlash(Action<bool, string> check)
    {
        byte[] hdr = MakeHeader("NETDEGET", 0x20, 0x00);
        var plan = OfficialGbcSavePlan.Create(MakeScan(hdr, "OfficialGbcMbc6"), "OfficialGbcMbc6");
        check(plan.DefaultSaveBytes == 0x108000, "MBC6 存档总长应为 0x108000 (32 KiB SRAM + 1 MiB Flash)。");

        var bus = new FakeOfficialGbcBus(hdr, sramBytes: 0x8000, mbc6FlashBytes: 0x100000);
        byte[] save = new byte[0x108000];
        Array.Fill(save, (byte)0xFF);
        // 填充 32 KiB SRAM 与若干非 0xFF Flash 块（覆盖首 bank、中间扇区、末尾 bank）
        for (int i = 0; i < 0x8000; i++) save[i] = (byte)((i * 13 + 9) & 0xFF);
        for (int i = 0; i < 256; i++) save[0x8000 + i] = (byte)(i ^ 0xA5);
        for (int i = 0; i < 128; i++) save[0x8000 + 0x40000 + i] = (byte)(i + 0x20);
        for (int i = 0; i < 128; i++) save[0x108000 - 128 + i] = (byte)(0xFE - i);

        OfficialGbcSaveTransfer.Import(bus, plan, save);
        check(bus.Mbc6EraseCount == 8, $"MBC6 1 MiB Flash 应执行 8 次 128 KiB 扇区擦除，实际 {bus.Mbc6EraseCount} 次。");
        check(bus.Mbc6FlashWriteBlocks == 4, $"MBC6 应跳过全 0xFF 块，仅写入 4 个非空 128 B 块，实际 {bus.Mbc6FlashWriteBlocks} 块。");
        check(!bus.Mbc6FlashEnabled && !bus.RamEnabled, "MBC6 结束后必须关闭 Flash 与 RAM 使能。");

        var dump = OfficialGbcSaveTransfer.Export(bus, plan, null);
        check(dump.RawSave.SequenceEqual(save), "MBC6 1.03 MiB (SRAM + Flash) 往返不一致。");

        // 非 LK 烧录器写入 MBC6 Flash 应明确报错
        var noLkBus = new FakeOfficialGbcBus(hdr, sramBytes: 0x8000, mbc6FlashBytes: 0x100000, supportsLk: false);
        bool threw = false;
        try { OfficialGbcSaveTransfer.Import(noLkBus, plan, save); }
        catch (NotSupportedException) { threw = true; }
        check(threw, "非 LK 烧录器写入 MBC6 Flash 应抛出 NotSupportedException。");
    }

    private static void CheckMbc7Eeprom(Action<bool, string> check)
    {
        byte[] hdr = MakeHeader("KIRBY TILT", 0x22, 0x00);
        var plan = OfficialGbcSavePlan.Create(MakeScan(hdr, "OfficialGbcMbc7"), "OfficialGbcMbc7");
        var bus = new FakeOfficialGbcBus(hdr, sramBytes: 0);

        byte[] e2k = Enumerable.Range(0, 256).Select(i => (byte)(i * 7 + 5)).ToArray();
        OfficialGbcSaveTransfer.Import(bus, plan, e2k);
        check(!bus.RamEnabled && bus.SawMbc7EnableSequence, "MBC7 必须执行 0x0000=0x0A + 0x4000=0x40 解锁并在结束后关闭。");
        check(OfficialGbcSaveTransfer.Export(bus, plan, 256).RawSave.SequenceEqual(e2k), "MBC7 256 B (2K) 往返不一致。");

        byte[] e4k = Enumerable.Range(0, 512).Select(i => (byte)(i * 11 + 3)).ToArray();
        OfficialGbcSaveTransfer.Import(bus, plan, e4k);
        check(OfficialGbcSaveTransfer.Export(bus, plan, 512).RawSave.SequenceEqual(e4k), "MBC7 512 B (4K) 往返不一致。");

        var noLk = new FakeOfficialGbcBus(hdr, sramBytes: 0, supportsLk: false);
        bool threw = false;
        try { OfficialGbcSaveTransfer.Export(noLk, plan, 256); }
        catch (NotSupportedException) { threw = true; }
        check(threw, "非 LK 烧录器读取 MBC7 EEPROM 应抛出 NotSupportedException。");
    }

    private static void CheckTama5And40ByteRtc(Action<bool, string> check)
    {
        byte[] hdr = MakeHeader("TAMAGOTCHI3", 0xFD, 0x00);
        var plan = OfficialGbcSavePlan.Create(MakeScan(hdr, "OfficialGbcTama5"), "OfficialGbcTama5");
        check(plan.DefaultSaveBytes == 32 && plan.RtcKind == OfficialGbcRtcKind.Tama5 && plan.RtcFooterLength == 40,
            "TAMA5 应识别为 32 B EEPROM + 40 B RTC 尾标。");

        var bus = new FakeOfficialGbcBus(hdr, sramBytes: 0);
        byte[] eeprom = Enumerable.Range(0, 32).Select(i => (byte)((i * 23 + 0x15) & 0xFF)).ToArray();
        OfficialGbcSaveTransfer.Import(bus, plan, eeprom);
        check(!bus.ReadCsPulse && !bus.WriteCsPulse, "TAMA5 写完后必须关闭 CS 脉冲。");

        var exp = OfficialGbcSaveTransfer.Export(bus, plan, null);
        check(exp.RawSave.SequenceEqual(eeprom) && exp.ExtraRtcFooter is { Length: 40 },
            "TAMA5 32 B EEPROM 往返或 40 B RTC 尾标导出异常。");

        byte[] combined = [.. eeprom, .. exp.ExtraRtcFooter!];
        check(plan.TrySplitRtcFooter(combined, out byte[] splitRaw, out _, out byte[]? splitRtc) &&
              splitRaw.Length == 32 && splitRtc is { Length: 40 },
            "TAMA5 72 B (32+40) 尾标拆分失败。");
    }

    private static void CheckHeaderSwapAndSessionReadOnly(Action<bool, string> check)
    {
        byte[] hdrA = MakeHeader("GAME_A", 0x1B, 0x03);
        byte[] hdrB = MakeHeader("GAME_B", 0x1B, 0x03);
        var planA = OfficialGbcSavePlan.Create(MakeScan(hdrA, "OfficialGbcMbc5"), "OfficialGbcMbc5");
        var swappedBus = new FakeOfficialGbcBus(hdrB, sramBytes: 0x8000);
        bool threwSwap = false;
        try { OfficialGbcSaveTransfer.Import(swappedBus, planA, new byte[0x8000]); }
        catch (IOException) { threwSwap = true; }
        check(threwSwap && swappedBus.SramWriteCount == 0, "正版 GB/GBC 换卡后必须中止传输，不得写入旧存档。");

        var session = new Form1 { Confirm = _ => true, Log = _ => { } };
        session.SetMode(gb: true);
        var scan = MakeScan(hdrA, "OfficialGbcMbc5");
        check(session.TryApplyOfficialDetection(scan) && session.IsOfficialGbc,
            "正版 GB/GBC 识别后会话应进入 IsOfficialGbc 状态。");
        bool threwReadOnly = false;
        try { session.EnsureWritableGbaRom(); }
        catch (InvalidOperationException) { threwReadOnly = true; }
        check(threwReadOnly, "正版 GB/GBC 必须拦截 ROM 烧录/擦除操作。");
    }

    private static void CheckIdentityFixesAndMapperRomReader(Action<bool, string> check)
    {
        // 1. 4 个识别细节修复校验
        check(CartridgeIdentityBuilder.DecodeGbcMapper(0x00, 0x00) == GbcMapperSubtype.RomOnly &&
              CartridgeIdentityBuilder.DecodeGbcMapper(0x08, 0x02) == GbcMapperSubtype.RomOnly,
            "0x00/0x08 必须解码为 RomOnly，不能混入 MBC1。");
        check(CartridgeIdentityBuilder.DecodeGbcMapper(0x13, 0x03) == GbcMapperSubtype.Mbc3 &&
              CartridgeIdentityBuilder.DecodeGbcMapper(0x10, 0x05) == GbcMapperSubtype.Mbc30Rtc,
            "0x11~0x13 应为无 RTC 的 MBC3，0x10+0x05 应为 MBC30+RTC。");

        byte[] mbc3NoRtcHdr = MakeHeader("WARIOLAND2", 0x13, 0x03);
        var mbc3NoRtcPlan = OfficialGbcSavePlan.Create(MakeScan(mbc3NoRtcHdr, "OfficialGbcMbc3Rtc"), "OfficialGbcMbc3Rtc");
        check(mbc3NoRtcPlan.RtcKind == OfficialGbcRtcKind.None, "无 RTC 的 MBC3 (0x13) 不得开启 RTC 尾标。");

        check(CartridgeIdentityBuilder.DecodeGbcMapper(0x99, 0x00) == GbcMapperSubtype.Unknown &&
              !OfficialCartridgeDetector.TryMapGbcCartridgeType(0x99, out _),
            "未知 0x0147 Mapper 字节必须标记为 Unknown，不得瞎猜成 MBC5。");
        check(CartridgeIdentityBuilder.TryDecodeGbcRomSizeBytes(0x99) is null,
            "未知 0x0148 ROM 容量字节必须返回 null，不得默认填 32 KiB。");

        // 2. 正版 GB/GBC Mapper ROM 导出器全量切页测试
        // 2.1 ROM ONLY：32 KiB 零写命令
        var romOnlyBus = new FakeGbcRomBus(GbcMapperSubtype.RomOnly, 0x8000);
        byte[] dumpRomOnly = OfficialGbcRomReader.Read(romOnlyBus, GbcMapperSubtype.RomOnly, 0x8000);
        check(romOnlyBus.BusWriteCount == 0 && dumpRomOnly.SequenceEqual(romOnlyBus.RomImage),
            "ROM ONLY 导出不得发送任何 Mapper 切页写命令，且数据须完整一致。");

        // 2.2 MBC1（1 MiB 跨 0x20 边界，bank 0x20 从 0x0000 窗口读）
        var mbc1Bus = new FakeGbcRomBus(GbcMapperSubtype.Mbc1, 0x100000);
        check(OfficialGbcRomReader.Read(mbc1Bus, GbcMapperSubtype.Mbc1, 0x100000).SequenceEqual(mbc1Bus.RomImage),
            "MBC1 1 MiB (含 bank 0x20/0x40 边界) ROM 导出不一致。");

        // 2.3 MBC1M（512 KiB 跨 0x10 边界，高位在 bit4）
        var mbc1mBus = new FakeGbcRomBus(GbcMapperSubtype.Mbc1M, 0x80000);
        check(OfficialGbcRomReader.Read(mbc1mBus, GbcMapperSubtype.Mbc1M, 0x80000).SequenceEqual(mbc1mBus.RomImage),
            "MBC1M 512 KiB (含 bank 0x10 边界) ROM 导出不一致。");

        // 2.4 MBC5（4 MiB 跨 256 bank 高位 0x3000）
        var mbc5Bus = new FakeGbcRomBus(GbcMapperSubtype.Mbc5, 0x400000 + 0x8000); // > 4 MiB 触发 bank 256/257
        check(OfficialGbcRomReader.Read(mbc5Bus, GbcMapperSubtype.Mbc5, mbc5Bus.RomImage.Length).SequenceEqual(mbc5Bus.RomImage),
            "MBC5 跨 256 bank (0x3000 高位) ROM 导出不一致。");

        // 2.5 MBC6（256 KiB 按 8 KiB bank 导出）
        var mbc6Bus = new FakeGbcRomBus(GbcMapperSubtype.Mbc6, 0x40000);
        check(OfficialGbcRomReader.Read(mbc6Bus, GbcMapperSubtype.Mbc6, 0x40000).SequenceEqual(mbc6Bus.RomImage),
            "MBC6 8 KiB bank ROM 导出不一致。");

        // 2.6 MMM01（1 MiB 跨 32 bank 边界复位重映射）
        var mmmBus = new FakeGbcRomBus(GbcMapperSubtype.Mmm01, 0x100000);
        check(OfficialGbcRomReader.Read(mmmBus, GbcMapperSubtype.Mmm01, 0x100000).SequenceEqual(mmmBus.RomImage) && mmmBus.ResetCount == 2,
            $"MMM01 1 MiB ROM 导出不一致或复位次数异常（ResetCount={mmmBus.ResetCount}）。");

        // 2.7 TAMA5（256 KiB 走 0xA001=0/1 切页）
        var tamaBus = new FakeGbcRomBus(GbcMapperSubtype.Tama5, 0x40000);
        check(OfficialGbcRomReader.Read(tamaBus, GbcMapperSubtype.Tama5, 0x40000).SequenceEqual(tamaBus.RomImage) && !tamaBus.CsPulseLeftOn,
            "TAMA5 256 KiB ROM 导出不一致或结束未关 CS Pulse。");

        // 2.8 口袋相机 MAC-GBD（256 KiB 走 0x2000 切页）
        var camBus = new FakeGbcRomBus(GbcMapperSubtype.PocketCamera, 0x40000);
        check(OfficialGbcRomReader.Read(camBus, GbcMapperSubtype.PocketCamera, 0x40000).SequenceEqual(camBus.RomImage),
            "口袋相机 MAC-GBD ROM 导出不一致。");
    }

    private sealed class FakeGbcRomBus : IOfficialGbcBus
    {
        private readonly GbcMapperSubtype mapper;
        public byte[] RomImage { get; }
        public int BusWriteCount { get; private set; }
        public int ResetCount { get; private set; }
        public bool CsPulseLeftOn { get; private set; }

        private int reg2000;
        private int reg3000;
        private int reg4000;
        private int mmmBaseBank;
        private int mmmSubBank;
        private bool mmmMapped;
        private bool tamaEnabled;
        private byte tamaReg;
        private int tamaBankLo;
        private int tamaBankHi;

        public FakeGbcRomBus(GbcMapperSubtype mapper, int sizeBytes)
        {
            this.mapper = mapper;
            RomImage = new byte[sizeBytes];
            int bankSize = mapper == GbcMapperSubtype.Mbc6 ? 0x2000 : 0x4000;
            for (int b = 0; b < sizeBytes / bankSize; b++)
            {
                int start = b * bankSize;
                for (int i = 0; i < bankSize; i++)
                    RomImage[start + i] = (byte)((b * 37 + (i >> 6) * 13 + (i & 0x3F)) & 0xFF);
            }
        }

        public byte[] ReadRom(uint address, int length)
        {
            int bankSize = mapper == GbcMapperSubtype.Mbc6 ? 0x2000 : 0x4000;
            int bank = mapper switch
            {
                GbcMapperSubtype.RomOnly => (int)(address / 0x4000),
                GbcMapperSubtype.Mbc1 => address < 0x4000 ? (reg4000 << 5) : ((reg4000 << 5) | (reg2000 & 0x1F)),
                GbcMapperSubtype.Mbc1M => address < 0x4000 ? (reg4000 << 4) : ((reg4000 << 4) | (reg2000 & 0x0F)),
                GbcMapperSubtype.Mbc5 or GbcMapperSubtype.Mbc5Rumble or GbcMapperSubtype.Mbc7 =>
                    address < 0x4000 ? 0 : ((reg3000 << 8) | reg2000),
                GbcMapperSubtype.Mbc6 => address < 0x4000 ? 0 : reg2000,
                GbcMapperSubtype.Mmm01 => address < 0x4000 ? mmmBaseBank : (mmmBaseBank + mmmSubBank),
                GbcMapperSubtype.Tama5 => address < 0x4000 ? 0 : ((tamaBankHi << 4) | tamaBankLo),
                _ => address < 0x4000 ? 0 : reg2000,
            };
            int src = bank * bankSize + (int)(address % (uint)bankSize);
            return RomImage.AsSpan(src, length).ToArray();
        }

        public void WriteBusByte(uint address, byte value)
        {
            BusWriteCount++;
            if (mapper == GbcMapperSubtype.Mmm01)
            {
                if (address == 0x2000 && !mmmMapped) mmmBaseBank = value;
                else if (address == 0x0000 && value == 0x40) mmmMapped = true;
                else if (address == 0x2100) mmmSubBank = value;
                return;
            }
            if (address is 0x2000 or 0x2100) reg2000 = value;
            else if (address == 0x3000) reg3000 = value;
            else if (address == 0x4000) reg4000 = value;
        }

        public void WriteSramByte(uint address, byte value)
        {
            if (address == 0xA001) { tamaReg = value; if (value == 0x0A) tamaEnabled = true; return; }
            if (address == 0xA000)
            {
                if (tamaReg == 0x00) tamaBankLo = value & 0x0F;
                else if (tamaReg == 0x01) tamaBankHi = value & 0x0F;
            }
        }

        public byte ReadSramByte(uint address) => tamaEnabled ? (byte)0x01 : (byte)0x00;
        public void ReadSram(uint address, Span<byte> destination) => destination.Fill(0xFF);
        public void WriteSram(uint address, ReadOnlySpan<byte> data) { }
        public void ResetMbc() { ResetCount++; mmmMapped = false; }
        public void SetCsPulse(bool readPulse, bool writePulse) { CsPulseLeftOn = readPulse || writePulse; }
        public bool SupportsMbc7Eeprom => false;
        public void ReadMbc7Eeprom(uint address, Span<byte> destination) => throw new NotSupportedException();
        public void WriteMbc7Eeprom(uint address, ReadOnlySpan<byte> data) => throw new NotSupportedException();
        public bool SupportsMbc6FlashWrite => false;
        public void BeginMbc6FlashWrite() => throw new NotSupportedException();
        public void WriteMbc6FlashBlock(uint address, byte[] data) => throw new NotSupportedException();
        public byte[]? TransferByLink(byte[]? input) => null;
    }

    private sealed class FakeOfficialGbcBus : IOfficialGbcBus
    {
        private readonly byte[] header;
        private readonly byte[] sram;
        private readonly byte[] mbc6Flash;
        private readonly byte[] mbc7Eeprom = new byte[512];
        private readonly byte[] tama5Eeprom = new byte[32];
        private readonly byte[] tama5Rtc = new byte[32];
        private readonly bool isMbc2;
        private readonly bool supportsLk;
        private int ramBank;
        private int mbc6FlashBank;
        private byte tama5Reg;
        private byte tama5DataInLo;
        private byte tama5DataInHi;
        private byte tama5AddrHiCmd;
        private byte tama5AddrLo;
        private byte tama5OutByte;
        private bool tama5Enabled;
        private byte huc3Mode;
        private int huc3ReadNibbleIdx;
        private int huc3WriteNibbleIdx;
        private uint huc3WriteAccum;

        public bool RamEnabled { get; private set; }
        public byte Mbc1BankingMode { get; private set; }
        public bool SawMbc1BankingEnable { get; private set; }
        public byte LastReg0000Value { get; private set; }
        public bool SawMbc7EnableSequence { get; private set; }
        public bool Mbc6FlashEnabled { get; private set; }
        public int Mbc6EraseCount { get; private set; }
        public int Mbc6FlashWriteBlocks { get; private set; }
        public int SramWriteCount { get; private set; }
        public bool ReadCsPulse { get; private set; }
        public bool WriteCsPulse { get; private set; }
        public uint Huc3PackedRtc { get; private set; }

        public FakeOfficialGbcBus(byte[] header, int sramBytes, int mbc6FlashBytes = 0, bool isMbc2 = false,
            bool supportsLk = true, uint huc3PackedRtc = 0)
        {
            this.header = header.ToArray();
            sram = new byte[Math.Max(1, sramBytes)];
            mbc6Flash = new byte[Math.Max(1, mbc6FlashBytes)];
            Array.Fill(mbc6Flash, (byte)0xFF);
            this.isMbc2 = isMbc2;
            this.supportsLk = supportsLk;
            Huc3PackedRtc = huc3PackedRtc;
        }

        public bool SupportsMbc7Eeprom => supportsLk;
        public bool SupportsMbc6FlashWrite => supportsLk;

        public byte[] ReadRom(uint address, int length)
        {
            if (address == 0 && length <= header.Length) return header[..length];
            if (Mbc6FlashEnabled && address >= 0x4000 && address < 0x6000)
            {
                if (length == 1) return [0x80]; // 擦除/写入状态就绪 0x80
                int src = mbc6FlashBank * 0x2000 + (int)(address - 0x4000);
                return mbc6Flash.AsSpan(src, length).ToArray();
            }
            return new byte[length];
        }

        public void WriteBusByte(uint address, byte value)
        {
            if (address == 0x0000)
            {
                LastReg0000Value = value;
                if (value is 0x0B or 0x0C or 0x0D) { huc3Mode = value; return; }
                RamEnabled = (value & 0x0F) == 0x0A;
                return;
            }
            if (address == 0x6000)
            {
                Mbc1BankingMode = value;
                if (value == 1) SawMbc1BankingEnable = true;
                return;
            }
            if (address == 0x4000)
            {
                if (RamEnabled && value == 0x40) SawMbc7EnableSequence = true;
                if (Mbc6FlashEnabled && value == 0x30)
                {
                    int sectorStart = (mbc6FlashBank / 16) * 0x20000;
                    mbc6Flash.AsSpan(sectorStart, Math.Min(0x20000, mbc6Flash.Length - sectorStart)).Fill(0xFF);
                    Mbc6EraseCount++;
                    return;
                }
                ramBank = value;
                return;
            }
            if (address == 0x0400) { ramBank = value; return; }
            if (address == 0x0C00) { Mbc6FlashEnabled = value != 0; return; }
            if (address == 0x2000) { mbc6FlashBank = value; return; }
        }

        public void WriteSramByte(uint address, byte value)
        {
            // HuC-3 寄存器写
            if (header[0x147] == 0xFE && address == 0xA000)
            {
                if (huc3Mode == 0x0B)
                {
                    if (value == 0x40) { huc3ReadNibbleIdx = 0; huc3WriteNibbleIdx = 0; huc3WriteAccum = 0; }
                    else if ((value & 0xF0) == 0x30 && huc3WriteNibbleIdx < 6)
                    {
                        huc3WriteAccum |= (uint)(value & 0x0F) << (huc3WriteNibbleIdx * 4);
                        huc3WriteNibbleIdx++;
                    }
                    else if (value == 0x61)
                    {
                        Huc3PackedRtc = huc3WriteAccum & 0x00FF_FFFFu;
                    }
                }
                return;
            }

            // TAMA5 寄存器机
            if (address == 0xA001)
            {
                tama5Reg = value;
                if (value == 0x0A) tama5Enabled = true;
                return;
            }
            if (address == 0xA000)
            {
                switch (tama5Reg)
                {
                    case 0x04: tama5DataInLo = (byte)(value & 0x0F); break;
                    case 0x05: tama5DataInHi = (byte)(value & 0x0F); break;
                    case 0x06: tama5AddrHiCmd = value; break;
                    case 0x07:
                        tama5AddrLo = (byte)(value & 0x0F);
                        if (tama5AddrHiCmd == 0x08)
                        {
                            // RTC 页读写
                            int page = (tama5AddrLo >> 1) & 3;
                            int idx = page * 8 + (tama5DataInLo >> 1);
                            bool isRead = (tama5AddrLo & 1) == 1;
                            if (isRead)
                            {
                                byte b = tama5Rtc[idx];
                                tama5OutByte = (tama5DataInLo & 1) == 0 ? (byte)(b & 0x0F) : (byte)(b >> 4);
                            }
                            else
                            {
                                if ((tama5DataInLo & 1) == 0) tama5Rtc[idx] = (byte)((tama5Rtc[idx] & 0xF0) | (tama5DataInHi & 0x0F));
                                else tama5Rtc[idx] = (byte)((tama5Rtc[idx] & 0x0F) | ((tama5DataInHi & 0x0F) << 4));
                            }
                        }
                        else if (tama5AddrHiCmd != 0x04)
                        {
                            int idx = ((tama5AddrHiCmd & 1) << 4) | tama5AddrLo;
                            bool isRead = (tama5AddrHiCmd & 0x02) != 0;
                            if (isRead) tama5OutByte = tama5Eeprom[idx];
                            else tama5Eeprom[idx] = (byte)((tama5DataInHi << 4) | tama5DataInLo);
                        }
                        break;
                }
            }
        }

        public byte ReadSramByte(uint address)
        {
            if (header[0x147] == 0xFE && address == 0xA000)
            {
                byte nib = (byte)((Huc3PackedRtc >> (huc3ReadNibbleIdx * 4)) & 0x0F);
                huc3ReadNibbleIdx++;
                return nib;
            }
            if (header[0x147] == 0xFD && address == 0xA000)
            {
                if (!tama5Enabled) return 0x00;
                if (tama5Reg == 0x0D) return (byte)((tama5OutByte >> 4) & 0x0F);
                if (tama5Reg == 0x0C) return (byte)(tama5OutByte & 0x0F);
                return 0x01;
            }
            return 0xFF;
        }

        public void ReadSram(uint address, Span<byte> destination)
        {
            if (!RamEnabled) { destination.Fill(0xFF); return; }
            int bankSize = header[0x147] == 0x20 ? 0x1000 : 0x2000;
            int src = ramBank * bankSize + (int)(address - 0xA000);
            sram.AsSpan(src, destination.Length).CopyTo(destination);
            if (isMbc2)
                for (int i = 0; i < destination.Length; i++) destination[i] |= 0xF0;
        }

        public void WriteSram(uint address, ReadOnlySpan<byte> data)
        {
            if (!RamEnabled) return;
            SramWriteCount++;
            int bankSize = header[0x147] == 0x20 ? 0x1000 : 0x2000;
            int dst = ramBank * bankSize + (int)(address - 0xA000);
            data.CopyTo(sram.AsSpan(dst, data.Length));
        }

        public void ResetMbc() { }
        public void SetCsPulse(bool readPulse, bool writePulse) { ReadCsPulse = readPulse; WriteCsPulse = writePulse; }

        public void ReadMbc7Eeprom(uint address, Span<byte> destination) =>
            mbc7Eeprom.AsSpan((int)address, destination.Length).CopyTo(destination);

        public void WriteMbc7Eeprom(uint address, ReadOnlySpan<byte> data) =>
            data.CopyTo(mbc7Eeprom.AsSpan((int)address, data.Length));

        public void BeginMbc6FlashWrite() { }

        public void WriteMbc6FlashBlock(uint address, byte[] data)
        {
            int dst = mbc6FlashBank * 0x2000 + (int)(address - 0x4000);
            data.CopyTo(mbc6Flash, dst);
            Mbc6FlashWriteBlocks++;
        }

        public byte[]? TransferByLink(byte[]? input) => null;
    }
}
