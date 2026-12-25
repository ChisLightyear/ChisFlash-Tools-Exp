using System.Buffers.Binary;
using System.IO.Ports;
using System.Text;
using ChisFlashWaterClient.Programmers;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal interface ILkBoardProfile
{
    ProgrammerModule Programmer { get; }
    string DisplayName { get; }
    string AckErrorKey { get; }
    string AckErrorFallback { get; }
    bool SupportsCartPower { get; }
    int Board { get; }
    int FirmwareVersion { get; }
    int MaxReadChunk { get; }
    int MaxRamReadChunk { get; }
    int MaxWriteChunk { get; }
    int MaxEepromWriteChunk { get; }
    int MaxBlockWriteChunk { get; }
    bool UsesStreamingWrite { get; }
    bool Split64ByteWrites { get; }
    bool ClampFlashPageToWriteLimit { get; }
    bool SupportsCameraClock(int pcbBoard);
    bool SupportsLegacy5ByteCameraClock => false;
    bool AcceptsAck3(byte command);
    void Send(byte[] data, Action<byte[], int, int> write);
    void Open(LkCartTransport lk, ISerialLink port);
    void PrepareCart(LkCartTransport lk, ISerialLink port, bool gb);
    void CloseSession(LkCartTransport lk, ISerialLink port, bool modeSelected);
}

internal abstract class LkBoardProfile(ProgrammerModule programmer, string ackErrorKey) : ILkBoardProfile
{
    public ProgrammerModule Programmer => programmer;
    public string DisplayName => Programmer.DisplayName(null);
    public string AckErrorKey => ackErrorKey;
    public string AckErrorFallback => DisplayName + " command 0x{0:X2} returned ACK 0x{1:X2}.";
    public virtual int MaxReadChunk => 0x1000;
    public virtual int MaxRamReadChunk => MaxReadChunk;
    public virtual int MaxWriteChunk => 0x800;
    public virtual int MaxEepromWriteChunk => MaxWriteChunk;
    public virtual int MaxBlockWriteChunk => MaxWriteChunk;
    public virtual bool UsesStreamingWrite => false;
    public virtual bool Split64ByteWrites => false;
    public virtual bool ClampFlashPageToWriteLimit => !UsesStreamingWrite;
    public virtual bool SupportsCameraClock(int pcbBoard) => true;
    public virtual bool SupportsLegacy5ByteCameraClock => false;
    public virtual bool AcceptsAck3(byte command) => command == 0xB7;
    public int FirmwareVersion { get; private protected set; }
    public int Board { get; private protected set; }
    public bool SupportsCartPower { get; private protected set; }

    public void Send(byte[] data, Action<byte[], int, int> write)
    {
        if (Split64ByteWrites && data.Length > 1 && data.Length % 64 == 0)
        {
            write(data, 0, data.Length - 1);
            write(data, data.Length - 1, 1);
        }
        else write(data, 0, data.Length);
    }

    protected virtual int BaudRate => 2_000_000;
    protected virtual int IdentityTimeout => 1000;
    protected abstract string IdentityErrorKey { get; }
    protected virtual void EnterSession(LkCartTransport lk, ISerialLink port) { }
    protected virtual bool AcceptsFirmware(byte id) => id == 'L';
    protected virtual void ValidateIdentity(string name) { }

    public virtual void Open(LkCartTransport lk, ISerialLink port)
    {
        port.BaudRate = BaudRate;
        port.ReadTimeout = IdentityTimeout;
        port.Open();
        port.DiscardInBuffer();
        EnterSession(lk, port);
        lk.Send([0xA1]);
        ReadIdentity(port.ReadByte, count => GbXCartHandshake.ReadExact(port, count));
        port.ReadTimeout = 5000;
    }

    internal void ReadIdentity(Func<int> readByte, Func<int, byte[]> readExact)
    {
        if (readByte() != 8) throw IdentityError();
        byte[] info = readExact(8);
        FirmwareVersion = BinaryPrimitives.ReadUInt16BigEndian(info.AsSpan(1));
        Board = info[3];
        if (!AcceptsFirmware(info[0])) throw IdentityError();
        string name = "";
        if (FirmwareVersion >= 12)
        {
            name = Encoding.UTF8.GetString(readExact(readByte())).Trim('\0', ' ');
            SupportsCartPower = (readExact(2)[0] & 1) != 0;
        }
        ValidateIdentity(name);
    }

    protected IOException IdentityError() => new(ClientText.T("client", IdentityErrorKey, IdentityErrorKey));

    public virtual void PrepareCart(LkCartTransport lk, ISerialLink port, bool gb)
    {
        if (!SupportsCartPower) return;
        lk.Send([0xF4]);
        if (port.ReadByte() != 0) return;
        lk.Command([0xF2]);
        lk.Command([gb ? (byte)0xB4 : (byte)0xC9]);
    }

    public virtual void CloseSession(LkCartTransport lk, ISerialLink port, bool modeSelected) { }
}

internal sealed class CarbonateLkProfile(ProgrammerModule programmer) : LkBoardProfile(programmer, "carbonate_lk_ack")
{
    protected override int BaudRate => 9600;
    protected override string IdentityErrorKey => "carbonate_lk_identity";
    public override int MaxReadChunk => 0x2000;
    public override bool SupportsLegacy5ByteCameraClock => true;

    protected override void EnterSession(LkCartTransport lk, ISerialLink port)
    {
        port.RtsEnable = true;
        port.DtrEnable = true;
        port.RtsEnable = false;
        port.DtrEnable = false;
        Thread.Sleep(10);
        port.DiscardInBuffer();
        port.DiscardOutBuffer();
    }

    protected override bool AcceptsFirmware(byte id) => id == 'C' && FirmwareVersion >= 12;

