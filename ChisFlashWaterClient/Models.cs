using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

public readonly record struct WaterSysInfo(
    uint SysClockHz,
    uint PeripheralClockHz,
    uint PllClockHz,
    uint HseClockHz,
    uint HsiClockHz,
    uint ClockControl,
    uint PeripheralBusDivider,
    byte ClockSource,
    bool UsbPhyConnected,
    byte SclkDividerHigh,
    byte SclkDividerLow);

public sealed class DetectedNorGameInfo
{
    public int StartBucket { get; set; }
    public int EndBucket { get; set; }
    public uint StartAddress => (uint)(StartBucket * WaterLinkLayout.BucketBytes);
    public uint EndAddress => (uint)(((EndBucket + 1) * WaterLinkLayout.BucketBytes) - 1);
    public string Title { get; set; } = string.Empty;
    public string GameCode { get; set; } = string.Empty;
    internal int GameBoyRomTitleCapacity { get; init; } = 11;
    public bool IsMenu { get; set; }
    public string KindText => IsMenu
        ? LocalizedText.T("value", "kind_menu", "Menu")
        : LocalizedText.T("value", "kind_game", "Game");
    public string SizeText => $"{EndBucket - StartBucket + 1} x 4 MiB";
    public string BucketRangeText => $"{StartBucket:00}-{EndBucket:00}";
}

public enum GbaNorCategory
{
    Unknown,
    SingleGame,
    Multicart,
}

public sealed class NorGeometryInfo
{
    internal NorCfiFields IdentityFields { get; init; }
    internal int ByteProgramLimit { get; set; } = ushort.MaxValue;
    internal const int StandardBufferWriteDefault = 256;
    internal int DefaultBufferWriteBytes { get; set; } = StandardBufferWriteDefault;

    internal NorGeometryInfo CopyForWrite(int capacity, int sector)
    {
        var copy = (NorGeometryInfo)MemberwiseClone();
        bool geometryChanged = capacity != DeviceSizeBytes || sector != SectorSizeBytes;
        copy.DeviceSizeBytes = capacity;
        copy.SectorSizeBytes = sector;
        copy.SectorCount = sector > 0 ? capacity / sector : 0;
        if (geometryChanged)
        {
            copy.EraseRegions = [];
            copy.GbcBootBlockFlag = 0;
            copy.RegionCount = 1;
            copy.LargestSectorSizeBytes = sector;
        }
        else
        {
            if (copy.LargestSectorSizeBytes <= 0) copy.LargestSectorSizeBytes = sector;
            if (copy.RegionCount <= 0) copy.RegionCount = 1;
        }
        return copy;
    }

    public int DeviceSizeBytes { get; set; }
    public bool IsCfiWindowBlank { get; init; }
    public int SectorCount { get; set; }
    public int SectorSizeBytes { get; set; }
    public int BufferWriteBytes { get; set; }
    public int LargestSectorSizeBytes { get; set; }
    public int RegionCount { get; set; }
    public ushort PrimaryCommandSetId { get; set; }
    public string CommandSetName { get; set; } = "Unknown";
    // True only for S70GL02GS-style stacked 2 Gbit NOR that requires per-die command addressing.
    public bool IsS70Gl02GsDualDie { get; set; }
    public bool IsWaterLinkMultiNor { get; set; }
    // 仅 GBC/MAX 单次 CFI 读填写：Erase Block Region 明细（按 CFI 表顺序）与 0x9E bootFlag。
    // 扇区布局由 GbcCfiSectorMap 依此动态生成；空数组表示没有读到 region 表，不猜。
    public GbcEraseRegionInfo[] EraseRegions { get; set; } = [];
    public byte GbcBootBlockFlag { get; set; }
}

public sealed class MenuFlashStatusInfo
{
    public int ExplicitSaveAreaAddress { get; set; } = -1;
    public int SaveAreaAddress => ExplicitSaveAreaAddress >= 0 ? ExplicitSaveAreaAddress : StatusAddress + SectorSize;
    public int StatusAddress { get; set; }
    public int SectorSize { get; set; }
    public int ExplicitItemListAddress { get; set; } = -1;
    public byte Version { get; set; }
    public bool BatteryPresent { get; set; }
    public ushort LastBootMenuIndex { get; set; }
    public byte LastBootSaveIndex { get; set; }
    public byte LastBootSaveType { get; set; }
    public byte SramBankType { get; set; }
    public byte SettingsMagic { get; set; }
    public byte SettingsFlags { get; set; }
    public int ItemListAddress => ExplicitItemListAddress >= 0
        ? ExplicitItemListAddress
        : StatusAddress - SectorSize;
}

