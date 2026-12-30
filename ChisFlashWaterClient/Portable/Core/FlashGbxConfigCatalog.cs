using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed record FlashGbxCatalogSnapshot(
    IReadOnlyList<FlashGbxConfig> Configs,
    DateTimeOffset? LastSyncedUtc,
    int OfficialCount,
    int CustomCount,
    int FailedFilesCount);

internal sealed record FlashGbxSyncResult(
    int DownloadedCount,
    int SkippedInvalidCount,
    DateTimeOffset SyncedAtUtc,
    string SourceChannel);

/// <summary>
/// FlashGBX 配置文件本地目录与按需 GitHub 同步服务。
/// 本应用不默认打包任何上游 GPL fc_*.txt 文件，全部官方配置按需拉取到本地缓存。
/// </summary>
internal static class FlashGbxConfigCatalog
{
    private const string JsDelivrListUrl = "https://data.jsdelivr.com/v1/package/gh/lesserkuma/FlashGBX@master/flat";
    private const string JsDelivrFilePrefix = "https://cdn.jsdelivr.net/gh/lesserkuma/FlashGBX@master/FlashGBX/config/";
    private const string GitHubContentsApiUrl = "https://api.github.com/repos/lesserkuma/FlashGBX/contents/FlashGBX/config";
    private const string GitHubRawFilePrefix = "https://raw.githubusercontent.com/lesserkuma/FlashGBX/master/FlashGBX/config/";
    private const string SyncMetaFileName = "sync-meta.json";
    private const string FavoritesFileName = "flashgbx-favorites.json";
    private const int MaxRecentItems = 8;

    private static readonly Regex OfficialFileNameRegex =
        new(@"\Afc_(AGB|DMG)_[^/\\]+\.txt\z", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(45),
        DefaultRequestHeaders = { UserAgent = { new("ChisFlashWaterClient", "1.0") } },
    };

    private sealed class SyncMetaDto
    {
        public DateTimeOffset SyncedAtUtc { get; set; }
        public string SourceChannel { get; set; } = "";
        public int Count { get; set; }
    }

    private sealed class FavoritesDto
    {
        public List<string> Favorites { get; set; } = [];
        public List<string> Recent { get; set; } = [];
    }

    private static string DefaultRootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ChisFlashWaterClient");

    internal static string GetOfficialCacheDirectory(string? rootOverride = null) =>
        Path.Combine(rootOverride ?? DefaultRootDirectory, "flashgbx-official-cache");

    internal static string GetCustomConfigDirectory(string? rootOverride = null) =>
        Path.Combine(rootOverride ?? DefaultRootDirectory, "flashgbx-configs");

    private static string GetFavoritesPath(string? rootOverride = null) =>
        Path.Combine(rootOverride ?? DefaultRootDirectory, FavoritesFileName);

