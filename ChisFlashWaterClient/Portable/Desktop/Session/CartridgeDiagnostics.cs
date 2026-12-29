using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal enum RepairActionKind
{
    None,
    Chm1LayoutConvert,
    RepairMagicMetadata,
    UpgradeWaterLinkFromLegacy,
    RepairLegacyBatterySave,
    RepairLegacyMenu,
    InstallOrRecoverMenu,
    RebuildBeggarMaxMenu,
}

internal sealed record MagicCapabilityReport(
    bool DeclaredSupport,
    bool IsChwq,
    string? StandardWaterLinkId,
    bool IsChm1,
    string Summary,
    Form1.BurnProfileMode? SuggestedProfile);

internal sealed record FragmentedSaveTestReport(
    int TestedSlotCount,
    int NonBlankSlotCount,
    IReadOnlyList<string> Lines,
    string Summary);

internal sealed record ScanDiagnosticAdvice(
    bool IsWarning,
    string Message,
    RepairActionKind SuggestedAction = RepairActionKind.None);

internal sealed partial class Form1
{
    internal bool CanDetectMagicSupport(out string reason)
    {
        if (IsMtpSession)
        {
            reason = MtpCartridgeSession.Text("mtp_maintenance");
            return false;
        }
        if (IsOfficialGba || IsOfficialGbc)
        {
            reason = T("client", "strat_rom_readonly_generic",
                "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only).");
            return false;
        }
        if (IsGb || IsMix)
        {
            reason = ShellText("Magic 能力检测仅适用于 GBA 烧录卡。", "Magic capability detection is available for GBA flash carts only.");
            return false;
        }
        if (IsSuperChisSession || currentScanResult?.IsSuperChis == true)
        {
            reason = ShellText("SuperChis 不适用 Magic 能力检测。", "Magic capability detection does not apply to SuperChis.");
            return false;
        }
        if (!EnsureSelectedPortHasActiveScan(out reason))
            return false;
        if (Module is Programmers.GbLinkProgrammer)
        {
            reason = ShellText("GB-Link 不支持只读 Magic 能力检测。", "GB-Link does not support read-only Magic capability detection.");
            return false;
        }
        if (!TryGetSelectedProgrammerKind(out var kind, out reason))
            return false;
        if (kind is not (ProgrammerKind.BeggarLegacy or ProgrammerKind.WaterLink))
        {
            reason = ShellText("当前烧录器不支持只读 Magic 能力检测。", "This programmer does not support read-only Magic capability detection.");
            return false;
        }
        reason = string.Empty;
        return true;
    }

    internal MagicCapabilityReport DetectMagicSupport(CancellationToken token)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        if (!CanDetectMagicSupport(out string blocked))
            throw new InvalidOperationException(blocked);

