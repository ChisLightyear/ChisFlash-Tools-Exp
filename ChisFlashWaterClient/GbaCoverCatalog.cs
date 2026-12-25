using System.Text;

namespace ChisFlashWaterClient;

public sealed record GbaCoverCatalogEntry(string GameCode, string Title, string CoverPath);

public static class GbaCoverCatalog
{
    public static string? FindCatalogDirectory() =>
        GbaMultiMenuBuilder.Services.GbaCoverCatalog.FindCatalogDirectory();

    public static Dictionary<string, GbaCoverCatalogEntry> LoadPrimaryByGameCode(string directory)
    {
        string catalogPath = Path.Combine(directory, "cover_index.csv");
        var records = ReadCsvRecords(catalogPath);
        if (records.Count == 0) throw new InvalidDataException("Cover catalog is empty.");
        string[] headers = records[0];
        Dictionary<string, int> columns = headers
            .Select((name, index) => (name, index))
            .ToDictionary(pair => pair.name, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, GbaCoverCatalogEntry> result = new(StringComparer.OrdinalIgnoreCase);
        for (int row = 1; row < records.Count; row++)
        {
            string[] fields = records[row];
            if (fields.Length < headers.Length)
            {
                continue;
            }

            string code = fields[columns["game_code"]];
            bool primary = bool.TryParse(fields[columns["primary_for_code"]], out bool parsed) && parsed;
            if (!primary || result.ContainsKey(code))
            {
                continue;
            }

            string relativePath = fields[columns["cover_file"]].Replace('/', Path.DirectorySeparatorChar);
            string coverPath = Path.GetFullPath(Path.Combine(directory, relativePath));
            if (File.Exists(coverPath))
            {
                result[code] = new GbaCoverCatalogEntry(code, fields[columns["canonical_title"]], coverPath);
            }
        }

        string overridesPath = Path.Combine(directory, "cover_overrides.csv");
        if (File.Exists(overridesPath))
        {
            var overrideRecords = ReadCsvRecords(overridesPath);
            string[] overrideHeaders = overrideRecords.Count > 0 ? overrideRecords[0] : [];
            Dictionary<string, int> overrideColumns = overrideHeaders
                .Select((name, index) => (name, index))
                .ToDictionary(pair => pair.name, pair => pair.index, StringComparer.OrdinalIgnoreCase);
            for (int row = 1; row < overrideRecords.Count; row++)
            {
                string[] fields = overrideRecords[row];
                if (fields.Length < overrideHeaders.Length)
                {
                    continue;
                }
                string code = fields[overrideColumns["game_code"]];
                string relativePath = fields[overrideColumns["cover_file"]].Replace('/', Path.DirectorySeparatorChar);
                string coverPath = Path.GetFullPath(Path.Combine(directory, relativePath));
                if (!result.ContainsKey(code) && File.Exists(coverPath))
                {
                    result[code] = new GbaCoverCatalogEntry(
                        code,
                        fields[overrideColumns["canonical_title"]],
                        coverPath);
                }
            }
        }

        return result;
    }

    private static List<string[]> ReadCsvRecords(string path)
    {
        var records = new List<string[]>();
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var fields = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        bool hasContent = false;
        int raw;
        while ((raw = reader.Read()) != -1)
        {
            char ch = (char)raw;
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        current.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
                hasContent = true;
            }
            else if (ch == ',')
            {
                fields.Add(current.ToString());
                current.Clear();
                hasContent = true;
            }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && reader.Peek() == '\n') reader.Read();
                if (hasContent || fields.Count > 0 || current.Length > 0)
                {
                    fields.Add(current.ToString());
                    current.Clear();
                    records.Add(fields.ToArray());
                    fields.Clear();
                    hasContent = false;
                }
            }
            else
            {
                current.Append(ch);
                hasContent = true;
            }
        }
        if (hasContent || fields.Count > 0 || current.Length > 0)
        {
            fields.Add(current.ToString());
            records.Add(fields.ToArray());
        }
        return records;
    }

    public static bool TryFindByGameCode(
        IReadOnlyDictionary<string, GbaCoverCatalogEntry> catalog,
        string? gameCode,
        out GbaCoverCatalogEntry? entry,
        out string matchedGameCode)
    {
        entry = null;
        matchedGameCode = string.Empty;
        string normalizedCode = (gameCode ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedCode.Length != 4)
        {
            return false;
        }

        if (catalog.TryGetValue(normalizedCode, out entry))
        {
            matchedGameCode = normalizedCode;
            return true;
        }

        HashSet<string> variants = [normalizedCode];
        for (int index = 0; index < normalizedCode.Length; index++)
        {
            char replacement = normalizedCode[index] switch
            {
                '0' => 'O',
                'O' => '0',
                _ => '\0',
            };
            if (replacement == '\0')
            {
                continue;
            }

            foreach (string candidate in variants.ToArray())
            {
                char[] characters = candidate.ToCharArray();
                characters[index] = replacement;
                variants.Add(new string(characters));
            }
        }

        List<KeyValuePair<string, GbaCoverCatalogEntry>> matches = variants
            .Where(candidate => !string.Equals(candidate, normalizedCode, StringComparison.OrdinalIgnoreCase))
            .Select(candidate => catalog.TryGetValue(candidate, out GbaCoverCatalogEntry? candidateEntry)
                ? new KeyValuePair<string, GbaCoverCatalogEntry>(candidate, candidateEntry)
                : default)
            .Where(pair => pair.Value is not null)
            .ToList();
        if (matches.Count != 1)
        {
            return false;
        }

        matchedGameCode = matches[0].Key;
        entry = matches[0].Value;
        return true;
    }
}
