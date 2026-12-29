namespace ChisFlashWaterClient;

internal sealed record ChipSaveAvailability(
    bool CanExport,
    bool CanImport,
    bool CanClear,
    string EntryTitle,
    int SaveSizeBytes,
    string Reason);

internal sealed partial class Form1
{
    private string FormatSaveEntryTitle(WaterCartEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Title)
            ? Tf("value", "untitled_entry_slot", "Untitled Entry #{0:000}", entry.EntrySlot + 1)
            : entry.Title;

    internal ChipSaveAvailability DescribeChipSave()
    {
        if (IsSuperChisSession)
        {
            bool online = HasVerifiedSuperChisHardware;
            return new ChipSaveAvailability(online, online, online, "SuperChis FRAM", SuperChisLayout.FramCapacityBytes,
                online ? string.Empty : ShellText(
                    "请先扫描并确认当前卡带为 SuperChis 硬件。",
                    "Scan and verify the current cartridge as SuperChis hardware first."));
        }
        if (!TryResolveChipSaveExportTarget(out var entry, out int saveSizeBytes, out string reason) || entry is null)
            return new ChipSaveAvailability(false, false, false, string.Empty, 0, reason);

        bool writable = EnsureCurrentScanIsWritable(out _);
        return new ChipSaveAvailability(true, writable, writable, FormatSaveEntryTitle(entry), saveSizeBytes, string.Empty);
    }

    internal bool CanOperateChipSaveForRow(int index)
    {
        if (currentScanResult is null || index < 0 || index >= workspaceRows.Count)
            return false;
        var row = workspaceRows[index];
        if (row.IsPending || row.CartEntry is not { } entry)
            return false;
        return IsCurrentChipSaveEntry(entry) && HasEntryAccessibleSave(entry, currentScanResult);
    }

    private bool IsActiveSaveArchiveEntry(WaterCartEntry? entry)
    {
        if (entry is null || currentScanResult is not { MenuConfig: { IsDetected: true, Status.BatteryPresent: true } scanMenu })
            return false;
        if (IsCurrentChipSaveEntry(entry))
            return true;
        // H06: CHM1 的活动存档虽被 TryResolveCurrentChipSaveEntry 排除，但清归档槽仍会调用 DiscardChm1PendingSave。
        var status = scanMenu.Status;
        return currentScanResult.IsChm1 &&
               status.LastBootSaveType != 0 &&
               status.LastBootSaveIndex != 0xFF &&
               entry.SaveIndex == status.LastBootSaveIndex;
    }

    internal bool IsActiveChipSaveRow(int index)
    {
        if (index < 0 || index >= workspaceRows.Count) return false;
        var row = workspaceRows[index];
        return !row.IsPending && row.CartEntry is { } entry && IsActiveSaveArchiveEntry(entry);
    }

