using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private sealed class SelectedRomExportTargetInfo
    {
        public WaterCartEntry Entry { get; init; } = new();
        public uint StartAddress { get; init; }
        public int ReadLength { get; init; }
        public int ExportLength { get; init; }
        public bool IsGbc { get; init; }
        public bool IsStandaloneGbc { get; init; }
        public bool IsTrimmedAfterRead { get; init; }
        public string SourceDescription { get; init; } = string.Empty;
        public string SuggestedExtension { get; init; } = "gba";
    }

    private sealed class WaterLinkMenuUpdatePlan
    {
        public WaterMenuConfigInfo MenuConfig { get; init; } = new();
        public byte[] HeadAreaImage { get; init; } = [];
        public string MenuRomPath { get; init; } = string.Empty;
        public bool IsLegacyMigration { get; init; }
        public bool IsMetadataRepair { get; init; }
        public List<WaterCartEntry> DroppedLegacyEntries { get; init; } = [];
        public List<WaterCartEntry> AddedHeaderOnlyEntries { get; init; } = [];
        public int MappedBucketCount { get; init; }
    }

    private sealed class LegacyMenuUpdatePlan
    {
        public WaterMenuConfigInfo MenuConfig { get; init; } = new();
        public byte[] HeadAreaImage { get; init; } = [];
        public string MenuRomPath { get; init; } = string.Empty;
        public string LayoutSource { get; init; } = string.Empty;
        public bool SupportsCovers { get; init; }
    }

    private enum SelectedSaveStorageKind
    {
        WaterLinkLogicalSlot,
        LegacyFlashSlot,
        BeggarMaxRamSlot,
        BatterylessRomTail,
        BeggarChipRam,
        BeggarFram,
        BeggarFlash,
        OfficialGba,
        OfficialGbc,
        GbcPhysicalRam,
    }

    private sealed class SelectedSaveTargetInfo
    {
        public OfficialGbaSavePlan? OfficialGba { get; init; }
        public OfficialGbcSavePlan? OfficialGbc { get; init; }
        public bool IsStandaloneGbc { get; init; }
        public WaterCartScanResult? MenuAtSelection { get; init; }
        public bool ResolveActiveChip { get; init; }
        public bool PendingChipArchive { get; init; }
        public WaterCartEntry Entry { get; init; } = new();
        public SelectedSaveStorageKind Kind { get; init; }
        public int EntrySlot { get; init; } = -1;
        public uint SaveAddress { get; init; }
        public int SaveLength { get; init; }
        public int MaximumTransferLength { get; init; }
        public int? SaveSlotIndex { get; init; }
        public string SourceDescription { get; init; } = string.Empty;
        public bool SupportsClear { get; init; }
    }

    private bool TryResolveSelectedRomExportTarget(out SelectedRomExportTargetInfo? target, out string reason)
    {
        target = null;
        reason = string.Empty;

        if (!EnsureSelectedPortHasActiveScan(out reason))
        {
            return false;
        }

        if (!TryGetSelectedEntry(out WaterCartEntry? entry) || entry is null || entry.IsMenu)
        {
            reason = T("error", "rom_action_requires_entry", "Please select a valid game entry first.");
            return false;
        }

        if (!EnsureCurrentScanCapacityValid(out reason))
        {
            return false;
        }

        if (!TryGetSelectedProgrammerKind(out ProgrammerKind programmerKind, out reason))
        {
            return false;
        }

        WaterCartScanResult scanSnapshot = currentScanResult ?? throw new InvalidOperationException("No active scan result.");
        bool isGbc = scanSnapshot.IsBeggarMaxGbcMode;
        int readLength;
        int exportLength;
        uint startAddress;
        string sourceDescription;
        bool isTrimmedAfterRead = false;

        if (isGbc)
        {
            if (entry.RomOffsetBank >= 0 && entry.RomBankCount > 0)
            {
                readLength = checked(entry.RomBankCount * GameBoyRomHeaderService.RomBankSize);
                exportLength = readLength;
                startAddress = checked((uint)(entry.RomOffsetBank * GameBoyRomHeaderService.RomBankSize));
                sourceDescription = Tf("value", "beggar_max_rom_range", "MAX ROM banks {0}-{1}", entry.RomOffsetBank, entry.RomOffsetBank + entry.RomBankCount - 1);
            }
            else
            {
                readLength = Math.Max(GameBoyRomHeaderService.RomBankSize * 2, GetCartEntryAllocatedSizeBytes(entry));
                exportLength = readLength;
                startAddress = GetBeggarMaxFallbackRomStartAddress(entry);
                sourceDescription = Tf("value", "beggar_max_slot_source", "MAX slot #{0:000}", entry.EntrySlot + 1);
            }
        }
        else
        {
            readLength = GetCartEntryAllocatedSizeBytes(entry);
            if (readLength <= 0)
            {
                reason = T("error", "rom_export_size_invalid", "The selected ROM range is invalid.");
                return false;
            }

            exportLength = entry.WlRecord is not null
                ? Math.Max(WaterCartScanner.BucketSizeBytes, entry.LogicalBucketCount * WaterCartScanner.BucketSizeBytes)
                : readLength;
            startAddress = entry.StartAddress;
            sourceDescription = scanSnapshot.IsChdrDetected
                ? LocalizedText.Tf("client", "chdr_export", "CHDR v2 buckets {0}", entry.BucketRangeText)
                : entry.WlRecord is not null
                ? Tf("value", "wl_rom_export_source", "WL mapping buckets {0}", entry.BucketRangeText)
                : Tf("value", "legacy_rom_export_source", "NOR range 0x{0:X6}-0x{1:X6}", entry.StartAddress, entry.StartAddress + (uint)readLength - 1);
            isTrimmedAfterRead = !scanSnapshot.IsChdrDetected && (entry.WlRecord is not null || programmerKind == ProgrammerKind.BeggarLegacy);
        }

        target = new SelectedRomExportTargetInfo
        {
            Entry = entry,
            StartAddress = startAddress,
            ReadLength = readLength,
            ExportLength = exportLength,
            IsGbc = isGbc,
            IsStandaloneGbc = isGbc && startAddress == 0 && !scanSnapshot.HasBeggarMaxDirectoryHeaders,
            IsTrimmedAfterRead = isTrimmedAfterRead,
            SourceDescription = sourceDescription,
            SuggestedExtension = isGbc ? "gbc" : "gba",
        };
        return true;
    }

    private static uint GetBeggarMaxFallbackRomStartAddress(WaterCartEntry entry)
    {
        if (entry.EntrySlot <= 0)
        {
            return 0x100000;
        }

        return entry.EntrySlot == 0
            ? 0x100000
            : checked((uint)(entry.EntrySlot * 0x200000));
    }

    private SelectedSaveTargetInfo ResolveGbaSingleSaveTarget(WaterCartEntry entry, BurnProfileMode mode, bool appendChipSuffix)
    {
        var saveIo = CartridgeModuleResolver.ResolveByLegacyMode(mode.ToString())?.SaveIo;
        if (mode == BurnProfileMode.GbaSingle || saveIo is null || saveIo.Strategy == CartridgeSaveIoStrategy.Unknown)
        {
            throw new InvalidOperationException(T(
                "error",
                "gba_single_select_model_for_save",
                "Cannot determine the save chip type (SRAM / FRAM / FLASH / virtual save) in Generic Single-Game mode. Select the exact cartridge model printed on your board (such as ChisFlash 1.0 / 1.1 / 1.1V / 1.2) before exporting or importing saves."));
        }
        SelectedSaveStorageKind kind = saveIo switch
        {
            { UsesFlashSaveProtocol: true } => SelectedSaveStorageKind.BeggarFlash,
            { UsesFramSaveProtocol: true } => SelectedSaveStorageKind.BeggarFram,
            _ => SelectedSaveStorageKind.BeggarChipRam,
        };
        string label = saveIo.ChipStorageLabel ?? kind switch
        {
            SelectedSaveStorageKind.BeggarFlash => "FLASH",
            SelectedSaveStorageKind.BeggarFram => "FRAM",
            _ => "SRAM",
        };
        int defaultLength = saveIo.DefaultSaveLengthBytes ?? (kind == SelectedSaveStorageKind.BeggarFlash ? 0x20000 : 0x8000);
        int maxLength = saveIo.MaximumSaveLengthBytes ?? 0x20000;
        return new SelectedSaveTargetInfo
        {
            Entry = entry,
            Kind = kind,
            SaveLength = defaultLength,
            MaximumTransferLength = maxLength,
            SourceDescription = appendChipSuffix ? label + T("client", "save_chip_suffix", " save chip") : label,
        };
    }

    private bool TargetUsesGbaRtc(SelectedSaveTargetInfo target) =>
        target.OfficialGba?.Io.SupportsRtcFooter ?? (target.MenuAtSelection is null &&
        target.Kind is SelectedSaveStorageKind.BeggarChipRam or SelectedSaveStorageKind.BeggarFram or SelectedSaveStorageKind.BeggarFlash &&
        GetActiveSaveIo()?.SupportsRtcFooter == true);

    private bool TargetUsesMbc3Rtc(SelectedSaveTargetInfo target) =>
        target.OfficialGbc is { RtcKind: OfficialGbcRtcKind.Mbc3 } ||
        (target.IsStandaloneGbc &&
         target.Kind == SelectedSaveStorageKind.GbcPhysicalRam &&
         GetActiveSaveIo()?.SupportsRtcFooter == true);

    private bool SplitRtcSaveForImport(SelectedSaveTargetInfo target, byte[] source,
        out byte[] rawSave, out GbaRtcFooter? gbaRtc, out Mbc3RtcFooter? mbc3Rtc)
    {
        gbaRtc = null;
        mbc3Rtc = null;
        if (TargetUsesGbaRtc(target) && RtcSaveFooterCodec.TryParseGba(source, out int gbaRawLen, out var parsedGba))
        {
            rawSave = source[..gbaRawLen];
            gbaRtc = parsedGba;
            return true;
        }
        if (TargetUsesMbc3Rtc(target) && RtcSaveFooterCodec.TryParseMbc3(source, out int mbcRawLen, out var parsedMbc))
        {
            rawSave = source[..mbcRawLen];
            mbc3Rtc = parsedMbc;
            return true;
        }
        rawSave = source;
        return false;
    }

    private byte[] ExportSelectedSaveFromDevice(
        string portName,
        ProgrammerKind programmerKind,
        SelectedSaveTargetInfo target,
        int exportLengthBytes)
    {
        if (target.MenuAtSelection is not null)
            return TransferMenuSave(portName, programmerKind, target, exportLengthBytes, null);
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        if (target.IsStandaloneGbc && protocol.GbLinkGbc is { } gbc) return gbc.TransferSave(null);
        byte[]? officialGbcExtraRtc = null;
        byte[] saveData;
        if (target.Kind == SelectedSaveStorageKind.OfficialGbc)
        {
            var gbcExport = OfficialGbcSaveTransfer.Export(protocol, target.OfficialGbc!, exportLengthBytes > 0 ? exportLengthBytes : null);
            saveData = gbcExport.RawSave;
            officialGbcExtraRtc = gbcExport.ExtraRtcFooter;
        }
        else
        {
            saveData = target.Kind switch
            {
                SelectedSaveStorageKind.OfficialGba => OfficialGbaSaveTransfer.Export(protocol, target.OfficialGba!, exportLengthBytes),
                SelectedSaveStorageKind.WaterLinkLogicalSlot => ReadWaterLinkSelectedSave(protocol, target.EntrySlot),
                SelectedSaveStorageKind.BeggarMaxRamSlot => ReadBeggarMaxSave(protocol, target.Entry, exportLengthBytes),
                SelectedSaveStorageKind.BatterylessRomTail => ReadRomRangeFromDevice(protocol, programmerKind, target.SaveAddress, exportLengthBytes),
                SelectedSaveStorageKind.BeggarChipRam or SelectedSaveStorageKind.BeggarFram or SelectedSaveStorageKind.BeggarFlash =>
                    TransferGbaNativeSave(protocol, target.Kind, exportLengthBytes, trackProgress: true),
                SelectedSaveStorageKind.GbcPhysicalRam => TransferGbcPhysicalSave(protocol, target.SaveAddress, exportLengthBytes, trackProgress: true),
                _ => throw new InvalidOperationException("Unsupported save export target."),
            };
        }

        if ((target.Kind == SelectedSaveStorageKind.WaterLinkLogicalSlot ||
             target.Kind == SelectedSaveStorageKind.BeggarMaxRamSlot) &&
            exportLengthBytes > 0 &&
            exportLengthBytes < saveData.Length)
        {
            return saveData.AsSpan(0, exportLengthBytes).ToArray();
        }

        if (officialGbcExtraRtc is { Length: > 0 })
        {
            byte[] combined = new byte[saveData.Length + officialGbcExtraRtc.Length];
            saveData.CopyTo(combined, 0);
            officialGbcExtraRtc.CopyTo(combined, saveData.Length);
            saveData = combined;
            if (target.OfficialGbc?.RtcKind == OfficialGbcRtcKind.Huc3)
                AppendLog(T("client", "rtc_export_huc3_ok", "Appended HuC-3 RTC footer (12 B)."));
            else if (target.OfficialGbc?.RtcKind == OfficialGbcRtcKind.Tama5)
                AppendLog(T("client", "rtc_export_tama5_ok", "Appended TAMA5 RTC footer (40 B)."));
            return saveData;
        }

        // 时钟卡导出时自动读取硬件 RTC 并追加通用尾标（GBA 16B / GBC MBC3 48B），兼容 mGBA/BGB/FlashGBX。
        if (TargetUsesMbc3Rtc(target))
        {
            try
            {
                var rtc = CartridgeRtcProtocol.ReadMbc3Rtc(protocol);
                saveData = RtcSaveFooterCodec.AppendMbc3(saveData, rtc);
                AppendLog(Tf("client", "rtc_export_mbc3_ok",
                    "Appended MBC3 RTC footer (48 B): day {0} {1:00}:{2:00}:{3:00}",
                    rtc.Days, rtc.Hours, rtc.Minutes, rtc.Seconds));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                AppendLog(Tf("client", "rtc_export_mbc3_fail",
                    "Could not read MBC3 RTC; exported raw save only: {0}", ex.Message));
            }
        }
        else if (TargetUsesGbaRtc(target))
        {
            try
            {
                if (CartridgeRtcProtocol.ReadGbaRtc(protocol) is { } rtc)
                {
                    saveData = RtcSaveFooterCodec.AppendGba(saveData, rtc);
                    string timeLabel = rtc.TryGetDateTime(out var dt) ? dt.ToString("yyyy-MM-dd HH:mm:ss") : "BCD";
                    AppendLog(Tf("client", "rtc_export_gba_ok",
                        "Appended GBA RTC footer (16 B): {0} (status 0x{1:X2})", timeLabel, rtc.Control));
                }
                else
                {
                    AppendLog(T("client", "rtc_export_gba_absent",
                        "No GBA GPIO/RTC detected; exported raw save only."));
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                AppendLog(Tf("client", "rtc_export_gba_fail",
                    "Could not read GBA RTC; exported raw save only: {0}", ex.Message));
            }
        }

        return saveData;
    }

    private byte[] ExportSelectedRomFromDevice(
        string portName,
        ProgrammerKind programmerKind,
        SelectedRomExportTargetInfo target)
    {
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        byte[] romData;
        if (target.IsStandaloneGbc && protocol.GbLinkGbc is { } gbc)
            return gbc.DumpRom();
        if (target.IsGbc)
        {
            if (currentScanResult is { IsBeggarMaxGbcMode: true, IsOfficialMaskRomDetected: true } officialGbcScan)
            {
                var identity = officialGbcScan.Identity ?? CartridgeIdentityBuilder.Build(officialGbcScan, GetSelectedBurnProfileMode().ToString());
                var mapper = identity.GbcMapper != GbcMapperSubtype.Unknown
                    ? identity.GbcMapper
                    : OfficialGbcSavePlan.ParseMapper(GetSelectedBurnProfileMode().ToString()) switch
                    {
                        OfficialGbcMapperKind.Mbc1 => GbcMapperSubtype.Mbc1,
                        OfficialGbcMapperKind.Mbc2 => GbcMapperSubtype.Mbc2,
                        OfficialGbcMapperKind.Mbc3 => GbcMapperSubtype.Mbc3,
                        OfficialGbcMapperKind.Mbc6 => GbcMapperSubtype.Mbc6,
                        OfficialGbcMapperKind.Mbc7 => GbcMapperSubtype.Mbc7,
                        OfficialGbcMapperKind.Mmm01 => GbcMapperSubtype.Mmm01,
                        OfficialGbcMapperKind.Huc1 => GbcMapperSubtype.Huc1,
                        OfficialGbcMapperKind.Huc3 => GbcMapperSubtype.Huc3,
                        OfficialGbcMapperKind.Tama5 => GbcMapperSubtype.Tama5,
                        OfficialGbcMapperKind.Camera => GbcMapperSubtype.PocketCamera,
                        _ => GbcMapperSubtype.Mbc5,
                    };
                int readBytes = target.ReadLength > 0 ? target.ReadLength : identity.RomSizeBytes ?? 0;
                BeginMeasuredProgress(T("ui", "export_rom", "Export ROM"), readBytes, Math.Max(1, (readBytes + 4095) / 4096));
                try
                {
                    romData = OfficialGbcRomReader.Read(protocol, mapper, readBytes, (bank, chunkBytes) =>
                        AdvanceMeasuredProgress(chunkBytes, 1, BuildProgressDetailText($"ROM B{bank:X}", "progress_phase_read", "Read")));
                    CompleteMeasuredProgress(T("ui", "export_rom", "Export ROM"));
                }
                catch
                {
                    AbortMeasuredProgress();
                    throw;
                }
            }
            else
            {
                romData = ReadBeggarMaxRomFromDevice(protocol, target.Entry, target.StartAddress, target.ReadLength);
                int trimmedLength = GetTrimmedExportRomLength(romData, isGbc: true);
                if (trimmedLength < romData.Length)
                {
                    Array.Resize(ref romData, trimmedLength);
                }
            }
        }
        else if (currentScanResult is { IsChdrDetected: true, ChdrDirectory: { } chdr })
        {
            int slot = target.Entry.EntrySlot;
            if ((uint)slot >= chdr.Entries.Length || chdr.Entries[slot] is not { InUse: true } entry)
                throw new InvalidDataException(LocalizedText.T("client", "chdr_invalid", "Invalid CHDR directory or menu filename."));
            using var bus = new WaterChdrNorBus(protocol) { LegacyWindow = programmerKind == ProgrammerKind.BeggarLegacy };
            string label = T("ui", "export_rom", "Export ROM");
            BeginMeasuredProgress(label, entry.RomSize, entry.BucketCount);
            try
            {
                int previous = 0;
                romData = ChdrCartridgeService.ReadGameRom(bus, entry, (done, _) =>
                {
                    AdvanceMeasuredProgress(done - previous, 1, BuildProgressDetailText("ROM", "progress_phase_read", "Read"));
                    previous = done;
                });
                CompleteMeasuredProgress(label);
            }
            catch
            {
                AbortMeasuredProgress();
                throw;
            }
        }
        else if (target.Entry.WlRecord is not null && target.Entry.PhysicalBuckets.Count > 0)
        {
            romData = ReadMappedGbaRomFromDevice(protocol, programmerKind, target.Entry);
            int trimmedLength = GetTrimmedExportRomLength(romData, isGbc: false);
            if (trimmedLength < romData.Length)
            {
                Array.Resize(ref romData, trimmedLength);
            }
        }
        else
        {
            romData = ReadLinearRomRangeFromDevice(protocol, programmerKind, target.StartAddress, target.ReadLength, target.SourceDescription);
            if (target.IsTrimmedAfterRead)
            {
                int trimmedLength = GetTrimmedExportRomLength(romData, isGbc: false);
                if (trimmedLength < romData.Length)
                {
                    Array.Resize(ref romData, trimmedLength);
                }
            }
        }

        return romData;
    }

    private void ClearSelectedSaveOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanSnapshot,
        SelectedSaveTargetInfo target)
    {
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);
        target = ResolveLiveMenuSave(protocol, target, importing: true);

        switch (target.Kind)
        {
            case SelectedSaveStorageKind.WaterLinkLogicalSlot:
                {
                    ClearWaterLinkSaveSlot(protocol, target.EntrySlot);
                    break;
                }
            case SelectedSaveStorageKind.BeggarMaxRamSlot:
                {
                    ClearBeggarMaxSave(protocol, target.Entry, target.SaveLength);
                    break;
                }
            case SelectedSaveStorageKind.LegacyFlashSlot:
                {
                    int sectorSize = scanSnapshot.MenuConfig.Status.SectorSize > 0
                        ? scanSnapshot.MenuConfig.Status.SectorSize
                        : scanSnapshot.Geometry.SectorSizeBytes;
                    if (sectorSize <= 0)
                    {
                        throw new InvalidOperationException(T("error", "legacy_itemlist_invalid", "Legacy itemlist address is invalid."));
                    }

                    byte[] blankSector = Enumerable.Repeat((byte)0xFF, sectorSize).ToArray();
                    BeginMeasuredProgress(
                        T("ui", "clear_save", "Clear Save"),
                        CountRewriteSectorProgressWorkBytes(blankSector, scanSnapshot.Geometry),
                        CountRewriteSectorProgressUnits(blankSector));
                    RewriteNorSector(protocol, target.SaveAddress, blankSector, scanSnapshot.Geometry, T("value", "save_slot_label", "save slot"), programmerKind);
                    DiscardChm1PendingSave(protocol, scanSnapshot, target);
                    CompleteMeasuredProgress(T("ui", "clear_save", "Clear Save"));
                    break;
                }
            case SelectedSaveStorageKind.BatterylessRomTail:
                {
                    ClearBatterylessSaveRegion(protocol, programmerKind, scanSnapshot.Geometry, target.SaveAddress, target.SaveLength);
                    break;
                }
            default:
                throw new InvalidOperationException(T(
                    "error",
                    "clear_save_unsupported",
                    "Clear Save is not available for the current save storage type yet."));
        }
    }

    private byte[] ReadWaterLinkSelectedSave(WaterDeviceProtocol protocol, int entrySlot)
    {
        if (entrySlot < 0 || entrySlot >= WaterSaveSlotSummaryInfo.SlotCount)
        {
            throw new InvalidOperationException(T("error", "save_slot_invalid", "The selected save slot is invalid."));
        }

        if (!TryReadWaterLinkSelectorState(protocol, out byte[] bank0CopySelect, out byte[] bank1CopySelect))
        {
            throw new InvalidOperationException(T(
                "error",
                "wl_selector_journal_direct_read_failed",
                "WL selector journal direct SPI read failed."));
        }

        if (!TryReadWaterLinkSelectedSaveImage(
                protocol,
                entrySlot,
                bank0CopySelect,
                bank1CopySelect,
                out byte[] saveData,
                out uint bank0Address,
                out uint bank1Address))
        {
            throw new InvalidOperationException(Tf(
                "error",
                "wl_save_distribution_direct_read_failed",
                "WL save distribution direct SPI read failed: slot #{0:000}, bank0=0x{1:X6}, bank1=0x{2:X6}.",
                entrySlot + 1,
                bank0Address,
                bank1Address));
        }

        return saveData;
    }

    private byte[] ReadBeggarMaxSave(WaterDeviceProtocol protocol, WaterCartEntry entry, int saveLengthBytes)
    {
        if (!TryReadBeggarMaxRamImage(protocol, entry, saveLengthBytes, out byte[] saveData))
        {
            throw new InvalidOperationException(T("error", "save_slot_summary_unavailable", "The device did not respond to the save-slot request."));
        }

        return saveData;
    }

    private void WriteBeggarMaxSave(
        WaterDeviceProtocol protocol,
        WaterCartEntry entry,
        int saveLengthBytes,
        byte[] saveData,
        string operationTitle)
    {
        int[] ramBankSequence = ResolveBeggarMaxPhysicalBanks(entry, saveLengthBytes);
        if (ramBankSequence.Length == 0)
        {
            throw new InvalidOperationException(T("error", "save_slot_invalid", "The selected save slot is invalid."));
        }

        byte fillValue = 0xFF;
        byte[] normalizedData = Enumerable.Repeat(fillValue, saveLengthBytes).ToArray();
        if (saveData.Length > 0)
        {
            Buffer.BlockCopy(saveData, 0, normalizedData, 0, Math.Min(saveData.Length, normalizedData.Length));
        }

        if (!TrySetBeggarMaxRamEnabled(protocol, true))
        {
            throw new InvalidOperationException(T("error", "save_slot_summary_unavailable", "The device did not respond to the save-slot request."));
        }

        try
        {
            int writeOffset = 0;
            int currentBank = -1;
            int totalUnits = Math.Max(1, (normalizedData.Length + 4095) / 4096);
            BeginMeasuredProgress(operationTitle, normalizedData.Length, totalUnits);

            while (writeOffset < normalizedData.Length)
            {
                int absoluteAddress = writeOffset;
                int sequenceIndex = absoluteAddress >> 13;
                int bankOffset = absoluteAddress & 0x1FFF;
                int writeLength = Math.Min(4096, normalizedData.Length - writeOffset);
                writeLength = Math.Min(writeLength, 0x2000 - bankOffset);
                int ramBank = ramBankSequence[sequenceIndex];

                if (ramBank != currentBank)
                {
                    currentBank = ramBank;
                    if (!TrySwitchBeggarMaxRamBank(protocol, ramBank))
                    {
                        throw new InvalidOperationException(T("error", "save_slot_summary_unavailable", "The device did not respond to the save-slot request."));
                    }
                }

                byte[] chunk = normalizedData.AsSpan(writeOffset, writeLength).ToArray();
                if (!protocol.TryWriteGbc((uint)(0xA000 + bankOffset), chunk, Timeout.Infinite))
                {
                    throw new InvalidOperationException(T("error", "save_slot_summary_unavailable", "The device did not respond to the save-slot request."));
                }

                writeOffset += writeLength;
                AdvanceMeasuredProgress(
                    writeLength,
                    1,
                    BuildProgressDetailText(
                        Tf("value", "beggar_max_save_slot", "MAX save slot #{0:000}", entry.EntrySlot + 1),
                        "progress_phase_write",
                        "Write"));
            }

            CompleteMeasuredProgress(operationTitle);
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
        finally
        {
            TrySetBeggarMaxRamEnabled(protocol, false);
        }
    }

    private void ClearBeggarMaxSave(WaterDeviceProtocol protocol, WaterCartEntry entry, int saveLengthBytes)
    {
        if (saveLengthBytes <= 0)
        {
            throw new InvalidOperationException(T("error", "save_slot_invalid", "The selected save slot is invalid."));
        }

        byte[] blankData = Enumerable.Repeat((byte)0xFF, saveLengthBytes).ToArray();
        WriteBeggarMaxSave(protocol, entry, saveLengthBytes, blankData, T("ui", "clear_save", "Clear Save"));
    }

    private static int[] ResolveBeggarMaxPhysicalBanks(WaterCartEntry entry, int transferLength)
    {
        const int bankSize = GameBoyRomHeaderService.RamBankSize;
        if (transferLength <= 0 || transferLength > entry.SaveLengthBytes ||
            entry.RamBankCount is < 1 or > BeggarMaxGameSramBankLimit ||
            entry.SaveLengthBytes > entry.RamBankCount * bankSize ||
            entry.SaveBankMap.Count < entry.RamBankCount)
        {
            return [];
        }

        // 菜单态通过 0x4000 选择 SRAM 的物理 bank。
        int[] banks = entry.SaveBankMap.Take(entry.RamBankCount).Select(bank => (int)bank).ToArray();
        if (banks.Any(bank => bank >= BeggarMaxSharedSaveBankStart + BeggarMaxSharedSaveBankCount) ||
            banks.Distinct().Count() != banks.Length)
        {
            return [];
        }

        return banks[..((transferLength + bankSize - 1) / bankSize)];
    }

    private static bool TryConfigureBeggarMaxGameMapping(WaterDeviceProtocol protocol, WaterCartEntry entry)
    {
        if (entry.RomOffsetBank < 0)
        {
            return false;
        }

        // 地址 0 的单游戏使用固件的默认映射。
        if (entry.RomOffsetBank == 0) return true;

        byte romBankLow = (byte)(entry.RomOffsetBank & 0xFF);
        byte romBankHigh = (byte)((entry.RomOffsetBank >> 8) & 0xFF);
        if (!protocol.TryWriteGbc(0x4000, [0x40], Timeout.Infinite) ||
            !protocol.TryWriteGbc(0xB000, [romBankLow], Timeout.Infinite) ||
            !protocol.TryWriteGbc(0xB000, [romBankHigh], Timeout.Infinite) ||
            !protocol.TryWriteGbc(0xB000, [entry.MbcType], Timeout.Infinite))
        {
            return false;
        }

        if (entry.RamBankCount <= 0 ||
            entry.RamBankCount > BeggarMaxGameSramBankLimit ||
            entry.SaveBankMap.Count < entry.RamBankCount)
        {
            return false;
        }

        byte[] ramMap = entry.SaveBankMap.Take(entry.RamBankCount).ToArray();
        int physicalBankLimit = BeggarMaxSharedSaveBankStart + BeggarMaxSharedSaveBankCount;
        if (ramMap.Any(bank => bank >= physicalBankLimit) || ramMap.Distinct().Count() != ramMap.Length)
        {
            return false;
        }

        if (!protocol.TryWriteGbc(0xB000, [0xFE], Timeout.Infinite))
        {
            return false;
        }

        foreach (byte bank in ramMap)
        {
            if (!protocol.TryWriteGbc(0xB000, [bank], Timeout.Infinite))
            {
                return false;
            }
        }

        return protocol.TryWriteGbc(0xB000, [0xFF], Timeout.Infinite);
    }

    private byte[] ReadLinearRomRangeFromDevice(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount,
        string label)
    {
        if (byteCount <= 0)
        {
            return [];
        }

        const int ReadChunkBytes = 4096;
        int totalUnits = Math.Max(1, (byteCount + ReadChunkBytes - 1) / ReadChunkBytes);
        BeginMeasuredProgress(T("ui", "export_rom", "Export ROM"), byteCount, totalUnits);
        try
        {
            byte[] data = new byte[byteCount];
            int bytesRead = 0;
            int reportedUnits = 0;
            string detail = BuildProgressDetailText(label, "progress_phase_read", "Read");
            void ReportRead(int length)
            {
                bytesRead += length;
                int completedUnits = Math.Min(totalUnits, (bytesRead + ReadChunkBytes - 1) / ReadChunkBytes);
                int deltaUnits = completedUnits - reportedUnits;
                reportedUnits = completedUnits;
                AdvanceMeasuredProgress(length, deltaUnits, detail);
            }
            bool directLinear = protocol.GbLinkGba is null &&
                (long)startAddress + byteCount <= ChisFlash10Image.CapacityBytes &&
                RomRangeReader.UsesDirectLinearGbaAddressing(currentScanResult, IsGbaSingleProfile(GetSelectedBurnProfileMode()));
            if (!RomRangeReader.TryReadGbaExport(currentScanResult, startAddress, data, protocol.TryReadRom,
                () => TryReadRomRangeForProgrammer(protocol, programmerKind, startAddress, data, onRead: ReportRead),
                ReportRead,
                allowDirectLinear: directLinear))
            {
                throw new InvalidOperationException(Tf("error", "read_save_range_failed",
                    "Failed to read save data at 0x{0:X6}.", startAddress + (uint)bytesRead));
            }

            CompleteMeasuredProgress(T("ui", "export_rom", "Export ROM"));
            return data;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    private byte[] ReadMappedGbaRomFromDevice(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        WaterCartEntry entry)
    {
        const int ReadChunkBytes = 4096;
        int logicalBucketCount = Math.Max(1, entry.LogicalBucketCount);
        byte[] romData = Enumerable.Repeat((byte)0xFF, logicalBucketCount * WaterCartScanner.BucketSizeBytes).ToArray();
        IReadOnlyList<int> physicalBuckets = entry.PhysicalBuckets;
        int bucketCount = Math.Min(logicalBucketCount, physicalBuckets.Count);
        long totalBytes = checked((long)bucketCount * WaterCartScanner.BucketSizeBytes);
        int totalUnits = Math.Max(1, (int)((totalBytes + ReadChunkBytes - 1) / ReadChunkBytes));

        BeginMeasuredProgress(T("ui", "export_rom", "Export ROM"), totalBytes, totalUnits);
        int selectedBucket = -1;
        try
        {
            byte[] bucketData = new byte[WaterCartScanner.BucketSizeBytes];
            for (int index = 0; index < bucketCount; index++)
            {
                int bucket = physicalBuckets[index];
                uint startAddress = checked((uint)(bucket * WaterCartScanner.BucketSizeBytes));
                string detail = BuildProgressDetailText($"ROM {bucket:00}", "progress_phase_read", "Read");
                if (!ReadRomRangeWithSelectedBucket(
                        protocol,
                        programmerKind,
                        startAddress,
                        bucketData,
                        ref selectedBucket,
                        onRead: count => AdvanceMeasuredProgress(count, Math.Max(1, (count + ReadChunkBytes - 1) / ReadChunkBytes), detail)))
                {
                    throw new InvalidOperationException(Tf(
                        "error",
                        "read_save_range_failed",
                        "Failed to read save data at 0x{0:X6}.",
                        startAddress));
                }

                Buffer.BlockCopy(bucketData, 0, romData, index * WaterCartScanner.BucketSizeBytes, bucketData.Length);
            }

            CompleteMeasuredProgress(T("ui", "export_rom", "Export ROM"));
            return romData;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
        finally
        {
            RestoreGbaBatchBank(protocol, selectedBucket, reportFailure: false);
        }
    }

    private byte[] ReadBeggarMaxRomFromDevice(
        WaterDeviceProtocol protocol,
        WaterCartEntry entry,
        uint startAddress,
        int readLengthBytes)
    {
        if (readLengthBytes <= 0)
        {
            return [];
        }

        if (protocol.GbLinkGbc is null && entry.RomOffsetBank >= 0 && !TryConfigureBeggarMaxGameMapping(protocol, entry))
        {
            throw new InvalidOperationException(T("error", "save_slot_summary_unavailable", "The device did not respond to the save-slot request."));
        }

        byte[] data = new byte[readLengthBytes];
        BeginMeasuredProgress(T("ui", "export_rom", "Export ROM"), readLengthBytes, Math.Max(1, (readLengthBytes + 4095) / 4096));
        try
        {
            int offset = 0;
            int currentBank = -1;
            while (offset < readLengthBytes)
            {
                int absoluteAddress = checked((int)startAddress + offset);
                int bank = absoluteAddress >> 14;
                int bankOffset = absoluteAddress & 0x3FFF;
                int chunkLength = Math.Min(4096, readLengthBytes - offset);
                chunkLength = Math.Min(chunkLength, 0x4000 - bankOffset);

                if (bank != currentBank)
                {
                    currentBank = bank;
                    if (!TrySwitchBeggarMaxRomBank(protocol, bank))
                    {
                        throw new InvalidOperationException(T("error", "beggar_max_read_sector_failed", "Failed to read the existing MAX flash sector image."));
                    }
                }

                byte[] chunk = new byte[chunkLength];
                int cartAddress = GetBeggarMaxBankBaseAddress(protocol, bank) + bankOffset;
                if (!protocol.TryReadGbc((uint)cartAddress, chunk, Timeout.Infinite))
                {
                    throw new InvalidOperationException(T("error", "beggar_max_read_sector_failed", "Failed to read the existing MAX flash sector image."));
                }

                Buffer.BlockCopy(chunk, 0, data, offset, chunkLength);
                offset += chunkLength;
                AdvanceMeasuredProgress(chunkLength, 1, BuildProgressDetailText($"ROM B{bank:X}", "progress_phase_read", "Read"));
            }

            CompleteMeasuredProgress(T("ui", "export_rom", "Export ROM"));
            return data;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    private static int GetTrimmedExportRomLength(byte[] romData, bool isGbc)
    {
        if (romData.Length <= 0)
        {
            return 0;
        }

        if (isGbc && romData.Length >= 0x150)
        {
            try
            {
                GameBoyRomMetadata metadata = GameBoyRomHeaderService.Read("export", romData);
                int targetLength = checked((int)Math.Min(int.MaxValue, metadata.EffectiveRomSizeBytes));
                if (targetLength > 0 && targetLength <= romData.Length)
                {
                    return targetLength;
                }
            }
            catch
            {
            }
        }

        const int minimumLength = 0x200;
        int lastNonPaddingIndex = -1;
        for (int i = romData.Length - 1; i >= 0; i--)
        {
            if (romData[i] != 0xFF)
            {
                lastNonPaddingIndex = i;
                break;
            }
        }

        if (lastNonPaddingIndex < 0)
        {
            return Math.Min(romData.Length, minimumLength);
        }

        int trimmedLength = Math.Max(minimumLength, lastNonPaddingIndex + 1);
        int remainder = trimmedLength % 0x10;
        if (remainder != 0)
        {
            trimmedLength += 0x10 - remainder;
        }

        return Math.Min(trimmedLength, romData.Length);
    }

    private static uint GetWaterLinkSaveSlotBaseAddress(int entrySlot)
    {
        return ((uint)entrySlot + 1u) * 0x40000u;
    }

    private void ImportWaterLinkSelectedSave(
        WaterDeviceProtocol protocol,
        int entrySlot,
        byte[] saveData)
    {
        if (entrySlot < 0 || entrySlot >= WaterSaveSlotSummaryInfo.SlotCount)
        {
            throw new InvalidOperationException(T("error", "save_slot_invalid", "The selected save slot is invalid."));
        }

        if (!TryReadWaterLinkSelectorState(protocol, out byte[] bank0CopySelect, out byte[] bank1CopySelect))
        {
            throw new InvalidOperationException(T(
                "error",
                "wl_selector_journal_direct_read_failed",
                "WL selector journal direct SPI read failed."));
        }

        uint slotBaseAddress = GetWaterLinkSaveSlotBaseAddress(entrySlot);
        bool bank0SelectB = entrySlot < bank0CopySelect.Length && bank0CopySelect[entrySlot] != 0;
        bool bank1SelectB = entrySlot < bank1CopySelect.Length && bank1CopySelect[entrySlot] != 0;
        uint bank0ActiveAddress = slotBaseAddress + (bank0SelectB ? 0x10000u : 0x00000u);
        uint bank1ActiveAddress = slotBaseAddress + (bank1SelectB ? 0x30000u : 0x20000u);
        uint[] blockAddresses =
        [
            slotBaseAddress + 0x00000u,
            slotBaseAddress + 0x10000u,
            slotBaseAddress + 0x20000u,
            slotBaseAddress + 0x30000u,
        ];
        int bank0WriteLength = Math.Min(saveData.Length, 0x10000);
        int bank1WriteLength = Math.Min(Math.Max(0, saveData.Length - 0x10000), 0x10000);
        long totalBytes = blockAddresses.Length * 0x10000L + bank0WriteLength + bank1WriteLength;
        int totalUnits = blockAddresses.Length + (bank0WriteLength > 0 ? 1 : 0) + (bank1WriteLength > 0 ? 1 : 0);
        string label = T("value", "save_slot_label", "save slot");

        BeginMeasuredProgress(T("ui", "import_save", "Import Save"), totalBytes, totalUnits);
        foreach (uint blockAddress in blockAddresses)
        {
            EraseSpiFlashBlock(protocol, blockAddress, label);
        }

        if (bank0WriteLength > 0)
        {
            WriteSpiFlashRange(protocol, bank0ActiveAddress, saveData.AsSpan(0, bank0WriteLength).ToArray(), label);
        }

        if (bank1WriteLength > 0)
        {
            WriteSpiFlashRange(protocol, bank1ActiveAddress, saveData.AsSpan(0x10000, bank1WriteLength).ToArray(), label);
        }

        CompleteMeasuredProgress(T("ui", "import_save", "Import Save"));
    }

    private void ClearWaterLinkSaveSlot(WaterDeviceProtocol protocol, int entrySlot)
    {
        if (entrySlot < 0 || entrySlot >= WaterSaveSlotSummaryInfo.SlotCount)
        {
            throw new InvalidOperationException(T("error", "save_slot_invalid", "The selected save slot is invalid."));
        }

        uint slotBaseAddress = GetWaterLinkSaveSlotBaseAddress(entrySlot);
        uint[] blockAddresses =
        [
            slotBaseAddress + 0x00000u,
            slotBaseAddress + 0x10000u,
            slotBaseAddress + 0x20000u,
            slotBaseAddress + 0x30000u,
        ];
        string label = T("value", "save_slot_label", "save slot");

        BeginMeasuredProgress(T("ui", "clear_save", "Clear Save"), blockAddresses.Length * 0x10000L, blockAddresses.Length);
        foreach (uint blockAddress in blockAddresses)
        {
            EraseSpiFlashBlock(protocol, blockAddress, label);
        }
        CompleteMeasuredProgress(T("ui", "clear_save", "Clear Save"));
    }

    private void EraseSpiFlashBlock(WaterDeviceProtocol protocol, uint blockAddress, string label)
    {
        if (!protocol.TryEraseSpiFlashBlock(blockAddress, Timeout.Infinite))
        {
            throw new InvalidOperationException(Tf(
                "error",
                "spi_flash_erase_failed",
                "Failed to erase SPI flash block at 0x{0:X6}.",
                blockAddress));
        }

        AdvanceMeasuredProgress(
            0x10000,
            1,
            BuildProgressDetailText(label, "progress_phase_erase", "Erase"));
    }

    private void WriteSpiFlashRange(WaterDeviceProtocol protocol, uint startAddress, byte[] data, string label)
    {
        const int SpiFlashWriteChunkBytes = 4096;
        int offset = 0;

        while (offset < data.Length)
        {
            int writeLength = Math.Min(SpiFlashWriteChunkBytes, data.Length - offset);
            byte[] chunk = data.AsSpan(offset, writeLength).ToArray();
            uint address = startAddress + (uint)offset;

            if (!protocol.TryWriteSpiFlash(address, chunk, Timeout.Infinite))
            {
                throw new InvalidOperationException(Tf(
                    "error",
                    "spi_flash_write_failed",
                    "Failed to write SPI flash data at 0x{0:X6}.",
                    address));
            }

            offset += writeLength;
            AdvanceMeasuredProgress(
                writeLength,
                offset >= data.Length ? 1 : 0,
                BuildProgressDetailText(label, "progress_phase_write", "Write"));
        }
    }

    private byte[] ReadRomRangeFromDevice(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount)
    {
        int selectedBucket = -1;
        return ReadRomRangeInWindow(protocol, programmerKind, startAddress, byteCount, ref selectedBucket);
    }

    private byte[] ReadRomRangeInWindow(WaterDeviceProtocol protocol, ProgrammerKind programmerKind,
        uint startAddress, int byteCount, ref int selectedBucket, CancellationToken cancellationToken = default,
        Action<int>? onRead = null)
    {
        byte[] data = new byte[byteCount];
        if (!ReadRomRangeWithSelectedBucket(protocol, programmerKind, startAddress, data, ref selectedBucket, onRead: onRead, cancellationToken: cancellationToken))
        {
            throw new InvalidOperationException(Tf(
                "error",
                "read_save_range_failed",
                "Failed to read save data at 0x{0:X6}.",
                startAddress));
        }

        return data;
    }

    private void ImportSelectedSaveToDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanSnapshot,
        SelectedSaveTargetInfo target,
        byte[] saveData,
        GbaRtcFooter? gbaRtc = null,
        Mbc3RtcFooter? mbc3Rtc = null,
        byte[]? extraGbcRtcFooter = null)
    {
        if (target.MenuAtSelection is not null)
        {
            TransferMenuSave(portName, programmerKind, target, saveData.Length, saveData);
            return;
        }
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        if (target.IsStandaloneGbc && protocol.GbLinkGbc is { } gbc)
        {
            gbc.TransferSave(saveData);
            return;
        }
        switch (target.Kind)
        {
            case SelectedSaveStorageKind.OfficialGba:
                OfficialGbaSaveTransfer.Import(protocol, target.OfficialGba!, saveData);
                break;
            case SelectedSaveStorageKind.OfficialGbc:
                OfficialGbcSaveTransfer.Import(protocol, target.OfficialGbc!, saveData, extraGbcRtcFooter, advanceRtc: true);
                break;
            case SelectedSaveStorageKind.BeggarChipRam:
            case SelectedSaveStorageKind.BeggarFram:
            case SelectedSaveStorageKind.BeggarFlash:
                TransferGbaNativeSave(protocol, target.Kind, saveData.Length, saveData, trackProgress: true);
                break;
            case SelectedSaveStorageKind.GbcPhysicalRam:
                TransferGbcPhysicalSave(protocol, target.SaveAddress, saveData.Length, saveData, trackProgress: true);
                break;
            case SelectedSaveStorageKind.WaterLinkLogicalSlot:
                {
                    ImportWaterLinkSelectedSave(protocol, target.EntrySlot, saveData);
                    break;
                }
            case SelectedSaveStorageKind.BeggarMaxRamSlot:
                {
                    WriteBeggarMaxSave(protocol, target.Entry, target.SaveLength, saveData, T("ui", "import_save", "Import Save"));
                    break;
                }
            case SelectedSaveStorageKind.BatterylessRomTail:
                {
                    ImportBatterylessSaveRegion(protocol, programmerKind, scanSnapshot.Geometry, target.SaveAddress, target.SaveLength, saveData);
                    break;
                }
            default:
                throw new InvalidOperationException(T(
                    "error",
                    "import_save_unsupported",
                    "Import Save is not available for the current save storage type yet."));
        }

        // 若导入文件携带了 RTC 尾标，在同一会话内按时间差同步卡带硬件 RTC（不会影响已写入的游戏存档）。
        if (gbaRtc is { } gba)
        {
            try
            {
                CartridgeRtcProtocol.WriteGbaRtc(protocol, gba, advance: true);
                AppendLog(T("client", "rtc_sync_gba_ok", "Synced GBA cartridge RTC from save footer."));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                AppendLog(Tf("client", "rtc_sync_gba_fail", "Save written, but syncing GBA RTC failed: {0}", ex.Message));
            }
        }
        else if (mbc3Rtc is { } mbc)
        {
            try
            {
                CartridgeRtcProtocol.WriteMbc3Rtc(protocol, mbc, advance: true);
                AppendLog(T("client", "rtc_sync_mbc3_ok", "Synced MBC3 cartridge RTC from save footer."));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                AppendLog(Tf("client", "rtc_sync_mbc3_fail", "Save written, but syncing MBC3 RTC failed: {0}", ex.Message));
            }
        }
    }

    private void ImportBatterylessSaveRegion(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        NorGeometryInfo geometry,
        uint saveAddress,
        int saveLength,
        byte[] saveData)
    {
        int sectorSize = geometry.SectorSizeBytes > 0
            ? geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;
        uint startSectorAddress = saveAddress / (uint)sectorSize * (uint)sectorSize;
        uint endAddress = saveAddress + (uint)saveLength - 1;
        uint endSectorAddress = endAddress / (uint)sectorSize * (uint)sectorSize;
        List<(uint Address, byte[] Data)> sectors = [];

        for (uint sectorAddress = startSectorAddress; sectorAddress <= endSectorAddress; sectorAddress += (uint)sectorSize)
        {
            byte[] sectorData = ReadRomRangeFromDevice(protocol, programmerKind, sectorAddress, sectorSize);

            uint overlapStart = Math.Max(sectorAddress, saveAddress);
            uint overlapEnd = Math.Min(sectorAddress + (uint)sectorSize - 1, endAddress);
            if (overlapStart <= overlapEnd)
            {
                int regionOffset = (int)(overlapStart - saveAddress);
                int sectorOffset = (int)(overlapStart - sectorAddress);
                int clearLength = (int)(overlapEnd - overlapStart + 1);
                Array.Fill(sectorData, (byte)0xFF, sectorOffset, clearLength);
                int copyLength = Math.Max(0, Math.Min((int)(overlapEnd - overlapStart + 1), saveData.Length - regionOffset));
                if (copyLength > 0)
                {
                    Buffer.BlockCopy(saveData, regionOffset, sectorData, sectorOffset, copyLength);
                }
            }

            sectors.Add((sectorAddress, sectorData));
            if (sectorAddress == endSectorAddress)
            {
                break;
            }
        }

        long totalBytes = sectors.Sum(item => CountRewriteSectorProgressWorkBytes(item.Data, geometry));
        int totalUnits = sectors.Sum(item => CountRewriteSectorProgressUnits(item.Data));
        BeginMeasuredProgress(T("ui", "import_save", "Import Save"), totalBytes, totalUnits);
        RewriteNorSectorBatch(
            protocol,
            sectors.Select((item, index) => (
                item.Address,
                item.Data,
                $"{T("value", "batteryless_save_label", "batteryless save")} S{index:00}"))
            .ToList(),
            geometry,
            programmerKind);
        CompleteMeasuredProgress(T("ui", "import_save", "Import Save"));
    }

    private void ClearBatterylessSaveRegion(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        NorGeometryInfo geometry,
        uint saveAddress,
        int saveLength)
    {
        int sectorSize = geometry.SectorSizeBytes > 0
            ? geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;
        uint startSectorAddress = saveAddress / (uint)sectorSize * (uint)sectorSize;
        uint endAddress = saveAddress + (uint)saveLength - 1;
        uint endSectorAddress = endAddress / (uint)sectorSize * (uint)sectorSize;
        List<(uint Address, byte[] Data)> sectors = [];

        for (uint sectorAddress = startSectorAddress; sectorAddress <= endSectorAddress; sectorAddress += (uint)sectorSize)
        {
            byte[] sectorData = new byte[sectorSize];
            if (!TryReadRomRangeForProgrammer(protocol, programmerKind, sectorAddress, sectorData))
            {
                throw new InvalidOperationException(Tf(
                    "error",
                    "read_save_range_failed",
                    "Failed to read save data at 0x{0:X6}.",
                    sectorAddress));
            }

            uint overlapStart = Math.Max(sectorAddress, saveAddress);
            uint overlapEnd = Math.Min(sectorAddress + (uint)sectorSize - 1, endAddress);
            if (overlapStart <= overlapEnd)
            {
                int clearOffset = (int)(overlapStart - sectorAddress);
                int clearLength = (int)(overlapEnd - overlapStart + 1);
                Array.Fill(sectorData, (byte)0xFF, clearOffset, clearLength);
            }

            sectors.Add((sectorAddress, sectorData));
            if (sectorAddress == endSectorAddress)
            {
                break;
            }
        }

        long totalBytes = sectors.Sum(item => CountRewriteSectorProgressWorkBytes(item.Data, geometry));
        int totalUnits = sectors.Sum(item => CountRewriteSectorProgressUnits(item.Data));
        BeginMeasuredProgress(T("ui", "clear_save", "Clear Save"), totalBytes, totalUnits);
        RewriteNorSectorBatch(
            protocol,
            sectors.Select((item, index) => (
                item.Address,
                item.Data,
                $"{T("value", "batteryless_save_label", "batteryless save")} S{index:00}"))
            .ToList(),
            geometry,
            programmerKind);
        CompleteMeasuredProgress(T("ui", "clear_save", "Clear Save"));
    }

    private void UpdateLocalSaveStateAfterClear(SelectedSaveTargetInfo target)
    {
        if (currentScanResult is null || target.Entry.EntrySlot < 0)
        {
            return;
        }

        switch (target.Kind)
        {
            case SelectedSaveStorageKind.WaterLinkLogicalSlot:
                currentScanResult.WaterLinkSaveDataByEntrySlot[target.Entry.EntrySlot] = false;
                currentScanResult.WaterLinkSaveStatusTextByEntrySlot[target.Entry.EntrySlot] =
                    BuildLocalSaveOccupancyText(target.SaveLength);
                break;
            case SelectedSaveStorageKind.BeggarMaxRamSlot:
                currentScanResult.LegacySaveDataByEntrySlot[target.Entry.EntrySlot] = false;
                currentScanResult.LegacySaveStatusTextByEntrySlot[target.Entry.EntrySlot] =
                    BuildBeggarMaxSaveOccupancyText(target.Entry, target.SaveLength);
                break;
            case SelectedSaveStorageKind.LegacyFlashSlot:
                currentScanResult.LegacySaveDataByEntrySlot[target.Entry.EntrySlot] = false;
                currentScanResult.LegacySaveStatusTextByEntrySlot[target.Entry.EntrySlot] =
                    BuildLocalSaveOccupancyText(GetLegacySaveSlotStorageLength(currentScanResult));
                break;
            case SelectedSaveStorageKind.BatterylessRomTail:
                currentScanResult.BatterylessSaveDataByEntrySlot[target.Entry.EntrySlot] = false;
                currentScanResult.BatterylessSaveStatusTextByEntrySlot[target.Entry.EntrySlot] =
                    BuildLocalSaveOccupancyText(target.SaveLength);
                break;
        }
    }

    private void UpdateLocalSaveStateAfterImport(SelectedSaveTargetInfo target, byte[] saveData)
    {
        if (currentScanResult is null || target.Entry.EntrySlot < 0)
        {
            return;
        }

        switch (target.Kind)
        {
            case SelectedSaveStorageKind.WaterLinkLogicalSlot:
                {
                    string occupancyText = BuildLocalSaveOccupancyText(target.SaveLength, saveData, out bool hasData);
                    currentScanResult.WaterLinkSaveDataByEntrySlot[target.Entry.EntrySlot] = hasData;
                    currentScanResult.WaterLinkSaveStatusTextByEntrySlot[target.Entry.EntrySlot] = occupancyText;
                    break;
                }
            case SelectedSaveStorageKind.BeggarMaxRamSlot:
                {
                    string occupancyText = BuildBeggarMaxSaveOccupancyText(target.Entry, target.SaveLength, saveData, out bool hasData);
                    currentScanResult.LegacySaveDataByEntrySlot[target.Entry.EntrySlot] = hasData;
                    currentScanResult.LegacySaveStatusTextByEntrySlot[target.Entry.EntrySlot] = occupancyText;
                    break;
                }
            case SelectedSaveStorageKind.LegacyFlashSlot:
                {
                    string occupancyText = BuildLocalSaveOccupancyText(
                        GetLegacySaveSlotStorageLength(currentScanResult),
                        saveData,
                        out bool hasData);
                    currentScanResult.LegacySaveDataByEntrySlot[target.Entry.EntrySlot] = hasData;
                    currentScanResult.LegacySaveStatusTextByEntrySlot[target.Entry.EntrySlot] = occupancyText;
                    break;
                }
            case SelectedSaveStorageKind.BatterylessRomTail:
                {
                    string occupancyText = BuildLocalSaveOccupancyText(target.SaveLength, saveData, out bool hasData);
                    currentScanResult.BatterylessSaveDataByEntrySlot[target.Entry.EntrySlot] = hasData;
                    currentScanResult.BatterylessSaveStatusTextByEntrySlot[target.Entry.EntrySlot] = occupancyText;
                    break;
                }
        }
    }

    private static int GetLegacySaveSlotStorageLength(WaterCartScanResult scanSnapshot)
    {
        return scanSnapshot.MenuConfig.Status.SectorSize > 0
            ? scanSnapshot.MenuConfig.Status.SectorSize
            : scanSnapshot.Geometry.SectorSizeBytes;
    }

    private string BuildLocalSaveOccupancyText(int storageLengthBytes, byte[]? importedData = null) =>
        BuildLocalSaveOccupancyText(storageLengthBytes, importedData, out _);

    private string BuildLocalSaveOccupancyText(int storageLengthBytes, byte[]? importedData, out bool hasAnyData)
    {
        hasAnyData = false;
        if (storageLengthBytes <= 0)
        {
            return string.Empty;
        }

        byte[] storageData = Enumerable.Repeat((byte)0xFF, storageLengthBytes).ToArray();
        if (importedData is not null && importedData.Length > 0)
        {
            Buffer.BlockCopy(importedData, 0, storageData, 0, Math.Min(importedData.Length, storageData.Length));
        }

        int chunkCount = Math.Max(1, (storageData.Length + SaveStatusChunkBytes - 1) / SaveStatusChunkBytes);
        bool[] occupiedChunks = new bool[chunkCount];
        for (int chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            int offset = chunkIndex * SaveStatusChunkBytes;
            int chunkLength = Math.Min(SaveStatusChunkBytes, storageData.Length - offset);
            bool occupied = !IsSaveStatusChunkEmpty(storageData.AsSpan(offset, chunkLength));
            occupiedChunks[chunkIndex] = occupied;
            hasAnyData |= occupied;
        }

        return FormatSaveOccupancyText(occupiedChunks);
    }

    private string BuildBeggarMaxSaveOccupancyText(WaterCartEntry entry, int slotLengthBytes, byte[]? slotData = null) =>
        BuildBeggarMaxSaveOccupancyText(entry, slotLengthBytes, slotData, out _);

    private string BuildBeggarMaxSaveOccupancyText(WaterCartEntry entry, int slotLengthBytes, byte[]? slotData, out bool hasAnyData)
    {
        const int BeggarMaxDisplayBytes = 0x20000;   // 64 KiB + 64 KiB

        hasAnyData = false;
        if (slotLengthBytes <= 0)
        {
            return string.Empty;
        }

        int[] ramBanks = ResolveBeggarMaxPhysicalBanks(entry, slotLengthBytes);
        if (ramBanks.Length == 0)
        {
            return string.Empty;
        }

        int effectiveSlotBytes = Math.Min(ramBanks.Length * GameBoyRomHeaderService.RamBankSize, Math.Max(slotLengthBytes, slotData?.Length ?? 0));
        byte[] storageData = Enumerable.Repeat((byte)0xFF, effectiveSlotBytes).ToArray();
        if (slotData is not null && slotData.Length > 0)
        {
            Buffer.BlockCopy(slotData, 0, storageData, 0, Math.Min(slotData.Length, storageData.Length));
        }

        bool[] occupiedChunks = new bool[BeggarMaxDisplayBytes / SaveStatusChunkBytes];
        int chunkCount = Math.Max(1, (storageData.Length + SaveStatusChunkBytes - 1) / SaveStatusChunkBytes);

        for (int chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            int offset = chunkIndex * SaveStatusChunkBytes;
            int chunkLength = Math.Min(SaveStatusChunkBytes, storageData.Length - offset);
            bool occupied = !IsSaveStatusChunkEmpty(storageData.AsSpan(offset, chunkLength));
            if (chunkIndex < occupiedChunks.Length)
            {
                occupiedChunks[chunkIndex] = occupied;
            }
            hasAnyData |= occupied;
        }

        if (!hasAnyData)
        {
            return T("value", "save_status_empty_slot", "Empty Slot");
        }

        return FormatSaveOccupancyText(occupiedChunks);
    }

    private static int GetSelectedSaveImportCapacityBytes(SelectedSaveTargetInfo target, WaterCartScanResult scanSnapshot)
    {
        if (target.MaximumTransferLength > 0) return target.MaximumTransferLength;
        return target.Kind switch
        {
            SelectedSaveStorageKind.WaterLinkLogicalSlot => 0x20000,
            SelectedSaveStorageKind.LegacyFlashSlot => scanSnapshot.MenuConfig.Status.SectorSize > 0
                ? scanSnapshot.MenuConfig.Status.SectorSize
                : target.SaveLength,
            SelectedSaveStorageKind.BatterylessRomTail => target.SaveLength,
            _ => target.SaveLength,
        };
    }

    private static int GetSelectedSaveAutomaticExportBytes(SelectedSaveTargetInfo target, int maximumLengthBytes) =>
        target.Kind switch
        {
            // 菜单按 SRAM bank 归档。完整导出槽内的存档区域也能保留导入过的第二个 bank。
            SelectedSaveStorageKind.LegacyFlashSlot => Math.Min(maximumLengthBytes, 0x20000),
            SelectedSaveStorageKind.BeggarFlash => Math.Min(maximumLengthBytes, 0x20000),
            SelectedSaveStorageKind.BeggarChipRam when target.EntrySlot >= 0 => maximumLengthBytes,
            _ => target.SaveLength,
        };

    private static int GetSelectedSaveMaximumExportBytes(SelectedSaveTargetInfo target, WaterCartScanResult scanSnapshot)
    {
        if (target.MaximumTransferLength > 0) return target.MaximumTransferLength;
        return target.Kind switch
        {
            SelectedSaveStorageKind.LegacyFlashSlot => scanSnapshot.MenuConfig.Status.SectorSize > 0
                ? scanSnapshot.MenuConfig.Status.SectorSize
                : scanSnapshot.Geometry.SectorSizeBytes > 0 ? scanSnapshot.Geometry.SectorSizeBytes : target.SaveLength,
            SelectedSaveStorageKind.BatterylessRomTail => target.SaveLength,
            _ => target.SaveLength,
        };
    }

    private bool TryResolveSelectedSaveTarget(out SelectedSaveTargetInfo? target, out string reason,
        bool forImport = false, bool resolveActiveChip = true)
    {
        target = null;
        reason = string.Empty;

        if (!EnsureSelectedPortHasActiveScan(out reason))
        {
            return false;
        }

        if (!EnsureCurrentScanCapacityValid(out reason))
        {
            return false;
        }

        if (!TryGetSelectedEntry(out WaterCartEntry? entry) || entry is null || entry.IsMenu)
        {
            reason = T("error", "save_action_requires_entry", "Please select a valid game entry first.");
            return false;
        }

        if (!TryGetSelectedProgrammerKind(out ProgrammerKind programmerKind, out reason))
        {
            return false;
        }

        WaterCartScanResult scanSnapshot = currentScanResult!;
        bool isWaterLinkSaveTarget = programmerKind == ProgrammerKind.WaterLink &&
            entry.EntrySlot is >= 0 and < WaterSaveSlotSummaryInfo.SlotCount;
        if (!isWaterLinkSaveTarget && !HasEntryAccessibleSave(entry, scanSnapshot))
        {
            reason = T("error", "save_not_available_for_entry", "The selected game does not currently have an accessible save slot.");
            return false;
        }

        if (programmerKind == ProgrammerKind.WaterLink)
        {
            if (entry.EntrySlot < 0)
            {
                reason = T("error", "save_slot_invalid", "The selected save slot is invalid.");
                return false;
            }

            target = new SelectedSaveTargetInfo
            {
                Entry = entry,
                Kind = SelectedSaveStorageKind.WaterLinkLogicalSlot,
                EntrySlot = entry.EntrySlot,
                SaveAddress = GetWaterLinkSaveSlotBaseAddress(entry.EntrySlot),
                SaveLength = 0x20000,
                SourceDescription = Tf("value", "waterlink_logical_slot", "WaterLink logical slot #{0:000}", entry.EntrySlot + 1),
                SupportsClear = true,
            };
            return true;
        }

        if (scanSnapshot.IsBeggarMaxGbcMode)
        {
            if (IsGbLinkSingleGbc(entry, scanSnapshot))
            {
                target = CreateGbcRamSaveTarget(entry.Title, 0, entry.SaveLengthBytes, "GB-Link SRAM", standalone: true);
                return true;
            }
            if (entry.EntrySlot < 0)
            {
                reason = T("error", "save_not_available_for_entry", "The selected game does not currently have an accessible save slot.");
                return false;
            }

            target = new SelectedSaveTargetInfo
            {
                Entry = entry,
                Kind = SelectedSaveStorageKind.BeggarMaxRamSlot,
                EntrySlot = entry.EntrySlot,
                SaveLength = entry.SaveLengthBytes,
                SourceDescription = entry.UsesSharedSave
                    ? ShellText("共享 SRAM（可能属于其他游戏）", "Shared SRAM (may contain another game's data)")
                    : Tf("value", "beggar_max_save_slot", "MAX save slot #{0:000}", entry.EntrySlot + 1),
                SupportsClear = true,
            };
            return true;
        }

        if (scanSnapshot.MenuConfig.IsDetected && scanSnapshot.MenuConfig.Status.BatteryPresent)
        {
            if (entry.SaveType is not > 0 || !entry.SaveIndex.HasValue)
            {
                reason = T("error", "save_not_available_for_entry", "The selected game does not currently have a menu-managed save slot.");
                return false;
            }

            target = MenuSaveTarget(entry, scanSnapshot, scanSnapshot.MenuConfig, forImport, resolveActiveChip);
            return true;
        }

        string? portName = GetSelectedPortName();
        if (string.IsNullOrWhiteSpace(portName))
        {
            reason = T("log", "select_port_first", "Please select a serial port first.");
            return false;
        }

        try
        {
            using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
            OpenProgrammerProtocol(protocol, programmerKind);
            if (!TryLocateBatterylessSaveRegion(protocol, programmerKind, entry, scanSnapshot.Geometry.DeviceSizeBytes, out uint saveAddress, out int saveLength))
            {
                reason = T("error", "batteryless_save_not_found", "No batteryless save area was found for the selected game.");
                return false;
            }

            target = new SelectedSaveTargetInfo
            {
                Entry = entry,
                Kind = SelectedSaveStorageKind.BatterylessRomTail,
                EntrySlot = entry.EntrySlot,
                SaveAddress = saveAddress,
                SaveLength = saveLength,
                SourceDescription = T("value", "batteryless_save_area", "Batteryless ROM-tail save area"),
                SupportsClear = true,
            };
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static int ResolveLegacySaveLengthBytes(WaterCartEntry entry)
    {
        return entry.SaveType switch
        {
            1 => 0x8000,
            2 => 0x10000,
            3 => 0x20000,
            _ => 0x10000,
        };
    }

    private bool IsGbLinkSingleGbc(WaterCartEntry entry, WaterCartScanResult scan) =>
        scan.IsBeggarMaxGbcMode && !scan.HasBeggarMaxDirectoryHeaders && entry.RomOffsetBank == 0 &&
        GetSelectedSerialPort()?.Module is Programmers.GbLinkProgrammer;

    private bool HasEntryAccessibleSave(WaterCartEntry entry, WaterCartScanResult scanSnapshot)
    {
        if (scanSnapshot.IsBeggarMaxGbcMode)
        {
            return (entry.EntrySlot >= 0 || IsGbLinkSingleGbc(entry, scanSnapshot)) &&
                entry.HasBattery &&
                entry.SaveLengthBytes > 0;
        }

        return !scanSnapshot.MenuConfig.Status.BatteryPresent || !IsEntrySaveTypeNone(entry);
    }

    private static bool IsEntrySaveTypeNone(WaterCartEntry entry)
    {
        if (entry.SaveType is byte saveType)
        {
            return saveType == 0;
        }

        return !string.IsNullOrWhiteSpace(entry.SaveTypeText) &&
            string.Equals(entry.SaveTypeText.Trim(), "NONE", StringComparison.OrdinalIgnoreCase);
    }

    private byte[] ReadBeggarChipSave(WaterDeviceProtocol protocol, int saveSizeBytes,
        CancellationToken cancellationToken = default, Action<int>? onChunk = null)
    {
        byte[] data = new byte[saveSizeBytes];
        int bankSizeBytes = 0x10000;
        int totalBanks = saveSizeBytes > bankSizeBytes ? 2 : 1;
        int offset = 0;

        try
        {
            for (int bank = 0; bank < totalBanks; bank++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TrySwitchBeggarSramBank(protocol, bank))
                {
                    throw new InvalidOperationException(Tf(
                        "error",
                        "export_chip_save_bank_switch_failed",
                        "Failed to switch to SRAM bank {0}.",
                        bank));
                }

                int currentBankSize = Math.Min(bankSizeBytes, saveSizeBytes - offset);
                byte[] bankData = new byte[currentBankSize];
                if (!protocol.TryReadRamRange(0, bankData, 4096, Timeout.Infinite, cancellationToken, onRead: onChunk))
                {
                    throw new InvalidOperationException(Tf(
                        "error",
                        "export_chip_save_ram_read_failed",
                        "Failed to read SRAM data from bank {0}.",
                        bank));
                }

                Buffer.BlockCopy(bankData, 0, data, offset, currentBankSize);
                offset += currentBankSize;
            }
        }
        finally
        {
            TrySwitchBeggarSramBank(protocol, 0);
        }

        return data;
    }

    private void WriteBeggarChipSave(WaterDeviceProtocol protocol, byte[] saveData, CancellationToken cancellationToken,
        Action<int>? onChunk = null)
    {
        const int BankSizeBytes = 0x10000;
        const int ChunkSizeBytes = 4096;
        int totalBanks = saveData.Length > BankSizeBytes ? 2 : 1;

        try
        {
            for (int bank = 0; bank < totalBanks; bank++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TrySwitchBeggarSramBank(protocol, bank))
                {
                    throw new InvalidOperationException(Tf(
                        "error",
                        "export_chip_save_bank_switch_failed",
                        "Failed to switch to SRAM bank {0}.",
                        bank));
                }

                int bankOffset = bank * BankSizeBytes;
                int currentBankSize = Math.Min(BankSizeBytes, saveData.Length - bankOffset);
                if (bank == 0 && currentBankSize > 2)
                    protocol.BankSaveRestore?.PrepareSaveImport(protocol, saveData.Length);
                for (int offset = 0; offset < currentBankSize; offset += ChunkSizeBytes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int writeLength = Math.Min(ChunkSizeBytes, currentBankSize - offset);
                    byte[] chunk = saveData.AsSpan(bankOffset + offset, writeLength).ToArray();
                    protocol.MarkWriteActivity();
                    if (!protocol.TryWriteRam((uint)offset, chunk, Timeout.Infinite))
                    {
                        throw new InvalidOperationException(Tf(
                            "error",
                            "import_chip_save_ram_write_failed",
                            "Failed to write SRAM data to bank {0} at offset 0x{1:X}.",
                            bank,
                            offset));
                    }

                    onChunk?.Invoke(writeLength);
                }
            }
        }
        finally
        {
            TrySwitchBeggarSramBank(protocol, 0);
        }
    }

    private static bool TrySwitchBeggarSramBank(WaterDeviceProtocol protocol, int bank, int timeoutMs = Timeout.Infinite)
    {
        if (!protocol.TryWriteRom(0x800000, BitConverter.GetBytes((ushort)(bank == 0 ? 0 : 1)), timeoutMs))
        {
            return false;
        }

        Thread.Sleep(100);
        return true;
    }

    private static string SanitizeSaveFileName(string title)
    {
        char[] invalidChars = Path.GetInvalidFileNameChars();
        char[] sanitized = title
            .Select(character => invalidChars.Contains(character) ? '_' : character)
            .ToArray();
        string result = new string(sanitized).Trim();
        return string.IsNullOrWhiteSpace(result) ? "chip_save" : result;
    }

    private string EmptyMenuDirectoryConfirmation(WaterCartEntry? headGame = null)
    {
        string message = ShellText(
            "现有目录和映射无法恢复游戏列表。继续将重建空目录，旧游戏不会出现在新菜单中。",
            "The current directory and mapping cannot restore the game list. Continue to rebuild an empty menu? Existing games will be absent from the new menu.");
        if (headGame is not null)
            message += "\n\n" + ShellText($"新菜单会覆盖头部游戏《{headGame.Title}》。",
                $"The new menu will overwrite the game in the head area: {headGame.Title}.");
        return message;
    }

    private string MaxSaveMigrationNotice(IReadOnlyList<WorkspaceListRow> rows)
    {
        if (GetSelectedBurnProfileMode() == BurnProfileMode.BeggarMaxLegacyFree)
            return ShellText("\n\n旧版按 8 KiB bank 保留碎片存档映射，每款游戏最多 64 KiB。",
                "\n\nLegacy mode preserves fragmented 8 KiB SRAM banks, up to 64 KiB per game.");
        string notice = ShellText("\n\n重建目录时，需搬移的存档会先备份到电脑，再写回连续 SRAM。",
            "\n\nSaves that need relocation will be backed up to the computer before being moved.");
        if (rows.Any(row => (row.PendingItem?.GameBoyEffectiveRamBankCount ?? row.CartEntry?.RamBankCount) > 8))
            notice += ShellText("\n本次包含 128 KiB 存档。请确认此卡已刷入支持 16 个 bank 的 MAX CPLD 固件。",
                "\nThis layout needs 128 KiB saves. Confirm this cartridge has the 16-bank MAX CPLD firmware.");
        return notice;
    }

    private WaterLinkMenuUpdatePlan BuildWaterLinkMenuUpdatePlan(
        WaterCartScanResult scanSnapshot,
        bool clearConfigArea = false,
        string? customMenuRomPath = null)
    {
        // WL 目录按固定布局编码。实机擦写仍使用原扫描结果中的物理扇区大小。
        int capacity = scanSnapshot.Geometry.DeviceSizeBytes;
        if (capacity <= 0 || scanSnapshot.Geometry.IsCfiWindowBlank)
        {
            int buckets = Math.Max((int)scanSnapshot.WlMapping.Header.BucketOwnerCount, WaterWlMappingCodec.MinimumBucketCount);
            buckets = Math.Max(buckets, scanSnapshot.Games.Select(game => game.EndBucket + 1).DefaultIfEmpty(0).Max());
            capacity = checked(buckets * WaterCartScanner.BucketSizeBytes);
        }
        scanSnapshot = scanSnapshot.WithWriteGeometry(capacity, WaterWlMappingCodec.SectorSize);
        byte[] menuRomBytes = LoadMenuRomForUpdate(customMenuRomPath, usesWlLayout: true, out string menuRomPath);

        if (clearConfigArea)
        {
            return BuildWaterLinkMenuUpdatePlanFromConfig(
                menuRomBytes,
                menuRomPath,
                BuildEmptyWaterLinkMenuConfig(),
                [], scanSnapshot.WlMapping is { IsDetected: true, Header.BucketOwnerCount: > 0 } mapping
                    ? mapping.Header.BucketOwnerCount : WaterWlMappingCodec.GetBucketCount(scanSnapshot.Geometry.DeviceSizeBytes),
                WaterWlMappingCodec.IsChimeraConfiguration(scanSnapshot));
        }

        bool rebuildFromMapping = !scanSnapshot.MenuConfig.IsDetected && scanSnapshot.WlMapping is { IsDetected: true, RecordCount: > 0 };
        if (rebuildFromMapping || CanRepairCurrentScan(out _))
        {
            WaterMagicRepairPlan repairPlan = rebuildFromMapping
                ? WaterMagicUpgradeBuilder.BuildRepairPlanFromMappingOnly(scanSnapshot)
                : WaterMagicUpgradeBuilder.BuildRepairPlan(scanSnapshot);
            byte[] headAreaImage = WaterMagicUpgradeBuilder.BuildHeadAreaImage(
                menuRomBytes,
                repairPlan.RepairedMenuConfig,
                repairPlan.ItemListSector,
                repairPlan.StatusSector,
                repairPlan.MappingSector);

            return new WaterLinkMenuUpdatePlan
            {
                MenuConfig = repairPlan.RepairedMenuConfig,
                HeadAreaImage = headAreaImage,
                MenuRomPath = menuRomPath,
                IsMetadataRepair = true,
                MappedBucketCount = repairPlan.RepairedRecords.Sum(record => record.LogicalBucketCount),
            };
        }

        if (CanUpgradeCurrentScan(out _))
        {
            WaterMenuConfigInfo migratedMenuConfig = WaterMagicUpgradeBuilder.BuildMigratedMenuConfig(
                scanSnapshot,
                out List<WaterCartEntry> droppedLegacyEntries,
                out List<WaterCartEntry> addedHeaderOnlyEntries);
            byte[] itemListSector = WaterMenuConfigCodec.BuildItemListSector(
                migratedMenuConfig.Items,
                migratedMenuConfig.Status.ItemListAddress,
                migratedMenuConfig.Status.SectorSize);
            byte[] statusSector = WaterMenuConfigCodec.BuildStatusSector(migratedMenuConfig.Status);
            List<WlRomMapRecordInfo> migratedRecords = BuildWlMappingRecordsFromMenuConfig(migratedMenuConfig);
            byte[] mappingSector = WaterMagicUpgradeBuilder.BuildMappingSector(migratedRecords,
                WaterWlMappingCodec.GetBucketCount(scanSnapshot.Geometry.DeviceSizeBytes),
                WaterWlMappingCodec.IsChimeraConfiguration(scanSnapshot));
            byte[] headAreaImage = WaterMagicUpgradeBuilder.BuildHeadAreaImage(
                menuRomBytes,
                migratedMenuConfig,
                itemListSector,
                statusSector,
                mappingSector);

            return new WaterLinkMenuUpdatePlan
            {
                MenuConfig = migratedMenuConfig,
                HeadAreaImage = headAreaImage,
                MenuRomPath = menuRomPath,
                IsLegacyMigration = true,
                DroppedLegacyEntries = droppedLegacyEntries,
                AddedHeaderOnlyEntries = addedHeaderOnlyEntries,
                MappedBucketCount = migratedRecords.Sum(record => record.LogicalBucketCount),
            };
        }

        if (scanSnapshot.MenuConfig.IsDetected)
        {
            List<MenuItemConfigInfo> clonedItems = scanSnapshot.MenuConfig.Items
                .OrderBy(item => item.Index)
                .Select(WaterMenuConfigCodec.Clone)
                .ToList();
            WaterMenuConfigInfo currentMenuConfig = new()
            {
                IsDetected = true,
                Status = WaterMagicUpgradeBuilder.NormalizeWlStatus(scanSnapshot.MenuConfig.Status),
            };
            currentMenuConfig.Items = WaterMenuConfigCodec.ReindexItems(
                clonedItems,
                currentMenuConfig.Status.ItemListAddress);

            List<WlRomMapRecordInfo> mappingRecords = scanSnapshot.WlMapping.IsDetected
                ? CloneWlMappingRecords(scanSnapshot.WlMapping.Records.OrderBy(record => record.EntrySlot))
                : BuildWlMappingRecordsFromMenuConfig(currentMenuConfig);

            return BuildWaterLinkMenuUpdatePlanFromConfig(
                menuRomBytes,
                menuRomPath,
                currentMenuConfig,
                mappingRecords, WaterWlMappingCodec.GetBucketCount(scanSnapshot.Geometry.DeviceSizeBytes),
                WaterWlMappingCodec.IsChimeraConfiguration(scanSnapshot));
        }

        if (scanSnapshot.WlMapping.IsDetected)
        {
            return BuildWaterLinkMenuUpdatePlanFromConfig(
                menuRomBytes,
                menuRomPath,
                BuildEmptyWaterLinkMenuConfig(),
                CloneWlMappingRecords(scanSnapshot.WlMapping.Records.OrderBy(record => record.EntrySlot)),
                WaterWlMappingCodec.GetBucketCount(scanSnapshot.Geometry.DeviceSizeBytes),
                WaterWlMappingCodec.IsChimeraConfiguration(scanSnapshot));
        }

        WaterMagicInstallPlan installPlan = WaterMagicUpgradeBuilder.BuildInstallPlan(menuRomBytes, scanSnapshot);
        return new WaterLinkMenuUpdatePlan
        {
            MenuConfig = installPlan.InstalledMenuConfig,
            HeadAreaImage = installPlan.HeadAreaImage,
            MenuRomPath = menuRomPath,
            MappedBucketCount = installPlan.InstalledMenuConfig.Items.Sum(item => item.CoveredBucketCount),
        };
    }

    private static WaterLinkMenuUpdatePlan BuildWaterLinkMenuUpdatePlanFromConfig(
        byte[] menuRomBytes,
        string menuRomPath,
        WaterMenuConfigInfo menuConfig,
        IReadOnlyList<WlRomMapRecordInfo> mappingRecords,
        int bucketCount,
        bool chimeraLayout)
    {
        byte[] currentItemListSector = WaterMenuConfigCodec.BuildItemListSector(
            menuConfig.Items,
            menuConfig.Status.ItemListAddress,
            menuConfig.Status.SectorSize);
        byte[] currentStatusSector = WaterMenuConfigCodec.BuildStatusSector(menuConfig.Status);
        byte[] currentMappingSector = WaterMagicUpgradeBuilder.BuildMappingSector(mappingRecords, bucketCount, chimeraLayout);
        byte[] currentHeadAreaImage = WaterMagicUpgradeBuilder.BuildHeadAreaImage(
            menuRomBytes,
            menuConfig,
            currentItemListSector,
            currentStatusSector,
            currentMappingSector);

        return new WaterLinkMenuUpdatePlan
        {
            MenuConfig = menuConfig,
            HeadAreaImage = currentHeadAreaImage,
            MenuRomPath = menuRomPath,
            MappedBucketCount = mappingRecords.Sum(record => record.LogicalBucketCount),
        };
    }

    private static WaterMenuConfigInfo BuildEmptyWaterLinkMenuConfig()
    {
        MenuFlashStatusInfo status = new()
        {
            StatusAddress = WaterMagicUpgradeBuilder.WlStatusOffset,
            SectorSize = WaterWlMappingCodec.SectorSize,
            Version = 0,
            BatteryPresent = false,
            LastBootMenuIndex = 0,
            LastBootSaveIndex = 0xFF,
            LastBootSaveType = 0,
            SramBankType = 0,
        };

        return new WaterMenuConfigInfo
        {
            IsDetected = true,
            Status = status,
            Items = [],
        };
    }

    private static List<WlRomMapRecordInfo> BuildWlMappingRecordsFromMenuConfig(WaterMenuConfigInfo menuConfig)
    {
        return menuConfig.Items
            .OrderBy(item => item.Index)
            .Select(item => new WlRomMapRecordInfo
            {
                EntrySlot = item.Index,
                LogicalBucketCount = item.CoveredBucketCount,
                PhysicalBuckets = Enumerable.Range(item.StartBucket, item.CoveredBucketCount).ToList(),
            })
            .ToList();
    }

    private static List<WlRomMapRecordInfo> CloneWlMappingRecords(IEnumerable<WlRomMapRecordInfo> records)
    {
        return records
            .Select(record => new WlRomMapRecordInfo
            {
                EntrySlot = record.EntrySlot,
                LogicalBucketCount = record.LogicalBucketCount,
                PhysicalBuckets = record.PhysicalBuckets.ToList(),
            })
            .ToList();
    }

    private LegacyMenuUpdatePlan BuildLegacyMenuUpdatePlan(WaterCartScanResult scanSnapshot, string? customMenuRomPath = null)
    {
        byte[] menuRomBytes = LoadMenuRomForUpdate(customMenuRomPath, usesWlLayout: false, out string menuRomPath);

        if (!scanSnapshot.MenuConfig.IsDetected)
        {
            int sector = scanSnapshot.Geometry.SectorSizeBytes > 0 ? scanSnapshot.Geometry.SectorSizeBytes : WaterWlMappingCodec.SectorSize;
            var install = WaterLegacyMenuRepairBuilder.BuildInstallPlan(menuRomBytes,
                scanSnapshot.WithWriteGeometry(scanSnapshot.Geometry.DeviceSizeBytes, sector),
                IsBatteryPresentForSelectedMode(GetSelectedBurnProfileMode()));
            return new LegacyMenuUpdatePlan
            {
                MenuConfig = install.InstalledMenuConfig, HeadAreaImage = install.HeadAreaImage,
                MenuRomPath = menuRomPath, LayoutSource = install.LayoutSource,
                SupportsCovers = GbaMenuRomService.SupportsCovers(menuRomBytes),
            };
        }

        List<MenuItemConfigInfo> clonedItems = scanSnapshot.MenuConfig.Items
            .OrderBy(item => item.Index)
            .Select(WaterMenuConfigCodec.Clone)
            .ToList();
        MenuFlashStatusInfo status = CreateWorkspaceStatusForBurn(scanSnapshot.MenuConfig.Status, GetSelectedBurnProfileMode());
        WaterMenuConfigInfo currentMenuConfig = new()
        {
            IsDetected = true,
            Status = status,
            Items = WaterMenuConfigCodec.ReindexItems(clonedItems, status.ItemListAddress),
        };
        byte[] itemListSector = WaterMenuConfigCodec.BuildItemListSector(
            currentMenuConfig.Items,
            currentMenuConfig.Status.ItemListAddress,
            currentMenuConfig.Status.SectorSize);
        byte[] statusSector = WaterMenuConfigCodec.BuildStatusSector(currentMenuConfig.Status);
        byte[] headAreaImage = WaterLegacyMenuRepairBuilder.BuildHeadAreaImage(
            menuRomBytes,
            currentMenuConfig,
            itemListSector,
            statusSector);

        return new LegacyMenuUpdatePlan
        {
            MenuConfig = currentMenuConfig,
            HeadAreaImage = headAreaImage,
            MenuRomPath = menuRomPath,
            LayoutSource = "current-menu-config",
            SupportsCovers = GbaMenuRomService.SupportsCovers(menuRomBytes),
        };
    }

    private byte[] LoadMenuRomForUpdate(string? customMenuRomPath, bool usesWlLayout, out string menuRomPath)
    {
        if (string.IsNullOrWhiteSpace(customMenuRomPath))
        {
            return LoadSelectedGbaMenuRom(usesWlLayout, out menuRomPath);
        }

        menuRomPath = Path.GetFullPath(customMenuRomPath);
        byte[] menuRomBytes = File.ReadAllBytes(menuRomPath);
        if (!WaterCartScanner.HasValidGbaHeader(menuRomBytes))
        {
            throw new InvalidOperationException(T(
                "error",
                "replace_menu_file_invalid_gba",
                "The selected file does not have a valid GBA ROM header."));
        }

        bool supportsCovers = GbaMenuRomService.SupportsCovers(menuRomBytes);
        if (supportsCovers)
        {
            menuRomBytes = GbaMenuRomService.PrepareCoverMenuRom(menuRomBytes);
        }

        return menuRomBytes;
    }

    private byte[] UpdateWaterLinkMenuOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanResult,
        WaterLinkMenuUpdatePlan updatePlan,
        string? operationTitle = null,
        bool preserveCurrentBackground = false,
        bool preserveCurrentCovers = false,
        bool rewriteFullHeadArea = true)
    {
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        byte[] headAreaImage = updatePlan.HeadAreaImage.ToArray();
        if (preserveCurrentBackground && scanResult.MenuConfig.IsDetected)
        {
            PreserveCurrentMenuBackground(protocol, programmerKind, scanResult, headAreaImage, targetUsesWlLayout: true);
        }

        if (preserveCurrentCovers)
        {
            PreserveCurrentGbaMenuCovers(protocol, programmerKind, scanResult, headAreaImage);
        }

        string progressTitle = operationTitle ?? T("ui", "update_menu", "Update Menu");
        string magicHeadAreaLabel = T("value", "magic_head_area_label", "Magic head 4MiB");
        List<WaterNorWriteSegment> segments = rewriteFullHeadArea
            ? BuildMenuHeadWriteSegments(headAreaImage, updatePlan.MenuConfig.Status, true, magicHeadAreaLabel)
            : BuildWaterLinkInheritedMenuWriteSegments(headAreaImage, updatePlan.MenuConfig);

        BeginMeasuredProgress(
            progressTitle,
            segments.Sum(segment => CountSegmentProgressWorkBytes(segment, scanResult.Geometry)),
            segments.Sum(segment => CountSegmentProgressUnits(segment, scanResult.Geometry)));
        AppendLog(Tf("log", "use_magic_menu_rom", "Use magic menu ROM: {0}", updatePlan.MenuRomPath));

        foreach (WaterNorWriteSegment segment in segments)
        {
            AppendLog(Tf(
                "log",
                "rewrite_head_segment",
                "Rewrite range: 0x{0:X6}-0x{1:X6} | {2}",
                segment.StartAddress,
                segment.StartAddress + (uint)segment.Data.Length - 1,
                segment.Label));
        }

        int sectorSize = scanResult.Geometry.SectorSizeBytes > 0
            ? scanResult.Geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;
        List<(uint Address, byte[] Data, string Label)> sectorBatch = [];
        foreach (WaterNorWriteSegment segment in segments)
        {
            sectorBatch.AddRange(BuildNorSectorWriteBatch(segment.StartAddress, segment.Data, sectorSize, segment.Label));
        }

        RewriteNorSectorBatch(protocol, sectorBatch, scanResult.Geometry, programmerKind);
        CompleteGbaRomProgress(protocol);
        return headAreaImage;
    }

    private void PreserveCurrentGbaMenuCovers(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanResult,
        byte[] targetHeadAreaImage,
        byte[]? originalHead = null)
    {
        if (!scanResult.IsUniversalGbaMenuDetected ||
            !scanResult.GbaMenuFirstScreenPreview.IsDetected ||
            !GbaMenuRomService.SupportsCovers(targetHeadAreaImage))
        {
            return;
        }

        int menuAreaLength = scanResult.MenuConfig.Status.ItemListAddress;
        if (menuAreaLength <= 0 || menuAreaLength > WaterCartScanner.BucketSizeBytes)
        {
            throw new InvalidOperationException(T(
                "error",
                "preserve_menu_covers_source_range_invalid",
                "The current NS menu area length is invalid. The menu update was canceled to avoid losing covers."));
        }

        byte[] currentMenuArea = originalHead?.AsSpan(0, menuAreaLength).ToArray()
            ?? ReadRomRangeFromDevice(protocol, programmerKind, 0, menuAreaLength);
        if (!GbaMenuFirstScreenPreviewCodec.TryCopyCoverPack(
                currentMenuArea,
                targetHeadAreaImage,
                out int coverCount,
                out int copiedBytes))
        {
            throw new InvalidOperationException(T(
                "error",
                "preserve_menu_covers_failed",
                "The current NS menu cover pack could not be preserved or does not fit in the updated menu. The update was canceled before erasing the menu."));
        }

        AppendLog(Tf(
            "log",
            "preserve_menu_covers_done",
            "Preserved the current NS menu cover pack: {0} cover(s), {1} bytes.",
            coverCount,
            copiedBytes));
    }

    private List<WaterNorWriteSegment> BuildWaterLinkInheritedMenuWriteSegments(
        byte[] headAreaImage,
        WaterMenuConfigInfo menuConfig,
        bool includeWlMapping = true)
    {
        int sectorSize = menuConfig.Status.SectorSize > 0
            ? menuConfig.Status.SectorSize
            : WaterWlMappingCodec.SectorSize;
        int itemListAddress = menuConfig.Status.ItemListAddress;
        int statusAddress = menuConfig.Status.StatusAddress;

        if (itemListAddress <= 0 ||
            itemListAddress % sectorSize != 0 ||
            itemListAddress + sectorSize > headAreaImage.Length ||
            statusAddress <= 0 ||
            statusAddress % sectorSize != 0 ||
            statusAddress + sectorSize > headAreaImage.Length ||
            (includeWlMapping && WaterWlMappingCodec.Offset + sectorSize > headAreaImage.Length))
        {
            throw new InvalidOperationException(T(
                "error",
                "magic_metadata_range_invalid",
                "Magic metadata target range is invalid."));
        }

        List<WaterNorWriteSegment> segments =
        [
            new WaterNorWriteSegment
            {
                StartAddress = 0,
                Data = headAreaImage.AsSpan(0, itemListAddress).ToArray(),
                Label = T("value", "magic_menu_area_label", "Magic menu area"),
            },
            new WaterNorWriteSegment
            {
                StartAddress = (uint)itemListAddress,
                Data = headAreaImage.AsSpan(itemListAddress, sectorSize).ToArray(),
                Label = T("value", "itemlist_label", "itemlist"),
            },
            new WaterNorWriteSegment
            {
                StartAddress = (uint)statusAddress,
                Data = headAreaImage.AsSpan(statusAddress, sectorSize).ToArray(),
                Label = T("value", "status_label", "status"),
            },
        ];
        if (includeWlMapping)
        {
            segments.Add(new WaterNorWriteSegment
            {
                StartAddress = (uint)WaterWlMappingCodec.Offset,
                Data = headAreaImage.AsSpan(WaterWlMappingCodec.Offset, sectorSize).ToArray(),
                Label = T("value", "wl_mapping_label", "WL mapping"),
            });
        }
        return segments;
    }

    private byte[] UpdateLegacyMenuOnDevice(string portName, ProgrammerKind programmerKind, WaterCartScanResult scanResult, LegacyMenuUpdatePlan updatePlan)
    {
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        byte[] headAreaImage = updatePlan.HeadAreaImage.ToArray();
        if (updatePlan.SupportsCovers)
        {
            PreserveCurrentGbaMenuCovers(protocol, programmerKind, scanResult, headAreaImage);
        }
        else if (!scanResult.IsUniversalGbaMenuDetected)
        {
            PreserveCurrentMenuBackground(protocol, programmerKind, scanResult, headAreaImage, targetUsesWlLayout: false);
        }

        string legacyHeadAreaLabel = T("value", "gba_menu_head_area_label", "GBA menu head 4MiB");
        BeginMeasuredProgress(
            T("ui", "update_menu", "Update Menu"),
            CountMenuHeadWriteWorkBytes(headAreaImage, scanResult.Geometry, updatePlan.MenuConfig.Status, false, legacyHeadAreaLabel),
            CountMenuHeadWriteUnits(headAreaImage, scanResult.Geometry, updatePlan.MenuConfig.Status, false, legacyHeadAreaLabel));
        AppendLog(Tf("log", "use_gba_menu_rom", "Use GBA menu ROM: {0}", updatePlan.MenuRomPath));
        RewriteMenuHeadArea(protocol, programmerKind, scanResult.Geometry, headAreaImage, updatePlan.MenuConfig.Status, false, legacyHeadAreaLabel);
        CompleteGbaRomProgress(protocol);
        return headAreaImage;
    }

    private void UpdateMenuBackgroundOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanResult,
        byte[] bitmapData,
        byte[] paletteData)
    {
        var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        using var edit = new LegacyCoverBankWindow.Edit(legacyCoverWindow, protocol, default);
        int selectedBucket = OpenProgrammerProtocol(protocol, programmerKind, coverScan: scanResult, coverCancellation: edit.Cancellation);

        int menuAreaLength = scanResult.MenuConfig.Status.ItemListAddress;
        if (menuAreaLength <= 0 || menuAreaLength > WaterCartScanner.BucketSizeBytes)
        {
            throw new InvalidOperationException(T(
                "error",
                "update_menu_background_source_range_invalid",
                "Current menu area length is invalid, so the existing background cannot be preserved during Update Menu."));
        }

        bool inheritedWindow = selectedBucket == 0;
        byte[] currentMenuArea = ReadRomRangeInWindow(protocol, programmerKind, 0, menuAreaLength, ref selectedBucket, edit.Cancellation.Token);
        if (inheritedWindow && !GbaMenuFirstScreenPreviewCodec.MatchesMenuHeader(currentMenuArea, scanResult))
            throw WaterMenuConfigCodec.DirectoryChanged();
        if (!TryResolveMenuBackgroundRegion(currentMenuArea, UsesWlMode(scanResult), out int backgroundOffset))
        {
            throw new InvalidOperationException(T(
                "error",
                "update_menu_current_background_not_found",
                "Could not locate the current menu background on the cart. Update Menu was cancelled to avoid overwriting it."));
        }

        int paletteOffset = backgroundOffset + bitmapData.Length;
        if (paletteOffset + paletteData.Length > currentMenuArea.Length)
        {
            throw new InvalidOperationException(T(
                "error",
                "update_menu_bundled_background_not_found",
                "Could not locate the bundled menu background region. Update Menu was cancelled to avoid overwriting the current background."));
        }

        Buffer.BlockCopy(bitmapData, 0, currentMenuArea, backgroundOffset, bitmapData.Length);
        Buffer.BlockCopy(paletteData, 0, currentMenuArea, paletteOffset, paletteData.Length);

        int sectorSize = scanResult.Geometry.SectorSizeBytes > 0
            ? scanResult.Geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;
        int rewriteStart = (backgroundOffset / sectorSize) * sectorSize;
        int rewriteEnd = AlignUpToBoundary(backgroundOffset + MenuBackgroundRegionLengthBytes, sectorSize);
        if (rewriteStart < 0 || rewriteEnd > currentMenuArea.Length)
        {
            throw new InvalidOperationException(T(
                "error",
                "update_menu_current_background_not_found",
                "Could not locate the current menu background on the cart. Update Menu was cancelled to avoid overwriting it."));
        }
        int rewriteLength = rewriteEnd - rewriteStart;
        byte[] rewriteRange = currentMenuArea.AsSpan(rewriteStart, rewriteLength).ToArray();

        AppendLog(Tf(
            "log",
            "update_menu_background_write_range",
            "Rewrite menu background range: 0x{0:X6}-0x{1:X6}",
            rewriteStart,
            rewriteStart + rewriteLength - 1));

        string menuBackgroundLabel = T("value", "menu_background_label", "menu background");
        BeginMeasuredProgress(
            T("ui", "update_menu_background", "Update Background"),
            CountRewriteRangeProgressWorkBytes(rewriteRange, scanResult.Geometry),
            CountRewriteRangeProgressUnits(rewriteRange, scanResult.Geometry));
        RewriteNorRange(protocol, (uint)rewriteStart, rewriteRange, scanResult.Geometry, menuBackgroundLabel, programmerKind,
            selectedBucket, edit.Cancellation.Token);
        CompleteGbaRomProgress(protocol);
        if (selectedBucket == 0) edit.CompletedMenu = scanResult;
    }

    private (byte[] MenuArea, List<MenuItemConfigInfo> Items) UpdateGbaMenuCoversOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanResult,
        IReadOnlyList<MenuItemConfigInfo> items,
        byte[]? packData)
    {
        var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        using var edit = new LegacyCoverBankWindow.Edit(legacyCoverWindow, protocol, default);
        int bucket = OpenProgrammerProtocol(protocol, programmerKind, coverScan: scanResult,
            coverCancellation: programmerKind == ProgrammerKind.BeggarLegacy ? edit.Cancellation : null);
        var result = WriteGbaCoverSectors(protocol, programmerKind, scanResult, items, packData, bucket, edit.Cancellation.Token);
        if (programmerKind == ProgrammerKind.BeggarLegacy) edit.CompletedMenu = scanResult;
        return result;
    }

    private (byte[] MenuArea, List<MenuItemConfigInfo> Items) WriteGbaCoverSectors(WaterDeviceProtocol protocol, ProgrammerKind programmerKind,
        WaterCartScanResult scanResult, IReadOnlyList<MenuItemConfigInfo> items, byte[]? packData,
        int selectedBucket, CancellationToken cancellationToken)
    {
        int menuAreaLength = scanResult.MenuConfig.Status.ItemListAddress;
        int packOffset = scanResult.GbaMenuFirstScreenPreview.PackOffset;
        int allocatedPackSize = scanResult.GbaMenuFirstScreenPreview.PackSize;
        const int trailerSize = 16;
        const int trailerOffset = 0x0AFFF0;
        if (menuAreaLength <= trailerOffset + trailerSize ||
            (long)menuAreaLength + scanResult.MenuConfig.Status.SectorSize > WaterCartScanner.BucketSizeBytes ||
            packOffset < 0 || allocatedPackSize != trailerOffset - packOffset ||
            allocatedPackSize <= 0)
        {
            throw new InvalidOperationException(T("error", "cover_pack_layout_invalid", "The current cover pack layout is invalid."));
        }

        cancellationToken.ThrowIfCancellationRequested();
        byte[] currentMenuArea = ReadRomRangeInWindow(protocol, programmerKind, 0, menuAreaLength, ref selectedBucket, cancellationToken);
        // 使用本来就要读取的菜单数据识别窗口，串口重开后不凭旧布局向游戏区擦写。
        bool legacyCover = programmerKind == ProgrammerKind.BeggarLegacy && protocol.IdentifiedProgrammer is null;
        if (legacyCover &&
            !GbaMenuFirstScreenPreviewCodec.MatchesCoverWindow(currentMenuArea, scanResult))
            throw new InvalidOperationException(T("error", "cover_pack_layout_invalid", "The current cover pack layout is invalid."));
        int sectorSize = scanResult.Geometry.SectorSizeBytes > 0
            ? scanResult.Geometry.SectorSizeBytes : WaterWlMappingCodec.SectorSize;
        List<(uint Address, byte[] Data, string Label)> sectors = [];
        if (packData is not null)
        {
            int offset = ResolveCoverPackOffset(currentMenuArea, packOffset, packData.Length, trailerOffset);
            int clearStart = Math.Min(packOffset, offset);
            Array.Clear(currentMenuArea, clearStart, trailerOffset - clearStart);
            packData.CopyTo(currentMenuArea, offset);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(currentMenuArea.AsSpan(trailerOffset + 8), offset);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(currentMenuArea.AsSpan(trailerOffset + 12), trailerOffset - offset);
            int start = AlignDown(clearStart, sectorSize);
            int end = Math.Min(menuAreaLength, AlignUpToBoundary(trailerOffset + trailerSize, sectorSize));
            sectors.AddRange(BuildNorSectorWriteBatch((uint)start, currentMenuArea[start..end], sectorSize,
                T("value", "menu_cover_pack_label", "menu cover pack")));
        }

        var original = scanResult.MenuConfig.Items;
        var updatedItems = items.Select(WaterMenuConfigCodec.Clone).ToList();
        if (items.Count != original.Count) throw new InvalidDataException(T("error", "cover_pack_layout_invalid", "The current cover pack layout is invalid."));
        if (items.Where((item, i) => item.Title != original[i].Title || item.CoverIndex != original[i].CoverIndex ||
            item.CoverFlags != original[i].CoverFlags).Any())
        {
            // 游戏表是读改写输入：保留当前卡的存档槽、隐藏组、保留字节和扇区剩余内容。
            byte[] raw = ReadRomRangeInWindow(protocol, programmerKind, (uint)menuAreaLength,
                scanResult.MenuConfig.Status.SectorSize, ref selectedBucket, cancellationToken);
            updatedItems = WaterMenuConfigCodec.ReadEditDirectory(raw, menuAreaLength, original);
            for (int i = 0; i < items.Count; i++)
            {
                int pos = i * WaterMenuConfigCodec.EntrySize;
                var prior = original[i];
                var live = updatedItems[i];
                var edit = items[i];
                if (edit.Title != prior.Title)
                    WaterMenuConfigCodec.EditTitle(raw.AsSpan(pos), live, edit.Title);
                if (edit.CoverIndex != prior.CoverIndex) raw[pos + 10] = live.CoverIndex = edit.CoverIndex;
                if (edit.CoverFlags != prior.CoverFlags) raw[pos + 11] = live.CoverFlags = edit.CoverFlags;
            }
            sectors.Add(((uint)menuAreaLength, raw, T("value", "itemlist_label", "itemlist")));
        }

        BeginMeasuredProgress(
            T("ui", "save_cover_changes", "Save Covers"),
            sectors.Sum(sector => CountRewriteSectorProgressWorkBytes(sector.Data, scanResult.Geometry)),
            sectors.Sum(sector => CountRewriteSectorProgressUnits(sector.Data)));
        RewriteNorSectorBatch(protocol, sectors, scanResult.Geometry, programmerKind,
            cancellationToken: cancellationToken, selectedBucket: legacyCover ? selectedBucket : -1);
        CompleteGbaRomProgress(protocol);
        return (currentMenuArea, updatedItems);
    }

    private int ResolveCoverPackOffset(
        byte[] currentMenuArea,
        int currentPackOffset,
        int packLength,
        int trailerOffset)
    {
        int candidate = AlignDown(trailerOffset - packLength, 4);
        if (candidate < 0 || candidate + packLength > trailerOffset)
        {
            throw new InvalidOperationException(Tf(
                "error",
                "cover_pack_too_large",
                "The rebuilt cover pack is too large: {0} bytes, available {1} bytes.",
                packLength,
                Math.Max(0, trailerOffset - currentPackOffset)));
        }

        // A pack may grow into the erased gap before the old pack. Never overwrite
        // menu code or data if that gap is not actually erased on the device.
        if (candidate < currentPackOffset &&
            !IsErasedCoverGap(currentMenuArea.AsSpan(candidate, currentPackOffset - candidate)))
        {
            int available = Math.Max(0, trailerOffset - currentPackOffset);
            throw new InvalidOperationException(Tf(
                "error",
                "cover_pack_too_large",
                "The rebuilt cover pack is too large: {0} bytes, available {1} bytes.",
                packLength,
                available));
        }

        return candidate;
    }

    private static bool IsErasedCoverGap(ReadOnlySpan<byte> gap)
    {
        foreach (byte value in gap)
        {
            // The original prepared image uses 0xFF; previous cover updates
            // clear the old slot to 0x00. Both are safe filler values here.
            if (value != 0xFF && value != 0x00)
            {
                return false;
            }
        }

        return true;
    }

    private static int AlignDown(int value, int alignment) => value / alignment * alignment;

    private void PreserveCurrentMenuBackground(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanResult,
        byte[] targetHeadAreaImage,
        bool targetUsesWlLayout,
        byte[]? originalHead = null)
    {
        int currentMenuAreaLength = scanResult.MenuConfig.Status.ItemListAddress;
        if (currentMenuAreaLength <= 0 || currentMenuAreaLength > WaterCartScanner.BucketSizeBytes)
        {
            throw new InvalidOperationException(T(
                "error",
                "update_menu_background_source_range_invalid",
                "Current menu area length is invalid, so the existing background cannot be preserved during Update Menu."));
        }

        byte[] currentMenuArea = originalHead?.AsSpan(0, currentMenuAreaLength).ToArray()
            ?? ReadRomRangeFromDevice(protocol, programmerKind, 0, currentMenuAreaLength);
        if (!TryResolveMenuBackgroundRegion(currentMenuArea, UsesWlMode(scanResult), out int sourceBackgroundOffset))
        {
            throw new InvalidOperationException(T(
                "error",
                "update_menu_current_background_not_found",
                "Could not locate the current menu background on the cart. Update Menu was cancelled to avoid overwriting it."));
        }

        if (!TryResolveMenuBackgroundRegion(targetHeadAreaImage, targetUsesWlLayout, out int targetBackgroundOffset))
        {
            throw new InvalidOperationException(T(
                "error",
                "update_menu_bundled_background_not_found",
                "Could not locate the bundled menu background region. Update Menu was cancelled to avoid overwriting the current background."));
        }

        Buffer.BlockCopy(
            currentMenuArea,
            sourceBackgroundOffset,
            targetHeadAreaImage,
            targetBackgroundOffset,
            MenuBackgroundRegionLengthBytes);

        AppendLog(Tf(
            "log",
            "update_menu_preserve_background",
            "Preserve the current menu background: source 0x{0:X6}-0x{1:X6} -> target 0x{2:X6}-0x{3:X6}.",
            sourceBackgroundOffset,
            sourceBackgroundOffset + MenuBackgroundRegionLengthBytes - 1,
            targetBackgroundOffset,
            targetBackgroundOffset + MenuBackgroundRegionLengthBytes - 1));
    }

    private static int AlignUpToBoundary(int value, int alignment)
    {
        if (alignment <= 0)
        {
            return value;
        }

        int remainder = value % alignment;
        return remainder == 0
            ? value
            : value + (alignment - remainder);
    }

    private void InstallMagicMenuOnDevice(string portName, ProgrammerKind programmerKind, WaterCartScanResult scanResult, WaterMagicInstallPlan installPlan, string menuRomPath)
    {
        if (!WaterMagicUpgradeBuilder.CanInstallMagicMenuFromHeaders(scanResult, out string reason))
        {
            throw new InvalidOperationException(reason);
        }

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        string magicHeadAreaLabel = T("value", "magic_head_area_label", "Magic head 4MiB");
        BeginMeasuredProgress(
            T("ui", "repair_menu", "Repair Menu"),
            CountMenuHeadWriteWorkBytes(installPlan.HeadAreaImage, scanResult.Geometry, installPlan.InstalledMenuConfig.Status, true, magicHeadAreaLabel),
            CountMenuHeadWriteUnits(installPlan.HeadAreaImage, scanResult.Geometry, installPlan.InstalledMenuConfig.Status, true, magicHeadAreaLabel));
        AppendLog(Tf("log", "use_magic_menu_rom", "Use magic menu ROM: {0}", menuRomPath));
        RewriteMenuHeadArea(protocol, programmerKind, scanResult.Geometry, installPlan.HeadAreaImage, installPlan.InstalledMenuConfig.Status, true, magicHeadAreaLabel);
        CompleteGbaRomProgress(protocol);
    }

    private void InstallLegacyMenuOnDevice(string portName, ProgrammerKind programmerKind, WaterCartScanResult scanResult, WaterLegacyMenuInstallPlan installPlan, string menuRomPath)
    {
        if (!WaterLegacyMenuRepairBuilder.CanInstallLegacyMenuFromHeaders(scanResult, out string reason))
        {
            throw new InvalidOperationException(reason);
        }

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        string legacyHeadAreaLabel = T("value", "legacy_head_area_label", "Legacy head 4MiB");
        BeginMeasuredProgress(
            T("ui", "repair_menu", "Repair Menu"),
            CountMenuHeadWriteWorkBytes(installPlan.HeadAreaImage, scanResult.Geometry, installPlan.InstalledMenuConfig.Status, false, legacyHeadAreaLabel),
            CountMenuHeadWriteUnits(installPlan.HeadAreaImage, scanResult.Geometry, installPlan.InstalledMenuConfig.Status, false, legacyHeadAreaLabel));
        AppendLog(Tf("log", "use_legacy_menu_rom", "Use legacy menu ROM: {0}", menuRomPath));
        RewriteMenuHeadArea(protocol, programmerKind, scanResult.Geometry, installPlan.HeadAreaImage, installPlan.InstalledMenuConfig.Status, false, legacyHeadAreaLabel);
        CompleteGbaRomProgress(protocol);
    }

    private void RepairMagicMetadataOnDevice(
        string portName, ProgrammerKind programmerKind, WaterCartScanResult scanResult, WaterMagicRepairPlan repairPlan)
    {
        long totalBytes = CountRewriteSectorProgressWorkBytes(repairPlan.ItemListSector, scanResult.Geometry)
            + CountRewriteSectorProgressWorkBytes(repairPlan.StatusSector, scanResult.Geometry)
            + CountRewriteSectorProgressWorkBytes(repairPlan.MappingSector, scanResult.Geometry);
        int totalSectors = CountRewriteSectorProgressUnits(repairPlan.ItemListSector)
            + CountRewriteSectorProgressUnits(repairPlan.StatusSector)
            + CountRewriteSectorProgressUnits(repairPlan.MappingSector);

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        string wlMappingLabel = T("value", "wl_mapping_label", "WL mapping");
        string itemListLabel = T("value", "itemlist_label", "itemlist");
        string statusLabel = T("value", "status_label", "status");

        BeginMeasuredProgress(T("ui", "repair_magic", "Repair Magic"), totalBytes, totalSectors);
        AppendLog(Tf(
            "log",
            "write_itemlist_sector",
            "Write itemlist sector: 0x{0:X6}-0x{1:X6}",
            repairPlan.RepairedMenuConfig.Status.ItemListAddress,
            repairPlan.RepairedMenuConfig.Status.ItemListAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1));
        AppendLog(Tf(
            "log",
            "write_wl_mapping_sector",
            "Write WL mapping sector: 0x{0:X6}-0x{1:X6}",
            WaterWlMappingCodec.Offset,
            WaterWlMappingCodec.Offset + WaterWlMappingCodec.SectorSize - 1));
        AppendLog(Tf(
            "log",
            "write_status_sector",
            "Write status sector: 0x{0:X6}-0x{1:X6}",
            repairPlan.RepairedMenuConfig.Status.StatusAddress,
            repairPlan.RepairedMenuConfig.Status.StatusAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1));
        RewriteNorSectorBatch(
            protocol,
            [
                ((uint)repairPlan.RepairedMenuConfig.Status.ItemListAddress, repairPlan.ItemListSector, itemListLabel),
                ((uint)repairPlan.RepairedMenuConfig.Status.StatusAddress, repairPlan.StatusSector, statusLabel),
                ((uint)WaterWlMappingCodec.Offset, repairPlan.MappingSector, wlMappingLabel),
            ],
            scanResult.Geometry,
            programmerKind);
        CompleteGbaRomProgress(protocol);
    }

    private void RepairLegacyMenuOnDevice(string portName, ProgrammerKind programmerKind, WaterCartScanResult scanResult, WaterLegacyMenuRepairPlan repairPlan)
    {
        long totalBytes = CountRewriteSectorProgressWorkBytes(repairPlan.ItemListSector, scanResult.Geometry)
            + CountRewriteSectorProgressWorkBytes(repairPlan.StatusSector, scanResult.Geometry);
        int totalSectors = CountRewriteSectorProgressUnits(repairPlan.ItemListSector)
            + CountRewriteSectorProgressUnits(repairPlan.StatusSector);

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        string itemListLabel = T("value", "itemlist_label", "itemlist");
        string statusLabel = T("value", "status_label", "status");

        BeginMeasuredProgress(T("ui", "repair_legacy_menu", "Repair Legacy Menu"), totalBytes, totalSectors);
        AppendLog(Tf(
            "log",
            "write_itemlist_sector",
            "Write itemlist sector: 0x{0:X6}-0x{1:X6}",
            repairPlan.RepairedMenuConfig.Status.ItemListAddress,
            repairPlan.RepairedMenuConfig.Status.ItemListAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1));
        AppendLog(Tf(
            "log",
            "write_status_sector",
            "Write status sector: 0x{0:X6}-0x{1:X6}",
            repairPlan.RepairedMenuConfig.Status.StatusAddress,
            repairPlan.RepairedMenuConfig.Status.StatusAddress + repairPlan.RepairedMenuConfig.Status.SectorSize - 1));
        RewriteNorSectorBatch(
            protocol,
            [
                ((uint)repairPlan.RepairedMenuConfig.Status.ItemListAddress, repairPlan.ItemListSector, itemListLabel),
                ((uint)repairPlan.RepairedMenuConfig.Status.StatusAddress, repairPlan.StatusSector, statusLabel),
            ],
            scanResult.Geometry,
            programmerKind);
        CompleteGbaRomProgress(protocol);
    }

    private static WaterCartScanResult BuildScanAfterNorErase(WaterCartScanResult scan, bool entireNor)
    {
        var result = WaterCartScanner.RebuildCachedScanResult(scan,
            wlMappingOverride: new(), menuConfigOverride: new(),
            gamesOverride: entireNor || scan.IsBeggarMaxGbcMode ? [] : scan.Games.Where(game => game.StartBucket > 0).ToList());
        WaterCartScanner.ClearCachedSavePresence(result);
        result.IsNorProbeOnly = false;
        result.IsUniversalGbaMenuDetected = false;
        result.IsSimplifiedNsGbaMenuDetected = false;
        result.GbaMenuFirstScreenPreview = new();
        result.MenuBackgroundBitmapData = [];
        result.MenuBackgroundPaletteData = [];
        if (scan.IsBeggarMaxGbcMode)
        {
            result.Entries.Clear();
            result.HasBeggarMaxDirectoryHeaders = false;
            result.IsFcMbcxContent = false;
            result.IsMdMbcxContent = false;
        }
        return result;
    }

    private void EraseHeadAreaOnDevice(string portName, ProgrammerKind programmerKind, WaterCartScanResult scanResult)
    {
        int sectorSize = scanResult.Geometry.SectorSizeBytes > 0
            ? scanResult.Geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;
        int sectorCount = WaterCartScanner.BucketSizeBytes / sectorSize;

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        if (scanResult.IsBeggarMaxGbcMode)
        {
            EraseBeggarMaxHeadAreaOnDevice(protocol, scanResult);
            return;
        }

        WaterNorWriteSegment segment = new()
        {
            StartAddress = 0,
            Data = Enumerable.Repeat((byte)0xFF, WaterCartScanner.BucketSizeBytes).ToArray(),
            Label = T("value", "head_area_label", "head 4MiB"),
            EraseOnly = true,
        };

        BeginMeasuredProgress(
            T("ui", "erase_config", "Erase Config"),
            (long)sectorSize * sectorCount,
            sectorCount);
        ProgramNorSegments(protocol, programmerKind, scanResult.Geometry, [segment],
            directLegacyAddress: RomRangeReader.UsesDirectLinearGbaAddressing(scanResult, IsGbaSingleProfile(GetSelectedBurnProfileMode())));
        CompleteGbaRomProgress(protocol);
    }

    private void EraseEntireNorOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanResult,
        int targetMask)
    {
        const int LogicalTargetSizeBytes = 128 * 1024 * 1024;

        int deviceSizeBytes = scanResult.Geometry.DeviceSizeBytes;
        int targetCount = CountPpbTargets(targetMask);
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);

        BeginMeasuredProgress(
            T("ui", "erase_entire_nor", "Erase Entire NOR"),
            deviceSizeBytes,
            targetCount);
        BeginMeasuredProgressPhase(targetCount, true, T("status", "erase_entire_nor_busy", "Erasing entire NOR…"));

        try
        {
            for (int targetIndex = 0; targetIndex < 5; targetIndex++)
            {
                if ((targetMask & (1 << targetIndex)) == 0)
                {
                    continue;
                }

                int targetStartBytes = targetIndex * LogicalTargetSizeBytes;
                // 擦除命令按实际目标掩码发出，容量只用于进度显示。
                int targetLengthBytes = targetCount == 1 ? Math.Max(0, deviceSizeBytes) : LogicalTargetSizeBytes;

                AppendLog(Tf(
                    "log",
                    "erase_entire_nor_target_start",
                    "Erase NOR target {0}: 0x{1:X8}-0x{2:X8}.",
                    targetIndex,
                    targetStartBytes,
                    targetStartBytes + targetLengthBytes - 1));

                long eraseStart = StartLandscapeErase();
                if (!TryEraseWaterLinkChipTarget(protocol, targetIndex, Timeout.Infinite))
                {
                    throw new IOException(Tf(
                        "error",
                        "erase_entire_nor_target_failed",
                        "NOR target {0} chip erase failed or timed out: {1}",
                        targetIndex,
                        protocol.DescribeLastAckFailure()));
                }
                FinishLandscapeErase(eraseStart, targetLengthBytes);
                AdvanceMeasuredProgress(
                    targetLengthBytes,
                    1,
                    Tf("value", "erase_entire_nor_target_progress", "Erased target {0}/{1}", targetIndex + 1, targetCount));
                AppendLog(Tf(
                    "log",
                    "erase_entire_nor_target_done",
                    "NOR target {0} erase completed.",
                    targetIndex));
            }

            CompleteMeasuredProgress(T("ui", "erase_entire_nor", "Erase Entire NOR"));
        }
        finally
        {
            for (int targetIndex = 0; targetIndex < 5; targetIndex++)
            {
                if ((targetMask & (1 << targetIndex)) != 0)
                {
                    uint targetWordBase = (uint)targetIndex * (LogicalTargetSizeBytes / 2u);
                    TryWriteWaterLinkCommandWord(protocol, targetWordBase, 0xF0, Timeout.Infinite);
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // USB 直插擦除的功耗调优开关
    //
    // 背景：USB 直插路径由上位机逐字下发 NOR 命令，并在整个擦除窗口内每
    // ErasePollDelayMs 毫秒回读一次 0xFFFF。每次回读都要占用一整条
    // USB -> MCU -> CPLD(90MHz) -> NOR 数据总线，是擦除电流主要来源。
    // 盖中盖路径（0xF1 单条命令 + STM32 本地时序）没有这部分开销。
    //
    // 想复现原始行为做对照实验，把 ErasePollDelayMs 改回 20 即可。
    // ---------------------------------------------------------------------
    private const int ErasePollDelayMs = 200;

    private const int ErasePollFirstProbeDelayMs = 30;

    private const int ErasePollReadTimeoutMs = Timeout.Infinite;

    /// <summary>
    /// 0xAD 擦除序列命令的「能力探测」超时，是全链路唯一保留的等待时限。
    /// 旧固件不认识 0xAD 时会在 default 分支静默丢弃、不回任何 ACK，
    /// 必须靠这次超时判定「固件不支持」并回退到逐字下发；改成无限等会让
    /// 旧固件的擦除永久卡死。盖中盖没有这条命令，因而没有对应的超时。
    /// 这属于协议能力协商，不是「等设备把活干完」；其余所有设备等待
    /// 一律为 Timeout.Infinite。
    /// </summary>
    private const int EraseSequenceProbeTimeoutMs = 2000;

    /// <summary>
    /// 功耗分离实验开关。置 true 时「全片擦除」会跳过擦除前的 PPB 解锁，
    /// 用来把 PPB 解锁阶段的开销从总电流里剥出来单独测量。
    ///
    /// ⚠️ 只在已经解锁过、不需要重新解锁的卡上使用；否则擦除会失败。
    /// 测量结束后请改回 false。
    /// </summary>
    private const bool SkipPpbUnlockForPowerMeasurement = false;

    private bool TryEraseWaterLinkChipTarget(
        WaterDeviceProtocol protocol,
        int targetIndex,
        int timeoutMs)
    {
        const uint LogicalTargetWords = 128u * 1024u * 1024u / 2u;

        uint targetWordBase = (uint)targetIndex * LogicalTargetWords;
        uint targetByteBase = targetWordBase << 1;
        int effectiveTimeoutMs = Timeout.Infinite;

        try
        {
            // 单次 CS 周期内把整条 chip erase 命令序列打完（固件侧 0xAD）。
            // 旧实现是 7 条命令各自一次 USB 往返 + 各自一次独立 CS 周期。
            //
            // 注意：不支持该命令的旧固件会在 default 分支静默丢弃，
            // 不返回任何 ACK —— 所以这里保留短探测超时，否则旧固件擦除会永久卡死。
            if (!TryWriteWaterLinkEraseSequence(
                    protocol,
                    targetWordBase,
                    0x10,
                    EraseSequenceProbeTimeoutMs))
            {
                // 固件不支持 0xAD 时退回逐字下发，保持对旧固件的兼容。
                AppendLog(T("log", "erase_seq_fallback",
                    "Firmware erase-sequence command is unavailable; falling back to word-by-word command writes."));
                if (!SendWaterLinkChipEraseCommandsWordByWord(protocol, targetWordBase, effectiveTimeoutMs))
                {
                    return false;
                }
            }

            Thread.Sleep(100);
            return WaitForWaterLinkSectorErase(protocol, targetByteBase);
        }
        finally
        {
            TryWriteWaterLinkCommandWord(protocol, targetWordBase, 0xF0, Timeout.Infinite);
        }
    }

    /// <summary>
    /// 请求固件在单次片选周期内完成一整条 chip/sector erase 命令序列。
    /// payload = [0x555 AA][0x2AA 55][0x555 80][0x555 AA][0x2AA 55][0x555 final]
    /// final 为 0x10 表示 chip erase，0x30 表示 sector erase。
    /// </summary>
    private static bool TryWriteWaterLinkEraseSequence(
        WaterDeviceProtocol protocol,
        uint targetWordBase,
        ushort finalCommand,
        int timeoutMs)
    {
        byte[] payload = new byte[24];
        WriteCommandPair(payload, 0, 0x555, 0xAA);
        WriteCommandPair(payload, 4, 0x2AA, 0x55);
        WriteCommandPair(payload, 8, 0x555, 0x80);
        WriteCommandPair(payload, 12, 0x555, 0xAA);
        WriteCommandPair(payload, 16, 0x2AA, 0x55);
        WriteCommandPair(payload, 20, 0x555, finalCommand);
        return protocol.TryWriteEraseSequence(targetWordBase, payload, timeoutMs);
    }

    private static void WriteCommandPair(byte[] payload, int offset, ushort wordOffset, ushort value)
    {
        payload[offset] = (byte)(wordOffset & 0xFF);
        payload[offset + 1] = (byte)(wordOffset >> 8);
        payload[offset + 2] = (byte)(value & 0xFF);
        payload[offset + 3] = (byte)(value >> 8);
    }

    /// <summary>
    /// 旧固件兼容路径：逐条下发命令字。保持既有行为，只是抽成独立方法。
    /// </summary>
    private static bool SendWaterLinkChipEraseCommandsWordByWord(
        WaterDeviceProtocol protocol,
        uint targetWordBase,
        int timeoutMs)
    {
        return TryWriteWaterLinkCommandWord(protocol, targetWordBase, 0xF0, timeoutMs) &&
               TryWriteWaterLinkCommandWord(protocol, targetWordBase + 0x555, 0xAA, timeoutMs) &&
               TryWriteWaterLinkCommandWord(protocol, targetWordBase + 0x2AA, 0x55, timeoutMs) &&
               TryWriteWaterLinkCommandWord(protocol, targetWordBase + 0x555, 0x80, timeoutMs) &&
               TryWriteWaterLinkCommandWord(protocol, targetWordBase + 0x555, 0xAA, timeoutMs) &&
               TryWriteWaterLinkCommandWord(protocol, targetWordBase + 0x2AA, 0x55, timeoutMs) &&
               TryWriteWaterLinkCommandWord(protocol, targetWordBase + 0x555, 0x10, timeoutMs);
    }

    private void UnlockGbaPpbOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        int chipMask,
        int sectorSizeBytes,
        int sectorsPerTarget)
    {
        const uint NorChipWordCount = 128u * 1024u * 1024u / 2u;

        using var protocol = new WaterDeviceProtocol(portName);
        OpenProgrammerProtocol(protocol, programmerKind);

        try
        {
            if (programmerKind == ProgrammerKind.BeggarLegacy &&
                !TrySwitchLegacyBeggarBucketLocal(protocol, 0, Timeout.Infinite))
            {
                throw new IOException(Tf(
                    "error",
                    "unlock_ppb_gba_bank_switch_failed",
                    "Failed to switch the GBA cartridge to bank 0 before PPB unlock: {0}",
                    protocol.DescribeLastAckFailure()));
            }

            for (int chipIndex = 0; chipIndex < 5; chipIndex++)
            {
                if ((chipMask & (1 << chipIndex)) == 0)
                {
                    continue;
                }

                uint chipWordBase = programmerKind == ProgrammerKind.BeggarLegacy
                    ? 0u
                    : (uint)chipIndex * NorChipWordCount;
                uint chipByteBase = chipWordBase << 1;
                ushort lockStatus = ReadGbaPpbAsoWord(
                    protocol,
                    chipIndex,
                    chipWordBase,
                    chipByteBase,
                    0x50,
                    "lock status");
                ushort ppbBefore = ReadGbaPpbAsoWord(
                    protocol,
                    chipIndex,
                    chipWordBase,
                    chipByteBase,
                    0xC0,
                    "sector 0 status");

                AppendLog(Tf(
                    "log",
                    "unlock_ppb_chip_status",
                    "NOR target {0}: base=0x{1:X8}, PPB Lock=0x{2:X4}, sector 0 PPB before=0x{3:X4}.",
                    chipIndex,
                    chipByteBase,
                    lockStatus,
                    ppbBefore));

                if (lockStatus != 0x0001)
                {
                    throw new InvalidOperationException(Tf(
                        "error",
                        "unlock_ppb_lock_frozen",
                        "NOR target {0} PPB Lock status is 0x{1:X4}, so its PPB array cannot be changed. Fully power-cycle the cartridge and retry.",
                        chipIndex,
                        lockStatus));
                }

                try
                {
                    ResetGbaPpbMode(protocol, chipIndex, chipWordBase, throwOnFailure: true);
                    WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase + 0x555, 0xAA, "enter PPB ASO");
                    WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase + 0x2AA, 0x55, "enter PPB ASO");
                    WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase + 0x555, 0xC0, "enter PPB ASO");
                    WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase, 0x80, "All PPB Erase setup");
                    WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase, 0x30, "All PPB Erase confirm");
                    WaitForGbaPpbEraseCompletion(protocol, chipIndex, chipByteBase);
                    VerifyGbaPpbTarget(
                        protocol,
                        chipIndex,
                        chipByteBase,
                        sectorSizeBytes,
                        sectorsPerTarget);
                }
                finally
                {
                    ResetGbaPpbMode(protocol, chipIndex, chipWordBase, throwOnFailure: false);
                }

                AppendLog(Tf(
                    "log",
                    "unlock_ppb_chip_done",
                    "NOR target {0}: All PPB Erase completed; verified {1} sector PPBs as unprotected.",
                    chipIndex,
                    sectorsPerTarget));
            }
        }
        finally
        {
            if (programmerKind == ProgrammerKind.BeggarLegacy)
            {
                ResetGbaPpbMode(protocol, 0, 0, throwOnFailure: false);
                TrySwitchLegacyBeggarBucketLocal(protocol, 0, Timeout.Infinite);
            }
        }
    }

    private static int ResolveGbaPpbChipMask(WaterCartScanResult scanResult, ProgrammerKind programmerKind)
    {
        if (programmerKind == ProgrammerKind.BeggarLegacy)
        {
            return 0x01;
        }

        if (!scanResult.Geometry.IsWaterLinkMultiNor)
        {
            return scanResult.Geometry.IsS70Gl02GsDualDie ? 0x03 : 0x01;
        }

        int chipMask = scanResult.RuntimeStatus.NorChipValidMask & 0x1F;
        if (chipMask != 0)
        {
            return chipMask;
        }

        const int NorChipSizeBytes = 128 * 1024 * 1024;
        int chipCount = scanResult.RuntimeStatus.NorChipCount;
        if (chipCount <= 0)
        {
            chipCount = scanResult.Geometry.DeviceSizeBytes / NorChipSizeBytes;
        }

        chipCount = Math.Clamp(chipCount, 1, 5);
        return (1 << chipCount) - 1;
    }

    private static int ResolveGbaPpbSectorSizeBytes(WaterCartScanResult scanResult) =>
        scanResult.Geometry.SectorSizeBytes > 0
            ? scanResult.Geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;

    private static int ResolveGbaPpbSectorsPerTarget(
        WaterCartScanResult scanResult,
        ProgrammerKind programmerKind,
        int targetCount,
        int sectorSizeBytes)
    {
        const int WaterLinkTargetBytes = 128 * 1024 * 1024;

        int targetBytes = scanResult.Geometry.IsWaterLinkMultiNor ||
                          scanResult.Geometry.IsS70Gl02GsDualDie
            ? WaterLinkTargetBytes
            : scanResult.Geometry.DeviceSizeBytes;

        if (programmerKind == ProgrammerKind.BeggarLegacy && targetCount > 1)
        {
            targetBytes = Math.Max(1, scanResult.Geometry.DeviceSizeBytes / targetCount);
        }

        targetBytes = Math.Max(sectorSizeBytes, targetBytes);
        return Math.Max(1, (targetBytes + sectorSizeBytes - 1) / sectorSizeBytes);
    }

    private string BuildPpbDetectedTargetDescription(WaterCartScanResult scanResult, int commandTargetCount)
    {
        string chipName = WaterCartScanner.GetChipName(
                scanResult.NorId, scanResult.Geometry)
            ?? scanResult.ChipName;
        if (string.IsNullOrWhiteSpace(chipName))
        {
            chipName = T("value", "chip_unknown", "Unknown / Needs confirmation");
        }

        string capacity = string.IsNullOrWhiteSpace(scanResult.CapacitySummary)
            ? T("ui", "not_read", "Not Read")
            : scanResult.CapacitySummary;

        if (scanResult.IsBeggarMaxGbcMode)
        {
            return Tf(
                "dialog",
                "unlock_ppb_detected_gbc",
                "{0}, {1}, one flash chip",
                chipName,
                capacity);
        }

        if (scanResult.Geometry.IsS70Gl02GsDualDie &&
            !scanResult.Geometry.IsWaterLinkMultiNor)
        {
            return Tf(
                "dialog",
                "unlock_ppb_detected_s70gl02",
                "{0}, {1}, one physical NOR chip with two dies",
                chipName,
                capacity);
        }

        if (scanResult.Geometry.IsWaterLinkMultiNor)
        {
            int logicalTargetsPerPhysicalChip = scanResult.Geometry.IsS70Gl02GsDualDie ? 2 : 1;
            int physicalChipCount = Math.Max(1, (commandTargetCount + logicalTargetsPerPhysicalChip - 1) / logicalTargetsPerPhysicalChip);
            return Tf(
                "dialog",
                "unlock_ppb_detected_multi_nor",
                "WaterLink multi-NOR, {0} physical NOR chip(s), {1}",
                physicalChipCount,
                capacity);
        }

        return Tf(
            "dialog",
            "unlock_ppb_detected_single_nor",
            "{0}, {1}, one physical NOR chip",
            chipName,
            capacity);
    }

    private static int CountPpbTargets(int chipMask) =>
        Enumerable.Range(0, 5).Count(index => (chipMask & (1 << index)) != 0);

    private ushort ReadGbaPpbAsoWord(
        WaterDeviceProtocol protocol,
        int chipIndex,
        uint chipWordBase,
        uint byteAddress,
        ushort asoCommand,
        string phase)
    {
        try
        {
            ResetGbaPpbMode(protocol, chipIndex, chipWordBase, throwOnFailure: true);
            WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase + 0x555, 0xAA, phase);
            WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase + 0x2AA, 0x55, phase);
            WriteGbaPpbCommandOrThrow(protocol, chipIndex, chipWordBase + 0x555, asoCommand, phase);

            byte[] word = new byte[2];
            if (!protocol.TryReadRom(byteAddress, word, Timeout.Infinite))
            {
                throw new IOException(Tf(
                    "error",
                    "unlock_ppb_read_failed",
                    "NOR chip {0} PPB {1} read did not return a valid payload within 3000 ms.",
                    chipIndex,
                    phase));
            }

            return BitConverter.ToUInt16(word, 0);
        }
        finally
        {
            ResetGbaPpbMode(protocol, chipIndex, chipWordBase, throwOnFailure: false);
        }
    }

    /// <summary>
    /// 等待 All PPB Erase 完成。
    ///
    /// 功耗要点：旧实现在 <paramref name="eraseTimeoutMs"/> 整个窗口内用
    /// <c>Thread.Sleep(10)</c> 密集轮询，而每次判定要读两次 DQ6 toggle，
    /// 每次读又是 6 次 USB 写 + 1 次 USB 读（含两次 ASO 模式切换）。
    /// PPB 阵列擦除本身只需要几毫秒到几十毫秒，因此这里改为
    /// 「先给一段静默窗口再开始探测」，并把探测间隔拉到
    /// <see cref="ErasePollDelayMs"/>，总线占用可降一个数量级。
    /// </summary>
    private void WaitForGbaPpbEraseCompletion(
        WaterDeviceProtocol protocol,
        int chipIndex,
        uint chipByteBase)
    {
        const ushort Dq5Timeout = 0x0020;
        const ushort Dq6Toggle = 0x0040;
        // All PPB Erase 的典型完成时间远小于首次探测间隔，先静默一段时间，
        // 避免在芯片刚进入擦除状态时就开始反复切换 ASO 模式。
        Thread.Sleep(ErasePollDelayMs);

        while (true)
        {
            ushort first = ReadGbaPpbRawWord(protocol, chipIndex, chipByteBase, "erase status");
            ushort second = ReadGbaPpbRawWord(protocol, chipIndex, chipByteBase, "erase status");
            if (((first ^ second) & Dq6Toggle) == 0)
            {
                return;
            }

            if ((second & Dq5Timeout) != 0)
            {
                ushort third = ReadGbaPpbRawWord(protocol, chipIndex, chipByteBase, "erase timeout check");
                if (((second ^ third) & Dq6Toggle) != 0)
                {
                    throw new InvalidOperationException(Tf(
                        "error",
                        "unlock_ppb_erase_failed",
                        "NOR target {0} reported a timeout while erasing its PPB array.",
                        chipIndex));
                }

                return;
            }

            Thread.Sleep(ErasePollDelayMs);
        }

    }

    private void VerifyGbaPpbTarget(
        WaterDeviceProtocol protocol,
        int chipIndex,
        uint chipByteBase,
        int sectorSizeBytes,
        int sectorCount)
    {
        for (int sectorIndex = 0; sectorIndex < sectorCount; sectorIndex++)
        {
            uint byteAddress = checked(chipByteBase + ((uint)sectorIndex * (uint)sectorSizeBytes));
            ushort ppb = ReadGbaPpbRawWord(protocol, chipIndex, byteAddress, "sector verification");
            if ((ppb & 0x0001) == 0)
            {
                throw new InvalidOperationException(Tf(
                    "error",
                    "unlock_ppb_verify_failed",
                    "NOR target {0} PPB verification failed at sector {1} (0x{2:X8}): returned 0x{3:X4}, expected bit 0 to be 1.",
                    chipIndex,
                    sectorIndex,
                    byteAddress,
                    ppb));
            }
        }
    }

    private ushort ReadGbaPpbRawWord(
        WaterDeviceProtocol protocol,
        int chipIndex,
        uint byteAddress,
        string phase)
    {
        byte[] word = new byte[2];
        if (!protocol.TryReadRom(byteAddress, word, Timeout.Infinite))
        {
            throw new IOException(Tf(
                "error",
                "unlock_ppb_read_failed",
                "NOR chip {0} PPB {1} read at 0x{2:X8} did not return a valid payload within 3000 ms.",
                chipIndex,
                phase,
                byteAddress));
        }

        return BitConverter.ToUInt16(word, 0);
    }

    private void ResetGbaPpbMode(
        WaterDeviceProtocol protocol,
        int chipIndex,
        uint chipWordBase,
        bool throwOnFailure)
    {
        string? failureDetail = null;
        if (!TryWriteWaterLinkCommandWord(protocol, chipWordBase, 0x90, Timeout.Infinite))
        {
            failureDetail = protocol.DescribeLastAckFailure();
        }
        if (!TryWriteWaterLinkCommandWord(protocol, chipWordBase, 0x00, Timeout.Infinite))
        {
            failureDetail ??= protocol.DescribeLastAckFailure();
        }
        if (!TryWriteWaterLinkCommandWord(protocol, chipWordBase, 0xF0, Timeout.Infinite))
        {
            failureDetail ??= protocol.DescribeLastAckFailure();
        }

        if (failureDetail is not null && throwOnFailure)
        {
            throw new IOException(Tf(
                "error",
                "unlock_ppb_command_failed",
                "NOR chip {0} PPB {1} command failed: {2}",
                chipIndex,
                "reset/ASO exit",
                failureDetail));
        }
    }

    private void WriteGbaPpbCommandOrThrow(
        WaterDeviceProtocol protocol,
        int chipIndex,
        uint wordAddress,
        ushort value,
        string phase)
    {
        if (!TryWriteWaterLinkCommandWord(protocol, wordAddress, value, Timeout.Infinite))
        {
            throw new IOException(Tf(
                "error",
                "unlock_ppb_command_failed",
                "NOR chip {0} PPB {1} command failed: {2}",
                chipIndex,
                phase,
                protocol.DescribeLastAckFailure()));
        }
    }

    private void UnlockGbcPpbOnDevice(string portName, ProgrammerKind programmerKind)
    {
        using var protocol = new WaterDeviceProtocol(portName);
        OpenProgrammerProtocol(protocol, programmerKind);

        try
        {
            if (!TrySwitchBeggarMaxRomBank(protocol, 0))
            {
                throw new IOException(Tf(
                    "error",
                    "unlock_ppb_gbc_bank_switch_failed",
                    "Failed to switch the GBC cartridge to MBC5 ROM bank 0 before PPB unlock: {0}",
                    protocol.DescribeLastAckFailure()));
            }

            byte lockStatus = ReadGbcPpbAsoByte(protocol, 0x50, 0x0000, "lock status");
            byte ppbBefore = ReadGbcPpbAsoByte(protocol, 0xC0, 0x4000, "sector 0 status");
            AppendLog(Tf(
                "log",
                "unlock_ppb_gbc_status",
                "GBC/MBC5 PPB: Lock=0x{0:X2}, sector 0 before=0x{1:X2}.",
                lockStatus,
                ppbBefore));

            if (lockStatus != 0x01)
            {
                throw new InvalidOperationException(Tf(
                    "error",
                    "unlock_ppb_gbc_lock_frozen",
                    "GBC PPB Lock status is 0x{0:X2}, so its PPB array cannot be changed. Fully power-cycle the cartridge and retry.",
                    lockStatus));
            }

            try
            {
                ResetGbcPpbMode(protocol, throwOnFailure: true);
                WriteGbcPpbCommandOrThrow(protocol, 0x0AAA, 0xAA, "enter PPB ASO");
                WriteGbcPpbCommandOrThrow(protocol, 0x0555, 0x55, "enter PPB ASO");
                WriteGbcPpbCommandOrThrow(protocol, 0x0AAA, 0xC0, "enter PPB ASO");
                WriteGbcPpbCommandOrThrow(protocol, 0x0000, 0x80, "All PPB Erase setup");
                WriteGbcPpbCommandOrThrow(protocol, 0x0000, 0x30, "All PPB Erase confirm");
                Thread.Sleep(2000);
            }
            finally
            {
                ResetGbcPpbMode(protocol, throwOnFailure: false);
            }

            if (!TrySwitchBeggarMaxRomBank(protocol, 0))
            {
                throw new IOException(Tf(
                    "error",
                    "unlock_ppb_gbc_bank_switch_failed",
                    "Failed to switch the GBC cartridge to MBC5 ROM bank 0 before PPB verification: {0}",
                    protocol.DescribeLastAckFailure()));
            }

            byte ppbAfter = ReadGbcPpbAsoByte(protocol, 0xC0, 0x4000, "sector 0 verification");
            if (ppbAfter != 0x01)
            {
                throw new InvalidOperationException(Tf(
                    "error",
                    "unlock_ppb_gbc_verify_failed",
                    "GBC PPB verification failed: sector 0 returned 0x{0:X2}, expected 0x01.",
                    ppbAfter));
            }

            AppendLog(Tf(
                "log",
                "unlock_ppb_gbc_done",
                "GBC/MBC5 All PPB Erase completed; sector 0 PPB=0x{0:X2} (unprotected).",
                ppbAfter));
        }
        finally
        {
            ResetGbcPpbMode(protocol, throwOnFailure: false);
            TrySwitchBeggarMaxRomBank(protocol, 0);
        }
    }

    private byte ReadGbcPpbAsoByte(
        WaterDeviceProtocol protocol,
        byte asoCommand,
        uint readAddress,
        string phase)
    {
        try
        {
            ResetGbcPpbMode(protocol, throwOnFailure: true);
            WriteGbcPpbCommandOrThrow(protocol, 0x0AAA, 0xAA, phase);
            WriteGbcPpbCommandOrThrow(protocol, 0x0555, 0x55, phase);
            WriteGbcPpbCommandOrThrow(protocol, 0x0AAA, asoCommand, phase);

            byte[] value = new byte[1];
            if (!protocol.TryReadGbc(readAddress, value, Timeout.Infinite))
            {
                throw new IOException(Tf(
                    "error",
                    "unlock_ppb_gbc_read_failed",
                    "GBC PPB {0} read at 0x{1:X4} did not return a valid payload within 3000 ms.",
                    phase,
                    readAddress));
            }

            return value[0];
        }
        finally
        {
            ResetGbcPpbMode(protocol, throwOnFailure: false);
        }
    }

    private void ResetGbcPpbMode(WaterDeviceProtocol protocol, bool throwOnFailure)
    {
        string? failureDetail = null;
        if (!protocol.TryWriteGbc(0x0000, [0x90], Timeout.Infinite))
        {
            failureDetail = protocol.DescribeLastAckFailure();
        }
        if (!protocol.TryWriteGbc(0x0000, [0x00], Timeout.Infinite))
        {
            failureDetail ??= protocol.DescribeLastAckFailure();
        }
        if (!protocol.TryWriteGbc(0x0000, [0xF0], Timeout.Infinite))
        {
            failureDetail ??= protocol.DescribeLastAckFailure();
        }

        if (failureDetail is not null && throwOnFailure)
        {
            throw new IOException(Tf(
                "error",
                "unlock_ppb_gbc_command_failed",
                "GBC PPB {0} command failed: {1}",
                "reset/ASO exit",
                failureDetail));
        }
    }

    private void WriteGbcPpbCommandOrThrow(
        WaterDeviceProtocol protocol,
        uint byteAddress,
        byte value,
        string phase)
    {
        if (!protocol.TryWriteGbc(byteAddress, [value], Timeout.Infinite))
        {
            throw new IOException(Tf(
                "error",
                "unlock_ppb_gbc_command_failed",
                "GBC PPB {0} command failed: {1}",
                phase,
                protocol.DescribeLastAckFailure()));
        }
    }

    private void EraseBeggarMaxHeadAreaOnDevice(
        WaterDeviceProtocol protocol, WaterCartScanResult scanResult, CancellationToken cancellationToken = default)
    {
        int sectorSize = scanResult.Geometry.SectorSizeBytes > 0
            ? scanResult.Geometry.SectorSizeBytes
            : 0x20000;
        int sectorCount = BeggarMaxFixedMapReservedBytes / sectorSize;
        byte[] blankSector = Enumerable.Repeat((byte)0xFF, sectorSize).ToArray();

        BeginMeasuredProgress(
            T("ui", "erase_config", "Erase Config"),
            (long)sectorSize * sectorCount,
            sectorCount);
        BeginMeasuredProgressPhase(sectorCount, true, T("status", "erase_config_busy", "Erasing head area…"));

        try
        {
            for (int sectorIndex = 0; sectorIndex < sectorCount; sectorIndex++)
            {
                int sectorAddress = sectorIndex * sectorSize;
                RewriteBeggarMaxSector(
                    protocol,
                    sectorAddress,
                    blankSector,
                    scanResult.Geometry,
                    T("value", "gbc_head_area_label", "MBCX head 1MiB"),
                    cancellationToken);
            }

            CompleteMeasuredProgress(T("ui", "erase_config", "Erase Config"));
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    private static List<(uint Address, byte[] Data, string Label)> BuildNorSectorWriteBatch(
        uint startAddress,
        byte[] rangeData,
        int sectorSize,
        string label)
    {
        List<(uint Address, byte[] Data, string Label)> sectors = [];
        int sectorCount = rangeData.Length / sectorSize;
        for (int offset = 0; offset < rangeData.Length; offset += sectorSize)
        {
            int sectorIndex = offset / sectorSize;
            string sectorLabel = sectorCount == 1
                ? label
                : $"{label} S{sectorIndex:00}";
            sectors.Add((
                startAddress + (uint)offset,
                rangeData.AsSpan(offset, Math.Min(sectorSize, rangeData.Length - offset)).ToArray(),
                sectorLabel));
        }

        return sectors;
    }

    private void AddUniversalManifestSyncSector(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        NorGeometryInfo geometry,
        int entryCount,
        List<(uint Address, byte[] Data, string Label)> sectors, ref int selectedBucket)
    {
        if (entryCount < 0)
        {
            return;
        }

        int sectorSize = geometry.SectorSizeBytes > 0
            ? geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;
        uint manifestSectorAddress = (uint)(
            WaterCartScanner.UniversalImageManifestOffset / sectorSize * sectorSize);
        int manifestOffsetInSector = WaterCartScanner.UniversalImageManifestOffset - (int)manifestSectorAddress;
        if (manifestOffsetInSector < 0 ||
            manifestOffsetInSector + WaterCartScanner.UniversalImageManifestSize > sectorSize)
        {
            return;
        }

        int existingIndex = sectors.FindIndex(sector => sector.Address == manifestSectorAddress);
        byte[] manifestSector = existingIndex >= 0
            ? sectors[existingIndex].Data.ToArray()
            : ReadRomRangeInWindow(protocol, programmerKind, manifestSectorAddress, sectorSize, ref selectedBucket);
        if (!WaterCartScanner.TrySynchronizeUniversalImageManifestEntryCount(
                manifestSector.AsSpan(
                    manifestOffsetInSector,
                    WaterCartScanner.UniversalImageManifestSize),
                entryCount,
                out int previousEntryCount) ||
            previousEntryCount == entryCount)
        {
            return;
        }

        string label = T("value", "universal_manifest_label", "universal menu manifest");
        if (existingIndex >= 0)
        {
            sectors[existingIndex] = (manifestSectorAddress, manifestSector, sectors[existingIndex].Label);
        }
        else
        {
            sectors.Add((manifestSectorAddress, manifestSector, label));
        }

        AppendLog(Tf(
            "log",
            "universal_image_entry_count_synced",
            "Synchronized universal menu manifest entry count: {0} -> {1}.",
            previousEntryCount,
            entryCount));
    }

    private void RewriteNorSectorBatch(
        WaterDeviceProtocol protocol,
        IReadOnlyList<(uint Address, byte[] Data, string Label)> sectors,
        NorGeometryInfo geometry,
        ProgrammerKind programmerKind,
        bool emitLogs = true,
        CancellationToken cancellationToken = default,
        int selectedBucket = -1)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sectors.Count == 0)
        {
            return;
        }

        ushort bufferWriteBytes = GetEffectiveBufferWriteBytes(geometry);
        bool directLinear = programmerKind == ProgrammerKind.BeggarLegacy &&
            RomRangeReader.UsesDirectLinearGbaAddressing(currentScanResult, IsGbaSingleProfile(GetSelectedBurnProfileMode()));
        var backend = GbaNorBackends.Create(
            protocol,
            geometry,
            isWaterLink: programmerKind != ProgrammerKind.BeggarLegacy,
            directLinear: directLinear,
            bufferWriteBytes: bufferWriteBytes,
            originalBeggarWindow: false,
            initialSelectedBucket: selectedBucket);

        var patches = sectors
            .Select(s => new NorWritePatch(s.Address, s.Data, s.Label))
            .ToArray();
        var plan = new NorWritePlan(
            [new NorWriteStage(sectors[0].Label, patches)],
            new NorWriteOptions(
                SmartDiff: SmartDiffWriteEnabled,
                VerifyAfterWrite: VerifyAfterWriteEnabled,
                SkipBlankProgram: true));
        var callbacks = NorWriteCallbacks.Create(
            emitVerboseSectorLogs: emitLogs,
            beginPhase: (units, erasing, detail, totalBytes) =>
                BeginMeasuredProgressPhase(units, erasing, detail, totalBytes),
            advance: (bytesDelta, unitsDelta, detail) =>
                AdvanceMeasuredProgress(bytesDelta, unitsDelta, detail),
            startEraseTimer: StartLandscapeErase,
            finishEraseSector: FinishLandscapeErase,
            romTiming: protocol.RomTiming,
            log: AppendLog,
            logProgress: AppendProgressLog,
            formatPhaseDetail: BuildProgressDetailText);

        NorFlashWriteEngine.Execute(backend, plan, callbacks, cancellationToken, restoreBankOnExit: true);
    }

    private void RewriteNorSector(
        WaterDeviceProtocol protocol,
        uint sectorAddress,
        byte[] sectorData,
        NorGeometryInfo geometry,
        string label,
        ProgrammerKind programmerKind,
        bool emitLogs = true)
    {
        RewriteNorSectorBatch(
            protocol,
            [(sectorAddress, sectorData, label)],
            geometry,
            programmerKind,
            emitLogs);
    }

    private string BuildProgrammerFailureDetail(
        WaterDeviceProtocol protocol,
        uint byteAddress,
        int sectorSize,
        int? dataOffset = null,
        int? chunkLength = null)
    {
        uint sectorAddress = sectorSize > 0
            ? byteAddress - (byteAddress % (uint)sectorSize)
            : byteAddress;
        long sectorIndex = sectorSize > 0
            ? sectorAddress / (uint)sectorSize
            : 0L;

        string detail = $"{protocol.DescribeLastAckFailure()}; address=0x{byteAddress:X6}; sector={sectorIndex} @ 0x{sectorAddress:X6}";
        if (dataOffset.HasValue)
        {
            detail += $"; data offset=0x{dataOffset.Value:X}";
        }

        if (chunkLength.HasValue)
        {
            detail += $"; chunk=0x{chunkLength.Value:X}";
        }

        return $" [{detail}]";
    }

    private bool TryEraseRomSectorForProgrammer(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint byteAddress,
        ref int selectedBucket,
        int timeoutMs = Timeout.Infinite)
    {
        if (programmerKind != ProgrammerKind.BeggarLegacy)
        {
            return TryEraseWaterLinkSectorPassthrough(protocol, byteAddress, timeoutMs);
        }

        int bucket = (int)(byteAddress / WaterCartScanner.BucketSizeBytes);
        uint localAddress = byteAddress % (uint)WaterCartScanner.BucketSizeBytes;

        return TrySelectLegacyBeggarBucket(protocol, bucket, ref selectedBucket, timeoutMs) &&
            TryEraseLegacyBeggarSector(protocol, localAddress, timeoutMs);
    }

    /// <summary>
    /// WaterLink 透传扇区擦除：通过 0xF5 raw write 拼 NOR 解锁序列 + 0x30，
    /// 然后用 0xF6 raw read 轮询直到 0xFFFF。
    /// 绕过 0xF3 命令，等同上位机自己控制擦除时序。
    ///
    /// NOTE: 多 die NOR 时，解锁地址必须加上 chip base，否则解锁序列发给了
    /// die 0 而擦除命令发给了 die N，导致第二 die 永远擦不动。
    /// WaterLink 固件硬编码每颗 NOR chip = 128 MB（word count = 0x4000000）。
    /// </summary>
    private static bool TryEraseWaterLinkSectorPassthrough(
        WaterDeviceProtocol protocol,
        uint byteAddress,
        int timeoutMs)
    {
        if ((byteAddress & 1u) != 0u)
        {
            return false;
        }

        const uint NorChipWords = 128u * 1024u * 1024u / 2u; // 0x0400_0000

        int effectiveTimeoutMs = Timeout.Infinite;
        uint sectorWordAddress = byteAddress >> 1;
        uint chipBase = sectorWordAddress & ~(NorChipWords - 1u);

        // Reset to read-array mode, then issue chip-relative AMD erase commands.
        if (!TryWriteWaterLinkCommandWord(protocol, chipBase + 0x000, 0xF0, effectiveTimeoutMs) ||
            !TryWriteWaterLinkCommandWord(protocol, chipBase + 0x555, 0xAA, effectiveTimeoutMs) ||
            !TryWriteWaterLinkCommandWord(protocol, chipBase + 0x2AA, 0x55, effectiveTimeoutMs) ||
            !TryWriteWaterLinkCommandWord(protocol, chipBase + 0x555, 0x80, effectiveTimeoutMs) ||
            !TryWriteWaterLinkCommandWord(protocol, chipBase + 0x555, 0xAA, effectiveTimeoutMs) ||
            !TryWriteWaterLinkCommandWord(protocol, chipBase + 0x2AA, 0x55, effectiveTimeoutMs) ||
            !TryWriteWaterLinkCommandWord(protocol, sectorWordAddress, 0x30, effectiveTimeoutMs) ||
            !WaitForWaterLinkSectorErase(protocol, byteAddress))
        {
            return false;
        }

        return TryWriteWaterLinkCommandWord(protocol, chipBase + 0x000, 0xF0, Timeout.Infinite);
    }

    private static bool TryWriteWaterLinkCommandWord(
        WaterDeviceProtocol protocol,
        uint wordAddress,
        ushort value,
        int timeoutMs)
    {
        return protocol.TryWriteRom(wordAddress, BitConverter.GetBytes(value), timeoutMs);
    }

    /// <summary>
    /// 等待 chip/sector erase 结束。
    ///
    /// 功耗要点：每次回读 DQ7 都要占用一整条 USB -> MCU -> CPLD -> NOR 总线，
    /// 所以这里刻意采用「首次短探 + 之后长间隔」的策略：命令刚下发的头几十毫秒
    /// 是擦除刚开始的窗口，此时才值得密集探测；一旦确认还在擦除中，就退到
    /// <see cref="ErasePollDelayMs"/> 的长间隔，把总线活动量压到最低。
    /// 对照实验：把 ErasePollDelayMs 改成 20 即可回到旧的高频轮询行为。
    /// </summary>
    private static bool WaitForWaterLinkSectorErase(
        WaterDeviceProtocol protocol,
        uint byteAddress)
    {
        byte[] word = new byte[2];
        int pollDelayMs = ErasePollFirstProbeDelayMs;
        bool firstProbe = true;

        while (true)
        {
            if (!protocol.TryReadRom(byteAddress, word, ErasePollReadTimeoutMs))
            {
                return false;
            }

            if (BitConverter.ToUInt16(word, 0) == 0xFFFF)
            {
                return true;
            }

            Thread.Sleep(pollDelayMs);
            if (firstProbe)
            {
                // 第一次确认「仍在擦除」之后，转入低占空比轮询。
                firstProbe = false;
                pollDelayMs = ErasePollDelayMs;
            }
        }
    }

    private void ProgramNorSectorChunks(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint sectorAddress,
        byte[] sectorData,
        ushort bufferWriteBytes,
        string label,
        int segmentOffset,
        bool emitLogs,
        CancellationToken cancellationToken,
        ref int selectedBucket,
        bool directLegacyAddress = false,
        bool originalBeggarWindow = false,
        Action<int>? onChunkWritten = null)
    {
        bool usesLegacyBanks = programmerKind == ProgrammerKind.BeggarLegacy && !directLegacyAddress;
        // 原版普通合卡以 32 MiB 选窗，F4 携带完整字节地址。选窗缓存始终使用 4 MiB 块号。
        int windowBytes = WaterCartScanner.BucketSizeBytes * (originalBeggarWindow ? 8 : 1);
        for (int offset = 0; offset < sectorData.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int length = Math.Min(NorProgramChunkSizeBytes, sectorData.Length - offset);
            uint absoluteAddress = sectorAddress + (uint)offset;
            uint writeAddress = absoluteAddress;

            if (emitLogs)
            {
                AppendLog(Tf(
                    "log",
                    "write_chunk",
                    "  Write chunk: 0x{0:X6}+0x{1:X4} ({2} bytes, buffer {3} bytes)",
                    sectorAddress, offset, length, bufferWriteBytes));
            }

            if (usesLegacyBanks)
            {
                uint localAddress = absoluteAddress % (uint)windowBytes;
                int bucket = (int)((absoluteAddress - localAddress) / WaterCartScanner.BucketSizeBytes);
                if (!originalBeggarWindow) writeAddress = localAddress;
                length = Math.Min(length, windowBytes - (int)localAddress);
                if (!TrySelectLegacyBeggarBucket(protocol, bucket, ref selectedBucket))
                    throw WriteFailure(absoluteAddress, offset, length);
            }

            byte[] chunk = sectorData.AsSpan(offset, length).ToArray();
            if (!protocol.TryProgramRom(writeAddress, chunk, bufferWriteBytes, Timeout.Infinite))
                throw WriteFailure(absoluteAddress, offset, length);
            onChunkWritten?.Invoke(length);
            offset += length;
        }

        InvalidOperationException WriteFailure(uint address, int offset, int length) => new(
            Tf("error", "segment_program_failed", "Failed to program {0} at offset 0x{1:X}.",
                label, segmentOffset + offset) +
            BuildProgrammerFailureDetail(protocol, address, sectorData.Length, segmentOffset + offset, length));
    }

    private void RestoreGbaBatchBank(WaterDeviceProtocol protocol, int selectedBucket, bool reportFailure = true)
    {
        if (selectedBucket > 0 &&
            !TrySwitchLegacyBeggarBucketLocal(protocol, 0, Timeout.Infinite) && reportFailure)
            throw new IOException(T("error", "erase_restore_bank_failed",
                "Could not restore ROM bank 0.") + " " + protocol.DescribeLastAckFailure());
    }

    private static bool TryEraseLegacyBeggarSector(
        WaterDeviceProtocol protocol,
        uint localByteAddress,
        int timeoutMs)
    {
        if ((localByteAddress & 1u) != 0u)
        {
            return false;
        }

        // The firmware-side F3 handler uses a fixed 2 s watchdog. On slower
        // S70GL02GS sector erases that can expire before the chip reaches read
        // array mode, so we issue the legacy erase sequence directly and poll.
        int effectiveTimeoutMs = Timeout.Infinite;
        uint sectorWordAddress = localByteAddress >> 1;

        return protocol.TryWriteGbaNorCommands([
                (0x555u, 0xAA), (0x2AAu, 0x55), (0x555u, 0x80),
                (0x555u, 0xAA), (0x2AAu, 0x55), (sectorWordAddress, 0x30),
            ], effectiveTimeoutMs) &&
            WaitForLegacyBeggarSectorErase(protocol, localByteAddress);
    }

    private static bool WaitForLegacyBeggarSectorErase(
        WaterDeviceProtocol protocol,
        uint localByteAddress,
        int pollDelayMs = 20)
    {
        byte[] word = new byte[2];

        while (true)
        {
            if (!protocol.TryReadRom(localByteAddress, word, Timeout.Infinite))
            {
                return false;
            }

            if (BitConverter.ToUInt16(word, 0) == 0xFFFF)
            {
                return true;
            }

            Thread.Sleep(pollDelayMs);
        }
    }

    private static bool IsAllBytes(byte[] buffer, byte value)
    {
        foreach (byte item in buffer)
        {
            if (item != value)
            {
                return false;
            }
        }

        return true;
    }

    private static string TrimLogTitle(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        text = text.Trim();
        if (text.Length <= maxLength)
        {
            return text;
        }

        if (maxLength <= 3)
        {
            return text[..maxLength];
        }

        return text[..(maxLength - 3)] + "...";
    }

    private static string FormatSlotListForLog(IEnumerable<int> slots)
    {
        List<int> slotList = slots
            .Distinct()
            .OrderBy(slot => slot)
            .ToList();

        return slotList.Count == 0
            ? LocalizedText.T("value", "none", "None")
            : string.Join(", ", slotList.Select(slot => (slot + 1).ToString("000", CultureInfo.InvariantCulture)));
    }

    private static int CountNorSectors(long totalBytes, NorGeometryInfo geometry)
    {
        int sectorSize = geometry.SectorSizeBytes > 0
            ? geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;

        if (totalBytes <= 0 || sectorSize <= 0)
        {
            return 1;
        }

        return (int)Math.Max(1, (totalBytes + sectorSize - 1) / sectorSize);
    }
}
