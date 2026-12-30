using System.Runtime.CompilerServices;
using ChisFlash.Preview;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    /// <summary>MBC5 固定槽（8 MiB 五槽 / 32 MiB MAX 1+16 槽）工作区行为积木。</summary>
    internal sealed class Mbc5FixedWorkspaceMode(Form1 session) : WorkspaceModeBase(session)
    {
        public override bool CanChooseMenu => true;
        public override WorkspaceModeKind Kind => WorkspaceModeKind.Mbc5Fixed;
        public override bool HasMenu => s.ActiveMbc5Layout.HasMenu;
        public override bool HasContent => s.ActiveMbc5Layout.HasContent;
        public override int GameCount =>
            Enumerable.Range(1, s.ActiveMbc5Layout.NumberOfSlots - 1)
                .Count(i => s.ActiveMbc5Layout.GetContent(i) is not null);
        public override string MenuName => s.ActiveMbc5Layout.GetContent(0)?.Title ?? string.Empty;
        public override string ImageExtension => "gbc";

        protected override string DisabledRowDropRejectReason =>
            s.ActiveMbc5Layout.GameOneExceedsMenuLimit
                ? s.Mbc5SingleGameHint
                : s.Mbc5Text("merged_into_game3", "该槽位已并入游戏3，无法放入 ROM。", "This slot is merged into Game 3 and cannot accept ROMs.");

        public override bool HasPendingChanges() => s.ActiveMbc5LayoutChanged;

        public override void LoadInstalled(WaterCartScanResult scan)
        {
            if (scan.Mbc5FixedSlotRomImage is { } image && image.Length == s.ActiveMbc5Layout.ImageCapacityBytes)
            {
                var draft = s.ActiveMbc5Layout.Snapshot();
                s.LoadMbc5ScanImage(image);
                if (s.changed && draft.HasContent)
                    s.ActiveMbc5Layout = draft;
            }
        }

        public override IEnumerable<GameRow> BuildRows()
        {
            string pending = s.ShellText("待写入", "Pending");
            string installed = s.ShellText("卡内", "On cart");
            const string platform = "GB/GBC";

            if (s.CanHaveMenu)
            {
                if (s.ActiveMbc5Layout.GameOneExceedsMenuLimit)
                {
                    yield return new(-1, s.ShellText("不可用", "Unavailable"), platform,
                        s.ShellText("仅限单卡", "Single game only"), "", 0, "", "", "—",
                        false, Empty: true, Disabled: true, SizeTooltip: s.Mbc5SingleGameHint, DetailTooltip: s.Mbc5SingleGameHint);
                }
                else
                {
                    bool menuPending = s.changed || s.HasPendingMenuHeaderTitleDraft();
                    string headerDisplay = s.GetCurrentMenuHeaderTitleDisplay() ?? "";
                    string menuHint = s.Mbc5Text("menu_hint",
                        s.IsMbc5MaxMode() ? "需使用匹配的16in1菜单" : "需使用匹配的3/4in1菜单",
                        s.IsMbc5MaxMode() ? "Use a matching 16in1 menu" : "Use a matching 3/4in1 menu");
                    yield return new(-1, HasMenu ? (menuPending ? pending : installed) : "—",
                        platform, HasMenu ? MenuName : s.ShellText("选择菜单", "Choose menu"), headerDisplay,
                        s.ActiveMbc5Layout.GetContent(0)?.Data.Length ?? 0,
                        "", menuHint, "0x000000", false, !HasMenu,
                        SizeTooltip: menuHint, DetailTooltip: s.Mbc5LayoutDescription());
                }
            }

            bool singleOnly = s.ActiveMbc5Layout.GameOneExceedsMenuLimit;
            for (int slot = 1; slot < s.Mbc5VisibleSlotCount; slot++)
            {
                var definition = s.ActiveMbc5Layout.GetSlot(slot);
                var content = s.ActiveMbc5Layout.GetContent(slot);
                bool onCard = content is not null && ReferenceEquals(content, s.mbc5ScannedSaveLayout?.GetContent(slot));
                string slotHint = !definition.Enabled
                    ? s.Mbc5Text("merged_into_game3", "已并入游戏3", "Merged into Game 3")
                    : singleOnly
                        ? s.Mbc5SingleGameHint
                        : slot == 3 && s.ActiveMbc5Layout.HasMenu && !s.IsMbc5MaxMode()
                            ? s.Mbc5Text("game3_hint", "超过2M将占用第四槽", "Above 2 MiB occupies Game 4")
                            : $"≤ {definition.CapacityBytes / 1048576d:0.##} MiB";
                string tip = string.Join("\n", new[] { slotHint, content?.Source, s.Mbc5LayoutDescription() }.Where(x => !string.IsNullOrWhiteSpace(x)));
                yield return new(slot - 1, !definition.Enabled ? s.ShellText("不可用", "Unavailable") : content is null ? "—" : onCard ? installed : pending,
                    platform,
                    content?.Title ?? (definition.Enabled ? s.ShellText("空槽位", "Empty slot") : s.ShellText("已并入游戏3", "Merged into Game 3")),
                    "", content?.Data.Length ?? 0, content is null ? "" : FormatSaveTransferSize(content.SaveSizeBytes),
                    slotHint, definition.Enabled ? $"0x{definition.OffsetBytes:X6}" : "—", onCard, content is null, !definition.Enabled,
                    SizeTooltip: slotHint, DetailTooltip: tip);
            }
        }

        public override WorkspaceCapacitySummary GetCapacitySummary()
        {
            long raw = Enumerable.Range(1, s.ActiveMbc5Layout.NumberOfSlots - 1)
                .Sum(i => (long)(s.ActiveMbc5Layout.GetContent(i)?.Data.Length ?? 0));
            long pending = Enumerable.Range(1, s.ActiveMbc5Layout.NumberOfSlots - 1)
                .Where(i => s.ActiveMbc5Layout.GetContent(i) is { } c && !ReferenceEquals(c, s.mbc5ScannedSaveLayout?.GetContent(i)))
                .Sum(i => (long)(s.ActiveMbc5Layout.GetContent(i)?.Data.Length ?? 0));
            long menu = HasMenu ? Mbc5EightMiBLayout.MiB : 0L;
            return new(raw, menu + raw, menu, s.ActiveMbc5Layout.ImageCapacityBytes, UsesAlignmentBuckets: false, PendingBytes: pending);
        }

        public override void Edit(int index, string title, GameOptions? options)
        {
            title = title.Trim();
            if (title.Length == 0) throw new InvalidDataException(s.ShellText("标题不能为空。", "Enter a title."));
            if (index < 0 || index + 1 >= s.ActiveMbc5Layout.NumberOfSlots || s.ActiveMbc5Layout.GetContent(index + 1) is not { } game)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            s.ValidateHeaderTitle(title, GameBoyRomHeaderService.GetFixedSlotWritableTitleLength(game.Data.Span));
            var renamed = game.WithRomTitle(title.ToUpperInvariant());
            if (!s.ActiveMbc5Layout.TrySet(index + 1, renamed, out var error))
                throw new InvalidDataException(s.Mbc5ErrorMessage(error));
            if (s.ActiveMbc5AppliedLayout?.GetContent(index + 1) is { } original &&
                (ReferenceEquals(game, original) || s.mbc5TitleEditSources.TryGetValue(game, out var prior) && ReferenceEquals(prior, original)))
            {
                s.mbc5TitleEditSources.Add(renamed, original);
            }
            s.RecalculateChangedState();
        }

        public override string GetSortTitle(int index) =>
            index >= 0 && index + 1 < s.ActiveMbc5Layout.NumberOfSlots
                ? s.ActiveMbc5Layout.GetContent(index + 1)?.Title ?? string.Empty
                : string.Empty;

        public override void Remove(int index)
        {
            if (index < -1 || index + 1 >= s.ActiveMbc5Layout.NumberOfSlots)
                throw new InvalidOperationException(s.T("client", "desk_select_remove", "Select an item to remove."));
            if (!s.ActiveMbc5Layout.TrySet(index + 1, null, out var error))
                throw new InvalidDataException(s.Mbc5ErrorMessage(error));
            s.changed = true;
        }

        public override void Clear()
        {
            s.workspaceRows.Clear();
            s.mixGames.Clear();
            s.ActiveMbc5Layout.Clear();
            s.changed = s.ActiveMbc5LayoutChanged;
        }

        public override void ChooseMenu(int selection, string? file)
        {
            if (!s.CanHaveMenu) throw new InvalidOperationException(s.ShellText("请先选择合卡卡型。", "Select a multicart profile."));
            var menu = s.ReadMbc5File(file!, true, s.ActiveMbc5Layout.ImageCapacityBytes, s.IsMbc5MaxMode());
            if (!s.ActiveMbc5Layout.TrySet(0, menu, out var error))
                throw new InvalidDataException(s.Mbc5ErrorMessage(error));
            s.changed = true;
        }

        public override HashSet<string> GetExistingImportKeys() =>
            Enumerable.Range(1, s.ActiveMbc5Layout.NumberOfSlots - 1)
                .Select(slot => s.ActiveMbc5Layout.GetContent(slot))
                .Where(c => c is not null)
                .Select(c => s.importedObjectSourceKeys.TryGetValue(c!, out var k) ? k : null)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => NormalizeQueueImportKey(k!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        public override int ImportSources(
            IReadOnlyList<ArchiveRomSource> filteredSources,
            int? replace,
            IReadOnlyDictionary<string, string>? stableSourceKeys,
            List<string> addedNames,
            Action<string, Exception> recordFailure)
        {
            var compatible = FilterCompatibleSources(filteredSources, RomPlatform.Gbc, replace, recordFailure);
            s.activeImportIsMultiFileBatch = compatible.Length > 1;
            return compatible.Length > 0
                ? s.ImportFixed(compatible, replace, stableSourceKeys, addedNames, recordFailure)
                : 0;
        }

        public override byte[] BuildImage(WaterCartScanResult layout, CancellationToken token) =>
            s.ActiveMbc5Layout.BuildImage();

        public override bool TryValidateCapacityForBurn(bool keepCurrentGbaGame, out string errorMessage)
        {
            errorMessage = string.Empty;
            var scan = s.currentScanResult;
            if (scan is null) return true;
            var effectiveScan = s.ResolveWriteLayout(scan);
            int effectiveCapacity = effectiveScan.Geometry.DeviceSizeBytes;
            int targetImageBytes = s.ActiveMbc5Layout.ImageCapacityBytes;
            if (effectiveCapacity > 0 && targetImageBytes > effectiveCapacity)
            {
                errorMessage = s.T("error", "gbc_image_too_large", "The ROM exceeds the detected NOR capacity.");
                return false;
            }
            return true;
        }

        public override string BuildBurnConfirmation(WaterCartScanResult scan, string headerPrefix, bool keepCurrentGbaGame)
        {
            string detail = headerPrefix;
            if (s.HasTitleOnlyChange())
            {
                if (s.HasInstalledMenuTitleOnlyChange())
                {
                    string menuTitle = s.GetGbcFreeMenuTitleDraft(scan)!;
                    detail += s.ShellText($"将把卡内菜单 ROM 头改名为 {menuTitle}，并擦写头部所在扇区。",
                        $"Rename the on-cartridge menu ROM header to {menuTitle} and rewrite its flash sector.");
                }
                else
                {
                    detail += s.ShellText("将仅重写标题所在扇区，不进行整片 NOR 擦除。",
                        "Only the title sector(s) will be rewritten; the full NOR will not be erased.");
                    detail += "\n\n" + s.BuildMbc5FirmwareMatchNotice();
                }
                return NormalizeDialogText(detail + s.ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。",
                    $"\n{GameCount} games in the workspace. Apply changes to this cartridge?"));
            }

            if (s.currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(s.ShellText("VFHRAM 保留系统区，不允许使用固定槽或完整镜像模式写入。",
                    "VFHRAM reserves a system area and cannot be written using fixed-slot or full-image modes."));

            detail += s.ShellText("将完整擦写 NOR，覆盖卡内所有游戏。独立 SRAM 保留。",
                "Erase the entire NOR and replace all games. Separate SRAM is preserved.");
            detail += "\n\n" + s.BuildMbc5FirmwareMatchNotice();
            if (s.ActiveCartridge is { } card && card.Burn.HasVerificationGap(card.Nor.VerifyPolicy))
                detail += "\n" + s.T("client", "burn_bank_readback_gap",
                    "The profile calls for per-bank verification. This write path does not compare the programmed banks with the image.");
            var slotLines = Enumerable.Range(1, s.ActiveMbc5Layout.NumberOfSlots - 1)
                .Select(slot => (Slot: slot, Content: s.ActiveMbc5Layout.GetContent(slot)))
                .Where(x => x.Content is not null)
                .Select(x => $"- Slot {x.Slot:00}: {x.Content!.Title} ({FormatMiBSize(x.Content.Data.Length)})")
                .ToArray();
            if (slotLines.Length > 0)
                detail += "\n" + string.Join("\n", slotLines);

            return NormalizeDialogText(detail + s.ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。",
                $"\n{GameCount} games in the workspace. Apply changes to this cartridge?"));
        }

        public override void Burn(CancellationToken token, bool? keepCurrentGbaGame)
        {
            var scan = s.WritableScan();
            var kind = s.GetRequiredSelectedProgrammerKind();
            string name = s.RequirePort();
            token.ThrowIfCancellationRequested();

            if (s.HasTitleOnlyChange())
            {
                s.WriteTitles(scan, kind, token);
                s.changed = false;
                return;
            }

            if (s.currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(s.ShellText("VFHRAM 保留系统区，不允许使用固定槽或完整镜像模式写入。",
                    "VFHRAM reserves a system area and cannot be written using fixed-slot or full-image modes."));

            byte[] image = s.ActiveMbc5Layout.BuildImage();
            s.WriteGbcImageOnDevice(name, scan, image, token, s.ActiveBurnPolicy!, sourceRomBytes: null);
            scan.Mbc5FixedSlotRomImage = image;
            s.mbc5ScannedSaveLayout = s.ActiveMbc5AppliedLayout = s.ActiveMbc5Layout.Snapshot();
            if (s.ActiveMbc5Layout.GetContent(0) is { Data.Length: >= 0x4020 } menu &&
                !Mbc5MaxMenuIdentity.IsKnownExtendedMenu(menu.Data.Span))
            {
                Services.AppConfigService.RememberFixedSlotMenu(Mbc5MaxMenuIdentity.GetStandardMenuIdentity(menu.Data.Span));
            }
            s.changed = false;
        }

        public override byte[] ReadGame(int index, CancellationToken token, bool prepare, int? size)
        {
            token.ThrowIfCancellationRequested();
            if (index == -1) return s.ExportFixedMenuSlot().Data;
            if (index < 0 || index + 1 >= s.ActiveMbc5Layout.NumberOfSlots || s.ActiveMbc5Layout.GetContent(index + 1) is not { } fixedGame)
                throw new InvalidOperationException(s.T("client", "desk_select_game_first", "Select a game first."));
            return fixedGame.Data.ToArray();
        }

        public override byte[] ExportSave(int index, int? requestedBytes, CancellationToken token) =>
            s.ExportStandardDeviceSave(index, requestedBytes, token);

        public override void ImportSave(int index, string path, CancellationToken token) =>
            s.ImportStandardDeviceSave(index, path, token);

        public override void ClearSave(int index)
        {
            s.EnsureWritableGbaRom();
            s.EnsureWritableSaveTargetPreconditions();
            _ = s.RequirePort();
            throw new InvalidOperationException(s.ShellText("请选择卡内合卡游戏。", "Select an installed multicart game."));
        }

        public override byte[]? BuildPreviewPng(int selectedIndex) =>
            s.PreviewFixedCardCore(selectedIndex);

        public override (IReadOnlyList<PreviewMenuChoice> Items, int SelectedIndex) BuildPreviewMenuChoices()
        {
            string label = string.IsNullOrWhiteSpace(MenuName) ? "MBC5 Menu" : MenuName;
            return (
            [
                new PreviewMenuChoice(label, "fixed_current", IsCustom: false),
                new PreviewMenuChoice(s.T("client", "desk_custom_menu", "Custom menu…"), "custom", IsCustom: true),
            ], 0);
        }

        public override bool CanLaunchEmulatorPreview(int selectedIndex, bool preferSelectedGame)
        {
            if (preferSelectedGame && selectedIndex >= 0 && selectedIndex < s.workspaceRows.Count)
                return s.ActiveMbc5Layout.GetContent(selectedIndex + 1) is not null;
            return s.ActiveMbc5Layout.GetContent(0) is not null ||
                   (selectedIndex >= 0 && s.ActiveMbc5Layout.GetContent(selectedIndex + 1) is not null);
        }

        public override PreviewCartridgeImage BuildPreviewCartridgeImage(int selectedIndex, bool preferSelectedGame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return s.BuildFixedSlotPreviewImage(selectedIndex, preferSelectedGame);
        }
    }
}
