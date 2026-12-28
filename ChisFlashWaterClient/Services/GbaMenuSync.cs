using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ChisFlashWaterClient.Services;

internal sealed record GbaMenuReleaseAsset(string CanonicalFileName, string AssetName, string DownloadUrl);

internal sealed record GbaMenuRelease(
    string Tag,
    bool IsPrerelease,
    IReadOnlyList<GbaMenuReleaseAsset>? Assets = null)
{
    public IReadOnlyList<GbaMenuReleaseAsset> EffectiveAssets => Assets ?? [];
}

internal sealed record GbaMenuSyncSummary(
    string Tag,
    IReadOnlyList<string> UpdatedFiles,
    IReadOnlyList<string> AddedFiles)
{
    public int TotalSynced => UpdatedFiles.Count + AddedFiles.Count;

    public string FormatDetails()
    {
        var parts = new List<string>();
        if (AddedFiles.Count > 0)
            parts.Add($"+{string.Join(", ", AddedFiles.Select(f => GbaMenuSync.FormatDisplayName(f, null)))}");
        if (UpdatedFiles.Count > 0)
            parts.Add($"↻{string.Join(", ", UpdatedFiles.Select(f => GbaMenuSync.FormatDisplayName(f, null)))}");
        return parts.Count > 0 ? string.Join(" · ", parts) : Tag;
    }
}

internal sealed record GbaMenuCatalogEntry(
    string FileName,
    string DisplayName,
    string FilePath,
    string? SourceTag,
    string HeaderTitle,
    bool SupportsCovers,
    bool IsSimplified,
    bool SupportsWl,
    bool IsFromCache);

internal static class GbaMenuSync
{
    private const string Repository = "ChisLightyear/ChisFlash-Multicart-Menus";
    private const string ActiveFile = "active-release.txt";
    private const string CatalogFile = "catalog.json";
    internal const string NsAsset = "menu_NS.gba";
    internal const string NsLiteAsset = "menu_NSLite.gba";
    internal const string LkAsset = "lk_multimenu.gba";
    internal const string WlAsset = "wl_magic_menu.gba";

