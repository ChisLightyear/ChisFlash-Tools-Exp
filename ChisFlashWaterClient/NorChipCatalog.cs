namespace ChisFlashWaterClient;

internal readonly record struct NorCfiFields(int BufferBytes, int InterfaceCode = -1, int Silicon = 0, int Protection = 0)
{
    // x16 读取和现有 GB 窗口都把 CFI 字节放在偶地址。PRI 的地址来自主查询表。
    internal static NorCfiFields Decode(byte[] window, int bufferBytes)
    {
        if (window.Length < 0x53) return new(bufferBytes);
        int bus = window[0x50] | window[0x52] << 8;
        int pri = (window[0x2A] | window[0x2C] << 8) * 2;
        if (pri + 30 >= window.Length || window[pri] != 'P' || window[pri + 2] != 'R' || window[pri + 4] != 'I')
            return new(bufferBytes, bus);
        return new(bufferBytes, bus, window[pri + 10], window[pri + 30]);
    }
}

/// <summary>按总线上的实际 ID 查家族，再按该家族手册定义的 CFI 特征细分型号。</summary>
internal static class NorChipCatalog
{
    internal sealed record Entry(string Family, string? WordId, string? ByteId, int CapacityMiB,
        GbaNorCategory Category = GbaNorCategory.Unknown, bool IsDualDie = false, bool Is01G = false,
        GbcNorSectorLayout Layout = GbcNorSectorLayout.Unknown, int WriteDefault = NorGeometryInfo.StandardBufferWriteDefault,
        Func<NorCfiFields, string?>? Variant = null, string? ByteFamily = null, Func<NorCfiFields, string?>? ByteVariant = null,
        int ByteProgramLimit = ushort.MaxValue)
    {
        internal string Name(int capacityBytes, NorCfiFields cfi) =>
            capacityBytes == CapacityMiB * 1024 * 1024 ? Variant?.Invoke(cfi) ?? Family : Family;

        internal string ByteName(int capacityBytes, NorCfiFields cfi) =>
            ByteFamily is null ? Name(capacityBytes, cfi) :
            (capacityBytes == CapacityMiB * 1024 * 1024 ? ByteVariant?.Invoke(cfi) : null) ?? ByteFamily;
    }

