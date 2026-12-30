using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System;
using System.Diagnostics;
using System.IO.Ports;
using System.Threading;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

internal enum ChisCommand : byte
{
    Power = 0xA0, PhiDiv = 0xA1, SystemInfo = 0xA2, ExtendedId = 0xA4,
    SlotSummary = 0xA5, FilteredSummary = 0xA6, SlotWindow = 0xA7, ReadSpi = 0xA8,
    EraseSpi = 0xA9, WriteSpi = 0xAA, EraseSequence = 0xAD
}

internal sealed class ChisCartTransport(ISerialLink port, Action<int>? transferObserver,
    CancellationToken cancellation, Action<uint> beforeRomWrite, ProgrammerModule? programmer) : ICartridgeBusTransport
{
    public ProgrammerModule? Programmer => programmer;
    public bool FramUsesRam => false;
    // 现有水线 CDC 的 RAM 和 GBC 写命令只回 ACK，读取只提供本地标识或零值。
    private bool HasSaveBus => Programmer is not WaterLinkProgrammer;
    public bool SupportsWaterLinkCommands => true;
    public bool SupportsGbaEeprom => true;
    public bool SupportsGbaAtmelFlash => HasSaveBus;
    public bool SupportsGbaDacsWrite => true;
    public bool SupportsGbcMbc7Eeprom => HasSaveBus;
    public bool SupportsGbcMbc6FlashWrite => HasSaveBus;
    private ChisOfficialSaveCodec? codec;
    private ChisOfficialSaveCodec Saves => codec ??= new(this, carbonateFlashGbxCompatibility, cancellation);

    public byte? LastAckByte { get; private set; }
    public bool LastAckTimedOut { get; private set; }
    private bool lastReadTimedOut;
    private bool carbonateFlashGbxCompatibility;
    private bool useOriginalBeggarBufferHandling;
    private byte? activeFlashGbxPowerMode;
    private FlashGbxProgrammerProfile ActiveFlashGbxProfile =>
        Programmer?.FlashGbxProfile ?? FlashGbxProgrammerProfile.BeggarChis;
    public bool SupportsFlashGbxProtocol => ActiveFlashGbxProfile.Supported;
    public bool SupportsFlashGbxAudioWritePin => false;
    public int FlashGbxMaxReadChunkBytes => ActiveFlashGbxProfile.MaxReadChunkBytes;

    public void Open(bool carbonateFlashGbxCompatibility = false, bool initializeCartPower = false,
        bool useOriginalBeggarBufferHandling = false)
    {
        this.carbonateFlashGbxCompatibility = carbonateFlashGbxCompatibility;
        this.useOriginalBeggarBufferHandling = useOriginalBeggarBufferHandling;
        if (cancellation.CanBeCanceled)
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
            SendVendorCommand(ChisCommand.Power, Timeout.Infinite, 1);
        }
    }

    public void Close() { }

    public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0,
        byte[]? data = null, byte[]? response = null)
    {
        byte opcode = (byte)command;
        switch (command)
        {
            case ChisCommand.Power:
                SendPackage([opcode, (byte)address]);
                if (carbonateFlashGbxCompatibility)
                {
                    Thread.Sleep(250);
                    DiscardInputSafely();
                }
                else PulseControlSignals(tailDelayMs: 10);
                return true;
            case ChisCommand.PhiDiv:
                SendPackage([opcode, (byte)(address & 0x7F)]);
                PulseControlSignals(tailDelayMs: 0);
                return true;
            case ChisCommand.FilteredSummary:
                SendPackage([opcode, (byte)data!.Length, .. data]);
                break;
            case ChisCommand.SlotWindow:
            case ChisCommand.ReadSpi:
                SendPackage([opcode, .. data ?? [], .. BitConverter.GetBytes(address),
                    .. BitConverter.GetBytes((ushort)response!.Length)]);
                break;
            case ChisCommand.EraseSpi:
            case ChisCommand.WriteSpi:
            case ChisCommand.EraseSequence:
                SendPackage([opcode, .. BitConverter.GetBytes(address), .. data ?? []]);
                return TryReadAck(timeoutMs);
            default:
                SendPackage([opcode]);
                break;
        }
        return TryReadPayload(response!, timeoutMs);
    }

    public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite)
    {
        SendPackage([0xF0]);
        id = new byte[8];
        return TryReadPayload(id, timeoutMs);
    }

    public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + bytes.Length];
        pack[0] = 0xF5;
        Array.Copy(BitConverter.GetBytes(wordAddress), 0, pack, 1, 4);
        Array.Copy(bytes, 0, pack, 5, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs)
    {
        foreach (var (wordAddress, value) in commands)
        {
            beforeRomWrite(wordAddress);
            if (!TryWriteRom(wordAddress, BitConverter.GetBytes(value), timeoutMs)) return false;
        }
        return true;
    }

    public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + 2];
        pack[0] = 0xF6;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 5, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    public bool TryEraseLegacyRomChip(int timeoutMs = Timeout.Infinite)
    {
        SendPackage([0xF1]);
        return TryReadAck(timeoutMs);
    }

    public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + 2 + bytes.Length];
        pack[0] = 0xF4;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes(bufferWriteBytes), 0, pack, 5, 2);
        Array.Copy(bytes, 0, pack, 7, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        byte[] pack = new byte[1 + 4 + bytes.Length];
        pack[0] = 0xF7;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(bytes, 0, pack, 5, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + 2];
        pack[0] = 0xF8;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 5, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    public bool TryProgramFlashSave(uint byteAddress, byte[] data)
    {
        byte[] packet = new byte[5 + data.Length];
        packet[0] = 0xF9;
        BitConverter.GetBytes(byteAddress).CopyTo(packet, 1);
        data.CopyTo(packet, 5);
        SendPackage(packet);
        return TryReadAck(Timeout.Infinite);
    }

    public bool TryWriteFramSave(uint byteAddress, byte[] data)
    {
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
        byte[] packet = new byte[8];
        packet[0] = 0xE8;
        BitConverter.GetBytes(byteAddress).CopyTo(packet, 1);
        BitConverter.GetBytes((ushort)buffer.Length).CopyTo(packet, 5);
        packet[7] = 25;
        SendPackage(packet);
        return TryReadPayload(buffer, Timeout.Infinite);
    }

    public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + bytes.Length];
        pack[0] = 0xFA;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(bytes, 0, pack, 5, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + 2];
        pack[0] = 0xFB;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes((ushort)buffer.Length), 0, pack, 5, 2);

        SendPackage(pack);
        return TryReadPayload(buffer, timeoutMs);
    }

    public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite)
    {
        byte[] pack = new byte[1 + 4 + 2 + bytes.Length];
        pack[0] = 0xFC;
        Array.Copy(BitConverter.GetBytes(byteAddress), 0, pack, 1, 4);
        Array.Copy(BitConverter.GetBytes(bufferWriteBytes), 0, pack, 5, 2);
        Array.Copy(bytes, 0, pack, 7, bytes.Length);

        SendPackage(pack);
        return TryReadAck(timeoutMs);
    }

    public void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination) =>
        Saves.ReadGbaEeprom(is64K, startBlock, destination);
    public void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data) =>
        Saves.WriteGbaEeprom(is64K, startBlock, data);
    public void WriteGbaAtmelSavePage(uint address, byte[] data) => Saves.WriteGbaAtmelSavePage(address, data);
    // 上层 GbaDacsSave 负责解锁、擦除和事务结束时的读模式恢复。
    public void BeginGbaDacsWrite() { }
    public void ProgramGbaDacs(uint address, byte[] data) => Saves.ProgramGbaDacs(address, data);
    public void EndGbaDacsWrite() { }
    public void ReadGbcMbc7Eeprom(uint address, byte[] destination) => Saves.ReadGbcMbc7Eeprom(address, destination);
    public void WriteGbcMbc7Eeprom(uint address, byte[] data) => Saves.WriteGbcMbc7Eeprom(address, data);
    public void BeginGbcMbc6FlashWrite() { }
    public void WriteGbcMbc6FlashBlock(uint address, byte[] data) => Saves.WriteGbcMbc6FlashBlock(address, data);

    private void SendPackage(byte[] bytes)
    {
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

        return ack[0] == WaterDeviceProtocol.AckOk;
    }

    public string DescribeLastAckFailure()
    {
        if (lastReadTimedOut) return ClientText.T("client", "bus_read_timeout", "Read timeout");
        if (LastAckTimedOut)
        {
            return ClientText.T("client", "bus_ack_timeout", "ACK timeout");
        }

        if (!LastAckByte.HasValue)
        {
            return ClientText.T("client", "bus_ack_failed", "ACK failed");
        }

        return ClientText.Tf("client", "bus_ack_unexpected", "unexpected ACK byte 0x{0:X2}", LastAckByte.Value);
    }

    // 给已发出的命令留出收完应答的时间。回零和存档收尾有独立的有限超时。
    private void CheckCancelledWait(int timeoutMs, Stopwatch stopwatch)
    {
        if (timeoutMs == Timeout.Infinite && cancellation.IsCancellationRequested &&
            stopwatch.ElapsedMilliseconds >= 1500)
            throw new OperationCanceledException(cancellation);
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

    public void ConfigureFlashGbxBus(bool isDmg, double voltageVolts, string writePin)
    {
        var profile = ActiveFlashGbxProfile;
        if (!profile.Supported)
            throw new NotSupportedException(ClientText.T("client", "fgbx_prog_unsupported",
                "This programmer does not support FlashGBX custom config read/write."));

        string name = Programmer?.DisplayName(null) ?? "ChisFlash";
        if ((isDmg || voltageVolts >= 4.0) && !profile.SupportsDmg)
        {
            throw new NotSupportedException(ClientText.Tf("client", "fgbx_gba_only_fmt",
                "{0} only supports GBA 3.3V cartridges. Switch to a dual-voltage programmer (Carbonate / chisburner / GB-Link / Beggar Bacon / LK).",
                name));
        }

        FlashGbxBusPrimitives.ValidateWritePin(
            writePin,
            FlashGbxWritePinSupport.WrOnly,
            name,
            isCarbonateChisFallback: Programmer is CarbonateProgrammer);

        // 严格按供电积木控制 0xA0：丐版 chisburner 无软件切压、水线固定 3.3V，均严禁发 0xA0。
        if (profile.PowerControl == FlashGbxPowerControlMode.ChisPowerCommand)
        {
            byte target = voltageVolts >= 4.0 ? (byte)2 : (byte)1;
            if (activeFlashGbxPowerMode != target)
            {
                SendVendorCommand(ChisCommand.Power, Timeout.Infinite, target);
                activeFlashGbxPowerMode = target;
            }
        }
    }

    public void WriteFlashGbxBusCommands(bool isDmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel) =>
        FlashGbxBusPrimitives.WriteStandardBusCommands(this, isDmg, commands);

    public bool TryProgramFlashGbxChunk(
        bool isDmg,
        FlashGbxConfig config,
        uint startAddress,
        byte[] data,
        int bufferSize,
        bool useBufferWrite,
        CancellationToken cancellationToken)
    {
        var profile = ActiveFlashGbxProfile;
        return FlashGbxBusPrimitives.TryProgramStandardAmdChunked(
            this,
            isDmg,
            config,
            startAddress,
            data,
            bufferSize,
            useBufferWrite,
            profile.MaxProgramChunkBytes,
            isDmg ? profile.MaxDmgFastBufferBytes : profile.MaxGbaFastBufferBytes,
            cancellationToken);
    }

    public void PowerCycleFlashGbxCart(bool isDmg, double voltageVolts)
    {
        if (ActiveFlashGbxProfile.PowerControl != FlashGbxPowerControlMode.ChisPowerCommand) return;
        byte target = voltageVolts >= 4.0 ? (byte)2 : (byte)1;
        SendVendorCommand(ChisCommand.Power, Timeout.Infinite, 0);
        Thread.Sleep(150);
        SendVendorCommand(ChisCommand.Power, Timeout.Infinite, target);
        activeFlashGbxPowerMode = target;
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
