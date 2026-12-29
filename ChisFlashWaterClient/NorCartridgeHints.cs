using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChisFlashWaterClient;

/// <summary>
/// 上层卡带兼容与展示提示表，数据来自嵌入资源 data/nor/nor-cartridge-hints.json。
/// 仅供候选提示与历史流程兼容，不代表 NOR 芯片本身属性。
/// </summary>
internal static class NorCartridgeHints
{
    private const string HintsResourceName = "ChisFlashWaterClient.cartridge-hints.nor-hints.json";
    private const int SupportedSchemaVersion = 1;

    internal sealed record HintEntry(
        string NorId,
        GbaNorCategory GbaCategory = GbaNorCategory.Unknown,
        bool Is01G = false,
        GbcNorSectorLayout GbcSectorLayout = GbcNorSectorLayout.Unknown);

    private sealed class HintsDocument
    {
        public int SchemaVersion { get; set; }
        public string? CatalogVersion { get; set; }
        public List<HintDto> Hints { get; set; } = [];
    }

    private sealed class HintDto
    {
        public string NorId { get; set; } = "";
        public GbaNorCategory GbaCategory { get; set; } = GbaNorCategory.Unknown;
        public bool Is01G { get; set; }
        public GbcNorSectorLayout GbcSectorLayout { get; set; } = GbcNorSectorLayout.Unknown;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Dictionary<string, HintEntry> HintsByNorId = LoadEmbeddedHints();

    private static Dictionary<string, HintEntry> LoadEmbeddedHints()
    {
        using var stream = typeof(NorCartridgeHints).Assembly.GetManifestResourceStream(HintsResourceName)
            ?? throw new InvalidOperationException($"Missing embedded NOR compatibility hints resource: {HintsResourceName}");
        var doc = JsonSerializer.Deserialize<HintsDocument>(stream, JsonOptions)
            ?? throw new InvalidOperationException("NOR compatibility hints JSON deserialized to null.");
        if (doc.SchemaVersion != SupportedSchemaVersion)
            throw new InvalidOperationException($"Unsupported NOR compatibility hints schemaVersion: {doc.SchemaVersion}");

        var map = new Dictionary<string, HintEntry>(doc.Hints.Count, StringComparer.Ordinal);
        foreach (var dto in doc.Hints)
        {
            if (string.IsNullOrWhiteSpace(dto.NorId))
                throw new InvalidOperationException("NOR compatibility hints contain an empty norId.");
            if (!NorChipCatalog.ContainsId(dto.NorId))
                throw new InvalidOperationException($"NOR compatibility hints reference unknown norId: {dto.NorId}");
            if (!map.TryAdd(dto.NorId, new HintEntry(dto.NorId, dto.GbaCategory, dto.Is01G, dto.GbcSectorLayout)))
                throw new InvalidOperationException($"Duplicate NOR compatibility hints norId: {dto.NorId}");
        }
        return map;
    }

    internal static HintEntry? Find(string? norId) =>
        norId is not null && HintsByNorId.TryGetValue(norId, out var hint) ? hint : null;

    internal static GbaNorCategory GetGbaCategory(byte[] wordId) =>
        Find(NorChipCatalog.FromWordId(wordId)?.Id)?.GbaCategory ?? GbaNorCategory.Unknown;

    internal static bool IsGba01G(byte[] wordId) =>
        Find(NorChipCatalog.FromWordId(wordId)?.Id)?.Is01G == true;

    internal static GbcNorSectorLayout GetGbcSectorLayout(string? norId) =>
        Find(norId)?.GbcSectorLayout ?? GbcNorSectorLayout.Unknown;
}
