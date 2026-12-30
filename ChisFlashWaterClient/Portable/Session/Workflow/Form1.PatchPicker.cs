using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private static PendingRomImportItem SetSramPatchDefaults(PendingRomImportItem item, bool defaultWhenUnspecified)
    {
        // 各卡型独立采用默认值并记住手动勾选。
        if (!item.ApplySramPatch) return item;
        foreach (var mode in Enum.GetValues<BurnProfileMode>())
        {
            if (!(GbaCartridgeProfiles.Find(mode)?.DefaultSramPatch ?? defaultWhenUnspecified))
                item.SkipSramFor.Add(mode);
            else
                item.SkipSramFor.Remove(mode);
        }
        return item;
    }

    private bool GetDefaultWaitcntPatch(BurnProfileMode mode) =>
        GbaCartridgeProfiles.Find(mode)?.DefaultWaitcntPatch ?? defaultWaitcntPatchEnabled;
}