public sealed class MenuItemConfigInfo
{
    public int Index { get; set; }
    public int EntryAddress { get; set; }
    public byte Font { get; set; }
    public byte TitleLength { get; set; }
    public ushort RomOffsetBlocks { get; set; }
    public ushort RomSizeBlocks { get; set; }
    public byte SaveType { get; set; }
    public byte SaveIndex { get; set; }
    public ushort HiddenKeysMask { get; set; }
    public byte CoverIndex { get; set; } = 0xFF;
    public byte CoverFlags { get; set; }
    public string Title { get; set; } = string.Empty;
    public int StartBucket => RomOffsetBlocks >> 3;
    public int CoveredBucketCount => Math.Max(1, (RomSizeBlocks + 7) >> 3);
    public int EndBucket => StartBucket + CoveredBucketCount - 1;
    public string BucketRangeText => $"{StartBucket:00}-{EndBucket:00}";
    public string SaveTypeText => SaveType switch
    {
        1 => LocalizedText.T("value", "save_type_sram_256k", "SRAM 256K"),
        2 => LocalizedText.T("value", "save_type_sram_512k", "SRAM 512K"),
        3 => LocalizedText.T("value", "save_type_sram_1m", "SRAM 1M"),
        _ => LocalizedText.T("value", "save_type_none", "NONE"),
    };
}

public sealed class GbaMenuFirstScreenPreviewInfo
{
    public bool IsDetected { get; set; }
    public int PackOffset { get; set; }
    public int PackSize { get; set; }
    public int PaletteBase { get; set; }
    public byte[] PaletteData { get; set; } = [];
    public Dictionary<int, string> GameCodesByIndex { get; set; } = [];
    public Dictionary<int, byte[]> CoverPixelsByIndex { get; set; } = [];
}

public sealed class WaterMenuConfigInfo
{
    public bool IsDetected { get; set; }
    public MenuFlashStatusInfo Status { get; set; } = new();
    public List<MenuItemConfigInfo> Items { get; set; } = [];
    public int ItemCount => Items.Count;
    public IReadOnlyList<int> StartBuckets => Items
        .Select(item => item.StartBucket)
        .Distinct()
        .OrderBy(bucket => bucket)
        .ToArray();
}

public sealed class WlMappingHeaderInfo
{
    public uint Magic { get; set; }
    public ushort Version { get; set; }
    public ushort HeaderSize { get; set; }
    public uint Flags { get; set; }
    public int BucketOwnerOffset { get; set; }
    public ushort BucketOwnerEntrySize { get; set; }
    public ushort BucketOwnerCount { get; set; }
    public int RomMapRecordOffset { get; set; }
    public ushort RomMapRecordSize { get; set; }
    public ushort RomMapRecordCount { get; set; }
    public uint MappingChecksum { get; set; }
}

public sealed class WlRomMapRecordInfo
{
    public int EntrySlot { get; set; }
    public int LogicalBucketCount { get; set; }
    public List<int> PhysicalBuckets { get; set; } = [];
    public string PhysicalBucketText => WaterCartEntry.FormatBucketList(PhysicalBuckets);
}

public sealed class WaterWlMappingInfo
{
    public bool IsDetected { get; set; }
    public bool UsingBackupCopy { get; set; }
    public int SourceAddress { get; set; }
    public bool LegacyVersionDetected { get; set; }
    public string ValidationError { get; set; } = string.Empty;
    public bool HasChecksum { get; set; }
    public bool IsChecksumValid { get; set; }
    public uint ComputedChecksum { get; set; }
    public WlMappingHeaderInfo Header { get; set; } = new();
    public ushort[] BucketOwners { get; set; } = [];
    public List<WlRomMapRecordInfo> Records { get; set; } = [];
    public byte[] RawSector { get; set; } = [];
    public int RecordCount => Records.Count;
}

public sealed class WaterMagicMetadataSyncInfo
{
    public bool IsApplicable { get; set; }
    public int MenuItemCount { get; set; }
    public int MappingRecordCount { get; set; }
    public List<int> MenuOnlySlots { get; set; } = [];
    public List<int> MappingOnlySlots { get; set; } = [];
    public List<int> SlotRangeMismatchSlots { get; set; } = [];
    public List<int> NonSequentialRecordSlots { get; set; } = [];

