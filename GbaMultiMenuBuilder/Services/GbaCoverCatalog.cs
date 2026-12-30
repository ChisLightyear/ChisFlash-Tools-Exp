using System.Text;

namespace GbaMultiMenuBuilder.Services;

public sealed record GbaCoverCatalogEntry(string GameCode, string Title, string CoverPath);

public sealed record GbaCoverCsvSchemaIssue(
    string SourceCsvPath,
    IReadOnlyList<string> MissingColumns,
    bool HasValidGameCodeColumn,
    int DataRowCount);

public static class GbaCoverCatalog
{
    private const string StandardHeader = "game_code,canonical_title,cover_file,primary_for_code";
    private static readonly string[] CoverExtensions = [".png", ".jpg", ".jpeg", ".bmp"];
    private static readonly string[] CoverSubDirectories = ["", "images", "online"];

    public static string GetLocalCatalogDirectory()
    {
#if CHIS_PORTABLE
        if (ChisFlashWaterClient.Services.AppAssetPaths.IsMacAppBundle)
            return Directory.CreateDirectory(ChisFlashWaterClient.Services.AppAssetPaths.GetMutableSubdirectory("covers")).FullName;
#endif
#if CLIENT_SINGLE_EXE || BUILDER_SINGLE_EXE
        string baseDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
#else
        string baseDirectory = AppContext.BaseDirectory;
#endif
        return Directory.CreateDirectory(Path.Combine(baseDirectory, "covers")).FullName;
    }

    public static string? FindCatalogDirectory(string? preferredDirectory = null)
    {
        string directory;
        try
        {
            directory = string.IsNullOrWhiteSpace(preferredDirectory)
                ? GetLocalCatalogDirectory()
                : Path.GetFullPath(preferredDirectory.Trim());
        }
        catch
        {
            return null;
        }

        if (!Directory.Exists(directory))
        {
            return null;
        }

        if (File.Exists(Path.Combine(directory, "cover_index.csv")) ||
            File.Exists(Path.Combine(directory, "cover_overrides.csv")) ||
            HasAnyCoverImage(directory))
        {
            return directory;
        }

        return null;
    }

    public static Dictionary<string, GbaCoverCatalogEntry> LoadPrimaryByGameCode(string directory)
    {
        var result = new Dictionary<string, GbaCoverCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        LoadCsv(Path.Combine(directory, "cover_index.csv"), directory, result, primaryOnly: true);
        LoadCsv(Path.Combine(directory, "cover_overrides.csv"), directory, result, primaryOnly: false);
        LoadLooseCoversByCode(directory, result);
        return result;
    }

