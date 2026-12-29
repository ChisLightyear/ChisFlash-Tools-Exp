using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>GBA SRAM 总线最小抽象（供 1.2V/1.2L 传感器协议读取与离线仿真使用）。</summary>
internal interface IGbaSramBus
{
    void WriteByte(uint sramOffset, byte value);
    byte ReadByte(uint sramOffset);
}

/// <summary>1.2V / 1.2L 陀螺仪 Z 轴样本（LSM6DSR ±250 dps，8.75 mdps/LSB）。</summary>
internal readonly record struct GyroSample(short RawZ, bool Valid, byte Signature)
{
    internal const byte ExpectedSignature = 0x12;
    internal const double MdpsPerLsb = 8.75;
    internal bool IsDetected => Signature == ExpectedSignature;
    internal double DegreesPerSecond => RawZ * (MdpsPerLsb / 1000.0);
}

/// <summary>1.2V / 1.2L 重力倾斜 X/Y 12-bit 样本（初始中点 0x3A0，约 256 units/g）。</summary>
internal readonly record struct TiltSample(ushort X, ushort Y, bool Ready)
{
    internal const ushort DefaultCenter = 0x3A0;
    internal const double UnitsPerG = 256.0;
    internal double Xg => (X - DefaultCenter) / UnitsPerG;
    internal double Yg => (Y - DefaultCenter) / UnitsPerG;
}

/// <summary>正版 GBA 压电陀螺仪（RZWJ《回转瓦力欧制造》等）GPIO 12-bit 串行 ADC 样本。</summary>
internal readonly record struct OfficialGbaGyroSample(
    ushort Raw16,
    ushort Adc12,
    bool IsDetected,
    ushort ZeroCenter = OfficialGbaGyroSample.DefaultZeroCenter)
{
    internal const ushort DefaultZeroCenter = 0x6C0;
    internal const double DpsPerLsb = 0.4;
    internal int SignedDelta => Adc12 - ZeroCenter;
    internal double EstimatedDegreesPerSecond => SignedDelta * DpsPerLsb;
}

internal enum CartridgeSensorKind
{
    None,
    ChisSramGyro,
    ChisSramTilt,
    OfficialGbaGpioGyro,
}

internal readonly record struct CartridgeSensorReading(
    CartridgeSensorKind Kind,
    GyroSample? ChisGyro = null,
    TiltSample? ChisTilt = null,
    OfficialGbaGyroSample? OfficialGyro = null)
{
    internal bool IsDetected => Kind switch
    {
        CartridgeSensorKind.ChisSramGyro => ChisGyro?.IsDetected == true,
        CartridgeSensorKind.ChisSramTilt => ChisTilt?.Ready == true,
        CartridgeSensorKind.OfficialGbaGpioGyro => OfficialGyro?.IsDetected == true,
        _ => false,
    };
}

/// <summary>
/// 卡带传感器协议：
/// 1) ChisFlash 1.2V / 1.2L SRAM 协议（严格对齐 firmware/logic/cart_features.v 与 docs/PROTOCOL.md）：
///    陀螺仪模式（3）读 0x8600..0x8603；重力倾斜模式（1/2）写 0x8000=0x55、0x8100=0xAA 后读 0x8200..0x8500。
/// 2) 正版 GBA 压电陀螺仪 + 震动 GPIO 协议（RZWJ《回转瓦力欧制造》，0x080000C4/C6/C8）：
///    bit0=RESET, bit1=CLK (idle HIGH), bit2=DOUT (输入), bit3=RUMBLE (采样期间恒为 0)。
/// </summary>
internal static class CartridgeGyroProtocol
{
    internal const uint TiltKeyAddr1 = 0x8000;
    internal const uint TiltKeyAddr2 = 0x8100;
    internal const uint TiltXLowAddr = 0x8200;
    internal const uint TiltXHighAddr = 0x8300;
    internal const uint TiltYLowAddr = 0x8400;
    internal const uint TiltYHighAddr = 0x8500;

