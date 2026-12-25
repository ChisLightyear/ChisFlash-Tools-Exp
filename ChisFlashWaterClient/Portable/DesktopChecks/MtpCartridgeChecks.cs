using Avalonia.Controls;
using ChisFlashWaterClient.Desktop;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal static class MtpCartridgeChecks
{
    private sealed class FakeMtpCartridgeClient : IMtpCartridgeClient
    {
        public MtpDeviceInfo DeviceInfo { get; } = new("usb#vid_cafe&pid_4020#test", "WaterLink Chimera", "Chis", "Chimera", "1");
        internal readonly List<string> Changes = [];
        internal bool FailSave;
        private readonly Dictionary<int, (string Name, byte[] Data)> files = [];
        private static string Stem(string name) => Path.GetFileNameWithoutExtension(name);
        private static bool Menu(string stem) => stem.Equals("menu", StringComparison.OrdinalIgnoreCase) ||
            stem.Length > 5 && stem.StartsWith("menu_", StringComparison.OrdinalIgnoreCase);
        private int Game(string stem) => files.FirstOrDefault(p => p.Key < 64 &&
            Stem(p.Value.Name).Equals(stem, StringComparison.OrdinalIgnoreCase)).Key;
        private static void CheckName(string stem)
        {
            if (stem.Length is 0 or > 64 || stem.Any(c => c < 32 || c is '/' or '\\')) throw new InvalidDataException();
        }
        public MtpStorageInfo GetStorageInfo() => new("0x00010001", "NOR", 124UL << 20,
            (124UL << 20) - (ulong)files.Where(p => p.Key < 64).Sum(p => (p.Value.Data.Length + 4194303) / 4194304) * 4194304);

        public IReadOnlyList<MtpObjectInfo> ListRootObjects() =>
            [..files.Select(p => new MtpObjectInfo(p.Key.ToString(), p.Value.Name, (ulong)p.Value.Data.Length, false)),
                new("769", "使用说明.txt", 16, false), new("folder", "folder.gba", 0, true)];

        private static byte[] Copy(byte[] data, Action<int>? progress, CancellationToken ct)
        {
            var copy = new byte[data.Length];
            for (int i = 0; i < data.Length; i += 65536)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(65536, data.Length - i);
                Array.Copy(data, i, copy, i, count);
                progress?.Invoke(count);
            }
            ct.ThrowIfCancellationRequested();
            return copy;
        }

        public byte[] ReadObject(string objectId, Action<int>? onBytesTransferred = null, CancellationToken ct = default) =>
            Copy(files[int.Parse(objectId)].Data, onBytesTransferred, ct);

        public string WriteObject(string fileName, byte[] data, Action<int>? onBytesTransferred = null, CancellationToken ct = default)
        {
            string stem = Stem(fileName);
            CheckName(stem);
            int game = Game(stem);
            int id = Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".gba" when Menu(stem) && WaterCartScanner.HasValidGbaHeader(data) &&
                    data.Length <= (files.Keys.Any(k => k is > 512 and < 576) ? 0x320000 : 0x3A0000) => 768,
                ".gba" when !Menu(stem) && game == 0 && data.Length <= 32 << 20 &&
                    (ulong)data.Length <= GetStorageInfo().FreeBytes => Enumerable.Range(1, 63).First(k => !files.ContainsKey(k)),
                ".sav" when game != 0 && data.Length <= 131072 => 256 + game,
                ".bmp" or ".png" or ".jpg" when game != 0 && files.TryGetValue(768, out var menu) &&
                    menu.Data.Length <= 0x320000 => 512 + game,
                _ => throw new InvalidDataException(fileName),
            };
            if (data.Length == 0 || id != 768 && files.ContainsKey(id)) throw new InvalidDataException(fileName);
            if (id is > 256 and < 320 && FailSave) throw new IOException("test");
            var copy = Copy(data, onBytesTransferred, ct);
            if (id is > 256 and < 320)
            {
                int last = Array.FindLastIndex(copy, b => b != 255);
                if (last < 0) return id.ToString();
                var padded = new byte[last < 65536 ? 65536 : 131072];
                padded.AsSpan().Fill(255);
                copy.AsSpan(0, last + 1).CopyTo(padded);
                copy = padded;
            }
            files[id] = (fileName, copy);
            Changes.Add("+" + fileName);
            return id.ToString();
        }

        public void RenameObject(string objectId, string newFileName)
        {
            int id = int.Parse(objectId);
            string name = Stem(newFileName);
            CheckName(name);
            int other = Game(name);
            if (id >= 64 || Menu(name) || other != 0 && other != id ||
                !newFileName.EndsWith(".gba", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            foreach (int key in new[] { id, id + 256, id + 512 })
                if (files.TryGetValue(key, out var f)) files[key] = (name + Path.GetExtension(f.Name), f.Data);
            Changes.Add("=" + newFileName);
        }

        public void DeleteObject(string objectId)
        {
            int id = int.Parse(objectId);
            if (id >= 768 || !files.Remove(id, out var old)) throw new InvalidDataException();
            if (id < 64) { files.Remove(id + 256); files.Remove(id + 512); }
            Changes.Add("-" + old.Name);
        }
        public void Dispose() { }
    }

    internal static void Run(Action<bool, string> check, string themePath, byte[] original, string cover)
    {
        var fake = new FakeMtpCartridgeClient();
        byte[] save = new byte[65536];
        save[0] = 37;
        fake.WriteObject("menu_CHDR.gba", original);
        fake.WriteObject("MenuQuest.gba", original);
        fake.WriteObject("menuQUEST.sav", save);
        fake.WriteObject("MenuQuest.bmp", [1]);
        fake.WriteObject("Old.gba", original);
        fake.WriteObject("Old.sav", save);
        fake.Changes.Clear();
        var device = fake.DeviceInfo;
        MtpDeviceDiscovery.TestEnumerator = () => [device, device with { DeviceId = "other", Manufacturer = "Other" }];
        MtpDeviceDiscovery.TestOpener = id => id == device.DeviceId ? fake : throw new IOException(id);
        var window = new MainWindow(false, themePath);
        try
        {
            var reports = new List<TransferProgress>();
            using var session = new Form1 { Confirm = _ => true, Progress = reports.Add };
            var choice = session.Discover(false).Single(c => c.Port.StartsWith("MTP::", StringComparison.Ordinal));
            check(choice.Description == "USB MTP · WaterLink Chimera" && MtpDeviceDiscovery.Matches(device with { DeviceId = "opaque" }),
                "MTP 发现或产品名过滤错误。");
            session.SetMode(true);
            session.SelectDevice(choice);
            session.Connect();
            Task.Run(() => session.AnalyzeAsync(true)).GetAwaiter().GetResult();
            var scan = session.Scan!;
            check(session.IsMtpSession && !session.IsGb && session.Profile == Form1.BurnProfileMode.WaterLinkChdr &&
                session.HasCartResponse && !scan.HasNorId && scan.IsMtpMode && scan.MtpDeviceId == device.DeviceId &&
                scan.Geometry.DeviceSizeBytes == 124 << 20 && scan.MtpStorageFreeBytes == 116UL << 20, "MTP 会话或容量错误。");
            check(scan.MtpMenuFileName == "menu_CHDR.gba" && scan.MtpMenuObjectId == "768" && session.GameCount == 2 &&
                scan.Entries.Count == 2 && scan.Games.Count == 2 && scan.Entries[0].Title == "MenuQuest" &&
                scan.MtpObjectMap[0] == "1" && scan.MtpCoverObjectMap[0] == "513" && scan.WaterLinkSaveDataByEntrySlot[0] &&
                scan.WaterLinkSaveStatusTextByEntrySlot[0].Contains("64"), "MTP 菜单、说明书、目录、存档或封面归类错误。");
            window.Show();
            window.Session.SelectDevice(choice);
            window.Session.ApplyScanForPreview(scan);
            window.Render();
            string? Label(string name) => window.FindControl<TextBlock>(name)?.Text;
            check(Label("Chip") == MtpCartridgeSession.Text("mtp_card") && Label("Capacity") == "124 MiB" &&
                Label("Sector")!.Contains("116 MiB") && Label("CardMenu") == "menu_CHDR.gba", "MTP 顶部硬件信息异常。");
            var list = window.FindControl<ListBox>("Games")!;
            foreach (int index in new[] { 1, 2 })
            {
                list.SelectedIndex = index;
                check(!window.FindControl<Button>("Up")!.IsEnabled && !window.FindControl<Button>("Down")!.IsEnabled &&
                    !window.FindControl<ComboBox>("Sizes")!.IsEnabled && window.FindControl<Button>("EditButton")!.IsEnabled &&
                    window.FindControl<Button>("SaveButton")!.IsEnabled, $"MTP 第 {index} 行的操作状态不正确。");
            }

            void Reject(Action operation)
            {
                bool rejected = false;
                try { operation(); } catch (InvalidDataException) { rejected = true; }
                check(rejected, "MTP 无效操作未被拒绝。");
            }
            Reject(() => fake.DeleteObject("768"));
            Reject(() => fake.RenameObject("768", "New.gba"));
            Reject(() => fake.WriteObject("old.GBA", original));
            Reject(() => fake.WriteObject("missing.sav", save));
            Reject(() => fake.WriteObject("Old.sav", save));
            Reject(() => fake.WriteObject(new string('A', 65) + ".gba", original));
            Reject(() => MtpCartridgeSession.ImportSave(fake, "Old", new byte[131073], null, default));
            Reject(() => MtpCartridgeSession.ImportSave(fake, "Old", [], null, default));
            foreach (string name in new[] { "menu", "menu_2", "old.GBA", new string('X', 65) })
            {
                var invalid = new MtpWorkspacePlan(scan) { Menu = original };
                invalid.Renamed[0] = name;
                Reject(() => MtpCartridgeSession.CommitWorkspaceChanges(fake, invalid, null, null, default));
            }
            Reject(() => MtpCartridgeSession.CommitWorkspaceChanges(fake, new(scan) { Menu = new byte[0x320001] }, null, null, default));
            foreach (var task in Enum.GetValues<Maintenance>())
            {
                bool blocked = false;
                try { session.Maintain(task, default); } catch (NotSupportedException e) { blocked = e.Message.Contains("MTP"); }
                check(blocked, "MTP 维护操作未拦截。");
            }
            check(fake.Changes.Count == 0 && session.ReadGame(0, default).SequenceEqual(original) &&
                session.ExportSave(0, null, default).SequenceEqual(save), "MTP 只读操作或预检查发生写入。");

            // 构造 EEPROM 驱动和一条指向 WAITCNT 的 Thumb LDR，直接断言写入字节。
            var rom = original.ToArray();
            "EEPROM_V120"u8.CopyTo(rom.AsSpan(4096));
            Convert.FromHexString("A2B00D1C0004030C034800688088834205D3014800E0").CopyTo(rom, 8192);
            Convert.FromHexString("30B5A9B00D1C0004040C034800688088844205D3014800E0").CopyTo(rom, 8448);
            Convert.FromHexString("0048000004020004").CopyTo(rom, 12288);
            string path = Path.Combine(Path.GetDirectoryName(themePath)!, "New.gba");
            File.WriteAllBytes(path, rom);
            string sav = Path.ChangeExtension(path, ".sav");
            File.WriteAllBytes(sav, save);
            session.Edit(0, "Renamed.gba", null);
            session.SetCover(0, cover);
            session.Remove(1);
            session.ChooseMenu(0);
            session.Import([path]);
            session.SetCover(1, cover);
            check(session.Options(1) is { Waitcnt: true, Sram: true }, "MTP 未启用 SRAM / WAITCNT 补丁。");
            check(session.DescribeWrite().Contains("MTP") && fake.Changes.Count == 0, "MTP 草稿提前触发写入。");
            session.BeginOperation();
            session.Burn(default);
            check(fake.Changes.SequenceEqual(["+menu.gba", "-Old.gba", "=Renamed.gba", "+New.gba", "+New.png", "+New.sav",
                "-Renamed.bmp", "+Renamed.png"]), "MTP 提交顺序错误 " + string.Join(",", fake.Changes));
            check(!session.Changed && session.GameCount == 2 && reports.Last() is { Percent: 100, Bytes: > 1048576, BytesPerSecond: > 0 },
                "MTP 提交后工作区或进度错误。");
            var expected = new SramPatchService().TryApply(rom);
            check(expected.Patched && WaitcntPatchService.Apply(expected.RomData).PatchedCount == 1 &&
                session.ReadGame(1, default).SequenceEqual(expected.RomData) && File.ReadAllBytes(path).SequenceEqual(rom) &&
                session.ExportSave(1, null, default).SequenceEqual(save), "MTP 补丁、输入文件或同名存档不正确。");
            save[0]++;
            File.WriteAllBytes(sav, save);
            session.ImportSave(0, sav, default);
            check(fake.Changes.TakeLast(2).SequenceEqual(["-Renamed.sav", "+Renamed.sav"]) &&
                session.ExportSave(0, null, default).SequenceEqual(save), "MTP 存档覆盖失败。");
            session.ClearSave(0);
            check(!session.Scan!.WaterLinkSaveDataByEntrySlot[0] && fake.Changes.Last() == "-Renamed.sav", "MTP 清除存档失败。");
            session.Import([path]);
            session.Edit(2, new string('A', 70) + "?", session.Options(2) with { Waitcnt = false });
            session.Burn(default);
            string title = session.Scan!.Entries[2].Title;
            check(title.Length == 64 && title.EndsWith("[nopatch]") && session.ReadGame(2, default)[12292] == 4,
                "MTP 关闭 WAITCNT 后未保留标记或原指令。");
            fake.FailSave = true;
            bool failed = false;
            try { session.ImportSave(1, sav, default); }
            catch (IOException e) { failed = e.Message == MtpCartridgeSession.Text("mtp_save_lost", "New", "test"); }
            check(failed, "覆盖失败未提示原存档已删除。");
            using var cancel = new CancellationTokenSource();
            int transferred = 0;
            try { fake.ReadObject("1", n => { transferred += n; cancel.Cancel(); }, cancel.Token); }
            catch (OperationCanceledException) { }
            check(transferred == 65536, "MTP 取消或分块进度错误。");

            // 验证空卡、无封面菜单上限、文件名截断和冲突消解。
            var empty = new FakeMtpCartridgeClient();
            var blank = MtpCartridgeSession.Scan(empty);
            Reject(() => MtpCartridgeSession.CommitWorkspaceChanges(empty, new(blank) { Menu = new byte[0x3A0001] }, null, null, default));
            var largeMenu = new byte[0x3A0000];
            original.CopyTo(largeMenu, 0);
            var batch = new MtpWorkspacePlan(blank) { Menu = largeMenu };
            batch.Added.Add(new("menu?", original, false));
            batch.Added.Add(new("A?B", original, true));
            batch.Added.Add(new("a:b", original, true));
            batch.Added.Add(new(new string('Z', 63) + "🎮", original, true));
            var added = MtpCartridgeSession.CommitWorkspaceChanges(empty, batch, null, null, default);
            check(added.Entries.Select(e => e.Title).SequenceEqual(["GBA-menu_[nopatch]", "A_B", "a_b (2)", new string('Z', 63)]) &&
                empty.Changes.Count(x => x == "+menu.gba") == 1, "MTP 名称规范化、去重或无封面菜单上限错误。");
            check(MtpCartridgeSession.SaveSize([0xFF]) == 0 && MtpCartridgeSession.SaveSize([1]) == 65536 &&
                MtpCartridgeSession.SaveSize(new byte[65537]) == 131072, "MTP 存档 bank 长度计算错误。");
            fake.FailSave = false;
            session.Clear();
            session.Burn(default);
            check(session.HasMenu && session.GameCount == 0 && fake.ListRootObjects().Count(o => !o.IsFolder) == 2,
                "MTP 清空工作区没有保留菜单或删除游戏附属文件。");
        }
        finally
        {
            MtpDeviceDiscovery.TestEnumerator = null;
            MtpDeviceDiscovery.TestOpener = null;
            window.Close();
        }
    }
}
