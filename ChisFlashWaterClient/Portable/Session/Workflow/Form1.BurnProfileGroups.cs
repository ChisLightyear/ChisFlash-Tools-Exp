namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private static bool IsGbaSingleProfile(BurnProfileMode mode) =>
        GbaCartridgeProfiles.Find(mode)?.IsSingleGame == true;

    private bool IsGbaSingleProfileSelected() => GetSelectedBeggarCartMode() == BeggarCartMode.Gba && IsGbaSingleProfile(GetSelectedBurnProfileMode());

    private bool IsGbaMulticartUnavailable() => IsGbaSingleProfileSelected();
}
