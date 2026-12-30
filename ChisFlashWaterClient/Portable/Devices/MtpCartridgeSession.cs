using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed record MtpCover(string Extension, byte[] Data);
internal sealed record MtpNewRom(string Title, byte[] Data, bool Waitcnt, MtpCover? Cover = null, byte[]? Save = null);
internal sealed class MtpWorkspacePlan(WaterCartScanResult scan)
{
    public WaterCartScanResult Scan { get; } = scan;
    public byte[]? Menu { get; init; }
    internal bool WriteStarted { get; set; }
    public HashSet<int> Removed { get; } = [];
    public Dictionary<int, string> Renamed { get; } = [];
    public List<MtpNewRom> Added { get; } = [];
    public HashSet<int> ClearedCovers { get; } = [];
    public Dictionary<int, MtpCover> Covers { get; } = [];
    public long Bytes => (Menu?.Length ?? 0) + Added.Sum(r => r.Data.LongLength + (r.Cover?.Data.Length ?? 0) +
        (r.Save?.Length ?? 0)) + Covers.Values.Sum(c => c.Data.LongLength);
}

internal static class MtpCartridgeSession
{
    internal static string Text(string key, params object[] args) => LocalizedText.Tf("client", key, key, args);
    private const string Marker = "[nopatch]";
    private const ulong Bucket = 4UL << 20;
    internal static ulong Allocated(ulong size) => (size + Bucket - 1) / Bucket * Bucket;

    // 草稿、确认和提交均按设备空闲空间加上待删除对象释放的桶计算。
    internal static long RemainingBytes(WaterCartScanResult scan, IEnumerable<WaterCartEntry> removed,
        IEnumerable<long> addedLengths)
    {
        long free = checked((long)scan.Mtp.MtpStorageFreeBytes);
        foreach (var entry in removed) free += (long)Allocated((ulong)entry.AllocatedSizeBytesOverride);
        foreach (long length in addedLengths) free -= (long)Allocated((ulong)length);
        return free;
    }

    // 固件只折叠 ASCII，以免关联到另一个非 ASCII 同名游戏的存档。
    internal static string Fold(string name) => string.Create(name.Length, name, (span, s) =>
    {
        for (int i = 0; i < s.Length; i++) span[i] = s[i] is >= 'A' and <= 'Z' ? (char)(s[i] + 32) : s[i];
    });

    private static bool IsMenu(string name) => Fold(name) == "menu" ||
        name.Length > 5 && Fold(name).StartsWith("menu_", StringComparison.Ordinal);

    internal static WaterCartScanResult Scan(IMtpCartridgeClient client, Action<string>? log = null)
    {
        var storage = client.GetStorageInfo();
        var objects = client.ListRootObjects().Where(o => !o.IsFolder).ToArray();
        var result = new WaterCartScanResult
        {
            IsMtpMode = true, MtpDeviceId = client.DeviceInfo.DeviceId, IsChipRecognized = false,
            MtpStorageTotalBytes = storage.TotalBytes, MtpStorageFreeBytes = storage.FreeBytes,
            Geometry = new() { DeviceSizeBytes = checked((int)storage.TotalBytes) },
        };
        var byName = objects.ToLookup(o => Fold(Path.GetFileNameWithoutExtension(o.FileName)));
        foreach (var rom in objects.Where(o => Fold(Path.GetExtension(o.FileName)) == ".gba"))
        {
            string name = Path.GetFileNameWithoutExtension(rom.FileName);
            if (IsMenu(name) || Fold(rom.ObjectId) is "0x300" or "768" or "o300" or "0x00000300")
            {
                result.MtpMenuObjectId = rom.ObjectId;
                result.MtpMenuFileName = rom.FileName;
                result.MtpMenuSizeBytes = rom.SizeBytes;
                continue;
            }
            var related = byName[Fold(name)];
            var save = related.FirstOrDefault(o => Fold(Path.GetExtension(o.FileName)) == ".sav");
            var cover = related.FirstOrDefault(o => Fold(Path.GetExtension(o.FileName)) is ".bmp" or ".jpg" or ".png");
            AddEntry(result, name, rom.ObjectId, rom.SizeBytes, save?.ObjectId, (int)(save?.SizeBytes ?? 0), cover?.ObjectId);
        }
        log?.Invoke(Text("mtp_scan", client.DeviceInfo.FriendlyName, result.Entries.Count, storage.FreeBytes / 1048576d));
        return result;
    }

