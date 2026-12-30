using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;

namespace ChisFlashWaterClient.Services;

public enum OnlineCoverSourceMode
{
    Cdn,
    Libretro,
    Off,
}

public enum OnlineCoverArtKind
{
    Boxart,
    Title,
    Snap,
}

public sealed record GbaGameIndexEntry(string GameCode, string GameName, string Version);

public sealed record OnlineCoverFetchResult(
    bool Found,
    string? LocalPath,
    string? MatchedFileName,
    bool FromCache,
    string? Error);

/// <summary>
/// 跨平台公开在线封面库服务（libretro-thumbnails + jsDelivr CDN 回落 + 本地缓存）。
/// 仅依赖纯 .NET 与嵌入的 4 位 GBA 游戏码索引，便于桌面端与后续安卓端直接共用。
/// </summary>
public static class OnlineCoverCatalogService
{
    private const string EmbeddedIndexName = "ChisFlashWaterClient.gba-game-index.csv";
    private const int MinValidPngBytes = 64;
    private const int MaxValidPngBytes = 8 * 1024 * 1024;
    private const int MaxCandidateFileNames = 6;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<GbaGameIndexEntry>>> IndexLazy =
        new(LoadIndexInternal);

    private static readonly HttpClient SharedClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        DefaultRequestHeaders = { UserAgent = { new("ChisFlashWaterClient", "1.0") } },
    };

    public static IReadOnlyDictionary<string, IReadOnlyList<GbaGameIndexEntry>> LoadIndex() => IndexLazy.Value;

    public static string NormalizeGameCode(string? gameCode)
    {
        string normalized = (gameCode ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length != 4 || normalized == "0000") return string.Empty;
        foreach (char ch in normalized)
        {
            if (ch < '0' || ch > 'Z' || (ch > '9' && ch < 'A')) return string.Empty;
        }
        return normalized;
    }

    public static IReadOnlyList<GbaGameIndexEntry> FindIndexEntries(string? gameCode)
    {
        string code = NormalizeGameCode(gameCode);
        if (code.Length != 4) return [];

        var index = LoadIndex();
        if (index.TryGetValue(code, out var exact)) return exact;

        // 对容易混淆的 0 ↔ O 做单一命中容错。
        var variants = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { code };
        for (int i = 0; i < code.Length; i++)
        {
            char replacement = code[i] switch { '0' => 'O', 'O' => '0', _ => '\0' };
            if (replacement == '\0') continue;
            foreach (string existing in variants.ToArray())
            {
                char[] chars = existing.ToCharArray();
                chars[i] = replacement;
                variants.Add(new string(chars));
            }
        }

        var matches = variants
            .Where(v => !string.Equals(v, code, StringComparison.OrdinalIgnoreCase))
            .Select(v => index.TryGetValue(v, out var list) ? list : null)
            .Where(list => list is { Count: > 0 })
            .ToList();
        return matches.Count == 1 ? matches[0]! : [];
    }

    public static string SanitizeLibretroName(string name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name)
        {
            sb.Append(ch switch
            {
                '&' or '*' or '/' or ':' or '`' or '<' or '>' or '?' or '\\' or '|' or '"' => '_',
                _ => ch,
            });
        }
        return sb.ToString();
    }

    public static IReadOnlyList<string> BuildCandidateFileNames(string? gameCode)
    {
        var entries = FindIndexEntries(gameCode);
        if (entries.Count == 0) return [];

        var primary = new List<string>();
        var secondary = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(List<string> target, string candidate)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && seen.Add(candidate))
                target.Add(candidate);
        }

        // 先排常规零售版，再排 Proto / Beta / Virtual Console / Switch 等衍生版本。
        var ordered = entries
            .OrderBy(e => IsSecondaryVersion(e.Version) ? 1 : 0)
            .ToList();

        foreach (var entry in ordered)
        {
            string baseName = SanitizeLibretroName(entry.GameName.Trim());
            if (baseName.Length == 0) continue;

            string[] tags = entry.Version
                .Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tags.Length == 0) continue;

            bool isSecondary = IsSecondaryVersion(entry.Version);
            var target = isSecondary ? secondary : primary;
            string firstTag = SanitizeLibretroName(tags[0]);
            Add(target, $"{baseName} ({firstTag}).png");

            if (tags.Length >= 2)
            {
                string combined = string.Join(" ", tags.Take(2).Select(t => $"({SanitizeLibretroName(t)})"));
                Add(target, $"{baseName} {combined}.png");
            }
        }

        var result = new List<string>(MaxCandidateFileNames);
        foreach (string item in primary.Concat(secondary))
        {
            result.Add(item);
            if (result.Count >= MaxCandidateFileNames) break;
        }
        return result;
    }

    public static IReadOnlyList<string> BuildCandidateUrls(
        string fileName,
        OnlineCoverArtKind artKind,
        OnlineCoverSourceMode sourceMode)
    {
        if (sourceMode == OnlineCoverSourceMode.Off || string.IsNullOrWhiteSpace(fileName))
            return [];

        string folder = artKind switch
        {
            OnlineCoverArtKind.Title => "Named_Titles",
            OnlineCoverArtKind.Snap => "Named_Snaps",
            _ => "Named_Boxarts",
        };

        string cdnUrl =
            $"https://cdn.jsdelivr.net/gh/libretro-thumbnails/Nintendo_-_Game_Boy_Advance@master/{folder}/{Uri.EscapeDataString(fileName)}";
        string libretroUrl =
            $"https://thumbnails.libretro.com/Nintendo%20-%20Game%20Boy%20Advance/{folder}/{EscapeLibretroPath(fileName)}";

        return sourceMode == OnlineCoverSourceMode.Libretro
            ? [libretroUrl, cdnUrl]
            : [cdnUrl, libretroUrl];
    }

    public static string GetCachePath(
        string gameCode,
        OnlineCoverArtKind artKind = OnlineCoverArtKind.Boxart,
        string? coversRoot = null)
    {
        string code = NormalizeGameCode(gameCode);
        if (code.Length != 4)
            throw new ArgumentException("Invalid 4-character GBA game code.", nameof(gameCode));
        string sub = artKind switch
        {
            OnlineCoverArtKind.Title => "title",
            OnlineCoverArtKind.Snap => "snap",
            _ => "boxart",
        };
        string root = string.IsNullOrWhiteSpace(coversRoot)
            ? GetDefaultCoversDirectory()
            : Path.GetFullPath(coversRoot);
        return Path.Combine(root, "online", sub, code + ".png");
    }

    public static string GetDefaultCoversDirectory()
    {
        if (AppAssetPaths.IsMacAppBundle)
            return AppAssetPaths.GetMutableSubdirectory("covers");
#if CLIENT_SINGLE_EXE
        string baseDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
#else
        string baseDirectory = AppContext.BaseDirectory;
#endif
        return Path.Combine(baseDirectory, "covers");
    }

    public static bool IsValidPng(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < MinValidPngBytes || bytes.Length > MaxValidPngBytes)
            return false;
        return bytes[..PngSignature.Length].SequenceEqual(PngSignature);
    }

    public static string? TryGetCachedCoverPath(
        string? gameCode,
        OnlineCoverArtKind artKind = OnlineCoverArtKind.Boxart,
        string? coversRoot = null)
    {
        string code = NormalizeGameCode(gameCode);
        if (code.Length != 4) return null;
        try
        {
            string path = GetCachePath(code, artKind, coversRoot);
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length < MinValidPngBytes || info.Length > MaxValidPngBytes) return null;
            Span<byte> header = stackalloc byte[PngSignature.Length];
            using var fs = File.OpenRead(path);
            if (fs.Read(header) != PngSignature.Length) return null;
            return header.SequenceEqual(PngSignature) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<OnlineCoverFetchResult> FetchGbaCoverAsync(
        string? gameCode,
        OnlineCoverArtKind artKind = OnlineCoverArtKind.Boxart,
        OnlineCoverSourceMode sourceMode = OnlineCoverSourceMode.Cdn,
        string? coversRoot = null,
        bool forceRefresh = false,
        CancellationToken ct = default,
        HttpClient? httpClient = null)
    {
        string code = NormalizeGameCode(gameCode);
        if (code.Length != 4)
            return new(false, null, null, false, "Invalid game code.");

        if (!forceRefresh && TryGetCachedCoverPath(code, artKind, coversRoot) is { } cached)
            return new(true, cached, Path.GetFileName(cached), true, null);

        if (sourceMode == OnlineCoverSourceMode.Off)
            return new(false, null, null, false, "Online covers are disabled.");

        var candidates = BuildCandidateFileNames(code);
        if (candidates.Count == 0)
            return new(false, null, null, false, $"Game code {code} not found in index.");

        HttpClient client = httpClient ?? SharedClient;
        string? lastError = null;

        foreach (string fileName in candidates)
        {
            foreach (string url in BuildCandidateUrls(fileName, artKind, sourceMode))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct)
                        .ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        continue;
                    if (!response.IsSuccessStatusCode)
                    {
                        lastError = $"HTTP {(int)response.StatusCode}";
                        continue;
                    }

                    byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    if (!IsValidPng(bytes))
                    {
                        lastError = "Invalid PNG payload.";
                        continue;
                    }

                    string cachePath = GetCachePath(code, artKind, coversRoot);
                    Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                    string temp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
                        File.Move(temp, cachePath, overwrite: true);
                    }
                    finally
                    {
                        if (File.Exists(temp))
                        {
                            try { File.Delete(temp); } catch { }
                        }
                    }
                    return new(true, cachePath, fileName, false, null);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
                {
                    lastError = ex.Message;
                }
            }
        }

        return new(false, null, null, false, lastError);
    }

    private static bool IsSecondaryVersion(string version) =>
        version.Contains("Proto", StringComparison.OrdinalIgnoreCase) ||
        version.Contains("Beta", StringComparison.OrdinalIgnoreCase) ||
        version.Contains("Virtual Console", StringComparison.OrdinalIgnoreCase) ||
        version.Contains("Switch", StringComparison.OrdinalIgnoreCase) ||
        version.Contains("Collection", StringComparison.OrdinalIgnoreCase) ||
        version.Contains("Demo", StringComparison.OrdinalIgnoreCase) ||
        version.Contains("Unl", StringComparison.OrdinalIgnoreCase);

    private static string EscapeLibretroPath(string fileName)
    {
        var sb = new StringBuilder(fileName.Length + 16);
        foreach (char ch in fileName)
        {
            if (ch is ',' or '(' or ')' or '-' or '_' or '.' or '!' or '\'' or '+' ||
                (ch >= '0' && ch <= '9') ||
                (ch >= 'A' && ch <= 'Z') ||
                (ch >= 'a' && ch <= 'z'))
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append(Uri.EscapeDataString(ch.ToString()));
            }
        }
        return sb.ToString();
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<GbaGameIndexEntry>> LoadIndexInternal()
    {
        var map = new Dictionary<string, List<GbaGameIndexEntry>>(StringComparer.OrdinalIgnoreCase);
        Assembly assembly = typeof(OnlineCoverCatalogService).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(EmbeddedIndexName);
        if (stream is null)
            return new Dictionary<string, IReadOnlyList<GbaGameIndexEntry>>(StringComparer.OrdinalIgnoreCase);

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string? headerLine = reader.ReadLine();
        if (headerLine is null)
            return new Dictionary<string, IReadOnlyList<GbaGameIndexEntry>>(StringComparer.OrdinalIgnoreCase);

        string[] headers = ParseCsvLine(headerLine.TrimStart('\uFEFF'));
        int codeCol = FindColumn(headers, "game_code");
        int nameCol = FindColumn(headers, "game_name");
        int verCol = FindColumn(headers, "version");
        if (codeCol < 0 || nameCol < 0 || verCol < 0)
            return new Dictionary<string, IReadOnlyList<GbaGameIndexEntry>>(StringComparer.OrdinalIgnoreCase);

        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] fields = ParseCsvLine(line);
            if (fields.Length <= Math.Max(codeCol, Math.Max(nameCol, verCol))) continue;
            string code = NormalizeGameCode(fields[codeCol]);
            if (code.Length != 4) continue;
            string name = fields[nameCol].Trim();
            string ver = fields[verCol].Trim();
            if (name.Length == 0) continue;

            if (!map.TryGetValue(code, out var list))
            {
                list = [];
                map[code] = list;
            }
            list.Add(new GbaGameIndexEntry(code, name, ver));
        }

        return map.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<GbaGameIndexEntry>)pair.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    private static int FindColumn(string[] headers, string name)
    {
        for (int i = 0; i < headers.Length; i++)
        {
            if (string.Equals(headers[i].Trim(), name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static string[] ParseCsvLine(string line)
    {
        var fields = new List<string>(4);
        var current = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        fields.Add(current.ToString());
        return fields.ToArray();
    }
}
