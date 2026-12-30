namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>VFHRAM 只更新映射区及 A/B 目录，保留槽位身份和系统区。</summary>
    internal sealed class VfhramWorkspaceMode(Form1 session) : GbcFreeWorkspaceMode(session)
    {
        public override WorkspaceModeKind Kind => WorkspaceModeKind.Vfhram;
        public override bool CanChooseMenu => false;
        public override bool CanExportImage => false;
        public override bool CanReorder => false;
        public override bool CanEditGame => false;
        public override string MenuName => string.Empty;

        public override void Clear()
        {
            s.workspaceRows.Clear();
            s.RecalculateChangedState();
        }

        public override void Edit(int index, string title, GameOptions? options) =>
            throw new InvalidOperationException(s.ShellText("此卡型保留原游戏标题。", "This profile preserves the original title."));

        public override byte[] BuildImage(WaterCartScanResult layout, CancellationToken token) =>
            throw new InvalidOperationException(s.ShellText("VFHRAM 请使用按游戏导出。", "Export individual VFHRAM games."));

        public override bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame) => false;

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (s.Scan is { IsVfhram: false })
            {
                errorMessage = s.T("error", "vfhram_directory_parse_failed", "Unable to parse VFHRAM game directory.");
                return false;
            }
            return s.TryValidatePendingReplacementFits(out errorMessage);
        }

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame)
        {
            string detail = headerPrefix + s.ShellText("将当前游戏列表写入 VFHRAM？本次只写映射分区中的新游戏和 A/B 目录，保留现有菜单、救援和存档。",
                "Write this VFHRAM game list? Only the mapped space for new games and the A/B directory are written. The menu, rescue image and saves are preserved.");
            var pending = s.workspaceRows.Where(r => r.IsPending).Select(r => r.PendingItem!).ToArray();
            if (pending.Length > 0) detail += "\n" + s.FormatPendingBurnItemsList(pending, false);
            return NormalizeDialogText(detail + s.ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。",
                $"\n{GameCount} games in the workspace. Apply changes to this cartridge?"));
        }

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame)
        {
            var scan = s.WritableScan();
            if (scan.Directories is not { IsVfhram: true, VfhramDirectory: not null })
                throw new InvalidOperationException(s.T("error", "vfhram_directory_parse_failed", "Unable to parse VFHRAM game directory."));
            var after = s.ImportRomFilesOnDevice(s.RequirePort(), s.GetRequiredSelectedProgrammerKind(), scan,
                s.CreateWorkspaceSnapshot(), s.Profile, false, cancellationToken: token);
            s.currentScanResult = after;
            s.ResetWorkspace(clearFixedSlots: false);
            s.LoadInstalled(after);
        }
    }
}
