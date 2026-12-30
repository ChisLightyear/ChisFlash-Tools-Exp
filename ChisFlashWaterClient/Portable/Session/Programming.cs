using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;

namespace ChisFlashWaterClient;

internal enum Maintenance { EraseNor, EraseConfiguration, UnlockPpb, RebuildMix }

internal sealed partial class Form1
{
    private WaterCartScanResult? GetEntireNorEraseScanSnapshot() => HasActiveScanResult() ? currentScanResult : null;

    internal string DescribeWrite() => ActiveWorkspace.DescribeWrite();

    private bool NeedsFullLayout() => HasMenu && GameCount > 0 && (IsGbaConversionDraft() ||
        !UsesWlTargetPlanningMode(Profile) && workspaceRows.Any(row => row.CartEntry?.WlRecord is { } record &&
            !record.PhysicalBuckets.SequenceEqual(Enumerable.Range(row.CartEntry.StartBucket, record.LogicalBucketCount))));

    internal void Burn(CancellationToken token, bool? keepCurrentGbaGame = null) =>
        ActiveWorkspace.Burn(token, keepCurrentGbaGame);

    private void BurnStandardRowListWorkspace(CancellationToken token, bool? keepCurrentGbaGame)
    {
        var scan = WritableScan();
        var kind = GetRequiredSelectedProgrammerKind();
        string name = RequirePort();
        token.ThrowIfCancellationRequested();
        if (!IsGb && IsGbaConversionDraft() && keepCurrentGbaGame == false)
        {
            // P0-01: 放弃保留旧游戏仅排除对应转换行，不加入 removedGbaGames，避免额外擦除旧启动扇区填 CHIS。
            workspaceRows.RemoveAll(r => r.PendingItem is null && r.CartEntry is not null);
            gbaIncludeCartGameInDraft = false;
        }
        if (HasTitleOnlyChange())
        {
            WriteTitles(scan, kind, token);
            changed = false;
            return;
        }
        var plan = PlanWorkspaceWrite(scan);
        WaterCartScanResult after = plan.Operation switch
        {
            WorkspaceWriteOperation.Clear => ClearOnDevice(plan.Layout, kind, token),
            WorkspaceWriteOperation.Image => ProgramImage(plan, kind, token),
            _ => ImportRomFilesOnDevice(name, kind, plan.Layout, plan.Rows, plan.Profile, false,
                plan.Font, null, plan.GbcLanguage, plan.GbaMenu, token, plan.AllowEmptyDirectory,
                plan.EraseMenu, plan.SingleGame),
        };
        if (!IsGb && !ReferenceEquals(after, scan)) after.Geometry = scan.Geometry;
        currentScanResult = after;
        ResetWorkspace(clearFixedSlots: false);
        LoadInstalled(after);
    }

    private enum WorkspaceWriteOperation { Clear, Image, UpdateRows }

    // 规划保留手选卡型和菜单，容量补全只作用于本次写入布局。
    private sealed record WorkspaceWritePlan(
        WorkspaceWriteOperation Operation, WaterCartScanResult Layout, BurnProfileMode Profile, BurnPolicy Policy, bool HasMenu,
        IReadOnlyList<WorkspaceListRow> Rows, string? Font, GbcMenuLanguageMode GbcLanguage,
        GbaMenuSelection GbaMenu, bool AllowEmptyDirectory, bool EraseMenu, PendingRomImportItem? SingleGame);

