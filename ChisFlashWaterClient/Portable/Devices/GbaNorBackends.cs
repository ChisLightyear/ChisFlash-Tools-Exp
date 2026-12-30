using System.Diagnostics;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal enum GbaWriteRoute { Legacy, Direct, Bucket, WaterLink }

/// <summary>
/// 第 3 层 GBA NOR 后端集合与工厂：
/// - BeggarDirectGbaBackend：盖中盖与 LK(FlashGBX/GBxCart/碳酸钙/Joey Jr) 0..32 MiB 直连线性单卡；
/// - BeggarBucketGbaBackend：盖中盖与 LK 的 CHM1 / 01G 分桶合卡（7-bit 桶号上限 0..127 = 512 MiB，支持 4 MiB 桶写与原版 32 MiB 选窗写）；
/// - WaterLinkGbaBackend：水线全线性直通（支持多 die chipBase 与低占空比擦除轮询）。
/// </summary>
internal static class GbaNorBackends
{
    private const int DefaultChunkBytes = 4096;
    private const int BucketSizeBytes = 0x400000;
    private const int MaxLegacyBucketCount = 128; // 7-bit bucket selector -> 512 MiB hard limit
    private const long DirectLinearLimitBytes = 0x2000000L; // 32 MiB GBA address window
    private const long WaterLinkDefaultLimitBytes = 0x40000000L; // 1 GiB safe fallback
    private const int LegacyErasePollDelayMs = 20;
    private const int WaterLinkFirstPollDelayMs = 30;
    private const int WaterLinkPollDelayMs = 200;
    private const int EraseSectorTimeoutMs = 30_000;
    private const uint WaterLinkNorChipWords = 128u * 1024u * 1024u / 2u; // 0x0400_0000

    // 只消费现有扫描结果。原版单卡在 CFI 或缓冲条件不足时仍走旧事务。
    internal static GbaWriteRoute ResolveImageRoute(BurnPolicy policy, WaterCartScanResult scan, bool isBeggar, bool hasMenu)
    {
        if (policy.Engine is not (BurnEngine.LegacyGba or BurnEngine.GbaSingle or BurnEngine.GbaMulticart))
            throw new ArgumentException($"Not a GBA image strategy: {policy.Id}", nameof(policy));
        if (policy.Engine == BurnEngine.LegacyGba && !isBeggar)
            throw new InvalidOperationException("ChisFlash 1.0V · Beggar");
        if (!isBeggar) return GbaWriteRoute.WaterLink;
        if (hasMenu) return GbaWriteRoute.Bucket;
        if (policy.Engine == BurnEngine.LegacyGba || scan.Geometry.IsCfiWindowBlank ||
            scan.Geometry.BufferWriteBytes <= 0 || !RomRangeReader.UsesDirectLinearGbaAddressing(scan, true))
            return GbaWriteRoute.Legacy;
        return GbaWriteRoute.Direct;
    }

    internal static INorFlashBackend Create(
        WaterDeviceProtocol protocol, NorGeometryInfo geometry, GbaWriteRoute route,
        ushort bufferWriteBytes, bool originalBeggarWindow = false, int initialSelectedBucket = -1)
    {
        var sectorMap = NorSectorMap.FromGeometry(geometry, 0x20000);
        return route switch
        {
            GbaWriteRoute.WaterLink => new WaterLinkGbaBackend(protocol, geometry, sectorMap, bufferWriteBytes),
            GbaWriteRoute.Direct => new BeggarDirectGbaBackend(protocol, geometry, sectorMap, bufferWriteBytes),
            GbaWriteRoute.Bucket => new BeggarBucketGbaBackend(protocol, geometry, sectorMap, bufferWriteBytes,
                originalBeggarWindow, initialSelectedBucket),
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
    }

    private static string FormatProgramFailure(uint sectorAddress, int offset, WaterDeviceProtocol protocol) =>
        ClientText.Tf("error", "segment_program_failed",
            "Failed to program {0} at offset 0x{1:X}.",
            $"0x{sectorAddress:X6}", offset) + " " + protocol.DescribeLastAckFailure();

    private static void ReadChunked(
        WaterDeviceProtocol protocol,
        uint startAddress,
        Span<byte> destination,
        int chunkSize,
        Action<int>? onChunkRead,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(chunkSize, destination.Length - offset);
            byte[] chunk = new byte[len];
            uint addr = startAddress + (uint)offset;
            if (!protocol.TryReadRom(addr, chunk, Timeout.Infinite))
                throw new IOException($"Failed to read ROM at 0x{addr:X6} ({len} B). {protocol.DescribeLastAckFailure()}");
            chunk.CopyTo(destination.Slice(offset, len));
            onChunkRead?.Invoke(len);
            offset += len;
        }
    }

