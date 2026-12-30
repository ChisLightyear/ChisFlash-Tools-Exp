using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Management;
using System.Text;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;
using ClientUiLanguage = ChisFlashWaterClient.Services.UiLanguage;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private const int SaveStatusChunkBytes = 0x2000;

    private sealed record ScanReadAttempt(WaterCartScanResult? Result, string FailureMessage);

    private sealed class ScanSaveBackupException(string message, Exception inner) : IOException(message, inner);

    private string GetFriendlyScanFailureMessage(Exception ex, string? portName = null)
    {
        Exception actual = ex.GetBaseException();
        string? selectedPortName = string.IsNullOrWhiteSpace(portName)
            ? GetSelectedPortName()
            : portName;
        if (actual is UnauthorizedAccessException &&
            !string.IsNullOrWhiteSpace(selectedPortName) &&
            ExceptionRefersToSerialPort(actual, selectedPortName))
        {
            return Tf(
                "error",
                "serial_port_in_use",
                "Serial port {0} is being used by another program. Close the other programmer or serial tool, then retry.",
                selectedPortName);
        }

        if (actual is FileNotFoundException && !string.IsNullOrWhiteSpace(selectedPortName))
        {
            return Tf(
                "error",
                "selected_port_unavailable",
                "The selected serial port {0} is no longer available. Please refresh or reconnect the programmer.",
                selectedPortName);
        }

        if (IsCartMissingOrUnresponsiveScanFailure(actual))
        {
            return T(
                "error",
                "cart_not_detected_or_unresponsive",
                "No cart was detected, or the cart did not respond. Please reseat the cart and try again.");
        }

        return string.IsNullOrWhiteSpace(actual.Message)
            ? T("error", "device_not_responding", "The current programmer device did not respond.")
            : actual.Message;
    }

    private static bool ExceptionRefersToSerialPort(Exception exception, string portName)
    {
        return string.Equals(exception.Source, "System.IO.Ports", StringComparison.OrdinalIgnoreCase) ||
               exception.Message.Contains(portName, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsCartMissingOrUnresponsiveScanFailure(Exception ex)
    {
        return ExceptionMessageMatches(ex, "error", "read_nor_id_failed", "Failed to read NOR ID.") ||
               ExceptionMessageMatches(ex, "error", "send_cfi_query_failed", "Failed to send CFI Query.") ||
               ExceptionMessageMatches(ex, "error", "read_cfi_failed", "Failed to read CFI data.");
    }

    private bool ExceptionMessageMatches(Exception ex, string section, string key, string fallback)
    {
        return string.Equals(ex.Message, T(section, key, fallback), StringComparison.Ordinal);
    }

    private async Task<ScanReadAttempt> ReadScanResultAsync(string portName, bool analyzeConfiguration = true)
    {
        ProgrammerKind programmerKind = GetRequiredSelectedProgrammerKind();
        BeggarCartMode beggarCartMode = GetSelectedBeggarCartMode();
        BurnProfileMode burnProfileMode = GetSelectedBurnProfileMode();

        return await Task.Run(() =>
        {
            WaterCartScanResult? hardware = null;
            try
            {
                using var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
                OpenProgrammerProtocol(protocol, programmerKind, initializeCartPower: true);
                if (protocol.GbLinkBooted && !ConfirmGbLinkInsertion())
                    return new ScanReadAttempt(null, ShellText("已取消插卡。", "Cartridge insertion cancelled."));
                byte[] localIdentifier = [];
                if (programmerKind == ProgrammerKind.WaterLink &&
                    burnProfileMode != BurnProfileMode.ChisFlash10)
                {
                    if (!protocol.TryReadLocalMagicId(out localIdentifier)) localIdentifier = [];
                }
                bool isChwq = WaterDeviceProtocol.IsChwqIdentifier(localIdentifier);
                WaterCartScanResult result;
                if (programmerKind == ProgrammerKind.BeggarLegacy)
                {
                    if (beggarCartMode == BeggarCartMode.Gb)
                    {
                        AppendLog(T(
                            "log",
                            "beggar_scan_mode_gb",
                            "Beggar cart mode is set to GB. Using the GBC/MAX probe."));

                        // The outer Analyze Cart action is intentionally NOR-only.
                        // MIX metadata is read by the dedicated MIX workspace
                        // command after the user selects MIX.
                        if (!WaterCartScanner.TryScanBeggarMaxGbc(protocol, AppendLog, out result, scanContent: analyzeConfiguration))
                        {
                            return new ScanReadAttempt(
                                null,
                                T(
                                    "error",
                                    "beggar_max_probe_failed",
                                    "The GBC/MAX mode probe failed. Please check the cart connection and firmware."));
                        }
                    }
                    else
                    {
                        AppendLog(T(
                            "log",
                            "beggar_scan_mode_gba",
                            "Beggar cart mode is set to GBA. Using the legacy NOR scan."));
                        result = WaterCartScanner.ScanLegacyBeggar(protocol, AppendLog,
                            scanContent: analyzeConfiguration, scanGameHeaders: !analyzeConfiguration,
                            readLocalIdentity: burnProfileMode != BurnProfileMode.ChisFlash10, onNorRead: probe => hardware = probe,
                            beforeBucketScan: probe =>
                            {
                                if (!Requires01GScanSaveBackup(probe, burnProfileMode)) return;
                                Backup01GSaveBeforeScan(protocol);
                                probe.Has01GSaveBackup = true;
                                if (protocol.BankSaveRestore is { } restore) restore.HasScanBackup = true;
                            });
                        isChwq = result.IsChwq;
                        if (result.UsesChm1Layout)
                            result.MenuConfig.Status.ExplicitSaveAreaAddress = Chm1Layout.SaveAreaOffset;
                    }
                }
                else
                {
                    result = WaterCartScanner.Scan(
                        protocol,
                        AppendLog,
                        useWaterLinkMultiNor: burnProfileMode == BurnProfileMode.WaterLinkMultiNor,
                        scanContent: analyzeConfiguration,
                        scanGameHeaders: !analyzeConfiguration && beggarCartMode == BeggarCartMode.Gba,
                        isChwq: isChwq,
                        standardWaterLinkId: WaterDeviceProtocol.GetStandardWaterLinkId(localIdentifier),
                        onNorRead: probe => hardware = probe);
                }

                result.IsChwq = isChwq;
                hardware = result;
                if (result.StandardWaterLinkId is string boardId) AppendLog(StandardWaterLinkName(boardId));
                if (isChwq) AppendLog(T("log", "chwq_detected", "CHWQ: Chimera cartridge identified."));

                // CHDR 的 SPI 槽和菜单不使用旧水线的存档选择表或背景布局。
                if (result.IsChdrDetected) return new ScanReadAttempt(result, string.Empty);

                if (!result.IsVfhram && !result.IsOfficialMaskRomDetected && analyzeConfiguration && burnProfileMode is (BurnProfileMode.Mbc5EightMiB or BurnProfileMode.GbcSixteenInOne))
                {
                    int fixedCapacity = burnProfileMode == BurnProfileMode.GbcSixteenInOne ? 0x2000000 : 0x800000;
                    if (result.IsBeggarMaxGbcMode && result.Geometry.DeviceSizeBytes == fixedCapacity)
                        result.Mbc5FixedSlotRomImage = ReadMbc5ImageFromDevice(protocol, fixedCapacity);
                }
                else if (!result.IsVfhram && !result.IsOfficialMaskRomDetected && analyzeConfiguration && !IsSingleGameOnlyGbaScan(result) && (!result.IsBeggarMaxGbcMode || IsBeggarMaxMode(burnProfileMode)) && !result.IsFcMbcxContent && !result.IsMdMbcxContent)
                {
                    PopulateSavePresenceForScan(protocol, result, programmerKind);
                    PopulateMenuBackgroundPreviewForScan(protocol, result, programmerKind);
                }
                return new ScanReadAttempt(result, string.Empty);
            }
            // 存档备份或恢复失败时，不能退回只含 NOR 信息的成功结果。
            catch (Exception ex) when (ex is GbaSaveRestoreException or ScanSaveBackupException or LegacySramRestoreException)
            {
                legacyCoverWindow.Invalidate(cancelActiveCover: false);
                return new ScanReadAttempt(null, ex.Message);
            }
            catch (Exception ex)
            {
                legacyCoverWindow.Invalidate(cancelActiveCover: false);
                if (hardware?.HasNorId == true && serialPorts.GetValueOrDefault(portName)?.Module is not GbLinkProgrammer)
                {
                    AppendLog(GetFriendlyScanFailureMessage(ex, portName));
                    return new ScanReadAttempt(hardware, string.Empty);
                }
                return new ScanReadAttempt(null, GetFriendlyScanFailureMessage(ex, portName));
            }
        });
    }

    internal static bool Requires01GScanSaveBackup(WaterCartScanResult probe, BurnProfileMode profile)
    {
        if (probe.IsSuperChis) return false;
        if (probe.IsChwq || probe.StandardWaterLinkId is not null) return false;
        if (probe.NoCartridgeDetected || (!probe.HasNorId && !probe.IsChm1 && probe.Geometry.DeviceSizeBytes <= 0))
            return false;
        if (WaterCartScanner.IsGba01GNor(probe.NorId)) return true;
        if (probe.Geometry.DeviceSizeBytes > 0 && !probe.Geometry.IsCfiWindowBlank)
            return probe.Geometry.DeviceSizeBytes == 0x08000000;
        if (probe.Geometry.IsS70Gl02GsDualDie || WaterCartScanner.ClassifyGbaNor(probe.NorId) != GbaNorCategory.Unknown)
            return false;
        // 容量未读到时，按已识别的碎片卡或用户选择的需扫描前备份 SRAM 卡型保留存档。
        return probe.IsChm1 || FindCartridge(profile)?.BackupSramBeforeScan == true;
    }

    private void Backup01GSaveBeforeScan(WaterDeviceProtocol protocol)
    {
        AppendLog(ShellText("分桶扫描前备份 1.0G 存档芯片（128 KiB）…", "Backing up the 1.0G save chip (128 KiB) before scanning ROM buckets…"));
        string path;
        try
        {
            byte[] save = ReadBeggarChipSave(protocol, 0x20000);
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChisFlashWaterClient", "GBA-01G-Save-Backups");
            Directory.CreateDirectory(folder);
            string name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{SanitizeSaveFileName(protocol.PortName)}-{Guid.NewGuid():N}";
            path = Path.Combine(folder, name + ".sav");
            string temp = Path.Combine(folder, name + ".tmp");
            try
            {
                File.WriteAllBytes(temp, save);
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex)
        {
            throw new ScanSaveBackupException(
                ShellText("1.0G 存档备份失败，已停止分桶扫描。", "The 1.0G save backup failed. ROM bucket scanning was stopped.") + " " + ex.Message, ex);
        }
        AppendLog(ShellText("1.0G 存档备份已保存到 ", "1.0G save backup saved to ") + path);
    }

    private void PopulateMenuBackgroundPreviewForScan(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        result.MenuBackgroundBitmapData = [];
        result.MenuBackgroundPaletteData = [];
        result.IsUniversalGbaMenuDetected = false;
        result.IsSimplifiedNsGbaMenuDetected = false;
        result.GbaMenuFirstScreenPreview = new GbaMenuFirstScreenPreviewInfo();

        if (result.NoCartridgeDetected || !result.MenuConfig.IsDetected)
        {
            return;
        }

        int menuAreaLength = result.MenuConfig.Status.ItemListAddress;
        if (menuAreaLength <= 0 || menuAreaLength > WaterCartScanner.BucketSizeBytes)
        {
            return;
        }

        byte[] currentMenuArea;
        try
        {
            currentMenuArea = ReadRomRangeFromDevice(protocol, programmerKind, 0, menuAreaLength);
        }
        catch
        {
            return;
        }

        result.IsUniversalGbaMenuDetected = GbaMenuRomService.SupportsCovers(currentMenuArea);
        result.IsSimplifiedNsGbaMenuDetected = GbaMenuRomService.HasSimplifiedNsMenuSignature(currentMenuArea);

        result.GbaMenuFirstScreenPreview = GbaMenuFirstScreenPreviewCodec.Decode(
            currentMenuArea,
            result.MenuConfig.Items);
        if (programmerKind == ProgrammerKind.BeggarLegacy)
            legacyCoverWindow.Finish(protocol, result);

        if (!TryResolveMenuBackgroundRegion(currentMenuArea, UsesWlMode(result), out int backgroundOffset))
        {
            return;
        }

        const int bitmapLength = BackgroundImageEncoder.Width * BackgroundImageEncoder.Height;
        const int paletteLength = 0x200;
        if (backgroundOffset < 0 ||
            backgroundOffset + bitmapLength + paletteLength > currentMenuArea.Length)
        {
            return;
        }

        result.MenuBackgroundBitmapData = currentMenuArea.AsSpan(backgroundOffset, bitmapLength).ToArray();
        result.MenuBackgroundPaletteData = currentMenuArea.AsSpan(backgroundOffset + bitmapLength, paletteLength).ToArray();
    }

    private void PopulateSavePresenceForScan(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        if (programmerKind == ProgrammerKind.WaterLink)
        {
            (Dictionary<int, bool> waterLinkPresence, Dictionary<int, string> waterLinkStatusText) =
                ReadWaterLinkSavePresence(protocol, result);
            result.WaterLinkSaveDataByEntrySlot = waterLinkPresence;
            result.WaterLinkSaveStatusTextByEntrySlot = waterLinkStatusText;
            return;
        }

        if (programmerKind != ProgrammerKind.BeggarLegacy)
        {
            return;
        }

        if (result.IsBeggarMaxGbcMode)
        {
            (Dictionary<int, bool> maxPresence, Dictionary<int, string> maxStatusText) =
                ReadBeggarMaxSavePresence(protocol, result);
            result.LegacySaveDataByEntrySlot = maxPresence;
            result.LegacySaveStatusTextByEntrySlot = maxStatusText;
            return;
        }

        BurnProfileMode detectedMode = GetDetectedBurnProfileMode(
            result,
            programmerKind,
            GetDefaultBurnProfileMode(programmerKind));

        if (UsesBatterylessPatch(detectedMode))
        {
            result.BatterylessSaveDataByEntrySlot = ReadBatterylessSavePresence(protocol, result, programmerKind);
            return;
        }

        (Dictionary<int, bool> legacyPresence, Dictionary<int, string> legacyStatusText) =
            ReadLegacyMenuSavePresence(protocol, result, programmerKind);
        result.LegacySaveDataByEntrySlot = legacyPresence;
        result.LegacySaveStatusTextByEntrySlot = legacyStatusText;
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) ReadWaterLinkSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result)
    {
        if (!TryReadWaterLinkSelectorState(protocol, out byte[] bank0CopySelect, out byte[] bank1CopySelect))
        {
            return ([], []);
        }

        return BuildWaterLinkSaveStateFromSelectors(protocol, result, bank0CopySelect, bank1CopySelect);
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) BuildWaterLinkSaveStateFromSelectors(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        byte[] bank0CopySelect,
        byte[] bank1CopySelect)
    {
        Dictionary<int, bool> map = [];
        Dictionary<int, string> textMap = [];

        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot >= 0))
        {
            string occupancyText = ReadWaterLinkSelectedSaveOccupancyText(
                protocol,
                entry.EntrySlot,
                bank0CopySelect,
                bank1CopySelect,
                out bool activeSaveHasData);
            if (!string.IsNullOrWhiteSpace(occupancyText))
            {
                textMap[entry.EntrySlot] = occupancyText;
            }

            map[entry.EntrySlot] = activeSaveHasData;
        }

        return (map, textMap);
    }

    private string ReadWaterLinkSelectedSaveOccupancyText(
        WaterDeviceProtocol protocol,
        int entrySlot,
        byte[] bank0CopySelect,
        byte[] bank1CopySelect,
        out bool hasAnyData)
    {
        hasAnyData = false;
        if (entrySlot < 0 || entrySlot >= WaterSaveSlotSummaryInfo.SlotCount)
        {
            return string.Empty;
        }

        if (!TryReadWaterLinkSelectedSaveImage(
                protocol,
                entrySlot,
                bank0CopySelect,
                bank1CopySelect,
                out byte[] saveData,
                out uint bank0Address,
                out uint bank1Address))
        {
            AppendLog(Tf(
                "log",
                "wl_save_distribution_direct_read_failed",
                "WL save distribution direct SPI read failed: slot #{0:000}, bank0=0x{1:X6}, bank1=0x{2:X6}.",
                entrySlot + 1,
                bank0Address,
                bank1Address));
            return string.Empty;
        }

        return BuildLocalSaveOccupancyText(0x20000, saveData, out hasAnyData);
    }

    private bool TryReadWaterLinkSelectedSaveImage(
        WaterDeviceProtocol protocol,
        int entrySlot,
        byte[] bank0CopySelect,
        byte[] bank1CopySelect,
        out byte[] saveData,
        out uint bank0Address,
        out uint bank1Address)
    {
        saveData = new byte[0x20000];
        uint slotBaseAddress = GetWaterLinkSaveSlotBaseAddress(entrySlot);
        bool bank0SelectB = entrySlot < bank0CopySelect.Length && bank0CopySelect[entrySlot] != 0;
        bool bank1SelectB = entrySlot < bank1CopySelect.Length && bank1CopySelect[entrySlot] != 0;
        bank0Address = slotBaseAddress + (bank0SelectB ? 0x10000u : 0x00000u);
        bank1Address = slotBaseAddress + (bank1SelectB ? 0x30000u : 0x20000u);

        byte[] bank0 = new byte[0x10000];
        byte[] bank1 = new byte[0x10000];
        if (!protocol.TryReadSpiFlashRange(bank0Address, bank0, 4096) ||
            !protocol.TryReadSpiFlashRange(bank1Address, bank1, 4096))
        {
            return false;
        }

        Buffer.BlockCopy(bank0, 0, saveData, 0, bank0.Length);
        Buffer.BlockCopy(bank1, 0, saveData, bank0.Length, bank1.Length);
        return true;
    }

    private bool TryReadWaterLinkSelectorState(
        WaterDeviceProtocol protocol,
        out byte[] bank0CopySelect,
        out byte[] bank1CopySelect)
    {
        bank0CopySelect = new byte[WaterSaveSlotSummaryInfo.SlotCount];
        bank1CopySelect = new byte[WaterSaveSlotSummaryInfo.SlotCount];
        byte[] journalBytes = new byte[0x30000];
        if (!protocol.TryReadSpiFlashRange(0x010000u, journalBytes, 4096))
        {
            AppendLog(T("log", "wl_selector_journal_direct_read_failed", "WL selector journal direct SPI read failed."));
            return false;
        }

        for (int offset = 0; offset + 16 <= journalBytes.Length; offset += 16)
        {
            uint word0 = BitConverter.ToUInt32(journalBytes, offset);
            uint word1 = BitConverter.ToUInt32(journalBytes, offset + 4);
            uint word2 = BitConverter.ToUInt32(journalBytes, offset + 8);
            uint word3 = BitConverter.ToUInt32(journalBytes, offset + 12);

            if (word0 == 0xFFFFFFFFu &&
                word1 == 0xFFFFFFFFu &&
                word2 == 0xFFFFFFFFu &&
                word3 == 0xFFFFFFFFu)
            {
                break;
            }

            if (word0 != 0x534A4E31u ||
                word2 != ~word1 ||
                (word1 & ~0x3FFu) != 0u)
            {
                continue;
            }

            int slot = (int)(word1 & 0xFFu);
            if (slot < 0 || slot >= WaterSaveSlotSummaryInfo.SlotCount)
            {
                continue;
            }

            bank0CopySelect[slot] = (byte)((word1 >> 8) & 0x1u);
            bank1CopySelect[slot] = (byte)((word1 >> 9) & 0x1u);
        }

        return true;
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) ReadLegacyMenuSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        Dictionary<int, bool> map = [];
        Dictionary<int, string> textMap = [];
        if (!result.MenuConfig.IsDetected)
        {
            return (map, textMap);
        }

        int sectorSize = result.MenuConfig.Status.SectorSize > 0
            ? result.MenuConfig.Status.SectorSize
            : result.Geometry.SectorSizeBytes;
        if (sectorSize <= 0)
        {
            return (map, textMap);
        }

        uint saveAreaBase = (uint)result.MenuConfig.Status.SaveAreaAddress;
        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot >= 0))
        {
            bool hasData = false;
            if (entry.SaveType is > 0 && entry.SaveIndex.HasValue)
            {
                uint saveAddress = saveAreaBase + (uint)(entry.SaveIndex.Value * sectorSize);
                string occupancyText = ReadSaveOccupancyText(protocol, programmerKind, saveAddress, sectorSize, out hasData);
                if (!string.IsNullOrWhiteSpace(occupancyText))
                {
                    textMap[entry.EntrySlot] = occupancyText;
                }
            }

            map[entry.EntrySlot] = hasData;
        }

        return (map, textMap);
    }

    private (Dictionary<int, bool> Presence, Dictionary<int, string> StatusText) ReadBeggarMaxSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result)
    {
        Dictionary<int, bool> map = [];
        Dictionary<int, string> textMap = [];

        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot is >= 0))
        {
            int saveLength = entry.SaveLengthBytes;
            if (saveLength <= 0)
            {
                map[entry.EntrySlot] = false;
                continue;
            }

            if (!TryReadBeggarMaxSaveOccupancy(protocol, entry, saveLength, out bool hasData, out string occupancyText))
            {
                map[entry.EntrySlot] = false;
                continue;
            }

            map[entry.EntrySlot] = hasData;
            if (!string.IsNullOrWhiteSpace(occupancyText))
            {
                textMap[entry.EntrySlot] = occupancyText;
            }
        }

        return (map, textMap);
    }

    private Dictionary<int, bool> ReadBatterylessSavePresence(
        WaterDeviceProtocol protocol,
        WaterCartScanResult result,
        ProgrammerKind programmerKind)
    {
        Dictionary<int, bool> map = [];
        foreach (WaterCartEntry entry in result.Entries.Where(entry => !entry.IsMenu && entry.EntrySlot >= 0))
        {
            bool hasData = false;
            if (TryLocateBatterylessSaveRegion(
                protocol,
                programmerKind,
                entry,
                result.Geometry.DeviceSizeBytes,
                out uint saveAddress,
                out int saveLength))
            {
                result.BatterylessSaveSizeByEntrySlot[entry.EntrySlot] = saveLength;
                if (TryIsRomRangeAllFf(protocol, programmerKind, saveAddress, saveLength, out bool isAllFf))
                {
                    hasData = !isAllFf;
                }
            }

            map[entry.EntrySlot] = hasData;
        }

        return map;
    }

    private bool TryLocateBatterylessSaveRegion(
        WaterDeviceProtocol protocol, ProgrammerKind programmerKind, WaterCartEntry entry,
        int deviceSizeBytes, out uint saveAddress, out int saveLength) =>
        TryLocateBatterylessSaveRegion(entry, deviceSizeBytes,
            (address, buffer) => TryReadRomRangeForProgrammer(protocol, programmerKind, address, buffer, Timeout.Infinite),
            out saveAddress, out saveLength);

    private static bool TryLocateBatterylessSaveRegion(
        WaterCartEntry entry, int deviceSizeBytes, Func<uint, byte[], bool> readPhysical,
        out uint saveAddress, out int saveLength)
    {
        saveAddress = 0;
        saveLength = 0;
        var buckets = entry.PhysicalBuckets;
        uint logicalSize = checked((uint)buckets.Count * WaterCartScanner.BucketSizeBytes);
        bool ReadLogical(uint address, byte[] buffer)
        {
            if ((ulong)address + (uint)buffer.Length > logicalSize) return false;
            for (int offset = 0; offset < buffer.Length;)
            {
                uint logical = address + (uint)offset;
                int bank = (int)(logical / WaterCartScanner.BucketSizeBytes);
                int within = (int)(logical % WaterCartScanner.BucketSizeBytes);
                int count = Math.Min(buffer.Length - offset, WaterCartScanner.BucketSizeBytes - within);
                uint physical = checked((uint)(buckets[bank] * WaterCartScanner.BucketSizeBytes + within));
                if ((ulong)physical + (uint)count > (ulong)deviceSizeBytes) return false;
                byte[] chunk = new byte[count];
                if (!readPhysical(physical, chunk)) return false;
                chunk.CopyTo(buffer, offset);
                offset += count;
            }
            return true;
        }

        byte[] boot = new byte[4];
        if (!ReadLogical(0, boot)) return false;
        uint searchAddress = ((BitConverter.ToUInt32(boot, 0) & 0x00FFFFFFu) + 2u) << 2;
        if (searchAddress >= logicalSize) return false;
        byte[] searchBuffer = new byte[Math.Min(0x2000u, logicalSize - searchAddress)];
        if (!ReadLogical(searchAddress, searchBuffer)) return false;
        byte[] marker = Encoding.ASCII.GetBytes("<3 from Maniac");
        for (int i = 0; i <= searchBuffer.Length - marker.Length - 2; i++)
        {
            if (!searchBuffer.AsSpan(i, marker.Length).SequenceEqual(marker)) continue;
            int payloadSize = searchBuffer[i + 0x0E] | (searchBuffer[i + 0x0F] << 8);
            if (payloadSize == 0) payloadSize = 0x414;
            uint offset = searchAddress + (uint)i + 0x10u;
            if (offset < payloadSize) continue;
            byte[] header = new byte[12];
            if (!ReadLogical(offset - (uint)payloadSize, header)) return false;
            int detectedSize = BitConverter.ToInt32(header, 8);
            // Existing payloads keep the save in one aligned NOR sector.
            if (detectedSize <= 0 || (ulong)offset + (uint)detectedSize > logicalSize ||
                offset % WaterCartScanner.BucketSizeBytes + detectedSize > WaterCartScanner.BucketSizeBytes) return false;
            saveAddress = checked((uint)buckets[(int)(offset / WaterCartScanner.BucketSizeBytes)] * WaterCartScanner.BucketSizeBytes
                + offset % WaterCartScanner.BucketSizeBytes);
            saveLength = detectedSize;
            return true;
        }
        return false;
    }

    private bool TryIsRomRangeAllFf(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount,
        out bool isAllFf)
    {
        isAllFf = false;
        int selectedBucket = -1;
        byte[] buffer = new byte[Math.Min(4096, Math.Max(1, byteCount))];

        for (int offset = 0; offset < byteCount; offset += buffer.Length)
        {
            int readLength = Math.Min(buffer.Length, byteCount - offset);
            byte[] chunk = readLength == buffer.Length ? buffer : new byte[readLength];
            if (!ReadRomRangeWithSelectedBucket(protocol, programmerKind, startAddress + (uint)offset, chunk, ref selectedBucket))
            {
                return false;
            }

            for (int i = 0; i < readLength; i++)
            {
                if (chunk[i] != 0xFF)
                {
                    isAllFf = false;
                    return true;
                }
            }
        }

        isAllFf = true;
        return true;
    }

    private bool TryReadBeggarMaxSaveOccupancy(
        WaterDeviceProtocol protocol,
        WaterCartEntry entry,
        int saveLengthBytes,
        out bool hasAnyData,
        out string occupancyText)
    {
        hasAnyData = false;
        occupancyText = string.Empty;

        if (saveLengthBytes <= 0)
        {
            return false;
        }

        if (!TryReadBeggarMaxRamImage(protocol, entry, saveLengthBytes, out byte[] saveData))
        {
            return false;
        }

        occupancyText = BuildBeggarMaxSaveOccupancyText(entry, saveLengthBytes, saveData, out hasAnyData);
        return true;
    }

    private bool TryReadBeggarMaxRamImage(
        WaterDeviceProtocol protocol,
        WaterCartEntry entry,
        int saveLengthBytes,
        out byte[] saveData)
    {
        saveData = [];
        int[] ramBankSequence = ResolveBeggarMaxPhysicalBanks(entry, saveLengthBytes);
        if (ramBankSequence.Length == 0)
        {
            return false;
        }

        if (!TrySetBeggarMaxRamEnabled(protocol, true))
        {
            return false;
        }

        try
        {
            byte[] buffer = new byte[saveLengthBytes];
            int readOffset = 0;
            int currentBank = -1;
            while (readOffset < saveLengthBytes)
            {
                int absoluteAddress = readOffset;
                int sequenceIndex = absoluteAddress >> 13;
                int bankOffset = absoluteAddress & 0x1FFF;
                int readLength = Math.Min(4096, saveLengthBytes - readOffset);
                readLength = Math.Min(readLength, 0x2000 - bankOffset);
                int ramBank = ramBankSequence[sequenceIndex];

                if (ramBank != currentBank)
                {
                    currentBank = ramBank;
                    if (!TrySwitchBeggarMaxRamBank(protocol, ramBank))
                    {
                        return false;
                    }
                }

                byte[] chunk = new byte[readLength];
                if (!protocol.TryReadGbc((uint)(0xA000 + bankOffset), chunk))
                {
                    return false;
                }

                Buffer.BlockCopy(chunk, 0, buffer, readOffset, readLength);
                readOffset += readLength;
            }

            saveData = buffer;
            return true;
        }
        finally
        {
            TrySetBeggarMaxRamEnabled(protocol, false);
        }
    }

    private static bool TrySetBeggarMaxRamEnabled(WaterDeviceProtocol protocol, bool enabled)
    {
        byte value = enabled ? (byte)0x0A : (byte)0x00;
        return protocol.TryWriteGbc(0x0000, [value]);
    }

    private static bool TrySwitchBeggarMaxRamBank(WaterDeviceProtocol protocol, int bank)
    {
        return protocol.TryWriteGbc(0x4000, [(byte)(bank & 0xFF)]);
    }

    private bool TryIsRomRangeEmptyForSaveStatus(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount,
        ref int selectedBucket,
        out bool isEmpty)
    {
        isEmpty = false;
        byte[] buffer = new byte[Math.Min(4096, Math.Max(1, byteCount))];
        bool allFf = true;
        bool all00 = true;

        for (int offset = 0; offset < byteCount; offset += buffer.Length)
        {
            int readLength = Math.Min(buffer.Length, byteCount - offset);
            byte[] chunk = readLength == buffer.Length ? buffer : new byte[readLength];
            if (!ReadRomRangeWithSelectedBucket(protocol, programmerKind, startAddress + (uint)offset, chunk, ref selectedBucket))
            {
                return false;
            }

            for (int i = 0; i < readLength; i++)
            {
                byte value = chunk[i];
                allFf &= value == 0xFF;
                all00 &= value == 0x00;
                if (!allFf && !all00)
                {
                    isEmpty = false;
                    return true;
                }
            }
        }

        isEmpty = allFf || all00;
        return true;
    }

    private static bool IsSaveStatusChunkEmpty(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty)
        {
            return true;
        }

        bool allFf = true;
        bool all00 = true;
        foreach (byte value in chunk)
        {
            allFf &= value == 0xFF;
            all00 &= value == 0x00;
            if (!allFf && !all00)
            {
                return false;
            }
        }

        return true;
    }

    private string ReadSaveOccupancyText(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        int byteCount,
        out bool hasAnyData)
    {
        hasAnyData = false;
        if (byteCount <= 0)
        {
            return string.Empty;
        }

        int chunkCount = Math.Max(1, (byteCount + SaveStatusChunkBytes - 1) / SaveStatusChunkBytes);
        bool[] occupiedChunks = new bool[chunkCount];
        int selectedBucket = -1;

        for (int chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            int offset = chunkIndex * SaveStatusChunkBytes;
            int chunkLength = Math.Min(SaveStatusChunkBytes, byteCount - offset);
            if (chunkLength <= 0)
            {
                break;
            }

            if (!TryIsRomRangeEmptyForSaveStatus(protocol, programmerKind, startAddress + (uint)offset, chunkLength, ref selectedBucket, out bool isEmpty))
            {
                hasAnyData = false;
                return string.Empty;
            }

            bool occupied = !isEmpty;
            occupiedChunks[chunkIndex] = occupied;
            hasAnyData |= occupied;
        }

        return FormatSaveOccupancyText(occupiedChunks);
    }

    private static string FormatSaveOccupancyText(IReadOnlyList<bool> occupiedChunks)
    {
        if (occupiedChunks.Count == 0)
        {
            return string.Empty;
        }

        int halfIndex = occupiedChunks.Count / 2;
        StringBuilder builder = new(occupiedChunks.Count * 3);
        for (int i = 0; i < occupiedChunks.Count; i++)
        {
            if (i > 0)
            {
                if (i == halfIndex)
                {
                    builder.Append("　｜　");
                }
                else if (i % 4 == 0)
                {
                    builder.Append('　');
                }
            }

            builder.Append(occupiedChunks[i] ? '●' : '○');
        }

        return builder.ToString();
    }

    private bool TryReadRomRangeForProgrammer(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        byte[] buffer,
        int timeoutMsPerChunk = Timeout.Infinite,
        Action<int>? onRead = null)
    {
        int selectedBucket = -1;
        return ReadRomRangeWithSelectedBucket(protocol, programmerKind, startAddress, buffer, ref selectedBucket, timeoutMsPerChunk, onRead);
    }

    private bool ReadRomRangeWithSelectedBucket(
        WaterDeviceProtocol protocol,
        ProgrammerKind programmerKind,
        uint startAddress,
        byte[] buffer,
        ref int selectedBucket,
        int timeoutMsPerChunk = Timeout.Infinite,
        Action<int>? onRead = null,
        CancellationToken cancellationToken = default)
    {
        if (programmerKind != ProgrammerKind.BeggarLegacy)
        {
            return protocol.TryReadRomRange(startAddress, buffer, 4096, timeoutMsPerChunk, onRead);
        }

        const int LegacyBeggarReadChunkBytes = 4096;
        bool directLinear = (long)startAddress + buffer.Length <= ChisFlash10Image.CapacityBytes &&
            RomRangeReader.UsesDirectLinearGbaAddressing(currentScanResult, IsGbaSingleProfile(GetSelectedBurnProfileMode()));
        int written = 0;
        while (written < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint absoluteAddress = startAddress + (uint)written;
            uint readAddress;
            int readLength;
            if (directLinear)
            {
                readAddress = absoluteAddress;
                readLength = buffer.Length - written;
            }
            else
            {
                int bucket = (int)(absoluteAddress / WaterCartScanner.BucketSizeBytes);
                int bucketOffset = (int)(absoluteAddress % WaterCartScanner.BucketSizeBytes);
                readLength = Math.Min(buffer.Length - written, WaterCartScanner.BucketSizeBytes - bucketOffset);
                if (!TrySelectLegacyBeggarBucket(protocol, bucket, ref selectedBucket, timeoutMsPerChunk))
                    return false;
                readAddress = (uint)bucketOffset;
            }

            if (protocol.GbLinkGba is { } link && (readAddress & 255) == 0 && readLength >= 256)
            {
                readLength &= ~255;
                link.DumpRange(readAddress, buffer.AsSpan(written, readLength), cancellationToken);
                written += readLength;
                onRead?.Invoke(readLength);
                continue;
            }
            readLength = Math.Min(readLength, LegacyBeggarReadChunkBytes);
            byte[] chunk = new byte[readLength];
            if (!protocol.TryReadRom(readAddress, chunk, timeoutMsPerChunk))
            {
                return false;
            }

            Buffer.BlockCopy(chunk, 0, buffer, written, readLength);
            written += readLength;
            onRead?.Invoke(readLength);
        }

        return true;
    }

    private static bool TrySelectLegacyBeggarBucket(
        WaterDeviceProtocol protocol, int bucket, ref int selectedBucket, int timeoutMs = Timeout.Infinite)
    {
        if (bucket == selectedBucket) return true;
        selectedBucket = -1;
        if (!TrySwitchLegacyBeggarBucketLocal(protocol, bucket, timeoutMs)) return false;
        selectedBucket = bucket;
        return true;
    }

    private static bool TrySwitchLegacyBeggarBucketLocal(WaterDeviceProtocol protocol, int bucket, int timeoutMs)
    {
        if (bucket < 0)
        {
            return false;
        }

        return protocol.SelectLegacyRomBucket(bucket, timeoutMs);
    }

    private string? GetSelectedPortName() => GetSelectedSerialPort()?.PortName;

    private ProgrammerKind? GetSelectedProgrammerKind() => GetSelectedSerialPort()?.Kind;

    // 卡带操作共用兼容路径，GBFlash 通过独立的 LK 传输连接。
    private static bool IsBeggarCompatibleProgrammer(ProgrammerKind? kind) =>
        kind == ProgrammerKind.BeggarLegacy;

    private bool IsBeggarCompatibleSelectedProgrammer() =>
        IsBeggarCompatibleProgrammer(GetSelectedProgrammerKind());

    private BurnProfileMode? GetUnknownBeggarGbaDefaultProfile(WaterCartScanResult result, ProgrammerKind? programmerKind)
    {
        if (programmerKind != ProgrammerKind.BeggarLegacy || GetSelectedBeggarCartMode() != BeggarCartMode.Gba ||
            result.IsChipRecognized || result.NoCartridgeDetected || result.IsBeggarMaxGbcMode || result.IsVfhram || result.IsChm1 || result.IsChwq || result.StandardWaterLinkId is not null ||
            result.Geometry.IsCfiWindowBlank || result.Geometry.DeviceSizeBytes <= 0)
            return null;

        if (GetSelectedSerialPort()?.Module?.UsesGenericGbaProfileFallback == false)
            return null;

        if (result.Geometry.DeviceSizeBytes <= 32 * 1024 * 1024)
            return BurnProfileMode.GbaSingle;

        return result.MenuConfig.IsDetected && !result.MenuConfig.Status.BatteryPresent
            ? BurnProfileMode.BeggarNoBattery
            : BurnProfileMode.BeggarFram;
    }

    private string FormatSlotListForHint(IEnumerable<int> slots)
    {
        List<int> slotList = slots
            .Distinct()
            .OrderBy(slot => slot)
            .ToList();

        return slotList.Count == 0
            ? T("value", "none", "None")
            : string.Join(", ", slotList.Select(slot => (slot + 1).ToString("000", CultureInfo.InvariantCulture)));
    }
}
