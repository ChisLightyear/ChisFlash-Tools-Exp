namespace ChisFlashWaterClient;

internal static class RomRangeReader
{
    // 32 MiB 以内的普通单卡 / 1.0V / 正版 GBA 直接按绝对字节地址寻址，不向存档区写 01G 分桶命令。
    internal static bool UsesDirectLinearGbaAddressing(WaterCartScanResult? scan, bool isGbaSingleProfile)
    {
        if (scan is not { IsBeggarMaxGbcMode: false, IsVfhram: false, IsChwq: false, IsChm1: false, Has01GSaveBackup: false })
            return false;
        if (scan.IsOfficialMaskRomDetected)
            return true;
        if (!isGbaSingleProfile || scan.MenuConfig.IsDetected || NorCartridgeHints.IsGba01G(scan.NorId))
            return false;
        if (scan.Geometry is { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 and <= ChisFlash10Image.CapacityBytes })
            return true;
        return NorCartridgeHints.GetGbaCategory(scan.NorId) == GbaNorCategory.SingleGame;
    }

    // 正版 GBA 只读绝对字节地址。即使保留了手选烧录卡型，也不能向存档区写分桶命令。
    internal static bool TryReadGbaExport(WaterCartScanResult? scan, uint address, byte[] destination,
        Func<uint, byte[], int, bool> readRom, Func<bool> readByProgrammer, Action<int> onRead,
        bool allowDirectLinear = false)
    {
        if (!allowDirectLinear && scan is not { IsOfficialMaskRomDetected: true, IsBeggarMaxGbcMode: false })
            return readByProgrammer();

        return TryReadLinear(address, destination, 4096, Timeout.Infinite, readRom, onRead);
    }

    internal static bool TryReadLinear(uint address, byte[] destination, int chunkSize, int timeoutMs,
        Func<uint, byte[], int, bool> readRom, Action<int>? onRead)
    {
        chunkSize = Math.Clamp(chunkSize, 1, ushort.MaxValue);
        for (int offset = 0; offset < destination.Length;)
        {
            int count = Math.Min(chunkSize, destination.Length - offset);
            byte[] chunk = new byte[count];
            if (!readRom(address + (uint)offset, chunk, timeoutMs)) return false;
            Buffer.BlockCopy(chunk, 0, destination, offset, count);
            offset += count;
            onRead?.Invoke(count);
        }
        return true;
    }
}