    public bool NeedsRepair => IsApplicable && (
        MenuItemCount != MappingRecordCount ||
        MenuOnlySlots.Count > 0 ||
        MappingOnlySlots.Count > 0 ||
        SlotRangeMismatchSlots.Count > 0 ||
        NonSequentialRecordSlots.Count > 0);
}

public sealed class WlMappingDeletePlan
{
    public int EntrySlot { get; set; }
    public int LogicalBucketCount { get; set; }
    public List<int> ClearedBuckets { get; set; } = [];
    public List<int> OwnerConflictBuckets { get; set; } = [];
    public string ClearedBucketText => WaterCartEntry.FormatBucketList(ClearedBuckets);
    public string OwnerConflictText => WaterCartEntry.FormatBucketList(OwnerConflictBuckets);
}

public sealed class WaterSaveSlotSummaryInfo
{
    public const int SlotCount = 63;

    public bool IsAvailable { get; set; }
    public bool HasFullAbPreview { get; set; }
    public byte[] Entries { get; set; } = new byte[SlotCount];

    public byte GetEntryFlags(int gameSlot) =>
        gameSlot is >= 0 && gameSlot < Entries.Length
            ? Entries[gameSlot]
            : (byte)0;
}

public sealed class WaterRuntimeStatusInfo
{
    public bool IsAvailable { get; set; }
    public int BucketId { get; set; }
    public bool MapperLocked { get; set; }
    public bool GameModeActive { get; set; }
    public bool SupportsWaterLinkFixedLayout { get; set; }
    public int NorChipValidMask { get; set; }
    public int NorChipCount { get; set; }
    public int? CurrentGameSlot { get; set; }
    public uint SaveDelayRaw { get; set; }
}

public sealed class WaterCartEntry
{
    public DetectedNorGameInfo? HeaderGame { get; set; }
    public MenuItemConfigInfo? MenuItem { get; set; }
    public WlRomMapRecordInfo? WlRecord { get; set; }
    public int AllocatedSizeBytesOverride { get; set; }
    public int EntrySlotOverride { get; set; } = -1;
    internal IReadOnlyList<int>? PhysicalBucketsOverride { get; init; }
    public int SaveLengthBytesOverride { get; set; }
    public string SourceTextOverride { get; set; } = string.Empty;
    public string SaveTypeTextOverride { get; set; } = string.Empty;
    public int RomOffsetBankOverride { get; set; } = -1;
    public int RomBankCountOverride { get; set; }
    public byte[] SaveBankMapOverride { get; set; } = [];
    public bool UsesSharedSaveOverride { get; set; }
    public byte MbcTypeOverride { get; set; }
    public int RamBankCountOverride { get; set; }
    public bool HasBatteryOverride { get; set; }
    public string DirectoryTitleOverride { get; set; } = string.Empty;

    public bool FoundByHeaderScan => HeaderGame is not null;
    public bool FoundInMenuConfig => MenuItem is not null;
    public bool FoundInWlMapping => WlRecord is not null;
    public bool IsMenu => HeaderGame?.IsMenu ?? false;

    public int EntrySlot => EntrySlotOverride >= 0
        ? EntrySlotOverride
        : WlRecord?.EntrySlot ?? MenuItem?.Index ?? -1;
    public int SortKey => EntrySlot >= 0 ? EntrySlot : StartBucket;

    public int StartBucket => PhysicalBuckets.Count > 0
        ? PhysicalBuckets[0]
        : MenuItem?.StartBucket ?? HeaderGame?.StartBucket ?? 0;

    public int EndBucket => PhysicalBuckets.Count > 0
        ? PhysicalBuckets[^1]
        : MenuItem?.EndBucket ?? HeaderGame?.EndBucket ?? StartBucket;

    public IReadOnlyList<int> PhysicalBuckets
    {
        get
        {
            if (PhysicalBucketsOverride is { } buckets) return buckets;
            if (WlRecord is not null && WlRecord.PhysicalBuckets.Count > 0)
            {
                return WlRecord.PhysicalBuckets;
            }

            int startBucket = MenuItem?.StartBucket ?? HeaderGame?.StartBucket ?? 0;
            int endBucket = MenuItem?.EndBucket ?? HeaderGame?.EndBucket ?? startBucket;
            if (endBucket < startBucket)
            {
                endBucket = startBucket;
            }

            return Enumerable.Range(startBucket, endBucket - startBucket + 1).ToArray();
        }
    }

