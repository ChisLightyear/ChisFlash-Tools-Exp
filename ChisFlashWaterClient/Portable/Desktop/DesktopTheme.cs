using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.Desktop;

public sealed class DesktopTheme
{
    public static ThemeVariant Classic { get; } = new("Classic", ThemeVariant.Light);
    public static ThemeVariant Cheese { get; } = new("Cheese", ThemeVariant.Light);

    private DesktopTheme(ThemeVariant variant, string title, string sample, string accent)
    {
        Variant = variant;
        Title = title;
        Sample = SolidColorBrush.Parse(sample);
        Accent = SolidColorBrush.Parse(accent);
    }

    public string Title { get; }
    public ISolidColorBrush Sample { get; }
    public ISolidColorBrush Accent { get; }
    internal ThemeVariant Variant { get; }

    internal static DesktopTheme[] Options() =>
    [
        new(Classic, LocalizedText.T("client", "desk_theme_classic", "Classic"), "#D1D5DA", "#075EAE"),
        new(Cheese, LocalizedText.T("client", "desk_theme_cheese", "Cheese"), "#FFCB55", "#A95504"),
        new(ThemeVariant.Light, LocalizedText.T("client", "desk_theme_default", "Default"), "#C6EEE3", "#00765D"),
        new(ThemeVariant.Dark, LocalizedText.T("client", "desk_theme_night", "Night"), "#1B2434", "#8BC9FF"),
    ];

    internal static DesktopTheme Load(DesktopTheme[] options, string path)
    {
        string key = IniDocument.Load(path).Get("ui", "desktop_theme");
        return options.FirstOrDefault(t => t.Variant.Key.ToString() == key)
            ?? options.Single(t => t.Variant == ThemeVariant.Light);
    }

    internal void Save(string path)
    {
        var settings = IniDocument.Load(path);
        settings.Set("ui", "desktop_theme", Variant.Key.ToString()!);
        settings.Save(path);
    }

    internal void Apply()
    {
        var app = Application.Current!;
        // Fluent 的焦点框、复选框和下拉菜单沿用基础明暗主题的强调色。
        var fluent = app.Styles.OfType<FluentTheme>().Single();
        fluent.Palettes[Variant.InheritVariant ?? Variant].Accent = Accent.Color;
        app.RequestedThemeVariant = Variant;
    }
}
