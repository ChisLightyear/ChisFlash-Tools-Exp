using System.Runtime.CompilerServices;
using System.Text;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private readonly ConditionalWeakTable<object, string> romHeaderTitleDrafts = new();

    private string? GetRomHeaderTitleDraft(object? entry) =>
        entry is not null && romHeaderTitleDrafts.TryGetValue(entry, out string? title) ? title : null;

    private string? GetInstalledGbaMenuTitleDraft(WaterCartScanResult? scan) =>
        gbaDraftMenu is null && !gbaMenuRemoved && !HasPendingGbaWorkspaceClear() && scan?.IsBeggarMaxGbcMode == false
            ? GetRomHeaderTitleDraft(scan.SourceScan) : null;

    private string? GetGbcFreeMenuTitleDraft(WaterCartScanResult scan) => gbcFreeMenuDraft.HasValue
        ? GetRomHeaderTitleDraft(gbcFreeMenuDraftTitleKey) : gbcFreeMenuHidden ? null : GetRomHeaderTitleDraft(scan.SourceScan);

    private byte[] ReadGbaRomTitleSector(WaterDeviceProtocol protocol, ProgrammerKind kind, uint address, int sectorSize, string title)
    {
        byte[] sector = ReadRomRangeFromDevice(protocol, kind, address, sectorSize);
        UpdateGbaRomTitleSector(sector, title);
        return sector;
    }

    private void UpdateGbaRomTitleSector(byte[] sector, string title)
    {
        if (!WaterCartScanner.HasValidGbaHeader(sector))
            throw new InvalidDataException(ShellText("卡内没有有效 GBA ROM 头。", "The cartridge has no valid GBA ROM header."));
        GbaRomHeaderTitle.Write(sector, title);
    }
}
