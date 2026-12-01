using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChisFlashWaterClient.Services;

internal sealed record ClientReleaseUpdate(Version Version, string Tag, bool IsPrerelease, string AssetName)
{
    private const string Repository = "ChisLightyear/ChisFlash-Tools-Exp";
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        DefaultRequestHeaders = { UserAgent = { new("ChisFlashWaterClient", "1.0") } },
    };

    internal const string ReleasesPage = "https://github.com/" + Repository + "/releases";

    internal string DownloadPage => $"{ReleasesPage}/tag/{Uri.EscapeDataString(Tag)}";
    internal Uri PackageUri => new($"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(Tag)}/{Uri.EscapeDataString(AssetName)}");

    internal async Task DownloadPackageAsync(Stream destination, CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(PackageUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<ClientReleaseUpdate?> FetchLatestAsync()
    {
        using var response = await Client.GetAsync($"https://api.github.com/repos/{Repository}/releases").ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        return FindLatest(document.RootElement);
    }

    internal static ClientReleaseUpdate? FindLatest(JsonElement releases)
    {
        ClientReleaseUpdate? latest = null;
        foreach (JsonElement release in releases.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            string? tag = release.GetProperty("tag_name").GetString();
            Version? version = ParseVersion(tag);
            if (version is null || (latest is not null && version < latest.Version)) continue;
            string? assetName = release.GetProperty("assets").EnumerateArray()
                .Select(asset => asset.GetProperty("name").GetString())
                .FirstOrDefault(name => name is not null && name.StartsWith("ChisFlashWaterClient", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith("win-x64.zip", StringComparison.OrdinalIgnoreCase));
            if (assetName is null) continue;

            bool isPrerelease = release.GetProperty("prerelease").GetBoolean();
            if (latest?.Version == version && (isPrerelease || !latest.IsPrerelease)) continue;
            latest = new(version, tag!, isPrerelease, assetName);
        }
        return latest;
    }

    internal static Version? ParseVersion(string? text)
    {
        Match match = Regex.Match(text ?? string.Empty,
            @"\Av?(?<version>\d+\.\d+)(?:[- ]r(?<revision>\d+))?(?:-\d+(?:\.\d+)+)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        string revision = match.Groups["revision"].Success ? match.Groups["revision"].Value : "0";
        return Version.TryParse(match.Groups["version"].Value + "." + revision, out Version? version) ? version : null;
    }
}