    internal const uint GyroLowAddr = 0x8600;
    internal const uint GyroHighAddr = 0x8601;
    internal const uint GyroValidAddr = 0x8602;
    internal const uint GyroSignatureAddr = 0x8603;

    // 正版 GBA 陀螺仪 + 震动 GPIO 寄存器（字节地址，半字地址 = >> 1）
    private const uint GpioRegData = 0xC4;
    private const uint GpioRegDirection = 0xC6;
    private const uint GpioRegEnable = 0xC8;
    private const ushort OfficialGyroDirection = 0x0B; // bit0/1/3 输出，bit2 (DOUT) 输入

    internal static GyroSample ReadGyro(WaterDeviceProtocol protocol) =>
        ReadGyro(new WaterGbaSramBus(protocol));

    internal static TiltSample ReadTilt(WaterDeviceProtocol protocol) =>
        ReadTilt(new WaterGbaSramBus(protocol));

    internal static OfficialGbaGyroSample ReadOfficialGbaGyro(
        WaterDeviceProtocol protocol,
        ushort zeroCenter = OfficialGbaGyroSample.DefaultZeroCenter) =>
        ReadOfficialGbaGyro(new CartridgeRtcProtocol.WaterGbaGpioBus(protocol), zeroCenter);

    internal static void PulseOfficialGbaRumble(WaterDeviceProtocol protocol, int durationMs = 120) =>
        PulseOfficialGbaRumble(new CartridgeRtcProtocol.WaterGbaGpioBus(protocol), Thread.Sleep, durationMs);

    internal static OfficialGbaGyroSample ReadOfficialGbaGyro(
        IGbaGpioBus bus,
        ushort zeroCenter = OfficialGbaGyroSample.DefaultZeroCenter)
    {
        if (!HasOfficialGpioPort(bus))
            return new OfficialGbaGyroSample(0, 0, IsDetected: false, zeroCenter);

        ushort raw16 = SampleOfficialGyroRaw16(bus);
        if (TryDecodeOfficialGyro(raw16, zeroCenter, out var sample))
            return sample;

        // 冷启动首次采样可能读到 0x1FFE 唤醒帧，立即补采一次确认
        raw16 = SampleOfficialGyroRaw16(bus);
        TryDecodeOfficialGyro(raw16, zeroCenter, out sample);
        return sample;
    }

    internal static bool TryDecodeOfficialGyro(ushort raw16, ushort zeroCenter, out OfficialGbaGyroSample sample)
    {
        // 实卡验证帧格式：bits 15..13 = 000, bits 12..1 = 12-bit ADC, bit 0 = 0
        bool validFrame = (raw16 & 0xE001) == 0;
        ushort adc12 = (ushort)((raw16 >> 1) & 0x0FFF);
        bool detected = validFrame && adc12 is > 0 and < 0x0FFF;
        sample = new OfficialGbaGyroSample(raw16, adc12, detected, zeroCenter);
        return detected;
    }

    internal static void PulseOfficialGbaRumble(IGbaGpioBus bus, Action<int> delay, int durationMs = 120)
    {
        int clampedMs = Math.Clamp(durationMs, 20, 400);
        try
        {
            bus.WriteWord(GpioRegEnable, 0x01);
            bus.WriteWord(GpioRegDirection, OfficialGyroDirection);
            bus.WriteWord(GpioRegData, 0x0A); // CLK=1, RUMBLE=1
            delay(clampedMs);
        }
        finally
        {
            try { bus.WriteWord(GpioRegData, 0x02); } catch { } // CLK=1, RUMBLE=0
            try { bus.WriteWord(GpioRegEnable, 0x00); } catch { }
        }
    }

    private static bool HasOfficialGpioPort(IGbaGpioBus bus)
    {
        byte[] enabled = new byte[6];
        byte[] disabled = new byte[6];
        try
        {
            bus.WriteWord(GpioRegEnable, 0x01);
            bus.WriteWord(GpioRegDirection, OfficialGyroDirection);
            bus.WriteWord(GpioRegData, 0x02); // CLK idle HIGH, RUMBLE=0
            bus.ReadBytes(GpioRegData, enabled);
        }
        finally
        {
            try { bus.WriteWord(GpioRegEnable, 0x00); } catch { }
        }
        bus.ReadBytes(GpioRegData, disabled);
        return !enabled.AsSpan().SequenceEqual(disabled);
    }

