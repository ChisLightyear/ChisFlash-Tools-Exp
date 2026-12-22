using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;

namespace ChisFlashWaterClient;

internal enum Maintenance { EraseNor, EraseConfiguration, UnlockPpb, RebuildMix }

internal sealed partial class Form1
{
    private WaterCartScanResult? GetEntireNorEraseScanSnapshot() => HasActiveScanResult() ? currentScanResult : null;

    internal string DescribeWrite()
    {
        if (IsMtpSession)
        {
            var mtp = RequireMtpScan();
            if (!changed) throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));
            int remove = mtp.Entries.Count - workspaceRows.Count(r => !r.IsPending);
            return MtpCartridgeSession.Text("mtp_confirm", GameCount, remove, workspaceRows.Count(r => r.IsPending && Sidecar(r.PendingItem!) != null));
        }
        var scan = WritableScan();
        string detail = $"{PortName} · {ProfileName(Profile)}\n{scan.ChipName}  {scan.RawNorIdHex}\n";
        if (Profile == BurnProfileMode.GbcUnselected) throw new InvalidOperationException(ProfileName(Profile));
        if (!changed) throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));
        if (Profile == BurnProfileMode.WaterLinkChdr)
        {
            BuildChdrDirectoryDraft(scan);
            detail += LocalizedText.T("client", "chdr_confirm",
                "Commit the CHDR directory changes. Removed entries will disappear from the menu. ROM data and save slots are retained.");
        }
        else if (HasTitleOnlyChange())
            detail += ShellText("将仅擦写标题所在扇区。", "Rewrite only the sectors containing edited ROM titles.");
        else if (IsMix)
        {
            var snapshot = RequireMix();
            if (!snapshot.IsFc) detail += (snapshot.Warning ?? "") + ShellText("\n将重建 MIX v2 目录并覆盖原卡内容。", "\nConvert to MIX v2 and replace the current contents.");
        }
        else if (IsFixed || IsRtc)
        {
            detail += ShellText("将完整擦写 NOR，覆盖卡内所有游戏。独立 SRAM 保留。", "Erase the entire NOR and replace all games. Separate SRAM is preserved.");
            if (IsRtc) detail += "\n" + RtcHeaderNotice(InspectRtcGame(gbcImageData));
        }
        else if (ShouldEraseGbcFreeMenu(workspaceRows))
            detail += ShellText("将擦除 GB 菜单和目录区的前 1 MiB。", "Erase the first 1 MiB containing the GB menu and directory.");
        else if (IsGbcFreeWorkspace() && HasMenu)
            detail += ShellText($"将更新 {MenuName} 菜单和目录。", $"Update the {MenuName} menu and directory.") + MaxSaveMigrationNotice(workspaceRows);
        else if (!IsGb)
        {
            if (HasPendingGbaWorkspaceClear()) detail += GbaWorkspaceClearConfirmation();
            else if (GameCount == 0 && !HasMenu && HasPendingGbaHeadRemoval())
                detail += ShellText("将擦除首扇区并填入 CHIS，原游戏将无法启动。", "Erase the boot sector and fill it with CHIS. The game will no longer boot.");
            else if (NeedsFullLayout())
                detail += ShellText("将按工作区顺序重新分配游戏区，最后覆盖前 4 MiB 菜单和目录。", "Repack games and replace the first 4 MiB containing the menu and directory.");
            else if (!HasMenu)
                detail += ShellText("将从地址 0 开始覆盖游戏 ROM。", "Overwrite the game ROM starting at address 0.");
            detail += GbaMappedHeadEraseNotice(scan);
        }
        return detail + ShellText($"\n工作区共 {GameCount} 个游戏。继续将把变更写入卡带。", $"\n{GameCount} games in the workspace. Apply changes to this cartridge?");
    }

    private bool NeedsFullLayout() => HasMenu && GameCount > 0 && (IsGbaConversionDraft() ||
        !UsesWlTargetPlanningMode(Profile) && workspaceRows.Any(row => row.CartEntry?.WlRecord is { } record &&
            !record.PhysicalBuckets.SequenceEqual(Enumerable.Range(row.CartEntry.StartBucket, record.LogicalBucketCount))));

    internal void Burn(CancellationToken token)
    {
        if (IsMtpSession) { BurnMtp(token); return; }
        var scan = WritableScan();
        var kind = GetRequiredSelectedProgrammerKind();
        string name = RequirePort();
        token.ThrowIfCancellationRequested();
        if (Profile == BurnProfileMode.WaterLinkChdr)
        {
            var draft = BuildChdrDirectoryDraft(scan);
            if (kind != ProgrammerKind.WaterLink)
                throw new NotSupportedException(LocalizedText.T("client", "chdr_write_requires",
                    "CHDR writes require WaterLink sector passthrough and 128 KiB NOR sectors."));
            using var protocol = new WaterDeviceProtocol(name, ReportTransferredBytes) { TransferCancellation = token };
            OpenProgrammerProtocol(protocol, kind);
            using var bus = new WaterChdrNorBus(protocol)
            {
                Geometry = scan.Geometry, EraseSector = TryEraseWaterLinkSectorPassthrough,
            };
            int active = ChdrCartridgeService.CommitDirectory(bus, draft, scan.ChdrActiveCopyIndex);
            WaterCartScanner.ApplyChdrDirectory(scan, draft, active, legacy: false);
            ResetWorkspace();
            LoadInstalled(scan);
            return;
        }
        if (IsMix)
        {
            var expected = RequireMix();
            using var io = new FcIo(this, name, token);
            io.EnsureNorPresent();
            mixSnapshot = FcCardEngine.Write(io, expected, mixGames, !expected.IsFc, token, MixProgress);
            mixGames.Clear();
            mixGames.AddRange(mixSnapshot.Games.Select(game => game.Copy()));
            changed = false;
            return;
        }
        if (HasTitleOnlyChange())
        {
            WriteTitles(scan, kind, token);
            changed = false;
            return;
        }
        if (IsFixed || IsRtc)
        {
            byte[] image = IsFixed ? ActiveMbc5Layout.BuildImage() : BuildGbcImage();
            WriteGbcImageOnDevice(name, scan, image, token);
            if (IsFixed)
            {
                scan.Mbc5FixedSlotRomImage = image;
                mbc5ScannedSaveLayout = ActiveMbc5AppliedLayout = ActiveMbc5Layout.Snapshot();
                if (ActiveMbc5Layout.GetContent(0) is { Data.Length: >= 0x4020 } menu && !Mbc5MaxMenuIdentity.IsKnownExtendedMenu(menu.Data.Span))
                    Services.AppConfigService.RememberFixedSlotMenu(Mbc5MaxMenuIdentity.GetStandardMenuIdentity(menu.Data.Span));
            }
            else ForgetHardware();
            changed = false;
            return;
        }
        var measured = scan.Geometry;
        if (!IsGb && (measured.IsCfiWindowBlank || measured.SectorSizeBytes <= 0 || measured.DeviceSizeBytes <= 0))
            scan.Geometry = PlanningScan(scan).Geometry;
        WaterCartScanResult after;
        try
        {
            if (!IsGb && !HasMenu && GameCount == 0)
                after = ClearOnDevice(scan, kind, token);
            else if (!IsGb && (!HasMenu || NeedsFullLayout()))
                after = ProgramImage(scan, kind, token);
            else
            {
                var rows = CreateWorkspaceSnapshot();
                bool eraseMenu = ShouldEraseGbcFreeMenu(rows);
                PendingRomImportItem? single = null;
                if (IsGbcFreeWorkspace() && !HasMenu && !eraseMenu)
                    single = rows.SingleOrDefault()?.PendingItem ?? throw new InvalidOperationException(ShellText("请添加待写入的游戏。", "Add a game to write."));
                after = ImportRomFilesOnDevice(name, kind, scan, rows, Profile, false, FontPath, null,
                    GetSelectedGbcMenuLanguageMode(), menuSelection, token, IsGbcFreeWorkspace() && HasMenu && rows.Count == 0,
                    eraseMenu, single);
            }
        }
        finally { scan.Geometry = measured; }
        if (!IsGb) after.Geometry = measured;
        currentScanResult = after;
        ResetWorkspace();
        LoadInstalled(after);
    }

    internal ChdrDirectory BuildChdrDirectoryDraft(WaterCartScanResult scan)
    {
        if (scan.ChdrDirectory is not { } source || gbaDraftMenu is not null || gbaMenuRemoved ||
            workspaceRows.Any(row => row.PendingItem is not null || row.CartEntry is null))
            throw new NotSupportedException(LocalizedText.T("client", "chdr_directory_only",
                "CHDR supports renaming, reordering and removing existing games. Use MTP for ROM or menu changes."));

        // 草稿与活动目录分离。删除只释放条目，保留 SPI 归属；排序只改显示顺序。
        var draft = new ChdrDirectory
        {
            Seq = source.Seq, NextOrder = source.NextOrder, MenuSize = source.MenuSize,
            MenuFileName = source.MenuFileName, Reserved2Byte0 = source.Reserved2Byte0,
        };
        source.Owners.CopyTo(draft.Owners, 0);
        var orders = workspaceRows.Select(row => source.Entries[row.CartEntry!.EntrySlot].Order).Order().ToArray();
        for (int i = 0; i < workspaceRows.Count; i++)
        {
            var row = workspaceRows[i];
            int slot = row.CartEntry!.EntrySlot;
            draft.Entries[slot] = source.Entries[slot] with { Order = orders[i], Name = GetWorkspaceRowDisplayTitle(row) };
        }
        if (!ChdrDirectoryCodec.IsSane(draft))
            throw new InvalidDataException(LocalizedText.T("client", "chdr_invalid", "Invalid CHDR directory or menu filename."));
        return draft;
    }

    internal void InvalidateAfterFailedWrite()
    {
        // 实际写入可能只完成了一部分。保留本地文件，丢弃已失效的卡内地址和扫描结果。
        ForgetHardware();
    }

    private WaterCartScanResult ClearOnDevice(WaterCartScanResult scan, ProgrammerKind kind, CancellationToken token)
    {
        bool clear = HasPendingGbaWorkspaceClear();
        if (!clear && !HasPendingGbaHeadRemoval()) throw new InvalidOperationException(ShellText("没有待清除的内容。", "Nothing to remove."));
        uint[] sectors = clear ? PendingGbaWorkspaceEraseSectors(scan) : [GbaWorkspaceClearPlan.PlanHeadErase(scan).Address];
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        EraseGbaWorkspaceSectors(protocol, kind, scan, sectors, UseDirectGbaWorkspaceErase(scan, Profile), token, markFirstSector: !clear);
        return clear ? GbaWorkspaceClearPlan.BuildClearedScanResult(scan) : GbaWorkspaceClearPlan.BuildHeadRemovedScan(scan);
    }

    private WaterCartScanResult ProgramImage(WaterCartScanResult scan, ProgrammerKind kind, CancellationToken token)
    {
        if (HasMenu && HeadAtRisk) throw new InvalidOperationException(ShellText("请先确认原游戏的导出选择。", "Resolve the installed game export first."));
        byte[] image = BuildImage(scan, token);
        int sector = scan.Geometry.SectorSizeBytes;
        if (image.Length > scan.Geometry.DeviceSizeBytes || !HasMenu && image.Length > ChisFlash10Image.CapacityBytes)
            throw new InvalidDataException(T("client", "image_exceeds_nor", "Image exceeds NOR capacity."));
        token.ThrowIfCancellationRequested();
        var after = GbaScanAfterWrite(image, scan);
        if (Profile == BurnProfileMode.ChisFlash10 && kind != ProgrammerKind.BeggarLegacy)
            throw new InvalidOperationException("ChisFlash 1.0V · Beggar");
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        if (!HasMenu && kind == ProgrammerKind.BeggarLegacy)
        {
            WriteLegacyImage(protocol, image, scan, token);
            return after;
        }

        IReadOnlyList<WaterNorWriteSegment> segments;
        if (HasMenu)
            segments = GbaCardWritePlan.Multicart(image, scan.Geometry.DeviceSizeBytes, sector);
        else
        {
            int length = checked((image.Length + sector - 1) / sector * sector);
            var aligned = new byte[length];
            image.CopyTo(aligned, 0);
            aligned.AsSpan(image.Length).Fill(0xff);
            segments = [new() { StartAddress = 0, Data = aligned, Label = "GBA ROM" }];
        }
        var clear = PendingGbaWorkspaceEraseSectors(scan, segments);
        EraseGbaWorkspaceSectors(protocol, kind, scan, clear, UseDirectGbaWorkspaceErase(scan, Profile), token);
        ProgramNorSegments(protocol, kind, scan.Geometry, segments, token, HasMenu ? Profile : null);
        CompleteGbaRomProgress(protocol);
        return after;
    }

    private void WriteLegacyImage(WaterDeviceProtocol protocol, byte[] image, WaterCartScanResult scan, CancellationToken token)
    {
        var clear = PendingGbaWorkspaceEraseSectors(scan, [new WaterNorWriteSegment { Data = image }]);
        int written = 0;
        void WriteWord(uint address, ushort word)
        {
            bool ok = Profile == BurnProfileMode.ChisFlash10
                ? protocol.TryWriteRom(address, BitConverter.GetBytes(word))
                : protocol.TryWriteGbaNorCommands([(address, word)], Timeout.Infinite);
            if (!ok) throw new IOException(protocol.DescribeLastAckFailure());
        }
        byte[] Read(uint address, int length)
        {
            var bytes = new byte[length];
            if (!protocol.TryReadRom(address, bytes)) throw new IOException(ShellText("读取 ROM 状态失败。", "ROM status read failed."));
            return bytes;
        }
        void Write(uint address, byte[] data, ushort buffer)
        {
            if (!protocol.TryProgramRom(address, data, buffer, Timeout.Infinite)) throw new IOException(protocol.DescribeLastAckFailure());
        }
        var timing = LegacyGbaRomWriter.Write(image, WriteWord, Read, Write, Thread.Sleep,
            (current, _, step) =>
            {
                if (step != "write") return;
                AdvanceMeasuredProgress(current - written, 1);
                written = current;
            }, token, beforeErase: clear.Length == 0 ? null : () =>
                EraseGbaWorkspaceSectors(protocol, ProgrammerKind.BeggarLegacy, scan, clear, UseDirectGbaWorkspaceErase(scan, Profile), token),
            startSectorErase: StartLandscapeErase,
            finishSectorErase: FinishLegacyRomSectorErase,
            beginErase: count => BeginMeasuredProgressPhase(count, true, ShellText("擦除", "Erase")),
            beginProgram: () => BeginMeasuredProgressPhase((image.Length + 4095) / 4096, false, ShellText("写入", "Program")),
            writeLayout: (scan.Geometry.DeviceSizeBytes, ResolveGbaPpbSectorSizeBytes(scan), scan.Geometry.BufferWriteBytes));
        CompleteLegacyGbaRomProgress(image.Length, timing);
    }

    internal void Maintain(Maintenance task, CancellationToken token)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        var scan = WritableScan();
        string name = RequirePort();
        var kind = GetRequiredSelectedProgrammerKind();
        if (task == Maintenance.RebuildMix)
        {
            var expected = RequireMix();
            using var io = new FcIo(this, name, token);
            io.EnsureNorPresent();
            mixSnapshot = FcCardEngine.RebuildConfiguration(io, expected, token, MixProgress);
            return;
        }
        if (task == Maintenance.UnlockPpb)
        {
            if (!CanUnlockPpbCurrentScan(out var reason)) throw new InvalidOperationException(reason);
            if (IsGb) UnlockGbcPpbOnDevice(name, kind);
            else UnlockGba(scan, kind, ResolveGbaPpbChipMask(scan, kind));
            scan.IsWriteProtected = false;
            scan.WriteProtectionReason = "";
            return;
        }
        if (!CanEraseEntireNorCurrentScan(out string error)) throw new InvalidOperationException(error);
        if (task == Maintenance.EraseConfiguration) EraseHeadAreaOnDevice(name, kind, scan);
        else if (IsGb) EraseEntireGbcNorOnDevice(name, kind, scan);
        else if (kind == ProgrammerKind.BeggarLegacy)
            EraseEntireLegacyNorOnDevice(name, scan, scan.Geometry.IsS70Gl02GsDualDie ? 2 : 1);
        else
        {
            int mask = ResolveGbaPpbChipMask(scan, kind);
            if (!SkipPpbUnlockForPowerMeasurement) UnlockGba(scan, kind, mask);
            EraseEntireNorOnDevice(name, kind, scan, mask);
        }
        ForgetHardware();
    }

    private void UnlockGba(WaterCartScanResult scan, ProgrammerKind kind, int mask)
    {
        int sector = ResolveGbaPpbSectorSizeBytes(scan);
        UnlockGbaPpbOnDevice(RequirePort(), kind, mask, sector, ResolveGbaPpbSectorsPerTarget(scan, kind, CountPpbTargets(mask), sector));
    }
}
