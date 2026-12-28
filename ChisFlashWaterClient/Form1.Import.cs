using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Diagnostics;
using System.Globalization;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private const int NorProgramChunkSizeBytes = 4096;
    private const string WorkspaceRowDragFormat = "ChisFlashWaterClient.WorkspaceRowIndex";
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

    private sealed class PendingRomAnalysisResult
    {
        public int Index { get; init; }
        public string FilePath { get; init; } = string.Empty;
        public List<PendingRomImportItem> PendingItems { get; init; } = [];
        public List<string> Messages { get; init; } = [];
        public Exception? Error { get; init; }
    }

    private void ConfigureDragDropTargets()
    {
        ConfigureExternalFileDrop(this);
        ConfigureExternalFileDrop(groupBoxList);
    }

    private void ConfigureExternalFileDrop(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter -= ExternalFileDrop_DragEnter;
        control.DragDrop -= ExternalFileDrop_DragDrop;
        control.DragEnter += ExternalFileDrop_DragEnter;
        control.DragDrop += ExternalFileDrop_DragDrop;
    }

    private void ExternalFileDrop_DragEnter(object? sender, DragEventArgs e)
    {
        if (isBusy || !WorkspaceUnlocked)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        string[]? files = e.Data?.GetData(DataFormats.FileDrop) as string[];
        bool hasSupportedFiles = files is not null && files.Any(IsSupportedRomFile);
        if (!hasSupportedFiles)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        e.Effect = DragDropEffects.Copy;
    }

    private async void ExternalFileDrop_DragDrop(object? sender, DragEventArgs e)
    {
        if (!WorkspaceUnlocked) return;
        string[]? droppedFiles = e.Data?.GetData(DataFormats.FileDrop) as string[];
        if (droppedFiles is null || droppedFiles.Length == 0)
        {
            return;
        }

        string[] romFiles = droppedFiles
            .Where(IsSupportedRomFile)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (romFiles.Length == 0)
        {
            AppendLog(T("log", "rom_drop_no_valid_files", "No supported ROM files were found in the drag-and-drop payload."));
            return;
        }

        await RunUiActionSafelyAsync(() => AddPendingRomFilesAsync(romFiles));
    }

    private async Task SelectRomFilesForQueueAsync()
    {
        if (SupportsGbaCardMode()) { await SelectGbaListSlotAsync(); return; }
        if (IsSelectedGbaMenuRow()) { await SelectGbaMenuAsync(); return; }
        if (IsGbaSingleCardMode()) { await SelectSingleGbaFileAsync(); return; }
        if (IsChisFlash10Mode()) { await SelectChisFlash10FileAsync(); return; }
        if (IsGbcRawImageMode()) { await SelectGbcImageFileAsync(); return; }
        if (IsMbc5FixedSlotMode())
        {
            if (IsMbc5MaxMode()) await SelectMbc5SlotFilesAsync(FindEmptyMbc5GameSlot());
            else await SelectMbc5FilesAsync();
            return;
        }
        if (isBusy)
        {
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Multiselect = true,
            CheckFileExists = true,
            Title = T("dialog", "queue_add_rom_title", "Add ROMs To Queue"),
            Filter = GetRomOpenFileDialogFilter(),
        };

        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.FileNames.Length == 0)
        {
            return;
        }

        await AddPendingRomFilesAsync(dialog.FileNames);
    }

    private async Task AddPendingRomFilesAsync(IEnumerable<string> filePaths)
    {
        if (SupportsGbaCardMode() && !appendingGbaListGames) { await ImportGbaListFilesAsync(filePaths); return; }
        if (IsGbaSingleCardMode()) { await AddSingleGbaFilesAsync(filePaths); return; }
        if (IsChisFlash10Mode()) { await AddChisFlash10FilesAsync(filePaths); return; }
        if (IsGbcRawImageMode()) { await AddGbcImageFilesAsync(filePaths); return; }
        if (IsMbc5FixedSlotMode()) { await AddMbc5FilesAsync(filePaths); return; }
        if (isBusy)
        {
            return;
        }

        if (IsFcWorkspaceActive)
        {
            await fcWorkspace!.ImportAsync(filePaths);
            return;
        }

        if (!WorkspaceUnlocked && IsWorkspaceModificationLocked())
        {
            await ImportMdWithoutCardAsync(filePaths);
            return;
        }

        string[] romFiles = RomArchiveImportService.ExpandPaths(filePaths)
            .Where(IsSupportedRomFile)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (romFiles.Length == 0)
        {
            AppendLog(T("log", "rom_drop_no_valid_files", "No supported ROM files were found in the drag-and-drop payload."));
            return;
        }

        HashSet<string> existingFiles = pendingImportItems
            .Select(item => string.IsNullOrWhiteSpace(item.SourceImportKey) ? item.FilePath : item.SourceImportKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> filesToAnalyze = [];
        List<string> skippedFiles = [];

        foreach (string filePath in romFiles)
        {
            if (!existingFiles.Add(filePath))
            {
                skippedFiles.Add(Path.GetFileName(filePath));
                continue;
            }

            filesToAnalyze.Add(filePath);
        }

        if (filesToAnalyze.Count == 0)
        {
            if (skippedFiles.Count > 0)
            {
                AppendLog(Tf(
                    "log",
                    "queue_add_duplicate_skipped",
                    "The following files are already in the burn queue and were skipped: {0}",
                    string.Join(", ", skippedFiles)));
            }

            return;
        }

        AppendLog(Tf(
            "log",
            "queue_add_start",
            "Start analyzing {0} ROM file(s) in the background.",
            filesToAnalyze.Count));

        int selectionIndex = workspaceRows.Count;
        List<PendingRomImportItem> placeholderItems = filesToAnalyze
            .Select(CreatePendingRomPlaceholderItem)
            .ToList();
        foreach (PendingRomImportItem item in placeholderItems)
        {
            pendingImportItems.Add(item);
            workspaceRows.Add(new WorkspaceListRow
            {
                PendingItem = item,
                IsLoadingPlaceholder = true,
                GbcDedicatedSaveAllocationOverride = item.GbcDedicatedSaveAllocationOverride,
            });
        }

        RefreshWorkspaceGrid(selectionIndex);
        SetQueueAnalysisState(true, filesToAnalyze.Count);

        PendingRomAnalysisResult[] analysisResults;
        try
        {
            bool isGbcWorkspaceMode = IsGbcWorkspaceMode();
            analysisResults = await AnalyzePendingRomFilesAsync(filesToAnalyze.ToArray(), isGbcWorkspaceMode);

            List<PendingRomImportItem> newItems = [];
            foreach (PendingRomAnalysisResult result in analysisResults.OrderBy(result => result.Index))
            {
                PendingRomImportItem placeholderItem = placeholderItems[result.Index];
                int pendingIndex = pendingImportItems.FindIndex(item => ReferenceEquals(item, placeholderItem));
                int workspaceIndex = workspaceRows.FindIndex(row => ReferenceEquals(row.PendingItem, placeholderItem));
                if (pendingIndex < 0 && workspaceIndex < 0)
                {
                    continue;
                }

                if (result.PendingItems.Count > 0)
                {
                    foreach (string message in result.Messages)
                    {
                        AppendLog(message);
                    }

                    newItems.AddRange(result.PendingItems);

                    if (pendingIndex >= 0)
                    {
                        pendingImportItems.RemoveAt(pendingIndex);
                    }

                    if (workspaceIndex >= 0)
                    {
                        workspaceRows.RemoveAt(workspaceIndex);
                    }

                    if (pendingIndex >= 0)
                    {
                        pendingImportItems.InsertRange(pendingIndex, result.PendingItems);
                    }

                    if (workspaceIndex >= 0)
                    {
                        workspaceRows.InsertRange(
                            workspaceIndex,
                            result.PendingItems.Select(item => new WorkspaceListRow
                            {
                                PendingItem = item,
                                IsLoadingPlaceholder = false,
                                GbcDedicatedSaveAllocationOverride = item.GbcDedicatedSaveAllocationOverride,
                            }));
                    }

                    continue;
                }

                if (pendingIndex >= 0)
                {
                    pendingImportItems.RemoveAt(pendingIndex);
                }

                if (workspaceIndex >= 0)
                {
                    workspaceRows.RemoveAt(workspaceIndex);
                }

                AppendLog(Tf(
                    "log",
                    "queue_add_file_failed",
                    "Failed to analyze {0}: {1}",
                    Path.GetFileName(result.FilePath),
                    result.Error?.Message ?? T("value", "unknown", "Unknown")));
            }

            MatchPendingGbaCovers(newItems);
            RefreshWorkspaceGrid(GetSafeSelectionIndex(selectionIndex, workspaceRows.Count));

            if (newItems.Count == 0)
            {
                if (skippedFiles.Count > 0)
                {
                    AppendLog(Tf(
                        "log",
                        "queue_add_duplicate_skipped",
                        "The following files are already in the burn queue and were skipped: {0}",
                    string.Join(", ", skippedFiles)));
                }

                return;
            }

            AppendLog(Tf(
                "log",
                "queue_add_done",
                "Added {0} ROM file(s) to the burn queue. You can drag rows to reorder them before burning.",
                newItems.Count));

            foreach (PendingRomImportItem item in newItems)
            {
                if(item.MdRom is not null)continue;
                AppendLog(Tf(
                    "log",
                    "queue_add_analyzed",
                    "Analyzed {0} | save={1} | patch={2} | alloc={3}",
                    item.FileName,
                    FormatDetectedSaveTypeDisplay(item.SaveTypeInfo),
                    FormatPendingPatchDisplay(item),
                    FormatAllocatedSizeText(GetPendingAllocatedSizeBytes(item))));
            }

            if (skippedFiles.Count > 0)
            {
                AppendLog(Tf(
                    "log",
                    "queue_add_duplicate_skipped",
                    "The following files are already in the burn queue and were skipped: {0}",
                    string.Join(", ", skippedFiles)));
            }
        }
        finally
        {
            SetQueueAnalysisState(false, filesToAnalyze.Count);
        }
    }

    private async Task<PendingRomAnalysisResult[]> AnalyzePendingRomFilesAsync(
        string[] romFiles,
        bool isGbcWorkspaceMode)
    {
        using SemaphoreSlim semaphore = new(8, 8);
        Task<PendingRomAnalysisResult>[] tasks = romFiles
            .Select((filePath, index) => AnalyzePendingRomFileAsync(index, filePath, semaphore, isGbcWorkspaceMode))
            .ToArray();
        return await Task.WhenAll(tasks);
    }

    private async Task<PendingRomAnalysisResult> AnalyzePendingRomFileAsync(
        int index,
        string filePath,
        SemaphoreSlim semaphore,
        bool isGbcWorkspaceMode)
    {
        await semaphore.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    (List<PendingRomImportItem> pendingItems, List<string> messages) =
                        CreatePendingRomImportItemsFromSource(filePath, isGbcWorkspaceMode);
                    return new PendingRomAnalysisResult
                    {
                        Index = index,
                        FilePath = filePath,
                        PendingItems = pendingItems,
                        Messages = messages,
                    };
                }
                catch (Exception ex)
                {
                    return new PendingRomAnalysisResult
                    {
                        Index = index,
                        FilePath = filePath,
                        Error = ex,
                    };
                }
            });
        }
        finally
        {
            semaphore.Release();
        }
    }

    private void SetQueueAnalysisState(bool analyzing, int fileCount = 0)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action<bool, int>(SetQueueAnalysisState), analyzing, fileCount);
            return;
        }

        if (analyzing)
        {
            activeQueueAnalysisBatchCount++;
            queueAnalysisFileCount += Math.Max(1, fileCount);
        }
        else
        {
            activeQueueAnalysisBatchCount = Math.Max(0, activeQueueAnalysisBatchCount - 1);
            queueAnalysisFileCount = activeQueueAnalysisBatchCount == 0
                ? 0
                : Math.Max(1, queueAnalysisFileCount - Math.Max(1, fileCount));
        }

        isAnalyzingQueueImports = activeQueueAnalysisBatchCount > 0;
        dataGridViewRoms.Enabled = !isBusy;
        labelStatus.Text = isAnalyzingQueueImports
            ? GetQueueAnalysisStatusText()
            : !isBusy
                ? T("status", "ready", "Ready")
                : labelStatus.Text;
        UpdateActionButtons(isBusy);

        if (!isAnalyzingQueueImports)
        {
            ShowWorkspaceCapacityWarningIfExceeded();
        }
    }

    private void ShowWorkspaceCapacityWarningIfExceeded()
    {
        if (isAnalyzingQueueImports || currentScanResult is null || IsWorkspaceModificationLocked() ||
            (SupportsGbaCardMode() && !currentScanResult.MenuConfig.IsDetected && !IsGbaConversionDraft()))
        {
            return;
        }

        if (TryValidateWorkspaceCapacity(out _))
        {
            return;
        }

        AppendLog(T("log", "workspace_capacity_exceeded_hint", "Current workspace exceeds cart capacity. Remove games before writing."));
    }

    private string GetQueueAnalysisStatusText()
    {
        return Tf(
            "status",
            "queue_analyzing",
            "Analyzing {0} ROM file(s)...",
            Math.Max(1, queueAnalysisFileCount));
    }

    private static PendingRomImportItem CreatePendingRomPlaceholderItem(string filePath)
    {
        FileInfo info = new(filePath);
        return new PendingRomImportItem
        {
            FilePath = filePath,
            SourceImportKey = filePath,
            FileName = info.Name,
            IsLoadingPlaceholder = true,
            DisplayTitle = info.Name,
            HeaderTitle = string.Empty,
            FileSizeBytes = info.Exists ? info.Length : 0,
        };
    }

    private (List<PendingRomImportItem> Items, List<string> Messages) CreatePendingRomImportItemsFromSource(
        string filePath,
        bool isGbcWorkspaceMode)
    {
        var sources = RomArchiveImportService.Preview(filePath);
        if (sources.Any(s=>s.MdRom is not null || s.EntryIndex is not null || s.Platform is RomPlatform.Fc or RomPlatform.Snes))
        {
            var imported = new List<PendingRomImportItem>();
            foreach(var source in sources)
            {
                if(source.Platform==RomPlatform.Snes)
                {
                    var snes=GbaMultiMenuBuilder.Snes.SnesRomImportService.CreateGame(GbaMultiMenuBuilder.Snes.SnesRomImportService.ReadRom(source),source.Title);
                    imported.Add(new PendingRomImportItem{ImportedPlatform=RomPlatform.Snes,FilePath=RomArchiveImportService.Materialize(source),SourceImportKey=filePath,
                        FileName=source.EntryName,DisplayTitle=source.Title,HeaderTitle="SNES · "+snes.Snes!.MappingDisplay,FileSizeBytes=snes.RomBytes,
                        SaveTypeInfo=new(DetectedSaveTypeKind.Unknown,null)});
                    continue;
                }
                if(source.MdRom is null)
                {
                    string actual=RomArchiveImportService.Materialize(source);
                    if(source.Platform==RomPlatform.Fc)
                    {
                        var info=GbaMultiMenuBuilder.Fc.NesRomHeaderService.Parse(File.ReadAllBytes(actual));
                        imported.Add(new PendingRomImportItem{ImportedPlatform=RomPlatform.Fc,FcRom=info,FilePath=actual,SourceImportKey=filePath,
                            FileName=source.EntryName,DisplayTitle=source.Title,HeaderTitle="NES",FileSizeBytes=source.Length});
                    }
                    else imported.Add(CreatePendingRomImportItem(actual,filePath,source.Title,isGbcWorkspaceModeOverride:source.Platform==RomPlatform.Gbc));
                    continue;
                }
                var md=source.MdRom with{Title=source.Title};
                string? error=null;
                if(md.CanRead)try{_ = GbaMultiMenuBuilder.Md.MdRomImportService.ReadRom(md);}catch(Exception ex)when(ex is IOException or InvalidDataException){error=ex.Message;}
                imported.Add(new PendingRomImportItem { ImportedPlatform=RomPlatform.Md,MdRom=md,MdReadError=error,FilePath=md.SourcePath,SourceImportKey=filePath,
                    FileName=md.EntryName,DisplayTitle=md.Title,HeaderTitle=md.Assessment.ProductCode.Trim(),FileSizeBytes=md.RomBytes,
                    SaveTypeInfo=new(DetectedSaveTypeKind.Unknown,null) });
            }
            return (imported,[]);
        }
        if(Path.GetExtension(filePath).Equals(".zip",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(ClientText.T("client", "zip_no_games", "No recognized GBA, GB/GBC, NES or MD games were found in the ZIP archive."));
        WaterMulticartImportAnalysis? multicartAnalysis = WaterMulticartRomAnalyzer.TryAnalyze(filePath);
        if (multicartAnalysis is null)
        {
            return ([CreatePendingRomImportItem(filePath, isGbcWorkspaceModeOverride: isGbcWorkspaceMode)], []);
        }

        List<PendingRomImportItem> items = multicartAnalysis.ExtractedRoms
            .OrderBy(item => item.OrderIndex)
            .Select(item => CreatePendingRomImportItem(
                item.FilePath,
                sourceImportKey: filePath,
                displayTitleOverride: item.DisplayTitle,
                importedFromMulticart: true,
                isGbcWorkspaceModeOverride: isGbcWorkspaceMode))
            .ToList();

        return (items, multicartAnalysis.Messages.ToList());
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

    private static string TryReadQueuedRomHeaderTitle(string filePath)
    {
        try
        {
            using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] header = new byte[192];
            int readLength = stream.Read(header, 0, header.Length);
            if (readLength < header.Length)
            {
                Array.Resize(ref header, readLength);
            }

            string title = WaterCartScanner.DecodeGbaHeaderTitle(header);
            return WaterMenuConfigCodec.NormalizeTitle(title);
        }
        catch
        {
            return string.Empty;
        }
    }

    private void RebuildWorkspaceRows()
    {
        RebuildWorkspaceRows(-1);
    }

    private void RebuildWorkspaceRows(int selectedIndex)
    {
        if (IsMbc5FixedSlotMode()) { RefreshMbc5Grid(selectedIndex); return; }
        workspaceRows.Clear();

        if (currentScanResult is not null)
        {
            foreach (WaterCartEntry entry in GetWorkspaceBaseEntries(currentScanResult))
            {
                if (removedGbaGames.Contains(entry)) continue;
                workspaceRows.Add(new WorkspaceListRow
                {
                    CartEntry = entry,
                    GbcDedicatedSaveAllocationOverride = entry.HasBattery && entry.RamBankCount > 0
                        ? !entry.UsesSharedSave
                        : null,
                });
            }
        }

        foreach (PendingRomImportItem item in pendingImportItems)
        {
            workspaceRows.Add(new WorkspaceListRow
            {
                PendingItem = item,
                IsLoadingPlaceholder = item.IsLoadingPlaceholder,
                GbcDedicatedSaveAllocationOverride = item.GbcDedicatedSaveAllocationOverride,
            });
        }

        RefreshWorkspaceGrid(selectedIndex);
    }

    private IEnumerable<WaterCartEntry> GetWorkspaceBaseEntries(WaterCartScanResult scanResult)
    {
        if (HasPendingGbaWorkspaceClear() && ReferenceEquals(gbaWorkspaceClearSource, scanResult)) return [];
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

    private void RefreshWorkspaceGrid(int selectedIndex = -1)
    {
        if (IsGbaSingleCardMode()) { gbaSingleGridActive = false; RefreshGbaCardModeUi(); return; }
        if (IsChisFlash10Mode()) { RefreshChisFlash10Grid(); return; }
        dataGridViewRoms.ReadOnly = false;
        if (IsMbc5FixedSlotMode()) { RefreshMbc5Grid(selectedIndex); return; }
        bool retainPosition = keepMulticartList && !analyzingShellCard && selectedIndex < 0;
        var previousCell = retainPosition ? dataGridViewRoms.CurrentCell : null;
        int previousRow = previousCell?.RowIndex ?? -1;
        int previousColumn = previousCell?.ColumnIndex ?? 0;
        int previousTop = retainPosition ? dataGridViewRoms.FirstDisplayedScrollingRowIndex : -1;
        RestoreMbc5GridColumns();
        dataGridViewRoms.Rows.Clear();
        bool gbaWorkspace = SupportsGbaCardMode();
        bool hasGbaMenu = gbaWorkspace && HasGbaListMenu();
        RomTitleLayout gbaTitleLayout = gbaWorkspace
            ? hasGbaMenu ? RomTitleLayout.FreeMulticart : RomTitleLayout.Single
            : RomTitleLayout.Other;
        RomTitleLayout gbTitleLayout = GetGbWorkspaceTitleLayout();
        if (hasGbaMenu) AddGbaMenuGridRow();
        if (HasGbcFreeMenu()) AddGbcFreeMenuRow();
        if (dataGridViewRoms.Columns["GbcDedicatedSave"] is DataGridViewColumn dedicatedSaveColumn)
        {
            dedicatedSaveColumn.Visible = IsGbcWorkspaceMode();
        }

        for (int i = 0; i < workspaceRows.Count; i++)
        {
            WorkspaceListRow row = workspaceRows[i];
            bool isPending = row.IsPending;
            bool isLoadingPlaceholder = row.IsLoadingPlaceholder;
            WaterCartEntry? entry = row.CartEntry;
            PendingRomImportItem? pending = row.PendingItem;
            bool isReplacement = pending is not null && (entry is not null || pending.ReplacementCapacityBytes > 0);
            int allocatedSizeBytes = isLoadingPlaceholder ? 0 : GetWorkspaceRowAllocatedSizeBytes(row);
            string saveStatusText = isLoadingPlaceholder
                ? string.Empty
                : entry is not null
                    ? FormatWorkspaceSaveStatusText(entry)
                    : string.Empty;

            int rowIndex = dataGridViewRoms.Rows.Add(
                FormatWorkspaceOrderText(row, i),
                isLoadingPlaceholder
                    ? T("value", "row_state_loading", "Loading")
                    : pending?.MdRom is not null ? ClientText.T("client", "md_import", "MD import") : isPending
                    ? T("value", "row_state_pending", "Pending")
                    : T("value", "row_state_cart", "On Cart"),
                pending?.MdRom?.ArchiveIndex is not null ? "ZIP" : isPending
                    ? T("value", "source_file", "File")
                    : entry?.SourceText ?? string.Empty,
                isLoadingPlaceholder
                    ? string.Empty
                    : pending?.ImportedPlatform is { } platform ? (platform == RomPlatform.Fc ? "NES" : platform.ToString().ToUpperInvariant()) : isPending
                    ? T("value", "kind_game", "Game")
                    : entry?.KindText ?? string.Empty,
                isLoadingPlaceholder
                    ? pending?.FileName ?? GetWorkspaceRowDisplayTitle(row)
                    : GetWorkspaceRowDisplayTitle(row),
                isLoadingPlaceholder
                    ? string.Empty
                    : isPending
                    ? pending?.HeaderTitle ?? string.Empty
                    : entry?.HeaderTitle ?? string.Empty,
                FormatAllocatedSizeText(allocatedSizeBytes),
                isLoadingPlaceholder
                    ? string.Empty
                    : isPending
                    ? FormatDetectedSaveTypeDisplay(pending!.SaveTypeInfo)
                    : entry?.SaveTypeText ?? string.Empty,
                !isLoadingPlaceholder && ResolveWorkspaceRowUsesDedicatedSave(row),
                isLoadingPlaceholder
                    ? string.Empty
                    : FormatWorkspacePatchOrMbcDisplay(row),
                isPending
                    ? entry is not null ? FormatWorkspaceSaveSlotText(entry) : string.Empty
                    : entry is not null ? FormatWorkspaceSaveSlotText(entry) : string.Empty,
                saveStatusText);
            DataGridViewRow gridRow = dataGridViewRoms.Rows[rowIndex];
            if(pending?.MdRom is not null)
            {
                foreach(DataGridViewCell cell in gridRow.Cells)cell.ToolTipText=pending.MdRom.SourceLabel+"\n"+(pending.MdReadError??pending.MdRom.Assessment.Message);
                if(pending.MdRom.Assessment.Excluded||pending.MdReadError is not null)gridRow.DefaultCellStyle.ForeColor=Color.Firebrick;
            }
            if (isReplacement)
            {
                gridRow.Cells["AllocSize"].ToolTipText = Tf("grid", "replacement_size_detail",
                    "Replacement ROM: {0} | Planned allocation: {1}",
                    FormatMiBSize(pending!.FileSizeBytes), FormatMiBSize(allocatedSizeBytes));
            }
            gridRow.Tag = row;
            BindWorkspaceRomTitle(gridRow, row, gbaTitleLayout, gbTitleLayout);
            if (pending is { IsLoadingPlaceholder: false, FcRom: null, MdRom: null, ImportedPlatform: null or RomPlatform.Gba } &&
                gbaWorkspace)
                InstallPatchPickerCell(gridRow);
            ApplyGbcDedicatedSaveCellStyle(gridRow, row);
            ApplySaveStatusCellStyle(gridRow, saveStatusText);
            if (isLoadingPlaceholder)
            {
                ApplyLoadingPlaceholderRowStyle(gridRow);
            }
            if (IsGbaConversionDraft() && row.CartEntry is not null && row.PendingItem is null)
            {
                string allocation = FormatMiBSize(GetGbaPreservationLength());
                gridRow.Cells["AllocSize"].Value = KnownGbaSourceLength(row.CartEntry) > 0 ? allocation :
                    ShellText($"预留 {allocation}", $"Reserved {allocation}");
                gridRow.Cells["SaveType"].Value = ClientText.T("client", "save_unanalyzed", "Not analyzed");
                gridRow.Cells["PatchStatus"].Value = ClientText.T("client", "keep_pending", "Pending preservation; read and move to the game area when burned");
            }
        }


        UpdateWorkspaceGroupTitle();

        selectedIndex = GridIndexFromWorkspace(selectedIndex);
        if (previousRow >= 0) selectedIndex = Math.Min(previousRow, dataGridViewRoms.Rows.Count - 1);
        if (selectedIndex < 0 && SupportsGbaCardMode() && dataGridViewRoms.Rows.Count > 0)
            selectedIndex = HasGbaListMenu() && dataGridViewRoms.Rows.Count > 1 ? 1 : 0;
        if (selectedIndex >= 0 && selectedIndex < dataGridViewRoms.Rows.Count)
        {
            dataGridViewRoms.ClearSelection();
            dataGridViewRoms.Rows[selectedIndex].Selected = true;
            if (dataGridViewRoms.Columns.Count > 0)
            {
                int column = dataGridViewRoms.Columns[previousColumn].Visible ? previousColumn : 0;
                dataGridViewRoms.CurrentCell = dataGridViewRoms.Rows[selectedIndex].Cells[column];
            }
        }

        if (previousTop >= 0 && previousTop < dataGridViewRoms.Rows.Count)
            dataGridViewRoms.FirstDisplayedScrollingRowIndex = previousTop;
        dataGridViewRoms.Enabled = !isBusy;
        UpdateActionButtons(isBusy);
        RefreshGbaCardModeUi();
    }

    private string FormatWorkspaceOrderText(WorkspaceListRow row, int rowIndex)
    {
        if (SupportsGbaCardMode() || IsGbcFreeWorkspace()) return ClientText.Tf("client", "game_number", "Game {0}", rowIndex + 1);
        string orderText = (rowIndex + 1).ToString("000", CultureInfo.CurrentCulture);
        return row.CartEntry is not null && IsCurrentChipSaveEntry(row.CartEntry)
            ? orderText + "★"
            : orderText;
    }

    private static void ApplyLoadingPlaceholderRowStyle(DataGridViewRow row)
    {
        Color mutedBackColor = SystemColors.ControlLight;

        row.DefaultCellStyle.BackColor = mutedBackColor;
        row.DefaultCellStyle.SelectionBackColor = mutedBackColor;
        row.DefaultCellStyle.ForeColor = SystemColors.GrayText;
        row.DefaultCellStyle.SelectionForeColor = SystemColors.GrayText;

        foreach (DataGridViewCell cell in row.Cells)
        {
            cell.Style.BackColor = mutedBackColor;
            cell.Style.SelectionBackColor = mutedBackColor;
            cell.Style.ForeColor = SystemColors.GrayText;
            cell.Style.SelectionForeColor = SystemColors.GrayText;
        }

        int titleColumnIndex = row.DataGridView?.Columns["Title"]?.Index ?? -1;
        if (titleColumnIndex >= 0 && titleColumnIndex < row.Cells.Count)
        {
            row.Cells[titleColumnIndex].Style.ForeColor = SystemColors.ControlText;
            row.Cells[titleColumnIndex].Style.SelectionForeColor = SystemColors.ControlText;
        }
    }

    private void ApplyGbcDedicatedSaveCellStyle(DataGridViewRow gridRow, WorkspaceListRow row)
    {
        int columnIndex = gridRow.DataGridView?.Columns["GbcDedicatedSave"]?.Index ?? -1;
        if (columnIndex < 0 || columnIndex >= gridRow.Cells.Count)
        {
            return;
        }

        DataGridViewCell cell = gridRow.Cells[columnIndex];
        bool selectable = IsGbcDedicatedSaveAllocationSelectable(row);
        cell.ReadOnly = !selectable;
        cell.ToolTipText = selectable
            ? T("tooltip", "gbc_save_allocation_selectable", "Checked = dedicated save banks; unchecked = shared RAM banks.")
            : T("tooltip", "gbc_save_allocation_locked", "Only battery-backed GBC RAM games can be assigned dedicated save banks.");

        if (!selectable)
        {
            cell.Style.BackColor = SystemColors.ControlLight;
            cell.Style.SelectionBackColor = SystemColors.ControlLight;
            cell.Style.ForeColor = SystemColors.GrayText;
            cell.Style.SelectionForeColor = SystemColors.GrayText;
        }
    }

    private void ApplySaveStatusCellStyle(DataGridViewRow gridRow, string saveStatusText)
    {
        int columnIndex = gridRow.DataGridView?.Columns["SaveStatus"]?.Index ?? -1;
        if (columnIndex < 0 || columnIndex >= gridRow.Cells.Count)
        {
            return;
        }

        DataGridViewCell cell = gridRow.Cells[columnIndex];
        cell.Style.Font = IsPlainSaveStatusText(saveStatusText)
            ? dataGridViewRoms.Font
            : dataGridViewRoms.Columns["SaveStatus"]!.DefaultCellStyle.Font;
    }

    private bool IsPlainSaveStatusText(string saveStatusText)
    {
        if (string.IsNullOrWhiteSpace(saveStatusText))
        {
            return true;
        }

        string text = saveStatusText.Trim();
        return text.Equals(T("value", "save_status_empty_slot", "Empty Slot"), StringComparison.OrdinalIgnoreCase) ||
            text.Equals(T("value", "save_status_no_data", "No Save"), StringComparison.OrdinalIgnoreCase) ||
            text.Equals(T("value", "save_status_has_data", "Has Save"), StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Empty Slot", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("No Save", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Has Save", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("空槽", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("无存档", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("有存档", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("NONE", StringComparison.OrdinalIgnoreCase);
    }

    private static int GetSafeSelectionIndex(int preferredIndex, int itemCount)
    {
        return itemCount > 0
            ? Math.Clamp(preferredIndex, 0, itemCount - 1)
            : -1;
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

    private bool HasWorkspaceChanges()
    {
        return HasWorkspaceChanges(workspaceRows);
    }

    private bool HasWorkspaceChanges(IReadOnlyList<WorkspaceListRow> workspaceSnapshot)
    {
        if (currentScanResult is null)
            return gbaDraftMenu is not null || workspaceSnapshot.Any(row => row.IsPending);

        if (HasPendingGbaWorkspaceClear() || removedGbaGames.Count > 0) return true;
        if (IsGbcFreeWorkspace() &&
            (gbcFreeMenuDraft.HasValue || gbcFreeMenuHidden && currentScanResult.HasBeggarMaxDirectoryHeaders)) return true;

        if (HasBurnProfileMetadataChanges())
        {
            return true;
        }

        if (HasGbaMenuSelectionChanges(currentScanResult))
        {
            return true;
        }

        if (workspaceSnapshot.Any(row => row.IsPending || row.HasCoverEdit))
        {
            return true;
        }

        List<WaterCartEntry> baseEntries = GetWorkspaceBaseEntries(currentScanResult).ToList();
        if (workspaceSnapshot.Count != baseEntries.Count)
        {
            return true;
        }

        for (int i = 0; i < baseEntries.Count; i++)
        {
            WorkspaceListRow row = workspaceSnapshot[i];
            WaterCartEntry expectedEntry = baseEntries[i];
            if (row.PendingItem is not null || !ReferenceEquals(row.CartEntry, expectedEntry))
            {
                return true;
            }

            if (!string.Equals(GetWorkspaceRowDisplayTitle(row), expectedEntry.Title, StringComparison.Ordinal))
            {
                return true;
            }

            bool expectedDedicatedSave = expectedEntry.HasBattery &&
                expectedEntry.RamBankCount > 0 &&
                !expectedEntry.UsesSharedSave;
            if (ResolveWorkspaceRowUsesDedicatedSave(row) != expectedDedicatedSave)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryValidateWorkspaceCapacity(out string errorMessage)
    {
        errorMessage = string.Empty;

        if (currentScanResult is null || isAnalyzingQueueImports)
        {
            return true;
        }

        return TryValidateWorkspaceCapacity(CreateWorkspaceSnapshot(), out errorMessage);
    }

    private bool TryValidateWorkspaceCapacity(IReadOnlyList<WorkspaceListRow> workspaceSnapshot, out string errorMessage)
        => TryValidateWorkspaceCapacity(workspaceSnapshot, gbaIncludeCartGameInDraft, out errorMessage);

    private bool TryValidateWorkspaceCapacity(IReadOnlyList<WorkspaceListRow> workspaceSnapshot, bool keepCurrent, out string errorMessage)
    {
        errorMessage = string.Empty;
        try
        {
            foreach (var row in workspaceSnapshot)
                if (row.PendingItem is { ReplacementCapacityBytes: > 0 } item)
                    EnsureReplacementRomFits(item, GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, GetSelectedBurnProfileMode()));
        }
        catch (InvalidOperationException ex) { errorMessage = ex.Message; return false; }
        if (IsGbaConversionDraft())
        {
            long bytes = 0x400000L + workspaceSnapshot.Where(row => row.PendingItem is not null)
                .Sum(row => ((GetEstimatedPreparedRomLengthBytes(row.PendingItem!, row.PendingItem!.FileSizeBytes, GetSelectedBurnProfileMode()) + 0x3fffffL) / 0x400000) * 0x400000);
            if (keepCurrent)
            {
                long reserved = GetGbaPreservationLength();
                bytes += (reserved + 0x3fffff) / 0x400000 * 0x400000;
            }
            // 盖中盖口径：容量读数为 0 时不用它当上限，避免读数失败卡住合卡烧录；
            // 读到正数容量时才做真实的空间边界检查。
            if (currentScanResult!.Geometry.DeviceSizeBytes > 0 && bytes > currentScanResult.Geometry.DeviceSizeBytes) { errorMessage = ClientText.T("client", "multicart_exceeds_nor", "The multicart list exceeds the detected NOR capacity."); return false; }
            return true;
        }
        if(HasUnreadyPlatformImports(workspaceSnapshot)){errorMessage=ClientText.T("client", "platform_mode_required", "The list contains games for another platform or an unavailable core. Select the matching mode before burning.");return false;}

        if (currentScanResult is null)
        {
            return true;
        }

        if (!HasWorkspaceChanges(workspaceSnapshot) || workspaceSnapshot.All(row => !row.IsPending))
        {
            return true;
        }

        // VFHRAM 在实际写入前按两个分区及现行 A/B 目录分配存储单元。
        if (currentScanResult.IsVfhram) return true;

        BurnProfileMode burnProfileMode = GetSelectedBurnProfileMode();
        ProgrammerKind programmerKind = GetRequiredSelectedProgrammerKind();

        if (currentScanResult.IsBeggarMaxGbcMode)
        {
            if (IsGbcFreeWorkspace() && !HasGbcFreeMenu() &&
                workspaceSnapshot.Count == 1 && workspaceSnapshot[0].PendingItem is { } single)
            {
                int capacity = currentScanResult.Geometry.DeviceSizeBytes;
                if (capacity <= 0 || Math.Max(single.FileSizeBytes, single.GameBoyEffectiveRomSizeBytes) <= capacity)
                    return true;
                errorMessage = T("error", "gbc_image_too_large", "The ROM exceeds the detected NOR capacity.");
                return false;
            }

            try
            {
                ValidateBeggarMaxWorkspaceSnapshot(
                    workspaceSnapshot,
                    burnProfileMode,
                    GetSelectedGbcMenuLanguageMode());
                return true;
            }
            catch (InvalidOperationException ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        try
        {
            WaterCartScanResult plannedScan = BuildWorkspacePlanningScanResult(
                currentScanResult,
                workspaceSnapshot,
                burnProfileMode);

            foreach (WorkspaceListRow row in workspaceSnapshot.OrderBy(row => row.CartEntry is null)
                         .ThenBy(row => row.CartEntry?.SaveType is not > 0))
            {
                if (!row.IsPending || row.PendingItem is null)
                {
                    continue;
                }

                PendingRomImportItem item = row.PendingItem;
                long fileSizeBytes = Math.Max(1L, item.FileSizeBytes);
                int plannedRomLengthBytes = GetEstimatedPreparedRomLengthBytes(item, fileSizeBytes, burnProfileMode);
                byte? legacyMenuSaveTypeOverride = ResolveLegacyMenuSaveTypeOverride(item);
                WaterRomImportPlan plan = WaterRomImportPlanner.Plan(
                    plannedScan,
                    item.FilePath,
                    CapacityPlanningPlaceholderRom,
                    GetWorkspaceRowDisplayTitle(row),
                    plannedRomLengthBytes,
                    legacyMenuSaveTypeOverride,
                    row.CartEntry, currentScanResult.WlMapping.IsDetected && !HasPendingGbaWorkspaceClear());
                plannedScan = RebuildImportedScanResult(plannedScan, plan, string.Empty);
            }

            return true;
        }
        catch (InvalidOperationException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private bool TryGetSelectedWorkspaceRow(out WorkspaceListRow? row, out int rowIndex)
    {
        row = null;
        rowIndex = -1;

        if (dataGridViewRoms.SelectedRows.Count <= 0)
        {
            return false;
        }

        DataGridViewRow selectedRow = dataGridViewRoms.SelectedRows[0];
        row = selectedRow.Tag as WorkspaceListRow;
        rowIndex = row is null ? -1 : workspaceRows.IndexOf(row);
        return row is not null;
    }

    private bool TryGetSelectedPendingImportItem(out PendingRomImportItem? item, out int rowIndex)
    {
        item = null;
        return TryGetSelectedWorkspaceRow(out WorkspaceListRow? row, out rowIndex) &&
               (item = row?.PendingItem) is not null;
    }

    private void RemoveSelectedQueuedRom()
    {
        if (IsGbcFreeWorkspace() || IsVfhramWorkspace())
        {
            RemoveGbcFreeSelection();
            return;
        }
        if (SupportsGbaCardMode()) { RemoveGbaListSelection(); return; }
        if (IsGbaSingleCardMode()) { ClearSingleGbaPending(); return; }
        if (IsChisFlash10Mode()) { ClearChisFlash10Image(); return; }
        if (IsGbcRawImageMode()) { ClearGbcImage(); return; }
        if (IsMbc5FixedSlotMode()) { RemoveMbc5Slot(); return; }
        if (IsFcWorkspaceActive) { fcWorkspace!.RemoveSelected(); return; }
        if (isBusy)
        {
            return;
        }

        if (!TryGetSelectedPendingImportItem(out PendingRomImportItem? item, out int rowIndex) || item is null)
        {
            AppendLog(T("log", "queue_remove_no_selection", "Please select a queued ROM first."));
            return;
        }

        pendingImportItems.Remove(item);

        WorkspaceListRow? selectedRow = workspaceRows.FirstOrDefault(row => ReferenceEquals(row.PendingItem, item));
        if (selectedRow is not null && selectedRow.CartEntry is not null)
        {
            selectedRow.PendingItem = null;
            selectedRow.IsLoadingPlaceholder = false;
            RefreshWorkspaceGrid(GetSafeSelectionIndex(rowIndex, workspaceRows.Count));
            AppendLog(Tf("log", "replace_rom_removed", "Cancelled ROM replacement: {0}", item.FileName));
            return;
        }

        workspaceRows.RemoveAll(row => ReferenceEquals(row.PendingItem, item));
        RefreshWorkspaceGrid(GetSafeSelectionIndex(rowIndex, workspaceRows.Count));
        AppendLog(Tf("log", "queue_remove_done", "Removed queued ROM: {0}", item.FileName));
    }

    private void ClearQueuedRoms()
    {
        if (IsGbcFreeWorkspace() || IsVfhramWorkspace())
        {
            if (!isBusy && !isAnalyzingQueueImports) ClearGbcFreeWorkspace();
            return;
        }
        if (SupportsGbaCardMode()) { ClearGbaList(); return; }
        if (IsGbaSingleCardMode()) { ClearSingleGbaPending(); return; }
        if (IsChisFlash10Mode())
        {
            if (isBusy || isAnalyzingQueueImports) return;
            StageGbaWorkspaceClear(); ClearChisFlash10Image(); return;
        }
        if (IsGbcRawImageMode()) { ClearGbcImage(); return; }
        if (IsMbc5FixedSlotMode()) { ClearMbc5Slots(); return; }
        if (IsFcWorkspaceActive) { fcWorkspace!.ClearGames(); return; }
        if (isBusy)
        {
            return;
        }

        if (!workspaceRows.Any(row => row.PendingItem is not null))
        {
            return;
        }

        pendingImportItems.Clear();
        for (int i = workspaceRows.Count - 1; i >= 0; i--)
        {
            WorkspaceListRow row = workspaceRows[i];
            if (row.PendingItem is null)
            {
                continue;
            }

            if (row.CartEntry is not null)
            {
                row.PendingItem = null;
                row.IsLoadingPlaceholder = false;
                continue;
            }

            workspaceRows.RemoveAt(i);
        }
        RefreshWorkspaceGrid();
        AppendLog(T("log", "queue_clear_done", "Cleared the burn queue."));
    }

    private async Task BurnQueuedRomFilesAsync()
    {
        if (!EnsureSelectedProgrammerSupportsCurrentCartWrite(out string unsupportedReason))
        {
            AppendLog(unsupportedReason);
            return;
        }

        if (IsWorkspaceModificationLocked())
        {
            AppendLog(GetWorkspaceLockedMessage());
            return;
        }

        if (!HasWorkspaceChanges())
        {
            AppendLog(T("log", "workspace_no_changes", "The current workspace has no unapplied changes."));
            return;
        }

        await ImportRomFilesAsync(CreateWorkspaceSnapshot());
    }

    private async Task ImportRomFilesAsync(IReadOnlyList<WorkspaceListRow> workspaceSnapshot, bool conversionConfirmed = false)
    {
        if(HasUnreadyPlatformImports(workspaceSnapshot)){AppendLog(ClientText.T("client", "platform_mode_required", "The list contains games for another platform or an unavailable core. Select the matching mode before burning."));return;}
        if (isBusy)
        {
            return;
        }

        if (!EnsureSelectedProgrammerSupportsCurrentCartWrite(out string unsupportedReason))
        {
            AppendLog(unsupportedReason);
            return;
        }

        if (currentScanResult is null)
        {
            AppendLog(T("log", "scan_before_import", "Please scan the cart before importing ROMs."));
            return;
        }

        string? portName = GetSelectedPortName();
        if (string.IsNullOrWhiteSpace(portName))
        {
            AppendLog(T("log", "select_port_first", "Please select a serial port first."));
            return;
        }

        List<PendingRomImportItem> pendingRows = workspaceSnapshot
            .Where(row => row.IsPending)
            .Select(row => row.PendingItem!)
            .ToList();
        bool hasWorkspaceChanges = HasWorkspaceChanges(workspaceSnapshot);
        if (!hasWorkspaceChanges)
        {
            AppendLog(T("log", "workspace_no_changes", "The current workspace has no unapplied changes."));
            return;
        }

        bool metadataOnly = pendingRows.Count == 0;
        bool eraseGbcMenu = ShouldEraseGbcFreeMenu(workspaceSnapshot);
        bool burnGbcSingle = false;
        if (IsGbcFreeWorkspace() && !HasGbcFreeMenu() && !eraseGbcMenu)
        {
            if (workspaceSnapshot.Count <= 1)
            {
                if (pendingRows.Count == 0)
                    throw new InvalidOperationException(ShellText("已从工作区移除原游戏。无菜单的 GBC 自由合卡需加入替换 ROM 后才能烧录。",
                        "The game was removed from the workspace. Add a replacement ROM to burn this GBC cartridge without a menu."));
                burnGbcSingle = true;
            }
            else
            {
                SelectGbcFreeMenu();
                if (!HasGbcFreeMenu()) return;
            }
        }

        bool emptyGbcDirectory = IsGbcFreeWorkspace() && HasGbcFreeMenu() && workspaceSnapshot.Count == 0;
        bool updatesGbaMenu = HasGbaMenuSelectionChanges(currentScanResult);
        ProgrammerKind programmerKind = GetRequiredSelectedProgrammerKind();
        bool applyWaitcntPatch = workspaceSnapshot.Any(row => row.WaitcntPatchForBurn ?? row.PendingItem?.ApplyWaitcntPatch ?? false) && !IsGbcWorkspaceMode();
        if (!TryValidateWorkspaceCapacity(workspaceSnapshot, !conversionConfirmed && gbaIncludeCartGameInDraft, out string capacityErrorMessage))
        {
            AppendLog(Tf(
                "log",
                "workspace_capacity_exceeded_detail",
                "Current workspace exceeds cart capacity: {0}",
                capacityErrorMessage));

            MessageBox.Show(
                this,
                Tf(
                    "dialog",
                    "workspace_capacity_exceeded_message",
                    "The current workspace exceeds the cart capacity and cannot be burned.\n\nDetails: {0}",
                    capacityErrorMessage),
                T("dialog", "workspace_capacity_exceeded_title", "Workspace Exceeds Capacity"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        string modeText = currentScanResult.IsVfhram ? "VFHRAM (CHVF)" : currentScanResult.IsBeggarMaxGbcMode
            ? T("value", "mode_gbc_max", "GBC MAX/MBCX")
            : UsesWlManagementMode(currentScanResult, GetSelectedBurnProfileMode())
                ? T("value", "mode_magic", "Magic")
                : T("value", "mode_legacy", "Legacy");

        string message;
        string statusBusyText;
        string statusDoneText;
        string statusFailedText;
        if (currentScanResult.IsVfhram)
        {
            message = ShellText("将当前游戏列表写入 VFHRAM？本次只写映射分区中的新游戏和 A/B 目录，保留现有菜单、救援和存档。",
                "Write this VFHRAM game list? Only the mapped space for new games and the A/B directory are written. The menu, rescue image and saves are preserved.");
            statusBusyText = ShellText("正在写入 VFHRAM…", "Writing VFHRAM…");
            statusDoneText = ShellText("VFHRAM 写入完成", "VFHRAM programming complete");
            statusFailedText = ShellText("VFHRAM 写入失败", "VFHRAM programming failed");
        }
        else if (metadataOnly)
        {
            string mappingText = UsesWlManagementMode(currentScanResult, GetSelectedBurnProfileMode())
                ? T("value", "apply_workspace_mapping_suffix", " and WL mapping")
                : string.Empty;
            message = Tf(
                "dialog",
                updatesGbaMenu ? "apply_gba_menu_confirm_message" : "apply_workspace_confirm_message",
                updatesGbaMenu
                    ? "Apply the selected GBA menu to the cart in {0} mode?\n\nNo game ROM data will be written. This will rewrite the head-area menu program and menu metadata{1}."
                    : "Apply the current workspace changes to the cart in {0} mode?\n\nNo new ROM data will be written. This will only rewrite the menu metadata{1}.",
                modeText,
                mappingText);
            if (removedGbaGames.Count > 0)
                message = ShellText("应用当前工作区改动并更新合卡菜单目录？",
                    "Apply the workspace changes and update the multicart directory?");
            statusBusyText = T("status", "apply_workspace_busy", "Applying workspace changes...");
            statusDoneText = T("status", "apply_workspace_done", "Workspace changes applied");
            statusFailedText = T("status", "apply_workspace_failed", "Applying workspace changes failed");
        }
        else
        {
            string fileListText = string.Join("\n", pendingRows.Select(item => "- " + item.FileName));
            string waitcntPatchText = applyWaitcntPatch
                ? "\n\n" + T("dialog", "import_rom_confirm_waitcnt_patch", "Only selected pending GBA games will receive the WAITCNT patch.")
                : string.Empty;
            message = Tf(
                "dialog",
                "import_rom_confirm_message",
                "Import {0} ROM file(s) to the current cart in {1} mode?\n\nDropped files:\n{2}\n\nThis will erase and rewrite the target NOR area for each ROM, then update the menu metadata.{3}",
                pendingRows.Count,
                modeText,
                fileListText,
                waitcntPatchText);
            statusBusyText = T("status", "import_rom_busy", "Importing ROMs...");
            statusDoneText = T("status", "import_rom_done", "ROM import complete");
            statusFailedText = T("status", "import_rom_failed", "ROM import failed");
        }

        if (eraseGbcMenu)
        {
            message = ShellText("要擦除 MAX/MBCX 菜单和配置区吗？本次只擦除头部 1 MiB，游戏区和存档保留。",
                "Erase the MAX/MBCX menu and configuration? Only the first 1 MiB will be erased. Game ROMs and saves are preserved.");
            statusBusyText = T("status", "erase_config_busy", "Erasing head area...");
            statusDoneText = T("status", "erase_config_done", "Head area erased");
            statusFailedText = T("status", "erase_config_failed", "Erase head area failed");
        }
        else if (burnGbcSingle)
        {
            message = string.Format(
                ShellText("从地址 0 烧录单个游戏 {0}？确认后会擦除游戏占用的扇区和待清除的旧菜单区，存档保留。",
                    "Write the single game {0} at address 0? This erases its target sectors and any menu area marked for clearing. Saves are preserved."),
                pendingRows[0].FileName);
        }
        else if (emptyGbcDirectory)
        {
            message = ShellText("要写入 MAX/MBCX 空菜单目录吗？本次只更新菜单和配置区，旧游戏将从菜单中移除。",
                "Write an empty MAX/MBCX menu directory? This updates the menu and configuration. Old games will disappear from the menu.");
        }
        else if (IsGbcFreeWorkspace() &&
            workspaceSnapshot.Any(row => row.PendingItem is null && row.CartEntry is { RomOffsetBank: 0 }))
        {
            message = ShellText("要将当前工作区烧录为 MAX/MBCX 合卡吗？地址 0 的单卡游戏会先读出，再写到合卡游戏区，最后写入菜单和目录。",
                "Write this workspace as a MAX/MBCX multicart? The single game at address 0 will be read and moved to the game area before writing the menu and directory.");
        }
        else if (metadataOnly && IsGbcFreeWorkspace())
        {
            message = ShellText("要将当前 MAX/MBCX 菜单和游戏目录写入卡带吗？游戏 ROM 保留在原位置。",
                "Write the current MAX/MBCX menu and game directory to the cartridge? Game ROMs remain in their existing locations.");
        }

        if (HasPendingGbaWorkspaceClear())
        {
            message = GbaWorkspaceClearConfirmation();
            statusBusyText = GbaClearActionText();
            statusDoneText = GbaClearActionText() + ShellText("完成", " complete");
        }

        if (!eraseGbcMenu && !burnGbcSingle && currentScanResult.IsBeggarMaxGbcMode &&
            GetSelectedGbcMenuLanguageMode() == GbcMenuLanguageMode.English)
        {
            DialogResult updateMenuConfirm = MessageBox.Show(
                this,
                T(
                    "dialog",
                    "gbc_english_start_burn_update_menu_confirm_message",
                    "The GBC menu language is set to English. Start Burn will rewrite the MAX/MBCX menu as the English menu and rebuild the game index. Font rendering will not be used.\n\nDo you want to continue?"),
                T("dialog", "gbc_english_start_burn_update_menu_confirm_title", "Update English Menu"),
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning);

            if (updateMenuConfirm != DialogResult.OK)
            {
                return;
            }
        }

        if (!eraseGbcMenu && !burnGbcSingle && IsGbcFreeWorkspace()) message += MaxSaveMigrationNotice(workspaceSnapshot);
        if (SupportsGbaCardMode() && GetInstalledGbaMenuTitleDraft(currentScanResult) is { } menuTitleDraft)
            message += "\n\n" + ShellText($"同时将菜单 ROM 头改名为 {menuTitleDraft}，并擦写头部所在扇区。",
                $"The menu ROM header will also be renamed to {menuTitleDraft}, rewriting its flash sector.");
        if (!IsGbcWorkspaceMode()) message += GbaMappedHeadEraseNotice(currentScanResult);

        if (!conversionConfirmed && MessageBox.Show(
            this,
            message,
            metadataOnly
                ? T("dialog", "apply_workspace_confirm_title", "Apply Workspace Changes")
                : T("dialog", "import_rom_confirm_title", "Import ROMs"),
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Warning) != DialogResult.OK)
        {
            return;
        }

        CancellationTokenSource burnCancellation = new();
        activeBurnCancellation = burnCancellation;
        isBurnCancellationRequested = false;

        SetBusy(true, statusBusyText);
        if (eraseGbcMenu)
        {
            AppendLog(T("log", "erase_config_start_gbc", "Start erasing MBCX head 1 MiB: 0x000000-0x0FFFFF"));
        }
        else if (HasPendingGbaWorkspaceClear())
        {
            AppendLog(GbaWorkspaceClearConfirmation());
        }
        else if (metadataOnly)
        {
            AppendLog(removedGbaGames.Count == 0
                ? Tf("log", "apply_workspace_start", "Start applying current workspace changes in {0} mode. No ROM data will be rewritten.", modeText)
                : ShellText("开始清除已移除游戏的启动扇区并更新目录。", "Clearing removed games' boot sectors and updating the directory."));
        }
        else
        {
            AppendLog(Tf("log", "import_rom_start_batch", "Start importing {0} ROM file(s) in {1} mode.", pendingRows.Count, modeText));
            if (applyWaitcntPatch)
            {
                AppendLog(T("log", "waitcnt_patch_enabled", "Apply WAITCNT patches to selected pending games before burning."));
            }
        }

        try
        {
            WaterCartScanResult scanSnapshot = currentScanResult;
            BurnProfileMode burnProfileMode = GetSelectedBurnProfileMode();
            GbcMenuLanguageMode gbcMenuLanguageSnapshot = scanSnapshot.IsBeggarMaxGbcMode
                ? GetSelectedGbcMenuLanguageMode()
                : GbcMenuLanguageMode.Chinese;
            GbaMenuSelection gbaMenuSelectionSnapshot = GetSelectedGbaMenuSelection();
            string? gbcFontPathSnapshot = scanSnapshot.IsBeggarMaxGbcMode
                ? ResolveSelectedGbcFontPath()
                : null;
            string? gbcBackgroundPathSnapshot = scanSnapshot.IsBeggarMaxGbcMode
                ? ResolveSelectedGbcBackgroundPath()
                : null;
            // Use TCS + QueueUserWorkItem instead of Task.Run so that
            // OperationCanceledException thrown by ThrowIfCancellationRequested()
            // is caught inside the worker and communicated via TrySetCanceled.
            // This ensures the cancellation exception is raised on the main thread
            // rather than on the thread pool, avoiding unobserved-exception issues.
            TaskCompletionSource<WaterCartScanResult> tcs = new();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    WaterCartScanResult scanResult = ImportRomFilesOnDevice(
                        portName,
                        programmerKind,
                        scanSnapshot,
                        workspaceSnapshot,
                        burnProfileMode,
                        applyWaitcntPatch,
                        gbcFontPathSnapshot,
                        gbcBackgroundPathSnapshot,
                        gbcMenuLanguageSnapshot,
                        gbaMenuSelectionSnapshot,
                        burnCancellation.Token,
                        allowEmptyGbcDirectory: emptyGbcDirectory,
                        eraseGbcMenu: eraseGbcMenu,
                        singleGbcRom: burnGbcSingle ? pendingRows[0] : null);
                    tcs.TrySetResult(scanResult);
                }
                catch (OperationCanceledException)
                {
                    tcs.TrySetCanceled(burnCancellation.Token);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            WaterCartScanResult refreshed = await tcs.Task;
            pendingImportItems.Clear();
            workspaceRows.RemoveAll(row => row.IsPending);
            ApplyScanResult(refreshed);
            ClearActiveBurnCancellation(burnCancellation);
            SetBusy(false, statusDoneText);
        }
        catch (OperationCanceledException)
        {
            AbortMeasuredProgress();
            AppendLog(T("log", "burn_cancelled", "Burn cancelled. The queued workspace changes were kept; click Start Burn again when ready."));
            ClearActiveBurnCancellation(burnCancellation);
            SetBusy(false, T("status", "burn_cancelled", "Burn cancelled. Ready to burn."));
        }
        catch (Exception ex)
        {
            AbortMeasuredProgress();
            AppendLog(Tf(
                "log",
                metadataOnly ? "apply_workspace_failed" : "import_rom_failed",
                metadataOnly ? "Applying workspace changes failed: {0}" : "ROM import failed: {0}",
                ex.Message));
            ClearActiveBurnCancellation(burnCancellation);
            SetBusy(false, statusFailedText);
        }
        finally
        {
            ClearActiveBurnCancellation(burnCancellation);
            burnCancellation.Dispose();
        }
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
            SyncRetainedGbaLaunchMapping(initialScan.WlMapping, metadataPlan, headAreaRewritePlan);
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
        WorkspaceHeadAreaRewritePlan? head)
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
        bool originalBeggarWindow =
            burnProfileMode is (BurnProfileMode.BeggarNoBattery or BurnProfileMode.BeggarFram or BurnProfileMode.BeggarWithBattery) &&
            serialPorts.TryGetValue(protocol.PortName, out var entry) && entry.Module is Programmers.BeggarProgrammer;
        int selectedBucket = -1;
        try
        {
            for (int index = 0; index < segments.Count; index++)
                ProgramNorSegment(protocol, programmerKind, geometry, segments[index], index + 1, segments.Count,
                    ref selectedBucket, cancellationToken, originalBeggarWindow, directLegacyAddress);
        }
        catch (OperationCanceledException)
        {
            RestoreGbaBatchBank(protocol, selectedBucket, reportFailure: false);
            throw;
        }

        RestoreGbaBatchBank(protocol, selectedBucket);
    }

    private void ProgramNorSegment(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        NorGeometryInfo geometry,
        WaterNorWriteSegment segment,
        int segmentIndex,
        int segmentCount,
        ref int selectedBucket,
        CancellationToken cancellationToken,
        bool originalBeggarWindow = false,
        bool directLegacyAddress = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int sectorSize = geometry.SectorSizeBytes > 0
            ? geometry.SectorSizeBytes
            : WaterWlMappingCodec.SectorSize;

        if (segment.Data.Length == 0 || segment.Data.Length % sectorSize != 0)
        {
            throw new InvalidOperationException(
                Tf(
                    "error",
                    "import_segment_alignment_invalid",
                    "Import segment {0} is not aligned to the NOR sector size.",
                    segment.Label));
        }

        int sectorCount = segment.Data.Length / sectorSize;
        string eraseProgressLogKey = $"segment:{segmentIndex}:erase";
        string writeProgressLogKey = $"segment:{segmentIndex}:write";
        AppendLog(Tf(
            "log",
            segment.EraseOnly ? "erase_segment_begin" : "program_segment_begin",
            segment.EraseOnly
                ? "Erase segment {0}/{1}: {2} | 0x{3:X6}-0x{4:X6} | {5} sector(s)"
                : "Program segment {0}/{1}: {2} | 0x{3:X6}-0x{4:X6} | {5} sector(s)",
            segmentIndex,
            segmentCount,
            segment.Label,
            segment.StartAddress,
            segment.StartAddress + (uint)segment.Data.Length - 1,
            sectorCount));

        BeginMeasuredProgressPhase(sectorCount, true, BuildProgressDetailText(segment.Label, "progress_phase_erase", "Erase"));
        long erasePhaseStart = Stopwatch.GetTimestamp();
        if (segment.EraseOnly)
        {

            for (int sectorIndex = 0; sectorIndex < sectorCount; sectorIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sectorCount <= 4 || sectorIndex == 0 || sectorIndex == sectorCount - 1 || sectorIndex % 8 == 0)
                {
                    AppendProgressLog(eraseProgressLogKey, Tf(
                        "log",
                        "erase_segment_progress",
                        "  {0}: sector {1}/{2}",
                        segment.Label,
                        sectorIndex + 1,
                        sectorCount));
                }

                uint sectorAddress = segment.StartAddress + (uint)(sectorIndex * sectorSize);
                long eraseStart = StartLandscapeErase();
                bool erased = directLegacyAddress && programmerKind == ProgrammerKind.BeggarLegacy
                    ? TryEraseLegacyBeggarSector(protocol, sectorAddress, Timeout.Infinite)
                    : TryEraseRomSectorForProgrammer(protocol, programmerKind, sectorAddress, ref selectedBucket);
                if (!erased)
                {
                    throw new InvalidOperationException(
                        Tf(
                            "error",
                            "erase_segment_failed",
                            "Failed to erase {0} at offset 0x{1:X}.",
                            segment.Label,
                            sectorIndex * sectorSize) +
                        BuildProgrammerFailureDetail(
                            protocol,
                            sectorAddress,
                            sectorSize,
                            sectorIndex * sectorSize,
                            sectorSize));
                }

                FinishLandscapeErase(eraseStart, sectorSize);
                AdvanceMeasuredProgress(
                    sectorSize,
                    1,
                    BuildProgressDetailText(segment.Label, "progress_phase_erase", "Erase"));
                cancellationToken.ThrowIfCancellationRequested();
            }
            protocol.RomTiming.FinishErase(erasePhaseStart);
            return;
        }

        ushort bufferWriteBytes = GetEffectiveBufferWriteBytes(geometry);
        AppendLog(Tf(
            "log",
            "program_segment_erase_prepare",
            "Erase-before-write: {0} | {1} sector(s)",
            segment.Label,
            sectorCount));

        for (int sectorIndex = 0; sectorIndex < sectorCount; sectorIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sectorCount <= 4 || sectorIndex == 0 || sectorIndex == sectorCount - 1 || sectorIndex % 8 == 0)
            {
                AppendProgressLog(eraseProgressLogKey, Tf(
                    "log",
                    "erase_segment_progress",
                    "  erase {0}: sector {1}/{2}",
                    segment.Label,
                    sectorIndex + 1,
                    sectorCount));
            }

            uint sectorAddress = segment.StartAddress + (uint)(sectorIndex * sectorSize);
            long eraseStart = StartLandscapeErase();
            bool sectorErased = directLegacyAddress && programmerKind == ProgrammerKind.BeggarLegacy
                ? TryEraseLegacyBeggarSector(protocol, sectorAddress, Timeout.Infinite)
                : TryEraseRomSectorForProgrammer(protocol, programmerKind, sectorAddress, ref selectedBucket);
            if (!sectorErased)
            {
                throw new InvalidOperationException(
                    Tf(
                        "error",
                        "erase_segment_failed",
                        "Failed to erase {0} at offset 0x{1:X}.",
                        segment.Label,
                        sectorIndex * sectorSize) +
                    BuildProgrammerFailureDetail(
                        protocol,
                        sectorAddress,
                        sectorSize,
                        sectorIndex * sectorSize,
                        sectorSize));
            }

            FinishLandscapeErase(eraseStart, sectorSize);
            AdvanceMeasuredProgress(
                sectorSize,
                1,
                BuildProgressDetailText(segment.Label, "progress_phase_erase", "Erase"));
            cancellationToken.ThrowIfCancellationRequested();
        }

        protocol.RomTiming.FinishErase(erasePhaseStart);
        BeginMeasuredProgressPhase(sectorCount, false, BuildProgressDetailText(segment.Label, "progress_phase_write", "Write"));
        long writePhaseStart = Stopwatch.GetTimestamp();
        long programmedBytes = 0;
        for (int sectorIndex = 0; sectorIndex < sectorCount; sectorIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int sectorOffset = sectorIndex * sectorSize;
            uint sectorAddress = segment.StartAddress + (uint)sectorOffset;

            byte[] sectorData = segment.Data.AsSpan(sectorOffset, sectorSize).ToArray();
            if (!IsAllBytes(sectorData, 0xFF))
            {
                ProgramNorSectorChunks(protocol, programmerKind, sectorAddress, sectorData, bufferWriteBytes,
                    segment.Label, sectorOffset, emitLogs: false, cancellationToken, ref selectedBucket,
                    directLegacyAddress: directLegacyAddress, originalBeggarWindow: originalBeggarWindow);
                programmedBytes += sectorData.Length;

                cancellationToken.ThrowIfCancellationRequested();
            }
            if (sectorCount <= 4 || sectorIndex == 0 || sectorIndex == sectorCount - 1 || (sectorIndex + 1) % 8 == 0)
            {
                AppendProgressLog(writeProgressLogKey, Tf(
                    "log",
                    "program_segment_progress",
                    "  {0}: sector {1}/{2}",
                    segment.Label,
                    sectorIndex + 1,
                    sectorCount));
            }

            AdvanceMeasuredProgress(
                sectorSize,
                1,
                BuildProgressDetailText(segment.Label, "progress_phase_write", "Write"));
            cancellationToken.ThrowIfCancellationRequested();
        }
        protocol.RomTiming.FinishProgram(writePhaseStart, segment.Data.LongLength, programmedBytes);
    }

    private void DataGridViewRoms_MouseDown(object? sender, MouseEventArgs e)
    {
        workspaceDragSourceIndex = -1;
        if (IsChisFlash10Mode()) return;
        workspaceDragStartPoint = e.Location;

        DataGridView.HitTestInfo hit = dataGridViewRoms.HitTest(e.X, e.Y);
        if (e.Button != MouseButtons.Left || hit.RowIndex < 0)
        {
            return;
        }

        workspaceDragSourceIndex = WorkspaceIndexFromGrid(hit.RowIndex);
        dataGridViewRoms.ClearSelection();
        dataGridViewRoms.Rows[hit.RowIndex].Selected = true;
        if (hit.ColumnIndex >= 0)
        {
            dataGridViewRoms.CurrentCell = dataGridViewRoms.Rows[hit.RowIndex].Cells[hit.ColumnIndex];
        }
    }

    private void DataGridViewRoms_MouseMove(object? sender, MouseEventArgs e)
    {
        if (IsGbaSingleCardMode()) return;
        if (IsChisFlash10Mode()) return;
        if (IsMbc5FixedSlotMode()) return;
        if (isBusy ||
            isAnalyzingQueueImports ||
            IsWorkspaceModificationLocked() ||
            e.Button != MouseButtons.Left ||
            workspaceDragSourceIndex < 0 ||
            workspaceDragSourceIndex >= workspaceRows.Count)
        {
            return;
        }

        Size dragSize = SystemInformation.DragSize;
        Rectangle dragRectangle = new(
            workspaceDragStartPoint.X - dragSize.Width / 2,
            workspaceDragStartPoint.Y - dragSize.Height / 2,
            dragSize.Width,
            dragSize.Height);

        if (dragRectangle.Contains(e.Location))
        {
            return;
        }

        dataGridViewRoms.DoDragDrop(
            new DataObject(WorkspaceRowDragFormat, workspaceDragSourceIndex),
            DragDropEffects.Move);
    }

    private void DataGridViewRoms_DragEnter(object? sender, DragEventArgs e)
    {
        if (IsGbaSingleCardMode()) { UpdateGbaSingleDragEffect(e); return; }
        if (IsMbc5FixedSlotMode()) { e.Effect = !isBusy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None; return; }
        if (isBusy)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            string[]? files = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Effect = files is not null && files.Any(IsSupportedRomFile)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            return;
        }

        if (IsWorkspaceModificationLocked())
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        e.Effect = e.Data?.GetDataPresent(WorkspaceRowDragFormat) == true
            ? DragDropEffects.Move
            : DragDropEffects.None;
    }

    private void DataGridViewRoms_DragOver(object? sender, DragEventArgs e)
    {
        if (IsGbaSingleCardMode()) { UpdateGbaSingleDragEffect(e); return; }
        if (IsMbc5FixedSlotMode())
        {
            Point location = dataGridViewRoms.PointToClient(new Point(e.X, e.Y));
            int slot = dataGridViewRoms.HitTest(location.X, location.Y).RowIndex;
            e.Effect = !isBusy && slot >= 0 && slot < Mbc5VisibleSlotCount && ActiveMbc5Layout.GetSlot(slot).Enabled &&
                e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }
        if (isBusy)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
            return;
        }

        if (IsWorkspaceModificationLocked())
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        if (e.Data?.GetDataPresent(WorkspaceRowDragFormat) != true)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        e.Effect = DragDropEffects.Move;
        Point clientPoint = dataGridViewRoms.PointToClient(new Point(e.X, e.Y));
        int insertIndex = GetWorkspaceInsertIndex(clientPoint);
        int selectionIndex = GetSafeSelectionIndex(
            insertIndex == dataGridViewRoms.Rows.Count ? insertIndex - 1 : insertIndex,
            dataGridViewRoms.Rows.Count);
        if (selectionIndex >= 0 && selectionIndex < dataGridViewRoms.Rows.Count)
        {
            dataGridViewRoms.ClearSelection();
            dataGridViewRoms.Rows[selectionIndex].Selected = true;
        }
    }

    private async void DataGridViewRoms_DragDrop(object? sender, DragEventArgs e)
    {
        if (SupportsGbaCardMode() && e.Data?.GetData(DataFormats.FileDrop) is string[] gbaFiles)
        {
            Point location = dataGridViewRoms.PointToClient(new Point(e.X, e.Y));
            int index = dataGridViewRoms.HitTest(location.X, location.Y).RowIndex;
            if (IsGbaDisabledGameRow(index) || IsGbaSingleCardMode() && index < 0) { ShowGbaDisabledGameHint(); return; }
            if (index >= 0) { dataGridViewRoms.ClearSelection(); dataGridViewRoms.CurrentCell = dataGridViewRoms.Rows[index].Cells["Title"]; dataGridViewRoms.Rows[index].Selected = true; }
            await RunUiActionSafelyAsync(() => ImportGbaListFilesAsync(gbaFiles));
            return;
        }
        if (IsChisFlash10Mode())
        {
            if (!isBusy && e.Data?.GetData(DataFormats.FileDrop) is string[] singleFiles)
                await RunUiActionSafelyAsync(() => AddChisFlash10FilesAsync(singleFiles));
            return;
        }
        if (IsMbc5FixedSlotMode())
        {
            Point location = dataGridViewRoms.PointToClient(new Point(e.X, e.Y));
            int slot = dataGridViewRoms.HitTest(location.X, location.Y).RowIndex;
            if (slot >= 0 && slot < Mbc5VisibleSlotCount && e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
                await RunUiActionSafelyAsync(() => AddMbc5FilesAsync(paths, slot));
            return;
        }
        if (isBusy)
        {
            return;
        }

        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            if (IsWorkspaceModificationLocked())
            {
                AppendLog(GetWorkspaceLockedMessage());
                return;
            }

            string[]? droppedFiles = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (droppedFiles is not null)
            {
                await RunUiActionSafelyAsync(() => AddPendingRomFilesAsync(droppedFiles));
            }

            return;
        }

        if (e.Data?.GetDataPresent(WorkspaceRowDragFormat) != true)
        {
            return;
        }

        if (IsWorkspaceModificationLocked())
        {
            AppendLog(GetWorkspaceLockedMessage());
            return;
        }

        if (e.Data.GetData(WorkspaceRowDragFormat) is not int sourceIndex ||
            sourceIndex < 0 ||
            sourceIndex >= workspaceRows.Count)
        {
            return;
        }

        Point clientPoint = dataGridViewRoms.PointToClient(new Point(e.X, e.Y));
        int insertIndex = GetWorkspaceInsertIndex(clientPoint);
        MoveWorkspaceRow(sourceIndex, insertIndex);
    }

    private int GetWorkspaceInsertIndex(Point clientPoint)
    {
        if (dataGridViewRoms.Rows.Count == 0)
        {
            return 0;
        }

        DataGridView.HitTestInfo hit = dataGridViewRoms.HitTest(clientPoint.X, clientPoint.Y);
        if (hit.RowIndex >= 0)
        {
            Rectangle rowRect = dataGridViewRoms.GetRowDisplayRectangle(hit.RowIndex, false);
            return clientPoint.Y > rowRect.Top + rowRect.Height / 2
                ? Math.Clamp(hit.RowIndex + 1 - GridIndexFromWorkspace(0), 0, workspaceRows.Count)
                : Math.Clamp(hit.RowIndex - GridIndexFromWorkspace(0), 0, workspaceRows.Count);
        }

        Rectangle firstRowRect = dataGridViewRoms.GetRowDisplayRectangle(0, false);
        if (clientPoint.Y < firstRowRect.Top)
        {
            return 0;
        }

        return workspaceRows.Count;
    }

    private void MoveWorkspaceRow(int sourceIndex, int insertIndex)
    {
        if (isAnalyzingQueueImports ||
            IsWorkspaceModificationLocked() ||
            sourceIndex < 0 ||
            sourceIndex >= workspaceRows.Count)
        {
            return;
        }

        insertIndex = Math.Clamp(insertIndex, 0, workspaceRows.Count);
        WorkspaceListRow row = workspaceRows[sourceIndex];
        workspaceRows.RemoveAt(sourceIndex);

        if (insertIndex > sourceIndex)
        {
            insertIndex--;
        }

        insertIndex = Math.Clamp(insertIndex, 0, workspaceRows.Count);
        if (insertIndex == sourceIndex)
        {
            workspaceRows.Insert(sourceIndex, row);
            return;
        }

        workspaceRows.Insert(insertIndex, row);
        RefreshWorkspaceGrid(insertIndex);
    }

    private void DataGridViewRoms_CellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex == dataGridViewRoms.Columns["WaitcntPatch"]?.Index || e.RowIndex < 0) return;
        if (IsMbc5FixedSlotMode() && e.ColumnIndex == dataGridViewRoms.Columns["Title"]?.Index &&
            dataGridViewRoms.Rows[e.RowIndex].Tag is int slot && ActiveMbc5Layout.GetSlot(slot).Enabled &&
            ActiveMbc5Layout.GetContent(slot) is null)
        {
            _ = RunUiActionSafelyAsync(() => SelectMbc5SlotFilesAsync(slot));
            return;
        }
        if (!SupportsGbaCardMode())
        {
            return;
        }

        DataGridViewRow row = dataGridViewRoms.Rows[e.RowIndex];
        if (!ReferenceEquals(row.Tag, GbaAddGameRowTag))
        {
            return;
        }

        dataGridViewRoms.CurrentCell = row.Cells["Title"];
        _ = RunUiActionSafelyAsync(SelectGbaListSlotAsync);
    }

    private void DataGridViewRoms_CellContentClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex == dataGridViewRoms.Columns["WaitcntPatch"]?.Index)
        {
            ToggleRowWaitcntPatch(e.RowIndex); return;
        }
        if (e.RowIndex < 0 ||
            e.ColumnIndex != dataGridViewRoms.Columns["GbcDedicatedSave"]?.Index)
        {
            return;
        }

        ToggleWorkspaceGbcDedicatedSaveAllocation(e.RowIndex);
    }

    private void ToggleWorkspaceGbcDedicatedSaveAllocation(int rowIndex)
    {
        if (isBusy ||
            isAnalyzingQueueImports ||
            IsWorkspaceModificationLocked() ||
            rowIndex < 0 ||
            rowIndex >= workspaceRows.Count)
        {
            return;
        }

        WorkspaceListRow row = workspaceRows[rowIndex];
        if (!IsGbcDedicatedSaveAllocationSelectable(row))
        {
            return;
        }

        bool usesDedicatedSave = !ResolveWorkspaceRowUsesDedicatedSave(row);
        SetWorkspaceRowDedicatedSaveAllocationOverride(row, usesDedicatedSave);
        RefreshWorkspaceGrid(rowIndex);
        AppendLog(Tf(
            "log",
            "gbc_save_allocation_updated",
            "Save allocation updated: {0} -> {1}",
            GetWorkspaceRowDisplayTitle(row),
            usesDedicatedSave
                ? T("value", "gbc_save_dedicated", "Dedicated")
                : T("value", "gbc_save_shared", "Shared")));
    }

    private static bool IsSupportedRomFile(string path)
    {
        if(Directory.Exists(path))return true;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        string extension = Path.GetExtension(path);
        return extension.Equals(".zip",StringComparison.OrdinalIgnoreCase) || extension.Equals(".nes",StringComparison.OrdinalIgnoreCase) || GbaMultiMenuBuilder.Md.MdCartridgePolicy.IsDiagnosticExtension(extension) ||
               extension.Equals(".gba", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".agb", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".gb", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".gbc", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".bin", StringComparison.OrdinalIgnoreCase);
    }
}
