namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    // 编辑器只展示当前组；封面包和目录属于整张卡，也可能有多个条目共用同一张封面。
    private static (List<MenuItemConfigInfo> Items, byte[]? Pack) PrepareGbaCoverEdits(WaterCartScanResult scan,
        IReadOnlyList<MenuItemConfigInfo> visible, IReadOnlyList<Bitmap?> images, IReadOnlyList<bool> changed,
        IReadOnlyDictionary<int, string> gameCodes)
    {
        var items = scan.MenuConfig.Items.Select(WaterMenuConfigCodec.Clone).ToList();
        var edits = new Dictionary<int, Bitmap?>();
        for (int i = 0; i < visible.Count; i++)
        {
            int index = visible[i].Index;
            items[index].Title = visible[i].Title;
            items[index].TitleLength = visible[i].TitleLength;
            if (changed[i]) edits.Add(index, images[i]);
        }
        if (edits.Count == 0) return (items, null);

        var preview = scan.GbaMenuFirstScreenPreview;
        var palette = BuildGbaPreviewCoverPalette(preview);
        var decoded = new List<Bitmap>();
        var slots = new SortedDictionary<int, GbaMenuCoverSource>();
        string Code(MenuItemConfigInfo item) => gameCodes.GetValueOrDefault(item.StartBucket)
            ?? preview.GameCodesByIndex.GetValueOrDefault(item.CoverIndex) ?? "UNKN";
        try
        {
            foreach (var item in items)
            {
                if (edits.ContainsKey(item.Index) || (item.CoverFlags & 1) == 0 || slots.ContainsKey(item.CoverIndex)) continue;
                Bitmap image = DecodeGbaMenuCover(preview, item, palette) ?? throw new InvalidDataException(
                    ChisFlashWaterClient.Services.LocalizedText.T("error", "cover_pack_layout_invalid", "The current cover pack layout is invalid."));
                decoded.Add(image);
                slots.Add(item.CoverIndex, new(preview.GameCodesByIndex.GetValueOrDefault(item.CoverIndex) ?? Code(item), image));
            }
            // 先安排可以原位替换的图，再给新图或共用封面的分离编辑分配空位。
            foreach (var (index, image) in edits.OrderBy(pair => (items[pair.Key].CoverFlags & 1) == 0))
            {
                var item = items[index];
                if (image is null)
                {
                    item.CoverFlags &= 0xfe;
                    item.CoverIndex = 0xff;
                    continue;
                }
                int slot = item.CoverIndex;
                if ((item.CoverFlags & 1) == 0 || slot >= GbaMenuCoverPackBuilder.MaxCoverCount || slots.ContainsKey(slot))
                    slot = Enumerable.Range(0, GbaMenuCoverPackBuilder.MaxCoverCount).FirstOrDefault(i => !slots.ContainsKey(i), -1);
                if (slot < 0) throw new InvalidOperationException(ChisFlashWaterClient.Services.LocalizedText.T(
                    "error", "cover_slots_full", "All 63 cover slots are in use."));
                slots.Add(slot, new(Code(item), image));
                item.CoverIndex = (byte)slot;
                item.CoverFlags |= 1;
            }
            using Bitmap blank = new(GbaMenuCoverPackBuilder.CoverWidth, GbaMenuCoverPackBuilder.CoverHeight);
            var unused = new GbaMenuCoverSource("UNKN", blank);
            int count = slots.Count == 0 ? 1 : slots.Keys.Last() + 1;
            var sources = Enumerable.Range(0, count).Select(i => slots.GetValueOrDefault(i, unused)).ToArray();
            return (items, GbaMenuCoverPackBuilder.Build(sources).PackData);
        }
        finally { foreach (var image in decoded) image.Dispose(); }
    }
}
