using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;
using BuilderSaveKind = GbaMultiMenuBuilder.Models.DetectedSaveTypeKind;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private WaterCartScanResult GbaScanAfterWrite(byte[] image, WaterCartScanResult hardware)
    {
        var result = WaterCartScanner.ScanOfflineRomImage(image);
        result.Geometry = hardware.Geometry;
        result.NorId = hardware.NorId;
        result.RawNorIdHex = hardware.RawNorIdHex;
        result.ChipName = hardware.ChipName;
        result.IsChipRecognized = hardware.IsChipRecognized;
        result.IsChm1 = hardware.IsChm1;
        result.Has01GSaveBackup = hardware.Has01GSaveBackup;
        result.StandardWaterLinkId = hardware.StandardWaterLinkId;
        if (!result.MenuConfig.IsDetected)
            foreach (var entry in result.Entries.Where(entry => !entry.IsMenu && entry.StartBucket == 0))
                entry.AllocatedSizeBytesOverride = image.Length;
        return result;
    }

    internal (TimeSpan Erase, TimeSpan Program) WriteLegacyGbaRomWithLogs(
        byte[] image,
        string label,
        int sectorSizeBytes,
        Action<uint, ushort> writeWord,
        Func<uint, int, byte[]> readRom,
        Action<uint, byte[], ushort> programRom,
        CancellationToken cancellationToken,
        Action? beforeErase = null,
        (int Capacity, int SectorSize, int BufferSize)? writeLayout = null,
        bool emitCompletionSummary = true)
    {
        int effectiveSector = sectorSizeBytes > 0 ? sectorSizeBytes : WaterWlMappingCodec.SectorSize;
        int estSectors = Math.Max(1, (image.Length + effectiveSector - 1) / effectiveSector);
        int writeUnits = Math.Max(1, (image.Length + 4095) / 4096);
        uint endAddress = (uint)Math.Max(0, image.Length - 1);

        AppendLog(Tf(
            "log",
            "program_segment_begin",
            "Program segment {0}/{1}: {2} | 0x{3:X6}-0x{4:X6} | {5} sector(s)",
            1, 1, label, 0u, endAddress, estSectors));

        bool didErase = false;
        int written = 0;
        int lastLoggedWriteSector = 0;
        var timing = LegacyGbaRomWriter.Write(
            image,
            writeWord,
            readRom,
            programRom,
            Thread.Sleep,
            (current, total, step) =>
            {
                if (step == "erase")
                {
                    int done = Math.Clamp(total - current + 1, 1, total);
                    int eraseStep = Math.Max(8, (total + 15) / 16);
                    if (total <= 4 || done == 1 || done == total || done % eraseStep == 0)
                    {
                        AppendProgressLog("legacy-rom:erase", Tf(
                            "log",
                            "erase_segment_progress",
                            "Erase | {0}: sector {1}/{2}",
                            label, done, total));
                    }
                    return;
                }
                if (step != "write") return;
                AdvanceMeasuredProgress(current - written, 1);
                written = current;
                int doneSector = Math.Min(estSectors, (current + effectiveSector - 1) / effectiveSector);
                int writeStep = Math.Max(8, (estSectors + 15) / 16);
                if (doneSector > lastLoggedWriteSector &&
                    (estSectors <= 4 || doneSector == 1 || doneSector == estSectors || doneSector % writeStep == 0))
                {
                    lastLoggedWriteSector = doneSector;
                    AppendProgressLog("legacy-rom:write", Tf(
                        "log",
                        "program_segment_progress",
                        "Write | {0}: sector {1}/{2}",
                        label, doneSector, estSectors));
                }
            },
            cancellationToken,
            beforeErase: beforeErase,
            startSectorErase: StartLandscapeErase,
            finishSectorErase: FinishLegacyRomSectorErase,
            beginErase: count =>
            {
                didErase = true;
                BeginMeasuredProgressPhase(count, true, BuildProgressDetailText(label, "progress_phase_erase", "Erase"));
                AppendLog(Tf(
                    "log",
                    "program_segment_erase_prepare",
                    "Erase-before-write: {0} | {1} sector(s)",
                    label, count));
            },
            beginProgram: () =>
            {
                if (!didErase)
                {
                    AppendLog(Tf(
                        "log",
                        "legacy_rom_erase_skipped",
                        "Erase skipped: {0} (head already FF)",
                        label));
                }
                BeginMeasuredProgressPhase(writeUnits, false, BuildProgressDetailText(label, "progress_phase_write", "Write"), image.Length);
                AppendLog(Tf(
                    "log",
                    "legacy_rom_program_begin",
                    "Start writing: {0} | 0x{1:X6}-0x{2:X6} | {3}",
                    label, 0u, endAddress, FormatMiBSize(image.Length)));
            },
            writeLayout: writeLayout);

        if (emitCompletionSummary)
            CompleteLegacyGbaRomProgress(image.Length, timing);
        return timing;
    }

    private void ProgramLegacyGbaTitleSector(WaterDeviceProtocol protocol, NorGeometryInfo geometry, byte[] sector,
        string label, CancellationToken cancellationToken)
    {
        int units = (sector.Length + 4095) / 4096;
        BeginMeasuredProgress(label, sector.Length, units);
        WriteLegacyGbaRomWithLogs(
            sector,
            label,
            sector.Length,
            (address, value) =>
            {
                if (!protocol.TryWriteGbaNorCommands([(address, value)], Timeout.Infinite))
                    throw new IOException(ClientText.T("client", "legacy_command_ack", "No ACK received for the Beggar ROM command."));
            },
            (address, length) =>
            {
                byte[] data = new byte[length];
                if (!protocol.TryReadRom(address, data))
                    throw new IOException(ClientText.T("client", "legacy_read_failed", "Beggar ROM read failed."));
                return data;
            },
            (address, data, bufferBytes) =>
            {
                if (!protocol.TryProgramRom(address, data, bufferBytes, Timeout.Infinite))
                    throw new IOException(ClientText.T("client", "legacy_data_ack", "No ACK received for the Beggar ROM data."));
            },
            cancellationToken,
            writeLayout: (geometry.DeviceSizeBytes, sector.Length, geometry.BufferWriteBytes));
    }

    private BuildRequest CreateGbaConversionRequest(WaterCartScanResult scan, BurnProfileMode mode,
        string menuPath, string outputPath, IReadOnlyList<BuildGameEntry> games)
    {
        bool battery = IsBatteryPresentForSelectedMode(mode);
        FlashCartMode flashMode = mode switch
        {
            BurnProfileMode.Chm1 => FlashCartMode.Chm1,
            BurnProfileMode.Chm1NoBattery => FlashCartMode.Chm1NoBattery,
            BurnProfileMode.WaterLinkSram or BurnProfileMode.WaterLinkMultiNor => FlashCartMode.WaterlineVirtualIron,
            _ => battery ? FlashCartMode.WithBattery : FlashCartMode.NoBattery,
        };
        var geometry = scan.Geometry;
        var knownCartridge = ResolveBatterylessCartridge(scan);
        var cartridge = knownCartridge is null
            ? new CartridgeDefinition(0, scan.ChipName, geometry.DeviceSizeBytes, geometry.SectorSizeBytes, 0x80000)
            : knownCartridge with { FlashSize = geometry.DeviceSizeBytes, SectorSize = geometry.SectorSizeBytes };
        var menuType = GetSelectedGbaMenuSelection() switch
        {
            GbaMenuSelection.Universal => GbaMenuType.NsMenu,
            GbaMenuSelection.Simplified => GbaMenuType.SimplifiedNsMenu,
            _ => GbaMenuType.Classic,
        };
        return new(menuPath, outputPath, null, null, cartridge, 0x400000, flashMode, menuType, battery, false, games);
    }

    private static BuildGameEntry GbaConversionGame(string path, string title, DetectedSaveTypeInfo save,
        bool patchSram, bool batteryless, bool alreadyPatched = false, bool needsExpansion = false, string? cover = null,
        int? saveSlot = null, byte? menuSaveType = null) =>
        new(true, title, path, saveSlot, 0, patchSram, save.Kind == DetectedSaveTypeKind.Sram || patchSram,
            batteryless && !alreadyPatched, alreadyPatched, needsExpansion, (BuilderSaveKind)(int)save.Kind,
            false, false, 1, cover, MenuSaveType: menuSaveType);

    private static byte? ResolveGbaConversionDesiredSaveType(
        DetectedSaveTypeInfo detected,
        PendingRomImportItem? pendingItem = null,
        WaterCartEntry? cartEntry = null,
        WaterCartScanResult? sourceScan = null)
    {
        if (pendingItem is not null)
        {
            return ResolveLegacyMenuSaveTypeOverride(pendingItem);
        }

        if (sourceScan?.MenuConfig is { IsDetected: true, Status.BatteryPresent: true } &&
            cartEntry?.SaveType is byte existingSaveType and > 0)
        {
            return existingSaveType;
        }

        return ResolveLegacyMenuSaveTypeOverride(detected);
    }

    private static byte? ResolveGbaConversionPreferredSaveIndex(
        PendingRomImportItem? pendingItem,
        WaterCartEntry? cartEntry,
        WaterCartScanResult? sourceScan) =>
        pendingItem is null &&
        sourceScan?.MenuConfig is { IsDetected: true, Status.BatteryPresent: true } &&
        cartEntry?.SaveType is > 0
            ? cartEntry.SaveIndex
            : null;

    // 带电池合卡整卡构建时，按增量导入相同的容量规则确定 SaveType 并分配不冲突的存档槽。
    private IReadOnlyList<BuildGameEntry> AssignGbaConversionSaveSlots(
        WaterCartScanResult layout,
        BurnProfileMode mode,
        int menuRomLength,
        IReadOnlyList<BuildGameEntry> games,
        IReadOnlyList<byte?> desiredSaveTypes,
        IReadOnlyList<byte?> preferredSaveIndexes)
    {
        if (!IsBatteryPresentForSelectedMode(mode) || games.Count == 0)
        {
            return games;
        }

        var probeRequest = CreateGbaConversionRequest(layout, mode, string.Empty, string.Empty, []);
        int maxSaveSlots = CompilationBuilder.GetMaxBatterySaveSlotCount(
            menuRomLength,
            probeRequest.Cartridge,
            probeRequest.FlashCartMode);
        byte[] resolvedTypes = new byte[games.Count];
        int?[] assignedSlots = new int?[games.Count];
        HashSet<int> usedSlots = [];

        for (int i = 0; i < games.Count; i++)
        {
            byte saveType = desiredSaveTypes[i] ?? 2;
            resolvedTypes[i] = saveType;
            if (saveType == 0)
            {
                continue;
            }

            if (preferredSaveIndexes[i] is byte existing && existing < maxSaveSlots && usedSlots.Add(existing))
            {
                assignedSlots[i] = existing + 1;
            }
        }

        for (int i = 0; i < games.Count; i++)
        {
            if (resolvedTypes[i] == 0 || assignedSlots[i].HasValue)
            {
                continue;
            }

            if (UsesChm1Mode(mode))
            {
                byte allocated = Chm1Layout.AllocateSaveSlot(usedSlots, maxSaveSlots);
                usedSlots.Add(allocated);
                assignedSlots[i] = allocated + 1;
                continue;
            }

            int nextSlot = -1;
            for (int candidate = 0; candidate < maxSaveSlots; candidate++)
            {
                if (usedSlots.Add(candidate))
                {
                    nextSlot = candidate;
                    break;
                }
            }

            if (nextSlot < 0)
            {
                throw new InvalidOperationException(
                    Tf("error", "legacy_mode_no_save_slot", "No free legacy save slot remains for {0}.", games[i].Title));
            }

            assignedSlots[i] = nextSlot + 1;
        }

        BuildGameEntry[] result = new BuildGameEntry[games.Count];
        for (int i = 0; i < games.Count; i++)
        {
            result[i] = games[i] with
            {
                SaveSlot = assignedSlots[i],
                MenuSaveType = resolvedTypes[i],
            };
        }

        return result;
    }
}
