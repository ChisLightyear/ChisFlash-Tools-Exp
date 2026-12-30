using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

/// <summary>
/// 跨平台（Desktop / Android）共享的卡带硬件信息卡片展示模型。
/// 统一由 Core 层按扫描结果与 CartridgeIdentity 构建，避免各端各自拼接文案或遗漏只读/MTP 状态。
/// </summary>
internal sealed record CartridgeHardwareInfoModel(
    string CardLabel,
    string CardValue,
    string Field1Label,
    string Field1Value,
    string Field2Label,
    string Field2Value,
    string Field3Label,
    string Field3Value,
    string Field4Label,
    string Field4Value,
    string Field5Label,
    string Field5Value,
    string Field6Label,
    string Field6Value,
    string StatusLabel,
    string StatusValue,
    bool IsReadOnly,
    bool IsMtp,
    string CompactSummary);

internal static class CartridgeHardwareInfoBuilder
{
    private static string TClient(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string MtpText(string key, params object[] args) => LocalizedText.Tf("client", key, key, args);

    internal static CartridgeHardwareInfoModel Build(
        WaterCartScanResult? scan,
        CartridgeIdentity identity,
        bool isOnline,
        bool hasCartResponse)
    {
        string unknown = TClient("id_unknown", "Unknown");
        if (scan?.IsMtpMode == true)
        {
            string cap = $"{scan.MtpStorageTotalBytes / 1048576d:0.##} MiB";
            string free = MtpText("mtp_free", scan.MtpStorageFreeBytes / 1048576d);
            string menu = scan.MtpMenuFileName ?? TClient("chdr_label", "CHDR v2");
            string games = scan.Entries.Count.ToString();
            string status = TClient("desk_conn_ok", "Responding");
            string cardValue = MtpText("mtp_card");
            string summary = $"{cardValue} · {cap} · {free}\n{TClient("desk_menu", "Installed menu")}: {menu} · {TClient("desk_games", "Installed games")}: {games} · CHDR v2";
            return new(
                TClient("id_card_type", "Cartridge"),
                cardValue,
                MtpText("mtp_protocol"),
                "MTP",
                TClient("desk_capacity", "Capacity"),
                cap,
                MtpText("mtp_space"),
                free,
                TClient("desk_menu", "Installed menu"),
                menu,
                TClient("desk_games", "Installed games"),
                games,
                MtpText("mtp_directory"),
                TClient("chdr_label", "CHDR v2"),
                TClient("desk_status_label", "Device status"),
                status,
                IsReadOnly: false,
                IsMtp: true,
                CompactSummary: summary);
        }

        if (identity.IsOfficial && identity.Platform == CartridgePlatform.GB_GBC)
        {
            string cardValue = TClient("id_card_official_gbc", "Official · GB/GBC");
            string title = identity.GameTitle ?? unknown;
            string romSize = identity.RomSizeBytes is > 0 ? FormatByteSize(identity.RomSizeBytes.Value) : unknown;
            string mapper = CartridgeIdentityBuilder.FormatGbcMapperName(identity.GbcMapper, identity.RawGbcCartridgeType);
            string saveType = identity.SaveSizeBytes is > 0
                ? $"{identity.SaveMediumLabel} · {FormatByteSize(identity.SaveSizeBytes.Value)}"
                : identity.SaveMediumLabel ?? unknown;
            string periph = identity.PeripheralsLabel ?? "—";
            string readOnly = TClient("id_readonly", "Read-only (Mask ROM)");
            string status = !isOnline ? TClient("desk_conn_offline", "Offline") : TClient("desk_conn_ok", "Responding");
            string summary = $"{cardValue} · {title}\n{TClient("id_mapper", "Mapper")}: {mapper} · {romSize} · {TClient("id_save_type", "Save type")}: {saveType}\n{TClient("id_peripherals", "Peripherals")}: {periph} · {readOnly}";
            return new(
                TClient("id_card_type", "Cartridge"),
                cardValue,
                TClient("id_game_title", "Game title"),
                title,
                TClient("id_rom_capacity", "ROM size"),
                romSize,
                TClient("id_mapper", "Mapper"),
                mapper,
                TClient("id_save_type", "Save type"),
                saveType,
                TClient("id_peripherals", "Peripherals"),
                periph,
                TClient("id_rom_access", "ROM access"),
                readOnly,
                TClient("desk_status_label", "Device status"),
                status,
                IsReadOnly: true,
                IsMtp: false,
                CompactSummary: summary);
        }

        if (identity.IsOfficial && identity.Platform == CartridgePlatform.GBA)
        {
            string cardValue = TClient("id_card_official_gba", "Official · GBA");
            string title = identity.GameTitle ?? unknown;
            string code = identity.GameCode ?? unknown;
            string romType = identity.RomTypeLabel;
            string saveChip = identity.SaveMediumLabel ?? unknown;
            string saveSize = identity.SaveSizeBytes is > 0 ? FormatByteSize(identity.SaveSizeBytes.Value) : unknown;
            string periph = identity.PeripheralsLabel ?? "—";
            string readOnly = TClient("id_readonly", "Read-only (Mask ROM)");
            string summary = $"{cardValue} · {title} ({code})\n{TClient("id_save_chip", "Save chip")}: {saveChip} · {saveSize}\n{TClient("id_peripherals", "Peripherals")}: {periph} · {readOnly}";
            return new(
                TClient("id_card_type", "Cartridge"),
                cardValue,
                TClient("id_game_title", "Game title"),
                title,
                TClient("id_game_code", "Game code"),
                code,
                TClient("id_rom_type", "ROM type"),
                romType,
                TClient("id_save_chip", "Save chip"),
                saveChip,
                TClient("id_save_capacity", "Save size"),
                saveSize,
                TClient("id_peripherals", "Peripherals"),
                periph,
                TClient("id_rom_access", "ROM access"),
                readOnly,
                IsReadOnly: true,
                IsMtp: false,
                CompactSummary: summary);
        }

        string chip = string.IsNullOrWhiteSpace(scan?.ChipName) ? "—" : scan.ChipName;
        string norId = string.IsNullOrWhiteSpace(scan?.RawNorIdHex) ? "—" : scan.RawNorIdHex;
        string capacity = scan?.Geometry.DeviceSizeBytes > 0 ? $"{scan.Geometry.DeviceSizeBytes / 1048576d:0.##} MiB" : "—";
        string sector = scan?.Geometry.SectorSizeBytes > 0 ? $"{scan.Geometry.SectorSizeBytes / 1024d:0.##} KiB" : "—";
        string buffer = scan?.Geometry.BufferWriteBytes > 0 ? $"{scan.Geometry.BufferWriteBytes} B" : "—";
        string cardMenu = scan?.IsSuperChis == true
            ? (scan.SuperChisFirmware?.ShortSummary ?? TClient("desk_not_detected", "Not detected"))
            : scan?.IsChdrDetected == true ? TClient("chdr_label", "CHDR v2") :
            scan is null || scan.IsNorProbeOnly ? "—" : scan.IsFcMbcxContent ? "MIX" :
            scan.HasBeggarMaxDirectoryHeaders ? "MBCX" : scan.IsSimplifiedNsGbaMenuDetected ? "NS Lite" :
            scan.IsUniversalGbaMenuDetected ? (scan.Games.FirstOrDefault(g => g.IsMenu)?.Title?.Trim() is { Length: > 0 } menuHeader &&
                !menuHeader.Equals("NS MULTIMENU", StringComparison.OrdinalIgnoreCase) &&
                !menuHeader.Equals("LK MULTIMENU", StringComparison.OrdinalIgnoreCase)
                ? menuHeader : "NS")
            : scan.MenuConfig.IsDetected ? "LK" : TClient("desk_not_detected", "Not detected");
        string cardGames = scan?.IsSuperChis == true
            ? $"{scan.SuperChisDirectory?.Games.Count ?? 0} ({scan.SuperChisDirectory?.UsedBlockCount ?? 0}/{SuperChisLayout.GameBlockCount})"
            : scan is null || scan.IsNorProbeOnly && !scan.HasGbaHeaderScan ? "—" :
            scan.Games.Count(g => !g.IsMenu).ToString();
        string connStatus = !isOnline ? TClient("desk_conn_offline", "Offline") :
            scan is null ? TClient("desk_conn_pending", "Not analyzed") :
            hasCartResponse ? TClient("desk_conn_ok", "Responding") : TClient("desk_conn_no_id", "No NOR ID");
        string compact = scan is null
            ? $"{connStatus}"
            : $"{chip} ({norId}) · {capacity} · {sector}\n{TClient("desk_menu", "Installed menu")}: {cardMenu} · {TClient("desk_games", "Installed games")}: {cardGames} · {TClient("desk_buffer", "Write buffer")}: {buffer}";

        return new(
            TClient("desk_nor_chip", "NOR chip"),
            chip,
            "NOR ID",
            norId,
            TClient("desk_capacity", "Capacity"),
            capacity,
            TClient("desk_sector", "Sector size"),
            sector,
            TClient("desk_menu", "Installed menu"),
            cardMenu,
            TClient("desk_games", "Installed games"),
            cardGames,
            TClient("desk_buffer", "Write buffer"),
            buffer,
            TClient("desk_status_label", "Device status"),
            connStatus,
            IsReadOnly: identity.IsReadOnlyMaskRom,
            IsMtp: false,
            CompactSummary: compact);
    }

    internal static CartridgeHardwareInfoModel BuildFlashGbx(
        FlashGbxConfig config,
        WaterCartScanResult? scan,
        FlashGbxCfiInfo? cfi,
        byte[]? observedId,
        int matchCount,
        FlashGbxCompatReport compat,
        FlashGbxSaveOverride saveOverride,
        bool isOnline)
    {
        string cardValue = config.PrimaryName;
        string idHex = observedId is { Length: > 0 }
            ? FlashGbxConfig.FormatBytesHex(observedId)
            : config.PrimaryFlashIdHex;
        string idField = matchCount > 1
            ? $"{idHex} · {matchCount}×"
            : matchCount == 1
                ? $"{idHex} · OK"
                : idHex;
        int effSize = cfi?.DeviceSizeBytes > 0 ? cfi.DeviceSizeBytes : config.FlashSizeBytes;
        string capVolt = effSize > 0
            ? $"{effSize / 1048576d:0.##} MiB · {config.VoltageVolts:0.#}V"
            : $"{config.VoltageVolts:0.#}V";
        string secText = cfi is { EraseRegions.Count: > 0 }
            ? $"{cfi.EraseRegions.Min(r => r.SectorSizeBytes) / 1024d:0.##} KiB (CFI)"
            : config.SectorSummaryText;
        string secCmd = $"{secText} · {(string.IsNullOrEmpty(config.CommandSet) ? "—" : config.CommandSet)}";
        int? effBuf = cfi?.BufferSizeBytes ?? config.BufferSizeBytes;
        string bufPin = $"{(effBuf is > 0 ? $"{effBuf} B" : TClient("fgbx_single_word", "Single"))} · {config.NormalizedWritePin}";
        string saveText = FlashGbxConfig.FormatSaveOverrideLabel(saveOverride);
        string gameText = scan?.Games.FirstOrDefault(g => !g.IsMenu)?.Title is { Length: > 0 } title
            ? title
            : "—";
        string statusText = !isOnline
            ? TClient("desk_conn_offline", "Offline")
            : compat.BadgeText;
        string compact = $"{cardValue} ({idHex}) · {capVolt}\n{secCmd} · {bufPin} · {statusText}";

        return new(
            TClient("fgbx_card_label", "FlashGBX Profile"),
            cardValue,
            TClient("fgbx_field_id", "Flash ID · Match"),
            idField,
            TClient("fgbx_field_cap_volt", "Capacity · Voltage"),
            capVolt,
            TClient("fgbx_field_sector_cmd", "Sector · Cmd set"),
            secCmd,
            TClient("fgbx_field_buf_pin", "Buffer · WE pin"),
            bufPin,
            TClient("fgbx_field_save", "Save mode"),
            saveText,
            TClient("fgbx_field_game", "Installed game"),
            gameText,
            TClient("desk_status_label", "Device status"),
            statusText,
            IsReadOnly: !compat.CanWrite,
            IsMtp: false,
            CompactSummary: compact);
    }

    internal static string FormatByteSize(int bytes) => bytes switch
    {
        0x108000 => "1.03 MiB",
        >= 1048576 => $"{bytes / 1048576d:0.##} MiB",
        >= 1024 => $"{bytes / 1024d:0.##} KiB",
        _ => $"{bytes} B",
    };
}

internal static class CartridgePowerFormatter
{
    private static string TClient(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string TfClient(string key, string fallback, params object[] args) => LocalizedText.Tf("client", key, fallback, args);

    internal static string FormatSummary(CartridgePowerPolicy power)
    {
        string v = power.VoltageVolts is { } volts ? $"{volts:0.#}V" : TClient("cfg_power_voltage_unset", "Voltage unset");
        return power.Mode switch
        {
            CartridgePowerMode.DelayedPowerOff =>
                TfClient("cfg_power_delayed_off", "{0} · Delayed off ({1}ms boot / {2}ms hold)", v, power.BootSettleMs ?? 0, power.SaveCommitHoldMs ?? 0),
            CartridgePowerMode.OnDemand => TfClient("cfg_power_on_demand", "{0} · On-demand power", v),
            _ => TfClient("cfg_power_mode_unset", "{0} · Power mode unset", v),
        };
    }
}

internal static class CartridgeConfigSummaryFormatter
{
    private static string TClient(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string TfClient(string key, string fallback, params object[] args) => LocalizedText.Tf("client", key, fallback, args);

    internal static string FormatSummary(CartridgeModuleBundle? bundle, HapticBankValidationResult? hapticValidation)
    {
        if (bundle is null || !bundle.Config.IsAvailable) return "";
        if (bundle.Config is HapticBankV2ConfigStrategy haptic)
        {
            if (hapticValidation is { IsValid: true } ok)
                return TfClient("cfg_summary_haptic_ready", "Config: {0}-slot haptics ready", ok.SlotCount);
            if (hapticValidation is { IsValid: false })
                return TClient("cfg_summary_haptic_invalid", "Config: invalid haptic bank");
            return TfClient("cfg_summary_haptic_empty", "Config: {0}-slot haptics (none)", haptic.ExpectedSlotCount);
        }
        if (bundle.Config is VirtualClockConfigStrategy)
            return TClient("cfg_summary_dual_rtc", "Config: Dual RTC (export .sav)");
        return TfClient("cfg_summary_configured", "Config: {0}", bundle.Config.ConfigKind);
    }
}

internal sealed record CartridgeGpioSummary(
    bool IsVisible,
    bool IsPocketCamera,
    bool HasClock,
    bool HasGyro,
    bool HasRumble,
    string Title,
    string Primary,
    string Secondary,
    string Badge);

internal static class CartridgeGpioSummaryBuilder
{
    private static string TClient(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string TfClient(string key, string fallback, params object[] args) => LocalizedText.Tf("client", key, fallback, args);

    internal static bool HasVisibleGpio(CartridgeGpioCapabilities gpio) =>
        gpio.Clock is GbaClockKind.RealTime or GbaClockKind.Virtual ||
        gpio.Gyro == CartridgeGyroKind.Present ||
        gpio.Rumble is CartridgeRumbleKind.Standard or CartridgeRumbleKind.Linear;

    internal static CartridgeGpioSummary Build(CartridgeModuleBundle? bundle, bool isPocketCamera)
    {
        if (isPocketCamera)
            return new(true, true, false, false, false,
                CameraText.Get("title"), CameraText.Get("model"), CameraText.Get("subtitle"), CameraText.Get("click"));

        if (bundle is null || !bundle.Nor.IsSingleGame || !HasVisibleGpio(bundle.Gpio))
            return new(false, false, false, false, false, "", "", "", "");

        bool hasClock = bundle.Gpio.Clock is GbaClockKind.RealTime or GbaClockKind.Virtual;
        bool hasGyro = bundle.Gpio.Gyro == CartridgeGyroKind.Present;
        bool hasRumble = bundle.Gpio.Rumble is CartridgeRumbleKind.Standard or CartridgeRumbleKind.Linear;

        if (hasClock)
        {
            bool isGb = bundle.Entry.Platform == CartridgePlatform.GB_GBC;
            string title = isGb
                ? "MBC3 RTC"
                : bundle.Gpio.Clock == GbaClockKind.Virtual
                    ? TClient("rtc_title_virtual", "Virtual RTC")
                    : TClient("rtc_title_real", "RTC Clock");
            return new(true, false, true, hasGyro, hasRumble, title,
                "--:--:--", TClient("rtc_not_read", "Not read yet"), TClient("rtc_click_read_set", "Click to read / set"));
        }

        if (hasGyro)
        {
            string rumbleLabel = bundle.Gpio.Rumble switch
            {
                CartridgeRumbleKind.Linear => TClient("gpio_linear", "Linear"),
                CartridgeRumbleKind.Standard => TClient("gpio_rumble_standard", "Rumble"),
                _ => "GPIO",
            };
            bool isOfficialGyro = bundle.Entry.Id == "gba.official.gyro-rumble";
            bool isOfficialTilt = bundle.Entry.Id == "gba.official.tilt";
            string primary = isOfficialGyro
                ? TClient("gpio_official_gyro", "GPIO Gyro")
                : isOfficialTilt
                    ? TClient("gpio_tilt_only", "Tilt Sensor")
                    : TClient("gpio_z_tilt", "Z-Gyro / Tilt");
            string sec = isOfficialGyro
                ? TClient("gpio_piezo_sensor", "Piezo Gyro (GPIO)")
                : isOfficialTilt
                    ? TClient("gpio_tilt_sram", "SRAM Tilt (0x8000)")
                    : bundle.Config is HapticBankV2ConfigStrategy hb
                        ? TfClient("gpio_haptic_slots", "{0}-slot haptics", hb.ExpectedSlotCount)
                        : TClient("gpio_lsm6dsr_sensor", "LSM6DSR sensor");
            return new(true, false, false, true, hasRumble,
                TClient("gpio_gyro", "Gyro") + " · " + rumbleLabel,
                primary, sec,
                TClient("gpio_click_monitor", "Click to monitor"));
        }

        var parts = new List<string>();
        if (bundle.Gpio.Rumble == CartridgeRumbleKind.Linear) parts.Add(TClient("gpio_linear", "Linear"));
        else if (bundle.Gpio.Rumble == CartridgeRumbleKind.Standard) parts.Add(TClient("gpio_rumble", "Rumble"));
        string rumbleSec = bundle.Config is HapticBankV2ConfigStrategy hb2
            ? TfClient("gpio_haptic_slots", "{0}-slot haptics", hb2.ExpectedSlotCount)
            : TClient("gpio_onboard", "On-board GPIO");
        return new(true, false, false, false, hasRumble,
            TClient("gpio_card_title", "GPIO / Peripherals"),
            string.Join(" · ", parts), rumbleSec,
            bundle.Config.IsAvailable ? TClient("gpio_click_config", "Click to configure") : TClient("gpio_click_info", "Click for info"));
    }
}
