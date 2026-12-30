using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System;
using System.IO.Ports;
using System.Threading;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

public sealed class WaterDeviceProtocol : IDisposable
{
    public const byte AckOk = 0xAA;

    private readonly ISerialLink port;
    private readonly Action<int>? transferObserver;
    internal CancellationToken TransferCancellation { get; init; }
    internal GbaRomTiming RomTiming { get; } = new();
    private ICartridgeBusTransport? active;
    internal ICartridgeBusTransport Bus => active ??= NewChis();
    private ChisCartTransport NewChis(ProgrammerModule? programmer = null) =>
        new(port, transferObserver, TransferCancellation, BeforeRomWrite, programmer);
    public byte? LastAckByte => Bus.LastAckByte;
    public bool LastAckTimedOut => Bus.LastAckTimedOut;
    internal GbLinkGbcTransport? GbLinkGbc => (Bus as GbLinkBusTransport)?.Gbc;
    internal GbLinkCartTransport? GbLinkGba => (Bus as GbLinkBusTransport)?.Gba;
    internal bool GbLinkBooted { get; private set; }
    // 保留旧调用方以 null 判断原生 Chis 路径的约定。
    internal ProgrammerModule? IdentifiedProgrammer => Bus.Programmer is { Protocol: not ProgrammerProtocol.Chis } module ? module : null;
    internal LkCartTransport? OfficialSaveTransport => Bus as LkCartTransport;
    internal ProgrammerRuntimeInfo RuntimeInfo => active is LkCartTransport lk ? lk.RuntimeInfo : default;
    internal int FirmwareVersion => Bus.FirmwareVersion;
    internal LkCartTransport CameraTransport =>
        Bus is LkCartTransport { SupportsCameraLiveView: true } lk
            ? lk : throw new NotSupportedException(CameraText.Get("requires"));
    internal void ToggleClock(uint pulses, byte frequencyMhz) => Bus.ToggleClock(pulses, frequencyMhz);
    internal byte[] ReadCameraRamNoCsPulse(uint address, int length) =>
        CameraTransport.ReadCameraRamNoCsPulse(address, length);
    internal void WriteCameraRamNoCsPulse(uint address, byte[] data) =>
        CameraTransport.WriteCameraRamNoCsPulse(address, data);
    public string PortName => port.PortName;
    internal LegacySramRestore? BankSaveRestore { get; set; }
    internal CartridgePowerPolicy? PowerPolicy { get; private set; }
    internal Action<string>? PowerLog { get; private set; }
    internal Action<int>? DelayAction { get; set; }
    internal bool HasWriteActivity { get; private set; }
    private bool bootSettled;

    internal void ConfigurePowerPolicy(CartridgePowerPolicy? policy, Action<string>? log = null)
    {
        PowerPolicy = policy;
        PowerLog = log;
    }

    internal void MarkWriteActivity() => HasWriteActivity = true;

    internal void NotifyCartPowerApplied()
    {
        bootSettled = false;
        ApplyBootSettleIfNeeded();
    }

    internal void ApplyBootSettleIfNeeded()
    {
        if (bootSettled || PowerPolicy is not { Mode: CartridgePowerMode.DelayedPowerOff, BootSettleMs: > 0 } policy)
            return;
        bootSettled = true;
        int ms = policy.BootSettleMs.Value;
        PowerLog?.Invoke(ClientText.Tf("client", "power_boot_settle", "Power policy: waiting {0}ms for cartridge boot settle.", ms));
        WaitPowerDelay(ms, allowCancel: true);
    }

    private void HoldPowerBeforeCloseIfNeeded()
    {
        if (!HasWriteActivity || PowerPolicy is not { Mode: CartridgePowerMode.DelayedPowerOff, SaveCommitHoldMs: > 0 } policy)
            return;
        int ms = policy.SaveCommitHoldMs.Value;
        PowerLog?.Invoke(ClientText.Tf("client", "power_commit_hold", "Power policy: write completed, holding power for {0}ms to allow commit.", ms));
        WaitPowerDelay(ms, allowCancel: false);
    }

    private void WaitPowerDelay(int milliseconds, bool allowCancel)
    {
        if (milliseconds <= 0) return;
        if (DelayAction is { } custom)
        {
            custom(milliseconds);
            return;
        }
        if (allowCancel && TransferCancellation.CanBeCanceled)
        {
            if (TransferCancellation.WaitHandle.WaitOne(milliseconds))
                throw new OperationCanceledException(TransferCancellation);
            return;
        }
        Thread.Sleep(milliseconds);
    }

