using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private void UpdateNativeSaveCommands(bool idle, bool hasGame)
    {
        menuSave.Enabled = true;
        bool available = idle && hasGame;
        menuExportSelectedSave.Enabled = menuItemExportSave.Enabled = available || idle && SelectedEmbeddedDCardSave() is not null;
        menuImportSelectedSave.Enabled = menuItemImportSave.Enabled = available;
        menuClearSelectedSave.Enabled = menuItemClearSave.Enabled = false;
        menuExportChipSave.Visible = menuImportChipSave.Visible = menuClearChipSave.Visible = false;
        menuItemExportChipSaveContext.Visible = menuItemImportChipSaveContext.Visible = menuItemClearChipSaveContext.Visible = false;
        menuChipSaveSeparator.Visible = menuItemChipSaveSeparator.Visible = false;
    }

    private PendingRomImportItem? SelectedEmbeddedDCardSave() =>
        TryGetSelectedPendingImportItem(out var item, out _) && item?.EmbeddedDCardSave is not null ? item : null;

    private async Task<SelectedSaveTargetInfo?> ResolveSaveTransferTargetAsync(bool importing)
    {
        if (IsGbaSingleCardMode() || IsChisFlash10Mode() || IsGbcRawImageMode() || IsMbc5FixedSlotMode())
        {
            if (!EnsureSelectedPortHasActiveScan(out string reason))
            {
                ShowSaveFailure(reason);
                return null;
            }
            if (!IsBeggarCompatibleSelectedProgrammer())
            {
                ShowSaveFailure(ShellText("此卡型的原始存档读写需要盖中盖兼容烧录器。", "This save type requires a Beggar-compatible programmer."));
                return null;
            }
            if (IsGbcRawImageMode())
            {
                string port = GetSelectedPortName()!;
                SetBusy(true, ShellText("读取卡内游戏的存档规格…", "Reading save size from the cartridge…"));
                try
                {
                    return await Task.Run(() => ReadRtcSramTarget(port));
                }
                finally
                {
                    SetBusy(false, T("status", "ready", "Ready"));
                }
            }
            if (IsMbc5FixedSlotMode())
            {
                int index = SelectedMbc5Slot();
                if (index > 0 && mbc5ScannedSaveLayout is { } layout &&
                    layout.GetContent(index) is { } game && game.SaveSizeBytes > 0)
                {
                    Mbc5SlotDefinition slot = layout.GetSlot(index);
                    return CreateGbcRamSaveTarget(game.Title, slot.SaveOffsetBytes,
                        Math.Min(game.SaveSizeBytes, slot.SaveCapacityBytes),
                        Mbc5SlotName(index) + " · SRAM", standalone: !layout.HasMenu);
                }
                ShowSaveFailure(ShellText("所选槽位在卡内没有可用存档。", "The selected on-card slot has no available save."));
                return null;
            }

            if (GetHeadAreaGame() is not { } entry)
            {
                ShowSaveFailure(T("error", "save_action_requires_entry", "Please select a valid game entry first."));
                return null;
            }
            try
            {
                return ResolveGbaSingleSaveTarget(entry, GetSelectedBurnProfileMode(), appendChipSuffix: true);
            }
            catch (InvalidOperationException ex)
            {
                ShowSaveFailure(ex.Message);
                return null;
            }
        }

        if (TryResolveSelectedSaveTarget(out var target, out string failure, forImport: importing))
            return target;
        ShowSaveFailure(failure);
        return null;
    }

    private SelectedSaveTargetInfo ReadRtcSramTarget(string port)
    {
        using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, ProgrammerKind.BeggarLegacy);
        byte[] header = new byte[0x150];
        if (!protocol.TryReadGbc(0, header))
            throw new IOException(ShellText("读取卡带游戏头失败。", "Could not read the cartridge header."));
        var metadata = GameBoyRomHeaderService.Read("cartridge.gb", header.AsSpan());
        if (!metadata.HasValidNintendoLogo || !metadata.HasBattery || metadata.RamSizeCode == 0 ||
            metadata.EffectiveRamBankCount is < 1 or > 8)
            throw new InvalidOperationException(ShellText("卡内游戏头没有声明可读取的 RTC 卡 SRAM 存档。", "The on-card header does not declare accessible RTC-cartridge SRAM."));
        int length = GetGbcSramLength(metadata);
        return CreateGbcRamSaveTarget(metadata.HeaderTitle, 0, length, ShellText("SRAM（游戏存档）", "Game SRAM"), standalone: true);
    }

    private static int GetGbcSramLength(GameBoyRomMetadata metadata) =>
        metadata.RamSizeCode == 1 ? 0x800 : metadata.EffectiveRamBankCount * GameBoyRomHeaderService.RamBankSize;

    private static SelectedSaveTargetInfo CreateGbcRamSaveTarget(string title, int address, int length, string source, bool standalone) => new()
    {
        IsStandaloneGbc = standalone,
        Entry = new WaterCartEntry { HeaderGame = new DetectedNorGameInfo { Title = title } },
        Kind = SelectedSaveStorageKind.GbcPhysicalRam,
        SaveAddress = (uint)address,
        SaveLength = length,
        SourceDescription = source,
    };

    private void ShowSaveFailure(string message)
    {
        labelStatus.Text = message;
        AppendLog(message);
    }

    private bool UsesGbLinkNativeSave(SelectedSaveTargetInfo target) =>
        GetSelectedSerialPort()?.Module is Programmers.GbLinkProgrammer &&
        (target.IsStandaloneGbc || target.Kind == SelectedSaveStorageKind.BeggarFlash);

    private bool ConfirmSaveImport(string title, SelectedSaveTargetInfo target, int fileLength, int importLength)
    {
        if (UsesGbLinkNativeSave(target))
        {
            string fileSize = FormatSaveTransferSize(fileLength);
            return MessageBox.Show(this, ShellText(
                $"用 {fileSize} 的存档文件覆盖《{title}》的卡带存档？\nGB-Link 将按卡带报告的存档容量写入。文件过短会停止，超出部分会忽略。",
                $"Overwrite the save for {title} using the {fileSize} file?\nGB-Link uses the save size reported by the cartridge. Short files are rejected and extra bytes are ignored."),
                T("dialog", "import_save_title", "Import Save"), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;
        }
        string size = FormatSaveTransferSize(importLength);
        string message = ShellText(
            $"将为《{title}》写入 {size} 存档数据。\n目标位置：{target.SourceDescription}",
            $"Write {size} of save data for {title}?\nDestination: {target.SourceDescription}");
        if (fileLength > importLength)
            message += ShellText("\n文件超出目标容量，只导入前 " + size + "。", "\nThe file exceeds the target capacity. Only the first " + size + " will be imported.");
        if (target.Kind == SelectedSaveStorageKind.BeggarFlash)
            message += ShellText("\n会先擦除整片存档 FLASH。", "\nThe save FLASH chip will be erased before writing.");
        if (target.Kind == SelectedSaveStorageKind.BeggarMaxRamSlot && target.SaveLength > importLength)
            message += ShellText("\n完整槽位大小为 " + FormatSaveTransferSize(target.SaveLength) + "，尾部填充 FF。",
                "\nThe full slot is " + FormatSaveTransferSize(target.SaveLength) + ". The remainder is filled with FF.");
        if (target.Kind == SelectedSaveStorageKind.BeggarMaxRamSlot && target.Entry.UsesSharedSave)
            message += ShellText("\n写入会覆盖使用同一 SRAM 的游戏存档。", "\nWriting will overwrite saves sharing this SRAM.");
        return MessageBox.Show(this, message, T("dialog", "import_save_title", "Import Save"),
            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;
    }

    private static string FormatSaveTransferSize(int length) => length % 1024 == 0
        ? FormatKiBSize(length) : $"{length} B";

    private SelectedSaveTargetInfo MenuSaveTarget(WaterCartEntry entry, WaterCartScanResult scan,
        WaterMenuConfigInfo menu, bool importing, bool resolveActiveChip)
    {
        int index = entry.MenuItem!.Index;
        var item = menu.Items[index];
        var status = menu.Status;
        bool active = status.LastBootSaveType != 0 && status.LastBootSaveIndex != 0xff &&
            status.LastBootSaveIndex == item.SaveIndex &&
            (scan.IsChm1 || WaterMenuConfigCodec.FindLastBootItem(menu)?.Index == index);
        int saveLength = ResolveLegacySaveLengthBytes(entry);
        if (resolveActiveChip && active && !(importing && scan.IsChm1))
        {
            int chipLength = scan.IsChm1 || status.SramBankType == 1 ? 0x20000 : 0x10000;
            return new() { Entry = entry, EntrySlot = entry.EntrySlot, MenuAtSelection = scan, ResolveActiveChip = true,
                Kind = SelectedSaveStorageKind.BeggarChipRam, SaveLength = Math.Min(saveLength, chipLength),
                MaximumTransferLength = chipLength, SourceDescription = ShellText("当前 SRAM／FRAM 芯片", "Current SRAM/FRAM chip") };
        }
        int stride = status.SectorSize > 0 ? status.SectorSize : scan.Geometry.SectorSizeBytes;
        return new() { Entry = entry, EntrySlot = entry.EntrySlot, MenuAtSelection = scan, ResolveActiveChip = resolveActiveChip,
            Kind = SelectedSaveStorageKind.LegacyFlashSlot, SaveLength = saveLength, SaveSlotIndex = item.SaveIndex,
            SaveAddress = checked((uint)(status.SaveAreaAddress + (long)item.SaveIndex * stride)),
            SupportsClear = true, PendingChipArchive = scan.IsChm1 && active,
            SourceDescription = ShellText("NOR 归档 · ", "NOR archive · ") + Tf("value", "legacy_save_slot", "Legacy save slot #{0:000}", item.SaveIndex + 1) };
    }

    private SelectedSaveTargetInfo ResolveLiveMenuSave(WaterDeviceProtocol protocol, SelectedSaveTargetInfo confirmed, bool importing)
    {
        if (confirmed.MenuAtSelection is not { } scan) return confirmed;
        var menu = WaterCartScanner.ReadCurrentSaveMenu(protocol, scan);
        var expected = confirmed.Entry.MenuItem!;
        if ((uint)expected.Index >= menu.Items.Count) throw WaterMenuConfigCodec.DirectoryChanged();
        var item = menu.Items[expected.Index];
        if (item.RomOffsetBlocks != expected.RomOffsetBlocks || item.RomSizeBlocks != expected.RomSizeBlocks ||
            item.Title != expected.Title || item.HiddenKeysMask != expected.HiddenKeysMask ||
            item.SaveType != expected.SaveType || item.SaveIndex != expected.SaveIndex) throw WaterMenuConfigCodec.DirectoryChanged();

        var live = MenuSaveTarget(confirmed.Entry, scan, menu, importing, confirmed.ResolveActiveChip);
        if (live.Kind != confirmed.Kind || live.SaveAddress != confirmed.SaveAddress ||
            live.MaximumTransferLength != confirmed.MaximumTransferLength || live.PendingChipArchive != confirmed.PendingChipArchive)
            throw WaterMenuConfigCodec.DirectoryChanged();
        int saveEnd = scan.WlMapping.IsDetected ? WaterWlMappingCodec.Offset : WaterCartScanner.BucketSizeBytes;
        if (live.Kind == SelectedSaveStorageKind.LegacyFlashSlot &&
            (long)live.SaveAddress + menu.Status.SectorSize > saveEnd) throw WaterMenuConfigCodec.DirectoryChanged();
        return live;
    }

    private byte[] TransferMenuSave(string portName, ProgrammerKind kind, SelectedSaveTargetInfo selection,
        int length, byte[]? import)
    {
        var scan = selection.MenuAtSelection!;
        var protocol = new WaterDeviceProtocol(portName, ReportTransferredBytes);
        using var edit = new LegacyCoverBankWindow.Edit(legacyCoverWindow, protocol, default);
        int bucket = OpenProgrammerProtocol(protocol, kind, coverScan: scan, coverCancellation: edit.Cancellation);
        var target = ResolveLiveMenuSave(protocol, selection, importing: import is not null);
        var token = edit.Cancellation.Token;
        token.ThrowIfCancellationRequested();
        byte[] result;
        if (target.Kind == SelectedSaveStorageKind.BeggarChipRam)
        {
            string title = import is null ? T("ui", "export_save", "Export Save") : T("ui", "import_save", "Import Save");
            int totalBytes = import?.Length ?? length;
            BeginMeasuredProgress(title, totalBytes, Math.Max(1, (totalBytes + 4095) / 4096));
            try
            {
                if (import is null)
                {
                    result = ReadBeggarChipSave(protocol, length, cancellationToken: token,
                        onChunk: count => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), title));
                }
                else
                {
                    WriteBeggarChipSave(protocol, import, token,
                        onChunk: count => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), title));
                    if (protocol.BankSaveRestore is not null && import.Length > 2) bucket = 0;
                    result = import;
                }
                CompleteMeasuredProgress(title);
            }
            catch
            {
                AbortMeasuredProgress();
                throw;
            }
        }
        else if (import is null)
        {
            string title = T("ui", "export_save", "Export Save");
            BeginMeasuredProgress(title, length, Math.Max(1, (length + 4095) / 4096));
            try
            {
                result = ReadRomRangeInWindow(protocol, kind, target.SaveAddress, length, ref bucket, token,
                    onRead: count => AdvanceMeasuredProgress(count, Math.Max(1, (count + 4095) / 4096), title));
                CompleteMeasuredProgress(title);
            }
            catch
            {
                AbortMeasuredProgress();
                throw;
            }
        }
        else
        {
            int size = scan.MenuConfig.Status.SectorSize;
            byte[] sector = scan.IsChm1 ? Chm1Layout.PrepareSaveImage(import) : Enumerable.Repeat((byte)0xff, size).ToArray();
            if (!scan.IsChm1) import.AsSpan(0, Math.Min(import.Length, size)).CopyTo(sector);
            BeginMeasuredProgress(T("ui", "import_save", "Import Save"), CountRewriteSectorProgressWorkBytes(sector, scan.Geometry),
                CountRewriteSectorProgressUnits(sector));
            try
            {
                RewriteNorSectorBatch(protocol, [(target.SaveAddress, sector, T("value", "save_slot_label", "save slot"))],
                    scan.Geometry, kind, cancellationToken: token, selectedBucket: bucket);
                if (kind == ProgrammerKind.BeggarLegacy) bucket = 0;
                DiscardChm1PendingSave(protocol, scan, target, bucket);
                CompleteMeasuredProgress(T("ui", "import_save", "Import Save"));
                result = import;
            }
            catch
            {
                AbortMeasuredProgress();
                throw;
            }
        }
        if (kind == ProgrammerKind.BeggarLegacy && bucket == 0) edit.CompletedMenu = scan;
        return result;
    }

    private byte[] TransferGbcPhysicalSave(WaterDeviceProtocol protocol, uint start, int length, byte[]? importData = null, bool trackProgress = false)
    {
        // 原版按物理 SRAM bank 寻址，每次最多传输 4096 字节。
        byte[] data = importData ?? new byte[length];
        if (!TrySetBeggarMaxRamEnabled(protocol, true)) throw new IOException(protocol.DescribeLastAckFailure());
        string progressTitle = importData is null ? T("ui", "export_save", "Export Save") : T("ui", "import_save", "Import Save");
        if (trackProgress)
            BeginMeasuredProgress(progressTitle, data.Length, Math.Max(1, (data.Length + 4095) / 4096));
        try
        {
            int currentBank = -1;
            for (int offset = 0; offset < data.Length;)
            {
                uint address = start + (uint)offset;
                int bank = (int)(address >> 13);
                int bankOffset = (int)(address & 0x1FFF);
                if (currentBank != bank)
                {
                    if (!TrySwitchBeggarMaxRamBank(protocol, bank)) throw new IOException(protocol.DescribeLastAckFailure());
                    currentBank = bank;
                }
                int count = Math.Min(data.Length - offset, Math.Min(4096, 0x2000 - bankOffset));
                uint window = (uint)(0xA000 + bankOffset);
                if (importData is null)
                {
                    byte[] chunk = new byte[count];
                    if (!protocol.TryReadGbc(window, chunk)) throw new IOException(ShellText("读取 GBC 存档失败。", "Could not read the GBC save."));
                    chunk.CopyTo(data, offset);
                }
                else if (!protocol.TryWriteGbc(window, data.AsSpan(offset, count).ToArray()))
                    throw new IOException(protocol.DescribeLastAckFailure());
                offset += count;
                if (trackProgress)
                    AdvanceMeasuredProgress(count, 1, progressTitle);
            }
            if (trackProgress)
                CompleteMeasuredProgress(progressTitle);
            return data;
        }
        catch
        {
            if (trackProgress) AbortMeasuredProgress();
            throw;
        }
        finally
        {
            try { TrySwitchBeggarMaxRamBank(protocol, 0); } catch { }
            try { TrySetBeggarMaxRamEnabled(protocol, false); } catch { }
        }
    }

    private byte[] TransferGbaNativeSave(WaterDeviceProtocol protocol, SelectedSaveStorageKind kind, int length, byte[]? importData = null, bool trackProgress = false)
    {
        // 正版卡只能由独立存档计划分派，禁止从通用入口落入整片擦除或 SRAM 换页。
        if (currentScanResult is { IsOfficialMaskRomDetected: true, IsBeggarMaxGbcMode: false })
            throw new InvalidOperationException(T("client", "official_select_gba",
                "Analyze the cartridge and select its official GBA save type."));
        byte[] data = importData ?? new byte[length];
        bool flash = kind == SelectedSaveStorageKind.BeggarFlash;
        bool fram = kind == SelectedSaveStorageKind.BeggarFram;
        if (flash && protocol.GbLinkGba is { } link)
            return link.TransferSave(importData);
        string progressTitle = importData is null ? T("ui", "export_save", "Export Save") : T("ui", "import_save", "Import Save");
        if (trackProgress)
            BeginMeasuredProgress(progressTitle, data.Length, Math.Max(1, (data.Length + 4095) / 4096));
        bool flashBankSwitched = false;
        bool sramBankSwitched = false;
        void WaitMs(int ms)
        {
            if (protocol.DelayAction is { } customDelay) customDelay(ms);
            else Thread.Sleep(ms);
        }
        try
        {
            if (flash && importData is not null)
            {
                WriteFlashCommand(0xF0);
                WriteFlashCommand(0xB0);
                WriteRamByte(0, 0);
                WriteFlashCommand(0x80);
                WriteFlashCommand(0x10);
                byte[] status = new byte[1];
                var eraseTimer = System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    if (eraseTimer.ElapsedMilliseconds >= 30000)
                        throw new IOException(T("error", "flash_save_erase_timeout",
                            "Timed out waiting for save FLASH chip erase. Check the cartridge model and connection."));
                    WaitMs(200);
                    if (!protocol.TryReadRam(0, status)) throw new IOException(ShellText("读取 FLASH 擦除状态失败。", "Could not read FLASH erase status."));
                } while (status[0] != 0xFF);

                byte[] eraseProbe = new byte[16];
                if (!protocol.TryReadRam(0, eraseProbe))
                    throw new IOException(ShellText("读取 FLASH 擦除状态失败。", "Could not read FLASH erase status."));
                if (eraseProbe.AsSpan().IndexOfAnyExcept((byte)0xFF) >= 0)
                    throw new IOException(T("error", "flash_save_erase_verify_failed",
                        "Save FLASH erase verification failed: memory did not blank to 0xFF. Confirm the cartridge actually uses a FLASH save chip."));
                if (data.Length > 0x10000)
                {
                    WriteFlashCommand(0xB0);
                    WriteRamByte(0, 1);
                    flashBankSwitched = true;
                    if (!protocol.TryReadRam(0, eraseProbe))
                        throw new IOException(ShellText("读取 FLASH 擦除状态失败。", "Could not read FLASH erase status."));
                    if (eraseProbe.AsSpan().IndexOfAnyExcept((byte)0xFF) >= 0)
                        throw new IOException(T("error", "flash_save_erase_verify_failed",
                            "Save FLASH erase verification failed: memory did not blank to 0xFF. Confirm the cartridge actually uses a FLASH save chip."));
                    WriteFlashCommand(0xB0);
                    WriteRamByte(0, 0);
                    flashBankSwitched = false;
                }
            }

            for (int offset = 0; offset < data.Length; offset += 4096)
            {
                uint address = (uint)(offset & 0xFFFF);
                if (address == 0)
                {
                    byte bank = (byte)(offset >> 16);
                    if (flash)
                    {
                        WriteFlashCommand(0xB0);
                        WriteRamByte(0, bank);
                        if (bank != 0) flashBankSwitched = true;
                    }
                    else if (!protocol.TryWriteRom(0x800000, BitConverter.GetBytes((ushort)bank)))
                        throw new IOException(protocol.DescribeLastAckFailure());
                    else if (bank != 0)
                        sramBankSwitched = true;
                }
                int count = Math.Min(4096, data.Length - offset);
                if (importData is null)
                {
                    byte[] chunk = new byte[count];
                    if (!(fram ? protocol.TryReadFramSave(address, chunk) : protocol.TryReadRam(address, chunk)))
                        throw new IOException(ShellText("读取 GBA 存档失败。", "Could not read the GBA save."));
                    chunk.CopyTo(data, offset);
                }
                else
                {
                    protocol.MarkWriteActivity();
                    byte[] chunk = data.AsSpan(offset, count).ToArray();
                    bool written = flash ? protocol.TryProgramFlashSave(address, chunk)
                        : fram ? protocol.TryWriteFramSave(address, chunk) : protocol.TryWriteRam(address, chunk);
                    if (!written) throw new IOException(protocol.DescribeLastAckFailure());
                }
                if (trackProgress)
                    AdvanceMeasuredProgress(count, 1, progressTitle);
            }
            if (flash && importData is not null)
            {
                for (int offset = 0; offset < data.Length; offset += 4096)
                {
                    uint address = (uint)(offset & 0xFFFF);
                    if (address == 0)
                    {
                        byte bank = (byte)(offset >> 16);
                        WriteFlashCommand(0xB0);
                        WriteRamByte(0, bank);
                        if (bank != 0) flashBankSwitched = true;
                    }
                    int count = Math.Min(4096, data.Length - offset);
                    byte[] verifyChunk = new byte[count];
                    if (!protocol.TryReadRam(address, verifyChunk))
                        throw new IOException(ShellText("读取 GBA 存档失败。", "Could not read the GBA save."));
                    var expectedSpan = data.AsSpan(offset, count);
                    for (int i = 0; i < count; i++)
                    {
                        if (verifyChunk[i] != expectedSpan[i])
                            throw new IOException(Tf("error", "flash_save_write_verify_failed",
                                "Save FLASH verification failed at 0x{0:X5} (expected 0x{1:X2}, read 0x{2:X2}).",
                                offset + i, expectedSpan[i], verifyChunk[i]));
                    }
                }
            }
            if (trackProgress)
                CompleteMeasuredProgress(progressTitle);
            return data;
        }
        catch
        {
            if (trackProgress) AbortMeasuredProgress();
            throw;
        }
        finally
        {
            // 128 KiB 存档读写结束时切回 Bank 0，避免不拔卡连续操作串读到 Bank 1。
            if (flashBankSwitched)
            {
                try
                {
                    WriteFlashCommand(0xB0);
                    WriteRamByte(0, 0);
                }
                catch
                {
                    // 不覆盖主流程异常或读回结果。
                }
            }
            if (sramBankSwitched)
            {
                try
                {
                    protocol.TryWriteRom(0x800000, BitConverter.GetBytes((ushort)0));
                }
                catch
                {
                    // 不覆盖主流程异常或读回结果。
                }
            }
        }

        void WriteFlashCommand(byte command)
        {
            WriteRamByte(0x5555, 0xAA);
            WriteRamByte(0x2AAA, 0x55);
            WriteRamByte(0x5555, command);
        }

        void WriteRamByte(uint address, byte value)
        {
            if (!protocol.TryWriteRam(address, [value])) throw new IOException(protocol.DescribeLastAckFailure());
        }
    }
}
