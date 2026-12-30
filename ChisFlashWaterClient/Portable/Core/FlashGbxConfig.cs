using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal enum FlashGbxPlatform
{
    Agb,
    Dmg,
}

internal enum FlashGbxConfigSource
{
    OfficialCache,
    UserCustom,
}

internal enum FlashGbxCompatLevel
{
    Full,
    OfflineReady,
    ReadOnlyOrBlocked,
    UnsupportedProgrammer,
}

internal sealed record FlashGbxCompatReport(
    FlashGbxCompatLevel Level,
    string BadgeText,
    string? BlockReason = null,
    string? Notice = null)
{
    internal bool CanWrite => Level is FlashGbxCompatLevel.Full or FlashGbxCompatLevel.OfflineReady;
}

internal enum FlashGbxSaveOverride
{
    Auto,
    None,
    GbaSram32K,
    GbaFlash512K,
    GbaFlash1M,
    GbaEeprom4K,
    GbaEeprom64K,
    GbaDacs8M,
    GbaBatteryless,
    GbcSram8K,
    GbcSram32K,
    GbcSram128K,
    GbcMbc2,
    GbcMbc7Eeprom,
    GbcMbc6Flash,
    GbcTama5,
}

internal readonly record struct FlashGbxCommandStep(
    uint? Address,
    string? AddressSymbol,
    ushort? Value,
    string? ValueSymbol,
    string? WritePinOverride = null);

internal readonly record struct FlashGbxWaitStep(
    uint? Address,
    string? AddressSymbol,
    ushort? ExpectedValue,
    string? ExpectedSymbol,
    ushort Mask);

internal sealed record FlashGbxFlashIdCheck(int? Offset, byte[] ExpectedBytes);

internal sealed record FlashGbxFlashIdSet(IReadOnlyList<FlashGbxFlashIdCheck> Checks);

internal readonly record struct FlashGbxSectorRegion(int SectorSizeBytes, int SectorCount);

internal sealed record FlashGbxCfiInfo(
    int DeviceSizeBytes,
    int? BufferSizeBytes,
    IReadOnlyList<FlashGbxSectorRegion> EraseRegions,
    byte BootSectorRaw,
    bool SupportsSingleWrite,
    bool SupportsBufferWrite,
    bool SupportsSectorErase,
    bool SupportsChipErase,
    double VddMin,
    double VddMax);

