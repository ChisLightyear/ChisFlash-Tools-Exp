using System.Text;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient.Services;

public static class SaveTypeDetectorService
{
    private static readonly SramPatchService SramPatchService = new();

    public static DetectedSaveTypeInfo Detect(string romPath)
    {
        byte[] romData = File.ReadAllBytes(romPath);
        return Detect(romData);
    }

    public static DetectedSaveTypeInfo Detect(ReadOnlySpan<byte> romData)
    {
        if (GbaFlashSavePatchService.DetectAppliedCode(romData) is { } flashPatch)
            return new DetectedSaveTypeInfo(
                flashPatch == GbaFlashSavePatchService.SramFlashCode ? DetectedSaveTypeKind.Flash1M : DetectedSaveTypeKind.Flash,
                DetectFromRules(romData).Identifier)
            {
                CodeEvidence = flashPatch,
                SizeBytes = flashPatch == GbaFlashSavePatchService.SramFlashCode ? 0x20000 : null,
            };

        if (SramPatchService.HasWarsCollectionLayout(romData))
        {
            const string identifier = "FLASH1M_V102";
            if (SramPatchService.DetectAppliedPatchTarget(romData) is not null)
                return new(DetectedSaveTypeKind.Sram, identifier)
                {
                    IsSramPatched = true, CodeEvidence = "COMPLETE_SRAM_PATCH", SizeBytes = 0x20000,
                };
            if (SramPatchService.DetectPatchTarget(romData) is not null)
                return new(DetectedSaveTypeKind.Flash1M, identifier) { SizeBytes = 0x20000 };
            return DetectFromRules(romData);
        }

        DetectedSaveTypeInfo? codeInfo = GbaSaveCodeAnalyzer.Analyze(romData);
        if (codeInfo is not null)
        {
            DetectedSaveTypeInfo declaredInfo = DetectFromRules(romData);
            if (codeInfo.Kind == DetectedSaveTypeKind.Flash &&
                declaredInfo.Kind is DetectedSaveTypeKind.Flash or DetectedSaveTypeKind.Flash512 or DetectedSaveTypeKind.Flash1M)
                return declaredInfo with { CodeEvidence = codeInfo.CodeEvidence };
            return codeInfo with { Identifier = codeInfo.Identifier ?? declaredInfo.Identifier };
        }
        string? appliedPatchTarget = SramPatchService.DetectAppliedPatchTarget(romData);
        if (!string.IsNullOrWhiteSpace(appliedPatchTarget))
        {
            DetectedSaveTypeInfo originalInfo = DetectFromRules(romData);
            return new DetectedSaveTypeInfo(
                DetectedSaveTypeKind.Sram,
                string.IsNullOrWhiteSpace(originalInfo.Identifier)
                    ? appliedPatchTarget
                    : originalInfo.Identifier)
            {
                IsSramPatched = true,
                CodeEvidence = "COMPLETE_SRAM_PATCH",
                SizeBytes = appliedPatchTarget.StartsWith("FLASH1M", StringComparison.Ordinal) ? 0x20000 :
                    appliedPatchTarget.StartsWith("EEPROM", StringComparison.Ordinal) ? 0x2000 : 0x10000,
            };
        }

        return DetectFromRules(romData);
    }

    private static DetectedSaveTypeInfo DetectFromRules(ReadOnlySpan<byte> romData)
    {
        foreach (SaveTypePatternRule rule in SaveTypeRuleConfigService.LoadRules())
        {
            if (TryFindIdentifier(romData, rule, out string identifier))
            {
                return new DetectedSaveTypeInfo(rule.Kind, identifier);
            }
        }

        return new DetectedSaveTypeInfo(DetectedSaveTypeKind.Unknown, null);
    }

    private static bool TryFindIdentifier(
        ReadOnlySpan<byte> romData,
        SaveTypePatternRule rule,
        out string identifier)
    {
        if (rule.VersionDigitCount > 0)
        {
            return TryFindVersionedIdentifier(
                romData,
                rule.SignatureBytes,
                rule.Signature,
                rule.VersionDigitCount,
                out identifier);
        }

        if (ContainsAscii(romData, rule.SignatureBytes))
        {
            identifier = rule.Signature;
            return true;
        }

        identifier = string.Empty;
        return false;
    }

    private static bool TryFindVersionedIdentifier(
        ReadOnlySpan<byte> romData,
        byte[] prefixBytes,
        string prefix,
        int digitCount,
        out string identifier)
    {
        for (int start = 0; start <= romData.Length - (prefixBytes.Length + digitCount);)
        {
            int found = romData[start..].IndexOf(prefixBytes);
            if (found < 0) break;
            int i = start + found;
            start = i + 1;
            if (i + prefixBytes.Length + digitCount > romData.Length) break;

            bool valid = true;
            for (int digitIndex = 0; digitIndex < digitCount; digitIndex++)
            {
                byte value = romData[i + prefixBytes.Length + digitIndex];
                if (value is < (byte)'0' or > (byte)'9')
                {
                    valid = false;
                    break;
                }
            }

            if (!valid)
            {
                continue;
            }

            identifier = Encoding.ASCII.GetString(romData.Slice(i, prefixBytes.Length + digitCount));
            return true;
        }

        identifier = string.Empty;
        return false;
    }

    private static bool ContainsAscii(ReadOnlySpan<byte> romData, byte[] pattern)
    {
        return romData.IndexOf(pattern) >= 0;
    }
}
