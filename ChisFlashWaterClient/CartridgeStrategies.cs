using System.Text.Json;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>NOR（游戏本体）写入策略积木接口。</summary>
internal interface ICartridgeNorStrategy
{
    CartridgeWriteStrategy Strategy { get; }
    bool IsReadOnly { get; }
    bool IsSingleGame { get; }
    bool SupportsMenu { get; }
    int? FixedSlotCount { get; }
    bool UsesFragmentMapping { get; }
    bool UsesWaterLinkLayout { get; }
    bool IsMix { get; }
    bool RequiresSramBackupBeforeScan { get; }
    bool HasBankSwitchLockRisk { get; }
    CartridgeVerifyPolicy VerifyPolicy { get; }
    bool? DefaultWaitcntPatch { get; }
    (bool IsValid, string? Error) ValidateRomCount(int romCount);
}

/// <summary>存档（游戏进度）导入导出策略积木接口。</summary>
internal interface ICartridgeSaveIoStrategy
{
    CartridgeSaveIoStrategy Strategy { get; }
    CartridgeSaveInterface SaveInterface { get; }
    bool? SaveIsVirtual { get; }
    CartridgeSaveBackend SaveBackend { get; }
    bool UsesRomTail { get; }
    bool UsesLogicalSlot { get; }
    bool SupportsStandaloneTransfer { get; }
    bool SupportsClear { get; }
    bool SupportsRtcFooter { get; }
    bool RequiresChipEraseBeforeWrite { get; }
    bool UsesFlashSaveProtocol { get; }
    bool UsesFramSaveProtocol { get; }
    bool UsesEepromProtocol { get; }
    bool UsesMbc2Protocol { get; }
    int? DefaultSaveLengthBytes { get; }
    int? MaximumSaveLengthBytes { get; }
    string? ChipStorageLabel { get; }
    (bool IsValid, string? Error) ValidateImportLength(int rawByteLength, bool nativeGbLink = false);
}

/// <summary>配置（卡带自身设置）读写策略积木接口。</summary>
internal interface ICartridgeConfigStrategy
{
    CartridgeConfigStrategy Strategy { get; }
    bool IsAvailable { get; }
    string ConfigKind { get; }
    string? Format { get; }
    string? Protocol { get; }
    bool SupportsStandaloneWrite { get; }
    string? NotReadyReason { get; }
}

/// <summary>一张卡带装配完成后的完整能力积木包（NOR + 存档 + 配置 + 供电 + GPIO）。</summary>
internal sealed record CartridgeModuleBundle(
    CartridgeCatalog.Entry Entry,
    ICartridgeNorStrategy Nor,
    ICartridgeSaveIoStrategy SaveIo,
    ICartridgeConfigStrategy Config)
{
    internal BurnPolicy Burn => BurnPolicyCatalog.Current.ForCard(Entry);
    internal CartridgePowerPolicy Power => Entry.Power;
    internal CartridgeGpioCapabilities Gpio => Entry.Gpio;
}

/// <summary>震感库校验结果（只读解析，不发起设备通信）。</summary>
internal sealed record HapticBankValidationResult(
    bool IsValid,
    string? Error,
    string? Schema = null,
    string? Sha256 = null,
    int SlotCount = 0,
    int CrcCount = 0);

internal sealed class DefaultNorStrategy(CartridgeCatalog.Entry entry) : ICartridgeNorStrategy
{
    public CartridgeWriteStrategy Strategy => entry.WriteStrategy;
    public bool IsReadOnly => entry.WriteStrategy == CartridgeWriteStrategy.ReadOnlyMaskRom;
    public bool IsSingleGame => entry.WriteStrategy is CartridgeWriteStrategy.SingleAtZero or CartridgeWriteStrategy.ReadOnlyMaskRom;
    public bool SupportsMenu => entry.WriteStrategy is CartridgeWriteStrategy.LegacyBucket4M
        or CartridgeWriteStrategy.Chm1Fragment
        or CartridgeWriteStrategy.WlmiV2
        or CartridgeWriteStrategy.ChdrV2
        or CartridgeWriteStrategy.SuperChisNor
        or CartridgeWriteStrategy.MulticartMenu;
    public int? FixedSlotCount => entry.WriteStrategy switch
    {
        CartridgeWriteStrategy.FixedSlots5 => 5,
        CartridgeWriteStrategy.FixedSlots16 => 16,
        _ => null,
    };
    public bool UsesFragmentMapping => entry.WriteStrategy is CartridgeWriteStrategy.Chm1Fragment or CartridgeWriteStrategy.ChdrV2 or CartridgeWriteStrategy.SuperChisNor;
    public bool UsesWaterLinkLayout => entry.WriteStrategy is CartridgeWriteStrategy.WlmiV2 or CartridgeWriteStrategy.ChdrV2;
    public bool IsMix => entry.WriteStrategy == CartridgeWriteStrategy.MixV2;
    public bool RequiresSramBackupBeforeScan => entry.BackupSramBeforeScan;
    public bool HasBankSwitchLockRisk => entry.BankSwitchLockRisk;
    public CartridgeVerifyPolicy VerifyPolicy => entry.VerifyPolicy;
    public bool? DefaultWaitcntPatch => entry.DefaultWaitcntPatch;