internal sealed record FlashGbxConfig(
    string FileName,
    FlashGbxConfigSource Source,
    FlashGbxPlatform Platform,
    IReadOnlyList<string> Names,
    IReadOnlyList<FlashGbxFlashIdSet> FlashIdSets,
    IReadOnlyList<int> FlashIdOffsets,
    uint ReadIdentifierAt,
    double VoltageVolts,
    int FlashSizeBytes,
    int? FixedSectorSizeBytes,
    IReadOnlyList<FlashGbxSectorRegion> SectorRegions,
    bool SectorSizeFromCfi,
    int? BufferSizeBytes,
    string WritePin,
    int? MbcType,
    int FirstBank,
    uint StartAddr,
    string CommandSet,
    int ChipEraseTimeoutSeconds,
    int? ResetEveryBytes,
    bool FlashCommandsOnBank1,
    bool WaitReadStatusRegister,
    ushort? StatusRegisterMask,
    ushort? StatusRegisterValue,
    bool PulseResetAfterWrite,
    bool HasRtc,
    bool HasDoubleDie,
    bool PowerCycle,
    int? FlashBankSelectType,
    IReadOnlyDictionary<string, IReadOnlyList<FlashGbxCommandStep>> Commands,
    IReadOnlyDictionary<string, IReadOnlyList<FlashGbxWaitStep>> WaitFor,
    string RawText)
{
    internal string PrimaryName => Names.Count > 0 ? Names[0] : Path.GetFileNameWithoutExtension(FileName);

    internal string ShortDisplayName
    {
        get
        {
            string baseName = PrimaryName;
            if (baseName.Length <= 22) return baseName;
            return baseName[..20].TrimEnd() + "…";
        }
    }

    internal bool IsDmg => Platform == FlashGbxPlatform.Dmg;

    internal bool HasWriteCommand =>
        Commands.TryGetValue("buffer_write", out var bw) && bw.Count > 0 ||
        Commands.TryGetValue("single_write", out var sw) && sw.Count > 0;

    internal bool SupportsStandardWriteCommands =>
        HasWriteCommand &&
        (string.IsNullOrEmpty(CommandSet) ||
         CommandSet.Equals("AMD", StringComparison.OrdinalIgnoreCase) ||
         CommandSet.Equals("INTEL", StringComparison.OrdinalIgnoreCase) ||
         CommandSet.Equals("SHARP", StringComparison.OrdinalIgnoreCase));

    internal bool SupportsBufferWrite =>
        Commands.TryGetValue("buffer_write", out var bw) && bw.Count > 0;

    internal bool SupportsSingleWrite =>
        Commands.TryGetValue("single_write", out var sw) && sw.Count > 0;

    internal bool SupportsSectorErase =>
        Commands.TryGetValue("sector_erase", out var se) && se.Count > 0;

    internal bool SupportsChipErase =>
        Commands.TryGetValue("chip_erase", out var ce) && ce.Count > 0;

    internal bool IsF2A =>
        Commands.TryGetValue("buffer_write", out var bw) &&
        bw.Any(step => string.Equals(step.AddressSymbol, "SA+2", StringComparison.OrdinalIgnoreCase));

    internal string NormalizedWritePin =>
        string.IsNullOrWhiteSpace(WritePin)
            ? (IsDmg ? "WR" : "WR")
            : WritePin.Trim().ToUpperInvariant();

    internal bool UsesAudioWritePin =>
        NormalizedWritePin is "AUDIO" or "VIN";

    internal bool UsesWrResetWritePin =>
        NormalizedWritePin is "WR+RESET";

    internal string PrimaryFlashIdHex
    {
        get
        {
            if (FlashIdSets.Count == 0 || FlashIdSets[0].Checks.Count == 0)
                return "—";
            return FormatBytesHex(FlashIdSets[0].Checks[0].ExpectedBytes);
        }
    }

    internal string SectorSummaryText
    {
        get
        {
            if (FixedSectorSizeBytes is > 0 and var sz)
                return $"{sz / 1024d:0.##} KiB";
            if (SectorRegions.Count > 0)
            {
                int min = SectorRegions.Min(r => r.SectorSizeBytes);
                int max = SectorRegions.Max(r => r.SectorSizeBytes);
                if (min == max) return $"{min / 1024d:0.##} KiB";
                return $"{min / 1024d:0.##}~{max / 1024d:0.##} KiB";
            }
            return SectorSizeFromCfi ? "CFI" : "—";
        }
    }

    internal string MapperLabel => IsDmg
        ? MbcType switch
        {
            null => "GB / MBC?",
            0x00 => "ROM ONLY (0x00)",
            0x01 or 0x02 or 0x03 => $"MBC1 (0x{MbcType:X2})",
            0x05 or 0x06 => $"MBC2 (0x{MbcType:X2})",
            0x0F or 0x10 or 0x11 or 0x12 or 0x13 => $"MBC3 (0x{MbcType:X2})",
            0x19 or 0x1A or 0x1B or 0x1C or 0x1D or 0x1E => $"MBC5 (0x{MbcType:X2})",
            0x20 => "MBC6 (0x20)",
            0x22 => "MBC7 (0x22)",
            0x105 => "GB-Memory (0x105)",
            _ => $"MBC 0x{MbcType:X2}",
        }
        : "GBA NOR";

    internal IReadOnlyList<FlashGbxCommandStep> GetCommands(string key) =>
        Commands.TryGetValue(key, out var list) ? list : [];

    internal IReadOnlyList<FlashGbxWaitStep> GetWaitFor(string key) =>
        WaitFor.TryGetValue(key, out var list) ? list : [];

    internal static string FormatBytesHex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return "—";
        var sb = new StringBuilder(bytes.Length * 3);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    internal static IReadOnlyList<FlashGbxSaveOverride> GetSaveChoices(FlashGbxPlatform platform) =>
        platform == FlashGbxPlatform.Dmg
            ? [
                FlashGbxSaveOverride.Auto,
                FlashGbxSaveOverride.None,
                FlashGbxSaveOverride.GbcSram8K,
                FlashGbxSaveOverride.GbcSram32K,
                FlashGbxSaveOverride.GbcSram128K,
                FlashGbxSaveOverride.GbcMbc2,
                FlashGbxSaveOverride.GbcMbc7Eeprom,
                FlashGbxSaveOverride.GbcMbc6Flash,
                FlashGbxSaveOverride.GbcTama5,
            ]
            : [
                FlashGbxSaveOverride.Auto,
                FlashGbxSaveOverride.None,
                FlashGbxSaveOverride.GbaSram32K,
                FlashGbxSaveOverride.GbaFlash512K,
                FlashGbxSaveOverride.GbaFlash1M,
                FlashGbxSaveOverride.GbaEeprom4K,
                FlashGbxSaveOverride.GbaEeprom64K,
                FlashGbxSaveOverride.GbaDacs8M,
                FlashGbxSaveOverride.GbaBatteryless,
            ];

    internal static string FormatSaveOverrideLabel(FlashGbxSaveOverride mode) => mode switch
    {
        FlashGbxSaveOverride.Auto => LocalizedText.T("client", "fgbx_save_auto", "Auto-detect"),
        FlashGbxSaveOverride.None => LocalizedText.T("client", "id_none", "None"),
        FlashGbxSaveOverride.GbaSram32K => "SRAM / FRAM · 32 KiB",
        FlashGbxSaveOverride.GbaFlash512K => "FLASH · 64 KiB (512K)",
        FlashGbxSaveOverride.GbaFlash1M => "FLASH · 128 KiB (1M)",
        FlashGbxSaveOverride.GbaEeprom4K => "EEPROM · 512 B (4K)",
        FlashGbxSaveOverride.GbaEeprom64K => "EEPROM · 8 KiB (64K)",
        FlashGbxSaveOverride.GbaDacs8M => "DACS · 8 MiB",
        FlashGbxSaveOverride.GbaBatteryless => LocalizedText.T("client", "fgbx_save_batteryless", "Batteryless ROM tail"),
        FlashGbxSaveOverride.GbcSram8K => "SRAM · 8 KiB (1 Bank)",
        FlashGbxSaveOverride.GbcSram32K => "SRAM · 32 KiB (4 Banks)",
        FlashGbxSaveOverride.GbcSram128K => "SRAM · 128 KiB (16 Banks)",
        FlashGbxSaveOverride.GbcMbc2 => "MBC2 · 512 B",
        FlashGbxSaveOverride.GbcMbc7Eeprom => "MBC7 EEPROM",
        FlashGbxSaveOverride.GbcMbc6Flash => "MBC6 FLASH",
        FlashGbxSaveOverride.GbcTama5 => "TAMA5 EEPROM",
        _ => mode.ToString(),
    };
}

