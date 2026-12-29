using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>
/// 物理擦除扇区的真实地址与大小（支持 Top/Bottom Boot 混合扇区芯片）。
/// </summary>
internal readonly record struct NorPhysicalSector(uint Offset, int Size)
{
    public long EndExclusive => (long)Offset + Size;
}

/// <summary>
/// NOR 物理扇区映射表。
/// - 非均匀芯片（Top/Bottom Boot 多 Region）持有精确物理表并二分查询；
/// - 均匀大容量芯片（如 640 MiB）采用 O(1) 计算模式，零内存数组开销。
/// </summary>
internal sealed class NorSectorMap
{
    private readonly NorPhysicalSector[]? explicitSectors;
    private readonly int uniformSectorSize;
    private readonly long capacityBytes;

    private NorSectorMap(NorPhysicalSector[] explicitSectors, long capacityBytes)
    {
        this.explicitSectors = explicitSectors;
        uniformSectorSize = 0;
        this.capacityBytes = capacityBytes;
    }

    private NorSectorMap(int uniformSectorSize, long capacityBytes)
    {
        explicitSectors = null;
        this.uniformSectorSize = uniformSectorSize;
        this.capacityBytes = capacityBytes;
    }

    internal bool IsExplicitTable => explicitSectors is not null;
    internal long CapacityBytes => capacityBytes;

    internal static NorSectorMap FromGeometry(NorGeometryInfo geometry, int fallbackSectorSize = 0x20000)
    {
        if (!geometry.IsCfiWindowBlank &&
            geometry.EraseRegions.Length > 0 &&
            GbcCfiSectorMap.TryBuild(geometry.EraseRegions, geometry.GbcBootBlockFlag, geometry.DeviceSizeBytes, out var built))
        {
            var sectors = new NorPhysicalSector[built.Count];
            for (int i = 0; i < built.Count; i++)
                sectors[i] = new NorPhysicalSector((uint)built[i].Offset, built[i].Size);
            return new NorSectorMap(sectors, geometry.DeviceSizeBytes);
        }

        // 明确检测到多 Region 非均匀几何却缺少有效 region 表时，严禁退回最小扇区盲切造成大扇区误擦。
        if (!geometry.IsCfiWindowBlank &&
            geometry.RegionCount > 1 &&
            geometry.LargestSectorSizeBytes > geometry.SectorSizeBytes)
        {
            throw new InvalidOperationException(ClientText.T("client", "nor_geometry_invalid",
                "The NOR capacity or sector size is invalid. Analyze the cartridge again."));
        }

        int sectorSize = geometry.SectorSizeBytes > 0 ? geometry.SectorSizeBytes : fallbackSectorSize;
        if (sectorSize <= 0)
        {
            throw new InvalidOperationException(ClientText.T("client", "nor_geometry_invalid",
                "The NOR capacity or sector size is invalid. Analyze the cartridge again."));
        }

        long capacity = geometry.DeviceSizeBytes > 0 ? geometry.DeviceSizeBytes : 0;
        return new NorSectorMap(sectorSize, capacity);
    }

    internal static NorSectorMap FromExplicitSectors(IReadOnlyList<(int Offset, int Size)> sectors, long capacityBytes)
    {
        var arr = new NorPhysicalSector[sectors.Count];
        for (int i = 0; i < sectors.Count; i++)
            arr[i] = new NorPhysicalSector((uint)sectors[i].Offset, sectors[i].Size);
        return new NorSectorMap(arr, capacityBytes);
    }

    internal static NorSectorMap CreateUniform(int sectorSizeBytes, long capacityBytes = 0)
    {
        if (sectorSizeBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(sectorSizeBytes));
        return new NorSectorMap(sectorSizeBytes, capacityBytes);
    }

    internal bool TryGetSectorAt(uint byteAddress, out NorPhysicalSector sector)
    {
        if (capacityBytes > 0 && byteAddress >= capacityBytes)
        {
            sector = default;
            return false;
        }

        if (explicitSectors is null)
        {
            uint offset = byteAddress - (byteAddress % (uint)uniformSectorSize);
            sector = new NorPhysicalSector(offset, uniformSectorSize);
            return true;
        }

        int lo = 0;
        int hi = explicitSectors.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            var cur = explicitSectors[mid];
            if (byteAddress < cur.Offset) hi = mid - 1;
            else if (byteAddress >= cur.EndExclusive) lo = mid + 1;
            else
            {
                sector = cur;
                return true;
            }
        }

