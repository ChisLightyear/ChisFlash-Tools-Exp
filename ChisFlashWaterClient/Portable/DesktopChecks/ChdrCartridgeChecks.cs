using Avalonia.Controls;
using ChisFlashWaterClient.Desktop;
using static ChisFlashWaterClient.ChdrDirectoryCodec;
using static ChisFlashWaterClient.ChdrCartridgeService;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient;

internal static class ChdrCartridgeChecks
{
    // 仅分配系统桶。游戏桶用桶号填充，奇数长度的末字节保留 FF。
    private sealed class MemoryBus : IChdrNorBus
    {
        internal readonly byte[] Head = new byte[BucketBytes];
        internal readonly List<uint> Writes = [];
        internal readonly List<uint> Reads = [];
        internal uint? FailAt;
        internal bool CorruptCommit;

        internal MemoryBus() => Head.AsSpan().Fill(0xFF);

        public bool TryReadNor(uint byteAddress, Span<byte> destination)
        {
            Reads.Add(byteAddress);
            if (byteAddress < BucketBytes)
                Head.AsSpan((int)byteAddress, destination.Length).CopyTo(destination);
            else
            {
                destination.Fill((byte)(byteAddress / BucketBytes));
                if (destination.Length % 2 != 0) destination[^1] = 0xFF;
            }
            return true;
        }

        public void EraseBlock128K(uint byteAddress)
        {
            if (byteAddress % NorBlockBytes != 0) throw new InvalidOperationException("unaligned erase");
            Writes.Add(byteAddress);
            var block = Head.AsSpan((int)byteAddress, (int)NorBlockBytes);
            if (byteAddress == FailAt)
            {
                block[..(block.Length / 2)].Fill(0xFF);
                throw new IOException("power loss");
            }
            block.Fill(0xFF);
        }

        public void ProgramPage1K(uint byteAddress, ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty || byteAddress % NorPageBytes + data.Length > NorPageBytes)
                throw new InvalidOperationException("page boundary");
            var target = Head.AsSpan((int)byteAddress, data.Length);
            if (target.IndexOfAnyExcept((byte)0xFF) >= 0) throw new InvalidOperationException("not erased");
            Writes.Add(byteAddress);
            if (byteAddress == FailAt)
            {
                data[..(data.Length / 2)].CopyTo(target);
                throw new IOException("power loss");
            }
            data.CopyTo(target);
            if (CorruptCommit && byteAddress % NorBlockBytes == CommitOffset) target[28] ^= 1;
        }