    public (bool IsValid, string? Error) ValidateRomCount(int romCount)
    {
        string name = LocalizedDisplayName(entry);
        if (IsReadOnly)
            return (false, ClientText.Tf("client", "strat_rom_readonly", "{0} is a read-only official cartridge (ROM export and save transfer only).", name));
        if (romCount <= 0)
            return (false, ClientText.T("client", "strat_rom_min", "At least 1 ROM is required."));
        if (IsSingleGame && romCount != 1)
            return (false, ClientText.Tf("client", "strat_rom_single", "{0} supports a single game only (got {1}).", name, romCount));
        if (FixedSlotCount is { } slots && romCount > slots)
            return (false, ClientText.Tf("client", "strat_rom_slots", "{0} supports at most {1} fixed slots (got {2}).", name, slots, romCount));
        if (entry.MaxGames is { } max && romCount > max)
            return (false, ClientText.Tf("client", "strat_rom_max", "{0} supports at most {1} games (got {2}).", name, max, romCount));
        return (true, null);
    }

    internal static string LocalizedDisplayName(CartridgeCatalog.Entry entry)
    {
        string fallback = entry.DisplayFallbackEn ?? entry.DisplayName;
        if (!string.IsNullOrWhiteSpace(entry.DisplayTextSection) && !string.IsNullOrWhiteSpace(entry.DisplayTextKey))
            return ClientText.T(entry.DisplayTextSection, entry.DisplayTextKey, fallback);
        return ClientText.CurrentLanguage.Code == "zh_CN"
            ? (entry.DisplayFallbackZh ?? entry.DisplayName)
            : fallback;
    }
}

