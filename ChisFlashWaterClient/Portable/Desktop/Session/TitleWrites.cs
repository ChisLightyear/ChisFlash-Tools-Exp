using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private bool HasTitleOnlyChange()
    {
        if (IsFixed) return currentScanResult?.Mbc5FixedSlotRomImage is not null && GetMbc5HeaderTitleWrites() is { Count: > 0 };
        return !IsMix && !IsRtc && !HasMenu && !gbaMenuRemoved && !gbcFreeMenuHidden && !HasPendingGbaWorkspaceClear() &&
            workspaceRows is [{ PendingItem: null, CartEntry.HeaderGame.StartAddress: 0, DisplayTitleOverride.Length: > 0 }];
    }

    private void WriteTitles(WaterCartScanResult scan, ProgrammerKind kind, CancellationToken token)
    {
        string label = ShellText("ROM 头标题", "ROM header title");
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        if (IsFixed)
        {
            byte[] original = scan.Mbc5FixedSlotRomImage!;
            var geometry = GbcCfiSectorMap.UseMeasuredGeometry(scan.Geometry, original.Length);
            var sectors = BuildMbc5TitleSectors(original, GetMbc5HeaderTitleWrites()!, geometry.Sectors);
            BeginMeasuredProgress(label, sectors.Values.Sum(data => data.Length * 2L), sectors.Count * 2);
            int bank = -1;
            foreach (var (offset, data) in sectors)
            {
                RewriteBeggarMaxSectorWithBank(protocol, offset, data, scan.Geometry.CopyForWrite(geometry.DeviceSizeBytes, data.Length),
                    label, ref bank, token);
                data.CopyTo(original, offset);
            }
            if (!TrySelectBeggarMaxRomBank(protocol, 0, ref bank)) throw new IOException("Could not restore ROM bank 0.");
            ActiveMbc5AppliedLayout = mbc5ScannedSaveLayout = ActiveMbc5Layout.Snapshot();
            CompleteGbaRomProgress(protocol);
            return;
        }

        var row = workspaceRows.Single();
        var entry = row.CartEntry!;
        string title = row.DisplayTitleOverride;
        int sectorSize = ResolveGbaPpbSectorSizeBytes(scan);
        if (IsGb)
        {
            var geometry = scan.Geometry;
            if (geometry.EraseRegions.Length > 0)
            {
                int first = geometry.EraseRegions.Length == 2 && geometry.GbcBootBlockFlag == GbcCfiSectorMap.TopBootFlag ? 1 : 0;
                if (geometry.EraseRegions[first].SectorSizeBytes > 0) sectorSize = geometry.EraseRegions[first].SectorSizeBytes;
            }
            int length = entry.AllocatedSizeBytesOverride;
            var rom = ReadBeggarMaxRomPrefix(protocol, length, sectorSize, token);
            if (!GameBoyRomHeaderService.HasNintendoLogo(rom)) throw new InvalidDataException("Invalid GB/GBC header.");
            GameBoyRomHeaderService.WriteFixedSlotRomTitle(rom.AsSpan(0, length), title);
            BeginMeasuredProgress(label, sectorSize * 2L, 2);
            RewriteBeggarMaxSector(protocol, 0, rom[..sectorSize], geometry.CopyForWrite(geometry.DeviceSizeBytes, sectorSize), label, token);
            CompleteGbaRomProgress(protocol);
        }
        else if (kind == ProgrammerKind.BeggarLegacy)
        {
            var sector = new byte[sectorSize];
            if (!protocol.TryReadRomRange(0, sector)) throw new IOException(ShellText("无法读取 ROM 头所在扇区。", "Failed to read the ROM header sector."));
            UpdateGbaRomTitleSector(sector, title);
            ProgramLegacyGbaTitleSector(protocol, scan.Geometry, sector, label, token);
        }
        else
        {
            var sector = ReadGbaRomTitleSector(protocol, kind, 0, sectorSize, title);
            BeginMeasuredProgress(label, sectorSize * 2L, 2);
            RewriteNorSectorBatch(protocol, [(0, sector, label)], scan.Geometry, kind, cancellationToken: token);
            CompleteGbaRomProgress(protocol);
        }
        entry.HeaderGame!.Title = title;
        row.DisplayTitleOverride = "";
    }
}
