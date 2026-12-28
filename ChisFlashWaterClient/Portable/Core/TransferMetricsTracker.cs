using System.Diagnostics;
using System.Globalization;

namespace ChisFlashWaterClient;

internal readonly record struct TransferMetricsSnapshot(
    long OperationId,
    bool IsRunning,
    bool IsCompleted,
    string Stage,
    double? Percent,
    long TransferredBytes,
    TimeSpan Elapsed,
    double? InstantBytesPerSecond,
    long PhaseTotalBytes,
    long PhaseCompletedBytes,
    int PhaseTotalUnits,
    int PhaseCompletedUnits,
    long ErasedBytes,
    double EraseSeconds,
    long RomImageBytes,
    long RomProgrammedBytes,
    TimeSpan RomEraseElapsed,
    TimeSpan RomProgramElapsed)
{
    public double EraseSpeedMiBPerSec =>
        EraseSeconds > 0 && ErasedBytes > 0 ? ErasedBytes / EraseSeconds / 1048576.0 : 0;

    public double PureProgramBytesPerSecond =>
        RomProgrammedBytes > 0 && RomProgramElapsed.TotalSeconds >= 0.001
            ? RomProgrammedBytes / RomProgramElapsed.TotalSeconds
            : 0;
}

/// <summary>
/// 纯统计与进度状态机（无 UI 与本地化依赖）。
/// 明确区分四种字节口径：
/// 1) TransferredBytes：协议传输字节；
/// 2) PhaseCompletedBytes / PhaseTotalBytes：当前阶段逻辑进度字节；
/// 3) RomImageBytes：镜像覆盖范围字节；
/// 4) RomProgrammedBytes：实际写入 NOR 的字节（不含跳空的 0xFF）。
/// </summary>
internal sealed class TransferMetricsTracker
{
    private const long SpeedWindowMs = 1200;
    private const double MinSpeedSpanSeconds = 0.25;

    private readonly Func<long> timestampProvider;
    private readonly long timestampFrequency;
    private readonly Queue<(long TimestampMs, int Bytes)> speedWindow = new();
    private readonly object sync = new();

    private long operationId;
    private bool isRunning;
    private bool isCompleted;
    private long operationStartTick;
    private long operationElapsedTicks;

    private long transferredBytes;
    private long speedWindowBytes;
    private long windowOriginMs;
    private bool hasWindowOrigin;
    private long lastTransferMs;

    private bool inErasePhase;
    private string stage = "";
    private long phaseTotalBytes;
    private long phaseCompletedBytes;
    private int phaseTotalUnits;
    private int phaseCompletedUnits;

    private long erasedBytes;
    private double eraseSeconds;
    private long romImageBytes;
    private long romProgrammedBytes;
    private TimeSpan romEraseElapsed;
    private TimeSpan romProgramElapsed;

    internal TransferMetricsTracker(Func<long>? timestampProvider = null, long? timestampFrequency = null)
    {
        this.timestampProvider = timestampProvider ?? Stopwatch.GetTimestamp;
        this.timestampFrequency = timestampFrequency ?? Stopwatch.Frequency;
    }

    internal long OperationId { get { lock (sync) return operationId; } }
    internal long TransferredBytes { get { lock (sync) return transferredBytes; } }
    internal TimeSpan Elapsed { get { lock (sync) return GetElapsedLocked(timestampProvider()); } }
    internal double EraseSpeedMiBPerSec { get { lock (sync) return eraseSeconds > 0 && erasedBytes > 0 ? erasedBytes / eraseSeconds / 1048576.0 : 0; } }
    internal TimeSpan RomEraseElapsed { get { lock (sync) return romEraseElapsed; } }
    internal TimeSpan RomProgramElapsed { get { lock (sync) return romProgramElapsed; } }
    internal long RomImageBytes { get { lock (sync) return romImageBytes; } }
    internal long RomProgrammedBytes { get { lock (sync) return romProgrammedBytes; } }
    internal double PureProgramBytesPerSecond
    {
        get
        {
            lock (sync)
            {
                return romProgrammedBytes > 0 && romProgramElapsed.TotalSeconds >= 0.001
                    ? romProgrammedBytes / romProgramElapsed.TotalSeconds
                    : 0;
            }
        }
    }

