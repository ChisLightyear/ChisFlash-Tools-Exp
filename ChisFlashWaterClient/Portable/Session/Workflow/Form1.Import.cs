using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private const int NorProgramChunkSizeBytes = 4096;

    private static readonly byte[] CapacityPlanningPlaceholderRom = [0x00];

    private sealed class PlannedWorkspaceImport
    {
        public PendingRomImportItem PendingItem { get; init; } = null!;
        public WaterRomImportPlan Plan { get; init; } = null!;
        public IReadOnlyList<WaterNorWriteSegment> WriteSegments { get; set; } = [];
    }

    private sealed class PendingRomPreparation
    {
        public PendingRomImportItem PendingItem { get; init; } = null!;
        public Task<byte[]>? PatchedRomTask { get; init; }
        public byte[]? PreparedRomBytes { get; set; }
    }

    private sealed class WorkspaceMetadataPlan
    {
        public WaterMenuConfigInfo MenuConfig { get; init; } = new();
        public byte[] ItemListSector { get; set; } = [];
        public List<(uint Address, byte[] Data, string Label)> CoverSectors { get; set; } = [];
        public byte[]? CoverMenuArea { get; set; }
        public byte[]? MenuHeaderSector { get; set; }
        public string? MenuHeaderTitle { get; set; }
        public byte[]? StatusSector { get; set; }
        public WaterWlMappingInfo? WlMapping { get; set; }
        public byte[]? MappingSector { get; set; }
    }

    private sealed class WorkspaceHeadAreaRewritePlan
    {
        public bool UsesWlMode { get; init; }
        public byte[] HeadAreaImage { get; init; } = [];
        public string HeadAreaLabel { get; init; } = string.Empty;
        public string MenuRomPath { get; init; } = string.Empty;
        public string MenuHeaderTitle { get; init; } = string.Empty;
    }

    private PendingRomImportItem CreatePendingRomImportItem(
        string filePath,
        string? sourceImportKey = null,
        string? displayTitleOverride = null,
        bool importedFromMulticart = false,
        bool? isGbcWorkspaceModeOverride = null)
    {
        if(Path.GetExtension(filePath).Equals(".zip",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("ZIP must be expanded before ROM analysis.");
        GbaMultiMenuBuilder.Md.MdCartridgePolicy.RejectImport(filePath);
        FileInfo info = new(filePath);
        byte[] romBytes = File.ReadAllBytes(filePath);
        bool isGbcImport = (isGbcWorkspaceModeOverride ?? IsGbcWorkspaceMode()) ||
            Path.GetExtension(filePath).Equals(".gb", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(filePath).Equals(".gbc", StringComparison.OrdinalIgnoreCase);
        string displayTitle = WaterMenuConfigCodec.NormalizeTitle(displayTitleOverride ?? Path.GetFileNameWithoutExtension(filePath));
        string fileName = string.IsNullOrWhiteSpace(displayTitleOverride)
            ? info.Name
            : $"{displayTitle}{Path.GetExtension(filePath)}";
        string headerTitle;
        DetectedSaveTypeInfo saveTypeInfo;
        GameBoyRomMetadata? gameBoyMetadata = null;
        string patchTargetIdentifier;
        string appliedPatchIdentifier;
        BatterylessPatchInspection batterylessInspection;
        BatterylessPatchInspection? preparedBatterylessInspection = null;

        if (isGbcImport)
        {
            GameBoyRomMetadata metadata = GameBoyRomHeaderService.Read(filePath, romBytes);
            gameBoyMetadata = metadata;
            headerTitle = WaterMenuConfigCodec.NormalizeTitle(metadata.HeaderTitle);
            int effectiveSaveBytes = metadata.CartridgeType is 0x05 or 0x06
                ? 0x200
                : GetGbcSramLength(metadata);
            saveTypeInfo = effectiveSaveBytes <= 0
                ? new DetectedSaveTypeInfo(DetectedSaveTypeKind.None, null)
                : new DetectedSaveTypeInfo(DetectedSaveTypeKind.Sram, effectiveSaveBytes switch
                {
                    <= 0x200 => "SRAM 512B",
                    <= 0x800 => "SRAM 2K",
                    <= 0x2000 => "SRAM 8K",
                    <= 0x8000 => "SRAM 32K",
                    <= 0x10000 => "SRAM 64K",
                    _ => "SRAM 128K",
                });
            patchTargetIdentifier = string.Empty;
            appliedPatchIdentifier = string.Empty;
            batterylessInspection = new BatterylessPatchInspection(false, true, true);
        }
        else
        {
            headerTitle = WaterMenuConfigCodec.NormalizeTitle(WaterCartScanner.DecodeGbaHeaderTitle(romBytes));
            saveTypeInfo = SaveTypeDetectorService.Detect(romBytes);
            patchTargetIdentifier = sramPatchService.DetectPatchTarget(romBytes) ?? string.Empty;
            appliedPatchIdentifier = sramPatchService.DetectAppliedPatchTarget(romBytes) ?? string.Empty;
            batterylessInspection = batterylessPatchService.Analyze(romBytes);
        }

        if (string.IsNullOrWhiteSpace(displayTitle))
        {
            displayTitle = headerTitle;
        }

        bool applySramPatch = !isGbcImport &&
            ShouldApplySramPatch(saveTypeInfo, patchTargetIdentifier, appliedPatchIdentifier, batterylessInspection);
        if (applySramPatch)
        {
            SramPatchResult preparedSramPatchResult = sramPatchService.TryApply(romBytes);
            if (preparedSramPatchResult.Patched)
            {
                preparedBatterylessInspection = batterylessPatchService.Analyze(preparedSramPatchResult.RomData);
            }
        }

        var item = new PendingRomImportItem
        {
            ImportedPlatform=isGbcImport?RomPlatform.Gbc:RomPlatform.Gba,
            FilePath = filePath,
            SourceImportKey = string.IsNullOrWhiteSpace(sourceImportKey) ? filePath : sourceImportKey,
            ImportedFromMulticart = importedFromMulticart,
            FileName = fileName,
            DisplayTitle = displayTitle,
            HeaderTitle = headerTitle,
            GbaGameCode = isGbcImport ? string.Empty : WaterCartScanner.DecodeGbaHeaderGameCode(romBytes),
            FileSizeBytes = info.Length,
            SaveTypeInfo = saveTypeInfo,
            GameBoyCartridgeType = gameBoyMetadata?.CartridgeType,
            GameBoyHasBattery = gameBoyMetadata?.HasBattery == true,
            GameBoyEffectiveRamBankCount = gameBoyMetadata?.EffectiveRamBankCount ?? 0,
            GameBoyEffectiveRomSizeBytes = gameBoyMetadata?.EffectiveRomSizeBytes ?? 0,
            GameBoyRomTitleCapacity = gameBoyMetadata is not null && romBytes.Length >= 0x150
                ? GameBoyRomHeaderService.GetFixedSlotWritableTitleLength(romBytes) : 11,
            SramPatchTargetIdentifier = patchTargetIdentifier,
            AppliedSramPatchIdentifier = appliedPatchIdentifier,
            ApplySramPatch = applySramPatch,
            CanApplyFlashPatch = !isGbcImport && GbaFlashSavePatchService.CanPrepare(romBytes),
            EmbeddedDCardSave = isGbcImport ? null : GbaFlashSavePatchService.ExportEmbeddedDCardSave(romBytes),
            ApplyWaitcntPatch = defaultWaitcntPatchEnabled,
            BatterylessAlreadyPatched = batterylessInspection.AlreadyPatched,
            BatterylessHasPayloadSpace = batterylessInspection.HasPayloadSpace,
            BatterylessCanExpand = batterylessInspection.CanExpand,
            PreparedBatterylessInspection = preparedBatterylessInspection,
        };
        return SetSramPatchDefaults(item, defaultWhenUnspecified: true);
    }

    private IEnumerable<WaterCartEntry> GetWorkspaceBaseEntries(WaterCartScanResult scanResult)
    {
        if (HasPendingGbaWorkspaceClear() && ReferenceEquals(gbaWorkspaceClearSource, scanResult.SourceScan)) return [];
        if (scanResult.IsSuperChis || GetSelectedBurnProfileMode() == BurnProfileMode.SuperChis)
            return scanResult.Entries.Where(entry => !entry.IsMenu);
        if (SupportsGbaCardMode() && !IsGbaMulticartUnavailable() && !HasGbaListMenu())
            return GetGbaSingleGame() is { } head ? [head] : [];
        if (IsGbaConversionDraft()) return gbaIncludeCartGameInDraft && GetGbaSingleGame() is { } single ? [single] : [];
        IEnumerable<WaterCartEntry> baseEntries = scanResult.Entries
            .Where(entry => !entry.IsMenu);

        if (UsesEffectiveWlWorkspaceMode(scanResult))
        {
            return baseEntries.Where(entry => entry.FoundInWlMapping || entry.FoundInMenuConfig);
        }

        if (scanResult.MenuConfig.IsDetected)
        {
            return baseEntries.Where(entry => entry.FoundInMenuConfig);
        }

        return baseEntries;
    }

    private IReadOnlyList<WorkspaceListRow> CreateWorkspaceSnapshot()
    {
        return workspaceRows
            .Select(row => new WorkspaceListRow
            {
                WaitcntPatchForBurn = row.PendingItem?.ApplyWaitcntPatch,
                CartEntry = row.CartEntry,
                PendingItem = row.PendingItem,
                IsLoadingPlaceholder = row.IsLoadingPlaceholder,
                DisplayTitleOverride = row.DisplayTitleOverride,
                GbcDedicatedSaveAllocationOverride = row.GbcDedicatedSaveAllocationOverride,
                CoverPathOverride = row.CoverPathOverride,
                CoverClearedOverride = row.CoverClearedOverride,
            })
            .ToList();
    }

    private IReadOnlyList<WorkspaceListRow> CreateWorkspaceCartSnapshot(IReadOnlyList<WorkspaceListRow> workspaceSnapshot)
    {
        return workspaceSnapshot
            .Where(row => row.CartEntry is not null && row.PendingItem is null)
            .Select(row => new WorkspaceListRow
            {
                CartEntry = row.CartEntry,
                DisplayTitleOverride = row.DisplayTitleOverride,
                GbcDedicatedSaveAllocationOverride = row.GbcDedicatedSaveAllocationOverride,
                CoverPathOverride = row.CoverPathOverride,
                CoverClearedOverride = row.CoverClearedOverride,
            })
            .ToList();
    }

    private WaterCartScanResult ImportRomFilesOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult initialScan,
        IReadOnlyList<WorkspaceListRow> workspaceSnapshot,
        BurnProfileMode burnProfileMode,
        bool applyWaitcntPatch,
        string? gbcFontPathSnapshot = null,
        string? gbcBackgroundPathSnapshot = null,
        GbcMenuLanguageMode gbcMenuLanguageSnapshot = GbcMenuLanguageMode.Chinese,
        GbaMenuSelection gbaMenuSelection = GbaMenuSelection.Simplified,
        CancellationToken cancellationToken = default,
        bool allowEmptyGbcDirectory = false,
        bool eraseGbcMenu = false,
        PendingRomImportItem? singleGbcRom = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool menuEdit = initialScan.MenuConfig.IsDetected && !initialScan.IsBeggarMaxGbcMode && !initialScan.IsVfhram &&
            !UsesWaterLinkTargetMode(burnProfileMode) && gbaDraftMenu is null &&
            !HasPendingGbaWorkspaceClear() && workspaceSnapshot.All(row => row.PendingItem is null && row.CartEntry?.MenuItem is not null);
        var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = cancellationToken };
        using var regularConnection = menuEdit ? null : protocol;
        protocol.GbcProgramLimit = initialScan.Geometry.ByteProgramLimit;
        using var edit = menuEdit ? new LegacyCoverBankWindow.Edit(legacyCoverWindow, protocol, cancellationToken) : null;
        if (edit is not null) cancellationToken = edit.Cancellation.Token;
        int selectedBucket = OpenProgrammerProtocol(protocol, programmerKind, coverScan: menuEdit ? initialScan : null,
            coverCancellation: edit?.Cancellation);
        cancellationToken.ThrowIfCancellationRequested();

        if (initialScan.IsVfhram)
            return BurnVfhramGames(protocol, initialScan, workspaceSnapshot, cancellationToken);

        if (initialScan.IsBeggarMaxGbcMode)
        {
            if (singleGbcRom is not null)
                return BurnBeggarMaxSingleRomOnDevice(protocol, initialScan, singleGbcRom, cancellationToken);

            if (eraseGbcMenu)
            {
                EraseBeggarMaxHeadAreaOnDevice(protocol, initialScan, cancellationToken);
                AppendLog(T("log", "erase_config_done_gbc", "MBCX head 1 MiB erase completed successfully."));
                return BuildScanAfterNorErase(initialScan, entireNor: false);
            }
            return ImportBeggarMaxRomFilesOnDevice(
                protocol,
                initialScan,
                workspaceSnapshot,
                burnProfileMode,
                gbcFontPathSnapshot,
                gbcBackgroundPathSnapshot,
                gbcMenuLanguageSnapshot,
                clearConfigArea: false,
                allowEmptyWorkspace: allowEmptyGbcDirectory,
                cancellationToken: cancellationToken);
        }

        WaterCartScanResult liveScan = BuildWorkspacePlanningScanResult(initialScan, workspaceSnapshot, burnProfileMode);
        List<PlannedWorkspaceImport> plannedImports = [];
        Dictionary<PendingRomImportItem, PendingRomPreparation> pendingPreparations = new();

        // 先确定原地替换保留的区块，新增游戏才可以使用释放出来的空间。
        foreach (int rowIndex in Enumerable.Range(0, workspaceSnapshot.Count).OrderBy(index => workspaceSnapshot[index].CartEntry is null)
                     .ThenBy(index => workspaceSnapshot[index].CartEntry?.SaveType is not > 0))
        {
            WorkspaceListRow row = workspaceSnapshot[rowIndex];
            if (!row.IsPending || row.PendingItem is null)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte[] romBytes = File.ReadAllBytes(row.PendingItem.FilePath);
            if (GetRomHeaderTitleDraft(row.PendingItem) is { } title)
                GbaRomHeaderTitle.Write(romBytes, title);
            cancellationToken.ThrowIfCancellationRequested();
            pendingPreparations[row.PendingItem] = BuildPendingRomPreparation(row.PendingItem, romBytes, liveScan, burnProfileMode,
                row.WaitcntPatchForBurn ?? row.PendingItem.ApplyWaitcntPatch, cancellationToken);
            int plannedRomLengthBytes = GetEstimatedPreparedRomLengthBytes(row.PendingItem, romBytes.Length, burnProfileMode);
            byte? legacyMenuSaveTypeOverride = ResolveLegacyMenuSaveTypeOverride(row.PendingItem);
            WaterRomImportPlan plan = WaterRomImportPlanner.Plan(
                liveScan,
                row.PendingItem.FilePath,
                romBytes,
                GetWorkspaceRowDisplayTitle(row),
                plannedRomLengthBytes,
                legacyMenuSaveTypeOverride,
                row.CartEntry, initialScan.WlMapping.IsDetected && !HasPendingGbaWorkspaceClear());
            LogImportPlan(plan, rowIndex + 1);
            plannedImports.Add(new PlannedWorkspaceImport
            {
                PendingItem = row.PendingItem,
                Plan = plan,
                WriteSegments = plan.RomSegments,
            });
            liveScan = RebuildImportedScanResult(
                liveScan,
                plan,
                WaterCartScanner.DecodeGbaHeaderGameCode(romBytes));
        }

        int autoPatchCount = plannedImports.Count(import =>
            pendingPreparations.TryGetValue(import.PendingItem, out PendingRomPreparation? preparation) &&
            preparation.PatchedRomTask is not null);
        int directWriteCount = plannedImports.Count - autoPatchCount;
        if (autoPatchCount > 0)
        {
            AppendLog(Tf(
                "log",
                "import_patch_pipeline",
                "Will program {0} ROM(s) without extra patching first, while preparing patch pipelines for the remaining {1} ROM(s) in the background.",
                directWriteCount,
                autoPatchCount));
        }

        WorkspaceMetadataPlan metadataPlan = BuildWorkspaceMetadataPlan(initialScan, workspaceSnapshot, plannedImports, burnProfileMode, gbaMenuSelection);
        WorkspaceHeadAreaRewritePlan? headAreaRewritePlan = HasPendingGbaWorkspaceClear() && gbaDraftMenu is null ? null :
            BuildWorkspaceHeadAreaRewritePlan(initialScan, plannedImports, metadataPlan, burnProfileMode, gbaMenuSelection);
        if (!HasPendingGbaWorkspaceClear())
            SyncRetainedGbaLaunchMapping(initialScan.WlMapping, metadataPlan, headAreaRewritePlan, AppendLog);
        if (menuEdit && initialScan.MenuConfig.IsDetected && headAreaRewritePlan is null)
            PrepareRetainedMenuDirectory(protocol, programmerKind, initialScan, workspaceSnapshot, metadataPlan,
                ref selectedBucket, cancellationToken);
        PrepareWorkspaceGbaCovers(protocol, programmerKind, initialScan, workspaceSnapshot, metadataPlan, headAreaRewritePlan, ref selectedBucket);
        if (headAreaRewritePlan is null && GetInstalledGbaMenuTitleDraft(initialScan) is { } titleDraft)
        {
            int coverSector = metadataPlan.CoverSectors.FindIndex(sector => sector.Address == 0);
            if (coverSector >= 0)
                GbaRomHeaderTitle.Write(metadataPlan.CoverSectors[coverSector].Data, titleDraft);
            else
            {
                metadataPlan.MenuHeaderSector = ReadRomRangeInWindow(protocol, programmerKind, 0,
                    initialScan.Geometry.SectorSizeBytes, ref selectedBucket);
                UpdateGbaRomTitleSector(metadataPlan.MenuHeaderSector, titleDraft);
            }
            metadataPlan.MenuHeaderTitle = titleDraft;
        }
        ProgramWorkspaceImportBatch(
            protocol,
            programmerKind,
            initialScan,
            plannedImports,
            metadataPlan,
            pendingPreparations,
            headAreaRewritePlan,
            burnProfileMode,
            cancellationToken, selectedBucket);
        var refreshed = BuildImportedScanResult(liveScan, metadataPlan, headAreaRewritePlan);
        if (edit is not null && headAreaRewritePlan is null && programmerKind == ProgrammerKind.BeggarLegacy)
            edit.CompletedMenu = refreshed;
        return refreshed;
    }

    private WaterCartScanResult BuildWorkspacePlanningScanResult(
        WaterCartScanResult initialScan,
        IReadOnlyList<WorkspaceListRow> workspaceSnapshot,
        BurnProfileMode burnProfileMode)
    {
        IReadOnlyList<WorkspaceListRow> cartRows = CreateWorkspaceCartSnapshot(workspaceSnapshot);
        WorkspaceMetadataPlan metadataPlan = BuildWorkspaceMetadataPlan(initialScan, cartRows, [], burnProfileMode);
        List<DetectedNorGameInfo> workspaceGames = BuildWorkspaceGameSnapshot(initialScan, cartRows, burnProfileMode);
        WaterWlMappingInfo? wlMappingOverride = metadataPlan.WlMapping;
        if (!UsesWlTargetPlanningMode(burnProfileMode))
        {
            wlMappingOverride = new WaterWlMappingInfo();
        }

        return WaterCartScanner.RebuildCachedScanResult(
            initialScan,
            wlMappingOverride: wlMappingOverride,
            menuConfigOverride: metadataPlan.MenuConfig,
            gamesOverride: workspaceGames);
    }

    private List<DetectedNorGameInfo> BuildWorkspaceGameSnapshot(
        WaterCartScanResult initialScan,
        IReadOnlyList<WorkspaceListRow> cartRows,
        BurnProfileMode burnProfileMode)
    {
        bool usesWlMode = UsesWlTargetPlanningMode(burnProfileMode);
        List<DetectedNorGameInfo> games = initialScan.Games
            .Where(game => game.IsMenu)
            .Select(game => new DetectedNorGameInfo
            {
                StartBucket = game.StartBucket,
                EndBucket = game.EndBucket,
                Title = game.Title,
                GameCode = game.GameCode,
                IsMenu = true,
            })
            .ToList();

        foreach (WorkspaceListRow row in cartRows)
        {
            if (row.CartEntry is null)
            {
                continue;
            }

            MenuItemConfigInfo item = BuildWorkspaceMenuItem(row.CartEntry, usesWlMode, GetWorkspaceRowDisplayTitle(row));
            int startBucket = usesWlMode
                ? row.CartEntry.PhysicalBuckets.FirstOrDefault(row.CartEntry.StartBucket)
                : item.StartBucket;
            int endBucket = usesWlMode
                ? (row.CartEntry.PhysicalBuckets.Count > 0
                    ? row.CartEntry.PhysicalBuckets.Max()
                    : startBucket + Math.Max(1, row.CartEntry.LogicalBucketCount) - 1)
                : item.EndBucket;
            string title = !string.IsNullOrWhiteSpace(row.CartEntry.HeaderTitle)
                ? row.CartEntry.HeaderTitle
                : item.Title;

            games.Add(new DetectedNorGameInfo
            {
                StartBucket = startBucket,
                EndBucket = Math.Max(startBucket, endBucket),
                Title = title,
                GameCode = row.CartEntry.HeaderGame?.GameCode ?? string.Empty,
                IsMenu = false,
            });
        }

        return games
            .OrderBy(game => game.StartBucket)
            .ToList();
    }

    private void LogImportPlan(WaterRomImportPlan plan, int targetOrder)
    {
        string modeText = plan.UsesWlMode
            ? T("value", "mode_magic", "Magic")
            : T("value", "mode_legacy", "Legacy");

        AppendLog(Tf(
            "log",
            "import_plan_summary",
            "Import plan | {0} | {1} | file {2} | alloc {3} | slot #{4:000}",
            modeText,
            plan.DisplayTitle,
            FormatMiBSize(plan.FileSizeBytes),
            FormatMiBSize(plan.AllocatedSizeBytes),
            targetOrder));

        if (plan.UsesWlMode)
        {
            AppendLog(Tf(
                "log",
                "import_plan_magic_buckets",
                "Magic bucket map: logical {0} | physical {1}",
                plan.LogicalBucketCount,
                WaterCartEntry.FormatBucketList(plan.PhysicalBuckets)));
        }
        else
        {
            AppendLog(Tf(
                "log",
                "import_plan_legacy_range",
                "Legacy range: 0x{0:X6}-0x{1:X6} | blocks {2}/{3}",
                plan.RomSegments[0].StartAddress,
                plan.RomSegments[0].StartAddress + (uint)plan.RomSegments[0].Data.Length - 1,
                plan.MenuItem.RomOffsetBlocks,
                plan.MenuItem.RomSizeBlocks));
        }
    }

    private WorkspaceHeadAreaRewritePlan? BuildWorkspaceHeadAreaRewritePlan(
        WaterCartScanResult initialScan,
        IReadOnlyList<PlannedWorkspaceImport> plannedImports,
        WorkspaceMetadataPlan metadataPlan,
        BurnProfileMode burnProfileMode,
        GbaMenuSelection gbaMenuSelection)
    {
        bool targetUsesWlMode = UsesWlTargetPlanningMode(burnProfileMode);
        bool requiresTargetMenuRewrite = targetUsesWlMode && !UsesWlMode(initialScan);
        // 此处已在GBA烧录后台，菜单更改由界面阶段生成的草稿表示。
        bool requiresSelectedMenuRewrite = gbaDraftMenu is not null;
        int multicartImportCount = plannedImports.Count(import => IsImportedFromMulticart(import.PendingItem));
        if (multicartImportCount <= 0 && !requiresTargetMenuRewrite && !requiresSelectedMenuRewrite)
        {
            return null;
        }

        if (metadataPlan.StatusSector is null)
        {
            throw new InvalidOperationException(T(
                "error",
                "workspace_status_sector_missing",
                "The workspace status sector is missing, so the head area cannot be rebuilt."));
        }

        if (multicartImportCount > 0)
        {
            AppendLog(Tf(
                "log",
                "multicart_head_rewrite_prepare",
                "Detected {0} multicart-derived queued ROM(s). This burn will rebuild and rewrite the full head 4MiB menu area together with metadata to avoid mixed head data.",
                multicartImportCount));
        }

        if (requiresTargetMenuRewrite)
        {
            AppendLog(T(
                "log",
                "workspace_target_wl_menu_rewrite",
                "The current cart is not using the WL menu yet. Because the flash-cart target is set to WaterLink, this burn will rewrite the full head 4MiB area to the bundled WL menu."));
        }

        if (requiresSelectedMenuRewrite)
        {
            AppendLog(Tf(
                "log",
                "workspace_selected_gba_menu_rewrite",
                "The selected GBA menu differs from the menu detected on the cart. Start Burn will rewrite the head area with: {0}.",
                gbaMenuSelection));
        }

        if (targetUsesWlMode)
        {
            byte[] mappingSector = metadataPlan.MappingSector ?? WaterMagicUpgradeBuilder.BuildMappingSector(metadataPlan.MenuConfig,
                WaterWlMappingCodec.GetBucketCount(initialScan.Geometry.DeviceSizeBytes), WaterWlMappingCodec.IsChimeraConfiguration(initialScan));
            byte[] menuRomBytes = LoadSelectedGbaMenuRom(usesWlLayout: true, gbaMenuSelection, out string menuRomPath);
            byte[] headAreaImage = WaterMagicUpgradeBuilder.BuildHeadAreaImage(
                menuRomBytes,
                metadataPlan.MenuConfig,
                metadataPlan.ItemListSector,
                metadataPlan.StatusSector,
                mappingSector);

            return new WorkspaceHeadAreaRewritePlan
            {
                UsesWlMode = true,
                HeadAreaImage = headAreaImage,
                HeadAreaLabel = T("value", "magic_head_area_label", "Magic head 4MiB"),
                MenuRomPath = menuRomPath,
                MenuHeaderTitle = ResolveMenuHeaderTitle(menuRomBytes, "WL MULTIMENU"),
            };
        }

        byte[] legacyMenuRomBytes = LoadSelectedGbaMenuRom(usesWlLayout: false, gbaMenuSelection, out string legacyMenuRomPath);
        byte[] legacyHeadAreaImage = WaterLegacyMenuRepairBuilder.BuildHeadAreaImage(
            legacyMenuRomBytes,
            metadataPlan.MenuConfig,
            metadataPlan.ItemListSector,
            metadataPlan.StatusSector);

        return new WorkspaceHeadAreaRewritePlan
        {
            UsesWlMode = false,
            HeadAreaImage = legacyHeadAreaImage,
            HeadAreaLabel = T("value", "legacy_head_area_label", "Legacy head 4MiB"),
            MenuRomPath = legacyMenuRomPath,
            MenuHeaderTitle = ResolveMenuHeaderTitle(legacyMenuRomBytes, "LK MULTIMENU"),
        };
    }

    private static bool IsImportedFromMulticart(PendingRomImportItem item)
    {
        if (item.ImportedFromMulticart)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(item.SourceImportKey) &&
               !string.Equals(item.SourceImportKey, item.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    private static void SyncRetainedGbaLaunchMapping(WaterWlMappingInfo existing, WorkspaceMetadataPlan metadata,
        WorkspaceHeadAreaRewritePlan? head, Action<string>? log = null)
    {
        // 普通卡按连续地址分配 ROM。增量写入或有电池的头部更新会保留卡上的 WLMI，菜单仍按槽号使用它。
        if (!existing.IsDetected || metadata.WlMapping is not null || head is not null && !metadata.MenuConfig.Status.BatteryPresent)
            return;

        var mapping = WaterMagicUpgradeBuilder.AlignContiguousLaunchMapping(metadata.MenuConfig, existing);
        metadata.WlMapping = mapping;
        if (ReferenceEquals(mapping, existing))
            return;

        metadata.MappingSector = mapping.RawSector;
        if (head is not null)
            mapping.RawSector.CopyTo(head.HeadAreaImage, WaterWlMappingCodec.Offset);
        log?.Invoke(LocalizedText.T("log", "retained_wl_mapping_synced",
            "Detected a retained WL mapping sector on the cartridge; synchronized the launch mapping with the updated menu."));
    }

    private static string ResolveMenuHeaderTitle(byte[] menuRomBytes, string fallbackTitle)
    {
        string title = WaterMenuConfigCodec.NormalizeTitle(WaterCartScanner.DecodeGbaHeaderTitle(menuRomBytes));
        return string.IsNullOrWhiteSpace(title) ? fallbackTitle : title;
    }

    private void ProgramWorkspaceImportBatch(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        WaterCartScanResult scanResult,
        IReadOnlyList<PlannedWorkspaceImport> plannedImports,
        WorkspaceMetadataPlan metadataPlan,
        IReadOnlyDictionary<PendingRomImportItem, PendingRomPreparation> pendingPreparations,
        WorkspaceHeadAreaRewritePlan? headAreaRewritePlan,
        BurnProfileMode burnProfileMode,
        CancellationToken cancellationToken = default, int selectedBucket = -1)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PrepareWorkspaceImportWriteSegments(plannedImports, pendingPreparations, scanResult.Geometry, cancellationToken);
        uint[] clearSectors = PendingGbaWorkspaceEraseSectors(scanResult, plannedImports.SelectMany(import => import.WriteSegments));
        if (scanResult.MenuConfig.IsDetected && HasPendingGbaWorkspaceClear() && metadataPlan.StatusSector is { } updatedStatus && headAreaRewritePlan is null)
        {
            byte[] originalStatus = ReadRomRangeFromDevice(protocol, programmerKind,
                (uint)metadataPlan.MenuConfig.Status.StatusAddress, updatedStatus.Length);
            metadataPlan.StatusSector = GbaWorkspaceClearPlan.PreserveStatusSector(originalStatus, updatedStatus);
        }

        bool writeHeadMapping = metadataPlan.MappingSector is not null;
        long totalBytes = plannedImports.Sum(import => import.WriteSegments.Sum(segment => CountSegmentProgressWorkBytes(segment, scanResult.Geometry)))
            + (long)clearSectors.Length * scanResult.Geometry.SectorSizeBytes
            + (headAreaRewritePlan is not null
                ? CountMenuHeadWriteWorkBytes(headAreaRewritePlan.HeadAreaImage, scanResult.Geometry, metadataPlan.MenuConfig.Status, writeHeadMapping, headAreaRewritePlan.HeadAreaLabel)
                : CountWorkspaceMetadataPlanWorkBytes(metadataPlan, scanResult.Geometry));
        int totalSectors = plannedImports.Sum(import => import.WriteSegments.Sum(segment => CountSegmentProgressUnits(segment, scanResult.Geometry)))
            + clearSectors.Length
            + (headAreaRewritePlan is not null
                ? CountMenuHeadWriteUnits(headAreaRewritePlan.HeadAreaImage, scanResult.Geometry, metadataPlan.MenuConfig.Status, writeHeadMapping, headAreaRewritePlan.HeadAreaLabel)
                : CountWorkspaceMetadataPlanUnits(metadataPlan));
        string operationTitle = plannedImports.Count == 0
            ? T("value", "import_progress_title_metadata", "Apply Workspace Changes")
            : plannedImports.Count == 1
            ? Tf("value", "import_progress_title_single", "Import: {0}", plannedImports[0].Plan.DisplayTitle)
            : Tf("value", "import_progress_title_batch", "Import Batch ({0} ROMs)", plannedImports.Count);

        BeginMeasuredProgress(operationTitle, totalBytes, totalSectors);
        EraseGbaWorkspaceSectors(protocol, programmerKind, scanResult, clearSectors,
            UseDirectGbaWorkspaceErase(scanResult, burnProfileMode), cancellationToken,
            removedGbaGames.Count > 0 && !HasPendingGbaWorkspaceClear()
                ? ShellText("清除游戏启动头", "Clear game boot headers") : null);
        if (clearSectors.Length > 0 && programmerKind == ProgrammerKind.BeggarLegacy &&
            !UseDirectGbaWorkspaceErase(scanResult, burnProfileMode))
            selectedBucket = 0; // 擦除返回前已经成功恢复 bank 0。
        if (plannedImports.Count > 0) selectedBucket = -1;

        foreach (PlannedWorkspaceImport import in plannedImports
                     .OrderBy(item =>
                         pendingPreparations.TryGetValue(item.PendingItem, out PendingRomPreparation? preparation) &&
                         preparation.PatchedRomTask is not null
                             ? 1
                             : 0))
        {
            ProgramNorSegments(protocol, programmerKind, scanResult.Geometry, import.WriteSegments, cancellationToken, burnProfileMode);
        }

        if (headAreaRewritePlan is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (metadataPlan.CoverMenuArea is null)
            {
                PreserveCurrentGbaMenuCovers(
                    protocol,
                    programmerKind,
                    scanResult,
                    headAreaRewritePlan.HeadAreaImage);
            }
            AppendLog(Tf(
                "log",
                headAreaRewritePlan.UsesWlMode ? "use_magic_menu_rom" : "use_legacy_menu_rom",
                headAreaRewritePlan.UsesWlMode ? "Use magic menu ROM: {0}" : "Use legacy menu ROM: {0}",
                headAreaRewritePlan.MenuRomPath));
            AppendLog(Tf(
                "log",
                headAreaRewritePlan.UsesWlMode ? "write_magic_head_area" : "write_legacy_head_area",
                headAreaRewritePlan.UsesWlMode
                    ? "Rewrite Magic head area: 0x000000-0x{0:X6} | {1} sector(s)"
                    : "Rewrite legacy head area: 0x000000-0x{0:X6} | {1} sector(s)",
                headAreaRewritePlan.HeadAreaImage.Length - 1,
                headAreaRewritePlan.HeadAreaImage.Length / scanResult.Geometry.SectorSizeBytes));
            RewriteMenuHeadArea(
                protocol,
                programmerKind,
                scanResult.Geometry,
                headAreaRewritePlan.HeadAreaImage,
                metadataPlan.MenuConfig.Status,
                writeHeadMapping,
                headAreaRewritePlan.HeadAreaLabel,
                cancellationToken);
            CompleteGbaRomProgress(protocol);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        WriteWorkspaceMetadataSectors(
            protocol,
            programmerKind,
            scanResult.Geometry,
            metadataPlan,
            T("value", "final_metadata_label", "final metadata"),
            cancellationToken, selectedBucket);

        CompleteGbaRomProgress(protocol);
    }

    private long CountWorkspaceMetadataPlanWorkBytes(WorkspaceMetadataPlan metadataPlan, NorGeometryInfo geometry) =>
        BuildWorkspaceMetadataSectorBatch(metadataPlan)
            .Sum(sector => CountRewriteSectorProgressWorkBytes(sector.Data, geometry));

    private int CountWorkspaceMetadataPlanUnits(WorkspaceMetadataPlan metadataPlan) =>
        BuildWorkspaceMetadataSectorBatch(metadataPlan)
            .Sum(sector => CountRewriteSectorProgressUnits(sector.Data));

    private List<(uint Address, byte[] Data, string Label)> BuildWorkspaceMetadataSectorBatch(WorkspaceMetadataPlan metadataPlan)
    {
        List<(uint Address, byte[] Data, string Label)> metadataSectors = metadataPlan.CoverSectors.ToList();
        if (metadataPlan.MenuHeaderSector is { } menuSector)
            metadataSectors.Add((0, menuSector, ShellText("ROM 头标题", "ROM header title")));
        if (metadataPlan.StatusSector is not null)
        {
            metadataSectors.Add((
                (uint)metadataPlan.MenuConfig.Status.StatusAddress,
                metadataPlan.StatusSector,
                T("value", "status_label", "status")));
        }

        metadataSectors.Add((
            (uint)metadataPlan.MenuConfig.Status.ItemListAddress,
            metadataPlan.ItemListSector,
            T("value", "itemlist_label", "itemlist")));

        if (metadataPlan.MappingSector is not null)
        {
            metadataSectors.Add((
                (uint)WaterWlMappingCodec.Offset,
                metadataPlan.MappingSector,
                T("value", "wl_mapping_label", "WL mapping")));
        }

        return metadataSectors;
    }

    private void WriteWorkspaceMetadataSectors(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        NorGeometryInfo geometry,
        WorkspaceMetadataPlan metadataPlan,
        string phaseLabel,
        CancellationToken cancellationToken = default, int selectedBucket = -1)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (metadataPlan.StatusSector is not null)
            AppendLog(Tf("log", "write_status_sector", "Write status sector: 0x{0:X6}-0x{1:X6}",
                metadataPlan.MenuConfig.Status.StatusAddress,
                metadataPlan.MenuConfig.Status.StatusAddress + metadataPlan.MenuConfig.Status.SectorSize - 1));

        AppendLog(Tf(
            "log",
            "write_itemlist_sector",
            "Write itemlist sector: 0x{0:X6}-0x{1:X6}",
            metadataPlan.MenuConfig.Status.ItemListAddress,
            metadataPlan.MenuConfig.Status.ItemListAddress + metadataPlan.MenuConfig.Status.SectorSize - 1));

        if (metadataPlan.MappingSector is not null)
        {
            AppendLog(Tf(
                "log",
                "write_wl_mapping_sector",
                "Write WL mapping sector: 0x{0:X6}-0x{1:X6}",
                WaterWlMappingCodec.Offset,
                WaterWlMappingCodec.Offset + WaterWlMappingCodec.SectorSize - 1));
        }

        List<(uint Address, byte[] Data, string Label)> sectors = BuildWorkspaceMetadataSectorBatch(metadataPlan)
            .Select(sector => (sector.Address, sector.Data, $"{phaseLabel} {sector.Label}"))
            .ToList();
        AddUniversalManifestSyncSector(
            protocol,
            programmerKind,
            geometry,
            metadataPlan.MenuConfig.ItemCount,
            sectors, ref selectedBucket);

        RewriteNorSectorBatch(
            protocol,
            sectors,
            geometry,
            programmerKind,
            cancellationToken: cancellationToken, selectedBucket: selectedBucket);
    }

    private void PrepareWorkspaceImportWriteSegments(
        IReadOnlyList<PlannedWorkspaceImport> plannedImports,
        IReadOnlyDictionary<PendingRomImportItem, PendingRomPreparation> pendingPreparations,
        NorGeometryInfo geometry,
        CancellationToken cancellationToken = default)
    {
        foreach (PlannedWorkspaceImport import in plannedImports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            import.WriteSegments = import.Plan.RomSegments;

            if (!pendingPreparations.TryGetValue(import.PendingItem, out PendingRomPreparation? preparation) ||
                preparation.PatchedRomTask is null)
            {
                continue;
            }

            byte[] preparedRomBytes = preparation.PreparedRomBytes ?? preparation.PatchedRomTask.GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            EnsurePreparedRomFitsAllocatedSpace(import.Plan, import.PendingItem, preparedRomBytes);
            preparation.PreparedRomBytes = preparedRomBytes;
            import.WriteSegments = WaterRomImportPlanner.BuildWriteSegments(import.Plan, preparedRomBytes, geometry.SectorSizeBytes);

            AppendLog(Tf(
                "log",
                "import_patch_prepared",
                "Patch pipeline prepared: {0}",
                import.Plan.DisplayTitle));
        }
    }

    private void EnsurePreparedRomFitsAllocatedSpace(
        WaterRomImportPlan plan,
        PendingRomImportItem item,
        byte[] preparedRomBytes)
    {
        if (preparedRomBytes.Length <= plan.AllocatedSizeBytes)
        {
            return;
        }

        throw new InvalidOperationException(Tf(
            "error",
            "prepared_rom_exceeds_allocated_space",
            "After patch preparation, {0} needs {1}, but the allocated mapping only allows {2}.",
            item.FileName,
            FormatMiBSize(preparedRomBytes.Length),
            FormatMiBSize(plan.AllocatedSizeBytes)));
    }

    private WorkspaceMetadataPlan BuildWorkspaceMetadataPlan(
        WaterCartScanResult initialScan,
        IReadOnlyList<WorkspaceListRow> workspaceSnapshot,
        IReadOnlyList<PlannedWorkspaceImport> plannedImports,
        BurnProfileMode burnProfileMode) =>
        BuildWorkspaceMetadataPlan(initialScan, workspaceSnapshot, plannedImports, burnProfileMode, GbaMenuSelection.Simplified);

    private WorkspaceMetadataPlan BuildWorkspaceMetadataPlan(
        WaterCartScanResult initialScan,
        IReadOnlyList<WorkspaceListRow> workspaceSnapshot,
        IReadOnlyList<PlannedWorkspaceImport> plannedImports,
        BurnProfileMode burnProfileMode,
        GbaMenuSelection gbaMenuSelection)
    {
        Dictionary<PendingRomImportItem, WaterRomImportPlan> plansByPending = plannedImports
            .ToDictionary(item => item.PendingItem, item => item.Plan);
        bool usesWlMode = UsesWlTargetPlanningMode(burnProfileMode);

        List<MenuItemConfigInfo> finalItems = [];
        List<WlRomMapRecordInfo> finalRecords = [];

        foreach (WorkspaceListRow row in workspaceSnapshot)
        {
            if (row.PendingItem is not null)
            {
                if (!plansByPending.TryGetValue(row.PendingItem, out WaterRomImportPlan? plan))
                {
                    throw new InvalidOperationException(Tf(
                        "error",
                        "workspace_pending_plan_missing",
                        "Missing import plan for queued ROM: {0}.",
                        row.PendingItem.FileName));
                }

                finalItems.Add(WaterMenuConfigCodec.Clone(plan.MenuItem));
                if (usesWlMode)
                {
                    finalRecords.Add(new WlRomMapRecordInfo
                    {
                        EntrySlot = finalRecords.Count,
                        LogicalBucketCount = plan.LogicalBucketCount,
                        PhysicalBuckets = plan.PhysicalBuckets.ToList(),
                    });
                }

                continue;
            }

            if (row.CartEntry is null)
            {
                continue;
            }

            finalItems.Add(BuildWorkspaceMenuItem(row.CartEntry, usesWlMode, GetWorkspaceRowDisplayTitle(row)));
            if (usesWlMode)
            {
                finalRecords.Add(BuildWorkspaceWlRecord(row.CartEntry, finalRecords.Count));
            }
        }

        bool preserveConfig = HasPendingGbaWorkspaceClear() && initialScan.MenuConfig.IsDetected;
        MenuFlashStatusInfo sourceStatus = initialScan.MenuConfig.Status;
        if (!initialScan.MenuConfig.IsDetected)
        {
            sourceStatus = usesWlMode
                ? WaterMagicUpgradeBuilder.NormalizeWlStatus(new() { LastBootMenuIndex = 0xFFFF })
                : WaterLegacyMenuRepairBuilder.CreateWriteStatus(initialScan.Geometry,
                    IsBatteryPresentForSelectedMode(burnProfileMode), gbaDraftMenu?.Length);
        }
        int itemListAddress = preserveConfig ? sourceStatus.ItemListAddress : usesWlMode
            ? WaterMagicUpgradeBuilder.WlItemListOffset
            : sourceStatus.ItemListAddress;
        List<MenuItemConfigInfo> indexedItems = WaterMenuConfigCodec.ReindexItems(finalItems, itemListAddress);
        MenuFlashStatusInfo status = preserveConfig ? ClearWorkspaceLastBootSelection(initialScan.MenuConfig.Status)
            : CreateWorkspaceStatusForBurn(sourceStatus, burnProfileMode);
        if (UsesChm1Mode(burnProfileMode) && !status.BatteryPresent)
            foreach (var item in indexedItems) { item.SaveType = 0; item.SaveIndex = 0; }

        if (!preserveConfig && initialScan.MenuConfig.IsDetected && (!usesWlMode || UsesChm1Mode(burnProfileMode)))
            UpdateWorkspaceLastBoot(initialScan.MenuConfig, status, workspaceSnapshot, indexedItems);

        WaterMenuConfigInfo menuConfig = new()
        {
            IsDetected = true,
            Status = status,
            Items = indexedItems,
        };

        if (!preserveConfig && usesWlMode && !UsesChm1Mode(burnProfileMode))
        {
            menuConfig.Status = WaterMagicUpgradeBuilder.NormalizeWlStatus(new MenuFlashStatusInfo
            {
                StatusAddress = WaterMagicUpgradeBuilder.WlStatusOffset,
                SectorSize = WaterWlMappingCodec.SectorSize,
                Version = menuConfig.Status.Version,
                BatteryPresent = menuConfig.Status.BatteryPresent,
                LastBootMenuIndex = menuConfig.Status.LastBootMenuIndex,
                LastBootSaveIndex = menuConfig.Status.LastBootSaveIndex,
                LastBootSaveType = menuConfig.Status.LastBootSaveType,
                SramBankType = menuConfig.Status.SramBankType,
                SettingsMagic = menuConfig.Status.SettingsMagic,
                SettingsFlags = menuConfig.Status.SettingsFlags,
            });
        }
        if (!preserveConfig && UsesChm1Mode(burnProfileMode))
        {
            menuConfig.Status = Chm1MenuBuilder.CreateStatus(status, indexedItems, usesWlMode, status.BatteryPresent);
        }
        if (gbaMenuSelection is GbaMenuSelection.Universal or GbaMenuSelection.Simplified)
        {
            bool english = !LocalizedText.CurrentLanguage.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            WaterMenuConfigCodec.ApplyDefaultMenuLanguageIfUnset(menuConfig.Status, english);
        }

        byte[] itemListSector = WaterMenuConfigCodec.BuildItemListSector(
            menuConfig.Items,
            menuConfig.Status.ItemListAddress,
            menuConfig.Status.SectorSize);
        byte[] statusSector = WaterMenuConfigCodec.BuildStatusSector(menuConfig.Status);

        if (!usesWlMode)
        {
            return new WorkspaceMetadataPlan
            {
                MenuConfig = menuConfig,
                ItemListSector = itemListSector,
                StatusSector = statusSector,
            };
        }

        byte[] mappingSector = UsesChm1Mode(burnProfileMode)
            ? Chm1Layout.BuildMappingSector(finalRecords.Select(record => record.PhysicalBuckets.ToArray()).ToArray(), initialScan.Geometry.DeviceSizeBytes)
            : WaterMagicUpgradeBuilder.BuildMappingSector(finalRecords, WaterWlMappingCodec.GetBucketCount(initialScan.Geometry.DeviceSizeBytes), WaterWlMappingCodec.IsChimeraConfiguration(initialScan));
        if (preserveConfig && initialScan.WlMapping.IsDetected)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(mappingSector.AsSpan(8, 4), initialScan.WlMapping.Header.Flags);
            WaterWlMappingCodec.SealSector(mappingSector);
        }
        if (!WaterWlMappingCodec.TryParse(mappingSector, WaterWlMappingCodec.Offset, false, out WaterWlMappingInfo wlMapping, out string parseError))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(parseError)
                ? T("error", "wl_sector_format_invalid", "WL mapping sector format is invalid.")
                : parseError);
        }

        return new WorkspaceMetadataPlan
        {
            MenuConfig = menuConfig,
            ItemListSector = itemListSector,
            StatusSector = statusSector,
            WlMapping = wlMapping,
            MappingSector = mappingSector,
        };
    }

    private static MenuFlashStatusInfo ClearWorkspaceLastBootSelection(MenuFlashStatusInfo source) =>
        new()
        {
            StatusAddress = source.StatusAddress,
            ExplicitItemListAddress = source.ExplicitItemListAddress,
            ExplicitSaveAreaAddress = source.ExplicitSaveAreaAddress,
            SectorSize = source.SectorSize,
            Version = source.Version,
            BatteryPresent = source.BatteryPresent,
            LastBootMenuIndex = 0xFFFF,
            LastBootSaveIndex = 0xFF,
            LastBootSaveType = 0,
            SramBankType = source.SramBankType,
            SettingsMagic = source.SettingsMagic,
            SettingsFlags = source.SettingsFlags,
        };

    private void PrepareRetainedMenuDirectory(WaterDeviceProtocol protocol, ProgrammerKind kind, WaterCartScanResult scan,
        IReadOnlyList<WorkspaceListRow> rows, WorkspaceMetadataPlan plan, ref int bucket, CancellationToken token)
    {
        var status = plan.MenuConfig.Status;
        var old = scan.MenuConfig;
        byte[] raw = ReadRomRangeInWindow(protocol, kind, (uint)status.ItemListAddress, status.SectorSize, ref bucket, token);
        var live = WaterMenuConfigCodec.ReadEditDirectory(raw, status.ItemListAddress, old.Items);
        byte[] directory = raw.ToArray();
        directory.AsSpan(0, live.Count * WaterMenuConfigCodec.EntrySize).Fill(0xff);
        var retained = rows.Where(row => row.CartEntry is not null).ToList();
        if (retained.Count != plan.MenuConfig.Items.Count) throw WaterMenuConfigCodec.DirectoryChanged();
        bool reordered = retained.Count != live.Count;
        for (int i = 0; i < retained.Count; i++)
        {
            int source = retained[i].CartEntry!.MenuItem?.Index ?? -1;
            if ((uint)source >= live.Count) throw WaterMenuConfigCodec.DirectoryChanged();
            reordered |= source != i;
            var planned = plan.MenuConfig.Items[i];
            var item = WaterMenuConfigCodec.Clone(live[source]);
            item.Index = planned.Index;
            item.EntryAddress = planned.EntryAddress;
            plan.MenuConfig.Items[i] = item;
            var field = directory.AsSpan(i * WaterMenuConfigCodec.EntrySize, WaterMenuConfigCodec.EntrySize);
            raw.AsSpan(source * WaterMenuConfigCodec.EntrySize, field.Length).CopyTo(field);
            // 实卡的槽号属于该游戏；改顺序时连同该条目的其他字段原样移动。
            if (!status.BatteryPresent)
            {
                item.SaveType = planned.SaveType;
                item.SaveIndex = planned.SaveIndex;
            }
            field[6] = item.SaveType;
            field[7] = item.SaveIndex;
            if (planned.Title != old.Items[source].Title) WaterMenuConfigCodec.EditTitle(field, item, planned.Title);
        }
        plan.ItemListSector = directory;
        if (!reordered && status.BatteryPresent == old.Status.BatteryPresent)
        {
            plan.StatusSector = null;
            return;
        }
        // 修改游标/活动存档关联时只改状态头，保留菜单自己的设置。
        byte[] state = ReadRomRangeInWindow(protocol, kind, (uint)status.StatusAddress, status.SectorSize, ref bucket, token);
        if (!WaterCartScanner.TryDecodeMenuFlashStatus(state, status.StatusAddress, status.SectorSize, out var previous))
            throw WaterMenuConfigCodec.DirectoryChanged();
        status.Version = previous.Version;
        status.SramBankType = previous.SramBankType;
        status.SettingsMagic = previous.SettingsMagic;
        status.SettingsFlags = previous.SettingsFlags;
        status.LastBootSaveIndex = status.BatteryPresent ? previous.LastBootSaveIndex : (byte)0xff;
        status.LastBootSaveType = status.BatteryPresent ? previous.LastBootSaveType : (byte)0;
        UpdateWorkspaceLastBoot(new WaterMenuConfigInfo { Items = live, Status = previous }, status, rows, plan.MenuConfig.Items);
        state[5] = status.BatteryPresent ? (byte)1 : (byte)0;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(6), status.LastBootMenuIndex);
        state[8] = status.LastBootSaveIndex;
        state[9] = status.LastBootSaveType;
        plan.StatusSector = state;
    }

    private static void UpdateWorkspaceLastBoot(WaterMenuConfigInfo original, MenuFlashStatusInfo status,
        IReadOnlyList<WorkspaceListRow> rows, IReadOnlyList<MenuItemConfigInfo> items)
    {
        var last = WaterMenuConfigCodec.FindLastBootItem(original);
        int index = 0;
        foreach (var row in rows)
        {
            if (row.CartEntry is null && row.PendingItem is null) continue;
            if (last is not null && row.CartEntry?.MenuItem?.Index == last.Index)
            {
                status.LastBootMenuIndex = (ushort)WaterMenuConfigCodec.IndexWithinGroup(items, index);
                if (items[index].SaveType == 0 || items[index].SaveIndex != original.Status.LastBootSaveIndex)
                {
                    status.LastBootSaveType = 0;
                    status.LastBootSaveIndex = 0xFF;
                }
                return;
            }
            index++;
        }
        status.LastBootMenuIndex = 0xFFFF;
        status.LastBootSaveIndex = 0xFF;
        status.LastBootSaveType = 0;
    }

    private MenuFlashStatusInfo CreateWorkspaceStatusForBurn(
        MenuFlashStatusInfo source,
        BurnProfileMode burnProfileMode)
    {
        bool batteryPresent = IsBatteryPresentForSelectedMode(burnProfileMode);

        return new MenuFlashStatusInfo
        {
            StatusAddress = source.StatusAddress,
            ExplicitItemListAddress = source.ExplicitItemListAddress,
            ExplicitSaveAreaAddress = source.ExplicitSaveAreaAddress,
            SectorSize = source.SectorSize,
            Version = source.Version,
            BatteryPresent = batteryPresent,
            LastBootMenuIndex = source.LastBootMenuIndex,
            LastBootSaveIndex = batteryPresent ? source.LastBootSaveIndex : (byte)0xFF,
            LastBootSaveType = batteryPresent ? source.LastBootSaveType : (byte)0,
            SramBankType = source.SramBankType,
            SettingsMagic = source.SettingsMagic,
            SettingsFlags = source.SettingsFlags,
        };
    }

    private static MenuItemConfigInfo BuildWorkspaceMenuItem(WaterCartEntry entry, bool usesWlMode, string displayTitle)
    {
        MenuItemConfigInfo item = entry.MenuItem is not null
            ? WaterMenuConfigCodec.Clone(entry.MenuItem)
            : new MenuItemConfigInfo
            {
                Font = 0,
                SaveType = 0,
                SaveIndex = 0,
                HiddenKeysMask = 0,
                Title = entry.Title,
            };

        int startBucket = usesWlMode
            ? entry.PhysicalBuckets.FirstOrDefault(entry.StartBucket)
            : entry.MenuItem?.StartBucket ?? entry.HeaderGame?.StartBucket ?? entry.StartBucket;
        int logicalBucketCount = usesWlMode
            ? Math.Max(1, entry.LogicalBucketCount)
            : entry.MenuItem?.CoveredBucketCount
                ?? Math.Max(1, entry.EndBucket - entry.StartBucket + 1);

        item.RomOffsetBlocks = checked((ushort)(startBucket * 8));
        item.RomSizeBlocks = checked((ushort)(logicalBucketCount * 8));
        item.Title = WaterMenuConfigCodec.NormalizeTitle(string.IsNullOrWhiteSpace(displayTitle) ? entry.Title : displayTitle);
        item.TitleLength = (byte)Math.Min(item.Title.Length, WaterMenuConfigCodec.TitleCharCapacity);
        return item;
    }

    private static WlRomMapRecordInfo BuildWorkspaceWlRecord(WaterCartEntry entry, int entrySlot)
    {
        List<int> physicalBuckets = entry.PhysicalBuckets.ToList();
        if (physicalBuckets.Count == 0)
        {
            physicalBuckets.Add(entry.StartBucket);
        }

        return new WlRomMapRecordInfo
        {
            EntrySlot = entrySlot,
            LogicalBucketCount = Math.Max(1, entry.WlRecord?.LogicalBucketCount ?? physicalBuckets.Count),
            PhysicalBuckets = physicalBuckets,
        };
    }

    private static WaterCartScanResult BuildImportedScanResult(
        WaterCartScanResult liveScan,
        WorkspaceMetadataPlan metadataPlan,
        WorkspaceHeadAreaRewritePlan? headAreaRewritePlan)
    {
        List<DetectedNorGameInfo>? rebuiltGames = null;
        if (headAreaRewritePlan is not null)
        {
            rebuiltGames = liveScan.Games
                .Where(game => game.StartBucket != 0)
                .Select(game => new DetectedNorGameInfo
                {
                    StartBucket = game.StartBucket,
                    EndBucket = game.EndBucket,
                    Title = game.Title,
                    GameCode = game.GameCode,
                    IsMenu = game.IsMenu,
                })
                .ToList();

            rebuiltGames.Add(new DetectedNorGameInfo
            {
                StartBucket = 0,
                EndBucket = 0,
                Title = headAreaRewritePlan.MenuHeaderTitle,
                IsMenu = true,
            });

            rebuiltGames = rebuiltGames
                .OrderBy(game => game.StartBucket)
                .ToList();
        }

        WaterCartScanResult rebuilt = WaterCartScanner.RebuildCachedScanResult(
            liveScan,
            wlMappingOverride: metadataPlan.WlMapping,
            menuConfigOverride: metadataPlan.MenuConfig,
            gamesOverride: rebuiltGames);
        if (metadataPlan.MenuHeaderTitle is { } title &&
            rebuilt.Games.FirstOrDefault(game => game.IsMenu && game.StartBucket == 0) is { } menu)
            menu.Title = title;
        if (headAreaRewritePlan is not null)
        {
            ApplyGbaMenuImageState(
                rebuilt,
                headAreaRewritePlan.HeadAreaImage,
                metadataPlan.MenuConfig.Items,
                headAreaRewritePlan.UsesWlMode);
        }
        else if (metadataPlan.CoverMenuArea is not null)
        {
            rebuilt.GbaMenuFirstScreenPreview = GbaMenuFirstScreenPreviewCodec.Decode(
                metadataPlan.CoverMenuArea, metadataPlan.MenuConfig.Items);
        }

        return rebuilt;
    }

    private static void ApplyGbaMenuImageState(
        WaterCartScanResult result,
        byte[] headAreaImage,
        IReadOnlyList<MenuItemConfigInfo> items,
        bool usesWlLayout)
    {
        result.IsUniversalGbaMenuDetected = GbaMenuRomService.SupportsCovers(headAreaImage);
        result.IsSimplifiedNsGbaMenuDetected = GbaMenuRomService.HasSimplifiedNsMenuSignature(headAreaImage);
        result.GbaMenuFirstScreenPreview = GbaMenuFirstScreenPreviewCodec.Decode(headAreaImage, items);
        result.MenuBackgroundBitmapData = [];
        result.MenuBackgroundPaletteData = [];

        if (result.GbaMenuFirstScreenPreview.IsDetected ||
            !TryResolveMenuBackgroundRegion(headAreaImage, usesWlLayout, out int backgroundOffset))
        {
            return;
        }

        const int bitmapLength = BackgroundImageEncoder.Width * BackgroundImageEncoder.Height;
        const int paletteLength = 0x200;
        if (backgroundOffset < 0 ||
            backgroundOffset + bitmapLength + paletteLength > headAreaImage.Length)
        {
            return;
        }

        result.MenuBackgroundBitmapData = headAreaImage.AsSpan(backgroundOffset, bitmapLength).ToArray();
        result.MenuBackgroundPaletteData = headAreaImage.AsSpan(backgroundOffset + bitmapLength, paletteLength).ToArray();
    }

    private static WaterCartScanResult RebuildImportedScanResult(
        WaterCartScanResult source,
        WaterRomImportPlan plan,
        string gameCode)
    {
        string headerTitle = !string.IsNullOrWhiteSpace(plan.HeaderTitle)
            ? plan.HeaderTitle
            : plan.DisplayTitle;

        int startBucket = plan.PhysicalBuckets.Count > 0
            ? plan.PhysicalBuckets[0]
            : plan.MenuItem.StartBucket;
        int endBucket = plan.UsesWlMode
            ? startBucket
            : plan.MenuItem.EndBucket;

        List<DetectedNorGameInfo> games = source.Games
            .Where(game => game.StartBucket != startBucket)
            .Select(game => new DetectedNorGameInfo
            {
                StartBucket = game.StartBucket,
                EndBucket = game.EndBucket,
                Title = game.Title,
                GameCode = game.GameCode,
                IsMenu = game.IsMenu,
            })
            .ToList();

        games.Add(new DetectedNorGameInfo
        {
            StartBucket = startBucket,
            EndBucket = endBucket,
            Title = headerTitle,
            GameCode = gameCode,
            IsMenu = false,
        });

        games = games
            .OrderBy(game => game.StartBucket)
            .ToList();

        return WaterCartScanner.RebuildCachedScanResult(
            source,
            wlMappingOverride: plan.UpdatedWlMapping,
            menuConfigOverride: plan.UpdatedMenuConfig,
            gamesOverride: games);
    }

    private PendingRomPreparation BuildPendingRomPreparation(
        PendingRomImportItem item,
        byte[] romBytes,
        WaterCartScanResult? scanResult,
        BurnProfileMode burnProfileMode,
        bool applyWaitcntPatch,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureReplacementRomFits(item, romBytes.Length);
        BatterylessPatchInspection inspection = GetBatterylessInspection(item);
        bool alreadyPrepared = HasPreparedSavePatch(
            item.SramPatchTargetIdentifier,
            item.AppliedSramPatchIdentifier,
            inspection);
        bool shouldApplySramPatch = item.WantsSram(burnProfileMode) &&
            !alreadyPrepared &&
            !string.IsNullOrWhiteSpace(item.SramPatchTargetIdentifier);
        bool shouldApplyBatterylessPatch = CanApplyBatterylessPatch(item, burnProfileMode);
        bool shouldApplyFlashPatch = item.WantsFlash(burnProfileMode);

        if (RequiresBatterylessPatchButUnavailable(item, burnProfileMode))
        {
            throw new InvalidOperationException(Tf(
                "error",
                "batteryless_patch_unavailable_for_file",
                "The current no-battery mode requires a batteryless patch for {0}, but no payload space is available in this ROM.",
                item.FileName));
        }

        bool shouldApplyWaitcntPatch = applyWaitcntPatch;

        if (!shouldApplyWaitcntPatch && !shouldApplySramPatch && !shouldApplyBatterylessPatch && !shouldApplyFlashPatch)
        {
            return new PendingRomPreparation
            {
                PendingItem = item,
            };
        }

        CartridgeDefinition? cartridgeDefinition = shouldApplyBatterylessPatch && scanResult is not null
            ? ResolveBatterylessCartridge(scanResult)
            : null;

        return new PendingRomPreparation
        {
            PendingItem = item,
            PatchedRomTask = Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] workingRomBytes = romBytes.ToArray();
                var appliedPatches = new List<string>();

                if (shouldApplyWaitcntPatch)
                {
                    WaitcntPatchService.Apply(workingRomBytes);
                    appliedPatches.Add("WAITCNT");
                    cancellationToken.ThrowIfCancellationRequested();
                }

                // WAITCNT 扫描先处理原 ROM，保留 FLASH 驱动自己的存档总线时序设置。
                if (shouldApplyFlashPatch && !GbaFlashSavePatchService.TryPrepare(ref workingRomBytes))
                    throw new InvalidDataException(GbaCardText("patch_flash_failed",
                        "当前 ROM 无法应用 FLASH 存档补丁。", "The FLASH save patch could not be applied to this ROM."));
                if (shouldApplyFlashPatch)
                    appliedPatches.Add("FLASH");

                if (shouldApplySramPatch)
                {
                    var sramPatchResult = sramPatchService.TryApply(workingRomBytes);
                    if (!sramPatchResult.Patched || sramPatchResult.RomData.Length != workingRomBytes.Length)
                    {
                        throw new InvalidOperationException(Tf(
                            "error",
                            "sram_patch_failed_for_file",
                            "Unable to apply the SRAM patch for {0}.",
                            item.FileName));
                    }

                    workingRomBytes = sramPatchResult.RomData;
                    appliedPatches.Add($"SRAM ({sramPatchResult.PatchSetName ?? item.SramPatchTargetIdentifier})");
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (shouldApplyBatterylessPatch)
                {
                    if (cartridgeDefinition is null)
                    {
                        throw new InvalidOperationException(Tf(
                            "error",
                            "batteryless_patch_chip_unsupported",
                            "The current NOR chip is not mapped to a supported batteryless patch profile."));
                    }

                    var batterylessResult = batterylessPatchService.TryApply(workingRomBytes, cartridgeDefinition);
                    if (batterylessResult.Patched)
                    {
                        workingRomBytes = batterylessResult.RomData;
                        appliedPatches.Add("Batteryless");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (appliedPatches.Count > 0)
                {
                    AppendLog(Tf(
                        "log",
                        "rom_patches_applied",
                        "Applied patches: {0} -> {1}",
                        item.FileName,
                        string.Join(" + ", appliedPatches)));
                }

                EnsureReplacementRomFits(item, workingRomBytes.Length);
                return workingRomBytes;
            }, cancellationToken),
        };
    }

    private void ProgramNorSegments(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        NorGeometryInfo geometry,
        IReadOnlyList<WaterNorWriteSegment> segments,
        CancellationToken cancellationToken = default,
        BurnProfileMode? burnProfileMode = null,
        bool directLegacyAddress = false)
    {
        if (segments.Count == 0) return;
        var sectorMap = NorSectorMap.FromGeometry(geometry, WaterWlMappingCodec.SectorSize);
        foreach (var segment in segments)
        {
            if (segment.Data.Length == 0 || !sectorMap.IsAlignedRange(segment.StartAddress, segment.Data.Length))
            {
                throw new InvalidOperationException(Tf(
                    "error",
                    "import_segment_alignment_invalid",
                    "Import segment {0} is not aligned to the NOR sector size.",
                    segment.Label));
            }
        }

        bool originalBeggarWindow =
            burnProfileMode is (BurnProfileMode.BeggarNoBattery or BurnProfileMode.BeggarFram or BurnProfileMode.BeggarWithBattery) &&
            serialPorts.TryGetValue(protocol.PortName, out var entry) && entry.Module is Programmers.BeggarProgrammer;
        ushort bufferWriteBytes = GetEffectiveBufferWriteBytes(geometry);
        var backend = GbaNorBackends.Create(
            protocol,
            geometry,
            isWaterLink: programmerKind != ProgrammerKind.BeggarLegacy,
            directLinear: directLegacyAddress,
            bufferWriteBytes: bufferWriteBytes,
            originalBeggarWindow: originalBeggarWindow,
            initialSelectedBucket: -1);

        var stages = segments
            .Select(seg => new NorWriteStage(
                seg.Label,
                [new NorWritePatch(seg.StartAddress, seg.Data, seg.Label)],
                EraseOnly: seg.EraseOnly))
            .ToArray();
        var plan = new NorWritePlan(
            stages,
            new NorWriteOptions(
                SmartDiff: SmartDiffWriteEnabled,
                VerifyAfterWrite: VerifyAfterWriteEnabled,
                SkipBlankProgram: true));
        var callbacks = NorWriteCallbacks.Create(
            emitVerboseSectorLogs: false,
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
}