internal static class FlashGbxConfigParser
{
    private static readonly Regex HexNumberRegex = new(@"\b0[xX][0-9A-Fa-f]+\b", RegexOptions.Compiled);

    internal static string PreprocessRelaxedJson(string raw)
    {
        if (raw.Length > 0 && raw[0] == '\uFEFF')
            raw = raw[1..];

        // 1. 跳过字符串字面量，移除 // 与 # 注释，并把裸十六进制字面量转为十进制。
        var sb = new StringBuilder(raw.Length + 64);
        bool inString = false;
        bool escaped = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (inString)
            {
                sb.Append(c);
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                sb.Append(c);
                continue;
            }

            if (c == '/' && i + 1 < raw.Length && raw[i + 1] == '/')
            {
                while (i < raw.Length && raw[i] != '\n') i++;
                sb.Append('\n');
                continue;
            }

            if (c == '#')
            {
                while (i < raw.Length && raw[i] != '\n') i++;
                sb.Append('\n');
                continue;
            }

            if (c == '0' && i + 2 < raw.Length && (raw[i + 1] == 'x' || raw[i + 1] == 'X') &&
                IsHexDigit(raw[i + 2]))
            {
                int start = i + 2;
                int end = start;
                while (end < raw.Length && IsHexDigit(raw[end])) end++;
                string hex = raw[start..end];
                if (ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong num))
                {
                    sb.Append(num.ToString(CultureInfo.InvariantCulture));
                    i = end - 1;
                    continue;
                }
            }