    public uint StartAddress => (uint)(StartBucket * WaterLinkLayout.BucketBytes);
    public uint EndAddress => (uint)(((EndBucket + 1) * WaterLinkLayout.BucketBytes) - 1);
    public int LogicalBucketCount => WlRecord?.LogicalBucketCount ?? Math.Max(1, PhysicalBuckets.Count);
    public bool CanDelete => EntrySlot >= 0 && !IsMenu && (FoundInMenuConfig || FoundInWlMapping || RomOffsetBankOverride >= 0);

    public string KindText => IsMenu
        ? LocalizedText.T("value", "kind_menu", "Menu")
        : LocalizedText.T("value", "kind_game", "Game");

    public string SourceText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(SourceTextOverride))
            {
                return SourceTextOverride;
            }

            List<string> parts = [];
            if (FoundInWlMapping)
            {
                parts.Add(LocalizedText.T("value", "source_wl", "WL"));
            }

            if (FoundInMenuConfig)
            {
                parts.Add(LocalizedText.T("value", "source_menu", "Menu"));
            }

            if (FoundByHeaderScan)
            {
                parts.Add(LocalizedText.T("value", "source_nor", "NOR"));
            }

            return parts.Count > 0
                ? string.Join("+", parts)
                : LocalizedText.T("value", "source_unknown", "Unknown");
        }
    }

    public string Title => !string.IsNullOrWhiteSpace(DirectoryTitleOverride)
        ? DirectoryTitleOverride
        : !string.IsNullOrWhiteSpace(MenuItem?.Title)
        ? MenuItem!.Title
        : !string.IsNullOrWhiteSpace(HeaderGame?.Title)
            ? HeaderGame!.Title
            : EntrySlot >= 0
                ? LocalizedText.Tf("value", "untitled_entry_slot", "Untitled Entry #{0:000}", EntrySlot + 1)
                : LocalizedText.T("value", "untitled", "UNTITLED");

    public string HeaderTitle => HeaderGame?.Title ?? string.Empty;
    public string MenuTitle => MenuItem?.Title ?? string.Empty;
    public string BucketRangeText => FormatBucketList(PhysicalBuckets);
    public int? MenuIndex => EntrySlot >= 0 ? EntrySlot + 1 : null;
    public ushort? RomOffsetBlocks => MenuItem?.RomOffsetBlocks;
    public ushort? RomSizeBlocks => MenuItem?.RomSizeBlocks;
    public byte? SaveType => MenuItem?.SaveType;
    public int SaveLengthBytes => SaveLengthBytesOverride > 0
        ? SaveLengthBytesOverride
        : SaveType switch
        {
            1 => 0x8000,
            2 => 0x10000,
            3 => 0x20000,
            _ => 0,
        };
    public string SaveTypeText => !string.IsNullOrWhiteSpace(SaveTypeTextOverride)
        ? SaveTypeTextOverride
        : MenuItem?.SaveTypeText ?? string.Empty;
    public byte? SaveIndex => MenuItem?.SaveIndex;
    public int? InferredSpiSlot => FoundInWlMapping ? null : StartBucket is > 0 and <= WaterSaveSlotSummaryInfo.SlotCount ? StartBucket - 1 : null;
    public int RomOffsetBank => RomOffsetBankOverride;
    public int RomBankCount => RomBankCountOverride;
    public IReadOnlyList<byte> SaveBankMap => SaveBankMapOverride;
    public bool UsesSharedSave => UsesSharedSaveOverride;
    public byte MbcType => MbcTypeOverride;
    public int RamBankCount => RamBankCountOverride;
    public bool HasBattery => HasBatteryOverride;
    public string DirectoryTitle => DirectoryTitleOverride;

    public static string FormatBucketList(IEnumerable<int> buckets)
    {
        List<int> bucketList = buckets
            .Distinct()
            .OrderBy(bucket => bucket)
            .ToList();

        if (bucketList.Count == 0)
        {
            return string.Empty;
        }

        if (bucketList.Count == 1)
        {
            return bucketList[0].ToString("00");
        }

        bool contiguous = true;
        for (int i = 1; i < bucketList.Count; i++)
        {
            if (bucketList[i] != bucketList[i - 1] + 1)
            {
                contiguous = false;
                break;
            }
        }

        if (contiguous)
        {
            return $"{bucketList[0]:00}-{bucketList[^1]:00}";
        }

        return string.Join(", ", bucketList.Select(bucket => bucket.ToString("00")));
    }
}

