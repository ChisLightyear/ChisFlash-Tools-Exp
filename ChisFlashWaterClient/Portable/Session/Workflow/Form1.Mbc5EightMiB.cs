using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Runtime.CompilerServices;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private Mbc5EightMiBLayout mbc5Layout = new();

    private Mbc5EightMiBLayout? mbc5AppliedLayout;

    private Mbc5EightMiBLayout mbc5MaxLayout = new Mbc5MaxThirtyTwoMiBLayout();

    private Mbc5EightMiBLayout? mbc5MaxAppliedLayout;

    private bool IsMbc5MaxMode() => GetSelectedBurnProfileMode() == BurnProfileMode.GbcSixteenInOne;

    private bool IsMbc5FixedSlotMode() => IsMbc5EightMiBMode() || IsMbc5MaxMode();

    private int Mbc5VisibleSlotCount => ActiveMbc5Layout.HasMenu ? ActiveMbc5Layout.NumberOfSlots : 2;

    private string Mbc5SingleGameHint => ShellText(
        "游戏 1 超过 1 MiB，只能制作单卡。换成 1 MiB 以内的游戏后可添加菜单。",
        "Game 1 exceeds 1 MiB. Only a single game fits this layout. Use a game of 1 MiB or less to add a menu.");

    private Mbc5EightMiBLayout ActiveMbc5Layout
    {
        get => IsMbc5MaxMode() ? mbc5MaxLayout : mbc5Layout;
        set { if (IsMbc5MaxMode()) mbc5MaxLayout = value; else mbc5Layout = value; }
    }

    private Mbc5EightMiBLayout? ActiveMbc5AppliedLayout
    {
        get => IsMbc5MaxMode() ? mbc5MaxAppliedLayout : mbc5AppliedLayout;
        set { if (IsMbc5MaxMode()) mbc5MaxAppliedLayout = value; else mbc5AppliedLayout = value; }
    }

    private bool ActiveMbc5LayoutChanged
    {
        get
        {
            var layout = ActiveMbc5Layout;
            var applied = ActiveMbc5AppliedLayout;
            return Enumerable.Range(0, layout.NumberOfSlots)
                .Any(slot => !ReferenceEquals(layout.GetContent(slot), applied?.GetContent(slot)));
        }
    }

    private string Mbc5ProfileName => IsMbc5MaxMode() ? "MBC5 MAX 32M" : "MBC5 8M";

    private string Mbc5ImageSize => IsMbc5MaxMode() ? "32M" : "8M";

    private readonly ConditionalWeakTable<Mbc5SlotContent, Mbc5SlotContent> mbc5TitleEditSources = new();

    private Mbc5EightMiBLayout? mbc5ScannedSaveLayout;

    private bool IsMbc5EightMiBMode() => GetSelectedBurnProfileMode() == BurnProfileMode.Mbc5EightMiB;

    private string Mbc5Text(string key, string chinese, string english) =>
        T(IsMbc5MaxMode() ? "mbc5_max" : "mbc5", key, language.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? chinese : english);

    private string Mbc5LayoutDescription()
    {
        if (ActiveMbc5Layout.GameOneExceedsMenuLimit)
            return ShellText("单卡 · 游戏 1 从 NOR 起点写入", "Single game · Game 1 starts at NOR offset 0");
        if (!ActiveMbc5Layout.HasMenu)
            return IsMbc5MaxMode()
                ? Mbc5Text("single_layout", "单卡：游戏1可放32K～32M；添加菜单后进入16合1", "Single ROM: Game 1 accepts 32 KiB–32 MiB; add a menu for 16in1")
                : Mbc5Text("single_layout", "单卡：游戏1可放32K～8M；添加菜单后进入固定合卡", "Single ROM: Game 1 accepts 32 KiB–8 MiB; add a menu for fixed multicart");
        if (IsMbc5MaxMode())
            return Mbc5Text("fixed_layout", "16in1：游戏1为1M，游戏2～16各2M；菜单预留1M", "16in1: Game 1 = 1 MiB, Games 2–16 = 2 MiB each; 1 MiB for menu");
        string sizes = ActiveMbc5Layout.IsThreeInOne ? "3in1: 1M + 2M + 4M" : "4in1: 1M + 2M + 2M + 2M";
        return sizes + " · " + Mbc5Text("menu_reserved", "菜单另预留1M", "1 MiB reserved for menu");
    }

    private string Mbc5ErrorMessage(Mbc5LayoutError error) => error switch
    {
        Mbc5LayoutError.RomTooLarge => Mbc5Text("too_large", "ROM实际大小或头部声明的寻址大小超过槽容量。添加菜单时，已有游戏1必须不超过1M。", "The file or its declared ROM size exceeds the slot. Adding a menu requires Game 1 to fit within 1 MiB."),
        Mbc5LayoutError.RomTooSmall => Mbc5Text("too_small", "游戏ROM至少需要32K；菜单必须包含有效GB头部。", "Game ROMs must be at least 32 KiB; a menu must contain a valid GB header."),
        Mbc5LayoutError.FourthSlotOccupied => Mbc5Text("overlap", "游戏3超过2M会占用第四槽。请先移除游戏4，或改用不超过2M的游戏3；不会自动覆盖。", "Game 3 above 2 MiB occupies Game 4's region. Remove Game 4 first or use a smaller Game 3; nothing is overwritten automatically."),
        Mbc5LayoutError.GamesRequireMenu => Mbc5Text("menu_required", $"游戏2～{ActiveMbc5Layout.NumberOfSlots - 1}需要菜单。移除菜单前，请先移除这些游戏。", $"Games 2–{ActiveMbc5Layout.NumberOfSlots - 1} require a menu. Remove those games before removing the menu."),
        Mbc5LayoutError.SaveTooLarge => Mbc5Text("save_too_large", "此ROM需要的存档超过当前布局：合卡每游戏32K，单卡最多128K。", "The ROM's save requirement exceeds this layout: 32 KiB per multicart game, or 128 KiB for a single ROM."),
        _ => Mbc5Text("slot_unavailable", "此槽当前不可用，请先添加菜单或调整游戏3。", "This slot is unavailable; add a menu or adjust Game 3 first."),
    };

    private Mbc5SlotContent ReadMbc5File(string path, bool menuSlot, int capacity, bool maxMode, string? displayName = null)
    {
        FileInfo file = new(path);
        if (file.Length < 0x150 || file.Length > capacity)
            throw new InvalidOperationException(Mbc5Text("invalid_rom", $"文件必须是包含有效头部的GB/GBC ROM，大小不能超过{Mbc5ImageSize}。", $"Use a GB/GBC ROM with a valid header, no larger than {Mbc5ImageSize}."));
        string label = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileName(path) : displayName;
        byte[] bytes = File.ReadAllBytes(path);
        if (menuSlot && maxMode && Mbc5MaxMenuIdentity.IsKnownExtendedMenu(bytes))
            return new(bytes, bytes.Length, 0, label, label);
        string stagedPath = path;
        if (!PrepareGbRomForImport(label, ref stagedPath, ref bytes, maxAddressableBytes: capacity, padMinimum32KiBWhenUnrepaired: !menuSlot))
            throw new OperationCanceledException();
        var metadata = GameBoyRomHeaderService.Read(stagedPath, bytes);
        return new(bytes, checked((int)Math.Max(bytes.Length, metadata.EffectiveRomSizeBytes)), metadata.EffectiveRamBankCount * 0x2000,
            label, label);
    }

    private bool Mbc5GameOneRequiresSmallerRom(Mbc5EightMiBLayout layout, int slot, long size)
    {
        if (slot != 1 || size <= Mbc5EightMiBLayout.MiB) return false;
        // 移除菜单只改变草稿，已分析的卡内菜单仍在原位。
        return layout.HasMenu || (HasActiveScanResult() && mbc5ScannedSaveLayout?.HasMenu == true);
    }

    private byte[] ReadMbc5ImageFromDevice(WaterDeviceProtocol protocol, int capacity)
    {
        if (protocol.GbLinkGbc is { } link) link.UseMbcx = capacity == 0x2000000;
        byte[] image = new byte[capacity];
        int selectedBank = -1;
        try
        {
            for (int bank = 0; bank < image.Length / Mbc5EightMiBWriter.BankBytes; bank++)
                ReadBeggarMaxSectorImage(protocol, bank * Mbc5EightMiBWriter.BankBytes, Mbc5EightMiBWriter.BankBytes, ref selectedBank)
                    .CopyTo(image, bank * Mbc5EightMiBWriter.BankBytes);
            return image;
        }
        finally
        {
            if (!TrySwitchBeggarMaxRomBank(protocol, 0)) throw new IOException("Could not restore ROM bank 0.");
        }
    }

    private void LoadMbc5ScanImage(byte[] image)
    {
        Mbc5EightMiBLayout proposed = IsMbc5MaxMode() ? new Mbc5MaxThirtyTwoMiBLayout() : new Mbc5EightMiBLayout();
        if (image.Length != proposed.ImageCapacityBytes) throw new InvalidDataException("Fixed-slot image capacity does not match the selected profile.");
        bool hasMenu = false;
        Mbc5SlotContent? first;
        if (IsMbc5MaxMode() && Mbc5MaxMenuIdentity.IsKnownExtendedMenu(image.AsSpan(0, 0x8000)))
        {
            first = new(image.AsSpan(0, 0x8000).ToArray(), 0x8000, 0, "MoriMENU 16in1 EX", "cart");
            hasMenu = true;
        }
        else if (TryReadMbc5CartContent(image, 0, proposed.ImageCapacityBytes, out first))
            hasMenu = first!.Title.Equals("MULTICARTLDR", StringComparison.OrdinalIgnoreCase) ||
                Services.AppConfigService.HasFixedSlotMenu(Mbc5MaxMenuIdentity.GetStandardMenuIdentity(first.Data.Span));
        if (hasMenu)
        {
            if (!proposed.TrySet(0, first, out Mbc5LayoutError menuError))
                throw new InvalidOperationException(Mbc5ErrorMessage(menuError));
            for (int slot = 1; slot < proposed.NumberOfSlots; slot++)
            {
                Mbc5SlotDefinition definition = proposed.GetSlot(slot);
                if (definition.Enabled && TryReadMbc5CartContent(image, definition.OffsetBytes, definition.CapacityBytes, out Mbc5SlotContent? content) &&
                    !proposed.TrySet(slot, content, out Mbc5LayoutError error))
                    throw new InvalidOperationException(Mbc5ErrorMessage(error));
            }
        }
        else if (first is not null && !proposed.TrySet(1, first, out Mbc5LayoutError error))
            throw new InvalidOperationException(Mbc5ErrorMessage(error));
        ActiveMbc5Layout = proposed;
        mbc5ScannedSaveLayout = proposed.Snapshot();
        ActiveMbc5AppliedLayout = mbc5ScannedSaveLayout;
    }

    private static bool TryReadMbc5CartContent(byte[] image, int offset, int capacity, out Mbc5SlotContent? content)
    {
        content = null;
        if (image[offset + 0x148] is not (<= 8 or 0x52 or 0x53 or 0x54)) return false;
        var metadata = GameBoyRomHeaderService.Read("cartridge.gb", image.AsSpan(offset, 0x150));
        if (!metadata.HasValidNintendoLogo) return false;
        int size = checked((int)metadata.DeclaredRomSizeBytes);
        if (size < 0x8000 || size > capacity) throw new InvalidOperationException("The cartridge header exceeds its fixed slot; back up the full ROM before editing.");
        var rom = image.AsSpan(offset, size);
        content = new(rom.ToArray(), size, metadata.EffectiveRamBankCount * 0x2000, GameBoyRomHeaderService.ReadFixedSlotRomTitle(rom), "cart");
        return true;
    }

    private List<(int Address, Mbc5SlotContent Content)>? GetMbc5HeaderTitleWrites()
    {
        if (ActiveMbc5AppliedLayout is not { } applied) return null;
        var layout = ActiveMbc5Layout;
        List<(int Address, Mbc5SlotContent Content)> writes = [];
        for (int slot = 0; slot < layout.NumberOfSlots; slot++)
        {
            var content = layout.GetContent(slot);
            var original = applied.GetContent(slot);
            if (ReferenceEquals(content, original)) continue;
            if (content is null || !mbc5TitleEditSources.TryGetValue(content, out var source) || !ReferenceEquals(source, original))
                return null;
            writes.Add((layout.GetSlot(slot).OffsetBytes, content));
        }
        return writes;
    }

    private static SortedDictionary<int, byte[]> BuildMbc5TitleSectors(byte[] originalImage,
        List<(int Address, Mbc5SlotContent Content)> writes, IReadOnlyList<(int Offset, int Size)> sectorMap)
    {
        SortedDictionary<int, byte[]> sectors = [];
        foreach (var (address, content) in writes)
        {
            int titleAddress = address + 0x134;
            var (offset, size) = sectorMap.First(sector => sector.Offset <= titleAddress && titleAddress + 0x1C <= sector.Offset + sector.Size);
            if (!sectors.TryGetValue(offset, out var data))
                sectors.Add(offset, data = originalImage.AsSpan(offset, size).ToArray());
            content.Data.Span.Slice(0x134, 0x1C).CopyTo(data.AsSpan(titleAddress - offset));
        }
        return sectors;
    }

    private void WriteGbcImageOnDevice(
        string port,
        WaterCartScanResult expected,
        byte[] image,
        CancellationToken cancellationToken,
        BurnPolicy policy,
        int? sourceRomBytes = null)
    {
        bool isRtcSingleGame = policy.Engine == BurnEngine.GbcRtc;
        cancellationToken.ThrowIfCancellationRequested();
        using var protocol = new WaterDeviceProtocol(port, ReportTransferredBytes);
        protocol.GbcProgramLimit = expected.Geometry.ByteProgramLimit;
        OpenProgrammerProtocol(protocol, ProgrammerKind.BeggarLegacy);
        // 现场读数为空时，按所选镜像的布局擦写。
        GbcCfiBurnGeometry burn = ReadGbcBurnGeometry(protocol, expected.Geometry, image.Length);
        if (protocol.GbLinkGbc is { } link) link.UseMbcx = !isRtcSingleGame && burn.DeviceSizeBytes == 0x2000000;
        IReadOnlyList<(int Offset, int Size)> sectors = burn.Sectors;
        byte[] writeImage = image;
        if (isRtcSingleGame)
        {
            var (rtcSectors, rtcWriteLen) = GbcRtcRomValidator.ResolveRtcWriteWindow(
                burn.Sectors, burn.DeviceSizeBytes, sourceRomBytes ?? image.Length, image.Length);
            sectors = rtcSectors;
            if (rtcWriteLen < image.Length)
                writeImage = image[..rtcWriteLen];
            if (writeImage.Length > burn.DeviceSizeBytes)
                throw new InvalidOperationException(ClientText.T("client", "gb_image_exceeds_nor", "The image is larger than the available NOR capacity."));
            AppendLog(ShellText(
                $"MBC3/MBC30 写入窗口：0x000000-0x{writeImage.Length - 1:X6}（{sectors.Count} 个扇区，避免 8 位 Bank 回卷重复擦除）。",
                $"MBC3/MBC30 write window: 0x000000-0x{writeImage.Length - 1:X6} ({sectors.Count} sector(s), preventing 8-bit bank wrap-around erase)."));
        }
        else if (image.Length > burn.DeviceSizeBytes)
        {
            // 盖中盖用 CFI 解析出的容量判断是否有足够的 Flash 空间。
            throw new InvalidOperationException(ClientText.T("client", "gb_image_exceeds_nor", "The image is larger than the available NOR capacity."));
        }
        const string title = "GB/GBC NOR";
        int banks = writeImage.Length / GbcNorImageWriter.BankBytes;
        int total = checked(sectors.Count + banks);
        BeginMeasuredProgress(title, total, total);
        TimeSpan eraseElapsed = TimeSpan.Zero;
        TimeSpan programElapsed = TimeSpan.Zero;
        long programmedBytes = 0;
        int eraseDone = 0;
        int writeDone = 0;
        if (sectors.Count > 0)
        {
            BeginMeasuredProgressPhase(sectors.Count, true, BuildProgressDetailText(title, "progress_phase_erase", "Erase"));
            AppendLog(Tf(
                "log",
                "program_segment_erase_prepare",
                "Erase-before-write: {0} | {1} sector(s)",
                title,
                sectors.Count));
        }
        int selectedBank = -1;
        bool SelectBank(int bank) => TrySelectBeggarMaxRomBank(protocol, bank, ref selectedBank);
        bool programming = false;
        void BeginProgramPhase()
        {
            if (programming) return;
            programming = true;
            BeginMeasuredProgressPhase(banks, false, BuildProgressDetailText(title, "progress_phase_write", "Write"));
            AppendLog(Tf(
                "log",
                "legacy_rom_program_begin",
                "Start writing: {0} | 0x{1:X6}-0x{2:X6} | {3}",
                title,
                0u,
                (uint)Math.Max(0, writeImage.Length - 1),
                FormatMiBSize(writeImage.Length)));
        }
        try
        {
            Action<int, byte[]> programBank = (bank, data) =>
            {
                BeginProgramPhase();
                long bankWriteStart = System.Diagnostics.Stopwatch.GetTimestamp();
                if (protocol.GbLinkGbc is { } agent)
                {
                    selectedBank = -1;
                    for (int offset = 0; offset < data.Length; offset += 2048)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        agent.ProgramBank(bank, offset, data.AsSpan(offset, 2048));
                    }
                    programElapsed += System.Diagnostics.Stopwatch.GetElapsedTime(bankWriteStart);
                    programmedBytes += data.Length;
                    return;
                }
                if (!SelectBank(bank)) throw new IOException("ROM bank selection failed.");
                for (int offset = 0; offset < data.Length; offset += 4096)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!protocol.TryProgramGbcRom((uint)(GetBeggarMaxBankBaseAddress(protocol, bank) + offset), data.AsSpan(offset, 4096).ToArray(), (ushort)burn.BufferWriteBytes, BeggarMaxWriteTimeoutMs))
                        throw new IOException("GB ROM programming failed.");
                }
                if (bank == 0) selectedBank = -1;
                programElapsed += System.Diagnostics.Stopwatch.GetElapsedTime(bankWriteStart);
                programmedBytes += data.Length;
            };
            Action restoreBank = () =>
            {
                if (!SelectBank(0)) throw new IOException("Could not restore ROM bank 0.");
            };
            Action<int, int, string> progress = (_, _, phase) =>
            {
                if (phase == "erase")
                {
                    eraseDone++;
                    int eraseTotal = Math.Max(1, sectors.Count);
                    int logStep = Math.Max(8, (eraseTotal + 15) / 16);
                    if (eraseTotal <= 4 || eraseDone == 1 || eraseDone == eraseTotal || eraseDone % logStep == 0)
                    {
                        AppendProgressLog("gbc-image:erase", Tf(
                            "log",
                            "erase_segment_progress",
                            "Erase | {0}: sector {1}/{2}",
                            title, eraseDone, eraseTotal));
                    }
                }
                else if (phase == "write")
                {
                    BeginProgramPhase();
                    writeDone++;
                    int writeTotal = Math.Max(1, banks);
                    int logStep = Math.Max(8, (writeTotal + 15) / 16);
                    if (writeTotal <= 4 || writeDone == 1 || writeDone == writeTotal || writeDone % logStep == 0)
                    {
                        AppendProgressLog("gbc-image:write", Tf(
                            "log",
                            "program_bank_progress",
                            "Write | {0}: bank {1}/{2}",
                            title, writeDone, writeTotal));
                    }
                }
                AdvanceMeasuredProgress(1, 1);
            };

            Action<int, int> rawEraseSector = CreateGbcSectorEraser(protocol, SelectBank, cancellationToken);
            Action<int, int> eraseSector = (offset, size) =>
            {
                long sectorEraseStart = System.Diagnostics.Stopwatch.GetTimestamp();
                rawEraseSector(offset, size);
                eraseElapsed += System.Diagnostics.Stopwatch.GetElapsedTime(sectorEraseStart);
            };
            GbcNorImageWriter.WriteForSectorMap(writeImage, burn.DeviceSizeBytes, sectors,
                eraseSector, programBank, restoreBank, progress, cancellationToken);
            if (policy.NeedsRtcSample(sourceRomBytes ?? 0, protocol.GbLinkGbc is not null))
            {
                byte[] sample1 = new byte[16];
                byte[] sample80 = new byte[16];
                selectedBank = -1;
                if (!SelectBank(0x01) || !protocol.TryReadGbc(0x4000, sample1, BeggarMaxWriteTimeoutMs) ||
                    !SelectBank(0x80) || !protocol.TryReadGbc(0x4000, sample80, BeggarMaxWriteTimeoutMs))
                {
                    throw new IOException(ShellText(
                        "MBC30 4 MiB 回读校验失败：无法读取 Bank 0x01 或 0x80。",
                        "MBC30 4 MiB readback verification failed: could not read bank 0x01 or 0x80."));
                }
                SelectBank(0);
                if (!sample1.AsSpan().SequenceEqual(writeImage.AsSpan(0x4000, 16)) ||
                    !sample80.AsSpan().SequenceEqual(writeImage.AsSpan(0x200000, 16)))
                {
                    throw new IOException(ShellText(
                        "MBC30 4 MiB 寻址校验失败（Bank 0x01 或 Bank 0x80 数据不一致）。该卡带 CPLD 可能仅支持 7 位 MBC3（最大 2 MiB），不支持 MBC30（4 MiB）。",
                        "MBC30 4 MiB addressing verification failed (bank 0x01 or bank 0x80 mismatch). This cartridge CPLD may only support 7-bit MBC3 (max 2 MiB), not MBC30 (4 MiB)."));
                }
                AppendLog(ShellText(
                    "MBC30 4 MiB 寻址校验通过（Bank 0x01 与 Bank 0x80 独立回读一致）。",
                    "MBC30 4 MiB addressing verified (independent bank 0x01 and 0x80 readback matched)."));
            }
            CompleteGbaRomProgress(writeImage.Length, programmedBytes, eraseElapsed, programElapsed);
        }
        catch { AbortMeasuredProgress(); throw; }
    }
}