internal sealed class DefaultSaveIoStrategy(CartridgeCatalog.Entry entry) : ICartridgeSaveIoStrategy
{
    public CartridgeSaveIoStrategy Strategy => entry.SaveIoStrategy;
    public CartridgeSaveInterface SaveInterface => entry.SaveInterface;
    public bool? SaveIsVirtual => entry.SaveIsVirtual;
    public CartridgeSaveBackend SaveBackend => entry.SaveBackend;
    public bool UsesRomTail => entry.SaveIoStrategy == CartridgeSaveIoStrategy.BatterylessRomTail;
    public bool UsesLogicalSlot => entry.SaveIoStrategy is CartridgeSaveIoStrategy.WaterLinkLogicalSlot or CartridgeSaveIoStrategy.ChdrFixedSramSlot;
    public bool SupportsStandaloneTransfer => entry.SaveIoStrategy != CartridgeSaveIoStrategy.Unknown;
    public bool SupportsClear => entry.SaveIoStrategy is CartridgeSaveIoStrategy.MenuSaveSlot
        or CartridgeSaveIoStrategy.BatterylessRomTail
        or CartridgeSaveIoStrategy.WaterLinkLogicalSlot
        or CartridgeSaveIoStrategy.ChdrFixedSramSlot
        or CartridgeSaveIoStrategy.SuperChisFramDualBank
        or CartridgeSaveIoStrategy.BeggarMaxRamSlot;
    public bool SupportsRtcFooter =>
        entry.Clock is GbaClockKind.RealTime or GbaClockKind.Virtual &&
        entry.SaveIoStrategy is CartridgeSaveIoStrategy.DirectChipRam
            or CartridgeSaveIoStrategy.DirectChipFram
            or CartridgeSaveIoStrategy.DirectChipFlash
            or CartridgeSaveIoStrategy.GbaEeprom
            or CartridgeSaveIoStrategy.GbcPhysicalRam
            or CartridgeSaveIoStrategy.GbcMbc2Ram
            or CartridgeSaveIoStrategy.GbcTama5Eeprom;
    public bool RequiresChipEraseBeforeWrite => entry.SaveIoStrategy == CartridgeSaveIoStrategy.DirectChipFlash;
    public bool UsesFlashSaveProtocol => entry.SaveIoStrategy == CartridgeSaveIoStrategy.DirectChipFlash;
    public bool UsesFramSaveProtocol => entry.SaveIoStrategy == CartridgeSaveIoStrategy.DirectChipFram;
    public bool UsesEepromProtocol => entry.SaveIoStrategy == CartridgeSaveIoStrategy.GbaEeprom;
    public bool UsesMbc2Protocol => entry.SaveIoStrategy == CartridgeSaveIoStrategy.GbcMbc2Ram;
    public int? DefaultSaveLengthBytes => entry.SaveIoStrategy switch
    {
        CartridgeSaveIoStrategy.DirectChipFlash => 0x20000,
        CartridgeSaveIoStrategy.DirectChipFram or CartridgeSaveIoStrategy.DirectChipRam =>
            entry.SaveIsVirtual == true ? 0x20000 : 0x8000,
        CartridgeSaveIoStrategy.GbaEeprom => 0x2000,
        CartridgeSaveIoStrategy.GbaDacs8M => 0x100000,
        CartridgeSaveIoStrategy.GbcMbc2Ram => 0x200,
        CartridgeSaveIoStrategy.GbcMbc6Flash => 0x108000,
        CartridgeSaveIoStrategy.GbcMbc7Eeprom => 0x100,
        CartridgeSaveIoStrategy.GbcTama5Eeprom => 0x20,
        CartridgeSaveIoStrategy.ChdrFixedSramSlot
            or CartridgeSaveIoStrategy.SuperChisFramDualBank => 0x20000,
        _ => null,
    };
    public int? MaximumSaveLengthBytes => entry.SaveIoStrategy switch
    {
        CartridgeSaveIoStrategy.DirectChipFlash
            or CartridgeSaveIoStrategy.DirectChipFram
            or CartridgeSaveIoStrategy.DirectChipRam
            or CartridgeSaveIoStrategy.ChdrFixedSramSlot
            or CartridgeSaveIoStrategy.SuperChisFramDualBank => 0x20000,
        CartridgeSaveIoStrategy.GbaEeprom => 0x2000,
        CartridgeSaveIoStrategy.GbaDacs8M => 0x100000,
        CartridgeSaveIoStrategy.GbcMbc2Ram => 0x200,
        CartridgeSaveIoStrategy.GbcMbc6Flash => 0x108000,
        CartridgeSaveIoStrategy.GbcMbc7Eeprom => 0x200,
        CartridgeSaveIoStrategy.GbcTama5Eeprom => 0x20,
        _ => null,
    };
    public string? ChipStorageLabel => entry.SaveIoStrategy switch
    {
        CartridgeSaveIoStrategy.DirectChipFlash => "FLASH",
        CartridgeSaveIoStrategy.DirectChipFram => "FRAM",
        CartridgeSaveIoStrategy.SuperChisFramDualBank => "FRAM (128 KiB)",
        CartridgeSaveIoStrategy.DirectChipRam => "SRAM",
        CartridgeSaveIoStrategy.GbaEeprom => "EEPROM",
        CartridgeSaveIoStrategy.GbaDacs8M => "8M DACS",
        CartridgeSaveIoStrategy.GbcMbc2Ram => "MBC2",
        CartridgeSaveIoStrategy.GbcMbc6Flash => "MBC6",
        CartridgeSaveIoStrategy.GbcMbc7Eeprom => "MBC7 EEPROM",
        CartridgeSaveIoStrategy.GbcTama5Eeprom => "TAMA5 EEPROM",
        _ => null,
    };

