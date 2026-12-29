using System.Diagnostics;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>
/// 统一刷写引擎的可选进度/计时/日志回调（无 UI 依赖）。
/// </summary>
internal sealed class NorWriteCallbacks
{
    public bool EmitVerboseSectorLogs { get; init; }
    public Action<int, bool, string, long>? BeginPhase { get; init; }
    public Action<long, int, string?>? Advance { get; init; }
    public Func<long>? StartEraseTimer { get; init; }
    public Action<long, int>? FinishEraseSector { get; init; }
    public Action<long>? FinishEraseStage { get; init; }
    public Action<long, long, long>? FinishProgramStage { get; init; }
    public Action<long, int>? RecordSkippedImageBytes { get; init; }
    public Action<int>? RecordSkippedIdenticalSectors { get; init; }
    public Action<string>? Log { get; init; }
    public Action<string, string>? LogProgress { get; init; }
    public Func<string, string, string, string>? FormatPhaseDetail { get; init; }

    internal static NorWriteCallbacks Create(
        bool emitVerboseSectorLogs,
        Action<int, bool, string, long> beginPhase,
        Action<long, int, string?> advance,
        Func<long> startEraseTimer,
        Action<long, int> finishEraseSector,
        GbaRomTiming romTiming,
        Action<string> log,
        Action<string, string> logProgress,
        Func<string, string, string, string> formatPhaseDetail) => new()
    {
        EmitVerboseSectorLogs = emitVerboseSectorLogs,
        BeginPhase = beginPhase,
        Advance = advance,
        StartEraseTimer = startEraseTimer,
        FinishEraseSector = finishEraseSector,
        FinishEraseStage = romTiming.FinishErase,
        FinishProgramStage = romTiming.FinishProgram,
        RecordSkippedImageBytes = romTiming.RecordSkippedImageBytes,
        RecordSkippedIdenticalSectors = romTiming.RecordSkippedIdenticalSectors,
        Log = log,
        LogProgress = logProgress,
        FormatPhaseDetail = formatPhaseDetail,
    };
}

/// <summary>
/// 第 2 层（理解与调度层）—— 统一 NOR 刷写引擎。
/// 对每个有序 Stage 执行 5-Pass 流水线：
/// Pass 0: 按真实物理扇区表归并补丁（完整覆盖零拷贝、EraseOnly 零分配、局部 RMW 保留原快照）
/// Pass 1: 两级抽样差量分类（RMW 快照直接内存对比免重读；其余先读头 QuickProbeBytes 快筛，命中再整扇区确认）
/// Pass 2: 集中递增擦除物理扇区
/// Pass 3: 集中连续流式写入物理扇区
/// Pass 4: 可选写后校验（支持数据与 EraseOnly）+ 坏扇区定向重刷（计时与统计完整闭环）
/// </summary>
internal static class NorFlashWriteEngine
{
    private sealed class PlannedSector(
        NorPhysicalSector physical,
        ReadOnlyMemory<byte> targetData,
        byte[]? preReadChipData,
        string label,
        bool isEraseOnly)
    {
        public NorPhysicalSector Physical { get; } = physical;
        public ReadOnlyMemory<byte> TargetData { get; } = targetData;
        public byte[]? PreReadChipData { get; set; } = preReadChipData;
        public string Label { get; } = label;
        public bool IsEraseOnly { get; } = isEraseOnly;
        public NorSectorAction Action { get; set; } = NorSectorAction.EraseAndProgram;
    }

