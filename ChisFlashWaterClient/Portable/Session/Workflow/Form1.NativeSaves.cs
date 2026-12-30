using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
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

    private bool UsesGbLinkNativeSave(SelectedSaveTargetInfo target) =>
        GetSelectedSerialPort()?.Module is Programmers.GbLinkProgrammer &&
        (target.IsStandaloneGbc || target.Kind == SelectedSaveStorageKind.BeggarFlash);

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
