using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal interface IGbaSaveFlashProbeBus
{
    bool TryWriteRamByte(uint address, byte value);
    bool TryReadRamBytes(uint address, Span<byte> destination);
}

internal sealed class GbaSaveRestoreException(string message) : IOException(message);

internal sealed class GbaSaveFlashProbe(IGbaSaveFlashProbeBus bus)
{
    // 手选 FLASH 和游戏码推断都不能证明存档总线支持切页及擦除。
    internal (ushort FlashId, int SizeBytes, string ChipLabel) RequireFlashForTransfer(ushort? expectedId)
    {
        // 每次传输重新打开串口，不能用前一张卡的 ID 代替本次探测。
        var chip = Detect() ?? throw new IOException(ClientText.T("client", "official_save_flash_unconfirmed",
            "Save FLASH not confirmed. No bank switch or erase was issued. Check the save type."));
        if (expectedId.HasValue && chip.FlashId != expectedId) throw OfficialGbaSavePlan.Changed();
        return chip;
    }

    // 恢复命令要独立执行，不能因前一地址写入失败而跳过其他地址。
    private bool TryRestore(uint address, byte value)
    {
        try { return bus.TryWriteRamByte(address, value); }
        catch (Exception) { return false; }
    }

    private static GbaSaveRestoreException RestoreFailed(string original) => new(
        ClientText.Tf("client", "official_probe_restore_failed",
            "Could not confirm save restoration. Stop and check the connection. Original bytes: {0}", original));

    // 参考 FlashGBX ReadFlashSaveID。只有写入后原值不变才继续，丢 ACK 也必须尝试恢复。
    internal bool? TestDirectRam()
    {
        Span<byte> sample = stackalloc byte[16];
        if (!bus.TryReadRamBytes(0, sample)) return null;
        byte original = sample[4];
        try
        {
            byte test = (byte)(original ^ 0xFF);
            if (!bus.TryWriteRamByte(4, test) || !bus.TryReadRamBytes(0, sample)) return null;
            if (sample[4] == original) return false;
            return sample[4] == test ? true : null;
        }
        finally
        {
            if (!TryRestore(4, original))
                throw RestoreFailed($"0x0004={original:X2}");
        }
    }

    internal (ushort FlashId, int SizeBytes, string ChipLabel)? Detect() => Detect(out _);

    internal (ushort FlashId, int SizeBytes, string ChipLabel)? Detect(out bool? directRam)
    {
        directRam = TestDirectRam();
        if (directRam != false) return null;
        Span<byte> saved = stackalloc byte[3];
        if (!bus.TryReadRamBytes(0x5555, saved[..1]) ||
            !bus.TryReadRamBytes(0x2AAA, saved[1..2]) ||
            !bus.TryReadRamBytes(0, saved[2..]))
            return null;

        bool recognized = false;
        try
        {
            if (!bus.TryWriteRamByte(0x5555, 0xAA) ||
                !bus.TryWriteRamByte(0x2AAA, 0x55) ||
                !bus.TryWriteRamByte(0x5555, 0x90))
                return null;

            Span<byte> idBytes = stackalloc byte[2];
            if (!bus.TryReadRamBytes(0x0000, idBytes))
                return null;

            ushort flashId = (ushort)((idBytes[0] << 8) | idBytes[1]);
            recognized = TryDescribeGbaSaveFlashId(flashId, out int sizeBytes, out string chipLabel);
            if (recognized)
                return (flashId, sizeBytes, chipLabel);
            return null;
        }
        finally
        {
            bool reset = TryRestore(0x5555, 0xAA) & TryRestore(0x2AAA, 0x55) & TryRestore(0x5555, 0xF0);
            Thread.Sleep(10);
            reset &= TryRestore(0, 0xF0);
            Thread.Sleep(10);
            if (!recognized)
            {
                bool restored = TryRestore(0x5555, saved[0]) & TryRestore(0x2AAA, saved[1]) & TryRestore(0, saved[2]);
                if (!restored)
                    throw RestoreFailed($"0x5555={saved[0]:X2}, 0x2AAA={saved[1]:X2}, 0x0000={saved[2]:X2}");
            }
            if (!reset)
                throw new GbaSaveRestoreException(ClientText.T("client", "official_probe_reset_failed",
                    "Could not confirm exit from save FLASH ID mode. Stop and check the connection."));
        }
    }

    /// <summary>已知原厂 GBA 存档 FLASH 芯片 ID 对照表（对齐 FlashGBX）。</summary>
    internal static bool TryDescribeGbaSaveFlashId(ushort flashId, out int sizeBytes, out string chipLabel)
    {
        switch (flashId)
        {
            case 0xC209: sizeBytes = 0x20000; chipLabel = "Macronix MX29L010 (128 KiB)"; return true;
            case 0x6213: sizeBytes = 0x20000; chipLabel = "Sanyo LE26FV10N1TS (128 KiB)"; return true;
            case 0xBFD4: sizeBytes = 0x10000; chipLabel = "SST 39VF512 (64 KiB)"; return true;
            case 0x321B: sizeBytes = 0x10000; chipLabel = "Panasonic MN63F805MNP (64 KiB)"; return true;
            case 0x1F3D: sizeBytes = 0x10000; chipLabel = "Atmel AT29LV512 (64 KiB)"; return true;
            case 0xC21C: sizeBytes = 0x10000; chipLabel = "Macronix MX29L512 (64 KiB)"; return true;
            default: sizeBytes = 0; chipLabel = string.Empty; return false;
        }
    }
}
