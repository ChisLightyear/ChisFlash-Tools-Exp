using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Md;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;
using GbaMultiMenuBuilder.Snes;
using BuilderSave = GbaMultiMenuBuilder.Models.DetectedSaveTypeKind;

namespace ChisFlashWaterClient;

internal sealed class StepProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

internal sealed partial class Form1
{
    private IProgress<FcProgress> MixProgress => new StepProgress<FcProgress>(p =>
    {
        if (!string.IsNullOrWhiteSpace(p.Message) &&
            !string.Equals(p.Message, lastMixLoggedMessage, StringComparison.Ordinal))
        {
            lastMixLoggedMessage = p.Message;
            AppendLog(p.Message);
        }
        Progress(new(p.Message, p.Percent, Metrics.TransferredBytes, Metrics.Elapsed, null, Metrics.OperationId));
    });

    internal void Import(IReadOnlyList<string> paths, int? replace = null)
    {
        if (Profile == BurnProfileMode.GbcUnselected)
            throw new InvalidOperationException(ShellText("请选择 GB/GBC 卡型。", "Choose a GB/GBC profile."));
        var sources = RomArchiveImportService.ExpandPaths(paths).SelectMany(RomArchiveImportService.Preview).ToArray();
        if (sources.Length == 0) throw new InvalidDataException(ShellText("没有可导入的游戏。", "No ROM found."));
        if (replace is not null && sources.Length != 1)
            throw new InvalidDataException(ShellText("替换时请选择一个游戏。", "Choose one game to replace the selection."));
        if (IsMix)
        {
            var games = sources.SelectMany(ImportMix).ToArray();
            if (replace is int index)
            {
                if (games.Length != 1) throw new InvalidDataException("Select one game.");
                mixGames[index] = games[0];
            }
            else mixGames.AddRange(games);
        }
        else
        {
            if (sources.Any(s => s.Platform != (IsGb ? RomPlatform.Gbc : RomPlatform.Gba)))
                throw new InvalidDataException(ShellText("ROM 平台与当前卡型不匹配。", "ROM platform does not match the current cartridge."));
            if (IsFixed) ImportFixed(sources, replace);
            else ImportList(sources, replace);
        }
        changed = true;
    }

    private IEnumerable<FcGame> ImportMix(ArchiveRomSource source)
    {
        if (source.Platform == RomPlatform.Snes)
            return [SnesRomImportService.CreateGame(SnesRomImportService.ReadRom(source), source.Title)];
        if (source.Platform == RomPlatform.Fc)
        {
            byte[] data = File.ReadAllBytes(Materialize(source));
            var info = NesRomHeaderService.Parse(data);
            if (!info.CanPack) throw new InvalidDataException(info.Error ?? "Invalid NES ROM");
            return [new FcGame { Name = source.Title, Data = data, Info = info }];
        }
        if (source.Platform == RomPlatform.Md && source.EntryIndex is null && source.Length is >= FcMbcxCodec.PrefixBytes and <= FcMbcxCodec.CapacityBytes)
        {
            using var file = File.OpenRead(source.SourcePath);
            var prefix = new byte[FcMbcxCodec.PrefixBytes];
            file.ReadExactly(prefix);
            if (FcMbcxCodec.IsFcPrefix(prefix))
                return FcMbcxCodec.Read(prefix, FcMbcxCodec.CapacityBytes, (offset, count) =>
                {
                    var data = new byte[count];
                    file.Position = offset;
                    file.ReadExactly(data);
                    return data;
                }, default).Select(g => new FcGame { Name = g.Name, Md = g.Md, Snes = g.Snes, Data = g.Data, Info = g.Info }).ToList();
        }
        if (source.MdRom is { } md)
            return [MdMbcxCodec.CreateGame(MdRomImportService.ReadRom(md), source.Title)];
        throw new InvalidDataException("MIX · NES / MD / SNES");
    }

    private void ImportFixed(ArchiveRomSource[] sources, int? replace)
    {
        var layout = ActiveMbc5Layout.Snapshot();
        foreach (var source in sources)
        {
            int slot = replace + 1 ?? Enumerable.Range(1, layout.NumberOfSlots - 1)
                .FirstOrDefault(i => layout.GetSlot(i).Enabled && layout.GetContent(i) is null);
            if (slot == 0) throw new InvalidOperationException(ShellText("没有空槽位。", "No empty slot."));
            var content = ReadMbc5File(Materialize(source), false, layout.ImageCapacityBytes, IsMbc5MaxMode());
            if (!layout.TrySet(slot, content, out var error)) throw new InvalidDataException(Mbc5ErrorMessage(error));
        }
        ActiveMbc5Layout = layout;
    }

