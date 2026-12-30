using System.Runtime.CompilerServices;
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

internal sealed record RomImportBatchReport(
    int AddedCount,
    IReadOnlyList<string> SkippedDuplicates,
    IReadOnlyList<(string FileName, string Reason)> FailedFiles,
    IReadOnlyList<string> AddedNames);

internal sealed partial class Form1
{
    private readonly ConditionalWeakTable<object, string> importedObjectSourceKeys = new();
    private bool activeImportIsMultiFileBatch;
    private bool? activeBatchHeaderRepairDecision;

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

    private static string BuildSourceImportKey(ArchiveRomSource source, IReadOnlyDictionary<string, string>? stableSourceKeys = null)
    {
        string baseKey = source.SourcePath;
        if (stableSourceKeys is not null &&
            (stableSourceKeys.TryGetValue(source.SourcePath, out var mapped) ||
             (TryGetFullPath(source.SourcePath) is { } fullP && stableSourceKeys.TryGetValue(fullP, out mapped))))
        {
            baseKey = mapped;
        }
        else
        {
            try { baseKey = Path.GetFullPath(source.SourcePath); } catch { }
        }
        return source.EntryIndex is int idx
            ? $"{baseKey}#{idx}:{source.EntryName}"
            : baseKey;
    }

    private static string? TryGetFullPath(string path)
    {
        try { return Path.GetFullPath(path); } catch { return null; }
    }

    private static string NormalizeQueueImportKey(string rawKey)
    {
        if (rawKey.Contains("://", StringComparison.Ordinal))
            return rawKey;
        int hash = rawKey.IndexOf('#');
        if (hash >= 0)
        {
            string basePath = rawKey[..hash];
            try { basePath = Path.GetFullPath(basePath); } catch { }
            return basePath + rawKey[hash..];
        }
        try { return Path.GetFullPath(rawKey); } catch { return rawKey; }
    }

    internal void Import(IReadOnlyList<string> paths, int? replace = null) =>
        _ = ImportWithReport(paths, replace);

    internal RomImportBatchReport ImportWithReport(
        IReadOnlyList<string> paths,
        int? replace = null,
        IReadOnlyDictionary<string, string>? stableSourceKeys = null)
    {
        if (Profile == BurnProfileMode.GbcUnselected)
            throw new InvalidOperationException(ShellText("请选择 GB/GBC 卡型。", "Choose a GB/GBC profile."));

        var expanded = RomArchiveImportService.ExpandPaths(paths).ToArray();
        var sources = new List<ArchiveRomSource>();
        var skippedDuplicates = new List<string>();
        var failedFiles = new List<(string FileName, string Reason)>();
        var addedNames = new List<string>();
        Exception? firstFailure = null;

        void RecordFailure(string name, Exception ex)
        {
            firstFailure ??= ex;
            failedFiles.Add((name, ex.Message));
            AppendLog(Tf("log", "queue_add_file_failed",
                "Failed to analyze {0}: {1}", name, ex.Message));
        }

        if (replace is not null)
        {
            sources.AddRange(expanded.SelectMany(RomArchiveImportService.Preview));
            if (sources.Count == 0) throw new InvalidDataException(ShellText("没有可导入的游戏。", "No ROM found."));
            if (sources.Count != 1)
                throw new InvalidDataException(ShellText("替换时请选择一个游戏。", "Choose one game to replace the selection."));
        }
        else
        {
            foreach (string path in expanded)
            {
                try
                {
                    sources.AddRange(RomArchiveImportService.Preview(path));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    RecordFailure(Path.GetFileName(path), ex);
                }
            }
        }

        var filteredSources = sources;
        if (replace is null)
        {
            HashSet<string> existingKeys;
            if (IsMix)
            {
                existingKeys = mixGames
                    .Select(g => importedObjectSourceKeys.TryGetValue(g, out var k) ? k : null)
                    .Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => NormalizeQueueImportKey(k!))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            else if (IsFixed)
            {
                existingKeys = Enumerable.Range(1, ActiveMbc5Layout.NumberOfSlots - 1)
                    .Select(slot => ActiveMbc5Layout.GetContent(slot))
                    .Where(c => c is not null)
                    .Select(c => importedObjectSourceKeys.TryGetValue(c!, out var k) ? k : null)
                    .Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => NormalizeQueueImportKey(k!))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                existingKeys = workspaceRows
                    .Where(r => r.PendingItem is not null)
                    .Select(r => NormalizeQueueImportKey(
                        string.IsNullOrWhiteSpace(r.PendingItem!.SourceImportKey)
                            ? r.PendingItem.FilePath
                            : r.PendingItem.SourceImportKey))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            filteredSources = [];
            foreach (var source in sources)
            {
                string key = BuildSourceImportKey(source, stableSourceKeys);
                if (!existingKeys.Add(key))
                {
                    skippedDuplicates.Add(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath));
                    continue;
                }
                filteredSources.Add(source);
            }
        }

