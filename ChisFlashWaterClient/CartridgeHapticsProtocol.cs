using System.Buffers.Binary;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>1.2L CFD8_MAILBOX 最小硬件总线抽象（供真实串口协议与离线仿真共用）。</summary>
internal interface ICfd8MailboxBus
{
    void WriteRomWords(uint wordAddress, ReadOnlySpan<ushort> words);
    void ReadRam(uint byteAddress, Span<byte> buffer);
    void DelayMs(int milliseconds, CancellationToken cancellationToken);
    void MarkWriteActivity();
}

/// <summary>1.2L 诊断窗口（0xFF00A0=0xCFD8，读 SRAM 0xFFC0..0xFFE7）40 字节状态快照。</summary>
internal readonly record struct Cfd8Status(
    bool Supported,
    string MagicHex,
    uint Motor,
    uint Mailbox,
    uint Legacy,
    uint Ack,
    uint Token,
    uint Result,
    uint Crc,
    uint MaskLow,
    uint LogicSlots)
{
    internal byte MotorState => (byte)(Motor & 0xFF);
    internal byte DriverStatus => (byte)((Motor >> 8) & 0xFF);
    internal byte Register => (byte)((Motor >> 16) & 0xFF);
    internal byte Rtp => (byte)((Motor >> 24) & 0x7F);
    internal bool Ready => (Motor & 0x8000_0000u) != 0;
    internal int SlotCapacity => LogicSlots == HapticBankCodec.MaxSlots ? HapticBankCodec.MaxSlots : HapticBankCodec.LegacySlotCount;
}

/// <summary>1.2L 震感库查询结果（30 槽或 50 槽完整占用掩码）。</summary>
internal readonly record struct HapticLibraryStatus(
    Cfd8Status Raw,
    int Capacity,
    ulong FullMask)
{
    internal int OccupiedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Capacity; i++)
                if (((FullMask >> i) & 1UL) != 0) count++;
            return count;
        }
    }
}

/// <summary>
/// ChisFlash 1.2L CFD8_MAILBOX 独立震感库总线传输协议。
/// 严格对齐 firmware/logic/cart_features.v、haptics_service.c 及 web/serial.js、direct-flash.js。
/// </summary>
internal static class CartridgeHapticsProtocol
{
    internal const uint DiagWindowWordAddress = 0xFF00A0;
    internal const uint PlayIdWordAddress = 0xFF00B0;
    internal const uint UploadBeginWordAddress = 0xFF00C0;
    internal const uint DiagRamByteAddress = 0xFFC0;
    internal const ushort DiagExtendedKey = 0xCFD8;
    internal const ushort StopPlayKey = 0xA500;
    internal const ushort UploadIndexPrefix = 0xD800;

    internal const int StatusLengthBytes = 40;
    internal const int DefaultPollIntervalMs = 20;
    internal const int WordAckTimeoutMs = 4000;
    internal const int CommitAckTimeoutMs = 20000;

    internal static void Stop(WaterDeviceProtocol protocol) => Stop(new WaterCfd8MailboxBus(protocol));

    internal static void Stop(ICfd8MailboxBus bus) => bus.WriteRomWords(PlayIdWordAddress, [StopPlayKey]);

    internal static void CloseWindow(ICfd8MailboxBus bus) => bus.WriteRomWords(DiagWindowWordAddress, [0]);

    internal static Cfd8Status ReadStatus(WaterDeviceProtocol protocol, bool closeWindow = true) =>
        ReadStatus(new WaterCfd8MailboxBus(protocol), closeWindow);

