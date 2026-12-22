using ChisFlashWaterClient.Services;
using static ChisFlashWaterClient.ChdrDirectoryCodec;

namespace ChisFlashWaterClient;

internal interface IChdrNorBus
{
    bool TryReadNor(uint byteAddress, Span<byte> destination);
    void EraseBlock128K(uint byteAddress);
    void ProgramPage1K(uint byteAddress, ReadOnlySpan<byte> data);
}

internal static class ChdrCartridgeService
{
    private const int CommitRegionSize = 256;

    private static bool ReadCopy(IChdrNorBus bus, uint address, out byte[] body, out byte[] commit)
    {
        body = new byte[DirSizeV2];
        commit = new byte[CommitRegionSize];
        return bus.TryReadNor(address, body) && bus.TryReadNor(address + CommitOffset, commit);
    }

    internal static (ChdrDirectory? Directory, int ActiveCopyIndex, bool IsLegacyLocation)
        ReadDirectory(IChdrNorBus bus)
    {
        foreach (var (a, b, legacy) in new[] { (CopyAAddress, CopyBAddress, false),
                                               (LegacyCopyAAddress, LegacyCopyBAddress, true) })
        {
            bool readA = ReadCopy(bus, a, out var bodyA, out var commitA);
            bool readB = ReadCopy(bus, b, out var bodyB, out var commitB);
            int active = SelectCurrentCopy(bodyA, readA ? commitA : [], bodyB, readB ? commitB : [], out var dir);
            if (active >= 0) return (dir, active, legacy);
            // 通信失败时不能把未读到的新目录当成空白，进而启用旧映射。
            if (!readA || !readB) throw ReadError(!readA ? a : b);
        }
        return (null, -1, false);
    }

    internal static int CommitDirectory(IChdrNorBus bus, ChdrDirectory dir, int currentActiveCopyIndex)
    {
        if (!IsSane(dir) || dir.MenuFileName?.Length > MaxMenuNameUnits)
            throw new InvalidDataException(LocalizedText.T("client", "chdr_invalid", "Invalid CHDR directory or menu filename."));

        uint previous = dir.Seq;
        dir.Seq++;
        int target = currentActiveCopyIndex == 0 ? 1 : 0;
        uint address = target == 0 ? CopyAAddress : CopyBAddress;
        try
        {
            var body = EncodeDirectory(dir);
            var commit = EncodeCommitRecord(body, dir.Seq, dir.MenuFileName);
            bus.EraseBlock128K(address);
            for (int offset = 0; offset < body.Length; offset += (int)NorPageBytes)
            {
                int length = Math.Min((int)NorPageBytes, body.Length - offset);
                bus.ProgramPage1K(address + (uint)offset, body.AsSpan(offset, length));
            }
            // 最后一次编程同时发布 CHCM 和菜单原名，原名不在 CHCM 的 CRC 范围内。
            bus.ProgramPage1K(address + CommitOffset, commit);
            if (!ReadCopy(bus, address, out var storedBody, out var storedCommit) ||
                !TryParseCopy(storedBody, storedCommit, out var stored) || stored?.Seq != dir.Seq ||
                !body.AsSpan().SequenceEqual(storedBody) || !storedCommit.AsSpan().StartsWith(commit) ||
                stored.MenuFileName != (string.IsNullOrEmpty(dir.MenuFileName) ? null : dir.MenuFileName))
                throw new IOException(LocalizedText.Tf("client", "chdr_verify", "CHDR verification failed at 0x{0:X6} (Seq {1}).", address, dir.Seq));
            return target;
        }
        catch
        {
            dir.Seq = previous;
            throw;
        }
    }

