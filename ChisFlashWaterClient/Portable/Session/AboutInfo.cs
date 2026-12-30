using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed record AboutLinkEntry(string Label, string? Url);

internal sealed record AboutSection(string Title, IReadOnlyList<AboutLinkEntry> Items);

internal sealed record AboutDialogData(
    string AppTitle,
    string ProjectLabel,
    string ProjectUrl,
    IReadOnlyList<AboutSection> Sections,
    string FooterNote);

internal sealed partial class Form1
{
    internal const string ProjectRepoUrl = "https://github.com/ChisLightyear/ChisFlash-Tools-Exp";
    internal const string ProjectRepoDisplay = "github.com/ChisLightyear/ChisFlash-Tools-Exp";

    internal static bool IsSafeExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
               && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
               && !string.IsNullOrWhiteSpace(uri.Host);
    }

    internal static AboutDialogData BuildAboutDialogData(string version)
    {
        string safeVersion = string.IsNullOrWhiteSpace(version) ? "" : version.Trim();
        bool isZh = LocalizedText.CurrentLanguage.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

        AboutSection[] sections = isZh
            ?
            [
                new("在线封面",
                [
                    new("libretro-thumbnails (thumbnails.libretro.com)", "https://thumbnails.libretro.com/"),
                    new("jsDelivr (jsdelivr.com)", "https://www.jsdelivr.com/"),
                    new("No-Intro (no-intro.org)", "https://no-intro.org/"),
                    new("GameDB-GBA", "https://github.com/niemasd/GameDB-GBA"),
                ]),
                new("预览核心",
                [
                    new("libretro (libretro.com)", "https://www.libretro.com/"),
                    new("mGBA (mgba.io)", "https://mgba.io/"),
                    new("SameBoy (sameboy.github.io)", "https://sameboy.github.io/"),
                ]),
                new("菜单与字体",
                [
                    new("GBA 合卡菜单（Lesserkuma / ZainDORp / orzgithub）", null),
                    new("Fusion Pixel · TakWolf (takwolf.com)", "https://takwolf.com/"),
                ]),
                new("补丁与数据",
                [
                    new("gba-auto-batteryless-patcher (metroid-maniac)", "https://github.com/metroid-maniac/gba-auto-batteryless-patcher"),
                    new("Mesen2 (mesen.ca)", "https://www.mesen.ca/"),
                    new("pret/pokeemerald", "https://github.com/pret/pokeemerald"),
                ]),
                new("硬件与协议",
                [
                    new("ChisFlash & Bacon (ChisBread)", "https://github.com/ChisBread"),
                    new("beggar_socket (julpage)", "https://github.com/julpage/beggar_socket"),
                    new("FlashGBX (Lesserkuma)", "https://github.com/lesserkuma/FlashGBX"),
                    new("GB-Link Cart Doctor", "https://github.com/GB-Link/gb-cart-doctor-web"),
                    new("WCH CH341/CH347 Driver (wch.cn)", "https://www.wch.cn/"),
                ]),
                new("框架与库",
                [
                    new(".NET (dot.net)", "https://dotnet.microsoft.com/"),
                    new("Avalonia UI (avaloniaui.net)", "https://avaloniaui.net/"),
                    new("SkiaSharp", "https://github.com/mono/SkiaSharp"),
                ]),
            ]
            :
            [
                new("Covers & Index",
                [
                    new("libretro-thumbnails (thumbnails.libretro.com)", "https://thumbnails.libretro.com/"),
                    new("jsDelivr (jsdelivr.com)", "https://www.jsdelivr.com/"),
                    new("No-Intro (no-intro.org)", "https://no-intro.org/"),
                    new("GameDB-GBA", "https://github.com/niemasd/GameDB-GBA"),
                ]),
                new("Preview Cores",
                [
                    new("libretro (libretro.com)", "https://www.libretro.com/"),
                    new("mGBA (mgba.io)", "https://mgba.io/"),
                    new("SameBoy (sameboy.github.io)", "https://sameboy.github.io/"),
                ]),
                new("Menus & Fonts",
                [
                    new("GBA Multicart Menu (Lesserkuma / ZainDORp / orzgithub)", null),
                    new("Fusion Pixel · TakWolf (takwolf.com)", "https://takwolf.com/"),
                ]),
                new("Patches & Data",
                [
                    new("gba-auto-batteryless-patcher (metroid-maniac)", "https://github.com/metroid-maniac/gba-auto-batteryless-patcher"),
                    new("Mesen2 (mesen.ca)", "https://www.mesen.ca/"),
                    new("pret/pokeemerald", "https://github.com/pret/pokeemerald"),
                ]),
                new("Hardware & Protocols",
                [
                    new("ChisFlash & Bacon (ChisBread)", "https://github.com/ChisBread"),
                    new("beggar_socket (julpage)", "https://github.com/julpage/beggar_socket"),
                    new("FlashGBX (Lesserkuma)", "https://github.com/lesserkuma/FlashGBX"),
                    new("GB-Link Cart Doctor", "https://github.com/GB-Link/gb-cart-doctor-web"),
                    new("WCH CH341/CH347 Driver (wch.cn)", "https://www.wch.cn/"),
                ]),
                new("Frameworks",
                [
                    new(".NET (dot.net)", "https://dotnet.microsoft.com/"),
                    new("Avalonia UI (avaloniaui.net)", "https://avaloniaui.net/"),
                    new("SkiaSharp", "https://github.com/mono/SkiaSharp"),
                ]),
            ];

        string appTitle = safeVersion.Length > 0 ? $"ChisFlash Water · {safeVersion}" : "ChisFlash Water";
        string footerNote = isZh
            ? "完整许可声明见 LICENSES/ 目录。"
            : "Full third-party notices are in the LICENSES/ folder.";

        return new AboutDialogData(appTitle, ProjectRepoDisplay, ProjectRepoUrl, sections, footerNote);
    }
}
