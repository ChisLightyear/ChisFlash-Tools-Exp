using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System;
using System.Diagnostics;
using System.IO.Ports;
using System.Threading;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

public sealed class WaterDeviceProtocol : IDisposable
{
    public const byte AckOk = 0xAA;

    private readonly SerialPort port;
    private readonly Action<int>? transferObserver;
    internal CancellationToken TransferCancellation { get; init; }
    internal GbaRomTiming RomTiming { get; } = new();
    public byte? LastAckByte { get; private set; }
    public bool LastAckTimedOut { get; private set; }
    private bool lastReadTimedOut;
    private bool carbonateFlashGbxCompatibility;
    private bool useOriginalBeggarBufferHandling;
    private LkCartTransport? lkTransport;
    private GbLinkCartTransport? gbLink;
    private GbLinkGbcTransport? gbLinkGbc;
    internal GbLinkGbcTransport? GbLinkGbc => gbLinkGbc;
    internal GbLinkCartTransport? GbLinkGba => gbLink;
    internal bool GbLinkBooted { get; private set; }
    internal ProgrammerModule? IdentifiedProgrammer { get; private set; }
    private LkCartTransport? GbxTransport => IdentifiedProgrammer?.Protocol == ProgrammerProtocol.Gbx ? lkTransport : null;
    public string PortName => port.PortName;
    internal LegacySramRestore? BankSaveRestore { get; set; }

    internal bool SelectLegacyRomBucket(int bucket, int timeout) =>
        bucket >= 0 && (BankSaveRestore?.Select(this, bucket, timeout) ?? WriteLegacyRomBucket(bucket, timeout));

    internal bool WriteLegacyRomBucket(int bucket, int timeout)
    {
        if (gbLink is not null) return gbLink.SelectBucket(bucket);
        return WriteRamCommand(2, [(byte)(((bucket / 8) & 0x0f) << 4)], timeout) &&
            WriteRamCommand(3, [(byte)(0x40 | ((bucket % 8) << 3))], timeout);
    }

    public WaterDeviceProtocol(string portName, Action<int>? transferObserver = null)
    {
        this.transferObserver = transferObserver;
        port = new SerialPort
        {
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One,
            PortName = portName,
        };
    }

    public void Open(bool carbonateFlashGbxCompatibility = false, bool initializeCartPower = false,
        bool useOriginalBeggarBufferHandling = false)
    {
        this.carbonateFlashGbxCompatibility = carbonateFlashGbxCompatibility;
        this.useOriginalBeggarBufferHandling = useOriginalBeggarBufferHandling;
        if (TransferCancellation.CanBeCanceled)
        {
            port.ReadTimeout = 3000;
            port.WriteTimeout = 3000;
        }
        port.Open();
        port.RtsEnable = true;
        port.DtrEnable = true;
        port.RtsEnable = false;
        port.DtrEnable = false;
        DiscardInputSafely();
        if (carbonateFlashGbxCompatibility && initializeCartPower)
        {
            // 退出FlashGBX会话后恢复3.3V，避免沿用其关电或5V状态。
            // 该固件切换电源保留200ms隔离窗口，期间不再翻转控制线。
            SetCartPower(1);
        }
    }

    public void Dispose()
    {
        var restore = BankSaveRestore;
        BankSaveRestore = null;
        LegacySramRestoreException? failure = null;
        try { restore?.Finish(this); }
        catch (LegacySramRestoreException ex) { failure = ex; throw; }
        finally
        {
            try
            {
                try { CloseTransport(); }
                finally { port.Dispose(); }
            }
            // 拔线时不能用串口关闭错误覆盖原值和未还原提示。
            catch (Exception close) when (failure is not null && close is IOException or InvalidOperationException or UnauthorizedAccessException)
            { throw new LegacySramRestoreException(failure.Message, new AggregateException(failure, close)); }
        }
    }