    internal long BeginOperation()
    {
        lock (sync)
        {
            operationId++;
            isRunning = true;
            isCompleted = false;
            operationStartTick = timestampProvider();
            operationElapsedTicks = 0;

            transferredBytes = 0;
            ResetSpeedWindowLocked(0, hasOrigin: true);

            inErasePhase = false;
            stage = "";
            phaseTotalBytes = 0;
            phaseCompletedBytes = 0;
            phaseTotalUnits = 0;
            phaseCompletedUnits = 0;

            erasedBytes = 0;
            eraseSeconds = 0;
            romImageBytes = 0;
            romProgrammedBytes = 0;
            romEraseElapsed = TimeSpan.Zero;
            romProgramElapsed = TimeSpan.Zero;
            return operationId;
        }
    }

    internal void BeginPhase(int totalUnits, bool erasing, string detailText, long totalBytes = 0, int completedUnits = 0)
    {
        lock (sync)
        {
            long nowMs = GetElapsedMsLocked(timestampProvider());
            string nextStage = detailText ?? "";
            bool phaseChanged = inErasePhase != erasing ||
                (!erasing && !string.Equals(stage, nextStage, StringComparison.Ordinal));
            if (phaseChanged)
                ResetSpeedWindowLocked(nowMs, hasOrigin: isRunning);

            inErasePhase = erasing;
            isCompleted = false;
            stage = nextStage;
            phaseTotalUnits = Math.Max(0, totalUnits);
            phaseCompletedUnits = phaseTotalUnits > 0 ? Math.Clamp(completedUnits, 0, phaseTotalUnits) : 0;
            phaseTotalBytes = Math.Max(0, totalBytes);
            phaseCompletedBytes = 0;
        }
    }

    internal void UpdateStage(string detailText)
    {
        lock (sync)
        {
            if (!string.IsNullOrWhiteSpace(detailText))
                stage = detailText;
        }
    }

    internal void Advance(long completedBytesDelta, int completedUnitsDelta, string? detailText = null)
    {
        lock (sync)
        {
            if (completedBytesDelta > 0 && phaseTotalBytes > 0)
                phaseCompletedBytes = Math.Min(phaseTotalBytes, phaseCompletedBytes + completedBytesDelta);
            if (completedUnitsDelta > 0)
            {
                phaseCompletedUnits = phaseTotalUnits > 0
                    ? Math.Min(phaseTotalUnits, phaseCompletedUnits + completedUnitsDelta)
                    : phaseCompletedUnits + completedUnitsDelta;
            }
            if (!string.IsNullOrWhiteSpace(detailText))
                stage = detailText;
        }
    }

    internal void ReportTransferredBytes(int count)
    {
        if (count <= 0) return;
        lock (sync)
        {
            transferredBytes += count;
            if (!isRunning) return;
            long nowMs = GetElapsedMsLocked(timestampProvider());
            if (!hasWindowOrigin)
            {
                windowOriginMs = nowMs;
                hasWindowOrigin = true;
            }
            speedWindow.Enqueue((nowMs, count));
            speedWindowBytes += count;
            lastTransferMs = nowMs;
        }
    }

    internal void RecordErase(long startTimestamp, int bytes)
    {
        long now = timestampProvider();
        double seconds = Math.Max(0, (double)(now - startTimestamp) / timestampFrequency);
        lock (sync)
        {
            if (bytes > 0) erasedBytes += bytes;
            if (seconds > 0) eraseSeconds += seconds;
        }
    }

    internal void RecordEraseDuration(TimeSpan duration, long bytes)
    {
        lock (sync)
        {
            if (bytes > 0) erasedBytes += bytes;
            if (duration > TimeSpan.Zero) eraseSeconds += duration.TotalSeconds;
        }
    }

    internal void RecordRomTransfer(long imageBytes, long programmedBytes, TimeSpan erase, TimeSpan program)
    {
        lock (sync)
        {
            if (imageBytes > 0) romImageBytes += imageBytes;
            if (programmedBytes > 0) romProgrammedBytes += programmedBytes;
            if (erase > TimeSpan.Zero) romEraseElapsed += erase;
            if (program > TimeSpan.Zero) romProgramElapsed += program;
        }
    }

    internal void Complete(string? summaryTitle = null)
    {
        lock (sync)
        {
            if (!string.IsNullOrWhiteSpace(summaryTitle))
                stage = summaryTitle;
            if (isRunning)
                operationElapsedTicks = Math.Max(0, timestampProvider() - operationStartTick);
            isCompleted = true;
        }
    }