        sector = default;
        return false;
    }

    internal List<NorPhysicalSector> GetCoveringSectors(uint startAddress, int length)
    {
        if (length <= 0) return [];
        long endExclusive = (long)startAddress + length;
        if (capacityBytes > 0 && endExclusive > capacityBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(length),
                $"Write range 0x{startAddress:X6}..0x{endExclusive - 1:X6} exceeds NOR capacity 0x{capacityBytes:X}.");
        }

        var list = new List<NorPhysicalSector>();
        long cursor = startAddress;
        while (cursor < endExclusive)
        {
            if (!TryGetSectorAt((uint)cursor, out var sector))
            {
                throw new InvalidOperationException(ClientText.T("client", "nor_geometry_invalid",
                    "The NOR capacity or sector size is invalid. Analyze the cartridge again."));
            }
            list.Add(sector);
            cursor = sector.EndExclusive;
        }
        return list;
    }

    internal bool IsAlignedRange(uint startAddress, int length)
    {
        if (length <= 0) return false;
        long endExclusive = (long)startAddress + length;
        if (!TryGetSectorAt(startAddress, out var first) || first.Offset != startAddress)
            return false;

        long cursor = startAddress;
        while (cursor < endExclusive)
        {
            if (!TryGetSectorAt((uint)cursor, out var sector)) return false;
            if (sector.Offset != cursor) return false;
            cursor = sector.EndExclusive;
        }
        return cursor == endExclusive;
    }

    internal long AlignEndExclusive(uint startAddress, int length)
    {
        if (length <= 0) return startAddress;
        long endExclusive = (long)startAddress + length;
        if (!TryGetSectorAt((uint)(endExclusive - 1), out var last))
            throw new InvalidOperationException(ClientText.T("client", "nor_geometry_invalid",
                "The NOR capacity or sector size is invalid. Analyze the cartridge again."));
        return last.EndExclusive;
    }
}

/// <summary>
/// 第 1 层（写入规划层）—— 一段物理地址上的目标数据。
/// 允许非扇区对齐，由 <see cref="NorFlashWriteEngine"/> 自动按真实物理扇区合并与局部读改写（RMW）。
/// </summary>
internal sealed record NorWritePatch(
    uint StartAddress,
    ReadOnlyMemory<byte> Data,
    string? Label = null);

/// <summary>
/// 第 1 层（写入规划层）—— 一个有序写入阶段（例如合卡先写游戏区、最后写前 4 MiB 菜单与目录）。
/// </summary>
internal sealed record NorWriteStage(
    string Label,
    IReadOnlyList<NorWritePatch> Patches,
    bool EraseOnly = false);

/// <summary>
/// 第 2 层策略选项。默认开启两级抽样差量（跳过相同扇区、免擦空扇区），写后校验默认按需开启。
/// </summary>
internal sealed record NorWriteOptions(
    bool SmartDiff = true,
    bool VerifyAfterWrite = false,
    int MaxVerifyRetries = 1,
    bool SkipBlankProgram = true,
    int QuickProbeBytes = 4096);

/// <summary>
/// 第 1 层（写入规划层）—— 完整的有序写入任务清单。
/// 不包含任何烧录器协议、切页方式或差量策略实现细节。
/// </summary>
internal sealed record NorWritePlan(
    IReadOnlyList<NorWriteStage> Stages,
    NorWriteOptions Options);

/// <summary>
/// 第 2 层（统一刷写引擎）为每个物理扇区判定的精确执行动作。
/// </summary>
internal enum NorSectorAction
{
    SkipIdentical,
    ProgramOnly,
    EraseOnly,
    EraseAndProgram,
}

/// <summary>
/// 统一刷写引擎执行汇总报告。
/// </summary>
internal sealed record NorWriteReport(
    int TotalSectors,
    int SkippedIdenticalSectors,
    int SkippedEraseBlankSectors,
    int ErasedSectors,
    int ProgrammedSectors,
    int VerifiedSectors,
    int RetriedSectors,
    long ReadBytes,
    long ImageBytes,
    long ProgrammedBytes);
