using System.Runtime.InteropServices;
using System.Text;

namespace ChisFlashWaterClient.Services;

public static class LanguageService
{
    public static string DefaultLanguageCode
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return GetDefaultLanguageForRegion(System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName);

            // Windows 地区代码为两位字母或三位数字，另留一个终止符。
            var region = new StringBuilder(4);
            return GetDefaultLanguageForRegion(GetUserDefaultGeoName(region, region.Capacity) > 0 ? region.ToString() : string.Empty);
        }
    }

    internal static string GetDefaultLanguageForRegion(string region) =>
        string.Equals(region, "CN", StringComparison.OrdinalIgnoreCase) ? "zh_CN" : "en_US";

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetUserDefaultGeoName([Out] StringBuilder geoName, int geoNameCount);

    public static string LanguagesDirectory =>
        AppAssetPaths.ResolveBundledPath("Languages");

    public static IReadOnlyList<UiLanguage> LoadAvailableLanguages()
    {
        if (!Directory.Exists(LanguagesDirectory))
        {
            return [];
        }

        var result = new List<UiLanguage>();
        foreach (var path in Directory.GetFiles(LanguagesDirectory, "*.ini", SearchOption.TopDirectoryOnly))
        {
            var document = IniDocument.Load(path);
            var code = document.Get("meta", "code", Path.GetFileNameWithoutExtension(path));
            var name = document.Get("meta", "name", code);
            result.Add(new UiLanguage(code, name, document));
        }

        return result
            .OrderBy(static language => language.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static UiLanguage Load(string? preferredCode = null)
    {
        if (!Directory.Exists(LanguagesDirectory))
            Directory.CreateDirectory(LanguagesDirectory);

        var available = LoadAvailableLanguages();
        if (available.Count == 0)
        {
            throw new InvalidOperationException("No language ini files were found.");
        }

        var languageCode = string.IsNullOrWhiteSpace(preferredCode) ? AppConfigService.LoadLanguageCode() : preferredCode;
        var selected = available.FirstOrDefault(language =>
            string.Equals(language.Code, languageCode, StringComparison.OrdinalIgnoreCase));
        if (selected is not null) return selected;

        string defaultCode = DefaultLanguageCode;
        return available.FirstOrDefault(language =>
            string.Equals(language.Code, defaultCode, StringComparison.OrdinalIgnoreCase)) ?? available[0];
    }
}
