using System.Runtime.CompilerServices;
using System.Text.Json;
using ChisFlash.Preview;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>MIX v2（NES / MD / SNES 共用 GLB2 / LNC2 分配器）工作区行为积木。</summary>
    internal sealed class MixWorkspaceMode(Form1 session) : WorkspaceModeBase(session)
    {
        public override WorkspaceModeKind Kind => WorkspaceModeKind.Mix;
        public override bool HasContent => s.mixGames.Count > 0;
        public override int GameCount => s.mixGames.Count;
        public override string ImageExtension => "bin";
        public override bool CanReorder => true;

        public override bool HasPendingChanges()
        {
            if (s.gbaDraftMenu is not null || s.gbcFreeMenuDraft.HasValue || s.gbcFontPreviewChanged ||
                s.gbaMenuRemoved || s.gbcFreeMenuHidden || s.HasPendingGbaWorkspaceClear() ||
                s.removedGbaGames.Count > 0 || s.gbaDeletedMappingOnly || s.gbaSingleGameRemoved ||
                s.HasPendingMenuHeaderTitleDraft() || s.mtpCoverPaths.Count > 0)
            {
                return true;
            }
            return s.mixSnapshot is null
                ? s.mixGames.Count > 0
                : s.mixGames.Count != s.mixSnapshot.Games.Count ||
                  s.mixGames.Where((g, i) =>
                      g.Id != s.mixSnapshot.Games[i].Id ||
                      g.Enabled != s.mixSnapshot.Games[i].Enabled ||
                      g.OriginalOffset != s.mixSnapshot.Games[i].OriginalOffset ||
                      !string.Equals(g.Name, s.mixSnapshot.Games[i].Name, StringComparison.Ordinal) ||
                      g.Info != s.mixSnapshot.Games[i].Info).Any();
        }

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (s.mixSnapshot is not null)
                s.mixGames.InsertRange(0, s.mixSnapshot.Games.Select(game => game.Copy()));
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            string pending = s.ShellText("待写入", "Pending");
            string installed = s.ShellText("卡内", "On cart");
            _ = s.EvaluateMixWorkspaceSummary();
            for (int i = 0; i < s.mixGames.Count; i++)
            {
                var game = s.mixGames[i];
                bool onCard = game.OriginalOffset >= 0;
                bool valid = game.Info.CanPack;
                string rowState = !valid ? s.ShellText("无效", "Invalid")
                    : !game.Enabled ? s.ShellText("已停用", "Skipped")
                    : onCard ? installed : pending;
                bool hasHeaderData = game.IsNes && game.Data.Length >= 16;
                string headerText = hasHeaderData && !string.Equals(game.HeaderMapperDisplay, game.MapperDisplay, StringComparison.Ordinal)
                    ? $"{game.MapperDisplay} ({game.HeaderMapperDisplay})"
                    : game.MapperDisplay;
                string bankList = string.IsNullOrWhiteSpace(game.SaveBankList) || game.SaveBankList == "—"
                    ? ""
                    : $" · Bank {game.SaveBankList}";
                string saveDisplay = game.Ram + bankList;
                string allocation = game.Info.SaveBanks == 0 ? "—" : game.Info.Battery ? s.ShellText("独占", "Dedicated") : s.ShellText("共享", "Shared");
                string sourceText = game.IsNes ? s.LocalizeMixMetadata(game.Info.MetadataSource) : "";
                string warnTag = !valid ? (game.Info.Error ?? "") : !string.IsNullOrWhiteSpace(game.Info.Warning) ? s.LocalizeMixMetadata(game.Info.Warning) : "";
                var patchParts = new List<string>();
                if (allocation != "—") patchParts.Add(allocation);
                if (sourceText.Length > 0) patchParts.Add(sourceText);
                if (warnTag.Length > 0) patchParts.Add("⚠");
                string nesSummary = hasHeaderData
                    ? $"Mapper: {game.MapperDisplay} (Header: {game.HeaderMapperDisplay}) · PRG {game.Prg} · CHR {game.Chr}"
                    : $"Mapper: {game.MapperDisplay} ({s.ShellText("原始头未读取", "Header unread")}) · PRG {game.Prg} · CHR {game.Chr}";
                string detailTip = string.Join("\n", new[]
                {
                    $"{game.Platform} · {game.Name}",
                    game.IsNes ? nesSummary : $"ROM: {game.RomBytes / 1048576d:0.##} MiB",
                    $"RAM: {game.Ram} · SRAM Banks: {game.SaveBankList}",
                    sourceText.Length > 0 ? $"Source: {sourceText}" : "",
                    warnTag,
                }.Where(x => !string.IsNullOrWhiteSpace(x)));
                yield return new(i, rowState, game.Platform, game.Name, headerText,
                    game.RomBytes, saveDisplay, string.Join(" · ", patchParts),
                    onCard ? $"0x{game.OriginalOffset:X6}" : "—", onCard,
                    SizeTooltip: warnTag, ShowCheck: true, IsChecked: game.Enabled, DetailTooltip: detailTip);
            }
        }

        public override WorkspaceCapacitySummary GetCapacitySummary()
        {
            long raw = s.mixGames.Where(g => g.Enabled).Sum(g => (long)g.RomBytes);
            long pending = s.mixGames.Where(g => g.Enabled && g.OriginalOffset < 0).Sum(g => (long)g.RomBytes);
            long cap = s.currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes
                : FcMbcxCodec.CapacityBytes;
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false, PendingBytes: pending);
        }

        public override void Edit(int index, string title, GameOptions? options)
        {
            title = title.Trim();
            if (title.Length == 0) throw new InvalidDataException(s.ShellText("标题不能为空。", "Enter a title."));
            if ((uint)index >= (uint)s.mixGames.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            s.mixGames[index].Name = title;
            s.RecalculateChangedState();
        }

        public override string GetSortTitle(int index) =>
            index >= 0 && index < s.mixGames.Count ? s.mixGames[index].Name : string.Empty;

        public override bool MoveTo(int fromIndex, int targetIndex)
        {
            int count = GameCount;
            if (fromIndex < 0 || fromIndex >= count) return false;
            int clamped = Math.Clamp(targetIndex, 0, count - 1);
            if (fromIndex == clamped) return false;
            var item = s.mixGames[fromIndex];
            s.mixGames.RemoveAt(fromIndex);
            s.mixGames.Insert(clamped, item);
            s.RecalculateChangedState();
            return true;
        }

        public override void ApplySortedIndices(int[] orderedOldIndices)
        {
            var sorted = orderedOldIndices.Select(i => s.mixGames[i]).ToArray();
            s.mixGames.Clear();
            s.mixGames.AddRange(sorted);
        }

        public override void Remove(int index)
        {
            if ((uint)index >= (uint)s.mixGames.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            s.mixGames.RemoveAt(index);
            s.changed = true;
        }

        public override void Clear()
        {
            s.workspaceRows.Clear();
            s.mixGames.Clear();
            s.gbaDraftMenu = s.gbcImageData = null;
            s.gbcFreeMenuDraft = null;
            s.gbcFontPreviewChanged = false;
            s.ClearMenuHeaderTitleDrafts();
            s.gbaSingleCartSource = null;
            if (s.IsGb)
                s.gbcFreeMenuHidden = true;
            else
                s.gbaSingleGameRemoved = s.gbaMenuRemoved = true;
            s.changed = true;
        }

        public override HashSet<string> GetExistingImportKeys() =>
            s.mixGames
                .Select(g => s.importedObjectSourceKeys.TryGetValue(g, out var k) ? k : null)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => NormalizeQueueImportKey(k!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        public override int ImportSources(
            IReadOnlyList<ArchiveRomSource> filteredSources,
            int? replace,
            IReadOnlyDictionary<string, string>? stableSourceKeys,
            List<string> addedNames,
            Action<string, Exception> recordFailure)
        {
            if (replace is int index)
            {
                var games = filteredSources.SelectMany(s.ImportMix).ToArray();
                if (games.Length != 1) throw new InvalidDataException("Select one game.");
                string key = BuildSourceImportKey(filteredSources[0], stableSourceKeys);
                s.importedObjectSourceKeys.AddOrUpdate(games[0], key);
                s.mixGames[index] = games[0];
                addedNames.Add(games[0].Name);
                return 1;
            }

            int addedCount = 0;
            foreach (var source in filteredSources)
            {
                try
                {
                    var imported = s.ImportMix(source).ToArray();
                    string key = BuildSourceImportKey(source, stableSourceKeys);
                    foreach (var g in imported)
                    {
                        s.importedObjectSourceKeys.AddOrUpdate(g, key);
                        addedNames.Add(g.Name);
                    }
                    s.mixGames.AddRange(imported);
                    addedCount += imported.Length;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    recordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
                }
            }
            return addedCount;
        }

        public override string GetGameExtension(int index) =>
            s.mixGames[index].Platform.ToLowerInvariant() switch
            {
                "snes" => "sfc",
                "md" => "md",
                _ => "nes",
            };

        public override void ExportImage(string path, CancellationToken token)
        {
            if (!HasContent) throw new InvalidOperationException(s.ShellText("工作区为空。", "Empty workspace."));
            FcMbcxCodec.Export(path, s.LoadMix(s.mixGames.Where(g => g.Enabled).ToList(), token), token, s.MixProgress);
        }

        public override byte[] BuildImage(WaterCartScanResult layout, CancellationToken token) =>
            throw new NotSupportedException("MIX exports directly via FcMbcxCodec.Export.");

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            var scan = s.currentScanResult;
            if (scan is null) return true;

            var invalidChecked = s.mixGames.Where(g => g.Enabled && !g.Info.CanPack).ToArray();
            if (invalidChecked.Length > 0)
            {
                errorMessage = s.ShellText(
                    $"有 {invalidChecked.Length} 个已勾选游戏格式/配置无效，请取消勾选或移除后再烧录。",
                    $"{invalidChecked.Length} checked game(s) have invalid format or configuration. Uncheck or remove them before burning.");
                return false;
            }
            try
            {
                var effectiveScan = (scan.Geometry.IsCfiWindowBlank || scan.Geometry.DeviceSizeBytes <= 0 || scan.Geometry.SectorSizeBytes <= 0)
                    ? s.PlanningScan(scan)
                    : scan;
                int effectiveCapacity = effectiveScan.Geometry.DeviceSizeBytes;
                int mixCap = effectiveCapacity > 0 ? Math.Min(effectiveCapacity, FcMbcxCodec.CapacityBytes) : FcMbcxCodec.CapacityBytes;
                _ = FcMbcxCodec.Plan(s.mixGames, mixCap, preserveLocations: s.mixSnapshot?.IsFc == true);
                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame)
        {
            if (s.currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(s.ShellText("VFHRAM 保留系统区，不允许使用 MIX 模式写入。",
                    "VFHRAM reserves a system area and cannot be written using MIX mode."));
            string detail = headerPrefix;
            var mix = s.RequireMix();
            if (!mix.IsFc)
                detail += (mix.Warning ?? "") + s.ShellText("\n将重建 MIX v2 目录并覆盖原卡内容。", "\nConvert to MIX v2 and replace the current contents.");
            var newMix = s.mixGames.Where(g => g.Enabled && g.OriginalOffset < 0).ToArray();
            int uncheckedCount = s.mixGames.Count(g => !g.Enabled);
            if (newMix.Length > 0)
                detail += "\n" + s.ShellText($"待写入游戏（{newMix.Length} 个）：", $"Pending games ({newMix.Length}):") + "\n" +
                          string.Join("\n", newMix.Select(g => $"- [{g.Platform}] {g.Name} ({FormatMiBSize(g.RomBytes)})"));
            if (uncheckedCount > 0)
                detail += "\n" + s.ShellText($"未勾选游戏（{uncheckedCount} 个）不会写入卡带。",
                    $"{uncheckedCount} unchecked game(s) will not be written.");
            int checkedTotal = s.mixGames.Count(g => g.Enabled);
            return NormalizeDialogText(detail + s.ShellText($"\n将写入 {checkedTotal} 个已勾选游戏。继续将把变更写入卡带。",
                $"\n{checkedTotal} checked game(s) will be written. Apply changes to this cartridge?"));
        }

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame)
        {
            _ = s.WritableScan();
            _ = s.GetRequiredSelectedProgrammerKind();
            string name = s.RequirePort();
            token.ThrowIfCancellationRequested();
            if (s.currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(s.ShellText("VFHRAM 保留系统区，不允许使用 MIX 模式写入。",
                    "VFHRAM reserves a system area and cannot be written using MIX mode."));
            var expected = s.RequireMix();
            using var io = new FcIo(s, name, token);
            io.EnsureNorPresent();
            s.mixSnapshot = FcCardEngine.Write(io, expected, s.mixGames, !expected.IsFc, token, s.MixProgress);
            s.mixGames.Clear();
            s.mixGames.AddRange(s.mixSnapshot.Games.Select(game => game.Copy()));
            s.changed = false;
        }

        public override byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)index >= (uint)s.mixGames.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            return s.LoadMix([s.mixGames[index]], token).Single().Data;
        }

        public override byte[] ExportSave(int index, int? requestedBytes, CancellationToken token)
        {
            var expected = s.RequireMix();
            using var io = new FcIo(s, s.RequirePort(), token);
            return JsonSerializer.SerializeToUtf8Bytes(FcCardEngine.ExportSaves(io, expected, token, s.MixProgress));
        }

        public override void ImportSave(int index, string path, CancellationToken token)
        {
            string name = s.RequirePort();
            s.EnsureWritableSaveTargetPreconditions();
            byte[] source = File.ReadAllBytes(path);
            if (source.Length == 0) throw new InvalidDataException(s.ShellText("存档为空。", "Empty save file."));
            var expected = s.RequireMix();
            var saves = JsonSerializer.Deserialize<List<GameLibraryDirectory.SaveImage>>(source) ?? throw new InvalidDataException("MIX JSON");
            if (!s.Confirm($"{name} · {Path.GetFileName(path)}\n" + s.ShellText($"将覆盖 MIX 中匹配的 {saves.Count} 份存档。", $"Restore {saves.Count} matching MIX saves?")))
                throw new OperationCanceledException();
            using var io = new FcIo(s, name, token);
            io.EnsureNorPresent();
            FcCardEngine.ImportSaves(io, expected, saves, token, s.MixProgress);
        }

        public override void ClearSave(int index)
        {
            s.EnsureWritableGbaRom();
            s.EnsureWritableSaveTargetPreconditions();
            _ = s.RequirePort();
            throw new InvalidOperationException(s.ShellText("请选择卡内合卡游戏。", "Select an installed multicart game."));
        }

        public override PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            throw new NotSupportedException(s.ShellText("MIX 模式暂不支持模拟器预览。", "Emulator preview is not supported in MIX mode yet."));
        }
    }
}
