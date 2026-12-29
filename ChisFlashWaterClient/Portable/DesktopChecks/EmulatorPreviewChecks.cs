using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ChisFlash.Preview;
using ChisFlash.Preview.Distribution;
using ChisFlash.Preview.Libretro;
using ChisFlash.Preview.Runtime;
using ChisFlashWaterClient;

static class EmulatorPreviewChecks
{
    public static void Run(Action<bool, string> check)
    {
        // 1. libretro 64 位 C ABI 结构大小与偏移断言（禁止 Pack=1）
        if (IntPtr.Size == 8)
        {
            check(Unsafe.SizeOf<LibretroAbi.RetroSystemInfo>() == 32, "retro_system_info 应为 32 字节");
            check((int)Marshal.OffsetOf<LibretroAbi.RetroSystemInfo>(nameof(LibretroAbi.RetroSystemInfo.NeedFullpath)) == 24, "NeedFullpath 偏移应为 24");
            check((int)Marshal.OffsetOf<LibretroAbi.RetroSystemInfo>(nameof(LibretroAbi.RetroSystemInfo.BlockExtract)) == 25, "BlockExtract 偏移应为 25");

            check(Unsafe.SizeOf<LibretroAbi.RetroGameInfo>() == 32, "retro_game_info 应为 32 字节");
            check((int)Marshal.OffsetOf<LibretroAbi.RetroGameInfo>(nameof(LibretroAbi.RetroGameInfo.Size)) == 16, "RetroGameInfo.Size 偏移应为 16");

            check(Unsafe.SizeOf<LibretroAbi.RetroGameGeometry>() == 20, "retro_game_geometry 应为 20 字节");
            check(Unsafe.SizeOf<LibretroAbi.RetroSystemTiming>() == 16, "retro_system_timing 应为 16 字节");
            check(Unsafe.SizeOf<LibretroAbi.RetroSystemAvInfo>() == 40, "retro_system_av_info 应为 40 字节");
            check((int)Marshal.OffsetOf<LibretroAbi.RetroSystemAvInfo>(nameof(LibretroAbi.RetroSystemAvInfo.Timing)) == 24, "Timing 偏移应为 24");
            check(Unsafe.SizeOf<LibretroAbi.RetroVariable>() == 16, "retro_variable 应为 16 字节");
        }
        check(LibretroAbi.RetroEnvironmentShutdown == 7, "RETRO_ENVIRONMENT_SHUTDOWN 常量应为 7");
        check((LibretroAbi.RetroEnvironmentGetInputBitmasks & LibretroAbi.RetroEnvironmentExperimental) != 0, "GET_INPUT_BITMASKS 须含实验标志");
        check((LibretroAbi.RetroEnvironmentGetAudioVideoEnable & LibretroAbi.RetroEnvironmentExperimental) != 0, "GET_AUDIO_VIDEO_ENABLE 须含实验标志");

        // 2. 像素格式转换（含自定义 pitch 与 XRGB8888 Alpha=0xFF）
        unsafe
        {
            uint[] xrgb = [0x00FF8040u, 0x00000000u, 0x00112233u, 0x00000000u]; // pitch = 8 字节，有效宽 1 像素 × 2 行
            byte[] dst = new byte[1 * 2 * 4];
            fixed (uint* ptr = xrgb)
            {
                PixelFormatConverter.ConvertToBgra8888((nint)ptr, 1, 2, 8, PreviewPixelFormat.Xrgb8888, dst);
            }
            check(dst[0] == 0x40 && dst[1] == 0x80 && dst[2] == 0xFF && dst[3] == 0xFF, "XRGB8888 第 1 行应转 BGRA 并强制 Alpha=0xFF");
            check(dst[4] == 0x33 && dst[5] == 0x22 && dst[6] == 0x11 && dst[7] == 0xFF, "XRGB8888 应严格按 pitch 跳到第 2 行");

            ushort[] rgb565 = [0xF800, 0x07E0, 0x001F]; // 纯红、纯绿、纯蓝
            byte[] dst565 = new byte[3 * 4];
            fixed (ushort* ptr = rgb565)
            {
                PixelFormatConverter.ConvertToBgra8888((nint)ptr, 3, 1, 6, PreviewPixelFormat.Rgb565, dst565);
            }
            check(dst565[2] == 0xFF && dst565[1] == 0 && dst565[0] == 0 && dst565[3] == 0xFF, "RGB565 纯红转换正确");
            check(dst565[5] == 0xFF && dst565[4] == 0 && dst565[6] == 0 && dst565[7] == 0xFF, "RGB565 纯绿转换正确");
            check(dst565[8] == 0xFF && dst565[9] == 0 && dst565[10] == 0 && dst565[11] == 0xFF, "RGB565 纯蓝转换正确");

            ushort[] xrgb1555 = [0x7C00]; // 15-bit 纯红
            byte[] dst1555 = new byte[4];
            fixed (ushort* ptr = xrgb1555)
            {
                PixelFormatConverter.ConvertToBgra8888((nint)ptr, 1, 1, 2, PreviewPixelFormat.Xrgb1555, dst1555);
            }
            check(dst1555[2] == 0xFF && dst1555[1] == 0 && dst1555[0] == 0 && dst1555[3] == 0xFF, "0RGB1555 纯红转换正确");
        }

        // 3. 音频环形缓冲无阻塞与溢出丢旧
        var ring = new AudioRingBuffer(8);
        check(ring.Write([1, 2, 3, 4]) == 4, "音频环形缓冲写入 4 样本");
        check(ring.Write([5, 6, 7, 8, 9, 10]) == 6, "音频环形缓冲满时应丢旧并无阻塞返回全部输入长度");
        short[] readBuf = new short[8];
        int got = ring.Read(readBuf);
        check(got == 8 && readBuf[0] == 3 && readBuf[7] == 10, $"音频环形缓冲丢旧后应读到 3..10，实际 {string.Join(',', readBuf)}");
        ring.Clear();
        check(ring.AvailableSamples == 0, "音频环形缓冲清空后可用样本为 0");

        // 4. NativeBinaryInspector 架构校验
        byte[] fakePeX64 = BuildFakePe(0x8664);
        byte[] fakePeArm64 = BuildFakePe(0xAA64);
        check(NativeBinaryInspector.ValidatePe(fakePeX64, Architecture.X64, out _), "PE x64 应通过 x64 校验");
        check(!NativeBinaryInspector.ValidatePe(fakePeArm64, Architecture.X64, out _), "PE arm64 应被 x64 拒绝");

        byte[] fakeElfArm64 = BuildFakeElf(0x00B7, elfClass: 2);
        byte[] fakeElfArm64BadClass = BuildFakeElf(0x00B7, elfClass: 1);
        byte[] fakeElfX64 = BuildFakeElf(0x003E, elfClass: 2);
        check(NativeBinaryInspector.ValidateElf(fakeElfArm64, Architecture.Arm64, out _), "ELF64 aarch64 应通过 arm64 校验");
        check(!NativeBinaryInspector.ValidateElf(fakeElfArm64BadClass, Architecture.Arm64, out _), "ELF32 aarch64 应被 arm64 拒绝");
        check(!NativeBinaryInspector.ValidateElf(fakeElfX64, Architecture.Arm64, out _), "ELF64 x86_64 应被 arm64 拒绝");

        byte[] fatArm64Only = BuildFakeMachOFat([0x0100000Cu]);
        check(NativeBinaryInspector.ValidateMachO(fatArm64Only, Architecture.Arm64, out _), "Mach-O Fat 含 arm64 应通过 arm64 校验");
        check(!NativeBinaryInspector.ValidateMachO(fatArm64Only, Architecture.X64, out _), "Mach-O Fat 不含 x64 应被 x64 拒绝");

        // 5. CoreCatalog URL 构造与 HTTPS 强制
        string? mgbaUrl = CoreCatalog.BuildDownloadUrl("mgba_libretro", "win-x64");
        check(mgbaUrl == "https://buildbot.libretro.com/nightly/windows/x86_64/latest/mgba_libretro.dll.zip", $"mGBA win-x64 URL 异常：{mgbaUrl}");
        string? sameBoyAndroidUrl = CoreCatalog.BuildDownloadUrl("sameboy_libretro", "android-arm64");
        check(sameBoyAndroidUrl == "https://buildbot.libretro.com/nightly/android/latest/arm64-v8a/sameboy_libretro_android.so.zip", $"SameBoy android URL 异常：{sameBoyAndroidUrl}");
        check(CoreCatalog.BuildDownloadUrl("mgba_libretro", "win-x64", "http://insecure.example.com") is null, "镜像 URL 必须拒绝非 HTTPS");

        // 6. CoreInstaller Zip Slip 与安全校验
        check(CoreInstaller.IsUnsafeZipEntryName("../evil.dll"), "Zip Slip ../ 必须被拒绝");
        check(CoreInstaller.IsUnsafeZipEntryName("/abs/evil.dll"), "绝对路径 Zip 条目必须被拒绝");
        check(CoreInstaller.IsUnsafeZipEntryName("C:\\evil.dll"), "盘符路径 Zip 条目必须被拒绝");
        check(!CoreInstaller.IsUnsafeZipEntryName("mgba_libretro.dll"), "正常文件名应通过检查");

        string tmpDir = Path.Combine(Path.GetTempPath(), "chis_preview_check_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            string badZip = Path.Combine(tmpDir, "bad_arch.zip");
            using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                var e = z.CreateEntry("fake_libretro.dll");
                using var s = e.Open();
                s.Write(BuildFakePe(0x014C)); // x86 错架构
            }
            bool badExtracted = CoreInstaller.TryExtractVerifiedLibraryFromZip(badZip, ".dll", Path.Combine(tmpDir, "out1.dll"), out _, out string? badErr);
            check(!badExtracted && !string.IsNullOrEmpty(badErr), "错误架构 DLL 压缩包应被拒绝");

            string symlinkZip = Path.Combine(tmpDir, "symlink.zip");
            using (var z = ZipFile.Open(symlinkZip, ZipArchiveMode.Create))
            {
                var e = z.CreateEntry("evil_libretro.dll");
                e.ExternalAttributes = unchecked((int)((0xA000u | 0x01FFu) << 16));
                using var s = e.Open();
                s.Write(fakePeX64);
            }
            bool symlinkExtracted = CoreInstaller.TryExtractVerifiedLibraryFromZip(symlinkZip, ".dll", Path.Combine(tmpDir, "out_sym.dll"), out _, out string? symErr);
            check(!symlinkExtracted && symErr is not null && symErr.Contains("symbolic link", StringComparison.OrdinalIgnoreCase), "ZIP 符号链接条目必须被拒绝");

            if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            {
                string goodZip = Path.Combine(tmpDir, "good_x64.zip");
                using (var z = ZipFile.Open(goodZip, ZipArchiveMode.Create))
                {
                    var e = z.CreateEntry("mgba_libretro.dll");
                    using var s = e.Open();
                    s.Write(fakePeX64);
                }
                bool okExtracted = CoreInstaller.TryExtractVerifiedLibraryFromZip(goodZip, ".dll", Path.Combine(tmpDir, "out2.dll"), out string? ver, out _);
                check(okExtracted && ver is not null && ver.StartsWith("sha256:"), "合法 PE x64 压缩包应成功解压并返回版本摘要");
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }

        // 7. 虚拟 PreviewSession 与换核生命周期（零联网、零硬件）
        var fakeCore = new FakePreviewCore();
        var fakeSink = new FakeAudioSink();
        var session = new PreviewSession(fakeCore, fakeSink);
        session.Start(new PreviewCartridgeImage(PreviewPlatform.Gba, "Test", [1, 2, 3, 4], "test.gba", true));
        Thread.Sleep(60);
        session.Muted = true;
        session.SetButtons(PreviewButtons.A | PreviewButtons.Start);
        session.RequestReset();
        Thread.Sleep(40);
        session.StopAsync().GetAwaiter().GetResult();
        check(fakeCore.Disposed && fakeSink.Disposed, "PreviewSession.StopAsync 必须按序释放核心与音频");
        check(fakeCore.RunCount > 0, "PreviewSession 应驱动模拟核心执行至少一帧");
        check(fakeCore.ResetCount >= 1, "PreviewSession.RequestReset 应触发核心 Reset");

        // 7b. PreviewSession.Start 初始化失败时必须回滚释放核心与音频
        var rollbackCore = new FakePreviewCore();
        var throwingSink = new ThrowingAudioSink();
        var failingSession = new PreviewSession(rollbackCore, throwingSink);
        bool startThrew = false;
        try { failingSession.Start(new PreviewCartridgeImage(PreviewPlatform.Gba, "Fail", [1, 2, 3, 4], "fail.gba", true)); }
        catch (InvalidOperationException) { startThrew = true; }
        check(startThrew && rollbackCore.Disposed && throwingSink.Disposed, "PreviewSession.Start 失败时应回滚释放核心与音频");

        // 8. Form1 离线虚拟预览镜像：GBA 空菜单 4 MiB 与 GBC 自由合卡 1 MiB
        var form = new Form1 { Confirm = _ => true };
        form.SetMode(false);
        form.SelectProfile(Form1.BurnProfileMode.WaterLinkMultiNor);
        form.ChooseMenu(0, null); // NS menu
        var gbaImg = form.BuildPreviewCartridgeImage(-1);
        check(gbaImg.Platform == PreviewPlatform.Gba, "GBA 预览镜像平台应为 Gba");
        check(gbaImg.RomBytes.Length == 0x400000, $"GBA 菜单预览镜像应为 4 MiB，实际 {gbaImg.RomBytes.Length}");
        check(gbaImg.RomBytes[0x3E0000] == (byte)'W' && gbaImg.RomBytes[0x3E0001] == (byte)'L', "WL 模式 4 MiB 头区应含 WLMI 映射");
        check(!(gbaImg.RomBytes[0x0B0000] == (byte)'U' && gbaImg.RomBytes[0x0B0001] == (byte)'M' &&
                gbaImg.RomBytes[0x0B0002] == (byte)'M' && gbaImg.RomBytes[0x0B0003] == (byte)'F'), "不得向普通 WL 预览头区混入 UMMF");
        check(VerifyGbaHeaderComplement(gbaImg.RomBytes), "GBA 空菜单预览镜像 0xBD 补码应有效");
        check(!Form1.TryPatchGbaMenuForEmulatorPreview((byte[])gbaImg.RomBytes.Clone()), "GBA 空菜单预览镜像应已完成 FlashDetectType 兼容补丁（不再含未知 #0 分支）");
        check(form.PreviewPng(-1) is { Length: > 100 }, "GBA NS 菜单应有静态降级 PNG");

        // 8a. 验证内置与本地主题菜单内存副本均命中兼容补丁（原文件保持只读不变）
        string assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
        foreach (string menuFile in new[] { "menu_NS.gba", "menu_NSLite.gba", "lk_multimenu.gba" })
        {
            string fullPath = Path.Combine(assetsDir, menuFile);
            if (!File.Exists(fullPath)) continue;
            byte[] rawCopy = File.ReadAllBytes(fullPath);
            byte[] originalCopy = (byte[])rawCopy.Clone();
            bool patched = Form1.TryPatchGbaMenuForEmulatorPreview(rawCopy);
            check(patched, $"内置菜单 {menuFile} 内存副本应命中模拟器兼容补丁");
            check(!rawCopy.AsSpan().SequenceEqual(originalCopy), $"内置菜单 {menuFile} 内存副本补丁应改写目标字节");
            check(!Form1.TryPatchGbaMenuForEmulatorPreview(rawCopy), $"内置菜单 {menuFile} 二次打补丁应幂等返回 false");
            check(CountBxLrNearNorPool(rawCopy) >= 1, $"内置菜单 {menuFile} 预览副本应将 FlashEraseSector 改写为 bx lr");
        }

        string themeRoot = @"F:\dev\ChisFlash-water\.build\github-menus-publish\repo\.build";
        foreach (string rel in new[] { @"nacOS\menu_nacOS.gba", @"Nindows-95\menu_Nindows95.gba", @"Nindows-XP\menu_NindowsXP.gba" })
        {
            string fullPath = Path.Combine(themeRoot, rel);
            if (!File.Exists(fullPath)) continue;
            byte[] rawCopy = File.ReadAllBytes(fullPath);
            check(Form1.TryPatchGbaMenuForEmulatorPreview(rawCopy), $"主题菜单 {Path.GetFileName(fullPath)} 内存副本应命中模拟器兼容补丁");
            check(CountBxLrNearNorPool(rawCopy) >= 2, $"主题菜单 {Path.GetFileName(fullPath)} 预览副本应将擦除与写入函数均改写为 bx lr");
        }

        // 8b. WL 模式导入 2 款 2 MiB 小 GBA ROM，验证按 4 MiB 物理桶对齐互不重叠
        string romTmpDir = Path.Combine(Path.GetTempPath(), "chis_preview_roms_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(romTmpDir);
        try
        {
            string r1 = Path.Combine(romTmpDir, "small1.gba");
            string r2 = Path.Combine(romTmpDir, "small2.gba");
            File.WriteAllBytes(r1, BuildSyntheticGbaRom(gbaImg.RomBytes, "SMALL ONE", "SM1E", 2 * 1024 * 1024));
            File.WriteAllBytes(r2, BuildSyntheticGbaRom(gbaImg.RomBytes, "SMALL TWO", "SM2E", 2 * 1024 * 1024));
            form.Import([r1, r2]);
            var twoGameImg = form.BuildPreviewCartridgeImage(-1);
            check(twoGameImg.RomBytes.Length == 0x400000, "含 2 款游戏的 WL 预览镜像应为 4 MiB");
            check(VerifyGbaHeaderComplement(twoGameImg.RomBytes), "含 2 款游戏的 WL 预览镜像 0xBD 补码应有效");
            check(!(twoGameImg.RomBytes[0x0B0000] == (byte)'U' && twoGameImg.RomBytes[0x0B0001] == (byte)'M' &&
                    twoGameImg.RomBytes[0x0B0002] == (byte)'M' && twoGameImg.RomBytes[0x0B0003] == (byte)'F'), "含 2 款游戏的 WL 预览镜像不得混入 UMMF");
            var scanned = WaterCartScanner.ScanOfflineRomImage(twoGameImg.RomBytes);
            check(scanned.MenuConfig.IsDetected && scanned.MenuConfig.Items.Count == 2,
                $"WL 预览镜像应包含 2 项菜单目录，实际 {scanned.MenuConfig.Items.Count}");
            check(scanned.WlMapping.IsDetected && scanned.WlMapping.Records.Count == 2,
                $"WL 预览镜像 WLMI 应包含 2 条映射记录，实际 {scanned.WlMapping.Records.Count}");
            var buckets = scanned.WlMapping.Records.SelectMany(r => r.PhysicalBuckets).ToList();
            check(buckets.Count == buckets.Distinct().Count(), "WL 预览镜像中 2 款小游戏的物理桶绝不能重叠");
            check(scanned.MenuConfig.Items[0].StartBucket != scanned.MenuConfig.Items[1].StartBucket,
                "WL 预览镜像中 2 款 2 MiB 游戏应各自占独立 4 MiB 桶");
            form.Clear();
        }
        finally
        {
            form.Dispose();
            try { Directory.Delete(romTmpDir, recursive: true); } catch { }
        }

        form.SetMode(true);
        form.SelectProfile(Form1.BurnProfileMode.BeggarMaxSram);
        form.ChooseMenu(0, null); // English Mori Menu EX
        var gbcImg = form.BuildPreviewCartridgeImage(-1);
        check(gbcImg.Platform == PreviewPlatform.Gbc, "GBC 预览镜像平台应为 Gbc");
        check(gbcImg.RomBytes.Length == 0x100000, $"GBC 菜单预览镜像应为 1 MiB，实际 {gbcImg.RomBytes.Length}");
        check(gbcImg.RomBytes[0x147] == 0x19 && gbcImg.RomBytes[0x148] == 0x05, $"GBC 预览头应声明 MBC5 (0x19) / 1 MiB (0x05)，实际 0x{gbcImg.RomBytes[0x147]:X2}/0x{gbcImg.RomBytes[0x148]:X2}");
        check(form.PreviewPng(-1) is { Length: > 100 }, "GBC 菜单应有静态降级 PNG");

        // 9. 烧录卡下拉列表分组分界线完整性
        var gbChoices = form.ProfileChoices(includeCameraTool: true);
        var gbExpected = form.Profiles(includeCameraTool: true).ToList();
        check(gbChoices.Any(c => c.IsHeader), "GB/GBC 卡型下拉列表应包含分组分界头");
        check(gbChoices[0].Mode == Form1.BurnProfileMode.GbcUnselected && !gbChoices[0].IsHeader, "GB/GBC 未选提示项应置顶且不是分组头");
        check(gbChoices.Where(c => !c.IsHeader).Select(c => c.Mode!.Value).OrderBy(m => m).SequenceEqual(gbExpected.OrderBy(m => m)),
            "GB/GBC 分组后的卡型集合应与 Profiles() 完全一致");

        form.SetMode(false);
        var gbaChoices = form.ProfileChoices(includeCameraTool: true);
        var gbaExpected = form.Profiles(includeCameraTool: true).ToList();
        check(gbaChoices.Count(c => c.IsHeader) >= 2, "GBA 卡型下拉列表应至少包含合卡与单卡两个分组分界头");
        check(gbaChoices.Where(c => !c.IsHeader).Select(c => c.Mode!.Value).OrderBy(m => m).SequenceEqual(gbaExpected.OrderBy(m => m)),
            "GBA 分组后的卡型集合应与 Profiles() 完全一致");
    }

    private static byte[] BuildSyntheticGbaRom(byte[] templateHeaderSource, string title, string code, int size)
    {
        byte[] rom = new byte[size];
        Array.Copy(templateHeaderSource, 0, rom, 0, 0xC0);
        Array.Clear(rom, 0xA0, 16);
        System.Text.Encoding.ASCII.GetBytes(title.PadRight(12, '\0')[..12]).CopyTo(rom, 0xA0);
        System.Text.Encoding.ASCII.GetBytes(code.PadRight(4, '0')[..4]).CopyTo(rom, 0xAC);
        int sum = 0;
        for (int i = 0xA0; i <= 0xBC; i++) sum += rom[i];
        rom[0xBD] = (byte)(-(sum + 0x19) & 0xFF);
        return rom;
    }

    private static int CountBxLrNearNorPool(byte[] rom)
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
        if (poolPos < 0) return 0;
        int count = 0;
        for (int off = poolPos + 12; off <= Math.Min(limit - 2, poolPos + 0x300); off += 2)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(off, 2)) == 0x4770)
                count++;
        }
        return count;
    }

    private static bool VerifyGbaHeaderComplement(byte[] rom)
    {
        if (rom.Length < 0xC0) return false;
        int sum = 0;
        for (int i = 0xA0; i <= 0xBC; i++) sum += rom[i];
        return rom[0xBD] == (byte)(-(sum + 0x19) & 0xFF);
    }

    private static byte[] BuildFakePe(ushort machine)
    {
        byte[] data = new byte[128];
        data[0] = (byte)'M';
        data[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0x3C, 4), 0x40);
        data[0x40] = (byte)'P';
        data[0x41] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x44, 2), machine);
        return data;
    }

    private static byte[] BuildFakeElf(ushort machine, byte elfClass)
    {
        byte[] data = new byte[64];
        data[0] = 0x7F;
        data[1] = (byte)'E';
        data[2] = (byte)'L';
        data[3] = (byte)'F';
        data[4] = elfClass; // 1 = ELF32, 2 = ELF64
        data[5] = 1; // LE
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18, 2), machine);
        return data;
    }

    private static byte[] BuildFakeMachOFat(uint[] cpuTypes)
    {
        byte[] data = new byte[8 + cpuTypes.Length * 20];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 0xBEBAFECA);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), (uint)cpuTypes.Length);
        for (int i = 0; i < cpuTypes.Length; i++)
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8 + i * 20, 4), cpuTypes[i]);
        return data;
    }

    private sealed class ThrowingAudioSink : IPreviewAudioSink
    {
        public bool IsAvailable => true;
        public bool Muted { get; set; }
        public int SampleRate => 48000;
        public string StatusNote => "throw";
        public bool Disposed;
        public void Configure(int sampleRate) => throw new InvalidOperationException("simulated audio failure");
        public void SubmitSamples(ReadOnlySpan<short> interleavedStereoPcm) { }
        public void Clear() { }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakePreviewCore : IPreviewEmulatorCore
    {
        public int RunCount;
        public int ResetCount;
        public bool Disposed;
        public PreviewCoreDescriptor Descriptor { get; } = new("fake", "Fake Core", "MIT", [PreviewPlatform.Gba], "fake_libretro", "test");
        public PreviewAvInfo AvInfo { get; } = new(240, 160, 240, 160, 1.5f, 60.0, 32768.0);
        public void Load(PreviewCartridgeImage image, IReadOnlyDictionary<string, string>? options = null) { }
        public void SetInputState(PreviewButtons buttons) { }
        public void RunFrame(IPreviewAudioSink? audioSink, out bool hasNewVideoFrame)
        {
            Interlocked.Increment(ref RunCount);
            audioSink?.SubmitSamples([100, -100, 200, -200]);
            hasNewVideoFrame = true;
        }
        public bool TryCopyLatestFrame(ref byte[] destination, out int width, out int height)
        {
            width = 240;
            height = 160;
            if (destination.Length < 240 * 160 * 4) destination = new byte[240 * 160 * 4];
            return true;
        }
        public void Reset() => Interlocked.Increment(ref ResetCount);
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeAudioSink : IPreviewAudioSink
    {
        public bool IsAvailable => true;
        public bool Muted { get; set; }
        public int SampleRate { get; private set; }
        public string StatusNote => "fake";
        public bool Disposed;
        public void Configure(int sampleRate) => SampleRate = sampleRate;
        public void SubmitSamples(ReadOnlySpan<short> interleavedStereoPcm) { }
        public void Clear() { }
        public void Dispose() => Disposed = true;
    }
}
