using System.Text.Json;
using System.Text.Json.Serialization;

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

/// <summary>按总线上的实际 ID 查家族，再按嵌入目录 data/nor/nor-catalog.json 中的 CFI 规则细分型号。</summary>
internal static class NorChipCatalog
{
    private const string CatalogResourcePrefix = "ChisFlashWaterClient.nor.";
    private const int SupportedSchemaVersion = 3;

    internal sealed record Entry(string Family, string? WordId, string? ByteId, int CapacityMiB,
        bool IsDualDie = false, int WriteDefault = NorGeometryInfo.StandardBufferWriteDefault,
        Func<NorCfiFields, string?>? Variant = null, string? ByteFamily = null, Func<NorCfiFields, string?>? ByteVariant = null,
        int ByteProgramLimit = ushort.MaxValue, string Id = "", IReadOnlyList<string>? Aliases = null)
    {
        internal string Name(int capacityBytes, NorCfiFields cfi) =>
            capacityBytes == CapacityMiB * 1024 * 1024 ? Variant?.Invoke(cfi) ?? Family : Family;

        internal string ByteName(int capacityBytes, NorCfiFields cfi) =>
            ByteFamily is null ? Name(capacityBytes, cfi) :
            (capacityBytes == CapacityMiB * 1024 * 1024 ? ByteVariant?.Invoke(cfi) : null) ?? ByteFamily;
    }

    private sealed class CatalogDocument
    {
        public int SchemaVersion { get; set; }
        public string? CatalogVersion { get; set; }
        public List<CatalogEntryDto> Entries { get; set; } = [];
    }

    private sealed class CatalogEntryDto
    {
        public string Id { get; set; } = "";
        public string Family { get; set; } = "";
        public List<string>? Aliases { get; set; }
        public string? WordId { get; set; }
        public string? ByteId { get; set; }
        public int CapacityMiB { get; set; }
        public bool IsDualDie { get; set; }
        public int WriteDefault { get; set; } = NorGeometryInfo.StandardBufferWriteDefault;
        public int ByteProgramLimit { get; set; } = ushort.MaxValue;
        public string? ByteFamily { get; set; }
        public List<VariantRuleDto>? VariantRules { get; set; }
        public List<VariantRuleDto>? ByteVariantRules { get; set; }
    }

    private sealed class VariantRuleDto
    {
        public int[]? BufferBytes { get; set; }
        public int[]? InterfaceCode { get; set; }
        public int? Silicon { get; set; }
        public int? SiliconShiftRight2 { get; set; }
        public int? Protection { get; set; }
        public string Name { get; set; } = "";

