using System.Text.Json;
using ChisFlashWaterClient.Programmers;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private string RequirePort()
    {
        if (!EnsureSelectedPortHasActiveScan(out string reason)) throw new InvalidOperationException(reason);
        return PortName!;
    }

    private WaterCartScanResult WritableScan()
    {
        EnsureWritableGbaRom();
        if (!EnsureCurrentScanIsWritable(out string reason)) throw new InvalidOperationException(reason);
        return currentScanResult!;
    }

    private FcCardSnapshot RequireMix() => mixSnapshot ?? throw new InvalidOperationException(
        ShellText("请在 MIX 模式下分析配置。", "Analyze configuration in MIX mode first."));

    private IReadOnlyList<FcGame> LoadMix(IReadOnlyList<FcGame> games, CancellationToken token)
    {
        if (games.All(g => g.HasRomData)) return games;
        var expected = RequireMix();
        using var io = new FcIo(this, RequirePort(), token);
        return FcCardEngine.LoadGames(io, expected, games, token, MixProgress);
    }

    internal string GameExtension(int index) => IsMix ? mixGames[index].Platform.ToLowerInvariant() switch
    {
        "snes" => "sfc", "md" => "md", _ => "nes",
    } : ImageExtension;

    internal bool NeedsReadSize(int index) => !IsGb && !IsSuperChisSession && index >= 0 && index < workspaceRows.Count &&
        workspaceRows[index] is { PendingItem: null, CartEntry: { } entry } && KnownGbaSourceLength(entry) == 0 && !AutomaticGbLinkRead;

    internal bool AutomaticGbLinkRead => Module is GbLinkProgrammer && currentScanResult is { } scan &&
        WaterCartScanner.IsSingleGameGbaNor(scan.NorId);

    internal byte[] ReadHead(int bytes)
    {
        var head = GetSingleGameAtRisk() ?? throw new InvalidOperationException("No GBA game.");
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes);
        var kind = GetRequiredSelectedProgrammerKind();
        OpenProgrammerProtocol(protocol, kind);
        if (AutomaticGbLinkRead && protocol.GbLinkGba is { } link) return link.DumpRom();
        if (head.FoundInMenuConfig || head.FoundInWlMapping) return ReadMappedGbaRomFromDevice(protocol, kind, head);
        return ReadLinearRomRangeFromDevice(protocol, kind, head.StartAddress, bytes, head.Title);
    }

    internal void AcknowledgeHead() => overwriteConfirmed = true;

    internal byte[] ReadGame(int index, CancellationToken token, bool prepare = false, int? size = null)
    {
        token.ThrowIfCancellationRequested();
        if (IsFlashGbxSession)
            return flashGbxDraftRom is not null && !prepare ? flashGbxDraftRom : ExportFlashGbxRom(size, token);
        if (IsMix)
        {
            if ((uint)index >= (uint)mixGames.Count)
                throw new InvalidOperationException(T("client", "desk_select_game_first", "Select a game first."));
            return LoadMix([mixGames[index]], token).Single().Data;
        }
        if (IsFixed)
        {
            if (index == -1) return ExportFixedMenuSlot().Data;
            if (index < 0 || index + 1 >= ActiveMbc5Layout.NumberOfSlots || ActiveMbc5Layout.GetContent(index + 1) is not { } fixedGame)
                throw new InvalidOperationException(T("client", "desk_select_game_first", "Select a game first."));
            return fixedGame.Data.ToArray();
        }
        if (IsSuperChisSession && index == -1)
            return ExportSuperChisFirmware(token);
        if ((uint)index >= (uint)workspaceRows.Count)
            throw new InvalidOperationException(T("client", "desk_select_game_first", "Select a game first."));
        var row = workspaceRows[index];
        if (row.PendingItem is { } item)
        {
            var bytes = File.ReadAllBytes(item.FilePath);
            if (!prepare) return bytes;
            if (!IsGb)
            {
                var patch = BuildPendingRomPreparation(item, bytes, currentScanResult, Profile, item.ApplyWaitcntPatch, token);
                bytes = patch.PatchedRomTask?.GetAwaiter().GetResult() ?? bytes;
                EnsureReplacementRomFits(item, bytes.Length);
                bytes = ChisFlash10Image.Build(bytes);
            }
            if (GetRomHeaderTitleDraft(item) is { } title)
            {
                if (IsGb) GameBoyRomHeaderService.WriteFixedSlotRomTitle(bytes, title);
                else GbaRomHeaderTitle.Write(bytes, title);
            }
            return bytes;
        }
        if (IsSuperChisSession)
        {
            if (index == -1) return ExportSuperChisFirmware(token);
            if (workspaceRows[index].CartEntry is { } scEntry)
                return ExportSuperChisGameRom(scEntry, size, token);
        }
        if (IsMtpSession)
        {
            var (mtp, game) = MtpGame(index);
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            var data = MtpCartridgeSession.ExportRom(client, mtp.MtpObjectMap[game.EntrySlot],
                MtpProgress(game.AllocatedSizeBytesOverride), token);
            CompleteMeasuredProgress();
            return data;
        }
        selectedEntry = row.CartEntry;
        if (AutomaticGbLinkRead && !IsGb && selectedEntry?.StartAddress == 0) return ReadHead(0);
        if (!TryResolveSelectedRomExportTarget(out var target, out string error) || target is null)
            throw new InvalidOperationException(error);
        if (NeedsReadSize(index))
        {
            if (size is null) throw new InvalidOperationException(ShellText("请指定读取长度。", "Choose a ROM read length."));
            target = new SelectedRomExportTargetInfo
            {
                Entry = selectedEntry!, StartAddress = selectedEntry!.StartAddress, ReadLength = size.Value,
                ExportLength = size.Value, SourceDescription = selectedEntry.Title,
            };
        }
        return ExportSelectedRomFromDevice(RequirePort(), GetRequiredSelectedProgrammerKind(), target);
    }

    private SelectedSaveTargetInfo SaveTarget(int index, bool importing)
    {
        string name = RequirePort();
        if (IsOfficialGba)
        {
            var plan = OfficialGbaSavePlan.Create(currentScanResult!, Profile.ToString());
            if ((uint)index >= workspaceRows.Count || workspaceRows[index].IsPending ||
                workspaceRows[index].CartEntry is not { StartBucket: 0 } game)
                throw new InvalidOperationException(ShellText("请选择卡内游戏。", "Select an installed game."));
            return new SelectedSaveTargetInfo
            {
                Entry = game, Kind = SelectedSaveStorageKind.OfficialGba, OfficialGba = plan,
                SourceDescription = plan.Io.ChipStorageLabel ?? plan.Io.Strategy.ToString(),
            };
        }
        if (IsOfficialGbc)
        {
            var plan = OfficialGbcSavePlan.Create(currentScanResult!, Profile.ToString());
            if ((uint)index >= workspaceRows.Count || workspaceRows[index].IsPending ||
                workspaceRows[index].CartEntry is not { } game)
                throw new InvalidOperationException(ShellText("请选择卡内游戏。", "Select an installed game."));
            return new SelectedSaveTargetInfo
            {
                Entry = game, Kind = SelectedSaveStorageKind.OfficialGbc, OfficialGbc = plan,
                SourceDescription = plan.Io.ChipStorageLabel ?? plan.Mapper.ToString(),
            };
        }
        if (IsRtc) return ReadRtcSramTarget(name);
        if (IsFixed)
        {
            int slot = index + 1;
            var layout = mbc5ScannedSaveLayout;
            if (layout is null || layout.GetContent(slot) is not { SaveSizeBytes: > 0 } game ||
                !ReferenceEquals(ActiveMbc5Layout.GetContent(slot), game))
                throw new InvalidOperationException(ShellText("请选择卡内有存档的槽位。", "Select an installed slot with save memory."));
            var definition = layout.GetSlot(slot);
            return CreateGbcRamSaveTarget(game.Title, definition.SaveOffsetBytes, Math.Min(game.SaveSizeBytes, definition.SaveCapacityBytes),
                $"SRAM · {slot}", !layout.HasMenu);
        }
        selectedEntry = workspaceRows[index].CartEntry;
        if (selectedEntry is null || workspaceRows[index].IsPending)
            throw new InvalidOperationException(ShellText("请选择卡内游戏。", "Select an installed game."));
        if (!IsGb && !HasScannedGbaMulticart() && selectedEntry.StartBucket == 0 && Module?.Workflow == ProgrammerWorkflow.BeggarCompatible)
            return ResolveGbaSingleSaveTarget(selectedEntry, Profile, appendChipSuffix: false);
        if (!TryResolveSelectedSaveTarget(out var target, out string reason, importing) || target is null)
            throw new InvalidOperationException(reason);
        return target;
    }

    internal bool HasEmbeddedDCardSave(int index) =>
        !IsFixed && !IsMix && !IsGb && index >= 0 && index < workspaceRows.Count &&
        workspaceRows[index].PendingItem?.EmbeddedDCardSave is { Length: > 0 };

    internal sealed record SaveExportLengthChoice(string Label, int? Bytes);

    internal IReadOnlyList<SaveExportLengthChoice> GetExportSaveLengthChoices(int index)
    {
        if (IsFlashGbxSession)
            return GetFlashGbxExportSaveLengthChoices();
        if (IsSuperChisSession)
            return [new(Tf("dialog", "export_save_size_auto", "Auto ({0})", FormatKiBSize(SuperChisLayout.FramCapacityBytes)), null),
                    new(FormatKiBSize(0x8000), 0x8000),
                    new(FormatKiBSize(0x10000), 0x10000),
                    new(FormatKiBSize(0x20000), 0x20000)];
        if (IsMtpSession || IsMix || index < 0 || index >= workspaceRows.Count || workspaceRows[index].IsPending)
            return [];
        if (OfficialMbc7)
            return [new("256 B (2K)", 256), new("512 B (4K)", 512)];
        if (IsGb)
            return [];
        if (OfficialEeprom && Scan?.DetectedGbaEepromBytes is null)
            return [new(T("dialog", "export_save_size_auto_plain", ShellText("自动", "Automatic")), null), new("512 B", 512), new("8 KiB", 8192)];
        if (IsOfficialGba || IsOfficialGbc)
            return [];

        var target = SaveTarget(index, false);
        if (UsesGbLinkNativeSave(target))
            return [];
        int limit = GetSelectedSaveMaximumExportBytes(target, currentScanResult!);
        int autoBytes = GetSelectedSaveAutomaticExportBytes(target, limit);
        var choices = new List<SaveExportLengthChoice>
        {
            new(Tf("dialog", "export_save_size_auto", "Auto ({0})", FormatKiBSize(autoBytes)), null),
        };
        int[] candidateSizes = Profile == BurnProfileMode.ChisFlash10
            ? [0x200, 0x2000, 0x8000, 0x10000, 0x20000]
            : [0x2000, 0x8000, 0x10000, 0x20000];
        foreach (int size in candidateSizes)
        {
            if (size <= limit && (target.Kind != SelectedSaveStorageKind.BeggarFlash || size >= 0x10000))
                choices.Add(new(FormatSaveTransferSize(size), size));
        }
        return choices;
    }

    internal byte[] ExportSave(int index, int? requestedBytes, CancellationToken token)
    {
        if (IsFlashGbxSession) return ExportFlashGbxSave(requestedBytes, token);
        // P1-09: D 卡内嵌存档为纯离线导出，优先于 MTP / 硬件路径返回。
        if (HasEmbeddedDCardSave(index)) return workspaceRows[index].PendingItem!.EmbeddedDCardSave!;
        if (IsSuperChisSession) return ExportSuperChisFram(requestedBytes, token);
        if (IsMtpSession)
        {
            var (mtp, game) = MtpGame(index);
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            var result = MtpCartridgeSession.ExportSave(client, game.Title, MtpProgress(game.SaveLengthBytesOverride), token);
            CompleteMeasuredProgress();
            return result;
        }
        if (IsMix)
        {
            var expected = RequireMix();
            using var io = new FcIo(this, RequirePort(), token);
            return JsonSerializer.SerializeToUtf8Bytes(FcCardEngine.ExportSaves(io, expected, token, MixProgress));
        }
        var target = SaveTarget(index, false);
        if (target.OfficialGba is { } plan)
        {
            if (requestedBytes.HasValue) plan.CheckSize(requestedBytes.Value);
            token.ThrowIfCancellationRequested();
            return ExportSelectedSaveFromDevice(RequirePort(), GetRequiredSelectedProgrammerKind(), target, requestedBytes ?? 0);
        }
        if (target.OfficialGbc is { } gbcPlan)
        {
            int exportLen = gbcPlan.ResolveExportLength(requestedBytes);
            token.ThrowIfCancellationRequested();
            return ExportSelectedSaveFromDevice(RequirePort(), GetRequiredSelectedProgrammerKind(), target, exportLen);
        }
        int limit = GetSelectedSaveMaximumExportBytes(target, currentScanResult!);
        int length = requestedBytes ?? GetSelectedSaveAutomaticExportBytes(target, limit);
        if (length <= 0 || length > limit || target.Kind == SelectedSaveStorageKind.BeggarFlash && length < 65536)
            throw new InvalidDataException(ShellText($"存档长度无效，最大 {limit} 字节。", $"Invalid save length. Maximum {limit} bytes."));
        return ExportSelectedSaveFromDevice(RequirePort(), GetRequiredSelectedProgrammerKind(), target, length);
    }

    internal void ImportSave(int index, string path, CancellationToken token)
    {
        if (IsFlashGbxSession) { ImportFlashGbxSave(path, token); return; }
        if (IsSuperChisSession) { ImportSuperChisFram(path, token); return; }
        if (IsMtpSession)
        {
            var (mtp, game) = MtpGame(index);
            byte[] bytes = File.ReadAllBytes(path);
            MtpCartridgeSession.ValidateSave(bytes);
            if (!Confirm(MtpCartridgeSession.Text("mtp_overwrite", game.Title, Path.GetFileName(path))))
                throw new OperationCanceledException();
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            try
            {
                string id = MtpCartridgeSession.ImportSave(client, game.Title, bytes, MtpProgress(bytes.Length), token);
                MtpCartridgeSession.SetSave(mtp, game, id, MtpCartridgeSession.SaveSize(bytes));
                CompleteMeasuredProgress();
            }
            catch (IOException)
            {
                MtpCartridgeSession.SetSave(mtp, game, null, 0);
                mtp.WaterLinkSaveDataByEntrySlot.Remove(game.EntrySlot);
                mtp.WaterLinkSaveStatusTextByEntrySlot[game.EntrySlot] = T("client", "id_unknown", "Unknown");
                throw;
            }
            return;
        }
        string name = RequirePort();
        EnsureWritableSaveTargetPreconditions();
        byte[] source = File.ReadAllBytes(path);
        if (source.Length == 0) throw new InvalidDataException(ShellText("存档为空。", "Empty save file."));
        if (IsMix)
        {
            var expected = RequireMix();
            var saves = JsonSerializer.Deserialize<List<GameLibraryDirectory.SaveImage>>(source) ?? throw new InvalidDataException("MIX JSON");
            if (!Confirm($"{name} · {Path.GetFileName(path)}\n" + ShellText($"将覆盖 MIX 中匹配的 {saves.Count} 份存档。", $"Restore {saves.Count} matching MIX saves?")))
                throw new OperationCanceledException();
            using var io = new FcIo(this, name, token);
            io.EnsureNorPresent();
            FcCardEngine.ImportSaves(io, expected, saves, token, MixProgress);
            return;
        }
        var target = SaveTarget(index, true);
        byte[] rawSource;
        GbaRtcFooter? gbaRtc = null;
        Mbc3RtcFooter? mbc3Rtc = null;
        byte[]? extraGbcRtcFooter = null;
        bool hasRtcFooter = target.OfficialGbc is { } gbcImportPlan
            ? gbcImportPlan.TrySplitRtcFooter(source, out rawSource, out mbc3Rtc, out extraGbcRtcFooter)
            : SplitRtcSaveForImport(target, source, out rawSource, out gbaRtc, out mbc3Rtc);
        bool native = UsesGbLinkNativeSave(target);
        target.OfficialGba?.CheckSize(rawSource.Length);
        target.OfficialGbc?.CheckSize(rawSource.Length);
        int length = native || target.OfficialGba is not null || target.OfficialGbc is not null ? rawSource.Length :
            Math.Min(rawSource.Length, GetSelectedSaveImportCapacityBytes(target, currentScanResult!));
        if (length <= 0 || !native && target.Kind == SelectedSaveStorageKind.BeggarFlash)
        {
            var activeSaveIo = GetActiveSaveIo();
            bool valid = length > 0 && (activeSaveIo is { UsesFlashSaveProtocol: true }
                ? activeSaveIo.ValidateImportLength(length, native).IsValid
                : length is 65536 or 131072);
            if (!valid)
                throw new InvalidDataException(ShellText("FLASH 存档须为 64 或 128 KiB。", "FLASH saves must be 64 or 128 KiB."));
        }
        string confirmText = BuildSaveImportConfirmation(name, path, target, source.Length, rawSource.Length, length);
        if (hasRtcFooter)
        {
            string label = gbaRtc.HasValue
                ? T("client", "rtc_footer_gba_label", "GBA 16 B")
                : target.OfficialGbc?.RtcKind == OfficialGbcRtcKind.Huc3
                    ? T("client", "rtc_footer_huc3_label", "HuC-3 12 B")
                    : target.OfficialGbc?.RtcKind == OfficialGbcRtcKind.Tama5
                        ? T("client", "rtc_footer_tama5_label", "TAMA5 40 B")
                        : T("client", "rtc_footer_mbc3_label", "MBC3 48/44 B");
            string prompt = Tf("client", "rtc_import_prompt_body",
                "This save includes an RTC clock footer ({0}).\n\nSync the cartridge clock using elapsed time?", label);
            if (!Confirm(confirmText)) throw new OperationCanceledException();
            bool? syncChoice = ConfirmRtcSync is not null ? ConfirmRtcSync(prompt) : true;
            if (syncChoice is null) throw new OperationCanceledException();
            if (syncChoice == false)
            {
                gbaRtc = null;
                mbc3Rtc = null;
                extraGbcRtcFooter = null;
                Log(T("client", "rtc_import_skip_log", "Skipped RTC clock sync as requested; wrote raw save only."));
            }
        }
        else if (!Confirm(confirmText)) throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        var data = rawSource[..length];
        ImportSelectedSaveToDevice(name, GetRequiredSelectedProgrammerKind(), currentScanResult!, target, data, gbaRtc, mbc3Rtc, extraGbcRtcFooter);
        UpdateLocalSaveStateAfterImport(target, data);
    }

    internal void ClearSave(int index)
    {
        if (IsFlashGbxSession) { ClearFlashGbxSave(default); return; }
        if (IsSuperChisSession) { ClearSuperChisFram(default); return; }
        if (IsMtpSession)
        {
            var (mtp, game) = MtpGame(index);
            if (!Confirm(MtpCartridgeSession.Text("mtp_clear", game.Title))) throw new OperationCanceledException();
            using var client = MtpDeviceDiscovery.Open(mtp.MtpDeviceId!);
            MtpCartridgeSession.ClearSave(client, game.Title);
            MtpCartridgeSession.SetSave(mtp, game, null, 0);
            return;
        }
        EnsureWritableGbaRom();
        EnsureWritableSaveTargetPreconditions();
        string name = RequirePort();
        if (IsMix || IsRtc || IsFixed || workspaceRows[index].IsPending)
            throw new InvalidOperationException(ShellText("请选择卡内合卡游戏。", "Select an installed multicart game."));
        selectedEntry = workspaceRows[index].CartEntry;
        if (IsActiveSaveArchiveEntry(selectedEntry))
            throw new InvalidOperationException(T("client", "save_clear_active_chip_blocked",
                "This game is currently active on the SRAM/FRAM chip. Use Clear Current Chip Save instead of clearing the NOR archive slot."));
        if (!TryResolveSelectedSaveTarget(out var target, out string reason, resolveActiveChip: false) || target is null)
            throw new InvalidOperationException(reason);
        if (!target.SupportsClear) throw new InvalidOperationException(T("error", "clear_save_unsupported", "Cannot clear this save."));
        if (!Confirm(BuildSaveClearConfirmation(name, target)))
            throw new OperationCanceledException();
        ClearSelectedSaveOnDevice(name, GetRequiredSelectedProgrammerKind(), currentScanResult!, target);
        UpdateLocalSaveStateAfterClear(target);
    }

    internal (string Title, byte[] Data) ExportChipSave(CancellationToken token)
    {
        if (IsSuperChisSession) return ("SuperChis FRAM", ExportSuperChisFram(SuperChisLayout.FramCapacityBytes, token));
        if (!TryResolveChipSaveExportTarget(out var entry, out int saveSizeBytes, out string reason) || entry is null)
            throw new InvalidOperationException(reason);
        string name = RequirePort();
        token.ThrowIfCancellationRequested();
        var scan = currentScanResult!;
        var target = MenuSaveTarget(entry, scan, scan.MenuConfig, importing: false, resolveActiveChip: true);
        string title = FormatSaveEntryTitle(entry);
        AppendLog(Tf("log", "export_chip_save_start", "Start exporting the current chip save for {0}. Size={1}.",
            title, FormatKiBSize(saveSizeBytes)));
        byte[] data = ExportSelectedSaveFromDevice(name, ProgrammerKind.BeggarLegacy, target, saveSizeBytes);
        return (title, data);
    }

    internal string ImportChipSave(string path, CancellationToken token)
    {
        if (IsSuperChisSession) { ImportSuperChisFram(path, token); return "SuperChis FRAM"; }
        EnsureWritableGbaRom();
        EnsureWritableSaveTargetPreconditions();
        if (!TryResolveChipSaveExportTarget(out var entry, out int saveSizeBytes, out string reason) || entry is null)
            throw new InvalidOperationException(reason);
        string name = RequirePort();
        byte[] source = File.ReadAllBytes(path);
        if (source.Length <= 0)
            throw new InvalidDataException(T("log", "import_chip_save_empty", "The selected save file is empty."));

        int bytesToWrite = Math.Min(source.Length, saveSizeBytes);
        byte[] importData = source.AsSpan(0, bytesToWrite).ToArray();
        var scan = currentScanResult!;
        var target = MenuSaveTarget(entry, scan, scan.MenuConfig, importing: true, resolveActiveChip: true);
        if (!Confirm(BuildSaveImportConfirmation(name, path, target, source.Length, source.Length, bytesToWrite)))
            throw new OperationCanceledException();

        token.ThrowIfCancellationRequested();
        string title = FormatSaveEntryTitle(entry);
        AppendLog(Tf("log", "import_chip_save_start",
            "Start importing chip save for {0}. File={1}, write size={2}.",
            title, path, FormatKiBSize(importData.Length)));
        ImportSelectedSaveToDevice(name, ProgrammerKind.BeggarLegacy, scan, target, importData);
        if (currentScanResult is not null && entry.EntrySlot >= 0)
        {
            currentScanResult.LegacySaveDataByEntrySlot[entry.EntrySlot] = importData.Any(value => value != 0xFF);
            currentScanResult.LegacySaveStatusTextByEntrySlot.Remove(entry.EntrySlot);
        }
        AppendLog(Tf("log", "import_chip_save_done", "Chip save imported successfully: {0}", path));
        return title;
    }

    internal string ClearChipSave(CancellationToken token)
    {
        if (IsSuperChisSession) { ClearSuperChisFram(token); return "SuperChis FRAM"; }
        EnsureWritableGbaRom();
        EnsureWritableSaveTargetPreconditions();
        if (!TryResolveChipSaveExportTarget(out var entry, out int saveSizeBytes, out string reason) || entry is null)
            throw new InvalidOperationException(reason);
        string name = RequirePort();
        string title = FormatSaveEntryTitle(entry);
        string confirm = NormalizeDialogText(Tf("dialog", "clear_chip_save_confirm_message",
            "Clear the current chip save for {0}?\n\nThis will write 0x00 across the current SRAM/FRAM chip area ({1}).\nMenu save slots and ROM data will not be touched.\n\nDo you want to continue?",
            title, FormatKiBSize(saveSizeBytes)));
        if (!Confirm($"{name} · {title}\n{confirm}"))
            throw new OperationCanceledException();

        token.ThrowIfCancellationRequested();
        AppendLog(Tf("log", "clear_chip_save_start",
            "Start clearing the current chip save for {0}. Size={1}.",
            title, FormatKiBSize(saveSizeBytes)));
        var scan = currentScanResult!;
        var target = MenuSaveTarget(entry, scan, scan.MenuConfig, importing: true, resolveActiveChip: true);
        ImportSelectedSaveToDevice(name, ProgrammerKind.BeggarLegacy, scan, target, new byte[saveSizeBytes]);
        if (currentScanResult is not null && entry.EntrySlot >= 0)
        {
            currentScanResult.LegacySaveDataByEntrySlot[entry.EntrySlot] = false;
            currentScanResult.LegacySaveStatusTextByEntrySlot.Remove(entry.EntrySlot);
        }
        AppendLog(T("log", "clear_chip_save_done", "Chip save cleared successfully."));
        return title;
    }

    internal FcGame ReadNesConfiguration(int index)
    {
        if (!IsMix || !mixGames[index].IsNes) throw new InvalidOperationException(ShellText("请选择 NES 游戏。", "Select an NES game."));
        return LoadMix([mixGames[index]], default).Single();
    }

    internal void SetNesConfiguration(int index, FcGame game, NesRomInfo info)
    {
        NesConfiguration.Validate(game, info);
        game.Info = info;
        mixGames[index] = game;
        RecalculateChangedState();
    }

    internal GbaRtcFooter? ReadGbaRtcFromCart()
    {
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
        return CartridgeRtcProtocol.ReadGbaRtc(protocol);
    }

    /// <summary>在单次串口会话中连续读取两次 GBA S3511 时间并自动测算当前虚拟时钟倍速（不修改固件）。</summary>
    internal (GbaRtcFooter? Latest, double? MeasuredSpeed, double ElapsedSeconds) ReadAndMeasureGbaRtcFromCart(
        Action<GbaRtcFooter>? onFirstSample = null,
        int sampleDelayMs = 2000,
        CancellationToken ct = default)
    {
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = ct };
        OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
        var first = CartridgeRtcProtocol.ReadGbaRtc(protocol);
        if (first is null) return (null, null, 0);
        onFirstSample?.Invoke(first.Value);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (ct.WaitHandle.WaitOne(Math.Max(500, sampleDelayMs)))
            throw new OperationCanceledException(ct);
        var second = CartridgeRtcProtocol.ReadGbaRtc(protocol);
        sw.Stop();
        if (second is null) return (first, null, sw.Elapsed.TotalSeconds);
        double? speed = CartridgeRtcProtocol.ComputeMeasuredSpeed(first.Value, second.Value, sw.Elapsed.TotalSeconds);
        return (second, speed, sw.Elapsed.TotalSeconds);
    }

    internal void WriteGbaRtcToCart(GbaRtcFooter footer)
    {
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
        CartridgeRtcProtocol.WriteGbaRtc(protocol, footer);
    }

    internal Mbc3RtcFooter ReadMbc3RtcFromCart()
    {
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
        return CartridgeRtcProtocol.ReadMbc3Rtc(protocol);
    }

    internal void WriteMbc3RtcToCart(Mbc3RtcFooter footer)
    {
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes);
        OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
        CartridgeRtcProtocol.WriteMbc3Rtc(protocol, footer);
    }

    internal WaterDeviceProtocol OpenSensorSession()
    {
        var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes);
        try
        {
            OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
            return protocol;
        }
        catch
        {
            protocol.Dispose();
            throw;
        }
    }

    internal bool UsesOfficialGbaGpioGyro => Profile == BurnProfileMode.OfficialGbaGyroRumble;

    internal bool SupportsLiveGyroPreviewCard
    {
        get
        {
            if (!HasCartResponse || PortName is null || Module is null) return false;
            var bundle = CartridgeModuleResolver.ResolveByLegacyMode(Profile.ToString());
            return bundle is { Nor.IsSingleGame: true, Gpio.Gyro: CartridgeGyroKind.Present } &&
                   bundle.Entry.Id is "gba.official.gyro-rumble" or "chisflash.1.2v" or "chisflash.1.2l" or "gba.official.tilt";
        }
    }

    internal GyroSample ReadGyroSampleFromCart()
    {
        using var protocol = OpenSensorSession();
        return CartridgeGyroProtocol.ReadGyro(protocol);
    }

    internal TiltSample ReadTiltSampleFromCart()
    {
        using var protocol = OpenSensorSession();
        return CartridgeGyroProtocol.ReadTilt(protocol);
    }

    internal OfficialGbaGyroSample ReadOfficialGbaGyroFromCart(
        ushort zeroCenter = OfficialGbaGyroSample.DefaultZeroCenter)
    {
        using var protocol = OpenSensorSession();
        return CartridgeGyroProtocol.ReadOfficialGbaGyro(protocol, zeroCenter);
    }

    internal void PulseOfficialGbaRumbleOnCart(int durationMs = 120)
    {
        using var protocol = OpenSensorSession();
        CartridgeGyroProtocol.PulseOfficialGbaRumble(protocol, durationMs);
    }

    internal CartridgeSensorReading ReadActiveCartSensor(
        WaterDeviceProtocol protocol,
        ushort? officialGyroZero = null)
    {
        if (UsesOfficialGbaGpioGyro)
        {
            var og = CartridgeGyroProtocol.ReadOfficialGbaGyro(
                protocol,
                officialGyroZero ?? OfficialGbaGyroSample.DefaultZeroCenter);
            return new CartridgeSensorReading(CartridgeSensorKind.OfficialGbaGpioGyro, OfficialGyro: og);
        }

        var g = CartridgeGyroProtocol.ReadGyro(protocol);
        if (g.IsDetected)
            return new CartridgeSensorReading(CartridgeSensorKind.ChisSramGyro, ChisGyro: g);

        var t = CartridgeGyroProtocol.ReadTilt(protocol);
        if (t.Ready)
            return new CartridgeSensorReading(CartridgeSensorKind.ChisSramTilt, ChisTilt: t);

        return new CartridgeSensorReading(CartridgeSensorKind.None, ChisGyro: g, ChisTilt: t);
    }

    internal CartridgeSensorReading ReadActiveCartSensorOnce(ushort? officialGyroZero = null)
    {
        using var protocol = OpenSensorSession();
        return ReadActiveCartSensor(protocol, officialGyroZero);
    }

    internal HapticLibraryStatus QueryHapticsLibraryFromCart(CancellationToken ct = default)
    {
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = ct };
        OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
        return CartridgeHapticsProtocol.QueryLibraryStatus(protocol, ct);
    }

    internal void WriteHapticsBankToCart(
        IReadOnlyList<HapticSlot?> slots,
        Action<int, int, int, int>? progress = null,
        CancellationToken ct = default)
    {
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = ct };
        OpenProgrammerProtocol(protocol, GetRequiredSelectedProgrammerKind());
        CartridgeHapticsProtocol.WriteBank(protocol, slots, progress, ct);
    }
}
