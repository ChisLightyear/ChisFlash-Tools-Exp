using BuilderCatalog = GbaMultiMenuBuilder.Services.GbaCoverCatalog;
using BuilderSchemaIssue = GbaMultiMenuBuilder.Services.GbaCoverCsvSchemaIssue;

namespace ChisFlashWaterClient;

public sealed record GbaCoverCatalogEntry(string GameCode, string Title, string CoverPath);

public static class GbaCoverCatalog
{
    public static string? FindCatalogDirectory() =>
        BuilderCatalog.FindCatalogDirectory();

    public static Dictionary<string, GbaCoverCatalogEntry> LoadPrimaryByGameCode(string directory)
    {
        var loaded = BuilderCatalog.LoadPrimaryByGameCode(directory);
        var result = new Dictionary<string, GbaCoverCatalogEntry>(loaded.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, entry) in loaded)
        {
            result[key] = new GbaCoverCatalogEntry(entry.GameCode, entry.Title, entry.CoverPath);
        }
        return result;
    }

    public static BuilderSchemaIssue? InspectCatalogCsv(string directory) =>
        BuilderCatalog.InspectCatalogCsv(directory);

    public static string BuildNormalizedCsvContent(string directory, BuilderSchemaIssue issue) =>
        BuilderCatalog.BuildNormalizedCsvContent(directory, issue);

    public static string CreateNormalizedCsvFile(string directory, BuilderSchemaIssue issue) =>
        BuilderCatalog.CreateNormalizedCsvFile(directory, issue);

    public static bool TryFindByGameCode(
        IReadOnlyDictionary<string, GbaCoverCatalogEntry> catalog,
        string? gameCode,
        out GbaCoverCatalogEntry? entry,
        out string matchedGameCode)
    {
        var adapted = new Dictionary<string, GbaMultiMenuBuilder.Services.GbaCoverCatalogEntry>(
            catalog.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in catalog)
        {
            adapted[key] = new GbaMultiMenuBuilder.Services.GbaCoverCatalogEntry(value.GameCode, value.Title, value.CoverPath);
        }
        if (BuilderCatalog.TryFindByGameCode(adapted, gameCode, out var matched) && matched is not null)
        {
            matchedGameCode = matched.GameCode;
            entry = new GbaCoverCatalogEntry(matched.GameCode, matched.Title, matched.CoverPath);
            return true;
        }
        matchedGameCode = string.Empty;
        entry = null;
        return false;
    }
}