        internal bool Matches(NorCfiFields cfi)
        {
            if (BufferBytes is { Length: > 0 } buffers && Array.IndexOf(buffers, cfi.BufferBytes) < 0)
                return false;
            if (InterfaceCode is { Length: > 0 } interfaces && Array.IndexOf(interfaces, cfi.InterfaceCode) < 0)
                return false;
            if (Silicon is { } silicon && cfi.Silicon != silicon)
                return false;
            if (SiliconShiftRight2 is { } shifted && (cfi.Silicon >> 2) != shifted)
                return false;
            if (Protection is { } protection && cfi.Protection != protection)
                return false;
            return true;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Entry[] Entries = LoadEmbeddedCatalog();

    private static Entry[] LoadEmbeddedCatalog()
    {
        var assembly = typeof(NorChipCatalog).Assembly;
        var resourceNames = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(CatalogResourcePrefix, StringComparison.Ordinal) &&
                           name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (resourceNames.Length == 0)
            throw new InvalidOperationException($"Missing embedded NOR catalog resources: {CatalogResourcePrefix}*.json");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var wordIds = new HashSet<string>(StringComparer.Ordinal);
        var byteIds = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<Entry>();

        foreach (string resourceName in resourceNames)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Failed to read embedded NOR catalog resource: {resourceName}");
            var doc = JsonSerializer.Deserialize<CatalogDocument>(stream, JsonOptions)
                ?? throw new InvalidOperationException($"NOR catalog JSON deserialized to null: {resourceName}");
            if (doc.SchemaVersion != SupportedSchemaVersion)
                throw new InvalidOperationException($"Unsupported NOR catalog schemaVersion: {doc.SchemaVersion} ({resourceName})");

            for (int i = 0; i < doc.Entries.Count; i++)
            {
                var dto = doc.Entries[i];
                if (string.IsNullOrWhiteSpace(dto.Id) || !ids.Add(dto.Id))
                    throw new InvalidOperationException($"NOR catalog id is empty or duplicated: {dto.Id} ({resourceName})");
                if (string.IsNullOrWhiteSpace(dto.Family))
                    throw new InvalidOperationException($"NOR catalog entry family is empty: {dto.Id} ({resourceName})");
                if (dto.CapacityMiB <= 0)
                    throw new InvalidOperationException($"Invalid NOR catalog entry capacityMiB: {dto.Id} = {dto.CapacityMiB} ({resourceName})");
                if (dto.WriteDefault <= 0)
                    throw new InvalidOperationException($"Invalid NOR catalog entry writeDefault: {dto.Id} = {dto.WriteDefault} ({resourceName})");
                if (dto.ByteProgramLimit <= 0)
                    throw new InvalidOperationException($"Invalid NOR catalog entry byteProgramLimit: {dto.Id} = {dto.ByteProgramLimit} ({resourceName})");

                string? wordId = NormalizeSignature(dto.Id, "wordId", dto.WordId, 16, wordIds);
                string? byteId = NormalizeSignature(dto.Id, "byteId", dto.ByteId, 8, byteIds);
                if (wordId is null && byteId is null)
                    throw new InvalidOperationException($"NOR catalog entry requires at least wordId or byteId: {dto.Id} ({resourceName})");

                ValidateRules(dto.Id, "variantRules", dto.VariantRules);
                ValidateRules(dto.Id, "byteVariantRules", dto.ByteVariantRules);

                list.Add(new Entry(
                    Family: dto.Family,
                    WordId: wordId,
                    ByteId: byteId,
                    CapacityMiB: dto.CapacityMiB,
                    IsDualDie: dto.IsDualDie,
                    WriteDefault: dto.WriteDefault,
                    Variant: CompileRules(dto.VariantRules),
                    ByteFamily: dto.ByteFamily,
                    ByteVariant: CompileRules(dto.ByteVariantRules),
                    ByteProgramLimit: dto.ByteProgramLimit,
                    Id: dto.Id,
                    Aliases: dto.Aliases is { Count: > 0 } ? dto.Aliases.ToArray() : null));
            }
        }

        if (list.Count == 0)
            throw new InvalidOperationException("NOR catalog entries cannot be empty.");

        return list.ToArray();
    }

    private static string? NormalizeSignature(string id, string field, string? raw, int maxHexLength, HashSet<string> seen)
    {
        if (raw is null) return null;
        string key = raw.Trim().ToUpperInvariant();
        if (key.Length == 0 || key.Length % 2 != 0 || key.Length > maxHexLength)
            throw new InvalidOperationException($"Invalid {field} length in NOR catalog entry {id}: {raw}");
        for (int i = 0; i < key.Length; i++)
        {
            char c = key[i];
            bool hex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F');
            if (!hex)
                throw new InvalidOperationException($"Non-hex character in {field} of NOR catalog entry {id}: {raw}");
        }
        if (!seen.Add(key))
            throw new InvalidOperationException($"Duplicate NOR catalog {field} signature: {key} (entry {id})");
        return key;
    }

    private static void ValidateRules(string id, string field, List<VariantRuleDto>? rules)
    {
        if (rules is null) return;
        for (int i = 0; i < rules.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(rules[i].Name))
                throw new InvalidOperationException($"Missing name in {field}[{i}] of NOR catalog entry {id}");
        }
    }

    private static Func<NorCfiFields, string?>? CompileRules(List<VariantRuleDto>? rules)
    {
        if (rules is not { Count: > 0 }) return null;
        var compiled = rules.ToArray();
        return cfi =>
        {
            for (int i = 0; i < compiled.Length; i++)
            {
                if (compiled[i].Matches(cfi))
                    return compiled[i].Name;
            }
            return null;
        };
    }

    internal static bool ContainsId(string id) =>
        Array.Exists(Entries, entry => string.Equals(entry.Id, id, StringComparison.Ordinal));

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
