using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private byte[]? gbaDraftMenu;

    private string gbaDraftMenuName = string.Empty;

    private bool gbaMenuRemoved;

    private bool gbaSingleGameRemoved;

    private WaterCartEntry? gbaSingleCartSource;

    private bool HasScannedGbaMulticart() => currentScanResult is { } scan &&
        (scan.IsChdrDetected || scan.MenuConfig.IsDetected || scan.WlMapping.IsDetected || scan.Games.Any(game => game.IsMenu && game.StartBucket == 0));

    private bool HasGbaListMenu() => !IsGbaMulticartUnavailable() && (gbaDraftMenu is not null ||
        (!gbaMenuRemoved && HasScannedGbaMulticart()));

    private WaterCartEntry? GetGbaSingleGame() => gbaSingleGameRemoved ? null : gbaSingleCartSource ??= GetHeadAreaGame();

    private bool HasPendingGbaHeadRemoval() => gbaSingleGameRemoved &&
        currentScanResult?.Games.Any(game => !game.IsMenu && game.StartBucket == 0) == true;

    private WaterCartEntry? GetSingleGameAtRisk() =>
        HasActiveScanResult() && !HasScannedGbaMulticart() ? GetHeadAreaGame() : null;
}
