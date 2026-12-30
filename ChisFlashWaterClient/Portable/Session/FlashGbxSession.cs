using System.Text;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

/// <summary>
/// 跨平台 FlashGBX 配置文件与通用卡带读写会话（供 Desktop 与 Android 共用）。
/// </summary>
internal sealed partial class Form1
{
    private FlashGbxConfig? activeFlashGbxConfig;
    private FlashGbxCatalogProbeResult? flashGbxProbe;
    private bool flashGbxProbeIsDmg;
    private BeggarCartMode? platformBeforeFlashGbx;
    private BurnProfileMode profileBeforeFlashGbx;

    internal void RememberFlashGbxProbe(FlashGbxCatalogProbeResult result, bool isDmg)
    {
        flashGbxProbe = result;
        flashGbxProbeIsDmg = isDmg;
    }

    private byte[]? flashGbxDraftRom;
    private string flashGbxDraftRomName = string.Empty;
    private string flashGbxDraftRomTitle = string.Empty;
    private string flashGbxDraftRomCode = string.Empty;
    private string flashGbxDraftRomPath = string.Empty;
    private bool flashGbxPreferChipErase;
    private bool flashGbxVerifyAfterWrite = true;
    private FlashGbxSaveOverride flashGbxSaveMode = FlashGbxSaveOverride.Auto;

    internal FlashGbxConfig? ActiveFlashGbxConfig => activeFlashGbxConfig;
    internal IReadOnlyList<FlashGbxConfig> LastFlashGbxMatches => flashGbxProbe?.Matches ?? [];
    internal byte[]? LastFlashGbxObservedId => flashGbxProbe?.PrimaryObservedId;
    internal FlashGbxCfiInfo? LastFlashGbxCfi => flashGbxProbe?.Cfi;
    internal bool CanApplyFlashGbxConfig => !IsMtpSession;
    internal bool IsFlashGbxSession => activeFlashGbxConfig is not null;

    internal bool FlashGbxPreferChipErase
    {
        get => flashGbxPreferChipErase;
        set => flashGbxPreferChipErase = value;
    }

    internal bool FlashGbxVerifyAfterWrite
    {
        get => flashGbxVerifyAfterWrite;
        set => flashGbxVerifyAfterWrite = value;
    }

    internal FlashGbxSaveOverride FlashGbxSaveMode
    {
        get => flashGbxSaveMode;
        set => flashGbxSaveMode = value;
    }

    internal FlashGbxCompatReport EvaluateActiveFlashGbxCompat()
    {
        if (activeFlashGbxConfig is not { } cfg)
            return new(FlashGbxCompatLevel.OfflineReady, "");
        return FlashGbxCompatibility.Evaluate(cfg, Module);
    }