    private void ImportList(ArchiveRomSource[] sources, int? replace)
    {
        var pending = new List<PendingRomImportItem>();
        byte[]? rtcImage = null;
        foreach (var source in sources)
        {
            string path = Materialize(source);
            if (!IsGb && !IsSingle && source.Length > ChisFlash10Image.CapacityBytes &&
                WaterMulticartRomAnalyzer.TryAnalyze(path) is { } analysis)
            {
                foreach (var game in analysis.ExtractedRoms)
                    pending.Add(CreatePendingRomImportItem(game.FilePath, path, game.DisplayTitle, true, false));
                continue;
            }
            if (!IsGb && source.Length is < 192 or > ChisFlash10Image.CapacityBytes)
                throw new InvalidDataException(ShellText("GBA 游戏须在 192 字节到 32 MiB 之间。", "GBA ROM size must be 192 bytes to 32 MiB."));
            byte[] bytes = File.ReadAllBytes(path);
            if (IsGb)
            {
                var header = GameBoyRomHeaderService.Read(path, bytes);
                if (!header.HasValidNintendoLogo || header.EffectiveRomSizeBytes > bytes.Length)
                    throw new InvalidDataException(ShellText("GB 游戏头无效或文件不完整。", "Invalid or truncated Game Boy ROM."));
                if (IsRtc)
                {
                    AppendLog(RtcHeaderNotice(InspectRtcGame(bytes)));
                    rtcImage = bytes;
                }
            }
            else if ((Profile != BurnProfileMode.ChisFlash10 || replace.HasValue) && !WaterCartScanner.HasValidGbaHeader(bytes))
                throw new InvalidDataException(ShellText("未找到有效的 GBA 游戏头。", "Invalid GBA ROM header."));
            var item = CreatePendingRomImportItem(path, source.SourcePath, source.Title, false, IsGb);
            if (IsSingle) SetSramPatchDefaults(item, false);
            item.ApplyWaitcntPatch = !IsGb && GetDefaultWaitcntPatch(Profile);
            if (IsMtpSession)
            {
                item.DisplayTitle = source.Title;
                if (source.Title.Contains("[nopatch]", StringComparison.OrdinalIgnoreCase)) item.ApplyWaitcntPatch = false;
            }
            pending.Add(item);
        }
        if (replace.HasValue && pending.Count != 1) throw new InvalidDataException("Select one game.");
        if (!IsGb && GbaCoverCatalog.FindCatalogDirectory() is not null) MatchPendingGbaCovers(pending);
        if (!IsGb)
        {
            foreach (var item in pending)
            {
                if (item.IsLoadingPlaceholder || item.ImportedPlatform != RomPlatform.Gba) continue;
                if (item.CoverCleared || !string.IsNullOrWhiteSpace(item.CoverPath)) continue;
                if (OnlineCoverCatalogService.TryGetCachedCoverPath(item.GbaGameCode) is { } cachedCover)
                    item.CoverPath = cachedCover;
            }
        }
        if (!IsMtpSession && !HasMenu && !IsVfhramWorkspace() && workspaceRows.Count + pending.Count - (replace is null ? 0 : 1) > 1)
            throw new InvalidOperationException(CanHaveMenu
                ? ShellText("请先添加菜单，再加入多个游戏。", "Add a menu before adding multiple games.")
                : ShellText("单卡只容纳一个游戏。", "This profile accepts one game."));
        if (replace is int target)
        {
            var original = workspaceRows[target];
            var item = pending.Single();
            if (!IsGb && !IsMtpSession)
            {
                int limit = original.PendingItem?.ReplacementCapacityBytes ?? 0;
                if (limit <= 0 && original.CartEntry is { } cart)
                    limit = cart.FoundInMenuConfig || cart.FoundInWlMapping ? GetCartEntryAllocatedSizeBytes(cart) : KnownGbaSourceLength(cart);
                if (limit <= 0 && original.PendingItem is { } old)
                    limit = IsSingle ? checked((int)(old.FileSizeBytes + (old.FileSizeBytes & 1))) : GetWorkspaceRowAllocatedSizeBytes(original);
                item.ReplacementCapacityBytes = limit > 0 ? limit : ChisFlash10Image.CapacityBytes;
            }
            EnsureReplacementRomFits(item, GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, Profile));
            workspaceRows[target] = new() { CartEntry = original.CartEntry, PendingItem = item,
                GbcDedicatedSaveAllocationOverride = original.GbcDedicatedSaveAllocationOverride };
        }
        else workspaceRows.AddRange(pending.Select(item => new WorkspaceListRow { PendingItem = item }));
        if (IsRtc) gbcImageData = rtcImage;
    }

    private DirectoryInfo? archiveDirectory;

    public void Dispose()
    {
        if (archiveDirectory is null) return;
        try { archiveDirectory.Delete(recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendLog(ex.Message); }
        archiveDirectory = null;
    }

    private string Materialize(ArchiveRomSource source)
    {
        if (source.EntryIndex is not int index) return source.SourcePath;
        if (source.Length is <= 0 or > 536870912) throw new InvalidDataException("Invalid ZIP member size.");
        using var archive = MdZipFile.OpenRead(source.SourcePath);
        if ((uint)index >= archive.Entries.Count || archive.Entries[index].FullName != source.EntryName ||
            archive.Entries[index].Length != source.Length)
            throw new InvalidDataException("ZIP changed. Import it again.");
        string extension = source.Platform switch { RomPlatform.Gba => ".gba", RomPlatform.Gbc => ".gbc", _ => ".nes" };
        // ZIP 成员只供本次会话使用，文件名与压缩包内部路径无关。
        archiveDirectory ??= Directory.CreateTempSubdirectory("chisflash-import-");
        string path = Path.Combine(archiveDirectory.FullName, Guid.NewGuid().ToString("N") + extension);
        using var input = archive.Entries[index].Open();
        var data = new byte[checked((int)source.Length)];
        input.ReadExactly(data);
        SaveFile(path, data);
        return path;
    }

    internal static void SaveFile(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal void ExportImage(string path, CancellationToken token)
    {
        if (!HasContent) throw new InvalidOperationException(ShellText("工作区为空。", "Empty workspace."));
        if (IsMix)
        {
            FcMbcxCodec.Export(path, LoadMix(mixGames, token), token, MixProgress);
            return;
        }
        byte[] bytes = BuildImage(PlanningScan(null), token);
        token.ThrowIfCancellationRequested();
        SaveFile(path, bytes);
    }

    private WaterCartScanResult PlanningScan(WaterCartScanResult? hardware)
    {
        int capacity = IsGb ? IsFixed ? ActiveMbc5Layout.ImageCapacityBytes : IsRtc ? SelectedGbcImageCapacity() : 32 << 20
            : IsSingle ? 32 << 20 : CapacityMiB << 20;
        var scan = hardware ?? new WaterCartScanResult();
        var measured = scan.Geometry;
        if (!measured.IsCfiWindowBlank && measured.DeviceSizeBytes > 0) capacity = measured.DeviceSizeBytes;
        int sector = !measured.IsCfiWindowBlank && measured.SectorSizeBytes > 0 ? measured.SectorSizeBytes : WaterWlMappingCodec.SectorSize;
        return scan.WithWriteGeometry(capacity, sector);
    }

    private byte[] BuildImage(WaterCartScanResult layout, CancellationToken token)
    {
        if (IsFixed) return ActiveMbc5Layout.BuildImage();
        if (IsRtc) return BuildGbcImage();
        if (IsVfhramWorkspace()) throw new InvalidOperationException(ShellText("VFHRAM 请使用按游戏导出。", "Export individual VFHRAM games."));
        if (!HasMenu)
        {
            if (workspaceRows.Count != 1) throw new InvalidOperationException(ShellText("请选择一个游戏。", "Select one game."));
            return ReadGame(0, token, prepare: true);
        }
        var dir = Directory.CreateTempSubdirectory("chisflash-image-");
        try
        {
            string output = Path.Combine(dir.FullName, "image.bin");
            var games = new List<BuildGameEntry>();
            var desiredSaveTypes = new List<byte?>();
            var preferredSaveIndexes = new List<byte?>();
            var sourceScan = currentScanResult ?? layout;
            for (int i = 0; i < workspaceRows.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = workspaceRows[i];
                var item = row.PendingItem;
                string title = GetWorkspaceRowDisplayTitle(row);
                string path;
                if (item is null)
                {
                    path = Path.Combine(dir.FullName, $"cart-{i}.{ImageExtension}");
                    File.WriteAllBytes(path, ReadGame(i, token));
                }
                else path = IsGb ? item.FilePath : PrepareGbaConversionWaitcnt(item, dir.FullName, i);
                if (IsGb)
                    games.Add(new(true, title, path, null, 0, false, false, false, false, false,
                        BuilderSave.None, ResolveWorkspaceRowUsesDedicatedSave(row), false, 1));
                else
                {
                    var detectedSave = item?.SaveTypeInfo ?? SaveTypeDetectorService.Detect(path);
                    games.Add(GbaConversionGame(path, title, detectedSave,
                        item?.WantsSram(Profile) == true, item?.WantsBatteryless(Profile) == true,
                        item?.BatterylessAlreadyPatched == true, item?.BatterylessCanExpand == true, item?.CoverPath));
                    desiredSaveTypes.Add(ResolveGbaConversionDesiredSaveType(detectedSave, item, row.CartEntry, sourceScan));
                    preferredSaveIndexes.Add(ResolveGbaConversionPreferredSaveIndex(item, row.CartEntry, sourceScan));
                }
            }
            BuildRequest request;
            var builder = new CompilationBuilder();
            if (IsGb)
            {
                var mode = Profile == BurnProfileMode.BeggarMaxLegacyFree ? FlashCartMode.GbcLegacyFree : FlashCartMode.GbcMaxMbcx512K;
                string menu = ResolveBeggarMaxBaseMenuPath(GetSelectedGbcMenuLanguageMode(), mode);
                request = new(menu, output, null, FontPath, ResolveBeggarMaxCartridge(layout),
                    GameBoyRomHeaderService.RomBankSize, mode, GbaMenuType.Classic, true, false, games, CompilationFamily.Gbc);
                if (games.Count == 0) return builder.BuildGbcFixedMapRegion(request, [], 0x100000);
            }
            else
            {
                var menu = LoadSelectedGbaMenuRom(UsesWlTargetPlanningMode(Profile), out _);
                if (games.Count == 0) return BuildEmptyMenu(layout, menu);
                string menuPath = Path.Combine(dir.FullName, "menu.gba");
                File.WriteAllBytes(menuPath, menu);
                var assignedGames = AssignGbaConversionSaveSlots(layout, Profile, menu.Length, games, desiredSaveTypes, preferredSaveIndexes);
                request = CreateGbaConversionRequest(layout, Profile, menuPath, output, assignedGames);
            }
            var result = builder.Build(request, new StepProgress<BuildProgressInfo>(p =>
                Progress(new(p.Message, p.Percent, Metrics.TransferredBytes, Metrics.Elapsed, null, Metrics.OperationId))), token, T);
            if (result.SkippedTitles.Count > 0)
                throw new InvalidDataException(ShellText("空间不足，未能放入全部游戏。", "Not all games fit on this cartridge."));
            byte[] image = File.ReadAllBytes(result.OutputPath);
            if (IsGb) return image;
            bool writeCovers = menuSelection != GbaMenuSelection.Legacy &&
                workspaceRows.Any(row => row.PendingItem?.CoverPath is not null || row.HasCoverEdit || row.CartEntry?.MenuItem?.CoverFlags == 1);
            bool applyNsLanguage = menuSelection != GbaMenuSelection.Legacy;
            if (writeCovers || applyNsLanguage || workspaceRows.Any(row => row.PendingItem?.ReplacementCapacityBytes > 0))
            {
                var config = WaterCartScanner.ScanOfflineRomImage(image).MenuConfig;
                var entries = config.Items;
                for (int i = 0; i < workspaceRows.Count; i++)
                    if (workspaceRows[i].PendingItem is { ReplacementCapacityBytes: > 0 } item)
                        EnsureReplacementRomFits(item, checked(entries[i].RomSizeBlocks * WaterRomImportPlanner.BlockSizeBytes));
                byte[]? updatedItemList = null;
                if (writeCovers)
                {
                    // 客户端菜单已预留 GCOV 区。复用增量编辑器原位打包，并同步目录与头部。
                    var metadata = new WorkspaceMetadataPlan { MenuConfig = config };
                    PrepareWorkspaceGbaCoverImage(currentScanResult ?? layout, workspaceRows, metadata,
                        new WorkspaceHeadAreaRewritePlan { HeadAreaImage = image }, image);
                    updatedItemList = metadata.ItemListSector;
                }
                if (applyNsLanguage && config.IsDetected)
                {
                    var menuStatus = config.Status;
                    if (sourceScan.MenuConfig.IsDetected &&
                        sourceScan.MenuConfig.Status.SettingsMagic == WaterMenuConfigCodec.MenuSettingsMagic)
                    {
                        menuStatus.SettingsMagic = sourceScan.MenuConfig.Status.SettingsMagic;
                        menuStatus.SettingsFlags = sourceScan.MenuConfig.Status.SettingsFlags;
                    }
                    else
                    {
                        bool english = !Services.LocalizedText.CurrentLanguage.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                        WaterMenuConfigCodec.ApplyDefaultMenuLanguageIfUnset(menuStatus, english);
                    }
                    image[menuStatus.StatusAddress + 11] = menuStatus.SettingsMagic;
                    image[menuStatus.StatusAddress + 12] = menuStatus.SettingsFlags;
                }
                if (writeCovers || (applyNsLanguage && config.IsDetected))
                {
                    byte[] itemListBytes = (updatedItemList ?? image.AsSpan(config.Status.ItemListAddress, config.Status.SectorSize).ToArray())
                        .AsSpan(0, entries.Count * WaterMenuConfigCodec.EntrySize).ToArray();
                    string code = CompilationBuilder.ComputeRomCode(image.AsSpan(config.Status.StatusAddress, 16).ToArray(), itemListBytes);
                    CompilationBuilder.WriteHeaderMetadata(image, code);
                }
            }
            return GbaCardWritePlan.CompleteMapping(image, UsesWaterLinkTargetMode(Profile), layout.Geometry.DeviceSizeBytes,
                Profile == BurnProfileMode.WaterLinkMultiNor || WaterWlMappingCodec.IsChimeraConfiguration(layout));
        }
        finally { dir.Delete(recursive: true); }
    }

    private byte[] BuildEmptyMenu(WaterCartScanResult layout, byte[] menu)
    {
        bool applyNsLanguage = menuSelection != GbaMenuSelection.Legacy;
        bool english = !Services.LocalizedText.CurrentLanguage.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        void ApplyStatusSettings(MenuFlashStatusInfo status)
        {
            if (!applyNsLanguage) return;
            if (currentScanResult?.MenuConfig.IsDetected == true &&
                currentScanResult.MenuConfig.Status.SettingsMagic == WaterMenuConfigCodec.MenuSettingsMagic)
            {
                status.SettingsMagic = currentScanResult.MenuConfig.Status.SettingsMagic;
                status.SettingsFlags = currentScanResult.MenuConfig.Status.SettingsFlags;
            }
            else
            {
                WaterMenuConfigCodec.ApplyDefaultMenuLanguageIfUnset(status, english);
            }
        }
        if (UsesChm1Mode(Profile))
        {
            byte[] blank = new byte[GbaCardWritePlan.HeadBytes];
            Array.Fill(blank, (byte)0xff);
            byte[] head = Chm1MenuBuilder.BuildHead(blank, menu, layout, true, IsBatteryPresentForSelectedMode(Profile), true);
            if (applyNsLanguage)
            {
                var status = new MenuFlashStatusInfo { StatusAddress = Chm1Layout.StatusOffset };
                ApplyStatusSettings(status);
                head[status.StatusAddress + 11] = status.SettingsMagic;
                head[status.StatusAddress + 12] = status.SettingsFlags;
            }
            return head;
        }
        if (!UsesWaterLinkTargetMode(Profile))
        {
            var plan = WaterLegacyMenuRepairBuilder.BuildInstallPlan(menu, GbaWorkspaceClearPlan.BuildClearedScanResult(layout),
                IsBatteryPresentForSelectedMode(Profile));
            if (applyNsLanguage)
            {
                ApplyStatusSettings(plan.InstalledMenuConfig.Status);
                plan.HeadAreaImage[plan.InstalledMenuConfig.Status.StatusAddress + 11] = plan.InstalledMenuConfig.Status.SettingsMagic;
                plan.HeadAreaImage[plan.InstalledMenuConfig.Status.StatusAddress + 12] = plan.InstalledMenuConfig.Status.SettingsFlags;
            }
            return plan.HeadAreaImage;
        }
        var config = BuildEmptyWaterLinkMenuConfig();
        ApplyStatusSettings(config.Status);
        var items = WaterMenuConfigCodec.BuildItemListSector([], config.Status.ItemListAddress, config.Status.SectorSize);
        var mapping = WaterMagicUpgradeBuilder.BuildMappingSector(Array.Empty<WlRomMapRecordInfo>(), WaterWlMappingCodec.GetBucketCount(layout.Geometry.DeviceSizeBytes),
            Profile == BurnProfileMode.WaterLinkMultiNor || WaterWlMappingCodec.IsChimeraConfiguration(layout));
        return WaterMagicUpgradeBuilder.BuildHeadAreaImage(menu, config, items, WaterMenuConfigCodec.BuildStatusSector(config.Status), mapping);
    }
}
