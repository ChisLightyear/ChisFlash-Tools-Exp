using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;
using BuilderSaveKind = GbaMultiMenuBuilder.Models.DetectedSaveTypeKind;

namespace ChisFlashWaterClient;

public partial class Form1
{
    // 未取得卡内配置时只为本次写入准备寻址范围，分析面板仍保留原始读数。
    private async Task BurnWithManualGbaLayoutAsync()
    {
        var target = currentScanResult!;
        var measured = target.Geometry;
        int bucket = WaterCartScanner.BucketSizeBytes;
        long required = bucket + workspaceRows.Sum(row => (long)Math.Max(1,
            (GetWorkspaceRowAllocatedSizeBytes(row) + (long)bucket - 1) / bucket) * bucket);
        long mappedEnd = target.Entries.SelectMany(entry => entry.PhysicalBuckets)
            .Select(block => ((long)block + 1) * bucket).DefaultIfEmpty(0).Max();
        int sector = !measured.IsCfiWindowBlank && measured.SectorSizeBytes > 0 ? measured.SectorSizeBytes : WaterWlMappingCodec.SectorSize;
        int capacity = !measured.IsCfiWindowBlank && measured.DeviceSizeBytes > 0 ? measured.DeviceSizeBytes :
            IsGbaSingleProfileSelected() ? ChisFlash10Image.CapacityBytes :
            checked((int)Math.Max(Math.Max(required, mappedEnd), (long)WaterWlMappingCodec.MinimumBucketCount * bucket));
        var layout = measured.CopyForWrite(capacity, sector);
        target.Geometry = layout;
        try { await ApplyQueueActionAsync(); }
        finally
        {
            target.Geometry = measured;
            if (ReferenceEquals(currentScanResult?.Geometry, layout))
            {
                currentScanResult!.Geometry = measured;
                labelCapacityValue.Text = BuildCapacityValueText(currentScanResult);
                labelSectorInfoValue.Text = FormatSectorSummary(measured);
            }
        }
    }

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

