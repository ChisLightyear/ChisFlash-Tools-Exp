using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private string PrepareGbaConversionWaitcnt(PendingRomImportItem item, string staging, int index)
    {
        string? title = GetRomHeaderTitleDraft(item);
        if (!item.ApplyWaitcntPatch && title is null) return item.FilePath;
        string path = Path.Combine(staging, $"game-{index:D3}.gba");
        byte[] rom = File.ReadAllBytes(item.FilePath);
        if (item.ApplyWaitcntPatch) WaitcntPatchService.Apply(rom);
        if (title is not null) GbaRomHeaderTitle.Write(rom, title);
        File.WriteAllBytes(path, rom);
        string save = Path.ChangeExtension(item.FilePath, ".sav");
        if (File.Exists(save)) File.Copy(save, Path.ChangeExtension(path, ".sav"));
        return path;
    }
}
