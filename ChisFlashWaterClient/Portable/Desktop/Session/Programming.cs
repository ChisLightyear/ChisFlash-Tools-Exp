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
        if (IsFlashGbxSession) return DescribeFlashGbxWrite();
        if (IsSuperChisSession) return DescribeSuperChisWrite();
        if (IsMtpSession)
        {
            var mtp = RequireMtpScan();
            if (!changed) throw new InvalidOperationException(T("log", "workspace_no_changes", "No pending changes."));
            int remove = mtp.Entries.Count - workspaceRows.Count(r => !r.IsPending);
            return MtpCartridgeSession.Text("mtp_confirm", GameCount, remove, workspaceRows.Count(r => r.IsPending && Sidecar(r.PendingItem!) != null));
        }
        return BuildBurnConfirmationMessage(WritableScan());
    }

    private bool NeedsFullLayout() => HasMenu && GameCount > 0 && (IsGbaConversionDraft() ||
        !UsesWlTargetPlanningMode(Profile) && workspaceRows.Any(row => row.CartEntry?.WlRecord is { } record &&
            !record.PhysicalBuckets.SequenceEqual(Enumerable.Range(row.CartEntry.StartBucket, record.LogicalBucketCount))));

    internal void Burn(CancellationToken token, bool? keepCurrentGbaGame = null)
    {
        if (IsFlashGbxSession) { BurnFlashGbx(token); return; }
        if (IsSuperChisSession) { BurnSuperChis(token); return; }
        if (IsMtpSession) { BurnMtp(token); return; }
        var scan = WritableScan();
        var kind = GetRequiredSelectedProgrammerKind();
        string name = RequirePort();
        token.ThrowIfCancellationRequested();
        if (!IsGb && IsGbaConversionDraft() && keepCurrentGbaGame == false)
        {
            // P0-01: 放弃保留旧游戏仅排除对应转换行，不加入 removedGbaGames，避免额外擦除旧启动扇区填 CHIS。
            workspaceRows.RemoveAll(r => r.PendingItem is null && r.CartEntry is not null);
            gbaIncludeCartGameInDraft = false;
        }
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
            if (currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(ShellText("VFHRAM 保留系统区，不允许使用 MIX 模式写入。",
                    "VFHRAM reserves a system area and cannot be written using MIX mode."));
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
            if (currentScanResult?.IsVfhram == true)
                throw new InvalidOperationException(ShellText("VFHRAM 保留系统区，不允许使用固定槽或完整镜像模式写入。",
                    "VFHRAM reserves a system area and cannot be written using fixed-slot or full-image modes."));
            byte[] image = IsFixed ? ActiveMbc5Layout.BuildImage() : BuildGbcImage();
            WriteGbcImageOnDevice(name, scan, image, token, isRtcSingleGame: IsRtc, sourceRomBytes: IsRtc ? gbcImageData?.Length : null);
            if (IsFixed)
            {
                scan.Mbc5FixedSlotRomImage = image;
                mbc5ScannedSaveLayout = ActiveMbc5AppliedLayout = ActiveMbc5Layout.Snapshot();
                if (ActiveMbc5Layout.GetContent(0) is { Data.Length: >= 0x4020 } menu && !Mbc5MaxMenuIdentity.IsKnownExtendedMenu(menu.Data.Span))
                    Services.AppConfigService.RememberFixedSlotMenu(Mbc5MaxMenuIdentity.GetStandardMenuIdentity(menu.Data.Span));
            }
            else CompleteRtcBurnPostState();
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
            else if (!IsGb && (!HasMenu || NeedsFullLayout() || (HasMenu && GameCount == 0 && IsGbaConversionDraft())))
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
        ResetWorkspace(clearFixedSlots: false);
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

    internal void CompleteRtcBurnPostState()
    {
        ForgetHardware(resetProgrammer: false);
        ResetWorkspace(clearFixedSlots: false);
    }

    private WaterCartScanResult ClearOnDevice(WaterCartScanResult scan, ProgrammerKind kind, CancellationToken token)
    {
        bool clear = HasPendingGbaWorkspaceClear();
        if (!clear && !HasPendingGbaHeadRemoval()) throw new InvalidOperationException(ShellText("没有待清除的内容。", "Nothing to remove."));
        uint[] sectors = clear ? PendingGbaWorkspaceEraseSectors(scan) : [GbaWorkspaceClearPlan.PlanHeadErase(scan).Address];
        using var protocol = new WaterDeviceProtocol(RequirePort(), ReportTransferredBytes) { TransferCancellation = token };
        OpenProgrammerProtocol(protocol, kind);
        EraseGbaWorkspaceSectors(protocol, kind, scan, sectors, UseDirectGbaWorkspaceErase(scan, Profile), token,
            operationTitle: clear ? null : ShellText("清除启动头", "Clear boot header"),
            markFirstSector: !clear);
        CompleteGbaRomProgress(protocol);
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
        bool canUseEngineForLegacySingle =
            Profile != BurnProfileMode.ChisFlash10 &&
            !scan.Geometry.IsCfiWindowBlank &&
            scan.Geometry.BufferWriteBytes > 0 &&
            RomRangeReader.UsesDirectLinearGbaAddressing(scan, true);
        if (!HasMenu && kind == ProgrammerKind.BeggarLegacy && !canUseEngineForLegacySingle)
        {
            WriteLegacyImage(protocol, image, scan, token);
            return after;
        }

        IReadOnlyList<WaterNorWriteSegment> segments;
        if (HasMenu)
            segments = GbaCardWritePlan.Multicart(image, scan.Geometry.DeviceSizeBytes, sector);
        else
        {
            var sectorMap = NorSectorMap.FromGeometry(scan.Geometry, sector);
            int length = checked((int)sectorMap.AlignEndExclusive(0, image.Length));
            var aligned = new byte[length];
            image.CopyTo(aligned, 0);
            aligned.AsSpan(image.Length).Fill(0xff);
            segments = [new() { StartAddress = 0, Data = aligned, Label = "GBA ROM" }];
        }
        bool directLinearSingle = !HasMenu && RomRangeReader.UsesDirectLinearGbaAddressing(scan, true);
        var clear = PendingGbaWorkspaceEraseSectors(scan, segments);
        if (!HasMenu && kind == ProgrammerKind.BeggarLegacy)
        {
            BeginMeasuredProgress(segments[0].Label,
                CountSegmentProgressWorkBytes(segments[0], scan.Geometry) + (long)clear.Length * sector,
                CountSegmentProgressUnits(segments[0], scan.Geometry) + clear.Length);
        }
        EraseGbaWorkspaceSectors(protocol, kind, scan, clear, UseDirectGbaWorkspaceErase(scan, Profile), token);
        ProgramNorSegments(protocol, kind, scan.Geometry, segments, token, HasMenu ? Profile : null, directLinearSingle);
        CompleteGbaRomProgress(protocol);
        return after;
    }

    private void WriteLegacyImage(WaterDeviceProtocol protocol, byte[] image, WaterCartScanResult scan, CancellationToken token)
    {
        var clear = PendingGbaWorkspaceEraseSectors(scan, [new WaterNorWriteSegment { Data = image }]);
        int sectorSize = ResolveGbaPpbSectorSizeBytes(scan);
        string label = workspaceRows.Count == 1 ? GetWorkspaceRowDisplayTitle(workspaceRows[0]) : "GBA ROM";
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
        WriteLegacyGbaRomWithLogs(
            image,
            label,
            sectorSize,
            WriteWord,
            Read,
            Write,
            token,
            beforeErase: clear.Length == 0 ? null : () =>
                EraseGbaWorkspaceSectors(protocol, ProgrammerKind.BeggarLegacy, scan, clear, UseDirectGbaWorkspaceErase(scan, Profile), token),
            writeLayout: (scan.Geometry.DeviceSizeBytes, sectorSize, scan.Geometry.BufferWriteBytes));
    }

    internal void Maintain(Maintenance task, CancellationToken token)
    {
        if (IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        if (!CanMaintain(task, out string blocked))
            throw new InvalidOperationException(blocked);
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
            if (IsGb)
            {
                AppendLog(T("value", "unlock_ppb_start_gbc", "Start unlocking GBC PPB."));
            }
            else
            {
                int mask = ResolveGbaPpbChipMask(scan, kind);
                AppendLog(Tf("value", "unlock_ppb_start",
                    "Start unlocking PPB. Targets={0}, mask=0x{1:X}.",
                    CountPpbTargets(mask), mask));
            }
            try
            {
                if (IsGb) UnlockGbcPpbOnDevice(name, kind);
                else UnlockGba(scan, kind, ResolveGbaPpbChipMask(scan, kind));
                scan.IsWriteProtected = false;
                scan.WriteProtectionReason = "";
                AppendLog(T("value", "unlock_ppb_done", "PPB unlock completed."));
            }
            catch (Exception ex)
            {
                AppendLog(Tf("value", "unlock_ppb_failed", "PPB unlock failed: {0}", ex.Message));
                throw;
            }
            return;
        }
        if (task == Maintenance.EraseConfiguration)
        {
            if (IsSuperChisSession) { EraseSuperChisDirectoryOnDevice(token); return; }
            EraseHeadAreaOnDevice(name, kind, scan);
        }
        else
        {
            if (IsSuperChisSession) { EraseSuperChisEntireNorOnDevice(token); return; }
            var (_, targetMask, targetCount, capacityMiB) = ResolveEntireNorEraseTargets(scan);
            lastScannedPortName = string.Empty;
            AppendLog(Tf("log", "erase_entire_nor_start",
                "Start full NOR erase. Capacity={0} MiB, targets={1}, mask=0x{2:X}.",
                capacityMiB, targetCount, targetMask));
            try
            {
                if (IsGb) EraseEntireGbcNorOnDevice(name, kind, scan);
                else if (kind == ProgrammerKind.BeggarLegacy)
                    EraseEntireLegacyNorOnDevice(name, scan, targetCount);
                else
                {
                    if (!SkipPpbUnlockForPowerMeasurement) UnlockGba(scan, kind, targetMask);
#pragma warning disable CS0162
                    else AppendLog(T("log", "skip_ppb_unlock_power_test", "Skipping PPB unlock (power measurement mode)."));
#pragma warning restore CS0162
                    EraseEntireNorOnDevice(name, kind, scan, targetMask);
                }
                AppendLog(T("log", "erase_entire_nor_done", "Full NOR erase completed."));
                if (IsMix)
                    AppendLog(T("status", "erase_entire_nor_rescan_required", "Full NOR erase finished. Please re-analyze the cartridge."));
            }
            catch (Exception ex)
            {
                AbortMeasuredProgress();
                AppendLog(Tf("log", "erase_entire_nor_failed", "Full NOR erase failed: {0}", ex.Message));
                throw;
            }
        }
        ForgetHardware();
    }

    private void UnlockGba(WaterCartScanResult scan, ProgrammerKind kind, int mask)
    {
        int sector = ResolveGbaPpbSectorSizeBytes(scan);
        UnlockGbaPpbOnDevice(RequirePort(), kind, mask, sector, ResolveGbaPpbSectorsPerTarget(scan, kind, CountPpbTargets(mask), sector));
    }
}
