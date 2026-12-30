using System.IO.Ports;
using ChisFlashWaterClient.Programmers;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal sealed class GbLinkBusTransport(ISerialLink port, Action<int>? observer) : ICartridgeBusTransport
{
    public ProgrammerModule Programmer => ProgrammerModules.GbLink;
    internal GbLinkCartTransport? Gba { get; private set; }
    internal GbLinkGbcTransport? Gbc { get; private set; }

    private GbLinkSession OpenPort(int readTimeout)
    {
        port.BaudRate = 115200;
        port.ReadTimeout = readTimeout;
        port.WriteTimeout = 3000;
        port.DtrEnable = true;
        port.Open();
        return new GbLinkSession(port.BaseStream);
    }

    internal void BootGbc() => OpenPort(3000).BootGbc();

    internal void OpenGbc(int capacity)
    {
        var agent = new GbLinkGbcTransport(OpenPort(5000), observer) { UseMbcx = capacity == 0x2000000 };
        agent.Connect();
        Gbc = agent;
    }

    internal bool OpenGba(bool allowMultiboot)
    {
        var session = OpenPort(3000);
        bool booted = session.Configure(allowMultiboot);
        Gba = new GbLinkCartTransport(session, observer);
        return booted;
    }

    public void Close()
    {
        if (Gbc is not { } agent) return;
        Gbc = null;
        // 返回菜单失败时保留原操作的结果。
        try { agent.Disconnect(); }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) { }
    }

    private static NotSupportedException Unsupported(byte opcode) =>
        new(ClientText.Tf("client", "gblink_unsupported", "GB-Link does not support command 0x{0:X2}.", opcode));

    public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address, byte[]? data, byte[]? response) =>
        throw Unsupported((byte)command);

    public bool WriteLegacyRomBucket(int bucket, int timeout) => (Gba ?? throw Unsupported(0xF7)).SelectBucket(bucket);
    public bool TryReadLegacyNorId(out byte[] id, int timeoutMs)
    {
        id = (Gba ?? throw Unsupported(0xF0)).ReadNorId();
        return true;
    }

    public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs)
    {
        (Gba ?? throw Unsupported(0xF5)).WriteRom(wordAddress, bytes);
        return true;
    }

    public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        (Gba ?? throw Unsupported(0xF6)).Read(false, byteAddress, buffer);
        return true;
    }

    public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs)
    {
        (Gba ?? throw Unsupported(0xF5)).WriteNorCommands(commands);
        return true;
    }

    public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
    {
        (Gba ?? throw Unsupported(0xF4)).ProgramRom(byteAddress, bytes, bufferWriteBytes);
        return true;
    }

    public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        (Gba ?? throw Unsupported(0xF7)).WriteRam(byteAddress, bytes);
        return true;
    }

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        (Gba ?? throw Unsupported(0xF8)).Read(true, byteAddress, buffer);
        return true;
    }

    public bool TryProgramFlashSave(uint byteAddress, byte[] data) => throw Unsupported(0xF9);

    public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        (Gbc ?? throw Unsupported(0xFA)).Write(byteAddress, bytes);
        return true;
    }

    public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        (Gbc ?? throw Unsupported(0xFB)).Read(byteAddress, buffer);
        return true;
    }

    public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
    {
        (Gbc ?? throw Unsupported(0xFC)).ProgramRom(byteAddress, bytes);
        return true;
    }

    public bool SupportsFlashGbxProtocol => true;
    public bool SupportsFlashGbxAudioWritePin => false;
    public int FlashGbxMaxReadChunkBytes => FlashGbxProgrammerProfile.GbLink.MaxReadChunkBytes;

    public void ConfigureFlashGbxBus(bool isDmg, double voltageVolts, string writePin)
    {
        FlashGbxBusPrimitives.ValidateWritePin(writePin, FlashGbxWritePinSupport.WrOnly, Programmer.DisplayName(null));
        if (isDmg && Gbc is null) throw Unsupported(0xFA);
        if (!isDmg && Gba is null) throw Unsupported(0xF5);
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
        var profile = FlashGbxProgrammerProfile.GbLink;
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
}
