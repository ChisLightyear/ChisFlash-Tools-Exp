namespace ChisFlashWaterClient.Services;

public static class AppConfigService
{
    private const string ConfigFileName = "config.ini";
    private const string UiSection = "ui";
    private const string PathsGbaSection = "paths_gba";
    private const string PathsGbcSection = "paths_gbc";
    private const string BurnSection = "burn";
    private const string ReleaseNotesSection = "release_notes";
    private const string FixedSlotMenusSection = "fixed_slot_menus";
    private const string PreviewSection = "preview";

    private static string UserConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChisFlashWaterClient", ConfigFileName);
#if CLIENT_SINGLE_EXE
    internal static string ConfigPath => UserConfigPath;
#else
    internal static string ConfigPath => OperatingSystem.IsWindows()
        ? Path.Combine(AppContext.BaseDirectory, ConfigFileName)
        : UserConfigPath;
#endif

    public static string LoadLastProgrammerPort() => IniDocument.Load(ConfigPath).Get(UiSection, "last_programmer_port", string.Empty);

    internal static bool HasFixedSlotMenu(string identity) =>
        IniDocument.Load(ConfigPath).Get(FixedSlotMenusSection, identity) == "true";

    internal static void RememberFixedSlotMenu(string identity)
    {
        var document = IniDocument.Load(ConfigPath);
        if (document.Get(FixedSlotMenusSection, identity) == "true") return;
        document.Set(FixedSlotMenusSection, identity, "true");
        document.Save(ConfigPath);
    }

