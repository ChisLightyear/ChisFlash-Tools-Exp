using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed record MaintenancePlan(
    Maintenance Task,
    bool Allowed,
    string BlockedReason,
    bool IsDestructive,
    string PrimaryTitle,
    string PrimaryMessage,
    bool RequiresFinalConfirm,
    string? FinalTitle,
    string? FinalMessage,
    int CapacityMiB = 0,
    int TargetCount = 0,
    int TargetMask = 0);

internal sealed partial class Form1
{
    private static string NormalizeDialogText(string text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace("\\n", "\n");

    /// <summary>1.0V 烧录结束后沿用原版流程：跳过自动重扫并清除旧分析状态。</summary>
    internal bool ShouldSkipAutoRescanAfterBurn => Profile == BurnProfileMode.ChisFlash10;

    internal void CompleteBurnPostStateForSkippedRescan()
    {
        ForgetHardware(resetProgrammer: false);
    }

    internal string? BuildDelayedPowerOffBurnNotice()
    {
        var power = CartridgeModuleResolver.ResolveByLegacyMode(Profile.ToString())?.Power;
        if (power is not { Mode: CartridgePowerMode.DelayedPowerOff, SaveCommitHoldMs: int holdMs } || holdMs <= 0)
            return null;

        int holdSec = (int)Math.Ceiling(holdMs / 1000.0);
        return Tf("client", "desk_burn_delayed_poweroff_warn",
            "⚠ This cartridge uses delayed power-off commit. Keep power connected for at least {0}s before removing!",
            holdSec);
    }

    internal bool CanMaintain(Maintenance task, out string reason)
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
        if (!EnsureSelectedPortHasActiveScan(out reason))
            return false;
        if (!HasWritableNor(currentScanResult, out reason))
            return false;

        switch (task)
        {
            case Maintenance.RebuildMix:
                if (!IsMix)
                {
                    reason = T("client", "desk_select_mix", "Select the MIX profile.");
                    return false;
                }
                reason = string.Empty;
                return true;

            case Maintenance.UnlockPpb:
                return CanUnlockPpbCurrentScan(out reason);

            case Maintenance.EraseNor:
                if (IsSuperChisSession && !HasVerifiedSuperChisHardware)
                {
                    reason = ShellText(
                        "当前卡带未通过 SuperChis 硬件识别，无法执行整片擦除。",
                        "Current cartridge is not verified as SuperChis hardware.");
                    return false;
                }
                return CanEraseEntireNorCurrentScan(out reason);

            case Maintenance.EraseConfiguration:
                if (IsSuperChisSession)
                {
                    if (!HasVerifiedSuperChisHardware)
                    {
                        reason = ShellText(
                            "当前卡带未通过 SuperChis 硬件识别，无法清空目录。",
                            "Current cartridge is not verified as SuperChis hardware.");
                        return false;
                    }
                    return EnsureCurrentScanIsWritable(out reason);
                }
                if (IsSingle ||
                    Profile == BurnProfileMode.ChisFlash10 ||
                    IsFixed ||
                    IsRtc ||
                    IsMix ||
                    IsVfhramWorkspace() ||
                    currentScanResult?.IsVfhram == true ||
                    currentScanResult?.IsChdrDetected == true ||
                    Profile == BurnProfileMode.GbcUnselected ||
                    Profile == BurnProfileMode.WaterLinkChdr)
                {
                    reason = T("client", "maint_erase_cfg_unsupported",
                        "Erasing menu configuration is not supported for this cartridge profile to protect game ROMs and system areas.");
                    return false;
                }
                return EnsureCurrentScanIsWritable(out reason);

            default:
                reason = T("client", "maint_erase_cfg_unsupported",
                    "This maintenance operation is not supported for the current cartridge profile.");
                return false;
        }
    }

