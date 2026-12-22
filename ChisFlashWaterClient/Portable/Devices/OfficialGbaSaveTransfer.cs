using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

// 仅在正式存档事务中使用。重新打开端口后先确认游戏头，再由各介质确认容量。
internal static class OfficialGbaSaveTransfer
{
    internal static byte[] Export(WaterDeviceProtocol device, OfficialGbaSavePlan plan, int requested) =>
        Transfer(new OfficialGbaBus(device), plan, requested, null);

    internal static void Import(WaterDeviceProtocol device, OfficialGbaSavePlan plan, byte[] data) =>
        Transfer(new OfficialGbaBus(device), plan, data.Length, data);

    internal static byte[] Transfer(IOfficialGbaBus bus, OfficialGbaSavePlan plan, int requested, byte[]? input)
    {
        if (input is not null) requested = input.Length;
        if (input is not null || requested != 0) plan.CheckSize(requested);
        plan.CheckHeader(bus.ReadRom(0, 0xC0));
        switch (plan.Io.Strategy)
        {
            case CartridgeSaveIoStrategy.DirectChipFlash:
                var chip = new GbaSaveFlashProbe(bus).RequireFlashForTransfer(plan.FlashId);
                plan.CheckSize(requested == 0 ? chip.SizeBytes : requested, chip.SizeBytes);
                return GbaFlashSave.Transfer(bus, chip.FlashId, chip.SizeBytes, input, plan.PreserveCalibration);
            case CartridgeSaveIoStrategy.DirectChipRam:
                if (input is not null && new GbaSaveFlashProbe(bus).TestDirectRam() != true)
                    throw OfficialGbaSavePlan.Changed();
                return TransferSram(bus, input);
            case CartridgeSaveIoStrategy.GbaEeprom:
                return TransferEeprom(bus, plan, requested, input);
            case CartridgeSaveIoStrategy.GbaDacs8M:
                return GbaDacsSave.Transfer(bus, input);
            default:
                throw new NotSupportedException(plan.Io.Strategy.ToString());
        }
    }

    private static byte[] TransferSram(IOfficialGbaBus bus, byte[]? input)
    {
        var data = input ?? new byte[32768];
        for (int offset = 0; offset < data.Length; offset += 4096)
        {
            var block = data.AsSpan(offset, 4096);
            if (input is null)
            {
                if (!bus.TryReadRamBytes((uint)offset, block)) throw new IOException(ClientText.T("client",
                    "official_sram_read", "Could not read GBA SRAM."));
            }
            else bus.WriteSram((uint)offset, block);
        }
        return data;
    }

    private static byte[] TransferEeprom(IGbaEepromBus bus, OfficialGbaSavePlan plan, int requested, byte[]? input)
    {
        if (input is null && requested != 0)
            return CartridgeOfficialSaveProtocol.ReadGbaEeprom(bus, requested == 8192);

        var detected = DetectEeprom(bus);
        if (detected is not null) plan.CheckSize(detected.Length);
        if (detected is null && plan.DetectedBytes.HasValue) throw OfficialGbaSavePlan.Changed();
        if (input is null)
            return detected ?? throw new InvalidDataException(ClientText.T("client", "official_eeprom_unknown",
                "Cannot determine the EEPROM size. Choose 512 B or 8 KiB for export."));
        if (detected is not null) plan.CheckSize(input.Length, detected.Length);
        CartridgeOfficialSaveProtocol.WriteGbaEeprom(bus, input);
        return input;
    }

    // 按 FlashGBX 两种地址位宽的试读结果判别。空白读数无法推断容量。
    internal static byte[]? DetectEeprom(IGbaEepromBus bus)
    {
        var small = CartridgeOfficialSaveProtocol.ReadGbaEeprom(bus, false);
        var large = CartridgeOfficialSaveProtocol.ReadGbaEeprom(bus, true);
        bool blank = large.AsSpan().IndexOfAnyExcept((byte)0xFF) < 0 || large.AsSpan().IndexOfAnyExcept((byte)0) < 0;
        if (blank) return null;
        return large.AsSpan(0, small.Length).SequenceEqual(small) ? large : small;
    }
}

internal interface IOfficialGbaBus : IGbaSaveFlashProbeBus, IGbaEepromBus, IGbaDacsBus
{
    void WriteSram(uint address, ReadOnlySpan<byte> data);
    void ProgramFlash(uint address, byte[] data, bool atmel);
    bool SupportsAtmel { get; }
    byte[]? TransferByLink(byte[]? input, int expectedBytes, bool preserveCalibration);
}

internal sealed class OfficialGbaBus(WaterDeviceProtocol device) : IOfficialGbaBus
{
    private void Require(bool ok)
    {
        if (!ok) throw new IOException(device.DescribeLastAckFailure());
    }

    public byte[] ReadRom(uint address, int length)
    {
        byte[] bytes = new byte[length];
        Require(device.TryReadRom(address, bytes, 2000));
        return bytes;
    }

    public bool TryWriteRamByte(uint address, byte value) => device.TryWriteRam(address, [value], 1500);
    public bool TryReadRamBytes(uint address, Span<byte> destination)
    {
        var data = new byte[destination.Length];
        if (!device.TryReadRam(address, data, 2000)) return false;
        data.CopyTo(destination);
        return true;
    }

    public void WriteSram(uint address, ReadOnlySpan<byte> data) =>
        Require(device.TryWriteRam(address, data.ToArray()));

    public void ReadBlocks(bool is64K, uint startBlock, Span<byte> destination)
    {
        var data = new byte[destination.Length];
        device.ReadGbaEeprom(is64K, startBlock, data);
        data.CopyTo(destination);
    }

    public void WriteBlocks(bool is64K, uint startBlock, ReadOnlySpan<byte> data) =>
        device.WriteGbaEeprom(is64K, startBlock, data.ToArray());

    public byte[]? TransferByLink(byte[]? input, int expectedBytes, bool preserveCalibration)
    {
        if (device.GbLinkGba is not { } link) return null;
        if (input is not null && preserveCalibration)
            throw new NotSupportedException(ClientText.T("client", "official_reader_link",
                "GB-Link cannot preserve e-Reader calibration during restore."));
        return link.TransferSave(input, expectedBytes);
    }

    public bool SupportsAtmel => device.Bus.SupportsGbaAtmelFlash;
    public void ProgramFlash(uint address, byte[] data, bool atmel)
    {
        if (atmel)
        {
            device.MarkWriteActivity();
            device.Bus.WriteGbaAtmelSavePage(address, data);
        }
        else Require(device.TryProgramFlashSave(address, data));
    }

    public bool SupportsDacsWrite => device.Bus.SupportsGbaDacsWrite;
    public void RomCommands(params (uint Address, ushort Value)[] commands)
    {
        // 上层统一用字节地址，只有下发 GBA NOR 命令时才转为半字地址。
        Require(device.TryWriteGbaNorCommands(commands.Select(c => (c.Address >> 1, c.Value)).ToArray(), 2000));
    }

    public void BeginDacsWrite() => device.Bus.BeginGbaDacsWrite();
    public void ProgramDacs(uint address, byte[] data) => device.Bus.ProgramGbaDacs(address, data);
    public void EndDacsWrite() => device.Bus.EndGbaDacsWrite();
}
