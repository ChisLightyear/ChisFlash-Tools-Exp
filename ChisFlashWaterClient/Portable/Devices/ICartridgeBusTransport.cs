using ChisFlashWaterClient.Programmers;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

// 软件存档协议只依赖总线原语，无需串口、会话或设备发现。
internal interface IChisSaveBus
{
    bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs);
    bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs);
    bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs);
    bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs);
    bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs);
    bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs);
    bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs);
    string DescribeLastAckFailure();
}

internal interface ICartridgeBusTransport : IChisSaveBus
{
    ProgrammerModule? Programmer { get; }
    int FirmwareVersion => 0;
    bool SupportsGbaEeprom => false;
    bool SupportsGbaAtmelFlash => false;
    bool SupportsGbaDacsWrite => false;
    bool SupportsGbcMbc7Eeprom => false;
    bool SupportsGbcMbc6FlashWrite => false;
    bool SupportsCameraLiveView => false;
    bool SupportsWaterLinkCommands => false;
    bool FramUsesRam => true;
    bool DefersCartPowerOn => false;
    byte? LastAckByte => null;
    bool LastAckTimedOut => false;
    IDisposable BeginCleanupScope() => NoOpDisposable.Instance;
    string IChisSaveBus.DescribeLastAckFailure() => ClientText.T("client", "bus_ack_failed", "ACK failed");

    bool TryReadLegacyNorId(out byte[] id, int timeoutMs);
    bool TryEraseLegacyRomChip(int timeoutMs) => TryWriteGbaNorCommands([
        (0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x80),
        (0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x10),
    ], timeoutMs);
    bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs);
    bool TryProgramFlashSave(uint byteAddress, byte[] data);
    bool TryReadFramSave(uint byteAddress, byte[] buffer) => TryReadRam(byteAddress, buffer, Timeout.Infinite);
    bool TryWriteFramSave(uint byteAddress, byte[] data) => TryWriteRam(byteAddress, data, Timeout.Infinite);
    bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs);
    bool WriteLegacyRomBucket(int bucket, int timeout) =>
        TryWriteRam(2, [(byte)(((bucket / 8) & 0x0f) << 4)], timeout) &&
        TryWriteRam(3, [(byte)(0x40 | ((bucket % 8) << 3))], timeout);
    void WriteGbcSramByte(uint address, byte value)
    {
        if (!TryWriteGbc(address, [value], 2000)) throw new IOException(DescribeLastAckFailure());
    }
    void ResetGbcMbc() { }
    void SetGbCsPulse(bool readPulse, bool writePulse) { }

    private static NotSupportedException Unsupported(string key) => new(ClientText.T("client", key, key));
    void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination) => throw Unsupported("official_eeprom_lk_only");
    void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data) => throw Unsupported("official_eeprom_lk_only");
    void WriteGbaAtmelSavePage(uint address, byte[] data) => throw Unsupported("official_atmel_lk");
    void BeginGbaDacsWrite() => throw Unsupported("official_dacs_lk");
    void ProgramGbaDacs(uint address, byte[] data) => throw Unsupported("official_dacs_lk");
    void EndGbaDacsWrite() => throw Unsupported("official_dacs_lk");
    void ReadGbcMbc7Eeprom(uint address, byte[] destination) => throw Unsupported("official_mbc7_lk_only");
    void WriteGbcMbc7Eeprom(uint address, byte[] data) => throw Unsupported("official_mbc7_lk_only");
    void BeginGbcMbc6FlashWrite() => throw Unsupported("official_mbc6_lk_only");
    void WriteGbcMbc6FlashBlock(uint address, byte[] data) => throw Unsupported("official_mbc6_lk_only");

    void ToggleClock(uint pulses, byte frequencyMhz) => throw new NotSupportedException(CameraText.Get("clock"));
    Action BeginCamera() => throw new NotSupportedException(CameraText.Get("requires"));
    byte[] ReadCameraRamNoCsPulse(uint address, int length) => throw new NotSupportedException(CameraText.Get("requires"));
    void WriteCameraRamNoCsPulse(uint address, byte[] data) => throw new NotSupportedException(CameraText.Get("requires"));
    bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null);

    bool SupportsFlashGbxProtocol => false;
    bool SupportsFlashGbxAudioWritePin => false;
    int FlashGbxMaxReadChunkBytes => 32 * 1024;
    void ConfigureFlashGbxBus(bool isDmg, double voltageVolts, string writePin) =>
        throw new NotSupportedException(ClientText.T("client", "fgbx_prog_unsupported",
            "This programmer does not support FlashGBX custom config read/write."));
    void WriteFlashGbxBusCommands(bool isDmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel) =>
        throw new NotSupportedException(ClientText.T("client", "fgbx_prog_unsupported",
            "This programmer does not support FlashGBX custom config read/write."));
    bool TryProgramFlashGbxChunk(bool isDmg, FlashGbxConfig config, uint startAddress, byte[] data, int bufferSize, bool useBufferWrite, CancellationToken cancellationToken) =>
        false;
    void PowerCycleFlashGbxCart(bool isDmg, double voltageVolts) { }

    void Close();
}

internal sealed class NoOpDisposable : IDisposable
{
    public static readonly NoOpDisposable Instance = new();
    public void Dispose() { }
}
