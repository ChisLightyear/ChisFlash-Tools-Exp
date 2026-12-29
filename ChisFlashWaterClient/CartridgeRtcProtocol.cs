using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>GBA 卡带 GPIO 总线最小抽象（寄存器字节地址 0xC4/0xC6/0xC8，方便离线波形验证）。</summary>
internal interface IGbaGpioBus
{
    void WriteWord(uint byteAddress, ushort value);
    void ReadBytes(uint byteAddress, byte[] buffer);
}

/// <summary>GB/GBC MBC3 卡带总线最小抽象（0x0000/0x4000/0x6000/0xA000，方便离线寄存器验证）。</summary>
internal interface IGbcMbc3Bus
{
    void WriteByte(uint byteAddress, byte value);
    byte ReadByte(uint byteAddress);
    void ReadBytes(uint byteAddress, byte[] buffer)
    {
        for (int i = 0; i < buffer.Length; i++)
            buffer[i] = ReadByte(byteAddress + (uint)i);
    }
}

/// <summary>
/// 卡带硬件 RTC 读写协议（GBA S3511 GPIO bit-bang 与 GB/GBC MBC3 寄存器），
/// 波形对齐 beggar_socket-main 与 FlashGBX 4.4，并避开原盖中盖两处 MBC3 Bug（误用 hour / 越界 0x0D）。
/// </summary>
internal static class CartridgeRtcProtocol
{
    // GBA GPIO 寄存器字节地址（对应 ROM 字地址 >> 1）
    private const uint GpioRegData = 0xC4;
    private const uint GpioRegDirection = 0xC6;
    private const uint GpioRegEnable = 0xC8;

    // S3511 命令字节（MSB-first 发送，等价于盖中盖预先位反转后的 0x06/0x46/0xC6/0x26/0xA6）
    private const byte CmdReset = 0x60;
    private const byte CmdWriteStatus = 0x62;
    private const byte CmdReadStatus = 0x63;
    private const byte CmdWriteDateTime = 0x64;
    private const byte CmdReadDateTime = 0x65;
    // Seiko S-3511A 状态寄存器保留位 bit0/2/4 固定为 0，仅 0xEA 位有效
    private const byte S3511ReservedZeroMask = 0x15;

    // MBC3 寄存器范围
    private const uint Mbc3RamEnableAddr = 0x0000;
    private const uint Mbc3RomBankAddr = 0x2000;
    private const uint Mbc3SelectAddr = 0x4000;
    private const uint Mbc3LatchAddr = 0x6000;
    private const uint Mbc3DataAddr = 0xA000;
    private const byte Mbc3RtcFirstReg = 0x08;
    private const byte Mbc3RtcLastReg = 0x0C; // 严格 5 个寄存器（0x08..0x0C），不访问 0x0D
    private const byte Mbc3RtcUnmappedSlot = 0x0D; // 新版 MBCX-MBC3RTC 选中时浮空读 0xFF

    // ---- WaterDeviceProtocol 便捷入口 ----

    internal static bool ProbeGbaRtc(WaterDeviceProtocol protocol) =>
        ProbeGbaRtc(new WaterGbaGpioBus(protocol));

    internal static byte ReadGbaRtcStatus(WaterDeviceProtocol protocol) =>
        ReadGbaRtcStatus(new WaterGbaGpioBus(protocol));

    /// <summary>根据间隔 elapsedSeconds 连续读取的两帧 S3511 时间，测算当前虚拟时钟倍速（例如 1.0x / 10.0x / 0.0x）。</summary>
    internal static double? ComputeMeasuredSpeed(GbaRtcFooter first, GbaRtcFooter second, double elapsedSeconds)
    {
        if (elapsedSeconds <= 0.1) return null;
        if (!first.TryGetDateTime(out var dt1) || !second.TryGetDateTime(out var dt2)) return null;
        double deltaSec = (dt2 - dt1).TotalSeconds;
        if (deltaSec < 0) return null;
        return Math.Round(deltaSec / elapsedSeconds, 1);
    }

    internal static GbaRtcFooter? ReadGbaRtc(WaterDeviceProtocol protocol, DateTimeOffset? nowUtc = null) =>
        ReadGbaRtc(new WaterGbaGpioBus(protocol), nowUtc);

    internal static void WriteGbaRtc(WaterDeviceProtocol protocol, GbaRtcFooter footer, bool advance = false,
        DateTimeOffset? nowUtc = null)
    {
        protocol.MarkWriteActivity();
        WriteGbaRtc(new WaterGbaGpioBus(protocol), footer, advance, nowUtc);
    }