        int addedCount = 0;
        if (filteredSources.Count > 0)
        {
            activeImportIsMultiFileBatch = filteredSources.Count > 1;
            activeBatchHeaderRepairDecision = null;
            try
            {
                if (IsMix)
                {
                    if (replace is int index)
                    {
                        var games = filteredSources.SelectMany(ImportMix).ToArray();
                        if (games.Length != 1) throw new InvalidDataException("Select one game.");
                        string key = BuildSourceImportKey(filteredSources[0], stableSourceKeys);
                        importedObjectSourceKeys.AddOrUpdate(games[0], key);
                        mixGames[index] = games[0];
                        addedNames.Add(games[0].Name);
                        addedCount = 1;
                    }
                    else
                    {
                        foreach (var source in filteredSources)
                        {
                            try
                            {
                                var imported = ImportMix(source).ToArray();
                                string key = BuildSourceImportKey(source, stableSourceKeys);
                                foreach (var g in imported)
                                {
                                    importedObjectSourceKeys.AddOrUpdate(g, key);
                                    addedNames.Add(g.Name);
                                }
                                mixGames.AddRange(imported);
                                addedCount += imported.Length;
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex)
                            {
                                RecordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
                            }
                        }
                    }
                }
                else if (IsFixed)
                {
                    var compatible = new List<ArchiveRomSource>();
                    foreach (var source in filteredSources)
                    {
                        if (source.Platform != (IsGb ? RomPlatform.Gbc : RomPlatform.Gba))
                        {
                            var ex = new InvalidDataException(ShellText("ROM 平台与当前卡型不匹配。", "ROM platform does not match the current cartridge."));
                            if (replace is not null) throw ex;
                            RecordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
                            continue;
                        }
                        compatible.Add(source);
                    }
                    activeImportIsMultiFileBatch = compatible.Count > 1;
                    if (compatible.Count > 0)
                        addedCount = ImportFixed(compatible.ToArray(), replace, stableSourceKeys, addedNames, RecordFailure);
                }
                else
                {
                    var compatible = new List<ArchiveRomSource>();
                    foreach (var source in filteredSources)
                    {
                        if (source.Platform != (IsGb ? RomPlatform.Gbc : RomPlatform.Gba))
                        {
                            var ex = new InvalidDataException(ShellText("ROM 平台与当前卡型不匹配。", "ROM platform does not match the current cartridge."));
                            if (replace is not null) throw ex;
                            RecordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
                            continue;
                        }
                        compatible.Add(source);
                    }
                    activeImportIsMultiFileBatch = compatible.Count > 1;
                    if (compatible.Count > 0)
                        addedCount = ImportList(compatible.ToArray(), replace, stableSourceKeys, addedNames, RecordFailure);
                }
            }
            finally
            {
                activeImportIsMultiFileBatch = false;
                activeBatchHeaderRepairDecision = null;
            }
        }

        if (skippedDuplicates.Count > 0)
        {
            AppendLog(Tf("log", "queue_add_duplicate_skipped",
                "The following files are already in the burn queue and were skipped: {0}",
                string.Join(", ", skippedDuplicates)));
        }

        if (addedCount > 0)
        {
            changed = true;
            return new RomImportBatchReport(addedCount, skippedDuplicates, failedFiles, addedNames);
        }

        if (skippedDuplicates.Count > 0)
            return new RomImportBatchReport(0, skippedDuplicates, failedFiles, addedNames);

        if (firstFailure is not null)
            throw firstFailure;

        throw new InvalidDataException(ShellText("没有可导入的游戏。", "No ROM found."));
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