    internal bool SelectLegacyRomBucket(int bucket, int timeout) =>
        bucket >= 0 && (BankSaveRestore?.Select(this, bucket, timeout) ?? WriteLegacyRomBucket(bucket, timeout));

    internal bool WriteLegacyRomBucket(int bucket, int timeout) => Bus.WriteLegacyRomBucket(bucket, timeout);

    internal WaterDeviceProtocol(ICartridgeBusTransport bus)
    {
        port = new NullSerialLink("TEST");
        active = bus;
    }

    public WaterDeviceProtocol(string portName, Action<int>? transferObserver = null)
    {
        this.transferObserver = transferObserver;
        port = Ch347DeviceDiscovery.IsCh347Port(portName)
            ? new NullSerialLink(portName)
            : SerialLinkFactory.Create(portName);
        port.BaudRate = 9600;
    }

    public void Open(bool carbonateFlashGbxCompatibility = false, bool initializeCartPower = false,
        bool useOriginalBeggarBufferHandling = false) =>
        OpenChis(null, carbonateFlashGbxCompatibility, initializeCartPower, useOriginalBeggarBufferHandling);

    internal void OpenChis(ProgrammerModule? programmer, bool carbonateFlashGbxCompatibility = false,
        bool initializeCartPower = false, bool useOriginalBeggarBufferHandling = false)
    {
        var connection = NewChis(programmer);
        connection.Open(carbonateFlashGbxCompatibility, initializeCartPower, useOriginalBeggarBufferHandling);
        active = connection;
    }

    public void Dispose()
    {
        var restore = BankSaveRestore;
        BankSaveRestore = null;
        LegacySramRestoreException? failure = null;
        try
        {
            using (active?.BeginCleanupScope())
                restore?.Finish(this);
        }
        catch (LegacySramRestoreException ex) { failure = ex; throw; }
        finally
        {
            try
            {
                try { HoldPowerBeforeCloseIfNeeded(); }
                finally
                {
                    try { active?.Close(); }
                    finally { port.Dispose(); }
                }
            }
            // 拔线时不能用串口关闭错误覆盖原值和未还原提示。
            catch (Exception close) when (failure is not null && close is IOException or InvalidOperationException or UnauthorizedAccessException)
            { throw new LegacySramRestoreException(failure.Message, new AggregateException(failure, close)); }
        }
    }

    public void OpenGbFlash() => OpenLk(new GbFlashProfile());
    internal void OpenGameBub() => OpenLk(new GameBubProfile());
    internal void OpenJoeyJr() => OpenLk(new JoeyJrProfile());

    internal void OpenLk(LkBoardProfile profile)
    {
        var connection = new LkCartTransport(port, transferObserver, profile);
        try { connection.Open(); }
        catch
        {
            // Joey Jr 可能已进入 LK 模式，仍需按原协议退出。
            connection.Close();
            throw;
        }
        active = connection;
    }

    internal void BootGbLinkGbc() => new GbLinkBusTransport(port, transferObserver).BootGbc();

    internal void OpenGbLinkGbc(int capacity)
    {
        var connection = new GbLinkBusTransport(port, transferObserver);
        connection.OpenGbc(capacity);
        active = connection;
    }

    internal void OpenGbLink(bool allowMultiboot)
    {
        var connection = new GbLinkBusTransport(port, transferObserver);
        GbLinkBooted = connection.OpenGba(allowMultiboot);
        active = connection;
    }

    internal void OpenChisBreadBacon(ProgrammerModule programmer, bool initializeCartPower)
    {
        if (!Ch347DeviceDiscovery.IsCh347Port(PortName))
            throw new NotSupportedException(ClientText.T("client", "bacon_requires_ch347_port",
                "Bacon programmers require a CH347 USB SPI device port, not a standard serial port."));
        var spi = Ch347DeviceDiscovery.Open(PortName);
        ChisBreadBaconTransport? transport = null;
        try
        {
            BaconFirmwareProbe.EnsureExpectedFirmware(spi, programmer);
            transport = new ChisBreadBaconTransport(spi, transferObserver, TransferCancellation, BeforeRomWrite, programmer);
            transport.Open(initializeCartPower);
        }
        catch
        {
            if (transport is not null)
            {
                try { transport.Close(); } catch { }
            }
            else
            {
                try { spi.Dispose(); } catch { }
            }
            throw;
        }
        active = transport;
    }

