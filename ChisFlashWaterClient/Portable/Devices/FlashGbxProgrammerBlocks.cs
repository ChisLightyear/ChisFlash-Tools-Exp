using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal enum FlashGbxPowerControlMode
{
    None,
    GbaFixed33V,
    ChisPowerCommand,
    LkNative,
    BaconDualVoltage,
}

internal enum FlashGbxWritePinSupport
{
    WrOnly,
    LkFullPins,
}

internal enum FlashGbxFastProgramMode
{
    None,
    StandardAmdBus,
    LkFirmwareEngine,
}

internal enum FlashGbxSessionOpenMode
{
    Standard,
    CarbonatePreferLk,
    GbLinkByPlatform,
}

/// <summary>
/// 烧录器的 FlashGBX 能力声明积木：供兼容性评估、会话路由与传输层原语共同读取。
/// </summary>
internal sealed record FlashGbxProgrammerProfile(
    bool Supported,
    bool SupportsAgb,
    bool SupportsDmg,
    bool SupportsStandaloneSaveBus,
    FlashGbxWritePinSupport WritePins,
    FlashGbxPowerControlMode PowerControl,
    FlashGbxFastProgramMode FastProgram,
    FlashGbxSessionOpenMode OpenMode,
    string BadgeKey,
    string BadgeFallback,
    bool RequiresManualVoltageSwitch = false,
    bool SupportsHardwarePowerCycle = false,
    int MaxReadChunkBytes = 32 * 1024,
    int MaxProgramChunkBytes = 32 * 1024,
    ushort MaxGbaFastBufferBytes = 512,
    ushort MaxDmgFastBufferBytes = 512)
{
    internal static readonly FlashGbxProgrammerProfile Unsupported = new(
        Supported: false,
        SupportsAgb: false,
        SupportsDmg: false,
        SupportsStandaloneSaveBus: false,
        WritePins: FlashGbxWritePinSupport.WrOnly,
        PowerControl: FlashGbxPowerControlMode.None,
        FastProgram: FlashGbxFastProgramMode.None,
        OpenMode: FlashGbxSessionOpenMode.Standard,
        BadgeKey: "fgbx_compat_prog_unsupported",
        BadgeFallback: "Unsupported");

    internal static readonly FlashGbxProgrammerProfile LkNative = new(
        Supported: true,
        SupportsAgb: true,
        SupportsDmg: true,
        SupportsStandaloneSaveBus: true,
        WritePins: FlashGbxWritePinSupport.LkFullPins,
        PowerControl: FlashGbxPowerControlMode.LkNative,
        FastProgram: FlashGbxFastProgramMode.LkFirmwareEngine,
        OpenMode: FlashGbxSessionOpenMode.Standard,
        BadgeKey: "fgbx_compat_full",
        BadgeFallback: "Full FlashGBX support",
        SupportsHardwarePowerCycle: true,
        MaxReadChunkBytes: 32 * 1024,
        MaxProgramChunkBytes: 32 * 1024);

    internal static readonly FlashGbxProgrammerProfile CarbonateDualMode = new(
        Supported: true,
        SupportsAgb: true,
        SupportsDmg: true,
        SupportsStandaloneSaveBus: true,
        WritePins: FlashGbxWritePinSupport.LkFullPins,
        PowerControl: FlashGbxPowerControlMode.ChisPowerCommand,
        FastProgram: FlashGbxFastProgramMode.LkFirmwareEngine,
        OpenMode: FlashGbxSessionOpenMode.CarbonatePreferLk,
        BadgeKey: "fgbx_compat_carbonate_full",
        BadgeFallback: "Carbonate · Full support",
        SupportsHardwarePowerCycle: true,
        MaxReadChunkBytes: 4096,
        MaxProgramChunkBytes: 4096);

    internal static readonly FlashGbxProgrammerProfile BeggarChis = new(
        Supported: true,
        SupportsAgb: true,
        SupportsDmg: true,
        SupportsStandaloneSaveBus: true,
        WritePins: FlashGbxWritePinSupport.WrOnly,
        PowerControl: FlashGbxPowerControlMode.None,
        FastProgram: FlashGbxFastProgramMode.StandardAmdBus,
        OpenMode: FlashGbxSessionOpenMode.Standard,
        BadgeKey: "fgbx_compat_chis_full",
        BadgeFallback: "ChisBurner · /WR",
        RequiresManualVoltageSwitch: true,
        SupportsHardwarePowerCycle: false,
        MaxReadChunkBytes: 4096,
        MaxProgramChunkBytes: 4096);

    internal static readonly FlashGbxProgrammerProfile WaterLinkCdc = new(
        Supported: true,
        SupportsAgb: true,
        SupportsDmg: false,
        SupportsStandaloneSaveBus: false,
        WritePins: FlashGbxWritePinSupport.WrOnly,
        PowerControl: FlashGbxPowerControlMode.GbaFixed33V,
        FastProgram: FlashGbxFastProgramMode.StandardAmdBus,
        OpenMode: FlashGbxSessionOpenMode.Standard,
        BadgeKey: "fgbx_compat_waterlink_gba",
        BadgeFallback: "WaterLink · GBA ROM",
        SupportsHardwarePowerCycle: false,
        MaxReadChunkBytes: 4096,
        MaxProgramChunkBytes: 4096);

    internal static readonly FlashGbxProgrammerProfile GbLink = new(
        Supported: true,
        SupportsAgb: true,
        SupportsDmg: true,
        SupportsStandaloneSaveBus: true,
        WritePins: FlashGbxWritePinSupport.WrOnly,
        PowerControl: FlashGbxPowerControlMode.None,
        FastProgram: FlashGbxFastProgramMode.StandardAmdBus,
        OpenMode: FlashGbxSessionOpenMode.GbLinkByPlatform,
        BadgeKey: "fgbx_compat_gblink_full",
        BadgeFallback: "GB-Link · /WR",
        SupportsHardwarePowerCycle: false,
        MaxReadChunkBytes: 4096,
        MaxProgramChunkBytes: 4096,
        MaxGbaFastBufferBytes: 512,
        MaxDmgFastBufferBytes: 0);

    internal static readonly FlashGbxProgrammerProfile BeggarBacon = new(
        Supported: true,
        SupportsAgb: true,
        SupportsDmg: true,
        SupportsStandaloneSaveBus: true,
        WritePins: FlashGbxWritePinSupport.WrOnly,
        PowerControl: FlashGbxPowerControlMode.BaconDualVoltage,
        FastProgram: FlashGbxFastProgramMode.StandardAmdBus,
        OpenMode: FlashGbxSessionOpenMode.Standard,
        BadgeKey: "fgbx_compat_bacon_full",
        BadgeFallback: "Bacon · Supported",
        SupportsHardwarePowerCycle: true);

    internal static readonly FlashGbxProgrammerProfile ChisBreadBacon = new(
        Supported: true,
        SupportsAgb: true,
        SupportsDmg: false,
        SupportsStandaloneSaveBus: true,
        WritePins: FlashGbxWritePinSupport.WrOnly,
        PowerControl: FlashGbxPowerControlMode.GbaFixed33V,
        FastProgram: FlashGbxFastProgramMode.StandardAmdBus,
        OpenMode: FlashGbxSessionOpenMode.Standard,
        BadgeKey: "fgbx_compat_bacon_full",
        BadgeFallback: "Bacon · Supported",
        SupportsHardwarePowerCycle: true);
}