internal sealed class NorScanInfo
{
    internal bool IsChipRecognized { get; set; } = true;
    internal bool IsNorProbeOnly { get; set; }
    internal bool IsWriteProtected { get; set; }
    internal string WriteProtectionReason { get; set; } = string.Empty;
    internal byte[] NorId { get; set; } = [];
    internal byte[] GbcFlashId { get; set; } = [];
    internal string RawNorIdHex { get; set; } = string.Empty;
    internal string ChipName { get; set; } = string.Empty;
    internal string CapacitySummary { get; set; } = string.Empty;
    internal string SectorSummary { get; set; } = string.Empty;
    internal NorGeometryInfo Geometry { get; set; } = new();

    internal NorScanInfo CopyForWrite(int capacity, int sector)
    {
        var copy = (NorScanInfo)MemberwiseClone();
        copy.Geometry = Geometry.CopyForWrite(capacity, sector);
        return copy;
    }
}

internal sealed record MtpStorageSnapshot
{
    internal bool IsMtpMode { get; set; }
    internal string? MtpDeviceId { get; set; }
    internal ulong MtpStorageTotalBytes { get; set; }
    internal ulong MtpStorageFreeBytes { get; set; }
    internal string? MtpMenuObjectId { get; set; }
    internal string? MtpMenuFileName { get; set; }
    internal ulong MtpMenuSizeBytes { get; set; }
    internal Dictionary<int, string> MtpObjectMap { get; } = [];
    internal Dictionary<int, string> MtpCoverObjectMap { get; } = [];
    internal Dictionary<int, string> MtpSaveObjectMap { get; } = [];
}

internal sealed record CartridgeDirectories
{
    internal bool IsVfhram { get; set; }
    internal VfhramDirectory? VfhramDirectory { get; set; }
    internal ChdrDirectory? ChdrDirectory { get; set; }
    internal int ChdrActiveCopyIndex { get; set; } = -1;
    internal bool IsChdrLegacyLocation { get; set; }
    internal bool IsSuperChis { get; set; }
    internal SuperFwHeaderInfo? SuperChisFirmware { get; set; }
    internal SuperChisToc? SuperChisDirectory { get; set; }
    internal ushort SuperChisInitialStatus { get; set; }
    internal byte[]? Mbc5EightMiBRomImage { get; set; }
    internal byte[]? Mbc5FixedSlotRomImage { get; set; }
    internal bool IsFcMbcxContent { get; set; }
    internal bool IsMdMbcxContent { get; set; }
    internal bool HasBeggarMaxDirectoryHeaders { get; set; }
    internal string GameBoyMenuHeaderTitle { get; set; } = string.Empty;
    internal int GameBoyMenuTitleCapacity { get; set; } = 11;
    internal WaterMenuConfigInfo MenuConfig { get; set; } = new();
    internal WaterWlMappingInfo WlMapping { get; set; } = new();
    internal WaterMagicMetadataSyncInfo MagicMetadataSync { get; set; } = new();
}

internal sealed record CartridgeSaveStatus
{
    internal Dictionary<int, bool> WaterLinkSaveDataByEntrySlot { get; set; } = [];
    internal Dictionary<int, string> WaterLinkSaveStatusTextByEntrySlot { get; set; } = [];
    internal Dictionary<int, bool> LegacySaveDataByEntrySlot { get; set; } = [];
    internal Dictionary<int, string> LegacySaveStatusTextByEntrySlot { get; set; } = [];
    internal Dictionary<int, bool> BatterylessSaveDataByEntrySlot { get; set; } = [];
    internal Dictionary<int, int> BatterylessSaveSizeByEntrySlot { get; set; } = [];
    internal Dictionary<int, string> BatterylessSaveStatusTextByEntrySlot { get; set; } = [];
    internal WaterSaveSlotSummaryInfo SaveSlotSummary { get; set; } = new();
}