    private static void AddEntry(WaterCartScanResult scan, string name, string id, ulong bytes, string? save, int size, string? cover)
    {
        // WPD 的对象 ID 是不透明字符串。工作区序号只用作本次扫描的关联键。
        int slot = scan.Entries.Count;
        var game = new DetectedNorGameInfo { Title = name };
        var entry = new WaterCartEntry
        {
            HeaderGame = game, EntrySlotOverride = slot, DirectoryTitleOverride = name,
            SourceTextOverride = "USB MTP", AllocatedSizeBytesOverride = checked((int)bytes),
        };
        scan.Games.Add(game);
        scan.Entries.Add(entry);
        scan.MtpObjectMap.Add(slot, id);
        if (cover != null) scan.MtpCoverObjectMap.Add(slot, cover);
        SetSave(scan, entry, save, size);
    }

    internal static void SetSave(WaterCartScanResult scan, WaterCartEntry entry, string? id, int size)
    {
        int slot = entry.EntrySlot;
        if (size == 0) id = null;
        if (id == null) scan.MtpSaveObjectMap.Remove(slot);
        else scan.MtpSaveObjectMap[slot] = id;
        entry.SaveLengthBytesOverride = size;
        scan.WaterLinkSaveDataByEntrySlot[slot] = id != null;
        scan.WaterLinkSaveStatusTextByEntrySlot[slot] = id == null ? "—" : Text("mtp_save", size / 1024d);
    }

    // 固件按最后一个非空的 64 KiB bank 列出存档，短文件的其余字节保持 FF。
    internal static int SaveSize(ReadOnlySpan<byte> data)
    {
        int last = data.LastIndexOfAnyExcept((byte)0xFF);
        return last < 0 ? 0 : last < 65536 ? 65536 : 131072;
    }

    private static bool Invalid(char c) => c < 32 || "<>:\"/\\|?*".Contains(c);
    private static string Base(string title) => title.EndsWith(".gba", StringComparison.OrdinalIgnoreCase) ? title[..^4] : title;

