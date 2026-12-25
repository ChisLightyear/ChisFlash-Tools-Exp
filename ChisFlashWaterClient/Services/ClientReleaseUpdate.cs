using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChisFlashWaterClient.Services;

internal sealed record ClientReleaseUpdate(Version Version, string Tag, bool IsPrerelease, string AssetName)
{
    private const string Repository = "ChisLightyear/ChisFlash-Tools-Exp";
    private static readonly HttpClient ApiClient = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
        DefaultRequestHeaders = { UserAgent = { new("ChisFlashWaterClient", "1.0") } },
    };
    private static readonly HttpClient DownloadClient = new()
    {
        Timeout = TimeSpan.FromMinutes(10),
        DefaultRequestHeaders = { UserAgent = { new("ChisFlashWaterClient", "1.0") } },
    };

    internal const string ReleasesPage = "https://github.com/" + Repository + "/releases";

    internal string DownloadPage => $"{ReleasesPage}/tag/{Uri.EscapeDataString(Tag)}";
    internal Uri PackageUri => new($"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(Tag)}/{Uri.EscapeDataString(AssetName)}");

    internal static string GetCurrentAssetSuffix()
    {
#if CHIS_ANDROID
        return "-android-arm64.apk";
#else
        if (OperatingSystem.IsAndroid()) return "-android-arm64.apk";
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
            return arch == Architecture.Arm64 ? "-win-arm64.zip" : "-win-x64.zip";
        if (OperatingSystem.IsMacOS())
            return arch == Architecture.Arm64 ? "-osx-arm64.tar.gz" : "-osx-x64.tar.gz";
        if (OperatingSystem.IsLinux())
        {
            return arch switch
            {
                Architecture.Arm64 => "-linux-arm64.tar.gz",
                Architecture.Arm => "-linux-arm.tar.gz",
                _ => "-linux-x64.tar.gz",
            };
        }
        return "-win-x64.zip";
#endif
    }

    internal Task DownloadPackageAsync(Stream destination, CancellationToken cancellationToken) =>
        DownloadPackageAsync(destination, null, cancellationToken);

    internal async Task DownloadPackageAsync(Stream destination, Action<long, long?>? onProgress, CancellationToken cancellationToken)
    {
        using var response = await DownloadClient.GetAsync(PackageUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        byte[] buffer = new byte[65536];
        long downloaded = 0;
        long lastReport = -1;
        while (true)
        {
            int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            downloaded += read;
            if (onProgress is not null && (lastReport < 0 || downloaded - lastReport >= 65536 || (totalBytes.HasValue && downloaded >= totalBytes.Value)))
            {
                lastReport = downloaded;
                onProgress(downloaded, totalBytes);
            }
        }
        onProgress?.Invoke(downloaded, totalBytes);
    }

    internal static async Task<ClientReleaseUpdate?> FetchLatestAsync(string? assetSuffix = null, CancellationToken cancellationToken = default)
    {
        using var response = await ApiClient.GetAsync($"https://api.github.com/repos/{Repository}/releases", cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return FindLatest(document.RootElement, assetSuffix);
    }

    internal static ClientReleaseUpdate? FindLatest(JsonElement releases, string? assetSuffix = null)
    {
        string suffix = string.IsNullOrWhiteSpace(assetSuffix) ? GetCurrentAssetSuffix() : assetSuffix;
        ClientReleaseUpdate? latest = null;
        foreach (JsonElement release in releases.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean()) continue;
            string? tag = release.GetProperty("tag_name").GetString();
            Version? version = ParseVersion(tag);
            if (version is null || (latest is not null && version < latest.Version)) continue;

            string? assetName = null;
            if (release.TryGetProperty("assets", out var assetsProp))
            {
                foreach (JsonElement asset in assetsProp.EnumerateArray())
                {
                    string? name = asset.GetProperty("name").GetString();
                    if (name is null) continue;
                    bool prefixOk = name.StartsWith("ChisFlash-Water-", StringComparison.OrdinalIgnoreCase) ||
                                    name.StartsWith("ChisFlashWaterClient", StringComparison.OrdinalIgnoreCase);
                    if (prefixOk && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        assetName = name;
                        break;
                    }
                }
            }
            if (assetName is null) continue;

            bool isPrerelease = release.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean();
            if (latest?.Version == version && (isPrerelease || !latest.IsPrerelease)) continue;
            latest = new(version, tag!, isPrerelease, assetName);
        }
        return latest;
    }

    internal static Version? ParseVersion(string? text)
    {
        string normalized = (text ?? string.Empty).Trim();
        // 支持 "v2.046-r47"、"2.046 r47 Beta"、"2.046 r47"、"2.0.46.47" 等格式，统一归一为 Version(2, 46, rev)
        Match match = Regex.Match(normalized,
            @"\Av?(?<major>\d+)\.(?:0\.)?(?<minor>\d+)(?:[- .]+r?(?<revision>\d+))?(?:[- ]+(?:beta|alpha|rc|preview|\d+(?:\.\d+)*))*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        if (!int.TryParse(match.Groups["major"].Value, out int major) ||
            !int.TryParse(match.Groups["minor"].Value, out int minor))
            return null;
        int revision = 0;
        if (match.Groups["revision"].Success && !int.TryParse(match.Groups["revision"].Value, out revision))
            return null;
        return new Version(major, minor, revision);
    }
}
