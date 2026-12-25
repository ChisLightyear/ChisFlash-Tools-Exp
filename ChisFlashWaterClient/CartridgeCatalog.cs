using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChisFlashWaterClient;

public enum CartridgePlatform
{
    GBA,
    GB_GBC,
    MIX,
}

public enum CartridgeTopology
{
    SingleNor,
    FragmentManaged,
    WaterLinkSingleNor,
    WaterLinkMultiNor,
}

public enum CartridgeBattery
{
    Unknown,
    Present,
    Absent,
    NotApplicable,
}

public enum CartridgeWriteStrategy
{
    SingleAtZero,
    ReadOnlyMaskRom,
    MulticartMenu,
    FixedSlots5,
    FixedSlots16,
    LegacyBucket4M,
    Chm1Fragment,
    WlmiV2,
    ChdrV2,
    MixV2,
    CustomDevice,
}

public enum CartridgeVerifyPolicy
{
    None,
    BankReadback,
}

public enum CartridgeSaveInterface
{
    Unknown,
    None,
    Sram,
    Fram,
    Flash,
    Eeprom,
}

public enum CartridgeSaveBackend
{
    Unknown,
    DirectChip,
    SpiFlash,
    NorTail,
}

public enum CartridgeSaveIoStrategy
{
    Unknown,
    DirectChipRam,
    DirectChipFram,
    DirectChipFlash,
    GbaEeprom,
    GbaDacs8M,
    MenuSaveSlot,
    BatterylessRomTail,
    WaterLinkLogicalSlot,
    ChdrFixedSramSlot,
    BeggarMaxRamSlot,
    GbcPhysicalRam,
    GbcMbc2Ram,
    GbcMbc6Flash,
    GbcMbc7Eeprom,
    GbcTama5Eeprom,
}

public enum CartridgeConfigStrategy
{
    None,
    HapticBankV2,
    VirtualClock,
}

public enum CartridgeRumbleKind
{
    Unknown,
    None,
    Standard,
    Linear,
}

public enum CartridgeGyroKind
{
    Unknown,
    None,
    Present,
}

internal readonly record struct CartridgeGpioCapabilities(
    GbaClockKind Clock = GbaClockKind.Unknown,
    CartridgeGyroKind Gyro = CartridgeGyroKind.Unknown,
    CartridgeRumbleKind Rumble = CartridgeRumbleKind.Unknown);

public enum CartridgePowerMode
{
    Unknown,
    OnDemand,
    DelayedPowerOff,
}

internal readonly record struct CartridgePowerPolicy(
    double? VoltageVolts = null,
    CartridgePowerMode Mode = CartridgePowerMode.Unknown,
    int? BootSettleMs = null,
    int? SaveCommitHoldMs = null);

internal sealed record CartridgeHapticBank(
    string Format,
    int SlotCount,
    string Protocol,
    bool SupportsStandaloneWrite);

internal enum GbaSaveMedium
{
    Unknown,
    Sram,
    Fram,
    Flash,
    VirtualFram,
    VirtualFlash,
}

internal enum GbaClockKind
{
    Unknown,
    None,
    RealTime,
    Virtual,
}

/// <summary>
/// 卡带产品目录（数据来自嵌入资源 data/cartridge/cartridge-catalog.json）。
/// 按 SQL 表语义管理：id 为主键，allowedNorIds 外键校验引用 NorChipCatalog。
/// </summary>
internal static class CartridgeCatalog
{
    private const string CatalogResourcePrefix = "ChisFlashWaterClient.cartridge.";
    private const int SupportedSchemaVersion = 11;

