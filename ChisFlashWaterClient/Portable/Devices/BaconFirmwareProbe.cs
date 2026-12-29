using ChisFlashWaterClient.Programmers;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>
/// 在全程卡带断电状态下无害辨别 CH347 后接的 CPLD 固件类型：
/// 1. 公共安全断电前序 + 探针 A：叫花培根（Mode 0 + Cs2 断电 + cs2 双次采样回环 / 48-bit 交叉回环）
///    - 叫花板 RTL 初始 pwr_3v_out = 1（带电），因此必须先通过独立 Cs2(0x04) 断电；
///    - ChisBread 主线在 CS1 保持高电平时处于复位态，完全忽略 Cs2 传输；
/// 2. 探针 B：ChisBread 主线（Mode 3 + 5-bit 命令位流，纯内部寄存器 4 态回环）
///    - 仅在叫花探针未命中（且若为叫花板也已被断电释放）后执行。
/// </summary>
internal static class BaconFirmwareProbe
{
    private const byte ProbeClockDivisor = 4; // 3.75 MHz 稳健探测频率

    internal static ProgrammerModule? Identify(ICh347SpiDevice device, Action<string>? log = null)
    {
        try
        {
            if (TryProbeBeggarBacon(device))
                return ProgrammerModules.BeggarBacon;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            log?.Invoke($"Beggar Bacon probe failed: {ex.Message}");
        }

        try
        {
            if (TryProbeChisBread(device))
                return ProgrammerModules.ChisBreadBacon;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            log?.Invoke($"ChisBread Bacon probe failed: {ex.Message}");
        }

        // 双探针均未命中时，兜底恢复叫花安全高阻与断电状态，避免遗留带电或总线驱动。
        try
        {
            device.Configure(BeggarBaconTransport.CreateSpiSettings(clockDivisor: ProbeClockDivisor));
            Span<byte> release = [BeggarBaconTransport.OptionByte0(0, false, false, true, true, true, true)];
            Span<byte> powerOff = [BeggarBaconTransport.OptionByte1(false, false, false, true, 0)];
            device.Transfer(Ch347ChipSelectMode.Cs1, release, Span<byte>.Empty);
            device.Transfer(Ch347ChipSelectMode.Cs2, powerOff, Span<byte>.Empty);
        }
        catch
        {
        }

        return null;
    }

    internal static void EnsureExpectedFirmware(ICh347SpiDevice device, ProgrammerModule expected, Action<string>? log = null)
    {
        ProgrammerModule? actual = Identify(device, log);
        if (actual == expected)
            return;
        if (actual is not null)
        {
            throw new InvalidOperationException(ClientText.Tf("client", "bacon_firmware_mismatch",
                "Selected {0}, but detected {1}. Refusing to communicate with the wrong CPLD firmware.",
                expected.DisplayName(null), actual.DisplayName(null)));
        }
        throw new IOException(ClientText.Tf("client", "bacon_firmware_unrecognized",
            "Could not confirm a compatible Bacon CPLD firmware for {0}.",
            expected.DisplayName(null)));
    }