    internal void ApplyFlashGbxConfig(FlashGbxConfig config, bool recordRecent = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!CanApplyFlashGbxConfig) throw new NotSupportedException(T("client", "fgbx_prog_unsupported",
            "This programmer does not support FlashGBX custom config read/write."));
        if (flashGbxProbe is { } probe && (flashGbxProbeIsDmg != config.IsDmg ||
            !probe.Matches.Any(m => string.Equals(m.FileName, config.FileName, StringComparison.OrdinalIgnoreCase))))
            flashGbxProbe = null;
        if (!IsFlashGbxSession)
        {
            platformBeforeFlashGbx = lastSelectedBeggarCartMode;
            profileBeforeFlashGbx = Profile;
        }
        activeFlashGbxConfig = config;
        if (recordRecent)
        {
            try { FlashGbxConfigCatalog.RecordRecent(config.FileName); } catch { }
        }
        bool targetGb = config.IsDmg;
        if (IsGb != targetGb && (targetGb ? ActiveCapabilities.SupportsGb : ActiveCapabilities.SupportsGba))
        {
            lastSelectedBeggarCartMode = targetGb ? BeggarCartMode.Gb : BeggarCartMode.Gba;
        }
        flashGbxSaveMode = FlashGbxSaveOverride.Auto;
        ClearFlashGbxDraft();
        AppendLog(Tf("client", "fgbx_profile_applied", "Applied FlashGBX profile: {0} ({1})",
            config.PrimaryName, config.FileName));
    }

    internal void ExitFlashGbxMode()
    {
        if (activeFlashGbxConfig is null) return;
        activeFlashGbxConfig = null;
        flashGbxProbe = null;
        if (platformBeforeFlashGbx is { } previous)
        {
            if (previous != lastSelectedBeggarCartMode && currentScanResult is { } scan &&
                scan.IsBeggarMaxGbcMode != (previous == BeggarCartMode.Gb))
                ForgetHardware(resetProgrammer: false);
            lastSelectedBeggarCartMode = previous;
            Profile = profileBeforeFlashGbx;
        }
        platformBeforeFlashGbx = null;
        ClearFlashGbxDraft();
        RecalculateChangedState();
        AppendLog(T("client", "fgbx_mode_exited", "Exited FlashGBX mode."));
    }

    internal void ClearFlashGbxDraft()
    {
        flashGbxDraftRom = null;
        flashGbxDraftRomName = string.Empty;
        flashGbxDraftRomTitle = string.Empty;
        flashGbxDraftRomCode = string.Empty;
        flashGbxDraftRomPath = string.Empty;
        changed = false;
    }

    private void StageFlashGbxRom(string path, string sourceKey, string name)
    {
        if (activeFlashGbxConfig is not { } cfg)
            throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));

        byte[] data = File.ReadAllBytes(path);
        int maxCap = GetEffectiveFlashGbxCapacityBytes(cfg);
        if (maxCap > 0 && data.Length > maxCap)
            throw new InvalidDataException(Tf("client", "fgbx_err_rom_too_large",
                "ROM size ({0:0.##} MiB) exceeds cartridge capacity ({1:0.##} MiB).",
                data.Length / 1048576d, maxCap / 1048576d));

        if (data.Length == 0) throw new InvalidDataException(ShellText("ROM 文件为空。", "Empty ROM file."));
        flashGbxDraftRom = data;
        flashGbxDraftRomPath = sourceKey;
        flashGbxDraftRomName = name;
        ParseFlashGbxRomHeader(cfg.IsDmg, data, out flashGbxDraftRomTitle, out flashGbxDraftRomCode);
        changed = true;
        AppendLog(Tf("client", "fgbx_rom_staged", "Staged ROM for FlashGBX: {0} ({1:0.##} MiB)",
            flashGbxDraftRomName, data.Length / 1048576d));
    }

    private int GetEffectiveFlashGbxCapacityBytes(FlashGbxConfig cfg)
    {
        if (LastFlashGbxCfi is { DeviceSizeBytes: > 0 } cfi)
            return cfi.DeviceSizeBytes;
        return cfg.FlashSizeBytes;
    }

    private static void ParseFlashGbxRomHeader(bool isDmg, byte[] data, out string title, out string code)
    {
        title = "";
        code = "";
        if (isDmg && data.Length >= 0x150)
        {
            title = Encoding.ASCII.GetString(data, 0x134, 16).Trim('\0', ' ');
            code = $"MBC 0x{data[0x147]:X2}";
        }
        else if (!isDmg && data.Length >= 0xC0)
        {
            title = Encoding.ASCII.GetString(data, 0xA0, 12).Trim('\0', ' ');
            code = Encoding.ASCII.GetString(data, 0xAC, 4).Trim('\0', ' ');
        }
    }

    private WaterDeviceProtocol OpenFlashGbxProtocol(CancellationToken token, bool? targetIsDmg = null)
    {
        string name = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        var protocol = new WaterDeviceProtocol(name, ReportTransferredBytes) { TransferCancellation = token };
        try
        {
            var openMode = Module?.FlashGbxProfile.OpenMode ?? FlashGbxSessionOpenMode.Standard;
            switch (openMode)
            {
                case FlashGbxSessionOpenMode.CarbonatePreferLk when Module is CarbonateProgrammer carbonate:
                    if (protocol.TryOpenCarbonateLk(carbonate))
                    {
                        AppendLog(Tf("client", "fgbx_carbonate_lk_connected",
                            "Carbonate entered native LK mode (C{0}).", protocol.FirmwareVersion));
                    }
                    else
                    {
                        OpenProgrammerProtocol(protocol, kind);
                        AppendLog(T("client", "fgbx_carbonate_chis_fallback",
                            "Carbonate native LK unavailable; using legacy Chis serial fallback (/WR only)."));
                    }
                    break;

                case FlashGbxSessionOpenMode.GbLinkByPlatform:
                    bool useGbc = targetIsDmg ?? activeFlashGbxConfig?.IsDmg ?? IsGb;
                    if (useGbc) protocol.OpenGbLinkGbc(0);
                    else protocol.OpenGbLink(allowMultiboot: false);
                    runtimeInfo = protocol.RuntimeInfo;
                    break;

                default:
                    OpenProgrammerProtocol(protocol, kind);
                    break;
            }

            if (!protocol.SupportsFlashGbxProtocol)
            {
                throw new NotSupportedException(T("client", "fgbx_prog_unsupported",
                    "This programmer does not support FlashGBX custom config read/write. Connect Carbonate, chisburner, WaterLink (GBA), GB-Link, GBxCart RW, GBFlash, Joey Jr, Game Bub, or Bacon."));
            }
            return protocol;
        }
        catch
        {
            protocol.Dispose();
            throw;
        }
    }

    internal FlashGbxCatalogProbeResult ProbeFlashGbxCatalogOnDevice(CancellationToken ct = default)
    {
        flashGbxProbe = null;
        var snapshot = FlashGbxConfigCatalog.LoadCatalog();
        if (snapshot.Configs.Count == 0)
            throw new InvalidOperationException(T("client", "fgbx_catalog_empty",
                "Local FlashGBX config library is empty. Click Sync Official Library or import a .txt file first."));

        using var protocol = OpenFlashGbxProtocol(ct, IsGb);
        var bus = new WaterFlashGbxBus(protocol, ReportTransferredBytes);
        var res = FlashGbxFlasherEngine.ProbeCatalog(bus, snapshot.Configs, IsGb, AppendLog, ct);
        RememberFlashGbxProbe(res, IsGb);
        if (res.Matches.Count == 1)
        {
            ApplyFlashGbxConfig(res.Matches[0]);
            AppendLog(Tf("client", "fgbx_probe_single_hit", "FlashGBX matched: {0}", res.Matches[0].PrimaryName));
        }
        else if (res.Matches.Count > 1)
        {
            AppendLog(Tf("client", "fgbx_probe_multi_hit",
                "FlashGBX ID matched {0} candidate profiles. Open FlashGBX Configs to confirm.", res.Matches.Count));
        }
        return res;
    }

    private bool TryAutoMatchFlashGbxFallback(bool isDmg)
    {
        var profile = Module?.FlashGbxProfile;
        if (profile is not { Supported: true } || (isDmg ? !profile.SupportsDmg : !profile.SupportsAgb))
            return false;

        var snapshot = FlashGbxConfigCatalog.LoadCatalog();
        if (snapshot.Configs.Count == 0)
            return false;

        try
        {
            using var protocol = OpenFlashGbxProtocol(default, isDmg);
            if (!protocol.SupportsFlashGbxProtocol) return false;
            var bus = new WaterFlashGbxBus(protocol, ReportTransferredBytes);
            var res = FlashGbxFlasherEngine.ProbeCatalog(bus, snapshot.Configs, isDmg, AppendLog, default);
            RememberFlashGbxProbe(res, isDmg);
            if (res.Matches.Count == 1)
            {
                ApplyFlashGbxConfig(res.Matches[0], recordRecent: false);
                return true;
            }
            if (res.Matches.Count > 1)
            {
                AppendLog(Tf("client", "fgbx_probe_multi_hit",
                    "FlashGBX ID matched {0} candidate profiles. Open FlashGBX Configs to confirm.", res.Matches.Count));
            }
        }
        catch (Exception ex)
        {
            AppendLog($"FlashGBX auto-probe skipped: {ex.Message}");
        }
        return false;
    }

    private IEnumerable<GameRow> BuildFlashGbxRows()
    {
        var cfg = activeFlashGbxConfig!;
        string platform = cfg.IsDmg ? "GB/GBC" : "GBA";
        int cap = GetEffectiveFlashGbxCapacityBytes(cfg);
        string saveLabel = FlashGbxConfig.FormatSaveOverrideLabel(flashGbxSaveMode);
        string strategyLabel =
            $"{(string.IsNullOrEmpty(cfg.CommandSet) ? "STD" : cfg.CommandSet)} · " +
            $"{(flashGbxPreferChipErase ? T("client", "fgbx_chip_erase_short", "Chip erase") : T("client", "fgbx_sector_erase_short", "Sector erase"))}";

        if (flashGbxDraftRom is { } draft)
        {
            string title = flashGbxDraftRomTitle.Length > 0 ? flashGbxDraftRomTitle : flashGbxDraftRomName;
            yield return new GameRow(
                Index: 0,
                State: ShellText("待写入", "Pending"),
                Platform: platform,
                Title: title,
                Header: flashGbxDraftRomCode.Length > 0 ? flashGbxDraftRomCode : "—",
                Size: draft.Length,
                Save: saveLabel,
                Patches: strategyLabel + (flashGbxVerifyAfterWrite ? " + Verify" : ""),
                Location: "0x000000",
                Installed: false,
                AllocatedSize: cap > 0 && draft.Length > cap ? draft.Length : 0,
                IsOverflowRow: cap > 0 && draft.Length > cap,
                DetailTooltip: $"{flashGbxDraftRomPath}\n{cfg.FileName} ({cfg.VoltageVolts:0.#}V · {cfg.NormalizedWritePin})");
            yield break;
        }

        if (currentScanResult?.Games.FirstOrDefault(g => !g.IsMenu) is { } installed)
        {
            yield return new GameRow(
                Index: 0,
                State: ShellText("卡内", "On cart"),
                Platform: platform,
                Title: string.IsNullOrWhiteSpace(installed.Title) ? cfg.PrimaryName : installed.Title,
                Header: string.IsNullOrWhiteSpace(installed.GameCode) ? cfg.MapperLabel : installed.GameCode,
                Size: cap > 0 ? cap : 0,
                Save: saveLabel,
                Patches: strategyLabel,
                Location: "0x000000",
                Installed: true,
                DetailTooltip: $"{cfg.PrimaryName}\n{cfg.FileName}");
            yield break;
        }

        yield return new GameRow(
            Index: 0,
            State: "—",
            Platform: platform,
            Title: T("client", "fgbx_drop_rom_hint", "Drop a ROM or click + Add ROM to flash"),
            Header: cfg.MapperLabel,
            Size: 0,
            Save: saveLabel,
            Patches: strategyLabel,
            Location: "0x000000",
            Installed: false,
            Empty: true);
    }

    private WorkspaceCapacitySummary BuildFlashGbxCapacitySummary()
    {
        var cfg = activeFlashGbxConfig!;
        long cap = GetEffectiveFlashGbxCapacityBytes(cfg);
        long used = flashGbxDraftRom?.Length ?? 0;
        return new(used, used, 0, cap, UsesAlignmentBuckets: false, PendingBytes: used);
    }

    internal string DescribeFlashGbxWrite()
    {
        var cfg = activeFlashGbxConfig ?? throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));
        var compat = EvaluateActiveFlashGbxCompat();
        if (!compat.CanWrite)
            throw new NotSupportedException(compat.BlockReason ?? compat.BadgeText);
        if (flashGbxDraftRom is not { } rom)
            throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));

        string summary = Tf("client", "fgbx_confirm_write",
            "Write {0} ({1:0.##} MiB) using FlashGBX profile:\n• {2} ({3})\n• {4:0.#}V · {5} · WE={6}\n• Erase: {7} · Verify: {8}",
            flashGbxDraftRomName,
            rom.Length / 1048576d,
            cfg.PrimaryName,
            cfg.FileName,
            cfg.VoltageVolts,
            string.IsNullOrEmpty(cfg.CommandSet) ? "STD" : cfg.CommandSet,
            cfg.NormalizedWritePin,
            flashGbxPreferChipErase ? "Chip erase" : "Sector erase",
            flashGbxVerifyAfterWrite ? "Yes" : "No");
        if (!string.IsNullOrWhiteSpace(compat.Notice))
            summary += $"\n\n⚠ {compat.Notice}";
        return summary;
    }

    internal void BurnFlashGbx(CancellationToken token)
    {
        var cfg = activeFlashGbxConfig ?? throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));
        var compat = EvaluateActiveFlashGbxCompat();
        if (!compat.CanWrite)
            throw new NotSupportedException(compat.BlockReason ?? compat.BadgeText);
        if (flashGbxDraftRom is not { } rom)
            throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));

        using var protocol = OpenFlashGbxProtocol(token, cfg.IsDmg);
        var bus = new WaterFlashGbxBus(protocol, ReportTransferredBytes);
        var options = new FlashGbxWriteOptions(
            PreferChipErase: flashGbxPreferChipErase,
            VerifyAfterWrite: flashGbxVerifyAfterWrite,
            KnownCfi: LastFlashGbxCfi);
        FlashGbxFlasherEngine.WriteRom(bus, cfg, rom, options, (stage, pct, bytes) =>
        {
            Progress(new TransferProgress(stage, pct, bytes, Metrics.Elapsed, null, OperationId));
        }, token);
        ClearFlashGbxDraft();
    }

    internal void EraseFlashGbxChip(CancellationToken token)
    {
        var cfg = activeFlashGbxConfig ?? throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));
        var compat = EvaluateActiveFlashGbxCompat();
        if (!compat.CanWrite)
            throw new NotSupportedException(compat.BlockReason ?? compat.BadgeText);

        using var protocol = OpenFlashGbxProtocol(token, cfg.IsDmg);
        var bus = new WaterFlashGbxBus(protocol, ReportTransferredBytes);
        FlashGbxFlasherEngine.EraseChip(bus, cfg, (stage, pct) =>
        {
            Progress(new TransferProgress(stage, pct, 0, Metrics.Elapsed, null, OperationId));
        }, token);
        ClearFlashGbxDraft();
    }

    internal byte[] ExportFlashGbxRom(int? lengthBytes, CancellationToken token)
    {
        var cfg = activeFlashGbxConfig ?? throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));
        int readLen = lengthBytes ?? GetEffectiveFlashGbxCapacityBytes(cfg);
        if (readLen <= 0)
            readLen = cfg.IsDmg ? 2 * 1024 * 1024 : 16 * 1024 * 1024;

        using var protocol = OpenFlashGbxProtocol(token, cfg.IsDmg);
        var bus = new WaterFlashGbxBus(protocol, ReportTransferredBytes);
        return FlashGbxFlasherEngine.ReadRom(bus, cfg, readLen, (done, total) =>
        {
            double pct = 100.0 * done / Math.Max(1, total);
            Progress(new TransferProgress(T("client", "fgbx_stage_reading", "Reading ROM…"), pct, done, Metrics.Elapsed, null, OperationId));
        }, token);
    }

    internal IReadOnlyList<SaveExportLengthChoice> GetFlashGbxExportSaveLengthChoices()
    {
        if (activeFlashGbxConfig is not { } cfg || flashGbxSaveMode == FlashGbxSaveOverride.None)
            return [];
        if (cfg.IsDmg)
        {
            if (flashGbxSaveMode == FlashGbxSaveOverride.GbcMbc7Eeprom)
                return [new("256 B (2K)", 256), new("512 B (4K)", 512)];
            if (flashGbxSaveMode == FlashGbxSaveOverride.Auto)
                return [new(T("dialog", "export_save_size_auto_plain", ShellText("自动", "Automatic")), null),
                        new(FormatKiBSize(0x2000), 0x2000),
                        new(FormatKiBSize(0x8000), 0x8000),
                        new(FormatKiBSize(0x10000), 0x10000),
                        new(FormatKiBSize(0x20000), 0x20000)];
            return [];
        }
        if (flashGbxSaveMode == FlashGbxSaveOverride.Auto)
            return [new(T("dialog", "export_save_size_auto_plain", ShellText("自动", "Automatic")), null),
                    new("512 B", 0x200),
                    new(FormatKiBSize(0x2000), 0x2000),
                    new(FormatKiBSize(0x8000), 0x8000),
                    new(FormatKiBSize(0x10000), 0x10000),
                    new(FormatKiBSize(0x20000), 0x20000)];
        return [];
    }

    private bool SupportsFlashGbxStandaloneSaveBus => Module?.FlashGbxProfile.SupportsStandaloneSaveBus != false;

    private void EnsureFlashGbxSaveBusSupported()
    {
        if (!SupportsFlashGbxStandaloneSaveBus)
        {
            throw new NotSupportedException(Tf("client", "fgbx_compat_save_bus_unsupported",
                "{0} does not expose a standalone save bus in this firmware.",
                Module!.DisplayName(null)));
        }
    }

    private bool TryFindFlashGbxBatterylessTail(
        IFlashGbxBus bus,
        FlashGbxConfig cfg,
        CancellationToken ct,
        out uint saveOffset,
        out int saveLength)
    {
        saveOffset = 0;
        saveLength = 0;
        if (cfg.IsDmg) return false;
        int maxRom = GetEffectiveFlashGbxCapacityBytes(cfg);
        if (maxRom <= 0) maxRom = 0x2000000;

        byte[] boot = FlashGbxFlasherEngine.ReadAgbRange(bus, cfg, 0, 4, ct);
        if (boot[3] != 0xEA) return false;
        uint searchAddr = ((BitConverter.ToUInt32(boot, 0) & 0x00FFFFFFu) + 2u) << 2;
        if (searchAddr >= (uint)maxRom) return false;
        int windowLen = (int)Math.Min(0x2000u, (uint)maxRom - searchAddr);
        byte[] searchBuf = FlashGbxFlasherEngine.ReadAgbRange(bus, cfg, searchAddr, windowLen, ct);
        ReadOnlySpan<byte> marker = "<3 from Maniac"u8;
        for (int i = 0; i <= searchBuf.Length - marker.Length - 2; i++)
        {
            if (!searchBuf.AsSpan(i, marker.Length).SequenceEqual(marker)) continue;
            int payloadSize = searchBuf[i + 0x0E] | (searchBuf[i + 0x0F] << 8);
            if (payloadSize == 0) payloadSize = 0x414;
            uint offset = searchAddr + (uint)i + 0x10u;
            if (offset < (uint)payloadSize) continue;
            byte[] header = FlashGbxFlasherEngine.ReadAgbRange(bus, cfg, offset - (uint)payloadSize, 12, ct);
            int detectedSize = BitConverter.ToInt32(header, 8);
            if (detectedSize is <= 0 or > 0x20000 || (ulong)offset + (uint)detectedSize > (ulong)maxRom)
                return false;
            saveOffset = offset;
            saveLength = detectedSize;
            return true;
        }
        return false;
    }

    private OfficialGbcSavePlan CreateFlashGbxDmgPlan(OfficialGbcMapperKind mapper, byte[] header)
    {
        string legacyMode = mapper switch
        {
            OfficialGbcMapperKind.Mbc2 => "OfficialGbcMbc2",
            OfficialGbcMapperKind.Mbc6 => "OfficialGbcMbc6",
            OfficialGbcMapperKind.Mbc7 => "OfficialGbcMbc7",
            OfficialGbcMapperKind.Tama5 => "OfficialGbcTama5",
            _ => "OfficialGbcMbc5",
        };
        var io = CartridgeModuleResolver.ResolveByLegacyMode(legacyMode)!.SaveIo;
        int defaultBytes = mapper switch
        {
            OfficialGbcMapperKind.Mbc2 => OfficialGbcSavePlan.Mbc2Bytes,
            OfficialGbcMapperKind.Mbc6 => OfficialGbcSavePlan.Mbc6TotalBytes,
            OfficialGbcMapperKind.Mbc7 => OfficialGbcSavePlan.Mbc7_2KBytes,
            OfficialGbcMapperKind.Tama5 => OfficialGbcSavePlan.Tama5Bytes,
            _ => 0x8000,
        };
        var rtc = mapper == OfficialGbcMapperKind.Tama5 ? OfficialGbcRtcKind.Tama5 : OfficialGbcRtcKind.None;
        return new OfficialGbcSavePlan(io, mapper, rtc, header, defaultBytes, defaultBytes);
    }

    private (FlashGbxSaveOverride EffectiveMode, int SizeBytes, bool AppendMbc3Rtc, byte[] Header) ResolveDmgFlashGbxSaveTarget(
        WaterDeviceProtocol protocol,
        FlashGbxConfig cfg,
        int? requestedBytes)
    {
        byte[] header = new byte[0x150];
        bool hasHeader = protocol.TryReadGbc(0, header, 3000);
        byte cartType = hasHeader ? header[0x147] : (byte)0;
        byte ramCode = hasHeader ? header[0x149] : (byte)0;
        bool hasMbc3Rtc = hasHeader && cartType is 0x0F or 0x10;

        if (flashGbxSaveMode != FlashGbxSaveOverride.Auto)
        {
            int explicitBytes = requestedBytes ?? ResolveDmgSaveBytes(flashGbxSaveMode);
            return (flashGbxSaveMode, explicitBytes, hasMbc3Rtc, header);
        }

        if (hasHeader)
        {
            if (cartType is 0x05 or 0x06)
                return (FlashGbxSaveOverride.GbcMbc2, OfficialGbcSavePlan.Mbc2Bytes, false, header);
            if (cartType == 0x20)
                return (FlashGbxSaveOverride.GbcMbc6Flash, OfficialGbcSavePlan.Mbc6TotalBytes, false, header);
            if (cartType == 0x22)
                return (FlashGbxSaveOverride.GbcMbc7Eeprom, requestedBytes is 256 or 512 ? requestedBytes.Value : 256, false, header);
            if (cartType == 0xFD)
                return (FlashGbxSaveOverride.GbcTama5, OfficialGbcSavePlan.Tama5Bytes, false, header);

            int? headerBytes = OfficialGbcSavePlan.ResolveHeaderSramBytes(cartType, ramCode);
            int autoBytes = requestedBytes ?? (headerBytes is > 0 ? headerBytes.Value : 0x8000);
            return (FlashGbxSaveOverride.Auto, autoBytes, hasMbc3Rtc, header);
        }

        return (FlashGbxSaveOverride.Auto, requestedBytes ?? 0x8000, false, header);
    }

    internal byte[] ExportFlashGbxSave(int? requestedBytes, CancellationToken token)
    {
        var cfg = activeFlashGbxConfig ?? throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));
        if (flashGbxSaveMode == FlashGbxSaveOverride.None)
            throw new InvalidOperationException(T("client", "fgbx_save_none_err", "Save mode is set to None."));

        if (!cfg.IsDmg && flashGbxSaveMode == FlashGbxSaveOverride.GbaBatteryless)
        {
            using var romProto = OpenFlashGbxProtocol(token, false);
            var romBus = new WaterFlashGbxBus(romProto, ReportTransferredBytes);
            if (!TryFindFlashGbxBatterylessTail(romBus, cfg, token, out uint tailOff, out int tailLen))
                throw new InvalidDataException(T("client", "fgbx_save_batteryless_not_found",
                    "No batteryless (<3 from Maniac) save payload was found in this GBA ROM."));
            return FlashGbxFlasherEngine.ReadAgbRange(romBus, cfg, tailOff, tailLen, token);
        }

        if (!cfg.IsDmg && flashGbxSaveMode == FlashGbxSaveOverride.Auto && !SupportsFlashGbxStandaloneSaveBus)
        {
            using var romProto = OpenFlashGbxProtocol(token, false);
            var romBus = new WaterFlashGbxBus(romProto, ReportTransferredBytes);
            if (TryFindFlashGbxBatterylessTail(romBus, cfg, token, out uint tailOff, out int tailLen))
                return FlashGbxFlasherEngine.ReadAgbRange(romBus, cfg, tailOff, tailLen, token);
            EnsureFlashGbxSaveBusSupported();
        }

        EnsureFlashGbxSaveBusSupported();
        using var protocol = OpenFlashGbxProtocol(token, cfg.IsDmg);
        protocol.ConfigureFlashGbxBus(cfg.IsDmg, cfg.VoltageVolts, cfg.NormalizedWritePin);

        if (cfg.IsDmg)
        {
            var (dmgMode, size, appendMbc3Rtc, header) = ResolveDmgFlashGbxSaveTarget(protocol, cfg, requestedBytes);
            if (size <= 0) throw new InvalidOperationException(T("client", "fgbx_save_none_err", "Save mode is set to None."));
            if (dmgMode == FlashGbxSaveOverride.GbcMbc7Eeprom)
            {
                byte[] buf = new byte[size is 256 or 512 ? size : 256];
                protocol.ReadGbcMbc7Eeprom(0, buf);
                return buf;
            }
            if (dmgMode is FlashGbxSaveOverride.GbcMbc6Flash or FlashGbxSaveOverride.GbcTama5)
            {
                var mapper = dmgMode == FlashGbxSaveOverride.GbcMbc6Flash ? OfficialGbcMapperKind.Mbc6 : OfficialGbcMapperKind.Tama5;
                var plan = CreateFlashGbxDmgPlan(mapper, header);
                var exported = OfficialGbcSaveTransfer.Export(protocol, plan, null);
                if (exported.ExtraRtcFooter is { Length: > 0 } extra)
                {
                    byte[] combined = new byte[exported.RawSave.Length + extra.Length];
                    exported.RawSave.CopyTo(combined, 0);
                    extra.CopyTo(combined, exported.RawSave.Length);
                    return combined;
                }
                return exported.RawSave;
            }

            byte[] dmgRaw = ReadDmgSramBanks(protocol, size, dmgMode == FlashGbxSaveOverride.GbcMbc2, token);
            if (appendMbc3Rtc)
            {
                try
                {
                    var rtc = CartridgeRtcProtocol.ReadMbc3Rtc(protocol);
                    dmgRaw = RtcSaveFooterCodec.AppendMbc3(dmgRaw, rtc);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException)
                {
                    AppendLog(Tf("client", "rtc_export_mbc3_fail",
                        "Could not read MBC3 RTC; exported raw save only: {0}", ex.Message));
                }
            }
            return dmgRaw;
        }

        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaEeprom4K)
        {
            byte[] buf = new byte[512];
            protocol.ReadGbaEeprom(false, 0, buf);
            return buf;
        }
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaEeprom64K)
        {
            byte[] buf = new byte[8192];
            protocol.ReadGbaEeprom(true, 0, buf);
            return buf;
        }
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaFlash512K)
            return TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarFlash, 0x10000, trackProgress: true);
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaFlash1M)
            return TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarFlash, 0x20000, trackProgress: true);
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaDacs8M)
            return GbaDacsSave.Transfer(new OfficialGbaBus(protocol), null);
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaSram32K)
            return TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarChipRam, requestedBytes ?? 0x8000, trackProgress: true);

        // GBA Auto-detect: 无损探测 FLASH ID -> 直通 SRAM/FRAM/虚拟存档 -> EEPROM -> 免电池尾区
        var gbaBus = new OfficialGbaBus(protocol);
        var detectedFlash = new GbaSaveFlashProbe(gbaBus).Detect(out bool? directRam);
        if (detectedFlash is { } chip)
        {
            int flashLen = requestedBytes is 0x10000 or 0x20000 && requestedBytes.Value <= chip.SizeBytes
                ? requestedBytes.Value
                : chip.SizeBytes;
            return TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarFlash, flashLen, trackProgress: true);
        }
        if (directRam == true)
        {
            int ramLen = requestedBytes is > 0 and <= 0x20000 ? requestedBytes.Value : 0x8000;
            return TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarChipRam, ramLen, trackProgress: true);
        }
        if (requestedBytes is 512 or 8192 && protocol.Bus.SupportsGbaEeprom)
        {
            byte[] eeBuf = new byte[requestedBytes.Value];
            protocol.ReadGbaEeprom(requestedBytes.Value == 8192, 0, eeBuf);
            return eeBuf;
        }
        if (protocol.Bus.SupportsGbaEeprom && OfficialGbaSaveTransfer.DetectEeprom(gbaBus) is { } detectedEeprom)
        {
            return detectedEeprom;
        }
        var romFallbackBus = new WaterFlashGbxBus(protocol, ReportTransferredBytes);
        if (TryFindFlashGbxBatterylessTail(romFallbackBus, cfg, token, out uint autoTailOff, out int autoTailLen))
        {
            return FlashGbxFlasherEngine.ReadAgbRange(romFallbackBus, cfg, autoTailOff, autoTailLen, token);
        }
        if (requestedBytes is > 0 and <= 0x20000)
        {
            return TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarChipRam, requestedBytes.Value, trackProgress: true);
        }
        throw new InvalidOperationException(T("client", "fgbx_save_unrecognized",
            "No writable save medium responded on this cartridge. Select a specific save type manually if needed."));
    }

    internal void ImportFlashGbxSave(string path, CancellationToken token)
    {
        var cfg = activeFlashGbxConfig ?? throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));
        if (flashGbxSaveMode == FlashGbxSaveOverride.None)
            throw new InvalidOperationException(T("client", "fgbx_save_none_err", "Save mode is set to None."));

        string portName = RequirePort();
        byte[] source = File.ReadAllBytes(path);
        if (source.Length == 0)
            throw new InvalidDataException(ShellText("存档为空。", "Empty save file."));

        string confirmSummary = $"{portName} · {cfg.PrimaryName}\n{Path.GetFileName(path)} · {FormatSaveTransferSize(source.Length)}\n" +
            ShellText(
                $"将按「{FlashGbxConfig.FormatSaveOverrideLabel(flashGbxSaveMode)}」覆盖卡带存档，是否继续？",
                $"Overwrite the cartridge save using '{FlashGbxConfig.FormatSaveOverrideLabel(flashGbxSaveMode)}'?");
        if (!Confirm(confirmSummary))
            throw new OperationCanceledException();

        token.ThrowIfCancellationRequested();

        if (!cfg.IsDmg && flashGbxSaveMode == FlashGbxSaveOverride.GbaBatteryless)
        {
            var compat = EvaluateActiveFlashGbxCompat();
            if (!compat.CanWrite)
                throw new NotSupportedException(compat.BlockReason ?? compat.BadgeText);
            using var romProto = OpenFlashGbxProtocol(token, false);
            var romBus = new WaterFlashGbxBus(romProto, ReportTransferredBytes);
            if (!TryFindFlashGbxBatterylessTail(romBus, cfg, token, out uint tailOff, out int tailLen))
                throw new InvalidDataException(T("client", "fgbx_save_batteryless_not_found",
                    "No batteryless (<3 from Maniac) save payload was found in this GBA ROM."));
            if (source.Length > tailLen)
                throw new InvalidDataException(Tf("client", "official_size_mismatch",
                    "Expected a {0}-byte save file, got {1} bytes.", tailLen, source.Length));
            byte[] padded = Enumerable.Repeat((byte)0xFF, tailLen).ToArray();
            source.CopyTo(padded, 0);
            FlashGbxFlasherEngine.RewriteAgbRange(romBus, cfg, tailOff, padded,
                new FlashGbxWriteOptions(PreferChipErase: false, VerifyAfterWrite: flashGbxVerifyAfterWrite, KnownCfi: LastFlashGbxCfi), token);
            return;
        }

        if (!cfg.IsDmg && flashGbxSaveMode == FlashGbxSaveOverride.Auto && !SupportsFlashGbxStandaloneSaveBus)
        {
            var compat = EvaluateActiveFlashGbxCompat();
            if (!compat.CanWrite)
                throw new NotSupportedException(compat.BlockReason ?? compat.BadgeText);
            using var romProto = OpenFlashGbxProtocol(token, false);
            var romBus = new WaterFlashGbxBus(romProto, ReportTransferredBytes);
            if (TryFindFlashGbxBatterylessTail(romBus, cfg, token, out uint tailOff, out int tailLen))
            {
                if (source.Length > tailLen)
                    throw new InvalidDataException(Tf("client", "official_size_mismatch",
                        "Expected a {0}-byte save file, got {1} bytes.", tailLen, source.Length));
                byte[] padded = Enumerable.Repeat((byte)0xFF, tailLen).ToArray();
                source.CopyTo(padded, 0);
                FlashGbxFlasherEngine.RewriteAgbRange(romBus, cfg, tailOff, padded,
                    new FlashGbxWriteOptions(PreferChipErase: false, VerifyAfterWrite: flashGbxVerifyAfterWrite, KnownCfi: LastFlashGbxCfi), token);
                return;
            }
            EnsureFlashGbxSaveBusSupported();
        }

        EnsureFlashGbxSaveBusSupported();
        using var protocol = OpenFlashGbxProtocol(token, cfg.IsDmg);
        protocol.ConfigureFlashGbxBus(cfg.IsDmg, cfg.VoltageVolts, cfg.NormalizedWritePin);

        if (cfg.IsDmg)
        {
            var (dmgMode, _, hasMbc3Rtc, header) = ResolveDmgFlashGbxSaveTarget(protocol, cfg, null);
            if (dmgMode == FlashGbxSaveOverride.GbcMbc7Eeprom)
            {
                if (source.Length is not (256 or 512))
                    throw new InvalidDataException(Tf("client", "official_mbc7_size_err",
                        "GBC MBC7 EEPROM save must be 256 B (2K) or 512 B (4K), got {0} B.", source.Length));
                protocol.WriteGbcMbc7Eeprom(0, source);
                return;
            }
            if (dmgMode is FlashGbxSaveOverride.GbcMbc6Flash or FlashGbxSaveOverride.GbcTama5)
            {
                var mapper = dmgMode == FlashGbxSaveOverride.GbcMbc6Flash ? OfficialGbcMapperKind.Mbc6 : OfficialGbcMapperKind.Tama5;
                var plan = CreateFlashGbxDmgPlan(mapper, header);
                plan.TrySplitRtcFooter(source, out byte[] rawSpecial, out _, out byte[]? extraFooter);
                OfficialGbcSaveTransfer.Import(protocol, plan, rawSpecial, extraFooter, advanceRtc: true);
                return;
            }

            byte[] dmgData = source;
            Mbc3RtcFooter? parsedMbc3 = null;
            if (RtcSaveFooterCodec.TryParseMbc3(source, out int rawDmgLen, out var mbcFooter))
            {
                dmgData = source[..rawDmgLen];
                if (hasMbc3Rtc) parsedMbc3 = mbcFooter;
            }
            if (dmgData.Length > 0x20000)
                throw new InvalidDataException(ShellText("存档长度无效，最大 131072 字节。", "Invalid save length. Maximum 131072 bytes."));
            WriteDmgSramBanks(protocol, dmgData, dmgMode == FlashGbxSaveOverride.GbcMbc2, token);
            if (parsedMbc3 is { } rtcToSync)
            {
                try { CartridgeRtcProtocol.WriteMbc3Rtc(protocol, rtcToSync, advance: true); }
                catch (Exception ex) when (ex is IOException or TimeoutException)
                {
                    AppendLog(Tf("client", "rtc_sync_mbc3_fail", "Save written, but syncing MBC3 RTC failed: {0}", ex.Message));
                }
            }
            return;
        }

        // GBA 存档导入：剥离可选的 16B GBA RTC 尾标
        byte[] gbaData = source;
        GbaRtcFooter? parsedGbaRtc = null;
        if (RtcSaveFooterCodec.TryParseGba(source, out int rawGbaLen, out var gbaFooter))
        {
            gbaData = source[..rawGbaLen];
            parsedGbaRtc = gbaFooter;
        }

        void SyncOptionalGbaRtc()
        {
            if (parsedGbaRtc is not { } rtcVal) return;
            try { CartridgeRtcProtocol.WriteGbaRtc(protocol, rtcVal, advance: true); }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                AppendLog(Tf("client", "rtc_sync_gba_fail", "Save written, but syncing GBA RTC failed: {0}", ex.Message));
            }
        }

        if (flashGbxSaveMode is FlashGbxSaveOverride.GbaEeprom4K or FlashGbxSaveOverride.GbaEeprom64K)
        {
            int expectedEe = flashGbxSaveMode == FlashGbxSaveOverride.GbaEeprom64K ? 8192 : 512;
            if (gbaData.Length != expectedEe)
                throw new InvalidDataException(Tf("client", "official_size_mismatch",
                    "Expected a {0}-byte save file, got {1} bytes.", expectedEe, gbaData.Length));
            protocol.WriteGbaEeprom(expectedEe == 8192, 0, gbaData);
            SyncOptionalGbaRtc();
            return;
        }
        if (flashGbxSaveMode is FlashGbxSaveOverride.GbaFlash512K or FlashGbxSaveOverride.GbaFlash1M)
        {
            int expectedFlash = flashGbxSaveMode == FlashGbxSaveOverride.GbaFlash1M ? 0x20000 : 0x10000;
            if (gbaData.Length != expectedFlash)
                throw new InvalidDataException(Tf("client", "official_size_mismatch",
                    "Expected a {0}-byte save file, got {1} bytes.", expectedFlash, gbaData.Length));
            var gbaBus = new OfficialGbaBus(protocol);
            var detected = new GbaSaveFlashProbe(gbaBus).Detect();
            if (detected is { FlashId: 0x1F3D })
                GbaFlashSave.Transfer(gbaBus, 0x1F3D, 0x10000, gbaData, false);
            else
                TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarFlash, expectedFlash, gbaData, trackProgress: true);
            SyncOptionalGbaRtc();
            return;
        }
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaDacs8M)
        {
            GbaDacsSave.Transfer(new OfficialGbaBus(protocol), gbaData);
            return;
        }
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaSram32K)
        {
            if (gbaData.Length > 0x20000)
                throw new InvalidDataException(ShellText("存档长度无效，最大 131072 字节。", "Invalid save length. Maximum 131072 bytes."));
            TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarChipRam, gbaData.Length, gbaData, trackProgress: true);
            SyncOptionalGbaRtc();
            return;
        }

        // GBA Auto-detect 导入
        var autoBus = new OfficialGbaBus(protocol);
        var autoFlash = new GbaSaveFlashProbe(autoBus).Detect(out bool? autoDirectRam);
        if (autoFlash is { } flashChip)
        {
            if (gbaData.Length is not (0x10000 or 0x20000) || gbaData.Length > flashChip.SizeBytes)
                throw new InvalidDataException(Tf("client", "official_size_mismatch",
                    "Expected a {0}-byte save file, got {1} bytes.", flashChip.SizeBytes, gbaData.Length));
            if (flashChip.FlashId == 0x1F3D)
                GbaFlashSave.Transfer(autoBus, 0x1F3D, 0x10000, gbaData, false);
            else
                TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarFlash, gbaData.Length, gbaData, trackProgress: true);
            SyncOptionalGbaRtc();
            return;
        }
        if (autoDirectRam == true)
        {
            if (gbaData.Length > 0x20000)
                throw new InvalidDataException(ShellText("存档长度无效，最大 131072 字节。", "Invalid save length. Maximum 131072 bytes."));
            TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarChipRam, gbaData.Length, gbaData, trackProgress: true);
            SyncOptionalGbaRtc();
            return;
        }
        if (gbaData.Length is 512 or 8192 && protocol.Bus.SupportsGbaEeprom)
        {
            protocol.WriteGbaEeprom(gbaData.Length == 8192, 0, gbaData);
            SyncOptionalGbaRtc();
            return;
        }
        var autoRomBus = new WaterFlashGbxBus(protocol, ReportTransferredBytes);
        if (EvaluateActiveFlashGbxCompat().CanWrite &&
            TryFindFlashGbxBatterylessTail(autoRomBus, cfg, token, out uint autoTailOff, out int autoTailLen))
        {
            if (gbaData.Length > autoTailLen)
                throw new InvalidDataException(Tf("client", "official_size_mismatch",
                    "Expected a {0}-byte save file, got {1} bytes.", autoTailLen, gbaData.Length));
            byte[] padded = Enumerable.Repeat((byte)0xFF, autoTailLen).ToArray();
            gbaData.CopyTo(padded, 0);
            FlashGbxFlasherEngine.RewriteAgbRange(autoRomBus, cfg, autoTailOff, padded,
                new FlashGbxWriteOptions(PreferChipErase: false, VerifyAfterWrite: flashGbxVerifyAfterWrite, KnownCfi: LastFlashGbxCfi), token);
            return;
        }
        throw new InvalidOperationException(T("client", "fgbx_save_unrecognized",
            "No writable save medium responded on this cartridge. Select a specific save type manually if needed."));
    }

    internal void ClearFlashGbxSave(CancellationToken token)
    {
        var cfg = activeFlashGbxConfig ?? throw new InvalidOperationException(T("client", "fgbx_no_active_profile", "Select a FlashGBX config first."));
        if (flashGbxSaveMode == FlashGbxSaveOverride.None)
            throw new InvalidOperationException(T("client", "fgbx_save_none_err", "Save mode is set to None."));

        string portName = RequirePort();
        if (!Confirm($"{portName} · {cfg.PrimaryName}\n" +
            ShellText("将永久清空此卡带的存档数据，是否继续？", "Permanently clear the save data on this cartridge?")))
            throw new OperationCanceledException();

        token.ThrowIfCancellationRequested();

        if (!cfg.IsDmg && flashGbxSaveMode == FlashGbxSaveOverride.GbaBatteryless)
        {
            var compat = EvaluateActiveFlashGbxCompat();
            if (!compat.CanWrite)
                throw new NotSupportedException(compat.BlockReason ?? compat.BadgeText);
            using var romProto = OpenFlashGbxProtocol(token, false);
            var romBus = new WaterFlashGbxBus(romProto, ReportTransferredBytes);
            if (!TryFindFlashGbxBatterylessTail(romBus, cfg, token, out uint tailOff, out int tailLen))
                throw new InvalidDataException(T("client", "fgbx_save_batteryless_not_found",
                    "No batteryless (<3 from Maniac) save payload was found in this GBA ROM."));
            byte[] blankTail = Enumerable.Repeat((byte)0xFF, tailLen).ToArray();
            FlashGbxFlasherEngine.RewriteAgbRange(romBus, cfg, tailOff, blankTail,
                new FlashGbxWriteOptions(PreferChipErase: false, VerifyAfterWrite: flashGbxVerifyAfterWrite, KnownCfi: LastFlashGbxCfi), token);
            return;
        }

        EnsureFlashGbxSaveBusSupported();
        using var protocol = OpenFlashGbxProtocol(token, cfg.IsDmg);
        protocol.ConfigureFlashGbxBus(cfg.IsDmg, cfg.VoltageVolts, cfg.NormalizedWritePin);

        if (cfg.IsDmg)
        {
            var (dmgMode, size, _, header) = ResolveDmgFlashGbxSaveTarget(protocol, cfg, null);
            int clearLen = Math.Max(0x200, size);
            byte[] blank = Enumerable.Repeat((byte)0xFF, clearLen).ToArray();
            if (dmgMode == FlashGbxSaveOverride.GbcMbc7Eeprom)
            {
                protocol.WriteGbcMbc7Eeprom(0, Enumerable.Repeat((byte)0xFF, 512).ToArray());
                return;
            }
            if (dmgMode is FlashGbxSaveOverride.GbcMbc6Flash or FlashGbxSaveOverride.GbcTama5)
            {
                var mapper = dmgMode == FlashGbxSaveOverride.GbcMbc6Flash ? OfficialGbcMapperKind.Mbc6 : OfficialGbcMapperKind.Tama5;
                var plan = CreateFlashGbxDmgPlan(mapper, header);
                OfficialGbcSaveTransfer.Import(protocol, plan, Enumerable.Repeat((byte)0xFF, plan.DefaultSaveBytes).ToArray());
                return;
            }
            WriteDmgSramBanks(protocol, blank, dmgMode == FlashGbxSaveOverride.GbcMbc2, token);
            return;
        }

        if (flashGbxSaveMode is FlashGbxSaveOverride.GbaEeprom4K or FlashGbxSaveOverride.GbaEeprom64K)
        {
            int eeLen = flashGbxSaveMode == FlashGbxSaveOverride.GbaEeprom64K ? 8192 : 512;
            protocol.WriteGbaEeprom(eeLen == 8192, 0, Enumerable.Repeat((byte)0xFF, eeLen).ToArray());
            return;
        }
        if (flashGbxSaveMode is FlashGbxSaveOverride.GbaFlash512K or FlashGbxSaveOverride.GbaFlash1M)
        {
            int flashLen = flashGbxSaveMode == FlashGbxSaveOverride.GbaFlash1M ? 0x20000 : 0x10000;
            byte[] blankFlash = Enumerable.Repeat((byte)0xFF, flashLen).ToArray();
            var gbaBus = new OfficialGbaBus(protocol);
            if (new GbaSaveFlashProbe(gbaBus).Detect() is { FlashId: 0x1F3D })
                GbaFlashSave.Transfer(gbaBus, 0x1F3D, 0x10000, blankFlash, false);
            else
                TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarFlash, flashLen, blankFlash, trackProgress: true);
            return;
        }
        if (flashGbxSaveMode == FlashGbxSaveOverride.GbaSram32K)
        {
            byte[] blankRam = Enumerable.Repeat((byte)0xFF, 0x8000).ToArray();
            TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarChipRam, blankRam.Length, blankRam, trackProgress: true);
            return;
        }

        var autoBus = new OfficialGbaBus(protocol);
        var autoFlash = new GbaSaveFlashProbe(autoBus).Detect(out bool? autoDirectRam);
        if (autoFlash is { } chip)
        {
            byte[] blankFlash = Enumerable.Repeat((byte)0xFF, chip.SizeBytes).ToArray();
            if (chip.FlashId == 0x1F3D)
                GbaFlashSave.Transfer(autoBus, 0x1F3D, 0x10000, blankFlash, false);
            else
                TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarFlash, chip.SizeBytes, blankFlash, trackProgress: true);
            return;
        }
        if (autoDirectRam == true)
        {
            byte[] blankRam = Enumerable.Repeat((byte)0xFF, 0x8000).ToArray();
            TransferGbaNativeSave(protocol, SelectedSaveStorageKind.BeggarChipRam, blankRam.Length, blankRam, trackProgress: true);
            return;
        }
        if (protocol.Bus.SupportsGbaEeprom && OfficialGbaSaveTransfer.DetectEeprom(autoBus) is { } detectedEe)
        {
            protocol.WriteGbaEeprom(detectedEe.Length == 8192, 0, Enumerable.Repeat((byte)0xFF, detectedEe.Length).ToArray());
            return;
        }
        throw new InvalidOperationException(T("client", "fgbx_save_unrecognized",
            "No writable save medium responded on this cartridge. Select a specific save type manually if needed."));
    }

    private static int ResolveDmgSaveBytes(FlashGbxSaveOverride mode) => mode switch
    {
        FlashGbxSaveOverride.None => 0,
        FlashGbxSaveOverride.GbcMbc2 => OfficialGbcSavePlan.Mbc2Bytes,
        FlashGbxSaveOverride.GbcSram8K => 0x2000,
        FlashGbxSaveOverride.GbcSram128K => 0x20000,
        FlashGbxSaveOverride.GbcMbc7Eeprom => 512,
        FlashGbxSaveOverride.GbcMbc6Flash => OfficialGbcSavePlan.Mbc6TotalBytes,
        FlashGbxSaveOverride.GbcTama5 => OfficialGbcSavePlan.Tama5Bytes,
        _ => 0x8000,
    };

    private static byte[] ReadDmgSramBanks(WaterDeviceProtocol protocol, int totalBytes, bool isMbc2, CancellationToken ct)
    {
        const int MaxChunkBytes = 4096;
        protocol.TryWriteGbc(0x0000, [0x0A], 2000);
        try
        {
            if (isMbc2)
            {
                byte[] buf = new byte[512];
                if (!protocol.TryReadGbc(0xA000, buf, 5000))
                    throw new IOException(protocol.DescribeLastAckFailure());
                for (int i = 0; i < buf.Length; i++) buf[i] &= 0x0F;
                return buf;
            }
            byte[] result = new byte[totalBytes];
            int bankCount = Math.Max(1, (totalBytes + 0x1FFF) / 0x2000);
            for (int bank = 0; bank < bankCount; bank++)
            {
                ct.ThrowIfCancellationRequested();
                protocol.TryWriteGbc(0x4000, [(byte)bank], 2000);
                int bankBase = bank * 0x2000;
                int bankLen = Math.Min(0x2000, totalBytes - bankBase);
                for (int inner = 0; inner < bankLen; inner += MaxChunkBytes)
                {
                    ct.ThrowIfCancellationRequested();
                    int step = Math.Min(MaxChunkBytes, bankLen - inner);
                    byte[] chunk = new byte[step];
                    if (!protocol.TryReadGbc((uint)(0xA000 + inner), chunk, 5000))
                        throw new IOException(protocol.DescribeLastAckFailure());
                    chunk.CopyTo(result, bankBase + inner);
                }
            }
            return result;
        }
        finally
        {
            try { protocol.TryWriteGbc(0x4000, [0x00], 2000); } catch { }
            try { protocol.TryWriteGbc(0x0000, [0x00], 2000); } catch { }
        }
    }

    private static void WriteDmgSramBanks(WaterDeviceProtocol protocol, byte[] data, bool isMbc2, CancellationToken ct)
    {
        const int MaxChunkBytes = 4096;
        protocol.TryWriteGbc(0x0000, [0x0A], 2000);
        try
        {
            if (isMbc2)
            {
                byte[] masked = new byte[512];
                Array.Fill(masked, (byte)0x0F);
                int copyLen = Math.Min(512, data.Length);
                for (int i = 0; i < copyLen; i++) masked[i] = (byte)(data[i] & 0x0F);
                if (!protocol.TryWriteGbc(0xA000, masked, 5000))
                    throw new IOException(protocol.DescribeLastAckFailure());
                return;
            }
            int bankCount = Math.Max(1, (data.Length + 0x1FFF) / 0x2000);
            for (int bank = 0; bank < bankCount; bank++)
            {
                ct.ThrowIfCancellationRequested();
                protocol.TryWriteGbc(0x4000, [(byte)bank], 2000);
                int bankBase = bank * 0x2000;
                int bankLen = Math.Min(0x2000, data.Length - bankBase);
                for (int inner = 0; inner < bankLen; inner += MaxChunkBytes)
                {
                    ct.ThrowIfCancellationRequested();
                    int step = Math.Min(MaxChunkBytes, bankLen - inner);
                    byte[] chunk = data.AsSpan(bankBase + inner, step).ToArray();
                    if (!protocol.TryWriteGbc((uint)(0xA000 + inner), chunk, 5000))
                        throw new IOException(protocol.DescribeLastAckFailure());
                }
            }
        }
        finally
        {
            try { protocol.TryWriteGbc(0x4000, [0x00], 2000); } catch { }
            try { protocol.TryWriteGbc(0x0000, [0x00], 2000); } catch { }
        }
    }
}