    private static string NewName(MtpNewRom rom, HashSet<string> names)
    {
        string name = new string(Base(rom.Title).Select(c => Invalid(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        bool marked = name.Contains(Marker, StringComparison.OrdinalIgnoreCase);
        if (marked) name = name.Replace(Marker, "", StringComparison.OrdinalIgnoreCase).TrimEnd();
        if (name.Length == 0) name = "GBA";
        if (IsMenu(name) || Fold(name) == "menu_") name = "GBA-" + name;
        for (int i = 1; ; i++)
        {
            string suffix = (i == 1 ? "" : $" ({i})") + (marked || !rom.Waitcnt ? Marker : "");
            int length = Math.Min(64 - suffix.Length, name.Length);
            if (length > 0 && char.IsHighSurrogate(name[length - 1])) length--;
            string candidate = name[..length] + suffix;
            if (names.Add(Fold(candidate))) return candidate;
        }
    }

    internal static WaterCartScanResult CommitWorkspaceChanges(IMtpCartridgeClient client, MtpWorkspacePlan plan,
        Action<string>? log, Action<int>? onBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var scan = plan.Scan;
        if (!scan.IsMtpMode || scan.MtpDeviceId != client.DeviceInfo.DeviceId)
            throw new InvalidOperationException(Text("desk_analyze_first"));
        bool addingCovers = plan.Covers.Count > 0 || plan.Added.Any(r => r.Cover != null);
        ulong limit = scan.MtpCoverObjectMap.Count > 0 || addingCovers ? 0x320000UL : 0x3A0000UL;
        if (plan.Menu != null && (plan.Menu.Length < 192 || (ulong)plan.Menu.Length > limit) ||
            addingCovers && plan.Menu == null && scan.MtpMenuSizeBytes is 0 or > 0x320000)
            throw new InvalidDataException(Text("mtp_menu_limit", limit / 1024));
        var live = scan.Entries.Where(e => !plan.Removed.Contains(e.EntrySlot)).ToDictionary(e => e.EntrySlot, e => e.Title);
        var names = live.Values.Select(Fold).ToHashSet();
        var renames = new List<(int Slot, string Name)>();
        // 先确定整个批次的名称和顺序。链式改名先腾出目标名，循环或重复则在写入前拒绝。
        var pending = plan.Renamed.ToDictionary(p => p.Key, p => Base(p.Value));
        while (pending.Count > 0)
        {
            int slot = pending.Keys.FirstOrDefault(s => live.ContainsKey(s) &&
                (Fold(live[s]) == Fold(pending[s]) || !names.Contains(Fold(pending[s]))), -1);
            if (slot < 0) throw new InvalidDataException(Text("mtp_duplicate"));
            string name = pending[slot];
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || IsMenu(name) || name.Any(Invalid))
                throw new InvalidDataException(Text("mtp_name", name));
            names.Remove(Fold(live[slot]));
            names.Add(Fold(name));
            live[slot] = name;
            renames.Add((slot, name));
            pending.Remove(slot);
        }
        var added = plan.Added.Select(r => (Rom: r, Name: NewName(r, names))).ToList();
        if (live.Count + added.Count > ChdrDirectoryCodec.EntryCount) throw new IOException(Text("mtp_full"));
        foreach (var (rom, _) in added)
        {
            if (rom.Data.Length is 0 or > 32 * 1024 * 1024) throw new InvalidDataException(Text("mtp_rom_size"));
            if (rom.Save != null) ValidateSave(rom.Save);
        }
        foreach (var cover in plan.Covers.Values.Concat(plan.Added.Select(r => r.Cover).OfType<MtpCover>()))
            if (cover.Data.Length == 0 || cover.Extension is not (".bmp" or ".jpg" or ".png"))
                throw new InvalidDataException(Text("mtp_cover"));
        if (plan.ClearedCovers.Any(k => !live.ContainsKey(k) || !scan.MtpCoverObjectMap.ContainsKey(k) || plan.Covers.ContainsKey(k)))
            throw new InvalidOperationException(Text("desk_analyze_first"));
        if (plan.Covers.Keys.Any(k => !live.ContainsKey(k)) || plan.Removed.Any(k => !scan.MtpObjectMap.ContainsKey(k)))
            throw new InvalidOperationException(Text("desk_analyze_first"));

        long available = RemainingBytes(scan, scan.Entries.Where(e => plan.Removed.Contains(e.EntrySlot)),
            added.Select(a => a.Rom.Data.LongLength));
        if (available < 0) throw new IOException(Text("mtp_full"));
        ulong free = (ulong)available;

        string Write(string file, byte[] data)
        {
            ct.ThrowIfCancellationRequested();
            log?.Invoke(Text("mtp_write", file));
            plan.WriteStarted = true;
            return client.WriteObject(file, data, onBytes, ct);
        }
        void Delete(string id)
        {
            ct.ThrowIfCancellationRequested();
            plan.WriteStarted = true;
            client.DeleteObject(id);
        }

        // 用已成功提交的对象 ID 更新本地视图，不追加全卡重扫或读回。
        var next = new WaterCartScanResult
        {
            IsMtpMode = true, IsChipRecognized = false, MtpDeviceId = scan.MtpDeviceId, Geometry = scan.Geometry,
            MtpStorageTotalBytes = scan.MtpStorageTotalBytes, MtpStorageFreeBytes = free,
            MtpMenuFileName = scan.MtpMenuFileName, MtpMenuObjectId = scan.MtpMenuObjectId, MtpMenuSizeBytes = scan.MtpMenuSizeBytes,
        };
        if (plan.Menu is { } menu)
        {
            next.MtpMenuObjectId = Write("menu.gba", menu);
            next.MtpMenuFileName = "menu.gba";
            next.MtpMenuSizeBytes = (ulong)menu.Length;
        }
        foreach (int slot in plan.Removed) Delete(scan.MtpObjectMap[slot]);
        foreach (var (slot, name) in renames)
        {
            ct.ThrowIfCancellationRequested();
            plan.WriteStarted = true;
            client.RenameObject(scan.MtpObjectMap[slot], name + ".gba");
        }
        foreach (var entry in scan.Entries)
        {
            int slot = entry.EntrySlot;
            if (live.TryGetValue(slot, out string? title))
            {
                if (plan.ClearedCovers.Contains(slot)) Delete(scan.MtpCoverObjectMap[slot]);
                AddEntry(next, title, scan.MtpObjectMap[slot], (ulong)entry.AllocatedSizeBytesOverride,
                    scan.MtpSaveObjectMap.GetValueOrDefault(slot), entry.SaveLengthBytesOverride,
                    plan.ClearedCovers.Contains(slot) ? null : scan.MtpCoverObjectMap.GetValueOrDefault(slot));
            }
        }
        foreach (var (rom, name) in added)
        {
            string id = Write(name + ".gba", rom.Data);
            string? coverId = rom.Cover is { } cover ? Write(name + cover.Extension, cover.Data) : null;
            string? saveId = rom.Save is { } save ? Write(name + ".sav", save) : null;
            AddEntry(next, name, id, (ulong)rom.Data.Length, saveId, SaveSize(rom.Save), coverId);
        }
        foreach (var (slot, cover) in plan.Covers)
        {
            if (scan.MtpCoverObjectMap.TryGetValue(slot, out var old)) Delete(old);
            int target = next.MtpObjectMap.Single(p => p.Value == scan.MtpObjectMap[slot]).Key;
            next.MtpCoverObjectMap[target] = Write(live[slot] + cover.Extension, cover.Data);
        }
        return next;
    }

    internal static byte[] ExportRom(IMtpCartridgeClient client, string objectId, Action<int>? onBytes, CancellationToken ct) =>
        client.ReadObject(objectId, onBytes, ct);

    private static string? FindSave(IMtpCartridgeClient client, string gameBaseName)
    {
        var files = client.ListRootObjects().Where(o => !o.IsFolder).ToArray();
        string key = Fold(gameBaseName);
        if (IsMenu(key) || !files.Any(o => Fold(o.FileName) == key + ".gba"))
            throw new InvalidOperationException(Text("mtp_installed"));
        return files.FirstOrDefault(o => Fold(o.FileName) == key + ".sav")?.ObjectId;
    }

    internal static byte[] ExportSave(IMtpCartridgeClient client, string gameBaseName, Action<int>? onBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string id = FindSave(client, gameBaseName) ?? throw new FileNotFoundException(Text("mtp_blank"));
        return client.ReadObject(id, onBytes, ct);
    }

    internal static void ValidateSave(byte[] data)
    {
        if (data.Length is 0 or > 131072) throw new InvalidDataException(Text("mtp_save_size"));
    }

    internal static string ImportSave(IMtpCartridgeClient client, string gameBaseName, byte[] saveBytes, Action<int>? onBytes, CancellationToken ct)
    {
        ValidateSave(saveBytes);
        ct.ThrowIfCancellationRequested();
        string? old = FindSave(client, gameBaseName);
        ct.ThrowIfCancellationRequested();
        if (old != null)
        {
            try { client.DeleteObject(old); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new IOException(Text("mtp_save_failed", gameBaseName, ex.Message), ex);
            }
        }
        try { return client.WriteObject(gameBaseName + ".sav", saveBytes, onBytes, ct); }
        catch (Exception ex) when (old != null || ex is not OperationCanceledException)
        {
            throw new IOException(Text(old != null ? "mtp_save_lost" : "mtp_save_failed", gameBaseName, ex.Message), ex);
        }
    }

    internal static void ClearSave(IMtpCartridgeClient client, string gameBaseName)
    {
        if (FindSave(client, gameBaseName) is { } id) client.DeleteObject(id);
    }
}
