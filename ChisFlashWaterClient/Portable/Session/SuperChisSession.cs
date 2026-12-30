using System.Security.Cryptography;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

/// <summary>SuperChis 跨平台共享会话积木（供 Desktop 与 Android 共用，零 UI 依赖）。</summary>
internal sealed partial class Form1
{
    private byte[]? superChisDraftFirmware;
    private SuperFwHeaderInfo? superChisDraftFirmwareInfo;
    private string superChisDraftFirmwareName = string.Empty;

    internal bool IsSuperChisSession =>
        !IsFlashGbxSession && !IsGb && (Profile == BurnProfileMode.SuperChis || currentScanResult?.IsSuperChis == true);

    internal bool HasVerifiedSuperChisHardware =>
        !IsGb && HasActiveScanResult() && currentScanResult?.IsSuperChis == true;

    private WaterCartScanResult RequireVerifiedSuperChisHardware()
    {
        if (!EnsureSelectedPortHasActiveScan(out string reason))
            throw new InvalidOperationException(reason);
        if (currentScanResult is not { IsSuperChis: true } scan)
            throw new InvalidOperationException(ShellText(
                "当前卡带未通过 SuperChis 硬件识别，已中止操作以保护卡带数据。",
                "Current cartridge is not verified as SuperChis hardware. Operation aborted to protect cartridge data."));
        return scan;
    }

    private void EnsureLiveSuperChisProbe(ISuperChisBus bus)
    {
        if (!SuperChisProtocol.TryProbe(bus, out _, AppendLog))
            throw new IOException(ShellText(
                "未检测到 SuperChis CPLD，已取消操作以保护卡带。",
                "SuperChis CPLD not detected. Operation aborted."));
    }

    internal bool HasSuperChisFirmwareDraft => superChisDraftFirmware is not null;
    internal string? SuperChisInstalledFirmwareName => currentScanResult?.SuperChisFirmware?.ShortSummary;
    internal string? SuperChisDraftFirmwareName => superChisDraftFirmwareInfo?.ShortSummary;

    internal bool ApplySuperChisDetection(WaterCartScanResult scan)
    {
        if (IsGb || !scan.IsSuperChis) return false;
        if (!ManualProfile && !changed)
            Profile = BurnProfileMode.SuperChis;
        return true;
    }

    internal void ChooseSuperChisFirmware(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (!SuperFwCodec.ValidateFirmwareImage(bytes, out var info, out string error) || info is null)
            throw new InvalidDataException(error);

        superChisDraftFirmware = bytes;
        superChisDraftFirmwareInfo = info;
        superChisDraftFirmwareName = Path.GetFileName(path);
        changed = true;
        AppendLog(Tf("client", "superchis_fw_staged", "Staged firmware: {0} ({1})",
            info.ShortSummary, FormatKiBSize(bytes.Length)));
    }

    internal void ClearSuperChisDraftFirmware()
    {
        superChisDraftFirmware = null;
        superChisDraftFirmwareInfo = null;
        superChisDraftFirmwareName = string.Empty;
        RecalculateChangedState();
    }

    private bool HasPendingSuperChisChanges()
    {
        if (superChisDraftFirmware is not null)
            return true;
        if (workspaceRows.Any(r => r.PendingItem is not null || r.DisplayTitleOverride.Length > 0))
            return true;
        if (currentScanResult?.SuperChisDirectory is { } toc)
        {
            if (workspaceRows.Count != toc.Games.Count)
                return true;
            for (int i = 0; i < workspaceRows.Count; i++)
            {
                if (workspaceRows[i].CartEntry?.EntrySlot != i)
                    return true;
            }
        }
        return false;
    }

