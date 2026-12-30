using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private void DiscardChm1PendingSave(WaterDeviceProtocol protocol, WaterCartScanResult scan, SelectedSaveTargetInfo target,
        int selectedBucket = -1)
    {
        if (!target.PendingChipArchive) return;
        var status = ClearWorkspaceLastBootSelection(scan.MenuConfig.Status);
        byte[] sector = WaterMenuConfigCodec.BuildStatusSector(status);
        RewriteNorSectorBatch(protocol, [((uint)status.StatusAddress, sector, "01G/02G fragment management save status")],
            scan.Geometry, ProgrammerKind.BeggarLegacy, selectedBucket: selectedBucket);
        scan.MenuConfig.Status = status;
    }
}