    public (bool IsValid, string? Error) ValidateImportLength(int rawByteLength, bool nativeGbLink = false)
    {
        if (rawByteLength <= 0)
            return (false, ClientText.T("client", "strat_save_empty", "Save file is empty."));
        if (!nativeGbLink && UsesFlashSaveProtocol && rawByteLength is not (0x10000 or 0x20000))
            return (false, ClientText.T("client", "strat_save_flash_size", "FLASH saves require a 64 KiB or 128 KiB raw .sav file."));
        if (UsesEepromProtocol && rawByteLength is not (0x200 or 0x2000))
            return (false, ClientText.Tf("client", "official_eeprom_size_err", "GBA EEPROM save must be 512 B (4K) or 8 KiB (64K), got {0} B.", rawByteLength));
        if (UsesMbc2Protocol && rawByteLength < 0x200)
            return (false, ClientText.Tf("client", "official_mbc2_size_err", "GB MBC2 save must be at least 512 B, got {0} B.", rawByteLength));
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.GbcMbc7Eeprom && rawByteLength is not (0x100 or 0x200))
            return (false, ClientText.Tf("client", "official_mbc7_size_err", "GBC MBC7 EEPROM save must be 256 B (2K) or 512 B (4K), got {0} B.", rawByteLength));
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.GbcTama5Eeprom && rawByteLength != 0x20)
            return (false, ClientText.Tf("client", "official_tama5_size_err", "GB TAMA5 EEPROM save must be 32 B, got {0} B.", rawByteLength));
        if (entry.SaveIoStrategy == CartridgeSaveIoStrategy.SuperChisFramDualBank && rawByteLength > 0x20000)
            return (false, ClientText.Tf("client", "superchis_fram_size_err", "SuperChis FRAM save must not exceed 128 KiB (got {0} B).", rawByteLength));
        return (true, null);
    }
}

internal sealed class NoneConfigStrategy : ICartridgeConfigStrategy
{
    public static readonly NoneConfigStrategy Instance = new();
    public CartridgeConfigStrategy Strategy => CartridgeConfigStrategy.None;
    public bool IsAvailable => false;
    public string ConfigKind => "None";
    public string? Format => null;
    public string? Protocol => null;
    public bool SupportsStandaloneWrite => false;
    public string? NotReadyReason => null;
}

/// <summary>1.2L 独立 50 槽震感库配置策略（chisflash-slots-v2，CFD8_MAILBOX）。</summary>
internal sealed class HapticBankV2ConfigStrategy(CartridgeHapticBank bank) : ICartridgeConfigStrategy
{
    public CartridgeConfigStrategy Strategy => CartridgeConfigStrategy.HapticBankV2;
    public bool IsAvailable => true;
    public string ConfigKind => "HapticBank";
    public string? Format => bank.Format;
    public string? Protocol => bank.Protocol;
    public int ExpectedSlotCount => bank.SlotCount;
    public bool SupportsStandaloneWrite => bank.SupportsStandaloneWrite;
    public string? NotReadyReason => ClientText.T("client", "cfg_haptic_hw_notice",
        "Writes only the cartridge SPI haptic slots (ROM and saves stay untouched). Offline CRC-verified; not yet tested on physical hardware.");

    /// <summary>离线解析震感库 JSON（兼容 chisflash-slots-v2/v1 与 programs 数组，不绑定 sha256/crcs 元数据）。</summary>
    public HapticBankValidationResult ValidateJson(string json)
    {
        try
        {
            var parsed = HapticBankCodec.ParseBankJson(json);
            return new(true, null, parsed.Schema ?? bank.Format, parsed.Sha256, parsed.Capacity, parsed.FileCrcs.Count);
        }
        catch (FormatException ex)
        {
            return new(false, ex.Message);
        }
        catch (JsonException ex)
        {
            return new(false, ClientText.Tf("client", "strat_haptic_json_err", "Failed to parse haptic bank JSON: {0}", ex.Message));
        }
    }
}

/// <summary>1.1V 双模式 RTC 配置参数（对齐 virtualflash+dualrtc_v1.1board/config_sav）。</summary>
internal sealed record VirtualRtcConfigOptions(
    int? BatteryMode = 0,
    uint? SpeedRaw = 100,
    int? SkipHours = 2,
    int? SaveDelayMs = 1000,
    DateTime? DateTime = null);

/// <summary>1.1V 虚拟/双模式 RTC 配置策略：复用存档导入通道写入小于 256 字节的文本 .sav 指令。</summary>
internal sealed class VirtualClockConfigStrategy : ICartridgeConfigStrategy
{
    public const int MaxSavBytes = 255;
    public static readonly VirtualClockConfigStrategy Instance = new();
    public CartridgeConfigStrategy Strategy => CartridgeConfigStrategy.VirtualClock;
    public bool IsAvailable => true;
    public string ConfigKind => "DualRtcConfig";
    public string? Format => "chisflash-rtc-sav-v1";
    public string? Protocol => "SAVE_IMPORT_TEXT_CMD";
    public bool SupportsStandaloneWrite => true;
    public string? NotReadyReason => ClientText.T("client", "cfg_rtc_not_ready",
        "Exports a standalone config .sav (apply via Save Import); direct send button is not bound yet.");