            sb.Append(c);
        }

        // 2. 移除对象/数组结尾处多余的尾随逗号（同样跳过字符串内部）。
        string noComments = sb.ToString();
        var cleaned = new StringBuilder(noComments.Length);
        inString = false;
        escaped = false;
        for (int i = 0; i < noComments.Length; i++)
        {
            char c = noComments[i];
            if (inString)
            {
                cleaned.Append(c);
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"')
            {
                inString = true;
                cleaned.Append(c);
                continue;
            }
            if (c == ',')
            {
                int look = i + 1;
                while (look < noComments.Length && char.IsWhiteSpace(noComments[look])) look++;
                if (look < noComments.Length && (noComments[look] == '}' || noComments[look] == ']'))
                    continue;
            }
            cleaned.Append(c);
        }

        return cleaned.ToString();
    }

    private static bool IsHexDigit(char c) =>
        c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    internal static bool TryParse(
        string fileName,
        string rawText,
        FlashGbxConfigSource source,
        out FlashGbxConfig? config,
        out string error)
    {
        try
        {
            config = Parse(fileName, rawText, source);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            config = null;
            error = ex.Message;
            return false;
        }
    }

    internal static FlashGbxConfig Parse(string fileName, string rawText, FlashGbxConfigSource source)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            throw new InvalidDataException(LocalizedText.T("client", "fgbx_err_empty", "FlashGBX config file is empty."));

        string json = PreprocessRelaxedJson(rawText);
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(LocalizedText.T("client", "fgbx_err_not_object", "FlashGBX config root must be a JSON object."));

        string typeStr = GetString(root, "type") ?? "";
        FlashGbxPlatform platform = typeStr.ToUpperInvariant() switch
        {
            "AGB" => FlashGbxPlatform.Agb,
            "DMG" => FlashGbxPlatform.Dmg,
            _ => throw new InvalidDataException(LocalizedText.Tf("client", "fgbx_err_bad_type",
                "Unsupported FlashGBX config type '{0}' (expected AGB or DMG).", typeStr)),
        };

        var names = new List<string>();
        if (root.TryGetProperty("names", out var namesEl) && namesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in namesEl.EnumerateArray())
            {
                if (n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } s)
                    names.Add(s);
            }
        }
        if (names.Count == 0)
            names.Add(Path.GetFileNameWithoutExtension(fileName));

        var flashIdSets = ParseFlashIdSets(root);
        var flashIdOffsets = new List<int>();
        if (root.TryGetProperty("flash_id_offsets", out var offEl) && offEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in offEl.EnumerateArray())
            {
                if (TryGetInt(item, out int off) && off >= 0)
                    flashIdOffsets.Add(off);
            }
        }

        uint readIdAt = GetUInt(root, "read_identifier_at") ?? 0;
        double voltage = GetDouble(root, "voltage") ?? (platform == FlashGbxPlatform.Dmg ? 5.0 : 3.3);
        int flashSize = (int)(GetUInt(root, "flash_size") ?? 0);

        int? fixedSectorSize = null;
        var sectorRegions = new List<FlashGbxSectorRegion>();
        if (root.TryGetProperty("sector_size", out var secEl))
        {
            if (TryGetInt(secEl, out int secInt) && secInt > 0)
            {
                fixedSectorSize = secInt;
            }
            else if (secEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var reg in secEl.EnumerateArray())
                {
                    if (reg.ValueKind == JsonValueKind.Array && reg.GetArrayLength() >= 2 &&
                        TryGetInt(reg[0], out int regSize) && regSize > 0 &&
                        TryGetInt(reg[1], out int regCount) && regCount > 0)
                    {
                        sectorRegions.Add(new FlashGbxSectorRegion(regSize, regCount));
                    }
                }
            }
        }

        bool sectorFromCfi = GetBool(root, "sector_size_from_cfi");
        int? bufferSize = GetInt(root, "buffer_size");
        string writePin = GetString(root, "write_pin") ?? (platform == FlashGbxPlatform.Dmg ? "WR" : "WR");
        int? mbcType = GetInt(root, "mbc");
        int firstBank = GetInt(root, "first_bank") ?? 0;
        uint startAddr = GetUInt(root, "start_addr") ?? (platform == FlashGbxPlatform.Dmg ? 0x4000u : 0u);
        string commandSet = (GetString(root, "command_set") ?? "").ToUpperInvariant();
        int chipEraseTimeout = GetInt(root, "chip_erase_timeout") ?? 300;
        int? resetEvery = GetInt(root, "reset_every");
        bool cmdOnBank1 = GetBool(root, "flash_commands_on_bank_1");
        bool waitReadSr = GetBool(root, "wait_read_status_register");
        ushort? srMask = GetUInt(root, "status_register_mask") is { } sm ? (ushort)(sm & 0xFFFF) : null;
        ushort? srVal = GetUInt(root, "status_register_value") is { } sv ? (ushort)(sv & 0xFFFF) : null;
        bool pulseReset = GetBool(root, "pulse_reset_after_write");
        bool hasRtc = GetBool(root, "rtc");
        bool doubleDie = GetBool(root, "double_die");
        bool powerCycle = GetBool(root, "power_cycle");
        int? bankSelectType = GetInt(root, "flash_bank_select_type");

        var commands = new Dictionary<string, IReadOnlyList<FlashGbxCommandStep>>(StringComparer.OrdinalIgnoreCase);
        var waitFor = new Dictionary<string, IReadOnlyList<FlashGbxWaitStep>>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("commands", out var cmdsEl) && cmdsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in cmdsEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                if (prop.Name.EndsWith("_wait_for", StringComparison.OrdinalIgnoreCase))
                {
                    waitFor[prop.Name] = ParseWaitSteps(prop.Value);
                }
                else if (string.Equals(prop.Name, "unlock_read", StringComparison.OrdinalIgnoreCase))
                {
                    // unlock_read 为 [addr, len, count]，保留为特殊命令记录
                    commands[prop.Name] = ParseCommandSteps(prop.Value);
                }
                else
                {
                    commands[prop.Name] = ParseCommandSteps(prop.Value);
                }
            }
        }

        if (string.IsNullOrEmpty(commandSet) &&
            commands.TryGetValue("read_identifier", out var rid) &&
            rid.Count > 0 && rid[0].Value == 0x90)
        {
            commandSet = "INTEL";
        }

        return new FlashGbxConfig(
            FileName: Path.GetFileName(fileName),
            Source: source,
            Platform: platform,
            Names: names,
            FlashIdSets: flashIdSets,
            FlashIdOffsets: flashIdOffsets,
            ReadIdentifierAt: readIdAt,
            VoltageVolts: voltage,
            FlashSizeBytes: flashSize,
            FixedSectorSizeBytes: fixedSectorSize,
            SectorRegions: sectorRegions,
            SectorSizeFromCfi: sectorFromCfi,
            BufferSizeBytes: bufferSize,
            WritePin: writePin,
            MbcType: mbcType,
            FirstBank: firstBank,
            StartAddr: startAddr,
            CommandSet: commandSet,
            ChipEraseTimeoutSeconds: chipEraseTimeout,
            ResetEveryBytes: resetEvery,
            FlashCommandsOnBank1: cmdOnBank1,
            WaitReadStatusRegister: waitReadSr,
            StatusRegisterMask: srMask,
            StatusRegisterValue: srVal,
            PulseResetAfterWrite: pulseReset,
            HasRtc: hasRtc,
            HasDoubleDie: doubleDie,
            PowerCycle: powerCycle,
            FlashBankSelectType: bankSelectType,
            Commands: commands,
            WaitFor: waitFor,
            RawText: rawText);
    }

    private static List<FlashGbxFlashIdSet> ParseFlashIdSets(JsonElement root)
    {
        var result = new List<FlashGbxFlashIdSet>();
        if (!root.TryGetProperty("flash_ids", out var idsEl) || idsEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var setEl in idsEl.EnumerateArray())
        {
            if (setEl.ValueKind != JsonValueKind.Array || setEl.GetArrayLength() == 0)
                continue;

            // 格式 A: [null, [0x20, 0x00, 0x7E, 0x22], 0x1C, [0x22, ...]]
            if (setEl.GetArrayLength() > 1 && setEl[1].ValueKind == JsonValueKind.Array)
            {
                var checks = new List<FlashGbxFlashIdCheck>();
                for (int i = 0; i + 1 < setEl.GetArrayLength(); i += 2)
                {
                    int? offset = TryGetInt(setEl[i], out int o) ? o : null;
                    byte[] bytes = ReadByteArray(setEl[i + 1]);
                    if (bytes.Length > 0)
                        checks.Add(new FlashGbxFlashIdCheck(offset, bytes));
                }
                if (checks.Count > 0)
                    result.Add(new FlashGbxFlashIdSet(checks));
            }
            else
            {
                // 格式 B: [0x20, 0x00, 0x7E, 0x22]
                byte[] bytes = ReadByteArray(setEl);
                if (bytes.Length > 0)
                    result.Add(new FlashGbxFlashIdSet([new FlashGbxFlashIdCheck(null, bytes)]));
            }
        }
        return result;
    }

    private static byte[] ReadByteArray(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array) return [];
        var list = new List<byte>(el.GetArrayLength());
        foreach (var b in el.EnumerateArray())
        {
            if (TryGetInt(b, out int val))
                list.Add((byte)(val & 0xFF));
        }
        return list.ToArray();
    }

    private static List<FlashGbxCommandStep> ParseCommandSteps(JsonElement arr)
    {
        var steps = new List<FlashGbxCommandStep>(arr.GetArrayLength());
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 2) continue;

            uint? addr = null;
            string? addrSym = null;
            if (item[0].ValueKind == JsonValueKind.String) addrSym = item[0].GetString();
            else if (TryGetUInt(item[0], out uint a)) addr = a;

            ushort? val = null;
            string? valSym = null;
            if (item[1].ValueKind == JsonValueKind.String) valSym = item[1].GetString();
            else if (TryGetUInt(item[1], out uint v)) val = (ushort)(v & 0xFFFF);

            string? weOverride = item.GetArrayLength() >= 3 && item[2].ValueKind == JsonValueKind.String
                ? item[2].GetString()
                : null;
            steps.Add(new FlashGbxCommandStep(addr, addrSym, val, valSym, weOverride));
        }
        return steps;
    }

    private static List<FlashGbxWaitStep> ParseWaitSteps(JsonElement arr)
    {
        var steps = new List<FlashGbxWaitStep>(arr.GetArrayLength());
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 3) continue;

            uint? addr = null;
            string? addrSym = null;
            if (item[0].ValueKind == JsonValueKind.String) addrSym = item[0].GetString();
            else if (TryGetUInt(item[0], out uint a)) addr = a;

            ushort? expected = null;
            string? expectedSym = null;
            if (item[1].ValueKind == JsonValueKind.String) expectedSym = item[1].GetString();
            else if (TryGetUInt(item[1], out uint e)) expected = (ushort)(e & 0xFFFF);

            ushort mask = TryGetUInt(item[2], out uint m) ? (ushort)(m & 0xFFFF) : (ushort)0;
            steps.Add(new FlashGbxWaitStep(addr, addrSym, expected, expectedSym, mask));
        }
        return steps;
    }

    internal static uint? ResolveSymbolicAddress(uint? literal, string? symbol, uint sectorAddr, uint programAddr)
    {
        if (literal.HasValue) return literal.Value;
        if (string.IsNullOrWhiteSpace(symbol)) return null;
        string s = symbol.Trim().ToUpperInvariant();
        if (s == "SA") return sectorAddr;
        if (s == "PA") return programAddr;
        if (s.StartsWith("SA+", StringComparison.Ordinal))
        {
            string rest = s[3..].Trim();
            if (rest.StartsWith("0X", StringComparison.Ordinal) &&
                uint.TryParse(rest[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hx))
                return sectorAddr + hx;
            if (uint.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint dec))
                return sectorAddr + dec;
        }
        return null;
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool GetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

    private static int? GetInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && TryGetInt(el, out int val) ? val : null;

    private static uint? GetUInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && TryGetUInt(el, out uint val) ? val : null;

    private static double? GetDouble(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d)) return d;
        return null;
    }

    private static bool TryGetInt(JsonElement el, out int val)
    {
        val = 0;
        if (el.ValueKind != JsonValueKind.Number) return false;
        if (el.TryGetInt32(out val)) return true;
        if (el.TryGetInt64(out long l) && l >= int.MinValue && l <= int.MaxValue) { val = (int)l; return true; }
        return false;
    }

    private static bool TryGetUInt(JsonElement el, out uint val)
    {
        val = 0;
        if (el.ValueKind != JsonValueKind.Number) return false;
        if (el.TryGetUInt32(out val)) return true;
        if (el.TryGetInt64(out long l) && l >= 0 && l <= uint.MaxValue) { val = (uint)l; return true; }
        return false;
    }
}

