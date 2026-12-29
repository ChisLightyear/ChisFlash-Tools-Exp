using System.IO.Compression;
using System.Security.Cryptography;

namespace ChisFlash.Preview.Distribution;

public sealed class CoreInstaller
{
    public const long MaxDownloadBytes = 64L * 1024 * 1024;
    public const long MaxExtractedBytes = 96L * 1024 * 1024;
    public const int MaxZipEntries = 32;

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromMinutes(3),
    };

    private readonly string _managedCoresRoot;
    private readonly string _manualCoresRoot;

    public string ManagedCoresRoot => _managedCoresRoot;
    public string ManualCoresRoot => _manualCoresRoot;

    public CoreInstaller(string? managedCoresRoot = null, string? manualCoresRoot = null)
    {
        _managedCoresRoot = managedCoresRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChisFlashWaterClient",
            "Cores");
        _manualCoresRoot = manualCoresRoot ?? Path.Combine(AppContext.BaseDirectory, "Cores");
    }

    public IReadOnlyList<PreviewCoreDescriptor> DiscoverInstalledCores(PreviewPlatform platform, string? rid = null, string? mirrorBaseUrl = null)
    {
        string targetRid = rid ?? CoreCatalog.GetCurrentRid();
        string ext = CoreCatalog.GetNativeExtension(targetRid);
        var results = new List<PreviewCoreDescriptor>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 先匹配推荐核心清单，保留元数据与下载链接。
        foreach (var template in CoreCatalog.GetRecommendedCatalog(targetRid, mirrorBaseUrl))
        {
            if (!template.Supports(platform)) continue;
            string? found = FindLibraryForCore(template.Id, template.LibraryBaseName, targetRid, ext);
            if (found is not null)
                seenPaths.Add(Path.GetFullPath(found));
            results.Add(template with { LibraryPath = found });
        }

        // 再扫描托管目录和用户手动 Cores/ 目录里的任意第三方 libretro 核心（只读元数据，不提前 dlopen）。
        foreach (var (root, isUser) in new[] { (_manualCoresRoot, true), (_managedCoresRoot, false) })
        {
            if (!Directory.Exists(root)) continue;
            foreach (string file in SafeEnumerateLibraries(root, ext))
            {
                string full = Path.GetFullPath(file);
                if (seenPaths.Contains(full)) continue;
                string coreId = CoreCatalog.InferCoreIdFromFileName(full);
                var inferredPlatforms = CoreCatalog.InferPlatformsFromCoreId(coreId);
                var desc = new PreviewCoreDescriptor(
                    Id: coreId,
                    DisplayName: $"{coreId} (local)",
                    License: "Custom",
                    SupportedPlatforms: inferredPlatforms,
                    LibraryBaseName: $"{coreId}_libretro",
                    ProviderId: CoreCatalog.LibretroProviderId,
                    LibraryPath: full,
                    IsUserProvided: isUser,
                    IsRecommended: false,
                    SourceNote: isUser ? "Cores/" : "Installed");
                if (desc.Supports(platform))
                {
                    seenPaths.Add(full);
                    results.Add(desc);
                }
            }
        }

        return results;
    }

    public async Task<PreviewCoreInstallResult> DownloadAndInstallAsync(
        PreviewCoreDescriptor core,
        string? mirrorBaseUrl = null,
        IProgress<PreviewCoreInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string rid = CoreCatalog.GetCurrentRid();
        string? url = CoreCatalog.BuildDownloadUrl(core.LibraryBaseName, rid, mirrorBaseUrl) ?? core.DownloadUrl;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return new PreviewCoreInstallResult(false, null, "Current platform or mirror URL does not support HTTPS core downloads.");

        string targetDir = Path.Combine(_managedCoresRoot, core.Id, rid);
        string expectedFileName = CoreCatalog.GetExpectedLibraryFileName(core.LibraryBaseName, rid);
        string targetPath = Path.Combine(targetDir, expectedFileName);
        string tempZip = Path.Combine(targetDir, $".download_{Guid.NewGuid():N}.zip");
        string tempLib = Path.Combine(targetDir, $".staging_{Guid.NewGuid():N}{CoreCatalog.GetNativeExtension(rid)}");

        try
        {
            Directory.CreateDirectory(targetDir);
            progress?.Report(new PreviewCoreInstallProgress("downloading", 0, null));
            using var response = await SharedHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new PreviewCoreInstallResult(false, null, $"Download failed: HTTP {(int)response.StatusCode}");
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                return new PreviewCoreInstallResult(false, null, "Rejected non-HTTPS redirect target.");

            long? totalBytes = response.Content.Headers.ContentLength;
            if (totalBytes is > MaxDownloadBytes)
                return new PreviewCoreInstallResult(false, null, $"Core archive exceeds size limit ({totalBytes.Value} B).");

            await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var local = File.Create(tempZip))
            {
                byte[] buffer = new byte[64 * 1024];
                long received = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    received += read;
                    if (received > MaxDownloadBytes)
                        return new PreviewCoreInstallResult(false, null, "Download exceeded safety size limit.");
                    await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report(new PreviewCoreInstallProgress("downloading", received, totalBytes));
                }
            }

            progress?.Report(new PreviewCoreInstallProgress("extracting", 0, null));
            string ext = CoreCatalog.GetNativeExtension(rid);
            if (!TryExtractVerifiedLibraryFromZip(tempZip, ext, tempLib, out string? version, out string? error))
                return new PreviewCoreInstallResult(false, null, error ?? "Failed to extract or verify the core archive.");

            ApplyReadOnlyPermissionsIfNeeded(tempLib);
            File.Move(tempLib, targetPath, overwrite: true);
            ApplyReadOnlyPermissionsIfNeeded(targetPath);

            progress?.Report(new PreviewCoreInstallProgress("done", 1, 1));
            return new PreviewCoreInstallResult(true, targetPath, null, version);
        }
        catch (OperationCanceledException)
        {
            return new PreviewCoreInstallResult(false, null, "Download cancelled.");
        }
        catch (Exception ex)
        {
            return new PreviewCoreInstallResult(false, null, ex.Message);
        }
        finally
        {
            TryDeleteFile(tempZip);
            TryDeleteFile(tempLib);
        }
    }

    public PreviewCoreInstallResult ImportLocalCore(string sourcePath, string? coreId = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return new PreviewCoreInstallResult(false, null, "Selected core file does not exist.");

        string rid = CoreCatalog.GetCurrentRid();
        string expectedExt = CoreCatalog.GetNativeExtension(rid);
        string actualExt = Path.GetExtension(sourcePath);
        if (actualExt.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            string stageLib = Path.Combine(_managedCoresRoot, $".import_zip_{Guid.NewGuid():N}{expectedExt}");
            try
            {
                Directory.CreateDirectory(_managedCoresRoot);
                if (!TryExtractVerifiedLibraryFromZip(sourcePath, expectedExt, stageLib, out string? zipEntryName, out string? zipVersion, out string? zipErr))
                    return new PreviewCoreInstallResult(false, null, zipErr ?? "Archive verification failed.");

                string entryFileName = Path.GetFileName(zipEntryName ?? $"core{expectedExt}");
                string resolvedId = string.IsNullOrWhiteSpace(coreId)
                    ? CoreCatalog.InferCoreIdFromFileName(entryFileName)
                    : coreId.Trim().ToLowerInvariant();
                string targetDir = Path.Combine(_managedCoresRoot, resolvedId, rid);
                Directory.CreateDirectory(targetDir);
                string targetPath = Path.Combine(targetDir, entryFileName);
                ApplyReadOnlyPermissionsIfNeeded(stageLib);
                File.Move(stageLib, targetPath, overwrite: true);
                ApplyReadOnlyPermissionsIfNeeded(targetPath);
                return new PreviewCoreInstallResult(true, targetPath, null, zipVersion);
            }
            catch (Exception ex)
            {
                return new PreviewCoreInstallResult(false, null, ex.Message);
            }
            finally
            {
                TryDeleteFile(stageLib);
            }
        }
        if (!actualExt.Equals(expectedExt, StringComparison.OrdinalIgnoreCase))
            return new PreviewCoreInstallResult(false, null, $"Core file extension mismatch; this platform requires {expectedExt} or .zip.");

        try
        {
            byte[] data = File.ReadAllBytes(sourcePath);
            if (data.Length > MaxExtractedBytes)
                return new PreviewCoreInstallResult(false, null, "Core file exceeds safety size limit and was rejected.");
            if (!NativeBinaryInspector.ValidateForCurrentPlatform(data, out string reason))
                return new PreviewCoreInstallResult(false, null, reason);

            string resolvedId = string.IsNullOrWhiteSpace(coreId)
                ? CoreCatalog.InferCoreIdFromFileName(sourcePath)
                : coreId.Trim().ToLowerInvariant();
            string targetDir = Path.Combine(_managedCoresRoot, resolvedId, rid);
            Directory.CreateDirectory(targetDir);
            string targetPath = Path.Combine(targetDir, Path.GetFileName(sourcePath));
            string tempPath = Path.Combine(targetDir, $".import_{Guid.NewGuid():N}{expectedExt}");
            File.WriteAllBytes(tempPath, data);
            ApplyReadOnlyPermissionsIfNeeded(tempPath);
            File.Move(tempPath, targetPath, overwrite: true);
            ApplyReadOnlyPermissionsIfNeeded(targetPath);

            string hash = Convert.ToHexString(SHA256.HashData(data))[..12].ToLowerInvariant();
            return new PreviewCoreInstallResult(true, targetPath, null, $"local-{hash}");
        }
        catch (Exception ex)
        {
            return new PreviewCoreInstallResult(false, null, ex.Message);
        }
    }

    public static bool TryExtractVerifiedLibraryFromZip(
        string zipPath,
        string expectedExtension,
        string destinationFilePath,
        out string? versionTag,
        out string? error) =>
        TryExtractVerifiedLibraryFromZip(zipPath, expectedExtension, destinationFilePath, out _, out versionTag, out error);

    internal static bool TryExtractVerifiedLibraryFromZip(
        string zipPath,
        string expectedExtension,
        string destinationFilePath,
        out string? matchedEntryName,
        out string? versionTag,
        out string? error)
    {
        matchedEntryName = null;
        versionTag = null;
        error = null;

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count == 0)
            {
                error = "Archive is empty.";
                return false;
            }
            if (archive.Entries.Count > MaxZipEntries)
            {
                error = "Archive contains too many entries.";
                return false;
            }

            ZipArchiveEntry? targetEntry = null;
            foreach (var entry in archive.Entries)
            {
                if (IsUnsafeZipEntryName(entry.FullName))
                {
                    error = $"Unsafe archive entry path detected: {entry.FullName}";
                    return false;
                }
                if ((((uint)entry.ExternalAttributes >> 16) & 0xF000u) == 0xA000u)
                {
                    error = $"Rejected archive entry containing a symbolic link: {entry.FullName}";
                    return false;
                }
                if (entry.Length > MaxExtractedBytes)
                {
                    error = $"Archive entry exceeds safety size limit: {entry.FullName}";
                    return false;
                }
                if (entry.FullName.EndsWith(expectedExtension, StringComparison.OrdinalIgnoreCase))
                {
                    if (targetEntry is not null)
                    {
                        error = "Archive contains multiple native library targets and was rejected.";
                        return false;
                    }
                    targetEntry = entry;
                }
            }

            if (targetEntry is null)
            {
                error = $"No {expectedExtension} core file found in archive.";
                return false;
            }

            using var stream = targetEntry.Open();
            using var ms = new MemoryStream();
            byte[] buffer = new byte[64 * 1024];
            long total = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxExtractedBytes)
                {
                    error = "Extracted core size exceeds safety limit.";
                    return false;
                }
                ms.Write(buffer, 0, read);
            }

            byte[] data = ms.ToArray();
            if (!NativeBinaryInspector.ValidateForCurrentPlatform(data, out string reason))
            {
                error = reason;
                return false;
            }

            File.WriteAllBytes(destinationFilePath, data);
            matchedEntryName = targetEntry.FullName;
            string hash = Convert.ToHexString(SHA256.HashData(data))[..12].ToLowerInvariant();
            versionTag = $"sha256:{hash}";
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to extract core: {ex.Message}";
            return false;
        }
    }

    public static bool IsUnsafeZipEntryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name.Contains('\0')) return true;
        if (Path.IsPathRooted(name)) return true;
        if (name.StartsWith('/') || name.StartsWith('\\')) return true;
        string normalized = name.Replace('\\', '/');
        if (normalized.Contains(':')) return true;
        foreach (string part in normalized.Split('/'))
        {
            if (part == "..") return true;
        }
        return false;
    }

    private string? FindLibraryForCore(string coreId, string libraryBaseName, string rid, string ext)
    {
        string expected = CoreCatalog.GetExpectedLibraryFileName(libraryBaseName, rid);
        string[] candidates =
        [
            Path.Combine(_managedCoresRoot, coreId, rid, expected),
            Path.Combine(_managedCoresRoot, coreId, rid, $"{libraryBaseName}{ext}"),
            Path.Combine(_manualCoresRoot, expected),
            Path.Combine(_manualCoresRoot, $"{libraryBaseName}{ext}"),
            Path.Combine(_manualCoresRoot, coreId, expected),
            Path.Combine(_manualCoresRoot, coreId, $"{libraryBaseName}{ext}"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> SafeEnumerateLibraries(string root, string ext)
    {
        try
        {
            return Directory.EnumerateFiles(root, $"*{ext}", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).StartsWith('.'))
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static void ApplyReadOnlyPermissionsIfNeeded(string path)
    {
        if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsLinux())
            return;
        try
        {
            // Android 14+ 对动态加载代码要求只读。
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }
}
