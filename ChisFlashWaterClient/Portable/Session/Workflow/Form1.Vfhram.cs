namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private bool IsVfhramWorkspace() => GetSelectedBurnProfileMode() == BurnProfileMode.Vfhram;

    private WaterCartScanResult BurnVfhramGames(WaterDeviceProtocol protocol, WaterCartScanResult scan,
        IReadOnlyList<WorkspaceListRow> workspace, CancellationToken cancellationToken)
    {
        if (scan.VfhramDirectory is not { } initial)
            throw new InvalidOperationException(T("error", "vfhram_directory_parse_failed", "Unable to parse VFHRAM game directory."));

        var geometry = scan.Geometry;
        if (!GbcCfiSectorMap.TryBuild(geometry.EraseRegions, geometry.GbcBootBlockFlag,
                geometry.DeviceSizeBytes, out var sectors))
            throw new InvalidOperationException(T("error", "vfhram_sector_layout_plan_failed", "Unable to plan VFHRAM mapped writes from the scanned NOR sector layout."));

        (int Address, byte[] Data)? baseline = initial.ActiveCopy == 0 ? initial.PrepareCommit() : null;
        if (baseline is { } empty) initial = VfhramDirectory.CommittedCopy(empty.Data, empty.Address);
        var updated = initial.Copy();
        var retained = workspace.Where(row => row.CartEntry is not null).Select(row => row.CartEntry!.EntrySlot).ToHashSet();
        foreach (int slot in initial.Slots.Where(slot => !retained.Contains(slot))) updated.Remove(slot);

        var images = new List<(int Slot, byte[] Rom)>();
        foreach (var row in workspace)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.PendingItem is not { } selected) continue;
            byte[] rom = File.ReadAllBytes(selected.FilePath);
            int slot = updated.Add(initial, Path.GetFileName(selected.FilePath), rom, row.CartEntry?.EntrySlot ?? -1);
            images.Add((slot, rom));
        }

        var commit = updated.PrepareCommit();
        IReadOnlyList<(int Offset, int Size)> SectorsFor(int address, int size)
        {
            var range = sectors.Where(item => item.Offset >= address && item.Offset + item.Size <= address + size).ToArray();
            if (range.Sum(item => item.Size) != size)
                throw new InvalidOperationException(Tf("error", "vfhram_erase_alignment_failed", "VFHRAM region at 0x{0:X} cannot be erased on NOR sector boundaries.", address));
            return range;
        }
        var writes = images.SelectMany(image =>
        {
            int offset = 0;
            var regions = new List<(int Address, int Length, int Offset, byte[] Rom, IReadOnlyList<(int Offset, int Size)> Sectors)>();
            foreach (var (address, size) in updated.GetExtents(image.Slot))
            {
                int length = Math.Min(size, image.Rom.Length - offset);
                regions.Add((address, length, offset, image.Rom, SectorsFor(address, size)));
                offset += length;
            }
            return regions;
        }).ToArray();

        var initialSectors = baseline is { } first ? SectorsFor(first.Address, VfhramDirectory.CopyLength) : [];
        var commitSectors = SectorsFor(commit.Address, VfhramDirectory.CopyLength);
        using var physical = new VfhramDevice(protocol);
        var erase = CreateGbcSectorEraser(protocol, physical.Select, cancellationToken);
        // 0xFC 的缓存写入计数是 8 位的（写入数减一）。
        ushort pageBytes = (ushort)Math.Clamp(geometry.BufferWriteBytes, 0, 256);

        void Erase(IReadOnlyList<(int Offset, int Size)> range)
        {
            foreach (var (address, size) in range)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long eraseStart = System.Diagnostics.Stopwatch.GetTimestamp();
                erase(address, size);
                protocol.RomTiming.FinishErase(eraseStart);
            }
        }

        void WriteDirectory((int Address, byte[] Data) target, IReadOnlyList<(int Offset, int Size)> range)
        {
            Erase(range);
            long writeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int offset = 512; offset < target.Data.Length; offset += 256)
                physical.Program(target.Address + offset, target.Data.AsSpan(offset, 256), pageBytes, cancellationToken);
            physical.Program(target.Address, target.Data.AsSpan(0, 512), pageBytes, cancellationToken);
            physical.Program(target.Address + VfhramDirectory.CommitOffset, [VfhramDirectory.Committed], 0, cancellationToken);
            protocol.RomTiming.FinishProgram(writeStart, target.Data.Length, target.Data.Length);
        }
        BeginIndeterminateProgress("VFHRAM", T("status", "vfhram_writing_mapped_games", "Writing VFHRAM mapped games…"));
        if (baseline is { } start) WriteDirectory(start, initialSectors);
        foreach (var region in writes) Erase(region.Sectors);
        foreach (var region in writes)
        {
            long writeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            physical.Program(region.Address, region.Rom.AsSpan(region.Offset, region.Length), pageBytes, cancellationToken);
            protocol.RomTiming.FinishProgram(writeStart, region.Length, region.Length);
        }
        WriteDirectory(commit, commitSectors);

        scan.VfhramDirectory = VfhramDirectory.CommittedCopy(commit.Data, commit.Address);
        WaterCartScanner.PopulateVfhramEntries(scan);
        CompleteGbaRomProgress(protocol);
        return scan;
    }
}
