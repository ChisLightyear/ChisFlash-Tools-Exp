using System.Buffers.Binary;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;

internal static class BaconProgrammerChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckBulkProtocolFraming(check);
        CheckFirmwareProbeAndDiscovery(check);
        CheckChisBreadBaconEndToEnd(check);
        CheckBeggarBaconEndToEnd(check);
        CheckSessionModeLockingAndManualSwitch(check);
        CheckAuditFixesRegression(check);
        CheckCh347DriverServiceAndBundledPackage(check);
    }

    private static void CheckBulkProtocolFraming(Action<bool, string> check)
    {
        var pipe = new FakeCh347BulkPipe();
        using var dev = new Ch347UsbBulkSpiDevice(pipe, "CH347::0");
        dev.Configure(new Ch347SpiSettings(Mode: 3, ClockDivisor: 1, MsbFirst: true, AutoDeassertCs1: true));
        check(pipe.ConfigPackets.Count == 1 && pipe.ConfigPackets[0].Length == 29 &&
              pipe.ConfigPackets[0][0] == 0xC0 &&
              pipe.ConfigPackets[0][1] == 26 && pipe.ConfigPackets[0][2] == 0 &&
              pipe.ConfigPackets[0][5] == 0x04 && pipe.ConfigPackets[0][6] == 0x01 &&
              pipe.ConfigPackets[0][9] == 0x02 && pipe.ConfigPackets[0][11] == 0x01 &&
              pipe.ConfigPackets[0][14] == 0x02 &&
              pipe.ConfigPackets[0][15] == (1 << 3) &&
              pipe.ConfigPackets[0][17] == 0x00,
              "CH347 Bulk 0xC0 Mode 3 配置帧");

        dev.Configure(new Ch347SpiSettings(Mode: 0, ClockDivisor: 0, MsbFirst: true, AutoDeassertCs1: false));
        check(pipe.ConfigPackets[1][9] == 0x00 && pipe.ConfigPackets[1][11] == 0x00 &&
              pipe.ConfigPackets[1][15] == 0x00,
              "CH347 Bulk 0xC0 Mode 0 配置帧");

        byte[] tx = Enumerable.Range(0, 1200).Select(i => (byte)(i * 37 + 13)).ToArray();
        byte[] rx = new byte[tx.Length];
        dev.Transfer(Ch347ChipSelectMode.Cs1AndCs2, tx, rx);
        check(pipe.CsPackets.Count >= 2 &&
              pipe.CsPackets[0][0] == 0xC1 && pipe.CsPackets[0][3] == 0x80 && pipe.CsPackets[0][8] == 0x80 &&
              pipe.CsPackets[^1][3] == 0xC0 && pipe.CsPackets[^1][8] == 0xC0,
              "CH347 Bulk 0xC1 三片选拉低与释放");
        check(pipe.IoChunkLengths.SequenceEqual([507, 507, 186]) &&
              rx.Select((b, i) => (byte)(b ^ 0xFF)).SequenceEqual(tx),
              "CH347 Bulk 0xC2 超 507B 自动分包与回读");

        pipe.CsPackets.Clear();
        dev.Transfer(Ch347ChipSelectMode.Cs1, [0xAA], Span<byte>.Empty);
        check(pipe.CsPackets[0][3] == 0x80 && pipe.CsPackets[0][8] == 0xC0, "CH347 Bulk Cs1 片选");
        pipe.CsPackets.Clear();
        dev.Transfer(Ch347ChipSelectMode.Cs2, [0x04], Span<byte>.Empty);
        check(pipe.CsPackets[0][3] == 0xC0 && pipe.CsPackets[0][8] == 0x80, "CH347 Bulk Cs2 片选");
    }

    private static void CheckFirmwareProbeAndDiscovery(Action<bool, string> check)
    {
        var chisHw = new FakeChisBreadBaconHardware();
        var beggarHw = new FakeBeggarBaconHardware();
        var beggarClampedHw = new FakeBeggarBaconHardware { ClampCs2ToZero = true };
        var blankHw = new FakeBlankSpiDevice();

        check(BaconFirmwareProbe.Identify(beggarHw) == ProgrammerModules.BeggarBacon, "探测识别叫花培根（cs2 双次采样回环）");
        check(beggarHw.IllegalPoweredBusStates == 0 && beggarHw.PowerEvents.Count > 0 && beggarHw.PowerEvents[^1] == "OFF",
            "叫花培根探测先断电且 0 次带电非法控制线组合");
        check(!beggarHw.UsedBusCrossLoopback, "叫花培根主回环（cs2 延迟寄存器）一次命中，无需驱动 24 位总线");
        check(BaconFirmwareProbe.Identify(beggarClampedHw) == ProgrammerModules.BeggarBacon &&
              beggarClampedHw.IllegalPoweredBusStates == 0 && beggarClampedHw.CurrentPower == "OFF",
            "探测识别叫花培根（cs2 钳位时 48-bit 回环且断电无害）");
        check(BaconFirmwareProbe.Identify(chisHw) == ProgrammerModules.ChisBreadBacon, "探测识别 ChisBread Bacon");
        check(chisHw.PowerHistory.All(p => p != "5V") && !chisHw.Powered3v3, "ChisBread 探测全程断电");
        check(BaconFirmwareProbe.Identify(blankHw) is null, "未知设备探测返回 null");

        var oldEnum = Ch347DeviceDiscovery.TestEnumerator;
        var oldOpen = Ch347DeviceDiscovery.TestOpener;
        try
        {
            Ch347DeviceDiscovery.TestEnumerator = _ =>
            [
                new("0", "USB\\VID_1A86&PID_55DB\\0", "CH347", 1, 1, false),
                new("1", "USB\\VID_1A86&PID_55DB\\1", "CH347", 1, 1, false),
            ];
            Ch347DeviceDiscovery.TestOpener = locator => locator == "0"
                ? new FakeChisBreadBaconHardware()
                : new FakeBeggarBaconHardware();

            var provider = new Ch347ProgrammerDiscoveryProvider();
            var passive = provider.Discover(activeProbe: false, null).ToArray();
            check(passive.Length == 2 && passive.All(p => p.Module is null && p.PortName.StartsWith("CH347::")),
                "CH347 被动枚举不探测固件");

            var active = provider.Discover(activeProbe: true, null).ToArray();
            check(active[0].PortName == "CH347::0" && active[0].Module == ProgrammerModules.ChisBreadBacon &&
                  active[1].PortName == "CH347::1" && active[1].Module == ProgrammerModules.BeggarBacon,
                "CH347 主动探测区分两种 Bacon");
        }
        finally
        {
            Ch347DeviceDiscovery.TestEnumerator = oldEnum;
            Ch347DeviceDiscovery.TestOpener = oldOpen;
        }
    }

    private static void CheckChisBreadBaconEndToEnd(Action<bool, string> check)
    {
        var hw = new FakeChisBreadBaconHardware();
        var transport = new ChisBreadBaconTransport(hw, null, default, _ => { }, ProgrammerModules.ChisBreadBacon, delay: _ => { });
        transport.Open(initializeCartPower: true);
        using var protocol = new WaterDeviceProtocol(transport);

        check(hw.Powered3v3 && !hw.Powered5v, "ChisBread 打开后切 3.3V");
        check(!transport.SupportsGbcMbc7Eeprom && !transport.SupportsGbcMbc6FlashWrite &&
              transport.SupportsGbaEeprom && transport.SupportsGbaAtmelFlash && transport.SupportsGbaDacsWrite,
              "ChisBread 传输能力位");

        // 1. NOR ID & 跨 128 KiB 边界 + 奇偶未对齐读取
        check(protocol.TryReadLegacyNorId(out byte[] id) &&
              id.SequenceEqual(FakeGbaCart.ExpectedId), "ChisBread 读取 GBA NOR ID");

        byte[] readCross = new byte[0x4000];
        check(protocol.TryReadRom(0x1E000, readCross) &&
              readCross.SequenceEqual(hw.Cart.Rom.AsSpan(0x1E000, 0x4000).ToArray()),
              "ChisBread 跨 128 KiB 边界读取");

        byte[] oddRead = new byte[7];
        check(protocol.TryReadRom(0x101, oddRead) &&
              oddRead.SequenceEqual(hw.Cart.Rom.AsSpan(0x101, 7).ToArray()),
              "ChisBread 奇地址奇长度读取");

        // 2. 三层写卡引擎（擦除 + Buffer 编程 + SmartDiff + Verify）
        var geo = new NorGeometryInfo
        {
            DeviceSizeBytes = hw.Cart.Rom.Length,
            SectorCount = hw.Cart.Rom.Length / 0x20000,
            SectorSizeBytes = 0x20000,
            BufferWriteBytes = 64,
        };
        var backend = GbaNorBackends.Create(protocol, geo, isWaterLink: false, directLinear: true, bufferWriteBytes: 64);
        byte[] patch = Enumerable.Range(0, 0x20000).Select(i => (byte)(0x55 ^ (i * 29) ^ (i >> 8))).ToArray();
        var plan = new NorWritePlan(
            [new NorWriteStage("test", [new NorWritePatch(0x20000, patch)])],
            new NorWriteOptions(SmartDiff: true, VerifyAfterWrite: true));
        var res1 = NorFlashWriteEngine.Execute(backend, plan);
        check(res1.ErasedSectors == 1 && res1.ProgrammedBytes == 0x20000 &&
              hw.Cart.Rom.AsSpan(0x20000, 0x20000).SequenceEqual(patch),
              "ChisBread 三层写卡引擎 Buffer 编程 + Verify");

        var res2 = NorFlashWriteEngine.Execute(backend, plan);
        check(res2.ErasedSectors == 0 && res2.ProgrammedBytes == 0 && res2.SkippedIdenticalSectors == 1,
              "ChisBread SmartDiff 二次写入零擦写");

        // 3. 单字编程（bufferWriteBytes = 0）
        byte[] singleBuf = [0x12, 0x34, 0x56, 0x78];
        check(protocol.TryWriteGbaNorCommands([(0x555, 0xAA), (0x2AA, 0x55), (0x555, 0x80), (0x555, 0xAA), (0x2AA, 0x55), (0x20000 >> 1, 0x30)], 2000) &&
              protocol.TryProgramRom(0x20000, singleBuf, bufferWriteBytes: 0) &&
              hw.Cart.Rom.AsSpan(0x20000, 4).SequenceEqual(singleBuf),
              "ChisBread 单字编程");

        // 4. GBA SRAM / Flash 存档 / EEPROM
        byte[] sram = Enumerable.Range(0, 128).Select(i => (byte)(i * 11 + 3)).ToArray();
        byte[] sramOut = new byte[sram.Length];
        check(protocol.TryWriteRam(0x10, sram) && protocol.TryReadRam(0x10, sramOut) && sramOut.SequenceEqual(sram),
              "ChisBread GBA SRAM 读写");

        byte[] flashSave = Enumerable.Range(0, 64).Select(i => (byte)(0xA0 + i)).ToArray();
        byte[] flashOut = new byte[flashSave.Length];
        check(protocol.TryProgramFlashSave(0x200, flashSave) && protocol.TryReadRam(0x200, flashOut) && flashOut.SequenceEqual(flashSave),
              "ChisBread GBA 存档 Flash 编程");

        byte[] eeIn = Enumerable.Range(0, 64).Select(i => (byte)(i * 7 + 0x21)).ToArray();
        byte[] eeOut = new byte[eeIn.Length];
        protocol.WriteGbaEeprom(false, 2, eeIn);
        protocol.ReadGbaEeprom(false, 2, eeOut);
        check(eeOut.SequenceEqual(eeIn), "ChisBread GBA 4K EEPROM 读写");

        // 5. GBC 必须拒绝
        bool gbcRejected = false;
        try { protocol.TryReadGbc(0, new byte[4]); }
        catch (NotSupportedException) { gbcRejected = true; }
        check(gbcRejected, "ChisBread 拒绝 GBC 读取");

        bool v5Rejected = false;
        try { protocol.SetCartPower(2); }
        catch (NotSupportedException) { v5Rejected = true; }
        check(v5Rejected, "ChisBread 拒绝 5V 上电");

        transport.Close();
        check(!hw.Powered3v3 && !hw.Powered5v && hw.Disposed, "ChisBread 关闭后断电释放");
    }

    private static void CheckBeggarBaconEndToEnd(Action<bool, string> check)
    {
        var hw = new FakeBeggarBaconHardware();
        var transport = new BeggarBaconTransport(hw, null, default, _ => { }, ProgrammerModules.BeggarBacon, delay: _ => { });
        transport.Open(initializeCartPower: true);
        using var protocol = new WaterDeviceProtocol(transport);

        check(transport.SupportsGbaEeprom && transport.SupportsGbaAtmelFlash && transport.SupportsGbaDacsWrite &&
              transport.SupportsGbcMbc7Eeprom && transport.SupportsGbcMbc6FlashWrite,
              "叫花培根全能力位");

        // 1. GBA 3.3V：NOR ID / 跨 128 KiB 读 / 三层写卡引擎 / 单字编程 / SRAM / Flash / EEPROM
        check(protocol.TryReadLegacyNorId(out byte[] id) && id.SequenceEqual(FakeGbaCart.ExpectedId),
              "叫花培根读取 GBA NOR ID");
        check(hw.PowerEvents.SequenceEqual(["3.3V", "OFF", "3.3V"]), "叫花培根初始 3.3V 上电后首次 GBA 操作先断电再上 3.3V");

        byte[] readCross = new byte[0x4000];
        check(protocol.TryReadRom(0x1E000, readCross) &&
              readCross.SequenceEqual(hw.GbaCart.Rom.AsSpan(0x1E000, 0x4000).ToArray()),
              "叫花培根跨 128 KiB 边界读取 GBA ROM");

        var geo = new NorGeometryInfo
        {
            DeviceSizeBytes = hw.GbaCart.Rom.Length,
            SectorCount = hw.GbaCart.Rom.Length / 0x20000,
            SectorSizeBytes = 0x20000,
            BufferWriteBytes = 64,
        };
        var backend = GbaNorBackends.Create(protocol, geo, isWaterLink: false, directLinear: true, bufferWriteBytes: 64);
        byte[] gbaPatch = Enumerable.Range(0, 0x20000).Select(i => (byte)(0x33 ^ (i * 17) ^ (i >> 9))).ToArray();
        var res = NorFlashWriteEngine.Execute(
            backend,
            new NorWritePlan(
                [new NorWriteStage("test", [new NorWritePatch(0x20000, gbaPatch)])],
                new NorWriteOptions(SmartDiff: true, VerifyAfterWrite: true)));
        check(res.ErasedSectors == 1 && res.ProgrammedBytes == 0x20000 &&
              hw.GbaCart.Rom.AsSpan(0x20000, 0x20000).SequenceEqual(gbaPatch),
              "叫花培根 GBA 三层写卡引擎 Buffer 编程 + Verify");

        byte[] sram = Enumerable.Range(0, 128).Select(i => (byte)(0x80 + i)).ToArray();
        byte[] sramOut = new byte[sram.Length];
        check(protocol.TryWriteRam(0x40, sram) && protocol.TryReadRam(0x40, sramOut) && sramOut.SequenceEqual(sram),
              "叫花培根 GBA SRAM 读写");

        byte[] flashSave = Enumerable.Range(0, 32).Select(i => (byte)(0x5A ^ i)).ToArray();
        byte[] flashOut = new byte[flashSave.Length];
        check(protocol.TryProgramFlashSave(0x100, flashSave) && protocol.TryReadRam(0x100, flashOut) && flashOut.SequenceEqual(flashSave),
              "叫花培根 GBA 存档 Flash 编程");

        byte[] eeIn = Enumerable.Range(0, 64).Select(i => (byte)(0xF0 - i)).ToArray();
        byte[] eeOut = new byte[eeIn.Length];
        protocol.WriteGbaEeprom(false, 4, eeIn);
        protocol.ReadGbaEeprom(false, 4, eeOut);
        check(eeOut.SequenceEqual(eeIn), "叫花培根 GBA 4K EEPROM 读写");

        // 2. 切换 GBC 5V：Fake 硬件强制断言 3.3V -> OFF -> 5V
        byte[] gbcRomHead = new byte[256];
        check(protocol.TryReadGbc(0x0000, gbcRomHead) &&
              gbcRomHead.SequenceEqual(hw.GbcCart.Rom.AsSpan(0, 256).ToArray()),
              "叫花培根 GBC ad_incr 高速读取");
        check(hw.PowerEvents.SequenceEqual(["3.3V", "OFF", "3.3V", "OFF", "5V"]),
              "叫花培根 3.3V -> 5V 切换必先断电");

        // 3. GBC NOR 编程（64B Buffer + 单字节）
        byte[] gbcBufData = Enumerable.Range(0, 128).Select(i => (byte)(0x42 + i * 3)).ToArray();
        Array.Fill(hw.GbcCart.Rom, (byte)0xFF, 0x4000, 128);
        check(protocol.TryProgramGbcRom(0x4000, gbcBufData, bufferWriteBytes: 64) &&
              hw.GbcCart.Rom.AsSpan(0x4000, 128).SequenceEqual(gbcBufData),
              "叫花培根 GBC OptionByte2 高速 Buffer 编程");

        byte[] gbcSingle = [0x11, 0x22, 0xFF, 0x44];
        Array.Fill(hw.GbcCart.Rom, (byte)0xFF, 0x4100, 4);
        check(protocol.TryProgramGbcRom(0x4100, gbcSingle, bufferWriteBytes: 0) &&
              hw.GbcCart.Rom.AsSpan(0x4100, 4).SequenceEqual(gbcSingle),
              "叫花培根 GBC 单字节编程");

        // 4. GBC SRAM 读写
        byte[] gbcRam = Enumerable.Range(0, 256).Select(i => (byte)(i ^ 0xA5)).ToArray();
        byte[] gbcRamOut = new byte[gbcRam.Length];
        check(protocol.TryWriteGbc(0xA000, gbcRam) && protocol.TryReadGbc(0xA000, gbcRamOut) && gbcRamOut.SequenceEqual(gbcRam),
              "叫花培根 GBC SRAM ad_incr 高速读写");

        // 5. PhiDiv 透传与安全断电退出
        protocol.SetCartPhiDiv(2);
        check(hw.LastPhiDiv == 2 && hw.CurrentPower == "5V", "叫花培根 PhiDiv 透传且保持电源");

        // 6. 切回 GBA 3.3V，再断言 OFF
        byte[] checkBack = new byte[4];
        check(protocol.TryReadRom(0, checkBack), "叫花培根从 5V 切回 3.3V 读 GBA");
        check(hw.PowerEvents.SequenceEqual(["3.3V", "OFF", "3.3V", "OFF", "5V", "OFF", "3.3V"]),
              "叫花培根 5V -> 3.3V 切换必先断电");

        transport.Close();
        check(hw.CurrentPower == "OFF" && hw.Disposed, "叫花培根关闭后断电释放");
    }

    private static void CheckSessionModeLockingAndManualSwitch(Action<bool, string> check)
    {
        var oldOpen = Ch347DeviceDiscovery.TestOpener;
        try
        {
            Ch347DeviceDiscovery.TestOpener = _ => new FakeBeggarBaconHardware();
            using var session = new Form1 { Confirm = _ => true };

            session.SelectDevice(new("CH347::0", "USB\\VID_1A86&PID_55DB\\0", ProgrammerModules.BeggarBacon, "Bacon"));
            session.Connect();
            check(session.Module == ProgrammerModules.BeggarBacon && session.ActiveCapabilities.SupportsGb,
                "会话选中叫花培根支持 GB/GBC");
            session.SetMode(true);
            check(session.IsGb, "叫花培根允许切到 GBC 模式");

            // P1-02: 叫花硬件手动选成 ChisBread 主线必须被强拒绝
            bool mismatchRejected = false;
            try
            {
                session.SelectDevice(new("CH347::0", "USB\\VID_1A86&PID_55DB\\0", ProgrammerModules.BeggarBacon, "Bacon"),
                    manual: ProgrammerModules.ChisBreadBacon);
                session.Connect();
            }
            catch (InvalidOperationException) { mismatchRejected = true; }
            check(mismatchRejected, "叫花硬件手动选成 ChisBread 被 ConfirmPort 强拒绝");

            // 换成真正的 ChisBread 硬件后应允许切换并自动锁回 GBA
            Ch347DeviceDiscovery.TestOpener = _ => new FakeChisBreadBaconHardware();
            session.SelectDevice(new("CH347::0", "USB\\VID_1A86&PID_55DB\\0", ProgrammerModules.ChisBreadBacon, "Bacon"),
                manual: ProgrammerModules.ChisBreadBacon);
            session.Connect();
            check(session.Module == ProgrammerModules.ChisBreadBacon && !session.IsGb && !session.ActiveCapabilities.SupportsGb,
                "ChisBread 主线硬件自动锁回 GBA 模式");

            bool blocked = false;
            try { session.SetMode(true); }
            catch (InvalidOperationException) { blocked = true; }
            check(blocked, "ChisBread 主线拒绝切到 GBC 模式");

            // P1-01: 普通串口模块在 CH347:: 端口必须被拒绝，Bacon 在普通串口必须被拒绝
            bool serialOnCh347Rejected = false;
            try { ProgrammerModules.Beggar.ConfirmPort("CH347::0"); }
            catch (NotSupportedException) { serialOnCh347Rejected = true; }
            check(serialOnCh347Rejected, "普通串口模块 ConfirmPort 拒绝 CH347 端口");

            bool manualSerialOnCh347 = false;
            try
            {
                session.SelectDevice(new("CH347::0", "USB\\VID_1A86&PID_55DB\\0", null, "CH347"),
                    manual: ProgrammerModules.Beggar);
            }
            catch (NotSupportedException) { manualSerialOnCh347 = true; }
            check(manualSerialOnCh347, "SelectDevice 拒绝 CH347 端口手动选择串口模块");

            bool nullLinkRejected = false;
            try
            {
                using var proto = new WaterDeviceProtocol("CH347::0");
                proto.Open();
            }
            catch (NotSupportedException) { nullLinkRejected = true; }
            check(nullLinkRejected, "CH347 端口误入普通串口 Open() 立即抛出 NotSupportedException");

            bool rejected = false;
            try { ProgrammerModules.BeggarBacon.ConfirmPort("COM9"); }
            catch (NotSupportedException) { rejected = true; }
            check(rejected, "Bacon ConfirmPort 拒绝普通 COM 串口");
        }
        finally
        {
            Ch347DeviceDiscovery.TestOpener = oldOpen;
        }
    }

    private static void CheckAuditFixesRegression(Action<bool, string> check)
    {
        // 1. P1-03: 叫花延迟上电后才执行 333ms 稳定等待
        var delayEvents = new List<string>();
        var settleHw = new FakeBeggarBaconHardware();
        using (var proto = new WaterDeviceProtocol("TEST"))
        {
            var tr = new BeggarBaconTransport(settleHw, null, default, _ => { }, ProgrammerModules.BeggarBacon,
                delay: ms => delayEvents.Add($"pwr:{ms}"),
                onCartPowerApplied: () => delayEvents.Add("settle"));
            tr.Open(initializeCartPower: true);
            check(delayEvents.Count == 0, "叫花 Open() 延迟上电时不提前空等 333ms");
            tr.TryReadRom(0, new byte[4], 2000);
            check(delayEvents.SequenceEqual(["pwr:100", "pwr:100", "settle"]), "叫花首次真实送电 100ms 后才触发稳定等待回调");
            tr.Close();
        }

        // 2. P1-06: 释放总线失败不跳过断电；断电失败不静默吞掉
        var relFailHw = new FakeBeggarBaconHardware();
        var trRelFail = new BeggarBaconTransport(relFailHw, null, default, _ => { }, ProgrammerModules.BeggarBacon, delay: _ => { });
        trRelFail.Open(true);
        trRelFail.TryReadRom(0, new byte[2], 2000);
        relFailHw.FailReleaseBusOnNextCs1 = true;
        bool relThrown = false;
        try { trRelFail.Close(); }
        catch (IOException) { relThrown = true; }
        check(relThrown && relFailHw.CurrentPower == "OFF" && relFailHw.Disposed,
            "叫花释放总线失败仍执行断电并上抛异常");

        var pwrFailHw = new FakeBeggarBaconHardware();
        var trPwrFail = new BeggarBaconTransport(pwrFailHw, null, default, _ => { }, ProgrammerModules.BeggarBacon, delay: _ => { });
        trPwrFail.Open(true);
        trPwrFail.TryReadRom(0, new byte[2], 2000);
        pwrFailHw.FailPowerOffOnNextCs2 = true;
        bool pwrThrown = false;
        try { trPwrFail.Close(); }
        catch (IOException) { pwrThrown = true; }
        check(pwrThrown && pwrFailHw.Disposed, "叫花断电失败不静默吞掉且仍释放句柄");

        // 3. P1-07: 叫花官方 MMM01 ResetGbcMbc 产生 cart_cs2 低→高复位脉冲
        var mmHw = new FakeBeggarBaconHardware();
        var mmTr = new BeggarBaconTransport(mmHw, null, default, _ => { }, ProgrammerModules.BeggarBacon, delay: _ => { });
        mmTr.Open(true);
        int pulsesBefore = mmHw.ResetPulseCount;
        mmTr.ResetGbcMbc();
        check(mmHw.CurrentPower == "5V" && mmHw.ResetPulseCount == pulsesBefore + 1,
            "叫花 ResetGbcMbc 在 5V 下产生 cart_cs2 复位脉冲");
        mmTr.Close();

        // 4. P2-02: GBC Buffer 编程传入 >256 字节时强钳制到 <=256 避免字节溢出
        var gbcHw = new FakeBeggarBaconHardware();
        var gbcTr = new BeggarBaconTransport(gbcHw, null, default, _ => { }, ProgrammerModules.BeggarBacon, delay: _ => { });
        gbcTr.Open(true);
        byte[] gbcBig = Enumerable.Range(0, 512).Select(i => (byte)(0x10 + (i * 7))).ToArray();
        Array.Fill(gbcHw.GbcCart.Rom, (byte)0xFF, 0x4200, 512);
        check(gbcTr.TryProgramGbcRom(0x4200, gbcBig, bufferWriteBytes: 512, 2000) &&
              gbcHw.GbcCart.Rom.AsSpan(0x4200, 512).SequenceEqual(gbcBig),
            "叫花 GBC 缓冲编程 >256B 自动钳制分片无溢出");
        gbcTr.Close();

        // 5. P2-03: 取消令牌已触发时 CleanupScope 内仍能执行 bank 0 恢复与 SRAM 写回
        using var cts = new CancellationTokenSource();
        var cancelHw = new FakeBeggarBaconHardware();
        var cancelTr = new BeggarBaconTransport(cancelHw, null, cts.Token, _ => { }, ProgrammerModules.BeggarBacon, delay: _ => { });
        cancelTr.Open(true);
        using (var cancelProto = new WaterDeviceProtocol(cancelTr))
        {
            cts.Cancel();
            bool normalBlocked = false;
            try { cancelTr.TryWriteRam(0x02, [0x11], 2000); }
            catch (OperationCanceledException) { normalBlocked = true; }
            check(normalBlocked, "已取消后普通 Bacon 写入被取消令牌拦截");

            using (cancelTr.BeginCleanupScope())
            {
                check(cancelTr.TryWriteRam(0x02, [0x22], 2000) && cancelHw.GbaCart.ReadRam(0x02) == 0x22,
                    "CleanupScope 内即使取消令牌已触发仍可完成 bank 0 / SRAM 恢复");
            }
        }

        // 6. P2-07: Ch347UsbBulkSpiDevice 主体成功但撤销片选失败必须上抛
        var badDeassertPipe = new FakeCh347BulkPipe { FailDeassertCount = 1 };
        using var badDeassertDev = new Ch347UsbBulkSpiDevice(badDeassertPipe, "CH347::bad");
        bool deassertThrown = false;
        try { badDeassertDev.Transfer(Ch347ChipSelectMode.Cs1, [0x01], Span<byte>.Empty); }
        catch (IOException) { deassertThrown = true; }
        check(deassertThrown, "CH347 Bulk 主体成功但撤销片选失败时上抛异常");

        // 7. P1-02: OpenChisBreadBacon 拒绝叫花硬件（即使绕过 ConfirmPort）
        var oldOpen = Ch347DeviceDiscovery.TestOpener;
        try
        {
            Ch347DeviceDiscovery.TestOpener = _ => new FakeBeggarBaconHardware();
            bool openMismatch = false;
            try
            {
                using var p = new WaterDeviceProtocol("CH347::0");
                ProgrammerModules.ChisBreadBacon.Open(p, initializeCartPower: true);
            }
            catch (InvalidOperationException) { openMismatch = true; }
            check(openMismatch, "OpenChisBreadBacon 打开前复核固件并拒绝叫花板");
        }
        finally
        {
            Ch347DeviceDiscovery.TestOpener = oldOpen;
        }
    }

    // ==================== 高保真模拟器 ====================

    private sealed class FakeBlankSpiDevice : ICh347SpiDevice
    {
        public string DeviceKey => "CH347::blank";
        public void Configure(Ch347SpiSettings settings) { }
        public void Transfer(Ch347ChipSelectMode chipSelect, ReadOnlySpan<byte> tx, Span<byte> rx)
        {
            if (!rx.IsEmpty) rx[..tx.Length].Fill(0xFF);
        }
        public void Dispose() { }
    }

    private sealed class FakeCh347BulkPipe : IUsbBulkPipe
    {
        public int MaxPacketSizeIn => 512;
        public int MaxPacketSizeOut => 512;
        public List<byte[]> ConfigPackets { get; } = [];
        public List<byte[]> CsPackets { get; } = [];
        public List<int> IoChunkLengths { get; } = [];
        public int FailDeassertCount { get; set; }
        private readonly Queue<byte> rxQueue = new();

        public int BulkWrite(byte[] buffer, int offset, int count, int timeoutMs)
        {
            if (count == 0) return 0;
            byte[] pkt = buffer.AsSpan(offset, count).ToArray();
            switch (pkt[0])
            {
                case 0xC0:
                    ConfigPackets.Add(pkt);
                    foreach (byte b in new byte[] { 0xC0, 0x01, 0x00, 0x00 }) rxQueue.Enqueue(b);
                    break;
                case 0xC1:
                    CsPackets.Add(pkt);
                    if (pkt.Length >= 9 && pkt[3] == 0xC0 && pkt[8] == 0xC0 && FailDeassertCount > 0)
                    {
                        FailDeassertCount--;
                        return -1;
                    }
                    break;
                case 0xC2:
                    int len = BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(1, 2));
                    IoChunkLengths.Add(len);
                    rxQueue.Enqueue(0xC2);
                    rxQueue.Enqueue((byte)(len & 0xFF));
                    rxQueue.Enqueue((byte)(len >> 8));
                    for (int i = 0; i < len; i++)
                        rxQueue.Enqueue((byte)(pkt[3 + i] ^ 0xFF));
                    break;
            }
            return count;
        }

        public int BulkRead(byte[] buffer, int offset, int count, int timeoutMs)
        {
            int n = Math.Min(count, rxQueue.Count);
            for (int i = 0; i < n; i++) buffer[offset + i] = rxQueue.Dequeue();
            return n;
        }

        public void Dispose() { }
    }

    private sealed class FakeGbaCart
    {
        public static readonly byte[] ExpectedId = [0xC2, 0x00, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22];
        public readonly byte[] Rom = new byte[0x40000]; // 256 KiB (2 sectors of 128 KiB)
        public readonly byte[] Ram = new byte[0x10000];
        public readonly byte[] Eeprom = new byte[512];

        private int cmdStep;
        private bool idMode;
        private bool bufMode;
        private int bufExpectedWords;
        private int bufLoadedWords;
        private uint bufTargetWordAddr;
        private readonly List<(uint WordAddr, ushort Val)> bufData = [];
        private bool singleProgramNext;
        private int ramCmdStep;
        private bool ramProgramNext;

        private int eePhase; // 0=idle, 1=cmd, 2=read_out
        private readonly List<byte> eeBitBuf = [];
        private int eeReadOffset;
        private int eeReadBit;

        public FakeGbaCart()
        {
            for (int i = 0; i < Rom.Length; i++) Rom[i] = (byte)(i * 13 + (i >> 8) * 7 + 1);
            Array.Fill(Ram, (byte)0xFF);
            Array.Fill(Eeprom, (byte)0xFF);
        }

        public ushort ReadRomWord(uint wordAddr)
        {
            if (wordAddr >= 0xFFFF80)
            {
                if (eePhase == 2)
                {
                    if (eeReadBit < 4)
                    {
                        eeReadBit++;
                        return 0;
                    }
                    int bitIdx = eeReadBit - 4;
                    if (bitIdx < 64)
                    {
                        int byteIdx = eeReadOffset + (bitIdx >> 3);
                        int bit = (Eeprom[byteIdx] >> (7 - (bitIdx & 7))) & 1;
                        eeReadBit++;
                        if (eeReadBit == 68) eePhase = 0;
                        return (ushort)bit;
                    }
                    eePhase = 0;
                    return 1;
                }
                return 1; // EEPROM ready
            }

            if (idMode)
            {
                return wordAddr switch
                {
                    0x00 => BinaryPrimitives.ReadUInt16LittleEndian(ExpectedId.AsSpan(0, 2)),
                    0x01 => BinaryPrimitives.ReadUInt16LittleEndian(ExpectedId.AsSpan(2, 2)),
                    0x0E => BinaryPrimitives.ReadUInt16LittleEndian(ExpectedId.AsSpan(4, 2)),
                    0x0F => BinaryPrimitives.ReadUInt16LittleEndian(ExpectedId.AsSpan(6, 2)),
                    _ => 0xFFFF,
                };
            }

            uint byteAddr = wordAddr << 1;
            if (byteAddr + 1 < Rom.Length)
                return BinaryPrimitives.ReadUInt16LittleEndian(Rom.AsSpan((int)byteAddr, 2));
            return 0xFFFF;
        }

        public void WriteRomWord(uint wordAddr, ushort value)
        {
            if (wordAddr >= 0xFFFF80)
            {
                HandleEepromBit((byte)(value & 1));
                return;
            }

            if (singleProgramNext)
            {
                uint byteAddr = wordAddr << 1;
                if (byteAddr + 1 < Rom.Length)
                {
                    ushort existing = BinaryPrimitives.ReadUInt16LittleEndian(Rom.AsSpan((int)byteAddr, 2));
                    BinaryPrimitives.WriteUInt16LittleEndian(Rom.AsSpan((int)byteAddr, 2), (ushort)(existing & value));
                }
                singleProgramNext = false;
                cmdStep = 0;
                return;
            }

            if (bufMode)
            {
                if (bufExpectedWords < 0)
                {
                    bufExpectedWords = value + 1;
                    bufTargetWordAddr = wordAddr;
                    bufLoadedWords = 0;
                    bufData.Clear();
                    return;
                }
                if (bufLoadedWords < bufExpectedWords)
                {
                    bufData.Add((wordAddr, value));
                    bufLoadedWords++;
                    return;
                }
                if (value == 0x29)
                {
                    foreach (var (wa, wv) in bufData)
                    {
                        uint ba = wa << 1;
                        if (ba + 1 < Rom.Length)
                        {
                            ushort existing = BinaryPrimitives.ReadUInt16LittleEndian(Rom.AsSpan((int)ba, 2));
                            BinaryPrimitives.WriteUInt16LittleEndian(Rom.AsSpan((int)ba, 2), (ushort)(existing & wv));
                        }
                    }
                }
                bufMode = false;
                cmdStep = 0;
                return;
            }

            if (value == 0xF0)
            {
                idMode = false;
                bufMode = false;
                cmdStep = 0;
                return;
            }

            switch (cmdStep)
            {
                case 0:
                    if (wordAddr == 0x555 && value == 0xAA) cmdStep = 1;
                    break;
                case 1:
                    cmdStep = (wordAddr == 0x2AA && value == 0x55) ? 2 : 0;
                    break;
                case 2:
                    if (wordAddr == 0x555 && value == 0x90) { idMode = true; cmdStep = 0; }
                    else if (wordAddr == 0x555 && value == 0xA0) { singleProgramNext = true; cmdStep = 0; }
                    else if (wordAddr == 0x555 && value == 0x80) cmdStep = 3;
                    else if (value == 0x25) { bufMode = true; bufExpectedWords = -1; cmdStep = 0; }
                    else cmdStep = 0;
                    break;
                case 3:
                    cmdStep = (wordAddr == 0x555 && value == 0xAA) ? 4 : 0;
                    break;
                case 4:
                    cmdStep = (wordAddr == 0x2AA && value == 0x55) ? 5 : 0;
                    break;
                case 5:
                    if (value == 0x30)
                    {
                        uint sectorStart = (wordAddr << 1) & ~0x1FFFFu;
                        if (sectorStart + 0x20000 <= Rom.Length)
                            Array.Fill(Rom, (byte)0xFF, (int)sectorStart, 0x20000);
                    }
                    cmdStep = 0;
                    break;
            }
        }

        private void HandleEepromBit(byte bit)
        {
            if (eePhase == 0)
            {
                if (bit == 1)
                {
                    eePhase = 1;
                    eeBitBuf.Clear();
                    eeBitBuf.Add(1);
                }
                return;
            }
            if (eePhase != 1) return;

            eeBitBuf.Add(bit);

            if (eeBitBuf.Count == 9)
            {
                int op = (eeBitBuf[0] << 1) | eeBitBuf[1];
                if (op == 3) // Read 4K (2 op + 6 addr + 1 stop)
                {
                    int block = 0;
                    for (int i = 2; i < 8; i++) block = (block << 1) | eeBitBuf[i];
                    eeReadOffset = block * 8;
                    eeReadBit = 0;
                    eePhase = 2;
                }
            }
            else if (eeBitBuf.Count == 73) // Write 4K (2 op + 6 addr + 64 data + 1 stop)
            {
                int op = (eeBitBuf[0] << 1) | eeBitBuf[1];
                if (op == 2)
                {
                    int block = 0;
                    for (int i = 2; i < 8; i++) block = (block << 1) | eeBitBuf[i];
                    for (int i = 0; i < 8; i++)
                    {
                        int b = 0;
                        for (int k = 0; k < 8; k++) b = (b << 1) | eeBitBuf[8 + i * 8 + k];
                        Eeprom[block * 8 + i] = (byte)b;
                    }
                }
                eePhase = 0;
            }
        }

        public byte ReadRam(ushort addr) => Ram[addr];

        public void WriteRam(ushort addr, byte val)
        {
            if (ramProgramNext)
            {
                Ram[addr] = (byte)(Ram[addr] & val);
                ramProgramNext = false;
                ramCmdStep = 0;
                return;
            }
            if (ramCmdStep == 0 && addr == 0x5555 && val == 0xAA) { ramCmdStep = 1; return; }
            if (ramCmdStep == 1 && addr == 0x2AAA && val == 0x55) { ramCmdStep = 2; return; }
            if (ramCmdStep == 2 && addr == 0x5555 && val == 0xA0) { ramProgramNext = true; ramCmdStep = 0; return; }
            ramCmdStep = 0;
            Ram[addr] = val;
        }
    }

    private sealed class FakeGbcCart
    {
        public readonly byte[] Rom = new byte[0x8000];
        public readonly byte[] Ram = new byte[0x2000];

        private int cmdStep;
        private bool singleProgramNext;
        private bool bufMode;
        private int bufExpected;
        private int bufLoaded;
        private readonly List<(uint Addr, byte Val)> bufData = [];

        public FakeGbcCart()
        {
            for (int i = 0; i < Rom.Length; i++) Rom[i] = (byte)(i * 19 + 5);
            Array.Fill(Ram, (byte)0xFF);
        }

        public byte Read(ushort addr)
        {
            if (addr is >= 0xA000 and < 0xC000) return Ram[addr - 0xA000];
            if (addr < Rom.Length) return Rom[addr];
            return 0xFF;
        }

        public void Write(ushort addr, byte val)
        {
            if (addr is >= 0xA000 and < 0xC000)
            {
                Ram[addr - 0xA000] = val;
                return;
            }
            if (singleProgramNext)
            {
                if (addr < Rom.Length) Rom[addr] = (byte)(Rom[addr] & val);
                singleProgramNext = false;
                cmdStep = 0;
                return;
            }
            if (bufMode)
            {
                if (bufExpected < 0)
                {
                    bufExpected = val + 1;
                    bufLoaded = 0;
                    bufData.Clear();
                    return;
                }
                if (bufLoaded < bufExpected)
                {
                    bufData.Add((addr, val));
                    bufLoaded++;
                    return;
                }
                if (val == 0x29)
                {
                    foreach (var (a, v) in bufData)
                        if (a < Rom.Length) Rom[a] = (byte)(Rom[a] & v);
                }
                bufMode = false;
                cmdStep = 0;
                return;
            }
            if (val == 0xF0)
            {
                bufMode = false;
                cmdStep = 0;
                return;
            }
            switch (cmdStep)
            {
                case 0:
                    if (addr == 0xAAA && val == 0xAA) cmdStep = 1;
                    break;
                case 1:
                    cmdStep = (addr == 0x555 && val == 0x55) ? 2 : 0;
                    break;
                case 2:
                    if (addr == 0xAAA && val == 0xA0) { singleProgramNext = true; cmdStep = 0; }
                    else if (val == 0x25) { bufMode = true; bufExpected = -1; cmdStep = 0; }
                    else cmdStep = 0;
                    break;
            }
        }
    }

    private sealed class FakeChisBreadBaconHardware : ICh347SpiDevice
    {
        public string DeviceKey => "CH347::chisbread";
        public FakeGbaCart Cart { get; } = new();
        public List<string> PowerHistory { get; } = [];
        public bool Powered3v3 => !pin3v3;
        public bool Powered5v => pin5v;
        public bool Disposed { get; private set; }

        private byte mode;
        private int sclkCnt;
        private byte cmd;
        private ulong dataIn;
        private int bitOffsetOut;

        private bool pin3v3 = true;
        private bool pin5v;
        private bool pinWr = true;
        private bool pinRd = true;
        private bool pinCs1 = true;
        private bool pinCs2 = true;
        private uint pinAd;
        private uint latchedRomWordAddr;
        private ushort latchedWord;

        public void Configure(Ch347SpiSettings settings)
        {
            // 真实 CH347 允许先以 Mode 0 发送公共安全断电前序（Cs2），ChisBread CPLD 在 CS1=1 时忽略
            mode = settings.Mode;
        }

        private void UpdateCs1(bool nextCs1)
        {
            if (pinCs1 && !nextCs1)
                latchedRomWordAddr = pinAd;
            pinCs1 = nextCs1;
        }

        private int ComputeMisoBit()
        {
            return cmd switch
            {
                0b00100 => bitOffsetOut switch { 0 => pin5v ? 1 : 0, 1 => pin3v3 ? 1 : 0, _ => 0 },
                0b00110 => bitOffsetOut switch { 0 => pinRd ? 1 : 0, 1 => pinWr ? 1 : 0, _ => 0 },
                0b01010 or 0b01011 => (!pin3v3 && !pinRd && !pinCs1 && bitOffsetOut < 16)
                    ? ((latchedWord >> bitOffsetOut) & 1) : 0,
                0b01000 => (!pin3v3 && !pinRd && !pinCs2 && bitOffsetOut < 8)
                    ? ((Cart.ReadRam((ushort)(pinAd & 0xFFFF)) >> bitOffsetOut) & 1) : 0,
                _ => 0,
            };
        }

        public void Transfer(Ch347ChipSelectMode chipSelect, ReadOnlySpan<byte> tx, Span<byte> rx)
        {
            if (chipSelect == Ch347ChipSelectMode.Cs2)
            {
                // ChisBread CPLD 未接 CS2，CS1=1 时处于复位态完全忽略；MISO 浮空返回 0xFF
                if (!rx.IsEmpty) rx[..tx.Length].Fill(0xFF);
                return;
            }
            if (chipSelect != Ch347ChipSelectMode.Cs1)
                throw new InvalidOperationException("ChisBread expects Cs1.");

            cmd = 0;
            sclkCnt = 0;
            bitOffsetOut = 0;

            for (int byteIdx = 0; byteIdx < tx.Length; byteIdx++)
            {
                byte outByte = 0;
                for (int bitIdx = 7; bitIdx >= 0; bitIdx--)
                {
                    int misoBit = ComputeMisoBit();
                    outByte |= (byte)(misoBit << bitIdx);

                    int prevSclkCnt = sclkCnt;
                    ulong prevDataIn = dataIn;
                    int mosiBit = (tx[byteIdx] >> bitIdx) & 1;
                    dataIn = (dataIn << 1) | (uint)mosiBit;
                    sclkCnt++;
                    bitOffsetOut++;

                    // 对齐 chisflash.vhd 非阻塞赋值语义：所有判断均基于本拍上升沿前的 sclk_cnt / data_in。
                    if (prevSclkCnt == 5)
                    {
                        if (cmd == 0b01100)
                        {
                            bool oldWr = pinWr;
                            pinWr = !pinWr;
                            if (!oldWr && pinWr) OnWrRising((ushort)(pinAd & 0xFFFF), (byte)((pinAd >> 16) & 0xFF));
                        }
                        cmd = (byte)(prevDataIn & 0x1F);
                        bitOffsetOut = 0;
                        if ((cmd == 0b01010 || cmd == 0b01011) && !pin3v3 && !pinRd && !pinCs1)
                            latchedWord = Cart.ReadRomWord(latchedRomWordAddr);
                    }
                    else if (cmd == 0b00001 && prevSclkCnt == 35)
                    {
                        bool oldWr = pinWr;
                        ushort busDataBeforeEdge = (ushort)(pinAd & 0xFFFF);
                        byte busHighBeforeEdge = (byte)((pinAd >> 16) & 0xFF);
                        pinAd = (uint)((prevDataIn >> 4) & 0xFFFFFF);
                        pinWr = ((prevDataIn >> 1) & 1) != 0;
                        pinRd = ((prevDataIn >> 2) & 1) != 0;
                        bool nextCs1 = ((prevDataIn >> 3) & 1) != 0;
                        bool nextCs2 = ((prevDataIn >> 28) & 1) != 0;
                        if ((!pinCs1 || !pinCs2) && !oldWr && pinWr) OnWrRising(busDataBeforeEdge, busHighBeforeEdge);
                        UpdateCs1(nextCs1);
                        pinCs2 = nextCs2;
                        ResetCmd();
                    }
                    else if (cmd == 0b00011 && prevSclkCnt == 7)
                    {
                        bool old3v3 = pin3v3;
                        pin3v3 = ((prevDataIn >> 1) & 1) != 0;
                        pin5v = old3v3 && (prevDataIn & 1) != 0;
                        PowerHistory.Add(!pin3v3 ? "3.3V" : pin5v ? "5V" : "OFF");
                        ResetCmd();
                    }
                    else if (cmd == 0b00101 && prevSclkCnt == 7)
                    {
                        bool oldWr = pinWr;
                        bool oldRd = pinRd;
                        pinWr = ((prevDataIn >> 1) & 1) != 0;
                        pinRd = (prevDataIn & 1) != 0;
                        if (!oldWr && pinWr) OnWrRising((ushort)(pinAd & 0xFFFF), (byte)((pinAd >> 16) & 0xFF));
                        if (!oldRd && pinRd)
                        {
                            uint low = (latchedRomWordAddr + 1) & 0xFFFF;
                            latchedRomWordAddr = (latchedRomWordAddr & 0xFF0000) | low;
                            pinAd = (pinAd & 0xFF0000) | ((pinAd + 1) & 0xFFFF);
                        }
                        ResetCmd();
                    }
                    else if (cmd == 0b00111 && prevSclkCnt == 6)
                    {
                        UpdateCs1((prevDataIn & 1) != 0);
                        ResetCmd();
                    }
                    else if ((cmd == 0b01001 || cmd == 0b01100) && prevSclkCnt == 21)
                    {
                        pinAd = (pinAd & 0xFF0000) | (uint)(prevDataIn & 0xFFFF);
                        ResetCmd();
                    }
                    else if ((cmd == 0b01010 || cmd == 0b01011) && prevSclkCnt == 21)
                    {
                        if (cmd == 0b01011)
                        {
                            bool oldRd = pinRd;
                            pinRd = !pinRd;
                            if (!oldRd && pinRd)
                                latchedRomWordAddr = (latchedRomWordAddr & 0xFF0000) | ((latchedRomWordAddr + 1) & 0xFFFF);
                        }
                        ResetCmd();
                    }
                    else if (cmd is 0b00100 or 0b00110 && prevSclkCnt == 7)
                    {
                        ResetCmd();
                    }
                    else if (cmd == 0b01000 && prevSclkCnt == 13)
                    {
                        ResetCmd();
                    }
                }
                if (!rx.IsEmpty) rx[byteIdx] = outByte;
            }

            if (cmd == 0b01100)
            {
                bool oldWr = pinWr;
                pinWr = !pinWr;
                if (!oldWr && pinWr) OnWrRising((ushort)(pinAd & 0xFFFF), (byte)((pinAd >> 16) & 0xFF));
            }
            ResetCmd();
        }

        private void OnWrRising(ushort data, byte highByte)
        {
            if (pin3v3) return;
            if (!pinCs1)
            {
                Cart.WriteRomWord(latchedRomWordAddr, data);
                latchedRomWordAddr = (latchedRomWordAddr & 0xFF0000) | ((latchedRomWordAddr + 1) & 0xFFFF);
            }
            else if (!pinCs2)
            {
                Cart.WriteRam(data, highByte);
            }
        }

        private void ResetCmd()
        {
            sclkCnt = 0;
            bitOffsetOut = 0;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeBeggarBaconHardware : ICh347SpiDevice
    {
        public string DeviceKey => "CH347::beggar";
        public FakeGbaCart GbaCart { get; } = new();
        public FakeGbcCart GbcCart { get; } = new();
        public List<string> PowerEvents { get; } = ["3.3V"];
        // top.v:76 真实上电初值为 pwr_3v_out = 1（带电 3.3V）
        public string CurrentPower { get; private set; } = "3.3V";
        public byte LastPhiDiv { get; private set; }
        public bool ClampCs2ToZero { get; set; }
        public bool Disposed { get; private set; }
        public int IllegalPoweredBusStates { get; private set; }
        public bool UsedBusCrossLoopback { get; private set; }
        public int ResetPulseCount { get; private set; }
        public bool FailReleaseBusOnNextCs1 { get; set; }
        public bool FailPowerOffOnNextCs2 { get; set; }

        private byte mode;
        private bool dirA, dirAd, adIncr;
        private bool cs1Out = true, cs2Out = true, rdOut = true, wrOut = true;
        private bool dirA_s, dirAd_s, cs1_s = true, cs2_s = true, rd_s = true, wr_s = true;
        private byte bufMisoCs1 = 0x02; // top.v: buf_miso_cs1 仅在 posedge spi_cs1 时刷新
        private ushort cartAdOut;
        private byte cartAOut;
        private uint latchedGbaWordAddr;
        private ushort latchedGbcWriteAddr;

        public void Configure(Ch347SpiSettings settings)
        {
            // 真实 CH347 允许多种 SPI Mode，叫花 CPLD 在 posedge spi_sck 仍会解码 MOSI
            mode = settings.Mode;
        }

        public void Transfer(Ch347ChipSelectMode chipSelect, ReadOnlySpan<byte> tx, Span<byte> rx)
        {
            if (chipSelect == Ch347ChipSelectMode.Cs2)
            {
                if (FailPowerOffOnNextCs2 && tx.Length > 0 && (tx[0] & 0x40) == 0)
                {
                    FailPowerOffOnNextCs2 = false;
                    throw new IOException("Injected power-off failure");
                }
                for (int i = 0; i < tx.Length; i++)
                {
                    byte mosi = tx[i];
                    if (!rx.IsEmpty)
                        rx[i] = bufMisoCs1;
                    bool pwrEn = (mosi & 0x40) != 0;
                    bool pwr5 = (mosi & 0x20) != 0;
                    bool pwr3 = (mosi & 0x10) != 0;
                    string next = (pwrEn && pwr5 && !pwr3) ? "5V"
                        : (pwrEn && !pwr5 && pwr3) ? "3.3V" : "OFF";
                    if ((CurrentPower == "3.3V" && next == "5V") || (CurrentPower == "5V" && next == "3.3V"))
                        throw new InvalidOperationException($"Direct power switch forbidden: {CurrentPower} -> {next}");
                    if (next != CurrentPower)
                        PowerEvents.Add(next);
                    CurrentPower = next;
                    LastPhiDiv = (byte)(mosi & 0x03);
                }
                // posedge spi_cs1: 刷新 buf_miso_cs1 寄存器供下一次 Cs2 读取
                int cs2Bit = ClampCs2ToZero ? 0 : (cs2Out ? 1 : 0);
                bufMisoCs1 = (byte)(cs2Bit << 1);
                return;
            }

            if (chipSelect == Ch347ChipSelectMode.Cs1)
            {
                if (FailReleaseBusOnNextCs1 && tx.Length == 1 && tx[0] == 0x0F)
                {
                    FailReleaseBusOnNextCs1 = false;
                    throw new IOException("Injected release-bus failure");
                }
                if (tx.Length == 4 && tx[0] == 0xFF)
                    UsedBusCrossLoopback = true;

                int i = 0;
                while (i < tx.Length)
                {
                    byte opt = tx[i];
                    int batch = (opt >> 6) & 3;

                    byte b1 = batch >= 1 && i + 1 < tx.Length ? tx[i + 1] : (byte)0;
                    byte b2 = batch >= 2 && i + 2 < tx.Length ? tx[i + 2] : (byte)0;
                    byte b3 = batch >= 3 && i + 3 < tx.Length ? tx[i + 3] : (byte)0;

                    // top.v: bit_cnt == 7 锁存当前物理总线（尚未应用本帧 shadow），bit_cnt == 0 negedge 才应用上一帧 shadow
                    ushort effAd = GetEffectiveAd();
                    byte effA = GetEffectiveA();
                    if (!rx.IsEmpty) rx[i] = 0;

                    dirA_s = (opt & 0x20) != 0;
                    dirAd_s = (opt & 0x10) != 0;
                    cs2_s = (opt & 0x08) != 0;
                    cs1_s = (opt & 0x04) != 0;
                    rd_s = (opt & 0x02) != 0;
                    wr_s = (opt & 0x01) != 0;

                    if (batch >= 1 && i + 1 < tx.Length)
                    {
                        if (!rx.IsEmpty) rx[i + 1] = (byte)(effAd & 0xFF);
                    }
                    if (batch >= 2 && i + 2 < tx.Length)
                    {
                        if (!rx.IsEmpty) rx[i + 2] = (byte)((effAd >> 8) & 0xFF);
                        cartAdOut = (ushort)(b1 | (b2 << 8));
                    }
                    if (batch >= 3 && i + 3 < tx.Length)
                    {
                        if (!rx.IsEmpty) rx[i + 3] = effA;
                        cartAOut = b3;
                    }
                    // 对应帧尾进入下一帧 bit_cnt == 0 时的 negedge spi_sck 应用 shadow
                    ApplyShadowLines();
                    i += 1 + batch;
                }
                ApplyShadowLines();
                return;
            }

            if (chipSelect == Ch347ChipSelectMode.Cs1AndCs2)
            {
                int i = 0;
                while (i < tx.Length)
                {
                    byte opt = tx[i];
                    int batch = (opt >> 6) & 3;

                    byte b1 = batch >= 1 && i + 1 < tx.Length ? tx[i + 1] : (byte)0;
                    byte b2 = batch >= 2 && i + 2 < tx.Length ? tx[i + 2] : (byte)0;
                    byte b3 = batch >= 3 && i + 3 < tx.Length ? tx[i + 3] : (byte)0;

                    // top.v: bit_cnt == 7 锁存当前物理总线（尚未应用本帧 shadow）
                    byte effA = GetEffectiveA();
                    ushort effAd = GetEffectiveAd();
                    if (!rx.IsEmpty) rx[i] = 0;

                    dirA_s = (opt & 0x20) != 0;
                    dirAd_s = (opt & 0x10) != 0;
                    adIncr = (opt & 0x08) != 0;
                    cs1_s = (opt & 0x04) != 0;
                    rd_s = (opt & 0x02) != 0;
                    wr_s = (opt & 0x01) != 0;

                    if (batch >= 1 && i + 1 < tx.Length)
                    {
                        if (!rx.IsEmpty) rx[i + 1] = effA;
                        cartAOut = b1;
                    }
                    if (batch >= 2 && i + 2 < tx.Length)
                    {
                        if (!rx.IsEmpty) rx[i + 2] = (byte)(effAd & 0xFF);
                    }
                    if (batch >= 3 && i + 3 < tx.Length)
                    {
                        if (!rx.IsEmpty) rx[i + 3] = (byte)((effAd >> 8) & 0xFF);
                        cartAdOut = (ushort)(b2 | (b3 << 8));
                    }
                    else if (adIncr)
                    {
                        cartAdOut++;
                    }
                    // 对应帧尾进入下一帧 bit_cnt == 0 时的 negedge spi_sck 应用 shadow
                    ApplyShadowLines();
                    i += 1 + batch;
                }
                ApplyShadowLines();
            }
        }

        private ushort GetEffectiveAd()
        {
            if (!dirAd && CurrentPower == "3.3V" && !cs1Out && !rdOut)
                return GbaCart.ReadRomWord(latchedGbaWordAddr);
            return cartAdOut;
        }

        private byte GetEffectiveA()
        {
            if (!dirA && CurrentPower == "3.3V" && !cs2Out && !rdOut)
                return GbaCart.ReadRam(cartAdOut);
            if (!dirA && CurrentPower == "5V" && !cs1Out && !rdOut)
                return GbcCart.Read(cartAdOut);
            return cartAOut;
        }

        private void ApplyShadowLines()
        {
            bool oldCs1 = cs1Out;
            bool oldCs2 = cs2Out;
            bool oldRd = rdOut;
            bool oldWr = wrOut;
            dirA = dirA_s;
            dirAd = dirAd_s;
            cs1Out = cs1_s;
            cs2Out = cs2_s;
            rdOut = rd_s;
            wrOut = wr_s;

            if (CurrentPower != "OFF" && !rdOut && !wrOut)
                IllegalPoweredBusStates++;
            if (CurrentPower == "5V" && !oldCs2 && cs2Out && cs1Out)
                ResetPulseCount++;

            if (CurrentPower == "3.3V")
            {
                if (oldCs1 && !cs1Out)
                    latchedGbaWordAddr = ((uint)cartAOut << 16) | cartAdOut;
                if (!oldCs1 && !oldWr && (wrOut || cs1Out))
                {
                    GbaCart.WriteRomWord(latchedGbaWordAddr, cartAdOut);
                    latchedGbaWordAddr = (latchedGbaWordAddr & 0xFF0000) | ((latchedGbaWordAddr + 1) & 0xFFFF);
                }
                if (!oldCs1 && !oldRd && (rdOut || cs1Out))
                {
                    latchedGbaWordAddr = (latchedGbaWordAddr & 0xFF0000) | ((latchedGbaWordAddr + 1) & 0xFFFF);
                }
                if (!oldCs2 && !oldWr && (wrOut || cs2Out))
                {
                    GbaCart.WriteRam(cartAdOut, cartAOut);
                }
            }
            else if (CurrentPower == "5V")
            {
                if (!cs1Out && oldWr && !wrOut)
                    latchedGbcWriteAddr = cartAdOut;
                if (!oldCs1 && !oldWr && (wrOut || cs1Out))
                    GbcCart.Write(latchedGbcWriteAddr, cartAOut);
            }
        }

        public void Dispose() => Disposed = true;
    }

    private static void CheckCh347DriverServiceAndBundledPackage(Action<bool, string> check)
    {
        // 1. Windows x64 构建输出目录必须包含完整的 9 文件 WHQL 驱动包
        if (OperatingSystem.IsWindows() &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64)
        {
            var bundled = Ch347DriverService.ValidateBundledDriverFiles();
            check(bundled.IsValid && bundled.MissingFiles.Count == 0 &&
                  !string.IsNullOrEmpty(bundled.InfPath) && File.Exists(bundled.InfPath),
                $"构建输出目录缺少随包 CH347 驱动文件：{string.Join(", ", bundled.MissingFiles)}");
        }

        // 2. 空目录校验应准确报出全部 9 个缺失文件
        string emptyDir = Path.Combine(Path.GetTempPath(), "chis-ch347-drv-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);
        try
        {
            var missing = Ch347DriverService.ValidateBundledDriverFiles(emptyDir);
            check(!missing.IsValid && missing.MissingFiles.Count == Ch347DriverService.RequiredDriverFiles.Length,
                $"空目录校验应报出 {Ch347DriverService.RequiredDriverFiles.Length} 个缺失文件，实际={missing.MissingFiles.Count}");
        }
        finally
        {
            Directory.Delete(emptyDir, recursive: true);
        }

        // 3. PnP 状态分类覆盖 Ready / NoHardware / DriverMissing / InstalledButUnavailable / JtagModeOnly
        check(Ch347DriverService.ClassifyPnpEntries(true, []).Status == Ch347DriverStatus.Ready,
            "CH347 驱动分类：已枚举设备应返回 Ready");
        check(Ch347DriverService.ClassifyPnpEntries(false, []).Status == Ch347DriverStatus.NoHardwareDetected,
            "CH347 驱动分类：空列表应返回 NoHardwareDetected");
        check(Ch347DriverService.ClassifyPnpEntries(false,
            [
                new(@"USB\VID_1A86&PID_55DB\1234", "usbccgp", 0, "USB Composite Device"),
                new(@"USB\VID_1A86&PID_55DB&MI_02\6&ABCD&0&0002", "", 28, "CH347"),
            ]).Status == Ch347DriverStatus.DriverMissing,
            "CH347 驱动分类：PID_55DB&MI_02 ErrorCode=28 应返回 DriverMissing");
        check(Ch347DriverService.ClassifyPnpEntries(false,
            [
                new(@"USB\VID_1A86&PID_55DE&MI_04\6&ABCD&0&0004", "", 28, "CH347F"),
            ]).Status == Ch347DriverStatus.DriverMissing,
            "CH347 驱动分类：PID_55DE&MI_04 缺驱动应返回 DriverMissing");
        check(Ch347DriverService.ClassifyPnpEntries(false,
            [
                new(@"USB\VID_1A86&PID_55DB&MI_02\6&ABCD&0&0002", "CH341_A64", 0, "USB-EPP/I2C... CH347"),
            ]).Status == Ch347DriverStatus.DriverInstalledButUnavailable,
            "CH347 驱动分类：已绑定 CH341_A64 且 ErrorCode=0 不应误报缺驱动");
        check(Ch347DriverService.ClassifyPnpEntries(false,
            [
                new(@"USB\VID_1A86&PID_55DC&MI_02\6&ABCD&0&0002", "HidUsb", 0, "USB Input Device"),
            ]).Status == Ch347DriverStatus.DriverInstalledButUnavailable,
            "CH347 驱动分类：Mode 2 HID (PID_55DC) 不应误催装 CH341PAR");
        check(Ch347DriverService.ClassifyPnpEntries(false,
            [
                new(@"USB\VID_1A86&PID_55DD&MI_02\6&ABCD&0&0002", "", 28, "CH347 JTAG"),
            ]).Status == Ch347DriverStatus.JtagModeOnly,
            "CH347 驱动分类：仅 PID_55DD 应返回 JtagModeOnly");

        // 4. pnputil 退出码映射
        check(Ch347DriverService.MapPnpUtilExitCode(0) == Ch347DriverInstallOutcome.Installed &&
              Ch347DriverService.MapPnpUtilExitCode(259) == Ch347DriverInstallOutcome.PreInstalledOrUpToDate &&
              Ch347DriverService.MapPnpUtilExitCode(3010) == Ch347DriverInstallOutcome.RebootRequired &&
              Ch347DriverService.MapPnpUtilExitCode(5) == Ch347DriverInstallOutcome.Failed,
            "CH347 pnputil 退出码映射错误");

        // 5. 测试钩子验证 Inspect 与 InstallBundledDriver 分发
        var oldPlat = Ch347DriverService.TestPlatformSupported;
        var oldPnp = Ch347DriverService.TestPnpReader;
        var oldInf = Ch347DriverService.TestDriverInfResolver;
        var oldInst = Ch347DriverService.TestInstaller;
        try
        {
            Ch347DriverService.TestPlatformSupported = () => false;
            check(Ch347DriverService.Inspect(false).Status == Ch347DriverStatus.NotApplicable,
                "CH347 驱动检测：非支持平台应返回 NotApplicable");

            Ch347DriverService.TestPlatformSupported = () => true;
            Ch347DriverService.TestPnpReader = () => [new(@"USB\VID_1A86&PID_55DB&MI_02\1", "", 28, "CH347")];
            var inspected = Ch347DriverService.Inspect(false);
            check(inspected.Status == Ch347DriverStatus.DriverMissing && inspected.ErrorCode == 28,
                "CH347 驱动检测：Inspect 钩子分发失败");

            string? capturedInf = null;
            Ch347DriverService.TestDriverInfResolver = _ => (true, @"C:\fake\CH341WDM.INF", []);
            Ch347DriverService.TestInstaller = (inf, _) =>
            {
                capturedInf = inf;
                return new(Ch347DriverInstallOutcome.PreInstalledOrUpToDate, 259, inf);
            };
            var installRes = Ch347DriverService.InstallBundledDriver();
            check(installRes.Outcome == Ch347DriverInstallOutcome.PreInstalledOrUpToDate &&
                  capturedInf == @"C:\fake\CH341WDM.INF",
                "CH347 驱动安装：InstallBundledDriver 钩子分发失败");
        }
        finally
        {
            Ch347DriverService.TestPlatformSupported = oldPlat;
            Ch347DriverService.TestPnpReader = oldPnp;
            Ch347DriverService.TestDriverInfResolver = oldInf;
            Ch347DriverService.TestInstaller = oldInst;
        }
    }
}
