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
            check(session.HasInstalledCartCover(0), "已有 MTP 封面未显示");
            session.SetCover(0, null);
            check(session.IsCoverCleared(0) && !session.HasInstalledCartCover(0) &&
                session.HasPendingWorkspaceChanges(), "MTP 清除封面未进入草稿");
            check(session.HasOriginalInstalledCartCover(0), "清除草稿应保留卡内封面状态供撤销");
            session.RevertCover(0);
            check(session.HasInstalledCartCover(0) && !session.Changed, "撤销封面删除时不应有残留变更");
            session.SetCover(0, null);
            int beforeClear = fake.Changes.Count;
            session.Burn(default);
            check(fake.Changes.Skip(beforeClear).SequenceEqual(["-Renamed.png"]) &&
                !session.Scan!.MtpCoverObjectMap.ContainsKey(0) && session.Scan.MtpCoverObjectMap.ContainsKey(1) &&
                !session.Changed, "MTP 清除封面应只删除目标对象并同步视图");
            session.SetCover(0, null);
            check(!session.Changed, "无封面时清除应无变化");
            using (var tight = new Form1 { Confirm = _ => true })
            {
                tight.SelectDevice(choice);
                tight.ApplyScanForPreview(new WaterCartScanResult { IsMtpMode = true, MtpDeviceId = device.DeviceId,
                    MtpStorageTotalBytes = 4UL << 20, MtpStorageFreeBytes = 4UL << 20 });
                string otherPath = Path.Combine(Path.GetDirectoryName(path)!, "second.gba");
                File.WriteAllBytes(otherPath, rom);
                tight.Import([path, otherPath]);
                check(tight.GetCapacitySummary() is { AllocatedTotalBytes: 8388608, PendingBytes: 8388608 } &&
                    !tight.PrepareBurnPreflight().CanProceed && tight.Rows().Any(r => r.IsOverflowRow),
                    "MTP 容量和预检都应逐游戏按 4 MiB 对齐");
                tight.Remove(1);
                check(tight.PrepareBurnPreflight().CanProceed, "恰好装满时不应拦截");
                tight.Scan!.MtpStorageFreeBytes = 0;
                check(!tight.PrepareBurnPreflight().CanProceed && tight.Rows().Any(r => r.IsOverflowRow),
                    "设备报告无剩余空间时不可仅按列表计算");
                tight.Remove(0);
                check(!tight.Changed, "撤销新增 ROM 后应清除待提交状态");
            }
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

            RunUsbBulkProtocolChecks(check);
        }
        finally
        {
            MtpDeviceDiscovery.TestEnumerator = null;
            MtpDeviceDiscovery.TestOpener = null;
            window.Close();
        }
    }

    private sealed class FakeUsbBulkPipe : IUsbBulkPipe
    {
        public int MaxPacketSizeIn => 64;
        public int MaxPacketSizeOut => 64;
        public int ZlpWriteCount { get; private set; }
        public int LastReadTimeoutMs { get; private set; }
        public readonly List<string> RenamedTo = [];
        public readonly List<uint> DeletedHandles = [];
        private readonly Dictionary<uint, (string Name, byte[] Data)> objects = new()
        {
            [768] = ("menu_CHDR.gba", new byte[128]),
            [1] = ("Alpha.gba", Enumerable.Range(0, 100_000).Select(i => (byte)(i & 0xFF)).ToArray()),
        };
        private uint nextHandle = 2;
        private readonly Queue<byte[]> inQueue = new();
        private byte[] pendingWrite = [];
        private uint pendingOp;
        private uint pendingTx;
        private uint[] pendingParams = [];
        private int expectedDataBytes;
        private readonly MemoryStream dataBuf = new();
        private string? stagedFileName;
        private bool returnAlreadyOpenOnce = true;

        public int BulkRead(byte[] buffer, int offset, int count, int timeoutMs)
        {
            LastReadTimeoutMs = timeoutMs;
            while (inQueue.Count > 0 && pendingWrite.Length == 0)
                pendingWrite = inQueue.Dequeue();
            if (pendingWrite.Length == 0) return 0;
            int n = Math.Min(count, pendingWrite.Length);
            Buffer.BlockCopy(pendingWrite, 0, buffer, offset, n);
            pendingWrite = n == pendingWrite.Length ? [] : pendingWrite[n..];
            return n;
        }

        public int BulkWrite(byte[] buffer, int offset, int count, int timeoutMs)
        {
            if (count == 0) { ZlpWriteCount++; return 0; }
            var chunk = new byte[count];
            Buffer.BlockCopy(buffer, offset, chunk, 0, count);

            if (expectedDataBytes > 0)
            {
                dataBuf.Write(chunk, 0, chunk.Length);
                if (dataBuf.Length >= expectedDataBytes)
                {
                    byte[] full = dataBuf.ToArray();
                    dataBuf.SetLength(0);
                    expectedDataBytes = 0;
                    HandleData((ushort)pendingOp, pendingTx, pendingParams, full);
                }
                return count;
            }

            if (chunk.Length < 12) throw new InvalidDataException("Short PTP header");
            uint totalLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(0, 4));
            ushort type = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(4, 2));
            ushort code = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(6, 2));
            uint tx = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(8, 4));

            if (type == 1)
            {
                int pCount = (chunk.Length - 12) / 4;
                var parms = new uint[pCount];
                for (int i = 0; i < pCount; i++)
                    parms[i] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(12 + i * 4, 4));
                HandleCommand(code, tx, parms);
                return count;
            }
            if (type == 2)
            {
                int payloadLen = (int)(totalLen - 12);
                pendingOp = code;
                pendingTx = tx;
                dataBuf.SetLength(0);
                dataBuf.Write(chunk, 12, chunk.Length - 12);
                if (dataBuf.Length >= payloadLen)
                {
                    byte[] full = dataBuf.ToArray();
                    dataBuf.SetLength(0);
                    HandleData((ushort)pendingOp, pendingTx, pendingParams, full);
                }
                else
                {
                    expectedDataBytes = payloadLen;
                }
                return count;
            }
            throw new InvalidDataException($"Unexpected container type {type}");
        }

        private void HandleCommand(ushort op, uint tx, uint[] parms)
        {
            pendingOp = op;
            pendingTx = tx;
            pendingParams = parms;
            switch (op)
            {
                case 0x1002: // OpenSession
                    ushort rc = returnAlreadyOpenOnce ? (ushort)0x201E : (ushort)0x2001;
                    returnAlreadyOpenOnce = false;
                    EnqueueResp(rc, tx);
                    break;
                case 0x1003: // CloseSession
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x1001: // GetDeviceInfo
                    using (var ms = new MemoryStream())
                    {
                        ms.Write(new byte[8]); // stdVer, vendorExtId, vendorExtVer
                        ms.WriteByte(0); // vendorExtDesc
                        ms.Write(new byte[2]); // functionalMode
                        for (int i = 0; i < 5; i++) ms.Write(new byte[4]); // 5 empty u16 arrays
                        ms.Write(UsbBulkMtpClient.EncodeMtpString("Chis"));
                        ms.Write(UsbBulkMtpClient.EncodeMtpString("WaterLink Chimera"));
                        ms.Write(UsbBulkMtpClient.EncodeMtpString("2.1"));
                        ms.Write(UsbBulkMtpClient.EncodeMtpString("SN001"));
                        EnqueueData(op, tx, ms.ToArray());
                    }
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x1004: // GetStorageIDs
                    var sids = new byte[8];
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sids.AsSpan(0, 4), 1);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sids.AsSpan(4, 4), 0x00010001);
                    EnqueueData(op, tx, sids);
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x1005: // GetStorageInfo
                    using (var ms = new MemoryStream())
                    {
                        ms.Write(new byte[6]);
                        var cap = new byte[16];
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(cap.AsSpan(0, 8), 124UL << 20);
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(cap.AsSpan(8, 8), 100UL << 20);
                        ms.Write(cap);
                        ms.Write(new byte[4]);
                        ms.Write(UsbBulkMtpClient.EncodeMtpString("NOR"));
                        ms.WriteByte(0);
                        EnqueueData(op, tx, ms.ToArray());
                    }
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x1007: // GetObjectHandles
                    var keys = objects.Keys.ToArray();
                    var hbuf = new byte[4 + keys.Length * 4];
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(hbuf.AsSpan(0, 4), (uint)keys.Length);
                    for (int i = 0; i < keys.Length; i++)
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(hbuf.AsSpan(4 + i * 4, 4), keys[i]);
                    EnqueueData(op, tx, hbuf);
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x1008: // GetObjectInfo
                    var obj = objects[parms[0]];
                    byte[] nameBytes = UsbBulkMtpClient.EncodeMtpString(obj.Name);
                    var info = new byte[52 + nameBytes.Length + 3];
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(4, 2), 0x3000);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(8, 4), (uint)obj.Data.Length);
                    Buffer.BlockCopy(nameBytes, 0, info, 52, nameBytes.Length);
                    EnqueueData(op, tx, info);
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x1009: // GetObject
                    EnqueueData(op, tx, objects[parms[0]].Data);
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x100B: // DeleteObject
                    DeletedHandles.Add(parms[0]);
                    objects.Remove(parms[0]);
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x100C: // SendObjectInfo -> wait for data
                case 0x100D: // SendObject -> wait for data
                case 0x9804: // SetObjectPropValue -> wait for data
                    break;
                default:
                    EnqueueResp(0x2005, tx);
                    break;
            }
        }

        private void HandleData(ushort op, uint tx, uint[] parms, byte[] payload)
        {
            switch (op)
            {
                case 0x100C:
                    int pos = 52;
                    stagedFileName = UsbBulkMtpClient.ReadMtpString(payload, ref pos);
                    EnqueueResp(0x2001, tx, 0x00010001, 0xFFFFFFFF, nextHandle);
                    break;
                case 0x100D:
                    uint id = nextHandle++;
                    objects[id] = (stagedFileName ?? "file.bin", payload);
                    stagedFileName = null;
                    EnqueueResp(0x2001, tx);
                    break;
                case 0x9804:
                    int rpos = 0;
                    string newName = UsbBulkMtpClient.ReadMtpString(payload, ref rpos);
                    var cur = objects[parms[0]];
                    objects[parms[0]] = (newName, cur.Data);
                    RenamedTo.Add(newName);
                    EnqueueResp(0x2001, tx);
                    break;
            }
        }

        private void EnqueueData(ushort op, uint tx, byte[] payload)
        {
            var buf = new byte[12 + payload.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)buf.Length);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), 2);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), op);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), tx);
            Buffer.BlockCopy(payload, 0, buf, 12, payload.Length);
            inQueue.Enqueue(buf);
        }

        private void EnqueueResp(ushort code, uint tx, params uint[] parms)
        {
            var buf = new byte[12 + parms.Length * 4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)buf.Length);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), 3);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), code);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), tx);
            for (int i = 0; i < parms.Length; i++)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12 + i * 4, 4), parms[i]);
            inQueue.Enqueue(buf);
        }

        public void Dispose() { }
    }

    private static void RunUsbBulkProtocolChecks(Action<bool, string> check)
    {
        var pipe = new FakeUsbBulkPipe();
        using var client = new UsbBulkMtpClient(pipe, "USB\\VID_CAFE&PID_4020\\SN001");
        check(client.DeviceInfo.Manufacturer == "Chis" && client.DeviceInfo.Model == "WaterLink Chimera" &&
              client.DeviceInfo.FirmwareVersion == "2.1", "UsbBulkMtpClient GetDeviceInfo 解析错误。");
        var storage = client.GetStorageInfo();
        check(storage.TotalBytes == 124UL << 20 && storage.FreeBytes == 100UL << 20 && storage.Description == "NOR",
            "UsbBulkMtpClient GetStorageInfo 解析错误。");
        var objects = client.ListRootObjects();
        check(objects.Count == 2 && objects.Any(o => o.FileName == "menu_CHDR.gba") && objects.Any(o => o.FileName == "Alpha.gba"),
            "UsbBulkMtpClient ListRootObjects 解析错误。");

        int readProgress = 0;
        byte[] alpha = client.ReadObject("1", n => readProgress += n);
        check(alpha.Length == 100_000 && readProgress == 100_000 && alpha[99_999] == (byte)(99_999 & 0xFF),
            "UsbBulkMtpClient ReadObject 分块读取或进度错误。");

        // 52 字节负载 + 12 字节头 = 64 字节（正好是 MaxPacketSizeOut 倍数），验证 ZLP 发送。
        var zlpData = new byte[52];
        zlpData[0] = 0x5A;
        int writeProgress = 0;
        string createdId = client.WriteObject("测试存档.sav", zlpData, n => writeProgress += n);
        check(createdId == "2" && writeProgress == 52 && pipe.ZlpWriteCount >= 1,
            $"UsbBulkMtpClient WriteObject ZLP 或进度错误：id={createdId}, prog={writeProgress}, zlp={pipe.ZlpWriteCount}");
        check(client.ListRootObjects().Any(o => o.FileName == "测试存档.sav"),
            "UsbBulkMtpClient WriteObject UTF-16LE 中文文件名往返失败。");

        client.RenameObject("1", "Renamed_测试.gba");
        check(pipe.RenamedTo.SequenceEqual(["Renamed_测试.gba"]), "UsbBulkMtpClient RenameObject (0x9804) 失败。");

        client.DeleteObject("2");
        check(pipe.DeletedHandles.SequenceEqual([2u]), "UsbBulkMtpClient DeleteObject (0x100B) 失败。");

        var scan = MtpCartridgeSession.Scan(client);
        check(scan.IsMtpMode && scan.MtpMenuFileName == "menu_CHDR.gba" && scan.Entries.Count == 1,
            "UsbBulkMtpClient 与 MtpCartridgeSession.Scan 集成异常。");

        // 验证提交阶段（WriteObject / DeleteObject）使用扩展超时（>= 30s）
        string commitId = client.WriteObject("timeout_check.sav", [1, 2, 3, 4]);
        check(pipe.LastReadTimeoutMs >= 30_000,
            $"UsbBulkMtpClient WriteObject 提交响应应使用扩展超时 (>=30000ms)，实际={pipe.LastReadTimeoutMs}ms。");
        client.DeleteObject(commitId);
        check(pipe.LastReadTimeoutMs >= 30_000,
            $"UsbBulkMtpClient DeleteObject 提交响应应使用扩展超时 (>=30000ms)，实际={pipe.LastReadTimeoutMs}ms。");

        // 验证流式读写对 CancellationToken 的即时响应
        using (var preCanceled = new CancellationTokenSource())
        {
            preCanceled.Cancel();
            bool readCanceled = false;
            try { client.ReadObject("1", ct: preCanceled.Token); }
            catch (OperationCanceledException) { readCanceled = true; }
            check(readCanceled, "UsbBulkMtpClient ReadObject 未响应预取消的 CancellationToken。");

            bool writeCanceled = false;
            try { client.WriteObject("cancel.sav", new byte[128], ct: preCanceled.Token); }
            catch (OperationCanceledException) { writeCanceled = true; }
            check(writeCanceled, "UsbBulkMtpClient WriteObject 未响应预取消的 CancellationToken。");
        }
        using (var midCancel = new CancellationTokenSource())
        {
            bool midCanceled = false;
            try { client.ReadObject("1", _ => midCancel.Cancel(), midCancel.Token); }
            catch (OperationCanceledException) { midCanceled = true; }
            check(midCanceled, "UsbBulkMtpClient ReadObject 未在中途回调取消后立即中止。");
        }
        // 确保中止后连接未污染，新对象仍可正常列出（仅用于验证上面预取消未发包、新建独立管道测试）
        var cleanPipe = new FakeUsbBulkPipe();
        using var cleanClient = new UsbBulkMtpClient(cleanPipe, "USB\\VID_CAFE&PID_4020\\SN002");
        using (var writeMidCancel = new CancellationTokenSource())
        {
            bool wMidCanceled = false;
            try { cleanClient.WriteObject("big_cancel.sav", new byte[100_000], _ => writeMidCancel.Cancel(), writeMidCancel.Token); }
            catch (OperationCanceledException) { wMidCanceled = true; }
            check(wMidCanceled, "UsbBulkMtpClient WriteObject 未在中途回调取消后立即中止。");
        }
    }
}
