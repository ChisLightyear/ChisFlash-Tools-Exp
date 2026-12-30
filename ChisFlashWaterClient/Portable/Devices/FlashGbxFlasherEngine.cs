using System.Buffers.Binary;
using System.Diagnostics;
using ChisFlashWaterClient.Programmers;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal static class FlashGbxCompatibility
{
    internal static FlashGbxCompatReport Evaluate(FlashGbxConfig config, ProgrammerModule? module) =>
        module is null
            ? Evaluate(config, (FlashGbxProgrammerProfile?)null, null)
            : Evaluate(config, module.FlashGbxProfile, module.DisplayName(null));

    internal static FlashGbxCompatReport Evaluate(FlashGbxConfig config, ProgrammerProtocol? protocol)
    {
        if (protocol is null)
            return Evaluate(config, (FlashGbxProgrammerProfile?)null, null);
        var profile = protocol.Value switch
        {
            ProgrammerProtocol.Gbx => FlashGbxProgrammerProfile.LkNative,
            ProgrammerProtocol.BaconBeggar => FlashGbxProgrammerProfile.BeggarBacon,
            ProgrammerProtocol.BaconChisBread => FlashGbxProgrammerProfile.ChisBreadBacon,
            ProgrammerProtocol.Chis => FlashGbxProgrammerProfile.BeggarChis,
            ProgrammerProtocol.GbLink => FlashGbxProgrammerProfile.GbLink,
            _ => FlashGbxProgrammerProfile.Unsupported,
        };
        return Evaluate(config, profile, protocol.Value.ToString());
    }

    internal static FlashGbxCompatReport Evaluate(
        FlashGbxConfig config,
        FlashGbxProgrammerProfile? profile,
        string? programmerName = null)
    {
        if (profile is null)
        {
            return new(
                FlashGbxCompatLevel.OfflineReady,
                ClientText.T("client", "fgbx_compat_offline", "Offline · Ready"));
        }

        if (!profile.Supported)
        {
            return new(
                FlashGbxCompatLevel.UnsupportedProgrammer,
                ClientText.T("client", "fgbx_compat_prog_unsupported", "Unsupported"),
                ClientText.T("client", "fgbx_prog_unsupported",
                    "This programmer does not support FlashGBX custom config read/write. Connect Carbonate, chisburner, WaterLink (GBA), GB-Link, GBxCart RW, GBFlash, Joey Jr, Game Bub, or Bacon."));
        }

        if (!config.SupportsStandardWriteCommands)
        {
            string cmd = string.IsNullOrEmpty(config.CommandSet) ? "CUSTOM" : config.CommandSet;
            return new(
                FlashGbxCompatLevel.ReadOnlyOrBlocked,
                ClientText.Tf("client", "fgbx_compat_readonly_cmd", "Read-only ({0})", cmd),
                ClientText.Tf("client", "fgbx_compat_readonly_cmd_reason",
                    "The '{0}' command set is a proprietary flashcart protocol and cannot be written directly. Read/backup may still work.", cmd));
        }

        string name = string.IsNullOrWhiteSpace(programmerName)
            ? ClientText.T("client", profile.BadgeKey, profile.BadgeFallback)
            : programmerName;

        if ((config.IsDmg || config.VoltageVolts >= 4.0) && !profile.SupportsDmg)
        {
            return new(
                FlashGbxCompatLevel.ReadOnlyOrBlocked,
                ClientText.T("client", "fgbx_compat_gba_only", "GBA 3.3V only"),
                programmerName is not null
                    ? ClientText.Tf("client", "fgbx_gba_only_fmt",
                        "{0} only supports GBA 3.3V cartridges. Switch to a dual-voltage programmer (Carbonate / chisburner / GB-Link / Beggar Bacon / LK).",
                        name)
                    : ClientText.T("client", "fgbx_compat_gba_only_reason",
                        "This programmer only supports GBA 3.3V cartridges. Switch to a dual-voltage programmer (Carbonate / chisburner / GB-Link / Beggar Bacon / LK)."));
        }

        if (!config.IsDmg && !profile.SupportsAgb)
        {
            return new(
                FlashGbxCompatLevel.ReadOnlyOrBlocked,
                ClientText.T("client", "fgbx_compat_dmg_only", "GB/GBC only"),
                ClientText.T("client", "fgbx_compat_dmg_only_reason",
                    "This programmer only supports GB/GBC cartridges. Switch to a dual-voltage or GBA programmer."));
        }

        if ((config.UsesAudioWritePin || config.UsesWrResetWritePin) && profile.WritePins != FlashGbxWritePinSupport.LkFullPins)
        {
            return new(
                FlashGbxCompatLevel.ReadOnlyOrBlocked,
                ClientText.Tf("client", "fgbx_compat_pin_blocked", "Missing {0} WE pin", config.NormalizedWritePin),
                ClientText.Tf("client", "fgbx_compat_pin_blocked_reason",
                    "This config requires the '{0}' write pin, which the current programmer does not expose. Switch to Carbonate (LK C12+) / GBxCart RW / GBFlash / Joey Jr.",
                    config.NormalizedWritePin));
        }

        string? notice = null;
        if (profile.RequiresManualVoltageSwitch || !profile.SupportsStandaloneSaveBus)
        {
            var hints = new List<string>(2);
            if (profile.RequiresManualVoltageSwitch)
            {
                hints.Add(ClientText.Tf("client", "fgbx_compat_manual_voltage_hint",
                    "Verify the onboard voltage switch matches {0:0.#}V before writing.",
                    config.VoltageVolts));
            }
            if (!profile.SupportsStandaloneSaveBus)
            {
                hints.Add(ClientText.T("client", "fgbx_compat_no_save_bus_hint",
                    "Standalone save read/write is not supported on this CDC firmware."));
            }
            notice = string.Join(" · ", hints);
        }

        return new(
            FlashGbxCompatLevel.Full,
            ClientText.T("client", profile.BadgeKey, profile.BadgeFallback),
            Notice: notice);
    }
}