    private int ImportFixed(
        ArchiveRomSource[] sources,
        int? replace,
        IReadOnlyDictionary<string, string>? stableSourceKeys,
        List<string> addedNames,
        Action<string, Exception> recordFailure)
    {
        var layout = ActiveMbc5Layout.Snapshot();
        int added = 0;
        int userSkipped = 0;
        foreach (var source in sources)
        {
            int slot = replace + 1 ?? Enumerable.Range(1, layout.NumberOfSlots - 1)
                .FirstOrDefault(i => layout.GetSlot(i).Enabled && layout.GetContent(i) is null);
            if (slot == 0)
            {
                var ex = new InvalidOperationException(ShellText("没有空槽位。", "No empty slot."));
                if (replace is not null || (added == 0 && userSkipped == 0)) throw ex;
                recordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
                break;
            }
            try
            {
                string srcLabel = Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath);
                var content = ReadMbc5File(Materialize(source), false, layout.ImageCapacityBytes, IsMbc5MaxMode(), srcLabel);
                if (Mbc5GameOneRequiresSmallerRom(layout, slot, content.AddressableSizeBytes))
                    throw new InvalidDataException(ShellText(
                        "已有合卡菜单，游戏 1 最多可放 1 MiB。请更换为不超过 1 MiB 的 ROM。",
                        "A multicart menu is present. Please choose a ROM of 1 MiB or less for Game 1."));
                if (!layout.TrySet(slot, content, out var error)) throw new InvalidDataException(Mbc5ErrorMessage(error));
                importedObjectSourceKeys.AddOrUpdate(content, BuildSourceImportKey(source, stableSourceKeys));
                addedNames.Add(content.Title);
                added++;
            }
            catch (OperationCanceledException)
            {
                if (replace is not null) throw;
                userSkipped++;
                continue;
            }
            catch (Exception ex) when (replace is null)
            {
                recordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
            }
        }
        if (added > 0) ActiveMbc5Layout = layout;
        else if (userSkipped > 0) throw new OperationCanceledException();
        return added;
    }

    internal RomImportBatchReport ImportToFixedSlot(IEnumerable<string> paths, int targetSlot)
    {
        if (!IsFixed)
            throw new InvalidOperationException(ShellText("当前不是固定槽卡型。", "Current profile does not use fixed slots."));
        var layout = ActiveMbc5Layout.Snapshot();
        int CurrentMaxSlot() => (layout.HasMenu ? layout.NumberOfSlots : Math.Min(2, layout.NumberOfSlots)) - 1;
        int maxSlot = CurrentMaxSlot();
        if (targetSlot < 0 || targetSlot > maxSlot)
            throw new ArgumentOutOfRangeException(nameof(targetSlot));
        if (targetSlot == 0 && layout.GameOneExceedsMenuLimit)
            throw new InvalidOperationException(Mbc5SingleGameHint);
        if (targetSlot >= 1 && !layout.GetSlot(targetSlot).Enabled)
            throw new InvalidOperationException(Mbc5Text("merged_into_game3", "该槽位已并入游戏3，无法放入 ROM。", "This slot is merged into Game 3 and cannot accept ROMs."));

        string[] files = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        if (files.Length == 0)
            throw new InvalidDataException(ShellText("没有可导入的文件。", "No files to import."));

        var expanded = RomArchiveImportService.ExpandPaths(files).ToArray();
        if (expanded.Length == 0)
            throw new InvalidDataException(ShellText("没有可导入的文件。", "No files to import."));

        var skipped = new List<string>();
        var failed = new List<(string FileName, string Reason)>();
        var addedNames = new List<string>();
        int added = 0;
        int cursor = targetSlot;

        var pendingEntries = new List<(string DisplayName, string SourceKey, string FilePath, bool IsMenuFallback)>();
        foreach (string path in expanded)
        {
            string fileName = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                failed.Add((fileName, ShellText("找不到文件。", "File not found.")));
                AppendLog(Tf("log", "queue_add_file_failed", "Failed to add {0}: {1}", fileName, ShellText("找不到文件。", "File not found.")));
                continue;
            }
            bool isZip = string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);
            try
            {
                var preview = RomArchiveImportService.Preview(path).ToArray();
                foreach (var source in preview)
                {
                    string srcName = Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath);
                    if (source.Platform != RomPlatform.Gbc)
                    {
                        string msg = ShellText("ROM 平台与当前卡型不匹配。", "ROM platform does not match the current cartridge.");
                        failed.Add((srcName, msg));
                        AppendLog(Tf("log", "queue_add_file_failed", "Failed to add {0}: {1}", srcName, msg));
                        continue;
                    }
                    try
                    {
                        pendingEntries.Add((srcName, BuildSourceImportKey(source, null), Materialize(source), false));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        failed.Add((srcName, ex.Message));
                        AppendLog(Tf("log", "queue_add_file_failed", "Failed to add {0}: {1}", srcName, ex.Message));
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // 菜单槽 0 允许直接拖入非标准扩展名的裸菜单文件（非 ZIP）
                if (!isZip && targetSlot == 0 && pendingEntries.Count == 0)
                {
                    pendingEntries.Add((fileName, TryGetFullPath(path) ?? path, path, true));
                }
                else
                {
                    failed.Add((fileName, ex.Message));
                    AppendLog(Tf("log", "queue_add_file_failed", "Failed to add {0}: {1}", fileName, ex.Message));
                }
            }
        }

        activeImportIsMultiFileBatch = pendingEntries.Count > 1;
        activeBatchHeaderRepairDecision = null;
        try
        {
            foreach (var entry in pendingEntries)
            {
                string fileName = entry.DisplayName;
                string path = entry.FilePath;
                try
                {
                    if (cursor == 0)
                    {
                        if (layout.GetContent(0) is not null &&
                            !Confirm(ShellText("菜单槽已有内容，是否覆盖？", "The menu slot already has content. Replace it?")))
                        {
                            skipped.Add(fileName);
                            cursor = 1;
                            continue;
                        }
                        var menuContent = ReadMbc5File(path, true, layout.ImageCapacityBytes, IsMbc5MaxMode(), fileName);
                        if (!layout.TrySet(0, menuContent, out var menuErr))
                            throw new InvalidDataException(Mbc5ErrorMessage(menuErr));
                        importedObjectSourceKeys.AddOrUpdate(menuContent, entry.SourceKey);
                        addedNames.Add(menuContent.Title);
                        added++;
                        cursor = 1;
                        continue;
                    }

                    while (cursor <= CurrentMaxSlot() && !layout.GetSlot(cursor).Enabled)
                        cursor++;
                    if (cursor > CurrentMaxSlot())
                        throw new InvalidOperationException(ShellText("没有可用的后续槽位。", "No remaining enabled slot."));

                    var existing = layout.GetContent(cursor);
                    if (existing is not null &&
                        !Confirm(ShellText($"槽位 {cursor} 已有「{existing.Title}」，是否覆盖？",
                            $"Slot {cursor} already contains \"{existing.Title}\". Replace it?")))
                    {
                        skipped.Add(fileName);
                        cursor++;
                        continue;
                    }

                    var content = ReadMbc5File(path, false, layout.ImageCapacityBytes, IsMbc5MaxMode(), fileName);
                    if (Mbc5GameOneRequiresSmallerRom(layout, cursor, content.AddressableSizeBytes))
                        throw new InvalidDataException(ShellText(
                            "已有合卡菜单，游戏 1 最多可放 1 MiB。请更换为不超过 1 MiB 的 ROM。",
                            "A multicart menu is present. Please choose a ROM of 1 MiB or less for Game 1."));
                    if (!layout.TrySet(cursor, content, out var err))
                        throw new InvalidDataException(Mbc5ErrorMessage(err));
                    importedObjectSourceKeys.AddOrUpdate(content, entry.SourceKey);
                    addedNames.Add(content.Title);
                    added++;
                    cursor++;
                }
                catch (OperationCanceledException)
                {
                    if (pendingEntries.Count == 1) throw;
                    skipped.Add(fileName);
                }
                catch (Exception ex)
                {
                    failed.Add((fileName, ex.Message));
                    AppendLog(Tf("log", "queue_add_file_failed", "Failed to add {0}: {1}", fileName, ex.Message));
                }
            }
        }
        finally
        {
            activeImportIsMultiFileBatch = false;
            activeBatchHeaderRepairDecision = null;
        }

        if (added > 0)
        {
            ActiveMbc5Layout = layout;
            changed = true;
        }
        return new RomImportBatchReport(added, skipped, failed, addedNames);
    }

    private int ImportList(
        ArchiveRomSource[] sources,
        int? replace,
        IReadOnlyDictionary<string, string>? stableSourceKeys,
        List<string> addedNames,
        Action<string, Exception> recordFailure)
    {
        var pending = new List<PendingRomImportItem>();
        byte[]? rtcImage = null;
        int userSkipped = 0;
        foreach (var source in sources)
        {
            string displayFile = Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath);
            try
            {
                string path = Materialize(source);
                string importKey = BuildSourceImportKey(source, stableSourceKeys);
                if (!IsGb && !IsSingle && source.Length > WaterCartScanner.BucketSizeBytes &&
                    WaterMulticartRomAnalyzer.TryAnalyze(path) is { } analysis)
                {
                    // P1-10: 先在局部列表完整解析，成功后原子追加，避免中途异常留下脏子项。
                    var extracted = new List<PendingRomImportItem>(analysis.ExtractedRoms.Count);
                    foreach (var game in analysis.ExtractedRoms)
                        extracted.Add(CreatePendingRomImportItem(game.FilePath, importKey, game.DisplayTitle, true, false));
                    foreach (string message in analysis.Messages) AppendLog(message);
                    pending.AddRange(extracted);
                    continue;
                }
                if (!IsGb && source.Length is < 192 or > ChisFlash10Image.CapacityBytes)
                    throw new InvalidDataException(ShellText("GBA 游戏须在 192 字节到 32 MiB 之间。", "GBA ROM size must be 192 bytes to 32 MiB."));
                byte[] bytes = File.ReadAllBytes(path);
                if (IsGb)
                {
                    if (bytes.Length < 0x150)
                        throw new InvalidDataException(ShellText("文件过小，不包含 GB/GBC 游戏头区域（至少 336 字节）。",
                            "File is too small to contain a GB/GBC header (at least 336 bytes)."));
                    long? maxAddr = IsRtc ? GbcRtcRomValidator.MaximumGameBytes : null;
                    if (!PrepareGbRomForImport(displayFile, ref path, ref bytes, maxAddr, padMinimum32KiBWhenUnrepaired: IsRtc))
                    {
                        userSkipped++;
                        continue;
                    }
                    if (IsRtc)
                    {
                        AppendLog(RtcHeaderNotice(InspectRtcGame(bytes)));
                        rtcImage = bytes;
                    }
                }
                else if ((Profile != BurnProfileMode.ChisFlash10 || replace.HasValue) && !WaterCartScanner.HasValidGbaHeader(bytes))
                {
                    if (!PrepareGbaRomForImport(displayFile, ref path, ref bytes))
                    {
                        userSkipped++;
                        continue;
                    }
                }
                var item = CreatePendingRomImportItem(path, importKey, source.Title, false, IsGb);
                if (IsSingle) SetSramPatchDefaults(item, false);
                item.ApplyWaitcntPatch = !IsGb && GetDefaultWaitcntPatch(Profile);
                if (IsMtpSession)
                {
                    item.DisplayTitle = source.Title;
                    if (source.Title.Contains("[nopatch]", StringComparison.OrdinalIgnoreCase)) item.ApplyWaitcntPatch = false;
                }
                pending.Add(item);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (replace is null)
            {
                recordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
            }
        }
        if (pending.Count == 0)
        {
            if (userSkipped > 0) throw new OperationCanceledException();
            return 0;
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
        if (!IsSuperChisSession && !IsMtpSession && !HasMenu && !IsVfhramWorkspace() && workspaceRows.Count + pending.Count - (replace is null ? 0 : 1) > 1)
            throw new InvalidOperationException(CanHaveMenu
                ? ShellText("请先添加菜单，再加入多个游戏。", "Add a menu before adding multiple games.")
                : ShellText("单卡只容纳一个游戏。", "This profile accepts one game."));
        if (replace is int target)
        {
            var original = workspaceRows[target];
            var item = pending.Single();
            if (!IsGb && !IsMtpSession && !IsSuperChisSession)
            {
                int limit = original.PendingItem?.ReplacementCapacityBytes ?? 0;
                if (limit <= 0 && original.CartEntry is { } cart)
                    limit = cart.FoundInMenuConfig || cart.FoundInWlMapping ? GetCartEntryAllocatedSizeBytes(cart) : KnownGbaSourceLength(cart);
                if (limit <= 0 && original.PendingItem is { } old)
                    limit = IsSingle ? checked((int)(old.FileSizeBytes + (old.FileSizeBytes & 1))) : GetWorkspaceRowAllocatedSizeBytes(original);
                item.ReplacementCapacityBytes = limit > 0 ? limit : ChisFlash10Image.CapacityBytes;
            }
            EnsureReplacementRomFits(item, GetEstimatedPreparedRomLengthBytes(item, item.FileSizeBytes, Profile));
            // P1-07: 替换 GBC 共享存档行时显式继承原独占/共享状态，确保 UI 显示与规划分配完全一致。
            bool? inheritedDedicated = original.GbcDedicatedSaveAllocationOverride;
            if (IsGb && inheritedDedicated is null && original.CartEntry is { HasBattery: true, RamBankCount: > 0 } oldEntry)
                inheritedDedicated = !oldEntry.UsesSharedSave;
            if (inheritedDedicated.HasValue)
                item.GbcDedicatedSaveAllocationOverride = inheritedDedicated;
            workspaceRows[target] = new()
            {
                CartEntry = original.CartEntry,
                PendingItem = item,
                GbcDedicatedSaveAllocationOverride = inheritedDedicated,
            };
        }
        else workspaceRows.AddRange(pending.Select(item => new WorkspaceListRow { PendingItem = item }));
        foreach (var item in pending) addedNames.Add(item.FileName);
        if (IsRtc) gbcImageData = rtcImage;
        return pending.Count;
    }

    private DirectoryInfo? archiveDirectory;

    public void Dispose()
    {
        if (archiveDirectory is null) return;
        try { archiveDirectory.Delete(recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendLog(ex.Message); }
        archiveDirectory = null;
    }

    private string StageWorkingRomCopy(byte[] data, string extension)
    {
        archiveDirectory ??= Directory.CreateTempSubdirectory("chisflash-import-");
        string staged = Path.Combine(archiveDirectory.FullName, Guid.NewGuid().ToString("N") + extension);
        SaveFile(staged, data);
        return staged;
    }

    private static string FormatCompactRomBytes(long bytes) =>
        bytes < 1048576
            ? $"{bytes / 1024d:0.##} KiB"
            : $"{bytes / 1048576d:0.##} MiB";

    private bool? ResolveRomHeaderRepairDecision(string prompt)
    {
        if (activeBatchHeaderRepairDecision.HasValue)
            return activeBatchHeaderRepairDecision.Value;

        if (ConfirmRomHeaderRepairBatch is not null)
        {
            var choice = ConfirmRomHeaderRepairBatch(prompt, activeImportIsMultiFileBatch);
            switch (choice)
            {
                case RomHeaderRepairChoice.RepairOnce:
                    return true;
                case RomHeaderRepairChoice.KeepOnce:
                    return false;
                case RomHeaderRepairChoice.RepairAllInBatch:
                    activeBatchHeaderRepairDecision = true;
                    return true;
                case RomHeaderRepairChoice.KeepAllInBatch:
                    activeBatchHeaderRepairDecision = false;
                    return false;
                default:
                    return null;
            }
        }

        return ConfirmRomHeaderRepair is not null ? ConfirmRomHeaderRepair(prompt) : false;
    }

    internal bool PrepareGbRomForImport(
        string displayName,
        ref string path,
        ref byte[] bytes,
        long? maxAddressableBytes,
        bool padMinimum32KiBWhenUnrepaired)
    {
        var health = GameBoyRomHeaderService.InspectHealth(bytes);
        if (!health.HasAnyIssue) return true;

        var issues = new List<string>();
        if (!health.HasValidNintendoLogo)
            issues.Add(T("client", "rom_hdr_issue_gb_logo",
                "• Nintendo boot logo (0x104-0x133) is invalid or modified (real GB/GBC hardware will freeze on boot)"));
        if (!health.HasValidHeaderChecksum)
            issues.Add(Tf("client", "rom_hdr_issue_gb_checksum",
                "• Header checksum (0x14D) mismatch: current 0x{0:X2}, expected 0x{1:X2} (real GB/GBC hardware will freeze on boot)",
                health.ActualHeaderChecksum, health.ExpectedHeaderChecksum));
        if (!health.HasValidRomSizeCode)
            issues.Add(Tf("client", "rom_hdr_issue_gb_size_code",
                "• ROM size code (0x148 = 0x{0:X2}) is unrecognized",
                health.RomSizeCode));
        else if (health.ExceedsDeclaredSize)
            issues.Add(Tf("client", "rom_hdr_issue_gb_exceeds_decl",
                "• Actual file size ({0}) exceeds header declared capacity ({1}); upper ROM banks may be inaccessible",
                FormatCompactRomBytes(health.FileSizeBytes), FormatCompactRomBytes(health.DeclaredRomSizeBytes)));
        else if (health.IsSmallerThanDeclaredSize)
            issues.Add(Tf("client", "rom_hdr_issue_gb_smaller_decl",
                "• Actual file size ({0}) is smaller than header declared capacity ({1}) — may be an unpadded translation/hack or an incomplete download",
                FormatCompactRomBytes(health.FileSizeBytes), FormatCompactRomBytes(health.DeclaredRomSizeBytes)));
        if (health.IsSmallerThanMinimumRom)
            issues.Add(Tf("client", "rom_hdr_issue_gb_under_32k",
                "• File size ({0}) is under the 32 KiB minimum 2-bank Game Boy window",
                FormatCompactRomBytes(health.FileSizeBytes)));

        string issueBlock = string.Join("\n", issues);
        AppendLog(Tf("client", "log_rom_hdr_warn", "ROM header/size warning ({0}): {1}",
            displayName, string.Join(" ", issues)));

        string prompt = Tf("client", "rom_hdr_prompt_gb",
            "File: {0}\n\nDetected header or size warning(s) (the file may be an unpadded translation, modified, or corrupted):\n{1}\n\nRepair the GB/GBC header (restore Nintendo logo, normalize 0x148 size code, pad 0xFF if needed) and recalculate header & global checksums?\n(Repairs a temporary workspace copy; your original file will NOT be modified.)",
            displayName, issueBlock).Replace("\\n", "\n");

        bool? decision = ResolveRomHeaderRepairDecision(prompt);
        if (decision is null)
        {
            AppendLog(Tf("client", "log_rom_hdr_skipped", "Skipped importing ROM after header warning: {0}", displayName));
            return false;
        }
        if (decision == true)
        {
            byte[] repaired = GameBoyRomHeaderService.RepairHeaderAndChecksums(bytes, maxAddressableBytes);
            string ext = Path.GetExtension(path);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".gbc";
            path = StageWorkingRomCopy(repaired, ext);
            bytes = repaired;
            ushort globalSum = (ushort)((repaired[0x14E] << 8) | repaired[0x14F]);
            AppendLog(Tf("client", "log_rom_hdr_repaired_gb",
                "Repaired GB/GBC header & recalculated checksums on staged copy: {0} (size={1}, 0x148=0x{2:X2}, 0x14D=0x{3:X2}, global=0x{4:X4})",
                displayName, FormatCompactRomBytes(repaired.Length), repaired[0x148], repaired[0x14D], globalSum));
            return true;
        }

        if (padMinimum32KiBWhenUnrepaired && bytes.Length < 2 * GameBoyRomHeaderService.RomBankSize)
        {
            byte[] padded = new byte[2 * GameBoyRomHeaderService.RomBankSize];
            Array.Fill(padded, (byte)0xFF);
            bytes.CopyTo(padded, 0);
            string ext = Path.GetExtension(path);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".gbc";
            path = StageWorkingRomCopy(padded, ext);
            bytes = padded;
        }
        AppendLog(Tf("client", "log_rom_hdr_kept", "Imported ROM as-is without header repair: {0}", displayName));
        return true;
    }

    internal bool PrepareGbaRomForImport(
        string displayName,
        ref string path,
        ref byte[] bytes)
    {
        var (logoOk, fixedOk, sumOk, actualSum, expectedSum) = WaterCartScanner.InspectGbaHeader(bytes);
        if (logoOk && fixedOk && sumOk) return true;

        var issues = new List<string>();
        if (!logoOk)
            issues.Add(T("client", "rom_hdr_issue_gba_logo",
                "• Nintendo boot logo (0x04-0x9F) is invalid or missing (real GBA hardware will freeze on boot)"));
        if (!fixedOk)
            issues.Add(Tf("client", "rom_hdr_issue_gba_fixed96",
                "• Fixed header marker (0xB2) is 0x{0:X2} instead of 0x96",
                bytes[0xB2]));
        if (!sumOk)
            issues.Add(Tf("client", "rom_hdr_issue_gba_checksum",
                "• Header complement checksum (0xBD) mismatch: current 0x{0:X2}, expected 0x{1:X2}",
                actualSum, expectedSum));

        string issueBlock = string.Join("\n", issues);
        AppendLog(Tf("client", "log_rom_hdr_warn", "ROM header/size warning ({0}): {1}",
            displayName, string.Join(" ", issues)));

        string prompt = Tf("client", "rom_hdr_prompt_gba",
            "File: {0}\n\nDetected GBA header warning(s) (the file may be unfixed homebrew, modified, or corrupted):\n{1}\n\nRepair the GBA header (restore Nintendo logo & 0x96 marker) and recalculate 0xBD header checksum?\n(Repairs a temporary workspace copy; your original file will NOT be modified.)",
            displayName, issueBlock).Replace("\\n", "\n");

        bool? decision = ResolveRomHeaderRepairDecision(prompt);
        if (decision is null)
        {
            AppendLog(Tf("client", "log_rom_hdr_skipped", "Skipped importing ROM after header warning: {0}", displayName));
            return false;
        }
        if (decision == true)
        {
            byte[] repaired = WaterCartScanner.RepairGbaHeader(bytes);
            string ext = Path.GetExtension(path);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".gba";
            path = StageWorkingRomCopy(repaired, ext);
            bytes = repaired;
            AppendLog(Tf("client", "log_rom_hdr_repaired_gba",
                "Repaired GBA header & recalculated checksum on staged copy: {0} (0xB2=0x96, 0xBD=0x{1:X2})",
                displayName, repaired[0xBD]));
            return true;
        }

        AppendLog(Tf("client", "log_rom_hdr_kept", "Imported ROM as-is without header repair: {0}", displayName));
        return true;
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
        if (IsSuperChisSession)
            throw new NotSupportedException(ShellText(
                "SuperChis 采用 128 MiB 多块 NOR + SuperFW 结构，暂不支持导出单文件合卡镜像；请分别导出固件、游戏 ROM 或 FRAM 存档。",
                "SuperChis uses a 128 MiB multi-block NOR + SuperFW layout and does not support single-file multicart image export. Export firmware, game ROMs, or FRAM saves individually."));
        if (IsMix)
        {
            FcMbcxCodec.Export(path, LoadMix(mixGames.Where(g => g.Enabled).ToList(), token), token, MixProgress);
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
                    int? fallbackSize = !IsGb && NeedsReadSize(i) ? GetGbaPreservationLength() : null;
                    File.WriteAllBytes(path, ReadGame(i, token, size: fallbackSize));
                    // P0-02: 全量重建保留卡内游戏时，同步提取原 NOR / 活动芯片存档并写入同名 .sav，供 CompilationBuilder 回填。
                    if (!IsGb && IsBatteryPresentForSelectedMode(Profile) && HasActiveScanResult() &&
                        row.CartEntry is { } retainedEntry)
                    {
                        string savPath = Path.ChangeExtension(path, ".sav");
                        if (sourceScan.MenuConfig is { IsDetected: true, Status.BatteryPresent: true } &&
                            retainedEntry.SaveType is > 0)
                        {
                            var saveTarget = MenuSaveTarget(retainedEntry, sourceScan, sourceScan.MenuConfig,
                                importing: false, resolveActiveChip: true);
                            int maxBytes = GetSelectedSaveMaximumExportBytes(saveTarget, sourceScan);
                            int exportBytes = GetSelectedSaveAutomaticExportBytes(saveTarget, maxBytes);
                            byte[] saved = ExportSelectedSaveFromDevice(RequirePort(), GetRequiredSelectedProgrammerKind(),
                                saveTarget, exportBytes);
                            File.WriteAllBytes(savPath, saved);
                        }
                        else if (!sourceScan.MenuConfig.IsDetected &&
                                 GetRequiredSelectedProgrammerKind() == ProgrammerKind.BeggarLegacy)
                        {
                            using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = token };
                            OpenProgrammerProtocol(protocol, ProgrammerKind.BeggarLegacy);
                            byte[] sram = ReadBeggarChipSave(protocol, 0x20000);
                            File.WriteAllBytes(savPath, sram);
                        }
                    }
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
                if (games.Count == 0) return builder.BuildGbcFixedMapRegion(request, [], 0x100000,
                    menuHeaderTitle: ResolveEffectiveGbcMenuHeaderTitle(sourceScan));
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
            if (IsGb)
            {
                if (GetGbcFreeMenuTitleDraft(sourceScan) is { } gbcMenuTitle &&
                    GameBoyRomHeaderService.HasNintendoLogo(image.AsSpan(0, Math.Min(image.Length, 0x150))))
                    GameBoyRomHeaderService.WriteFixedSlotRomTitle(image, gbcMenuTitle);
                return image;
            }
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