    internal bool CanClearEntrySave(int index, out string reason)
    {
        reason = string.Empty;
        if (IsMtpSession)
        {
            if (index >= 0 && index < workspaceRows.Count && !workspaceRows[index].IsPending && workspaceRows[index].CartEntry is not null)
                return true;
            reason = ShellText("请选择卡内合卡游戏。", "Select an installed multicart game.");
            return false;
        }
        if (IsSuperChisSession)
        {
            reason = ShellText(
                "SuperChis 使用整片 128 KiB FRAM 存档，请使用“清空当前芯片存档”。",
                "SuperChis uses a shared 128 KiB FRAM save chip. Use Clear Current Chip Save instead.");
            return false;
        }
        if (IsOfficialGba || IsOfficialGbc)
        {
            reason = T("error", "clear_save_unsupported", "Cannot clear this save.");
            return false;
        }
        if (IsMix || IsRtc || IsFixed)
        {
            reason = ShellText("请选择卡内合卡游戏。", "Select an installed multicart game.");
            return false;
        }
        if (!EnsureSelectedPortHasActiveScan(out reason) || !EnsureCurrentScanIsWritable(out reason))
            return false;
        if (index < 0 || index >= workspaceRows.Count || workspaceRows[index].IsPending ||
            workspaceRows[index].CartEntry is not { } entry || entry.IsMenu)
        {
            reason = T("error", "save_action_requires_entry", "Please select a valid game entry first.");
            return false;
        }

        var scan = currentScanResult!;
        // 活动存档禁止误清 NOR 归档槽（含 CHM1 待归档活动槽），避免误删或与芯片内实时存档状态不一致。
        if (IsActiveSaveArchiveEntry(entry))
        {
            reason = T("client", "save_clear_active_chip_blocked",
                "This game is currently active on the SRAM/FRAM chip. Use Clear Current Chip Save instead of clearing the NOR archive slot.");
            return false;
        }

        if (!TryGetSelectedProgrammerKind(out var programmerKind, out reason))
            return false;

        bool isWaterLinkTarget = programmerKind == ProgrammerKind.WaterLink &&
            entry.EntrySlot is >= 0 and < WaterSaveSlotSummaryInfo.SlotCount;
        if (!isWaterLinkTarget && !HasEntryAccessibleSave(entry, scan))
        {
            reason = T("error", "save_not_available_for_entry", "The selected game does not currently have an accessible save slot.");
            return false;
        }
        if (scan.IsBeggarMaxGbcMode && IsGbLinkSingleGbc(entry, scan))
        {
            reason = T("error", "clear_save_unsupported", "Cannot clear this save.");
            return false;
        }
        if (programmerKind == ProgrammerKind.BeggarLegacy &&
            scan.MenuConfig.IsDetected &&
            scan.MenuConfig.Status.BatteryPresent &&
            (entry.SaveType is not > 0 || !entry.SaveIndex.HasValue))
        {
            reason = T("error", "save_not_available_for_entry", "The selected game does not currently have a menu-managed save slot.");
            return false;
        }

        return true;
    }

    /// <summary>普通烧录卡与 MIX 的存档写/清前均需校验当前端口拥有有效扫描及可写 NOR。</summary>
    internal void EnsureWritableSaveTargetPreconditions()
    {
        if (IsMtpSession || IsOfficialGba || IsOfficialGbc) return;
        if (!EnsureCurrentScanIsWritable(out string reason))
            throw new InvalidOperationException(reason);
    }

    private string BuildSaveImportConfirmation(
        string portName,
        string filePath,
        SelectedSaveTargetInfo target,
        int totalFileBytes,
        int rawFileBytes,
        int importBytes)
    {
        string title = FormatSaveEntryTitle(target.Entry);
        string file = $"{Path.GetFileName(filePath)} · {FormatSaveTransferSize(totalFileBytes)}";
        string importSize = FormatSaveTransferSize(importBytes);

        if (UsesGbLinkNativeSave(target))
        {
            string fileSize = FormatSaveTransferSize(rawFileBytes);
            string gbLinkMsg = ShellText(
                $"用 {fileSize} 的存档文件覆盖《{title}》的卡带存档？\nGB-Link 将按卡带报告的存档容量写入。文件过短会停止，超出部分会忽略。",
                $"Overwrite the save for {title} using the {fileSize} file?\nGB-Link uses the save size reported by the cartridge. Short files are rejected and extra bytes are ignored.");
            return $"{portName} · {title}\n{file}\n{gbLinkMsg}";
        }

        string detail;
        if (target.OfficialGba?.Io.Strategy == CartridgeSaveIoStrategy.GbaDacs8M)
            detail = T("client", "official_dacs_confirm", "Overwrite the first 1016 KiB of the DACS save? The last 8 KiB is read-only.");
        else if (target.OfficialGba?.PreserveCalibration == true)
            detail = T("client", "official_reader_confirm", "Restore the e-Reader save while keeping the cartridge's 8 KiB calibration area?");
        else if (target.OfficialGbc?.Mapper == OfficialGbcMapperKind.Mbc6)
            detail = T("client", "official_mbc6_confirm", "Write 32 KiB SRAM and erase/program 1 MiB Flash on the MBC6 cartridge?");
        else
        {
            detail = ShellText(
                $"将为《{title}》写入 {importSize} 存档数据。\n目标位置：{target.SourceDescription}",
                $"Write {importSize} of save data for {title}?\nDestination: {target.SourceDescription}");
            if (target.OfficialGba is { Io.UsesEepromProtocol: true, DetectedBytes: null })
            {
                detail += "\n" + Tf("client", "official_eeprom_blank_hint",
                    "If the EEPROM reads as blank, the file size ({0} bytes) determines its addressing mode. Confirm the cartridge capacity before continuing.",
                    importBytes);
            }
            if (rawFileBytes > importBytes)
            {
                detail += ShellText(
                    $"\n文件超出目标容量，只导入前 {importSize}。",
                    $"\nThe file exceeds the target capacity. Only the first {importSize} will be imported.");
            }
            if (target.Kind == SelectedSaveStorageKind.BeggarFlash)
            {
                detail += ShellText(
                    "\n会先擦除整片存档 FLASH。",
                    "\nThe save FLASH chip will be erased before writing.");
            }
            if (target.Kind == SelectedSaveStorageKind.BeggarMaxRamSlot && target.SaveLength > importBytes)
            {
                string fullSize = FormatSaveTransferSize(target.SaveLength);
                detail += ShellText(
                    $"\n完整槽位大小为 {fullSize}，尾部填充 FF。",
                    $"\nThe full slot is {fullSize}. The remainder is filled with FF.");
            }
            if (target.Kind == SelectedSaveStorageKind.BeggarMaxRamSlot && target.Entry.UsesSharedSave)
            {
                detail += ShellText(
                    "\n写入会覆盖使用同一 SRAM 的游戏存档。",
                    "\nWriting will overwrite saves sharing this SRAM.");
            }
        }

        return $"{portName} · {title}\n{file}\n{NormalizeDialogText(detail)}";
    }