    // WordId 为盖中盖原始八字节，ByteId 为 GB 的 X00/X02/X1C/X1E。
    // MX29LV640 只定义厂商和器件两个地址，后两个扩展地址的读数不参与匹配。
    private static readonly Entry[] Entries =
    [
        new("MX29LV640EB", "C200CB22", "C2CB", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtStart),
        new("MX29LV640ET", "C200C922", "C2C9", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtEnd),
        new("MX29GL640EB", "C2007E2210220022", "C27E1000", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtStart, WriteDefault: 32),
        new("MX29GL640ET", "C2007E2210220122", "C27E1001", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtEnd, WriteDefault: 32),
        new("MX29GL640E H/L", "C2007E220C220122", "C27E0C01", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.Uniform,
            WriteDefault: 32, Variant: c => c.Protection switch { 4 => "MX29GL640EL", 5 => "MX29GL640EH", _ => null }),
        Gl064("01007E2210220022", "017E1000", "Model 04", "W29GL064CB", GbcNorSectorLayout.BootAtStart),
        Gl064("01007E2210220122", "017E1001", "Model 03", "W29GL064CT", GbcNorSectorLayout.BootAtEnd),
        Gl064("01007E220C220122", "017E0C01", "01/02/V1/V2", "W29GL064C H/L", GbcNorSectorLayout.Uniform),
        Gl064("01007E2213220122", null, "06/07/V6/V7", null, GbcNorSectorLayout.Uniform),
        new("S29GL064M R0", null, "017E1300", 8, Layout: GbcNorSectorLayout.Uniform, WriteDefault: 32),
        new("S29GL032M R0", null, "017E1C00", 4, WriteDefault: 32),
        Gl032("01007E221A220022", "017E1A00", "Bottom", "W29GL032CB"),
        Gl032("01007E221A220122", "017E1A01", "Top", "W29GL032CT"),
        Gl032("01007E221D220022", "017E1D00", "Uniform", null),
        new("W29GL032C H/L", "01007E221D220122", "017E1D01", 4, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("S29GL128M", "01007E2212220022", "017E1200", 16, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("S29GL256M", "01007E2212220122", "017E1201", 32, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("S29GL128N/P/S / W29GL128C", "01007E2221220122", "017E2101", 16, GbaNorCategory.SingleGame,
            WriteDefault: 32, Variant: c => GlWordName(c, "S29GL128S", Gl128ByteName),
            ByteFamily: "S29GL128N/P / W29GL128C", ByteVariant: Gl128ByteName),
        new("S29GL256N/P/S", "01007E2222220122", "017E2201", 32, GbaNorCategory.SingleGame,
            WriteDefault: 32, Variant: c => GlWordName(c, "S29GL256S", Gl256ByteName),
            ByteFamily: "S29GL256N/P", ByteVariant: Gl256ByteName),
        new("MX29GL128E/F", "C2007E2221220122", "C27E2101", 16, GbaNorCategory.SingleGame, WriteDefault: 64),
        new("MX29GL256E/F", "C2007E2222220122", "C27E2201", 32, GbaNorCategory.SingleGame, WriteDefault: 64),
        new("MX29GL512E/F/G", "C2007E2223220122", "C27E2301", 64, GbaNorCategory.Multicart, WriteDefault: 64,
            Variant: c => c.BufferBytes switch { 64 => "MX29GL512E/F", 512 => "MX29GL512G", _ => null }),
        new("MX68GL1G0F/G", "C2007E2228220122", "C27E2801", 128, GbaNorCategory.Multicart, Is01G: true, WriteDefault: 64,
            Variant: c => c.BufferBytes switch { 64 => "MX68GL1G0F", 512 => "MX68GL1G0G", _ => null }),
        new("W29GL256P", "EF007E2222220122", "EF7E2201", 32, GbaNorCategory.SingleGame, WriteDefault: 64),
        new("IS29GL032 (Bottom)", "9D007E221A220022", "9D7E1A00", 4, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("IS29GL032 (Top)", "9D007E221A220122", "9D7E1A01", 4, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("IS29GL032 (Uniform Low)", "9D007E221D220022", "9D7E1D00", 4, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("IS29GL032 (Uniform High)", "9D007E221D220122", "9D7E1D01", 4, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("IS29GL064 (Bottom)", "9D007E2210220022", "9D7E1000", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtStart, WriteDefault: 32),
        new("IS29GL064 (Top)", "9D007E2210220122", "9D7E1001", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtEnd, WriteDefault: 32),
        new("IS29GL064 (Uniform Low)", "9D007E220C220022", "9D7E0C00", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.Uniform, WriteDefault: 32),
        new("IS29GL064 (Uniform High)", "9D007E220C220122", "9D7E0C01", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.Uniform, WriteDefault: 32),
        new("IS29GL128", "9D007E2221220122", "9D7E2101", 16, GbaNorCategory.SingleGame, WriteDefault: 64, ByteProgramLimit: 32),
        new("IS29GL256", "9D007E2222220122", "9D7E2201", 32, GbaNorCategory.SingleGame, WriteDefault: 64, ByteProgramLimit: 32),
        new("M29W640GL", "20007E220C220022", "207E0C00", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.Uniform, WriteDefault: 32),
        new("M29W640GH", "20007E220C220122", "207E0C01", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.Uniform, WriteDefault: 32),
        new("M29W128GL", "20007E2221220022", "207E2100", 16, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("M29W128GH", "20007E2221220122", "207E2101", 16, GbaNorCategory.SingleGame, WriteDefault: 32),
        new("M29W256G", "20007E2222220122", "207E2201", 32, GbaNorCategory.SingleGame, WriteDefault: 32,
            Variant: c => c.Protection switch { 4 => "M29W256GL", 5 => "M29W256GH", _ => null }),
        new("28F064M29EWB", "89007E2210220022", "897E1000", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtStart),
        new("28F064M29EWT", "89007E2210220122", "897E1001", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.BootAtEnd),
        new("28F064M29EWH/EWL", "89007E220C220122", "897E0C01", 8, GbaNorCategory.SingleGame, Layout: GbcNorSectorLayout.Uniform),
        new("28F032M29EWB", "89007E221A220022", "897E1A00", 4, GbaNorCategory.SingleGame),
        new("28F032M29EWT", "89007E221A220122", "897E1A01", 4, GbaNorCategory.SingleGame),
        new("28F032M29EWH/EWL", "89007E221D220022", "897E1D00", 4, GbaNorCategory.SingleGame),
        Micron("89007E2221220122", "897E2101", 16, "JS28F128M29EWL/EWH", "MT28EW128ABA"),
        Micron("89007E2222220122", "897E2201", 32, "JS28F256M29EWL/EWH", "MT28EW256ABA"),
        Micron("89007E2223220122", "897E2301", 64, "28F512M29EW", "MT28EW512ABA"),
        new("MT28EW512A", "89007E2239220122", "897E3901", 64, GbaNorCategory.Multicart, ByteProgramLimit: 256),
        Micron("89007E2228220122", "897E2801", 128, "28F00AM29EW", "MT28EW01GABA"),
        new("28F00BM29EW / MT28FW02GBBA", "89007E2248220122", "897E4801", 256, GbaNorCategory.Multicart, IsDualDie: true,
            Variant: c => c.Silicon switch { 0x18 => "28F00BM29EW", 0x1C => "MT28FW02GBBA", _ => null },
            ByteFamily: "28F00BM29EW", ByteProgramLimit: 256),
        GlLarge("S29GL512", "01007E2223220122", "017E2301", 64),
        GlLarge("S29GL01G", "01007E2228220122", "017E2801", 128),
        GlLarge("S70GL02G", "01007E2248220122", "017E4801", 256),
    ];

    private static string? GlWordName(NorCfiFields c, string sModel, Func<NorCfiFields, string?> byteModel) =>
        (c.BufferBytes, c.InterfaceCode) switch
        {
            (512, 1 or -1) => sModel,
            (32 or 64, 2 or -1) => byteModel(c),
            _ => null,
        };

    private static string? Gl128ByteName(NorCfiFields c) => (c.BufferBytes, c.Silicon) switch
    {
        (32, _) => "S29GL128N",
        // Winbond W29GL128C 与 Spansion GL-P 均为 64 B，PRI+5 分别为 0Ch、14h。
        (64, 0x0C) => "W29GL128C",
        (64, 0x14) => "S29GL128P",
        (64, _) => "S29GL128P / W29GL128C",
        _ => null,
    };

    private static string? Gl256ByteName(NorCfiFields c) => c.BufferBytes switch
    {
        32 => "S29GL256N", 64 => "S29GL256P", _ => null,
    };

    private static Entry Gl032(string word, string bytes, string layout, string? winbond)
    {
        string family = $"S29GL032M/N ({layout})";
        return new(winbond is null ? family : $"{family} / {winbond}", word, bytes, 4, GbaNorCategory.SingleGame,
            WriteDefault: 32, Variant: c => (c.BufferBytes, c.Silicon >> 2) switch
            {
                (32, 2) => $"S29GL032M ({layout})", (32, 4) => $"S29GL032N ({layout})",
                (32, 3) => winbond, _ => null,
            });
    }

    private static Entry Gl064(string word, string? bytes, string model, string? winbond, GbcNorSectorLayout layout)
    {
        string family = $"S29GL064M/N/S {model}";
        return new(winbond is null ? family : $"{family} / {winbond}", word, bytes, 8, GbaNorCategory.SingleGame,
            Layout: layout, WriteDefault: 32, Variant: c => (c.BufferBytes, c.Silicon >> 2) switch
            {
                (256, _) or (64, 8) => $"S29GL064S {model}",
                (32, 4) => $"S29GL064N {model}",
                (32, 2) => "S29GL064M",
                (32, 3) => winbond,
                _ => null,
            });
    }

    private static Entry GlLarge(string prefix, string word, string bytes, int capacity)
    {
        bool hasN = capacity == 64;
        string family = prefix + (hasN ? "N/P/S/T" : "P/S/T");
        string byteFamily = prefix + (hasN ? "N/P/T" : "P/T");
        // GL-T 的 CFI 可报告 512 B，实际 x8 单次最多 256 B（Infineon KBA224466）。
        string? ByteVariant(NorCfiFields c) => c.BufferBytes switch
        {
            32 when hasN => prefix + "N", 64 => prefix + "P", 256 or 512 => prefix + "T", _ => null,
        };
        return new(family, word, bytes, capacity, GbaNorCategory.Multicart, IsDualDie: capacity == 256,
            Is01G: capacity == 128, WriteDefault: hasN ? 32 : 64, ByteFamily: byteFamily, ByteVariant: ByteVariant, ByteProgramLimit: 256,
            Variant: c => (c.BufferBytes, c.InterfaceCode) switch
            {
                (32, _) when hasN => prefix + "N", (64, _) => prefix + "P",
                (512, 1) => prefix + "S", (512, 2) => prefix + "T",
                (512, _) => prefix + "S/" + (prefix.EndsWith('G') ? "GT" : "T"), _ => null,
            });
    }

    // Micron M29EW 与 MT28EW 手册的 Primary Algorithm-Specific Extended Query 表，
    // PRI+5 的硅片版本分别为 18h 和 1Ch。同一写缓冲值可能出现在两代上。
    private static Entry Micron(string word, string bytes, int capacity, string legacy, string current) =>
        new($"{legacy} / {current}", word, bytes, capacity, capacity <= 32 ? GbaNorCategory.SingleGame : GbaNorCategory.Multicart,
            Is01G: capacity == 128, Variant: c => c.Silicon switch { 0x18 => legacy, 0x1C => current, _ => null }, ByteProgramLimit: 256);

    internal static Entry? FromWordId(byte[] id)
    {
        if (id.Length != 8) return null;
        string key = Convert.ToHexString(id);
        return Array.Find(Entries, entry => entry.WordId is { } signature && key.StartsWith(signature, StringComparison.Ordinal));
    }

    internal static Entry? FromByteId(byte[] id)
    {
        if (id.Length != 4) return null;
        string key = Convert.ToHexString(id);
        return Array.Find(Entries, entry => entry.ByteId is { } signature && key.StartsWith(signature, StringComparison.Ordinal));
    }

    // GB/MAX 原有卡型筛选接受这些厂商家族的回应，具体型号另按完整器件 ID 查询。
    internal static bool IsGbcFamilyResponse(byte[] id) => id is
        [0x01, 0x7E or 0x01, _, _] or [0x89 or 0x20 or 0x9D or 0xEF, 0x7E, _, _] or
        [0xC2, 0xCB or 0xC9 or 0x7E, _, _];
}