/// <summary>
/// 跨传输层复用的 FlashGBX 总线原语积木（引脚校验、命令下发、标准 AMD 高速切片写入）。
/// </summary>
internal static class FlashGbxBusPrimitives
{
    internal static string NormalizeWritePin(string? writePin) =>
        string.IsNullOrWhiteSpace(writePin) ? "WR" : writePin.Trim().ToUpperInvariant();

    internal static void ValidateWritePin(
        string? writePin,
        FlashGbxWritePinSupport support,
        string programmerName,
        bool isCarbonateChisFallback = false)
    {
        string pin = NormalizeWritePin(writePin);
        if (support == FlashGbxWritePinSupport.LkFullPins) return;
        if (pin is not ("AUDIO" or "VIN" or "WR+RESET")) return;

        if (isCarbonateChisFallback)
        {
            throw new NotSupportedException(ClientText.Tf(
                "client",
                "fgbx_carbonate_fallback_pin",
                "Carbonate is running in legacy Chis fallback mode and cannot switch the '{0}' write pin. Update firmware to C12+ for native LK mode.",
                pin));
        }

        throw new NotSupportedException(ClientText.Tf(
            "client",
            "fgbx_pin_unsupported_fmt",
            "{0} does not expose the '{1}' write pin. Switch to Carbonate (LK C12+) / GBxCart RW / GBFlash / Joey Jr.",
            programmerName,
            pin));
    }