    private static ushort SampleOfficialGyroRaw16(IGbaGpioBus bus)
    {
        byte[] sample = new byte[2];
        ushort raw16 = 0;
        try
        {
            bus.WriteWord(GpioRegEnable, 0x01);
            bus.WriteWord(GpioRegDirection, OfficialGyroDirection);
            // RESET 脉冲（全程保持 bit3 RUMBLE = 0）
            bus.WriteWord(GpioRegData, 0x03); // RESET=1, CLK=1
            bus.WriteWord(GpioRegData, 0x02); // RESET=0, CLK=1
            for (int i = 0; i < 16; i++)
            {
                bus.WriteWord(GpioRegData, 0x00); // 下降沿移位
                bus.WriteWord(GpioRegData, 0x02); // 上升沿稳定
                bus.ReadBytes(GpioRegData, sample);
                int bit = (sample[0] >> 2) & 1;
                raw16 = (ushort)((raw16 << 1) | bit);
            }
        }
        finally
        {
            try { bus.WriteWord(GpioRegEnable, 0x00); } catch { }
        }
        return raw16;
    }

    internal static GyroSample ReadGyro(IGbaSramBus bus)
    {
        // 先读 0x8600 触发 FPGA 原子锁存 16-bit Z 与 valid。
        byte lo = bus.ReadByte(GyroLowAddr);
        byte hi = bus.ReadByte(GyroHighAddr);
        byte validByte = bus.ReadByte(GyroValidAddr);
        byte sig = bus.ReadByte(GyroSignatureAddr);
        short rawZ = unchecked((short)(lo | (hi << 8)));
        return new GyroSample(rawZ, (validByte & 0x01) != 0, sig);
    }

    internal static TiltSample ReadTilt(IGbaSramBus bus)
    {
        bus.WriteByte(TiltKeyAddr1, 0x55);
        bus.WriteByte(TiltKeyAddr2, 0xAA);
        byte xLo = bus.ReadByte(TiltXLowAddr);
        byte xHi = bus.ReadByte(TiltXHighAddr);
        byte yLo = bus.ReadByte(TiltYLowAddr);
        byte yHi = bus.ReadByte(TiltYHighAddr);
        ushort x = (ushort)(xLo | ((xHi & 0x0F) << 8));
        ushort y = (ushort)(yLo | ((yHi & 0x0F) << 8));
        // 仅 bit7 为 ready 标志，xHi[6:4] 与 yHi[7:4] 必须为 0，排除全 0xFF 空槽浮空误判
        bool validHighBits = (xHi & 0x70) == 0 && (yHi & 0xF0) == 0;
        bool ready = (xHi & 0x80) != 0 && validHighBits;
        return new TiltSample(x, y, ready);
    }

    private sealed class WaterGbaSramBus(WaterDeviceProtocol protocol) : IGbaSramBus
    {
        public void WriteByte(uint sramOffset, byte value)
        {
            // 使用单字节 WriteRamCommand，不误触发存档固化 5000ms 等待（FPGA 传感器不置 dirty）。
            if (!protocol.WriteRamCommand(sramOffset, [value], 1000))
                throw new IOException(ClientText.Tf("client", "proto_sensor_write_err", "Failed to write sensor register 0x{0:X4}: {1}", sramOffset, protocol.DescribeLastAckFailure()));
        }

        public byte ReadByte(uint sramOffset)
        {
            byte[] buf = new byte[1];
            if (!protocol.TryReadRam(sramOffset, buf, 1000))
                throw new IOException(ClientText.Tf("client", "proto_sensor_read_err", "Failed to read sensor register 0x{0:X4}: {1}", sramOffset, protocol.DescribeLastAckFailure()));
            return buf[0];
        }
    }
}
