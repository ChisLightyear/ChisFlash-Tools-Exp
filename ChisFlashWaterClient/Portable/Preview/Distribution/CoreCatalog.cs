using System.Runtime.InteropServices;

namespace ChisFlash.Preview.Distribution;

public static class CoreCatalog
{
    public const string LibretroProviderId = "libretro";
    public const string MgbaCoreId = "mgba";
    public const string SameBoyCoreId = "sameboy";
    public const string DefaultBuildbotBase = "https://buildbot.libretro.com/nightly";

    public static string GetCurrentRid()
    {
        if (OperatingSystem.IsAndroid())
            return "android-arm64";
        if (OperatingSystem.IsWindows())
        {
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => RuntimeInformation.RuntimeIdentifier,
            };
        }
        if (OperatingSystem.IsMacOS())
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        if (OperatingSystem.IsLinux())
        {
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "linux-arm64",
                Architecture.Arm => "linux-arm",
                _ => "linux-x64",
            };
        }
        return RuntimeInformation.RuntimeIdentifier;
    }

    public static string GetNativeExtension(string? rid = null)
    {
        string target = rid ?? GetCurrentRid();
        if (target.StartsWith("win-", StringComparison.OrdinalIgnoreCase)) return ".dll";
        if (target.StartsWith("osx-", StringComparison.OrdinalIgnoreCase)) return ".dylib";
        return ".so";
    }

    public static string GetExpectedLibraryFileName(string libraryBaseName, string? rid = null)
    {
        string target = rid ?? GetCurrentRid();
        string ext = GetNativeExtension(target);
        if (target.StartsWith("android-", StringComparison.OrdinalIgnoreCase))
            return $"{libraryBaseName}_android{ext}";
        return $"{libraryBaseName}{ext}";
    }

    public static string? BuildDownloadUrl(string libraryBaseName, string? rid = null, string? mirrorBaseUrl = null)
    {
        string target = rid ?? GetCurrentRid();
        string baseUrl = string.IsNullOrWhiteSpace(mirrorBaseUrl)
            ? DefaultBuildbotBase
            : mirrorBaseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null;

        string? subPath = target switch
        {
            "win-x64" => $"windows/x86_64/latest/{libraryBaseName}.dll.zip",
            "win-arm64" => $"windows/arm64/latest/{libraryBaseName}.dll.zip",
            "linux-x64" => $"linux/x86_64/latest/{libraryBaseName}.so.zip",
            "linux-arm64" => $"linux/arm64/latest/{libraryBaseName}.so.zip",
            "linux-arm" => $"linux/armhf/latest/{libraryBaseName}.so.zip",
            "osx-x64" => $"apple/osx/x86_64/latest/{libraryBaseName}.dylib.zip",
            "osx-arm64" => $"apple/osx/arm64/latest/{libraryBaseName}.dylib.zip",
            "android-arm64" => $"android/latest/arm64-v8a/{libraryBaseName}_android.so.zip",
            _ => null,
        };
        return subPath is null ? null : $"{baseUrl}/{subPath}";
    }

    public static IReadOnlyList<PreviewCoreDescriptor> GetRecommendedCatalog(string? rid = null, string? mirrorBaseUrl = null)
    {
        string target = rid ?? GetCurrentRid();
        return
        [
            new PreviewCoreDescriptor(
                Id: MgbaCoreId,
                DisplayName: "mGBA (libretro)",
                License: "MPL-2.0",
                SupportedPlatforms: [PreviewPlatform.Gba],
                LibraryBaseName: "mgba_libretro",
                ProviderId: LibretroProviderId,
                DownloadUrl: BuildDownloadUrl("mgba_libretro", target, mirrorBaseUrl),
                IsRecommended: true,
                SourceNote: "Libretro Buildbot"),
            new PreviewCoreDescriptor(
                Id: SameBoyCoreId,
                DisplayName: "SameBoy (libretro)",
                License: "MIT",
                SupportedPlatforms: [PreviewPlatform.Gbc, PreviewPlatform.Gb],
                LibraryBaseName: "sameboy_libretro",
                ProviderId: LibretroProviderId,
                DownloadUrl: BuildDownloadUrl("sameboy_libretro", target, mirrorBaseUrl),
                IsRecommended: true,
                SourceNote: "Libretro Buildbot"),
        ];
    }

    public static PreviewCoreDescriptor? GetRecommendedCore(PreviewPlatform platform, string? rid = null, string? mirrorBaseUrl = null)
    {
        string targetId = platform == PreviewPlatform.Gba ? MgbaCoreId : SameBoyCoreId;
        return GetRecommendedCatalog(rid, mirrorBaseUrl).FirstOrDefault(c => c.Id == targetId);
    }

    public static string InferCoreIdFromFileName(string filePath)
    {
        string name = Path.GetFileNameWithoutExtension(filePath);
        if (name.EndsWith("_libretro_android", StringComparison.OrdinalIgnoreCase))
            name = name[..^"_libretro_android".Length];
        else if (name.EndsWith("_libretro", StringComparison.OrdinalIgnoreCase))
            name = name[..^"_libretro".Length];
        return string.IsNullOrWhiteSpace(name) ? "custom" : name.ToLowerInvariant();
    }

    public static PreviewPlatform[] InferPlatformsFromCoreId(string coreId)
    {
        string id = coreId.ToLowerInvariant();
        if (id.Contains("mgba") || id.Contains("vba") || id.Contains("gpsp") || id.Contains("meteor") || id.Contains("nanoboy"))
            return [PreviewPlatform.Gba];
        if (id.Contains("sameboy") || id.Contains("gambatte") || id.Contains("gearboy") || id.Contains("tgbdual") || id.Contains("bsnes") || id.Contains("vb"))
            return [PreviewPlatform.Gbc, PreviewPlatform.Gb];
        // 未知第三方核心默认允许用户尝试加载
        return [];
    }
}