    internal static bool ProbeMbc3Rtc(WaterDeviceProtocol protocol, out Mbc3RtcFooter rtc, DateTimeOffset? nowUtc = null) =>
        ProbeMbc3Rtc(new WaterGbcMbc3Bus(protocol), out rtc, nowUtc);

    internal static Mbc3RtcFooter ReadMbc3Rtc(WaterDeviceProtocol protocol, DateTimeOffset? nowUtc = null) =>
        ReadMbc3Rtc(new WaterGbcMbc3Bus(protocol), nowUtc);

    internal static void WriteMbc3Rtc(WaterDeviceProtocol protocol, Mbc3RtcFooter footer, bool advance = false,
        DateTimeOffset? nowUtc = null)
    {
        protocol.MarkWriteActivity();
        WriteMbc3Rtc(new WaterGbcMbc3Bus(protocol), footer, advance, nowUtc);
    }

    // ---- GBA S3511 GPIO 实现（对齐 FlashGBX 4.4 / beggar_socket-main） ----

    /// <summary>探测卡带是否搭载有效的 GBA S3511 GPIO RTC（与 ReadGbaRtc 严格一致）。</summary>
    internal static bool ProbeGbaRtc(IGbaGpioBus bus) =>
        ReadGbaRtc(bus) is not null;

    /// <summary>比较开启/关闭 GPIO 映射时 0xC4 起 6 字节是否不同，判定是否存在 GPIO 外设。</summary>
    private static bool HasGbaGpioPort(IGbaGpioBus bus)
    {
        byte[] enabled = new byte[6];
        byte[] disabled = new byte[6];
        bus.WriteWord(GpioRegEnable, 0x01);
        bus.WriteWord(GpioRegDirection, 0x07);
        bus.WriteWord(GpioRegData, 0x01);
        bus.ReadBytes(GpioRegData, enabled);

        bus.WriteWord(GpioRegEnable, 0x00);
        bus.ReadBytes(GpioRegData, disabled);
        return !enabled.AsSpan().SequenceEqual(disabled);
    }

    /// <summary>校验 S-3511A 状态字节与 7 字节时间应答，排除陀螺仪/震动等非 RTC GPIO 卡的浮空或全零误判。</summary>
    internal static bool IsValidS3511Response(byte status, ReadOnlySpan<byte> time)
    {
        if (time.Length < 7 || (status & S3511ReservedZeroMask) != 0)
            return false;

        bool allZero = status == 0x00;
        if (allZero)
        {
            for (int i = 0; i < 7; i++)
            {
                if (time[i] != 0x00)
                {
                    allZero = false;
                    break;
                }
            }
            if (allZero)
                return false;
        }

        if ((status & GbaRtcFooter.PowerLossResetFlag) != 0)
            return true;

        var footer = new GbaRtcFooter(
            YearBcd: time[0],
            MonthBcd: time[1],
            DayBcd: time[2],
            WeekdayBcd: time[3],
            HourBcd: time[4],
            MinuteBcd: time[5],
            SecondBcd: time[6],
            Control: status,
            LastLatchUnixSeconds: 0);
        return footer.TryGetDateTime(out _);
    }

    internal static byte ReadGbaRtcStatus(IGbaGpioBus bus)
    {
        BeginGbaTransaction(bus);
        WriteS3511Command(bus, CmdReadStatus);
        bus.WriteWord(GpioRegDirection, 0x05); // SIO 设为输入
        byte status = ReadS3511DataByte(bus);
        EndGbaTransaction(bus);
        return status;
    }

    internal static void WriteGbaRtcStatus(IGbaGpioBus bus, byte status)
    {
        BeginGbaTransaction(bus);
        WriteS3511Command(bus, CmdWriteStatus);
        WriteS3511DataByte(bus, status);
        EndGbaTransaction(bus);
    }

    internal static void ResetGbaRtc(IGbaGpioBus bus)
    {
        BeginGbaTransaction(bus);
        WriteS3511Command(bus, CmdReset);
        EndGbaTransaction(bus);
    }

