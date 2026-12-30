namespace ChisFlashWaterClient.Services;

/// <summary>
/// 跨平台运行资源与用户可写目录解析器：
/// - Windows / Linux 便携目录：只读资源与可写目录均位于 <see cref="AppContext.BaseDirectory"/>。
/// - macOS <c>.app</c> 包（<c>Contents/MacOS</c>）：遵循 Apple TN2206 签名规范，只读资源优先从 <c>Contents/Resources</c> 读取
///   （同时兼容旧版 <c>Contents/MacOS</c> 同级目录），用户可写目录（<c>covers</c> / <c>Assets/Fonts</c> / <c>Cores</c>）
///   统一放到 <c>~/Library/Application Support/ChisFlashWaterClient</c>，避免运行期写入破坏 <c>_CodeSignature/CodeResources</c> 封签。
/// </summary>
public static class AppAssetPaths
{
    public static bool IsMacAppBundle { get; }
    public static string BundledDataDirectory { get; }
    public static string UserMutableDataDirectory { get; }

    static AppAssetPaths()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        (IsMacAppBundle, BundledDataDirectory, UserMutableDataDirectory) =
            ResolveDirectories(OperatingSystem.IsMacOS(), AppContext.BaseDirectory, localAppData);
    }

    internal static (bool IsMacBundle, string BundledDir, string MutableDir) ResolveDirectories(
        bool isMacOS,
        string baseDirectory,
        string localAppData)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(baseDirectory ?? string.Empty);
        if (isMacOS && trimmed.Length > 0)
        {
            string normalized = trimmed.Replace('\\', '/');
            if (normalized.EndsWith("/Contents/MacOS", StringComparison.OrdinalIgnoreCase))
            {
                string contentsDir = Path.GetDirectoryName(trimmed) ?? trimmed;
                string resourcesDir = Path.Combine(contentsDir, "Resources");
                string bundled = Directory.Exists(resourcesDir) ? resourcesDir : trimmed;
                string mutable = !string.IsNullOrWhiteSpace(localAppData)
                    ? Path.Combine(localAppData, "ChisFlashWaterClient")
                    : trimmed;
                return (true, bundled, mutable);
            }
        }

        string fallback = string.IsNullOrWhiteSpace(baseDirectory) ? Directory.GetCurrentDirectory() : baseDirectory;
        return (false, fallback, fallback);
    }

    public static string ResolveBundledPath(params string[] relativeSegments)
    {
        string primary = Path.Combine([BundledDataDirectory, .. relativeSegments]);
        if (!IsMacAppBundle || File.Exists(primary) || Directory.Exists(primary))
            return primary;

        string legacy = Path.Combine([AppContext.BaseDirectory, .. relativeSegments]);
        if (File.Exists(legacy) || Directory.Exists(legacy))
            return legacy;

        return primary;
    }

    public static IEnumerable<string> EnumerateBundledCandidates(params string[] relativeSegments)
    {
        string primary = Path.Combine([BundledDataDirectory, .. relativeSegments]);
        yield return primary;
        if (IsMacAppBundle)
        {
            string legacy = Path.Combine([AppContext.BaseDirectory, .. relativeSegments]);
            if (!string.Equals(primary, legacy, StringComparison.OrdinalIgnoreCase))
                yield return legacy;
        }
    }

    public static string GetMutableSubdirectory(params string[] relativeSegments) =>
        Path.Combine([UserMutableDataDirectory, .. relativeSegments]);
}
