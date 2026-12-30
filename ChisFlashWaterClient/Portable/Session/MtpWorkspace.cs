using System.Diagnostics;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private WaterCartScanResult RequireMtpScan() =>
        Scan is { IsMtpMode: true } scan && PortName == "MTP::" + scan.MtpDeviceId
            ? scan : throw new InvalidOperationException(MtpCartridgeSession.Text("desk_analyze_first"));

    private (WaterCartScanResult Scan, WaterCartEntry Entry) MtpGame(int index)
    {
        var scan = RequireMtpScan();
        return workspaceRows[index] is { PendingItem: null, CartEntry: { } entry } ? (scan, entry)
            : throw new InvalidOperationException(MtpCartridgeSession.Text("mtp_installed"));
    }

    private Action<int> MtpProgress(long bytes, Action<int>? onChunk = null)
    {
        BeginMeasuredProgress("USB MTP", bytes, 0);
        return count =>
        {
            onChunk?.Invoke(count);
            AdvanceMeasuredProgress(count, 0);
            ReportTransferredBytes(count);
        };
    }

    private static string? Sidecar(PendingRomImportItem item)
    {
        if (item.ImportedFromMulticart || item.FilePath != item.SourceImportKey) return null;
        string path = Path.ChangeExtension(item.FilePath, ".sav");
        return File.Exists(path) ? path : null;
    }

    private static MtpCover PrepareCover(string path)
    {
        using var source = new Bitmap(path);
        using var fitted = GbaMenuCoverPackBuilder.FitCover(source);
        return new(".png", fitted.EncodePng());
    }

    private void BurnMtp(CancellationToken token)
    {
        var scan = RequireMtpScan();
        var plan = new MtpWorkspacePlan(scan) { Menu = gbaDraftMenu };
        plan.Removed.UnionWith(scan.MtpObjectMap.Keys);
        foreach (var row in workspaceRows)
        {
            token.ThrowIfCancellationRequested();
            string title = GetWorkspaceRowDisplayTitle(row);
            if (row.PendingItem is { } item)
            {
                byte[] source = File.ReadAllBytes(item.FilePath);
                bool waitcnt = item.ApplyWaitcntPatch && !title.Contains("[nopatch]", StringComparison.OrdinalIgnoreCase);
                var preparation = BuildPendingRomPreparation(item, source, scan, Profile, waitcnt, token);
                byte[] rom = preparation.PatchedRomTask?.GetAwaiter().GetResult() ?? source;
                plan.Added.Add(new(title, rom, waitcnt,
                    item.CoverPath is { } path ? PrepareCover(path) : null,
                    Sidecar(item) is { } save ? File.ReadAllBytes(save) : null));
            }
            else if (row.CartEntry is { } entry)
            {
                plan.Removed.Remove(entry.EntrySlot);
                if (title != entry.Title) plan.Renamed.Add(entry.EntrySlot, title);
                if (row.CoverClearedOverride) plan.ClearedCovers.Add(entry.EntrySlot);
                else if (row.CoverPathOverride is { } path) plan.Covers.Add(entry.EntrySlot, PrepareCover(path));
            }
        }
        token.ThrowIfCancellationRequested();
        using var client = MtpDeviceDiscovery.Open(scan.MtpDeviceId!);
        long writeStart = Stopwatch.GetTimestamp();
        long writtenBytes = 0;
        try
        {
            currentScanResult = MtpCartridgeSession.CommitWorkspaceChanges(
                client, plan, AppendLog, MtpProgress(plan.Bytes, n => writtenBytes += n), token);
        }
        catch when (plan.WriteStarted)
        {
            InvalidateAfterFailedWrite();
            throw;
        }
        TimeSpan writeElapsed = Stopwatch.GetElapsedTime(writeStart);
        if (writtenBytes > 0)
            Metrics.RecordRomTransfer(plan.Bytes > 0 ? plan.Bytes : writtenBytes, writtenBytes, TimeSpan.Zero, writeElapsed);
        ResetWorkspace();
        LoadInstalled(currentScanResult);
        CompleteMeasuredProgress();
    }
}