    internal void OpenBeggarBacon(ProgrammerModule programmer, bool initializeCartPower)
    {
        if (!Ch347DeviceDiscovery.IsCh347Port(PortName))
            throw new NotSupportedException(ClientText.T("client", "bacon_requires_ch347_port",
                "Bacon programmers require a CH347 USB SPI device port, not a standard serial port."));
        var spi = Ch347DeviceDiscovery.Open(PortName);
        BeggarBaconTransport? transport = null;
        try
        {
            BaconFirmwareProbe.EnsureExpectedFirmware(spi, programmer);
            transport = new BeggarBaconTransport(spi, transferObserver, TransferCancellation, BeforeRomWrite, programmer,
                onCartPowerApplied: NotifyCartPowerApplied);
            transport.Open(initializeCartPower);
        }
        catch
        {
            if (transport is not null)
            {
                try { transport.Close(); } catch { }
            }
            else
            {
                try { spi.Dispose(); } catch { }
            }
            throw;
        }
        active = transport;
    }

    private sealed class NullSerialLink(string portName) : ISerialLink
    {
        private NotSupportedException NotSerial() =>
            new(ClientText.T("client", "ch347_serial_protocol_unsupported",
                "CH347 USB SPI ports only support Bacon programmers and cannot use serial protocols."));

