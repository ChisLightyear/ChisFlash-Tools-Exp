using System.Buffers.Binary;
using ChisFlash.Preview;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Models;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    internal sealed record PreviewMenuChoice(string Label, string Key, bool IsCustom, int GbaMenuIndex = -1, int GbcLanguageIndex = -1);

    internal (IReadOnlyList<PreviewMenuChoice> Items, int SelectedIndex) BuildPreviewMenuChoices()
    {
        string currentName = MenuName ?? string.Empty;
        if (IsFixed)
        {
            string label = string.IsNullOrWhiteSpace(currentName) ? "MBC5 Menu" : currentName;
            return (
            [
                new PreviewMenuChoice(label, "fixed_current", IsCustom: false),
                new PreviewMenuChoice(T("client", "desk_custom_menu", "Custom menu…"), "custom", IsCustom: true),
            ], 0);
        }

        if (IsGb)
        {
            int idx = currentName.Contains("中文", StringComparison.OrdinalIgnoreCase) ||
                      currentName.Contains("zh", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            return (
            [
                new PreviewMenuChoice("English", "gbc_en", IsCustom: false, GbcLanguageIndex: 0),
                new PreviewMenuChoice("中文", "gbc_zh", IsCustom: false, GbcLanguageIndex: 1),
            ], idx);
        }

        var gbaMenus = AvailableGbaMenus();
        var list = new List<PreviewMenuChoice>(gbaMenus.Count + 1);
        int matched = -1;
        for (int i = 0; i < gbaMenus.Count; i++)
        {
            var m = gbaMenus[i];
            list.Add(new PreviewMenuChoice(m.DisplayName, m.FileName, IsCustom: false, GbaMenuIndex: i));
            if (matched < 0 &&
                (string.Equals(m.DisplayName, currentName, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(m.FileName, currentName, StringComparison.OrdinalIgnoreCase)))
            {
                matched = i;
            }
        }
        list.Add(new PreviewMenuChoice(T("client", "desk_custom_menu", "Custom menu…"), "custom", IsCustom: true));
        if (matched < 0 && list.Count > 0) matched = 0;
        return (list, matched);
    }

    internal bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame = false)
    {
        if (IsMix || IsVfhramWorkspace())
            return false;
        if (IsSuperChisSession)
            return preferSelectedGame && selectedIndex >= 0 && selectedIndex < workspaceRows.Count &&
                   workspaceRows[selectedIndex].PendingItem is not null;
        if (preferSelectedGame && selectedIndex >= 0 && selectedIndex < workspaceRows.Count)
        {
            if (IsFixed) return ActiveMbc5Layout.GetContent(selectedIndex + 1) is not null;
            return workspaceRows[selectedIndex].PendingItem is not null;
        }
        if (IsFixed)
            return ActiveMbc5Layout.GetContent(0) is not null || (selectedIndex >= 0 && ActiveMbc5Layout.GetContent(selectedIndex + 1) is not null);
        if (IsRtc)
            return gbcImageData is not null || (workspaceRows.Count > 0 && workspaceRows[0].PendingItem is not null);
        if (HasMenu)
            return true;
        return workspaceRows.Count > 0 && workspaceRows[0].PendingItem is not null;
    }

    /// <summary>
    /// 纯离线构建虚拟预览 ROM 镜像（零设备访问、零串口操作、不改写原始 ROM）。
    /// GBA 菜单统一构建 4 MiB 头区；GBC 自由合卡统一构建 1 MiB 固定菜单区。
    /// </summary>
    internal PreviewCartridgeImage BuildPreviewCartridgeImage(
        int selectedIndex,
        bool preferSelectedGame = false,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        if (IsMix)
            throw new NotSupportedException(ShellText("MIX 模式暂不支持模拟器预览。", "Emulator preview is not supported in MIX mode yet."));
        if (IsVfhramWorkspace())
            throw new NotSupportedException(ShellText("VFHRAM 模式暂不支持模拟器预览。", "Emulator preview is not supported in VFHRAM mode yet."));
        if (IsSuperChisSession && (!preferSelectedGame || selectedIndex < 0 || selectedIndex >= workspaceRows.Count ||
                                   workspaceRows[selectedIndex].PendingItem is null))
            throw new NotSupportedException(ShellText(
                "SuperChis 暂不支持合卡菜单预览；请选择待写入的本地 GBA ROM 进行单游戏预览。",
                "SuperChis does not support multicart menu preview; select a pending local GBA ROM to preview it."));

        if (IsFixed)
            return BuildFixedSlotPreviewImage(selectedIndex, preferSelectedGame);

        if (IsRtc)
        {
            byte[] rom = gbcImageData ?? (workspaceRows.Count > 0 && workspaceRows[0].PendingItem is { } rtcPending
                ? PrepareOfflineSingleGameRom(rtcPending, token)
                : throw new InvalidOperationException(ShellText("当前没有可离线预览的 ROM。", "No local ROM is available for offline preview.")));
            string title = workspaceRows.Count > 0 ? GetWorkspaceRowDisplayTitle(workspaceRows[0]) : "GBC";
            return new PreviewCartridgeImage(PreviewPlatform.Gbc, title, rom, "preview.gbc", false);
        }

        if (preferSelectedGame || !HasMenu)
        {
            int targetIdx = preferSelectedGame ? selectedIndex : 0;
            if (targetIdx < 0 || targetIdx >= workspaceRows.Count)
                throw new InvalidOperationException(ShellText("请先选择一个本地游戏。", "Select a local game first."));
            var row = workspaceRows[targetIdx];
            if (row.PendingItem is not { } pending)
                throw new InvalidOperationException(ShellText("卡内已烧录游戏请先导出到本地再进行模拟器预览（预览过程不访问卡带）。",
                    "Export this installed cartridge game first to preview it offline (preview never accesses hardware)."));

            byte[] rom = PrepareOfflineSingleGameRom(pending, token);
            string title = GetWorkspaceRowDisplayTitle(row);
            var platform = IsGb ? DetectGbPlatform(rom) : PreviewPlatform.Gba;
            string ext = IsGb ? (platform == PreviewPlatform.Gb ? ".gb" : ".gbc") : ".gba";
            return new PreviewCartridgeImage(platform, title, rom, $"preview{ext}", false);
        }

        if (IsGb)
            return BuildGbcMenuPreviewImage(token);

        return BuildGbaMenuPreviewImage(token);
    }

    private PreviewCartridgeImage BuildFixedSlotPreviewImage(int selectedIndex, bool preferSelectedGame)
    {
        if (preferSelectedGame && selectedIndex >= 0)
        {
            var slotGame = ActiveMbc5Layout.GetContent(selectedIndex + 1);
            if (slotGame is not null)
            {
                byte[] rom = slotGame.Data.ToArray();
                var platform = DetectGbPlatform(rom);
                return new PreviewCartridgeImage(platform, slotGame.Title, rom, $"slot{selectedIndex + 1}.gbc", false);
            }
        }

        var menuContent = ActiveMbc5Layout.GetContent(0);
        if (menuContent is not null)
        {
            byte[] menuRom = menuContent.Data.ToArray();
            string notice = ShellText(
                "MBC5 MAX 固定槽菜单预览仅加载槽 0，标准模拟器无法跨槽读取其他游戏头。如需测试某个游戏，请右键选择「在模拟器中预览选中游戏」。",
                "MBC5 MAX fixed-slot preview loads only slot 0. Standard emulators cannot scan other slots' headers. Right-click a game slot to preview it directly.");
            return new PreviewCartridgeImage(PreviewPlatform.Gbc, menuContent.Title, menuRom, "fixed_menu.gbc", true, notice);
        }

        if (selectedIndex >= 0 && ActiveMbc5Layout.GetContent(selectedIndex + 1) is { } fallbackGame)
        {
            byte[] rom = fallbackGame.Data.ToArray();
            return new PreviewCartridgeImage(DetectGbPlatform(rom), fallbackGame.Title, rom, $"slot{selectedIndex + 1}.gbc", false);
        }

        throw new InvalidOperationException(ShellText("MBC5 固定槽当前没有可预览的菜单或游戏。", "No menu or game is available in the MBC5 fixed slots."));
    }

    private byte[] PrepareOfflineSingleGameRom(PendingRomImportItem item, CancellationToken token)
    {
        byte[] bytes = File.ReadAllBytes(item.FilePath);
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

    private PreviewCartridgeImage BuildGbcMenuPreviewImage(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var layout = PlanningScan(null);
        var mode = Profile == BurnProfileMode.BeggarMaxLegacyFree ? FlashCartMode.GbcLegacyFree : FlashCartMode.GbcMaxMbcx512K;
        var lang = GetSelectedGbcMenuLanguageMode();
        string menuPath = ResolveBeggarMaxBaseMenuPath(lang, mode);

        var included = new List<CompilationBuilder.GbcPreparedEntry>();
        var buildGames = new List<BuildGameEntry>();
        bool hasGames = workspaceRows.Any(r => !r.IsLoadingPlaceholder && r.CartEntry?.IsMenu != true);

        if (hasGames)
        {
            List<BeggarMaxWorkspaceRowPlan> rowPlans = AnalyzeBeggarMaxWorkspaceRows(workspaceRows, Profile, lang);
            if (rowPlans.Count > 0)
            {
                AllocateBeggarMaxRomBanks(rowPlans);
                AllocateBeggarMaxSaveBanks(rowPlans, Profile);
                for (int i = 0; i < rowPlans.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var p = rowPlans[i];
                    included.Add(CompilationBuilder.CreateGbcPreparedEntry(
                        index: i,
                        romIndex: i,
                        title: p.DisplayTitle,
                        headerTitle: p.HeaderTitle,
                        romPath: p.RomPath,
                        fileLength: p.FileLength,
                        allocatedBytes: p.AllocatedBytes,
                        allocatedRomBanks: p.AllocatedRomBanks,
                        ramBankCount: p.RamBankCount,
                        mbcType: p.MbcType,
                        hasBattery: p.HasBattery,
                        romOffsetBank: p.FinalRomOffsetBank,
                        sramBankMap: p.FinalSaveBankMap));
                    buildGames.Add(new(true, p.DisplayTitle, p.RomPath, null, 0, false, false, false, false, false,
                        GbaMultiMenuBuilder.Models.DetectedSaveTypeKind.None, p.UsesDedicatedSave, false, 1));
                }
            }
        }

        // 仅构建 1 MiB 固定菜单区，避免分配完整合卡镜像；usedRomBytes 必须为 0x100000。
        const int previewFixedRegionBytes = 0x100000;
        var request = new BuildRequest(
            menuPath,
            Path.Combine(Path.GetTempPath(), "chisflash_preview.gbc"),
            null,
            FontPath,
            ResolveBeggarMaxCartridge(layout),
            GameBoyRomHeaderService.RomBankSize,
            mode,
            GbaMenuType.Classic,
            true,
            false,
            buildGames,
            CompilationFamily.Gbc);

        var builder = new CompilationBuilder();
        byte[] previewRom = builder.BuildGbcFixedMapRegion(request, included, usedRomBytes: previewFixedRegionBytes,
            menuHeaderTitle: ResolveEffectiveGbcMenuHeaderTitle(currentScanResult));
        string label = lang == GbcMenuLanguageMode.Chinese ? "Mori Menu EX (中文)" : "Mori Menu EX (EN)";
        return new PreviewCartridgeImage(PreviewPlatform.Gbc, label, previewRom, "menu_preview.gbc", true);
    }

    private PreviewCartridgeImage BuildGbaMenuPreviewImage(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var layout = PlanningScan(null);
        bool isWl = UsesWaterLinkTargetMode(Profile);
        bool isChm1 = UsesChm1Mode(Profile);
        byte[] menuRom = LoadSelectedGbaMenuRom(UsesWlTargetPlanningMode(Profile), out _);

        if (workspaceRows.Count == 0)
        {
            byte[] emptyHead = BuildEmptyMenu(layout, menuRom);
            TryPatchGbaMenuForEmulatorPreview(emptyHead);
            int emptyStatusOffset = isChm1 ? Chm1Layout.StatusOffset : WaterMagicUpgradeBuilder.WlStatusOffset;
            string emptyCode = CompilationBuilder.ComputeRomCode(emptyHead.AsSpan(emptyStatusOffset, 16).ToArray(), []);
            CompilationBuilder.WriteHeaderMetadata(emptyHead, emptyCode);
            return new PreviewCartridgeImage(PreviewPlatform.Gba, GetGbaMenuPreviewLabel(), emptyHead, "menu_preview.gba", true);
        }

        const int sectorSize = WaterWlMappingCodec.SectorSize;
        int itemListOffset = isChm1 ? Chm1Layout.ItemListOffset : WaterMagicUpgradeBuilder.WlItemListOffset;
        int statusOffset = isChm1 ? Chm1Layout.StatusOffset : WaterMagicUpgradeBuilder.WlStatusOffset;
        int saveAreaOffset = isChm1
            ? Chm1Layout.SaveAreaOffset
            : (isWl ? WaterMagicUpgradeBuilder.WlStatusOffset + sectorSize : statusOffset + sectorSize);
        int maxSaveSlots = isChm1
            ? (Chm1Layout.MappingOffset - Chm1Layout.SaveAreaOffset) / sectorSize
            : isWl
                ? (WaterWlMappingCodec.Offset - saveAreaOffset) / sectorSize
                : (GbaCardWritePlan.HeadBytes - saveAreaOffset) / sectorSize;
        bool batteryPresent = IsBatteryPresentForSelectedMode(Profile);

        // 按 4 MiB 头区之后开始纯离线规划逻辑偏移，零 ROM 数据复制。
        // WL/CHM1 模式下每个游戏按 4 MiB 物理桶向上对齐且绝不重用同一桶。
        bool bucketAligned = isWl || isChm1;
        int cursorBytes = GbaCardWritePlan.HeadBytes;
        int capacityBytes = Math.Max(GbaCardWritePlan.HeadBytes + (bucketAligned ? WaterCartScanner.BucketSizeBytes : sectorSize), layout.Geometry.DeviceSizeBytes);
        var items = new List<MenuItemConfigInfo>(workspaceRows.Count);
        var wlRecords = new List<WlRomMapRecordInfo>(workspaceRows.Count);
        var coverRows = new List<WorkspaceListRow>(workspaceRows.Count);
        int nextSaveSlot = 0;

        for (int i = 0; i < workspaceRows.Count && items.Count < WaterMenuConfigCodec.MaxEntries; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = workspaceRows[i];
            if (row.CartEntry?.IsMenu == true) continue;

            int rawSize = EstimatePreviewGbaRowBytes(row);
            int alignUnit = bucketAligned ? WaterCartScanner.BucketSizeBytes : sectorSize;
            int alignedSize = Math.Max(alignUnit, ((rawSize + alignUnit - 1) / alignUnit) * alignUnit);
            if (cursorBytes + alignedSize > capacityBytes)
            {
                if (bucketAligned)
                {
                    // 优先收缩到单桶 4 MiB；若连 1 个空闲物理桶都放不下，则停止追加防止桶冲突。
                    alignedSize = WaterCartScanner.BucketSizeBytes;
                    if (cursorBytes + alignedSize > capacityBytes)
                        break;
                }
                else
                {
                    alignedSize = sectorSize;
                    if (cursorBytes + alignedSize > capacityBytes)
                        break;
                }
            }

            int startBucket = cursorBytes / WaterCartScanner.BucketSizeBytes;
            int offsetBlocks = cursorBytes / WaterRomImportPlanner.BlockSizeBytes;
            int sizeBlocks = Math.Max(1, alignedSize / WaterRomImportPlanner.BlockSizeBytes);
            int bucketCount = Math.Max(1, (cursorBytes + alignedSize - startBucket * WaterCartScanner.BucketSizeBytes + WaterCartScanner.BucketSizeBytes - 1) / WaterCartScanner.BucketSizeBytes);
            cursorBytes += alignedSize;

            byte saveType = 0;
            byte saveIndex = 0;
            if (batteryPresent && nextSaveSlot < maxSaveSlots)
            {
                byte desired = ResolvePreviewSaveType(row);
                if (desired != 0)
                {
                    saveType = desired;
                    saveIndex = (byte)nextSaveSlot;
                    nextSaveSlot++;
                }
            }

            int itemIndex = items.Count;
            string title = WaterMenuConfigCodec.NormalizeTitle(GetWorkspaceRowDisplayTitle(row));
            items.Add(new MenuItemConfigInfo
            {
                Index = itemIndex,
                Title = title,
                RomOffsetBlocks = checked((ushort)Math.Clamp(offsetBlocks, 0, ushort.MaxValue)),
                RomSizeBlocks = checked((ushort)Math.Clamp(sizeBlocks, 1, ushort.MaxValue)),
                SaveType = saveType,
                SaveIndex = saveIndex,
                HiddenKeysMask = row.CartEntry?.MenuItem?.HiddenKeysMask ?? 0,
                CoverIndex = 0,
                CoverFlags = 0,
            });
            wlRecords.Add(new WlRomMapRecordInfo
            {
                EntrySlot = itemIndex,
                LogicalBucketCount = bucketCount,
                PhysicalBuckets = Enumerable.Range(startBucket, bucketCount).ToList(),
            });
            coverRows.Add(row);
        }

        var status = new MenuFlashStatusInfo
        {
            StatusAddress = statusOffset,
            ExplicitItemListAddress = itemListOffset,
            ExplicitSaveAreaAddress = saveAreaOffset,
            SectorSize = sectorSize,
            Version = 1,
            BatteryPresent = batteryPresent,
            SramBankType = isChm1 ? (byte)1 : (byte)0,
            LastBootMenuIndex = 0,
            LastBootSaveIndex = 0xFF,
            LastBootSaveType = 0,
        };

        bool applyNsLanguage = menuSelection != GbaMenuSelection.Legacy;
        if (applyNsLanguage)
        {
            if (currentScanResult?.MenuConfig.IsDetected == true &&
                currentScanResult.MenuConfig.Status.SettingsMagic == WaterMenuConfigCodec.MenuSettingsMagic)
            {
                status.SettingsMagic = currentScanResult.MenuConfig.Status.SettingsMagic;
                status.SettingsFlags = currentScanResult.MenuConfig.Status.SettingsFlags;
            }
            else
            {
                bool english = !LocalizedText.CurrentLanguage.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                WaterMenuConfigCodec.ApplyDefaultMenuLanguageIfUnset(status, english);
            }
        }

        var menuConfig = new WaterMenuConfigInfo
        {
            IsDetected = true,
            Status = status,
            Items = items,
        };

        byte[] itemListSector = WaterMenuConfigCodec.BuildItemListSector(items, itemListOffset, sectorSize);
        byte[] statusSector = WaterMenuConfigCodec.BuildStatusSector(status);
        byte[] headArea;

        if (isChm1)
        {
            byte[] blank = new byte[Chm1Layout.BucketBytes];
            Array.Fill(blank, (byte)0xFF);
            var mapArrays = wlRecords.Select(r => r.PhysicalBuckets.ToArray()).ToArray();
            byte[] mapping = Chm1Layout.BuildMappingSector(mapArrays, layout.Geometry.DeviceSizeBytes);
            Array.Copy(menuRom, 0, blank, 0, Math.Min(menuRom.Length, itemListOffset));
            Array.Copy(itemListSector, 0, blank, itemListOffset, itemListSector.Length);
            Array.Copy(statusSector, 0, blank, statusOffset, statusSector.Length);
            Array.Copy(mapping, 0, blank, Chm1Layout.MappingOffset, mapping.Length);
            headArea = blank;
        }
        else if (isWl)
        {
            byte[] mapping = WaterMagicUpgradeBuilder.BuildMappingSector(
                wlRecords,
                WaterWlMappingCodec.GetBucketCount(layout.Geometry.DeviceSizeBytes),
                Profile == BurnProfileMode.WaterLinkMultiNor || WaterWlMappingCodec.IsChimeraConfiguration(layout));
            headArea = WaterMagicUpgradeBuilder.BuildHeadAreaImage(menuRom, menuConfig, itemListSector, statusSector, mapping);
        }
        else
        {
            headArea = WaterLegacyMenuRepairBuilder.BuildHeadAreaImage(menuRom, menuConfig, itemListSector, statusSector);
        }

        // 复用封面打包逻辑（最多 63 张，且不改动原始工作区）。
        bool writeCovers = menuSelection != GbaMenuSelection.Legacy &&
            coverRows.Any(row => row.PendingItem?.CoverPath is not null || row.HasCoverEdit || row.CartEntry?.MenuItem?.CoverFlags == 1);
        if (writeCovers)
        {
            try
            {
                var metadata = new WorkspaceMetadataPlan { MenuConfig = menuConfig, ItemListSector = itemListSector, StatusSector = statusSector };
                PrepareWorkspaceGbaCoverImage(
                    currentScanResult ?? layout,
                    coverRows,
                    metadata,
                    new WorkspaceHeadAreaRewritePlan { HeadAreaImage = headArea },
                    headArea);
                if (metadata.ItemListSector.Length == sectorSize)
                    itemListSector = metadata.ItemListSector;
            }
            catch (Exception ex)
            {
                AppendLog($"[Preview] Cover pack skipped: {ex.Message}");
            }
        }

        // 仅在内存预览副本中屏蔽 NOR 探测失败 (CART ERROR) 与只读擦写死等，绝不修改原始菜单或烧录镜像。
        TryPatchGbaMenuForEmulatorPreview(headArea);

        // 最后重新计算 ROM Code 与 GBA Header Complement (0xBD)，绝不混用 UMMF。
        byte[] itemListUsed = itemListSector.AsSpan(0, items.Count * WaterMenuConfigCodec.EntrySize).ToArray();
        string code = CompilationBuilder.ComputeRomCode(headArea.AsSpan(statusOffset, 16).ToArray(), itemListUsed);
        CompilationBuilder.WriteHeaderMetadata(headArea, code);

        return new PreviewCartridgeImage(PreviewPlatform.Gba, GetGbaMenuPreviewLabel(), headArea, "menu_preview.gba", true);
    }

    /// <summary>
    /// 仅作用于内存中的虚拟预览 ROM 副本：
    /// 1. 在 FlashDetectType() 中把未知 NOR 返回值从 0 改为 4（128 KiB 扇区回退），避免只读模拟器直接跳入 CART ERROR。
    /// 2. 经 AMD NOR 命令常数 (0x08000AAA / 0x08000554) 校验后，把紧随其后的 FlashEraseSector / FlashWriteData 入口改为 bx lr，
    ///    防止在模拟器里切换语言/深色主题时死等 0xFFFF。
    /// </summary>
    internal static bool TryPatchGbaMenuForEmulatorPreview(byte[] rom)
    {
        int limit = Math.Min(rom.Length, 0x0C0000);
        int poolPos = -1;
        for (int i = 0; i <= limit - 12; i += 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(i, 4)) == 0x7E7D0102u &&
                BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(i + 4, 4)) == 0x227D0002u &&
                BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(i + 8, 4)) == 0x227E0001u)
            {
                poolPos = i;
                break;
            }
        }
        if (poolPos < 0) return false;

        int regIePos = -1;
        for (int i = poolPos - 4; i >= Math.Max(0, poolPos - 0x60); i -= 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(i, 4)) == 0x04000200u)
            {
                regIePos = i;
                break;
            }
        }
        if (regIePos < 0) return false;

        int scanStart = Math.Max(0, regIePos - 0x48);
        int lastMov4 = -1;
        int mov4Reg = -1;
        for (int off = scanStart; off <= regIePos - 2; off += 2)
        {
            ushort insn = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(off, 2));
            if ((insn & 0xF8FF) == 0x2004) // movs rX, #4
            {
                lastMov4 = off;
                mov4Reg = (insn >> 8) & 7;
            }
        }
        if (lastMov4 < 0) return false;

        ushort expectedMov0 = (ushort)(0x2000 | (mov4Reg << 8));
        ushort patchedMov4 = (ushort)(0x2004 | (mov4Reg << 8));
        bool patchedDetect = false;
        for (int off = lastMov4 + 2; off <= regIePos - 2; off += 2)
        {
            ushort insn = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(off, 2));
            if (insn == expectedMov0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(off, 2), patchedMov4);
                patchedDetect = true;
                break;
            }
        }
        if (!patchedDetect) return false;

        int eraseStart = -1;
        for (int off = poolPos + 12; off <= Math.Min(limit - 2, poolPos + 0x40); off += 2)
        {
            ushort insn = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(off, 2));
            if (insn == 0xB5F7) // push {r0-r2, r4-r7, lr}
            {
                eraseStart = off;
                break;
            }
        }
        if (eraseStart >= 0)
        {
            int erasePoolEnd = FindNorCommandPoolEnd(rom, eraseStart, Math.Min(limit, eraseStart + 0x260));
            if (erasePoolEnd > eraseStart)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(eraseStart, 2), 0x4770); // bx lr
                int writeStart = -1;
                for (int off = erasePoolEnd; off <= Math.Min(limit - 2, erasePoolEnd + 0x30); off += 2)
                {
                    ushort insn = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(off, 2));
                    if ((insn & 0xFF00) == 0xB500) // push {..., lr}
                    {
                        writeStart = off;
                        break;
                    }
                }
                if (writeStart >= 0 && FindNorCommandPoolEnd(rom, writeStart, Math.Min(limit, writeStart + 0x400)) > writeStart)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(writeStart, 2), 0x4770); // bx lr
                }
            }
        }

        return true;
    }

    private static int FindNorCommandPoolEnd(byte[] rom, int start, int end)
    {
        bool hasAAA = false;
        bool has554 = false;
        int lastHit = -1;
        for (int i = (start + 3) & ~3; i <= end - 4; i += 4)
        {
            uint w = BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(i, 4));
            if (w == 0x08000AAAu) { hasAAA = true; lastHit = Math.Max(lastHit, i + 4); }
            else if (w == 0x08000554u) { has554 = true; lastHit = Math.Max(lastHit, i + 4); }
        }
        return (hasAAA && has554) ? lastHit : -1;
    }

    private string GetGbaMenuPreviewLabel()
    {
        if (!string.IsNullOrWhiteSpace(MenuName))
            return MenuName;
        return menuSelection switch
        {
            GbaMenuSelection.Simplified => "NS Lite Menu",
            GbaMenuSelection.Legacy => "LK MultiMenu",
            _ => "NS MultiMenu",
        };
    }

    private int EstimatePreviewGbaRowBytes(WorkspaceListRow row)
    {
        if (row.PendingItem is { } pending)
        {
            long est = pending.FileSizeBytes > 0 ? pending.FileSizeBytes : 4 * 1024 * 1024;
            return (int)Math.Clamp(est, WaterWlMappingCodec.SectorSize, 32 * 1024 * 1024);
        }
        if (row.CartEntry is { } entry)
        {
            int alloc = GetCartEntryAllocatedSizeBytes(entry);
            if (alloc > 0) return alloc;
            int known = KnownGbaSourceLength(entry);
            if (known > 0) return known;
        }
        return 4 * 1024 * 1024;
    }

    private byte ResolvePreviewSaveType(WorkspaceListRow row)
    {
        var detected = row.PendingItem?.SaveTypeInfo ?? new DetectedSaveTypeInfo(DetectedSaveTypeKind.None, null);
        return ResolveGbaConversionDesiredSaveType(detected, row.PendingItem, row.CartEntry, currentScanResult) ?? 0;
    }

    private static PreviewPlatform DetectGbPlatform(byte[] rom)
    {
        if (rom.Length > 0x143)
        {
            byte cgbFlag = rom[0x143];
            if ((cgbFlag & 0x80) != 0)
                return PreviewPlatform.Gbc;
        }
        return PreviewPlatform.Gb;
    }
}
