using System.Buffers.Binary;
using System.Diagnostics;
using ChisFlashWaterClient.Programmers;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>
/// 本地「叫花培根」（CH347 SPI Mode 0 + 字节对齐三 CS 协议）总线传输层。
/// 严格对照硬件 RTL（top.v）、叫花培根协议.xlsx 与 CartAdapter_bacon.cs；
/// 支持 GBA 3.3V 与 GB/GBC 5V 全功能高速读写。
/// </summary>
internal sealed class BeggarBaconTransport(
    ICh347SpiDevice device,
    Action<int>? transferObserver,
    CancellationToken cancellation,
    Action<uint> beforeRomWrite,
    ProgrammerModule programmer,
    Action<int>? delay = null,
    Action? onCartPowerApplied = null) : ICartridgeBusTransport
{
    private enum PowerState
    {
        Unknown,
        Off,
        V33,
        V50,
    }

    private const int GbaRomChunkBytes = 32 * 1024;
    private const int GbaRamChunkBytes = 4096;
    private const int GbcReadChunkBytes = 16 * 1024;
    private const int GbcWriteChunkBytes = 4096;
    private const int ProgramPollTimeoutMs = 1000;
    private const int FlashSavePollTimeoutMs = 500;
    private const int PowerTransitionDelayMs = 100;

    private readonly ICh347SpiDevice device = device ?? throw new ArgumentNullException(nameof(device));
    private readonly Action<int> delayAction = delay ?? Thread.Sleep;
    private ChisOfficialSaveCodec? codec;
    private ChisOfficialSaveCodec Saves => codec ??= new(this, carbonateFlashGbxCompatibility: false, cancellation, delayAction);
    private PowerState currentPower = PowerState.Unknown;
    private byte currentPhiDiv;
    private string? lastError;
    private bool closed;
    private int cleanupDepth;

    public ProgrammerModule Programmer => programmer;
    public bool SupportsGbaEeprom => true;
    public bool SupportsGbaAtmelFlash => true;
    public bool SupportsGbaDacsWrite => true;
    public bool SupportsGbcMbc7Eeprom => true;
    public bool SupportsGbcMbc6FlashWrite => true;
    public bool SupportsCameraLiveView => false;
    public bool SupportsWaterLinkCommands => false;
    public bool SupportsFlashGbxProtocol => true;
    public bool SupportsFlashGbxAudioWritePin => false;
    public bool FramUsesRam => true;
    public bool DefersCartPowerOn => true;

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

    private sealed class CleanupScope(BeggarBaconTransport owner) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                Interlocked.Decrement(ref owner.cleanupDepth);
        }
    }

    internal static Ch347SpiSettings CreateSpiSettings(byte clockDivisor = 0) =>
        new(Mode: 0, ClockDivisor: clockDivisor, MsbFirst: true, AutoDeassertCs1: false, DefaultOutData: 0xFF);

    internal static byte OptionByte0(int batchSize, bool dirA, bool dirAd, bool cs2, bool cs1, bool rd, bool wr)
    {
        byte ret = (byte)((batchSize & 0x03) << 6);
        if (dirA) ret |= 0x20;
        if (dirAd) ret |= 0x10;
        if (cs2) ret |= 0x08;
        if (cs1) ret |= 0x04;
        if (rd) ret |= 0x02;
        if (wr) ret |= 0x01;
        return ret;
    }

    internal static byte OptionByte1(bool powerEn, bool power5v, bool power3v, bool dirCs2, byte phiDiv)
    {
        byte ret = 0;
        if (powerEn) ret |= 0x40;
        if (power5v) ret |= 0x20;
        if (power3v) ret |= 0x10;
        if (dirCs2) ret |= 0x04;
        ret |= (byte)(phiDiv & 0x03);
        return ret;
    }

    internal static byte OptionByte2(int batchSize, bool dirA, bool dirAd, bool adIncr, bool cs1, bool rd, bool wr)
    {
        byte ret = (byte)((batchSize & 0x03) << 6);
        if (dirA) ret |= 0x20;
        if (dirAd) ret |= 0x10;
        if (adIncr) ret |= 0x08;
        if (cs1) ret |= 0x04;
        if (rd) ret |= 0x02;
        if (wr) ret |= 0x01;
        return ret;
    }

    public void Open(bool initializeCartPower)
    {
        lastError = null;
        device.Configure(CreateSpiSettings(clockDivisor: 0));
        // 先将总线置于高阻释放状态；保持惰性上电，首个 GBA/GBC 操作自动切至 3.3V/5V。
        ReleaseBusHighZ();
        currentPower = PowerState.Unknown;
        currentPhiDiv = 0;
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        Exception? releaseError = null;
        Exception? powerError = null;
        try
        {
            ReleaseBusHighZ();
        }
        catch (Exception ex)
        {
            releaseError = ex;
        }
        try
        {
            SetPowerRaw(PowerState.Off, 0);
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

    private void ReleaseBusHighZ()
    {
        ReadOnlySpan<byte> release = [OptionByte0(0, false, false, true, true, true, true)];
        device.Transfer(Ch347ChipSelectMode.Cs1, release, Span<byte>.Empty);
    }

    private void SetPowerRaw(PowerState state, byte phiDiv)
    {
        byte opt = state switch
        {
            PowerState.V33 => OptionByte1(true, false, true, true, phiDiv),
            PowerState.V50 => OptionByte1(true, true, false, true, phiDiv),
            _ => OptionByte1(false, false, false, true, phiDiv),
        };
        ReadOnlySpan<byte> tx = [opt];
        device.Transfer(Ch347ChipSelectMode.Cs2, tx, Span<byte>.Empty);
        currentPower = state;
        currentPhiDiv = (byte)(phiDiv & 0x03);
    }

    private void EnsurePowerMode(PowerState target)
    {
        if (currentPower == target) return;

        // 任何 3.3V <-> 5V 切换或首次上电前，必须先彻底断电并等待 100ms，严防烧卡。
        if (currentPower != PowerState.Off)
        {
            SetPowerRaw(PowerState.Off, 0);
            delayAction(PowerTransitionDelayMs);
        }
        if (target != PowerState.Off)
        {
            SetPowerRaw(target, currentPhiDiv);
            delayAction(PowerTransitionDelayMs);
            onCartPowerApplied?.Invoke();
        }
    }

    public string DescribeLastAckFailure() =>
        lastError ?? ClientText.T("client", "bus_ack_failed", "ACK failed");

    public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null)
    {
        switch (command)
        {
            case ChisCommand.Power:
                switch (address)
                {
                    case 0:
                        EnsurePowerMode(PowerState.Off);
                        return true;
                    case 1:
                        EnsurePowerMode(PowerState.V33);
                        return true;
                    case 2:
                        EnsurePowerMode(PowerState.V50);
                        return true;
                    default:
                        throw new NotSupportedException(ClientText.Tf("client", "bacon_vendor_unsupported",
                            "Bacon does not support WaterLink command 0x{0:X2}.", (byte)command));
                }
            case ChisCommand.PhiDiv:
                SetPowerRaw(currentPower == PowerState.Unknown ? PowerState.Off : currentPower, (byte)(address & 0x03));
                return true;
            default:
                throw new NotSupportedException(ClientText.Tf("client", "bacon_vendor_unsupported",
                    "Bacon does not support WaterLink command 0x{0:X2}.", (byte)command));
        }
    }

    // ==================== GBA (3.3V, spi_cs0) ====================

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
        EnsurePowerMode(PowerState.V33);

        int prefix = (int)(byteAddress & 1u);
        int alignedLen = buffer.Length + prefix;
        alignedLen += alignedLen & 1;
        byte[] work = alignedLen == buffer.Length ? buffer : new byte[alignedLen];

        uint curByteAddr = byteAddress - (uint)prefix;
        int offset = 0;

        while (offset < alignedLen)
        {
            ThrowIfCancelled();
            uint wordAddr = curByteAddr >> 1;
            int bytesLeftInBank = (0x10000 - (int)(wordAddr & 0xFFFF)) * 2;
            int chunkLen = Math.Min(Math.Min(alignedLen - offset, bytesLeftInBank), GbaRomChunkBytes);
            int readWords = chunkLen >> 1;

            byte[] seq = new byte[4 + 1 + 4 * readWords + 1];
            seq[0] = OptionByte0(3, true, true, true, true, true, true);
            seq[1] = (byte)(wordAddr & 0xFF);
            seq[2] = (byte)((wordAddr >> 8) & 0xFF);
            seq[3] = (byte)((wordAddr >> 16) & 0xFF);
            seq[4] = OptionByte0(0, true, true, true, false, true, true);

            byte rdLow = OptionByte0(0, true, false, true, false, false, true);
            byte rdHigh = OptionByte0(2, true, false, true, false, true, true);
            for (int i = 0; i < readWords; i++)
            {
                int pos = 5 + i * 4;
                seq[pos] = rdLow;
                seq[pos + 1] = rdHigh;
                seq[pos + 2] = 0;
                seq[pos + 3] = 0;
            }
            seq[^1] = OptionByte0(0, true, true, true, true, true, true);

            device.Transfer(Ch347ChipSelectMode.Cs1, seq, seq);

            for (int i = 0; i < readWords; i++)
            {
                int src = 5 + i * 4 + 2;
                int dst = offset + i * 2;
                work[dst] = seq[src];
                work[dst + 1] = seq[src + 1];
            }

            offset += chunkLen;
            curByteAddr += (uint)chunkLen;
            transferObserver?.Invoke(chunkLen);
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
        EnsurePowerMode(PowerState.V33);

        int offset = 0;
        uint curWordAddr = wordAddress;
        byte wrLoad = OptionByte0(2, true, true, true, false, true, true);
        byte wrLow = OptionByte0(0, true, true, true, false, true, false);
        byte wrHigh = OptionByte0(0, true, true, true, false, true, true);

        while (offset < bytes.Length)
        {
            ThrowIfCancelled();
            int wordsLeftInBank = 0x10000 - (int)(curWordAddr & 0xFFFF);
            int wordsLeft = (bytes.Length - offset) >> 1;
            int batchWords = Math.Min(Math.Min(wordsLeft, wordsLeftInBank), GbaRomChunkBytes >> 1);

            byte[] seq = new byte[4 + 1 + 5 * batchWords + 1];
            seq[0] = OptionByte0(3, true, true, true, true, true, true);
            seq[1] = (byte)(curWordAddr & 0xFF);
            seq[2] = (byte)((curWordAddr >> 8) & 0xFF);
            seq[3] = (byte)((curWordAddr >> 16) & 0xFF);
            seq[4] = OptionByte0(0, true, true, true, false, true, true);

            for (int i = 0; i < batchWords; i++)
            {
                int pos = 5 + i * 5;
                seq[pos] = wrLoad;
                seq[pos + 1] = bytes[offset + i * 2];
                seq[pos + 2] = bytes[offset + i * 2 + 1];
                seq[pos + 3] = wrLow;
                seq[pos + 4] = wrHigh;
            }
            seq[^1] = OptionByte0(0, true, true, true, true, true, true);

            device.Transfer(Ch347ChipSelectMode.Cs1, seq, Span<byte>.Empty);
            offset += batchWords * 2;
            curWordAddr += (uint)batchWords;
            transferObserver?.Invoke(batchWords * 2);
        }

        return true;
    }

    public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs)
    {
        lastError = null;
        if (commands.IsEmpty) return true;
        EnsurePowerMode(PowerState.V33);

        foreach (var (wordAddr, _) in commands)
            beforeRomWrite(wordAddr);

        byte[] seq = new byte[commands.Length * 10 + 1];
        byte cmdAddr = OptionByte0(3, true, true, true, true, true, true);
        byte csHigh = OptionByte0(0, true, true, true, true, true, true);
        byte csLow = OptionByte0(0, true, true, true, false, true, true);
        byte wrLoad = OptionByte0(2, true, true, true, false, true, true);
        byte wrLow = OptionByte0(0, true, true, true, false, true, false);
        byte wrHigh = OptionByte0(0, true, true, true, false, true, true);

        for (int i = 0; i < commands.Length; i++)
        {
            var (addr, val) = commands[i];
            int pos = i * 10;
            seq[pos + 0] = cmdAddr;
            seq[pos + 1] = (byte)(addr & 0xFF);
            seq[pos + 2] = (byte)((addr >> 8) & 0xFF);
            seq[pos + 3] = (byte)((addr >> 16) & 0xFF);
            seq[pos + 4] = csLow;
            seq[pos + 5] = wrLoad;
            seq[pos + 6] = (byte)(val & 0xFF);
            seq[pos + 7] = (byte)(val >> 8);
            seq[pos + 8] = wrLow;
            seq[pos + 9] = wrHigh;
        }
        seq[^1] = csHigh;

        device.Transfer(Ch347ChipSelectMode.Cs1, seq, Span<byte>.Empty);
        return true;
    }

    public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
    {
        lastError = null;
        if (bytes.Length == 0) return true;
        if ((byteAddress & 1u) != 0u || (bytes.Length & 1) != 0)
            throw new ArgumentException("GBA NOR program address and length must be 16-bit aligned.");
        EnsurePowerMode(PowerState.V33);

        byte cmdAddr = OptionByte0(3, true, true, true, true, true, true);
        byte csHigh = OptionByte0(0, true, true, true, true, true, true);
        byte csLow = OptionByte0(0, true, true, true, false, true, true);
        byte wrLoad = OptionByte0(2, true, true, true, false, true, true);
        byte wrLow = OptionByte0(0, true, true, true, false, true, false);
        byte wrHigh = OptionByte0(0, true, true, true, false, true, true);

        void WriteSingleCmdAt(byte[] buf, int offset, uint wordAddr, ushort data)
        {
            buf[offset + 0] = cmdAddr;
            buf[offset + 1] = (byte)(wordAddr & 0xFF);
            buf[offset + 2] = (byte)((wordAddr >> 8) & 0xFF);
            buf[offset + 3] = (byte)((wordAddr >> 16) & 0xFF);
            buf[offset + 4] = csLow;
            buf[offset + 5] = wrLoad;
            buf[offset + 6] = (byte)(data & 0xFF);
            buf[offset + 7] = (byte)(data >> 8);
            buf[offset + 8] = wrLow;
            buf[offset + 9] = wrHigh;
        }

        byte[] pollWord = new byte[2];
        int i = 0;

        while (i < bytes.Length)
        {
            ThrowIfCancelled();
            uint curByteAddr = byteAddress + (uint)i;
            uint curWordAddr = curByteAddr >> 1;

            if (bufferWriteBytes == 0)
            {
                ushort word = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i, 2));
                if (word != 0xFFFF)
                {
                    byte[] seq = new byte[41];
                    WriteSingleCmdAt(seq, 0, 0x555u, 0xAA);
                    WriteSingleCmdAt(seq, 10, 0x2AAu, 0x55);
                    WriteSingleCmdAt(seq, 20, 0x555u, 0xA0);
                    WriteSingleCmdAt(seq, 30, curWordAddr, word);
                    seq[40] = csHigh;
                    device.Transfer(Ch347ChipSelectMode.Cs1, seq, Span<byte>.Empty);

                    if (!WaitGbaRomWord(curByteAddr, word, pollWord, ProgramPollTimeoutMs))
                        return false;
                }
                i += 2;
                transferObserver?.Invoke(2);
                continue;
            }

            int pageSize = bufferWriteBytes;
            int offsetInPage = (int)(curByteAddr % (uint)pageSize);
            int writeBytes = Math.Min(bytes.Length - i, pageSize - offsetInPage);
            writeBytes &= ~1;
            if (writeBytes == 0) writeBytes = 2;
            int writeWords = writeBytes >> 1;

            // 严格对齐 CartAdapter_bacon.cs 的 57 + 5 * writeWords 字节单帧序列
            byte[] bufSeq = new byte[57 + 5 * writeWords];
            WriteSingleCmdAt(bufSeq, 0, 0x555u, 0xAA);
            WriteSingleCmdAt(bufSeq, 10, 0x2AAu, 0x55);
            WriteSingleCmdAt(bufSeq, 20, curWordAddr, 0x25);
            WriteSingleCmdAt(bufSeq, 30, curWordAddr, (ushort)(writeWords - 1));

            bufSeq[40] = cmdAddr;
            bufSeq[41] = (byte)(curWordAddr & 0xFF);
            bufSeq[42] = (byte)((curWordAddr >> 8) & 0xFF);
            bufSeq[43] = (byte)((curWordAddr >> 16) & 0xFF);
            bufSeq[44] = csLow;
            for (int w = 0; w < writeWords; w++)
            {
                int pos = 45 + w * 5;
                bufSeq[pos + 0] = wrLoad;
                bufSeq[pos + 1] = bytes[i + w * 2];
                bufSeq[pos + 2] = bytes[i + w * 2 + 1];
                bufSeq[pos + 3] = wrLow;
                bufSeq[pos + 4] = wrHigh;
            }
            int tail = 45 + writeWords * 5;
            bufSeq[tail] = csHigh;
            WriteSingleCmdAt(bufSeq, tail + 1, curWordAddr, 0x29);
            bufSeq[tail + 11] = csHigh;

            device.Transfer(Ch347ChipSelectMode.Cs1, bufSeq, Span<byte>.Empty);

            ushort lastWord = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i + writeBytes - 2, 2));
            if (!WaitGbaRomWord(curByteAddr + (uint)writeBytes - 2, lastWord, pollWord, ProgramPollTimeoutMs))
                return false;

            i += writeBytes;
            transferObserver?.Invoke(writeBytes);
        }

        return true;
    }

    private bool WaitGbaRomWord(uint byteAddress, ushort expected, byte[] pollWord, int timeoutMs)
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
                try { TryWriteGbaNorCommands([(0u, 0xF0)], timeoutMs); } catch { }
                lastError = ClientText.Tf("client", "bacon_program_timeout",
                    "NOR program timeout at 0x{0:X6} (got 0x{1:X4}, expected 0x{2:X4}).",
                    byteAddress, actual, expected);
                return false;
            }
        }
    }

    public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        lastError = null;
        if (bytes.Length == 0) return true;
        EnsurePowerMode(PowerState.V33);

        byte b0 = OptionByte0(3, true, true, false, true, true, true);
        byte b4 = OptionByte0(0, true, true, false, true, true, false);
        byte b5 = OptionByte0(0, true, true, true, true, true, true);

        int offset = 0;
        while (offset < bytes.Length)
        {
            ThrowIfCancelled();
            int batch = Math.Min(bytes.Length - offset, GbaRamChunkBytes);
            byte[] seq = new byte[batch * 6];
            for (int i = 0; i < batch; i++)
            {
                ushort addr = (ushort)(byteAddress + (uint)(offset + i));
                int pos = i * 6;
                seq[pos + 0] = b0;
                seq[pos + 1] = (byte)(addr & 0xFF);
                seq[pos + 2] = (byte)(addr >> 8);
                seq[pos + 3] = bytes[offset + i];
                seq[pos + 4] = b4;
                seq[pos + 5] = b5;
            }
            device.Transfer(Ch347ChipSelectMode.Cs1, seq, Span<byte>.Empty);
            offset += batch;
            transferObserver?.Invoke(batch);
        }
        return true;
    }

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        lastError = null;
        if (buffer.Length == 0) return true;
        EnsurePowerMode(PowerState.V33);

        byte b0 = OptionByte0(2, false, true, false, true, true, true);
        byte b3 = OptionByte0(0, false, true, false, true, false, true);
        byte b4 = OptionByte0(3, false, true, true, true, true, true);

        int offset = 0;
        while (offset < buffer.Length)
        {
            ThrowIfCancelled();
            int batch = Math.Min(buffer.Length - offset, GbaRamChunkBytes);
            byte[] seq = new byte[batch * 8];
            for (int i = 0; i < batch; i++)
            {
                ushort addr = (ushort)(byteAddress + (uint)(offset + i));
                byte al = (byte)(addr & 0xFF);
                byte ah = (byte)(addr >> 8);
                int pos = i * 8;
                seq[pos + 0] = b0;
                seq[pos + 1] = al;
                seq[pos + 2] = ah;
                seq[pos + 3] = b3;
                seq[pos + 4] = b4;
                seq[pos + 5] = al;
                seq[pos + 6] = ah;
                seq[pos + 7] = 0;
            }
            device.Transfer(Ch347ChipSelectMode.Cs1, seq, seq);
            for (int i = 0; i < batch; i++)
                buffer[offset + i] = seq[i * 8 + 7];
            offset += batch;
            transferObserver?.Invoke(batch);
        }
        return true;
    }

    public bool TryProgramFlashSave(uint byteAddress, byte[] data)
    {
        lastError = null;
        if (data.Length == 0) return true;
        EnsurePowerMode(PowerState.V33);

        byte bAddr = OptionByte0(3, true, true, false, true, true, true);
        byte bWrLow = OptionByte0(0, true, true, false, true, true, false);
        byte bWrHigh = OptionByte0(0, true, true, false, true, true, true);
        byte bRelease = OptionByte0(0, true, true, true, true, true, true);

        byte[] seq = new byte[24];
        seq[0] = bAddr; seq[1] = 0x55; seq[2] = 0x55; seq[3] = 0xAA; seq[4] = bWrLow; seq[5] = bWrHigh;
        seq[6] = bAddr; seq[7] = 0xAA; seq[8] = 0x2A; seq[9] = 0x55; seq[10] = bWrLow; seq[11] = bWrHigh;
        seq[12] = bAddr; seq[13] = 0x55; seq[14] = 0x55; seq[15] = 0xA0; seq[16] = bWrLow; seq[17] = bWrHigh;
        seq[18] = bAddr; seq[22] = bWrLow; seq[23] = bRelease;

        byte[] poll = new byte[1];
        for (int i = 0; i < data.Length; i++)
        {
            ThrowIfCancelled();
            uint addr = byteAddress + (uint)i;
            byte val = data[i];
            seq[19] = (byte)(addr & 0xFF);
            seq[20] = (byte)((addr >> 8) & 0xFF);
            seq[21] = val;
            device.Transfer(Ch347ChipSelectMode.Cs1, seq, Span<byte>.Empty);

            long startedAt = Stopwatch.GetTimestamp();
            while (true)
            {
                ThrowIfCancelled();
                if (!TryReadRam(addr, poll, FlashSavePollTimeoutMs)) return false;
                if (poll[0] == val) break;
                if (Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds >= FlashSavePollTimeoutMs)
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

    // ==================== GB / GBC (5V, spi_cs0+1 高速 ad_incr) ====================

    public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        lastError = null;
        if (bytes.Length == 0) return true;
        EnsurePowerMode(PowerState.V50);

        byte bSetup = OptionByte2(3, true, true, false, false, true, true);
        byte bLoad = OptionByte2(1, true, true, false, false, true, true);
        byte bWrLow = OptionByte2(0, true, true, false, false, true, false);
        byte bWrHighIncr = OptionByte2(0, true, true, true, true, true, true);

        int offset = 0;
        while (offset < bytes.Length)
        {
            ThrowIfCancelled();
            int batch = Math.Min(bytes.Length - offset, GbcWriteChunkBytes);
            ushort addr = (ushort)(byteAddress + (uint)offset);
            byte[] seq = new byte[4 + 4 * batch];
            seq[0] = bSetup;
            seq[1] = 0;
            seq[2] = (byte)(addr & 0xFF);
            seq[3] = (byte)(addr >> 8);
            for (int i = 0; i < batch; i++)
            {
                int pos = 4 + i * 4;
                seq[pos + 0] = bLoad;
                seq[pos + 1] = bytes[offset + i];
                seq[pos + 2] = bWrLow;
                seq[pos + 3] = bWrHighIncr;
            }
            device.Transfer(Ch347ChipSelectMode.Cs1AndCs2, seq, Span<byte>.Empty);
            offset += batch;
            transferObserver?.Invoke(batch);
        }
        return true;
    }

    public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        lastError = null;
        if (buffer.Length == 0) return true;
        EnsurePowerMode(PowerState.V50);

        byte bSetup = OptionByte2(3, false, true, false, false, true, true);
        byte bRdLow = OptionByte2(0, false, true, false, false, false, true);
        byte bRdHighIncr = OptionByte2(1, false, true, true, true, true, true);

        int offset = 0;
        while (offset < buffer.Length)
        {
            ThrowIfCancelled();
            int batch = Math.Min(buffer.Length - offset, GbcReadChunkBytes);
            ushort addr = (ushort)(byteAddress + (uint)offset);
            byte[] seq = new byte[4 + 3 * batch];
            seq[0] = bSetup;
            seq[1] = 0;
            seq[2] = (byte)(addr & 0xFF);
            seq[3] = (byte)(addr >> 8);
            for (int i = 0; i < batch; i++)
            {
                int pos = 4 + i * 3;
                seq[pos + 0] = bRdLow;
                seq[pos + 1] = bRdHighIncr;
                seq[pos + 2] = 0;
            }
            device.Transfer(Ch347ChipSelectMode.Cs1AndCs2, seq, seq);
            for (int i = 0; i < batch; i++)
                buffer[offset + i] = seq[4 + i * 3 + 2];
            offset += batch;
            transferObserver?.Invoke(batch);
        }
        return true;
    }

    public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
    {
        lastError = null;
        if (bytes.Length == 0) return true;
        EnsurePowerMode(PowerState.V50);

        byte[] poll = new byte[1];
        int i = 0;

        if (bufferWriteBytes == 0)
        {
            byte bAddr = OptionByte0(3, true, true, true, false, true, true);
            byte bWrLow = OptionByte0(0, true, true, true, false, true, false);
            byte bRelease = OptionByte0(0, true, true, true, true, true, true);

            byte[] seq = new byte[24];
            seq[0] = bAddr; seq[1] = 0xAA; seq[2] = 0x0A; seq[3] = 0xAA; seq[4] = bWrLow; seq[5] = bRelease;
            seq[6] = bAddr; seq[7] = 0x55; seq[8] = 0x05; seq[9] = 0x55; seq[10] = bWrLow; seq[11] = bRelease;
            seq[12] = bAddr; seq[13] = 0xAA; seq[14] = 0x0A; seq[15] = 0xA0; seq[16] = bWrLow; seq[17] = bRelease;
            seq[18] = bAddr; seq[22] = bWrLow; seq[23] = bRelease;

            while (i < bytes.Length)
            {
                ThrowIfCancelled();
                uint addr = byteAddress + (uint)i;
                byte val = bytes[i];
                if (val != 0xFF)
                {
                    seq[19] = (byte)(addr & 0xFF);
                    seq[20] = (byte)((addr >> 8) & 0xFF);
                    seq[21] = val;
                    device.Transfer(Ch347ChipSelectMode.Cs1, seq, Span<byte>.Empty);

                    if (!WaitGbcByte(addr, val, poll, ProgramPollTimeoutMs))
                        return false;
                }
                i++;
                transferObserver?.Invoke(1);
            }
            return true;
        }

        // 高速 OptionByte2 多字节 Buffer 编程（25 + 3 * writeLen 字节）
        byte c2WrLow = OptionByte2(3, true, true, false, false, true, false);
        byte c2LoadLow = OptionByte2(1, true, true, false, false, true, false);
        byte c2Release = OptionByte2(0, true, true, false, true, true, true);
        byte c2Incr = OptionByte2(0, true, true, true, false, true, true);

        // 协议计数位宽仅 8 bit（0..255 对应 1..256 字节），必须在传输层强钳制。
        int effectiveBufferBytes = Math.Min((int)bufferWriteBytes, 256);

        while (i < bytes.Length)
        {
            ThrowIfCancelled();
            uint curAddr = byteAddress + (uint)i;
            int offsetInPage = (int)(curAddr % (uint)effectiveBufferBytes);
            int writeLen = Math.Min(bytes.Length - i, effectiveBufferBytes - offsetInPage);
            if (writeLen <= 0) writeLen = 1;

            byte al = (byte)(curAddr & 0xFF);
            byte ah = (byte)((curAddr >> 8) & 0xFF);

            byte[] seq = new byte[25 + 3 * writeLen];
            seq[0] = c2WrLow; seq[1] = 0xAA; seq[2] = 0xAA; seq[3] = 0x0A; seq[4] = c2Release;
            seq[5] = c2WrLow; seq[6] = 0x55; seq[7] = 0x55; seq[8] = 0x05; seq[9] = c2Release;
            seq[10] = c2WrLow; seq[11] = 0x25; seq[12] = al; seq[13] = ah; seq[14] = c2Release;
            seq[15] = c2WrLow; seq[16] = (byte)(writeLen - 1); seq[17] = al; seq[18] = ah; seq[19] = c2Release;
            for (int w = 0; w < writeLen; w++)
            {
                int pos = 20 + 3 * w;
                seq[pos + 0] = c2LoadLow;
                seq[pos + 1] = bytes[i + w];
                seq[pos + 2] = c2Incr;
            }
            int tail = 20 + 3 * writeLen;
            seq[tail + 0] = c2WrLow;
            seq[tail + 1] = 0x29;
            seq[tail + 2] = al;
            seq[tail + 3] = ah;
            seq[tail + 4] = c2Release;

            device.Transfer(Ch347ChipSelectMode.Cs1AndCs2, seq, Span<byte>.Empty);

            byte expectedLast = bytes[i + writeLen - 1];
            if (!WaitGbcByte(curAddr + (uint)writeLen - 1, expectedLast, poll, ProgramPollTimeoutMs))
                return false;

            i += writeLen;
            transferObserver?.Invoke(writeLen);
        }

        return true;
    }

    private bool WaitGbcByte(uint byteAddress, byte expected, byte[] poll, int timeoutMs)
    {
        long startedAt = Stopwatch.GetTimestamp();
        while (true)
        {
            ThrowIfCancelled();
            if (!TryReadGbc(byteAddress, poll, timeoutMs))
                return false;
            if (poll[0] == expected)
                return true;
            if (Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds >= timeoutMs)
            {
                try { TryWriteGbc(0x0000, [0xF0], timeoutMs); } catch { }
                lastError = ClientText.Tf("client", "bacon_program_timeout",
                    "NOR program timeout at 0x{0:X6} (got 0x{1:X4}, expected 0x{2:X4}).",
                    byteAddress, poll[0], expected);
                return false;
            }
        }
    }

    // ==================== 官方卡带存档与复位 ====================

    public void ResetGbcMbc()
    {
        EnsurePowerMode(PowerState.V50);
        ReadOnlySpan<byte> pwrKeep = [OptionByte1(true, true, false, true, currentPhiDiv)];
        ReadOnlySpan<byte> resetLow = [OptionByte0(0, false, false, false, true, true, true)];
        ReadOnlySpan<byte> resetHigh = [OptionByte0(0, false, false, true, true, true, true)];
        device.Transfer(Ch347ChipSelectMode.Cs2, pwrKeep, Span<byte>.Empty);
        device.Transfer(Ch347ChipSelectMode.Cs1, resetLow, Span<byte>.Empty);
        delayAction(10);
        device.Transfer(Ch347ChipSelectMode.Cs1, resetHigh, Span<byte>.Empty);
        delayAction(10);
    }

    public void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination) =>
        Saves.ReadGbaEeprom(is64K, startBlock, destination);
    public void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data) =>
        Saves.WriteGbaEeprom(is64K, startBlock, data);
    public void WriteGbaAtmelSavePage(uint address, byte[] data) => Saves.WriteGbaAtmelSavePage(address, data);
    public void BeginGbaDacsWrite() { }
    public void ProgramGbaDacs(uint address, byte[] data) => Saves.ProgramGbaDacs(address, data);
    public void EndGbaDacsWrite() { }
    public void ReadGbcMbc7Eeprom(uint address, byte[] destination) => Saves.ReadGbcMbc7Eeprom(address, destination);
    public void WriteGbcMbc7Eeprom(uint address, byte[] data) => Saves.WriteGbcMbc7Eeprom(address, data);
    public void BeginGbcMbc6FlashWrite() { }
    public void WriteGbcMbc6FlashBlock(uint address, byte[] data) => Saves.WriteGbcMbc6FlashBlock(address, data);

    public void ConfigureFlashGbxBus(bool isDmg, double voltageVolts, string writePin)
    {
        FlashGbxBusPrimitives.ValidateWritePin(writePin, FlashGbxWritePinSupport.WrOnly, Programmer?.DisplayName(null) ?? "Beggar Bacon");
        EnsurePowerMode(voltageVolts >= 4.0 ? PowerState.V50 : PowerState.V33);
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
        // 标准 AMD 0xAAA/0x555 序列直接走 Bacon 高速单帧路径；Intel/Sharp/非标序列交回通用执行器。
        var profile = FlashGbxProgrammerProfile.BeggarBacon;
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
        EnsurePowerMode(PowerState.Off);
        delayAction(150);
        EnsurePowerMode(voltageVolts >= 4.0 ? PowerState.V50 : PowerState.V33);
    }
}
