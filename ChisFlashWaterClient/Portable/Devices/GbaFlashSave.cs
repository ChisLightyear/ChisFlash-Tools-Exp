using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal static class GbaFlashSave
{
    private const int BankBytes = 65536;
    private const int SectorBytes = 4096;

    internal static byte[] Transfer(IOfficialGbaBus bus, ushort id, int bytes, byte[]? input, bool preserveCalibration)
    {
        if (input is not null && input.Length < bytes)
            throw new InvalidDataException(ClientText.Tf("client", "official_size_mismatch",
                "Expected a {0}-byte save file, got {1} bytes.", bytes, input.Length));
        bool atmel = id == 0x1F3D;
        if (input is not null && atmel && !bus.SupportsAtmel)
            throw new NotSupportedException(ClientText.T("client", "official_atmel_lk", "AT29LV512 writes require an LK programmer."));
        if (bus.TransferByLink(input, bytes, preserveCalibration) is { } native) return native;
        var data = input ?? new byte[bytes];
        for (int offset = 0; offset < bytes; offset += SectorBytes)
        {
            uint address = (uint)(offset % BankBytes);
            if (bytes > BankBytes && address == 0)
            {
                Unlock(bus, 0x5555, 0xB0);
                Write(bus, 0, (byte)(offset / BankBytes));
            }
            var sector = data.AsSpan(offset, SectorBytes);
            if (input is null)
            {
                if (!bus.TryReadRamBytes(address, sector)) throw Failure(address);
                continue;
            }
            // e-Reader 在 bank 0 的扫描器校准区属于卡带本身，整扇区保留。
            if (preserveCalibration && offset is 0xD000 or 0xE000) continue;
            if (atmel)
            {
                for (int i = 0; i < SectorBytes; i += 128)
                    bus.ProgramFlash(address + (uint)i, sector.Slice(i, 128).ToArray(), true);
                continue;
            }
            EraseSector(bus, address);
            if (sector.IndexOfAnyExcept((byte)0xFF) >= 0)
                bus.ProgramFlash(address, sector.ToArray(), false);
        }
        return data;
    }

    private static void EraseSector(IOfficialGbaBus bus, uint address)
    {
        Unlock(bus, 0x5555, 0x80);
        Unlock(bus, address, 0x30);
        Span<byte> status = stackalloc byte[2];
        for (int poll = 0; poll < 50; poll++)
        {
            Thread.Sleep(10);
            if (!bus.TryReadRamBytes(address, status)) throw Failure(address);
            if (status[0] == 0xFF && status[1] == 0xFF) return;
        }
        throw Failure(address);
    }

    private static void Unlock(IOfficialGbaBus bus, uint address, byte value)
    {
        Write(bus, 0x5555, 0xAA);
        Write(bus, 0x2AAA, 0x55);
        Write(bus, address, value);
    }

    private static void Write(IOfficialGbaBus bus, uint address, byte value)
    {
        if (!bus.TryWriteRamByte(address, value)) throw Failure(address);
    }

    private static IOException Failure(uint address) => new(ClientText.Tf("client", "official_flash_error",
        "Save FLASH access failed at bank offset 0x{0:X4}.", address));
}
