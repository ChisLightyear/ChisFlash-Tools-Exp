using System.Text;
using System.Text.RegularExpressions;
using ChisFlashWaterClient;
using ChisFlash.Rendering;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Md;
using GbaMultiMenuBuilder.Services;
using GbaMultiMenuBuilder.Snes;

internal static class LocalizationChecks
{
    private static readonly Regex CjkRegex = new(@"[\u4e00-\u9fff]", RegexOptions.Compiled);
    private static readonly Regex PlaceholderRegex = new(@"\{\d+(?::[^}]+)?\}", RegexOptions.Compiled);

    internal static void Run(Action<bool, string> check, string tempDir)
    {
        CheckIniIntegrity(check);
        CheckEnglishRuntimeMessages(check, tempDir);
    }

    private static void CheckIniIntegrity(Action<bool, string> check)
    {
        string langDir = Path.Combine(AppContext.BaseDirectory, "Languages");
        string zhPath = Path.Combine(langDir, "zh_CN.ini");
        string enPath = Path.Combine(langDir, "en_US.ini");
        check(File.Exists(zhPath) && File.Exists(enPath), "缺少 zh_CN.ini 或 en_US.ini。");

        var (zhMap, zhDups) = ParseIni(zhPath);
        var (enMap, enDups) = ParseIni(enPath);
        check(zhDups.Count == 0, $"zh_CN.ini 存在重复键：{string.Join(", ", zhDups)}");
        check(enDups.Count == 0, $"en_US.ini 存在重复键：{string.Join(", ", enDups)}");

        var onlyZh = zhMap.Keys.Except(enMap.Keys, StringComparer.OrdinalIgnoreCase).Order().ToArray();
        var onlyEn = enMap.Keys.Except(zhMap.Keys, StringComparer.OrdinalIgnoreCase).Order().ToArray();
        check(onlyZh.Length == 0, $"en_US.ini 缺少键：{string.Join(", ", onlyZh.Take(10))}");
        check(onlyEn.Length == 0, $"zh_CN.ini 缺少键：{string.Join(", ", onlyEn.Take(10))}");

        var enCjk = enMap.Where(kv => CjkRegex.IsMatch(kv.Value)).Select(kv => kv.Key).ToArray();
        check(enCjk.Length == 0, $"en_US.ini 存在中文残留：{string.Join(", ", enCjk.Take(10))}");

        var phMismatches = new List<string>();
        foreach (var (key, zhVal) in zhMap)
        {
            if (!enMap.TryGetValue(key, out string? enVal)) continue;
            string zPh = string.Join(",", PlaceholderRegex.Matches(zhVal).Select(m => m.Value).Distinct().Order());
            string ePh = string.Join(",", PlaceholderRegex.Matches(enVal).Select(m => m.Value).Distinct().Order());
            if (!string.Equals(zPh, ePh, StringComparison.Ordinal))
                phMismatches.Add($"{key} (zh=[{zPh}], en=[{ePh}])");
        }
        check(phMismatches.Count == 0, $"双语 INI 占位符不一致：{string.Join(" | ", phMismatches.Take(10))}");

        string[] requiredKeys =
        [
            "client.superchis_plan_game_item",
            "ui.click_to_add_game",
            "status.row_addable",
            "status.vfhram_writing_mapped_games",
            "dialog.queue_add_rom_filter_gbc",
            "error.image_decode_failed",
            "error.font_open_failed",
            "error.vfhram_nor_write_failed",
            "error.vfhram_window_reg_write_failed",
            "error.vfhram_game_size_or_count_invalid",
            "error.vfhram_directory_invalid",
            "error.vfhram_no_free_units",
            "error.vfhram_game_id_exhausted",
            "error.vfhram_directory_parse_failed",
            "error.vfhram_sector_layout_plan_failed",
            "error.vfhram_erase_alignment_failed",
            "log.vfhram_directory_loaded",
            "log.vfhram_directory_parse_failed",
            "log.beggar_max_read_sector_failed_switch_bank",
            "log.beggar_max_read_sector_failed_detail",
        ];
        foreach (string key in requiredKeys)
            check(zhMap.ContainsKey(key) && enMap.ContainsKey(key), $"双语 INI 缺少必需键：{key}");
    }

