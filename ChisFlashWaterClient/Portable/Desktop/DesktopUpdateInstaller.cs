using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.Desktop;

internal static class DesktopUpdateInstaller
{
    private const string Prefix = ".chisflash-update-";
    private const string PayloadDir = "payload";
    private const string ApplyArg = "--apply-client-update";
    private const string CleanupArg = "--finish-client-update";
    private const string MacAppMarker = "ChisFlash Water.app/Contents/";

    internal static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            if (OperatingSystem.IsLinux()) Process.Start("xdg-open", url);
            else if (OperatingSystem.IsMacOS()) Process.Start("open", url);
            else throw;
        }
    }

    internal static Task<string> PreparePackageAsync(
        string executable,
        string assetName,
        Func<Stream, Action<long, long?>?, CancellationToken, Task> download,
        Action<long, long?>? onProgress,
        CancellationToken token)
    {
        // 在线程池中执行所有解压 IO，避免在 Avalonia UI 上下文同步等待时死锁
        return Task.Run(() => assetName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
            ? PrepareTarGzAsync(executable, download, onProgress, token)
            : PrepareZipAsync(executable, download, onProgress, token), token);
    }

    internal static async Task<string> PrepareZipAsync(
        string executable,
        Func<Stream, Action<long, long?>?, CancellationToken, Task> download,
        Action<long, long?>? onProgress,
        CancellationToken token)
    {
        string exeDir = Path.GetDirectoryName(executable)!;
        string exeName = Path.GetFileName(executable);
        string stage = Path.Combine(exeDir, Prefix + Guid.NewGuid().ToString("N"));
        string payload = Path.Combine(stage, PayloadDir);
        Directory.CreateDirectory(payload);
        try
        {
            string pkgPath = Path.Combine(stage, "package.zip");
            await using (var pkg = new FileStream(pkgPath, FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose))
            {
                await download(pkg, onProgress, token).ConfigureAwait(false);
                pkg.Position = 0;
                using var archive = new ZipArchive(pkg, ZipArchiveMode.Read, leaveOpen: true);

                var exeEntry = archive.Entries.FirstOrDefault(e =>
                    !string.IsNullOrEmpty(e.Name) &&
                    (string.Equals(e.Name, exeName, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.Name, "ChisFlash.Desktop.exe", StringComparison.OrdinalIgnoreCase)));
                if (exeEntry is null || exeEntry.Length == 0)
                    throw new InvalidDataException(LocalizedText.T("updates", "missing_exe",
                        "The update package does not contain the client executable."));

                string rootPrefix = exeEntry.FullName[..(exeEntry.FullName.Length - exeEntry.Name.Length)];
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    if (!entry.FullName.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = entry.FullName[rootPrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
                    if (string.IsNullOrWhiteSpace(rel)) continue;
                    string dest = EnsureSafeChildPath(payload, rel, entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    await using var src = entry.Open();
                    await using var dst = File.Create(dest);
                    await src.CopyToAsync(dst, token).ConfigureAwait(false);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Copy(executable, Path.Combine(stage, exeName), overwrite: true);
            return stage;
        }
        catch
        {
            TryDeleteDirectory(stage);
            throw;
        }
    }

    internal static async Task<string> PrepareTarGzAsync(
        string executable,
        Func<Stream, Action<long, long?>?, CancellationToken, Task> download,
        Action<long, long?>? onProgress,
        CancellationToken token)
    {
        string exeDir = Path.GetDirectoryName(executable)!;
        string exeName = Path.GetFileName(executable);
        bool isMacBundle = OperatingSystem.IsMacOS() &&
            exeDir.Replace('\\', '/').EndsWith("/Contents/MacOS", StringComparison.OrdinalIgnoreCase);

        // macOS .app 包在系统临时目录暂存更新，避免在 Contents/MacOS 内写入临时目录破坏签名或受权限限制。
        string stageBaseDir = isMacBundle ? Path.GetTempPath() : exeDir;
        string stage = Path.Combine(stageBaseDir, Prefix + Guid.NewGuid().ToString("N"));
        string payload = Path.Combine(stage, PayloadDir);
        Directory.CreateDirectory(payload);
        try
        {
            string pkgPath = Path.Combine(stage, "package.tar.gz");
            await using (var pkg = new FileStream(pkgPath, FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose))
            {
                await download(pkg, onProgress, token).ConfigureAwait(false);
                pkg.Position = 0;

                await using var gzip = new GZipStream(pkg, CompressionMode.Decompress, leaveOpen: true);
                using var reader = new TarReader(gzip, leaveOpen: true);
                string? rootPrefix = null;
                bool foundExecutable = false;

                while (await reader.GetNextEntryAsync(copyData: false, token).ConfigureAwait(false) is { } entry)
                {
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory))
                        continue;

                    string name = entry.Name.Replace('\\', '/').TrimStart('/');
                    if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];

                    // 先校验任何条目均不能含路径穿越段
                    foreach (string seg in name.Split('/'))
                    {
                        if (seg == "..")
                            throw new InvalidDataException($"Unsafe archive path: {entry.Name}");
                    }

                    if (rootPrefix is null)
                    {
                        if (isMacBundle && name.StartsWith(MacAppMarker, StringComparison.OrdinalIgnoreCase))
                            rootPrefix = MacAppMarker;
                        else if (name.EndsWith("/" + exeName, StringComparison.Ordinal) ||
                                 name.EndsWith("/ChisFlash.Desktop", StringComparison.Ordinal))
                        {
                            int slash = name.LastIndexOf('/');
                            rootPrefix = name[..(slash + 1)];
                        }
                        else if (name is "ChisFlash.Desktop")
                        {
                            rootPrefix = "";
                        }
                    }

                    // macOS 更新包若先看到 Info.plist 也能锁定 Contents/ 根
                    if (name.StartsWith(MacAppMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        if (rootPrefix is null && isMacBundle) rootPrefix = MacAppMarker;
                    }

                    string rel;
                    if (rootPrefix is not null && name.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                        rel = name[rootPrefix.Length..];
                    else if (name.StartsWith("ChisFlash Water/", StringComparison.OrdinalIgnoreCase))
                        rel = name["ChisFlash Water/".Length..];
                    else if (name.StartsWith(MacAppMarker, StringComparison.OrdinalIgnoreCase))
                        rel = name[MacAppMarker.Length..];
                    else
                        continue;

                    if (string.IsNullOrWhiteSpace(rel)) continue;
                    string dest = EnsureSafeChildPath(payload, rel.Replace('/', Path.DirectorySeparatorChar), entry.Name);

                    if (entry.EntryType == TarEntryType.Directory)
                    {
                        Directory.CreateDirectory(dest);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (entry.DataStream is not null)
                    {
                        await using var dst = File.Create(dest);
                        await entry.DataStream.CopyToAsync(dst, token).ConfigureAwait(false);
                    }

                    string fileName = Path.GetFileName(dest);
                    bool isExec = string.Equals(fileName, exeName, StringComparison.Ordinal) ||
                                  string.Equals(fileName, "ChisFlash.Desktop", StringComparison.Ordinal);
                    if (isExec)
                    {
                        foundExecutable = true;
                        TrySetExecutable(dest);
                    }
                    else if (!OperatingSystem.IsWindows())
                    {
                        try
                        {
                            if ((entry.Mode & UnixFileMode.UserExecute) != 0)
                                TrySetExecutable(dest);
                        }
                        catch { }
                    }
                }

                if (!foundExecutable)
                    throw new InvalidDataException(LocalizedText.T("updates", "missing_exe",
                        "The update package does not contain the client executable."));
            }

            token.ThrowIfCancellationRequested();
            string helper = Path.Combine(stage, exeName);
            File.Copy(executable, helper, overwrite: true);
            TrySetExecutable(helper);
            return stage;
        }
        catch
        {
            TryDeleteDirectory(stage);
            throw;
        }
    }

    internal static void StartInstaller(string executable, string stage)
    {
        string helper = Path.Combine(stage, Path.GetFileName(executable));
        Start(helper, ApplyArg, Environment.ProcessId.ToString(), executable);
    }

    internal static bool HandleStartup(string[] args)
    {
        if (Environment.ProcessPath is not { Length: > 0 } executable) return false;
        string directory = Path.GetDirectoryName(executable)!;
        string name = Path.GetFileName(executable);

        if (args is [CleanupArg, var stageId, var helper] &&
            Guid.TryParseExact(stageId, "N", out var id) &&
            int.TryParse(helper, out int helperPid))
        {
            foreach (string baseDir in new[] { directory, Path.GetTempPath() }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string stage = Path.Combine(baseDir, Prefix + id.ToString("N"));
                if (Directory.Exists(stage))
                {
                    WaitForExit(helperPid, Path.Combine(stage, name));
                    TryDeleteDirectory(stage);
                }
            }
            return false;
        }

        string? explicitTargetExe = null;
        string parentText;
        if (args is [ApplyArg, var p2, var targetArg] && !string.IsNullOrWhiteSpace(targetArg))
        {
            parentText = p2;
            explicitTargetExe = targetArg;
        }
        else if (args is [ApplyArg, var p1])
        {
            parentText = p1;
        }
        else
        {
            return false;
        }

        if (!int.TryParse(parentText, out int parentPid))
            return false;

        string folder = Path.GetFileName(directory);
        if (!folder.StartsWith(Prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(folder[Prefix.Length..], "N", out var stageGuid))
            return true;

        string targetExe = explicitTargetExe ?? Path.Combine(Path.GetDirectoryName(directory)!, name);
        string exeDir = Path.GetDirectoryName(targetExe)!;
        string payload = Path.Combine(directory, PayloadDir);
        bool isMacContentsPayload = Directory.Exists(Path.Combine(payload, "MacOS")) &&
            exeDir.Replace('\\', '/').EndsWith("/Contents/MacOS", StringComparison.OrdinalIgnoreCase);
        string copyRoot = isMacContentsPayload ? Path.GetDirectoryName(exeDir)! : exeDir;

        WaitForExit(parentPid, targetExe);

        try
        {
            foreach (string src in Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(payload, src);
                if (string.Equals(Path.GetFileName(rel), "config.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string dst = Path.Combine(copyRoot, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Move(src, dst, overwrite: true);
                if (string.Equals(Path.GetFileName(dst), name, StringComparison.Ordinal))
                    TrySetExecutable(dst);
            }

            if (isMacContentsPayload)
            {
                CleanupLegacyMacOsDataFiles(copyRoot, exeDir, name);
                string? appBundle = Path.GetDirectoryName(copyRoot);
                if (!string.IsNullOrWhiteSpace(appBundle))
                    RepairMacAppBundleSignature(appBundle, name);
            }
        }
        catch
        {
            // 保留回退启动程序的能力
        }

        Start(targetExe, CleanupArg, stageGuid.ToString("N"), Environment.ProcessId.ToString());
        return true;
    }

    private static void CleanupLegacyMacOsDataFiles(string contentsDir, string macOsDir, string mainExecutableName)
    {
        // 若新包已按 TN2206 将只读资源放入 Contents/Resources，自动清理旧版残留在 Contents/MacOS 下的非代码文件，防止 codesign 失败。
        if (!Directory.Exists(Path.Combine(contentsDir, "Resources", "Languages")))
            return;

        string saveTypesInMacOs = Path.Combine(macOsDir, "save_types.ini");
        try { if (File.Exists(saveTypesInMacOs)) File.Delete(saveTypesInMacOs); } catch { }

        foreach (string legacyDirName in new[] { "Languages", "Assets", "LICENSES" })
        {
            TryDeleteDirectory(Path.Combine(macOsDir, legacyDirName));
        }

        foreach (string mutableEmptyDir in new[] { "covers", "Cores" })
        {
            string candidate = Path.Combine(macOsDir, mutableEmptyDir);
            try
            {
                if (Directory.Exists(candidate) && !Directory.EnumerateFileSystemEntries(candidate).Any())
                    Directory.Delete(candidate, recursive: false);
            }
            catch { }
        }
    }

    private static void RepairMacAppBundleSignature(string appBundleDirectory, string mainExecutableName)
    {
        if (!OperatingSystem.IsMacOS()) return;
        RunQuietProcess("/usr/bin/xattr", "-dr", "com.apple.quarantine", appBundleDirectory);
        if (!RunQuietProcess("/usr/bin/codesign", "--force", "--deep", "--sign", "-", appBundleDirectory))
        {
            try
            {
                MacBundleAdHocSigner.SignAppBundle(appBundleDirectory, "org.chisflash.water.desktop", mainExecutableName);
            }
            catch { }
        }
    }

    private static bool RunQuietProcess(string fileName, params string[] arguments)
    {
        try
        {
            if (!File.Exists(fileName)) return false;
            var info = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string arg in arguments) info.ArgumentList.Add(arg);
            using var proc = Process.Start(info);
            if (proc is null) return false;
            proc.WaitForExit(15000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string EnsureSafeChildPath(string rootDir, string relativePath, string originalName)
    {
        string fullRoot = Path.GetFullPath(rootDir);
        string fullDest = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!fullDest.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsafe archive path: {originalName}");
        return fullDest;
    }

    private static void TrySetExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch { }
    }

    private static void WaitForExit(int pid, string expectedPath)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (string.Equals(process.MainModule?.FileName, expectedPath, StringComparison.OrdinalIgnoreCase))
                process.WaitForExit(15000);
        }
        catch { }
    }

    private static void Start(string path, params string[] arguments)
    {
        var info = new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false };
        foreach (string arg in arguments) info.ArgumentList.Add(arg);
        Process.Start(info);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
