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
        {
            var medium = GbaCartridgeProfiles.Find(Profile)?.SaveMedium;
            var storage = medium switch
            {
                GbaSaveMedium.Flash => SelectedSaveStorageKind.BeggarFlash,
                GbaSaveMedium.Fram => SelectedSaveStorageKind.BeggarFram,
                _ => SelectedSaveStorageKind.BeggarChipRam,
            };
            return new SelectedSaveTargetInfo
            {
                Entry = selectedEntry, Kind = storage, SaveLength = storage == SelectedSaveStorageKind.BeggarFlash ? 65536 : 32768,
                MaximumTransferLength = 131072, SourceDescription = storage switch
                {
                    SelectedSaveStorageKind.BeggarFlash => "FLASH", SelectedSaveStorageKind.BeggarFram => "FRAM", _ => "SRAM",
                },
            };
        }
        if (!TryResolveSelectedSaveTarget(out var target, out string reason, importing) || target is null)
            throw new InvalidOperationException(reason);
        return target;
    }

    internal byte[] ExportSave(int index, int? requestedBytes, CancellationToken token)
    {
        if (IsMix)
        {
            var expected = RequireMix();
            using var io = new FcIo(this, RequirePort(), token);
            return JsonSerializer.SerializeToUtf8Bytes(FcCardEngine.ExportSaves(io, expected, token, MixProgress));
        }
        if (!IsFixed && workspaceRows[index].PendingItem?.EmbeddedDCardSave is { } embedded) return embedded;
        var target = SaveTarget(index, false);
        int limit = GetSelectedSaveMaximumExportBytes(target, currentScanResult!);
        int length = requestedBytes ?? GetSelectedSaveAutomaticExportBytes(target, limit);
        if (length <= 0 || length > limit || target.Kind == SelectedSaveStorageKind.BeggarFlash && length < 65536)
            throw new InvalidDataException(ShellText($"存档长度无效，最大 {limit} 字节。", $"Invalid save length. Maximum {limit} bytes."));
        return ExportSelectedSaveFromDevice(RequirePort(), GetRequiredSelectedProgrammerKind(), target, length);
    }

    internal void ImportSave(int index, string path, CancellationToken token)
    {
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
        bool native = UsesGbLinkNativeSave(target);
        int length = native ? source.Length : Math.Min(source.Length, GetSelectedSaveImportCapacityBytes(target, currentScanResult!));
        if (length <= 0 || !native && target.Kind == SelectedSaveStorageKind.BeggarFlash && length is not (65536 or 131072))
            throw new InvalidDataException(ShellText("FLASH 存档须为 64 或 128 KiB。", "FLASH saves must be 64 or 128 KiB."));
        string file = $"{Path.GetFileName(path)} · {FormatSaveTransferSize(source.Length)}";
        string detail = ShellText($"将覆盖 {target.SourceDescription} 中的存档，写入 {FormatSaveTransferSize(length)}。",
            $"Overwrite the save in {target.SourceDescription} with {FormatSaveTransferSize(length)}?");
        if (!Confirm($"{name} · {target.Entry.Title}\n{file}\n{detail}")) throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        var data = source[..length];
        ImportSelectedSaveToDevice(name, GetRequiredSelectedProgrammerKind(), currentScanResult!, target, data);
        UpdateLocalSaveStateAfterImport(target, data);
    }

    internal void ClearSave(int index)
    {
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
}
