using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using ChisFlash.Preview;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class WorkspaceModesAndMacBundleChecks
{
    internal static void Run(Action<bool, string> check, string tempRoot)
    {
        VerifyWorkspaceModeBlocks(check, tempRoot);
        VerifyMacAppBundlePathsAndAdHocSigner(check, tempRoot);
    }

    private static void VerifyWorkspaceModeBlocks(Action<bool, string> check, string tempRoot)
    {
        using var s = new Form1 { Confirm = _ => true };

        check(s.WorkspaceModes.All.Count == Enum.GetValues<WorkspaceModeKind>().Length &&
              s.WorkspaceModes.All.Select(m => m.Kind).ToHashSet().SetEquals(Enum.GetValues<WorkspaceModeKind>()),
            "WorkspaceModeRegistry 必须完整注册所有互斥的工作区行为积木");

        foreach (var mode in s.WorkspaceModes.All)
        {
            check(ReferenceEquals(s.WorkspaceModes.Get(mode.Kind), mode),
                $"WorkspaceModes.Get({mode.Kind}) 必须返回对应的单例工作区积木");
        }

        // 每张目录卡都要能进入与写入策略对应的工作区。
        foreach (var profile in Enum.GetValues<Mode>().Where(m => m != Mode.GbcUnselected))
        {
            var entry = CartridgeCatalog.FindByLegacyMode(profile.ToString()) ??
                throw new InvalidOperationException($"卡型未登记：{profile}");
            using var card = new Form1 { Confirm = _ => true };
            if (entry.Platform != CartridgePlatform.GBA) card.SetMode(true);
            card.SelectProfile(profile);
            var expected = entry.WriteStrategy switch
            {
                CartridgeWriteStrategy.ChdrV2 => WorkspaceModeKind.Chdr,
                CartridgeWriteStrategy.SuperChisNor => WorkspaceModeKind.SuperChis,
                CartridgeWriteStrategy.CustomDevice when profile == Mode.Vfhram => WorkspaceModeKind.Vfhram,
                CartridgeWriteStrategy.FixedSlots5 or CartridgeWriteStrategy.FixedSlots16 => WorkspaceModeKind.Mbc5Fixed,
                CartridgeWriteStrategy.MixV2 => WorkspaceModeKind.Mix,
                CartridgeWriteStrategy.SingleAtZero when card.IsGb => WorkspaceModeKind.GbcRtcSingle,
                CartridgeWriteStrategy.ReadOnlyMaskRom or CartridgeWriteStrategy.MulticartMenu when card.IsGb => WorkspaceModeKind.GbcFree,
                CartridgeWriteStrategy.ReadOnlyMaskRom or CartridgeWriteStrategy.SingleAtZero => WorkspaceModeKind.GbaSingle,
                CartridgeWriteStrategy.Chm1Fragment or CartridgeWriteStrategy.LegacyBucket4M or CartridgeWriteStrategy.WlmiV2 => WorkspaceModeKind.GbaMulticart,
                _ => throw new InvalidOperationException($"未覆盖的工作区策略：{entry.WriteStrategy}"),
            };
            check(card.ActiveWorkspace.Kind == expected && (entry.WriteStrategy != CartridgeWriteStrategy.ReadOnlyMaskRom ||
                (!card.CanImportWorkspaceRom && !card.CanBurnWorkspace && !card.CanEditWorkspaceGame)),
                $"{profile} 工作区路由或正版卡权限错误");
        }

        // 1. GBA 合卡积木 (默认)
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.GbaMulticart &&
              s.ImageExtension == "gba" && s.CanReorder,
            "默认 GBA 合卡卡型应路由至 GbaMulticartWorkspaceMode");

        // 2. GBA 单卡积木
        s.SelectProfile(Mode.ChisFlash11VVirtualClock);
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.GbaSingle &&
              !s.HasMenu && !s.CanReorder && !s.CanBatchMatchCovers && s.ImageExtension == "gba",
            "GBA 单卡卡型应路由至 GbaSingleWorkspaceMode");

        // 3. SuperChis 积木
        s.SelectProfile(Mode.SuperChis);
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.SuperChis &&
              s.CanReorder && !s.CanBatchMatchCovers && s.ImageExtension == "gba",
            "SuperChis 卡型应路由至 SuperChisWorkspaceMode");

        // 4. GB/GBC 自由合卡积木
        s.SetMode(gb: true);
        s.SelectProfile(Mode.BeggarMaxSram);
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.GbcFree &&
              s.CanReorder && s.ImageExtension == "gbc",
            "GB/GBC MAX 自由合卡应路由至 GbcFreeWorkspaceMode");

        // 5. GB/GBC RTC 单卡积木
        s.SelectProfile(Mode.MbcxRtcThirtyTwoMiB);
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.GbcRtcSingle &&
              !s.HasMenu && !s.CanReorder && s.ImageExtension == "gbc",
            "GB/GBC MBCX RTC 单卡应路由至 GbcRtcSingleWorkspaceMode");

        // 6. MBC5 固定槽积木
        s.SelectProfile(Mode.GbcSixteenInOne);
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.Mbc5Fixed &&
              !s.CanReorder && s.ImageExtension == "gbc",
            "MBC5 MAX 16合1 应路由至 Mbc5FixedWorkspaceMode");

        // 7. MIX v2 积木
        s.SelectProfile(Mode.FcMbcx);
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.Mix &&
              !s.HasMenu && s.CanReorder && s.ImageExtension == "bin",
            "MIX v2 卡型应路由至 MixWorkspaceMode");

        // 8. FlashGBX 积木（验证 DMG 下 Profile=GbcUnselected 时拖拽导入、预检与离线模拟器预览均正常工作）
        s.SelectProfile(Mode.GbcUnselected);
        const string sampleDmg = """
        {
            "type": "DMG",
            "names": [ "Test DMG Flash Cart" ],
            "flash_ids": [ [ 0x01, 0xAD ] ],
            "voltage": 3.3,
            "flash_size": 0x100000,
            "sector_size": 0x10000,
            "command_set": "AMD",
            "commands": {
                "reset": [ [ 0x000, 0xF0 ] ],
                "read_identifier": [ [ 0xAAA, 0xAA ], [ 0x555, 0x55 ], [ 0xAAA, 0x90 ] ],
                "sector_erase": [ [ 0xAAA, 0xAA ], [ 0x555, 0x55 ], [ 0xAAA, 0x80 ], [ 0xAAA, 0xAA ], [ 0x555, 0x55 ], [ "SA", 0x30 ] ],
                "single_write": [ [ 0xAAA, 0xAA ], [ 0x555, 0x55 ], [ 0xAAA, 0xA0 ], [ "PA", "PD" ] ]
            }
        }
        """;
        var dmgCfg = FlashGbxConfigParser.Parse("fc_DMG_ModeBlock.txt", sampleDmg, FlashGbxConfigSource.UserCustom);
        s.ApplyFlashGbxConfig(dmgCfg, recordRecent: false);
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.FlashGbx && s.ActiveBurnPolicy?.Engine == BurnEngine.FlashGbx && s.ImageExtension == "gbc" && !s.CanReorder,
            "启用 FlashGBX 后应最高优先级路由至 FlashGbxWorkspaceMode");

        string workDir = Path.Combine(tempRoot, "mode_blocks_fgbx");
        Directory.CreateDirectory(workDir);
        byte[] dmgRom = new byte[0x8000];
        Encoding.ASCII.GetBytes("FGBX BLOCK").CopyTo(dmgRom, 0x134);
        dmgRom[0x143] = 0x80; // GBC
        dmgRom[0x147] = 0x19; // MBC5
        byte[] repairedDmg = GameBoyRomHeaderService.RepairHeaderAndChecksums(dmgRom);
        string dmgRomPath = Path.Combine(workDir, "fgbx_block.gbc");
        File.WriteAllBytes(dmgRomPath, repairedDmg);

        var rep = s.ImportWithReport([dmgRomPath]);
        check(rep.AddedCount == 1 && s.GameCount == 1 && s.Changed,
            "FlashGbxWorkspaceMode 在 Profile=GbcUnselected 时仍应支持直接 Import 单 ROM");
        var pf = s.PrepareBurnPreflight();
        check(pf.CanProceed && pf.ConfirmMessage.Contains("Test DMG Flash Cart", StringComparison.Ordinal),
            "FlashGbxWorkspaceMode 在 DMG 模式下 PrepareBurnPreflight 不应被 GbcUnselected 误拦截");
        check(s.CanLaunchEmulatorPreview(0, false),
            "FlashGbxWorkspaceMode 暂存本地 ROM 后应支持离线模拟器预览");
        var previewImg = s.BuildPreviewCartridgeImage(0, false, CancellationToken.None);
        check(previewImg.Platform == PreviewPlatform.Gbc && previewImg.RomBytes.Length == repairedDmg.Length,
            "FlashGbxWorkspaceMode 构建的离线预览镜像应保持原 GBC ROM 平台与字节长度");
        s.Remove(0);
        check(s.GameCount == 0 && !s.Changed,
            "FlashGbxWorkspaceMode.Remove(0) 应清理暂存草稿并复位 Changed");
        s.ExitFlashGbxMode();

        // 直接切换设备、平台和配置，不能借用上一张卡的测量值。
        using var transitions = new Form1 { Confirm = _ => true };
        transitions.SelectDevice(new("offline-A", "A", ProgrammerModules.Beggar, "A"));
        transitions.ApplyFlashGbxConfig(dmgCfg, false);
        transitions.RememberFlashGbxProbe(new([dmgCfg], [1, 0xAD],
            new(8 << 20, 32, [], 0, true, false, true, false, 2.7, 3.6)), true);
        check(transitions.GetCapacitySummary().CapacityBytes == 8 << 20 && transitions.HasCartResponse,
            "当前探测应优先使用实测 CFI");
        transitions.SelectDevice(new("offline-B", "B", ProgrammerModules.Beggar, "B"));
        check(transitions.LastFlashGbxCfi is null && transitions.LastFlashGbxObservedId is null &&
              transitions.LastFlashGbxMatches.Count == 0 && !transitions.HasCartResponse &&
              transitions.GetCapacitySummary().CapacityBytes == 1 << 20, "切换设备仍在使用旧卡探测结果");
        transitions.ExitFlashGbxMode();
        check(!transitions.IsGb && transitions.ActiveWorkspace.Kind == WorkspaceModeKind.GbaMulticart,
            "临时使用 DMG 配置后应恢复原 GBA 平台和卡型");
        transitions.SelectProfile(Mode.ChisFlash12L);
        transitions.ApplyFlashGbxConfig(dmgCfg, false);
        check(transitions.ActiveCartridge is null && transitions.BuildDelayedPowerOffBurnNotice() is null,
            "FlashGBX 不应继承 1.2L 震感库、GPIO 或延迟断电提示");
        transitions.Import([dmgRomPath]);
        string other = Path.Combine(workDir, "other.gbc");
        File.WriteAllBytes(other, repairedDmg);
        foreach (var invalid in new string[][] { [Path.Combine(AppContext.BaseDirectory, "Assets", "menu_NS.gba")],
                     [Path.Combine(workDir, "invalid.ico")], [other, dmgRomPath] })
        {
            bool rejected = false;
            try { transitions.ImportWithReport(invalid); }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { rejected = true; }
            check(rejected && transitions.GameCount == 1 && transitions.Changed,
                "错误平台、非 ROM 或多文件导入必须拒绝并保留旧草稿");
        }
        string rawPath = Path.Combine(workDir, "raw.bin");
        File.WriteAllBytes(rawPath, new byte[0x8000]);
        check(transitions.ImportWithReport([rawPath], 0).AddedCount == 1 &&
            transitions.ReadGame(0, default).Length == 0x8000, "无头裸 BIN 应沿用手选 FlashGBX 配置");
        string zipPath = Path.Combine(workDir, "single.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var output = zip.CreateEntry("sub/one.gbc").Open();
            output.Write(repairedDmg);
        }
        check(transitions.ImportWithReport([zipPath], 0).AddedCount == 1 &&
            transitions.ReadGame(0, default).SequenceEqual(repairedDmg), "FlashGBX 必须解包单 ROM ZIP");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Update))
        {
            using var output = zip.CreateEntry("two.gbc").Open();
            output.Write(repairedDmg);
        }
        bool multiRejected = false;
        try { transitions.ImportWithReport([zipPath]); } catch (InvalidOperationException) { multiRejected = true; }
        check(multiRejected && transitions.ReadGame(0, default).SequenceEqual(repairedDmg), "多 ROM ZIP 不能静默取第一项");
        transitions.SelectDevice(new("MTP::fake", "fake", ProgrammerModules.WaterLinkMtp, "fake"));
        check(!transitions.IsFlashGbxSession && transitions.ActiveWorkspace.Kind == WorkspaceModeKind.Mtp,
            "切换 MTP 时不能遗留 FlashGBX 会话");
        bool blocked = false;
        try { transitions.ApplyFlashGbxConfig(dmgCfg, false); } catch (NotSupportedException) { blocked = true; }
        check(blocked && !transitions.IsFlashGbxSession, "MTP 会话不能被 FlashGBX 配置覆盖");

        foreach (var profile in new[] { Mode.Vfhram, Mode.BeggarMaxSram })
        {
            using var gb = new Form1 { Confirm = _ => true };
            gb.SetMode(true);
            gb.SelectProfile(profile);
            var scan = new WaterCartScanResult { IsBeggarMaxGbcMode = true, IsVfhram = profile == Mode.Vfhram };
            for (int i = 0; i < 2; i++)
                scan.Entries.Add(new() { EntrySlotOverride = i, DirectoryTitleOverride = i == 0 ? "Z" : "A",
                    RomOffsetBankOverride = (i + 1) * 64, RomBankCountOverride = 64 });
            gb.ApplyScanForPreview(scan);
            check(gb.CanDeleteMappingOnly(0) && gb.CanReorder == (profile != Mode.Vfhram), "GB 映射删除与重排权限错误");
            if (profile == Mode.Vfhram)
                check(gb.ActiveWorkspace.Kind == WorkspaceModeKind.Vfhram && !gb.MoveTo(0, 1) &&
                    !gb.SortGamesByTitle(true).OrderChanged && !gb.CanExportWorkspaceImage, "VFHRAM 不支持重排和整卡导出");
            gb.DeleteMappingOnly(0);
            check(gb.GameCount == 1 && gb.Changed && scan.Entries.Count == 2, "映射删除只能修改草稿");
        }

        // USB MTP 积木
        s.SelectDevice(new DeviceChoice("MTP::usb-chimera-test", "usb-chimera-test", ProgrammerModules.WaterLinkMtp, "WaterLink MTP"));
        check(s.ActiveWorkspace.Kind == WorkspaceModeKind.Mtp &&
              !s.CanReorder && s.CanBatchMatchCovers && s.ImageExtension == "gba",
            "选择 MTP 设备后应路由至 MtpWorkspaceMode");
    }

    private static void VerifyMacAppBundlePathsAndAdHocSigner(Action<bool, string> check, string tempRoot)
    {
        string bundleRoot = Path.Combine(tempRoot, "mac_verify", "ChisFlash Water.app");
        string contentsDir = Path.Combine(bundleRoot, "Contents");
        string macOsDir = Path.Combine(contentsDir, "MacOS");
        string resourcesDir = Path.Combine(contentsDir, "Resources");
        Directory.CreateDirectory(macOsDir);
        Directory.CreateDirectory(Path.Combine(resourcesDir, "Languages"));
        Directory.CreateDirectory(Path.Combine(resourcesDir, "Assets"));

        // 1. 验证 AppAssetPaths 在 macOS .app 下的只读资源与用户可写目录隔离
        string fakeAppSupport = Path.Combine(tempRoot, "mac_verify", "Library", "Application Support");
        var resolved = AppAssetPaths.ResolveDirectories(isMacOS: true, macOsDir, fakeAppSupport);
        check(resolved.IsMacBundle &&
              string.Equals(Path.GetFullPath(resolved.BundledDir), Path.GetFullPath(resourcesDir), StringComparison.OrdinalIgnoreCase) &&
              string.Equals(Path.GetFullPath(resolved.MutableDir), Path.GetFullPath(Path.Combine(fakeAppSupport, "ChisFlashWaterClient")), StringComparison.OrdinalIgnoreCase),
            "AppAssetPaths 在 macOS .app 下必须将只读资源指向 Contents/Resources，并将可写目录隔离至 Application Support");

        var nonMac = AppAssetPaths.ResolveDirectories(isMacOS: false, macOsDir, fakeAppSupport);
        check(!nonMac.IsMacBundle && nonMac.BundledDir == macOsDir && nonMac.MutableDir == macOsDir,
            "AppAssetPaths 在非 macOS 平台上应保持原便携目录语义不变");

        // 2. 验证 Info.plist 模板包含 DOTNET_ReadyToRun = 0 防护
        string repoPlist = FindRepoInfoPlist();
        string plistText = File.ReadAllText(repoPlist, Encoding.UTF8);
        check(plistText.Contains("<key>LSEnvironment</key>", StringComparison.Ordinal) &&
              plistText.Contains("<key>DOTNET_ReadyToRun</key>", StringComparison.Ordinal) &&
              plistText.Contains("<string>0</string>", StringComparison.Ordinal),
            "Desktop/Info.plist 必须配置 LSEnvironment -> DOTNET_ReadyToRun=0，防护 .NET 9 Apple Silicon R2R 闪退");

        // 3. 构造完整 64-bit Mach-O + TN2206 .app 包，验证 MacBundleAdHocSigner 签名与防篡改校验
        string renderedPlist = plistText.Replace("@VersionPrefix@", "2.0.46").Replace("@ClientRevision@", "53");
        File.WriteAllText(Path.Combine(contentsDir, "Info.plist"), renderedPlist, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(resourcesDir, "save_types.ini"), "[SRAM]\nSRAM_V=3\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(resourcesDir, "Languages", "zh_CN.ini"), "[meta]\ncode=zh_CN\n", new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(resourcesDir, "Assets", "menu_NS.gba"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        File.WriteAllBytes(Path.Combine(macOsDir, "ChisFlash.Desktop"), BuildSyntheticArm64MachOWithStandaloneAdHocSig(execSegFlags: 0x101UL));

        string codeResPath = MacBundleAdHocSigner.SignAppBundle(bundleRoot);
        check(File.Exists(codeResPath), "MacBundleAdHocSigner 应生成 Contents/_CodeSignature/CodeResources");
        MacBundleAdHocSigner.VerifyAppBundle(bundleRoot);

        // 验证原有的 .NET JIT execSegFlags (0x101) 在重签后完整保留
        byte[] signedExe = File.ReadAllBytes(Path.Combine(macOsDir, "ChisFlash.Desktop"));
        uint sigOff = BinaryPrimitives.ReadUInt32LittleEndian(signedExe.AsSpan(32 + 72 + 8, 4));
        uint cdOff = BinaryPrimitives.ReadUInt32BigEndian(signedExe.AsSpan((int)sigOff + 16, 4));
        ulong preservedExecFlags = BinaryPrimitives.ReadUInt64BigEndian(signedExe.AsSpan((int)sigOff + (int)cdOff + 80, 8));
        check(preservedExecFlags == 0x101UL,
            $"MacBundleAdHocSigner 必须完整保留 CodeDirectory 0x20400 中的 execSegFlags (期望 0x101, 实际 0x{preservedExecFlags:X})");

        // 篡改资源文件必须触发 VerifyAppBundle 失败
        string resTarget = Path.Combine(resourcesDir, "save_types.ini");
        File.AppendAllText(resTarget, "\n; tampered");
        bool caughtResourceTamper = false;
        try { MacBundleAdHocSigner.VerifyAppBundle(bundleRoot); }
        catch (InvalidDataException) { caughtResourceTamper = true; }
        check(caughtResourceTamper, "修改 Contents/Resources 内任意资源后 VerifyAppBundle 必须检出哈希失配");

        // 重新签名恢复通过
        MacBundleAdHocSigner.SignAppBundle(bundleRoot);
        MacBundleAdHocSigner.VerifyAppBundle(bundleRoot);

        // 往 Contents/MacOS 违规塞入非代码文件（违反 TN2206）必须被 VerifyAppBundle 拦截
        string strayInMacOs = Path.Combine(macOsDir, "stray.ini");
        File.WriteAllText(strayInMacOs, "bad");
        bool caughtTn2206Violation = false;
        try { MacBundleAdHocSigner.VerifyAppBundle(bundleRoot); }
        catch (InvalidDataException) { caughtTn2206Violation = true; }
        finally { File.Delete(strayInMacOs); }
        check(caughtTn2206Violation, "Contents/MacOS 内出现非代码数据文件时 VerifyAppBundle 必须按 TN2206 报错拦截");
    }

    private static string FindRepoInfoPlist([CallerFilePath] string callerPath = "")
    {
        string? callerDir = Path.GetDirectoryName(callerPath);
        if (!string.IsNullOrWhiteSpace(callerDir))
        {
            string sibling = Path.GetFullPath(Path.Combine(callerDir, "..", "Desktop", "Info.plist"));
            if (File.Exists(sibling)) return sibling;
        }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "ChisFlashWaterClient", "Portable", "Desktop", "Info.plist");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Could not locate Portable/Desktop/Info.plist from test directory.");
    }

    private static byte[] BuildSyntheticArm64MachOWithStandaloneAdHocSig(ulong execSegFlags)
    {
        // 构造带 LC_SEGMENT_64("__LINKEDIT") (72 B) + LC_CODE_SIGNATURE (16 B) 的最小合法 64-bit ARM64 Mach-O，
        // 模拟 Windows 上 dotnet publish 生成的仅含 2 个 SpecialSlot（无 CodeResources）的裸二进制。
        const int codeLimit = 0x8000; // 2 个 16 KiB 页
        const int pageShift = 14;
        const int pageSize = 1 << pageShift;
        const int nCodeSlots = codeLimit / pageSize;
        const int nSpecialSlots = 2;

        byte[] reqBlob = [0xFA, 0xDE, 0x0C, 0x01, 0x00, 0x00, 0x00, 0x0C, 0x00, 0x00, 0x00, 0x00];
        byte[] sigBlob = [0xFA, 0xDE, 0x0B, 0x01, 0x00, 0x00, 0x00, 0x08];
        byte[] ident = Encoding.UTF8.GetBytes("ChisFlash.Desktop\0");
        const int identOff = 88;
        int hashOff = ((identOff + ident.Length + 3) & ~3) + nSpecialSlots * 32;
        int cdLen = hashOff + nCodeSlots * 32;
        int superHeaderLen = 12 + 3 * 8;
        int superLen = superHeaderLen + cdLen + reqBlob.Length + sigBlob.Length;

        byte[] macho = new byte[codeLimit + superLen];
        for (int i = 256; i < codeLimit; i++) macho[i] = (byte)((i * 31 + 7) & 0xFF);

        // Mach-O 64 header (32 bytes)
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(0, 4), 0xFEEDFACFu);
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(4, 4), 0x0100000Cu); // CPU_TYPE_ARM64
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(12, 4), 0x2u);       // MH_EXECUTE
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(16, 4), 2u);         // ncmds = 2
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(20, 4), 72u + 16u);  // sizeofcmds

        // Cmd 0: LC_SEGMENT_64 "__LINKEDIT" at offset 32 (72 bytes)
        const ulong linkeditFileOff = 0x4000UL;
        ulong linkeditFileSize = ((ulong)codeLimit - linkeditFileOff) + (ulong)superLen;
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(32, 4), 0x19u);
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(36, 4), 72u);
        Encoding.ASCII.GetBytes("__LINKEDIT").CopyTo(macho.AsSpan(40, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(macho.AsSpan(56, 8), 0x100004000UL); // vmaddr
        BinaryPrimitives.WriteUInt64LittleEndian(macho.AsSpan(64, 8), 0x8000UL);      // vmsize
        BinaryPrimitives.WriteUInt64LittleEndian(macho.AsSpan(72, 8), linkeditFileOff);
        BinaryPrimitives.WriteUInt64LittleEndian(macho.AsSpan(80, 8), linkeditFileSize);

        // Cmd 1: LC_CODE_SIGNATURE at offset 104 (16 bytes)
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(104, 4), 0x1Du);
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(108, 4), 16u);
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(112, 4), (uint)codeLimit);
        BinaryPrimitives.WriteUInt32LittleEndian(macho.AsSpan(116, 4), (uint)superLen);

        byte[] cd = new byte[cdLen];
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(0, 4), 0xFADE0C02u);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(4, 4), (uint)cdLen);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(8, 4), 0x00020400u); // version 0x20400
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(12, 4), 0x00000002u); // CS_ADHOC
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(16, 4), (uint)hashOff);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(20, 4), identOff);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(24, 4), nSpecialSlots);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(28, 4), nCodeSlots);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(32, 4), codeLimit);
        cd[36] = 32; // SHA-256 size
        cd[37] = 2;  // SHA-256 type
        cd[39] = pageShift;
        BinaryPrimitives.WriteUInt64BigEndian(cd.AsSpan(80, 8), execSegFlags);
        ident.CopyTo(cd.AsSpan(identOff));
        SHA256.HashData(reqBlob).CopyTo(cd.AsSpan(hashOff - 64, 32));
        for (int s = 0; s < nCodeSlots; s++)
            SHA256.HashData(macho.AsSpan(s * pageSize, pageSize), cd.AsSpan(hashOff + s * 32, 32));

        Span<byte> super = macho.AsSpan(codeLimit, superLen);
        BinaryPrimitives.WriteUInt32BigEndian(super[..4], 0xFADE0CC0u);
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(4, 4), (uint)superLen);
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(8, 4), 3u);
        int c = superHeaderLen;
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(12, 4), 0u);
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(16, 4), (uint)c);
        cd.CopyTo(super.Slice(c, cd.Length));
        c += cd.Length;
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(20, 4), 2u);
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(24, 4), (uint)c);
        reqBlob.CopyTo(super.Slice(c, reqBlob.Length));
        c += reqBlob.Length;
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(28, 4), 0x10000u);
        BinaryPrimitives.WriteUInt32BigEndian(super.Slice(32, 4), (uint)c);
        sigBlob.CopyTo(super.Slice(c, sigBlob.Length));

        return macho;
    }
}