    /// <summary>探测并读取 GBA RTC，返回兼容 mGBA / FlashGBX 的 16 字节尾标结构；无有效 S3511 RTC 时返回 null。</summary>
    internal static GbaRtcFooter? ReadGbaRtc(IGbaGpioBus bus, DateTimeOffset? nowUtc = null)
    {
        if (!HasGbaGpioPort(bus))
            return null;

        byte status = ReadGbaRtcStatus(bus);
        BeginGbaTransaction(bus);
        WriteS3511Command(bus, CmdReadDateTime);
        bus.WriteWord(GpioRegDirection, 0x05);
        byte[] time = new byte[7];
        for (int i = 0; i < time.Length; i++)
            time[i] = ReadS3511DataByte(bus);
        EndGbaTransaction(bus);

        if (!IsValidS3511Response(status, time))
            return null;

        ulong ts = (ulong)Math.Max(0, (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds());
        return new GbaRtcFooter(
            YearBcd: time[0],
            MonthBcd: time[1],
            DayBcd: time[2],
            WeekdayBcd: time[3],
            HourBcd: time[4],
            MinuteBcd: time[5],
            SecondBcd: time[6],
            Control: status,
            LastLatchUnixSeconds: ts);
    }

    /// <summary>写入 GBA RTC；支持全 0xFF 复位与时间差推进，掉电标志置位时自动先复位再设 24h 模式。</summary>
    internal static void WriteGbaRtc(IGbaGpioBus bus, GbaRtcFooter footer, bool advance = false,
        DateTimeOffset? nowUtc = null)
    {
        var effective = advance || footer.IsReset ? footer.Advance(nowUtc ?? DateTimeOffset.UtcNow) : footer;
        byte targetStatus = effective.EffectiveControl;
        if (footer.IsReset || (targetStatus & GbaRtcFooter.PowerLossResetFlag) != 0)
        {
            ResetGbaRtc(bus);
            WriteGbaRtcStatus(bus, GbaRtcFooter.DefaultControl24Hour);
        }
        else if (ReadGbaRtcStatus(bus) is var current && (current & GbaRtcFooter.PowerLossResetFlag) != 0)
        {
            ResetGbaRtc(bus);
            WriteGbaRtcStatus(bus, GbaRtcFooter.DefaultControl24Hour);
        }

        byte[] time = new byte[7];
        effective.CopyTimeBytes(time);
        // 与 FlashGBX 一致：hour >= 12 时保留/置位 PM 标志（bit7 = 0x80）。
        if (RtcSaveFooterCodec.TryDecodeBcd((byte)(time[4] & 0x3F), out int hour) && hour >= 12)
            time[4] |= 0x80;

        BeginGbaTransaction(bus);
        WriteS3511Command(bus, CmdWriteDateTime);
        for (int i = 0; i < time.Length; i++)
            WriteS3511DataByte(bus, time[i]);
        EndGbaTransaction(bus);
    }

    private static void BeginGbaTransaction(IGbaGpioBus bus)
    {
        bus.WriteWord(GpioRegEnable, 0x01);
        bus.WriteWord(GpioRegData, 0x01); // CS=0, SCK=1
        bus.WriteWord(GpioRegData, 0x05); // CS=1, SCK=1
        bus.WriteWord(GpioRegDirection, 0x07); // CS/SIO/SCK 全输出
    }

    private static void EndGbaTransaction(IGbaGpioBus bus)
    {
        bus.WriteWord(GpioRegData, 0x01); // CS=0, SCK=1
        bus.WriteWord(GpioRegEnable, 0x00);
    }

    // S3511 命令字节按 MSB-first 发出
    private static void WriteS3511Command(IGbaGpioBus bus, byte command)
    {
        for (int i = 0; i < 8; i++)
        {
            int bit = (command >> (7 - i)) & 0x01;
            bus.WriteWord(GpioRegData, (ushort)(0x04 | (bit << 1))); // CS=1, SCK=0
            bus.WriteWord(GpioRegData, (ushort)(0x05 | (bit << 1))); // CS=1, SCK=1
        }
    }

    // S3511 数据字节按 LSB-first 写入
    private static void WriteS3511DataByte(IGbaGpioBus bus, byte value)
    {
        for (int i = 0; i < 8; i++)
        {
            int bit = (value >> i) & 0x01;
            bus.WriteWord(GpioRegData, (ushort)(0x04 | (bit << 1)));
            bus.WriteWord(GpioRegData, (ushort)(0x05 | (bit << 1)));
        }
    }

    // S3511 数据字节按 LSB-first 读回
    private static byte ReadS3511DataByte(IGbaGpioBus bus)
    {
        byte result = 0;
        byte[] sample = new byte[2];
        for (int i = 0; i < 8; i++)
        {
            bus.WriteWord(GpioRegData, 0x04); // CS=1, SCK=0
            bus.WriteWord(GpioRegData, 0x05); // CS=1, SCK=1
            bus.ReadBytes(GpioRegData, sample);
            int bit = (sample[0] >> 1) & 0x01;
            result = (byte)((result >> 1) | (bit << 7));
        }
        return result;
    }

    // ---- GB / GBC MBC3 实现（对齐 FlashGBX 4.4，修复盖中盖两处老 Bug） ----

    /// <summary>
    /// 两步只读探测 MBCX/MBC3 RTC 固件（全程不写 0xA000..0xBFFF，不向 0x4000 写 bit4/bit6，不锁合卡 bank）：
    /// 1) 先只写 0x2000 检查 bank 0 是否重映射到 bank 1，非空 MBC5/MBC5r 震动卡在此直接退出；
    /// 2) 再做锁存与 0x08..0x0C 镜像/掩码校验（若空卡且全 0，额外检查 0x0D 是否命中物理 SRAM）。
    /// </summary>
    internal static bool ProbeMbc3Rtc(IGbcMbc3Bus bus, out Mbc3RtcFooter rtc, DateTimeOffset? nowUtc = null)
    {
        rtc = default;
        byte[] bank0 = new byte[16];
        byte[] bank1 = new byte[16];
        byte[] probe = new byte[16];
        bool bank0RemappedTo1 = false;

        bus.ReadBytes(0x0000, bank0);
        bus.WriteByte(Mbc3RomBankAddr, 0x01);
        bus.ReadBytes(Mbc3SelectAddr, bank1);

        if (!bank0.AsSpan().SequenceEqual(bank1))
        {
            try
            {
                bus.WriteByte(Mbc3RomBankAddr, 0x00);
                bus.ReadBytes(Mbc3SelectAddr, probe);
            }
            finally
            {
                bus.WriteByte(Mbc3RomBankAddr, 0x01);
            }

            if (probe.AsSpan().SequenceEqual(bank0))
                return false; // MBC5 家族允许选择 bank 0，提前退出且不触发震动马达
            if (!probe.AsSpan().SequenceEqual(bank1))
                return false; // 总线读异常，不误判
            bank0RemappedTo1 = true;
        }

        try
        {
            bus.WriteByte(Mbc3RamEnableAddr, 0x0A);
            bus.WriteByte(Mbc3LatchAddr, 0x00);
            bus.WriteByte(Mbc3LatchAddr, 0x01);

            byte[] sample = new byte[8];
            Span<byte> regs = stackalloc byte[5];
            bool allZero = true;
            for (byte reg = Mbc3RtcFirstReg; reg <= Mbc3RtcLastReg; reg++)
            {
                bus.WriteByte(Mbc3SelectAddr, reg);
                bus.ReadBytes(Mbc3DataAddr, sample);
                byte first = sample[0];
                for (int i = 1; i < sample.Length; i++)
                {
                    if (sample[i] != first)
                        return false; // 非整窗同值镜像，属于普通 SRAM
                }
                regs[reg - Mbc3RtcFirstReg] = first;
                if (first != 0) allZero = false;
            }

            // 校验 MBC3 合法范围与未使用位（DH bit5..1 恒为 0）
            if (regs[0] > 59 || regs[1] > 59 || regs[2] > 23 || (regs[4] & 0x3E) != 0)
                return false;

            // 空片且 5 寄存器全为 0x00 时，额外读未映射槽 0x0D 防止将全 0 SRAM 误判为 RTC
            if (!bank0RemappedTo1 && allZero)
            {
                bus.WriteByte(Mbc3SelectAddr, Mbc3RtcUnmappedSlot);
                if (bus.ReadByte(Mbc3DataAddr) == 0x00)
                    return false;
            }

            ulong ts = (ulong)Math.Max(0, (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds());
            rtc = Mbc3RtcFooter.FromRegisters(regs, ts);
            return true;
        }
        finally
        {
            bus.WriteByte(Mbc3SelectAddr, 0x00);
            bus.WriteByte(Mbc3RamEnableAddr, 0x00);
        }
    }

    /// <summary>锁存并读取 MBC3 的 5 个 RTC 寄存器（0x08..0x0C），组装 48 字节尾标结构。</summary>
    internal static Mbc3RtcFooter ReadMbc3Rtc(IGbcMbc3Bus bus, DateTimeOffset? nowUtc = null)
    {
        bus.WriteByte(Mbc3RamEnableAddr, 0x0A);
        bus.WriteByte(Mbc3LatchAddr, 0x00);
        bus.WriteByte(Mbc3LatchAddr, 0x01);

        Span<byte> regs = stackalloc byte[5];
        for (byte reg = Mbc3RtcFirstReg; reg <= Mbc3RtcLastReg; reg++)
        {
            bus.WriteByte(Mbc3SelectAddr, reg);
            regs[reg - Mbc3RtcFirstReg] = bus.ReadByte(Mbc3DataAddr);
        }

        bus.WriteByte(Mbc3SelectAddr, 0x00);
        bus.WriteByte(Mbc3RamEnableAddr, 0x00);

        ulong ts = (ulong)Math.Max(0, (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds());
        return Mbc3RtcFooter.FromRegisters(regs, ts);
    }

    /// <summary>写入 MBC3 RTC（先 Halt，再严格写 0x08..0x0C，DH bit0 正确取自天数第 9 位）。</summary>
    internal static void WriteMbc3Rtc(IGbcMbc3Bus bus, Mbc3RtcFooter footer, bool advance = false,
        DateTimeOffset? nowUtc = null)
    {
        var effective = advance || footer.IsReset ? footer.Advance(nowUtc ?? DateTimeOffset.UtcNow) : footer;
        byte[] regs = effective.ToRegisterBytes();

        bus.WriteByte(Mbc3RamEnableAddr, 0x0A);
        bus.WriteByte(Mbc3LatchAddr, 0x00);
        bus.WriteByte(Mbc3LatchAddr, 0x01);

        // 先写 DH=0x40 暂停计数，再写 0x08..0x0C（由 0x0C 决定最终 Halt/Carry/DayHi）。
        bus.WriteByte(Mbc3SelectAddr, Mbc3RtcLastReg);
        bus.WriteByte(Mbc3DataAddr, Mbc3RtcFooter.HaltFlag);

        for (int i = 0; i < regs.Length; i++)
        {
            bus.WriteByte(Mbc3SelectAddr, (byte)(Mbc3RtcFirstReg + i));
            bus.WriteByte(Mbc3DataAddr, regs[i]);
        }

        bus.WriteByte(Mbc3LatchAddr, 0x00);
        bus.WriteByte(Mbc3LatchAddr, 0x01);
        bus.WriteByte(Mbc3SelectAddr, 0x00);
        bus.WriteByte(Mbc3RamEnableAddr, 0x00);
    }

    // ---- 烧录器总线适配器 ----

    internal sealed class WaterGbaGpioBus(WaterDeviceProtocol protocol) : IGbaGpioBus
    {
        public void WriteWord(uint byteAddress, ushort value)
        {
            if (!protocol.TryWriteRom(byteAddress >> 1, BitConverter.GetBytes(value), 1000))
                throw new IOException(ClientText.Tf("client", "proto_gba_gpio_write_err", "Failed to write GBA GPIO register 0x{0:X2}: {1}", byteAddress, protocol.DescribeLastAckFailure()));
        }

        public void ReadBytes(uint byteAddress, byte[] buffer)
        {
            if (!protocol.TryReadRom(byteAddress, buffer, 1000))
                throw new IOException(ClientText.Tf("client", "proto_gba_gpio_read_err", "Failed to read GBA GPIO register 0x{0:X2}: {1}", byteAddress, protocol.DescribeLastAckFailure()));
        }
    }

    private sealed class WaterGbcMbc3Bus(WaterDeviceProtocol protocol) : IGbcMbc3Bus
    {
        public void WriteByte(uint byteAddress, byte value)
        {
            if (!protocol.TryWriteGbc(byteAddress, [value], 1000))
                throw new IOException(ClientText.Tf("client", "proto_mbc3_write_err", "Failed to write MBC3 register 0x{0:X4}: {1}", byteAddress, protocol.DescribeLastAckFailure()));
        }

        public byte ReadByte(uint byteAddress)
        {
            byte[] buf = new byte[1];
            ReadBytes(byteAddress, buf);
            return buf[0];
        }

        public void ReadBytes(uint byteAddress, byte[] buffer)
        {
            if (!protocol.TryReadGbc(byteAddress, buffer, 1000))
                throw new IOException(ClientText.Tf("client", "proto_mbc3_read_err", "Failed to read MBC3 register 0x{0:X4}: {1}", byteAddress, protocol.DescribeLastAckFailure()));
        }
    }
}
