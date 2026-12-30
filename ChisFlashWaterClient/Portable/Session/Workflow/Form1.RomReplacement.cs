using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private void ValidateReplacementRomLength(int length, int limit, string name)
    {
        if (limit <= 0 || length <= limit) return;
        throw new InvalidOperationException(Tf("error", "prepared_rom_exceeds_allocated_space",
            "After patch preparation, {0} needs {1}, but the allocated mapping only allows {2}.",
            name, FormatMiBSize(length), FormatMiBSize(limit)));
    }

    private void EnsureReplacementRomFits(PendingRomImportItem item, int length) =>
        ValidateReplacementRomLength(length, item.ReplacementCapacityBytes, item.FileName);
}