    internal static void WriteStandardBusCommands(
        ICartridgeBusTransport bus,
        bool isDmg,
        ReadOnlySpan<(uint Address, ushort Value)> commands,
        int timeoutMs = 2000)
    {
        if (commands.IsEmpty) return;
        if (!isDmg)
        {
            var words = new (uint WordAddress, ushort Value)[commands.Length];
            for (int i = 0; i < commands.Length; i++)
                words[i] = (commands[i].Address >> 1, commands[i].Value);
            if (!bus.TryWriteGbaNorCommands(words, timeoutMs))
                throw new IOException(bus.DescribeLastAckFailure());
            return;
        }

        foreach (var (address, value) in commands)
        {
            if (!bus.TryWriteGbc(address, [(byte)(value & 0xFF)], timeoutMs))
                throw new IOException(bus.DescribeLastAckFailure());
        }
    }

    internal static bool IsStandardAmdFastWritable(
        FlashGbxConfig config,
        bool useBufferWrite,
        ushort maxBufferBytes,
        out bool willUseBufferWrite)
    {
        willUseBufferWrite = false;
        if (!string.Equals(config.CommandSet, "AMD", StringComparison.OrdinalIgnoreCase)) return false;
        if (config.FlashCommandsOnBank1 || config.UsesAudioWritePin || config.UsesWrResetWritePin || config.IsF2A)
            return false;

        if (useBufferWrite && maxBufferBytes > 0 && config.SupportsBufferWrite)
        {
            var buf = config.GetCommands("buffer_write");
            if (buf.Count >= 6 &&
                buf[0].Address == 0xAAA && buf[0].Value == 0xAA &&
                buf[1].Address == 0x555 && buf[1].Value == 0x55 &&
                string.Equals(buf[2].AddressSymbol, "SA", StringComparison.OrdinalIgnoreCase) && buf[2].Value == 0x25 &&
                string.Equals(buf[5].AddressSymbol, "SA", StringComparison.OrdinalIgnoreCase) && buf[5].Value == 0x29)
            {
                willUseBufferWrite = true;
                return true;
            }
        }

        if (config.SupportsSingleWrite)
        {
            var single = config.GetCommands("single_write");
            if (single.Count >= 3 &&
                single[0].Address == 0xAAA && single[0].Value == 0xAA &&
                single[1].Address == 0x555 && single[1].Value == 0x55 &&
                single[2].Address == 0xAAA && single[2].Value == 0xA0)
            {
                willUseBufferWrite = false;
                return true;
            }
        }

        return false;
    }

    internal static bool TryProgramStandardAmdChunked(
        ICartridgeBusTransport bus,
        bool isDmg,
        FlashGbxConfig config,
        uint startAddress,
        byte[] data,
        int bufferSize,
        bool useBufferWrite,
        int maxChunkBytes,
        ushort maxBufferBytes,
        CancellationToken ct,
        int timeoutMs = 5000)
    {
        if (!IsStandardAmdFastWritable(config, useBufferWrite, maxBufferBytes, out bool willUseBuffer))
            return false;

        ushort effectiveBuf = willUseBuffer
            ? (ushort)Math.Min(Math.Max(0, bufferSize), maxBufferBytes)
            : (ushort)0;
        int chunkLimit = Math.Max(2, maxChunkBytes);

        for (int offset = 0; offset < data.Length; offset += chunkLimit)
        {
            ct.ThrowIfCancellationRequested();
            int len = Math.Min(chunkLimit, data.Length - offset);
            byte[] slice = len == data.Length && offset == 0
                ? data
                : data.AsSpan(offset, len).ToArray();
            uint curAddr = startAddress + (uint)offset;
            bool ok = isDmg
                ? bus.TryProgramGbcRom(curAddr, slice, effectiveBuf, timeoutMs)
                : bus.TryProgramRom(curAddr, slice, effectiveBuf, timeoutMs);
            if (!ok)
                throw new IOException(bus.DescribeLastAckFailure());
        }

        return true;
    }
}