internal interface IFlashGbxBus
{
    bool SupportsAudioWritePin { get; }
    void ConfigureBus(bool isDmg, double voltageVolts, string writePin);
    void PowerCycle(bool isDmg, double voltageVolts);
    void WriteCommands(bool isDmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel);
    byte[] ReadRom(uint byteAddress, int length);
    byte[] ReadGbc(uint byteAddress, int length);
    void WriteRam(uint byteAddress, byte[] data);
    bool TryProgramChunk(bool isDmg, FlashGbxConfig config, uint startAddress, byte[] data, int bufferSize, bool useBufferWrite, CancellationToken ct);
    byte[] ReadGbcMapperRom(GbcMapperSubtype mapper, int romSizeBytes, Action<int, int>? onProgress);
    void ReportProgressBytes(int bytes);
}

internal sealed class WaterFlashGbxBus(WaterDeviceProtocol protocol, Action<int>? transferObserver = null) : IFlashGbxBus
{
    public bool SupportsAudioWritePin => protocol.SupportsFlashGbxAudioWritePin;

    public void ConfigureBus(bool isDmg, double voltageVolts, string writePin) =>
        protocol.ConfigureFlashGbxBus(isDmg, voltageVolts, writePin);

    public void PowerCycle(bool isDmg, double voltageVolts) =>
        protocol.PowerCycleFlashGbxCart(isDmg, voltageVolts);

    public void WriteCommands(bool isDmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel) =>
        protocol.WriteFlashGbxBusCommands(isDmg, commands, useFlashChannel);

    public byte[] ReadRom(uint byteAddress, int length)
    {
        if (length <= 0) return [];
        byte[] buffer = new byte[length];
        int maxChunk = Math.Max(2, protocol.FlashGbxMaxReadChunkBytes);
        if (length <= maxChunk)
        {
            if (!protocol.TryReadRom(byteAddress, buffer, 5000))
                throw new IOException(protocol.DescribeLastAckFailure());
            return buffer;
        }
        int offset = 0;
        while (offset < length)
        {
            int count = Math.Min(maxChunk, length - offset);
            byte[] slice = new byte[count];
            if (!protocol.TryReadRom(byteAddress + (uint)offset, slice, 5000))
                throw new IOException(protocol.DescribeLastAckFailure());
            slice.CopyTo(buffer, offset);
            offset += count;
        }
        return buffer;
    }

    public byte[] ReadGbc(uint byteAddress, int length)
    {
        if (length <= 0) return [];
        byte[] buffer = new byte[length];
        int maxChunk = Math.Max(2, protocol.FlashGbxMaxReadChunkBytes);
        if (length <= maxChunk)
        {
            if (!protocol.TryReadGbc(byteAddress, buffer, 5000))
                throw new IOException(protocol.DescribeLastAckFailure());
            return buffer;
        }
        int offset = 0;
        while (offset < length)
        {
            int count = Math.Min(maxChunk, length - offset);
            byte[] slice = new byte[count];
            if (!protocol.TryReadGbc(byteAddress + (uint)offset, slice, 5000))
                throw new IOException(protocol.DescribeLastAckFailure());
            slice.CopyTo(buffer, offset);
            offset += count;
        }
        return buffer;
    }

    public void WriteRam(uint byteAddress, byte[] data)
    {
        if (!protocol.TryWriteRam(byteAddress, data, 5000))
            throw new IOException(protocol.DescribeLastAckFailure());
    }

    public bool TryProgramChunk(bool isDmg, FlashGbxConfig config, uint startAddress, byte[] data, int bufferSize, bool useBufferWrite, CancellationToken ct) =>
        protocol.TryProgramFlashGbxChunk(isDmg, config, startAddress, data, bufferSize, useBufferWrite, ct);

    public byte[] ReadGbcMapperRom(GbcMapperSubtype mapper, int romSizeBytes, Action<int, int>? onProgress) =>
        OfficialGbcRomReader.Read(protocol, mapper, romSizeBytes, onProgress);

    public void ReportProgressBytes(int bytes) => transferObserver?.Invoke(bytes);
}

internal sealed record FlashGbxIdProbeResult(bool Matched, byte[] ObservedId);

internal sealed record FlashGbxCatalogProbeResult(
    IReadOnlyList<FlashGbxConfig> Matches,
    byte[]? PrimaryObservedId,
    FlashGbxCfiInfo? Cfi);

internal sealed record FlashGbxWriteOptions(
    bool PreferChipErase = false,
    bool VerifyAfterWrite = true,
    int? OverrideCapacityBytes = null,
    FlashGbxCfiInfo? KnownCfi = null,
    Action<int>? Delay = null);

/// <summary>
/// 跨平台 FlashGBX 通用卡带探测、CFI 解析、擦除、写入与回读校验引擎（兼容 LK 原生与 Bacon SPI 总线）。
/// </summary>
internal static class FlashGbxFlasherEngine
{
    private const int ReadChunkBytes = 32 * 1024;
    private const int DmgReadChunkBytes = 16 * 1024;

    internal static GbcMapperSubtype MapMbcToSubtype(int? mbc) => mbc switch
    {
        0x00 => GbcMapperSubtype.RomOnly,
        0x01 or 0x02 or 0x03 => GbcMapperSubtype.Mbc1,
        0x05 or 0x06 => GbcMapperSubtype.Mbc2,
        0x0F or 0x10 or 0x11 or 0x12 or 0x13 => GbcMapperSubtype.Mbc3,
        0x19 or 0x1A or 0x1B or 0x1C or 0x1D or 0x1E => GbcMapperSubtype.Mbc5,
        0x20 => GbcMapperSubtype.Mbc6,
        0x22 => GbcMapperSubtype.Mbc7,
        _ => GbcMapperSubtype.Mbc5,
    };

    internal static void Unlock(IFlashGbxBus bus, FlashGbxConfig config)
    {
        // 先做一次空读唤醒卡带总线（对齐 Flashcart.py:Unlock）
        _ = config.IsDmg ? bus.ReadGbc(0, 1) : bus.ReadRom(0, 2);
        var unlockSteps = config.GetCommands("unlock");
        if (unlockSteps.Count == 0) return;

        foreach (var step in unlockSteps)
        {
            if (step.Address is { } addr && step.Value is { } val)
                bus.WriteCommands(config.IsDmg, [(addr, val)], useFlashChannel: true);
        }
    }