internal static class FlashGbxCfiParser
{
    private static byte SwapBits(byte value, int p, int q)
    {
        int bp = (value >> p) & 1;
        int bq = (value >> q) & 1;
        if ((bp ^ bq) == 1)
            value ^= (byte)((1 << p) | (1 << q));
        return value;
    }

    internal static bool TryParse(ReadOnlySpan<byte> rawBuffer, out FlashGbxCfiInfo? info)
    {
        info = null;
        if (rawBuffer.Length < 0x80) return false;

        byte[] buf = rawBuffer.ToArray();
        byte m0 = buf[0x20], m1 = buf[0x22], m2 = buf[0x24];
        (int, int)[]? swaps = null;
        if (m0 == 'Q' && m1 == 'R' && m2 == 'Y') swaps = [];
        else if (m0 == 'R' && m1 == 'Q' && m2 == 'Z') swaps = [(0, 1)];
        else if (m0 == 0x92 && m1 == 0x91 && m2 == 0x9A) swaps = [(0, 1), (6, 7)];
        if (swaps is null) return false;

        foreach (var (p, q) in swaps)
        {
            for (int i = 0; i < buf.Length; i++)
                buf[i] = SwapBits(buf[i], p, q);
        }

        if (buf[0x36] == 0xFF && buf[0x48] == 0xFF)
            return false;

        int priAddr = (buf[0x2A] | (buf[0x2C] << 8)) * 2;
        if (priAddr + 0x3C >= buf.Length) priAddr = 0x80;

        double vddMin = (buf[0x36] >> 4) + (buf[0x36] & 0x0F) / 10.0;
        double vddMax = (buf[0x38] >> 4) + (buf[0x38] & 0x0F) / 10.0;

        bool singleWrite = buf[0x3E] is > 0 and < 0xFF;
        bool bufferWrite = buf[0x40] is > 0 and < 0xFF;
        bool sectorErase = buf[0x42] is > 0 and < 0xFF;
        bool chipErase = buf[0x44] is > 0 and < 0xFF;

        byte bootSectorRaw = 0;
        if (priAddr + 0x1E < buf.Length &&
            buf[priAddr] == 'P' && buf[priAddr + 2] == 'R' && buf[priAddr + 4] == 'I')
        {
            byte tb = buf[priAddr + 0x1E];
            if (tb is not (0 or 0xFF))
                bootSectorRaw = tb;
        }

        int sizeExp = buf[0x4E];
        if (sizeExp is <= 0 or > 30) return false;
        int deviceSize = 1 << sizeExp;

        int? bufferSize = null;
        int bufExp = buf[0x54] | (buf[0x56] << 8);
        if (bufExp is > 1 and <= 16)
        {
            bufferWrite = true;
            bufferSize = 1 << bufExp;
        }
        else
        {
            bufferWrite = false;
        }

        int regionCount = Math.Min(4, (int)buf[0x58]);
        var regions = new List<FlashGbxSectorRegion>(regionCount);
        for (int i = 0; i < regionCount; i++)
        {
            int idx = 0x5A + i * 8;
            if (idx + 6 >= buf.Length) break;
            int count = (buf[idx] | (buf[idx + 2] << 8)) + 1;
            int unitSize = (buf[idx + 4] | (buf[idx + 6] << 8)) * 256;
            if (count > 0 && unitSize > 0)
                regions.Add(new FlashGbxSectorRegion(unitSize, count));
        }

        if (bootSectorRaw == 0x03 && regions.Count > 1)
            regions.Reverse();

        info = new FlashGbxCfiInfo(
            DeviceSizeBytes: deviceSize,
            BufferSizeBytes: bufferSize,
            EraseRegions: regions,
            BootSectorRaw: bootSectorRaw,
            SupportsSingleWrite: singleWrite,
            SupportsBufferWrite: bufferWrite,
            SupportsSectorErase: sectorErase,
            SupportsChipErase: chipErase,
            VddMin: vddMin,
            VddMax: vddMax);
        return true;
    }
}
