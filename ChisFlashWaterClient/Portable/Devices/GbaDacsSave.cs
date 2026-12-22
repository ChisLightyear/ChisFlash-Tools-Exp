using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal interface IGbaDacsBus
{
    byte[] ReadRom(uint address, int length);
    void RomCommands(params (uint Address, ushort Value)[] commands);
    bool SupportsDacsWrite { get; }
    void BeginDacsWrite();
    void ProgramDacs(uint address, byte[] data);
    void EndDacsWrite();
}

internal static class GbaDacsSave
{
    private const uint Start = CartridgeOfficialSaveProtocol.GbaDacs8MOffset;
    private const int Size = CartridgeOfficialSaveProtocol.GbaDacs8MBytes;
    private const int Page = 0x2000;
    private const uint Boot = 0x1FFC000;

    internal static byte[] Transfer(IGbaDacsBus bus, byte[]? input)
    {
        if (input is not null && input.Length != Size) throw new InvalidDataException();
        if (input is not null && !bus.SupportsDacsWrite)
            throw new NotSupportedException(ClientText.T("client", "official_dacs_lk", "DACS writes require an LK programmer."));
        try
        {
            bus.RomCommands((0, 0x90));
            if (!bus.ReadRom(0, 4).AsSpan().SequenceEqual(new byte[] { 0xB0, 0, 0x9F, 0 }))
                throw new IOException(ClientText.T("client", "official_dacs_id", "DACS chip ID not recognized."));
        }
        finally { bus.RomCommands((0, 0x50), (0, 0xFF)); }

        if (input is null)
        {
            var data = new byte[Size];
            for (int offset = 0; offset < Size; offset += 4096)
                bus.ReadRom(Start + (uint)offset, 4096).CopyTo(data, offset);
            return data;
        }

        // 前 15 个扇区各 64 KiB，顶部扇区各 8 KiB。最后 8 KiB 只读，含 DACS 标识。
        try
        {
            bus.BeginDacsWrite();
            for (int offset = 0; offset < Size - Page; offset += Page)
            {
                uint address = Start + (uint)offset;
                if (address == Start || address == Boot)
                    Command(bus, address, (0, 0x50), (0, 0x60), (0, 0xD0));
                if (address == Boot)
                    Command(bus, address, (0, 0x50), (address, 0x60), (address, 0xDC));
                if (offset >= 0xF0000 || offset % 0x10000 == 0)
                    Command(bus, address, (0, 0x50), (address, 0x20), (address, 0xD0));
                bus.ProgramDacs(address, input.AsSpan(offset, Page).ToArray());
            }
        }
        finally
        {
            try { bus.RomCommands((0, 0x50), (0, 0xFF)); }
            finally { bus.EndDacsWrite(); }
        }
        return input;
    }

    private static void Command(IGbaDacsBus bus, uint address, params (uint Address, ushort Value)[] words)
    {
        bus.RomCommands(words);
        for (int poll = 0; poll < 20; poll++)
        {
            Thread.Sleep(100);
            int status = bus.ReadRom(address, 2)[0] & 0xE0;
            if (status == 0x80) return;
            if ((status & 0x80) != 0) break;
        }
        throw new IOException(ClientText.Tf("client", "official_dacs_status",
            "DACS unlock or erase failed at 0x{0:X7}.", address));
    }
}
