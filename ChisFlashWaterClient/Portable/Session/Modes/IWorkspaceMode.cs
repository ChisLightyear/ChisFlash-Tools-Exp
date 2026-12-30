using ChisFlash.Preview;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal enum WorkspaceModeKind
{
    FlashGbx,
    SuperChis,
    Mtp,
    Mix,
    Mbc5Fixed,
    GbcRtcSingle,
    GbcFree,
    Vfhram,
    Chdr,
    GbaSingle,
    GbaMulticart,
}

/// <summary>
/// 统一的工作区行为积木契约：每种卡带/会话体系各自封装行构建、导入、排序、编辑、容量规划、预检、烧录、存档传输与预览行为，
/// 消除会话层各入口顶部的 if / else 瀑布流。
/// </summary>
internal interface IWorkspaceMode
{
    WorkspaceModeKind Kind { get; }

    // ── 基础标识与能力属性 ────────────────────────────────────────────
    bool HasMenu { get; }
    bool HasContent { get; }
    int GameCount { get; }
    string MenuName { get; }
    string ImageExtension { get; }
    bool CanReorder { get; }
    bool CanEditGame { get; }
    bool CanImportRom { get; }
    bool CanExportImage { get; }
    bool CanChooseMenu { get; }
    bool SupportsConfigurationErase { get; }
    bool CanBatchMatchCovers { get; }

    // ── 状态查询、卡内加载与列表/容量构建 ─────────────────────────────
    bool HasPendingChanges();
    void LoadInstalled(WaterCartScanResult scan);
    IEnumerable<GameRow> BuildRows();
    WorkspaceCapacitySummary GetCapacitySummary();

    // ── 条目编辑、排序、重排与菜单选择 ───────────────────────────────
    GameOptions GetOptions(int index);
    void Edit(int index, string title, GameOptions? options);
    string GetSortTitle(int index);
    bool MoveTo(int fromIndex, int targetIndex);
    void ApplySortedIndices(int[] orderedOldIndices);
    bool CanDropToRow(GameRow? row, out string? rejectReason);
    bool CanDeleteMappingOnly(int index);
    void Remove(int index);
    void Clear();
    void ChooseMenu(int selection, string? file);

    // ── ROM 导入与离线镜像导出 ────────────────────────────────────────
    void ValidateImportBatch(int fileCount, int sourceCount);
    HashSet<string> GetExistingImportKeys();
    int ImportSources(
        IReadOnlyList<ArchiveRomSource> filteredSources,
        int? replace,
        IReadOnlyDictionary<string, string>? stableSourceKeys,
        List<string> addedNames,
        Action<string, Exception> recordFailure);
    string GetGameExtension(int index);
    void ExportImage(string path, CancellationToken token);
    byte[] BuildImage(WaterCartScanResult layout, CancellationToken token);

    // ── 烧录前预检、确认文案与烧录执行 ───────────────────────────────
    bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage);
    string DescribeWrite();
    string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame);
    BurnPreflightPlan PrepareBurnPreflight(bool? keepCurrentGbaGame);
    void Burn(CancellationToken token, bool? keepCurrentGbaGame);

    // ── ROM 读取与存档导入/导出/清除 ─────────────────────────────────
    byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size);
    IReadOnlyList<Form1.SaveExportLengthChoice> GetExportSaveLengthChoices(int index);
    byte[] ExportSave(int index, int? requestedBytes, CancellationToken token);
    void ImportSave(int index, string path, CancellationToken token);
    void ClearSave(int index);

    // ── 静态卡片预览与内置模拟器预览 ─────────────────────────────────
    byte[]? BuildPreviewPng(int selectedIndex);
    (IReadOnlyList<Form1.PreviewMenuChoice> Items, int SelectedIndex) BuildPreviewMenuChoices();
    bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame);
    PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token);
}
