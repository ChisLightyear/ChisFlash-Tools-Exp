using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Diagnostics;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private WaterCartScanResult? gbaWorkspaceClearSource;

    private readonly HashSet<WaterCartEntry> removedGbaGames = [];

    private bool clearGbaGameArea;

    private bool HasPendingGbaWorkspaceClear() =>
        // 清空任务绑定扫描结果；后台判断只读取数据，不访问卡型选择控件。
        gbaWorkspaceClearSource is not null &&
        ReferenceEquals(gbaWorkspaceClearSource, currentScanResult);

    private static bool UseDirectGbaWorkspaceErase(WaterCartScanResult scan, BurnProfileMode mode) =>
        IsGbaSingleProfile(mode);

    private static bool HasGbaGamesOnCard(WaterCartScanResult? scan) => scan is { NoCartridgeDetected: false, IsBeggarMaxGbcMode: false } &&
        (scan.Entries.Any(entry => !entry.IsMenu) || scan.Games.Any(game => !game.IsMenu));

    private void StageGbaWorkspaceClear()
    {
        clearGbaGameArea = IsGbaSingleProfileSelected();
        if (clearGbaGameArea && HasGbaGamesOnCard(currentScanResult) || HasScannedGbaMulticart()) gbaWorkspaceClearSource = currentScanResult;
    }

    private string GbaWorkspaceClearConfirmation() => !clearGbaGameArea
        ? ShellText("将清除卡内菜单、游戏目录、状态和区块映射。原游戏数据及存档保留；新增游戏只擦写其占用范围。",
            "Clear the menu, directory, status and block mapping? Existing game data and saves are retained. New games overwrite their allocated ranges.")
        : GbaCardText("clear_confirm",
        "继续后将清除卡内菜单及其配置、游戏目录、映射和游戏区，再写入工作区中新加入的内容（如有）。系统区存档和独立存档芯片不参与清空。",
        "Clear the on-card menu and its settings, game list, mapping and game area, then program any newly added content? System-area saves and the separate save chip are excluded from clearing.");

    private uint[] PendingGbaWorkspaceEraseSectors(WaterCartScanResult scan, IEnumerable<WaterNorWriteSegment>? replacements = null)
    {
        var writes = replacements?.ToArray() ?? [];
        uint[] clear = HasPendingGbaWorkspaceClear() && ReferenceEquals(gbaWorkspaceClearSource, scan.SourceScan)
            ? GbaWorkspaceClearPlan.BuildEraseSectors(scan, writes, clearGbaGameArea) : [];
        var headers = GbaWorkspaceClearPlan.PlanMappedGameHeadErases(scan, removedGbaGames);
        return clear.Concat(headers.Where(address => !writes.Any(segment => segment.Data.Length > 0 &&
            address < (long)segment.StartAddress + segment.Data.Length && (long)address + scan.Geometry.SectorSizeBytes > segment.StartAddress)))
            .Distinct().Order().ToArray();
    }

    private string GbaMappedHeadEraseNotice(WaterCartScanResult scan)
    {
        var addresses = GbaWorkspaceClearPlan.PlanMappedGameHeadErases(scan, removedGbaGames);
        if (addresses.Length == 0) return string.Empty;
        string size = FormatKiBSize(scan.Geometry.SectorSizeBytes);
        string details = string.Join(Environment.NewLine, removedGbaGames.OrderBy(game => game.StartAddress)
            .Select(game => $"「{game.Title}」  0x{game.StartAddress:X8} · {size}"));
        return Environment.NewLine + Environment.NewLine + ShellText(
            "以下已移除游戏的启动扇区将擦除并填充 CHIS。若新 ROM 重用该扇区，会随新 ROM 一起擦写。",
            "The boot sectors below will be erased and filled with CHIS. Any sector reused by a new ROM will be erased as part of that write.") +
            Environment.NewLine + details;
    }

    private string GbaClearActionText() => clearGbaGameArea
        ? ClientText.T("client", "clear_menu_games", "Clear Menu and Games")
        : ShellText("清除合卡配置区", "Clear multicart configuration");

    private void EraseGbaWorkspaceSectors(WaterDeviceProtocol protocol, ProgrammerKind kind,
        WaterCartScanResult scan, IReadOnlyList<uint> sectors, bool directLegacyErase, CancellationToken cancellationToken,
        string? operationTitle = null, bool markFirstSector = false)
    {
        if (sectors.Count == 0) return;
        string progressTitle = operationTitle ?? GbaClearActionText();
        BeginMeasuredProgressPhase(sectors.Count, true, progressTitle);
        AppendLog(Tf(
            "log",
            "program_segment_erase_prepare",
            "Erase-before-write: {0} | {1} sector(s)",
            progressTitle,
            sectors.Count));
        var markedSectors = removedGbaGames.Select(game => game.StartAddress).ToHashSet();
        if (markFirstSector) markedSectors.Add(0);
        byte[]? markerData = null;
        int selectedBucket = -1;
        int logStep = Math.Max(8, (sectors.Count + 15) / 16);
        try
        {
            for (int index = 0; index < sectors.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sectors.Count <= 4 || index == 0 || index == sectors.Count - 1 || (index + 1) % logStep == 0)
                {
                    AppendProgressLog("workspace-clear:erase", Tf(
                        "log",
                        "erase_segment_progress",
                        "Erase | {0}: sector {1}/{2}",
                        progressTitle,
                        index + 1,
                        sectors.Count));
                }
                uint address = sectors[index];
                bool mark = markedSectors.Contains(address);
                bool useDirectAddress = directLegacyErase && (!mark || address == 0);
                long eraseStart = StartLandscapeErase();
                bool erased = kind == ProgrammerKind.BeggarLegacy && useDirectAddress
                    ? TryEraseLegacyBeggarSector(protocol, address, Timeout.Infinite)
                    : TryEraseRomSectorForProgrammer(protocol, kind, address, ref selectedBucket);
                if (!erased) throw new IOException(operationTitle is null
                    ? ClientText.Tf("client", "clear_failed_address", "Failed to clear the menu and games at 0x{0:X8}.", address)
                    : ShellText($"启动头清除失败，NOR 地址 0x{address:X8}。", $"Failed to clear the boot header at NOR address 0x{address:X8}."));
                protocol.RomTiming.FinishErase(eraseStart);
                FinishLandscapeErase(eraseStart, scan.Geometry.SectorSizeBytes);
                AdvanceMeasuredProgress(scan.Geometry.SectorSizeBytes, 1, progressTitle);
                if (mark)
                {
                    markerData ??= GbaWorkspaceClearPlan.BuildRemovedGameSector(scan.Geometry.SectorSizeBytes);
                    string? writeDetail = null;
                    if (sectors.Count == 1)
                    {
                        writeDetail = BuildProgressDetailText("CHIS", "progress_phase_write", "Write");
                        int writeUnits = Math.Max(1, (markerData.Length + NorProgramChunkSizeBytes - 1) / NorProgramChunkSizeBytes);
                        BeginMeasuredProgressPhase(writeUnits, false, writeDetail, markerData.Length);
                    }
                    long writeStart = Stopwatch.GetTimestamp();
                    // 当前扇区写完标记再响应取消，避免首段全 FF 被下次烧录当成空白。
                    ProgramNorSectorChunks(protocol, kind, address, markerData, GetEffectiveBufferWriteBytes(scan.Geometry),
                        "CHIS", 0, false, CancellationToken.None, ref selectedBucket, useDirectAddress,
                        onChunkWritten: writeDetail is null ? null : chunkBytes => AdvanceMeasuredProgress(chunkBytes, 1, writeDetail));
                    protocol.RomTiming.FinishProgram(writeStart, markerData.Length, markerData.Length);
                }
            }
        }
        catch (OperationCanceledException)
        {
            RestoreGbaBatchBank(protocol, selectedBucket, reportFailure: false);
            throw;
        }

        RestoreGbaBatchBank(protocol, selectedBucket);
    }
}