    internal sealed record Entry(
        string Id,
        string? LegacyMode,
        CartridgePlatform Platform,
        string Family,
        string Revision,
        string DisplayName,
        CartridgeTopology Topology,
        int NorCount,
        int? NominalCapacityMiB,
        CartridgePowerPolicy Power,
        IReadOnlyList<string> AllowedNorIds,
        CartridgeSaveInterface SaveInterface,
        bool? SaveIsVirtual,
        CartridgeSaveBackend SaveBackend,
        CartridgeBattery Battery,
        CartridgeGpioCapabilities Gpio,
        string? SaveSizeRule,
        CartridgeWriteStrategy WriteStrategy,
        int? MaxGames,
        int? MaxSingleRomMiB,
        bool? DefaultSramPatch,
        bool? DefaultWaitcntPatch,
        bool IsBatterylessMulticart,
        bool UsesMulticartSaveBattery,
        CartridgeVerifyPolicy VerifyPolicy,
        IReadOnlyList<string> CompatibleWorkflows,
        bool HasHardwareId,
        IReadOnlyList<string> DetectionMarkers,
        string? Notes,
        string? DisplayTextSection = null,
        string? DisplayTextKey = null,
        string? DisplayFallbackEn = null,
        string? DisplayFallbackZh = null,
        bool BackupSramBeforeScan = false,
        bool BankSwitchLockRisk = false,
        CartridgeSaveIoStrategy SaveIoStrategy = CartridgeSaveIoStrategy.Unknown,
        CartridgeConfigStrategy ConfigStrategy = CartridgeConfigStrategy.None,
        CartridgeHapticBank? HapticBank = null)
    {
        internal double? SupplyVoltageVolts => Power.VoltageVolts;
        internal GbaClockKind Clock => Gpio.Clock;
        internal CartridgeGyroKind Gyro => Gpio.Gyro;
        internal CartridgeRumbleKind Rumble => Gpio.Rumble;

        internal bool IsChm1 =>
            WriteStrategy == CartridgeWriteStrategy.Chm1Fragment;

        internal bool IsWaterLink =>
            Family == "WaterLink" &&
            WriteStrategy == CartridgeWriteStrategy.WlmiV2;

        internal bool IsBeggarMaxFree =>
            Platform == CartridgePlatform.GB_GBC &&
            WriteStrategy == CartridgeWriteStrategy.MulticartMenu;

        internal bool IsGbcSingleImage =>
            Platform == CartridgePlatform.GB_GBC &&
            WriteStrategy == CartridgeWriteStrategy.SingleAtZero;

        // 兼容老版 GbaCartridgeProfiles 枚举：由接口类型与是否虚拟自动派生，避免两份数据分叉。
        internal GbaSaveMedium SaveMedium => (SaveInterface, SaveIsVirtual) switch
        {
            (CartridgeSaveInterface.Fram, true) => GbaSaveMedium.VirtualFram,
            (CartridgeSaveInterface.Fram, _) => GbaSaveMedium.Fram,
            (CartridgeSaveInterface.Flash, true) => GbaSaveMedium.VirtualFlash,
            (CartridgeSaveInterface.Flash, _) => GbaSaveMedium.Flash,
            (CartridgeSaveInterface.Sram, _) => GbaSaveMedium.Sram,
            _ => GbaSaveMedium.Unknown,
        };
    }

    private sealed class CatalogDocument
    {
        public int SchemaVersion { get; set; }
        public string? CatalogVersion { get; set; }
        public List<EntryDto> Entries { get; set; } = [];
    }

    private sealed class GpioDto
    {
        public GbaClockKind Clock { get; set; } = GbaClockKind.Unknown;
        public CartridgeGyroKind Gyro { get; set; } = CartridgeGyroKind.Unknown;
        public CartridgeRumbleKind Rumble { get; set; } = CartridgeRumbleKind.Unknown;
    }

    private sealed class HapticBankDto
    {
        public string Format { get; set; } = "";
        public int SlotCount { get; set; }
        public string Protocol { get; set; } = "";
        public bool SupportsStandaloneWrite { get; set; }
    }

    private sealed class PowerDto
    {
        public double? VoltageVolts { get; set; }
        public CartridgePowerMode Mode { get; set; } = CartridgePowerMode.Unknown;
        public int? BootSettleMs { get; set; }
        public int? SaveCommitHoldMs { get; set; }
    }