    protected override void ValidateIdentity(string name)
    {
        if (!name.Equals("ChisFlash", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("ChisFlash Original", StringComparison.OrdinalIgnoreCase))
            throw IdentityError();
    }

    public override void CloseSession(LkCartTransport lk, ISerialLink port, bool modeSelected)
    {
        if (modeSelected && port.IsOpen) lk.Command([0xA4]);
    }
}

internal sealed class GbFlashProfile() : LkBoardProfile(ProgrammerModules.GbFlash, "gbflash_ack")
{
    protected override string IdentityErrorKey => "gbflash_lk_response";
    protected override void ValidateIdentity(string name)
    {
        if (FirmwareVersion >= 12)
        {
            if (!name.Equals("GBFlash", StringComparison.OrdinalIgnoreCase))
                throw new IOException(ClientText.T("client", "gbflash_model", "GBFlash"));
        }
        else if (Board is not (5 or 12 or 13))
            throw new IOException(ClientText.T("client", "gbflash_board", "GBFlash"));
    }
}

internal sealed class GameBubProfile() : LkBoardProfile(ProgrammerModules.GameBub, "gamebub_ack")
{
    protected override int IdentityTimeout => 75;
    protected override string IdentityErrorKey => "gamebub_identity";
    protected override void EnterSession(LkCartTransport lk, ISerialLink port) => port.DiscardOutBuffer();
    protected override bool AcceptsFirmware(byte id) => id is (byte)'L' or (byte)'E';
    public override int MaxReadChunk => 1024;
    public override int MaxWriteChunk => 512;
    public override bool Split64ByteWrites => true;
}

internal abstract class GbXCartProfile : LkBoardProfile
{
    private readonly GbXCartFirmware firmware;

    protected GbXCartProfile(GbXCartProgrammer programmer, GbXCartFirmware firmware)
        : base(programmer, "gbxcart_ack")
    {
        this.firmware = firmware;
        FirmwareVersion = firmware.LkVersion;
        Board = firmware.Board;
        SupportsCartPower = firmware.CanControlPower;
    }

    protected override string IdentityErrorKey => "gbxcart_identity_failed";
    public override bool UsesStreamingWrite => true;
    public override int MaxRamReadChunk => 64;
    public override int MaxEepromWriteChunk => 64;
    public override int MaxBlockWriteChunk => 0x100;
    public override bool AcceptsAck3(byte command) => command != 0xD4;
    public override bool SupportsCameraClock(int pcbBoard) => pcbBoard is 5 or 6 or 101;

    public override void PrepareCart(LkCartTransport lk, ISerialLink port, bool gb)
    {
        lk.Variable(4, 0, 0);
        ((GbXCartProgrammer)Programmer).PrepareCart(port, gb, firmware, bytes => lk.Command(bytes));
    }
}

internal sealed class GbXCartV13Profile(GbXCartFirmware firmware)
    : GbXCartProfile(ProgrammerModules.GbXCartV13, firmware)
{
    public override int MaxWriteChunk => 0x100;
}

internal sealed class GbXCartV14Profile(GbXCartFirmware firmware, int baudRate)
    : GbXCartProfile(ProgrammerModules.GbXCartV14, firmware)
{
    public override int MaxWriteChunk => baudRate == GbXCartHandshake.BaseBaudRate ? 0x100 : 0x400;
}

internal sealed class JoeyJrProfile() : LkBoardProfile(ProgrammerModules.JoeyJr, "joey_ack")
{
    private bool entered;
    public override int MaxReadChunk => 0x2000;
    public override int MaxEepromWriteChunk => 64;
    public override bool UsesStreamingWrite => true;
    public override bool AcceptsAck3(byte command) => command is 0xD3 or 0xB7;
    protected override string IdentityErrorKey => "joey_identity_failed";

    protected override void EnterSession(LkCartTransport lk, ISerialLink port)
    {
        lk.Send([0x55, 0xAA]);
        Thread.Sleep(10);
        byte[] banner = GbXCartHandshake.ReadExact(port, port.BytesToRead);
        string identity = Encoding.ASCII.GetString(banner);
        if (!identity.Contains("Joey") || !identity.Contains("FW L"))
            throw new IOException(ClientText.T("client", "joey_lk_required", "Joey Jr"));
        if (banner[0] == 0)
        {
            lk.Send([(byte)'L', (byte)'K']);
            if (port.ReadByte() != 0xFF)
                throw new IOException(ClientText.T("client", "joey_lk_enable_failed", "Joey Jr"));
        }
        entered = true;
    }

    protected override bool AcceptsFirmware(byte id) =>
        base.AcceptsFirmware(id) && FirmwareVersion >= 1 && (Board & 0x7F) is >= 1 and <= 3;

    public override void PrepareCart(LkCartTransport lk, ISerialLink port, bool gb)
    {
        lk.Variable(4, 0, 0);
        if (SupportsCartPower)
        {
            lk.Send([0xF4]);
            if (port.ReadByte() != 0) return;
            lk.Command([gb ? (byte)0xA3 : (byte)0xA2]);
            lk.Command([0xF2]);
            lk.Send([0xF4]);
            port.ReadByte();
            lk.Command([gb ? (byte)0xB4 : (byte)0xC9]);
        }
        else if (FirmwareVersion >= 12)
            lk.Command([0xF5, 0x40, 0, 0, 0, gb ? (byte)1 : (byte)0]);
    }

    public override void CloseSession(LkCartTransport lk, ISerialLink port, bool modeSelected)
    {
        if (!entered || !port.IsOpen) return;
        entered = false;
        if (modeSelected) lk.Command([0xA4], FirmwareVersion >= 12);
        lk.Send([(byte)'K', (byte)'L']);
        port.ReadByte();
    }
}