    private WorkspaceWritePlan PlanWorkspaceWrite(WaterCartScanResult hardware)
    {
        var rows = CreateWorkspaceSnapshot();
        var operation = WorkspaceWriteOperation.UpdateRows;
        if (!IsGb && !HasMenu && rows.Count == 0)
            operation = WorkspaceWriteOperation.Clear;
        else if (!IsGb && (!HasMenu || NeedsFullLayout() || (rows.Count == 0 && IsGbaConversionDraft())))
            operation = WorkspaceWriteOperation.Image;

        bool freeGbc = IsGbcFreeWorkspace();
        bool eraseMenu = ShouldEraseGbcFreeMenu(rows);
        PendingRomImportItem? single = null;
        if (freeGbc && !HasMenu && !eraseMenu)
            single = rows.SingleOrDefault()?.PendingItem ?? throw new InvalidOperationException(
                ShellText("请添加待写入的游戏。", "Add a game to write."));
        return new(operation, IsGb ? hardware : ResolveWriteLayout(hardware), Profile, ActiveBurnPolicy!, HasMenu, rows,
            FontPath, GetSelectedGbcMenuLanguageMode(), menuSelection,
            freeGbc && HasMenu && rows.Count == 0, eraseMenu, single);
    }

    internal void InvalidateAfterFailedWrite()
    {
        // 实际写入可能只完成了一部分。保留本地文件，丢弃已失效的卡内地址和扫描结果。
        ForgetHardware();
    }

    internal void CompleteRtcBurnPostState()
    {
        ForgetHardware(resetProgrammer: false);
        ResetWorkspace(clearFixedSlots: false);
    }

    private WaterCartScanResult ClearOnDevice(WaterCartScanResult scan, ProgrammerKind kind, CancellationToken token)
    {
        bool clear = HasPendingGbaWorkspaceClear();
        if (!clear && !HasPendingGbaHeadRemoval()) throw new InvalidOperationException(ShellText("没有待清除的内容。", "Nothing to remove."));
        uint[] sectors = clear ? PendingGbaWorkspaceEraseSectors(scan) : [GbaWorkspaceClearPlan.PlanHeadErase(scan).Address];
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        EraseGbaWorkspaceSectors(protocol, kind, scan, sectors, UseDirectGbaWorkspaceErase(scan, Profile), token,
            operationTitle: clear ? null : ShellText("清除启动头", "Clear boot header"),
            markFirstSector: !clear);
        CompleteGbaRomProgress(protocol);
        return clear ? GbaWorkspaceClearPlan.BuildClearedScanResult(scan) : GbaWorkspaceClearPlan.BuildHeadRemovedScan(scan);
    }

    private WaterCartScanResult ProgramImage(WorkspaceWritePlan plan, ProgrammerKind kind, CancellationToken token)
    {
        var scan = plan.Layout;
        bool hasMenu = plan.HasMenu;
        if (hasMenu && HeadAtRisk) throw new InvalidOperationException(ShellText("请先确认原游戏的导出选择。", "Resolve the installed game export first."));
        byte[] image = BuildImage(scan, token);
        int sector = scan.Geometry.SectorSizeBytes;
        if (image.Length > scan.Geometry.DeviceSizeBytes || !hasMenu && image.Length > ChisFlash10Image.CapacityBytes)
            throw new InvalidDataException(T("client", "image_exceeds_nor", "Image exceeds NOR capacity."));
        token.ThrowIfCancellationRequested();
        var after = GbaScanAfterWrite(image, scan);
        var route = GbaNorBackends.ResolveImageRoute(plan.Policy, scan,
            isBeggar: kind == ProgrammerKind.BeggarLegacy, hasMenu: hasMenu);
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        if (route == GbaWriteRoute.Legacy)
        {
            WriteLegacyImage(protocol, image, scan, plan.Policy, token);
            return after;
        }

        IReadOnlyList<WaterNorWriteSegment> segments;
        if (hasMenu)
            segments = GbaCardWritePlan.Multicart(image, scan.Geometry.DeviceSizeBytes, sector);
        else
        {
            var sectorMap = NorSectorMap.FromGeometry(scan.Geometry, sector);
            int length = checked((int)sectorMap.AlignEndExclusive(0, image.Length));
            var aligned = new byte[length];
            image.CopyTo(aligned, 0);
            aligned.AsSpan(image.Length).Fill(0xff);
            segments = [new() { StartAddress = 0, Data = aligned, Label = "GBA ROM" }];
        }
        var clear = PendingGbaWorkspaceEraseSectors(scan, segments);
        if (!hasMenu && kind == ProgrammerKind.BeggarLegacy)
        {
            BeginMeasuredProgress(segments[0].Label,
                CountSegmentProgressWorkBytes(segments[0], scan.Geometry) + (long)clear.Length * sector,
                CountSegmentProgressUnits(segments[0], scan.Geometry) + clear.Length);
        }
        EraseGbaWorkspaceSectors(protocol, kind, scan, clear, UseDirectGbaWorkspaceErase(scan, plan.Profile), token);
        ProgramNorSegments(protocol, kind, scan.Geometry, segments, token, hasMenu ? plan.Policy : null, route);
        CompleteGbaRomProgress(protocol);
        return after;
    }

