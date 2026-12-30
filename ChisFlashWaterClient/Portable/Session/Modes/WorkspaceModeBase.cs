using ChisFlash.Preview;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    internal abstract class WorkspaceModeBase(Form1 session) : IWorkspaceMode
    {
        protected readonly Form1 s = session;

        public abstract WorkspaceModeKind Kind { get; }
        public virtual bool HasMenu => false;
        public abstract bool HasContent { get; }
        public abstract int GameCount { get; }
        public virtual string MenuName => string.Empty;
        public virtual string ImageExtension => s.IsGb ? "gbc" : "gba";
        public virtual bool CanReorder => false;
        public virtual bool CanEditGame => !s.IsOfficialCartridgeSession;
        public virtual bool CanImportRom => !s.IsOfficialCartridgeSession;
        public virtual bool CanExportImage => HasContent && !s.IsOfficialCartridgeSession;
        public virtual bool CanChooseMenu => false;
        public virtual bool SupportsConfigurationErase => false;
        public virtual bool CanBatchMatchCovers => false;

        public abstract bool HasPendingChanges();
        public abstract void LoadInstalled(WaterCartScanResult scan);
        public abstract IEnumerable<GameRow> BuildRows();
        public abstract WorkspaceCapacitySummary GetCapacitySummary();

        public virtual GameOptions GetOptions(int index) =>
            new(false, false, false, false, false, false, false, false, false);

        public abstract void Edit(int index, string title, GameOptions? options);
        public abstract string GetSortTitle(int index);
        public virtual bool MoveTo(int fromIndex, int targetIndex) => false;
        public virtual void ApplySortedIndices(int[] orderedOldIndices) { }

        public virtual bool CanDropToRow(GameRow? row, out string? rejectReason)
        {
            rejectReason = null;
            if (s.IsOfficialGba || s.IsOfficialGbc)
            {
                rejectReason = s.T("client", "strat_rom_readonly_generic",
                    "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only).");
                return false;
            }
            if (row is { Disabled: true })
            {
                rejectReason = DisabledRowDropRejectReason;
                return false;
            }
            return true;
        }

        protected virtual string DisabledRowDropRejectReason =>
            s.ShellText("请先添加合卡菜单，再拖入游戏 2。", "Add a multicart menu before dropping Game 2.");

        public virtual bool CanDeleteMappingOnly(int index) => false;
        public abstract void Remove(int index);
        public abstract void Clear();

        public virtual void ChooseMenu(int selection, string? file) =>
            throw new InvalidOperationException(s.ShellText("请先选择合卡卡型。", "Select a multicart profile."));

        public virtual void ValidateImportBatch(int fileCount, int sourceCount) { }
        public abstract HashSet<string> GetExistingImportKeys();

        public abstract int ImportSources(
            IReadOnlyList<ArchiveRomSource> filteredSources,
            int? replace,
            IReadOnlyDictionary<string, string>? stableSourceKeys,
            List<string> addedNames,
            Action<string, Exception> recordFailure);

        public virtual string GetGameExtension(int index) => ImageExtension;

        public virtual void ExportImage(string path, CancellationToken token)
        {
            byte[] bytes = BuildImage(s.PlanningScan(null), token);
            token.ThrowIfCancellationRequested();
            SaveFile(path, bytes);
        }

        public abstract byte[] BuildImage(WaterCartScanResult layout, CancellationToken token);

        public abstract bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage);

        public virtual string DescribeWrite() =>
            s.BuildBurnConfirmationMessage(s.WritableScan());

        public abstract string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame);

        public virtual BurnPreflightPlan PrepareBurnPreflight(bool? keepCurrentGbaGame) =>
            s.PrepareStandardHardwareBurnPreflight(this, keepCurrentGbaGame);

        public abstract void Burn(CancellationToken token, bool? keepCurrentGbaGame);

        public abstract byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size);

        public virtual IReadOnlyList<SaveExportLengthChoice> GetExportSaveLengthChoices(int index) => [];
        public abstract byte[] ExportSave(int index, int? requestedBytes, CancellationToken token);
        public abstract void ImportSave(int index, string path, CancellationToken token);
        public abstract void ClearSave(int index);

        public virtual byte[]? BuildPreviewPng(int selectedIndex) => null;
        public virtual (IReadOnlyList<PreviewMenuChoice> Items, int SelectedIndex) BuildPreviewMenuChoices() =>
            s.BuildGbaCatalogPreviewMenuChoices();
        public virtual bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame) => false;
        public abstract PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token);

        protected ArchiveRomSource[] FilterCompatibleSources(
            IReadOnlyList<ArchiveRomSource> sources,
            RomPlatform expectedPlatform,
            int? replace,
            Action<string, Exception> recordFailure)
        {
            var compatible = new List<ArchiveRomSource>(sources.Count);
            foreach (var source in sources)
            {
                if (source.Platform != expectedPlatform)
                {
                    var ex = new InvalidDataException(s.ShellText("ROM 平台与当前卡型不匹配。", "ROM platform does not match the current cartridge."));
                    if (replace is not null) throw ex;
                    recordFailure(Path.GetFileName(source.EntryIndex.HasValue ? source.EntryName : source.SourcePath), ex);
                    continue;
                }
                compatible.Add(source);
            }
            return compatible.ToArray();
        }
    }

    /// <summary>
    /// 基于 <c>workspaceRows</c> 列表的工作区共享基类。
    /// </summary>
    internal abstract class RowListWorkspaceModeBase(Form1 session) : WorkspaceModeBase(session)
    {
        public override bool HasContent => s.workspaceRows.Count > 0 || HasMenu;
        public override int GameCount => s.workspaceRows.Count;

        public override string GetSortTitle(int index) =>
            index >= 0 && index < s.workspaceRows.Count
                ? s.GetWorkspaceRowDisplayTitle(s.workspaceRows[index])
                : string.Empty;

        public override bool MoveTo(int fromIndex, int targetIndex)
        {
            if (!CanReorder) return false;
            int count = GameCount;
            if (fromIndex < 0 || fromIndex >= count) return false;
            int clamped = Math.Clamp(targetIndex, 0, count - 1);
            if (fromIndex == clamped) return false;
            var item = s.workspaceRows[fromIndex];
            s.workspaceRows.RemoveAt(fromIndex);
            s.workspaceRows.Insert(clamped, item);
            s.RecalculateChangedState();
            return true;
        }

        public override void ApplySortedIndices(int[] orderedOldIndices)
        {
            var sorted = orderedOldIndices.Select(i => s.workspaceRows[i]).ToArray();
            s.workspaceRows.Clear();
            s.workspaceRows.AddRange(sorted);
        }

        public override GameOptions GetOptions(int index) =>
            s.ComputeWorkspaceRowOptions(index);

        public override HashSet<string> GetExistingImportKeys() =>
            s.workspaceRows
                .Where(r => r.PendingItem is not null)
                .Select(r => NormalizeQueueImportKey(
                    string.IsNullOrWhiteSpace(r.PendingItem!.SourceImportKey)
                        ? r.PendingItem.FilePath
                        : r.PendingItem.SourceImportKey))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        public override int ImportSources(
            IReadOnlyList<ArchiveRomSource> filteredSources,
            int? replace,
            IReadOnlyDictionary<string, string>? stableSourceKeys,
            List<string> addedNames,
            Action<string, Exception> recordFailure)
        {
            var expected = s.IsGb ? RomPlatform.Gbc : RomPlatform.Gba;
            var compatible = FilterCompatibleSources(filteredSources, expected, replace, recordFailure);
            s.activeImportIsMultiFileBatch = compatible.Length > 1;
            return compatible.Length > 0
                ? s.ImportList(compatible, replace, stableSourceKeys, addedNames, recordFailure)
                : 0;
        }

        public override byte[] BuildImage(WaterCartScanResult layout, CancellationToken token) =>
            s.BuildStandardRowListImage(layout, token);

        public override byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size) =>
            s.ReadStandardWorkspaceRowGame(index, token, prepare, size);

        public override IReadOnlyList<SaveExportLengthChoice> GetExportSaveLengthChoices(int index) =>
            s.BuildStandardSaveExportLengthChoices(index);

        public override byte[] ExportSave(int index, int? requestedBytes, CancellationToken token) =>
            s.HasEmbeddedDCardSave(index)
                ? s.workspaceRows[index].PendingItem!.EmbeddedDCardSave!
                : s.ExportStandardDeviceSave(index, requestedBytes, token);

        public override void ImportSave(int index, string path, CancellationToken token) =>
            s.ImportStandardDeviceSave(index, path, token);

        public override void ClearSave(int index) =>
            s.ClearStandardMulticartDeviceSave(index);

        public override bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame)
        {
            if (preferSelectedGame && selectedIndex >= 0 && selectedIndex < s.workspaceRows.Count)
                return s.workspaceRows[selectedIndex].PendingItem is not null;
            if (HasMenu)
                return true;
            return s.workspaceRows.Count > 0 && s.workspaceRows[0].PendingItem is not null;
        }

        public override PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token) =>
            s.BuildStandardRowListPreviewImage(selectedIndex, preferSelectedGame, token);
    }
}