    internal void Abort()
    {
        lock (sync)
        {
            if (isRunning)
                operationElapsedTicks = Math.Max(0, timestampProvider() - operationStartTick);
            isRunning = false;
            isCompleted = false;
            inErasePhase = false;
            stage = "";
            phaseTotalBytes = 0;
            phaseCompletedBytes = 0;
            phaseTotalUnits = 0;
            phaseCompletedUnits = 0;
            ResetSpeedWindowLocked(0, hasOrigin: false);
        }
    }

    internal TransferMetricsSnapshot CaptureSnapshot()
    {
        lock (sync)
        {
            long nowTick = timestampProvider();
            TimeSpan elapsed = GetElapsedLocked(nowTick);
            long nowMs = (long)elapsed.TotalMilliseconds;
            double? percent = ComputePercentLocked();
            double? instantBps = ComputeInstantBytesPerSecondLocked(nowMs);
            return new TransferMetricsSnapshot(
                OperationId: operationId,
                IsRunning: isRunning,
                IsCompleted: isCompleted,
                Stage: stage,
                Percent: percent,
                TransferredBytes: transferredBytes,
                Elapsed: elapsed,
                InstantBytesPerSecond: instantBps,
                PhaseTotalBytes: phaseTotalBytes,
                PhaseCompletedBytes: phaseCompletedBytes,
                PhaseTotalUnits: phaseTotalUnits,
                PhaseCompletedUnits: phaseCompletedUnits,
                ErasedBytes: erasedBytes,
                EraseSeconds: eraseSeconds,
                RomImageBytes: romImageBytes,
                RomProgrammedBytes: romProgrammedBytes,
                RomEraseElapsed: romEraseElapsed,
                RomProgramElapsed: romProgramElapsed);
        }
    }

    internal static string FormatThroughput(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0 || double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond))
            return "";
        return bytesPerSecond >= 1048576.0
            ? string.Format(CultureInfo.InvariantCulture, "{0:F2} MiB/s", bytesPerSecond / 1048576.0)
            : string.Format(CultureInfo.InvariantCulture, "{0:F1} KiB/s", bytesPerSecond / 1024.0);
    }

    internal static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return elapsed.TotalHours >= 1.0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}:{2:D2}", (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}", elapsed.Minutes, elapsed.Seconds);
    }

    private TimeSpan GetElapsedLocked(long nowTick)
    {
        long ticks = isRunning && !isCompleted
            ? Math.Max(0, nowTick - operationStartTick)
            : operationElapsedTicks;
        if (ticks <= 0) return TimeSpan.Zero;
        return TimeSpan.FromSeconds((double)ticks / timestampFrequency);
    }

    private long GetElapsedMsLocked(long nowTick) =>
        (long)GetElapsedLocked(nowTick).TotalMilliseconds;

    private void ResetSpeedWindowLocked(long originMs, bool hasOrigin)
    {
        speedWindow.Clear();
        speedWindowBytes = 0;
        windowOriginMs = originMs;
        hasWindowOrigin = hasOrigin;
        lastTransferMs = originMs;
    }

    private double? ComputePercentLocked()
    {
        if (isCompleted) return 100.0;
        if (phaseTotalBytes > 0 && phaseCompletedBytes > 0)
            return Math.Clamp(100.0 * phaseCompletedBytes / phaseTotalBytes, 0, 100);
        if (phaseTotalUnits > 0)
            return Math.Clamp(100.0 * phaseCompletedUnits / phaseTotalUnits, 0, 100);
        return null;
    }

    private double? ComputeInstantBytesPerSecondLocked(long nowMs)
    {
        if (!isRunning || inErasePhase) return null;
        while (speedWindow.Count > 0 && nowMs - speedWindow.Peek().TimestampMs > SpeedWindowMs)
        {
            var evicted = speedWindow.Dequeue();
            speedWindowBytes -= evicted.Bytes;
            if (evicted.TimestampMs > windowOriginMs)
                windowOriginMs = evicted.TimestampMs;
        }
        if (speedWindow.Count == 0 || speedWindowBytes <= 0 || nowMs - lastTransferMs > SpeedWindowMs)
            return null;
        long origin = hasWindowOrigin ? windowOriginMs : speedWindow.Peek().TimestampMs;
        double spanSec = Math.Max((nowMs - origin) / 1000.0, MinSpeedSpanSeconds);
        double bps = speedWindowBytes / spanSec;
        return bps >= 102.4 ? bps : null;
    }
}