    internal static void Reset(IFlashGbxBus bus, FlashGbxConfig config, bool fullReset = false, int maxAddress = 0x2000000)
    {
        if (fullReset && config.PowerCycle)
        {
            bus.PowerCycle(config.IsDmg, config.VoltageVolts);
            Unlock(bus, config);
            return;
        }

        var resetSteps = config.GetCommands("reset");
        if (resetSteps.Count == 0) return;

        if (fullReset && config.ResetEveryBytes is > 0 and int stepSize && config.FlashSizeBytes > 0)
        {
            for (int baseAddr = 0; baseAddr < config.FlashSizeBytes && baseAddr < maxAddress; baseAddr += stepSize)
            {
                var relocated = new List<(uint, ushort)>(resetSteps.Count);
                foreach (var s in resetSteps)
                {
                    if (s.Address is { } a && s.Value is { } v)
                        relocated.Add(((uint)baseAddr + a, v));
                }
                if (relocated.Count > 0)
                    bus.WriteCommands(config.IsDmg, relocated.ToArray(), useFlashChannel: true);
            }
            return;
        }

        var cmds = ExtractLiteralCommands(resetSteps);
        if (cmds.Length > 0)
            bus.WriteCommands(config.IsDmg, cmds, useFlashChannel: true);
    }

    internal static FlashGbxIdProbeResult ProbeFlashId(IFlashGbxBus bus, FlashGbxConfig config, Action<int>? delay = null)
    {
        if (config.UsesAudioWritePin && !bus.SupportsAudioWritePin)
            return new(false, []);

        var readIdSteps = config.GetCommands("read_identifier");
        if (readIdSteps.Count == 0 || config.FlashIdSets.Count == 0)
            return new(false, []);

        bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);

        // 收集所有待测偏移及所需最大读取长度（-1 表示默认无银行偏移）
        var lengthsByOffset = new Dictionary<int, int>();
        int maxCustomOffset = config.FlashIdOffsets.Count > 0 ? config.FlashIdOffsets.Max() + 1 : 0;
        foreach (var idSet in config.FlashIdSets)
        {
            foreach (var check in idSet.Checks)
            {
                int key = check.Offset ?? -1;
                int needed = Math.Max(check.ExpectedBytes.Length, maxCustomOffset);
                if (!config.IsDmg && (needed & 1) != 0) needed++;
                lengthsByOffset[key] = lengthsByOffset.TryGetValue(key, out int prev)
                    ? Math.Max(prev, needed)
                    : needed;
            }
        }

        var observations = new Dictionary<int, (byte[] Rom, byte[] Id)>();
        bool touchedBank = false;
        try
        {
            foreach (var (offsetKey, len) in lengthsByOffset)
            {
                int? offset = offsetKey < 0 ? null : offsetKey;
                uint readAddr = config.ReadIdentifierAt;
                var cmdList = ExtractLiteralCommands(readIdSteps);
                var resetList = ExtractLiteralCommands(config.GetCommands("reset"));

                if (offset is { } off && config.IsDmg)
                {
                    touchedBank = true;
                    int bank = off / 0x4000;
                    readAddr = 0x4000u + (uint)(off % 0x4000);
                    bus.WriteCommands(true, [(0x2000u, (ushort)(bank & 0xFF)), (0x3000u, (ushort)(bank >> 8))], useFlashChannel: false);
                    cmdList = RelocateCommands(cmdList, readAddr);
                    resetList = RelocateCommands(resetList, readAddr);
                    if (resetList.Length > 0)
                        bus.WriteCommands(true, resetList, useFlashChannel: true);
                }
                else
                {
                    Reset(bus, config, fullReset: false);
                }

                byte[] romSample = config.IsDmg ? bus.ReadGbc(readAddr, len) : bus.ReadRom(readAddr, len);
                try
                {
                    if (offset is null) Unlock(bus, config);
                    bus.WriteCommands(config.IsDmg, cmdList, useFlashChannel: true);
                    delay?.Invoke(1);
                    byte[] idSample = config.IsDmg ? bus.ReadGbc(readAddr, len) : bus.ReadRom(readAddr, len);
                    observations[offsetKey] = (romSample, idSample);
                }
                finally
                {
                    if (resetList.Length > 0)
                        bus.WriteCommands(config.IsDmg, resetList, useFlashChannel: true);
                }
            }
        }
        finally
        {
            if (touchedBank)
            {
                try { bus.WriteCommands(true, [(0x2000u, 0), (0x3000u, 0)], useFlashChannel: false); } catch { }
            }
        }

        bool matched = false;
        foreach (var idSet in config.FlashIdSets)
        {
            bool allChecksOk = true;
            foreach (var check in idSet.Checks)
            {
                var (rom, id) = observations[check.Offset ?? -1];
                byte[] expected = check.ExpectedBytes;
                byte[] idSlice = ExtractIdBytes(id, expected.Length, config.FlashIdOffsets);
                byte[] romSlice = ExtractIdBytes(rom, expected.Length, config.FlashIdOffsets);
                if (!idSlice.AsSpan().SequenceEqual(expected) || idSlice.AsSpan().SequenceEqual(romSlice))
                {
                    allChecksOk = false;
                    break;
                }
            }
            if (allChecksOk)
            {
                matched = true;
                break;
            }
        }