    private static readonly Regex ReleaseTag = new(@"\Av[0-9]{4}\.[0-9]{2}\.[0-9]{2}(-r[0-9]+)?\z");
    private static readonly Regex SafeGbaFileName = new(@"\A[A-Za-z0-9._-]+\.gba\z", RegexOptions.IgnoreCase);
    private static readonly byte[] WlmiSignature = "WLMI"u8.ToArray();
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(90),
        DefaultRequestHeaders = { UserAgent = { new("ChisFlashWaterClient", "1.0") } },
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class CatalogDocument
    {
        public int Version { get; set; } = 1;
        public string? LatestTag { get; set; }
        public Dictionary<string, CatalogMenuRecord> Menus { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class CatalogMenuRecord
    {
        public string Tag { get; set; } = string.Empty;
        public string AssetName { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public bool SupportsCovers { get; set; }
        public bool IsSimplified { get; set; }
        public bool SupportsWl { get; set; }
    }

    private static string CacheRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ChisFlashWaterClient", "menu-cache");

    internal static bool TryCanonicalizeAssetName(string? rawName, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(rawName)) return false;
        string trimmed = rawName.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') || trimmed.Contains('\\') ||
            !SafeGbaFileName.IsMatch(trimmed))
            return false;

        canonical = trimmed.ToLowerInvariant() switch
        {
            "universal_menu.gba" or "menu_ns.gba" => NsAsset,
            "simplified_ns_menu.gba" or "menu_nslite.gba" => NsLiteAsset,
            "lk_multimenu.gba" => LkAsset,
            "wl_magic_menu.gba" or "lk_multimenu_wl.gba" => WlAsset,
            _ => trimmed,
        };
        return true;
    }

    internal static string FormatDisplayName(string canonicalFileName, string? headerTitle)
    {
        if (canonicalFileName.Equals(NsAsset, StringComparison.OrdinalIgnoreCase)) return "NS";
        if (canonicalFileName.Equals(NsLiteAsset, StringComparison.OrdinalIgnoreCase)) return "NS Lite";
        if (canonicalFileName.Equals(LkAsset, StringComparison.OrdinalIgnoreCase) ||
            canonicalFileName.Equals(WlAsset, StringComparison.OrdinalIgnoreCase)) return "LK";

        string name = Path.GetFileNameWithoutExtension(canonicalFileName);
        if (name.StartsWith("menu_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("menu-", StringComparison.OrdinalIgnoreCase))
            name = name[5..];
        name = name.Replace('_', ' ').Trim();
        if (name.Length > 0) return name;
        if (!string.IsNullOrWhiteSpace(headerTitle)) return headerTitle.Trim();
        return Path.GetFileNameWithoutExtension(canonicalFileName);
    }

    private static bool IsBundledMenuFile(string fileName)
    {
        if (fileName.Equals(NsAsset, StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(NsLiteAsset, StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(LkAsset, StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(WlAsset, StringComparison.OrdinalIgnoreCase))
            return true;
        return fileName.StartsWith("menu_", StringComparison.OrdinalIgnoreCase) &&
               fileName.EndsWith(".gba", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveMenuFilePath(string root, string tag, string canonicalFileName) =>
        Path.Combine(root, tag, canonicalFileName);

    internal static string? GetActiveTag(string? cacheRoot = null)
    {
        string root = cacheRoot ?? CacheRoot;
        string marker = Path.Combine(root, ActiveFile);
        if (File.Exists(marker))
        {
            string tag = File.ReadAllText(marker).Trim();
            if (ReleaseTag.IsMatch(tag)) return tag;
        }
        var catalog = LoadCatalog(root);
        return catalog.LatestTag is { } latest && ReleaseTag.IsMatch(latest) ? latest : null;
    }

    internal static string? GetActiveMenuDirectory(string? cacheRoot = null)
    {
        string root = cacheRoot ?? CacheRoot;
        string? tag = GetActiveTag(root);
        if (tag is null) return null;
        string directory = Path.Combine(root, tag);
        if (!Directory.Exists(directory)) return null;
        return Directory.EnumerateFiles(directory, "*.gba").Any() ? directory : null;
    }

    internal static string? TryGetSyncedMenuPath(string canonicalFileName, string? cacheRoot = null)
    {
        if (!TryCanonicalizeAssetName(canonicalFileName, out string canonical)) return null;
        string root = cacheRoot ?? CacheRoot;
        var catalog = LoadCatalog(root);
        if (catalog.Menus.TryGetValue(canonical, out var record) && ReleaseTag.IsMatch(record.Tag))
        {
            string path = ResolveMenuFilePath(root, record.Tag, canonical);
            if (File.Exists(path)) return path;
        }
        if (GetActiveMenuDirectory(root) is string activeDir)
        {
            string fallback = Path.Combine(activeDir, canonical);
            if (File.Exists(fallback)) return fallback;
        }
        return null;
    }

    internal static string? GetBundledTag()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "menu-version.txt");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    private static Version? ParseVersion(string? tag) =>
        Version.TryParse(tag?.TrimStart('v').Replace("-r", "."), out var version) ? version : null;

    private static CatalogDocument LoadCatalog(string root)
    {
        var doc = new CatalogDocument();
        string catalogPath = Path.Combine(root, CatalogFile);
        if (File.Exists(catalogPath))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<CatalogDocument>(File.ReadAllText(catalogPath), JsonOptions);
                if (parsed is not null)
                {
                    doc.Version = parsed.Version;
                    doc.LatestTag = parsed.LatestTag;
                    if (parsed.Menus is not null)
                    {
                        foreach (var (key, value) in parsed.Menus)
                        {
                            if (value is null || !TryCanonicalizeAssetName(key, out string canonical) || !ReleaseTag.IsMatch(value.Tag))
                                continue;
                            if (File.Exists(ResolveMenuFilePath(root, value.Tag, canonical)))
                                doc.Menus[canonical] = value;
                        }
                    }
                    return doc;
                }
            }
            catch { }
        }

        // 兼容旧版仅写 active-release.txt 的缓存目录
        string marker = Path.Combine(root, ActiveFile);
        if (File.Exists(marker))
        {
            string tag = File.ReadAllText(marker).Trim();
            if (ReleaseTag.IsMatch(tag))
            {
                string dir = Path.Combine(root, tag);
                if (Directory.Exists(dir))
                {
                    doc.LatestTag = tag;
                    foreach (string file in Directory.EnumerateFiles(dir, "*.gba"))
                    {
                        string fileName = Path.GetFileName(file);
                        if (!TryCanonicalizeAssetName(fileName, out string canonical)) continue;
                        try
                        {
                            byte[] data = File.ReadAllBytes(file);
                            if (!WaterCartScanner.HasValidGbaHeader(data)) continue;
                            doc.Menus[canonical] = BuildCatalogRecord(tag, fileName, data);
                        }
                        catch { }
                    }
                }
            }
        }

        return doc;
    }

    private static void SaveCatalog(string root, CatalogDocument doc)
    {
        Directory.CreateDirectory(root);
        string? latest = doc.Menus.Values
            .Select(v => v.Tag)
            .Where(t => ReleaseTag.IsMatch(t))
            .OrderByDescending(ParseVersion)
            .FirstOrDefault() ?? doc.LatestTag;
        doc.LatestTag = latest;

        string catalogPath = Path.Combine(root, CatalogFile);
        string tempCatalog = Path.Combine(root, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(tempCatalog, JsonSerializer.Serialize(doc, JsonOptions) + "\n");
            File.Move(tempCatalog, catalogPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempCatalog)) File.Delete(tempCatalog);
        }

        if (!string.IsNullOrWhiteSpace(latest) && ReleaseTag.IsMatch(latest))
        {
            string marker = Path.Combine(root, ActiveFile);
            string tempMarker = Path.Combine(root, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(tempMarker, latest + "\n");
                File.Move(tempMarker, marker, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempMarker)) File.Delete(tempMarker);
            }
        }
    }

    private static CatalogMenuRecord BuildCatalogRecord(string tag, string assetName, byte[] data) => new()
    {
        Tag = tag,
        AssetName = assetName,
        Title = WaterCartScanner.DecodeGbaHeaderTitle(data).Trim(),
        SupportsCovers = GbaMenuRomService.SupportsCovers(data),
        IsSimplified = GbaMenuRomService.HasSimplifiedNsMenuSignature(data),
        SupportsWl = HasWlmiSignature(data),
    };

    private static bool HasWlmiSignature(ReadOnlySpan<byte> data) => data.IndexOf(WlmiSignature) >= 0;

    internal static void ValidateDownloadedMenuAsset(string canonicalFileName, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!WaterCartScanner.HasValidGbaHeader(data))
            throw new InvalidOperationException(LocalizedText.Tf(
                "ui", "sync_gba_menu_invalid",
                "The release asset {0} is not a valid GBA menu ROM.", canonicalFileName));

        if (data.Length > WaterMagicUpgradeBuilder.WlItemListOffset)
            throw new InvalidOperationException(LocalizedText.Tf(
                "error", "universal_menu_too_large",
                "The menu ROM {0} is too large and overlaps the reserved item list at 0x{1:X6}.",
                canonicalFileName, WaterMagicUpgradeBuilder.WlItemListOffset));

        if (canonicalFileName.Equals(NsAsset, StringComparison.OrdinalIgnoreCase) &&
            !GbaMenuRomService.HasUniversalMenuSignature(data))
            throw new InvalidOperationException(LocalizedText.T(
                "ui", "sync_gba_menu_invalid", "The release asset menu_NS.gba is missing the NS signature."));

        if (canonicalFileName.Equals(NsLiteAsset, StringComparison.OrdinalIgnoreCase) &&
            !GbaMenuRomService.HasSimplifiedNsMenuSignature(data))
            throw new InvalidOperationException(LocalizedText.T(
                "ui", "sync_gba_menu_invalid", "The release asset menu_NSLite.gba is missing the NS Lite signature."));

        if (canonicalFileName.Equals(WlAsset, StringComparison.OrdinalIgnoreCase) &&
            !HasWlmiSignature(data))
            throw new InvalidOperationException(LocalizedText.T(
                "ui", "sync_gba_menu_invalid", "The release asset wl_magic_menu.gba is missing the WLMI signature."));
    }

    internal static async Task<List<GbaMenuRelease>> GetReleasesAsync(
        CancellationToken cancellationToken = default, HttpClient? client = null)
    {
        using var response = await (client ?? Client).GetAsync(
            $"https://api.github.com/repos/{Repository}/releases?per_page=20", cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ReadReleases(document.RootElement);
    }

    internal static List<GbaMenuRelease> ReadReleases(JsonElement releases)
    {
        var result = new List<GbaMenuRelease>();
        foreach (JsonElement release in releases.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean()) continue;
            string tag = release.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!ReleaseTag.IsMatch(tag)) continue;

            var byCanonical = new Dictionary<string, GbaMenuReleaseAsset>(StringComparer.OrdinalIgnoreCase);
            if (release.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsProp.EnumerateArray())
                {
                    string assetName = asset.GetProperty("name").GetString() ?? string.Empty;
                    if (!TryCanonicalizeAssetName(assetName, out string canonical)) continue;
                    string downloadUrl = asset.TryGetProperty("browser_download_url", out var urlProp) &&
                                         urlProp.GetString() is { Length: > 0 } rawUrl
                        ? rawUrl
                        : $"https://github.com/{Repository}/releases/download/{tag}/{Uri.EscapeDataString(assetName)}";
                    if (!byCanonical.TryGetValue(canonical, out var existing) ||
                        (string.Equals(assetName, canonical, StringComparison.Ordinal) &&
                         !string.Equals(existing.AssetName, canonical, StringComparison.Ordinal)))
                    {
                        byCanonical[canonical] = new GbaMenuReleaseAsset(canonical, assetName, downloadUrl);
                    }
                }
            }

            if (byCanonical.Count > 0)
            {
                bool prerelease = release.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean();
                var orderedAssets = byCanonical.Values
                    .OrderBy(a => a.CanonicalFileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                result.Add(new(tag, prerelease, orderedAssets));
            }
        }
        return result.OrderByDescending(release => ParseVersion(release.Tag)).ToList();
    }

    internal static async Task<GbaMenuSyncSummary?> SyncLatestAsync(
        string? cacheRoot = null, HttpClient? client = null, CancellationToken cancellationToken = default,
        string? bundledTagOverride = null, string? bundledAssetsDirOverride = null)
    {
        var releases = await GetReleasesAsync(cancellationToken, client).ConfigureAwait(false);
        if (releases.Count == 0) return null;

        // 按文件名选取各 Release 中最新的版本，支持热修增量发布与新主题菜单自动发现。
        var desired = new Dictionary<string, (string Tag, GbaMenuReleaseAsset Asset)>(StringComparer.OrdinalIgnoreCase);
        foreach (var release in releases)
        {
            foreach (var asset in release.EffectiveAssets)
            {
                if (!desired.ContainsKey(asset.CanonicalFileName))
                    desired[asset.CanonicalFileName] = (release.Tag, asset);
            }
        }
        if (desired.Count == 0) return null;

        string root = cacheRoot ?? CacheRoot;
        string bundledDir = bundledAssetsDirOverride ?? Path.Combine(AppContext.BaseDirectory, "Assets");
        var bundledVersion = ParseVersion(bundledTagOverride ?? GetBundledTag());
        var catalog = LoadCatalog(root);

        var toDownload = new List<(string Tag, GbaMenuReleaseAsset Asset, bool IsNew)>();
        foreach (var (canonical, target) in desired)
        {
            var targetVersion = ParseVersion(target.Tag);
            if (targetVersion is null) continue;

            if (catalog.Menus.TryGetValue(canonical, out var cached) &&
                File.Exists(ResolveMenuFilePath(root, cached.Tag, canonical)))
            {
                var cachedVersion = ParseVersion(cached.Tag);
                if (cachedVersion is null || targetVersion > cachedVersion)
                    toDownload.Add((target.Tag, target.Asset, false));
                continue;
            }

            if (File.Exists(Path.Combine(bundledDir, canonical)))
            {
                if (bundledVersion is null || targetVersion > bundledVersion)
                    toDownload.Add((target.Tag, target.Asset, false));
                continue;
            }

            // 缓存与随包均无的新增菜单，一律同步拉取。
            toDownload.Add((target.Tag, target.Asset, true));
        }

        if (toDownload.Count == 0) return null;
        return await DownloadAndCommitAsync(root, catalog, toDownload, client ?? Client, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<GbaMenuSyncSummary> SyncAsync(GbaMenuRelease release, string? cacheRoot = null, HttpClient? client = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(release.Tag);
        if (!ReleaseTag.IsMatch(release.Tag)) throw new ArgumentException("Invalid menu release tag.");

        var assets = release.EffectiveAssets;
        if (assets.Count == 0)
        {
            var all = await GetReleasesAsync(cancellationToken, client).ConfigureAwait(false);
            assets = all.FirstOrDefault(r => string.Equals(r.Tag, release.Tag, StringComparison.Ordinal))?.EffectiveAssets ?? [];
        }
        if (assets.Count == 0)
            throw new InvalidOperationException(LocalizedText.T("ui", "sync_gba_menu_empty", "No published release contains valid GBA menu files."));

        string root = cacheRoot ?? CacheRoot;
        string bundledDir = Path.Combine(AppContext.BaseDirectory, "Assets");
        var catalog = LoadCatalog(root);
        var toDownload = assets.Select(asset =>
        {
            bool existed = catalog.Menus.ContainsKey(asset.CanonicalFileName) ||
                           File.Exists(Path.Combine(bundledDir, asset.CanonicalFileName));
            return (release.Tag, asset, !existed);
        }).ToList();

        return await DownloadAndCommitAsync(root, catalog, toDownload, client ?? Client, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<GbaMenuSyncSummary> DownloadAndCommitAsync(
        string root,
        CatalogDocument catalog,
        IReadOnlyList<(string Tag, GbaMenuReleaseAsset Asset, bool IsNew)> targets,
        HttpClient http,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(root);
        var results = await Task.WhenAll(targets.Select(async item =>
        {
            string targetPath = ResolveMenuFilePath(root, item.Tag, item.Asset.CanonicalFileName);
            byte[] data;
            if (File.Exists(targetPath))
            {
                data = await File.ReadAllBytesAsync(targetPath, cancellationToken).ConfigureAwait(false);
                try { ValidateDownloadedMenuAsset(item.Asset.CanonicalFileName, data); }
                catch
                {
                    data = await http.GetByteArrayAsync(item.Asset.DownloadUrl, cancellationToken).ConfigureAwait(false);
                    ValidateDownloadedMenuAsset(item.Asset.CanonicalFileName, data);
                }
            }
            else
            {
                data = await http.GetByteArrayAsync(item.Asset.DownloadUrl, cancellationToken).ConfigureAwait(false);
                ValidateDownloadedMenuAsset(item.Asset.CanonicalFileName, data);
            }
            return (item.Tag, item.Asset, item.IsNew, Data: data);
        })).ConfigureAwait(false);

        string staging = Path.Combine(root, $".incoming-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var updated = new List<string>();
        var added = new List<string>();
        try
        {
            foreach (var entry in results)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string stagedFile = Path.Combine(staging, $"{entry.Tag}__{entry.Asset.CanonicalFileName}");
                await File.WriteAllBytesAsync(stagedFile, entry.Data, cancellationToken).ConfigureAwait(false);

                string versionDir = Path.Combine(root, entry.Tag);
                Directory.CreateDirectory(versionDir);
                string finalPath = Path.Combine(versionDir, entry.Asset.CanonicalFileName);
                File.Move(stagedFile, finalPath, overwrite: true);

                catalog.Menus[entry.Asset.CanonicalFileName] = BuildCatalogRecord(entry.Tag, entry.Asset.AssetName, entry.Data);
                if (entry.IsNew) added.Add(entry.Asset.CanonicalFileName);
                else updated.Add(entry.Asset.CanonicalFileName);
            }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); } catch { }
            }
        }

        string newestTag = results.Select(r => r.Tag).OrderByDescending(ParseVersion).First();
        SaveCatalog(root, catalog);
        return new GbaMenuSyncSummary(newestTag, updated, added);
    }

    internal static IReadOnlyList<GbaMenuCatalogEntry> GetAvailableMenus(
        bool usesWlLayout,
        string? cacheRoot = null,
        string? bundledAssetsDirOverride = null)
    {
        string root = cacheRoot ?? CacheRoot;
        string bundledDir = bundledAssetsDirOverride ?? Path.Combine(AppContext.BaseDirectory, "Assets");
        string? bundledTag = GetBundledTag();
        var merged = new Dictionary<string, GbaMenuCatalogEntry>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(bundledDir))
        {
            foreach (string path in Directory.EnumerateFiles(bundledDir, "*.gba"))
            {
                string fileName = Path.GetFileName(path);
                if (!IsBundledMenuFile(fileName)) continue;
                if (!TryCanonicalizeAssetName(fileName, out string canonical)) continue;
                try
                {
                    byte[] data = File.ReadAllBytes(path);
                    if (!WaterCartScanner.HasValidGbaHeader(data)) continue;
                    string title = WaterCartScanner.DecodeGbaHeaderTitle(data).Trim();
                    merged[canonical] = new GbaMenuCatalogEntry(
                        canonical,
                        FormatDisplayName(canonical, title),
                        path,
                        bundledTag,
                        title,
                        GbaMenuRomService.SupportsCovers(data),
                        GbaMenuRomService.HasSimplifiedNsMenuSignature(data),
                        HasWlmiSignature(data),
                        IsFromCache: false);
                }
                catch { }
            }
        }

        var catalog = LoadCatalog(root);
        foreach (var (canonical, record) in catalog.Menus)
        {
            string path = ResolveMenuFilePath(root, record.Tag, canonical);
            if (!File.Exists(path)) continue;
            merged[canonical] = new GbaMenuCatalogEntry(
                canonical,
                FormatDisplayName(canonical, record.Title),
                path,
                record.Tag,
                record.Title,
                record.SupportsCovers,
                record.IsSimplified,
                record.SupportsWl,
                IsFromCache: true);
        }

        var list = new List<GbaMenuCatalogEntry>();
        foreach (var entry in merged.Values)
        {
            // LK 经典与水线菜单合并为单个 LK 选项，按当前卡型布局选择对应二进制。
            if (entry.FileName.Equals(LkAsset, StringComparison.OrdinalIgnoreCase))
            {
                if (!usesWlLayout || !merged.ContainsKey(WlAsset))
                    list.Add(entry);
                continue;
            }
            if (entry.FileName.Equals(WlAsset, StringComparison.OrdinalIgnoreCase))
            {
                if (usesWlLayout)
                    list.Add(entry);
                continue;
            }

            if (entry.FileName.Equals(NsAsset, StringComparison.OrdinalIgnoreCase) ||
                entry.FileName.Equals(NsLiteAsset, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(entry);
                continue;
            }

            // 其余新增/主题菜单按卡型布局过滤兼容性。
            bool compatible = usesWlLayout
                ? (entry.SupportsWl || entry.SupportsCovers)
                : (!entry.SupportsWl || entry.SupportsCovers);
            if (compatible)
                list.Add(entry);
        }

        return list
            .OrderBy(e => e.FileName.Equals(NsAsset, StringComparison.OrdinalIgnoreCase) ? 0
                : e.FileName.Equals(NsLiteAsset, StringComparison.OrdinalIgnoreCase) ? 1
                : e.FileName.Equals(LkAsset, StringComparison.OrdinalIgnoreCase) ||
                  e.FileName.Equals(WlAsset, StringComparison.OrdinalIgnoreCase) ? 3
                : 2)
            .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
