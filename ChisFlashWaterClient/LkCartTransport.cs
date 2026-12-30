using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Buffers.Binary;
using System.IO.Ports;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

internal sealed class LkCartTransport(ISerialLink port, Action<int>? transferObserver,
    ILkBoardProfile profile) : ICartridgeBusTransport
{
    private bool? gbMode;
    public ProgrammerModule Programmer => profile.Programmer;
    internal ProgrammerRuntimeInfo RuntimeInfo => new(profile.FirmwareVersion, profile.SupportsCartPower, profile.Board);
    public int FirmwareVersion => profile.FirmwareVersion;
    public bool SupportsCameraLiveView => profile.SupportsCameraClock(profile.Board) &&
        (FirmwareVersion >= 16 || (profile.SupportsLegacy5ByteCameraClock && FirmwareVersion >= 12));
    public bool SupportsGbaEeprom => true;
    public bool SupportsGbaAtmelFlash => true;
    public bool SupportsGbaDacsWrite => true;
    public bool SupportsGbcMbc7Eeprom => true;
    public bool SupportsGbcMbc6FlashWrite => true;
    public bool SupportsFlashGbxProtocol => true;
    public bool SupportsFlashGbxAudioWritePin => true;
    private (bool Gb, ushort Page)? flashConfiguration;
    private string? activeFlashGbxCommandKey;
    private double? activeFlashGbxVoltage;
    private byte? activeFlashGbxWePin;
    private uint? transferSize;
    private bool? gbWriteCsPulse;
    private (byte Command, uint Address)? nextRomTransfer;
    private int flashProgramAck = 1;

    public void Open() => profile.Open(this, port);
    public void Close() => profile.CloseSession(this, port, gbMode.HasValue);
    public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address, byte[]? data, byte[]? response) =>
        throw new NotSupportedException(ClientText.Tf("client", "lk_vendor_unsupported",
            "{0} does not support WaterLink command 0x{1:X2}.", profile.DisplayName, (byte)command));

    public bool TryReadLegacyNorId(out byte[] id, int timeoutMs)
    {
        id = new byte[8];
        WriteGbaNorCommands([(0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x90)]);
        try
        {
            byte[] words = new byte[4];
            Read(false, false, 0, words);
            words.CopyTo(id, 0);
            Read(false, false, 0x1C, words);
            words.CopyTo(id, 4);
            return true;
        }
        finally { WriteGbaNorCommands([(0u, 0xF0)]); }
    }

    public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        Read(false, false, byteAddress, buffer);
        return true;
    }

    public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs)
    {
        WriteBus(false, wordAddress << 1, bytes);
        return true;
    }

    public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs)
    {
        WriteGbaNorCommands(commands);
        return true;
    }

    public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
    {
        ProgramRom(false, byteAddress, bytes, bufferWriteBytes);
        return true;
    }

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        Read(false, true, byteAddress, buffer);
        return true;
    }

    public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        WriteRam(false, byteAddress, bytes);
        return true;
    }

    public bool TryProgramFlashSave(uint byteAddress, byte[] data)
    {
        WriteRam(false, byteAddress, data, flashSave: true);
        return true;
    }

    public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs)
    {
        Read(true, byteAddress is >= 0xA000 and < 0xC000, byteAddress, buffer);
        return true;
    }

    public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs)
    {
        if (bytes.Length > 1 && byteAddress is >= 0xA000 and < 0xC000) WriteRam(true, byteAddress, bytes);
        else WriteBus(true, byteAddress, bytes);
        return true;
    }

    public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
    {
        ProgramRom(true, byteAddress, bytes, bufferWriteBytes);
        return true;
    }

    private void Prepare(bool gb)
    {
        if (gbMode == gb) return;
        nextRomTransfer = null;
        transferSize = null;
        gbWriteCsPulse = null;
        Command([gb ? (byte)0xA3 : (byte)0xA2], FirmwareVersion >= 12);
        Command([gb ? (byte)0xA5 : (byte)0xA4], FirmwareVersion >= 12);
        Variable(1, gb ? 11u : 12u, gb ? 1u : 0u);
        Variable(1, 0, gb ? 1u : 2u);
        if (!gb && FirmwareVersion >= 12) Variable(1, 16, 0);
        profile.PrepareCart(this, port, gb);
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
        int readLimit = ram ? profile.MaxRamReadChunk : profile.MaxReadChunk;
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
        else if (gb && profile.UsesStreamingWrite)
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
            Command(command, FirmwareVersion >= 12);
        }
    }

    public void WriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands)
    {
        Prepare(gb: false);
        nextRomTransfer = null;

        // FlashGBX 通过 LK 的 Flash 写通道发送 NOR 指令。L1 逐字下发，L6 起打包下发。
        if (FirmwareVersion < 6)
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
            if (profile.UsesStreamingWrite) Variable(1, 1, 4);
            SetGbWriteCsPulse(true);
        }
        WriteBlocks(gb ? (byte)0xB3 : flashSave ? (byte)0xC7 : (byte)0xC4, address, data, flashSave);
        if (gb && profile.UsesStreamingWrite)
        {
            Variable(4, 0, 0);
            SetGbWriteCsPulse(false);
        }
    }

    public void ReadGbaEeprom(bool is64K, uint startBlock, byte[] destination)
    {
        Prepare(gb: false);
        nextRomTransfer = null;
        byte type = is64K ? (byte)2 : (byte)1;
        Variable(4, 0, startBlock);
        int readLimit = profile.MaxRamReadChunk;
        for (int offset = 0; offset < destination.Length; offset += readLimit)
        {
            int count = Math.Min(readLimit, destination.Length - offset);
            SetTransferSize(count);
            Send([0xC5, type]);
            ReadExact(destination, offset, count);
            transferObserver?.Invoke(count);
        }
    }

    public void WriteGbaEeprom(bool is64K, uint startBlock, byte[] data)
    {
        Prepare(gb: false);
        nextRomTransfer = null;
        byte type = is64K ? (byte)2 : (byte)1;
        Variable(4, 0, startBlock);
        int limit = profile.MaxEepromWriteChunk;
        for (int offset = 0; offset < data.Length; offset += limit)
        {
            int count = Math.Min(limit, data.Length - offset);
            SetTransferSize(count);
            WriteData([0xC6, type], data, offset, count);
            transferObserver?.Invoke(count);
        }
    }

    public void ReadGbcMbc7Eeprom(uint address, byte[] destination)
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        // 对齐 FlashGBX 5.2.1 LK_Device.py:1895：MBC7 EEPROM 每次传输上限为 32 字节
        const int maxLength = 32;
        Variable(4, 0, address);
        for (int offset = 0; offset < destination.Length; offset += maxLength)
        {
            int count = Math.Min(maxLength, destination.Length - offset);
            SetTransferSize(count);
            Send([0xB5]);
            ReadExact(destination, offset, count);
            transferObserver?.Invoke(count);
        }
    }

    public void WriteGbcMbc7Eeprom(uint address, byte[] data)
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        // 对齐 FlashGBX 5.2.1 LK_Device.py:2068：MBC7 EEPROM 每次写入上限为 32 字节
        const int maxLength = 32;
        Variable(4, 0, address);
        for (int offset = 0; offset < data.Length; offset += maxLength)
        {
            int count = Math.Min(maxLength, data.Length - offset);
            SetTransferSize(count);
            WriteData([0xB6], data, offset, count);
            transferObserver?.Invoke(count);
        }
    }

    public void ResetGbcMbc()
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        Command([0xB4]);
    }

    public void SetGbCsPulse(bool readPulse, bool writePulse)
    {
        Prepare(gb: true);
        Variable(1, 8, readPulse ? 1u : 0u);
        SetGbWriteCsPulse(writePulse);
    }

    internal static byte[] ClockPacket(int version, uint pulses, byte frequencyMhz) =>
        ClockPacket(version, pulses, frequencyMhz, allowLegacy5Byte: false);

    internal static byte[] ClockPacket(int version, uint pulses, byte frequencyMhz, bool allowLegacy5Byte = false)
    {
        if (version < 12 || (version < 16 && frequencyMhz != 0 && !allowLegacy5Byte))
            throw new NotSupportedException(CameraText.Get("clock"));
        var packet = new byte[version >= 16 ? 6 : 5];
        packet[0] = 0xA9;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1), pulses);
        if (version >= 16) packet[5] = frequencyMhz;
        return packet;
    }

    public void ToggleClock(uint pulses, byte frequencyMhz) =>
        Command(ClockPacket(FirmwareVersion, pulses, frequencyMhz, allowLegacy5Byte: profile.SupportsLegacy5ByteCameraClock));

    private uint ReadVariable(byte size, byte id)
    {
        Send([0xAD, size, 0, 0, 0, id]);
        return BinaryPrimitives.ReadUInt32BigEndian(GbXCartHandshake.ReadExact(port, 4));
    }

    public Action BeginCamera()
    {
        Prepare(gb: true);
        uint time = ReadVariable(4, 1), enabled = ReadVariable(1, 15);
        uint write = ReadVariable(1, 9), read = ReadVariable(1, 8);
        int timeout = port.ReadTimeout;
        void Restore()
        {
            try
            {
                try { Variable(1, 9, write); }
                finally { Variable(1, 8, read); }
            }
            finally
            {
                gbWriteCsPulse = null;
                port.ReadTimeout = timeout;
                try { Variable(4, 1, time); }
                finally { Variable(1, 15, enabled); }
            }
        }
        try
        {
            port.ReadTimeout = 5000;
            Variable(1, 15, 0);
            Variable(4, 1, 0);
            gbWriteCsPulse = null;
            SetGbCsPulse(false, false);
            Thread.Sleep(200);
            return Restore;
        }
        catch { Restore(); throw; }
    }

    // 取景期间一直保持两个 CS Pulse 为零，不能走会重新开启脉冲的普通存档路径。
    public byte[] ReadCameraRamNoCsPulse(uint address, int length)
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        Variable(4, 0, address);
        Variable(1, 1, 3);
        SetTransferSize(length);
        Send([0xB1]);
        byte[] buffer = new byte[length];
        ReadExact(buffer, 0, length);
        return buffer;
    }

    public void WriteCameraRamNoCsPulse(uint address, byte[] data)
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        Variable(1, 1, 4);
        WriteBlocks(0xB3, address, data);
    }

    public void WriteGbcSramByte(uint address, byte value)
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        bool prevWritePulse = gbWriteCsPulse ?? false;
        SetGbWriteCsPulse(true);
        try
        {
            byte[] command = [0xB2, 0, 0, 0, 0, value];
            BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(1), address);
            Command(command, FirmwareVersion >= 12);
        }
        finally
        {
            SetGbWriteCsPulse(prevWritePulse);
        }
    }

    public void BeginGbcMbc6FlashWrite()
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        flashConfiguration = null;
        Variable(1, 3, 0x04); // FLASH_METHOD = FLASH_METHOD_DMG_MBC6
        Variable(1, 4, 0x01); // FLASH_WE_PIN = WR
    }

    public void WriteGbcMbc6FlashBlock(uint address, byte[] data)
    {
        Prepare(gb: true);
        nextRomTransfer = null;
        SetTransferSize(data.Length);
        Variable(4, 0, address);
        WriteData([0xB7], data, 0, data.Length);
        transferObserver?.Invoke(data.Length);
    }

    public void ProgramRom(bool gb, uint address, byte[] data, ushort bufferWriteBytes)
    {
        Prepare(gb);
        if (gb) SetGbWriteCsPulse(false);
        int unit = gb ? 1 : 2;
        if (address % unit != 0 || data.Length % unit != 0)
            throw new InvalidOperationException(ClientText.T("client", "gbflash_nor_alignment", "The GBFlash NOR programming address and length must be aligned."));
        ushort page = profile.ClampFlashPageToWriteLimit ? (ushort)Math.Min((int)bufferWriteBytes, profile.MaxWriteChunk) : bufferWriteBytes;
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
            Command(command, FirmwareVersion >= 12);
            Variable(2, 1, page);
            flashConfiguration = (gb, page);
        }
        const byte opcode = 0xD3;
        bool continuesRomWrite = nextRomTransfer == (opcode, address);
        nextRomTransfer = null;
        if (!profile.UsesStreamingWrite)
            WriteBlocks(opcode, address / (uint)unit, data, setAddress: !continuesRomWrite);
        else
            WriteStreamingRom(address / (uint)unit, data, page, setAddress: !continuesRomWrite);
        nextRomTransfer = (opcode, address + (uint)data.Length);
    }

    private void WriteStreamingRom(uint address, byte[] data, ushort page, bool setAddress)
    {
        int limit = page > 0 ? Math.Min(profile.MaxWriteChunk, page) : profile.MaxWriteChunk;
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

    public void WriteGbaAtmelSavePage(uint address, byte[] data)
    {
        Prepare(gb: false);
        nextRomTransfer = null;
        WriteBlocks(0xC7, address / 128, data, flashSave: true, saveMode: 2);
    }

    public void BeginGbaDacsWrite()
    {
        Prepare(gb: false);
        nextRomTransfer = null;
        flashConfiguration = null;
        Variable(1, 7, 1); // FLASH_SHARP_VERIFY_SR
        // LK 的 Intel 单字编程序列，地址和数据占位符由固件在编程时替换。
        byte[] command = new byte[4 + 6 * 6];
        command[0] = 0xA7;
        command[1] = 2;
        command[2] = 1;
        command[9] = 0x70;
        command[15] = 0x10;
        Command(command, FirmwareVersion >= 12);
        Variable(2, 1, 0);
    }

    public void ProgramGbaDacs(uint address, byte[] data)
    {
        nextRomTransfer = null;
        if (!profile.UsesStreamingWrite) WriteBlocks(0xD3, address >> 1, data);
        else WriteStreamingRom(address >> 1, data, 0, setAddress: true);
    }

    public void EndGbaDacsWrite() => Variable(1, 7, 0);

    internal static byte EncodeFlashGbxWePin(bool isDmg, string writePin)
    {
        if (!isDmg) return 0;
        return writePin.Trim().ToUpperInvariant() switch
        {
            "AUDIO" or "VIN" => 0x02,
            "WR+RESET" => 0x03,
            _ => 0x01,
        };
    }

    internal static byte[] BuildFlashGbxCommandPacket(bool isDmg, int firmwareVersion, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel)
    {
        byte[] packet = new byte[3 + commands.Length * 6];
        packet[0] = 0xD4;
        packet[1] = useFlashChannel ? (byte)1 : (byte)0;
        packet[2] = (byte)commands.Length;
        for (int i = 0; i < commands.Length; i++)
        {
            uint addr = (!isDmg && useFlashChannel) ? commands[i].Address >> 1 : commands[i].Address;
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(3 + i * 6), addr);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(7 + i * 6), commands[i].Value);
        }
        return packet;
    }

    internal static byte[] BuildFlashGbxSetCmdPacket(bool isDmg, FlashGbxConfig config, bool useBufferWrite, int bufferSize)
    {
        byte cmdSet = config.CommandSet.ToUpperInvariant() switch
        {
            "INTEL" => 0x02,
            "SHARP" => 0x03,
            _ => 0x01,
        };

        IReadOnlyList<FlashGbxCommandStep> steps;
        byte method;
        if (config.IsF2A && useBufferWrite && bufferSize > 0)
        {
            method = 0x05;
            steps =
            [
                new(null, "SA", 0xE8, null),
                new(null, "SA", null, "BS"),
                new(null, "PA", null, "PD"),
                new(null, "SA", 0xD0, null),
                new(null, "SA", 0xFF, null),
            ];
        }
        else if (useBufferWrite && bufferSize > 0 && config.SupportsBufferWrite)
        {
            method = 0x02;
            steps = config.GetCommands("buffer_write");
        }
        else if (config.SupportsSingleWrite)
        {
            method = 0x01;
            steps = config.GetCommands("single_write");
        }
        else
        {
            throw new NotSupportedException(ClientText.T("client", "fgbx_err_no_write_cmd",
                "This FlashGBX config does not define a supported write command sequence."));
        }

        byte wePin = EncodeFlashGbxWePin(isDmg, config.NormalizedWritePin);
        byte[] packet = new byte[4 + 6 * 6];
        packet[0] = 0xA7;
        packet[1] = cmdSet;
        packet[2] = method;
        packet[3] = wePin;
        for (int i = 0; i < 6 && i < steps.Count; i++)
        {
            uint addr = steps[i].Address ?? 0u;
            if (!isDmg && steps[i].Address.HasValue) addr >>= 1;
            ushort val = steps[i].Value ?? (ushort)0;
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4 + i * 6), addr);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8 + i * 6), val);
        }
        return packet;
    }

    public void ConfigureFlashGbxBus(bool isDmg, double voltageVolts, string writePin)
    {
        Prepare(isDmg);
        nextRomTransfer = null;
        if (profile.SupportsCartPower)
        {
            if (activeFlashGbxVoltage != voltageVolts)
            {
                Command([voltageVolts < 4.0 ? (byte)0xA4 : (byte)0xA5], FirmwareVersion >= 12);
                activeFlashGbxVoltage = voltageVolts;
            }
        }
        if (isDmg)
        {
            byte we = EncodeFlashGbxWePin(true, writePin);
            if (activeFlashGbxWePin != we)
            {
                Variable(1, 4, we);
                activeFlashGbxWePin = we;
            }
            SetGbWriteCsPulse(false);
        }
        flashConfiguration = null;
        activeFlashGbxCommandKey = null;
    }

    public void WriteFlashGbxBusCommands(bool isDmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel)
    {
        if (commands.IsEmpty) return;
        Prepare(isDmg);
        nextRomTransfer = null;

        if (!useFlashChannel)
        {
            int unit = isDmg ? 1 : 2;
            byte[] buf = new byte[unit];
            foreach (var (address, value) in commands)
            {
                if (isDmg) buf[0] = (byte)(value & 0xFF);
                else BinaryPrimitives.WriteUInt16LittleEndian(buf, value);
                WriteBus(isDmg, address, buf);
            }
            return;
        }

        if (FirmwareVersion < 6)
        {
            if (isDmg)
            {
                byte[] cmd = new byte[6];
                cmd[0] = 0xD1;
                foreach (var (addr, val) in commands)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(cmd.AsSpan(1), addr);
                    cmd[5] = (byte)(val & 0xFF);
                    Send(cmd);
                }
            }
            else
            {
                byte[] cmd = new byte[7];
                cmd[0] = 0xD2;
                foreach (var (addr, val) in commands)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(cmd.AsSpan(1), addr >> 1);
                    BinaryPrimitives.WriteUInt16BigEndian(cmd.AsSpan(5), val);
                    Send(cmd);
                }
            }
            return;
        }

        Command(BuildFlashGbxCommandPacket(isDmg, FirmwareVersion, commands, useFlashChannel: true));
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
        if (!config.SupportsStandardWriteCommands || data.Length == 0)
            return false;

        Prepare(isDmg);
        if (isDmg) SetGbWriteCsPulse(false);
        int unit = isDmg ? 1 : 2;
        if (startAddress % unit != 0 || data.Length % unit != 0)
            throw new InvalidOperationException(ClientText.T("client", "gbflash_nor_alignment",
                "The GBFlash NOR programming address and length must be aligned."));

        int effectiveBuf = useBufferWrite && bufferSize > 0 && config.SupportsBufferWrite ? bufferSize : 0;
        ushort page = profile.ClampFlashPageToWriteLimit && effectiveBuf > 0
            ? (ushort)Math.Min(effectiveBuf, profile.MaxWriteChunk)
            : (ushort)effectiveBuf;
        string key = $"{config.FileName}|{isDmg}|{config.CommandSet}|{page}|{config.NormalizedWritePin}|{config.FlashCommandsOnBank1}|{config.HasDoubleDie}";
        if (activeFlashGbxCommandKey != key)
        {
            nextRomTransfer = null;
            flashConfiguration = null;
            if (config.HasDoubleDie && FirmwareVersion >= 5)
                Variable(1, 6, 1);
            else if (FirmwareVersion >= 5)
                Variable(1, 6, 0);

            byte[] setCmd = BuildFlashGbxSetCmdPacket(isDmg, config, page > 0, page);
            Command(setCmd, FirmwareVersion >= 12);
            Variable(2, 1, page);
            if (FirmwareVersion >= 6)
                Variable(1, 5, config.FlashCommandsOnBank1 ? 1u : 0u);
            if (FirmwareVersion >= 12)
            {
                Variable(2, 5, config.StatusRegisterMask ?? 0x80u);
                Variable(2, 6, config.StatusRegisterValue ?? 0x80u);
            }
            activeFlashGbxCommandKey = key;
        }

        cancellationToken.ThrowIfCancellationRequested();
        const byte opcode = 0xD3;
        bool continuesRomWrite = nextRomTransfer == (opcode, startAddress);
        nextRomTransfer = null;
        if (!profile.UsesStreamingWrite)
            WriteBlocks(opcode, startAddress / (uint)unit, data, setAddress: !continuesRomWrite);
        else
            WriteStreamingRom(startAddress / (uint)unit, data, page, setAddress: !continuesRomWrite);
        nextRomTransfer = (opcode, startAddress + (uint)data.Length);
        return true;
    }

    public void PowerCycleFlashGbxCart(bool isDmg, double voltageVolts)
    {
        if (!profile.SupportsCartPower) return;
        Command([0xF3], FirmwareVersion >= 12);
        Thread.Sleep(150);
        Command([0xF2], FirmwareVersion >= 12);
        activeFlashGbxVoltage = null;
        activeFlashGbxWePin = null;
        activeFlashGbxCommandKey = null;
        nextRomTransfer = null;
        ConfigureFlashGbxBus(isDmg, voltageVolts, "WR");
        Thread.Sleep(100);
    }

    private void WriteBlocks(byte opcode, uint address, byte[] data, bool flashSave = false, bool setAddress = true, byte saveMode = 1)
    {
        if (setAddress) Variable(4, 0, address);
        int limit = profile.MaxBlockWriteChunk;
        for (int offset = 0; offset < data.Length; offset += limit)
        {
            int count = Math.Min(limit, data.Length - offset);
            SetTransferSize(count);
            WriteData(flashSave ? [opcode, saveMode] : [opcode], data, offset, count);
            transferObserver?.Invoke(count);
        }
    }

    private void WriteData(byte[] header, byte[] data, int offset, int count)
    {
        if (profile.UsesStreamingWrite)
        {
            Send(header);
            port.Write(data, offset, count);
            ReadCommandAck(header[0]);
        }
        else
        {
            byte[] command = new byte[header.Length + count];
            header.CopyTo(command, 0);
            data.AsSpan(offset, count).CopyTo(command.AsSpan(header.Length));
            Command(command);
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

    internal void Variable(byte size, uint identifier, uint value)
    {
        byte[] command = [0xA6, size, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(2), identifier);
        BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(6), value);
        Command(command, FirmwareVersion >= 12);
    }

    internal void Send(byte[] command) => profile.Send(command, port.Write);

    internal void Command(byte[] command, bool ack = true)
    {
        Send(command);
        if (ack) ReadCommandAck(command[0]);
    }

    private int ReadCommandAck(byte command)
    {
        int response = port.ReadByte();
        if (response == 1 || response == 3 && profile.AcceptsAck3(command)) return response;
        throw new IOException(ClientText.Tf("client", profile.AckErrorKey, profile.AckErrorFallback, command, response));
    }

    private void ReadExact(byte[] data, int offset, int count)
    {
        int end = offset + count;
        while (offset < end) offset += port.Read(data, offset, end - offset);
    }
}