    internal MaintenancePlan PlanMaintenance(Maintenance task)
    {
        if (!CanMaintain(task, out string blocked))
        {
            return new MaintenancePlan(
                task,
                Allowed: false,
                BlockedReason: blocked,
                IsDestructive: task is Maintenance.EraseNor or Maintenance.EraseConfiguration,
                PrimaryTitle: string.Empty,
                PrimaryMessage: string.Empty,
                RequiresFinalConfirm: false,
                FinalTitle: null,
                FinalMessage: null);
        }

        var scan = currentScanResult!;
        string header = $"{PortName} · {scan.ChipName}";

        switch (task)
        {
            case Maintenance.EraseConfiguration:
            {
                if (IsSuperChisSession)
                {
                    return new MaintenancePlan(
                        task,
                        Allowed: true,
                        BlockedReason: string.Empty,
                        IsDestructive: true,
                        PrimaryTitle: T("dialog", "erase_config_confirm_title", "Erase Config"),
                        PrimaryMessage: $"{header}\n{NormalizeDialogText(T("client", "superchis_erase_dir_msg", "This will erase only the SuperFW NOR directory (0x200000–0x3FFFFF) in block 0. The SuperFW firmware (0x000000–0x1FFFFF) and game block data will be preserved.\n\nContinue?"))}",
                        RequiresFinalConfirm: false,
                        FinalTitle: null,
                        FinalMessage: null);
                }
                bool isGbc = scan.IsBeggarMaxGbcMode || IsGb;
                string body;
                if (isGbc)
                {
                    body = T("dialog", "erase_config_confirm_message_gbc",
                        "This will erase 0x000000-0x0FFFFF directly.\n\nThis will destroy the current MBCX menu/config/fixed directory data in the head 1 MiB area. Game ROM data after 1 MiB will be preserved.\n\nDo you want to continue?");
                }
                else if (GetHeadAreaGame() is { } headGame)
                {
                    string gameDesc = $"{headGame.Title} (0x{headGame.StartAddress:X6})";
                    body = Tf("dialog", "erase_config_confirm_message_with_game",
                        "The first 4 MiB head area is currently occupied by:\n{0}\n\nContinuing will erase 0x000000-0x3FFFFF directly.\n\nThis will destroy the current menu/config data and the head-area game above.\n\nDo you want to continue?",
                        gameDesc);
                }
                else
                {
                    body = T("dialog", "erase_config_confirm_message",
                        "This will erase 0x000000-0x3FFFFF directly.\n\nThis will destroy the current menu/config data in the head 4 MiB area.\n\nDo you want to continue?");
                }
                if (!isGbc && (scan.IsChm1 || UsesChm1Mode(Profile)))
                {
                    body += "\n\n" + ShellText(
                        "注意：CHM1 本地 NOR 存档区（自 0x140000 起）也在擦除范围内，将被永久清除。",
                        "Warning: CHM1 local NOR save area (starting at 0x140000) is inside this range and will be permanently erased.");
                }
                return new MaintenancePlan(
                    task,
                    Allowed: true,
                    BlockedReason: string.Empty,
                    IsDestructive: true,
                    PrimaryTitle: T("dialog", "erase_config_confirm_title", "Erase Config"),
                    PrimaryMessage: $"{header}\n{NormalizeDialogText(body)}",
                    RequiresFinalConfirm: false,
                    FinalTitle: null,
                    FinalMessage: null);
            }

            case Maintenance.EraseNor:
            {
                if (IsSuperChisSession)
                {
                    return new MaintenancePlan(
                        task,
                        Allowed: true,
                        BlockedReason: string.Empty,
                        IsDestructive: true,
                        PrimaryTitle: T("dialog", "erase_entire_nor_confirm_title", "Erase Entire NOR"),
                        PrimaryMessage: $"{header}\n{NormalizeDialogText(T("client", "superchis_erase_nor_msg", "This will erase the entire 128 MiB SuperChis NOR (including SuperFW firmware, NOR directory, and all games). The 128 KiB FRAM save chip is not erased.\n\nContinue?"))}",
                        RequiresFinalConfirm: true,
                        FinalTitle: T("dialog", "erase_entire_nor_final_confirm_title", "Confirm Full Erase"),
                        FinalMessage: NormalizeDialogText(T("dialog", "erase_entire_nor_final_confirm_message",
                            "Final confirmation: all NOR contents will be irreversibly erased. Continue?")),
                        CapacityMiB: 128,
                        TargetCount: 1,
                        TargetMask: 1);
                }
                var (useGbcErase, targetMask, targetCount, capacityMiB) = ResolveEntireNorEraseTargets(scan);
                string detected = BuildPpbDetectedTargetDescription(scan, targetCount);
                string body = useGbcErase
                    ? Tf("dialog", "erase_entire_nor_gbc_confirm_message",
                        "Detected: {0}\nCapacity: {1} MiB\n\nThis will permanently erase the entire NOR, including all menus, directories and game ROMs. The cartridge's separate SRAM is not erased. No valid multicart directory is required.\n\nDo you want to continue?",
                        detected, capacityMiB)
                    : Tf("dialog", "erase_entire_nor_confirm_message",
                        "Detected: {0}\nCapacity: {1} MiB\nErase targets: {2} (mask 0x{3:X})\n\nThis will permanently erase the entire NOR, including the menu, all game ROMs, batteryless saves, and any save data stored in NOR. SPI/FRAM save chips are not erased.\n\nFor stacked 2 Gbit/02G NOR and multi-NOR carts, every detected 128 MiB target will be erased separately.\n\nDo you want to continue?",
                        detected, capacityMiB, targetCount, targetMask);
                return new MaintenancePlan(
                    task,
                    Allowed: true,
                    BlockedReason: string.Empty,
                    IsDestructive: true,
                    PrimaryTitle: T("dialog", "erase_entire_nor_confirm_title", "Erase Entire NOR"),
                    PrimaryMessage: $"{header}\n{NormalizeDialogText(body)}",
                    RequiresFinalConfirm: true,
                    FinalTitle: T("dialog", "erase_entire_nor_final_confirm_title", "Confirm Full Erase"),
                    FinalMessage: NormalizeDialogText(T("dialog", "erase_entire_nor_final_confirm_message",
                        "Final confirmation: all NOR contents will be irreversibly erased. Continue?")),
                    CapacityMiB: capacityMiB,
                    TargetCount: targetCount,
                    TargetMask: targetMask);
            }

            case Maintenance.UnlockPpb:
                return new MaintenancePlan(
                    task,
                    Allowed: true,
                    BlockedReason: string.Empty,
                    IsDestructive: false,
                    PrimaryTitle: T("client", "desk_menu_unlock_ppb", "Unlock PPB…").TrimEnd('…', '.'),
                    PrimaryMessage: $"{header}\n{NormalizeDialogText(T("client", "desk_unlock_ppb_warn", "Clear persistent sector protection to make the NOR writable."))}",
                    RequiresFinalConfirm: false,
                    FinalTitle: null,
                    FinalMessage: null);

            default:
                return new MaintenancePlan(
                    task,
                    Allowed: true,
                    BlockedReason: string.Empty,
                    IsDestructive: false,
                    PrimaryTitle: T("client", "desk_menu_rebuild_mix", "Rebuild MIX configuration…").TrimEnd('…', '.'),
                    PrimaryMessage: $"{header}\n{NormalizeDialogText(T("client", "desk_rebuild_mix_warn", "Rebuild and write the MIX directory configuration."))}",
                    RequiresFinalConfirm: false,
                    FinalTitle: null,
                    FinalMessage: null);
        }
    }

    private (bool UseGbcErase, int TargetMask, int TargetCount, int CapacityMiB) ResolveEntireNorEraseTargets(WaterCartScanResult scan)
    {
        bool useGbcErase = scan.IsBeggarMaxGbcMode || IsGb;
        var kind = GetRequiredSelectedProgrammerKind();
        int targetMask = useGbcErase ? 0x01 : ResolveGbaPpbChipMask(scan, kind);
        if (!useGbcErase && kind == ProgrammerKind.BeggarLegacy && scan.Geometry.IsS70Gl02GsDualDie)
            targetMask = 0x03;
        int targetCount = CountPpbTargets(targetMask);
        int capacityMiB = Math.Max(0, scan.Geometry.DeviceSizeBytes) / (1024 * 1024);
        return (useGbcErase, targetMask, targetCount, capacityMiB);
    }
}
