using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Globalization;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;
using ClientAppConfigService = ChisFlashWaterClient.Services.AppConfigService;
using ClientLanguageService = ChisFlashWaterClient.Services.LanguageService;
using ClientUiLanguage = ChisFlashWaterClient.Services.UiLanguage;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    // 保留现有卡带流程的分类，设备身份和连接由模块管理。
    private enum ProgrammerKind
    {
        Unknown,
        WaterLink,
        BeggarLegacy,
        Dmg02,
    }

    private enum BeggarCartMode
    {
        Gba,
        Gb,
    }

    internal enum BurnProfileMode
    {
        BeggarNoBattery,
        BeggarFram,
        BeggarWithBattery,
        BeggarMaxSram,
        FcMbcx,
        WaterLinkSram,
        WaterLinkMultiNor,
        WaterLinkChdr,
        SuperChis,
        Chm1,
        Chm1NoBattery,
        Mbc5EightMiB,
        GbcUnselected,
        MbcxRtcEightMiB,
        MbcxRtcThirtyTwoMiB,
        GbcSixteenInOne,
        ChisFlash10,
        GbaSingle,
        ChisFlashFram10,
        ChisFlashFlash11,
        ChisFlashFlash11Rtc,
        ChisFlashFram12,
        ChisFlash11VRealClock,
        ChisFlash11VVirtualClock,
        ChisFlash12V,
        ChisFlash12L,
        BeggarMaxLegacyFree,
        Vfhram,
        OfficialGbaSram,
        OfficialGbaEeprom,
        OfficialGbaFlash,
        OfficialGbaFlashRtc,
        OfficialGbaDacs8M,
        OfficialGbaGyroRumble,
        OfficialGbaTilt,
        OfficialGbaSolarRtc,
        OfficialGbaRumbleSram,
        OfficialGbcMbc1,
        OfficialGbcMbc2,
        OfficialGbcMbc3Rtc,
        OfficialGbcMbc5,
        OfficialGbcMbc6,
        OfficialGbcMbc7,
        OfficialGbcMmm01,
        OfficialGbcHuc1,
        OfficialGbcHuc3,
        OfficialGbcTama5,
        OfficialGbcCamera,
    }

    private enum GbcMenuLanguageMode
    {
        Chinese,
        English,
    }

    private enum GbaMenuSelection
    {
        Legacy,
        Universal,
        Simplified,
    }

    private sealed record SerialPortEntry(string PortName, string PnpDeviceId,
        ProgrammerModule? DetectedModule, DateTime? UsbLastArrival, string? SystemName)
    {
        public ProgrammerModule? ManualModule { get; init; }
        public string? FirmwareVersion { get; init; }
        public ProgrammerModule? Module => ManualModule ?? DetectedModule;
        public ProgrammerKind Kind => Module?.Workflow switch
        {
            ProgrammerWorkflow.WaterLink => ProgrammerKind.WaterLink,
            ProgrammerWorkflow.BeggarCompatible => ProgrammerKind.BeggarLegacy,
            ProgrammerWorkflow.Dmg02 => ProgrammerKind.Dmg02,
            _ => ProgrammerKind.Unknown,
        };

        public override string ToString()
        {
            string suffix = $"({PortName})";
            if (FirmwareVersion is not null)
                suffix += $" · {FirmwareVersion}";
            if (DetectedModule is { } detected)
                return $"{detected.DisplayName(PnpDeviceId)} {suffix}";
            if (string.IsNullOrWhiteSpace(SystemName))
                return PortName;

            string name = SystemName.Trim();
            return name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? name : $"{name} {suffix}";
        }
    }

    private sealed class PendingRomImportItem
    {
        public GbaMultiMenuBuilder.Md.MdRomCandidate? MdRom { get; init; }
        public string? MdReadError { get; init; }
        public RomPlatform? ImportedPlatform { get; init; }
        public GbaMultiMenuBuilder.Fc.NesRomInfo? FcRom { get; init; }
        public string FilePath { get; init; } = string.Empty;
        public string SourceImportKey { get; init; } = string.Empty;
        public bool ImportedFromMulticart { get; init; }
        public string FileName { get; init; } = string.Empty;
        public bool IsLoadingPlaceholder { get; init; }
        public string DisplayTitle { get; set; } = string.Empty;
        public string HeaderTitle { get; init; } = string.Empty;
        public string GbaGameCode { get; init; } = string.Empty;
        public string? CoverPath { get; set; }
        public bool CoverCleared { get; set; }
        public long FileSizeBytes { get; init; }
        public int ReplacementCapacityBytes { get; set; }
        public DetectedSaveTypeInfo SaveTypeInfo { get; init; } = new(DetectedSaveTypeKind.Unknown, null);
        public byte? GameBoyCartridgeType { get; init; }
        public bool GameBoyHasBattery { get; init; }
        public int GameBoyEffectiveRamBankCount { get; init; }
        public bool? GbcDedicatedSaveAllocationOverride { get; set; }
        public long GameBoyEffectiveRomSizeBytes { get; init; }
        public int GameBoyRomTitleCapacity { get; init; } = 11;
        public string SramPatchTargetIdentifier { get; init; } = string.Empty;
        public string AppliedSramPatchIdentifier { get; init; } = string.Empty;
        public bool ApplySramPatch { get; init; }
        public bool CanApplyFlashPatch { get; init; }
        public byte[]? EmbeddedDCardSave { get; init; }
        public HashSet<BurnProfileMode> SkipSramFor { get; } = [];
        public HashSet<BurnProfileMode> SkipFlashFor { get; } = [];
        public HashSet<BurnProfileMode> SkipBatterylessFor { get; } = [];
        public bool WantsSram(BurnProfileMode mode) => ApplySramPatch && !SkipSramFor.Contains(mode);
        public bool WantsFlash(BurnProfileMode mode) => CanApplyFlashPatch && !WantsSram(mode) &&
            !SkipFlashFor.Contains(mode) &&
            GbaCartridgeProfiles.Find(mode)?.DefaultPatches.HasFlag(GbaRomPatch.Flash) == true;
        public bool WantsBatteryless(BurnProfileMode mode) =>
            UsesBatterylessPatch(mode) && !SkipBatterylessFor.Contains(mode) && !SkipSramFor.Contains(mode);
        public bool ApplyWaitcntPatch { get; set; }
        public bool BatterylessAlreadyPatched { get; init; }
        public bool BatterylessHasPayloadSpace { get; init; }
        public bool BatterylessCanExpand { get; init; }
        public BatterylessPatchInspection? PreparedBatterylessInspection { get; init; }
    }

    private sealed class WorkspaceListRow
    {
        public bool? WaitcntPatchForBurn { get; init; }
        public WaterCartEntry? CartEntry { get; set; }
        public PendingRomImportItem? PendingItem { get; set; }
        public bool IsLoadingPlaceholder { get; set; }
        public string DisplayTitleOverride { get; set; } = string.Empty;
        public bool? GbcDedicatedSaveAllocationOverride { get; set; }
        public string? CoverPathOverride { get; set; }
        public bool CoverClearedOverride { get; set; }
        public bool HasCoverEdit => !string.IsNullOrWhiteSpace(CoverPathOverride) || CoverClearedOverride;
        public bool IsPending => PendingItem is not null;
        public bool IsCartEntry => CartEntry is not null;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SerialPortEntry> serialPorts = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<WorkspaceListRow> workspaceRows = [];

    private readonly BatterylessPatchService batterylessPatchService = new();

    private readonly SramPatchService sramPatchService = new();

    private WaterCartScanResult? currentScanResult;

    private string lastScannedPortName = string.Empty;

    private BeggarCartMode lastSelectedBeggarCartMode = BeggarCartMode.Gba;

    private string T(string section, string key, string fallback) =>
        language.Get(section, key, fallback);

    private string Tf(string section, string key, string fallback, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(section, key, fallback), args);

    private static string FormatMiBSize(long bytes)
    {
        return FormatBinarySize(bytes / 1024.0 / 1024.0, "MiB");
    }

    private static string FormatKiBSize(long bytes)
    {
        return FormatBinarySize(bytes / 1024.0, "KiB");
    }

    private static string FormatBinarySize(double value, string unit)
    {
        if (Math.Abs(value - Math.Round(value)) < 0.0005)
        {
            return $"{Math.Round(value):0} {unit}";
        }

        return $"{value:0.###} {unit}";
    }

    private bool HasGbaMenuSelectionChanges(
        WaterCartScanResult? scanResult = null,
        GbaMenuSelection? selectionOverride = null)
    {
        if (SupportsGbaCardMode()) return gbaDraftMenu is not null;
        WaterCartScanResult? effectiveScan = scanResult ?? currentScanResult;
        if (effectiveScan?.IsBeggarMaxGbcMode == true ||
            (selectionOverride is null && IsGbcWorkspaceMode()))
        {
            return false;
        }

        GbaMenuSelection selection = selectionOverride ?? GetSelectedGbaMenuSelection();
        bool currentUsesUniversalMenu = effectiveScan?.IsUniversalGbaMenuDetected == true;
        bool currentUsesSimplifiedMenu = effectiveScan?.IsSimplifiedNsGbaMenuDetected == true;
        return selection switch
        {
            GbaMenuSelection.Universal => !currentUsesUniversalMenu || currentUsesSimplifiedMenu,
            GbaMenuSelection.Simplified => !currentUsesUniversalMenu || !currentUsesSimplifiedMenu,
            _ => currentUsesUniversalMenu,
        };
    }

    private byte[] LoadSelectedGbaMenuRom(bool usesWlLayout, out string sourcePath)
        => LoadSelectedGbaMenuRom(usesWlLayout, GetSelectedGbaMenuSelection(), out sourcePath);

    private byte[] LoadSelectedGbaMenuRom(
        bool usesWlLayout,
        GbaMenuSelection selection,
        out string sourcePath)
    {
        if (gbaDraftMenu is not null) { sourcePath = gbaDraftMenuName; return gbaDraftMenu.ToArray(); }
        byte[] menu = LoadBundledGbaMenuRom(usesWlLayout, selection, out sourcePath);
        if (GetInstalledGbaMenuTitleDraft(currentScanResult) is { } title)
            GbaRomHeaderTitle.Write(menu, title);
        return menu;
    }

    private byte[] LoadBundledGbaMenuRom(bool usesWlLayout, GbaMenuSelection selection, out string sourcePath)
    {
        if (selection == GbaMenuSelection.Universal)
        {
            return GbaMenuRomService.LoadUniversalMenuRom(out sourcePath);
        }

        if (selection == GbaMenuSelection.Simplified)
        {
            return GbaMenuRomService.LoadSimplifiedNsMenuRom(out sourcePath);
        }

        return usesWlLayout
            ? WaterMagicUpgradeBuilder.LoadMagicMenuRom(out sourcePath)
            : WaterLegacyMenuRepairBuilder.LoadLegacyMenuRom(out sourcePath);
    }

    private sealed record WorkspaceUsageSummary(int Used, int Total, int Pending, int? LargestContiguousFree);

    private static bool HasAppliedSramPatch(string appliedPatchIdentifier) =>
        !string.IsNullOrWhiteSpace(appliedPatchIdentifier);

    private static int? ResolveDetectedSaveSizeBytes(PendingRomImportItem item) =>
        ResolveDetectedSaveSizeBytes(item.SaveTypeInfo, item.AppliedSramPatchIdentifier, item.SramPatchTargetIdentifier);

    private static int? ResolveDetectedSaveSizeBytes(
        DetectedSaveTypeInfo saveTypeInfo,
        string? appliedSramPatchIdentifier = null,
        string? sramPatchTargetIdentifier = null)
    {
        if (saveTypeInfo.SizeBytes.HasValue) return saveTypeInfo.SizeBytes;
        if (saveTypeInfo.CodeEvidence == "FLASH_BANK_AND_ID" && string.IsNullOrEmpty(saveTypeInfo.Identifier)) return null;
        int? identifierSizeBytes = ResolveDetectedSaveSizeBytes(appliedSramPatchIdentifier) ??
                                   ResolveDetectedSaveSizeBytes(sramPatchTargetIdentifier) ??
                                   ResolveDetectedSaveSizeBytes(saveTypeInfo.Identifier);
        if (identifierSizeBytes.HasValue)
        {
            return identifierSizeBytes;
        }

        return saveTypeInfo.Kind switch
        {
            DetectedSaveTypeKind.None => 0,
            DetectedSaveTypeKind.Sram => 0x8000,
            DetectedSaveTypeKind.Eeprom => 0x2000,
            DetectedSaveTypeKind.Flash => 0x10000,
            DetectedSaveTypeKind.Flash512 => 0x10000,
            DetectedSaveTypeKind.Flash1M => 0x20000,
            _ => null,
        };
    }

    private static int? ResolveDetectedSaveSizeBytes(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return null;
        }

        if (identifier.StartsWith("FLASH1M", StringComparison.OrdinalIgnoreCase))
        {
            return 0x20000;
        }

        if (identifier.StartsWith("FLASH512", StringComparison.OrdinalIgnoreCase) ||
            identifier.StartsWith("FLASH", StringComparison.OrdinalIgnoreCase))
        {
            return 0x10000;
        }

        if (identifier.StartsWith("SRAM", StringComparison.OrdinalIgnoreCase))
        {
            return 0x8000;
        }

        if (identifier.StartsWith("EEPROM", StringComparison.OrdinalIgnoreCase))
        {
            return 0x2000;
        }

        return null;
    }

    private static byte? ResolveLegacyMenuSaveTypeOverride(PendingRomImportItem item) =>
        ResolveLegacyMenuSaveTypeOverride(ResolveDetectedSaveSizeBytes(item));

    private static byte? ResolveLegacyMenuSaveTypeOverride(DetectedSaveTypeInfo saveTypeInfo) =>
        ResolveLegacyMenuSaveTypeOverride(ResolveDetectedSaveSizeBytes(saveTypeInfo));

    private static byte? ResolveLegacyMenuSaveTypeOverride(int? saveSizeBytes)
    {
        if (!saveSizeBytes.HasValue)
        {
            return null;
        }

        if (saveSizeBytes.Value <= 0)
        {
            return 0;
        }

        if (saveSizeBytes.Value <= 0x8000)
        {
            return 1; // SRAM_256K
        }

        if (saveSizeBytes.Value <= 0x10000)
        {
            return 2; // SRAM_512K
        }

        return 3; // SRAM_1M
    }

    private static bool IsBatterylessPreparedRom(
        string patchTargetIdentifier,
        string appliedPatchIdentifier,
        BatterylessPatchInspection batterylessInspection) =>
        batterylessInspection.AlreadyPatched &&
        string.IsNullOrWhiteSpace(appliedPatchIdentifier) &&
        !string.IsNullOrWhiteSpace(patchTargetIdentifier);

    private static bool HasPreparedSavePatch(
        string patchTargetIdentifier,
        string appliedPatchIdentifier,
        BatterylessPatchInspection batterylessInspection) =>
        HasAppliedSramPatch(appliedPatchIdentifier) ||
        IsBatterylessPreparedRom(patchTargetIdentifier, appliedPatchIdentifier, batterylessInspection);

    private bool ShouldApplySramPatch(
        DetectedSaveTypeInfo info,
        string patchTargetIdentifier,
        string appliedPatchIdentifier,
        BatterylessPatchInspection batterylessInspection)
    {
        if (info.CodeEvidence is GbaFlashSavePatchService.EepromFlashCode or GbaFlashSavePatchService.SramFlashCode ||
            HasPreparedSavePatch(patchTargetIdentifier, appliedPatchIdentifier, batterylessInspection))
        {
            return false;
        }

        if (info.Kind is DetectedSaveTypeKind.None or DetectedSaveTypeKind.Sram or DetectedSaveTypeKind.Unknown)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(patchTargetIdentifier);
    }

    private string FormatPendingPatchDisplay(PendingRomImportItem item)
    {
        string savePatch = FormatPendingSavePatchDisplay(item);
        if (!item.ApplyWaitcntPatch || item.ImportedPlatform is not (null or RomPlatform.Gba) || item.FcRom is not null || item.MdRom is not null)
            return savePatch;
        return savePatch == T("value", "patch_not_needed", "Not Needed") || savePatch == T("value", "patch_unavailable", "No Patch")
            ? "WAITCNT" : savePatch + " + WAITCNT";
    }

    private string FormatPendingSavePatchDisplay(PendingRomImportItem item)
    {
        if(item.FcRom is not null)return item.FcRom.CanPack?ClientText.Tf("client", "nes_select_mode", "NES · Mapper {0}; select NES mode", item.FcRom.Mapper):"NES · "+item.FcRom.Error;
        if(item.MdRom is not null)return GbaMultiMenuBuilder.Md.MdRomImportService.ImportStatus(item.MdRom,item.MdReadError);
        BurnProfileMode burnProfileMode = GetSelectedBurnProfileMode();
        if (item.SaveTypeInfo.CodeEvidence == GbaFlashSavePatchService.EepromFlashCode)
            return GbaCardText("patch_flash_eeprom_applied", "EEPROM → FLASH（已转换）", "EEPROM → FLASH (converted)");
        if (item.SaveTypeInfo.CodeEvidence == GbaFlashSavePatchService.SramFlashCode)
            return GbaCardText("patch_flash_sram_applied", "SRAM → FLASH（已转换）", "SRAM → FLASH (converted)");
        if (item.WantsFlash(burnProfileMode))
            return item.SaveTypeInfo.Kind switch
            {
                DetectedSaveTypeKind.Eeprom => GbaCardText("patch_flash_eeprom_selected", "EEPROM → FLASH", "EEPROM → FLASH"),
                DetectedSaveTypeKind.Sram => GbaCardText("patch_flash_sram_selected", "SRAM → FLASH", "SRAM → FLASH"),
                _ => GbaCardText("patch_flash_native_selected", "FLASH 存档适配", "FLASH save adaptation"),
            };
        BatterylessPatchInspection inspection = GetBatterylessInspection(item);
        bool alreadyPrepared = HasPreparedSavePatch(
            item.SramPatchTargetIdentifier,
            item.AppliedSramPatchIdentifier,
            inspection);
        bool appliesSramPatch = item.WantsSram(burnProfileMode) &&
            !alreadyPrepared &&
            !string.IsNullOrWhiteSpace(item.SramPatchTargetIdentifier);
        bool appliesBatterylessPatch = CanApplyBatterylessPatch(item, burnProfileMode);

        if (HasAppliedSramPatch(item.AppliedSramPatchIdentifier) && appliesBatterylessPatch)
        {
            return Tf(
                "value",
                "patch_auto_apply_sram_batteryless",
                "Auto -> SRAM ({0}) + Batteryless",
                item.AppliedSramPatchIdentifier);
        }

        if (HasAppliedSramPatch(item.AppliedSramPatchIdentifier))
        {
            return Tf("value", "patch_already_applied", "Already patched ({0})", item.AppliedSramPatchIdentifier);
        }

        if (IsBatterylessPreparedRom(item.SramPatchTargetIdentifier, item.AppliedSramPatchIdentifier, inspection))
        {
            return Tf(
                "value",
                "patch_already_batteryless_ready",
                "Already batteryless-ready ({0})",
                item.SramPatchTargetIdentifier);
        }

        if (appliesSramPatch && appliesBatterylessPatch)
        {
            return Tf(
                "value",
                "patch_auto_apply_sram_batteryless",
                "Auto -> SRAM ({0}) + Batteryless",
                item.SramPatchTargetIdentifier);
        }

        if (appliesSramPatch)
        {
            return Tf("value", "patch_auto_apply", "Auto -> SRAM ({0})", item.SramPatchTargetIdentifier);
        }

        if (appliesBatterylessPatch)
        {
            return T("value", "patch_auto_apply_batteryless", "Auto -> Batteryless");
        }

        if (RequiresBatterylessPatchButUnavailable(item, burnProfileMode))
        {
            return T("value", "patch_batteryless_unavailable", "Batteryless Unavailable");
        }

        if (item.SkipSramFor.Contains(burnProfileMode) || item.SkipBatterylessFor.Contains(burnProfileMode))
            return GbaCardText("patch_unchecked", "未勾选补丁", "No patch selected");

        if (item.SaveTypeInfo.Kind is DetectedSaveTypeKind.None or DetectedSaveTypeKind.Sram)
        {
            return T("value", "patch_not_needed", "Not Needed");
        }

        if (string.IsNullOrWhiteSpace(item.SramPatchTargetIdentifier))
        {
            return T("value", "patch_unavailable", "No Patch");
        }

        return T("value", "patch_not_needed", "Not Needed");
    }

    private bool ResolveWorkspaceRowUsesDedicatedSave(WorkspaceListRow row)
    {
        if (row.PendingItem is not null)
        {
            return row.PendingItem.GameBoyHasBattery &&
                row.PendingItem.GameBoyEffectiveRamBankCount > 0 &&
                (row.GbcDedicatedSaveAllocationOverride ??
                 row.PendingItem.GbcDedicatedSaveAllocationOverride ??
                 true);
        }

        return row.CartEntry is not null &&
            !row.CartEntry.IsMenu &&
            row.CartEntry.HasBattery &&
            row.CartEntry.RamBankCount > 0 &&
            (row.GbcDedicatedSaveAllocationOverride ?? !row.CartEntry.UsesSharedSave);
    }

    private static bool UsesWlMode(WaterCartScanResult? scanResult) =>
        scanResult?.WlMapping.IsDetected == true;

    private static bool UsesWlManagementMode(WaterCartScanResult? scanResult, BurnProfileMode burnProfileMode) =>
        UsesWlTargetPlanningMode(burnProfileMode) && UsesWlMode(scanResult);

    private static bool UsesWlTargetPlanningMode(BurnProfileMode burnProfileMode) =>
        UsesWaterLinkTargetMode(burnProfileMode) || UsesChm1Mode(burnProfileMode);

    private static CartridgeCatalog.Entry? FindCartridge(BurnProfileMode mode) =>
        CartridgeCatalog.FindByLegacyMode(mode.ToString());

    private static bool UsesChm1Mode(BurnProfileMode mode) =>
        FindCartridge(mode)?.IsChm1 == true;

    private bool UsesEffectiveWlWorkspaceMode(WaterCartScanResult? scanResult)
    {
        return UsesWlManagementMode(scanResult, GetSelectedBurnProfileMode());
    }

    private static bool UsesWaterLinkTargetMode(BurnProfileMode burnProfileMode) =>
        FindCartridge(burnProfileMode)?.IsWaterLink == true;

    private static bool IsBeggarMaxMode(BurnProfileMode burnProfileMode) =>
        FindCartridge(burnProfileMode)?.IsBeggarMaxFree == true;

    private bool UsesSelectedWaterLinkTargetMode() =>
        UsesWaterLinkTargetMode(GetSelectedBurnProfileMode());

    private bool UsesSelectedMagicTargetMode() => UsesWlTargetPlanningMode(GetSelectedBurnProfileMode());

    private static ushort GetEffectiveBufferWriteBytes(NorGeometryInfo geometry) =>
        (ushort)Math.Clamp(geometry.BufferWriteBytes > 0 ? geometry.BufferWriteBytes : geometry.DefaultBufferWriteBytes, 1, ushort.MaxValue);

    private int GetPendingAllocatedSizeBytes(PendingRomImportItem item)
    {
        return GetPendingAllocatedSizeBytes(item, GetSelectedBurnProfileMode());
    }

    private int GetPendingAllocatedSizeBytes(PendingRomImportItem item, BurnProfileMode burnProfileMode)
    {
        if(item.FcRom is not null)return checked((int)item.FileSizeBytes);
        if(item.MdRom is not null)return checked((int)item.MdRom.RomBytes);
        int plannedLengthBytes = item.IsLoadingPlaceholder
            ? checked((int)Math.Min(int.MaxValue, Math.Max(1L, item.FileSizeBytes)))
            : GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, burnProfileMode);
        return EstimateWorkspaceAllocatedSizeBytes(item, plannedLengthBytes, burnProfileMode);
    }

    private int EstimateWorkspaceAllocatedSizeBytes(PendingRomImportItem item, int plannedLengthBytes, BurnProfileMode burnProfileMode)
    {
        if (IsBeggarMaxMode(burnProfileMode) || currentScanResult?.IsBeggarMaxGbcMode == true)
        {
            int minimumBytes = Math.Max(GameBoyRomHeaderService.RomBankSize * 2, plannedLengthBytes);
            int unit = GameBoyRomHeaderService.RomBankSize;
            return checked(((minimumBytes + unit - 1) / unit) * unit);
        }

        bool usesWlMode = UsesEffectiveWlWorkspaceMode(currentScanResult);
        return WaterRomImportPlanner.EstimateAllocatedSizeBytes(usesWlMode, plannedLengthBytes);
    }

    private static int GetCartEntryAllocatedSizeBytes(WaterCartEntry entry)
    {
        if (entry.AllocatedSizeBytesOverride > 0)
        {
            return entry.AllocatedSizeBytesOverride;
        }

        if (entry.WlRecord is not null && entry.WlRecord.LogicalBucketCount > 0)
        {
            return entry.WlRecord.LogicalBucketCount * WaterCartScanner.BucketSizeBytes;
        }

        if (entry.MenuItem is not null && entry.MenuItem.RomSizeBlocks > 0)
        {
            return entry.MenuItem.RomSizeBlocks * WaterRomImportPlanner.BlockSizeBytes;
        }

        return Math.Max(1, entry.LogicalBucketCount) * WaterCartScanner.BucketSizeBytes;
    }

    private int GetWorkspaceRowAllocatedSizeBytes(WorkspaceListRow row)
    {
        if (row.PendingItem is not null)
        {
            int allocatedSizeBytes = GetPendingAllocatedSizeBytes(row.PendingItem);
            return row.CartEntry is not null && currentScanResult?.IsBeggarMaxGbcMode != true
                ? Math.Min(allocatedSizeBytes, GetCartEntryAllocatedSizeBytes(row.CartEntry))
                : allocatedSizeBytes;
        }

        return row.CartEntry is not null
            ? GetCartEntryAllocatedSizeBytes(row.CartEntry)
            : 0;
    }

    private bool TryResolveCurrentChipSaveEntry(out WaterCartEntry? entry, out int saveSizeBytes)
    {
        entry = null;
        saveSizeBytes = 0;

        if (!IsBeggarCompatibleSelectedProgrammer() ||
            currentScanResult is null ||
            currentScanResult.IsChm1 ||
            !currentScanResult.MenuConfig.IsDetected ||
            currentScanResult.IsBeggarMaxGbcMode)
        {
            return false;
        }

        MenuFlashStatusInfo status = currentScanResult.MenuConfig.Status;
        if (!status.BatteryPresent ||
            status.LastBootSaveType == 0 ||
            status.LastBootSaveIndex == 0xFF ||
            status.LastBootMenuIndex == 0xFFFF ||
            status.LastBootMenuIndex >= currentScanResult.MenuConfig.ItemCount)
        {
            return false;
        }

        var last = WaterMenuConfigCodec.FindLastBootItem(currentScanResult.MenuConfig);
        if (last is null) return false;
        entry = currentScanResult.Entries
            .Where(item => !item.IsMenu && item.MenuItem?.Index == last.Index)
            .OrderBy(item => item.SortKey)
            .FirstOrDefault();
        if (entry is null)
        {
            return false;
        }

        if (!HasEntryAccessibleSave(entry, currentScanResult) || entry.SaveIndex != status.LastBootSaveIndex)
        {
            return false;
        }

        saveSizeBytes = status.SramBankType == 1 ? 0x20000 : 0x10000;
        return true;
    }

    private bool IsCurrentChipSaveEntry(WaterCartEntry? entry)
    {
        if (entry is null || !TryResolveCurrentChipSaveEntry(out WaterCartEntry? chipEntry, out _))
        {
            return false;
        }

        if (entry.MenuItem?.Index is int menuIndex && chipEntry?.MenuItem?.Index is int chipMenuIndex)
        {
            return menuIndex == chipMenuIndex;
        }

        return entry.EntrySlot >= 0 &&
               chipEntry is not null &&
               entry.EntrySlot == chipEntry.EntrySlot;
    }

    private int GetPendingBucketCount(PendingRomImportItem item)
    {
        return Math.Max(1, GetPendingAllocatedSizeBytes(item) / WaterCartScanner.BucketSizeBytes);
    }

    private static string FormatWorkspaceUsageBytes(long bytes)
    {
        long normalizedBytes = Math.Max(0L, bytes);
        return FormatMiBSize(normalizedBytes);
    }

    private (int Used, int Total, int Free)? GetWorkspaceSaveUsageSummary()
    {
        if (GetSelectedBurnProfileMode() == BurnProfileMode.Chm1 && currentScanResult?.MenuConfig.IsDetected == true)
        {
            int used = workspaceRows.Where(row => row.CartEntry?.SaveType is > 0).Select(row => row.CartEntry!.SaveIndex).Distinct().Count()
                + workspaceRows.Count(row => row.CartEntry is null && ResolveWorkspaceRowUsesLegacySaveSlot(row));
            return (used, Chm1Layout.SaveSlotCount, Math.Max(0, Chm1Layout.SaveSlotCount - used));
        }
        if (currentScanResult is null ||
            UsesEffectiveWlWorkspaceMode(currentScanResult) ||
            currentScanResult.IsBeggarMaxGbcMode ||
            !IsBatteryPresentForSelectedMode(GetSelectedBurnProfileMode()) ||
            !currentScanResult.MenuConfig.IsDetected)
        {
            return null;
        }

        int saveAreaStart = currentScanResult.MenuConfig.Status.SaveAreaAddress;
        if (saveAreaStart <= 0 || saveAreaStart >= WaterCartScanner.BucketSizeBytes)
        {
            return null;
        }

        const int SaveSlotSizeBytes = 0x20000; // count save area in 128 KiB slots
        int saveAreaLimit = currentScanResult.WlMapping.IsDetected ? Chm1Layout.MappingOffset : WaterCartScanner.BucketSizeBytes;
        int totalSlots = (saveAreaLimit - saveAreaStart) / SaveSlotSizeBytes;
        if (totalSlots <= 0)
        {
            return null;
        }

        int usedSlots = workspaceRows.Count(row => ResolveWorkspaceRowUsesLegacySaveSlot(row));
        int freeSlots = Math.Max(0, totalSlots - usedSlots);
        return (usedSlots, totalSlots, freeSlots);
    }

    private bool ResolveWorkspaceRowUsesLegacySaveSlot(WorkspaceListRow row)
    {
        if (row.PendingItem is not null)
        {
            byte? overrideSaveType = ResolveLegacyMenuSaveTypeOverride(row.PendingItem);
            byte saveType = overrideSaveType ?? 2;
            return saveType > 0;
        }

        return row.CartEntry?.SaveType is > 0;
    }

    private int? ResolveWorkspaceEntrySlot(WaterCartEntry entry)
    {
        return entry.EntrySlot >= 0 ? entry.EntrySlot : null;
    }

    private bool? ResolveWorkspaceSavePresence(WaterCartEntry entry)
    {
        if (currentScanResult is null)
        {
            return null;
        }

        int? entrySlot = ResolveWorkspaceEntrySlot(entry);
        if (!entrySlot.HasValue)
        {
            return null;
        }

        BurnProfileMode mode = GetSelectedBurnProfileMode();
        Dictionary<int, bool> source = UsesWaterLinkTargetMode(mode)
            ? currentScanResult.WaterLinkSaveDataByEntrySlot
            : UsesBatterylessPatch(mode)
                ? currentScanResult.BatterylessSaveDataByEntrySlot
                : currentScanResult.LegacySaveDataByEntrySlot;

        return source.TryGetValue(entrySlot.Value, out bool hasData)
            ? hasData
            : null;
    }

    private string FormatWorkspaceSaveStatusText(WaterCartEntry entry)
    {
        string? detailedText = ResolveWorkspaceSaveStatusDetailText(entry);
        if (!string.IsNullOrWhiteSpace(detailedText))
        {
            return detailedText;
        }

        bool? hasData = ResolveWorkspaceSavePresence(entry);
        if (!hasData.HasValue)
        {
            return string.Empty;
        }

        return T("value", hasData.Value ? "save_status_has_data" : "save_status_empty_slot", hasData.Value ? "Has Save" : "Empty Slot");
    }

    private string? ResolveWorkspaceSaveStatusDetailText(WaterCartEntry entry)
    {
        if (currentScanResult is null)
        {
            return null;
        }

        int? entrySlot = ResolveWorkspaceEntrySlot(entry);
        if (!entrySlot.HasValue)
        {
            return null;
        }

        BurnProfileMode mode = GetSelectedBurnProfileMode();
        Dictionary<int, string> source = UsesWaterLinkTargetMode(mode)
            ? currentScanResult.WaterLinkSaveStatusTextByEntrySlot
            : UsesBatterylessPatch(mode)
                ? currentScanResult.BatterylessSaveStatusTextByEntrySlot
                : currentScanResult.LegacySaveStatusTextByEntrySlot;

        return source.TryGetValue(entrySlot.Value, out string? text) && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;
    }

    private BurnProfileMode GetDetectedBurnProfileMode(
        WaterCartScanResult? scanResult,
        ProgrammerKind? programmerKind,
        BurnProfileMode fallbackMode)
    {
        if (scanResult?.IsSuperChis == true && GetSelectedBeggarCartMode() == BeggarCartMode.Gba)
            return BurnProfileMode.SuperChis;
        if (scanResult?.StandardWaterLinkId is not null && GetSelectedBeggarCartMode() == BeggarCartMode.Gba)
            return BurnProfileMode.WaterLinkSram;
        if (scanResult?.IsChwq == true && GetSelectedBeggarCartMode() == BeggarCartMode.Gba)
            return BurnProfileMode.WaterLinkMultiNor;
        if (GetSelectedBeggarCartMode() == BeggarCartMode.Gba && IsSingleGameOnlyGbaScan(scanResult))
            return IsGbaSingleProfile(fallbackMode) ? fallbackMode : BurnProfileMode.GbaSingle;
        if (fallbackMode == BurnProfileMode.GbaSingle) fallbackMode = GetDefaultBurnProfileMode(programmerKind);
        if (scanResult is not null && !scanResult.IsChm1 && UsesChm1Mode(fallbackMode))
            fallbackMode = GetDefaultBurnProfileMode(programmerKind);
        if (fallbackMode == BurnProfileMode.ChisFlash10 &&
            IsBeggarCompatibleProgrammer(programmerKind) && GetSelectedBeggarCartMode() == BeggarCartMode.Gba)
            return fallbackMode;
        if (programmerKind != ProgrammerKind.WaterLink &&
            (GetSelectedBeggarCartMode() == BeggarCartMode.Gb || scanResult?.IsBeggarMaxGbcMode == true))
            return scanResult?.IsVfhram == true ? BurnProfileMode.Vfhram : GetGbcProfileModes().Contains(fallbackMode)
                ? fallbackMode : BurnProfileMode.GbcUnselected;
        if (IsBeggarCompatibleProgrammer(programmerKind) && scanResult?.IsChm1 == true &&
            (scanResult.WlMapping.IsDetected || !scanResult.MenuConfig.IsDetected || UsesChm1Mode(fallbackMode)))
            return scanResult.MenuConfig.IsDetected
                ? scanResult.MenuConfig.Status.BatteryPresent ? BurnProfileMode.Chm1 : BurnProfileMode.Chm1NoBattery
                : fallbackMode == BurnProfileMode.Chm1NoBattery ? BurnProfileMode.Chm1NoBattery : BurnProfileMode.Chm1;
        if (programmerKind == ProgrammerKind.WaterLink)
        {
            if (scanResult is not null)
            {
                return scanResult.Geometry.IsWaterLinkMultiNor
                    ? BurnProfileMode.WaterLinkMultiNor
                    : BurnProfileMode.WaterLinkSram;
            }

            return UsesWaterLinkTargetMode(fallbackMode)
                ? fallbackMode
                : BurnProfileMode.WaterLinkSram;
        }

        if (IsBeggarCompatibleProgrammer(programmerKind) &&
            scanResult?.IsBeggarMaxGbcMode == true)
        {
            return BurnProfileMode.BeggarMaxSram;
        }

        if (IsBeggarCompatibleProgrammer(programmerKind) &&
            UsesWaterLinkTargetMode(fallbackMode))
        {
            return fallbackMode;
        }

        if (IsBeggarCompatibleProgrammer(programmerKind) &&
            scanResult?.MenuConfig.IsDetected == true)
        {
            return scanResult.MenuConfig.Status.BatteryPresent
                ? BurnProfileMode.BeggarFram
                : BurnProfileMode.BeggarNoBattery;
        }

        return fallbackMode;
    }

    private static BatterylessPatchInspection GetBatterylessInspection(PendingRomImportItem item) =>
        item.PreparedBatterylessInspection ??
        new(
            item.BatterylessAlreadyPatched,
            item.BatterylessHasPayloadSpace,
            item.BatterylessCanExpand);

    private bool IsGbcWorkspaceMode() =>
        IsMbc5FixedSlotMode() ||
        GetSelectedBeggarCartMode() == BeggarCartMode.Gb ||
        currentScanResult?.IsBeggarMaxGbcMode == true ||
        IsBeggarMaxMode(GetSelectedBurnProfileMode());

    private BurnProfileMode GetDefaultBurnProfileMode(ProgrammerKind? programmerKind)
    {
        if (programmerKind == ProgrammerKind.Dmg02) return BurnProfileMode.GbcUnselected;
        if (IsBeggarCompatibleProgrammer(programmerKind))
        {
            return GetSelectedBeggarCartMode() == BeggarCartMode.Gb
                ? BurnProfileMode.GbcUnselected
                : BurnProfileMode.BeggarFram;
        }

        return BurnProfileMode.WaterLinkSram;
    }

    private readonly LegacyCoverBankWindow legacyCoverWindow = new();

    private ProgrammerRuntimeInfo? runtimeInfo;

    private int OpenProgrammerProtocol(WaterDeviceProtocol protocol, ProgrammerKind? programmerKind = null, bool initializeCartPower = false,
        WaterCartScanResult? coverScan = null, CancellationTokenSource? coverCancellation = null)
    {
        serialPorts.TryGetValue(protocol.PortName, out var entry);
        int bucket = legacyCoverWindow.Begin(protocol, protocol.PortName, entry,
            programmerKind == ProgrammerKind.BeggarLegacy && entry?.Module?.Protocol == ProgrammerProtocol.Chis &&
            !initializeCartPower ? coverScan : null, coverCancellation);
        if (entry?.Module is not { } module)
            throw new InvalidOperationException(T("error", "programmer_not_recognized", "Select a programmer type for the selected serial port."));
        if (module is GbLinkProgrammer && lastSelectedBeggarCartMode == BeggarCartMode.Gb)
        {
            int capacity = !initializeCartPower && string.Equals(lastScannedPortName, protocol.PortName, StringComparison.OrdinalIgnoreCase)
                ? currentScanResult?.Geometry.DeviceSizeBytes ?? 0 : 0;
            protocol.OpenGbLinkGbc(capacity);
            runtimeInfo = protocol.RuntimeInfo;
            return bucket;
        }
        module.Open(protocol, initializeCartPower);
        runtimeInfo = protocol.RuntimeInfo;
        protocol.ConfigurePowerPolicy(GetActivePowerPolicy(), AppendLog);
        if (entry.Kind == ProgrammerKind.BeggarLegacy &&
            module.Protocol is ProgrammerProtocol.Chis or ProgrammerProtocol.GbLink or ProgrammerProtocol.BaconBeggar or ProgrammerProtocol.BaconChisBread)
            ConfigureLegacySramRestore(protocol, entry, initializeCartPower);
        if (!protocol.Bus.DefersCartPowerOn)
            protocol.ApplyBootSettleIfNeeded();
        return bucket;
    }

    private void ConfigureLegacySramRestore(WaterDeviceProtocol protocol, SerialPortEntry entry, bool analyzing)
    {
        var scan = !analyzing && string.Equals(lastScannedPortName, protocol.PortName, StringComparison.OrdinalIgnoreCase)
            ? currentScanResult : null;
        if (scan is not null && (scan.IsSuperChis || scan.IsChwq || scan.StandardWaterLinkId is not null || scan.IsVfhram || scan.IsBeggarMaxGbcMode)) return;
        if (scan is not null && RomRangeReader.UsesDirectLinearGbaAddressing(scan, IsGbaSingleProfile(GetSelectedBurnProfileMode()))) return;
        string id = string.IsNullOrWhiteSpace(entry.PnpDeviceId) ? entry.PortName : entry.PnpDeviceId;
        string gbLinkHint = entry.Module is GbLinkProgrammer
            ? ShellText("请保持 GBA 开机，拔出再插回卡带即可给卡带重新上电。", "Keep the GBA on. Remove and reinsert the cartridge to power-cycle it.") + "\n\n"
            : string.Empty;
        protocol.BankSaveRestore = new LegacySramRestore(LegacySramRestore.MarkerPath(id),
            message => ConfirmLegacyRepower(protocol.PortName + "\n\n" + gbLinkHint + message), AppendLog)
        {
            HasScanBackup = scan?.Has01GSaveBackup == true
        };
    }

    private bool TryGetSelectedProgrammerKind(out ProgrammerKind programmerKind, out string reason)
    {
        programmerKind = ProgrammerKind.Unknown;

        string? portName = GetSelectedPortName();
        if (string.IsNullOrWhiteSpace(portName))
        {
            reason = T("log", "select_port_first", "Please select a serial port first.");
            return false;
        }

        programmerKind = GetSelectedProgrammerKind() ?? ProgrammerKind.Unknown;
        if (programmerKind == ProgrammerKind.Unknown)
        {
            reason = T("error", "programmer_not_recognized", "Select a programmer type for the selected serial port.");
            return false;
        }
        reason = string.Empty;
        return true;
    }

    private ProgrammerKind GetRequiredSelectedProgrammerKind()
    {
        if (!TryGetSelectedProgrammerKind(out ProgrammerKind programmerKind, out string reason))
        {
            throw new InvalidOperationException(reason);
        }

        return programmerKind;
    }

    private bool IsBatteryPresentForSelectedMode(BurnProfileMode mode) =>
        GbaCartridgeProfiles.Find(mode)?.UsesMulticartSaveBattery == true;

    private static bool UsesBatterylessPatch(BurnProfileMode mode) =>
        GbaCartridgeProfiles.Find(mode)?.DefaultPatches.HasFlag(GbaRomPatch.Batteryless) == true;

    private string GetBurnProfileModeDisplayName(BurnProfileMode mode)
    {
        if (mode == BurnProfileMode.GbcUnselected)
            return T("gbc_profile", GetGbcProfileCapacity() is null ? "pending" : "choose",
                GetGbcProfileCapacity() is null ? "Capacity not read · choose cartridge type" : "Choose cartridge type");
        if (mode == BurnProfileMode.WaterLinkSram && currentScanResult?.StandardWaterLinkId is string id)
            return StandardWaterLinkName(id);

        if (FindCartridge(mode) is not { } entry)
            return T("value", "burn_profile_waterlink_sram", "WaterLink");

        string fallbackEn = entry.DisplayFallbackEn ?? entry.DisplayName;
        if (entry.DisplayTextSection is null || entry.DisplayTextKey is null)
            return fallbackEn;
        if (entry.DisplayTextSection == "client")
            return ClientText.T("client", entry.DisplayTextKey, fallbackEn);
        if (entry.DisplayTextSection == "gba_card")
            return GbaCardText(entry.DisplayTextKey, entry.DisplayFallbackZh ?? entry.DisplayName, fallbackEn);
        return T(entry.DisplayTextSection, entry.DisplayTextKey, fallbackEn);
    }

    private bool CanApplyBatterylessPatch(PendingRomImportItem item, BurnProfileMode mode)
    {
        BatterylessPatchInspection inspection = GetBatterylessInspection(item);
        return item.WantsBatteryless(mode) &&
               item.SaveTypeInfo.Kind != DetectedSaveTypeKind.None &&
               !inspection.AlreadyPatched &&
               inspection.CanInstallPayload;
    }

    private bool RequiresBatterylessPatchButUnavailable(PendingRomImportItem item, BurnProfileMode mode)
    {
        BatterylessPatchInspection inspection = GetBatterylessInspection(item);
        return item.WantsBatteryless(mode) &&
               item.SaveTypeInfo.Kind != DetectedSaveTypeKind.None &&
               !inspection.AlreadyPatched &&
               !inspection.CanInstallPayload;
    }

    private int GetEstimatedPreparedRomLengthBytes(PendingRomImportItem item, long fileSizeBytes, BurnProfileMode burnProfileMode)
    {
        int estimatedBytes = checked((int)Math.Min(int.MaxValue, Math.Max(1L, fileSizeBytes)));
        if (item.GameBoyEffectiveRomSizeBytes > 0 &&
            (IsBeggarMaxMode(burnProfileMode) ||
             currentScanResult?.IsBeggarMaxGbcMode == true ||
             item.GameBoyCartridgeType.HasValue))
        {
            estimatedBytes = Math.Max(
                estimatedBytes,
                checked((int)Math.Min(int.MaxValue, item.GameBoyEffectiveRomSizeBytes)));
        }

        BatterylessPatchInspection inspection = GetBatterylessInspection(item);

        if (!UsesBatterylessPatch(burnProfileMode))
        {
            return estimatedBytes;
        }

        if (inspection.AlreadyPatched || CanApplyBatterylessPatch(item, burnProfileMode))
        {
            estimatedBytes = Math.Max(
                estimatedBytes,
                BatterylessPatchService.EstimatePreparedRomLength(
                    checked((int)Math.Min(int.MaxValue, Math.Max(1L, fileSizeBytes))),
                    inspection));
        }

        return estimatedBytes;
    }

    private static CartridgeDefinition? ResolveBatterylessCartridge(WaterCartScanResult scanResult)
    {
        string chipName = scanResult.ChipName ?? string.Empty;

        if (chipName.Contains("S29GL01G", StringComparison.OrdinalIgnoreCase) ||
            chipName.Contains("MT28EW01G", StringComparison.OrdinalIgnoreCase))
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == CartridgeDefinition.WaterlineCompatibleId);
        }

        if (chipName.Contains("S70GL02G", StringComparison.OrdinalIgnoreCase))
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == 5);
        }

        if (chipName.Contains("S29GL512", StringComparison.OrdinalIgnoreCase))
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == 6);
        }

        if (chipName.Contains("MSP55LV100", StringComparison.OrdinalIgnoreCase))
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == 1);
        }

        if (chipName.Contains("6600M0U0BE", StringComparison.OrdinalIgnoreCase))
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == 2);
        }

        if (chipName.Contains("MSP54LV100", StringComparison.OrdinalIgnoreCase))
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == 3);
        }

        if (scanResult.Geometry.DeviceSizeBytes == 128 * 1024 * 1024 &&
            scanResult.Geometry.SectorSizeBytes == 0x20000)
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == CartridgeDefinition.WaterlineCompatibleId);
        }

        if (scanResult.Geometry.DeviceSizeBytes == 64 * 1024 * 1024 &&
            scanResult.Geometry.SectorSizeBytes == 0x20000)
        {
            return CartridgeDefinition.All.FirstOrDefault(definition => definition.Id == 6);
        }

        return null;
    }

    private string GetWorkspaceRowDisplayTitle(WorkspaceListRow row)
    {
        bool isBeggarMaxGbcMode = currentScanResult?.IsBeggarMaxGbcMode == true;
        return GetWorkspaceRowDisplayTitle(
            row,
            isBeggarMaxGbcMode,
            isBeggarMaxGbcMode ? GetSelectedGbcMenuLanguageMode() : GbcMenuLanguageMode.Chinese);
    }

    private static string GetWorkspaceRowDisplayTitle(
        WorkspaceListRow row,
        bool isBeggarMaxGbcMode,
        GbcMenuLanguageMode gbcMenuLanguage)
    {
        if (!string.IsNullOrWhiteSpace(row.DisplayTitleOverride))
        {
            return row.DisplayTitleOverride;
        }

        if (row.PendingItem is not null)
        {
            return row.PendingItem.DisplayTitle;
        }

        if (isBeggarMaxGbcMode &&
            gbcMenuLanguage == GbcMenuLanguageMode.English &&
            row.CartEntry is { } gbcEntry)
        {
            string dirTitle = gbcEntry.Title;
            if (!string.IsNullOrWhiteSpace(dirTitle) && dirTitle.All(c => c is >= ' ' and <= '~'))
            {
                string trimmed = dirTitle.Trim();
                if (trimmed.Length > 16) trimmed = trimmed[..16].TrimEnd();
                if (!string.IsNullOrWhiteSpace(trimmed)) return trimmed;
            }

            if (!string.IsNullOrWhiteSpace(gbcEntry.HeaderTitle))
            {
                return gbcEntry.HeaderTitle;
            }
        }

        return row.CartEntry?.Title ?? string.Empty;
    }

    private WorkspaceUsageSummary? GetWorkspaceUsageSummary()
    {
        if (currentScanResult is null ||
            currentScanResult.Geometry.DeviceSizeBytes <= 0)
        {
            return null;
        }

        if (currentScanResult.IsBeggarMaxGbcMode)
        {
            int totalBytes = GetBeggarMaxAvailableRomBytes(currentScanResult);
            int usedBytes = workspaceRows
                .Where(row => row.CartEntry is not null)
                .Sum(row => GetWorkspaceRowAllocatedSizeBytes(row));
            int pendingBytes = workspaceRows
                .Where(row => row.PendingItem is not null && row.CartEntry is null)
                .Sum(row => GetPendingAllocatedSizeBytes(row.PendingItem!));
            int contiguousFreeBytes = GetBeggarMaxLargestContiguousFreeBytes();
            return new WorkspaceUsageSummary(usedBytes, totalBytes, pendingBytes, contiguousFreeBytes);
        }

        int totalBuckets = Math.Max(0, (currentScanResult.Geometry.DeviceSizeBytes / WaterCartScanner.BucketSizeBytes) - 1);
        if (totalBuckets <= 0)
        {
            return null;
        }

        IEnumerable<int> usedBuckets = workspaceRows
            .Where(row => row.CartEntry is not null)
            .SelectMany(row => row.PendingItem is null
                ? row.CartEntry!.PhysicalBuckets
                : row.CartEntry!.PhysicalBuckets.Take((GetWorkspaceRowAllocatedSizeBytes(row) + WaterCartScanner.BucketSizeBytes - 1)
                    / WaterCartScanner.BucketSizeBytes));

        int used = usedBuckets
            .Distinct()
            .Count(bucket => bucket > 0 && bucket <= totalBuckets);
        int pending = workspaceRows
            .Where(row => row.PendingItem is not null && row.CartEntry is null)
            .Sum(row => GetPendingBucketCount(row.PendingItem!));
        int? largestContiguous = UsesEffectiveWlWorkspaceMode(currentScanResult)
            ? null : GetLegacyLargestContiguousFreeBuckets();
        return new WorkspaceUsageSummary(used, totalBuckets, pending, largestContiguous);
    }

    private static int GetBeggarMaxAvailableRomBytes(WaterCartScanResult scanResult)
    {
        int accessibleBytes = CompilationBuilder.GetGbcAccessibleFlashSize(ResolveBeggarMaxCartridge(scanResult));
        return Math.Max(0, accessibleBytes - BeggarMaxFixedMapReservedBytes);
    }

    private int GetBeggarMaxLargestContiguousFreeBytes()
    {
        if (currentScanResult is null || !currentScanResult.IsBeggarMaxGbcMode)
        {
            return 0;
        }

        List<BeggarMaxWorkspaceRowPlan> rowPlans = TryAnalyzeBeggarMaxWorkspaceRowsForUsage();
        if (rowPlans.Count == 0)
        {
            return GetBeggarMaxAvailableRomBytes(currentScanResult);
        }

        List<(int Start, int End)> freeRanges = BuildBeggarMaxFreeRomRanges(rowPlans);
        int largestBanks = freeRanges.Count == 0
            ? 0
            : freeRanges.Max(range => Math.Max(0, range.End - range.Start + 1));
        return largestBanks * GameBoyRomHeaderService.RomBankSize;
    }

    private List<BeggarMaxWorkspaceRowPlan> TryAnalyzeBeggarMaxWorkspaceRowsForUsage()
    {
        try
        {
            return AnalyzeBeggarMaxWorkspaceRows(
                workspaceRows,
                GetSelectedBurnProfileMode(),
                GetSelectedGbcMenuLanguageMode());
        }
        catch
        {
            return [];
        }
    }

    private int GetLegacyLargestContiguousFreeBuckets()
    {
        if (currentScanResult is null || currentScanResult.IsBeggarMaxGbcMode)
        {
            return 0;
        }

        if (!currentScanResult.MenuConfig.IsDetected)
        {
            return Math.Max(0, (currentScanResult.Geometry.DeviceSizeBytes / WaterCartScanner.BucketSizeBytes) - 1);
        }

        try
        {
            WaterCartScanResult planningScan = BuildWorkspacePlanningScanResult(
                currentScanResult,
                workspaceRows,
                GetSelectedBurnProfileMode());

            var replacements = workspaceRows
                .Where(row => row.CartEntry is not null && row.PendingItem is not null)
                .Select(row => (
                    Start: row.CartEntry!.MenuItem is { } item
                        ? item.RomOffsetBlocks * WaterRomImportPlanner.BlockSizeBytes
                        : checked((int)row.CartEntry.StartAddress),
                    Length: GetWorkspaceRowAllocatedSizeBytes(row)));
            return GetLegacyLargestContiguousFreeBuckets(planningScan, replacements);
        }
        catch
        {
            return 0;
        }
    }

    private static int GetLegacyLargestContiguousFreeBuckets(
        WaterCartScanResult scanResult,
        IEnumerable<(int Start, int Length)> replacements)
    {
        NorGeometryInfo geometry = scanResult.Geometry;
        if (geometry.DeviceSizeBytes <= 0 || geometry.SectorSizeBytes <= 0)
        {
            return 0;
        }

        int sectorCount = geometry.DeviceSizeBytes / geometry.SectorSizeBytes;
        if (sectorCount <= 0)
        {
            return 0;
        }

        bool[] usedSectors = new bool[sectorCount];
        MenuFlashStatusInfo status = scanResult.MenuConfig.Status;
        int statusSector = status.StatusAddress / geometry.SectorSizeBytes;
        int saveAreaStartSector = statusSector + 1;
        int firstGameBucketSector = WaterCartScanner.BucketSizeBytes / geometry.SectorSizeBytes;

        MarkUsedSectorRange(usedSectors, 0, saveAreaStartSector);

        foreach (MenuItemConfigInfo item in scanResult.MenuConfig.Items)
        {
            if (item.SaveType != 0)
            {
                int saveSector = saveAreaStartSector + item.SaveIndex;
                MarkUsedSectorRange(usedSectors, saveSector, 1);
            }

            int itemStartSector = BytesToSector(item.RomOffsetBlocks * WaterRomImportPlanner.BlockSizeBytes, geometry.SectorSizeBytes);
            int itemSectorCount = BytesToSector(item.RomSizeBlocks * WaterRomImportPlanner.BlockSizeBytes, geometry.SectorSizeBytes);
            MarkUsedSectorRange(usedSectors, itemStartSector, itemSectorCount);
        }

        foreach (var (start, length) in replacements)
        {
            MarkUsedSectorRange(usedSectors, BytesToSector(start, geometry.SectorSizeBytes), BytesToSector(length, geometry.SectorSizeBytes));
        }

        foreach (DetectedNorGameInfo game in scanResult.Games.Where(game => !game.IsMenu))
        {
            bool presentInMenu = scanResult.MenuConfig.Items.Any(item => item.StartBucket == game.StartBucket);
            if (presentInMenu)
            {
                continue;
            }

            int startSector = BytesToSector(game.StartBucket * WaterCartScanner.BucketSizeBytes, geometry.SectorSizeBytes);
            int gameSectorCount = BytesToSector((game.EndBucket - game.StartBucket + 1) * WaterCartScanner.BucketSizeBytes, geometry.SectorSizeBytes);
            MarkUsedSectorRange(usedSectors, startSector, gameSectorCount);
        }

        int largestRunSectors = 0;
        int currentRunSectors = 0;
        for (int sector = Math.Max(0, firstGameBucketSector); sector < usedSectors.Length; sector++)
        {
            if (!usedSectors[sector])
            {
                currentRunSectors++;
                if (currentRunSectors > largestRunSectors)
                {
                    largestRunSectors = currentRunSectors;
                }
            }
            else
            {
                currentRunSectors = 0;
            }
        }

        int bucketSectors = Math.Max(1, WaterCartScanner.BucketSizeBytes / geometry.SectorSizeBytes);
        return largestRunSectors / bucketSectors;
    }

    private static void MarkUsedSectorRange(bool[] usedSectors, int startSector, int sectorCount)
    {
        if (sectorCount <= 0 || usedSectors.Length == 0)
        {
            return;
        }

        int start = Math.Max(0, startSector);
        int endExclusive = Math.Min(usedSectors.Length, startSector + sectorCount);
        for (int sector = start; sector < endExclusive; sector++)
        {
            usedSectors[sector] = true;
        }
    }

    private static int BytesToSector(int byteCount, int sectorSizeBytes) =>
        sectorSizeBytes <= 0
            ? 0
            : (byteCount + sectorSizeBytes - 1) / sectorSizeBytes;
}