    private static void ProgramChunked(
        WaterDeviceProtocol protocol,
        uint startAddress,
        ReadOnlySpan<byte> data,
        ushort bufferWriteBytes,
        int chunkSize,
        Action<int>? onChunkWritten,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(chunkSize, data.Length - offset);
            uint addr = startAddress + (uint)offset;
            byte[] chunk = data.Slice(offset, len).ToArray();
            if (!protocol.TryProgramRom(addr, chunk, bufferWriteBytes, Timeout.Infinite))
                throw new IOException(FormatProgramFailure(startAddress, offset, protocol));
            onChunkWritten?.Invoke(len);
            offset += len;
        }
    }

    private static void WaitEraseComplete(
        WaterDeviceProtocol protocol,
        uint pollAddress,
        int firstDelayMs,
        int subsequentDelayMs,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        byte[] word = new byte[2];
        int delayMs = firstDelayMs;
        long startedAt = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!protocol.TryReadRom(pollAddress, word, Timeout.Infinite))
                throw new IOException($"Failed to poll erase status at 0x{pollAddress:X6}. {protocol.DescribeLastAckFailure()}");
            if (BitConverter.ToUInt16(word, 0) == 0xFFFF)
                return;
            if (Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds >= timeoutMs)
                throw new TimeoutException($"Sector erase timed out at 0x{pollAddress:X6} after {timeoutMs} ms (last word 0x{BitConverter.ToUInt16(word, 0):X4}).");
            cancellationToken.ThrowIfCancellationRequested();
            Thread.Sleep(delayMs);
            delayMs = subsequentDelayMs;
        }
    }

    internal sealed class BeggarDirectGbaBackend(
        WaterDeviceProtocol protocol,
        NorGeometryInfo geometry,
        NorSectorMap sectorMap,
        ushort bufferWriteBytes) : INorFlashBackend
    {
        public NorGeometryInfo Geometry => geometry;
        public NorSectorMap SectorMap => sectorMap;
        public long AddressableLimitBytes => geometry.DeviceSizeBytes > 0
            ? Math.Min((long)geometry.DeviceSizeBytes, DirectLinearLimitBytes)
            : DirectLinearLimitBytes;
        public ushort BufferWriteBytes => bufferWriteBytes;
        public bool SupportsSmartDiff => protocol.GbLinkGba is null;
        public bool SupportsReadbackVerify => true;
        public int PreferredChunkBytes => DefaultChunkBytes;

        public void Read(uint byteAddress, Span<byte> destination, Action<int>? onChunkRead = null, CancellationToken cancellationToken = default) =>
            ReadChunked(protocol, byteAddress, destination, DefaultChunkBytes, onChunkRead, cancellationToken);

        public void EraseSector(uint sectorAddress, int sectorSize, CancellationToken cancellationToken = default)
        {
            if ((sectorAddress & 1u) != 0u)
                throw new ArgumentException($"Sector address must be 16-bit aligned: 0x{sectorAddress:X6}.", nameof(sectorAddress));
            cancellationToken.ThrowIfCancellationRequested();
            uint sectorWordAddress = sectorAddress >> 1;
            if (!protocol.TryWriteGbaNorCommands([
                    (0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x80),
                    (0x555u, 0xAA), (0x2AAu, 0x55), (sectorWordAddress, 0x30),
                ], Timeout.Infinite))
            {
                throw new IOException(ClientText.Tf("error", "erase_sector_failed",
                    "Failed to erase sector at 0x{0:X6}.", sectorAddress) + " " + protocol.DescribeLastAckFailure());
            }
            WaitEraseComplete(protocol, sectorAddress, LegacyErasePollDelayMs, LegacyErasePollDelayMs, EraseSectorTimeoutMs, cancellationToken);
        }

        public void ProgramSector(uint sectorAddress, ReadOnlySpan<byte> data, Action<int>? onChunkWritten, CancellationToken cancellationToken = default) =>
            ProgramChunked(protocol, sectorAddress, data, bufferWriteBytes, DefaultChunkBytes, onChunkWritten, cancellationToken);

        public void RestoreDefaultBank(bool throwOnFailure) { }
    }

    internal sealed class BeggarBucketGbaBackend(
        WaterDeviceProtocol protocol,
        NorGeometryInfo geometry,
        NorSectorMap sectorMap,
        ushort bufferWriteBytes,
        bool originalBeggarWindow,
        int initialSelectedBucket) : INorFlashBackend
    {
        private enum BucketState
        {
            Untouched,
            BankZero,
            NonZero,
            UnknownDirty,
        }

        private int selectedBucket = initialSelectedBucket;
        private BucketState bucketState = initialSelectedBucket switch
        {
            < 0 => BucketState.Untouched,
            0 => BucketState.BankZero,
            _ => BucketState.NonZero,
        };

        public NorGeometryInfo Geometry => geometry;
        public NorSectorMap SectorMap => sectorMap;
        public long AddressableLimitBytes => (long)MaxLegacyBucketCount * BucketSizeBytes;
        public ushort BufferWriteBytes => bufferWriteBytes;
        public bool SupportsSmartDiff => protocol.GbLinkGba is null;
        public bool SupportsReadbackVerify => true;
        public int PreferredChunkBytes => DefaultChunkBytes;

        private void SelectBucket(int bucket)
        {
            if (bucket is < 0 or >= MaxLegacyBucketCount)
                throw new ArgumentOutOfRangeException(nameof(bucket), bucket,
                    $"Legacy ROM bucket {bucket} is outside the 7-bit addressable range 0..{MaxLegacyBucketCount - 1} (512 MiB).");

            if (bucketState is BucketState.BankZero or BucketState.NonZero && bucket == selectedBucket)
                return;

            // 发送双写切桶命令前先标记 UnknownDirty：若第 1 条成功、第 2 条失败，
            // RestoreDefaultBank 仍会执行回零恢复，避免硬件滞留未知页。
            bucketState = BucketState.UnknownDirty;
            selectedBucket = -1;
            if (!protocol.SelectLegacyRomBucket(bucket, Timeout.Infinite))
                throw new IOException($"Failed to select ROM bucket {bucket}. {protocol.DescribeLastAckFailure()}");

            selectedBucket = bucket;
            bucketState = bucket == 0 ? BucketState.BankZero : BucketState.NonZero;
        }

        public void Read(uint byteAddress, Span<byte> destination, Action<int>? onChunkRead = null, CancellationToken cancellationToken = default)
        {
            int offset = 0;
            while (offset < destination.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint absolute = byteAddress + (uint)offset;
                int bucket = (int)(absolute / BucketSizeBytes);
                uint local = absolute % BucketSizeBytes;
                int len = Math.Min(destination.Length - offset, BucketSizeBytes - (int)local);
                SelectBucket(bucket);
                ReadChunked(protocol, local, destination.Slice(offset, len), DefaultChunkBytes, onChunkRead, cancellationToken);
                offset += len;
            }
        }

        public void EraseSector(uint sectorAddress, int sectorSize, CancellationToken cancellationToken = default)
        {
            if ((sectorAddress & 1u) != 0u)
                throw new ArgumentException($"Sector address must be 16-bit aligned: 0x{sectorAddress:X6}.", nameof(sectorAddress));
            cancellationToken.ThrowIfCancellationRequested();
            int bucket = (int)(sectorAddress / BucketSizeBytes);
            uint localAddress = sectorAddress % BucketSizeBytes;
            SelectBucket(bucket);
            uint sectorWordAddress = localAddress >> 1;
            if (!protocol.TryWriteGbaNorCommands([
                    (0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x80),
                    (0x555u, 0xAA), (0x2AAu, 0x55), (sectorWordAddress, 0x30),
                ], Timeout.Infinite))
            {
                throw new IOException(ClientText.Tf("error", "erase_sector_failed",
                    "Failed to erase sector at 0x{0:X6}.", sectorAddress) + " " + protocol.DescribeLastAckFailure());
            }
            WaitEraseComplete(protocol, localAddress, LegacyErasePollDelayMs, LegacyErasePollDelayMs, EraseSectorTimeoutMs, cancellationToken);
        }

        public void ProgramSector(uint sectorAddress, ReadOnlySpan<byte> data, Action<int>? onChunkWritten, CancellationToken cancellationToken = default)
        {
            int windowBytes = BucketSizeBytes * (originalBeggarWindow ? 8 : 1);
            int offset = 0;
            while (offset < data.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint absolute = sectorAddress + (uint)offset;
                uint local = absolute % (uint)windowBytes;
                int bucket = (int)((absolute - local) / BucketSizeBytes);
                uint writeAddress = originalBeggarWindow ? absolute : local;
                int len = Math.Min(DefaultChunkBytes, Math.Min(data.Length - offset, windowBytes - (int)local));
                SelectBucket(bucket);
                byte[] chunk = data.Slice(offset, len).ToArray();
                if (!protocol.TryProgramRom(writeAddress, chunk, bufferWriteBytes, Timeout.Infinite))
                    throw new IOException(FormatProgramFailure(sectorAddress, offset, protocol));
                onChunkWritten?.Invoke(len);
                offset += len;
            }
        }

        public void RestoreDefaultBank(bool throwOnFailure)
        {
            if (bucketState is not (BucketState.NonZero or BucketState.UnknownDirty))
                return;

            try
            {
                using (protocol.Bus.BeginCleanupScope())
                {
                    if (protocol.SelectLegacyRomBucket(0, Timeout.Infinite))
                    {
                        selectedBucket = 0;
                        bucketState = BucketState.BankZero;
                    }
                    else if (throwOnFailure)
                    {
                        throw new IOException(ClientText.T("error", "erase_restore_bank_failed",
                            "Could not restore ROM bank 0.") + " " + protocol.DescribeLastAckFailure());
                    }
                }
            }
            catch
            {
                // 异常或取消路径绝不覆盖原始错误。
                if (throwOnFailure) throw;
            }
        }
    }

    internal sealed class WaterLinkGbaBackend(
        WaterDeviceProtocol protocol,
        NorGeometryInfo geometry,
        NorSectorMap sectorMap,
        ushort bufferWriteBytes) : INorFlashBackend
    {
        public NorGeometryInfo Geometry => geometry;
        public NorSectorMap SectorMap => sectorMap;
        public long AddressableLimitBytes => geometry.DeviceSizeBytes > 0 ? geometry.DeviceSizeBytes : WaterLinkDefaultLimitBytes;
        public ushort BufferWriteBytes => bufferWriteBytes;
        public bool SupportsSmartDiff => true;
        public bool SupportsReadbackVerify => true;
        public int PreferredChunkBytes => DefaultChunkBytes;

        public void Read(uint byteAddress, Span<byte> destination, Action<int>? onChunkRead = null, CancellationToken cancellationToken = default) =>
            ReadChunked(protocol, byteAddress, destination, DefaultChunkBytes, onChunkRead, cancellationToken);

        public void EraseSector(uint sectorAddress, int sectorSize, CancellationToken cancellationToken = default)
        {
            if ((sectorAddress & 1u) != 0u)
                throw new ArgumentException($"Sector address must be 16-bit aligned: 0x{sectorAddress:X6}.", nameof(sectorAddress));
            cancellationToken.ThrowIfCancellationRequested();
            uint sectorWordAddress = sectorAddress >> 1;
            uint chipBase = sectorWordAddress & ~(WaterLinkNorChipWords - 1u);
            try
            {
                if (!WriteWord(chipBase + 0x000, 0xF0) ||
                    !WriteWord(chipBase + 0x555, 0xAA) ||
                    !WriteWord(chipBase + 0x2AA, 0x55) ||
                    !WriteWord(chipBase + 0x555, 0x80) ||
                    !WriteWord(chipBase + 0x555, 0xAA) ||
                    !WriteWord(chipBase + 0x2AA, 0x55) ||
                    !WriteWord(sectorWordAddress, 0x30))
                {
                    throw new IOException(ClientText.Tf("error", "erase_sector_failed",
                        "Failed to erase sector at 0x{0:X6}.", sectorAddress) + " " + protocol.DescribeLastAckFailure());
                }
                WaitEraseComplete(protocol, sectorAddress, WaterLinkFirstPollDelayMs, WaterLinkPollDelayMs, EraseSectorTimeoutMs, cancellationToken);
            }
            finally
            {
                try { WriteWord(chipBase + 0x000, 0xF0); } catch { }
            }
        }

        public void ProgramSector(uint sectorAddress, ReadOnlySpan<byte> data, Action<int>? onChunkWritten, CancellationToken cancellationToken = default) =>
            ProgramChunked(protocol, sectorAddress, data, bufferWriteBytes, DefaultChunkBytes, onChunkWritten, cancellationToken);

        public void RestoreDefaultBank(bool throwOnFailure) { }

        private bool WriteWord(uint wordAddress, ushort value) =>
            protocol.TryWriteRom(wordAddress, BitConverter.GetBytes(value), Timeout.Infinite);
    }
}
