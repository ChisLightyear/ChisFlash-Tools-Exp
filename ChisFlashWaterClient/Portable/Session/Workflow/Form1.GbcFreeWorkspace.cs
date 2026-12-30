namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private GbcMenuLanguageMode? gbcFreeMenuDraft;

    private object? gbcFreeMenuDraftTitleKey;

    private bool gbcFreeMenuHidden;

    private bool IsGbcFreeWorkspace() => IsBeggarMaxMode(GetSelectedBurnProfileMode());

    private bool HasGbcFreeMenu() => IsGbcFreeWorkspace() &&
        (gbcFreeMenuDraft.HasValue || !gbcFreeMenuHidden && currentScanResult?.HasBeggarMaxDirectoryHeaders == true);

    private bool ShouldEraseGbcFreeMenu(IReadOnlyList<WorkspaceListRow> workspaceSnapshot) =>
        IsGbcFreeWorkspace() && gbcFreeMenuHidden && !gbcFreeMenuDraft.HasValue &&
        currentScanResult?.HasBeggarMaxDirectoryHeaders == true && workspaceSnapshot.Count == 0;
}
