namespace ChisFlashWaterClient;

/// <summary>
/// 第 3 层（底层擦写执行后端）契约。
/// 仅负责具体硬件的物理扇区表、地址上限、读地址、擦物理扇区、写物理扇区与收尾复原默认页；
/// 不感知业务布局、差量策略或进度计算。
/// </summary>
internal interface INorFlashBackend
{
    NorGeometryInfo Geometry { get; }
    NorSectorMap SectorMap { get; }
    long AddressableLimitBytes { get; }
    ushort BufferWriteBytes { get; }
    bool SupportsSmartDiff { get; }
    bool SupportsReadbackVerify { get; }
    int PreferredChunkBytes { get; }

    void Read(uint byteAddress, Span<byte> destination, Action<int>? onChunkRead = null, CancellationToken cancellationToken = default);
    void EraseSector(uint sectorAddress, int sectorSize, CancellationToken cancellationToken = default);
    void ProgramSector(uint sectorAddress, ReadOnlySpan<byte> data, Action<int>? onChunkWritten, CancellationToken cancellationToken = default);
    void RestoreDefaultBank(bool throwOnFailure);
}