        public string PortName { get; } = portName;
        public int BaudRate { get; set; }
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }
        public bool DtrEnable { get; set; }
        public bool RtsEnable { get; set; }
        public bool IsOpen => false;
        public int BytesToRead => 0;
        public Stream BaseStream => throw NotSerial();
        public void Open() => throw NotSerial();
        public void Close() { }
        public int Read(byte[] buffer, int offset, int count) => throw NotSerial();
        public int ReadByte() => throw NotSerial();
        public string ReadTo(string value) => throw NotSerial();
        public void Write(byte[] buffer, int offset, int count) => throw NotSerial();
        public void DiscardInBuffer() { }
        public void DiscardOutBuffer() { }
        public void Dispose() { }
    }

    internal bool TryOpenCarbonateCameraLk(ProgrammerModule carbonate) => TryOpenCarbonateLk(carbonate);

    internal bool TryOpenCarbonateLk(ProgrammerModule carbonate)
    {
        if (carbonate is not CarbonateProgrammer) return false;
        int timeout = port.ReadTimeout;
        try
        {
            OpenLk(new CarbonateLkProfile(carbonate));
            return true;
        }
        catch (Exception ex) when (port.IsOpen && ex is TimeoutException or IOException)
        {
            // 纯原生固件把单字节 A1 当作未完成的帧。重开串口后由 Chis 重置控制线。
            active = null;
            port.Close();
            port.ReadTimeout = timeout;
            return false;
        }
    }

    internal bool TryOpenGbFlash()
    {
        try
        {
            OpenGbFlash();
            return true;
        }
        catch (Exception ex) when (port.IsOpen && ex is TimeoutException or IOException)
        {
            port.Close();
            active = null;
            return false;
        }
    }

    internal ProgrammerModule IdentifyGbXCart(out ProgrammerRuntimeInfo runtime)
    {
        var connection = ReadGbXCartIdentity(expected: null);
        var firmware = connection.Firmware;
        runtime = new(firmware.LkVersion, firmware.CanControlPower, firmware.Board);
        return connection.Programmer;
    }

    internal ProgrammerModule OpenGbXCart(GbXCartProgrammer expected)
    {
        var connection = ReadGbXCartIdentity(expected);
        var identified = connection.Programmer;
        identified.ConfigurePort(port, connection.Firmware);
        port.ReadTimeout = 5000;
        active = new LkCartTransport(port, transferObserver, identified.Profile(connection.Firmware, port.BaudRate));
        return identified;
    }

    private GbXCartConnection ReadGbXCartIdentity(GbXCartProgrammer? expected)
    {
        var connection = GbXCartHandshake.TryOpen(port, GbXCartHandshake.BaseBaudRate);
        if (connection is null && expected?.SupportsFastBaud != false)
            connection = GbXCartHandshake.TryOpen(port, GbXCartHandshake.FastBaudRate);
        if (connection is null)
            throw new IOException(ClientText.T("client", "gbxcart_identity_failed", "This port did not return a GBxCart RW v1.3 or v1.4 LK identity."));

        var identified = connection.Programmer;
        if (expected is not null && expected != identified)
            throw new IOException(ClientText.T("client", "gbxcart_board_changed", "The GBxCart RW hardware revision changed. Refresh the port list and reconnect."));
        identified.ValidateFirmware(connection.Firmware);
        return connection;
    }

    public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite) =>
        Bus.TryReadLegacyNorId(out id, timeoutMs);

    public bool TryReadLocalMagicId(out byte[] payload)
    {
        byte[] ignored = new byte[1];
        payload = new byte[8];
        foreach (uint address in new uint[] { 0xFFF0, 0xFFE0, 0xFFD0 })
        {
            if (!TryReadRam(address, ignored)) return false;
        }
        return TryReadRam(0xFFF0, payload);
    }

    public static string? GetStandardWaterLinkId(ReadOnlySpan<byte> identifier) => identifier switch
    {
        [0x43, 0x48, 0x57, 0x31, 1, 3, 63, 8] => "CHW1",
        [0x43, 0x48, 0x57, 0x32, 1, 3, 63, 8] => "CHW2",
        _ => null
    };

    public static bool IsChwqIdentifier(ReadOnlySpan<byte> identifier) =>
        identifier.SequenceEqual(new byte[] { 0x43, 0x48, 0x57, 0x51, 1, 3, 159, 8 });

    public bool TryReadExtendedId(out byte[] payload)
    {
        if (!Bus.SupportsWaterLinkCommands) { payload = []; return false; }
        payload = new byte[32];
        return Bus.SendVendorCommand(ChisCommand.ExtendedId, Timeout.Infinite, response: payload);
    }

    public bool TryReadSysInfo(out WaterSysInfo info, int timeoutMs = Timeout.Infinite)
    {
        byte[] payload = new byte[32];
        if (!Bus.SendVendorCommand(ChisCommand.SystemInfo, timeoutMs, response: payload))
        {
            info = default;
            return false;
        }

        info = new WaterSysInfo(
            BitConverter.ToUInt32(payload, 0),
            BitConverter.ToUInt32(payload, 4),
            BitConverter.ToUInt32(payload, 8),
            BitConverter.ToUInt32(payload, 12),
            BitConverter.ToUInt32(payload, 16),
            BitConverter.ToUInt32(payload, 20),
            BitConverter.ToUInt32(payload, 24),
            payload[28],
            payload[29] != 0,
            payload[30],
            payload[31]);
        return true;
    }

    public bool TryReadSaveSlotSummary(out byte[] payload, int timeoutMs = Timeout.Infinite)
    {
        payload = new byte[4 + 1 + WaterSaveSlotSummaryInfo.SlotCount];
        return Bus.SendVendorCommand(ChisCommand.SlotSummary, timeoutMs, response: payload);
    }

    public bool TryReadSaveSlotSummaryFiltered(IReadOnlyCollection<byte> gameSlots, out byte[] payload, int timeoutMs = Timeout.Infinite)
    {
        byte[] slots = gameSlots
            .Where(slot => slot < WaterSaveSlotSummaryInfo.SlotCount)
            .Take(WaterSaveSlotSummaryInfo.SlotCount)
            .ToArray();
        payload = new byte[4 + 1 + (slots.Length * 2)];
        return Bus.SendVendorCommand(ChisCommand.FilteredSummary, timeoutMs, data: slots, response: payload);
    }

    public bool TryReadSaveSlotWindow(byte gameSlot, uint slotOffset, byte[] buffer, int timeoutMs = Timeout.Infinite) =>
        Bus.SendVendorCommand(ChisCommand.SlotWindow, timeoutMs, slotOffset, [gameSlot], buffer);

    public bool TryReadSpiFlash(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) =>
        Bus.SendVendorCommand(ChisCommand.ReadSpi, timeoutMs, byteAddress, response: buffer);

    public void SetCartPower(byte mode) => Bus.SendVendorCommand(ChisCommand.Power, Timeout.Infinite, mode);
    public void SetCartPhiDiv(byte divider) => Bus.SendVendorCommand(ChisCommand.PhiDiv, Timeout.Infinite, divider);

    public bool TryReadSpiFlashRange(uint byteAddress, byte[] buffer, int chunkSize = 4096, int timeoutMsPerChunk = Timeout.Infinite)
    {
        if (buffer.Length == 0)
            return true;

        chunkSize = Math.Clamp(chunkSize, 1, ushort.MaxValue);

        for (int offset = 0; offset < buffer.Length; offset += chunkSize)
        {
            int readLength = Math.Min(chunkSize, buffer.Length - offset);
            byte[] chunk = new byte[readLength];

            if (!TryReadSpiFlash(byteAddress + (uint)offset, chunk, timeoutMsPerChunk))
                return false;

            Buffer.BlockCopy(chunk, 0, buffer, offset, readLength);
        }

        return true;
    }

    public bool TryEraseSpiFlashBlock(uint byteAddress, int timeoutMs = Timeout.Infinite)
    {
        MarkWriteActivity();
        return Bus.SendVendorCommand(ChisCommand.EraseSpi, timeoutMs, byteAddress);
    }

    public bool TryWriteSpiFlash(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        MarkWriteActivity();
        return Bus.SendVendorCommand(ChisCommand.WriteSpi, timeoutMs, byteAddress, bytes);
    }

    private void BeforeRomWrite(uint wordAddress)
    {
        if (wordAddress == 0x800000) BankSaveRestore?.BeforeChangingSavePage();
        else BankSaveRestore?.RequirePowerConfirmation(changingBucket: false);
    }

    public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        BeforeRomWrite(wordAddress);
        return Bus.TryWriteRom(wordAddress, bytes, timeoutMs);
    }

    internal bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs) =>
        Bus.TryWriteGbaNorCommands(commands, timeoutMs);

    public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        TransferCancellation.ThrowIfCancellationRequested();
        return Bus.TryReadRom(byteAddress, buffer, timeoutMs);
    }

    public bool TryReadRomRange(uint byteAddress, byte[] buffer, int chunkSize = 4096, int timeoutMsPerChunk = Timeout.Infinite,
        Action<int>? onRead = null) =>
        RomRangeReader.TryReadLinear(byteAddress, buffer, chunkSize, timeoutMsPerChunk, TryReadRom, onRead);

    public bool TryEraseLegacyRomChip(int timeoutMs = Timeout.Infinite)
    {
        MarkWriteActivity();
        BankSaveRestore?.RequirePowerConfirmation(changingBucket: false);
        return Bus.TryEraseLegacyRomChip(timeoutMs);
    }

    /// <summary>
    /// 0xAD —— 请求固件在单个片选周期内完成一整条 NOR 擦除命令序列。
    /// payload 由 (uint16 字偏移, uint16 数据) 对组成，按顺序写入同一个 CS 周期。
    ///
    /// 存在的意义：旧路径由上位机逐字下发每条命令，每条都是一次独立的
    /// USB 往返 + 独立 CS 周期，是 USB 直插擦除电流偏高的主因之一。
    ///
    /// 命令码选择：0xF7 已被 CMD_RAM_WRITE 占用（盖中盖分桶切换在用），
    /// 不能复用；0xAD 在固件 cmd_code_t 与上位机协议里均未被占用。
    /// </summary>
    public bool TryWriteEraseSequence(uint wordAddress, byte[] payload, int timeoutMs = Timeout.Infinite)
    {
        MarkWriteActivity();
        return Bus.SendVendorCommand(ChisCommand.EraseSequence, timeoutMs, wordAddress, payload);
    }

    [Obsolete("Firmware-side 0xF3 erase is unsafe. Use the host-controlled per-sector passthrough erase sequence.", error: true)]
    public bool TryEraseRomSector(uint byteAddress, int timeoutMs = Timeout.Infinite)
    {
        throw new NotSupportedException(
            "Firmware-side 0xF3 sector erase is disabled. Use the host-controlled per-sector passthrough erase sequence.");
    }

    public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite)
    {
        MarkWriteActivity();
        BankSaveRestore?.RequirePowerConfirmation(changingBucket: false);
        return Bus.TryProgramRom(byteAddress, bytes, bufferWriteBytes, timeoutMs);
    }

    public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        // 单字节写入常用于 Flash 存档切 bank / 发命令；多字节数据写入才自动标记固化等待。
        if (bytes.Length > 1) MarkWriteActivity();
        if (byteAddress <= 3 && (long)byteAddress + bytes.Length > 2)
            BankSaveRestore?.BeforeChangingSavePage();
        return WriteRamCommand(byteAddress, bytes, timeoutMs);
    }

    internal bool WriteRamCommand(uint byteAddress, byte[] bytes, int timeoutMs) =>
        Bus.TryWriteRam(byteAddress, bytes, timeoutMs);

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) =>
        Bus.TryReadRam(byteAddress, buffer, timeoutMs);

    public bool TryProgramFlashSave(uint byteAddress, byte[] data)
    {
        MarkWriteActivity();
        return Bus.TryProgramFlashSave(byteAddress, data);
    }

    internal void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination) =>
        Bus.ReadGbaEeprom(is64K, startBlock, destination);

    internal void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data)
    {
        MarkWriteActivity();
        Bus.WriteGbaEeprom(is64K, startBlock, data);
    }

    internal void ReadGbcMbc7Eeprom(uint address, byte[] destination) =>
        Bus.ReadGbcMbc7Eeprom(address, destination);

    internal void WriteGbcMbc7Eeprom(uint address, byte[] data)
    {
        MarkWriteActivity();
        Bus.WriteGbcMbc7Eeprom(address, data);
    }

    public bool TryWriteFramSave(uint byteAddress, byte[] data)
    {
        MarkWriteActivity();
        if (Bus.FramUsesRam && byteAddress <= 3 && (long)byteAddress + data.Length > 2)
            BankSaveRestore?.BeforeChangingSavePage();
        return Bus.TryWriteFramSave(byteAddress, data);
    }

    public bool TryReadFramSave(uint byteAddress, byte[] buffer) =>
        Bus.TryReadFramSave(byteAddress, buffer);

    public bool TryReadRamRange(uint byteAddress, byte[] buffer, int chunkSize = 4096, int timeoutMsPerChunk = Timeout.Infinite,
        CancellationToken cancellationToken = default, Action<int>? onRead = null)
    {
        if (buffer.Length == 0)
            return true;

        chunkSize = Math.Clamp(chunkSize, 1, ushort.MaxValue);

        for (int offset = 0; offset < buffer.Length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int readLength = Math.Min(chunkSize, buffer.Length - offset);
            byte[] chunk = new byte[readLength];

            if (!TryReadRam(byteAddress + (uint)offset, chunk, timeoutMsPerChunk))
                return false;

            Buffer.BlockCopy(chunk, 0, buffer, offset, readLength);
            onRead?.Invoke(readLength);
        }

        return true;
    }

    public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite) =>
        Bus.TryWriteGbc(byteAddress, bytes, timeoutMs);

    public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) =>
        Bus.TryReadGbc(byteAddress, buffer, timeoutMs);

    internal int GbcProgramLimit { get; set; } = ushort.MaxValue;

    public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite)
    {
        MarkWriteActivity();
        bufferWriteBytes = (ushort)Math.Min((int)bufferWriteBytes, GbcProgramLimit);
        return Bus.TryProgramGbcRom(byteAddress, bytes, bufferWriteBytes, timeoutMs);
    }

    internal bool SupportsFlashGbxProtocol => Bus.SupportsFlashGbxProtocol;
    internal bool SupportsFlashGbxAudioWritePin => Bus.SupportsFlashGbxAudioWritePin;
    internal int FlashGbxMaxReadChunkBytes => Bus.FlashGbxMaxReadChunkBytes;

    internal void ConfigureFlashGbxBus(bool isDmg, double voltageVolts, string writePin) =>
        Bus.ConfigureFlashGbxBus(isDmg, voltageVolts, writePin);

    internal void WriteFlashGbxBusCommands(bool isDmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel) =>
        Bus.WriteFlashGbxBusCommands(isDmg, commands, useFlashChannel);

    internal bool TryProgramFlashGbxChunk(bool isDmg, FlashGbxConfig config, uint startAddress, byte[] data, int bufferSize, bool useBufferWrite, CancellationToken cancellationToken)
    {
        MarkWriteActivity();
        return Bus.TryProgramFlashGbxChunk(isDmg, config, startAddress, data, bufferSize, useBufferWrite, cancellationToken);
    }

    internal void PowerCycleFlashGbxCart(bool isDmg, double voltageVolts) =>
        Bus.PowerCycleFlashGbxCart(isDmg, voltageVolts);

    public string DescribeLastAckFailure() => Bus.DescribeLastAckFailure();
}
