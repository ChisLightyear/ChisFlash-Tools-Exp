namespace ChisFlashWaterClient;

internal static class RomRangeReader
{
    // 正版 GBA 只读绝对字节地址。即使保留了手选烧录卡型，也不能向存档区写分桶命令。
    internal static bool TryReadGbaExport(WaterCartScanResult? scan, uint address, byte[] destination,
        Func<uint, byte[], int, bool> readRom, Func<bool> readByProgrammer, Action<int> onRead)
    {
        if (scan is not { IsOfficialMaskRomDetected: true, IsBeggarMaxGbcMode: false })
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