    /// <summary>按双模式 RTC 固件格式生成并校验小于 256 字节的 .sav 配置文本。</summary>
    public (bool IsValid, string Text, int ByteCount, string? Error) BuildSavCommand(VirtualRtcConfigOptions options)
    {
        var lines = new List<string>();
        if (options.BatteryMode is { } mode)
        {
            if (mode is not (0 or 1))
                return (false, "", 0, ClientText.T("client", "strat_rtc_mode", "RTC mode must be 0 (virtual) or 1 (real)."));
            lines.Add($"SET_RTC_BATTERY_TO:{mode};");
        }
        if (options.SpeedRaw is { } speed)
        {
            if (speed == uint.MaxValue)
                return (false, "", 0, ClientText.T("client", "strat_rtc_speed", "Virtual speed raw value cannot be 4294967295."));
            lines.Add($"SET_RTC_SPEED_TO:{speed};");
        }
        if (options.SkipHours is { } skip)
        {
            if (skip is < 0 or > 100)
                return (false, "", 0, ClientText.T("client", "strat_rtc_skip", "Boot skip hours must be between 0 and 100."));
            lines.Add($"SET_RTC_SKIP_TO:{skip};");
        }
        if (options.SaveDelayMs is { } delay)
        {
            if (delay is < 100 or > 10000)
                return (false, "", 0, ClientText.T("client", "strat_rtc_delay", "Save delay must be between 100 and 10000 ms."));
            lines.Add($"SET_SAVE_DELAY_TO:{delay};");
        }
        if (options.DateTime is { } dt)
        {
            if (dt.Year is < 2000 or > 2099)
                return (false, "", 0, ClientText.T("client", "strat_rtc_year", "Year must be between 2000 and 2099."));
            lines.Add($"SET_RTC_TO:{dt:yyyy-MM-dd HH:mm:ss};");
        }
        if (lines.Count == 0)
            return (false, "", 0, ClientText.T("client", "strat_rtc_empty", "Enable at least one parameter."));

        string text = string.Join("\n", lines) + "\n";
        int byteCount = System.Text.Encoding.UTF8.GetByteCount(text);
        if (byteCount > MaxSavBytes)
            return (false, text, byteCount, ClientText.Tf("client", "strat_rtc_too_long", "Config exceeds limit ({0} bytes; must be < 256 bytes).", byteCount));
        return (true, text, byteCount, null);
    }
}

/// <summary>按卡带目录条目统一装配 NOR、存档、配置三套策略积木。</summary>
internal static class CartridgeModuleResolver
{
    internal static CartridgeModuleBundle Resolve(CartridgeCatalog.Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ICartridgeNorStrategy nor = new DefaultNorStrategy(entry);
        ICartridgeSaveIoStrategy saveIo = new DefaultSaveIoStrategy(entry);
        ICartridgeConfigStrategy config = entry.ConfigStrategy switch
        {
            CartridgeConfigStrategy.HapticBankV2 => entry.HapticBank is { } bank
                ? new HapticBankV2ConfigStrategy(bank)
                : throw new InvalidOperationException(ClientText.Tf("client", "strat_cfg_haptic_missing",
                    "Cartridge {0} declares HapticBankV2 config strategy but is missing hapticBank metadata.", entry.Id)),
            CartridgeConfigStrategy.VirtualClock => VirtualClockConfigStrategy.Instance,
            CartridgeConfigStrategy.None => NoneConfigStrategy.Instance,
            _ => throw new InvalidOperationException(ClientText.Tf("client", "strat_cfg_unknown",
                "Unknown config strategy: {0} (cartridge {1})", entry.ConfigStrategy, entry.Id)),
        };
        return new CartridgeModuleBundle(entry, nor, saveIo, config);
    }

    internal static CartridgeModuleBundle? ResolveById(string? id) =>
        CartridgeCatalog.FindById(id) is { } entry ? Resolve(entry) : null;

    internal static CartridgeModuleBundle? ResolveByLegacyMode(string? legacyMode) =>
        CartridgeCatalog.FindByLegacyMode(legacyMode) is { } entry ? Resolve(entry) : null;
}