    private sealed class EntryDto
    {
        public string Id { get; set; } = "";
        public string? LegacyMode { get; set; }
        public CartridgePlatform Platform { get; set; }
        public string Family { get; set; } = "";
        public string Revision { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public CartridgeTopology Topology { get; set; }
        public int NorCount { get; set; } = 1;
        public int? NominalCapacityMiB { get; set; }
        public PowerDto? Power { get; set; }
        public List<string>? AllowedNorIds { get; set; }
        public CartridgeSaveInterface SaveInterface { get; set; } = CartridgeSaveInterface.Unknown;
        public bool? SaveIsVirtual { get; set; }
        public CartridgeSaveBackend SaveBackend { get; set; } = CartridgeSaveBackend.Unknown;
        public CartridgeBattery Battery { get; set; } = CartridgeBattery.Unknown;
        public GpioDto? Gpio { get; set; }
        public string? SaveSizeRule { get; set; }
        public CartridgeWriteStrategy WriteStrategy { get; set; }
        public int? MaxGames { get; set; }
        public int? MaxSingleRomMiB { get; set; }
        public bool? DefaultSramPatch { get; set; }
        public bool? DefaultWaitcntPatch { get; set; }
        public bool IsBatterylessMulticart { get; set; }
        public bool UsesMulticartSaveBattery { get; set; }
        public CartridgeVerifyPolicy VerifyPolicy { get; set; } = CartridgeVerifyPolicy.None;
        public List<string>? CompatibleWorkflows { get; set; }
        public bool HasHardwareId { get; set; }
        public List<string>? DetectionMarkers { get; set; }
        public string? Notes { get; set; }
        public string? DisplayTextSection { get; set; }
        public string? DisplayTextKey { get; set; }
        public string? DisplayFallbackEn { get; set; }
        public string? DisplayFallbackZh { get; set; }
        public bool BackupSramBeforeScan { get; set; }
        public bool BankSwitchLockRisk { get; set; }
        public CartridgeSaveIoStrategy SaveIoStrategy { get; set; } = CartridgeSaveIoStrategy.Unknown;
        public CartridgeConfigStrategy ConfigStrategy { get; set; } = CartridgeConfigStrategy.None;
        public HapticBankDto? HapticBank { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Entry[] Entries;
    private static readonly IReadOnlyList<string> LoadWarnings;
    private static readonly Dictionary<string, Entry> ById;
    private static readonly Dictionary<string, Entry> ByLegacyMode;

    static CartridgeCatalog()
    {
        Entries = LoadEmbeddedCatalog(out var warnings);
        LoadWarnings = warnings;
        ById = Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        ByLegacyMode = Entries
            .Where(e => !string.IsNullOrWhiteSpace(e.LegacyMode))
            .ToDictionary(e => e.LegacyMode!, StringComparer.Ordinal);
    }

    private static Entry[] LoadEmbeddedCatalog(out IReadOnlyList<string> warnings)
    {
        var assembly = typeof(CartridgeCatalog).Assembly;
        var resourceNames = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(CatalogResourcePrefix, StringComparison.Ordinal) &&
                           name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (resourceNames.Length == 0)
            throw new InvalidOperationException($"缺少嵌入卡带目录资源：{CatalogResourcePrefix}*.json");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var legacyModes = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<Entry>();

        foreach (string resourceName in resourceNames)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"无法读取嵌入卡带目录资源：{resourceName}");
            var doc = JsonSerializer.Deserialize<CatalogDocument>(stream, JsonOptions)
                ?? throw new InvalidOperationException($"卡带目录 JSON 反序列化结果为空：{resourceName}");
            if (doc.SchemaVersion != SupportedSchemaVersion)
                throw new InvalidOperationException($"不支持的卡带目录 schemaVersion：{doc.SchemaVersion}（{resourceName}）");

            for (int i = 0; i < doc.Entries.Count; i++)
            {
                var dto = doc.Entries[i];
                if (string.IsNullOrWhiteSpace(dto.Id) || !ids.Add(dto.Id))
                    throw new InvalidOperationException($"卡带目录 id 为空或重复：{dto.Id}（{resourceName}）");
                string? legacyMode = string.IsNullOrWhiteSpace(dto.LegacyMode) ? null : dto.LegacyMode.Trim();
                if (legacyMode is not null && !legacyModes.Add(legacyMode))
                    throw new InvalidOperationException($"卡带目录 legacyMode 重复：{legacyMode}（条目 {dto.Id}，{resourceName}）");
                if (string.IsNullOrWhiteSpace(dto.DisplayName))
                    throw new InvalidOperationException($"卡带目录 displayName 为空：{dto.Id}（{resourceName}）");
                if (dto.NorCount < 1)
                    throw new InvalidOperationException($"卡带目录 norCount 非法：{dto.Id} = {dto.NorCount}（{resourceName}）");
                if (dto.NominalCapacityMiB is <= 0)
                    throw new InvalidOperationException($"卡带目录 nominalCapacityMiB 非法：{dto.Id} = {dto.NominalCapacityMiB}（{resourceName}）");
                var powerDto = dto.Power ?? new PowerDto();
                if (powerDto.VoltageVolts is <= 0 or > 12)
                    throw new InvalidOperationException($"卡带目录 power.voltageVolts 非法：{dto.Id} = {powerDto.VoltageVolts}（{resourceName}）");
                if (powerDto.BootSettleMs is < 0)
                    throw new InvalidOperationException($"卡带目录 power.bootSettleMs 非法：{dto.Id} = {powerDto.BootSettleMs}（{resourceName}）");
                if (powerDto.SaveCommitHoldMs is < 0)
                    throw new InvalidOperationException($"卡带目录 power.saveCommitHoldMs 非法：{dto.Id} = {powerDto.SaveCommitHoldMs}（{resourceName}）");
                var powerPolicy = new CartridgePowerPolicy(powerDto.VoltageVolts, powerDto.Mode, powerDto.BootSettleMs, powerDto.SaveCommitHoldMs);
                if (dto.MaxGames is <= 0)
                    throw new InvalidOperationException($"卡带目录 maxGames 非法：{dto.Id} = {dto.MaxGames}（{resourceName}）");
                if (dto.MaxSingleRomMiB is <= 0)
                    throw new InvalidOperationException($"卡带目录 maxSingleRomMiB 非法：{dto.Id} = {dto.MaxSingleRomMiB}（{resourceName}）");

                var norIds = dto.AllowedNorIds ?? [];
                foreach (string norId in norIds)
                {
                    if (!NorChipCatalog.ContainsId(norId))
                        throw new InvalidOperationException($"卡带目录 {dto.Id} 的 allowedNorIds 引用了不存在的 norId：{norId}（{resourceName}）");
                }

                var markers = dto.DetectionMarkers ?? [];
                foreach (string marker in markers)
                {
                    if (string.IsNullOrWhiteSpace(marker))
                        throw new InvalidOperationException($"卡带目录 {dto.Id} 的 detectionMarkers 存在空标记（{resourceName}）。");
                }

                CartridgeHapticBank? hapticBank = null;
                if (dto.HapticBank is { } hb)
                {
                    if (string.IsNullOrWhiteSpace(hb.Format))
                        throw new InvalidOperationException($"卡带目录 {dto.Id} 的 hapticBank.format 不能为空（{resourceName}）。");
                    if (hb.SlotCount <= 0)
                        throw new InvalidOperationException($"卡带目录 {dto.Id} 的 hapticBank.slotCount 非法：{hb.SlotCount}（{resourceName}）。");
                    if (string.IsNullOrWhiteSpace(hb.Protocol))
                        throw new InvalidOperationException($"卡带目录 {dto.Id} 的 hapticBank.protocol 不能为空（{resourceName}）。");
                    hapticBank = new CartridgeHapticBank(hb.Format, hb.SlotCount, hb.Protocol, hb.SupportsStandaloneWrite);
                }

                var entry = new Entry(
                    Id: dto.Id,
                    LegacyMode: legacyMode,
                    Platform: dto.Platform,
                    Family: dto.Family,
                    Revision: dto.Revision,
                    DisplayName: dto.DisplayName,
                    Topology: dto.Topology,
                    NorCount: dto.NorCount,
                    NominalCapacityMiB: dto.NominalCapacityMiB,
                    Power: powerPolicy,
                    AllowedNorIds: norIds.ToArray(),
                    SaveInterface: dto.SaveInterface,
                    SaveIsVirtual: dto.SaveIsVirtual,
                    SaveBackend: dto.SaveBackend,
                    Battery: dto.Battery,
                    Gpio: dto.Gpio is null
                        ? new CartridgeGpioCapabilities()
                        : new CartridgeGpioCapabilities(dto.Gpio.Clock, dto.Gpio.Gyro, dto.Gpio.Rumble),
                    SaveSizeRule: dto.SaveSizeRule,
                    WriteStrategy: dto.WriteStrategy,
                    MaxGames: dto.MaxGames,
                    MaxSingleRomMiB: dto.MaxSingleRomMiB,
                    DefaultSramPatch: dto.DefaultSramPatch,
                    DefaultWaitcntPatch: dto.DefaultWaitcntPatch,
                    IsBatterylessMulticart: dto.IsBatterylessMulticart,
                    UsesMulticartSaveBattery: dto.UsesMulticartSaveBattery,
                    VerifyPolicy: dto.VerifyPolicy,
                    CompatibleWorkflows: (dto.CompatibleWorkflows ?? []).ToArray(),
                    HasHardwareId: dto.HasHardwareId,
                    DetectionMarkers: markers.ToArray(),
                    Notes: dto.Notes,
                    DisplayTextSection: dto.DisplayTextSection,
                    DisplayTextKey: dto.DisplayTextKey,
                    DisplayFallbackEn: dto.DisplayFallbackEn,
                    DisplayFallbackZh: dto.DisplayFallbackZh,
                    BackupSramBeforeScan: dto.BackupSramBeforeScan,
                    BankSwitchLockRisk: dto.BankSwitchLockRisk,
                    SaveIoStrategy: dto.SaveIoStrategy,
                    ConfigStrategy: dto.ConfigStrategy,
                    HapticBank: hapticBank);
                list.Add(entry);
            }
        }

        if (list.Count == 0)
            throw new InvalidOperationException("卡带目录条目不能为空。");

        var collectedWarnings = new List<string>();
        foreach (var entry in list)
            collectedWarnings.AddRange(CheckEntryWarnings(entry));
        warnings = collectedWarnings.ToArray();
        return list.ToArray();
    }