internal sealed record CartridgeHardwareInfo
{
    internal bool HasGbaHeaderScan { get; set; }
    internal bool Has01GSaveBackup { get; set; }
    internal bool IsChm1 { get; set; }
    internal string? StandardWaterLinkId { get; set; }
    internal bool IsChwq { get; set; }
    internal bool NoCartridgeDetected { get; set; }
    internal bool IsBeggarMaxGbcMode { get; set; }
    internal byte? DetectedGbcCartridgeType { get; set; }
    internal byte[]? OfficialGbcHeader { get; set; }
    internal ushort? DetectedGbaSaveFlashId { get; set; }
    internal byte[]? OfficialGbaHeader { get; set; }
    internal int? DetectedGbaEepromBytes { get; set; }
    internal int? DetectedGbaSaveFlashBytes { get; set; }
    internal bool DetectedGbaHardwareRtc { get; set; }
    internal bool DetectedGbcHardwareRtc { get; set; }
    internal Mbc3RtcFooter? DetectedGbcRtcFooter { get; set; }
    internal string? DetectedOfficialLegacyMode { get; set; }
    internal CartridgeIdentity? Identity { get; set; }
    internal WaterRuntimeStatusInfo RuntimeStatus { get; set; } = new();
}

public sealed class WaterCartScanResult
{
    internal NorScanInfo Nor { get; private set; } = new();
    internal MtpStorageSnapshot Mtp { get; private set; } = new();
    internal CartridgeDirectories Directories { get; private set; } = new();
    internal CartridgeSaveStatus Saves { get; private set; } = new();
    internal CartridgeHardwareInfo Hardware { get; private set; } = new();

    // 仅写入规划副本共享扫描身份。新扫描拥有自己的清空任务和标题草稿。
    internal WaterCartScanResult SourceScan => sourceScan ?? this;
    private WaterCartScanResult? sourceScan;

    internal WaterCartScanResult WithWriteGeometry(int capacity, int sector)
    {
        var plan = (WaterCartScanResult)MemberwiseClone();
        plan.sourceScan = SourceScan;
        plan.Nor = Nor.CopyForWrite(capacity, sector);
        // 保持各组属性独立，原有的目录条目和 ROM 缓冲区仍按引用只读复用。
        plan.Hardware = Hardware with { };
        plan.Directories = Directories with { };
        plan.Saves = Saves with { };
        plan.Mtp = Mtp with { };
        return plan;
    }

