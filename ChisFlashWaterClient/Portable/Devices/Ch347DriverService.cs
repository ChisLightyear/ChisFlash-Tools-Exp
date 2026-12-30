using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal enum Ch347DriverStatus
{
    NotApplicable,
    NoHardwareDetected,
    Ready,
    DriverMissing,
    DriverInstalledButUnavailable,
    JtagModeOnly,
}

internal readonly record struct Ch347PnpEntry(
    string PnpDeviceId,
    string Service,
    uint? ConfigManagerErrorCode,
    string Name);

internal sealed record Ch347DriverInspection(
    Ch347DriverStatus Status,
    string? MatchedDeviceId = null,
    uint? ErrorCode = null);

internal enum Ch347DriverInstallOutcome
{
    Installed,
    PreInstalledOrUpToDate,
    RebootRequired,
    Canceled,
    Failed,
}

internal sealed record Ch347DriverInstallResult(
    Ch347DriverInstallOutcome Outcome,
    int ExitCode,
    string? InfPath,
    string? ErrorMessage = null);

/// <summary>
/// Windows x64 下随包内置 WCH CH341PAR/CH347（WHQL 签名）内核驱动的状态检测与一键安装服务。
/// </summary>
internal static class Ch347DriverService
{
    internal const string BundledInfFileName = "CH341WDM.INF";

    internal static readonly string[] RequiredDriverFiles =
    [
        "CH341WDM.INF",
        "CH341WDM.CAT",
        "CH341W64.SYS",
        "CH341M64.SYS",
        "CH341WDM.SYS",
        "CH341DLL.DLL",
        "CH341DLLA64.DLL",
        "CH347DLL.DLL",
        "CH347DLLA64.DLL",
    ];

    internal static Func<bool>? TestPlatformSupported { get; set; }
    internal static Func<IReadOnlyList<Ch347PnpEntry>>? TestPnpReader { get; set; }
    internal static Func<string?, (bool IsValid, string? InfPath, IReadOnlyList<string> MissingFiles)>? TestDriverInfResolver { get; set; }
    internal static Func<string, Action<string>?, Ch347DriverInstallResult>? TestInstaller { get; set; }

    internal static bool IsSupportedPlatform =>
        TestPlatformSupported?.Invoke()
        ?? (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64);