    public static GbaCoverCsvSchemaIssue? InspectCatalogCsv(string directory)
    {
        string csvPath = Path.Combine(directory, "cover_index.csv");
        if (!File.Exists(csvPath))
        {
            return null;
        }

        List<string[]> records;
        try
        {
            records = ReadCsvRecords(csvPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (records.Count == 0)
        {
            return new GbaCoverCsvSchemaIssue(csvPath, ["game_code", "canonical_title", "cover_file", "primary_for_code"], false, 0);
        }

        var columns = BuildColumnIndex(records[0]);
        bool hasCode = columns.ContainsKey("game_code");
        bool hasFile = columns.ContainsKey("cover_file");
        bool hasPrimary = columns.ContainsKey("primary_for_code");
        bool hasTitle = columns.ContainsKey("canonical_title");

        if (hasCode && hasFile && hasPrimary)
        {
            return null;
        }

        var missing = new List<string>();
        if (!hasCode) missing.Add("game_code");
        if (!hasTitle) missing.Add("canonical_title");
        if (!hasFile) missing.Add("cover_file");
        if (!hasPrimary) missing.Add("primary_for_code");
        return new GbaCoverCsvSchemaIssue(csvPath, missing, hasCode, Math.Max(0, records.Count - 1));
    }

    public static string BuildNormalizedCsvContent(string directory, GbaCoverCsvSchemaIssue issue)
    {
        var sb = new StringBuilder();
        sb.AppendLine(StandardHeader);
        if (!issue.HasValidGameCodeColumn || !File.Exists(issue.SourceCsvPath))
        {
            return sb.ToString();
        }

        List<string[]> records;
        try
        {
            records = ReadCsvRecords(issue.SourceCsvPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return sb.ToString();
        }

        if (records.Count < 2)
        {
            return sb.ToString();
        }

        var columns = BuildColumnIndex(records[0]);
        if (!columns.TryGetValue("game_code", out int codeCol))
        {
            return sb.ToString();
        }

        int titleCol = ResolveTitleColumn(columns);
        bool hasFileCol = columns.TryGetValue("cover_file", out int fileCol);
        bool hasPrimaryCol = columns.TryGetValue("primary_for_code", out int primaryCol);
        var seenPrimary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int row = 1; row < records.Count; row++)
        {
            var fields = records[row];
            if (codeCol >= fields.Length)
            {
                continue;
            }

            string code = fields[codeCol].Trim().ToUpperInvariant();
            if (!IsValidGameCode(code, allowZero: false))
            {
                continue;
            }

            string title = titleCol >= 0 && titleCol < fields.Length ? fields[titleCol].Trim() : string.Empty;
            string coverFile = hasFileCol && fileCol < fields.Length ? fields[fileCol].Trim() : string.Empty;
            if (coverFile.Length == 0)
            {
                coverFile = TryFindCoverFileByCode(directory, code, out _, out string rel)
                    ? rel
                    : $"{code}.png";
            }

            bool isPrimary;
            if (hasPrimaryCol && primaryCol < fields.Length &&
                bool.TryParse(fields[primaryCol].Trim(), out bool parsedPrimary))
            {
                isPrimary = parsedPrimary;
            }
            else
            {
                isPrimary = seenPrimary.Add(code);
            }

            sb.Append(EscapeCsvField(code))
              .Append(',')
              .Append(EscapeCsvField(title))
              .Append(',')
              .Append(EscapeCsvField(coverFile))
              .Append(',')
              .AppendLine(isPrimary ? "true" : "false");
        }

        return sb.ToString();
    }

    public static string CreateNormalizedCsvFile(string directory, GbaCoverCsvSchemaIssue issue)
    {
        Directory.CreateDirectory(directory);
        string targetPath = Path.Combine(directory, "cover_index.standard.csv");
        for (int n = 2; File.Exists(targetPath); n++)
        {
            targetPath = Path.Combine(directory, $"cover_index.standard-{n}.csv");
        }

        string content = BuildNormalizedCsvContent(directory, issue);
        File.WriteAllText(targetPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return targetPath;
    }

    private static void LoadCsv(
        string csvPath,
        string directory,
        IDictionary<string, GbaCoverCatalogEntry> result,
        bool primaryOnly)
    {
        if (!File.Exists(csvPath))
        {
            return;
        }

        List<string[]> records;
        try
        {
            records = ReadCsvRecords(csvPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        if (records.Count == 0)
        {
            return;
        }

        var headers = records[0];
        var columns = BuildColumnIndex(headers);
        if (!columns.TryGetValue("game_code", out var codeColumn))
        {
            return;
        }

        bool hasFileColumn = columns.TryGetValue("cover_file", out var fileColumn);
        bool hasPrimaryColumn = columns.TryGetValue("primary_for_code", out var primaryColumn);
        int titleColumn = ResolveTitleColumn(columns);

        for (int row = 1; row < records.Count; row++)
        {
            var fields = records[row];
            if (fields.Length < headers.Length)
            {
                continue;
            }

            var code = fields[codeColumn].Trim().ToUpperInvariant();
            if (code.Length != 4 || result.ContainsKey(code))
            {
                continue;
            }

            if (primaryOnly && hasPrimaryColumn &&
                (!bool.TryParse(fields[primaryColumn].Trim(), out var isPrimary) || !isPrimary))
            {
                continue;
            }

            string coverPath;
            if (hasFileColumn)
            {
                if (!TryResolveCatalogCoverPath(directory, fields[fileColumn], out coverPath))
                {
                    continue;
                }
            }
            else if (!TryFindCoverFileByCode(directory, code, out coverPath, out _))
            {
                continue;
            }

            var title = titleColumn >= 0 && titleColumn < fields.Length ? fields[titleColumn] : string.Empty;
            result[code] = new GbaCoverCatalogEntry(code, title, coverPath);
        }
    }

    private static void LoadLooseCoversByCode(string directory, IDictionary<string, GbaCoverCatalogEntry> result)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string sub in CoverSubDirectories)
        {
            string scanDir = sub.Length == 0 ? directory : Path.Combine(directory, sub);
            if (!Directory.Exists(scanDir))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(scanDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string file in files)
            {
                string ext = Path.GetExtension(file);
                if (!CoverExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                string code = Path.GetFileNameWithoutExtension(file).Trim().ToUpperInvariant();
                if (!IsValidGameCode(code, allowZero: false) || result.ContainsKey(code))
                {
                    continue;
                }

                string relative = sub.Length == 0 ? Path.GetFileName(file) : Path.Combine(sub, Path.GetFileName(file));
                if (TryResolveCatalogCoverPath(directory, relative, out string verifiedPath))
                {
                    result[code] = new GbaCoverCatalogEntry(code, string.Empty, verifiedPath);
                }
            }
        }
    }

    private static bool TryFindCoverFileByCode(
        string directory,
        string code,
        out string fullPath,
        out string relativePath)
    {
        fullPath = string.Empty;
        relativePath = string.Empty;
        if (!IsValidGameCode(code, allowZero: false))
        {
            return false;
        }

        foreach (string sub in CoverSubDirectories)
        {
            foreach (string ext in CoverExtensions)
            {
                string candidateRel = sub.Length == 0 ? $"{code}{ext}" : $"{sub}/{code}{ext}";
                if (TryResolveCatalogCoverPath(directory, candidateRel, out string resolved))
                {
                    fullPath = resolved;
                    relativePath = candidateRel;
                    return true;
                }
            }
        }

        // 大小写敏感文件系统（Linux / Android）兜底按文件名忽略大小写匹配。
        foreach (string sub in CoverSubDirectories)
        {
            string searchDir = sub.Length == 0 ? directory : Path.Combine(directory, sub);
            if (!Directory.Exists(searchDir))
                continue;
            try
            {
                foreach (string ext in CoverExtensions)
                {
                    string expectedName = $"{code}{ext}";
                    string? actualPath = Directory.EnumerateFiles(searchDir)
                        .FirstOrDefault(p => string.Equals(Path.GetFileName(p), expectedName, StringComparison.OrdinalIgnoreCase));
                    if (actualPath is not null)
                    {
                        string actualName = Path.GetFileName(actualPath);
                        string candidateRel = sub.Length == 0 ? actualName : $"{sub}/{actualName}";
                        if (TryResolveCatalogCoverPath(directory, candidateRel, out string resolved))
                        {
                            fullPath = resolved;
                            relativePath = candidateRel;
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return false;
    }

    private static bool HasAnyCoverImage(string directory)
    {
        foreach (string sub in CoverSubDirectories)
        {
            string scanDir = sub.Length == 0 ? directory : Path.Combine(directory, sub);
            if (!Directory.Exists(scanDir))
            {
                continue;
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(scanDir))
                {
                    string ext = Path.GetExtension(file);
                    if (!CoverExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string code = Path.GetFileNameWithoutExtension(file).Trim().ToUpperInvariant();
                    if (IsValidGameCode(code, allowZero: false) && new FileInfo(file).Length > 0)
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 忽略不可读子目录，继续探测其他位置。
            }
        }

        return false;
    }

    private static Dictionary<string, int> BuildColumnIndex(string[] headers)
    {
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Length; i++)
        {
            string key = headers[i].Trim().TrimStart('\uFEFF');
            if (key.Length > 0)
            {
                columns.TryAdd(key, i);
            }
        }
        return columns;
    }

    private static int ResolveTitleColumn(IReadOnlyDictionary<string, int> columns)
    {
        if (columns.TryGetValue("canonical_title", out int canonical)) return canonical;
        if (columns.TryGetValue("game_name", out int gameName)) return gameName;
        if (columns.TryGetValue("title", out int title)) return title;
        return -1;
    }

    private static bool IsValidGameCode(string code, bool allowZero)
    {
        if (code.Length != 4) return false;
        if (!allowZero && code == "0000") return false;
        foreach (char ch in code)
        {
            bool isDigit = ch is >= '0' and <= '9';
            bool isUpper = ch is >= 'A' and <= 'Z';
            if (!isDigit && !isUpper) return false;
        }
        return true;
    }

    private static string EscapeCsvField(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return value;
        }
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static bool TryResolveCatalogCoverPath(string directory, string rawRelativePath, out string coverPath)
    {
        coverPath = string.Empty;
        var normalized = rawRelativePath.Trim()
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        if (normalized.Length == 0 || Path.IsPathRooted(normalized))
        {
            return false;
        }

        try
        {
            var root = Path.GetFullPath(directory);
            var fullPath = Path.GetFullPath(Path.Combine(root, normalized));
            var rel = Path.GetRelativePath(root, fullPath);
            if (Path.IsPathRooted(rel) ||
                rel == ".." ||
                rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                rel.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                return false;
            }

            var fileInfo = new FileInfo(fullPath);
            if (!fileInfo.Exists || fileInfo.Length <= 0)
            {
                return false;
            }

            coverPath = fullPath;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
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
        out GbaCoverCatalogEntry? entry)
    {
        entry = null;
        var normalizedCode = (gameCode ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedCode.Length != 4)
        {
            return false;
        }
        if (catalog.TryGetValue(normalizedCode, out entry))
        {
            return true;
        }

        var variants = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalizedCode };
        for (var index = 0; index < normalizedCode.Length; index++)
        {
            var replacement = normalizedCode[index] switch { '0' => 'O', 'O' => '0', _ => '\0' };
            if (replacement == '\0') continue;
            foreach (var candidate in variants.ToArray())
            {
                var characters = candidate.ToCharArray();
                characters[index] = replacement;
                variants.Add(new string(characters));
            }
        }

        var matches = variants
            .Where(candidate => !candidate.Equals(normalizedCode, StringComparison.OrdinalIgnoreCase))
            .Select(candidate => catalog.TryGetValue(candidate, out var value) ? value : null)
            .Where(value => value is not null)
            .Distinct()
            .ToList();
        if (matches.Count != 1) return false;
        entry = matches[0];
        return true;
    }
}