    internal static NorWriteReport Execute(
        INorFlashBackend backend,
        NorWritePlan plan,
        NorWriteCallbacks? callbacks = null,
        CancellationToken cancellationToken = default,
        bool restoreBankOnExit = true)
    {
        ValidatePlanBoundsAndAlignment(backend, plan);

        int totalSectors = 0;
        int skippedIdentical = 0;
        int skippedEraseBlank = 0;
        int erasedSectors = 0;
        int programmedSectors = 0;
        int verifiedSectors = 0;
        int retriedSectors = 0;
        long readBytes = 0;
        long imageBytes = 0;
        long programmedBytes = 0;

        try
        {
            for (int stageIdx = 0; stageIdx < plan.Stages.Count; stageIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stageReport = ExecuteStage(
                    backend,
                    plan.Stages[stageIdx],
                    stageIdx + 1,
                    plan.Stages.Count,
                    plan.Options,
                    callbacks,
                    cancellationToken);

                totalSectors += stageReport.TotalSectors;
                skippedIdentical += stageReport.SkippedIdenticalSectors;
                skippedEraseBlank += stageReport.SkippedEraseBlankSectors;
                erasedSectors += stageReport.ErasedSectors;
                programmedSectors += stageReport.ProgrammedSectors;
                verifiedSectors += stageReport.VerifiedSectors;
                retriedSectors += stageReport.RetriedSectors;
                readBytes += stageReport.ReadBytes;
                imageBytes += stageReport.ImageBytes;
                programmedBytes += stageReport.ProgrammedBytes;
            }
        }
        catch
        {
            if (restoreBankOnExit) backend.RestoreDefaultBank(throwOnFailure: false);
            throw;
        }

        if (restoreBankOnExit)
            backend.RestoreDefaultBank(throwOnFailure: true);

        return new NorWriteReport(
            totalSectors,
            skippedIdentical,
            skippedEraseBlank,
            erasedSectors,
            programmedSectors,
            verifiedSectors,
            retriedSectors,
            readBytes,
            imageBytes,
            programmedBytes);
    }