    // 分段写入保持每段一个阶段，批量扇区重写仍在同一阶段合并补丁。
    private void ExecuteNorStages(WaterDeviceProtocol protocol, GbaWriteRoute route, NorGeometryInfo geometry,
        IReadOnlyList<NorWriteStage> stages, bool originalBeggarWindow,
        int selectedBucket, bool emitLogs, CancellationToken cancellationToken)
    {
        var backend = GbaNorBackends.Create(protocol, geometry, route, GetEffectiveBufferWriteBytes(geometry),
            originalBeggarWindow: originalBeggarWindow, initialSelectedBucket: selectedBucket);
        var plan = new NorWritePlan(
            stages,
            new NorWriteOptions(
                SmartDiff: SmartDiffWriteEnabled,
                VerifyAfterWrite: VerifyAfterWriteEnabled,
                SkipBlankProgram: true));
        var callbacks = NorWriteCallbacks.Create(
            emitVerboseSectorLogs: emitLogs,
            beginPhase: (units, erasing, detail, totalBytes) =>
                BeginMeasuredProgressPhase(units, erasing, detail, totalBytes),
            advance: (bytesDelta, unitsDelta, detail) =>
                AdvanceMeasuredProgress(bytesDelta, unitsDelta, detail),
            startEraseTimer: StartLandscapeErase,
            finishEraseSector: FinishLandscapeErase,
            romTiming: protocol.RomTiming,
            log: AppendLog,
            logProgress: AppendProgressLog,
            formatPhaseDetail: BuildProgressDetailText);

        NorFlashWriteEngine.Execute(backend, plan, callbacks, cancellationToken, restoreBankOnExit: true);
    }

    private void WriteLegacyImage(WaterDeviceProtocol protocol, byte[] image, WaterCartScanResult scan, BurnPolicy policy, CancellationToken token)
    {
        var clear = PendingGbaWorkspaceEraseSectors(scan, [new WaterNorWriteSegment { Data = image }]);
        int sectorSize = ResolveGbaPpbSectorSizeBytes(scan);
        string label = workspaceRows.Count == 1 ? GetWorkspaceRowDisplayTitle(workspaceRows[0]) : "GBA ROM";
        void WriteWord(uint address, ushort word)
        {
            bool ok = policy.Engine == BurnEngine.LegacyGba
                ? protocol.TryWriteRom(address, BitConverter.GetBytes(word))
                : protocol.TryWriteGbaNorCommands([(address, word)], Timeout.Infinite);
            if (!ok) throw new IOException(protocol.DescribeLastAckFailure());
        }
        byte[] Read(uint address, int length)
        {
            var bytes = new byte[length];
            if (!protocol.TryReadRom(address, bytes)) throw new IOException(ShellText("读取 ROM 状态失败。", "ROM status read failed."));
            return bytes;
        }
        void Write(uint address, byte[] data, ushort buffer)
        {
            if (!protocol.TryProgramRom(address, data, buffer, Timeout.Infinite)) throw new IOException(protocol.DescribeLastAckFailure());
        }
        WriteLegacyGbaRomWithLogs(
            image,
            label,
            sectorSize,
            WriteWord,
            Read,
            Write,
            token,
            beforeErase: clear.Length == 0 ? null : () =>
                EraseGbaWorkspaceSectors(protocol, ProgrammerKind.BeggarLegacy, scan, clear, UseDirectGbaWorkspaceErase(scan, Profile), token),
            writeLayout: (scan.Geometry.DeviceSizeBytes, sectorSize, scan.Geometry.BufferWriteBytes));
    }

