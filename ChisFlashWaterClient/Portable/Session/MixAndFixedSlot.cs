using ChisFlash.Rendering;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Services;
using ClientAppConfigService = ChisFlashWaterClient.Services.AppConfigService;

namespace ChisFlashWaterClient;

internal sealed record MixTitlePreviewBundle(
    string Name,
    byte[] ListPng,
    byte[] DetailPng,
    byte[] ScrollPng,
    int ScrollWidthPx,
    string MissingCharacters);

internal sealed record MixNesBatchCheckItem(
    int Index,
    Guid GameId,
    string Name,
    NesRomInfo Before,
    NesRomInfo After,
    bool Changed,
    bool CanPack,
    string? Error,
    string SummaryLine);

internal sealed record MixNesBatchCheckReport(
    IReadOnlyList<MixNesBatchCheckItem> Items,
    IReadOnlyList<FcGame> StagedGames,
    string FullText);

internal sealed record MixWorkspaceSummary(
    int TotalCount,
    int CheckedCount,
    int UncheckedCount,
    int InvalidCount,
    int AutoCorrectedCount,
    int ManualCount,
    int PendingReviewCount,
    long EndBytes,
    long CapacityBytes,
    int DedicatedBanks,
    int SharedBanks,
    string SummaryLine,
    string DetailTooltip,
    string? PlanError);

internal sealed record FixedSlotBannerInfo(
    bool Visible,
    bool IsWarning,
    string Text,
    string DetailTooltip);

internal sealed partial class Form1
{
    // ── M31: MIX 游戏启用/排除勾选 ──────────────────────────────────────

    internal bool IsMixGameEnabled(int index) =>
        IsMix && index >= 0 && index < mixGames.Count && mixGames[index].Enabled;

    internal void SetMixGameEnabled(int index, bool enabled)
    {
        if (!IsMix || index < 0 || index >= mixGames.Count)
            throw new InvalidOperationException(ShellText("请选择 MIX 游戏。", "Select a MIX game."));
        if (mixGames[index].Enabled == enabled) return;
        mixGames[index].Enabled = enabled;
        RecalculateChangedState();
    }

    // ── M32: MIX 12px 标题三视图渲染预览 ────────────────────────────────

    internal static byte[] RenderFc1BppStripToPng(
        byte[] pixels,
        int width,
        int height,
        int scale = 4,
        int stride = FcTitleRenderer.RowBytes)
    {
        int safeWidth = Math.Max(1, width);
        int safeHeight = Math.Max(1, height);
        int safeScale = Math.Max(1, scale);
        int outW = safeWidth * safeScale;
        int outH = safeHeight * safeScale;
        var argb = new uint[outW * outH];
        Array.Fill(argb, 0xFFFFFFFFu);
        for (int y = 0; y < safeHeight; y++)
        {
            for (int x = 0; x < safeWidth; x++)
            {
                int byteIndex = y * stride + (x >> 3);
                if ((uint)byteIndex < (uint)pixels.Length &&
                    (pixels[byteIndex] & (0x80 >> (x & 7))) != 0)
                {
                    int startY = y * safeScale;
                    int startX = x * safeScale;
                    for (int dy = 0; dy < safeScale; dy++)
                    {
                        Array.Fill(argb, 0xFF000000u, (startY + dy) * outW + startX, safeScale);
                    }
                }
            }
        }
        return SessionGraphics.RequireBackend().EncodePng(outW, outH, argb);
    }

    internal MixTitlePreviewBundle BuildMixTitlePreview(int index)
    {
        if (!IsMix || index < 0 || index >= mixGames.Count)
            throw new InvalidOperationException(ShellText("请选择 MIX 游戏。", "Select a MIX game."));
        var game = mixGames[index];
        var rendered = FcTitleRenderer.Render(game.Name);
        int scrollWidth = Math.Max(1, rendered.ScrollWidth);
        int scrollStride = (scrollWidth + 7) / 8;
        byte[] listPng = RenderFc1BppStripToPng(rendered.List, FcTitleRenderer.ListWidth, 12, 4, FcTitleRenderer.RowBytes);
        byte[] detailPng = RenderFc1BppStripToPng(rendered.Detail, FcTitleRenderer.DetailWidth, 28, 4, FcTitleRenderer.RowBytes);
        byte[] scrollPng = RenderFc1BppStripToPng(rendered.Scroll, scrollWidth, 12, 4, scrollStride);
        return new MixTitlePreviewBundle(
            game.Name,
            listPng,
            detailPng,
            scrollPng,
            scrollWidth,
            rendered.MissingCharacters);
    }