    internal static string ResolveBundledDriverDirectory(string? baseDirectory = null) =>
        Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "Drivers", "CH347");

    internal static (bool IsValid, string? InfPath, IReadOnlyList<string> MissingFiles) ValidateBundledDriverFiles(
        string? baseDirectory = null)
    {
        if (TestDriverInfResolver is { } resolver)
            return resolver(baseDirectory);

        string dir = ResolveBundledDriverDirectory(baseDirectory);
        var missing = new List<string>();
        foreach (string file in RequiredDriverFiles)
        {
            if (!File.Exists(Path.Combine(dir, file)))
                missing.Add(file);
        }

        string infPath = Path.Combine(dir, BundledInfFileName);
        return missing.Count == 0
            ? (true, infPath, missing)
            : (false, File.Exists(infPath) ? infPath : null, missing);
    }

    internal static Ch347DriverInspection Inspect(bool hasEnumeratedCh347)
    {
        if (!IsSupportedPlatform)
            return new(Ch347DriverStatus.NotApplicable);
        if (hasEnumeratedCh347)
            return new(Ch347DriverStatus.Ready);

        IReadOnlyList<Ch347PnpEntry> entries = TestPnpReader is { } reader
            ? reader()
            : OperatingSystem.IsWindows()
                ? ReadWindowsCh347PnpEntries()
                : [];
        return ClassifyPnpEntries(hasEnumeratedCh347: false, entries);
    }

    internal static Ch347DriverInspection ClassifyPnpEntries(
        bool hasEnumeratedCh347,
        IReadOnlyList<Ch347PnpEntry> entries)
    {
        if (hasEnumeratedCh347)
            return new(Ch347DriverStatus.Ready);

        var wchEntries = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.PnpDeviceId) &&
                        e.PnpDeviceId.Contains("VID_1A86", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (wchEntries.Length == 0)
            return new(Ch347DriverStatus.NoHardwareDetected);

        var spiTargets = new List<Ch347PnpEntry>();
        CollectSpiTargetEntries(wchEntries, "PID_55DB", "MI_02", spiTargets);
        CollectSpiTargetEntries(wchEntries, "PID_55DE", "MI_04", spiTargets);

        if (spiTargets.Count > 0)
        {
            var boundHealthy = spiTargets.FirstOrDefault(e =>
                e.ConfigManagerErrorCode == 0 &&
                e.Service.StartsWith("CH341", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(boundHealthy.PnpDeviceId))
            {
                return new(
                    Ch347DriverStatus.DriverInstalledButUnavailable,
                    boundHealthy.PnpDeviceId,
                    boundHealthy.ConfigManagerErrorCode);
            }

            var missing = spiTargets.FirstOrDefault(e =>
                e.ConfigManagerErrorCode == 28 ||
                (!e.Service.StartsWith("CH341", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(e.Service, "HidUsb", StringComparison.OrdinalIgnoreCase)));
            if (!string.IsNullOrEmpty(missing.PnpDeviceId))
            {
                return new(
                    Ch347DriverStatus.DriverMissing,
                    missing.PnpDeviceId,
                    missing.ConfigManagerErrorCode);
            }

            return new(
                Ch347DriverStatus.DriverInstalledButUnavailable,
                spiTargets[0].PnpDeviceId,
                spiTargets[0].ConfigManagerErrorCode);
        }

        // Mode 2 (HID) 在 Windows 下自带免驱，不提示安装 CH341PAR。
        var hidEntry = wchEntries.FirstOrDefault(e =>
            e.PnpDeviceId.Contains("PID_55DC", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(hidEntry.PnpDeviceId))
        {
            return new(
                Ch347DriverStatus.DriverInstalledButUnavailable,
                hidEntry.PnpDeviceId,
                hidEntry.ConfigManagerErrorCode);
        }

        var jtagEntry = wchEntries.FirstOrDefault(e =>
            e.PnpDeviceId.Contains("PID_55DD", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(jtagEntry.PnpDeviceId))
        {
            return new(
                Ch347DriverStatus.JtagModeOnly,
                jtagEntry.PnpDeviceId,
                jtagEntry.ConfigManagerErrorCode);
        }

        return new(Ch347DriverStatus.NoHardwareDetected);
    }

    private static void CollectSpiTargetEntries(
        IReadOnlyList<Ch347PnpEntry> wchEntries,
        string pidToken,
        string preferredMiToken,
        List<Ch347PnpEntry> destination)
    {
        var pidMatches = wchEntries
            .Where(e => e.PnpDeviceId.Contains(pidToken, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (pidMatches.Length == 0) return;

        var preferred = pidMatches
            .Where(e => e.PnpDeviceId.Contains(preferredMiToken, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (preferred.Length > 0)
        {
            destination.AddRange(preferred);
            return;
        }

        bool hasAnyInterface = pidMatches.Any(e =>
            e.PnpDeviceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase));
        if (!hasAnyInterface)
            destination.AddRange(pidMatches);
    }

    internal static Ch347DriverInstallOutcome MapPnpUtilExitCode(int exitCode) => exitCode switch
    {
        0 => Ch347DriverInstallOutcome.Installed,
        259 => Ch347DriverInstallOutcome.PreInstalledOrUpToDate,
        3010 => Ch347DriverInstallOutcome.RebootRequired,
        _ => Ch347DriverInstallOutcome.Failed,
    };

    internal static Ch347DriverInstallResult InstallBundledDriver(
        Action<string>? log = null,
        string? baseDirectory = null)
    {
        var (isValid, infPath, missingFiles) = ValidateBundledDriverFiles(baseDirectory);
        if (!isValid || string.IsNullOrWhiteSpace(infPath))
        {
            string missingList = string.Join(", ", missingFiles);
            string msg = LocalizedText.Tf("client", "ch347_drv_missing_files",
                "Bundled CH347 driver files are incomplete (missing: {0}). Extract the complete Windows x64 release archive and try again.",
                missingList);
            log?.Invoke(msg);
            return new(Ch347DriverInstallOutcome.Failed, -1, infPath, msg);
        }

        if (TestInstaller is { } testInstaller)
            return testInstaller(infPath, log);

        if (!OperatingSystem.IsWindows())
            return new(Ch347DriverInstallOutcome.Failed, -1, infPath, "pnputil is only available on Windows.");

        try
        {
            string pnputil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = pnputil,
                Arguments = $"/add-driver \"{infPath}\" /install",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            log?.Invoke($"pnputil /add-driver \"{infPath}\" /install");
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new(Ch347DriverInstallOutcome.Failed, -1, infPath, "Failed to launch pnputil.exe.");
            }

            process.WaitForExit();
            int exitCode = process.ExitCode;
            var outcome = MapPnpUtilExitCode(exitCode);
            log?.Invoke($"pnputil exit code: {exitCode} ({outcome})");
            return new(outcome, exitCode, infPath, outcome == Ch347DriverInstallOutcome.Failed ? $"pnputil exit code {exitCode}" : null);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            log?.Invoke(LocalizedText.T("client", "ch347_drv_canceled",
                "CH347 driver installation was canceled (administrator permission was not granted)."));
            return new(Ch347DriverInstallOutcome.Canceled, 1223, infPath, ex.Message);
        }
        catch (Exception ex)
        {
            log?.Invoke(ex.Message);
            return new(Ch347DriverInstallOutcome.Failed, -1, infPath, ex.Message);
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<Ch347PnpEntry> ReadWindowsCh347PnpEntries()
    {
        var result = new List<Ch347PnpEntry>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT PNPDeviceID, Service, ConfigManagerErrorCode, Name FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_1A86&PID_55D%'");
            using var devices = searcher.Get();
            foreach (ManagementObject device in devices)
            {
                using (device)
                {
                    string id = device["PNPDeviceID"]?.ToString() ?? string.Empty;
                    string service = device["Service"]?.ToString() ?? string.Empty;
                    string name = device["Name"]?.ToString() ?? string.Empty;
                    uint? err = null;
                    if (device["ConfigManagerErrorCode"] is not null)
                    {
                        try { err = Convert.ToUInt32(device["ConfigManagerErrorCode"]); }
                        catch { }
                    }
                    result.Add(new Ch347PnpEntry(id, service, err, name));
                }
            }
        }
        catch
        {
        }
        return result;
    }
}
