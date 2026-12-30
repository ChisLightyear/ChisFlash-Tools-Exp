using System.Buffers.Binary;
using System.Diagnostics;
using ChisFlashWaterClient.Programmers;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>
/// ChisBread 主线 Bacon（CH347 SPI Mode 3 + CPLD 5-bit 命令位流协议）总线传输层。
/// 严格对照硬件 RTL（chisflash.vhd）与 BaconSDK common.cc；仅支持 GBA 3.3V 模式。
/// </summary>
internal sealed class ChisBreadBaconTransport(
    ICh347SpiDevice device,
    Action<int>? transferObserver,
    CancellationToken cancellation,
    Action<uint> beforeRomWrite,
    ProgrammerModule programmer,
    Action<int>? delay = null) : ICartridgeBusTransport
{
    internal const int MaxSpiPacketBytes = 0x1000;
    private const int MaxRomReadWordsPerPacket = (MaxSpiPacketBytes * 8 - 8) / 30;
    private const int MaxRamReadBytesPerPacket = (MaxSpiPacketBytes * 8 - 8) / 36;
    private const int MaxRamWriteBytesPerPacket = (MaxSpiPacketBytes * 8 - 8) / 44;
    private const int MaxSeqWriteWordsPerPacket = (MaxSpiPacketBytes * 8 - 8) / 30;
    private const int MaxAddrWriteCommandsPerPacket = (MaxSpiPacketBytes * 8 - 8) / 66;
    private const int ProgramPollTimeoutMs = 1000;

    private readonly ICh347SpiDevice device = device ?? throw new ArgumentNullException(nameof(device));
    private readonly Action<int> delayAction = delay ?? Thread.Sleep;
    private ChisOfficialSaveCodec? codec;
    private ChisOfficialSaveCodec Saves => codec ??= new(this, carbonateFlashGbxCompatibility: false, cancellation, delayAction);
    private string? lastError;
    private bool closed;
    private int cleanupDepth;

    public ProgrammerModule Programmer => programmer;
    public bool SupportsGbaEeprom => true;
    public bool SupportsGbaAtmelFlash => true;
    public bool SupportsGbaDacsWrite => true;
    public bool SupportsGbcMbc7Eeprom => false;
    public bool SupportsGbcMbc6FlashWrite => false;
    public bool SupportsCameraLiveView => false;
    public bool SupportsWaterLinkCommands => false;
    public bool SupportsFlashGbxProtocol => true;
    public bool SupportsFlashGbxAudioWritePin => false;
    public bool FramUsesRam => true;

    public IDisposable BeginCleanupScope()
    {
        Interlocked.Increment(ref cleanupDepth);
        return new CleanupScope(this);
    }

    private void ThrowIfCancelled()
    {
        if (Volatile.Read(ref cleanupDepth) == 0)
            cancellation.ThrowIfCancellationRequested();
    }

    private sealed class CleanupScope(ChisBreadBaconTransport owner) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                Interlocked.Decrement(ref owner.cleanupDepth);
        }
    }

    internal static readonly byte[] ReverseBits8 = BuildReverseBits8();

    private static byte[] BuildReverseBits8()
    {
        var table = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            int b = i;
            int r = 0;
            for (int bit = 0; bit < 8; bit++)
            {
                r = (r << 1) | (b & 1);
                b >>= 1;
            }
            table[i] = (byte)r;
        }
        return table;
    }

    internal static Ch347SpiSettings CreateSpiSettings(byte clockDivisor = 1) =>
        new(Mode: 3, ClockDivisor: clockDivisor, MsbFirst: true, AutoDeassertCs1: true, DefaultOutData: 0xFF);

    public void Open(bool initializeCartPower)
    {
        lastError = null;
        device.Configure(CreateSpiSettings(clockDivisor: 1));
        SendResetBus();
        byte mode = ReadPowerModeRaw();
        if (mode != 0x00 || initializeCartPower)
        {
            // chisflash.vhd: pin_3v3 低有效、pin_5v 高有效 -> 3.3V = (0, 0), Off = (1, 0), 5V = (1, 1)
            if (mode == 0x03)
            {
                WritePowerMode(v33: false, v50: false);
                delayAction(50);
            }
            WritePowerMode(v33: true, v50: false);
            delayAction(50);
        }
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        Exception? releaseError = null;
        Exception? powerError = null;
        try
        {
            SendResetBus();
        }
        catch (Exception ex)
        {
            releaseError = ex;
        }
        try
        {
            WritePowerMode(v33: false, v50: false);
        }
        catch (Exception ex)
        {
            powerError = ex;
        }
        finally
        {
            device.Dispose();
        }
        if (powerError is not null)
        {
            throw new IOException(ClientText.Tf("client", "bacon_power_off_failed",
                "Failed to confirm cartridge power-off when closing Bacon: {0}", powerError.Message),
                releaseError is not null ? new AggregateException(releaseError, powerError) : powerError);
        }
        if (releaseError is not null)
        {
            throw new IOException(ClientText.Tf("client", "bacon_release_bus_failed",
                "Failed to release Bacon cartridge bus to high-Z: {0}", releaseError.Message), releaseError);
        }
    }

    public string DescribeLastAckFailure() =>
        lastError ?? ClientText.T("client", "bus_ack_failed", "ACK failed");

    private static NotSupportedException GbcUnsupported() =>
        new(ClientText.T("client", "bacon_chisbread_gbc_unsupported",
            "ChisBread mainline Bacon only supports GBA mode. Select the Beggar Bacon programmer for GB/GBC cartridges."));

    public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null)
    {
        if (command == ChisCommand.Power)
        {
            switch (address)
            {
                case 0:
                    WritePowerMode(v33: false, v50: false);
                    return true;
                case 1:
                    WritePowerMode(v33: true, v50: false);
                    return true;
                case 2:
                    throw GbcUnsupported();
                default:
                    throw new NotSupportedException(ClientText.Tf("client", "bacon_vendor_unsupported",
                        "Bacon does not support WaterLink command 0x{0:X2}.", (byte)command));
            }
        }
        throw new NotSupportedException(ClientText.Tf("client", "bacon_vendor_unsupported",
            "Bacon does not support WaterLink command 0x{0:X2}.", (byte)command));
    }

    public bool TryReadLegacyNorId(out byte[] id, int timeoutMs)
    {
        id = new byte[8];
        if (!TryWriteGbaNorCommands([(0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x90)], timeoutMs))
            return false;
        try
        {
            byte[] words = new byte[4];
            if (!TryReadRom(0x00, words, timeoutMs)) return false;
            words.CopyTo(id, 0);
            if (!TryReadRom(0x1C, words, timeoutMs)) return false;
            words.CopyTo(id, 4);
            return true;
        }
        finally
        {
            TryWriteGbaNorCommands([(0u, 0xF0)], timeoutMs);
        }
    }

    public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        lastError = null;
        if (buffer.Length == 0) return true;

        int prefix = (int)(byteAddress & 1u);
        int alignedLen = buffer.Length + prefix;
        alignedLen += alignedLen & 1;
        byte[] work = alignedLen == buffer.Length ? buffer : new byte[alignedLen];

        uint wordAddr = byteAddress >> 1;
        int totalWords = alignedLen >> 1;
        int lowAddr = (int)(wordAddr & 0xFFFF);
        int highAddr = (int)((wordAddr >> 16) & 0xFF);

        // 先锁存起始地址并拉低 CS1
        var setup = new BitStream(16);
        AppendCart30BitWrite(ref setup, phi: false, req: false, wr: true, rd: true, cs1: true, cs2: true,
            (ushort)lowAddr, (byte)highAddr);
        AppendGbaRomEnWrite(ref setup, cs1: false);
        SendStream(ref setup);

        var readStream = new BitStream(MaxSpiPacketBytes);
        byte[] rxBuf = new byte[MaxSpiPacketBytes];
        int wordsRead = 0;

        try
        {
            while (wordsRead < totalWords)
            {
                ThrowIfCancelled();
                int wordsLeftInBank = 0x10000 - lowAddr;
                int batchWords = Math.Min(Math.Min(totalWords - wordsRead, wordsLeftInBank), MaxRomReadWordsPerPacket);

                readStream.Reset();
                for (int i = 0; i < batchWords; i++)
                {
                    AppendGbaWrRdWrite(ref readStream, wr: true, rd: false);
                    AppendGbaRomDataRead(ref readStream, flip: true);
                }
                int pktLen = readStream.FinishToPacketLength();
                device.Transfer(Ch347ChipSelectMode.Cs1, readStream.Buffer.AsSpan(0, pktLen), rxBuf.AsSpan(0, pktLen));

                for (int i = 0; i < batchWords; i++)
                {
                    int bitPos = i * 30 + 8 + 6;
                    byte raw0 = ExtractByte(rxBuf.AsSpan(0, pktLen), bitPos);
                    byte raw1 = ExtractByte(rxBuf.AsSpan(0, pktLen), bitPos + 8);
                    int dst = (wordsRead + i) * 2;
                    work[dst] = ReverseBits8[raw0];
                    work[dst + 1] = ReverseBits8[raw1];
                }

                wordsRead += batchWords;
                lowAddr += batchWords;
                transferObserver?.Invoke(batchWords * 2);

                if (lowAddr == 0x10000 && wordsRead < totalWords)
                {
                    lowAddr = 0;
                    highAddr = (highAddr + 1) & 0xFF;
                    var bankCmd = new BitStream(8);
                    AppendCart30BitWrite(ref bankCmd, phi: false, req: false, wr: true, rd: true, cs1: false, cs2: true,
                        0, (byte)highAddr);
                    SendStream(ref bankCmd);
                }
            }
        }
        finally
        {
            try { SendResetBus(); } catch { }
        }

        if (work != buffer)
            work.AsSpan(prefix, buffer.Length).CopyTo(buffer);
        return true;
    }

    public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs)
    {
        lastError = null;
        if (bytes.Length == 0) return true;
        if ((bytes.Length & 1) != 0)
            throw new ArgumentException("ROM write length must be a multiple of 2 bytes.", nameof(bytes));

        if (bytes.Length == 2)
        {
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
            WriteRomWithAddress([(wordAddress, value)], reset: true);
            return true;
        }

        WriteRomSequential(wordAddress, bytes, reset: true);
        return true;
    }

    public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs)
    {
        lastError = null;
        if (commands.IsEmpty) return true;
        foreach (var (wordAddress, _) in commands)
            beforeRomWrite(wordAddress);
        WriteRomWithAddress(commands, reset: true);
        return true;
    }

    public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
    {
        lastError = null;
        if (bytes.Length == 0) return true;
        if ((byteAddress & 1u) != 0u || (bytes.Length & 1) != 0)
            throw new ArgumentException("GBA NOR program address and length must be 16-bit aligned.");

        int offset = 0;
        byte[] pollWord = new byte[2];

        while (offset < bytes.Length)
        {
            ThrowIfCancelled();
            uint curByteAddr = byteAddress + (uint)offset;
            uint curWordAddr = curByteAddr >> 1;

            if (bufferWriteBytes == 0)
            {
                ushort word = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
                if (word != 0xFFFF)
                {
                    WriteRomWithAddress(
                    [
                        (0x555u, 0xAA),
                        (0x2AAu, 0x55),
                        (0x555u, 0xA0),
                        (curWordAddr, word),
                    ], reset: true);

                    if (!WaitRomWord(curByteAddr, word, pollWord, ProgramPollTimeoutMs))
                        return false;
                }
                offset += 2;
                transferObserver?.Invoke(2);
                continue;
            }

            int pageSize = bufferWriteBytes;
            int offsetInPage = (int)(curByteAddr % (uint)pageSize);
            int step = Math.Min(bytes.Length - offset, pageSize - offsetInPage);
            step &= ~1;
            if (step == 0) step = 2;

            ushort wordCount = (ushort)(step >> 1);
            ushort lastWord = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + step - 2, 2));

            WriteRomWithAddress(
            [
                (0x555u, 0xAA),
                (0x2AAu, 0x55),
                (curWordAddr, 0x25),
                (curWordAddr, (ushort)(wordCount - 1)),
            ], reset: false);

            WriteRomSequential(curWordAddr, bytes.AsSpan(offset, step), reset: false);
            WriteRomWithAddress([(curWordAddr, 0x29)], reset: true);

            if (!WaitRomWord(curByteAddr + (uint)step - 2, lastWord, pollWord, ProgramPollTimeoutMs))
                return false;

            offset += step;
            transferObserver?.Invoke(step);
        }

        return true;
    }

    private bool WaitRomWord(uint byteAddress, ushort expected, byte[] pollWord, int timeoutMs)
    {
        long startedAt = Stopwatch.GetTimestamp();
        while (true)
        {
            ThrowIfCancelled();
            if (!TryReadRom(byteAddress, pollWord, timeoutMs))
                return false;
            ushort actual = BinaryPrimitives.ReadUInt16LittleEndian(pollWord);
            if (actual == expected)
                return true;
            if (Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds >= timeoutMs)
            {
                try { WriteRomWithAddress([(0u, 0xF0)], reset: true); } catch { }
                lastError = ClientText.Tf("client", "bacon_program_timeout",
                    "NOR program timeout at 0x{0:X6} (got 0x{1:X4}, expected 0x{2:X4}).",
                    byteAddress, actual, expected);
                return false;
            }
        }
    }

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        lastError = null;
        if (buffer.Length == 0) return true;

        var setup = new BitStream(8);
        AppendCart30BitWrite(ref setup, phi: false, req: false, wr: true, rd: false, cs1: true, cs2: false,
            (ushort)byteAddress, 0);
        SendStream(ref setup);

        var readStream = new BitStream(MaxSpiPacketBytes);
        byte[] rxBuf = new byte[MaxSpiPacketBytes];
        int done = 0;

        try
        {
            while (done < buffer.Length)
            {
                ThrowIfCancelled();
                int batch = Math.Min(buffer.Length - done, MaxRamReadBytesPerPacket);
                readStream.Reset();
                for (int i = 0; i < batch; i++)
                {
                    AppendV16DataWrite(ref readStream, (ushort)(byteAddress + (uint)done + (uint)i), flip: false);
                    AppendGbaRomAddrRead(ref readStream);
                }
                int pktLen = readStream.FinishToPacketLength();
                device.Transfer(Ch347ChipSelectMode.Cs1, readStream.Buffer.AsSpan(0, pktLen), rxBuf.AsSpan(0, pktLen));

                for (int i = 0; i < batch; i++)
                {
                    int bitPos = i * 36 + 21 + 1 + 6;
                    buffer[done + i] = ReverseBits8[ExtractByte(rxBuf.AsSpan(0, pktLen), bitPos)];
                }

                done += batch;
                transferObserver?.Invoke(batch);
            }
        }
        finally
        {
            try { SendResetBus(); } catch { }
        }
        return true;
    }

    public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        lastError = null;
        if (bytes.Length == 0) return true;

        var stream = new BitStream(MaxSpiPacketBytes);
        int done = 0;
        try
        {
            while (done < bytes.Length)
            {
                ThrowIfCancelled();
                int batch = Math.Min(bytes.Length - done, MaxRamWriteBytesPerPacket);
                stream.Reset();
                for (int i = 0; i < batch; i++)
                {
                    AppendCart30BitWrite(ref stream, phi: false, req: false, wr: true, rd: true, cs1: true, cs2: false,
                        (ushort)(byteAddress + (uint)done + (uint)i), bytes[done + i]);
                    AppendGbaWrRdWrite(ref stream, wr: false, rd: true);
                }
                SendStream(ref stream);
                done += batch;
                transferObserver?.Invoke(batch);
            }
        }
        finally
        {
            try { SendResetBus(); } catch { }
        }
        return true;
    }

    public bool TryProgramFlashSave(uint byteAddress, byte[] data)
    {
        lastError = null;
        byte[] poll = new byte[1];
        for (int i = 0; i < data.Length; i++)
        {
            ThrowIfCancelled();
            uint addr = byteAddress + (uint)i;
            byte val = data[i];
            WriteRamWithAddress(
            [
                (0x5555, 0xAA),
                (0x2AAA, 0x55),
                (0x5555, 0xA0),
                ((ushort)addr, val),
            ], reset: true);

            long startedAt = Stopwatch.GetTimestamp();
            while (true)
            {
                ThrowIfCancelled();
                if (!TryReadRam(addr, poll, 500)) return false;
                if (poll[0] == val) break;
                if (Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds >= 500)
                {
                    lastError = ClientText.Tf("client", "bacon_program_timeout",
                        "NOR program timeout at 0x{0:X6} (got 0x{1:X4}, expected 0x{2:X4}).",
                        addr, poll[0], val);
                    return false;
                }
            }
        }
        return true;
    }

    public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs) => throw GbcUnsupported();
    public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs) => throw GbcUnsupported();
    public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs) => throw GbcUnsupported();

    public void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination) =>
        Saves.ReadGbaEeprom(is64K, startBlock, destination);
    public void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data) =>
        Saves.WriteGbaEeprom(is64K, startBlock, data);
    public void WriteGbaAtmelSavePage(uint address, byte[] data) => Saves.WriteGbaAtmelSavePage(address, data);
    public void BeginGbaDacsWrite() { }
    public void ProgramGbaDacs(uint address, byte[] data) => Saves.ProgramGbaDacs(address, data);
    public void EndGbaDacsWrite() { }

    public void ConfigureFlashGbxBus(bool isDmg, double voltageVolts, string writePin)
    {
        if (isDmg || voltageVolts >= 4.0)
            throw GbcUnsupported();
        FlashGbxBusPrimitives.ValidateWritePin(writePin, FlashGbxWritePinSupport.WrOnly, Programmer?.DisplayName(null) ?? "ChisBread Bacon");
        WritePowerMode(v33: true, v50: false);
    }

    public void WriteFlashGbxBusCommands(bool isDmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel)
    {
        if (isDmg) throw GbcUnsupported();
        FlashGbxBusPrimitives.WriteStandardBusCommands(this, false, commands);
    }

    public bool TryProgramFlashGbxChunk(
        bool isDmg,
        FlashGbxConfig config,
        uint startAddress,
        byte[] data,
        int bufferSize,
        bool useBufferWrite,
        CancellationToken cancellationToken)
    {
        if (isDmg) throw GbcUnsupported();
        var profile = FlashGbxProgrammerProfile.ChisBreadBacon;
        return FlashGbxBusPrimitives.TryProgramStandardAmdChunked(
            this,
            false,
            config,
            startAddress,
            data,
            bufferSize,
            useBufferWrite,
            profile.MaxProgramChunkBytes,
            profile.MaxGbaFastBufferBytes,
            cancellationToken);
    }

    public void PowerCycleFlashGbxCart(bool isDmg, double voltageVolts)
    {
        if (isDmg) throw GbcUnsupported();
        WritePowerMode(v33: false, v50: false);
        delayAction(150);
        WritePowerMode(v33: true, v50: false);
        delayAction(100);
    }

    private void WriteRomWithAddress(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, bool reset)
    {
        var stream = new BitStream(MaxSpiPacketBytes);
        int i = 0;
        while (i < commands.Length)
        {
            ThrowIfCancelled();
            int batch = Math.Min(commands.Length - i, MaxAddrWriteCommandsPerPacket);
            stream.Reset();
            for (int j = 0; j < batch; j++)
            {
                var (wordAddr, value) = commands[i + j];
                AppendCart30BitWrite(ref stream, phi: false, req: false, wr: true, rd: true, cs1: true, cs2: true,
                    (ushort)(wordAddr & 0xFFFF), (byte)((wordAddr >> 16) & 0xFF));
                AppendGbaRomEnWrite(ref stream, cs1: false);
                AppendV16DataWrite(ref stream, value, flip: true);
            }
            SendStream(ref stream);
            i += batch;
        }
        if (reset) SendResetBus();
    }

    private void WriteRomSequential(uint startWordAddress, ReadOnlySpan<byte> data, bool reset)
    {
        int totalWords = data.Length >> 1;
        int lowAddr = (int)(startWordAddress & 0xFFFF);
        int highAddr = (int)((startWordAddress >> 16) & 0xFF);

        var setup = new BitStream(16);
        AppendCart30BitWrite(ref setup, phi: false, req: false, wr: true, rd: true, cs1: true, cs2: true,
            (ushort)lowAddr, (byte)highAddr);
        AppendGbaRomEnWrite(ref setup, cs1: false);
        SendStream(ref setup);

        var stream = new BitStream(MaxSpiPacketBytes);
        int wordsDone = 0;
        while (wordsDone < totalWords)
        {
            ThrowIfCancelled();
            int wordsLeftInBank = 0x10000 - lowAddr;
            int batch = Math.Min(Math.Min(totalWords - wordsDone, wordsLeftInBank), MaxSeqWriteWordsPerPacket);
            stream.Reset();
            for (int j = 0; j < batch; j++)
            {
                ushort word = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice((wordsDone + j) * 2, 2));
                AppendGbaWrRdWrite(ref stream, wr: true, rd: true);
                AppendV16DataWrite(ref stream, word, flip: true);
            }
            SendStream(ref stream);
            wordsDone += batch;
            lowAddr += batch;

            if (lowAddr == 0x10000 && wordsDone < totalWords)
            {
                lowAddr = 0;
                highAddr = (highAddr + 1) & 0xFF;
                var bankCmd = new BitStream(8);
                AppendCart30BitWrite(ref bankCmd, phi: false, req: false, wr: true, rd: true, cs1: false, cs2: true,
                    0, (byte)highAddr);
                SendStream(ref bankCmd);
            }
        }
        if (reset) SendResetBus();
    }

    private void WriteRamWithAddress(ReadOnlySpan<(ushort Address, byte Value)> commands, bool reset)
    {
        var stream = new BitStream(MaxSpiPacketBytes);
        int i = 0;
        while (i < commands.Length)
        {
            ThrowIfCancelled();
            int batch = Math.Min(commands.Length - i, MaxRamWriteBytesPerPacket);
            stream.Reset();
            for (int j = 0; j < batch; j++)
            {
                var (addr, val) = commands[i + j];
                AppendCart30BitWrite(ref stream, phi: false, req: false, wr: true, rd: true, cs1: true, cs2: false,
                    addr, val);
                AppendGbaWrRdWrite(ref stream, wr: false, rd: true);
            }
            SendStream(ref stream);
            i += batch;
        }
        if (reset) SendResetBus();
    }

    private void SendResetBus()
    {
        var stream = new BitStream(8);
        AppendCart30BitWrite(ref stream, phi: false, req: false, wr: true, rd: true, cs1: true, cs2: true, 0, 0);
        SendStream(ref stream);
    }

    internal void WritePowerMode(bool v33, bool v50)
    {
        if (v33 && v50)
            throw new InvalidOperationException("Cannot enable 3.3V and 5V simultaneously.");
        var stream = new BitStream(4);
        AppendModWrite(ref stream, v33, v50);
        SendStream(ref stream);
    }

    internal byte ReadPowerModeRaw()
    {
        var stream = new BitStream(4);
        AppendCommand(ref stream, 0b00100_00UL, 7);
        int len = stream.FinishToPacketLength();
        Span<byte> rx = stackalloc byte[4];
        device.Transfer(Ch347ChipSelectMode.Cs1, stream.Buffer.AsSpan(0, len), rx.Slice(0, len));
        return (byte)(rx[0] & 0x03);
    }

    private void SendStream(ref BitStream stream)
    {
        int len = stream.FinishToPacketLength();
        device.Transfer(Ch347ChipSelectMode.Cs1, stream.Buffer.AsSpan(0, len), Span<byte>.Empty);
    }

    internal static void AppendCommand(ref BitStream stream, ulong bits, int bitCount)
    {
        if (stream.BitLength > 0)
            stream.AppendBit(0);
        stream.AppendBitsMsb(bits, bitCount);
    }

    internal static void AppendModWrite(ref BitStream stream, bool v33, bool v50)
    {
        // chisflash.vhd: data_in(1)=pin_3v3(低有效), data_in(0)=pin_5v(高有效)
        ulong bits = (0b00011UL << 2) | ((v33 ? 0UL : 1UL) << 1) | (v50 ? 1UL : 0UL);
        AppendCommand(ref stream, bits, 7);
    }

    internal static void AppendGbaWrRdWrite(ref BitStream stream, bool wr, bool rd)
    {
        ulong bits = (0b00101UL << 2) | ((wr ? 1UL : 0UL) << 1) | (rd ? 1UL : 0UL);
        AppendCommand(ref stream, bits, 7);
    }

    internal static void AppendGbaWrRdRead(ref BitStream stream) =>
        AppendCommand(ref stream, 0b00110_00UL, 7);

    internal static void AppendGbaRomEnWrite(ref BitStream stream, bool cs1) =>
        AppendCommand(ref stream, (0b00111UL << 1) | (cs1 ? 1UL : 0UL), 6);

    internal static void AppendGbaRomAddrRead(ref BitStream stream) =>
        AppendCommand(ref stream, 0b01000UL << 8, 13);

    internal static void AppendV16DataWrite(ref BitStream stream, ushort data, bool flip) =>
        AppendCommand(ref stream, ((flip ? 0b01100UL : 0b01001UL) << 16) | data, 21);

    internal static void AppendGbaRomDataRead(ref BitStream stream, bool flip) =>
        AppendCommand(ref stream, (flip ? 0b01011UL : 0b01010UL) << 16, 21);

    internal static void AppendCart30BitWrite(
        ref BitStream stream,
        bool phi, bool req, bool wr, bool rd, bool cs1, bool cs2,
        ushort v16, byte v8)
    {
        ulong bits = 0b00001UL;
        bits = (bits << 1) | (req ? 1UL : 0UL);
        bits = (bits << 1) | (cs2 ? 1UL : 0UL);
        bits = (bits << 8) | v8;
        bits = (bits << 8) | (byte)(v16 >> 8);
        bits = (bits << 8) | (byte)(v16 & 0xFF);
        bits = (bits << 1) | (cs1 ? 1UL : 0UL);
        bits = (bits << 1) | (rd ? 1UL : 0UL);
        bits = (bits << 1) | (wr ? 1UL : 0UL);
        bits = (bits << 1) | (phi ? 1UL : 0UL);
        AppendCommand(ref stream, bits, 35);
    }

    internal static byte ExtractByte(ReadOnlySpan<byte> data, int bitOffset)
    {
        int byteIdx = bitOffset >> 3;
        int bitShift = bitOffset & 7;
        byte b0 = byteIdx < data.Length ? data[byteIdx] : (byte)0;
        if (bitShift == 0) return b0;
        byte b1 = byteIdx + 1 < data.Length ? data[byteIdx + 1] : (byte)0;
        return (byte)((b0 << bitShift) | (b1 >> (8 - bitShift)));
    }

    internal struct BitStream(int capacityBytes)
    {
        public byte[] Buffer = new byte[capacityBytes];
        public int BitLength;

        public void Reset()
        {
            int usedBytes = (BitLength + 7) >> 3;
            if (usedBytes > 0) Array.Clear(Buffer, 0, Math.Min(usedBytes + 1, Buffer.Length));
            BitLength = 0;
        }

        public void AppendBit(int bit)
        {
            int byteIdx = BitLength >> 3;
            int bitPos = 7 - (BitLength & 7);
            if ((bit & 1) != 0)
                Buffer[byteIdx] |= (byte)(1 << bitPos);
            else
                Buffer[byteIdx] &= (byte)~(1 << bitPos);
            BitLength++;
        }

        public void AppendBitsMsb(ulong value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
                AppendBit((int)((value >> i) & 1UL));
        }

        public int FinishToPacketLength()
        {
            // chisflash.vhd / common.cc: 若总位数刚好是 8 的倍数，末尾额外补 1 字节 0x00。
            int bytes = (BitLength + 7) >> 3;
            if (BitLength > 0 && (BitLength & 7) == 0)
            {
                Buffer[bytes] = 0;
                bytes++;
            }
            return bytes;
        }
    }
}