    internal static FlashGbxCatalogSnapshot LoadCatalog(string? rootOverride = null)
    {
        string officialDir = GetOfficialCacheDirectory(rootOverride);
        string customDir = GetCustomConfigDirectory(rootOverride);

        var merged = new Dictionary<string, FlashGbxConfig>(StringComparer.OrdinalIgnoreCase);
        int failed = 0;
        int officialCount = 0;
        int customCount = 0;

        if (Directory.Exists(officialDir))
        {
            foreach (string path in Directory.EnumerateFiles(officialDir, "*.txt", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileName(path);
                if (fileName.Equals(SyncMetaFileName, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string raw = File.ReadAllText(path, Encoding.UTF8);
                    if (FlashGbxConfigParser.TryParse(fileName, raw, FlashGbxConfigSource.OfficialCache, out var cfg, out _) && cfg is not null)
                    {
                        merged[cfg.FileName] = cfg;
                        officialCount++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch
                {
                    failed++;
                }
            }
        }

        if (Directory.Exists(customDir))
        {
            foreach (string path in Directory.EnumerateFiles(customDir, "*.txt", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileName(path);
                try
                {
                    string raw = File.ReadAllText(path, Encoding.UTF8);
                    if (FlashGbxConfigParser.TryParse(fileName, raw, FlashGbxConfigSource.UserCustom, out var cfg, out _) && cfg is not null)
                    {
                        merged[cfg.FileName] = cfg;
                        customCount++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch
                {
                    failed++;
                }
            }
        }

        DateTimeOffset? lastSync = null;
        string metaPath = Path.Combine(officialDir, SyncMetaFileName);
        if (File.Exists(metaPath))
        {
            try
            {
                var meta = JsonSerializer.Deserialize<SyncMetaDto>(File.ReadAllText(metaPath, Encoding.UTF8));
                if (meta is not null && meta.SyncedAtUtc != default)
                    lastSync = meta.SyncedAtUtc;
            }
            catch { }
        }

        var ordered = merged.Values
            .OrderBy(c => c.Source == FlashGbxConfigSource.UserCustom ? 0 : 1)
            .ThenBy(c => c.Platform)
            .ThenBy(c => c.PrimaryName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new FlashGbxCatalogSnapshot(ordered, lastSync, officialCount, customCount, failed);
    }

    internal static async Task<FlashGbxSyncResult> SyncOfficialFromGitHubAsync(
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default,
        HttpClient? httpClient = null,
        string? rootOverride = null)
    {
        var http = httpClient ?? SharedHttp;
        var (fileNames, channel) = await ListOfficialFileNamesAsync(http, cancellationToken).ConfigureAwait(false);
        if (fileNames.Count == 0)
            throw new InvalidOperationException(LocalizedText.T("client", "fgbx_sync_empty",
                "No FlashGBX config files were found in the remote repository."));

        string root = rootOverride ?? DefaultRootDirectory;
        Directory.CreateDirectory(root);
        string targetDir = GetOfficialCacheDirectory(root);
        string stagingDir = Path.Combine(root, $".flashgbx-incoming-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        int completed = 0;
        int validCount = 0;
        int skippedCount = 0;

        try
        {
            using var gate = new SemaphoreSlim(8);
            var tasks = fileNames.Select(async name =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    string raw = await DownloadOfficialFileAsync(http, name, cancellationToken).ConfigureAwait(false);
                    if (FlashGbxConfigParser.TryParse(name, raw, FlashGbxConfigSource.OfficialCache, out _, out _))
                    {
                        await File.WriteAllTextAsync(Path.Combine(stagingDir, name), raw, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                        Interlocked.Increment(ref validCount);
                    }
                    else
                    {
                        Interlocked.Increment(ref skippedCount);
                    }
                }
                finally
                {
                    int done = Interlocked.Increment(ref completed);
                    onProgress?.Invoke(done, fileNames.Count, name);
                    gate.Release();
                }
            }).ToArray();

            await Task.WhenAll(tasks).ConfigureAwait(false);
            if (validCount == 0)
                throw new InvalidOperationException(LocalizedText.T("client", "fgbx_sync_none_valid",
                    "Downloaded files did not contain any valid FlashGBX configurations."));

            var syncedAt = DateTimeOffset.UtcNow;
            var metaJson = JsonSerializer.Serialize(new SyncMetaDto
            {
                SyncedAtUtc = syncedAt,
                SourceChannel = channel,
                Count = validCount,
            });
            await File.WriteAllTextAsync(Path.Combine(stagingDir, SyncMetaFileName), metaJson, Encoding.UTF8, cancellationToken).ConfigureAwait(false);

            // 全部下载校验完毕后再原子替换缓存目录，避免中途失败破坏旧缓存。
            string backupDir = Path.Combine(root, $".flashgbx-old-{Guid.NewGuid():N}");
            bool hadTarget = Directory.Exists(targetDir);
            if (hadTarget) Directory.Move(targetDir, backupDir);
            try
            {
                Directory.Move(stagingDir, targetDir);
            }
            catch
            {
                if (hadTarget && Directory.Exists(backupDir) && !Directory.Exists(targetDir))
                    Directory.Move(backupDir, targetDir);
                throw;
            }
            if (Directory.Exists(backupDir))
            {
                try { Directory.Delete(backupDir, recursive: true); } catch { }
            }

            return new FlashGbxSyncResult(validCount, skippedCount, syncedAt, channel);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }
    }

    private static async Task<(List<string> Files, string Channel)> ListOfficialFileNamesAsync(
        HttpClient http,
        CancellationToken ct)
    {
        // 主线路：jsDelivr flat 清单（免 API 限流且国内直连快）
        try
        {
            string json = await http.GetStringAsync(JsDelivrListUrl, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                var found = new List<string>();
                foreach (var entry in filesEl.EnumerateArray())
                {
                    if (!entry.TryGetProperty("name", out var nameEl)) continue;
                    string path = nameEl.GetString() ?? "";
                    const string prefix = "/FlashGBX/config/";
                    if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string file = path[prefix.Length..];
                    if (OfficialFileNameRegex.IsMatch(file))
                        found.Add(file);
                }
                if (found.Count > 0)
                    return (found.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), "jsDelivr");
            }
        }
        catch when (!ct.IsCancellationRequested)
        {
            // 自动回退到 GitHub API
        }

        string apiJson = await http.GetStringAsync(GitHubContentsApiUrl, ct).ConfigureAwait(false);
        using var apiDoc = JsonDocument.Parse(apiJson);
        var list = new List<string>();
        if (apiDoc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in apiDoc.RootElement.EnumerateArray())
            {
                string name = entry.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                if (OfficialFileNameRegex.IsMatch(name))
                    list.Add(name);
            }
        }
        return (list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), "GitHub");
    }

    private static async Task<string> DownloadOfficialFileAsync(HttpClient http, string fileName, CancellationToken ct)
    {
        try
        {
            return await http.GetStringAsync(JsDelivrFilePrefix + Uri.EscapeDataString(fileName), ct).ConfigureAwait(false);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return await http.GetStringAsync(GitHubRawFilePrefix + Uri.EscapeDataString(fileName), ct).ConfigureAwait(false);
        }
    }

    internal static FlashGbxConfig ImportConfigText(string fileName, string rawText, string? rootOverride = null)
    {
        string safeName = SanitizeCustomFileName(fileName);
        var parsed = FlashGbxConfigParser.Parse(safeName, rawText, FlashGbxConfigSource.UserCustom);
        string dir = GetCustomConfigDirectory(rootOverride);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, safeName), rawText, Encoding.UTF8);
        return parsed;
    }

    internal static bool DeleteCustomConfig(string fileName, string? rootOverride = null)
    {
        string safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName) || safeName != fileName)
            return false;
        string path = Path.Combine(GetCustomConfigDirectory(rootOverride), safeName);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private static string SanitizeCustomFileName(string fileName)
    {
        string baseName = Path.GetFileName((fileName ?? "").Trim());
        if (string.IsNullOrWhiteSpace(baseName))
            throw new InvalidDataException(LocalizedText.T("client", "fgbx_err_bad_filename", "Invalid config file name."));
        if (!baseName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            baseName += ".txt";
        foreach (char bad in Path.GetInvalidFileNameChars())
            baseName = baseName.Replace(bad, '_');
        return baseName;
    }

    private static FavoritesDto LoadPrefs(string? rootOverride = null)
    {
        string path = GetFavoritesPath(rootOverride);
        if (!File.Exists(path)) return new FavoritesDto();
        try
        {
            return JsonSerializer.Deserialize<FavoritesDto>(File.ReadAllText(path, Encoding.UTF8)) ?? new FavoritesDto();
        }
        catch
        {
            return new FavoritesDto();
        }
    }

    private static void SavePrefs(FavoritesDto dto, string? rootOverride = null)
    {
        string path = GetFavoritesPath(rootOverride);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(dto), Encoding.UTF8);
    }

    internal static HashSet<string> GetFavorites(string? rootOverride = null) =>
        new(LoadPrefs(rootOverride).Favorites, StringComparer.OrdinalIgnoreCase);

    internal static bool ToggleFavorite(string fileName, string? rootOverride = null)
    {
        var dto = LoadPrefs(rootOverride);
        int idx = dto.Favorites.FindIndex(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase));
        bool nowFav;
        if (idx >= 0)
        {
            dto.Favorites.RemoveAt(idx);
            nowFav = false;
        }
        else
        {
            dto.Favorites.Add(fileName);
            nowFav = true;
        }
        SavePrefs(dto, rootOverride);
        return nowFav;
    }

    internal static IReadOnlyList<string> GetRecent(string? rootOverride = null) =>
        LoadPrefs(rootOverride).Recent;

    internal static void RecordRecent(string fileName, string? rootOverride = null)
    {
        var dto = LoadPrefs(rootOverride);
        dto.Recent.RemoveAll(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase));
        dto.Recent.Insert(0, fileName);
        if (dto.Recent.Count > MaxRecentItems)
            dto.Recent.RemoveRange(MaxRecentItems, dto.Recent.Count - MaxRecentItems);
        SavePrefs(dto, rootOverride);
    }
}