    internal static Cfd8Status ReadStatus(ICfd8MailboxBus bus, bool closeWindow = true)
    {
        bus.WriteRomWords(DiagWindowWordAddress, [DiagExtendedKey]);
        Span<byte> buf = stackalloc byte[StatusLengthBytes];
        bus.ReadRam(DiagRamByteAddress, buf);
        if (closeWindow) bus.WriteRomWords(DiagWindowWordAddress, [0]);

        bool supported = buf[0] == 0x43 && buf[1] == 0x46 && buf[2] == 0x44 && buf[3] == 0x38; // "CFD8"
        string magicHex = Convert.ToHexString(buf[..4]);
        if (!supported)
            return new Cfd8Status(false, magicHex, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        return new Cfd8Status(
            Supported: true,
            MagicHex: magicHex,
            Motor: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4)),
            Mailbox: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4)),
            Legacy: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4)),
            Ack: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(16, 4)),
            Token: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(20, 4)),
            Result: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(24, 4)),
            Crc: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(28, 4)),
            MaskLow: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(32, 4)),
            LogicSlots: BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(36, 4)));
    }

    internal static HapticLibraryStatus QueryLibraryStatus(WaterDeviceProtocol protocol, CancellationToken ct = default) =>
        QueryLibraryStatus(new WaterCfd8MailboxBus(protocol), ct);

    /// <summary>查询完整槽位占用掩码（50 槽会发送 CFD9 op=6/id=5 查询，短暂中断震动输出）。</summary>
    internal static HapticLibraryStatus QueryLibraryStatus(ICfd8MailboxBus bus, CancellationToken ct = default)
    {
        var s = ReadStatus(bus, closeWindow: true);
        if (!s.Supported)
            return new HapticLibraryStatus(s, HapticBankCodec.LegacySlotCount, 0);
        if (s.LogicSlots != HapticBankCodec.MaxSlots)
            return new HapticLibraryStatus(s, HapticBankCodec.LegacySlotCount, s.MaskLow);

        uint token = NextToken();
        byte[] req = HapticBankCodec.BuildDebugQueryRequest(6, 5, token);
        try
        {
            var done = SendRequest(bus, req, s, token, null, ct);
            if (done.Token != token || (done.Result & 0xFFFFFF) != ((6u << 16) | (5u << 8) | 1u) || done.Crc > 0x3FFFFu)
                throw new IOException(ClientText.Tf("client", "haptic_err_cap_mismatch", "50-slot status mismatch (result=0x{0:X6}, high=0x{1:X}).", done.Result, done.Crc));
            ulong fullMask = done.MaskLow | ((ulong)done.Crc << 32);
            return new HapticLibraryStatus(done, HapticBankCodec.MaxSlots, fullMask);
        }
        finally
        {
            try { CloseWindow(bus); } catch { /* 断开时保留原异常 */ }
        }
    }

    internal static void WriteBank(
        WaterDeviceProtocol protocol,
        IReadOnlyList<HapticSlot?> slots,
        Action<int, int, int, int>? progress = null,
        CancellationToken ct = default) =>
        WriteBank(new WaterCfd8MailboxBus(protocol), slots, progress, ct);

    /// <summary>
    /// 将震感库逐槽通过 CFD8_MAILBOX 写入卡带 SPI 震感区（不碰 ROM / 存档）。
    /// progress 参数：(currentSlot, totalSlots, currentWord, totalWords)
    /// </summary>
    internal static void WriteBank(
        ICfd8MailboxBus bus,
        IReadOnlyList<HapticSlot?> slots,
        Action<int, int, int, int>? progress = null,
        CancellationToken ct = default)
    {
        if (slots.Count == 0 || slots.Count > HapticBankCodec.MaxSlots)
            throw new ArgumentOutOfRangeException(nameof(slots), ClientText.Tf("client", "haptic_err_bank_count", "Haptic bank must contain 1-{0} slots (got {1}).", HapticBankCodec.MaxSlots, slots.Count));

        bus.MarkWriteActivity();
        Stop(bus);
        var state = ReadStatus(bus, closeWindow: false);
        if (!state.Supported)
        {
            try { CloseWindow(bus); } catch { }
            throw new IOException(ClientText.Tf("client", "haptic_err_unsupported", "Cartridge did not return CFD8 magic (got {0}). Confirm 1.2L firmware.", state.MagicHex));
        }

        int capacity = Math.Max(slots.Count, state.SlotCapacity);
        if (slots.Count > HapticBankCodec.LegacySlotCount && state.LogicSlots != HapticBankCodec.MaxSlots)
        {
            try { CloseWindow(bus); } catch { }
            throw new IOException(ClientText.T("client", "haptic_err_need_50slot_fw", "This bank exceeds 30 slots and requires 50-slot 1.2L firmware."));
        }

        try
        {
            progress?.Invoke(0, capacity, 0, 32);
            for (int i = 0; i < capacity; i++)
            {
                ct.ThrowIfCancellationRequested();
                int slotId = i + 1;
                HapticSlot? slot = i < slots.Count ? slots[i] : null;
                uint token = NextToken();
                byte[] request = HapticBankCodec.BuildUploadRequest(slotId, slot, token);

                state = SendRequest(bus, request, state, token, (w, total) => progress?.Invoke(slotId, capacity, w, total), ct);
                byte code = (byte)(state.Result & 0xFF);
                if (code != 1)
                    throw new IOException(DescribeResultError(slotId, code));
                progress?.Invoke(slotId, capacity, 32, 32);
            }
        }
        finally
        {
            try { CloseWindow(bus); } catch { /* 保留原始写入异常 */ }
        }
    }

    internal static Cfd8Status SendRequest(
        ICfd8MailboxBus bus,
        ReadOnlySpan<byte> request64,
        Cfd8Status initialState,
        uint expectedToken,
        Action<int, int>? onWordProgress,
        CancellationToken ct)
    {
        if (request64.Length != HapticBankCodec.RequestLengthBytes)
            throw new ArgumentException("CFD8 request must be 64 bytes.", nameof(request64));

        var s = initialState;
        for (int i = 0; i < 32; i++)
        {
            ct.ThrowIfCancellationRequested();
            uint before = s.Mailbox;
            uint command = (uint)((i << 8) | 0x20);
            ushort word = BinaryPrimitives.ReadUInt16LittleEndian(request64.Slice(i * 2, 2));
            bus.WriteRomWords(UploadBeginWordAddress, [(ushort)(UploadIndexPrefix | i), word]);

            int timeoutMs = i == 31 ? CommitAckTimeoutMs : WordAckTimeoutMs;
            int waited = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                s = ReadStatus(bus, closeWindow: false);
                if (!s.Supported)
                    throw new IOException(ClientText.Tf("client", "haptic_err_lost_diag", "Lost CFD8 response during upload (slot word {0}/32, magic {1}).", i + 1, s.MagicHex));

                bool matched = s.Mailbox != before && (s.Mailbox & 0xFFFFu) == command;
                if (matched)
                {
                    if (i > 0 && s.Token == 0 && s.Result == 5)
                        throw new IOException(ClientText.Tf("client", "haptic_err_order", "Cartridge reported upload order error at word {0}/32.", i + 1));
                    if (s.Ack == s.Mailbox)
                        break;
                }

                if (waited >= timeoutMs)
                    throw new TimeoutException(ClientText.Tf("client", "haptic_err_ack_timeout", "Timed out waiting for MCU ACK on word {0}/32.", i + 1));

                bus.DelayMs(DefaultPollIntervalMs, ct);
                waited += DefaultPollIntervalMs;
            }
            onWordProgress?.Invoke(i + 1, 32);
        }

        if (expectedToken != 0 && s.Token != expectedToken)
            throw new IOException(ClientText.Tf("client", "haptic_err_token_mismatch", "MCU completion token mismatch (expected 0x{0:X8}, got 0x{1:X8}).", expectedToken, s.Token));
        return s;
    }

    internal static string DescribeResultError(int slotId, byte code) => code switch
    {
        2 => ClientText.Tf("client", "haptic_err_res_invalid", "Slot #{0} rejected: invalid parameters or CRC (code 2).", slotId),
        3 => ClientText.Tf("client", "haptic_err_res_no_spi", "Slot #{0} rejected: SPI haptic storage unavailable (code 3).", slotId),
        4 => ClientText.Tf("client", "haptic_err_res_write_fail", "Slot #{0} failed: SPI flash write or verify failed (code 4).", slotId),
        5 => ClientText.Tf("client", "haptic_err_res_order", "Slot #{0} failed: upload word order error (code 5).", slotId),
        _ => ClientText.Tf("client", "haptic_err_res_other", "Slot #{0} failed with MCU result code {1}.", slotId, code),
    };

    private static uint NextToken()
    {
        uint t = (uint)Random.Shared.Next(1, int.MaxValue);
        return t == 0 ? 1u : t;
    }

    private sealed class WaterCfd8MailboxBus(WaterDeviceProtocol protocol) : ICfd8MailboxBus
    {
        public void WriteRomWords(uint wordAddress, ReadOnlySpan<ushort> words)
        {
            byte[] bytes = new byte[words.Length * 2];
            for (int i = 0; i < words.Length; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2, 2), words[i]);
            if (!protocol.TryWriteRom(wordAddress, bytes, 2000))
                throw new IOException(ClientText.Tf("client", "haptic_err_bus_write", "Failed to write CFD8 word address 0x{0:X6}: {1}", wordAddress, protocol.DescribeLastAckFailure()));
        }

        public void ReadRam(uint byteAddress, Span<byte> buffer)
        {
            byte[] tmp = new byte[buffer.Length];
            if (!protocol.TryReadRam(byteAddress, tmp, 2000))
                throw new IOException(ClientText.Tf("client", "haptic_err_bus_read", "Failed to read CFD8 window 0x{0:X4}: {1}", byteAddress, protocol.DescribeLastAckFailure()));
            tmp.CopyTo(buffer);
        }

        public void DelayMs(int milliseconds, CancellationToken cancellationToken)
        {
            if (milliseconds <= 0) return;
            if (cancellationToken.CanBeCanceled)
            {
                if (cancellationToken.WaitHandle.WaitOne(milliseconds))
                    throw new OperationCanceledException(cancellationToken);
                return;
            }
            Thread.Sleep(milliseconds);
        }

        public void MarkWriteActivity() => protocol.MarkWriteActivity();
    }
}