    /// <summary>检查卡带组合的常见注意事项，仅作为引导警告返回，不阻拦自定义或实验配置。</summary>
    internal static IReadOnlyList<string> CheckEntryWarnings(Entry entry)
    {
        var warnings = new List<string>();
        string ctx = entry.Id;
        if (entry.WriteStrategy == CartridgeWriteStrategy.SingleAtZero && entry.MaxGames is not 1)
            warnings.Add($"{ctx}: SingleAtZero 通常搭配 maxGames=1（当前 {entry.MaxGames}）。");
        if (entry.WriteStrategy == CartridgeWriteStrategy.FixedSlots5 && entry.MaxGames is not 5)
            warnings.Add($"{ctx}: FixedSlots5 通常搭配 maxGames=5（当前 {entry.MaxGames}）。");
        if (entry.WriteStrategy == CartridgeWriteStrategy.FixedSlots16 && entry.MaxGames is not 16)
            warnings.Add($"{ctx}: FixedSlots16 通常搭配 maxGames=16（当前 {entry.MaxGames}）。");

        if (entry.WriteStrategy is CartridgeWriteStrategy.LegacyBucket4M or CartridgeWriteStrategy.Chm1Fragment &&
            (!entry.BankSwitchLockRisk || !entry.BackupSramBeforeScan))
            warnings.Add($"{ctx}: 1.0G / CHM1 分桶卡带建议开启 bankSwitchLockRisk 与 backupSramBeforeScan。");

        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.DirectChipFlash && entry.SaveInterface != CartridgeSaveInterface.Flash)
            warnings.Add($"{ctx}: DirectChipFlash 通常搭配 saveInterface=Flash（当前 {entry.SaveInterface}）。");
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.DirectChipFram && entry.SaveInterface != CartridgeSaveInterface.Fram)
            warnings.Add($"{ctx}: DirectChipFram 通常搭配 saveInterface=Fram（当前 {entry.SaveInterface}）。");
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.DirectChipRam && entry.SaveInterface != CartridgeSaveInterface.Sram)
            warnings.Add($"{ctx}: DirectChipRam 通常搭配 saveInterface=Sram（当前 {entry.SaveInterface}）。");
        if (entry.SaveIoStrategy is CartridgeSaveIoStrategy.GbaEeprom or CartridgeSaveIoStrategy.GbcMbc7Eeprom or CartridgeSaveIoStrategy.GbcTama5Eeprom &&
            entry.SaveInterface != CartridgeSaveInterface.Eeprom)
            warnings.Add($"{ctx}: EEPROM 存档策略通常搭配 saveInterface=Eeprom（当前 {entry.SaveInterface}）。");
        if (entry.SaveIoStrategy is CartridgeSaveIoStrategy.DirectChipRam or CartridgeSaveIoStrategy.DirectChipFram or CartridgeSaveIoStrategy.DirectChipFlash &&
            entry.Platform != CartridgePlatform.GBA)
            warnings.Add($"{ctx}: DirectChip* 存档策略通常用于 GBA 平台（当前 {entry.Platform}）。");
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.GbcPhysicalRam && entry.Platform != CartridgePlatform.GB_GBC)
            warnings.Add($"{ctx}: GbcPhysicalRam 通常用于 GB_GBC 平台（当前 {entry.Platform}）。");
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.BatterylessRomTail &&
            (entry.SaveBackend != CartridgeSaveBackend.NorTail || entry.Battery != CartridgeBattery.Absent || entry.SaveIsVirtual != false))
            warnings.Add($"{ctx}: BatterylessRomTail 通常搭配 saveBackend=NorTail、battery=Absent、saveIsVirtual=false。");
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.WaterLinkLogicalSlot && entry.WriteStrategy != CartridgeWriteStrategy.WlmiV2)
            warnings.Add($"{ctx}: WaterLinkLogicalSlot 通常搭配 WlmiV2 写入策略。");

        if (entry.ConfigStrategy == CartridgeConfigStrategy.HapticBankV2 && entry.HapticBank is null)
            warnings.Add($"{ctx}: HapticBankV2 需要 hapticBank 明细才能实例化配置策略。");
        if (entry.ConfigStrategy != CartridgeConfigStrategy.HapticBankV2 && entry.HapticBank is not null)
            warnings.Add($"{ctx}: 非 HapticBankV2 卡带附带了未使用的 hapticBank 明细。");

        if (entry.Power.Mode == CartridgePowerMode.DelayedPowerOff &&
            (entry.Power.BootSettleMs is null or < 0 || entry.Power.SaveCommitHoldMs is null or <= 0))
            warnings.Add($"{ctx}: DelayedPowerOff 建议声明 bootSettleMs>=0 与 saveCommitHoldMs>0。");
        return warnings;
    }

    internal static IReadOnlyList<string> Warnings => LoadWarnings;

    internal static IReadOnlyList<Entry> All => Entries;

    internal static Entry? FindById(string? id) =>
        id is not null && ById.TryGetValue(id, out var entry) ? entry : null;

    internal static Entry? FindByLegacyMode(string? legacyMode) =>
        legacyMode is not null && ByLegacyMode.TryGetValue(legacyMode, out var entry) ? entry : null;
}
