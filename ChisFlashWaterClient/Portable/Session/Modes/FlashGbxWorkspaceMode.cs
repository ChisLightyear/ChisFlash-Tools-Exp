using ChisFlash.Preview;
using GbaMultiMenuBuilder.Md;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>FlashGBX 自定义配置库会话积木（支持 AGB / DMG 任意自定义 Flash 脚本配置）。</summary>
    internal sealed class FlashGbxWorkspaceMode(Form1 session) : WorkspaceModeBase(session)
    {
        public override bool CanEditGame => false;
        public override bool CanExportImage => s.flashGbxDraftRom is not null;
        public override WorkspaceModeKind Kind => WorkspaceModeKind.FlashGbx;
        public override bool HasContent => s.flashGbxDraftRom is not null || s.currentScanResult is not null;
        public override int GameCount => s.flashGbxDraftRom is not null || s.currentScanResult?.Games.Count > 0 ? 1 : 0;
        public override string ImageExtension => s.activeFlashGbxConfig!.IsDmg ? "gbc" : "gba";

        public override bool HasPendingChanges() => s.flashGbxDraftRom is not null;

        public override void LoadInstalled(WaterCartScanResult scan)
        {
        }

        public override IEnumerable<GameRow> BuildRows() => s.BuildFlashGbxRows();

        public override WorkspaceCapacitySummary GetCapacitySummary() => s.BuildFlashGbxCapacitySummary();

        public override void Edit(int index, string title, GameOptions? options) =>
            throw new InvalidOperationException(s.ShellText("FlashGBX 模式不支持直接编辑列表标题。", "Editing titles is not supported in FlashGBX mode."));

        public override string GetSortTitle(int index) =>
            index == 0 ? s.flashGbxDraftRomTitle : string.Empty;

        public override void Remove(int index)
        {
            if (s.flashGbxDraftRom is null || index != 0)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            s.ClearFlashGbxDraft();
        }

        public override void Clear() => s.ClearFlashGbxDraft();

        public override void ValidateImportBatch(int fileCount, int sourceCount)
        {
            if (fileCount > 1 || sourceCount > 1)
                throw new InvalidOperationException(s.ShellText("FlashGBX 单卡模式仅容纳一个 ROM 文件。", "FlashGBX mode accepts one ROM file."));
        }

        public override HashSet<string> GetExistingImportKeys()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(s.flashGbxDraftRomPath))
                set.Add(NormalizeQueueImportKey(s.flashGbxDraftRomPath));
            return set;
        }

        public override int ImportSources(
            IReadOnlyList<ArchiveRomSource> filteredSources,
            int? replace,
            IReadOnlyDictionary<string, string>? stableSourceKeys,
            List<string> addedNames,
            Action<string, Exception> recordFailure)
        {
            var src = filteredSources.Single();
            var expected = s.activeFlashGbxConfig!.IsDmg ? RomPlatform.Gbc : RomPlatform.Gba;
            // 通用导入器把无标识 BIN 送到 MD 检查。仅未识别出平台的裸 BIN 沿用用户选择的配置。
            if (src.Platform == RomPlatform.Md && src.MdRom is { Encoding: MdRomEncoding.Unknown, Assessment.Kind: MdCartridgeKind.Invalid } &&
                Path.GetExtension(src.EntryName).Equals(".bin", StringComparison.OrdinalIgnoreCase))
                src = src with { Platform = expected, MdRom = null };
            if (src.Platform != expected)
            {
                var ex = new InvalidDataException(s.ShellText("ROM 平台与当前 FlashGBX 配置不匹配。", "ROM platform does not match the active FlashGBX config."));
                if (replace is not null) throw ex;
                recordFailure(Path.GetFileName(src.EntryIndex.HasValue ? src.EntryName : src.SourcePath), ex);
                return 0;
            }
            string materialized = s.Materialize(src);
            string name = Path.GetFileName(src.EntryIndex.HasValue ? src.EntryName : src.SourcePath);
            s.StageFlashGbxRom(materialized, BuildSourceImportKey(src, stableSourceKeys), name);
            addedNames.Add(name);
            return 1;
        }

        public override byte[] BuildImage(WaterCartScanResult layout, CancellationToken token) =>
            s.flashGbxDraftRom is { } rom
                ? rom.ToArray()
                : throw new InvalidOperationException(s.ShellText("请先选择要导出的本地 ROM。", "Stage a local ROM first."));

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (s.activeFlashGbxConfig is not { } cfg || s.flashGbxDraftRom is not { } rom)
            {
                errorMessage = s.T("log", "workspace_no_changes", "No pending changes.");
                return false;
            }
            int maxCap = s.GetEffectiveFlashGbxCapacityBytes(cfg);
            if (maxCap > 0 && rom.Length > maxCap)
            {
                errorMessage = s.Tf("client", "fgbx_err_rom_too_large",
                    "ROM size ({0:0.##} MiB) exceeds cartridge capacity ({1:0.##} MiB).",
                    rom.Length / 1048576d, maxCap / 1048576d);
                return false;
            }
            return true;
        }

        public override string DescribeWrite() => s.DescribeFlashGbxWrite();

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame) =>
            s.DescribeFlashGbxWrite();

        public override BurnPreflightPlan PrepareBurnPreflight(bool? keepCurrentGbaGame)
        {
            if (s.flashGbxDraftRom is null)
                throw new InvalidOperationException(s.T("log", "workspace_no_changes", "No pending changes."));
            if (!TryValidateCapacityForBurn(true, out string err))
            {
                return new BurnPreflightPlan(
                    false,
                    s.T("dialog", "workspace_capacity_exceeded_title", "Workspace Exceeds Capacity"),
                    NormalizeDialogText(err),
                    "", "", false, "", "", null);
            }
            return new BurnPreflightPlan(
                true, "", "",
                s.T("dialog", "import_rom_confirm_title", "Import ROMs"),
                DescribeWrite(),
                false, "", "", null);
        }

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame) =>
            s.BurnFlashGbx(token);

        public override byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size) =>
            s.flashGbxDraftRom is not null && !prepare ? s.flashGbxDraftRom : s.ExportFlashGbxRom(size, token);

        public override IReadOnlyList<SaveExportLengthChoice> GetExportSaveLengthChoices(int index) =>
            s.GetFlashGbxExportSaveLengthChoices();

        public override byte[] ExportSave(int index, int? requestedBytes, CancellationToken token) =>
            s.ExportFlashGbxSave(requestedBytes, token);

        public override void ImportSave(int index, string path, CancellationToken token) =>
            s.ImportFlashGbxSave(path, token);

        public override void ClearSave(int index) =>
            s.ClearFlashGbxSave(default);

        public override bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame) =>
            s.flashGbxDraftRom is not null;

        public override PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (s.flashGbxDraftRom is not { } rom || s.activeFlashGbxConfig is not { } cfg)
                throw new InvalidOperationException(s.ShellText("请先选择本地 ROM 文件。", "Select a local ROM file first."));
            var platform = cfg.IsDmg ? DetectGbPlatform(rom) : PreviewPlatform.Gba;
            string ext = cfg.IsDmg ? (platform == PreviewPlatform.Gb ? ".gb" : ".gbc") : ".gba";
            string title = !string.IsNullOrWhiteSpace(s.flashGbxDraftRomTitle) ? s.flashGbxDraftRomTitle : s.flashGbxDraftRomName;
            return new PreviewCartridgeImage(platform, title, rom, $"flashgbx_preview{ext}", false);
        }
    }
}