    public bool IsNorProbeOnly { get => Nor.IsNorProbeOnly; set => Nor.IsNorProbeOnly = value; }
    public bool HasGbaHeaderScan { get => Hardware.HasGbaHeaderScan; set => Hardware.HasGbaHeaderScan = value; }
    internal bool Has01GSaveBackup { get => Hardware.Has01GSaveBackup; set => Hardware.Has01GSaveBackup = value; }
    public bool IsChm1 { get => Hardware.IsChm1; set => Hardware.IsChm1 = value; }
    public string? StandardWaterLinkId { get => Hardware.StandardWaterLinkId; set => Hardware.StandardWaterLinkId = value; }
    public bool IsChwq { get => Hardware.IsChwq; set => Hardware.IsChwq = value; }
    public bool UsesChm1Layout => WlMapping.IsDetected &&
        (WlMapping.Header.Flags & GbaMultiMenuBuilder.Services.Chm1Layout.LocalSaveFlag) != 0;
    public bool NoCartridgeDetected { get => Hardware.NoCartridgeDetected; set => Hardware.NoCartridgeDetected = value; }
    public bool IsBeggarMaxGbcMode { get => Hardware.IsBeggarMaxGbcMode; set => Hardware.IsBeggarMaxGbcMode = value; }
    internal bool IsVfhram { get => Directories.IsVfhram; set => Directories.IsVfhram = value; }
    internal VfhramDirectory? VfhramDirectory { get => Directories.VfhramDirectory; set => Directories.VfhramDirectory = value; }
    public bool IsMtpMode { get => Mtp.IsMtpMode; init => Mtp.IsMtpMode = value; }
    public string? MtpDeviceId { get => Mtp.MtpDeviceId; init => Mtp.MtpDeviceId = value; }
    public ulong MtpStorageTotalBytes { get => Mtp.MtpStorageTotalBytes; init => Mtp.MtpStorageTotalBytes = value; }
    public ulong MtpStorageFreeBytes { get => Mtp.MtpStorageFreeBytes; internal set => Mtp.MtpStorageFreeBytes = value; }
    public string? MtpMenuObjectId { get => Mtp.MtpMenuObjectId; internal set => Mtp.MtpMenuObjectId = value; }
    public string? MtpMenuFileName { get => Mtp.MtpMenuFileName; internal set => Mtp.MtpMenuFileName = value; }
    public ulong MtpMenuSizeBytes { get => Mtp.MtpMenuSizeBytes; internal set => Mtp.MtpMenuSizeBytes = value; }
    public Dictionary<int, string> MtpObjectMap => Mtp.MtpObjectMap;
    public Dictionary<int, string> MtpCoverObjectMap => Mtp.MtpCoverObjectMap;
    public Dictionary<int, string> MtpSaveObjectMap => Mtp.MtpSaveObjectMap;
    internal ChdrDirectory? ChdrDirectory { get => Directories.ChdrDirectory; set => Directories.ChdrDirectory = value; }
    internal int ChdrActiveCopyIndex { get => Directories.ChdrActiveCopyIndex; set => Directories.ChdrActiveCopyIndex = value; }
    internal bool IsChdrLegacyLocation { get => Directories.IsChdrLegacyLocation; set => Directories.IsChdrLegacyLocation = value; }
    public bool IsChdrDetected => ChdrDirectory is not null;
    public bool IsSuperChis { get => Directories.IsSuperChis; set => Directories.IsSuperChis = value; }
    internal SuperFwHeaderInfo? SuperChisFirmware { get => Directories.SuperChisFirmware; set => Directories.SuperChisFirmware = value; }
    internal SuperChisToc? SuperChisDirectory { get => Directories.SuperChisDirectory; set => Directories.SuperChisDirectory = value; }
    internal ushort SuperChisInitialStatus { get => Directories.SuperChisInitialStatus; set => Directories.SuperChisInitialStatus = value; }
    public byte[]? Mbc5EightMiBRomImage { get => Directories.Mbc5EightMiBRomImage; set => Directories.Mbc5EightMiBRomImage = value; }
    public byte[]? Mbc5FixedSlotRomImage { get => Directories.Mbc5FixedSlotRomImage; set => Directories.Mbc5FixedSlotRomImage = value; }
    public bool IsFcMbcxContent { get => Directories.IsFcMbcxContent; set => Directories.IsFcMbcxContent = value; }
    public bool IsMdMbcxContent { get => Directories.IsMdMbcxContent; set => Directories.IsMdMbcxContent = value; }
    public bool HasBeggarMaxDirectoryHeaders { get => Directories.HasBeggarMaxDirectoryHeaders; set => Directories.HasBeggarMaxDirectoryHeaders = value; }
    internal string GameBoyMenuHeaderTitle { get => Directories.GameBoyMenuHeaderTitle; set => Directories.GameBoyMenuHeaderTitle = value; }
    internal int GameBoyMenuTitleCapacity { get => Directories.GameBoyMenuTitleCapacity; set => Directories.GameBoyMenuTitleCapacity = value; }
    public bool IsChipRecognized { get => Nor.IsChipRecognized; set => Nor.IsChipRecognized = value; }
    public byte? DetectedGbcCartridgeType { get => Hardware.DetectedGbcCartridgeType; set => Hardware.DetectedGbcCartridgeType = value; }
    internal byte[]? OfficialGbcHeader { get => Hardware.OfficialGbcHeader; set => Hardware.OfficialGbcHeader = value; }
    public ushort? DetectedGbaSaveFlashId { get => Hardware.DetectedGbaSaveFlashId; set => Hardware.DetectedGbaSaveFlashId = value; }
    internal byte[]? OfficialGbaHeader { get => Hardware.OfficialGbaHeader; set => Hardware.OfficialGbaHeader = value; }
    internal int? DetectedGbaEepromBytes { get => Hardware.DetectedGbaEepromBytes; set => Hardware.DetectedGbaEepromBytes = value; }
    public int? DetectedGbaSaveFlashBytes { get => Hardware.DetectedGbaSaveFlashBytes; set => Hardware.DetectedGbaSaveFlashBytes = value; }
    public bool DetectedGbaHardwareRtc { get => Hardware.DetectedGbaHardwareRtc; set => Hardware.DetectedGbaHardwareRtc = value; }
    public bool DetectedGbcHardwareRtc { get => Hardware.DetectedGbcHardwareRtc; set => Hardware.DetectedGbcHardwareRtc = value; }
    internal Mbc3RtcFooter? DetectedGbcRtcFooter { get => Hardware.DetectedGbcRtcFooter; set => Hardware.DetectedGbcRtcFooter = value; }
    public string? DetectedOfficialLegacyMode { get => Hardware.DetectedOfficialLegacyMode; set => Hardware.DetectedOfficialLegacyMode = value; }
    public bool IsOfficialMaskRomDetected => !string.IsNullOrEmpty(DetectedOfficialLegacyMode);
    internal CartridgeIdentity? Identity { get => Hardware.Identity; set => Hardware.Identity = value; }
    public bool IsWriteProtected { get => Nor.IsWriteProtected; set => Nor.IsWriteProtected = value; }
    public string WriteProtectionReason { get => Nor.WriteProtectionReason; set => Nor.WriteProtectionReason = value; }
    public byte[] NorId { get => Nor.NorId; set => Nor.NorId = value; }
    /// <summary>GBC/MAX 侧 TryGbcReadFlashId 读到的原始 4 字节 byte 模式 ID，未做 8 字节桥接。</summary>
    public byte[] GbcFlashId { get => Nor.GbcFlashId; set => Nor.GbcFlashId = value; }
    public bool HasNorId
    {
        get
        {
            ReadOnlySpan<byte> id = IsBeggarMaxGbcMode ? GbcFlashId : NorId;
            return id.IndexOfAnyExcept((byte)0) >= 0 && id.IndexOfAnyExcept((byte)0xFF) >= 0;
        }
    }
    public string RawNorIdHex { get => Nor.RawNorIdHex; set => Nor.RawNorIdHex = value; }
    public string ChipName { get => Nor.ChipName; set => Nor.ChipName = value; }
    public string CapacitySummary { get => Nor.CapacitySummary; set => Nor.CapacitySummary = value; }
    public string SectorSummary { get => Nor.SectorSummary; set => Nor.SectorSummary = value; }
    public NorGeometryInfo Geometry { get => Nor.Geometry; set => Nor.Geometry = value; }
    public List<DetectedNorGameInfo> Games { get; set; } = [];
    public WaterMenuConfigInfo MenuConfig { get => Directories.MenuConfig; set => Directories.MenuConfig = value; }
    public WaterWlMappingInfo WlMapping { get => Directories.WlMapping; set => Directories.WlMapping = value; }
    public WaterMagicMetadataSyncInfo MagicMetadataSync { get => Directories.MagicMetadataSync; set => Directories.MagicMetadataSync = value; }
    public WaterSaveSlotSummaryInfo SaveSlotSummary { get => Saves.SaveSlotSummary; set => Saves.SaveSlotSummary = value; }
    public WaterRuntimeStatusInfo RuntimeStatus { get => Hardware.RuntimeStatus; set => Hardware.RuntimeStatus = value; }
    public Dictionary<int, bool> WaterLinkSaveDataByEntrySlot { get => Saves.WaterLinkSaveDataByEntrySlot; set => Saves.WaterLinkSaveDataByEntrySlot = value; }
    public Dictionary<int, string> WaterLinkSaveStatusTextByEntrySlot { get => Saves.WaterLinkSaveStatusTextByEntrySlot; set => Saves.WaterLinkSaveStatusTextByEntrySlot = value; }
    public Dictionary<int, bool> LegacySaveDataByEntrySlot { get => Saves.LegacySaveDataByEntrySlot; set => Saves.LegacySaveDataByEntrySlot = value; }
    public Dictionary<int, string> LegacySaveStatusTextByEntrySlot { get => Saves.LegacySaveStatusTextByEntrySlot; set => Saves.LegacySaveStatusTextByEntrySlot = value; }
    public Dictionary<int, bool> BatterylessSaveDataByEntrySlot { get => Saves.BatterylessSaveDataByEntrySlot; set => Saves.BatterylessSaveDataByEntrySlot = value; }
    public Dictionary<int, int> BatterylessSaveSizeByEntrySlot { get => Saves.BatterylessSaveSizeByEntrySlot; set => Saves.BatterylessSaveSizeByEntrySlot = value; }
    public Dictionary<int, string> BatterylessSaveStatusTextByEntrySlot { get => Saves.BatterylessSaveStatusTextByEntrySlot; set => Saves.BatterylessSaveStatusTextByEntrySlot = value; }
    public byte[] MenuBackgroundBitmapData { get; set; } = [];
    public byte[] MenuBackgroundPaletteData { get; set; } = [];
    public bool IsUniversalGbaMenuDetected { get; set; }
    public bool IsSimplifiedNsGbaMenuDetected { get; set; }
    public GbaMenuFirstScreenPreviewInfo GbaMenuFirstScreenPreview { get; set; } = new();
    public List<WaterCartEntry> Entries { get; set; } = [];
}