    private static void ValidatePlanBoundsAndAlignment(INorFlashBackend backend, NorWritePlan plan)
    {
        long limit = backend.AddressableLimitBytes;
        foreach (var stage in plan.Stages)
        {
            foreach (var patch in stage.Patches)
            {
                if (patch.Data.Length == 0) continue;
                long endExclusive = (long)patch.StartAddress + patch.Data.Length;
                if (limit > 0 && endExclusive > limit)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(plan),
                        $"Write range 0x{patch.StartAddress:X6}..0x{endExclusive - 1:X6} ({patch.Label ?? stage.Label}) exceeds backend addressable limit 0x{limit:X}.");
                }
                if (stage.EraseOnly && !backend.SectorMap.IsAlignedRange(patch.StartAddress, patch.Data.Length))
                {
                    throw new InvalidOperationException(ClientText.Tf(
                        "error",
                        "import_segment_alignment_invalid",
                        "Erase-only range {0} (0x{1:X6}, {2} B) is not aligned to physical NOR sectors.",
                        patch.Label ?? stage.Label, patch.StartAddress, patch.Data.Length));
                }
            }
        }
    }

    private static NorWriteReport ExecuteStage(
        INorFlashBackend backend,
        NorWriteStage stage,
        int stageNumber,
        int stageCount,
        NorWriteOptions options,
        NorWriteCallbacks? callbacks,
        CancellationToken cancellationToken)
    {
        int chunkSize = Math.Max(1, backend.PreferredChunkBytes);
        bool useDiff = options.SmartDiff && backend.SupportsSmartDiff;
        var sectors = BuildPlannedSectors(backend, stage, retainRmwSnapshot: useDiff, out long rmwReadBytes, cancellationToken);
        if (sectors.Count == 0)
            return new NorWriteReport(0, 0, 0, 0, 0, 0, 0, rmwReadBytes, 0, 0);

        long stageImageBytes = 0;
        foreach (var s in sectors) stageImageBytes += s.Physical.Size;
        long readBytes = rmwReadBytes;
        uint rangeStart = sectors[0].Physical.Offset;
        uint rangeEnd = (uint)(sectors[^1].Physical.EndExclusive - 1);

        if (callbacks?.EmitVerboseSectorLogs != true)
        {
            callbacks?.Log?.Invoke(ClientText.Tf(
                "log",
                stage.EraseOnly ? "erase_segment_begin" : "program_segment_begin",
                stage.EraseOnly
                    ? "Erase segment {0}/{1}: {2} | 0x{3:X6}-0x{4:X6} | {5} sector(s)"
                    : "Program segment {0}/{1}: {2} | 0x{3:X6}-0x{4:X6} | {5} sector(s)",
                stageNumber, stageCount, stage.Label, rangeStart, rangeEnd, sectors.Count));
        }

        // Pass 1：两级抽样差量分类
        int skippedIdentical = 0;
        int skippedEraseBlank = 0;
        if (useDiff)
        {
            string checkDetail = FormatPhase(callbacks, stage.Label, "progress_phase_check", "Check");
            int totalCheckChunks = sectors.Sum(s => Math.Max(1, (s.Physical.Size + chunkSize - 1) / chunkSize));
            callbacks?.BeginPhase?.Invoke(totalCheckChunks, false, checkDetail, stageImageBytes);

            byte[]? probeBuffer = null;
            byte[]? tailBuffer = null;

            foreach (var sector in sectors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int sectorSize = sector.Physical.Size;
                int sectorChunks = Math.Max(1, (sectorSize + chunkSize - 1) / chunkSize);
                bool targetAllFf = sector.IsEraseOnly || IsAllBytes(sector.TargetData.Span, 0xFF);

                if (sector.PreReadChipData is { } preRead)
                {
                    // RMW 已读过整物理扇区，直接内存比较（0 重复读）。
                    sector.Action = ClassifyFromFullCompare(preRead, sector.TargetData.Span, sector.IsEraseOnly, targetAllFf, options.SkipBlankProgram);
                    sector.PreReadChipData = null;
                    callbacks?.Advance?.Invoke(sectorSize, sectorChunks, checkDetail);
                }
                else
                {
                    int probeLen = Math.Clamp(options.QuickProbeBytes, 1, sectorSize);
                    if (probeBuffer is null || probeBuffer.Length != probeLen)
                        probeBuffer = new byte[probeLen];

                    int reportedBytes = 0;
                    int reportedChunks = 0;
                    backend.Read(
                        sector.Physical.Offset,
                        probeBuffer,
                        onChunkRead: b =>
                        {
                            reportedBytes += b;
                            int c = Math.Max(1, (b + chunkSize - 1) / chunkSize);
                            reportedChunks += c;
                            callbacks?.Advance?.Invoke(b, c, checkDetail);
                        },
                        cancellationToken);
                    readBytes += probeLen;

                    bool headAllFf = IsAllBytes(probeBuffer, 0xFF);
                    bool headMatches = !sector.IsEraseOnly && probeBuffer.AsSpan().SequenceEqual(sector.TargetData.Span[..probeLen]);

                    if (!headAllFf && !headMatches)
                    {
                        // 一级快筛否决：不读剩余扇区，直接擦写。
                        sector.Action = (sector.IsEraseOnly || (targetAllFf && options.SkipBlankProgram))
                            ? NorSectorAction.EraseOnly
                            : NorSectorAction.EraseAndProgram;
                    }
                    else
                    {
                        bool tailAllFf = true;
                        bool tailMatches = !sector.IsEraseOnly;
                        int tailLen = sectorSize - probeLen;
                        if (tailLen > 0)
                        {
                            if (tailBuffer is null || tailBuffer.Length != tailLen)
                                tailBuffer = new byte[tailLen];

                            backend.Read(
                                sector.Physical.Offset + (uint)probeLen,
                                tailBuffer,
                                onChunkRead: b =>
                                {
                                    reportedBytes += b;
                                    int c = Math.Max(1, (b + chunkSize - 1) / chunkSize);
                                    reportedChunks += c;
                                    callbacks?.Advance?.Invoke(b, c, checkDetail);
                                },
                                cancellationToken);
                            readBytes += tailLen;
                            tailAllFf = IsAllBytes(tailBuffer, 0xFF);
                            if (!sector.IsEraseOnly)
                                tailMatches = tailBuffer.AsSpan().SequenceEqual(sector.TargetData.Span[probeLen..]);
                        }

                        bool chipAllFf = headAllFf && tailAllFf;
                        bool chipMatches = !sector.IsEraseOnly && headMatches && tailMatches;
                        sector.Action = ClassifyFromFlags(chipAllFf, chipMatches, sector.IsEraseOnly, targetAllFf, options.SkipBlankProgram);
                    }

                    // 快筛提前退出时补齐本扇区逻辑进度差额。
                    int remainBytes = Math.Max(0, sectorSize - reportedBytes);
                    int remainChunks = Math.Max(0, sectorChunks - reportedChunks);
                    if (remainBytes > 0 || remainChunks > 0)
                        callbacks?.Advance?.Invoke(remainBytes, remainChunks, checkDetail);
                }

                if (sector.Action == NorSectorAction.SkipIdentical) skippedIdentical++;
                else if (sector.Action == NorSectorAction.ProgramOnly) skippedEraseBlank++;
            }

            if (skippedIdentical > 0 || skippedEraseBlank > 0)
            {
                int needErase = sectors.Count(s => s.Action is NorSectorAction.EraseOnly or NorSectorAction.EraseAndProgram);
                int needWrite = sectors.Count(s => s.Action is NorSectorAction.ProgramOnly or NorSectorAction.EraseAndProgram);
                callbacks?.Log?.Invoke(ClientText.Tf(
                    "log",
                    "smart_diff_stage_summary",
                    "Smart diff | {0}: skipped {1} identical, {2} already blank (erase {3}, write {4}).",
                    stage.Label, skippedIdentical, skippedEraseBlank, needErase, needWrite));
            }
        }
        else
        {
            foreach (var sector in sectors)
            {
                bool targetAllFf = sector.IsEraseOnly || IsAllBytes(sector.TargetData.Span, 0xFF);
                sector.Action = (sector.IsEraseOnly || (targetAllFf && options.SkipBlankProgram))
                    ? NorSectorAction.EraseOnly
                    : NorSectorAction.EraseAndProgram;
            }
        }

        if (skippedIdentical > 0)
            callbacks?.RecordSkippedIdenticalSectors?.Invoke(skippedIdentical);

        // Pass 2：集中擦除（按物理地址递增）
        var toErase = sectors.Where(s => s.Action is NorSectorAction.EraseOnly or NorSectorAction.EraseAndProgram).ToList();
        var toProgram = sectors.Where(s => s.Action is NorSectorAction.ProgramOnly or NorSectorAction.EraseAndProgram).ToList();
        int erasedCount = 0;
        int programmedCount = 0;
        long programmedBytes = 0;

        if (toErase.Count > 0)
        {
            long totalEraseBytes = 0;
            foreach (var s in toErase) totalEraseBytes += s.Physical.Size;
            string eraseDetail = FormatPhase(callbacks, stage.Label, "progress_phase_erase", "Erase");
            callbacks?.BeginPhase?.Invoke(toErase.Count, true, eraseDetail, totalEraseBytes);
            if (!stage.EraseOnly && callbacks?.EmitVerboseSectorLogs != true)
            {
                callbacks?.Log?.Invoke(ClientText.Tf(
                    "log",
                    "program_segment_erase_prepare",
                    "Erase-before-write: {0} | {1} sector(s)",
                    stage.Label, toErase.Count));
            }

            long eraseStageStart = Stopwatch.GetTimestamp();
            string eraseLogKey = $"stage:{stageNumber}:erase";
            for (int i = 0; i < toErase.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sector = toErase[i];
                if (callbacks?.EmitVerboseSectorLogs == true)
                {
                    callbacks.Log?.Invoke(ClientText.Tf("log", "erase_sector", "Erase {0}: 0x{1:X6}", sector.Label, sector.Physical.Offset));
                }
                else if (ShouldLogSample(i, toErase.Count))
                {
                    callbacks?.LogProgress?.Invoke(eraseLogKey, ClientText.Tf(
                        "log", "erase_segment_progress", "  erase {0}: sector {1}/{2}",
                        stage.Label, i + 1, toErase.Count));
                }

                long eraseStart = callbacks?.StartEraseTimer?.Invoke() ?? Stopwatch.GetTimestamp();
                backend.EraseSector(sector.Physical.Offset, sector.Physical.Size, cancellationToken);
                callbacks?.FinishEraseSector?.Invoke(eraseStart, sector.Physical.Size);
                erasedCount++;
                callbacks?.Advance?.Invoke(sector.Physical.Size, 1,
                    callbacks?.EmitVerboseSectorLogs == true
                        ? FormatPhase(callbacks, sector.Label, "progress_phase_erase", "Erase")
                        : eraseDetail);
            }
            callbacks?.FinishEraseStage?.Invoke(eraseStageStart);
        }

        // Pass 3：集中连续流式写入（按物理地址递增）
        if (toProgram.Count > 0)
        {
            long totalWriteBytes = 0;
            int totalWriteChunks = 0;
            foreach (var sector in toProgram)
            {
                totalWriteBytes += sector.TargetData.Length;
                totalWriteChunks += Math.Max(1, (sector.TargetData.Length + chunkSize - 1) / chunkSize);
            }

            string writeDetail = FormatPhase(callbacks, stage.Label, "progress_phase_write", "Write");
            callbacks?.BeginPhase?.Invoke(totalWriteChunks, false, writeDetail, totalWriteBytes);
            long writeStageStart = Stopwatch.GetTimestamp();
            string writeLogKey = $"stage:{stageNumber}:write";

            for (int i = 0; i < toProgram.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sector = toProgram[i];
                string itemDetail = callbacks?.EmitVerboseSectorLogs == true
                    ? FormatPhase(callbacks, sector.Label, "progress_phase_write", "Write")
                    : writeDetail;

                if (callbacks?.EmitVerboseSectorLogs == true)
                {
                    callbacks.Log?.Invoke(ClientText.Tf("log", "write_sector", "Write {0}: 0x{1:X6}", sector.Label, sector.Physical.Offset));
                }
                else if (ShouldLogSample(i, toProgram.Count))
                {
                    callbacks?.LogProgress?.Invoke(writeLogKey, ClientText.Tf(
                        "log", "program_segment_progress", "  {0}: sector {1}/{2}",
                        stage.Label, i + 1, toProgram.Count));
                }

                backend.ProgramSector(
                    sector.Physical.Offset,
                    sector.TargetData.Span,
                    chunkBytes => callbacks?.Advance?.Invoke(chunkBytes, 1, itemDetail),
                    cancellationToken);
                programmedCount++;
                programmedBytes += sector.TargetData.Length;
            }
            callbacks?.FinishProgramStage?.Invoke(writeStageStart, stageImageBytes, programmedBytes);
        }
        else if (!stage.EraseOnly)
        {
            if (callbacks?.EmitVerboseSectorLogs == true)
            {
                foreach (var sector in sectors)
                {
                    if (sector.Action == NorSectorAction.EraseOnly)
                        callbacks.Log?.Invoke(ClientText.Tf("log", "skip_blank_sector",
                            "Skip programming blank {0}: 0x{1:X6}", sector.Label, sector.Physical.Offset));
                }
            }
            callbacks?.RecordSkippedImageBytes?.Invoke(stageImageBytes, 0);
        }

        // Pass 4：可选写后核验（覆盖数据写入与 EraseOnly 擦空确认）+ 坏扇区定向重刷
        int verifiedCount = 0;
        int retriedCount = 0;
        if (options.VerifyAfterWrite && backend.SupportsReadbackVerify)
        {
            var verifyTargets = sectors.Where(s => s.Action != NorSectorAction.SkipIdentical).ToList();
            if (verifyTargets.Count > 0)
            {
                int maxAttempts = 1 + Math.Max(0, options.MaxVerifyRetries);
                byte[]? readback = null;
                string verifyDetail = FormatPhase(callbacks, stage.Label, "progress_phase_verify", "Verify");
                callbacks?.Log?.Invoke(ClientText.Tf("log", "verify_stage_begin",
                    "Verifying {0}: {1} sector(s)...", stage.Label, verifyTargets.Count));

                var pending = verifyTargets;
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    long totalVerifyBytes = 0;
                    int totalVerifyChunks = 0;
                    foreach (var s in pending)
                    {
                        totalVerifyBytes += s.Physical.Size;
                        totalVerifyChunks += Math.Max(1, (s.Physical.Size + chunkSize - 1) / chunkSize);
                    }
                    callbacks?.BeginPhase?.Invoke(totalVerifyChunks, false, verifyDetail, totalVerifyBytes);

                    List<(PlannedSector Sector, int Offset, byte Expected, byte Actual)> bad = [];
                    foreach (var sector in pending)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int size = sector.Physical.Size;
                        if (readback is null || readback.Length != size)
                            readback = new byte[size];

                        backend.Read(
                            sector.Physical.Offset,
                            readback,
                            onChunkRead: b => callbacks?.Advance?.Invoke(b, Math.Max(1, (b + chunkSize - 1) / chunkSize), verifyDetail),
                            cancellationToken);
                        readBytes += size;

                        int diffOffset = sector.IsEraseOnly
                            ? FindFirstNonByte(readback, 0xFF)
                            : FindFirstMismatch(sector.TargetData.Span, readback);
                        if (diffOffset >= 0)
                        {
                            byte expected = sector.IsEraseOnly ? (byte)0xFF : sector.TargetData.Span[diffOffset];
                            bad.Add((sector, diffOffset, expected, readback[diffOffset]));
                        }
                        else
                        {
                            verifiedCount++;
                        }
                    }

                    if (bad.Count == 0)
                    {
                        callbacks?.Log?.Invoke(ClientText.Tf("log", "verify_stage_passed",
                            "Verification passed | {0}: {1} sector(s) OK.", stage.Label, verifyTargets.Count));
                        break;
                    }

                    if (attempt >= maxAttempts)
                    {
                        var first = bad[0];
                        throw new IOException(ClientText.Tf("error", "verify_sector_mismatch",
                            "Verify failed at 0x{0:X6} ({1}, offset +0x{2:X}): expected 0x{3:X2}, read 0x{4:X2} ({5} bad sector(s)).",
                            first.Sector.Physical.Offset + (uint)first.Offset,
                            first.Sector.Label,
                            first.Offset,
                            first.Expected,
                            first.Actual,
                            bad.Count));
                    }

                    callbacks?.Log?.Invoke(ClientText.Tf("log", "verify_stage_retry",
                        "Verify found {0} mismatched sector(s) in {1}; rewriting bad sectors (attempt {2}/{3}).",
                        bad.Count, stage.Label, attempt + 1, maxAttempts));

                    long retryEraseBytes = 0;
                    foreach (var b in bad) retryEraseBytes += b.Sector.Physical.Size;
                    string retryEraseDetail = FormatPhase(callbacks, stage.Label, "progress_phase_erase", "Erase");
                    callbacks?.BeginPhase?.Invoke(bad.Count, true, retryEraseDetail, retryEraseBytes);
                    long retryEraseStageStart = Stopwatch.GetTimestamp();
                    foreach (var (sector, _, _, _) in bad)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        long eraseStart = callbacks?.StartEraseTimer?.Invoke() ?? Stopwatch.GetTimestamp();
                        backend.EraseSector(sector.Physical.Offset, sector.Physical.Size, cancellationToken);
                        callbacks?.FinishEraseSector?.Invoke(eraseStart, sector.Physical.Size);
                        erasedCount++;
                        callbacks?.Advance?.Invoke(sector.Physical.Size, 1, retryEraseDetail);
                    }
                    callbacks?.FinishEraseStage?.Invoke(retryEraseStageStart);

                    var retryWriteList = bad
                        .Where(b => !b.Sector.IsEraseOnly && !(options.SkipBlankProgram && IsAllBytes(b.Sector.TargetData.Span, 0xFF)))
                        .ToList();
                    if (retryWriteList.Count > 0)
                    {
                        long retryBytes = 0;
                        int retryChunks = 0;
                        foreach (var b in retryWriteList)
                        {
                            retryBytes += b.Sector.TargetData.Length;
                            retryChunks += Math.Max(1, (b.Sector.TargetData.Length + chunkSize - 1) / chunkSize);
                        }
                        string retryWriteDetail = FormatPhase(callbacks, stage.Label, "progress_phase_write", "Write");
                        callbacks?.BeginPhase?.Invoke(retryChunks, false, retryWriteDetail, retryBytes);
                        long retryWriteStageStart = Stopwatch.GetTimestamp();
                        long retryProgrammedBytes = 0;
                        foreach (var (sector, _, _, _) in retryWriteList)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            backend.ProgramSector(
                                sector.Physical.Offset,
                                sector.TargetData.Span,
                                chunkBytes => callbacks?.Advance?.Invoke(chunkBytes, 1, retryWriteDetail),
                                cancellationToken);
                            programmedCount++;
                            programmedBytes += sector.TargetData.Length;
                            retryProgrammedBytes += sector.TargetData.Length;
                        }
                        callbacks?.FinishProgramStage?.Invoke(retryWriteStageStart, 0, retryProgrammedBytes);
                    }

                    retriedCount += bad.Count;
                    pending = bad.Select(b => b.Sector).ToList();
                }
            }
        }

        return new NorWriteReport(
            sectors.Count,
            skippedIdentical,
            skippedEraseBlank,
            erasedCount,
            programmedCount,
            verifiedCount,
            retriedCount,
            readBytes,
            stageImageBytes,
            programmedBytes);
    }

    private static NorSectorAction ClassifyFromFullCompare(
        ReadOnlySpan<byte> chipData,
        ReadOnlySpan<byte> targetData,
        bool isEraseOnly,
        bool targetAllFf,
        bool skipBlankProgram)
    {
        bool chipAllFf = IsAllBytes(chipData, 0xFF);
        bool chipMatches = !isEraseOnly && chipData.SequenceEqual(targetData);
        return ClassifyFromFlags(chipAllFf, chipMatches, isEraseOnly, targetAllFf, skipBlankProgram);
    }

    private static NorSectorAction ClassifyFromFlags(
        bool chipAllFf,
        bool chipMatches,
        bool isEraseOnly,
        bool targetAllFf,
        bool skipBlankProgram)
    {
        if (isEraseOnly)
            return chipAllFf ? NorSectorAction.SkipIdentical : NorSectorAction.EraseOnly;
        if (chipMatches)
            return NorSectorAction.SkipIdentical;
        if (chipAllFf)
            return targetAllFf && skipBlankProgram ? NorSectorAction.SkipIdentical : NorSectorAction.ProgramOnly;
        if (targetAllFf && skipBlankProgram)
            return NorSectorAction.EraseOnly;
        return NorSectorAction.EraseAndProgram;
    }

    private static List<PlannedSector> BuildPlannedSectors(
        INorFlashBackend backend,
        NorWriteStage stage,
        bool retainRmwSnapshot,
        out long rmwReadBytes,
        CancellationToken cancellationToken)
    {
        rmwReadBytes = 0;
        var grouped = new SortedDictionary<uint, (NorPhysicalSector Physical, List<(int Offset, ReadOnlyMemory<byte> Data, string Label)> Pieces)>();

        foreach (var patch in stage.Patches)
        {
            if (patch.Data.Length == 0) continue;
            string label = string.IsNullOrWhiteSpace(patch.Label) ? stage.Label : patch.Label!;
            var covering = backend.SectorMap.GetCoveringSectors(patch.StartAddress, patch.Data.Length);
            long patchEnd = (long)patch.StartAddress + patch.Data.Length;
            foreach (var phys in covering)
            {
                long overlapStart = Math.Max(phys.Offset, patch.StartAddress);
                long overlapEnd = Math.Min(phys.EndExclusive, patchEnd);
                int sliceOffset = (int)(overlapStart - patch.StartAddress);
                int sliceLength = (int)(overlapEnd - overlapStart);
                int sectorOffset = (int)(overlapStart - phys.Offset);

                if (!grouped.TryGetValue(phys.Offset, out var entry))
                {
                    entry = (phys, []);
                    grouped[phys.Offset] = entry;
                }
                entry.Pieces.Add((sectorOffset, patch.Data.Slice(sliceOffset, sliceLength), label));
            }
        }

        var result = new List<PlannedSector>(grouped.Count);
        foreach (var (_, (phys, pieces)) in grouped)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stage.EraseOnly)
            {
                // 纯擦除零内存分配。
                result.Add(new PlannedSector(phys, ReadOnlyMemory<byte>.Empty, null, pieces[0].Label, isEraseOnly: true));
                continue;
            }

            if (pieces.Count == 1 && pieces[0].Offset == 0 && pieces[0].Data.Length == phys.Size)
            {
                // 单个补丁完整覆盖整个物理扇区：零拷贝直接切片引用。
                result.Add(new PlannedSector(phys, pieces[0].Data, null, pieces[0].Label, isEraseOnly: false));
                continue;
            }

            int covered = ComputeFullCoverage(pieces);
            if (covered == phys.Size)
            {
                byte[] merged = new byte[phys.Size];
                foreach (var piece in pieces)
                    piece.Data.Span.CopyTo(merged.AsSpan(piece.Offset, piece.Data.Length));
                result.Add(new PlannedSector(phys, merged, null, pieces[0].Label, isEraseOnly: false));
            }
            else
            {
                // 局部 RMW：读取一次物理扇区；开启差量时保留原快照避免 Pass 1 重复读卡。
                byte[] original = new byte[phys.Size];
                backend.Read(phys.Offset, original, cancellationToken: cancellationToken);
                rmwReadBytes += phys.Size;

                byte[] merged = retainRmwSnapshot ? (byte[])original.Clone() : original;
                foreach (var piece in pieces)
                    piece.Data.Span.CopyTo(merged.AsSpan(piece.Offset, piece.Data.Length));

                result.Add(new PlannedSector(
                    phys,
                    merged,
                    retainRmwSnapshot ? original : null,
                    pieces[0].Label,
                    isEraseOnly: false));
            }
        }

        return result;
    }

    private static int ComputeFullCoverage(List<(int Offset, ReadOnlyMemory<byte> Data, string Label)> pieces)
    {
        int covered = 0;
        foreach (var piece in pieces.OrderBy(p => p.Offset))
        {
            if (piece.Offset > covered) break;
            covered = Math.Max(covered, piece.Offset + piece.Data.Length);
        }
        return covered;
    }

    private static string FormatPhase(NorWriteCallbacks? callbacks, string label, string key, string fallback) =>
        callbacks?.FormatPhaseDetail?.Invoke(label, key, fallback) ?? $"{fallback} | {label}";

    private static bool ShouldLogSample(int index, int total) =>
        total <= 4 || index == 0 || index == total - 1 || (index + 1) % 8 == 0;

    private static int FindFirstMismatch(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        int len = Math.Min(expected.Length, actual.Length);
        for (int i = 0; i < len; i++)
            if (expected[i] != actual[i]) return i;
        return expected.Length == actual.Length ? -1 : len;
    }

    private static int FindFirstNonByte(ReadOnlySpan<byte> data, byte expected) =>
        data.IndexOfAnyExcept(expected);

    private static bool IsAllBytes(ReadOnlySpan<byte> data, byte value) =>
        data.IndexOfAnyExcept(value) < 0;
}