    // ── M33: 批量检查 / 重建 NES 配置与前后差异 ─────────────────────────

    internal MixNesBatchCheckReport PreviewBatchRebuildNesConfigurations(CancellationToken token)
    {
        if (!IsMix)
            throw new InvalidOperationException(ShellText("仅 MIX 模式支持批量检查 NES 配置。", "Batch NES check is only available in MIX mode."));
        var targets = mixGames.Where(g => g.Enabled && g.IsNes).ToArray();
        if (targets.Length == 0)
            return new MixNesBatchCheckReport([], mixGames.Select(g => g.Copy()).ToList(),
                ShellText("当前没有已勾选的 NES 游戏。", "No checked NES games in the list."));

        var loaded = LoadMix(targets, token).ToDictionary(g => g.Id);
        var staged = mixGames.Select(g => loaded.TryGetValue(g.Id, out var full) ? full.Copy() : g.Copy()).ToList();
        var items = new List<MixNesBatchCheckItem>(targets.Length);
        var lines = new List<string>(targets.Length);

        for (int i = 0; i < staged.Count; i++)
        {
            var g = staged[i];
            if (!g.Enabled || !g.IsNes) continue;
            var oldInfo = g.Info;
            var nextInfo = NesConfiguration.Reidentify(g);
            if (!nextInfo.CanPack)
            {
                string errLine = $"{g.Name}: {nextInfo.Error}";
                items.Add(new MixNesBatchCheckItem(i, g.Id, g.Name, oldInfo, nextInfo, false, false, nextInfo.Error, errLine));
                lines.Add(errLine);
                continue;
            }
            NesConfiguration.Validate(g, nextInfo);
            bool diff = !NesConfiguration.SameGeometry(oldInfo, nextInfo) ||
                        !string.Equals(oldInfo.MetadataSource, nextInfo.MetadataSource, StringComparison.Ordinal) ||
                        !string.Equals(oldInfo.Warning, nextInfo.Warning, StringComparison.Ordinal);
            g.Info = nextInfo;
            string sourceText = LocalizeMixMetadata(nextInfo.MetadataSource);
            string warnText = string.IsNullOrWhiteSpace(nextInfo.Warning) ? "" : "; " + LocalizeMixMetadata(nextInfo.Warning);
            string summaryLine = $"{g.Name}\n  {NesConfiguration.Describe(oldInfo)}\n  → {NesConfiguration.Describe(nextInfo)}\n  {sourceText}{warnText}";
            items.Add(new MixNesBatchCheckItem(i, g.Id, g.Name, oldInfo, nextInfo, diff, true, null, summaryLine));
            lines.Add(summaryLine);
        }

        if (staged.Any(g => g.Enabled && g.Info.CanPack))
        {
            int cap = currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } geom }
                ? Math.Min(geom.DeviceSizeBytes, FcMbcxCodec.CapacityBytes)
                : mixSnapshot?.Capacity ?? FcMbcxCodec.CapacityBytes;
            _ = FcMbcxCodec.Plan(staged.Where(g => g.Enabled && g.Info.CanPack).ToList(), cap, mixSnapshot?.IsFc == true);
        }

        string header = T("fc", "rebuild_explain",
            "Check all checked NES games; manual overrides are preserved. Uncertain boards are not guessed. Applying only updates the workspace list.");
        string fullText = header + "\n\n" + string.Join("\n\n", lines);
        return new MixNesBatchCheckReport(items, staged, fullText);
    }

    internal void ApplyBatchRebuildNesConfigurations(MixNesBatchCheckReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!IsMix) return;
        var byId = report.StagedGames.ToDictionary(g => g.Id);
        int updated = 0;
        for (int i = 0; i < mixGames.Count; i++)
        {
            if (!byId.TryGetValue(mixGames[i].Id, out var next)) continue;
            var cur = mixGames[i];
            if (cur.Info != next.Info || (!cur.HasRomData && next.HasRomData))
            {
                mixGames[i] = new FcGame
                {
                    Id = cur.Id,
                    Name = cur.Name,
                    Enabled = cur.Enabled,
                    Info = next.Info,
                    Md = cur.Md,
                    Snes = cur.Snes,
                    Data = next.HasRomData ? next.Data : cur.Data,
                    OriginalRomBytes = cur.OriginalRomBytes,
                    OriginalOffset = cur.OriginalOffset,
                    OriginalAllocated = cur.OriginalAllocated,
                    OriginalConfig = cur.OriginalConfig,
                    DirectoryIdentity = string.IsNullOrEmpty(cur.DirectoryIdentity) ? next.DirectoryIdentity : cur.DirectoryIdentity,
                    OriginalSaveMap = cur.OriginalSaveMap,
                    OriginalBattery = cur.OriginalBattery,
                    OriginalStoredRamBytes = cur.OriginalStoredRamBytes,
                    SaveBankList = cur.SaveBankList,
                };
                updated++;
            }
        }
        RecalculateChangedState();
        AppendLog(T("fc", "config_staged",
            "Configuration updated in the workspace list. Start Burn writes changes without modifying ROM data."));
        if (updated > 0)
            AppendLog(ShellText($"批量检查更新了 {updated} 项 NES 配置。", $"Updated {updated} NES configuration(s)."));
    }

    // ── M34: NES 配置辅助（自动识别 / Mapper 默认 RAM / 候选板型） ──────

    internal static NesRomInfo ComputeNesAutoIdentify(FcGame game)
    {
        var info = NesRomHeaderService.Parse(game.Data);
        if (!info.CanPack) throw new InvalidDataException(info.Error ?? "Invalid NES ROM.");
        return info;
    }

    internal static NesRomInfo ComputeNesMapperDefaults(FcGame game, int mapper, int submapper) =>
        NesConfiguration.Defaults(game.Data, mapper, submapper);

    internal static int? DetectNesSuggestedMapper(FcGame game) =>
        game.IsNes && game.Data.Length >= 16 ? NesRomHeaderService.Parse(game.Data).SuggestedMapper : null;

    internal static NesRomInfo BuildManualNesConfiguration(
        FcGame game,
        int mapper,
        int submapper,
        int workRamBytes,
        int saveRamBytes,
        int chrRamBytes,
        int saveChrRamBytes,
        bool battery,
        NesRomInfo? automaticCandidate)
    {
        var result = NesConfiguration.Manual(game, mapper, submapper, workRamBytes, saveRamBytes, chrRamBytes, saveChrRamBytes, battery);
        if (automaticCandidate is not null && NesConfiguration.SameGeometry(result, automaticCandidate))
        {
            NesConfiguration.Validate(game, automaticCandidate);
            result = automaticCandidate;
        }
        return result;
    }

    internal string LocalizeMixMetadata(string text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : NesConfiguration.Localize(text, (k, f) => T("fc", k, f));

    // ── M35: MIX 物理 SRAM bank 映射与完整勾选统计 ──────────────────────

    internal MixWorkspaceSummary EvaluateMixWorkspaceSummary()
    {
        int total = mixGames.Count;
        int checkedCount = mixGames.Count(g => g.Enabled);
        int uncheckedCount = total - checkedCount;
        int invalidCount = mixGames.Count(g => !g.Info.CanPack);
        int autoCount = mixGames.Count(g => g.IsNes && g.Info.CorrectionKind is 1 or 2);
        int manualCount = mixGames.Count(g => g.IsNes && g.Info.CorrectionKind == 3);
        int pendingCount = mixGames.Count(g => g.IsNes && g.Info.Warning is not null && g.Info.CorrectionKind == 0);
        int cap = mixSnapshot?.Capacity ??
                  (currentScanResult is { Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } g }
                      ? Math.Min(g.DeviceSizeBytes, FcMbcxCodec.CapacityBytes)
                      : FcMbcxCodec.CapacityBytes);

        foreach (var game in mixGames) game.SaveBankList = "—";
        long endBytes = 0;
        int dedicatedBanks = 0;
        int sharedBanks = 0;
        string? planError = null;
        try
        {
            var valid = mixGames.Where(g => g.Enabled && g.Info.CanPack).ToList();
            var plan = FcMbcxCodec.Plan(valid, cap, mixSnapshot?.IsFc == true);
            foreach (var entry in plan.Entries)
                entry.Game.SaveBankList = entry.SaveMap.Length == 0 ? T("fc", "none", "None") : string.Join(",", entry.SaveMap);
            endBytes = plan.EndBytes;
            dedicatedBanks = plan.DedicatedBanks;
            sharedBanks = plan.SharedBanks;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            planError = ex.Message;
        }

        string line1 = planError is not null
            ? planError
            : string.Format(
                T("fc", "summary", "{0} ROMs | occupied end {1:F2}/{2:F0} MiB | dedicated SRAM {3}/60 x 8 KiB | shared {4}/4 x 8 KiB"),
                mixGames.Count(g => g.Enabled && g.Info.CanPack),
                endBytes / 1048576d,
                cap / 1048576d,
                dedicatedBanks,
                sharedBanks);
        string line2 = string.Format(
            T("fc", "selection_counts", "Imported {0} | checked {1} | unchecked {2} | invalid {3}; unchecked games are not written."),
            total, checkedCount, uncheckedCount, invalidCount);
        string line3 = string.Format(
            T("fc", "correction_counts", "Auto-identified/corrected {0} | Manual {1} | Pending review {2}"),
            autoCount, manualCount, pendingCount);
        string detail = string.Join("\n", new[] { line1, line2, line3 }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new MixWorkspaceSummary(
            total, checkedCount, uncheckedCount, invalidCount,
            autoCount, manualCount, pendingCount,
            endBytes, cap, dedicatedBanks, sharedBanks,
            line1, detail, planError);
    }

    // ── M36: MBC5 菜单槽（Slot 0）单独导出 ──────────────────────────────

    internal bool CanExportFixedMenuSlot() =>
        IsFixed && ActiveMbc5Layout.GetContent(0) is not null;

    internal (string SuggestedName, byte[] Data) ExportFixedMenuSlot()
    {
        if (!CanExportFixedMenuSlot())
            throw new InvalidOperationException(ShellText("当前没有可导出的固定槽菜单。", "No fixed-slot menu is loaded to export."));
        var menu = ActiveMbc5Layout.GetContent(0)!;
        string name = string.IsNullOrWhiteSpace(menu.Title) ? "MBC5_Menu" : menu.Title;
        return (name, menu.Data.ToArray());
    }

    // ── M37: MBC5 游戏 1 超限 / 借槽 / 布局常驻横幅说明 ────────────────

    internal FixedSlotBannerInfo DescribeFixedSlotBanner()
    {
        if (!IsFixed)
            return new FixedSlotBannerInfo(false, false, string.Empty, string.Empty);
        bool singleOnly = ActiveMbc5Layout.GameOneExceedsMenuLimit;
        string layoutDesc = Mbc5ProfileName + " · " + Mbc5LayoutDescription();
        if (singleOnly)
        {
            return new FixedSlotBannerInfo(
                Visible: true,
                IsWarning: true,
                Text: Mbc5SingleGameHint,
                DetailTooltip: Mbc5SingleGameHint + "\n" + layoutDesc);
        }
        return new FixedSlotBannerInfo(
            Visible: true,
            IsWarning: false,
            Text: layoutDesc,
            DetailTooltip: layoutDesc);
    }

    // ── M38: Desktop / Android 统一清空确认 ─────────────────────────────

    internal bool RequiresClearWorkspaceConfirm(out string title, out string message)
    {
        if (IsFixed && ActiveMbc5Layout.HasContent)
        {
            title = Mbc5ProfileName;
            message = Mbc5Text("clear_confirm",
                $"清空{ActiveMbc5Layout.NumberOfSlots}个工作区槽位？不会擦除卡带。",
                "Clear all workspace slots? The cartridge will not be erased.");
            return true;
        }
        if (IsMix && mixGames.Count > 0)
        {
            title = T("fc", "mode", "MIX | NES + MD + SNES (MBCX)");
            message = T("fc", "clear_confirm", "Clear this workspace list? The card is not written until Burn.");
            return true;
        }
        title = string.Empty;
        message = string.Empty;
        return false;
    }

    // ── 辅助：固定槽菜单改名后同步记住标准菜单特征 ──────────────────────

    private void RememberRenamedFixedMenuIfStandard(Mbc5SlotContent renamed)
    {
        if (renamed.Data.Length >= 0x4020 && !Mbc5MaxMenuIdentity.IsKnownExtendedMenu(renamed.Data.Span))
            ClientAppConfigService.RememberFixedSlotMenu(Mbc5MaxMenuIdentity.GetStandardMenuIdentity(renamed.Data.Span));
    }
}
