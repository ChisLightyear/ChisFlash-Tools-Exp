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

/// <summary>
/// ChisFlash 1.2V / 1.2L 传感器 SRAM 协议（严格对齐 firmware/logic/cart_features.v 与 docs/PROTOCOL.md）。
/// 陀螺仪模式（3）：读 0x8600 原子锁存并返回 Z 低字节，0x8601 高字节，0x8602 bit0 有效，0x8603 固定标识 0x12。
/// 重力倾斜模式（1/2）：写 0x8000=0x55、0x8100=0xAA 锁存 X/Y，读 0x8200/8300/8400/8500。
/// 传感器访问在 FPGA 侧不置存档 dirty 标志。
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

    internal static GyroSample ReadGyro(WaterDeviceProtocol protocol) =>
        ReadGyro(new WaterGbaSramBus(protocol));

    internal static TiltSample ReadTilt(WaterDeviceProtocol protocol) =>
        ReadTilt(new WaterGbaSramBus(protocol));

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
        bool ready = (xHi & 0x80) != 0;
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