    // 进度按已完成字节数和 ROM 总字节数报告。最后一桶不读取填充区。
    internal static byte[] ReadGameRom(IChdrNorBus bus, ChdrEntry entry, Action<int, int>? onProgress = null)
    {
        var rom = new byte[entry.RomSize];
        int offset = 0;
        for (int window = 0; window < entry.BucketCount; window++)
        {
            uint address = (uint)entry.GetPhysicalBucket(window) * BucketBytes;
            int length = Math.Min((int)BucketBytes, rom.Length - offset);
            if (!bus.TryReadNor(address, rom.AsSpan(offset, length))) throw ReadError(address);
            offset += length;
            onProgress?.Invoke(offset, rom.Length);
        }
        return rom;
    }

    private static IOException ReadError(uint address) => new(LocalizedText.Tf(
        "client", "chdr_read", "Failed to read CHDR data at 0x{0:X6}.", address));
}

internal sealed class WaterChdrNorBus(WaterDeviceProtocol protocol) : IChdrNorBus, IDisposable
{
    private readonly byte[] buffer = new byte[4096];
    private int selectedBucket;
    internal bool LegacyWindow { get; init; }

    // 仅在水线写入流程中传入已测几何和已有的透传擦除事务，禁止使用固件 0xF3。
    internal NorGeometryInfo? Geometry { get; init; }
    internal Func<WaterDeviceProtocol, uint, int, bool>? EraseSector { get; init; }

    public bool TryReadNor(uint byteAddress, Span<byte> destination)
    {
        while (!destination.IsEmpty)
        {
            uint address = byteAddress;
            int count = Math.Min(buffer.Length, destination.Length);
            if (LegacyWindow)
            {
                int bucket = (int)(byteAddress / BucketBytes);
                if (bucket != selectedBucket)
                {
                    if (bucket >= 128 || !protocol.SelectLegacyRomBucket(bucket, Timeout.Infinite)) return false;
                    selectedBucket = bucket;
                }
                address %= BucketBytes;
                count = Math.Min(count, (int)(BucketBytes - address));
            }
            // GBA 总线按半字读取，奇数尾字节只交付所需的一字节。
            byte[] chunk = count == buffer.Length ? buffer : new byte[(count + 1) & ~1];
            if (!protocol.TryReadRom(address, chunk)) return false;
            chunk.AsSpan(0, count).CopyTo(destination);
            destination = destination[count..];
            byteAddress += (uint)count;
        }
        return true;
    }

    public void Dispose()
    {
        if (selectedBucket != 0 && !protocol.SelectLegacyRomBucket(0, Timeout.Infinite))
            throw new IOException(LocalizedText.T("client", "chdr_restore", "Failed to restore CHDR ROM bank 0."));
    }

    private void RequireWritable()
    {
        if (LegacyWindow || EraseSector is null || Geometry?.SectorSizeBytes != NorBlockBytes)
            throw new NotSupportedException(LocalizedText.T("client", "chdr_write_requires",
                "CHDR writes require WaterLink sector passthrough and 128 KiB NOR sectors."));
    }

    public void EraseBlock128K(uint byteAddress)
    {
        RequireWritable();
        if (byteAddress % NorBlockBytes != 0 || !EraseSector!(protocol, byteAddress, Timeout.Infinite))
            throw new IOException(LocalizedText.Tf("client", "chdr_erase", "CHDR block erase failed at 0x{0:X6}.", byteAddress));
    }

    public void ProgramPage1K(uint byteAddress, ReadOnlySpan<byte> data)
    {
        RequireWritable();
        int size = Geometry!.BufferWriteBytes > 0 ? Geometry.BufferWriteBytes : Geometry.DefaultBufferWriteBytes;
        if ((byteAddress & 1) != 0 || data.IsEmpty || (data.Length & 1) != 0 ||
            byteAddress % NorPageBytes + data.Length > NorPageBytes ||
            !protocol.TryProgramRom(byteAddress, data.ToArray(), (ushort)Math.Min(size, NorPageBytes)))
            throw new IOException(LocalizedText.Tf("client", "chdr_program", "CHDR page programming failed at 0x{0:X6}.", byteAddress));
    }
}