    private GameRow BuildSuperChisMenuRow()
    {
        string pending = ShellText("待写入", "Pending");
        string installed = ShellText("卡内", "On cart");
        if (superChisDraftFirmware is { } fw && superChisDraftFirmwareInfo is { } info)
        {
            return new(-1, pending, "GBA", info.ShortSummary, superChisDraftFirmwareName,
                fw.Length, "", "Block 0 · 0x000000", "0x000000", false,
                DetailTooltip: $"{info.ShortSummary}\n{superChisDraftFirmwareName} ({FormatKiBSize(fw.Length)})");
        }
        if (currentScanResult?.SuperChisFirmware is { } cur)
        {
            return new(-1, installed, "GBA", cur.ShortSummary, cur.HardwareVariant,
                cur.FirmwareSize, "", "Block 0 · 0x000000", "0x000000", true,
                DetailTooltip: $"{cur.ShortSummary}\n{FormatKiBSize((int)cur.FirmwareSize)}");
        }
        string hint = T("client", "superchis_fw_row_empty", "Select SuperFW firmware (.fw / .gba / .bin)");
        return new(-1, "—", "GBA", hint, "", 0, "", "Block 0 · 0x000000", "0x000000", false,
            Empty: true, DetailTooltip: hint);
    }

    private WorkspaceCapacitySummary BuildSuperChisCapacitySummary()
    {
        long totalGameCap = (long)SuperChisLayout.GameBlockCount * SuperChisLayout.BlockSizeBytes;
        long pendingBytes = 0;
        long usedBlocks = 0;
        var seenBlocks = new HashSet<int>();
        foreach (var row in workspaceRows)
        {
            if (row.PendingItem is { } item)
            {
                long sz = item.FileSizeBytes;
                int blkCnt = Math.Max(1, (int)((sz + SuperChisLayout.BlockSizeBytes - 1) / SuperChisLayout.BlockSizeBytes));
                long alloc = (long)blkCnt * SuperChisLayout.BlockSizeBytes;
                pendingBytes += alloc;
                usedBlocks += blkCnt;
            }
            else if (row.CartEntry is { } entry)
            {
                foreach (int b in entry.PhysicalBuckets)
                {
                    if (b > 0 && seenBlocks.Add(b))
                        usedBlocks++;
                }
            }
        }
        long allocTotal = usedBlocks * SuperChisLayout.BlockSizeBytes;
        long fwReserved = superChisDraftFirmware?.Length ?? (long)(currentScanResult?.SuperChisFirmware?.FirmwareSize ?? 0u);
        return new(allocTotal, allocTotal, fwReserved, totalGameCap,
            UsesAlignmentBuckets: true,
            PendingBytes: pendingBytes,
            LargestContiguousFreeBytes: Math.Max(0L, totalGameCap - allocTotal));
    }