        var firstObs = observations.Values.FirstOrDefault();
        int firstLen = lengthsByOffset.Values.FirstOrDefault();
        byte[] primaryId = firstObs.Id is { Length: > 0 }
            ? ExtractIdBytes(firstObs.Id, Math.Min(firstLen, firstObs.Id.Length), config.FlashIdOffsets)
            : [];
        return new(matched, primaryId);
    }

    internal static FlashGbxCatalogProbeResult ProbeCatalog(
        IFlashGbxBus bus,
        IReadOnlyList<FlashGbxConfig> catalog,
        bool isDmg,
        Action<string>? log = null,
        CancellationToken ct = default,
        Action<int>? delay = null)
    {
        var platform = isDmg ? FlashGbxPlatform.Dmg : FlashGbxPlatform.Agb;
        var candidates = catalog
            .Where(c => c.Platform == platform && c.FlashIdSets.Count > 0 && c.GetCommands("read_identifier").Count > 0)
            .Where(c => !c.UsesAudioWritePin || bus.SupportsAudioWritePin)
            .ToArray();

        if (candidates.Length == 0)
            return new([], null, null);

        var matches = new List<FlashGbxConfig>();
        byte[]? primaryObserved = null;
        var groupCache = new Dictionary<string, (byte[] Rom, byte[] Id)>(StringComparer.Ordinal);

        foreach (var cfg in candidates)
        {
            ct.ThrowIfCancellationRequested();
            // 复杂多偏移/custom 探测走完整 ProbeFlashId；常规无偏移按组去重缓存，大幅减少总线命令次数。
            bool simple = cfg.FlashIdSets.All(s => s.Checks.All(ch => ch.Offset is null)) &&
                          cfg.FlashIdOffsets.Count == 0 &&
                          cfg.GetCommands("unlock").Count == 0;
            if (!simple)
            {
                try
                {
                    var probe = ProbeFlashId(bus, cfg, delay);
                    if (primaryObserved is null && probe.ObservedId.Length > 0)
                        primaryObserved = probe.ObservedId;
                    if (probe.Matched) matches.Add(cfg);
                }
                catch (Exception ex)
                {
                    log?.Invoke($"FlashGBX probe skip ({cfg.FileName}): {ex.Message}");
                }
                continue;
            }

            string key = BuildProbeGroupKey(cfg);
            if (!groupCache.TryGetValue(key, out var obs))
            {
                try
                {
                    bus.ConfigureBus(cfg.IsDmg, cfg.VoltageVolts, cfg.NormalizedWritePin);
                    Reset(bus, cfg, fullReset: false);
                    var rom = cfg.IsDmg ? bus.ReadGbc(cfg.ReadIdentifierAt, 8) : bus.ReadRom(cfg.ReadIdentifierAt, 8);
                    var cmdList = ExtractLiteralCommands(cfg.GetCommands("read_identifier"));
                    var resetList = ExtractLiteralCommands(cfg.GetCommands("reset"));
                    try
                    {
                        bus.WriteCommands(cfg.IsDmg, cmdList, useFlashChannel: true);
                        delay?.Invoke(1);
                        var id = cfg.IsDmg ? bus.ReadGbc(cfg.ReadIdentifierAt, 8) : bus.ReadRom(cfg.ReadIdentifierAt, 8);
                        obs = (rom, id);
                    }
                    finally
                    {
                        if (resetList.Length > 0)
                            bus.WriteCommands(cfg.IsDmg, resetList, useFlashChannel: true);
                    }
                    groupCache[key] = obs;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"FlashGBX group probe skip ({key}): {ex.Message}");
                    continue;
                }
            }

            if (primaryObserved is null && obs.Id.Length > 0)
                primaryObserved = obs.Id.Take(4).ToArray();

            foreach (var idSet in cfg.FlashIdSets)
            {
                var exp = idSet.Checks[0].ExpectedBytes;
                if (exp.Length <= obs.Id.Length &&
                    obs.Id.AsSpan(0, exp.Length).SequenceEqual(exp) &&
                    !obs.Rom.AsSpan(0, exp.Length).SequenceEqual(exp))
                {
                    matches.Add(cfg);
                    break;
                }
            }
        }

        FlashGbxCfiInfo? cfi = null;
        if (matches.Count > 0)
        {
            try
            {
                cfi = ReadCfi(bus, matches[0], delay);
                if (primaryObserved is null && matches[0].FlashIdSets.Count > 0 && matches[0].FlashIdSets[0].Checks.Count > 0)
                    primaryObserved = matches[0].FlashIdSets[0].Checks[0].ExpectedBytes;
            }
            catch (Exception ex)
            {
                log?.Invoke($"FlashGBX CFI read failed: {ex.Message}");
            }
        }

        return new(matches, primaryObserved, cfi);
    }

    internal static FlashGbxCfiInfo? ReadCfi(IFlashGbxBus bus, FlashGbxConfig config, Action<int>? delay = null)
    {
        var cfiCmds = ExtractLiteralCommands(config.GetCommands("read_cfi"));
        if (cfiCmds.Length == 0)
        {
            cfiCmds = config.CommandSet.ToUpperInvariant() switch
            {
                "INTEL" => [(0u, 0x98)],
                "AMD" => [(0xAAu, 0x98)],
                _ => [],
            };
        }
        if (cfiCmds.Length == 0) return null;

        bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);
        try
        {
            bus.WriteCommands(config.IsDmg, cfiCmds, useFlashChannel: true);
            delay?.Invoke(10);
            byte[] buf = config.IsDmg ? bus.ReadGbc(0, 0x400) : bus.ReadRom(0, 0x400);
            return FlashGbxCfiParser.TryParse(buf, out var info) ? info : null;
        }
        finally
        {
            Reset(bus, config, fullReset: false);
        }
    }

    internal static byte[] ReadRom(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        int lengthBytes,
        Action<long, long>? onProgress = null,
        CancellationToken ct = default)
    {
        if (lengthBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(lengthBytes), "ROM read length must be positive.");

        bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);
        Reset(bus, config, fullReset: false);

        if (config.IsDmg)
        {
            var mapper = MapMbcToSubtype(config.MbcType);
            long done = 0;
            return bus.ReadGbcMapperRom(mapper, lengthBytes, (_, count) =>
            {
                ct.ThrowIfCancellationRequested();
                done += count;
                onProgress?.Invoke(done, lengthBytes);
            });
        }

        byte[] output = new byte[lengthBytes];
        int offset = 0;
        while (offset < lengthBytes)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(ReadChunkBytes, lengthBytes - offset);
            byte[] chunk = bus.ReadRom((uint)offset, count);
            chunk.AsSpan(0, count).CopyTo(output.AsSpan(offset, count));
            offset += count;
            bus.ReportProgressBytes(count);
            onProgress?.Invoke(offset, lengthBytes);
        }
        return output;
    }

    internal static IReadOnlyList<(uint Offset, int Size)> BuildSectorTable(
        FlashGbxConfig config,
        int coverLengthBytes,
        FlashGbxCfiInfo? cfi)
    {
        IReadOnlyList<FlashGbxSectorRegion>? regions = config.SectorRegions.Count > 0
            ? config.SectorRegions
            : (cfi is { EraseRegions.Count: > 0 } ? cfi.EraseRegions : null);

        var result = new List<(uint Offset, int Size)>();
        long cursor = 0;
        if (regions is not null)
        {
            foreach (var region in regions)
            {
                for (int i = 0; i < region.SectorCount && cursor < coverLengthBytes; i++)
                {
                    result.Add(((uint)cursor, region.SectorSizeBytes));
                    cursor += region.SectorSizeBytes;
                }
            }
        }
        else if (config.FixedSectorSizeBytes is > 0 and int fixedSz)
        {
            while (cursor < coverLengthBytes)
            {
                result.Add(((uint)cursor, fixedSz));
                cursor += fixedSz;
            }
        }
        return result;
    }

    internal static void EraseChip(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        Action<string, double>? onProgress = null,
        CancellationToken ct = default,
        Action<int>? delay = null)
    {
        var steps = config.GetCommands("chip_erase");
        if (steps.Count == 0)
            throw new NotSupportedException(ClientText.T("client", "fgbx_err_no_chip_erase",
                "This FlashGBX config does not support full chip erase."));

        var waits = config.GetWaitFor("chip_erase_wait_for");
        var delayFn = delay ?? Thread.Sleep;
        bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);
        Reset(bus, config, fullReset: true);
        onProgress?.Invoke(ClientText.T("client", "fgbx_stage_chip_erase", "Erasing chip…"), 0);

        for (int i = 0; i < steps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var step = steps[i];
            if (step.Address is { } addr && step.Value is { } val)
            {
                ApplyPinOverride(bus, config, step.WritePinOverride);
                bus.WriteCommands(config.IsDmg, [(addr, val)], useFlashChannel: true);
                if (step.WritePinOverride is not null)
                    bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);
            }

            if (i < waits.Count && waits[i].Address is { } wAddr && waits[i].ExpectedValue is { } wExpected)
            {
                WaitForStatus(bus, config, wAddr, wExpected, waits[i].Mask,
                    timeoutMs: Math.Max(5000, config.ChipEraseTimeoutSeconds * 1000),
                    pollMs: 250, ct, delayFn, onProgress);
            }
        }

        Reset(bus, config, fullReset: true);
        onProgress?.Invoke(ClientText.T("client", "fgbx_stage_chip_erase", "Erasing chip…"), 100);
    }

    internal static void EraseSectors(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        int coverLengthBytes,
        FlashGbxCfiInfo? cfi,
        Action<string, double>? onProgress = null,
        CancellationToken ct = default,
        Action<int>? delay = null)
    {
        var steps = config.GetCommands("sector_erase");
        if (steps.Count == 0)
            throw new NotSupportedException(ClientText.T("client", "fgbx_err_no_sector_erase",
                "This FlashGBX config does not support sector erase."));

        var sectors = BuildSectorTable(config, coverLengthBytes, cfi);
        if (sectors.Count == 0)
            throw new InvalidOperationException(ClientText.T("client", "fgbx_err_no_sector_map",
                "Cannot determine the flash sector map (neither fixed sector_size nor valid CFI was found)."));

        var waits = config.GetWaitFor("sector_erase_wait_for");
        var delayFn = delay ?? Thread.Sleep;
        bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);
        Reset(bus, config, fullReset: false);

        for (int sIdx = 0; sIdx < sectors.Count; sIdx++)
        {
            ct.ThrowIfCancellationRequested();
            uint physAddr = sectors[sIdx].Offset;
            uint sectorCmdAddr = physAddr;
            if (config.IsDmg)
            {
                int bank = (int)(physAddr / 0x4000);
                sectorCmdAddr = config.StartAddr + (physAddr % 0x4000);
                bus.WriteCommands(true, [(0x2000u, (ushort)(bank & 0xFF)), (0x3000u, (ushort)(bank >> 8))], useFlashChannel: false);
            }

            onProgress?.Invoke(
                ClientText.Tf("client", "fgbx_stage_sector_erase", "Erasing sector {0}/{1}…", sIdx + 1, sectors.Count),
                (double)sIdx / sectors.Count * 100.0);

            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                uint? addr = FlashGbxConfigParser.ResolveSymbolicAddress(step.Address, step.AddressSymbol, sectorCmdAddr, sectorCmdAddr);
                if (addr is { } resolved && step.Value is { } val)
                {
                    ApplyPinOverride(bus, config, step.WritePinOverride);
                    bus.WriteCommands(config.IsDmg, [(resolved, val)], useFlashChannel: true);
                    if (step.WritePinOverride is not null)
                        bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);
                }

                if (i < waits.Count && waits[i].ExpectedValue is { } wExpected)
                {
                    uint? wAddr = FlashGbxConfigParser.ResolveSymbolicAddress(waits[i].Address, waits[i].AddressSymbol, sectorCmdAddr, sectorCmdAddr);
                    if (wAddr is { } resolvedWait)
                    {
                        WaitForStatus(bus, config, resolvedWait, wExpected, waits[i].Mask,
                            timeoutMs: 8000, pollMs: 50, ct, delayFn, null);
                    }
                }
            }
        }

        Reset(bus, config, fullReset: false);
        onProgress?.Invoke(ClientText.T("client", "fgbx_stage_sector_erase_done", "Erase complete"), 100);
    }

    internal static void WriteRom(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        byte[] romData,
        FlashGbxWriteOptions options,
        Action<string, double, long>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!config.SupportsStandardWriteCommands)
            throw new NotSupportedException(ClientText.Tf("client", "fgbx_compat_readonly_cmd_reason",
                "The '{0}' command set is a proprietary flashcart protocol and cannot be written directly.", config.CommandSet));

        int effectiveCap = options.OverrideCapacityBytes ?? options.KnownCfi?.DeviceSizeBytes ?? config.FlashSizeBytes;
        if (effectiveCap > 0 && romData.Length > effectiveCap)
            throw new InvalidDataException(ClientText.Tf("client", "fgbx_err_rom_too_large",
                "ROM size ({0:0.##} MiB) exceeds cartridge capacity ({1:0.##} MiB).",
                romData.Length / 1048576d, effectiveCap / 1048576d));

        var delayFn = options.Delay ?? Thread.Sleep;
        bus.ConfigureBus(config.IsDmg, config.VoltageVolts, config.NormalizedWritePin);
        Unlock(bus, config);

        // 1. 擦除阶段
        var cfi = options.KnownCfi;
        if (options.PreferChipErase && config.SupportsChipErase || (!config.SupportsSectorErase && config.SupportsChipErase))
        {
            EraseChip(bus, config, (stage, pct) => onProgress?.Invoke(stage, pct * 0.25, 0), ct, delayFn);
        }
        else if (config.SupportsSectorErase)
        {
            if (cfi is null && config.SectorSizeFromCfi && config.SectorRegions.Count == 0)
                cfi = ReadCfi(bus, config, delayFn);
            EraseSectors(bus, config, romData.Length, cfi, (stage, pct) => onProgress?.Invoke(stage, pct * 0.25, 0), ct, delayFn);
        }

        // 2. 写入阶段
        int? bufSize = config.BufferSizeBytes ?? cfi?.BufferSizeBytes;
        bool useBuffer = config.SupportsBufferWrite && bufSize is > 0;
        int effectiveBuf = useBuffer ? bufSize!.Value : 0;
        string writeStage = ClientText.T("client", "fgbx_stage_writing", "Writing ROM…");
        int chunkUnit = config.IsDmg ? 0x4000 : ReadChunkBytes;
        long written = 0;

        while (written < romData.Length)
        {
            ct.ThrowIfCancellationRequested();
            int offset = (int)written;
            int chunkLen = Math.Min(chunkUnit, romData.Length - offset);
            uint bankStartAddr = (uint)offset;

            if (config.IsDmg)
            {
                int bank = config.FirstBank + offset / 0x4000;
                bus.WriteCommands(true, [(0x2000u, (ushort)(bank & 0xFF)), (0x3000u, (ushort)(bank >> 8))], useFlashChannel: false);
                bankStartAddr = config.StartAddr;
            }

            byte[] slice = new byte[chunkLen];
            romData.AsSpan(offset, chunkLen).CopyTo(slice);

            bool fastHandled = bus.TryProgramChunk(config.IsDmg, config, bankStartAddr, slice, effectiveBuf, useBuffer, ct);
            if (!fastHandled)
            {
                WriteChunkGeneric(bus, config, bankStartAddr, slice, effectiveBuf, useBuffer, ct, delayFn);
            }

            written += chunkLen;
            bus.ReportProgressBytes(chunkLen);
            double pct = 25.0 + (options.VerifyAfterWrite ? 55.0 : 75.0) * written / romData.Length;
            onProgress?.Invoke(writeStage, pct, written);
        }

        Reset(bus, config, fullReset: true);

        // 3. 可选全量回读校验
        if (options.VerifyAfterWrite)
        {
            string verifyStage = ClientText.T("client", "fgbx_stage_verify", "Verifying ROM…");
            byte[] readback = ReadRom(bus, config, romData.Length, (done, total) =>
            {
                double pct = 80.0 + 20.0 * done / Math.Max(1, total);
                onProgress?.Invoke(verifyStage, pct, done);
            }, ct);
            for (int i = 0; i < romData.Length; i++)
            {
                if (readback[i] != romData[i])
                {
                    throw new InvalidDataException(ClientText.Tf("client", "fgbx_err_verify_mismatch",
                        "ROM verification failed at offset 0x{0:X6} (read 0x{1:X2}, expected 0x{2:X2}).",
                        i, readback[i], romData[i]));
                }
            }
        }

        onProgress?.Invoke(ClientText.T("client", "fgbx_stage_done", "Done"), 100, romData.Length);
    }

    private static void WriteChunkGeneric(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        uint startAddr,
        byte[] data,
        int bufferSize,
        bool useBuffer,
        CancellationToken ct,
        Action<int> delayFn)
    {
        int wordUnit = config.IsDmg ? 1 : 2;
        if (useBuffer && bufferSize > 0 && config.SupportsBufferWrite)
        {
            var steps = config.GetCommands("buffer_write");
            var waits = config.GetWaitFor("buffer_write_wait_for");
            int pos = 0;
            while (pos < data.Length)
            {
                ct.ThrowIfCancellationRequested();
                int len = Math.Min(bufferSize, data.Length - pos);
                uint pa = startAddr + (uint)pos;
                bool allBlank = data.AsSpan(pos, len).IndexOfAnyExcept((byte)0xFF) < 0;
                if (!allBlank)
                {
                    ExecuteProgramSteps(bus, config, steps, waits, startAddr, pa, data.AsSpan(pos, len), wordUnit, ct, delayFn);
                }
                pos += len;
            }
            return;
        }

        var singleSteps = config.GetCommands("single_write");
        var singleWaits = config.GetWaitFor("single_write_wait_for");
        for (int pos = 0; pos < data.Length; pos += wordUnit)
        {
            ct.ThrowIfCancellationRequested();
            uint pa = startAddr + (uint)pos;
            var unitData = data.AsSpan(pos, Math.Min(wordUnit, data.Length - pos));
            bool blank = unitData.IndexOfAnyExcept((byte)0xFF) < 0;
            if (blank) continue;
            ExecuteProgramSteps(bus, config, singleSteps, singleWaits, startAddr, pa, unitData, wordUnit, ct, delayFn);
        }
    }

    private static void ExecuteProgramSteps(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        IReadOnlyList<FlashGbxCommandStep> steps,
        IReadOnlyList<FlashGbxWaitStep> waits,
        uint sectorAddr,
        uint programAddr,
        ReadOnlySpan<byte> payload,
        int wordUnit,
        CancellationToken ct,
        Action<int> delayFn)
    {
        ushort lastWord = wordUnit == 2 && payload.Length >= 2
            ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(payload.Length - 2, 2))
            : payload[^1];
        ushort wordCount = (ushort)Math.Max(1, payload.Length / wordUnit);

        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (string.Equals(step.ValueSymbol, "PD", StringComparison.OrdinalIgnoreCase))
            {
                var dataCmds = new List<(uint, ushort)>(wordCount);
                for (int off = 0; off < payload.Length; off += wordUnit)
                {
                    ushort val = wordUnit == 2 && off + 1 < payload.Length
                        ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(off, 2))
                        : payload[off];
                    dataCmds.Add((programAddr + (uint)off, val));
                }
                bus.WriteCommands(config.IsDmg, dataCmds.ToArray(), useFlashChannel: true);
            }
            else if (string.Equals(step.ValueSymbol, "BS", StringComparison.OrdinalIgnoreCase))
            {
                uint addr = FlashGbxConfigParser.ResolveSymbolicAddress(step.Address, step.AddressSymbol, sectorAddr, programAddr) ?? sectorAddr;
                bus.WriteCommands(config.IsDmg, [(addr, (ushort)(wordCount - 1))], useFlashChannel: true);
            }
            else if (step.Value is { } val)
            {
                uint? addr = FlashGbxConfigParser.ResolveSymbolicAddress(step.Address, step.AddressSymbol, sectorAddr, programAddr);
                if (addr is { } resolved)
                    bus.WriteCommands(config.IsDmg, [(resolved, val)], useFlashChannel: true);
            }

            if (i < waits.Count)
            {
                var w = waits[i];
                uint? wAddr = FlashGbxConfigParser.ResolveSymbolicAddress(w.Address, w.AddressSymbol, sectorAddr, programAddr);
                if (wAddr is { } resolvedWait)
                {
                    ushort expected = string.Equals(w.ExpectedSymbol, "PD", StringComparison.OrdinalIgnoreCase)
                        ? lastWord
                        : (w.ExpectedValue ?? (ushort)0);
                    if (w.Mask != 0)
                        WaitForStatus(bus, config, resolvedWait, expected, w.Mask, timeoutMs: 1000, pollMs: 1, ct, delayFn, null);
                }
            }
        }
    }

    private static void WaitForStatus(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        uint address,
        ushort expected,
        ushort mask,
        int timeoutMs,
        int pollMs,
        CancellationToken ct,
        Action<int> delayFn,
        Action<string, double>? onProgress)
    {
        long startedAt = Stopwatch.GetTimestamp();
        ushort lastSr = 0;
        var srCmds = config.WaitReadStatusRegister
            ? ExtractLiteralCommands(config.GetCommands("read_status_register"))
            : [];

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (srCmds.Length > 0)
            {
                var redirected = srCmds.Select(c => (address, c.Value)).ToArray();
                bus.WriteCommands(config.IsDmg, redirected, useFlashChannel: true);
            }

            // 先执行一次空读再采样状态寄存器（对齐 Flashcart.py 防山寨芯片残留值）
            _ = config.IsDmg ? bus.ReadGbc(address, 2) : bus.ReadRom(address, 2);
            byte[] sample = config.IsDmg ? bus.ReadGbc(address, 2) : bus.ReadRom(address, 2);
            lastSr = sample.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(sample) : sample[0];

            if ((lastSr & mask) == (expected & mask))
                return;

            double elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            if (elapsedMs >= timeoutMs)
            {
                throw new TimeoutException(ClientText.Tf("client", "fgbx_err_sr_timeout",
                    "Flash operation timed out at 0x{0:X6} (status=0x{1:X4}, expected=0x{2:X4}, mask=0x{3:X4}).",
                    address, lastSr, expected, mask));
            }
            if (pollMs >= 50)
                onProgress?.Invoke(ClientText.T("client", "fgbx_stage_chip_erase", "Erasing chip…"), Math.Min(98, elapsedMs / timeoutMs * 100.0));
            delayFn(pollMs);
        }
    }

    private static void ApplyPinOverride(IFlashGbxBus bus, FlashGbxConfig config, string? pinOverride)
    {
        if (!string.IsNullOrWhiteSpace(pinOverride))
            bus.ConfigureBus(config.IsDmg, config.VoltageVolts, pinOverride);
    }

    private static (uint Address, ushort Value)[] ExtractLiteralCommands(IReadOnlyList<FlashGbxCommandStep> steps)
    {
        var list = new List<(uint, ushort)>(steps.Count);
        foreach (var s in steps)
        {
            if (s.Address is { } a && s.Value is { } v)
                list.Add((a, v));
        }
        return list.ToArray();
    }

    private static (uint Address, ushort Value)[] RelocateCommands((uint Address, ushort Value)[] commands, uint newBase)
    {
        if (commands.Length == 0) return commands;
        uint oldBase = commands[0].Address;
        var res = new (uint, ushort)[commands.Length];
        for (int i = 0; i < commands.Length; i++)
            res[i] = (commands[i].Address == oldBase ? newBase : commands[i].Address, commands[i].Value);
        return res;
    }

    private static byte[] ExtractIdBytes(byte[] buffer, int length, IReadOnlyList<int> offsets)
    {
        if (offsets.Count == 0)
            return buffer.Length <= length ? buffer.ToArray() : buffer[..length];
        var list = new List<byte>(Math.Min(length, offsets.Count));
        for (int i = 0; i < length && i < offsets.Count; i++)
        {
            int off = offsets[i];
            if (off >= 0 && off < buffer.Length)
                list.Add(buffer[off]);
        }
        return list.ToArray();
    }

    private static string BuildProbeGroupKey(FlashGbxConfig cfg)
    {
        var rid = cfg.GetCommands("read_identifier");
        string seq = string.Join(";", rid.Select(s => $"{s.Address:X}={s.Value:X}"));
        return $"{cfg.Platform}|{cfg.VoltageVolts:0.##}|{cfg.NormalizedWritePin}|{cfg.ReadIdentifierAt:X}|{seq}";
    }

    internal static byte[] ReadAgbRange(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        uint startOffset,
        int lengthBytes,
        CancellationToken ct = default)
    {
        if (config.IsDmg)
            throw new NotSupportedException("ReadAgbRange is only valid for AGB configurations.");
        if (lengthBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(lengthBytes));

        bus.ConfigureBus(false, config.VoltageVolts, config.NormalizedWritePin);
        Reset(bus, config, fullReset: false);

        byte[] output = new byte[lengthBytes];
        int offset = 0;
        while (offset < lengthBytes)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(ReadChunkBytes, lengthBytes - offset);
            byte[] chunk = bus.ReadRom(startOffset + (uint)offset, count);
            chunk.AsSpan(0, count).CopyTo(output.AsSpan(offset, count));
            offset += count;
            bus.ReportProgressBytes(count);
        }
        return output;
    }

    internal static void RewriteAgbRange(
        IFlashGbxBus bus,
        FlashGbxConfig config,
        uint startOffset,
        byte[] patchData,
        FlashGbxWriteOptions options,
        CancellationToken ct = default)
    {
        if (config.IsDmg)
            throw new NotSupportedException("RewriteAgbRange is only valid for AGB configurations.");
        if (patchData.Length == 0)
            return;
        if (!config.SupportsStandardWriteCommands || !config.SupportsSectorErase)
            throw new NotSupportedException(ClientText.T("client", "fgbx_err_no_sector_erase",
                "This FlashGBX config does not support sector erase."));

        var delayFn = options.Delay ?? Thread.Sleep;
        bus.ConfigureBus(false, config.VoltageVolts, config.NormalizedWritePin);
        Reset(bus, config, fullReset: false);

        var cfi = options.KnownCfi;
        if (cfi is null && config.SectorSizeFromCfi && config.SectorRegions.Count == 0)
            cfi = ReadCfi(bus, config, delayFn);

        uint endExclusive = checked(startOffset + (uint)patchData.Length);
        var allSectors = BuildSectorTable(config, checked((int)endExclusive), cfi);
        var affected = allSectors
            .Where(s => (ulong)s.Offset + (uint)s.Size > startOffset && s.Offset < endExclusive)
            .ToList();
        if (affected.Count == 0)
            throw new InvalidOperationException(ClientText.T("client", "fgbx_err_no_sector_map",
                "Cannot determine the flash sector map (neither fixed sector_size nor valid CFI was found)."));

        var sectorImages = new List<(uint Offset, byte[] Data)>(affected.Count);
        foreach (var sec in affected)
        {
            byte[] secBuf = ReadAgbRange(bus, config, sec.Offset, sec.Size, ct);
            uint overlapStart = Math.Max(sec.Offset, startOffset);
            uint overlapEnd = Math.Min(sec.Offset + (uint)sec.Size, endExclusive);
            int patchPos = (int)(overlapStart - startOffset);
            int secPos = (int)(overlapStart - sec.Offset);
            int copyLen = (int)(overlapEnd - overlapStart);
            patchData.AsSpan(patchPos, copyLen).CopyTo(secBuf.AsSpan(secPos, copyLen));
            sectorImages.Add((sec.Offset, secBuf));
        }

        Unlock(bus, config);
        var eraseSteps = config.GetCommands("sector_erase");
        var eraseWaits = config.GetWaitFor("sector_erase_wait_for");
        int? bufSize = config.BufferSizeBytes ?? cfi?.BufferSizeBytes;
        bool useBuffer = config.SupportsBufferWrite && bufSize is > 0;
        int effectiveBuf = useBuffer ? bufSize!.Value : 0;

        foreach (var (secOffset, secData) in sectorImages)
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < eraseSteps.Count; i++)
            {
                var step = eraseSteps[i];
                uint? addr = FlashGbxConfigParser.ResolveSymbolicAddress(step.Address, step.AddressSymbol, secOffset, secOffset);
                if (addr is { } resolved && step.Value is { } val)
                {
                    ApplyPinOverride(bus, config, step.WritePinOverride);
                    bus.WriteCommands(false, [(resolved, val)], useFlashChannel: true);
                    if (step.WritePinOverride is not null)
                        bus.ConfigureBus(false, config.VoltageVolts, config.NormalizedWritePin);
                }
                if (i < eraseWaits.Count && eraseWaits[i].ExpectedValue is { } wExpected)
                {
                    uint? wAddr = FlashGbxConfigParser.ResolveSymbolicAddress(eraseWaits[i].Address, eraseWaits[i].AddressSymbol, secOffset, secOffset);
                    if (wAddr is { } resolvedWait)
                        WaitForStatus(bus, config, resolvedWait, wExpected, eraseWaits[i].Mask, 8000, 50, ct, delayFn, null);
                }
            }

            int pos = 0;
            while (pos < secData.Length)
            {
                ct.ThrowIfCancellationRequested();
                int chunkLen = Math.Min(ReadChunkBytes, secData.Length - pos);
                byte[] slice = secData.AsSpan(pos, chunkLen).ToArray();
                uint chunkAddr = secOffset + (uint)pos;
                if (!bus.TryProgramChunk(false, config, chunkAddr, slice, effectiveBuf, useBuffer, ct))
                    WriteChunkGeneric(bus, config, chunkAddr, slice, effectiveBuf, useBuffer, ct, delayFn);
                pos += chunkLen;
                bus.ReportProgressBytes(chunkLen);
            }
        }

        Reset(bus, config, fullReset: true);
        if (options.VerifyAfterWrite)
        {
            byte[] verify = ReadAgbRange(bus, config, startOffset, patchData.Length, ct);
            for (int i = 0; i < patchData.Length; i++)
            {
                if (verify[i] != patchData[i])
                {
                    throw new InvalidDataException(ClientText.Tf("client", "fgbx_err_verify_mismatch",
                        "ROM verification failed at offset 0x{0:X6} (read 0x{1:X2}, expected 0x{2:X2}).",
                        startOffset + (uint)i, verify[i], patchData[i]));
                }
            }
        }
    }
}