    private string BuildSaveClearConfirmation(string portName, SelectedSaveTargetInfo target)
    {
        string title = FormatSaveEntryTitle(target.Entry);
        string message = target.Kind switch
        {
            SelectedSaveStorageKind.WaterLinkLogicalSlot => Tf(
                "dialog",
                "clear_save_confirm_waterlink",
                "Clear the current WL SPI save slot for {0}?\n\nThis will erase only the currently selected bank0/bank1 64 KiB blocks in logical slot #{1:000}.\nROM data will not be touched.\n\nDo you want to continue?",
                title,
                target.EntrySlot + 1),
            SelectedSaveStorageKind.LegacyFlashSlot => Tf(
                "dialog",
                "clear_save_confirm_legacy",
                "Clear the legacy save slot for {0}?\n\nThis will erase save slot #{1:000} at 0x{2:X6}.\nGame ROM data will not be touched.\n\nDo you want to continue?",
                title,
                (target.SaveSlotIndex ?? 0) + 1,
                target.SaveAddress),
            SelectedSaveStorageKind.BeggarMaxRamSlot => Tf(
                "dialog",
                "clear_save_confirm_beggar_max",
                "Clear the MAX save slot for {0}?\n\nThis will blank MAX save slot #{1:000} ({2}).\nGame ROM data will not be touched.\n\nDo you want to continue?",
                title,
                target.EntrySlot + 1,
                FormatKiBSize(target.SaveLength)) +
                (target.Entry.UsesSharedSave
                    ? ShellText(
                        "\n\n警告：该游戏使用共享 SRAM，清空会同时清除同一 SRAM 中其他游戏的存档。",
                        "\n\nWarning: This game uses shared SRAM. Clearing will also erase saves for other games sharing this SRAM.")
                    : string.Empty),
            SelectedSaveStorageKind.BatterylessRomTail => Tf(
                "dialog",
                "clear_save_confirm_batteryless",
                "Clear the batteryless save area for {0}?\n\nThis will blank 0x{1:X6}-0x{2:X6} and preserve the surrounding ROM data.\n\nDo you want to continue?",
                title,
                target.SaveAddress,
                target.SaveAddress + (uint)target.SaveLength - 1),
            _ => T("dialog", "clear_save_confirm", "Do you want to clear this save?"),
        };
        return $"{portName} · {title}\n{NormalizeDialogText(message)}";
    }
}