        internal void Seed(uint address, ChdrDirectory dir)
        {
            var body = EncodeDirectory(dir);
            body.CopyTo(Head, address);
            EncodeCommitRecord(body, dir.Seq, dir.MenuFileName).CopyTo(Head, address + CommitOffset);
        }
    }

    internal static void Run(Action<bool, string> check, string themePath)
    {
        var bus = new MemoryBus();
        var dir = new ChdrDirectory { Seq = 40, NextOrder = 3, MenuFileName = "Album.gba" };
        dir.Entries[1] = new(1, true, 1, [0], 1, 2, 1024, 0, "TEST", 0, 0, "Invalid");
        bool rejected = false;
        try { CommitDirectory(bus, dir, -1); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected && dir.Seq == 40 && bus.Writes.Count == 0, "无效 CHDR 目录不应执行擦写。");
        dir.Entries[1] = new(1, true, 1, [6], 1, 2, 1024, 0, "TEST", 0, 0, "Second");
        dir.Entries[55] = new(55, true, 3, [7, 2, 129], 1, 1, 2 * BucketBytes + 13, 0, "DEMO", 2, 0, "First");
        dir.Owners[55] = new("DEMO", 1234, false);
        check(ReadDirectory(bus) == (null, -1, false), "CHDR 空目录识别错误。");
        bus.Seed(LegacyCopyAAddress, dir);
        check(ReadDirectory(bus) is ({ Seq: 40 }, 0, true), "CHDR 旧位置 A 未加载。");
        dir.Seq++;
        bus.Seed(LegacyCopyBAddress, dir);
        check(ReadDirectory(bus) is ({ Seq: 41 }, 1, true), "CHDR 旧位置 B 未加载。");
        var scan = new WaterCartScanResult { NorId = [1, 0x7E], Geometry = new() { DeviceSizeBytes = 640 << 20 } };
        check(WaterCartScanner.TryLoadChdrDirectory(bus, scan, null) && scan.IsChdrLegacyLocation &&
            scan.ChdrActiveCopyIndex == 1 && bus.Writes.Count == 0, "CHDR 旧目录扫描应只读并保留位置。");
        dir.Seq = 5;
        check(CommitDirectory(bus, dir, -1) == 0 && dir.Seq == 6, "CHDR 首次提交未写入 A。");
        bus.Reads.Clear();
        check(ReadDirectory(bus) is ({ Seq: 6 }, 0, false) && bus.Reads.SequenceEqual(
            new uint[] { 0x3A0000, 0x3B0000, 0x3C0000, 0x3D0000 }), "CHDR 有效新目录应优先于旧位置。");
        check(CommitDirectory(bus, dir, 0) == 1 && ReadDirectory(bus) is ({ Seq: 7 }, 1, false),
            "CHDR 未选择较新的 B。");
        bus.Head[CopyBAddress + 20] ^= 1;
        check(ReadDirectory(bus) is ({ Seq: 6 }, 0, false), "CHDR 未排除正文 CRC 错误的 B。");
        bus.Head[CopyBAddress + 20] ^= 1;

        byte[] old = bus.Head.AsSpan((int)CopyBAddress, (int)NorBlockBytes).ToArray();
        void ExpectFailure()
        {
            bool failed = false;
            try { CommitDirectory(bus, dir, 1); }
            catch (IOException) { failed = true; }
            check(failed && dir.Seq == 7 && old.AsSpan().SequenceEqual(bus.Head.AsSpan((int)CopyBAddress, old.Length)) &&
                ReadDirectory(bus) is ({ Seq: 7 }, 1, false), "CHDR 提交失败后旧目录不可用。");
        }
        bus.FailAt = CopyAAddress;
        ExpectFailure();
        bus.FailAt = CopyAAddress + NorPageBytes * 5;
        ExpectFailure();
        bus.FailAt = null;
        bus.CorruptCommit = true;
        ExpectFailure();
        bus.CorruptCommit = false;
        bus.Writes.Clear();
        check(CommitDirectory(bus, dir, 1) == 0 && dir.Seq == 8 &&
            ReadDirectory(bus) is ({ Seq: 8, MenuFileName: "Album.gba" }, 0, false) &&
            bus.Writes.Count == 13 && bus.Writes[0] == CopyAAddress && bus.Writes[^1] == CopyAAddress + CommitOffset,
            "CHDR 提交顺序、活动副本或菜单原名错误。");

        var progress = new List<(int, int)>();
        var rom = ReadGameRom(bus, dir.Entries[55], (done, total) => progress.Add((done, total)));
        check(rom.Length == 2 * BucketBytes + 13 && rom[0] == 7 && rom[BucketBytes - 1] == 7 &&
            rom[BucketBytes] == 34 && rom[2 * BucketBytes - 1] == 34 && rom[^2] == 129 && rom[^1] == 0xFF &&
            progress.Count == 3 && progress[^1] == (rom.Length, rom.Length), "CHDR 跨 die、跨片选导出或尾部长度错误。");

        var single = new WaterCartScanResult { NorId = Convert.FromHexString("C2007E2210220022"), Geometry = new() { DeviceSizeBytes = 8 << 20 } };
        var mask = new WaterCartScanResult { NorId = [1, 0x7E], Geometry = scan.Geometry, DetectedOfficialLegacyMode = "OfficialGbaSram" };
        bus.Reads.Clear();
        check(!WaterCartScanner.TryLoadChdrDirectory(bus, single, null) &&
            !WaterCartScanner.TryLoadChdrDirectory(bus, mask, null) && bus.Reads.Count == 0,
            "单卡 NOR 和正版卡不应探测 CHDR。");
        scan.MenuConfig.IsDetected = scan.WlMapping.IsDetected = true;
        check(WaterCartScanner.TryLoadChdrDirectory(bus, scan, null) && scan.IsChdrDetected &&
            !scan.MenuConfig.IsDetected && !scan.WlMapping.IsDetected &&
            scan.ChdrActiveCopyIndex == 0 && !scan.IsChdrLegacyLocation && scan.Games[0].GameCode == "DEMO" &&
            scan.Entries[0] is { EntrySlot: 55, Title: "First", SourceText: "CHDR v2", FoundInWlMapping: false } first &&
            first.PhysicalBuckets.SequenceEqual([7, 34, 129]) && first.AllocatedSizeBytesOverride == rom.Length,
            "CHDR 游戏顺序、槽号或物理桶映射错误。");
        var cached = WaterCartScanner.RebuildCachedScanResult(scan);
        check(cached.IsChdrDetected && cached.ChdrActiveCopyIndex == 0 && cached.Entries[0].EntrySlot == 55 &&
            cached.Entries[0].PhysicalBuckets.SequenceEqual([7, 34, 129]), "缓存重建丢失了 CHDR 映射。");
        var window = new MainWindow(false, themePath);
        try
        {
            window.Show();
            var session = window.Session;
            check(session.Profiles().Contains(Mode.WaterLinkChdr), "GBA 卡型缺少 CHDR。");
            scan.IsUniversalGbaMenuDetected = true;
            session.ApplyScanForPreview(scan);
            window.Render();
            check(session.Profile == Mode.WaterLinkChdr && window.FindControl<TextBlock>("CardMenu")?.Text == "CHDR v2",
                "CHDR 自动选型或硬件卡片优先级错误。");
            check(session.GameCount == 2 && !session.NeedsReadSize(0) &&
                session.Rows().Any(r => r.Index == 0 && r.Title == "First" && r.Size == rom.Length),
                "CHDR 工作区未按目录加载游戏。");
            check(session.ActiveWorkspace.Kind == WorkspaceModeKind.Chdr && session.CanReorder &&
                !session.CanBatchMatchCovers && !session.CanImportWorkspaceRom, "CHDR 只能编辑目录，不能混用 MTP 导入");
            check(!window.FindControl<Button>("Add")!.IsEnabled && !window.FindControl<Button>("MenuButton")!.IsVisible &&
                !session.CanDropToRow(null, out _), "CHDR 文件写入入口没有使用工作区能力");
            session.Move(0, 1);
            session.Edit(1, "Renamed", null);
            var draft = session.BuildChdrDirectoryDraft(scan);
            check(draft.Entries[55] is { Name: "Renamed", Order: 2 } && draft.Owners[55] == dir.Owners[55] &&
                scan.ChdrDirectory!.Entries[55].Name == "First", "CHDR 草稿修改了活动目录或存档槽。");
            session.Remove(1);
            draft = session.BuildChdrDirectoryDraft(scan);
            check(!draft.Entries[55].InUse && draft.Owners[55] == dir.Owners[55], "CHDR 移除游戏改变了存档归属。");
            session.ManualProfile = true;
            session.SelectProfile(Mode.WaterLinkSram);
            session.SelectDevice(null);
            session.ApplyScanForPreview(scan);
            check(session.Profile == Mode.WaterLinkSram, "CHDR 覆盖了手动选型。");
            session.ManualProfile = false;
            session.Edit(0, "Draft", null);
            session.SelectDevice(null);
            session.ApplyScanForPreview(scan);
            check(session.Profile == Mode.WaterLinkSram, "CHDR 覆盖了有草稿的卡型。");
        }
        finally { window.Close(); }
    }
}