    internal static bool TryProbeBeggarBacon(ICh347SpiDevice device)
    {
        device.Configure(BeggarBaconTransport.CreateSpiSettings(clockDivisor: ProbeClockDivisor));

        // 0. 公共安全断电前序：仅拉低 Cs2 发 0x04（叫花立即断电，ChisBread CS1=1 完全忽略）
        byte optPowerOffDirCs2 = BeggarBaconTransport.OptionByte1(false, false, false, true, 0); // 0x04
        byte optReleaseCs2High = BeggarBaconTransport.OptionByte0(0, false, false, true, true, true, true); // 0x0F
        byte optReleaseCs2Low = BeggarBaconTransport.OptionByte0(0, false, false, false, true, true, true); // 0x07

        Span<byte> cs2Tx = [optPowerOffDirCs2];
        Span<byte> cs2Rx = stackalloc byte[1];
        device.Transfer(Ch347ChipSelectMode.Cs2, cs2Tx, cs2Rx);
        if ((cs2Rx[0] & 0xFC) != 0)
            return false;

        try
        {
            // 1. cart_cs2 引脚回环（双次 Cs2 采样，严格对齐 top.v buf_miso_cs1 在 posedge spi_cs1 刷新的时序）
            if (CheckCs2Loopback(device, optPowerOffDirCs2, optReleaseCs2Low, optReleaseCs2High))
                return true;

            // 2. 若插着断电卡带导致 cs2 被钳位，补做 48-bit 交叉数据总线回环（0xFF/0xCF 在 ChisBread 为 RESERVED NOP）
            return CheckBusCrossLoopback(device, optReleaseCs2High);
        }
        finally
        {
            try
            {
                Span<byte> restore = [optReleaseCs2High];
                device.Transfer(Ch347ChipSelectMode.Cs1, restore, Span<byte>.Empty);
                device.Transfer(Ch347ChipSelectMode.Cs2, cs2Tx, Span<byte>.Empty);
            }
            catch { }
        }
    }

    internal static bool TryProbeChisBread(ICh347SpiDevice device)
    {
        device.Configure(ChisBreadBaconTransport.CreateSpiSettings(clockDivisor: ProbeClockDivisor));

        // 1. 确保卡带断电：ModWrite(false, false) -> 00011 10 -> ModRead 应得 (pin_5v=0, pin_3v3=1) => 0x01
        SendChisBreadModWrite(device, v33: false, v50: false);
        if (ReadChisBreadMod(device) != 0x01)
            return false;

        // 2. 纯 CPLD 内部寄存器 4 态回环：GBA_WR/RD_WRITE -> GBA_WR/RD_READ
        // chisflash.vhd: data_out(1) = pin_wr -> rx[0] mask 0x01, data_out(0) = pin_rd -> rx[0] mask 0x02
        (bool wr, bool rd, byte expected)[] states =
        [
            (true, true, 0x03),
            (false, true, 0x02),
            (true, false, 0x01),
            (true, true, 0x03),
        ];

        foreach (var (wr, rd, expected) in states)
        {
            SendChisBreadWrRdWrite(device, wr, rd);
            if (ReadChisBreadWrRd(device) != expected)
                return false;
        }

        return true;
    }

    private static bool CheckCs2Loopback(ICh347SpiDevice device, byte optCs2Read, byte optCs2Low, byte optCs2High)
    {
        Span<byte> cs1Tx = stackalloc byte[1];
        Span<byte> cs2Tx = [optCs2Read];
        Span<byte> cs2Rx = stackalloc byte[1];

        // top.v: buf_miso_cs1 在 spi_cs1 拉高时才装载当前 cart_cs2，
        // 故每次经 Cs1 改变 cart_cs2 后，第 1 次 Cs2 结束时锁存新值，第 2 次 Cs2 才读出新值。
        static bool SampleCs2(ICh347SpiDevice dev, Span<byte> tx, Span<byte> rx, out byte value)
        {
            dev.Transfer(Ch347ChipSelectMode.Cs2, tx, rx);
            dev.Transfer(Ch347ChipSelectMode.Cs2, tx, rx);
            value = rx[0];
            return (value & 0xFC) == 0;
        }

        cs1Tx[0] = optCs2Low;
        device.Transfer(Ch347ChipSelectMode.Cs1, cs1Tx, Span<byte>.Empty);
        if (!SampleCs2(device, cs2Tx, cs2Rx, out byte v1) || (v1 & 0x02) != 0)
            return false;

        cs1Tx[0] = optCs2High;
        device.Transfer(Ch347ChipSelectMode.Cs1, cs1Tx, Span<byte>.Empty);
        if (!SampleCs2(device, cs2Tx, cs2Rx, out byte v2) || (v2 & 0x02) == 0)
            return false;

        cs1Tx[0] = optCs2Low;
        device.Transfer(Ch347ChipSelectMode.Cs1, cs1Tx, Span<byte>.Empty);
        return SampleCs2(device, cs2Tx, cs2Rx, out byte v3) && (v3 & 0x02) == 0;
    }