    private void CloseTransport()
    {
        lkTransport?.CloseJoeyJr();
        if (gbLinkGbc is not { } agent) return;
        gbLinkGbc = null;
        // 与 Cart Doctor 一致，返回菜单失败时保留原操作的结果。
        try { agent.Disconnect(); }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) { }
    }

    public void OpenGbFlash()
    {
        var connection = new LkCartTransport(port, transferObserver);
        connection.OpenGbFlash();
        lkTransport = connection;
        IdentifiedProgrammer = ProgrammerModules.GbFlash;
    }

    private GbLinkSession OpenGbLinkPort(int readTimeout)
    {
        port.BaudRate = 115200;
        port.ReadTimeout = readTimeout;
        port.WriteTimeout = 3000;
        port.DtrEnable = true;
        port.Open();
        return new GbLinkSession(port.BaseStream);
    }

    internal void BootGbLinkGbc() => OpenGbLinkPort(3000).BootGbc();

    internal void OpenGbLinkGbc(int capacity)
    {
        var agent = new GbLinkGbcTransport(OpenGbLinkPort(5000), transferObserver) { UseMbcx = capacity == 0x2000000 };
        agent.Connect();
        gbLinkGbc = agent;
        IdentifiedProgrammer = ProgrammerModules.GbLink;
    }

    internal void OpenGbLink(bool allowMultiboot)
    {
        var session = OpenGbLinkPort(3000);
        GbLinkBooted = session.Configure(allowMultiboot);
        gbLink = new GbLinkCartTransport(session, transferObserver);
        IdentifiedProgrammer = ProgrammerModules.GbLink;
    }

    internal void OpenJoeyJr()
    {
        lkTransport = new LkCartTransport(port, transferObserver, joeyJr: true);
        lkTransport.OpenJoeyJr();
        IdentifiedProgrammer = ProgrammerModules.JoeyJr;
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
            return false;
        }
    }

    internal ProgrammerModule IdentifyGbXCart() => ReadGbXCartIdentity(expected: null).Programmer;

    internal ProgrammerModule OpenGbXCart(GbXCartProgrammer expected)
    {
        var connection = ReadGbXCartIdentity(expected);
        var identified = connection.Programmer;
        identified.ConfigurePort(port, connection.Firmware);
        port.ReadTimeout = 5000;
        lkTransport = new LkCartTransport(port, transferObserver, connection);
        IdentifiedProgrammer = identified;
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

    public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite)
    {
        if (gbLink is not null) { id = gbLink.ReadNorId(); return true; }
        if (GbxTransport is { } transport)
        {
            id = new byte[8];
            transport.WriteGbaNorCommands([(0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x90)]);
            try
            {
                byte[] words = new byte[4];
                transport.Read(false, false, 0, words);
                words.CopyTo(id, 0);
                transport.Read(false, false, 0x1C, words);
                words.CopyTo(id, 4);
                return true;
            }
            finally { transport.WriteGbaNorCommands([(0u, 0xF0)]); }
        }
        SendPackage([0xF0]);
        id = new byte[8];
        return TryReadPayload(id, timeoutMs);
    }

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
        if (GbxTransport is not null || gbLink is not null) { payload = []; return false; }
        SendPackage([0xA4]);
        payload = new byte[32];
        return TryReadPayload(payload, Timeout.Infinite);
    }

    public bool TryReadSysInfo(out WaterSysInfo info, int timeoutMs = Timeout.Infinite)
    {
        SendPackage([0xA2]);
        byte[] payload = new byte[32];
        if (!TryReadPayload(payload, timeoutMs))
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
        SendPackage([0xA5]);
        payload = new byte[4 + 1 + WaterSaveSlotSummaryInfo.SlotCount];
        return TryReadPayload(payload, timeoutMs);
    }

    public bool TryReadSaveSlotSummaryFiltered(IReadOnlyCollection<byte> gameSlots, out byte[] payload, int timeoutMs = Timeout.Infinite)
    {
        byte[] slots = gameSlots
            .Where(slot => slot < WaterSaveSlotSummaryInfo.SlotCount)
            .Take(WaterSaveSlotSummaryInfo.SlotCount)
            .ToArray();
        byte[] pack = new byte[1 + 1 + slots.Length];
        pack[0] = 0xA6;
        pack[1] = (byte)slots.Length;
        Array.Copy(slots, 0, pack, 2, slots.Length);

        SendPackage(pack);
        payload = new byte[4 + 1 + (slots.Length * 2)];
        return TryReadPayload(payload, timeoutMs);
    }

    public bool TryReadSaveSlotWindow(byte gameSlot, uint slotOffset, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 1 + 4 + 2];
        pack[0] = 0xA7;
        pack[1] = gameSlot;
        Array.Copy(BitConverter.GetBytes(slotOffset), 0, pack, 2, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 6, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    public bool TryReadSpiFlash(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + 2];
        pack[0] = 0xA8;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 5, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    public void SetCartPower(byte mode)
    {
        SendPackage([0xA0, mode]);
        if (carbonateFlashGbxCompatibility)
        {
            Thread.Sleep(250);
            DiscardInputSafely();
        }
        else PulseControlSignals(tailDelayMs: 10);
    }

    public void SetCartPhiDiv(byte divider)
    {
        SendPackage([0xA1, (byte)(divider & 0x7F)]);
        PulseControlSignals(tailDelayMs: 0);
    }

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
        byte[] pack = new byte[1 + 4];
        pack[0] = 0xA9;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryWriteSpiFlash(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + bytes.Length];
        pack[0] = 0xAA;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(bytes, 0, pack, 5, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        if (wordAddress == 0x800000) BankSaveRestore?.BeforeChangingSavePage();
        else BankSaveRestore?.RequirePowerConfirmation(changingBucket: false);
        if (gbLink is not null) { gbLink.WriteRom(wordAddress, bytes); return true; }
        if (GbxTransport is { } transport) { transport.WriteBus(false, wordAddress << 1, bytes); return true; }
        byte[] pack = new byte[1 + 4 + bytes.Length];
        pack[0] = 0xF5;
        Array.Copy(BitConverter.GetBytes(wordAddress), 0, pack, 1, 4);
        Array.Copy(bytes, 0, pack, 5, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    internal bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs)
    {
        if (gbLink is not null) { gbLink.WriteNorCommands(commands); return true; }
        if (GbxTransport is { } transport)
        {
            transport.WriteGbaNorCommands(commands);
            return true;
        }

        foreach (var (wordAddress, value) in commands)
            if (!TryWriteRom(wordAddress, BitConverter.GetBytes(value), timeoutMs)) return false;
        return true;
    }

    public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        TransferCancellation.ThrowIfCancellationRequested();
        if (gbLink is not null) { gbLink.Read(false, byteAddress, buffer); return true; }
        if (GbxTransport is { } transport) { transport.Read(false, false, byteAddress, buffer); return true; }
        byte[] pack = new byte[1 + 4 + 2];
        pack[0] = 0xF6;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 5, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    public bool TryReadRomRange(uint byteAddress, byte[] buffer, int chunkSize = 4096, int timeoutMsPerChunk = Timeout.Infinite,
        Action<int>? onRead = null)
    {
        if (buffer.Length == 0)
            return true;

        chunkSize = Math.Clamp(chunkSize, 1, ushort.MaxValue);

        for (int offset = 0; offset < buffer.Length; offset += chunkSize)
        {
            int readLength = Math.Min(chunkSize, buffer.Length - offset);
            byte[] chunk = new byte[readLength];

            if (!TryReadRom(byteAddress + (uint)offset, chunk, timeoutMsPerChunk))
                return false;

            Buffer.BlockCopy(chunk, 0, buffer, offset, readLength);
            onRead?.Invoke(readLength);
        }

        return true;
    }

    public bool TryEraseLegacyRomChip(int timeoutMs = Timeout.Infinite)
    {
        BankSaveRestore?.RequirePowerConfirmation(changingBucket: false);
        if (GbxTransport is not null || gbLink is not null)
        {
            return TryWriteGbaNorCommands([
                (0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x80),
                (0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x10),
            ], timeoutMs);
        }
        SendPackage([0xF1]);
        return TryReadAck(timeoutMs);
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
        byte[] pack = new byte[1 + 4 + payload.Length];
        pack[0] = 0xAD;
        Array.Copy(BitConverter.GetBytes(wordAddress), 0, pack, 1, 4);
        Array.Copy(payload, 0, pack, 5, payload.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    [Obsolete("Firmware-side 0xF3 erase is unsafe. Use the host-controlled per-sector passthrough erase sequence.", error: true)]
    public bool TryEraseRomSector(uint byteAddress, int timeoutMs = Timeout.Infinite)
    {
        throw new NotSupportedException(
            "Firmware-side 0xF3 sector erase is disabled. Use the host-controlled per-sector passthrough erase sequence.");
    }

    public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite)
    {
        BankSaveRestore?.RequirePowerConfirmation(changingBucket: false);
        if (gbLink is not null) { gbLink.ProgramRom(byteAddress, bytes, bufferWriteBytes); return true; }
        if (GbxTransport is { } transport) { transport.ProgramRom(false, byteAddress, bytes, bufferWriteBytes); return true; }
        byte[] pack = new byte[1 + 4 + 2 + bytes.Length];
        pack[0] = 0xF4;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes(bufferWriteBytes), 0, pack, 5, 2);
        Array.Copy(bytes, 0, pack, 7, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        if (byteAddress <= 3 && (long)byteAddress + bytes.Length > 2)
            BankSaveRestore?.BeforeChangingSavePage();
        return WriteRamCommand(byteAddress, bytes, timeoutMs);
    }

    internal bool WriteRamCommand(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        if (gbLink is not null) { gbLink.WriteRam(byteAddress, bytes); return true; }
        if (GbxTransport is { } transport) { transport.WriteRam(false, byteAddress, bytes); return true; }
        byte[] pack = new byte[1 + 4 + bytes.Length];
        pack[0] = 0xF7;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(bytes, 0, pack, 5, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        if (gbLink is not null) { gbLink.Read(true, byteAddress, buffer); return true; }
        if (GbxTransport is { } transport) { transport.Read(false, true, byteAddress, buffer); return true; }
        byte[] pack = new byte[1 + 4 + 2];
        pack[0] = 0xF8;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 5, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    public bool TryProgramFlashSave(uint byteAddress, byte[] data)
    {
        if (GbxTransport is { } transport) { transport.WriteRam(false, byteAddress, data, flashSave: true); return true; }
        byte[] packet = new byte[5 + data.Length];
        packet[0] = 0xF9;
        BitConverter.GetBytes(byteAddress).CopyTo(packet, 1);
        data.CopyTo(packet, 5);
        SendPackage(packet);
        return TryReadAck(Timeout.Infinite);
    }

    public bool TryWriteFramSave(uint byteAddress, byte[] data)
    {
        if (GbxTransport is not null || gbLink is not null) return TryWriteRam(byteAddress, data);
        byte[] packet = new byte[6 + data.Length];
        packet[0] = 0xE7;
        BitConverter.GetBytes(byteAddress).CopyTo(packet, 1);
        packet[5] = 25;
        data.CopyTo(packet, 6);
        SendPackage(packet);
        return TryReadAck(Timeout.Infinite);
    }

    public bool TryReadFramSave(uint byteAddress, byte[] buffer)
    {
        if (GbxTransport is not null || gbLink is not null) return TryReadRam(byteAddress, buffer);
        byte[] packet = new byte[8];
        packet[0] = 0xE8;
        BitConverter.GetBytes(byteAddress).CopyTo(packet, 1);
        BitConverter.GetBytes((ushort)buffer.Length).CopyTo(packet, 5);
        packet[7] = 25;
        SendPackage(packet);
        return TryReadPayload(buffer, Timeout.Infinite);
    }

    public bool TryReadRamRange(uint byteAddress, byte[] buffer, int chunkSize = 4096, int timeoutMsPerChunk = Timeout.Infinite,
        CancellationToken cancellationToken = default)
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
        }

        return true;
    }

    public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        if (gbLinkGbc is not null) { gbLinkGbc.Write(byteAddress, bytes); return true; }
        if (GbxTransport is { } transport)
        {
            if (bytes.Length > 1 && byteAddress is >= 0xA000 and < 0xC000) transport.WriteRam(true, byteAddress, bytes);
            else transport.WriteBus(true, byteAddress, bytes);
            return true;
        }
        byte[] pack = new byte[1 + 4 + bytes.Length];
        pack[0] = 0xFA;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(bytes, 0, pack, 5, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        if (gbLinkGbc is not null) { gbLinkGbc.Read(byteAddress, buffer); return true; }
        if (GbxTransport is { } transport) { transport.Read(true, byteAddress is >= 0xA000 and < 0xC000, byteAddress, buffer); return true; }
        byte[] pack = new byte[1 + 4 + 2];
        pack[0] = 0xFB;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 5, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    internal int GbcProgramLimit { get; set; } = ushort.MaxValue;

    public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite)
    {
        if (gbLinkGbc is not null) { gbLinkGbc.ProgramRom(byteAddress, bytes); return true; }
        bufferWriteBytes = (ushort)Math.Min((int)bufferWriteBytes, GbcProgramLimit);
        if (GbxTransport is { } transport) { transport.ProgramRom(true, byteAddress, bytes, bufferWriteBytes); return true; }
        byte[] pack = new byte[1 + 4 + 2 + bytes.Length];
        pack[0] = 0xFC;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes(bufferWriteBytes), 0, pack, 5, 2);
        Array.Copy(bytes, 0, pack, 7, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    private void SendPackage(byte[] bytes)
    {
        if (gbLink is not null || gbLinkGbc is not null)
            throw new NotSupportedException(ClientText.Tf("client", "gblink_unsupported", "GB-Link does not support command 0x{0:X2}.", bytes[0]));
        if (GbxTransport is not null)
            throw new NotSupportedException(IdentifiedProgrammer is GbXCartProgrammer
                ? ClientText.Tf("client", "gbxcart_waterlink_command", "GBxCart RW does not support WaterLink command 0x{0:X2}.", bytes[0])
                : ClientText.Tf("client", "gbflash_waterlink_command", "GBFlash does not support WaterLink command 0x{0:X2}.", bytes[0]));
        lastReadTimedOut = false;
        IReadOnlyList<byte[]> frames = LegacyCommandFraming.BuildFrames(bytes, carbonateFlashGbxCompatibility);
        for (int index = 0; index < frames.Count; index++)
        {
            if (!useOriginalBeggarBufferHandling) DiscardInputSafely();
            byte[] frame = frames[index];
            port.Write(frame, 0, frame.Length);
            transferObserver?.Invoke(frame.Length - 4);
            // 中间分包各自等ACK；最后一个应答仍由原命令调用者处理。
            if (index + 1 < frames.Count && !TryReadAck(Timeout.Infinite))
                throw new IOException(ClientText.T("client", "carbonate_packet_ack", "No ACK received for the calcium carbonate packet: ") + DescribeLastAckFailure());
        }
    }

    private void PulseControlSignals(int tailDelayMs)
    {
        Thread.Sleep(10);
        port.RtsEnable = true;
        port.DtrEnable = true;
        port.RtsEnable = false;
        port.DtrEnable = false;
        if (tailDelayMs > 0)
        {
            Thread.Sleep(tailDelayMs);
        }
    }

    private bool TryReadAck(int timeoutMs)
    {
        LastAckByte = null;
        LastAckTimedOut = false;
        Stopwatch stopwatch = Stopwatch.StartNew();

        while (port.BytesToRead == 0)
        {
            CheckCancelledWait(timeoutMs, stopwatch);
            if (timeoutMs >= 0 && stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                LastAckTimedOut = true;
                DiscardInputSafely();
                return false;
            }
        }

        byte[] ack = new byte[1];
        port.Read(ack, 0, 1);
        LastAckByte = ack[0];
        DiscardInputSafely();

        return ack[0] == AckOk;
    }

    public string DescribeLastAckFailure()
    {
        if (lastReadTimedOut) return "Read timeout";
        if (LastAckTimedOut)
        {
            return "ACK timeout";
        }

        if (!LastAckByte.HasValue)
        {
            return "ACK failed";
        }

        return $"unexpected ACK byte 0x{LastAckByte.Value:X2}";
    }

    // 给已发出的命令留出收完应答的时间。回零和存档收尾有独立的有限超时。
    private void CheckCancelledWait(int timeoutMs, Stopwatch stopwatch)
    {
        if (timeoutMs == Timeout.Infinite && TransferCancellation.IsCancellationRequested &&
            stopwatch.ElapsedMilliseconds >= 1500)
            throw new OperationCanceledException(TransferCancellation);
    }

    private bool TryReadPayload(byte[] payload, int timeoutMs)
    {
        int expectedCount = payload.Length + 2;
        byte[] buffer = new byte[expectedCount];
        Stopwatch stopwatch = Stopwatch.StartNew();
        int receivedCount = 0;

        while (receivedCount < expectedCount)
        {
            CheckCancelledWait(timeoutMs, stopwatch);
            int bytesToRead = port.BytesToRead;
            if (bytesToRead > 0)
            {
                if (bytesToRead + receivedCount > expectedCount)
                    bytesToRead = expectedCount - receivedCount;

                receivedCount += port.Read(buffer, receivedCount, bytesToRead);
                stopwatch.Restart();
            }
            else
            {
                if (timeoutMs >= 0 && stopwatch.ElapsedMilliseconds >= timeoutMs)
                {
                    lastReadTimedOut = true;
                    DiscardInputSafely();
                    return false;
                }
            }
        }

        Array.Copy(buffer, 2, payload, 0, payload.Length);
        transferObserver?.Invoke(payload.Length);
        return true;
    }

    private void DiscardInputSafely()
    {
        try
        {
            port.DiscardInBuffer();
        }
        catch
        {
        }
    }
}
