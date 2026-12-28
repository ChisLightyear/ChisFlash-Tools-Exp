using System.Threading;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private WaterCartScanResult? GetEntireNorEraseScanSnapshot() => IsFcWorkspaceActive
        ? fcHardwareInfo
        : HasActiveScanResult() ? currentScanResult : null;

    private void EraseEntireGbcNorOnDevice(
        string portName,
        ProgrammerKind programmerKind,
        WaterCartScanResult scan)
    {
        int capacity = scan.Geometry.DeviceSizeBytes;
        capacity = Math.Max(0, capacity);

        using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, programmerKind);
        BeginMeasuredProgress(T("ui", "erase_entire_nor", "Erase Entire NOR"),
            capacity, 1);
        BeginMeasuredProgressPhase(1, true, T("status", "erase_entire_nor_busy", "Erasing entire NOR…"));
        AppendLog(Tf("log", "erase_entire_nor_target_start",
            "Erase NOR target {0}: 0x{1:X8}-0x{2:X8}.", 0, 0, Math.Max(0, capacity - 1)));
        try
        {
            if (protocol.GbLinkGbc is { } link)
            {
                long started = StartLandscapeErase();
                link.UseMbcx = capacity == 0x2000000;
                link.Erase(null);
                FinishLandscapeErase(started, capacity);
                AppendLog(Tf("log", "erase_entire_nor_target_done",
                    "NOR target {0} erase completed.", 0));
                AppendLog(Tf("log", "legacy_rom_erase_time",
                    "ROM erase took {0:F3} s.", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds));
                CompleteMeasuredProgress(T("ui", "erase_entire_nor", "Erase Entire NOR"));
                return;
            }
            if (!TrySwitchBeggarMaxRomBank(protocol, 0))
                throw new IOException(T("error", "gbc_erase_prepare_failed", "Failed to prepare the GB NOR chip for erase."));

            long eraseStart = StartLandscapeErase();
            foreach (var command in new (uint Address, byte Value)[]
            {
                (0x0AAA, 0xAA), (0x0555, 0x55), (0x0AAA, 0x80),
                (0x0AAA, 0xAA), (0x0555, 0x55), (0x0AAA, 0x10),
            })
            {
                if (!protocol.TryWriteGbc(command.Address, [command.Value], Timeout.Infinite))
                    throw new IOException(Tf("error", "gbc_erase_command_failed",
                        "GB chip erase command failed at 0x{0:X4}: {1}", command.Address, protocol.DescribeLastAckFailure()));
            }

            byte[] status = new byte[1];
            while (true)
            {
                if (!protocol.TryReadGbc(0, status, Timeout.Infinite))
                    throw new IOException(T("error", "gbc_erase_poll_failed", "Failed to read GB chip erase status."));
                if (status[0] == 0xFF) break;
                Thread.Sleep(LegacyChipErasePollDelayMs);
            }

            FinishLandscapeErase(eraseStart, capacity);
            AppendLog(Tf("log", "erase_entire_nor_target_done",
                "NOR target {0} erase completed.", 0));
            AppendLog(Tf("log", "legacy_rom_erase_time",
                "ROM erase took {0:F3} s.", System.Diagnostics.Stopwatch.GetElapsedTime(eraseStart).TotalSeconds));
            CompleteMeasuredProgress(T("ui", "erase_entire_nor", "Erase Entire NOR"));
        }
        catch
        {
            AbortMeasuredProgress();
            throw;
        }
    }
}