    public static void SaveLastProgrammerPort(string port)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(UiSection, "last_programmer_port", port);
        document.Save(ConfigPath);
    }

    public static string? LoadLanguageCode()
    {
        var document = IniDocument.Load(ConfigPath);
        var value = document.Get("ui", "language", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static void SaveLanguageCode(string languageCode)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(UiSection, "language", languageCode);
        document.Save(ConfigPath);
    }

    internal static bool HasSeenReleaseNotes(string version) =>
        IniDocument.Load(ConfigPath).Get(ReleaseNotesSection, version) == "true";

    internal static bool LoadClientAutoUpdate() =>
        !IniDocument.Load(ConfigPath).Get(UiSection, "auto_update_client", "true").Equals("false", StringComparison.OrdinalIgnoreCase);

    internal static void SaveClientAutoUpdate(bool enabled)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(UiSection, "auto_update_client", enabled ? "true" : "false");
        document.Save(ConfigPath);
    }

    internal static void MarkReleaseNotesSeen(string version)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(ReleaseNotesSection, version, "true");
        document.Save(ConfigPath);
    }

    public static string? LoadGbaMenuSelection()
    {
        var document = IniDocument.Load(ConfigPath);
        var value = document.Get(PathsGbaSection, "menu", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static void SaveGbaMenuSelection(string? selection)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PathsGbaSection, "menu", selection ?? string.Empty);
        document.Save(ConfigPath);
    }

    internal static bool LoadGbaMenuAutoSync() =>
        !IniDocument.Load(ConfigPath).Get(PathsGbaSection, "auto_sync_menu", "true")
            .Equals("false", StringComparison.OrdinalIgnoreCase);

    internal static void SaveGbaMenuAutoSync(bool enabled)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PathsGbaSection, "auto_sync_menu", enabled ? "true" : "false");
        document.Save(ConfigPath);
    }

    public static string? LoadGbcFontName()
    {
        var document = IniDocument.Load(ConfigPath);
        var value = document.Get(PathsGbcSection, "font_name", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static void SaveGbcFontName(string? fontName)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PathsGbcSection, "font_name", fontName ?? string.Empty);
        document.Save(ConfigPath);
    }

    public static string? LoadGbcBackgroundPath()
    {
        var document = IniDocument.Load(ConfigPath);
        var value = document.Get(PathsGbcSection, "background", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static void SaveGbcBackgroundPath(string? backgroundPath)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PathsGbcSection, "background", backgroundPath ?? string.Empty);
        document.Save(ConfigPath);
    }

    public static string? LoadGbcMenuLanguage()
    {
        var document = IniDocument.Load(ConfigPath);
        var value = document.Get(PathsGbcSection, "menu_language", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static void SaveGbcMenuLanguage(string? menuLanguage)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PathsGbcSection, "menu_language", menuLanguage ?? string.Empty);
        document.Save(ConfigPath);
    }

    public static bool LoadWaitcntPatchEnabled()
    {
        var document = IniDocument.Load(ConfigPath);
        var value = document.Get(BurnSection, "waitcnt_patch", "false");
        return value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("1", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    public static void SaveWaitcntPatchEnabled(bool enabled)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(BurnSection, "waitcnt_patch", enabled ? "true" : "false");
        document.Save(ConfigPath);
    }

    public static OnlineCoverSourceMode LoadOnlineCoverSource()
    {
        var value = IniDocument.Load(ConfigPath).Get(PathsGbaSection, "online_cover_source", "cdn");
        return value.Trim().ToLowerInvariant() switch
        {
            "libretro" => OnlineCoverSourceMode.Libretro,
            "off" or "none" or "local" => OnlineCoverSourceMode.Off,
            _ => OnlineCoverSourceMode.Cdn,
        };
    }

    public static void SaveOnlineCoverSource(OnlineCoverSourceMode mode)
    {
        var document = IniDocument.Load(ConfigPath);
        string value = mode switch
        {
            OnlineCoverSourceMode.Libretro => "libretro",
            OnlineCoverSourceMode.Off => "off",
            _ => "cdn",
        };
        document.Set(PathsGbaSection, "online_cover_source", value);
        document.Save(ConfigPath);
    }

    public static string? LoadAndroidRomTreeUri()
    {
        string value = IniDocument.Load(ConfigPath).Get("mobile", "rom_tree_uri", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static void SaveAndroidRomTreeUri(string? uri)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set("mobile", "rom_tree_uri", uri ?? string.Empty);
        document.Save(ConfigPath);
    }

    public static string? LoadAndroidSaveTreeUri()
    {
        string value = IniDocument.Load(ConfigPath).Get("mobile", "save_tree_uri", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static void SaveAndroidSaveTreeUri(string? uri)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set("mobile", "save_tree_uri", uri ?? string.Empty);
        document.Save(ConfigPath);
    }

    public static string LoadAndroidThemeMode()
    {
        string value = IniDocument.Load(ConfigPath).Get("mobile", "theme_mode", "system").Trim().ToLowerInvariant();
        return value is "light" or "dark" ? value : "system";
    }

    public static void SaveAndroidThemeMode(string mode)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set("mobile", "theme_mode", mode is "light" or "dark" ? mode : "system");
        document.Save(ConfigPath);
    }

    public static string? LoadPreviewCoreId(bool isGbc)
    {
        string key = isGbc ? "core_gbc" : "core_gba";
        string value = IniDocument.Load(ConfigPath).Get(PreviewSection, key, string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public static void SavePreviewCoreId(bool isGbc, string? coreId)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PreviewSection, isGbc ? "core_gbc" : "core_gba", coreId?.Trim() ?? string.Empty);
        document.Save(ConfigPath);
    }

    public static bool LoadPreviewMuted()
    {
        string value = IniDocument.Load(ConfigPath).Get(PreviewSection, "muted", "false");
        return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
    }

    public static void SavePreviewMuted(bool muted)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PreviewSection, "muted", muted ? "true" : "false");
        document.Save(ConfigPath);
    }

    public static string? LoadPreviewMirrorUrl()
    {
        string value = IniDocument.Load(ConfigPath).Get(PreviewSection, "mirror_url", string.Empty);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public static void SavePreviewMirrorUrl(string? mirrorUrl)
    {
        var document = IniDocument.Load(ConfigPath);
        document.Set(PreviewSection, "mirror_url", mirrorUrl?.Trim() ?? string.Empty);
        document.Save(ConfigPath);
    }

}