    private async Task BurnSingleGbaAsync(PendingRomImportItem? queued = null)
    {
        if (activeBurnCancellation is not null) { RequestActiveBurnCancellation(); return; }
        if (isBusy || (queued is null && gbaSingleRom is null && !gbaSingleNeedsRelocation)) return;
        byte[]? sourceRom = queued is null ? gbaSingleRom : File.ReadAllBytes(queued.FilePath);
        if (queued is not null && !WaterCartScanner.HasValidGbaHeader(sourceRom!))
            throw new InvalidDataException(ClientText.T("client", "gba_header_invalid", "No valid GBA header was found."));
        string gameName = queued?.FileName ?? gbaSingleRomName;
        bool patch = queued?.ApplyWaitcntPatch ?? gbaSingleWaitcntPatch;
        if (!EnsureSelectedPortHasActiveScan(out string scanReason)) throw new InvalidOperationException(scanReason);
        if (!EnsureCurrentScanIsWritable(out string reason)) throw new InvalidOperationException(reason);
        var scan = currentScanResult!;

        var kind = GetRequiredSelectedProgrammerKind();

        var patchItem = queued ?? singleGbaPatchItem;
        string? headerTitle = GetRomHeaderTitleDraft(queued) ?? (sourceRom is null
            ? GetRomHeaderTitleDraft(GetInstalledGbaSingleTitleTarget()) : GetRomHeaderTitleDraft(sourceRom));
        if (sourceRom is not null && patchItem is not null)
            sourceRom = await PrepareSelectedGamePatchesAsync(patchItem, sourceRom, scan, patch);
        long length = sourceRom?.Length ?? (long)GetGbaSingleGame()!.LogicalBucketCount * WaterCartScanner.BucketSizeBytes;
        // 盖中盖兼容路径在烧录时读取 CFI，全 00／全 FF 的扫描结果交给现场读取处理。
        if (length <= 0 || length > ChisFlash10Image.CapacityBytes ||
            (!scan.Geometry.IsCfiWindowBlank && scan.Geometry.DeviceSizeBytes > 0 && length > scan.Geometry.DeviceSizeBytes))
            throw new InvalidDataException(ClientText.T("client", "game_length_invalid", "The game length is invalid or exceeds the detected NOR capacity."));
        byte[]? image = sourceRom is null ? null : ChisFlash10Image.Build(sourceRom);
        if (image is not null && patchItem is null && patch) Services.WaitcntPatchService.Apply(image);
        if (image is not null) ValidateReplacementRomLength(image.Length, queued?.ReplacementCapacityBytes ?? gbaSingleReplacementCapacityBytes, gameName);
        string patchText = sourceRom is not null && patchItem is not null ? FormatPendingPatchDisplay(patchItem) :
            sourceRom is not null && patch ? ClientText.T("client", "single_waitcnt_notice", "Apply the WAITCNT patch selected in the list. ") : ClientText.T("client", "single_original_notice", "Write the original ROM. ");
        if (MessageBox.Show(this, (HasPendingGbaWorkspaceClear() ? GbaWorkspaceClearConfirmation() + "\n\n" : string.Empty) + ClientText.Tf("client", "single_burn_confirm", "Write {0} ({1}) from address 0?\n\nThis overwrites the existing content in that range.\n{2}\nData on the separate save chip will be preserved.", sourceRom is null ? GetGbaSingleGame()!.Title : gameName, FormatMiBSize(length), patchText.TrimEnd()) + GbaMappedHeadEraseNotice(scan),
            ClientText.T("client", "single_burn_title", "Burn Single-Game ROM"), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        string port = GetSelectedPortName()!;
        bool directLegacyErase = UseDirectGbaWorkspaceErase(scan, GetSelectedBurnProfileMode());
        using var cancellation = new CancellationTokenSource();
        activeBurnCancellation = cancellation; isBurnCancellationRequested = false;
        SetBusy(true, ClientText.T("client", "single_burning", "Burning single-game ROM…"));
        bool succeeded = false;
        try
        {
            if (image is null)
                image = await Task.Run(() => { using var protocol = new WaterDeviceProtocol(port); OpenProgrammerProtocol(protocol, kind); return ReadGbaSingleSource(protocol, kind, (int)length); });
            if (headerTitle is not null) GbaRomHeaderTitle.Write(image, headerTitle);
            uint[] clearSectors = PendingGbaWorkspaceEraseSectors(scan, [new WaterNorWriteSegment { Data = image }]);
            await Task.Run(() =>
            {
                using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
                OpenProgrammerProtocol(protocol, kind);
                if (kind == ProgrammerKind.BeggarLegacy)
                {
                    string title = ClientText.T("client", "single_rom", "Single-game ROM");
                    int writeUnits = (image.Length + 4095) / 4096;
                    int sectorSize = ResolveGbaPpbSectorSizeBytes(scan);
                    BeginMeasuredProgress(title, image.Length + (long)clearSectors.Length * scan.Geometry.SectorSizeBytes, writeUnits + clearSectors.Length);
                    WriteLegacyGbaRomWithLogs(
                        image,
                        title,
                        sectorSize,
                        (address, word) => { if (!protocol.TryWriteGbaNorCommands([(address, word)], Timeout.Infinite)) throw new IOException(ClientText.T("client", "single_command_ack", "No ACK received for the single-game ROM command.")); },
                        (address, length) => { byte[] data = new byte[length]; if (!protocol.TryReadRom(address, data, Timeout.Infinite)) throw new IOException(ClientText.T("client", "single_status_failed", "Failed to read the single-game ROM status.")); return data; },
                        (address, data, buffer) => { if (!protocol.TryProgramRom(address, data, buffer, Timeout.Infinite)) throw new IOException(ClientText.T("client", "single_data_ack", "No ACK received for the single-game ROM data.")); },
                        cancellation.Token,
                        beforeErase: clearSectors.Length == 0 ? null :
                            () => EraseGbaWorkspaceSectors(protocol, kind, scan, clearSectors, directLegacyErase, cancellation.Token),
                        writeLayout: (scan.Geometry.DeviceSizeBytes, sectorSize, scan.Geometry.BufferWriteBytes));
                }
                else
                {
                    int sector = scan.Geometry.SectorSizeBytes;
                    if (sector <= 0) throw new InvalidDataException(ClientText.T("client", "nor_sector_unread", "No valid NOR sector size has been read."));
                    int size = checked((image.Length + sector - 1) / sector * sector);
                    byte[] aligned = Enumerable.Repeat((byte)255, size).ToArray(); image.CopyTo(aligned, 0);
                    var segment = new WaterNorWriteSegment { StartAddress = 0, Data = aligned, Label = ClientText.T("client", "single_rom", "Single-game ROM") };
                    BeginMeasuredProgress(ClientText.T("client", "single_rom", "Single-game ROM"), CountSegmentProgressWorkBytes(segment, scan.Geometry) + (long)clearSectors.Length * sector, CountSegmentProgressUnits(segment, scan.Geometry) + clearSectors.Length);
                    EraseGbaWorkspaceSectors(protocol, kind, scan, clearSectors, directLegacyErase, cancellation.Token);
                    ProgramNorSegments(protocol, kind, scan.Geometry, [segment], cancellation.Token);
                    CompleteGbaRomProgress(protocol);
                }
            });
            var refreshed = GbaScanAfterWrite(image, scan);
            gbaSingleRom = null; gbaSingleRomSave = null; gbaSingleRomName = string.Empty;
            if (queued is not null) pendingImportItems.Remove(queued);
            ApplyScanResult(refreshed, false);
            succeeded = true;
            AppendLog(ClientText.T("client", "single_write_log", "Single-game ROM write completed without additional ROM readback verification."));
        }
        finally
        {
            activeBurnCancellation = null; isBurnCancellationRequested = false;
            if (!succeeded) { AbortMeasuredProgress(); currentScanResult = null; lastScannedPortName = string.Empty; }
            SetBusy(false, succeeded ? ClientText.T("client", "single_write_done", "Single-game ROM write complete") : ClientText.T("client", "operation_reanalyze", "Operation ended. Analyze the cartridge again."));
        }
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

    private async Task BurnGbaConversionAsync(bool repackMappedGames = false)
    {
        EnsureGbaMulticartSupported();
        if (activeBurnCancellation is not null) { RequestActiveBurnCancellation(); return; }
        if (isBusy || !repackMappedGames && !IsGbaConversionDraft()) return;
        if (!EnsureSelectedPortHasActiveScan(out string scanReason)) throw new InvalidOperationException(scanReason);
        if (!EnsureCurrentScanIsWritable(out string reason)) throw new InvalidOperationException(reason);
        var scan = currentScanResult!;
        var rows = workspaceRows.Where(row => row.PendingItem is not null).ToArray();
        string eraseNotice = GbaMappedHeadEraseNotice(scan);
        bool keep = false;
        if (repackMappedGames)
        {
            string message = ShellText("所选旧菜单使用连续游戏区。将按工作区顺序重排游戏并写入菜单，覆盖原游戏布局和头部菜单区。",
                "The selected legacy menu uses contiguous games. Write the workspace games in order and replace the current game layout and menu area?");
            if (MessageBox.Show(this, message + eraseNotice, buttonQueueBurn.Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        }
        else
        {
            var decision = ConfirmGbaConversion(rows.Length, eraseNotice);
            if (!decision.HasValue) return;
            keep = decision.Value;
        }
        int keptGameIndex = keep ? workspaceRows.FindIndex(row => row.CartEntry is not null && row.PendingItem is null) : -1;
        bool mappedSource = GetGbaSingleGame() is { } current && (current.FoundInMenuConfig || current.FoundInWlMapping);
        int keepBytes = keep ? GetGbaPreservationLength() : 0;
        if (!repackMappedGames && !keep && rows.Length == 0) { await ImportRomFilesAsync([], conversionConfirmed: true); return; }
        if (rows.Any(row => row.PendingItem!.ImportedPlatform is not (null or RomPlatform.Gba))) throw new InvalidDataException(ClientText.T("client", "gba_games_only", "A GBA multicart list can only contain GBA games."));
        if (!repackMappedGames && !TryValidateWorkspaceCapacity(rows, keep, out reason)) throw new InvalidDataException(reason);
        var mode = GetSelectedBurnProfileMode();
        bool moveHead = keep && !mappedSource && GetGbaSingleGame()!.StartBucket == 0;
        bool fragmented = UsesWlTargetPlanningMode(mode);
        byte[]? retainedData = null;
        byte[] menu = LoadSelectedGbaMenuRom(UsesWlTargetPlanningMode(mode), out _);
        string port = GetSelectedPortName()!;
        var kind = GetRequiredSelectedProgrammerKind();
        string staging = Path.Combine(Path.GetTempPath(), "ChisFlash-GBA-conversion", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        using var cancellation = new CancellationTokenSource();
        activeBurnCancellation = cancellation; isBurnCancellationRequested = false;
        SetBusy(true, ClientText.T("client", "multicart_preparing", "Preparing multicart image…"));
        bool writeStarted = false, succeeded = false;
        try
        {
            string menuPath = Path.Combine(staging, "menu.gba");
            File.WriteAllBytes(menuPath, menu);
            var games = rows.Select((row, index) => GbaConversionGame(PrepareGbaConversionWaitcnt(row.PendingItem!, staging, index), GetWorkspaceRowDisplayTitle(row),
                row.PendingItem!.SaveTypeInfo, row.PendingItem.WantsSram(mode), row.PendingItem.WantsBatteryless(mode),
                row.PendingItem.BatterylessAlreadyPatched, row.PendingItem.BatterylessCanExpand, row.PendingItem.CoverPath)).ToList();
            var desiredSaveTypes = rows.Select(row => ResolveGbaConversionDesiredSaveType(row.PendingItem!.SaveTypeInfo, row.PendingItem)).ToList();
            var preferredSaveIndexes = rows.Select(_ => (byte?)null).ToList();
            if (repackMappedGames)
            {
                var retained = workspaceRows.Select((row, index) => (row, index))
                    .Where(pair => pair.row.PendingItem is null && pair.row.CartEntry is not null)
                    .Select(pair => (Entry: pair.row.CartEntry!, Title: GetWorkspaceRowDisplayTitle(pair.row), pair.index)).ToList();
                await Task.Run(() =>
                {
                    using var protocol = new WaterDeviceProtocol(port);
                    OpenProgrammerProtocol(protocol, kind);
                    foreach (var (entry, title, index) in retained)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        var original = ReadMappedGbaRomFromDevice(protocol, kind, entry);
                        string path = Path.Combine(staging, $"retained-{index}.gba");
                        File.WriteAllBytes(path, original);
                        var retainedSave = ChisFlash10Image.Analyze(original);
                        games.Insert(index, GbaConversionGame(path, title, retainedSave, false, false));
                        desiredSaveTypes.Insert(index, ResolveGbaConversionDesiredSaveType(retainedSave, null, entry, scan));
                        preferredSaveIndexes.Insert(index, ResolveGbaConversionPreferredSaveIndex(null, entry, scan));
                    }
                });
            }
            if (keep)
            {
                int readLength = moveHead && fragmented ? Math.Min(keepBytes, GbaCardWritePlan.HeadBytes) : keepBytes;
                var source = GetGbaSingleGame()!;
                byte[] original = await Task.Run(() =>
                {
                    using var protocol = new WaterDeviceProtocol(port);
                    OpenProgrammerProtocol(protocol, kind);
                    return mappedSource ? ReadMappedGbaRomFromDevice(protocol, kind, source)
                        : ReadRomRangeFromDevice(protocol, kind, source.StartAddress, readLength);
                });
                if (moveHead) retainedData = original;
                string originalPath = Path.Combine(staging, "current-game.gba");
                File.WriteAllBytes(originalPath, original);
                var save = ChisFlash10Image.Analyze(original);
                if (kind == ProgrammerKind.BeggarLegacy && IsBatteryPresentForSelectedMode(mode))
                {
                    byte[] sram = await Task.Run(() => { using var protocol = new WaterDeviceProtocol(port); OpenProgrammerProtocol(protocol, kind); return ReadBeggarChipSave(protocol, 0x20000); });
                    File.WriteAllBytes(Path.ChangeExtension(originalPath, ".sav"), sram);
                }
                games.Insert(keptGameIndex, GbaConversionGame(originalPath, GetGbaSingleGame()!.Title, save,
                    !moveHead && save.Kind is not (DetectedSaveTypeKind.None or DetectedSaveTypeKind.Unknown or DetectedSaveTypeKind.Sram),
                    !moveHead && UsesBatterylessPatch(mode)));
                desiredSaveTypes.Insert(keptGameIndex, ResolveGbaConversionDesiredSaveType(save, null, source, scan));
                preferredSaveIndexes.Insert(keptGameIndex, ResolveGbaConversionPreferredSaveIndex(null, source, scan));
            }
            var assignedGames = AssignGbaConversionSaveSlots(scan, mode, menu.Length, games, desiredSaveTypes, preferredSaveIndexes);
            var request = CreateGbaConversionRequest(scan, mode, menuPath, Path.Combine(staging, "multicart.gba"), assignedGames);
            byte[] image = await Task.Run(() =>
            {
                var result = new CompilationBuilder().Build(request, null, cancellation.Token);
                if (result.SkippedTitles.Count > 0) throw new InvalidDataException(ClientText.T("client", "multicart_no_space", "There is not enough space for all games. The cartridge has not been erased or written."));
                return GbaCardWritePlan.CompleteMapping(File.ReadAllBytes(result.OutputPath), UsesWaterLinkTargetMode(mode),
                    scan.Geometry.DeviceSizeBytes, WaterWlMappingCodec.IsChimeraConfiguration(scan));
            });
            var refreshed = GbaScanAfterWrite(image, scan);
            for (int index = 0; index < rows.Length; index++)
                if (rows[index].PendingItem is { ReplacementCapacityBytes: > 0 } item)
                    EnsureReplacementRomFits(item, checked(refreshed.MenuConfig.Items[repackMappedGames ? workspaceRows.IndexOf(rows[index]) : index + (keep && index >= keptGameIndex ? 1 : 0)].RomSizeBlocks * WaterRomImportPlanner.BlockSizeBytes));
            IReadOnlyList<WaterNorWriteSegment> segments;
            if (retainedData is not null)
            {
                var compiled = refreshed;
                (segments, refreshed) = await Task.Run(() => GbaCardWritePlan.RelocateHead(image, compiled, scan,
                    keptGameIndex, keepBytes, retainedData, fragmented, UsesChm1Mode(mode)), cancellation.Token);
            }
            else segments = GbaCardWritePlan.Multicart(image, scan.Geometry.DeviceSizeBytes, scan.Geometry.SectorSizeBytes);
            uint[] clearSectors = PendingGbaWorkspaceEraseSectors(scan, segments);
            bool directLegacyErase = UseDirectGbaWorkspaceErase(scan, mode);
            await Task.Run(() =>
            {
                using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
                OpenProgrammerProtocol(protocol, kind);
                BeginMeasuredProgress(ClientText.T("client", "conversion_title", "Convert to Multicart"), segments.Sum(segment => CountSegmentProgressWorkBytes(segment, scan.Geometry)) + (long)clearSectors.Length * scan.Geometry.SectorSizeBytes, segments.Sum(segment => CountSegmentProgressUnits(segment, scan.Geometry)) + clearSectors.Length);
                writeStarted = true;
                EraseGbaWorkspaceSectors(protocol, kind, scan, clearSectors, directLegacyErase, cancellation.Token);
                ProgramNorSegments(protocol, kind, scan.Geometry, segments, cancellation.Token, mode);
                CompleteGbaRomProgress(protocol);
            });
            pendingImportItems.Clear(); workspaceRows.Clear();
            gbaIncludeCartGameInDraft = false;
            ApplyScanResult(refreshed, false);
            succeeded = true;
            AppendLog(ClientText.T("client", "multicart_write_log", "Multicart menu and games written without additional ROM readback verification."));
        }
        finally
        {
            activeBurnCancellation = null; isBurnCancellationRequested = false;
            if (!succeeded) { AbortMeasuredProgress(); if (writeStarted) { currentScanResult = null; lastScannedPortName = string.Empty; } }
            SetBusy(false, succeeded ? ClientText.T("client", "conversion_done", "Multicart conversion complete") : ClientText.T("client", "draft_preserved", "Operation ended. The draft has been preserved."));
            // 仅删除本次创建的独立暂存目录。
            try { Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private bool? ConfirmGbaConversion(int pendingGames, string headEraseNotice)
    {
        bool keep = false;
        using var dialog = CreateGbaConversionDialog(pendingGames, headEraseNotice, preserve => keep = preserve);
        return dialog.ShowDialog(this) == DialogResult.OK ? keep : null;
    }

    private Form CreateGbaConversionDialog(int pendingGames, string headEraseNotice, Action<bool> confirm)
    {
        var dialog = new Form { Text = ClientText.T("client", "conversion_title", "Convert to Multicart"), Font = Font, Width = LogicalToDeviceUnits(600), Height = LogicalToDeviceUnits(320), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var menuRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        menuRow.Controls.Add(new Label { Text = ClientText.T("client", "multicart_menu_prefix", "Multicart menu:") + " " + gbaDraftMenuName, AutoSize = true, Padding = new Padding(0, 5, 6, 0) });
        layout.Controls.Add(menuRow, 0, 0);
        WaterCartEntry? currentGame = GetGbaSingleGame();
        bool canKeep = currentGame is not null && gbaIncludeCartGameInDraft &&
            workspaceRows.Any(row => row.CartEntry is not null && row.PendingItem is null);
        var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Visible = canKeep };
        var preserve = new CheckBox { AutoSize = true, Checked = canKeep, Text = ShellText(
            $"保留卡内游戏《{currentGame?.Title}》", $"Keep {currentGame?.Title} on the cartridge") };
        options.Controls.Add(preserve);
        layout.Controls.Add(options, 0, 1);
        var note = new Label { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 8, 0, 8) };
        void ShowChoice()
        {
            string detail = !preserve.Checked ? ShellText("旧游戏不加入新菜单。", "The old game will be omitted.") :
                currentGame!.StartBucket == 0 && UsesWlTargetPlanningMode(GetSelectedBurnProfileMode())
                ? ShellText("只搬移旧游戏的首个 4 MiB 块，其余块原位保留。", "Move only the first 4 MiB block. The remaining blocks stay in place.")
                : ShellText("整个旧游戏将搬到连续游戏区。", "Move the entire old game to a contiguous range.");
            if (preserve.Checked && KnownGbaSourceLength(currentGame) == 0)
            {
                string range = FormatMiBSize(GetGbaPreservationLength());
                detail += ShellText($" 旧 ROM 长度未知，自动预留 {range}。", $" Original ROM length unknown; reserving {range}.");
            }
            note.Text = ShellText($"将加入 {pendingGames} 个新游戏。", $"Add {pendingGames} new game(s).") +
                (canKeep ? "\n" + detail : "") + "\n" +
                ShellText("先写游戏，最后覆盖前 4 MiB 写入菜单。未保留的旧内容可能被覆盖。",
                    "Games are written first, then the menu replaces the first 4 MiB. Other existing content may be overwritten.") +
                (HasPendingGbaWorkspaceClear() ? "\n" + GbaWorkspaceClearConfirmation() : "") + headEraseNotice;
        }
        preserve.CheckedChanged += (_, _) => ShowChoice();
        ShowChoice();
        layout.Controls.Add(note, 0, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = ClientText.T("client", "start_burn", "Start Burn"), AutoSize = true };
        var cancel = new Button { Text = ClientText.T("client", "cancel", "Cancel"), DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, _) =>
        {
            confirm(preserve.Checked);
            dialog.DialogResult = DialogResult.OK;
        };
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 3);
        dialog.Controls.Add(layout); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        return dialog;
    }
}