    private static bool CheckBusCrossLoopback(ICh347SpiDevice device, byte optHighZ)
    {
        // 0xFF (11111...) 与 0xCF (11001...) 在 ChisBread CPLD 中均为 RESERVED NOP
        byte optDriveOut = BeggarBaconTransport.OptionByte0(3, true, true, true, true, true, true); // 0xFF
        byte optReadIn = BeggarBaconTransport.OptionByte0(3, false, false, true, true, true, true); // 0xCF

        Span<byte> rx = stackalloc byte[4];

        // 帧 1：输出 0x5AA5 / 0x3C
        Span<byte> f1 = [optDriveOut, 0xA5, 0x5A, 0x3C];
        device.Transfer(Ch347ChipSelectMode.Cs1, f1, Span<byte>.Empty);

        // 帧 2：输出 0xA55A / 0xC3，同时应回读到上一帧的 {0xA5, 0x5A, 0x3C}
        Span<byte> f2 = [optDriveOut, 0x5A, 0xA5, 0xC3];
        device.Transfer(Ch347ChipSelectMode.Cs1, f2, rx);
        bool match1 = rx[1] == 0xA5 && rx[2] == 0x5A && rx[3] == 0x3C;

        // 帧 3：切回高阻输入，同时应回读到上一帧的 {0x5A, 0xA5, 0xC3}
        Span<byte> f3 = [optReadIn, 0x00, 0x00, 0x00];
        device.Transfer(Ch347ChipSelectMode.Cs1, f3, rx);
        bool match2 = rx[1] == 0x5A && rx[2] == 0xA5 && rx[3] == 0xC3;

        Span<byte> release = [optHighZ];
        device.Transfer(Ch347ChipSelectMode.Cs1, release, Span<byte>.Empty);

        return match1 && match2;
    }

    private static void SendChisBreadModWrite(ICh347SpiDevice device, bool v33, bool v50)
    {
        var s = new ChisBreadBaconTransport.BitStream(4);
        ChisBreadBaconTransport.AppendModWrite(ref s, v33, v50);
        int len = s.FinishToPacketLength();
        device.Transfer(Ch347ChipSelectMode.Cs1, s.Buffer.AsSpan(0, len), Span<byte>.Empty);
    }

    private static byte ReadChisBreadMod(ICh347SpiDevice device)
    {
        var s = new ChisBreadBaconTransport.BitStream(4);
        ChisBreadBaconTransport.AppendCommand(ref s, 0b00100_00UL, 7);
        int len = s.FinishToPacketLength();
        Span<byte> rx = stackalloc byte[4];
        device.Transfer(Ch347ChipSelectMode.Cs1, s.Buffer.AsSpan(0, len), rx.Slice(0, len));
        return (byte)(rx[0] & 0x03);
    }

    private static void SendChisBreadWrRdWrite(ICh347SpiDevice device, bool wr, bool rd)
    {
        var s = new ChisBreadBaconTransport.BitStream(4);
        ChisBreadBaconTransport.AppendGbaWrRdWrite(ref s, wr, rd);
        int len = s.FinishToPacketLength();
        device.Transfer(Ch347ChipSelectMode.Cs1, s.Buffer.AsSpan(0, len), Span<byte>.Empty);
    }

    private static byte ReadChisBreadWrRd(ICh347SpiDevice device)
    {
        var s = new ChisBreadBaconTransport.BitStream(4);
        ChisBreadBaconTransport.AppendGbaWrRdRead(ref s);
        int len = s.FinishToPacketLength();
        Span<byte> rx = stackalloc byte[4];
        device.Transfer(Ch347ChipSelectMode.Cs1, s.Buffer.AsSpan(0, len), rx.Slice(0, len));
        return (byte)(rx[0] & 0x03);
    }
}
