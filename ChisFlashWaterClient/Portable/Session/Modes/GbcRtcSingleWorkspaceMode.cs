using ChisFlash.Preview;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>GB/GBC MBC3 / MBC30 RTC（8M / 32M）单游戏原始镜像工作区行为积木。</summary>
    internal sealed class GbcRtcSingleWorkspaceMode(Form1 session) : RowListWorkspaceModeBase(session)
    {
        public override WorkspaceModeKind Kind => WorkspaceModeKind.GbcRtcSingle;
        public override string ImageExtension => "gbc";

        public override bool HasPendingChanges() => s.HasStandardRowListPendingChanges();

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (s.workspaceRows.Count != 0) return;
            IEnumerable<WaterCartEntry> installed = s.GetWorkspaceBaseEntries(scan);
            s.workspaceRows.InsertRange(0, installed.Select(entry => new WorkspaceListRow { CartEntry = entry }));
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            foreach (var row in s.BuildStandardGameRows())
                yield return row;
            if (s.workspaceRows.Count == 0 && !s.IsOfficialGbc)
                yield return s.BuildSingleAddablePlaceholderRow("GB");
        }

        public override WorkspaceCapacitySummary GetCapacitySummary()
        {
            long raw = s.workspaceRows.Sum(r => r.PendingItem?.FileSizeBytes ?? (r.CartEntry is { } e ? GetCartEntryAllocatedSizeBytes(e) : 0L));
            long pending = s.workspaceRows.Where(r => r.PendingItem is not null).Sum(r => r.PendingItem!.FileSizeBytes);
            long cap = s.currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                ? g.DeviceSizeBytes
                : s.SelectedGbcImageCapacity();
            return new(raw, raw, 0L, cap, UsesAlignmentBuckets: false, PendingBytes: pending);
        }

        public override void Edit(int index, string title, GameOptions? options)
        {
            title = title.Trim();
            if (title.Length == 0) throw new InvalidDataException(s.ShellText("标题不能为空。", "Enter a title."));
            throw new InvalidOperationException(s.ShellText("此卡型保留原游戏标题。", "This profile preserves the original title."));
        }

        public override void Remove(int index)
        {
            if ((uint)index >= (uint)s.workspaceRows.Count)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            s.workspaceRows.RemoveAt(index);
            s.gbcImageData = null;
            s.RecalculateChangedState();
        }

        public override void Clear()
        {
            s.workspaceRows.Clear();
            s.gbcImageData = null;
            s.RecalculateChangedState();
        }

        public override byte[] BuildImage(WaterCartScanResult layout, CancellationToken token) =>
            s.BuildGbcImage();

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            var scan = s.currentScanResult;
            if (scan is null) return true;
            if (!s.TryValidatePendingReplacementFits(out errorMessage))
                return false;

            var effectiveScan = (scan.Geometry.IsCfiWindowBlank || scan.Geometry.DeviceSizeBytes <= 0 || scan.Geometry.SectorSizeBytes <= 0)
                ? s.PlanningScan(scan)
                : scan;
            int effectiveCapacity = effectiveScan.Geometry.DeviceSizeBytes;

            if (s.gbcImageData is null)
            {
                errorMessage = s.ShellText("请先导入要烧录的 GB/GBC 游戏 ROM。", "Import a GB/GBC ROM before burning.");
                return false;
            }
            if (s.gbcImageData.Length > GbcRtcRomValidator.MaximumGameBytes ||
                (effectiveCapacity > 0 && s.gbcImageData.Length > effectiveCapacity))
            {
                errorMessage = s.T("error", "gbc_image_too_large", "The ROM exceeds the detected NOR capacity.");
                return false;
            }
            return true;
        }

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame)
        {
            string detail = headerPrefix;
            if (s.HasTitleOnlyChange())
                return s.BuildTitleOnlyBurnConfirmation(scan, detail);

            if (s.currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(s.ShellText("VFHRAM 保留系统区，不允许使用固定槽或完整镜像模式写入。",
                    "VFHRAM reserves a system area and cannot be written using fixed-slot or full-image modes."));

            detail += s.ShellText("将仅擦写源 ROM 覆盖的 NOR 区域（标准 MBC3 ≤2 MiB / MBC30 ≤4 MiB），独立 SRAM 保留。",
                "Erase and write only the NOR region covered by the source ROM (MBC3 ≤2 MiB / MBC30 ≤4 MiB). Separate SRAM is preserved.");
            if (s.gbcImageData is not null)
            {
                detail += "\n" + s.ShellText($"目标镜像大小：{FormatMiBSize(s.SelectedGbcImageCapacity())}（源 ROM：{FormatMiBSize(s.gbcImageData.Length)}）",
                    $"Target image: {FormatMiBSize(s.SelectedGbcImageCapacity())} (source ROM: {FormatMiBSize(s.gbcImageData.Length)})");
            }
            detail += "\n" + s.RtcHeaderNotice(s.InspectRtcGame(s.gbcImageData));
            return NormalizeDialogText(detail + s.ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。",
                $"\n{GameCount} games in the workspace. Apply changes to this cartridge?"));
        }

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame)
        {
            var scan = s.WritableScan();
            var kind = s.GetRequiredSelectedProgrammerKind();
            string name = s.RequirePort();
            token.ThrowIfCancellationRequested();

            if (s.HasTitleOnlyChange())
            {
                s.WriteTitles(scan, kind, token);
                s.changed = false;
                return;
            }

            if (s.currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(s.ShellText("VFHRAM 保留系统区，不允许使用固定槽或完整镜像模式写入。",
                    "VFHRAM reserves a system area and cannot be written using fixed-slot or full-image modes."));

            byte[] image = s.BuildGbcImage();
            s.WriteGbcImageOnDevice(name, scan, image, token, isRtcSingleGame: true, sourceRomBytes: s.gbcImageData?.Length);
            s.CompleteRtcBurnPostState();
            s.changed = false;
        }

        public override void ClearSave(int index)
        {
            s.EnsureWritableGbaRom();
            s.EnsureWritableSaveTargetPreconditions();
            _ = s.RequirePort();
            throw new InvalidOperationException(s.ShellText("请选择卡内合卡游戏。", "Select an installed multicart game."));
        }

        public override byte[]? BuildPreviewPng(int selectedIndex) =>
            s.PreviewSingleCardCore(selectedIndex);

        public override (IReadOnlyList<PreviewMenuChoice> Items, int SelectedIndex) BuildPreviewMenuChoices() =>
            s.BuildGbcLanguagePreviewMenuChoices();

        public override bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame) =>
            s.gbcImageData is not null || (s.workspaceRows.Count > 0 && s.workspaceRows[0].PendingItem is not null);

        public override PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] rom = s.gbcImageData ?? (s.workspaceRows.Count > 0 && s.workspaceRows[0].PendingItem is { } rtcPending
                ? s.PrepareOfflineSingleGameRom(rtcPending, token)
                : throw new InvalidOperationException(s.ShellText("当前没有可离线预览的 ROM。", "No local ROM is available for offline preview.")));
            string title = s.workspaceRows.Count > 0 ? s.GetWorkspaceRowDisplayTitle(s.workspaceRows[0]) : "GBC";
            return new PreviewCartridgeImage(PreviewPlatform.Gbc, title, rom, "preview.gbc", false);
        }
    }
}