    internal void Maintain(Maintenance task, CancellationToken token)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        if (!CanMaintain(task, out string blocked))
            throw new InvalidOperationException(blocked);
        var scan = WritableScan();
        string name = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        if (task == Maintenance.RebuildMix)
        {
            var expected = RequireMix();
            using var io = new FcIo(this, name, token);
            io.EnsureNorPresent();
            mixSnapshot = FcCardEngine.RebuildConfiguration(io, expected, token, MixProgress);
            return;
        }
        if (task == Maintenance.UnlockPpb)
        {
            if (IsGb)
            {
                AppendLog(T("value", "unlock_ppb_start_gbc", "Start unlocking GBC PPB."));
            }
            else
            {
                int mask = ResolveGbaPpbChipMask(scan, kind);
                AppendLog(Tf("value", "unlock_ppb_start",
                    "Start unlocking PPB. Targets={0}, mask=0x{1:X}.",
                    CountPpbTargets(mask), mask));
            }
            try
            {
                if (IsGb) UnlockGbcPpbOnDevice(name, kind);
                else UnlockGba(scan, kind, ResolveGbaPpbChipMask(scan, kind));
                scan.IsWriteProtected = false;
                scan.WriteProtectionReason = "";
                AppendLog(T("value", "unlock_ppb_done", "PPB unlock completed."));
            }
            catch (Exception ex)
            {
                AppendLog(Tf("value", "unlock_ppb_failed", "PPB unlock failed: {0}", ex.Message));
                throw;
            }
            return;
        }
        if (task == Maintenance.EraseConfiguration)
        {
            if (IsSuperChisSession) { EraseSuperChisDirectoryOnDevice(token); return; }
            EraseHeadAreaOnDevice(name, kind, scan);
        }
        else
        {
            if (IsSuperChisSession) { EraseSuperChisEntireNorOnDevice(token); return; }
            var (_, targetMask, targetCount, capacityMiB) = ResolveEntireNorEraseTargets(scan);
            lastScannedPortName = string.Empty;
            AppendLog(Tf("log", "erase_entire_nor_start",
                "Start full NOR erase. Capacity={0} MiB, targets={1}, mask=0x{2:X}.",
                capacityMiB, targetCount, targetMask));
            try
            {
                if (IsGb) EraseEntireGbcNorOnDevice(name, kind, scan);
                else if (kind == ProgrammerKind.BeggarLegacy)
                    EraseEntireLegacyNorOnDevice(name, scan, targetCount);
                else
                {
                    if (!SkipPpbUnlockForPowerMeasurement) UnlockGba(scan, kind, targetMask);
#pragma warning disable CS0162
                    else AppendLog(T("log", "skip_ppb_unlock_power_test", "Skipping PPB unlock (power measurement mode)."));
#pragma warning restore CS0162
                    EraseEntireNorOnDevice(name, kind, scan, targetMask);
                }
                AppendLog(T("log", "erase_entire_nor_done", "Full NOR erase completed."));
                if (IsMix)
                    AppendLog(T("status", "erase_entire_nor_rescan_required", "Full NOR erase finished. Please re-analyze the cartridge."));
            }
            catch (Exception ex)
            {
                AbortMeasuredProgress();
                AppendLog(Tf("log", "erase_entire_nor_failed", "Full NOR erase failed: {0}", ex.Message));
                throw;
            }
        }
        ForgetHardware();
    }

    private void UnlockGba(WaterCartScanResult scan, ProgrammerKind kind, int mask)
    {
        int sector = ResolveGbaPpbSectorSizeBytes(scan);
        UnlockGbaPpbOnDevice(RequirePort(), kind, mask, sector, ResolveGbaPpbSectorsPerTarget(scan, kind, CountPpbTargets(mask), sector));
    }
}