    internal string DescribeSuperChisWrite()
    {
        var scan = currentScanResult;
        var lines = new List<string> { $"{PortName ?? "SuperChis"} · SuperChis (128 MiB NOR)" };
        if (superChisDraftFirmware is { } fw && superChisDraftFirmwareInfo is { } fwInfo)
        {
            lines.Add(ShellText(
                $"• 更新块 0 固件：{fwInfo.ShortSummary}（{FormatKiBSize(fw.Length)}）",
                $"• Update block 0 firmware: {fwInfo.ShortSummary} ({FormatKiBSize(fw.Length)})"));
        }

        var pending = workspaceRows.Where(r => r.PendingItem is not null).ToList();
        var keptSlots = workspaceRows.Where(r => r.PendingItem is null && r.CartEntry is not null)
            .Select(r => r.CartEntry!.EntrySlot).ToHashSet();
        int origCount = scan?.SuperChisDirectory?.Games.Count ?? 0;
        int removed = Math.Max(0, origCount - keptSlots.Count);
        int renamed = workspaceRows.Count(r => r.PendingItem is null && r.DisplayTitleOverride.Length > 0);
        bool reordered = false;
        if (scan?.SuperChisDirectory is { } origToc && removed == 0 && pending.Count == 0)
        {
            for (int i = 0; i < workspaceRows.Count && i < origToc.Games.Count; i++)
            {
                if (workspaceRows[i].CartEntry?.EntrySlot != i) { reordered = true; break; }
            }
        }

        if (pending.Count > 0)
        {
            var simToc = BuildSuperChisKeptToc(scan?.SuperChisDirectory, workspaceRows);
            lines.Add(ShellText($"• 新增游戏：{pending.Count} 个", $"• Add games: {pending.Count}"));
            foreach (var row in pending)
            {
                var item = row.PendingItem!;
                int blkCnt = Math.Clamp((int)((item.FileSizeBytes + SuperChisLayout.BlockSizeBytes - 1) / SuperChisLayout.BlockSizeBytes), 1, SuperChisLayout.MaxGameBlocks);
                var blocks = SuperChisTocCodec.AllocateBlocks(simToc, blkCnt);
                string blkText = string.Join(",", blocks.Take(blkCnt));
                lines.Add("  " + Tf("client", "superchis_plan_game_item", "- {0} ({1} -> blocks [{2}])",
                    GetWorkspaceRowDisplayTitle(row), FormatMiBSize(item.FileSizeBytes), blkText));
                simToc.Games.Add(new SuperChisGameEntry(item.GbaGameCode, 0, (byte)blkCnt, 0, 0, 0x080000C0, blocks, item.DisplayTitle));
            }
            lines.Add(T("client", "superchis_raw_rom_note",
                "Note: GBA ROMs added from this client are written directly to free 4 MiB blocks and registered in the directory. For SuperFW automatic RTC/IGM/DirectSave patching, install from TF card."));
        }
        if (removed > 0)
            lines.Add(ShellText($"• 移除游戏：{removed} 个（释放对应 4 MiB 块）", $"• Remove games: {removed} (frees mapped 4 MiB blocks)"));
        if (renamed > 0)
            lines.Add(ShellText($"• 重命名游戏：{renamed} 个", $"• Rename games: {renamed}"));
        if (reordered)
            lines.Add(ShellText("• 调整目录顺序", "• Reorder directory entries"));

        if (lines.Count == 1)
            throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));
        return string.Join("\n", lines);
    }

    internal bool TryValidateSuperChisWorkspaceForBurn(out string errorMessage)
    {
        errorMessage = string.Empty;
        if (!HasVerifiedSuperChisHardware)
        {
            errorMessage = T("client", "superchis_hw_unverified",
                "Current cartridge is not verified as SuperChis hardware.");
            return false;
        }
        if (superChisDraftFirmware is { } fw && (fw.Length <= 0 || fw.Length > SuperChisLayout.FirmwareMaxBytes))
        {
            errorMessage = ShellText(
                $"SuperFW 固件体积无效（须在 1 B ～ {FormatKiBSize(SuperChisLayout.FirmwareMaxBytes)} 之间，当前 {FormatKiBSize(fw.Length)}）。",
                $"Invalid SuperFW firmware size (must be 1 B to {FormatKiBSize(SuperChisLayout.FirmwareMaxBytes)}, got {FormatKiBSize(fw.Length)}).");
            return false;
        }
        if (workspaceRows.Count > SuperChisLayout.MaxGameEntries)
        {
            errorMessage = Tf("client", "superchis_toc_max_games",
                "SuperFW NOR directory supports at most {0} games.", SuperChisLayout.MaxGameEntries);
            return false;
        }
        try
        {
            var simToc = BuildSuperChisKeptToc(currentScanResult?.SuperChisDirectory, workspaceRows);
            foreach (var row in workspaceRows)
            {
                if (row.PendingItem is not { } item) continue;
                long maxGameBytes = (long)SuperChisLayout.MaxGameBlocks * SuperChisLayout.BlockSizeBytes;
                if (item.FileSizeBytes <= 0 || item.FileSizeBytes > maxGameBytes)
                {
                    errorMessage = ShellText(
                        $"GBA ROM 大小必须在 1 B ～ 32 MiB 之间：{item.FileName}",
                        $"GBA ROM size must be between 1 B and 32 MiB: {item.FileName}");
                    return false;
                }
                int blkCnt = (int)((item.FileSizeBytes + SuperChisLayout.BlockSizeBytes - 1) / SuperChisLayout.BlockSizeBytes);
                byte[] allocated = SuperChisTocCodec.AllocateBlocks(simToc, blkCnt);
                simToc.Games.Add(new SuperChisGameEntry(item.GbaGameCode, 0, (byte)blkCnt, 0, 0, 0x080000C0, allocated, item.DisplayTitle));
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static SuperChisToc BuildSuperChisKeptToc(SuperChisToc? source, IReadOnlyList<WorkspaceListRow> rows)
    {
        var toc = source?.Clone() ?? new SuperChisToc();
        var nextGames = new List<SuperChisGameEntry>();
        foreach (var row in rows)
        {
            if (row.PendingItem is not null || row.CartEntry is not { } entry)
                continue;
            if (source is null || (uint)entry.EntrySlot >= source.Games.Count)
                continue;
            var game = source.Games[entry.EntrySlot];
            var next = game with { BlockMap = (byte[])game.BlockMap.Clone() };
            if (row.DisplayTitleOverride.Length > 0)
            {
                string dirPrefix = string.Empty;
                int sep = game.GameName.LastIndexOfAny(['/', '\\']);
                if (sep >= 0) dirPrefix = game.GameName[..(sep + 1)];
                string nextName = dirPrefix + row.DisplayTitleOverride;
                next = next with
                {
                    GameName = nextName,
                    BaseNameOffset = SuperChisTocCodec.ComputeBaseNameOffset(nextName),
                };
            }
            nextGames.Add(next);
        }
        toc.Games.Clear();
        toc.Games.AddRange(nextGames);
        return toc;
    }

    internal void BurnSuperChis(CancellationToken token)
    {
        if (!HasPendingSuperChisChanges())
            throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));

        var scan = RequireVerifiedSuperChisHardware();
        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        var geometry = scan.Geometry;

        bool writingFirmware = superChisDraftFirmware is not null;
        bool tocChanged = workspaceRows.Any(r => r.PendingItem is not null || r.DisplayTitleOverride.Length > 0) ||
                          (scan.SuperChisDirectory?.Games.Count ?? 0) != workspaceRows.Count;
        if (!tocChanged && scan.SuperChisDirectory is { } origToc)
        {
            for (int i = 0; i < workspaceRows.Count && i < origToc.Games.Count; i++)
            {
                if (workspaceRows[i].CartEntry?.EntrySlot != i) { tocChanged = true; break; }
            }
        }

        long totalBytes = 0;
        if (writingFirmware) totalBytes += superChisDraftFirmware!.Length;
        foreach (var row in workspaceRows.Where(r => r.PendingItem is not null))
            totalBytes += row.PendingItem!.FileSizeBytes;
        if (totalBytes <= 0) totalBytes = 1024;
        BeginMeasuredProgress("SuperChis", totalBytes, Math.Max(1, (int)((totalBytes + 4095) / 4096)));

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        EnsureLiveSuperChisProbe(bus);

        try
        {
            if (tocChanged)
            {
                if (workspaceRows.Count > SuperChisLayout.MaxGameEntries)
                    throw new InvalidDataException(Tf("client", "superchis_toc_max_games",
                        "SuperFW NOR directory supports at most {0} games.", SuperChisLayout.MaxGameEntries));

                var nextToc = BuildSuperChisKeptToc(scan.SuperChisDirectory, workspaceRows);
                var keptGames = nextToc.Games.ToList();
                // allocToc 始终保留全部 keptGames 与本批已分配的新游戏，绝不因新游戏排在已有游戏前而清空或覆盖已有块。
                var allocToc = nextToc.Clone();
                var finalRowOrder = new List<SuperChisGameEntry>(workspaceRows.Count);
                int keptCursor = 0;
                int sectorSize = geometry.SectorSizeBytes > 0 ? geometry.SectorSizeBytes : SuperChisLayout.DefaultSectorSizeBytes;
                int bufferSize = geometry.BufferWriteBytes > 0 ? geometry.BufferWriteBytes : SuperChisLayout.DefaultBufferWriteBytes;

                foreach (var row in workspaceRows)
                {
                    token.ThrowIfCancellationRequested();
                    if (row.PendingItem is null)
                    {
                        finalRowOrder.Add(keptGames[keptCursor++]);
                        continue;
                    }

                    var item = row.PendingItem;
                    byte[] rom = File.ReadAllBytes(item.FilePath);
                    if (rom.Length == 0 || rom.Length > SuperChisLayout.MaxGameBlocks * SuperChisLayout.BlockSizeBytes)
                        throw new InvalidDataException($"GBA ROM size must be between 1 B and 32 MiB: {item.FileName}");
                    if (allocToc.Games.Count + 1 > SuperChisLayout.MaxGameEntries)
                        throw new InvalidDataException(Tf("client", "superchis_toc_max_games",
                            "SuperFW NOR directory supports at most {0} games.", SuperChisLayout.MaxGameEntries));

                    int blkCnt = (rom.Length + SuperChisLayout.BlockSizeBytes - 1) / SuperChisLayout.BlockSizeBytes;
                    byte[] allocated = SuperChisTocCodec.AllocateBlocks(allocToc, blkCnt);

                    for (int b = 0; b < blkCnt; b++)
                    {
                        token.ThrowIfCancellationRequested();
                        int offset = b * SuperChisLayout.BlockSizeBytes;
                        int take = Math.Min(SuperChisLayout.BlockSizeBytes, rom.Length - offset);
                        byte physicalBlock = allocated[b];
                        AppendLog($"SuperChis: writing {item.DisplayTitle} part {b + 1}/{blkCnt} -> block {physicalBlock} ({FormatKiBSize(take)})");
                        SuperChisCartridgeService.ProgramBlockRange(
                            bus, physicalBlock, 0, rom.AsSpan(offset, take), sectorSize, bufferSize,
                            eraseRequired: true,
                            onProgress: (bytes, label) => AdvanceMeasuredProgress(bytes, Math.Max(1, (bytes + 4095) / 4096), label),
                            token: token);
                    }

                    string code = !string.IsNullOrWhiteSpace(item.GbaGameCode) ? item.GbaGameCode
                        : WaterCartScanner.DecodeGbaHeaderGameCode(rom);
                    byte ver = rom.Length >= 0xBD ? rom[0xBC] : (byte)0;
                    var saveMode = SuperChisTocCodec.FromDetectedSaveType(item.SaveTypeInfo);
                    byte attrs = (byte)saveMode;
                    uint entryAddr = SuperChisTocCodec.ComputeEntryAddressFromGbaRom(rom);
                    string gameName = GetWorkspaceRowDisplayTitle(row);
                    if (string.IsNullOrWhiteSpace(gameName)) gameName = item.FileName;
                    if (!gameName.EndsWith(".gba", StringComparison.OrdinalIgnoreCase)) gameName += ".gba";
                    string fullPath = "/" + gameName.TrimStart('/');
                    byte bnOff = SuperChisTocCodec.ComputeBaseNameOffset(fullPath);
                    var newEntry = new SuperChisGameEntry(code, ver, (byte)blkCnt, attrs, bnOff, entryAddr, allocated, fullPath);
                    allocToc.Games.Add(newEntry);
                    finalRowOrder.Add(newEntry);
                }

                Array.Copy(allocToc.WriteCycles, nextToc.WriteCycles, SuperChisLayout.TotalBlockCount);
                nextToc.Games.Clear();
                nextToc.Games.AddRange(finalRowOrder);
                AppendLog(ShellText("正在提交 SuperChis NOR 游戏目录…", "Committing SuperChis NOR game directory…"));
                SuperChisCartridgeService.CommitToc(bus, nextToc, geometry, token);
                scan.SuperChisDirectory = nextToc;
                RebuildSuperChisScanEntries(scan, nextToc);
                AppendLog(Tf("client", "superchis_toc_loaded",
                    "SuperChis NOR directory loaded @ 0x{0:X6}: {1} game(s), {2}/{3} blocks used.",
                    SuperChisLayout.MetadataOffsetBytes + nextToc.ActiveOffset,
                    nextToc.Games.Count, nextToc.UsedBlockCount, SuperChisLayout.GameBlockCount));
            }

            if (writingFirmware && superChisDraftFirmware is { } fwBytes)
            {
                AppendLog(ShellText("正在更新 SuperChis 块 0 SuperFW 固件…", "Updating SuperChis block 0 SuperFW firmware…"));
                SuperChisCartridgeService.WriteFirmware(bus, fwBytes, geometry,
                    (bytes, label) => AdvanceMeasuredProgress(bytes, Math.Max(1, (bytes + 4095) / 4096), label), token);
                scan.SuperChisFirmware = superChisDraftFirmwareInfo;
                AppendLog(ShellText("SuperFW 固件写入并校验通过。", "SuperFW firmware written and verified."));
            }

            CompleteMeasuredProgress("SuperChis");
            superChisDraftFirmware = null;
            superChisDraftFirmwareInfo = null;
            superChisDraftFirmwareName = string.Empty;
            ResetWorkspace(clearFixedSlots: false);
            LoadInstalled(scan);
            changed = false;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    private static void RebuildSuperChisScanEntries(WaterCartScanResult scan, SuperChisToc toc)
    {
        scan.Games.Clear();
        scan.Entries.Clear();
        for (int i = 0; i < toc.Games.Count; i++)
        {
            var g = toc.Games[i];
            int[] buckets = g.UsedBlocks.Select(b => (int)b).ToArray();
            int startBucket = buckets.Length > 0 ? buckets[0] : 0;
            int endBucket = buckets.Length > 0 ? buckets[^1] : startBucket;
            var gameInfo = new DetectedNorGameInfo
            {
                StartBucket = startBucket,
                EndBucket = endBucket,
                Title = g.DisplayBaseName,
                GameCode = g.GameCode,
                IsMenu = false,
            };
            scan.Games.Add(gameInfo);
            scan.Entries.Add(new WaterCartEntry
            {
                HeaderGame = gameInfo,
                EntrySlotOverride = i,
                PhysicalBucketsOverride = buckets,
                AllocatedSizeBytesOverride = buckets.Length * SuperChisLayout.BlockSizeBytes,
                DirectoryTitleOverride = g.DisplayBaseName,
                SourceTextOverride = g.FormatAttributeBadges(),
                SaveTypeTextOverride = g.FormatSaveAndAttrSummary(),
            });
        }
    }

    internal byte[] ExportSuperChisFirmware(CancellationToken token)
    {
        var scan = RequireVerifiedSuperChisHardware();
        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        int fwLen = scan.SuperChisFirmware is { FirmwareSize: > 0 and <= SuperChisLayout.FirmwareMaxBytes } info
            ? (int)info.FirmwareSize
            : SuperChisLayout.FirmwareMaxBytes;

        BeginMeasuredProgress(T("ui", "export_rom", "Export ROM"), fwLen, Math.Max(1, (fwLen + 4095) / 4096));
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        try
        {
            EnsureLiveSuperChisProbe(bus);
            byte[] data = new byte[fwLen];
            SuperChisCartridgeService.ReadBlockRange(bus, 0, SuperChisLayout.FirmwareOffsetBytes, data,
                count => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), "SuperFW"), token);
            CompleteMeasuredProgress("SuperFW");
            return data;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    internal byte[] ExportSuperChisGameRom(WaterCartEntry entry, int? trimBytes, CancellationToken token)
    {
        _ = RequireVerifiedSuperChisHardware();
        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        byte[] blocks = entry.PhysicalBuckets.Where(b => b is >= 1 and < SuperChisLayout.TotalBlockCount).Select(b => (byte)b).ToArray();
        long estBytes = trimBytes is > 0 ? trimBytes.Value : (long)blocks.Length * SuperChisLayout.BlockSizeBytes;
        BeginMeasuredProgress(T("ui", "export_rom", "Export ROM"), estBytes, Math.Max(1, (int)((estBytes + 4095) / 4096)));
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        try
        {
            EnsureLiveSuperChisProbe(bus);
            byte[] rom = SuperChisCartridgeService.ReadMappedGameRom(bus, blocks, trimBytes,
                (count, label) => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), label), token);
            CompleteMeasuredProgress(T("ui", "export_rom", "Export ROM"));
            return rom;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    internal byte[] ExportSuperChisFram(int? requestedBytes, CancellationToken token)
    {
        _ = RequireVerifiedSuperChisHardware();
        int length = requestedBytes is > 0 and <= SuperChisLayout.FramCapacityBytes
            ? requestedBytes.Value
            : SuperChisLayout.FramCapacityBytes;
        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        BeginMeasuredProgress(T("ui", "export_save", "Export Save"), length, Math.Max(1, (length + 4095) / 4096));
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        try
        {
            EnsureLiveSuperChisProbe(bus);
            byte[] data = SuperChisCartridgeService.ReadFram(bus, length,
                count => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), "FRAM"), token);
            CompleteMeasuredProgress(T("ui", "export_save", "Export Save"));
            return data;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    internal void ImportSuperChisFram(string path, CancellationToken token)
    {
        _ = RequireVerifiedSuperChisHardware();
        byte[] data = File.ReadAllBytes(path);
        if (data.Length == 0 || data.Length > SuperChisLayout.FramCapacityBytes)
            throw new InvalidDataException(Tf("client", "superchis_fram_size_err",
                "SuperChis FRAM save must not exceed 128 KiB (got {0} B).", data.Length));
        string portName = RequirePort();
        string partialNote = data.Length < SuperChisLayout.FramCapacityBytes
            ? "\n" + ShellText(
                $"注意：仅覆盖前 {FormatKiBSize(data.Length)}，128 KiB FRAM 其余区域保持原样。",
                $"Note: Only the first {FormatKiBSize(data.Length)} will be overwritten; the rest of the 128 KiB FRAM remains unchanged.")
            : string.Empty;
        if (!Confirm($"{portName} · SuperChis FRAM\n{Path.GetFileName(path)} ({FormatKiBSize(data.Length)}){partialNote}"))
            throw new OperationCanceledException();
        var kind = GetRequiredSelectedProgrammerKind();
        BeginMeasuredProgress(T("ui", "import_save", "Import Save"), data.Length, Math.Max(1, (data.Length + 4095) / 4096));
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        try
        {
            EnsureLiveSuperChisProbe(bus);
            SuperChisCartridgeService.WriteFram(bus, data,
                count => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), "FRAM"), token);
            CompleteMeasuredProgress(T("ui", "import_save", "Import Save"));
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    internal void ClearSuperChisFram(CancellationToken token)
    {
        _ = RequireVerifiedSuperChisHardware();
        string portName = RequirePort();
        if (!Confirm($"{portName} · SuperChis FRAM\n" + ShellText(
            "将向整片 128 KiB FRAM 写入 0x00 清空存档。是否继续？",
            "Write 0x00 across the entire 128 KiB FRAM save chip. Continue?")))
            throw new OperationCanceledException();
        var kind = GetRequiredSelectedProgrammerKind();
        BeginMeasuredProgress(T("ui", "import_save", "Clear Save"), SuperChisLayout.FramCapacityBytes, 32);
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        try
        {
            EnsureLiveSuperChisProbe(bus);
            SuperChisCartridgeService.WriteFram(bus, new byte[SuperChisLayout.FramCapacityBytes],
                count => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), "FRAM"), token);
            CompleteMeasuredProgress("FRAM");
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    internal void EraseSuperChisDirectoryOnDevice(CancellationToken token)
    {
        var scan = RequireVerifiedSuperChisHardware();
        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        BeginMeasuredProgress("SuperChis DIR", SuperChisLayout.MetadataAreaBytes, 16);
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        try
        {
            EnsureLiveSuperChisProbe(bus);
            SuperChisCartridgeService.WipeToc(bus, scan.Geometry,
                (count, label) => AdvanceMeasuredProgress(count, 1, label), token);
            scan.SuperChisDirectory = null;
            scan.Games.Clear();
            scan.Entries.Clear();
            CompleteMeasuredProgress("SuperChis DIR");
            ResetWorkspace(clearFixedSlots: false);
            changed = false;
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    internal void EraseSuperChisEntireNorOnDevice(CancellationToken token)
    {
        var scan = RequireVerifiedSuperChisHardware();
        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        BeginMeasuredProgress(T("ui", "erase_entire_nor", "Erase Entire NOR"), SuperChisLayout.TotalCapacityBytes, 1024);
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        try
        {
            EnsureLiveSuperChisProbe(bus);
            SuperChisCartridgeService.EraseEntireNor(bus, scan.Geometry,
                (count, label) => AdvanceMeasuredProgress(count, 1, label), token);
            CompleteMeasuredProgress(T("ui", "erase_entire_nor", "Erase Entire NOR"));
            ForgetHardware();
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }

    internal SuperChisSdramTestReport RunSuperChisSdramDiagnostic(CancellationToken token)
    {
        _ = RequireVerifiedSuperChisHardware();
        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        var bus = new WaterSuperChisBus(protocol);
        EnsureLiveSuperChisProbe(bus);
        var report = SuperChisCartridgeService.RunSdramSelfTest(bus, token);
        foreach (string line in report.Details)
            AppendLog("[SDRAM] " + line);
        return report;
    }
}