    private static void CheckEnglishRuntimeMessages(Action<bool, string> check, string tempDir)
    {
        var previous = LocalizedText.CurrentLanguage;
        try
        {
            LocalizedText.Initialize(ChisFlashWaterClient.Services.LanguageService.Load("en_US"));

            var dummyFile = new FileInfo(Path.Combine(tempDir, "dummy.bin"));
            foreach (var kind in Enum.GetValues<MdCartridgeKind>())
            {
                var cand = new MdRomCandidate(dummyFile.FullName, null, "test.md", "test", 0, 0,
                    MdRomEncoding.BigEndian, new MdCartridgeAssessment(kind, "", ""), 0, DateTime.UtcNow);
                string status = MdRomImportService.ImportStatus(cand);
                check(!CjkRegex.IsMatch(status), $"英文模式下 MdRomImportService.ImportStatus({kind}) 含中文：{status}");
            }

            string snesNotice = SnesMbcxCodec.CoreNotice;
            check(!CjkRegex.IsMatch(snesNotice), $"英文模式下 SnesMbcxCodec.CoreNotice 含中文：{snesNotice}");

            var badSnes = SnesRomHeaderService.Parse([1, 2, 3, 4]);
            check(!string.IsNullOrEmpty(badSnes.Error) && !CjkRegex.IsMatch(badSnes.Error),
                $"英文模式下 SnesRomHeaderService.Parse 错误含中文：{badSnes.Error}");

            ExpectEnglishException<InvalidDataException>(() => WaterLinkLayout.BuildMappingSector([], 1024),
                "WaterLinkLayout.BuildMappingSector", check);

            var vfhram = VfhramDirectory.Decode(EmptyVfhramCopy(), EmptyVfhramCopy())!;
            ExpectEnglishException<InvalidOperationException>(() => vfhram.Add(vfhram, "bad.gb", new byte[16]),
                "VfhramDirectory.Add", check);

            string badImg = Path.Combine(tempDir, "bad-image.png");
            File.WriteAllBytes(badImg, [0x01, 0x02, 0x03, 0x04]);
            ExpectEnglishException<InvalidDataException>(() => { using var _ = new MenuBitmap(badImg); },
                "MenuBitmap", check);

            ExpectEnglishException<ArgumentOutOfRangeException>(() => RtcSaveFooterCodec.EncodeBcd(100),
                "RtcSaveFooterCodec.EncodeBcd", check);
        }
        finally
        {
            LocalizedText.Initialize(previous);
        }
    }

    private static byte[] EmptyVfhramCopy()
    {
        var empty = new byte[VfhramDirectory.ImageLength];
        Array.Fill(empty, (byte)0xFF);
        return empty;
    }

    private static void ExpectEnglishException<TException>(Action action, string label, Action<bool, string> check)
        where TException : Exception
    {
        try
        {
            action();
            check(false, $"{label} 未按预期抛出 {typeof(TException).Name}。");
        }
        catch (TException ex)
        {
            check(!CjkRegex.IsMatch(ex.Message), $"英文模式下 {label} 异常含中文：{ex.Message}");
        }
    }

    private static (Dictionary<string, string> Map, List<string> Dups) ParseIni(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dups = new List<string>();
        string section = string.Empty;
        foreach (string raw in File.ReadLines(path, Encoding.UTF8))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }
            int idx = line.IndexOf('=');
            if (idx <= 0) continue;
            string fullKey = $"{section}.{line[..idx].Trim()}";
            string val = line[(idx + 1)..];
            if (!map.TryAdd(fullKey, val)) dups.Add(fullKey);
        }
        return (map, dups);
    }
}
