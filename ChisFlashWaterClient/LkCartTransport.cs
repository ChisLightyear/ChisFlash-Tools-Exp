using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Buffers.Binary;
using System.IO.Ports;
using System.Text;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

// GBFlash 与 GBxCart 复用 LK 总线命令，连接和板型参数由各设备模块决定。
internal sealed class LkCartTransport(SerialPort port, Action<int>? transferObserver, GbXCartConnection? gbXCart = null,
    bool joeyJr = false)
{
    private bool? gbMode;
    private int firmware = gbXCart?.Firmware.LkVersion ?? 0;
    private bool supportsCartPower;
    private bool joeySession;
    private (bool Gb, ushort Page)? flashConfiguration;
    private uint? transferSize;
    private bool? gbWriteCsPulse;
    private (byte Command, uint Address)? nextRomTransfer;
    private int flashProgramAck = 1;
    private const int ReadLimit = 0x1000;
    private int WriteLimit => gbXCart is null ? 0x800 : port.BaudRate == GbXCartHandshake.BaseBaudRate ? 0x100 : 0x400;

    public void OpenGbFlash()
    {
        port.BaudRate = 2_000_000;
        port.ReadTimeout = 1000;
        port.Open();
        port.DiscardInBuffer();
        Send([0xA1]);
        if (port.ReadByte() != 8) throw new IOException(ClientText.T("client", "gbflash_lk_response", "GBFlash did not return the expected LK identification response."));
        byte[] identity = new byte[8];
        ReadExact(identity);
        firmware = BinaryPrimitives.ReadUInt16BigEndian(identity.AsSpan(1, 2));
        if (identity[0] != (byte)'L') throw new IOException(ClientText.T("client", "gbflash_lk_firmware", "The firmware on this port did not identify itself as FlashGBX LK."));
        if (firmware >= 12)
        {
            byte[] name = new byte[port.ReadByte()];
            ReadExact(name);
            byte[] capabilities = new byte[2];
            ReadExact(capabilities);
            supportsCartPower = (capabilities[0] & 1) != 0;
            if (!Encoding.UTF8.GetString(name).Trim('\0', ' ').Equals("GBFlash", StringComparison.OrdinalIgnoreCase))
                throw new IOException(ClientText.T("client", "gbflash_model", "The device on this port did not identify itself as GBFlash."));
        }
        else if (identity[3] is not (5 or 12 or 13))
        {
            throw new IOException(ClientText.T("client", "gbflash_board", "Could not identify the GBFlash board on this port."));
        }
        port.ReadTimeout = 5000;
    }

    public void OpenJoeyJr()
    {
        port.BaudRate = 2_000_000;
        port.ReadTimeout = 1000;
        port.Open();
        port.DiscardInBuffer();
        Send([0x55, 0xAA]);
        Thread.Sleep(10);
        byte[] banner = GbXCartHandshake.ReadExact(port, port.BytesToRead);
        string identity = Encoding.ASCII.GetString(banner);
        if (!identity.Contains("Joey") || !identity.Contains("FW L"))
            throw new IOException(ClientText.T("client", "joey_lk_required", "Joey Jr with LK firmware was not detected on this port."));
        if (banner[0] == 0)
        {
            Send([(byte)'L', (byte)'K']);
            if (port.ReadByte() != 0xFF)
                throw new IOException(ClientText.T("client", "joey_lk_enable_failed", "Joey Jr did not enter LK mode."));
        }
        joeySession = true;
        Send([0xA1]);
        if (port.ReadByte() != 8)
            throw new IOException(ClientText.T("client", "joey_identity_failed", "Invalid Joey Jr firmware identity."));
        byte[] info = GbXCartHandshake.ReadExact(port, 8);
        firmware = BinaryPrimitives.ReadUInt16BigEndian(info.AsSpan(1));
        if (info[0] != (byte)'L' || firmware < 1 || (info[3] & 0x7F) is < 1 or > 3)
            throw new IOException(ClientText.T("client", "joey_identity_failed", "Invalid Joey Jr firmware identity."));
        if (firmware >= 12)
        {
            GbXCartHandshake.ReadExact(port, port.ReadByte());
            supportsCartPower = (GbXCartHandshake.ReadExact(port, 2)[0] & 1) != 0;
        }
        port.ReadTimeout = 5000;
    }

    public void CloseJoeyJr()
    {
        if (!joeySession || !port.IsOpen) return;
        joeySession = false;
        if (gbMode.HasValue) Command([0xA4], firmware >= 12);
        Send([(byte)'K', (byte)'L']);
        port.ReadByte();
    }

    private void Prepare(bool gb)
    {
        if (gbMode == gb) return;
        nextRomTransfer = null;
        transferSize = null;
        gbWriteCsPulse = null;
        Command([gb ? (byte)0xA3 : (byte)0xA2], firmware >= 12);
        Command([gb ? (byte)0xA5 : (byte)0xA4], firmware >= 12);
        Variable(1, gb ? 11u : 12u, gb ? 1u : 0u);
        Variable(1, 0, gb ? 1u : 2u);
        if (!gb && firmware >= 12) Variable(1, 16, 0);
        if (joeyJr) Variable(4, 0, 0);
        if (gbXCart is { } device)
        {
            Variable(4, 0, 0);
            device.Programmer.PrepareCart(port, gb, device.Firmware, bytes => Command(bytes));
        }
        else if (supportsCartPower)
        {
            Send([0xF4]);
            if (port.ReadByte() == 0)
            {
                if (joeyJr) Command([gb ? (byte)0xA3 : (byte)0xA2]);
                Command([0xF2]);
                if (joeyJr)
                {
                    Send([0xF4]);
                    port.ReadByte();
                }
                Command([gb ? (byte)0xB4 : (byte)0xC9]);
            }
        }
        else if (joeyJr && firmware >= 12)
            Command([0xF5, 0x40, 0, 0, 0, gb ? (byte)1 : (byte)0]);
        gbMode = gb;
        flashConfiguration = null;
    }

    public void Read(bool gb, bool ram, uint address, byte[] destination)
    {
        Prepare(gb);
        bool readsGbaRom = !gb && !ram;
        int prefix = readsGbaRom ? (int)(address & 1) : 0;
        int length = destination.Length + prefix;
        if (readsGbaRom) length += length & 1;
        byte[] buffer = length == destination.Length ? destination : new byte[length];
        address -= (uint)prefix;
        byte opcode = gb ? (byte)0xB1 : ram ? (byte)0xC3 : (byte)0xC1;
        bool continuesRomRead = !ram && nextRomTransfer == (opcode, address);
        nextRomTransfer = null;
        if (!continuesRomRead)
            Variable(4, 0, gb || ram ? address : address >> 1);
        if (gb && !continuesRomRead)
        {
            Variable(1, 1, ram ? 3u : 1u);
            Variable(1, 8, ram ? 1u : 0u);
        }
        int readLimit = gbXCart is not null && ram ? 64 : joeyJr ? 0x2000 : ReadLimit;
        for (int offset = 0; offset < buffer.Length; offset += readLimit)
        {
            int count = Math.Min(readLimit, buffer.Length - offset);
            SetTransferSize(count);
            Send([opcode]);
            ReadExact(buffer, offset, count);
            transferObserver?.Invoke(count);
        }
        if (!ram)
            nextRomTransfer = (opcode, address + (uint)buffer.Length);
        else if (gb && (gbXCart is not null || joeyJr))
            Variable(1, 8, 0);
        if (buffer != destination) buffer.AsSpan(prefix, destination.Length).CopyTo(destination);
    }

    public void WriteBus(bool gb, uint address, byte[] data)
    {
        Prepare(gb);
        int unit = gb ? 1 : 2;
        if (data.Length % unit != 0 || address % unit != 0)
            throw new InvalidOperationException(ClientText.T("client", "gbflash_bus_alignment", "The GBFlash bus write address and length must be aligned."));
        nextRomTransfer = null;
        var command = new byte[5 + unit];
        command[0] = gb ? (byte)0xB2 : (byte)0xC2;
        for (int offset = 0; offset < data.Length; offset += unit)
        {
            BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(1), (address + (uint)offset) / (uint)unit);
            if (gb) command[5] = data[offset];
            else BinaryPrimitives.WriteUInt16BigEndian(command.AsSpan(5), BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)));
            Command(command, firmware >= 12);
        }
    }

    public void WriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands)
    {
        Prepare(gb: false);
        nextRomTransfer = null;

        // FlashGBX 通过 LK 的 Flash 写通道发送 NOR 指令。L1 逐字下发，L6 起打包下发。
        if (firmware < 6)
        {
            byte[] command = new byte[7];
            command[0] = 0xD2;
            foreach (var (wordAddress, value) in commands)
            {
                BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(1), wordAddress);
                BinaryPrimitives.WriteUInt16BigEndian(command.AsSpan(5), value);
                Send(command);
            }
            return;
        }

        byte[] packet = new byte[3 + commands.Length * 6];
        packet[0] = 0xD4;
        packet[1] = 1;
        packet[2] = (byte)commands.Length;
        for (int i = 0; i < commands.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(3 + i * 6), commands[i].WordAddress);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(7 + i * 6), commands[i].Value);
        }
        Command(packet);
    }

    public void WriteRam(bool gb, uint address, byte[] data, bool flashSave = false)
    {
        Prepare(gb);
        nextRomTransfer = null;
        if (gb)
        {
            if (gbXCart is not null || joeyJr) Variable(1, 1, 4);
            SetGbWriteCsPulse(true);
        }
        WriteBlocks(gb ? (byte)0xB3 : flashSave ? (byte)0xC7 : (byte)0xC4, address, data, flashSave);
        if (gb && (gbXCart is not null || joeyJr))
        {
            Variable(4, 0, 0);
            SetGbWriteCsPulse(false);
        }
    }

    public void ProgramRom(bool gb, uint address, byte[] data, ushort bufferWriteBytes)
    {
        Prepare(gb);
        if (gb) SetGbWriteCsPulse(false);
        int unit = gb ? 1 : 2;
        if (address % unit != 0 || data.Length % unit != 0)
            throw new InvalidOperationException(ClientText.T("client", "gbflash_nor_alignment", "The GBFlash NOR programming address and length must be aligned."));
        ushort page = gbXCart is null && !joeyJr ? (ushort)Math.Min((int)bufferWriteBytes, WriteLimit) : bufferWriteBytes;
        if (flashConfiguration != (gb, page))
        {
            nextRomTransfer = null;
            uint unlock1 = gb ? 0x0AAAu : 0x555u;
            uint unlock2 = gb ? 0x0555u : 0x2AAu;
            (uint Address, ushort Value)[] sequence = page == 0
                ? [(unlock1, 0xAA), (unlock2, 0x55), (unlock1, 0xA0), (0, 0), (0, 0), (0, 0)]
                : [(unlock1, 0xAA), (unlock2, 0x55), (0, 0x25), (0, 0), (0, 0), (0, 0x29)];
            byte[] command = new byte[4 + sequence.Length * 6];
            command[0] = 0xA7;
            command[1] = 1;
            command[2] = page == 0 ? (byte)1 : (byte)2;
            command[3] = 1;
            for (int i = 0; i < sequence.Length; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(4 + i * 6), sequence[i].Address);
                BinaryPrimitives.WriteUInt16BigEndian(command.AsSpan(8 + i * 6), sequence[i].Value);
            }
            Command(command, firmware >= 12);
            Variable(2, 1, page);
            flashConfiguration = (gb, page);
        }
        const byte opcode = 0xD3;
        bool continuesRomWrite = nextRomTransfer == (opcode, address);
        nextRomTransfer = null;
        if (gbXCart is null && !joeyJr)
            WriteBlocks(opcode, address / (uint)unit, data, setAddress: !continuesRomWrite);
        else
            WriteStreamingRom(address / (uint)unit, data, page, setAddress: !continuesRomWrite);
        nextRomTransfer = (opcode, address + (uint)data.Length);
    }

    private void WriteStreamingRom(uint address, byte[] data, ushort page, bool setAddress)
    {
        int limit = page > 0 ? Math.Min(WriteLimit, page) : WriteLimit;
        if (setAddress)
        {
            Variable(4, 0, address);
            flashProgramAck = 1;
        }
        for (int offset = 0; offset < data.Length; offset += limit)
        {
            int count = Math.Min(limit, data.Length - offset);
            SetTransferSize(count);
            if (flashProgramAck != 3) Send([0xD3]);
            port.Write(data, offset, count);
            flashProgramAck = ReadCommandAck(0xD3);
            transferObserver?.Invoke(count);
        }
    }

    private void WriteBlocks(byte opcode, uint address, byte[] data, bool flashSave = false, bool setAddress = true)
    {
        if (setAddress) Variable(4, 0, address);
        int prefix = flashSave ? 2 : 1;
        int limit = gbXCart is null ? WriteLimit : 0x100;
        for (int offset = 0; offset < data.Length; offset += limit)
        {
            int count = Math.Min(limit, data.Length - offset);
            SetTransferSize(count);
            if (gbXCart is not null || joeyJr)
            {
                Send(flashSave ? [opcode, 1] : [opcode]);
                port.Write(data, offset, count);
                ReadCommandAck(opcode);
            }
            else
            {
                byte[] command = new byte[prefix + count];
                command[0] = opcode;
                if (flashSave) command[1] = 1;
                data.AsSpan(offset, count).CopyTo(command.AsSpan(prefix));
                Command(command);
            }
            transferObserver?.Invoke(count);
        }
    }

    // LK 固件保留传输长度，并在连续 ROM 读写时推进地址。
    private void SetTransferSize(int count)
    {
        if (transferSize == count) return;
        Variable(2, 0, (uint)count);
        transferSize = (uint)count;
    }

    private void SetGbWriteCsPulse(bool enabled)
    {
        if (gbWriteCsPulse == enabled) return;
        Variable(1, 9, enabled ? 1u : 0u);
        gbWriteCsPulse = enabled;
    }

    private void Variable(byte size, uint identifier, uint value)
    {
        byte[] command = [0xA6, size, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(2), identifier);
        BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(6), value);
        Command(command, firmware >= 12);
    }

    private void Send(byte[] command) => port.Write(command, 0, command.Length);

    private void Command(byte[] command, bool ack = true)
    {
        Send(command);
        if (ack) ReadCommandAck(command[0]);
    }

    private int ReadCommandAck(byte command)
    {
        int response = port.ReadByte();
        if (joeyJr && command == 0xD3 && response == 3) return response;
        if (response == 1 || gbXCart is not null && response == 3 && command != 0xD4) return response;
        if (joeyJr)
            throw new IOException(ClientText.Tf("client", "joey_ack", "Joey Jr command 0x{0:X2} returned ACK 0x{1:X2}.", command, response));
        throw new IOException(gbXCart is null
            ? ClientText.Tf("client", "gbflash_ack", "GBFlash command 0x{0:X2} returned ACK 0x{1:X2}.", command, response)
            : ClientText.Tf("client", "gbxcart_ack", "GBxCart RW command 0x{0:X2} returned ACK 0x{1:X2}.", command, response));
    }

    private void ReadExact(byte[] data) => ReadExact(data, 0, data.Length);

    private void ReadExact(byte[] data, int offset, int count)
    {
        int end = offset + count;
        while (offset < end) offset += port.Read(data, offset, end - offset);
    }
}
