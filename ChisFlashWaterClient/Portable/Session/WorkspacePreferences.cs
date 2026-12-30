using ChisFlashWaterClient.Services;
using ClientAppConfigService = ChisFlashWaterClient.Services.AppConfigService;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private GbaMenuSelection preferredGbaMenuSelection =
        ParseGbaMenuSelectionPreference(ClientAppConfigService.LoadGbaMenuSelection());

    private GbcMenuLanguageMode preferredGbcMenuLanguage =
        ParseGbcMenuLanguagePreference(ClientAppConfigService.LoadGbcMenuLanguage());

    private bool defaultWaitcntPatchEnabled = ClientAppConfigService.LoadWaitcntPatchEnabled();

    internal string PreferredGbaMenuSelectionKey => FormatGbaMenuSelectionConfigValue(preferredGbaMenuSelection);
    internal string PreferredGbcMenuLanguageKey => FormatGbcMenuLanguageConfigValue(preferredGbcMenuLanguage);
    internal int PreferredGbcMenuChoiceIndex => preferredGbcMenuLanguage == GbcMenuLanguageMode.Chinese ? 1 : 0;
    internal bool DefaultWaitcntPatchEnabled => defaultWaitcntPatchEnabled;

    internal bool CanToggleWaitcntWorkspace =>
        !IsGb && !IsMix && !IsFixed && !IsOfficialGba && !IsOfficialGbc && !IsSuperChisSession &&
        (IsMtpSession || Profile != BurnProfileMode.WaterLinkChdr);

    private static GbaMenuSelection ParseGbaMenuSelectionPreference(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "legacy" or "old" => GbaMenuSelection.Legacy,
            "simplified" or "simple" => GbaMenuSelection.Simplified,
            _ => GbaMenuSelection.Universal,
        };

    private static string FormatGbaMenuSelectionConfigValue(GbaMenuSelection selection) =>
        selection switch
        {
            GbaMenuSelection.Legacy => "legacy",
            GbaMenuSelection.Simplified => "simplified",
            _ => "universal",
        };

    private void SetGbaMenuPreference(GbaMenuSelection selection, bool persist = true)
    {
        preferredGbaMenuSelection = selection;
        if (persist)
            ClientAppConfigService.SaveGbaMenuSelection(FormatGbaMenuSelectionConfigValue(selection));
    }

    internal int GetPreferredGbaMenuIndex(IReadOnlyList<GbaMenuCatalogEntry> menus)
    {
        if (menus.Count == 0) return 0;
        for (int i = 0; i < menus.Count; i++)
        {
            string file = menus[i].FileName;
            bool match = preferredGbaMenuSelection switch
            {
                GbaMenuSelection.Simplified => file.Equals(GbaMenuSync.NsLiteAsset, StringComparison.OrdinalIgnoreCase),
                GbaMenuSelection.Legacy => file.Equals(GbaMenuSync.LkAsset, StringComparison.OrdinalIgnoreCase) ||
                                           file.Equals(GbaMenuSync.WlAsset, StringComparison.OrdinalIgnoreCase),
                _ => file.Equals(GbaMenuSync.NsAsset, StringComparison.OrdinalIgnoreCase),
            };
            if (match) return i;
        }
        return 0;
    }

    private static GbcMenuLanguageMode ParseGbcMenuLanguagePreference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return GbcMenuLanguageMode.English;
        string normalized = value.Trim();
        return normalized.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("zh_CN", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("chinese", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("menu_zh", StringComparison.OrdinalIgnoreCase)
            ? GbcMenuLanguageMode.Chinese
            : GbcMenuLanguageMode.English;
    }

    private static string FormatGbcMenuLanguageConfigValue(GbcMenuLanguageMode mode) =>
        mode == GbcMenuLanguageMode.Chinese ? "zh" : "en";

    private void SetGbcMenuLanguagePreference(GbcMenuLanguageMode mode, bool persist = true)
    {
        preferredGbcMenuLanguage = mode;
        if (persist)
            ClientAppConfigService.SaveGbcMenuLanguage(FormatGbcMenuLanguageConfigValue(mode));
    }

    private bool IsWaitcntRowToggleable(WorkspaceListRow row)
    {
        if (row.PendingItem is not { IsLoadingPlaceholder: false, ImportedPlatform: null or RomPlatform.Gba, MdRom: null, FcRom: null })
            return false;
        if (IsMtpSession && GetWorkspaceRowDisplayTitle(row).Contains("[nopatch]", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    internal bool? GetWorkspaceWaitcntCheckState()
    {
        var pending = workspaceRows
            .Where(IsWaitcntRowToggleable)
            .Select(r => r.PendingItem!.ApplyWaitcntPatch)
            .ToArray();
        if (pending.Length == 0)
            return defaultWaitcntPatchEnabled;
        if (pending.All(v => v)) return true;
        if (pending.All(v => !v)) return false;
        return null;
    }

    internal void SetDefaultWaitcntPatch(bool enabled, bool applyToPendingRows)
    {
        defaultWaitcntPatchEnabled = enabled;
        ClientAppConfigService.SaveWaitcntPatchEnabled(enabled);
        if (!applyToPendingRows) return;
        bool touched = false;
        foreach (var row in workspaceRows)
        {
            if (IsWaitcntRowToggleable(row) && row.PendingItem!.ApplyWaitcntPatch != enabled)
            {
                row.PendingItem.ApplyWaitcntPatch = enabled;
                touched = true;
            }
        }
        if (touched) changed = true;
    }

    internal bool ToggleAllWaitcntPatches()
    {
        bool next = GetWorkspaceWaitcntCheckState() != true;
        SetDefaultWaitcntPatch(next, applyToPendingRows: true);
        return next;
    }

    internal bool CanToggleRowWaitcnt(int index) =>
        !IsGb && !IsMix && !IsFixed && index >= 0 && index < workspaceRows.Count &&
        IsWaitcntRowToggleable(workspaceRows[index]);

    internal bool ToggleRowWaitcnt(int index)
    {
        if (!CanToggleRowWaitcnt(index)) return false;
        var item = workspaceRows[index].PendingItem!;
        bool next = !item.ApplyWaitcntPatch;
        item.ApplyWaitcntPatch = next;
        changed = true;
        return next;
    }
}