        string portName = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        string? waterLinkId = null;
        bool declaredSupport;
        using (var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token })
        {
            OpenProgrammerProtocol(protocol, kind);
            declaredSupport = ReadDeclaredMagicSupport(protocol, kind, out waterLinkId);
        }

        bool isChwq = waterLinkId == "CHWQ";
        string? standardId = isChwq ? null : waterLinkId;
        bool isChm1 = kind == ProgrammerKind.BeggarLegacy && declaredSupport && waterLinkId is null;
        string summary = standardId is not null
            ? StandardWaterLinkName(standardId)
            : isChwq
                ? T("value", "magic_support_chwq", "CHWQ: Chimera cartridge identified through its read-only identity sequence.")
                : declaredSupport
                    ? kind == ProgrammerKind.BeggarLegacy
                        ? T("value", "magic_support_01g", "Detected a standalone 01G/02G card with Legacy and fragmented mapping, 128 KiB SRAM, and battery/FRAM or batteryless save modes.")
                        : T("value", "magic_support_declared", "Device reports WaterLink fixed-layout support. Only the capability flag was read; mapper switching was not tested.")
                    : T("value", "magic_support_unknown", "Unable to confirm: this device does not provide a recognized read-only capability flag. ROM menu data alone does not prove hardware support.");

        BurnProfileMode? suggested = null;
        if (currentScanResult is not null)
        {
            currentScanResult.IsChwq = isChwq;
            currentScanResult.StandardWaterLinkId = standardId;
            if (kind == ProgrammerKind.BeggarLegacy)
                currentScanResult.IsChm1 = isChm1;

            if (standardId is not null) suggested = BurnProfileMode.WaterLinkSram;
            else if (isChwq) suggested = BurnProfileMode.WaterLinkMultiNor;
            else if (kind == ProgrammerKind.BeggarLegacy)
            {
                suggested = declaredSupport
                    ? GetDetectedBurnProfileMode(currentScanResult, kind, UsesChm1Mode(Profile) ? Profile : BurnProfileMode.Chm1)
                    : GetDefaultBurnProfileMode(kind);
            }

            if (suggested is { } next && !ManualProfile && !Changed && next != Profile)
                Profile = next;
        }

        AppendLog(summary);
        return new MagicCapabilityReport(declaredSupport, isChwq, standardId, isChm1, summary, suggested);
    }

    internal bool CanRunFragmentedSaveSlotTest(out string reason)
    {
        if (IsMtpSession)
        {
            reason = MtpCartridgeSession.Text("mtp_maintenance");
            return false;
        }
        if (IsOfficialGba || IsOfficialGbc)
        {
            reason = T("client", "strat_rom_readonly_generic",
                "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only).");
            return false;
        }
        if (IsGb || IsMix)
        {
            reason = T("error", "fragment_test_requires_waterlink",
                "Fragmented save-slot test is currently available only through the WaterLink programmer path.");
            return false;
        }
        if (Module is Programmers.GbLinkProgrammer)
        {
            reason = ShellText("GB-Link 不支持只读 Magic 能力检测。", "GB-Link does not support read-only Magic capability detection.");
            return false;
        }
        if (!TryGetSelectedProgrammerKind(out var kind, out reason))
            return false;
        if (kind != ProgrammerKind.WaterLink)
        {
            reason = T("error", "fragment_test_requires_waterlink",
                "Fragmented save-slot test is currently available only through the WaterLink programmer path.");
            return false;
        }
        if (!EnsureSelectedPortHasActiveScan(out reason))
            return false;
        return EnsureCurrentScanCapacityValid(out reason);
    }

    internal FragmentedSaveTestReport RunFragmentedSaveSlotTest(CancellationToken token)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        if (!CanRunFragmentedSaveSlotTest(out string blocked))
            throw new InvalidOperationException(blocked);

        string portName = RequirePort();
        var scanSnapshot = currentScanResult!;
        var testSlots = BuildFragmentTestSlots(scanSnapshot);
        var lines = new List<string>();
        object linesLock = new();
        var previousTap = ActiveLogTap.Value;
        ActiveLogTap.Value = line => { lock (linesLock) lines.Add(line); };
        int nonBlank = 0;
        try
        {
            AppendLog(Tf("log", "fragment_test_start",
                "Start fragmented save-slot test on {0}. This is a read-only diagnostic.", portName));
            AppendLog(Tf("log", "fragment_test_slot_plan",
                "Logical save slots selected for this test: {0}", FormatSlotListForLog(testSlots)));

            using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes) { TransferCancellation = token };
            OpenProgrammerProtocol(protocol, ProgrammerKind.WaterLink);
            RunFragmentedSaveSlotTestOnDevice(protocol, scanSnapshot, testSlots);
            if (protocol.TryReadSaveSlotSummary(out byte[] summaryPayload))
            {
                var summaryInfo = ParseSaveSlotSummary(summaryPayload);
                nonBlank = testSlots.Count(slot => SlotHasAnyData(summaryInfo.GetEntryFlags(slot)));
            }
        }
        finally
        {
            ActiveLogTap.Value = previousTap;
        }

        string[] snapshotLines;
        lock (linesLock) snapshotLines = lines.ToArray();
        string summary = Tf("client", "desk_fragment_test_summary",
            "Probed {0} slot(s); {1} slot(s) report existing save data.",
            testSlots.Count, nonBlank);
        return new FragmentedSaveTestReport(testSlots.Count, nonBlank, snapshotLines, summary);
    }

    private static bool IsSingleGameHardwareScan(WaterCartScanResult? scan) =>
        scan is { NoCartridgeDetected: false, IsBeggarMaxGbcMode: false, IsChm1: false, IsChwq: false, StandardWaterLinkId: null } &&
        (scan.IsOfficialMaskRomDetected || WaterCartScanner.IsSingleGameGbaNor(scan.NorId));

    internal bool CanManageChm1() =>
        !IsMtpSession &&
        !IsOfficialGba &&
        !IsOfficialGbc &&
        !IsGb &&
        !IsSingle &&
        !IsMix &&
        !IsVfhramWorkspace() &&
        currentScanResult is { IsVfhram: false, IsChdrDetected: false, IsNorProbeOnly: false, IsWriteProtected: false } &&
        !IsSingleGameHardwareScan(currentScanResult) &&
        (UsesChm1Mode(Profile) || (!ManualProfile && currentScanResult.IsChm1)) &&
        EnsureSelectedPortHasActiveScan(out _) &&
        EnsureCurrentScanIsWritable(out _);

    internal bool NeedsChm1LayoutChange() =>
        currentScanResult is { IsChdrDetected: false, IsVfhram: false } scan &&
        Chm1MenuBuilder.RequiresConversion(scan, UsesChm1Mode(Profile), IsBatteryPresentForSelectedMode(Profile));

    internal IReadOnlyList<ScanDiagnosticAdvice> EvaluateScanAdvice()
    {
        var list = new List<ScanDiagnosticAdvice>();
        if (currentScanResult is not { } scan || IsMtpSession || IsOfficialGba || IsOfficialGbc)
            return list;

        if (scan.IsWriteProtected && !string.IsNullOrWhiteSpace(scan.WriteProtectionReason))
            list.Add(new(true, NormalizeDialogText(scan.WriteProtectionReason)));

        if (scan.IsNorProbeOnly || scan.IsSuperChis || IsFixed || IsRtc || IsMix || scan.IsVfhram || scan.IsChdrDetected)
            return list;

        if (scan.IsChm1 && NeedsChm1LayoutChange())
        {
            list.Add(new(true, NormalizeDialogText(T("log", "chm1_layout_differs",
                "The cartridge layout differs from the selected mode.")), RepairActionKind.Chm1LayoutConvert));
        }

        if (scan.IsBeggarMaxGbcMode &&
            !scan.HasBeggarMaxDirectoryHeaders &&
            scan.Geometry.DeviceSizeBytes > 0 &&
            scan.Entries.Any(entry => !entry.IsMenu && entry.RomOffsetBank > 0 && entry.RomBankCount > 0) &&
            CanRebuildBeggarMaxMenu(out _))
        {
            list.Add(new(true, NormalizeDialogText(T("log", "beggar_max_update_menu_hint",
                "No valid MBCX directory was detected, but the NOR chip and MAX slot headers were recognized. Use Update Menu to rewrite the bundled MAX menu and rebuild the index from the detected slots.")),
                RepairActionKind.RebuildBeggarMaxMenu));
        }

        if (!IsGb && !IsSingle)
        {
            if (CanRepairLegacyBatterySaveMetadataSafe(out _))
            {
                list.Add(new(true, NormalizeDialogText(T("log", "legacy_battery_save_repair_hint",
                    "Battery/FRAM mode is enabled, but one or more legacy menu entries still use save=NONE. Click 'Repair Menu' to assign save slots to the current entries.")),
                    RepairActionKind.RepairLegacyBatterySave));
            }
            else if (UsesSelectedWaterLinkTargetMode() && scan.WlMapping.LegacyVersionDetected)
            {
                list.Add(new(true, NormalizeDialogText(T("log", "wl_mapping_legacy_repair_hint",
                    "Detected an old WL mapping format without checksum. The new menu no longer accepts it. Click 'Update Menu' to rebuild the mapping sector.")),
                    RepairActionKind.RepairMagicMetadata));
            }
            else if (CanUpgradeWaterLinkSafe(out _))
            {
                list.Add(new(false, NormalizeDialogText(T("log", "legacy_menu_upgrade_hint",
                    "Legacy menu detected. You can click 'Update Menu'.")),
                    RepairActionKind.UpgradeWaterLinkFromLegacy));
            }
            else if (UsesSelectedWaterLinkTargetMode() && scan.MagicMetadataSync is { IsApplicable: true, NeedsRepair: true })
            {
                list.Add(new(true, NormalizeDialogText(Tf("log", "magic_metadata_repair_hint",
                    "Detected stale or desynced Magic metadata. itemlist-only: {0}, mapping-only: {1}, mismatched slots: {2}, non-sequential mapping slots: {3}. You can click 'Update Menu'.",
                    FormatSlotListForHint(scan.MagicMetadataSync.MenuOnlySlots),
                    FormatSlotListForHint(scan.MagicMetadataSync.MappingOnlySlots),
                    FormatSlotListForHint(scan.MagicMetadataSync.SlotRangeMismatchSlots),
                    FormatSlotListForHint(scan.MagicMetadataSync.NonSequentialRecordSlots))),
                    RepairActionKind.RepairMagicMetadata));
            }
            else if (!scan.MenuConfig.IsDetected)
            {
                if (CanRepairLegacyMenuSafe(out _))
                {
                    list.Add(new(true, NormalizeDialogText(T("log", "gba_menu_config_unrecognized",
                        "No menu directory was recognized. Use Repair Menu to rebuild from NOR headers.")),
                        RepairActionKind.RepairLegacyMenu));
                }
                else if (CanInstallOrRecoverMenuSafe(out _))
                {
                    list.Add(new(true, NormalizeDialogText(T("log", "gba_menu_config_unrecognized",
                        "No menu directory was recognized. Use Repair Menu to recover from game headers.")),
                        RepairActionKind.InstallOrRecoverMenu));
                }
            }
        }

        return list;
    }
}
