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

    internal bool NeedsReadSize(int index) => !IsGb && index >= 0 && index < workspaceRows.Count &&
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
        if (IsMix) return LoadMix([mixGames[index]], token).Single().Data;
        if (IsFixed) return ActiveMbc5Layout.GetContent(index + 1)!.Data.ToArray();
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

    internal byte[] ExportSave(int index, int? requestedBytes, CancellationToken token)
    {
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
        if (!IsFixed && workspaceRows[index].PendingItem?.EmbeddedDCardSave is { } embedded) return embedded;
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
        byte[] source = File.ReadAllBytes(path);
        if (source.Length == 0) throw new InvalidDataException(ShellText("存档为空。", "Empty save file."));
        if (IsMix)
        {
            var expected = RequireMix();
            var saves = JsonSerializer.Deserialize<List<GameLibraryDirectory.SaveImage>>(source) ?? throw new InvalidDataException("MIX JSON");
            if (!Confirm($"{name} · {Path.GetFileName(path)}\n" + ShellText($"将覆盖 MIX 中匹配的 {saves.Count} 份存档。", $"Restore {saves.Count} matching MIX saves?")))
                throw new OperationCanceledException();
            using var io = new FcIo(this, name, token);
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
        string file = $"{Path.GetFileName(path)} · {FormatSaveTransferSize(source.Length)}";
        string detail = ShellText($"将覆盖 {target.SourceDescription} 中的存档，写入 {FormatSaveTransferSize(length)}。",
            $"Overwrite the save in {target.SourceDescription} with {FormatSaveTransferSize(length)}?");
        if (target.OfficialGba is { Io.UsesEepromProtocol: true, DetectedBytes: null })
            detail += "\n" + Tf("client", "official_eeprom_blank_hint",
                "If the EEPROM reads as blank, the file size ({0} bytes) determines its addressing mode. Confirm the cartridge capacity before continuing.", length);
        if (target.OfficialGba?.Io.Strategy == CartridgeSaveIoStrategy.GbaDacs8M)
            detail = T("client", "official_dacs_confirm", "Overwrite the first 1016 KiB of the DACS save? The last 8 KiB is read-only.");
        if (target.OfficialGba?.PreserveCalibration == true)
            detail = T("client", "official_reader_confirm", "Restore the e-Reader save while keeping the cartridge's 8 KiB calibration area?");
        if (target.OfficialGbc?.Mapper == OfficialGbcMapperKind.Mbc6)
            detail = T("client", "official_mbc6_confirm", "Write 32 KiB SRAM and erase/program 1 MiB Flash on the MBC6 cartridge?");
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
            if (!Confirm($"{name} · {target.Entry.Title}\n{file}\n{detail}")) throw new OperationCanceledException();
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
        else if (!Confirm($"{name} · {target.Entry.Title}\n{file}\n{detail}")) throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        var data = rawSource[..length];
        ImportSelectedSaveToDevice(name, GetRequiredSelectedProgrammerKind(), currentScanResult!, target, data, gbaRtc, mbc3Rtc, extraGbcRtcFooter);
        UpdateLocalSaveStateAfterImport(target, data);
    }

    internal void ClearSave(int index)
    {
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
        string name = RequirePort();
        if (IsMix || IsRtc || IsFixed || workspaceRows[index].IsPending)
            throw new InvalidOperationException(ShellText("请选择卡内合卡游戏。", "Select an installed multicart game."));
        selectedEntry = workspaceRows[index].CartEntry;
        if (!TryResolveSelectedSaveTarget(out var target, out string reason, resolveActiveChip: false) || target is null)
            throw new InvalidOperationException(reason);
        if (!target.SupportsClear) throw new InvalidOperationException(T("error", "clear_save_unsupported", "Cannot clear this save."));
        if (!Confirm($"{name} · {target.Entry.Title}\n{target.SourceDescription}\n" +
            ShellText("将永久清除此位置的存档。", "Permanently clear the save at this location?")))
            throw new OperationCanceledException();
        ClearSelectedSaveOnDevice(name, GetRequiredSelectedProgrammerKind(), currentScanResult!, target);
        UpdateLocalSaveStateAfterClear(target);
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
        changed = true;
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
