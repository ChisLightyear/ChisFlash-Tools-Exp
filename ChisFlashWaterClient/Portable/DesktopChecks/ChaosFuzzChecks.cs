using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Desktop;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Services;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class ChaosFuzzChecks
{
    private static readonly FieldInfo LastPortField =
        typeof(Form1).GetField("lastScannedPortName", BindingFlags.Instance | BindingFlags.NonPublic)!;
    public static void Run(Action<bool, string> check, MainWindow sharedWindow, string tempDir)
    {
        var findings = new List<string>();
        string root = Path.Combine(tempDir, "chaos_fuzz");
        Directory.CreateDirectory(root);

        RunComparerFuzz(findings);
        RunMutantImportTorture(findings, root);
        RunGbaCoverSaveSortChaos(findings, root);
        RunGbcMaxChaos(findings, root);
        RunMixChaos(findings, root);
        RunMonkeyStateMachineFuzz(findings, root);
        RunFragmentedReplaceDeleteSortChaos(findings, root);
        RunSaveAndFlashGbxChaos(findings, root);

        if (findings.Count > 0)
        {
            Console.WriteLine($"[CHAOS-FINDINGS] 共炸出 {findings.Count} 个异常/漏洞：");
            for (int i = 0; i < findings.Count; i++)
                Console.WriteLine($"  [{i + 1}] {findings[i]}");
        }

        check(findings.Count == 0, $"混沌压测发现 {findings.Count} 个问题: {string.Join(" || ", findings.Take(5))}");
    }

    private static void RunComparerFuzz(List<string> findings)
    {
        var rng = new Random(20261230);
        string[] atoms =
        [
            "", " ", "   ", "\t", "\u3000", "\uFEFF", "\u200B", "\0",
            "0", "00", "01", "1", "2", "10", "010", "99999999999999999999999999999",
            "０", "０１", "１", "２", "１０",
            "a", "A", "ａ", "Ａ", "z", "Z", "ss", "ß", "SS",
            "Poke\u0301mon", "Pok\u00e9mon", "POKÉMON",
            "恶魔城", "惡魔城", "黄金太阳", "火焰之纹章", "口袋妖怪", "塞尔达传说", "重庆", "重装机兵", "饕餮",
            "ポケットモンスター", "ゼルダの伝説",
            "🔥", "🎮", "𠀀",
            "-", "_", ".", "[", "]", "【", "】", "(", ")", "!",
        ];

        var corpus = new List<string>(1500);
        corpus.AddRange(atoms);
        while (corpus.Count < 1500)
        {
            int parts = rng.Next(1, 6);
            var sb = new StringBuilder();
            for (int p = 0; p < parts; p++)
                sb.Append(atoms[rng.Next(atoms.Length)]);
            corpus.Add(sb.ToString());
        }

        // 1. 自反性
        for (int i = 0; i < corpus.Count; i++)
        {
            int self = GameTitleNaturalComparer.Compare(corpus[i], new string(corpus[i].ToCharArray()));
            if (self != 0)
            {
                findings.Add($"Comparer 自反性失败: '{Escape(corpus[i])}' -> {self}");
                break;
            }
        }

        // 2. 反对称性与正倒序一致性 (100,000 对)
        for (int k = 0; k < 100_000; k++)
        {
            string a = corpus[rng.Next(corpus.Count)];
            string b = corpus[rng.Next(corpus.Count)];
            int ab = GameTitleNaturalComparer.Compare(a, b);
            int ba = GameTitleNaturalComparer.Compare(b, a);
            if (Math.Sign(ab) != -Math.Sign(ba))
            {
                findings.Add($"Comparer 反对称性违规: a='{Escape(a)}', b='{Escape(b)}', ab={ab}, ba={ba}");
                break;
            }
            int descAb = GameTitleNaturalComparer.Compare(a, b, descending: true);
            if (Math.Sign(descAb) != -Math.Sign(ab))
            {
                findings.Add($"Comparer 正倒序不一致: a='{Escape(a)}', b='{Escape(b)}', asc={ab}, desc={descAb}");
                break;
            }
        }

        // 3. 严格弱序传递性 (300,000 三元组)
        for (int k = 0; k < 300_000; k++)
        {
            string a = corpus[rng.Next(corpus.Count)];
            string b = corpus[rng.Next(corpus.Count)];
            string c = corpus[rng.Next(corpus.Count)];
            int ab = Math.Sign(GameTitleNaturalComparer.Compare(a, b));
            int bc = Math.Sign(GameTitleNaturalComparer.Compare(b, c));
            int ac = Math.Sign(GameTitleNaturalComparer.Compare(a, c));
            if (ab <= 0 && bc <= 0)
            {
                if (ac > 0)
                {
                    findings.Add($"Comparer 传递性违规 (<=): a='{Escape(a)}', b='{Escape(b)}', c='{Escape(c)}' (ab={ab}, bc={bc}, ac={ac})");
                    break;
                }
                if ((ab < 0 || bc < 0) && ac >= 0)
                {
                    findings.Add($"Comparer 严格传递性违规 (<): a='{Escape(a)}', b='{Escape(b)}', c='{Escape(c)}' (ab={ab}, bc={bc}, ac={ac})");
                    break;
                }
            }
        }

        // 4. IntroSort 实战轰炸 (200 轮随机洗牌排序)
        for (int r = 0; r < 200; r++)
        {
            var slice = new List<string>(200);
            for (int i = 0; i < 200; i++) slice.Add(corpus[rng.Next(corpus.Count)]);
            try
            {
                slice.Sort(GameTitleNaturalComparer.Ascending);
                slice.Sort(GameTitleNaturalComparer.Descending);
                _ = RomArchiveImportService.SortPathsNaturally(slice.Select((s, idx) => $"F:/ROM/{idx}_{SanitizeFileName(s)}.gba"));
            }
            catch (Exception ex)
            {
                findings.Add($"Comparer IntroSort 崩溃: {ex.GetType().Name}: {ex.Message}");
                break;
            }
        }
    }

    private static void RunMutantImportTorture(List<string> findings, string root)
    {
        string dir = Path.Combine(root, "mutants");
        Directory.CreateDirectory(dir);

        // 1.25 MiB 未补齐双扩容汉化 GBC ROM 批量导入 + 修复后二次导入去重 + 排序导出镜像测试
        {
            string simZelda1 = CreateFile(Path.Combine(dir, "塞尔达传说-大地之章 (v1.0) (简).gbc"), MakeUnpaddedGbRom("ZELDA DIN", 0x140000, 0x06));
            string simZelda2 = CreateFile(Path.Combine(dir, "塞尔达传说-时空之章 (简).gbc"), MakeUnpaddedGbRom("ZELDA NAYRU", 0x140000, 0x06));
            try
            {
                foreach (var choice in new[] { RomHeaderRepairChoice.RepairAllInBatch, RomHeaderRepairChoice.KeepAllInBatch })
                {
                    int prompts = 0;
                    using var s = new Form1
                    {
                        Confirm = _ => true,
                        ConfirmRomHeaderRepairBatch = (_, _) => { prompts++; return choice; },
                    };
                    s.SetMode(true);
                    s.SelectProfile(Mode.BeggarMaxSram);
                    s.ChooseMenu(0, null);
                    var rep = s.ImportWithReport([simZelda1, simZelda2]);
                    if (rep.AddedCount != 2 || prompts != 1)
                        findings.Add($"1.25M 扩容双 ROM 导入异常 ({choice}): added={rep.AddedCount}, prompts={prompts}");
                    // 重复导入同一路径（即使上次选了 RepairAllInBatch 生成了临时副本），第二次也必须作为重复项跳过！
                    var dupRep = s.ImportWithReport([simZelda1, simZelda2]);
                    if (dupRep.AddedCount != 0 || dupRep.SkippedDuplicates.Count != 2)
                        findings.Add($"修复后再次拖入相同文件去重失效 ({choice}): added={dupRep.AddedCount}, skipped={dupRep.SkippedDuplicates.Count}");
                    s.SortGamesByTitle();
                    string outImg = Path.Combine(dir, $"sim_zelda_{choice}.gbc");
                    s.ExportImage(outImg, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                findings.Add($"1.25M 扩容双 ROM 压测崩溃: {ex}");
            }
        }

        // 边界尺寸轰炸：0B, 1B, 191B, 192B, 335B, 336B, 337B, 16KB, 32767B, 32768B, 9MiB 超大伪 GBC
        int[] gbSizes = [0, 1, 191, 192, 335, 336, 337, 16384, 32767, 32768];
        foreach (int sz in gbSizes)
        {
            string pZero = Path.Combine(dir, $"zero_{sz}.gbc");
            string pFf = Path.Combine(dir, $"ff_{sz}.gbc");
            File.WriteAllBytes(pZero, new byte[sz]);
            byte[] ff = new byte[sz];
            Array.Fill(ff, (byte)0xFF);
            File.WriteAllBytes(pFf, ff);

            foreach (string fp in new[] { pZero, pFf })
            {
                foreach (var choice in new[] { RomHeaderRepairChoice.RepairOnce, RomHeaderRepairChoice.KeepOnce, RomHeaderRepairChoice.SkipOnce })
                {
                    using var s = new Form1
                    {
                        Confirm = _ => true,
                        ConfirmRomHeaderRepairBatch = (_, _) => choice,
                    };
                    s.SetMode(true);
                    s.SelectProfile(Mode.BeggarMaxSram);
                    s.ChooseMenu(0, null);
                    try
                    {
                        s.ImportWithReport([fp]);
                        if (sz < 0x150)
                            findings.Add($"GB <336B 文件 ({sz}B, {choice}) 居然未被拦截!");
                        else if (s.GameCount == 1)
                        {
                            // 导入成功后继续轰炸预览、容量统计、导出镜像！
                            _ = s.Rows().ToList();
                            _ = s.GetCapacitySummary();
                            string img = Path.Combine(dir, $"exp_{Path.GetFileName(fp)}_{choice}.gbc");
                            s.ExportImage(img, CancellationToken.None);
                        }
                    }
                    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OperationCanceledException)
                    {
                        // 预期内的业务拒绝或取消
                        if (sz >= 0x150 && choice != RomHeaderRepairChoice.SkipOnce)
                            findings.Add($"GB >=336B 畸形文件 ({Path.GetFileName(fp)}, {choice}) 在导入或导出时抛异常: {ex.GetType().Name}: {ex.Message}");
                    }
                    catch (Exception ex)
                    {
                        findings.Add($"GB 畸形文件 ({Path.GetFileName(fp)}, {choice}) 触发非预期崩溃: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
        }

        // 超大 9 MiB (> 8 MiB MBC5/MAX 单游戏上限?) 伪 GBC 文件轰炸！
        {
            string hugeGbc = Path.Combine(dir, "huge_9m.gbc");
            byte[] huge = MakeValidGbRom("HUGE9M", 9 * 1024 * 1024);
            File.WriteAllBytes(hugeGbc, huge);
            foreach (var choice in new[] { RomHeaderRepairChoice.RepairOnce, RomHeaderRepairChoice.KeepOnce })
            {
                using var s = new Form1
                {
                    Confirm = _ => true,
                    ConfirmRomHeaderRepairBatch = (_, _) => choice,
                };
                s.SetMode(true);
                s.SelectProfile(Mode.BeggarMaxSram);
                s.ChooseMenu(0, null);
                try
                {
                    s.ImportWithReport([hugeGbc]);
                    if (s.GameCount > 0)
                    {
                        _ = s.Rows().ToList();
                        _ = s.GetCapacitySummary();
                        string img = Path.Combine(dir, $"huge9m_out_{choice}.gbc");
                        s.ExportImage(img, CancellationToken.None);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
                {
                    // 若业务明确拦截 >8MiB 单游戏是可以的，但绝不能抛 OverflowException / ArgumentOutOfRangeException / IndexOutOfRangeException!
                }
                catch (Exception ex)
                {
                    findings.Add($"9 MiB 超大 GBC 文件 ({choice}) 触发底层崩溃: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        // MBC5 固定槽批量导入中：第 1 个坏头点「跳过此文件 (SkipOnce)」，第 2、3 个好文件必须继续导入！
        {
            string badHdr1 = Path.Combine(dir, "mbc5_bad1.gbc");
            string good2 = Path.Combine(dir, "mbc5_good2.gbc");
            string good3 = Path.Combine(dir, "mbc5_good3.gbc");
            byte[] badBytes = MakeValidGbRom("BAD1", 0x8000);
            badBytes[0x104] ^= 0xFF;
            File.WriteAllBytes(badHdr1, badBytes);
            File.WriteAllBytes(good2, MakeValidGbRom("GOOD2", 0x8000));
            File.WriteAllBytes(good3, MakeValidGbRom("GOOD3", 0x8000));

            using var s = new Form1
            {
                Confirm = _ => true,
                ConfirmRomHeaderRepairBatch = (_, _) => RomHeaderRepairChoice.SkipOnce,
            };
            s.SetMode(true);
            s.SelectProfile(Mode.Mbc5EightMiB);
            s.ChooseMenu(0, good2);
            try
            {
                var rep = s.ImportWithReport([badHdr1, good2, good3]);
                if (rep.AddedCount != 2)
                    findings.Add($"MBC5 固定槽 ImportWithReport 批量跳过第 1 个异常文件后未能继续导入后 2 个好文件! added={rep.AddedCount}");
            }
            catch (Exception ex)
            {
                findings.Add($"MBC5 固定槽 ImportWithReport 批量跳过第 1 个文件直接中断抛异常: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // MBC5 固定槽 ImportToFixedSlot：16 KiB 未修复原样导入 (KeepOnce) / 全部跳过 (SkipOnce) 测试
        {
            string tiny16k = Path.Combine(dir, "mbc5_tiny16k.gbc");
            byte[] tiny = MakeValidGbRom("TINY16", 0x8000)[..0x4000];
            File.WriteAllBytes(tiny16k, tiny);
            using var s = new Form1
            {
                Confirm = _ => true,
                ConfirmRomHeaderRepairBatch = (_, _) => RomHeaderRepairChoice.KeepOnce,
            };
            s.SetMode(true);
            s.SelectProfile(Mode.Mbc5EightMiB);
            try
            {
                var rep = s.ImportToFixedSlot([tiny16k], targetSlot: 1);
                if (rep.AddedCount != 1)
                    findings.Add($"MBC5 ImportToFixedSlot 16KiB KeepOnce 导入失败: added={rep.AddedCount}, failed={string.Join(",", rep.FailedFiles)}");
                else
                {
                    string img = Path.Combine(dir, "mbc5_tiny16k_out.gb");
                    s.ExportImage(img, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                findings.Add($"MBC5 ImportToFixedSlot 16KiB KeepOnce 崩溃: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 畸形混合 ZIP 轰炸（含空文件、跨目录同名坏头 ROM、文本干扰项）
        {
            string chaosZip = Path.Combine(dir, "chaos_mixed.zip");
            using (var z = ZipFile.Open(chaosZip, ZipArchiveMode.Create))
            {
                using (var e0 = z.CreateEntry("empty.gbc").Open()) { }
                using (var e1 = z.CreateEntry("readme.txt").Open()) e1.Write("hello"u8);
                byte[] b1 = MakeValidGbRom("ZIPA", 0x8000); b1[0x14D] ^= 0x11;
                byte[] b2 = MakeValidGbRom("ZIPB", 0x8000); b2[0x104] ^= 0x22;
                using (var s1 = z.CreateEntry("sub1/same.gbc").Open()) s1.Write(b1);
                using (var s2 = z.CreateEntry("sub2/same.gbc").Open()) s2.Write(b2);
            }
            using var s = new Form1
            {
                Confirm = _ => true,
                ConfirmRomHeaderRepairBatch = (_, _) => RomHeaderRepairChoice.RepairAllInBatch,
            };
            s.SetMode(true);
            s.SelectProfile(Mode.BeggarMaxSram);
            s.ChooseMenu(0, null);
            try
            {
                var rep = s.ImportWithReport([chaosZip]);
                if (rep.AddedCount != 2)
                    findings.Add($"混合畸形 ZIP 批量修复导入数量异常: added={rep.AddedCount}, failed={string.Join(";", rep.FailedFiles)}");
            }
            catch (Exception ex)
            {
                findings.Add($"混合畸形 ZIP 导入崩溃: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private static void RunGbaCoverSaveSortChaos(List<string> findings, string root)
    {
        string dir = Path.Combine(root, "gba_cover_sort");
        Directory.CreateDirectory(dir);
        try
        {
            // 生成两张不同像素的合法 120x80 PNG 封面
            string coverRed = Path.Combine(dir, "cover_red.png");
            string coverBlue = Path.Combine(dir, "cover_blue.png");
            string coverGreen = Path.Combine(dir, "cover_green.png");
            WriteSolidPng(coverRed, 220, 40, 40);
            WriteSolidPng(coverBlue, 40, 80, 220);
            WriteSolidPng(coverGreen, 40, 180, 80);

            string rZelda = Path.Combine(dir, "塞尔达传说.gba");
            string rCastle = Path.Combine(dir, "恶魔城.gba");
            string rPoke = Path.Combine(dir, "口袋妖怪.gba");
            File.WriteAllBytes(rZelda, MakeValidGbaRomWithSave("ZELDA", "BZLE", "SRAM_V113", 0x100000));
            File.WriteAllBytes(rCastle, MakeValidGbaRomWithSave("CASTLE", "A2CE", "SRAM_V113", 0x100000));
            File.WriteAllBytes(rPoke, MakeValidGbaRomWithSave("POKEMON", "BPEE", "FLASH1M_V103", 0x100000));

            string baseImgPath = Path.Combine(dir, "base_cart.gba");
            using (var builderSession = new Form1 { Confirm = _ => true })
            {
                builderSession.SetMode(false);
                builderSession.SelectProfile(Mode.BeggarFram);
                builderSession.ChooseMenu(0, null); // NS Universal (支持封面)
                builderSession.Import([rZelda, rPoke, rCastle]);
                // 当前顺序: 恶魔城(0), 口袋妖怪(1), 塞尔达传说(2)（SortPathsNaturally 已按拼音排好）
                // 先故意打乱成: 塞尔达传说(0, Red封面), 口袋妖怪(1, 无封面), 恶魔城(2, Blue封面)
                builderSession.SortGamesByTitle(ascending: false);
                builderSession.SetCover(0, coverRed);
                builderSession.SetCover(2, coverBlue);
                builderSession.ExportImage(baseImgPath, CancellationToken.None);
            }

            // 把刚生成的离线镜像扫描成“已安装实卡”状态！
            byte[] cartBytes = File.ReadAllBytes(baseImgPath);
            var scanned = WaterCartScanner.ScanOfflineRomImage(cartBytes);
            if (scanned.Entries.Count != 3)
            {
                findings.Add($"GBA 基准镜像回扫条目数异常: {scanned.Entries.Count}");
                return;
            }

            // 现在在已安装卡上瞎搞：加新游戏（黄金太阳 2 + 黄金太阳 10，给黄金太阳 2 加绿封面）-> 正序排序 -> 改名 -> 倒序排序 -> 删中间项 -> 再正序 -> 预览 & 导出镜像！
            string rGold10 = Path.Combine(dir, "黄金太阳 10.gba");
            string rGold2 = Path.Combine(dir, "黄金太阳 2.gba");
            File.WriteAllBytes(rGold10, MakeValidGbaRomWithSave("GOLDEN10", "AG10", "SRAM_V113", 0x100000));
            File.WriteAllBytes(rGold2, MakeValidGbaRomWithSave("GOLDEN2", "AG02", "SRAM_V113", 0x100000));

            using (var chaos = new Form1 { Confirm = _ => true })
            {
                chaos.SetMode(false);
                chaos.SelectProfile(Mode.BeggarFram);
                chaos.ApplyScanForPreview(scanned);
                chaos.SelectProfile(Mode.BeggarFram);

                chaos.Import([rGold10, rGold2]);
                int gold2Idx = chaos.Rows().First(r => r.Index >= 0 && r.Title.Contains("黄金太阳 2")).Index;
                chaos.SetCover(gold2Idx, coverGreen);

                chaos.SortGamesByTitle(true);
                // 改名测试：把 "恶魔城" 改成 "最终幻想"（拼音从 E 变成 Z！）然后再按首字母正序！
                int castleIdx = chaos.Rows().First(r => r.Index >= 0 && r.Title.Contains("恶魔城")).Index;
                chaos.Edit(castleIdx, "最终幻想", chaos.Options(castleIdx));
                chaos.SortGamesByTitle(true);
                var afterRenameSort = chaos.Rows().Where(r => r.Index >= 0).Select(r => r.Title).ToArray();
                if (afterRenameSort[^1] != "最终幻想")
                    findings.Add($"改名后重新按首字母排序未把 '最终幻想'(Z) 排到末尾: {string.Join("|", afterRenameSort)}");

                // 删掉 "口袋妖怪"
                int pokeIdx = chaos.Rows().First(r => r.Index >= 0 && r.Title.Contains("口袋妖怪")).Index;
                chaos.Remove(pokeIdx);
                chaos.SortGamesByTitle(false);
                chaos.SortGamesByTitle(true);

                // 构建模拟器预览与预览 PNG
                for (int i = -1; i < chaos.GameCount; i++)
                    _ = chaos.PreviewPng(i);
                _ = chaos.BuildPreviewCartridgeImage(0, false, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            findings.Add($"GBA 封面+存档槽+改名+反复排序混沌测试崩溃: {ex}");
        }
    }

    private static void RunGbcMaxChaos(List<string> findings, string root)
    {
        string dir = Path.Combine(root, "gbc_max_chaos");
        Directory.CreateDirectory(dir);
        try
        {
            string g1 = Path.Combine(dir, "塞尔达-125M未补齐.gbc");
            string g2 = Path.Combine(dir, "恶魔城-16K残头.gbc");
            string g3 = Path.Combine(dir, "口袋妖怪-扩容忘改0x148.gbc");
            string g4 = Path.Combine(dir, "02-马力欧.gbc");

            byte[] b1 = MakeValidGbRom("ZELDADIN", 0x140000);
            b1[0x148] = 0x06; // 声明 2 MiB，实际 1.25 MiB
            b1[0x14D] = GameBoyRomHeaderService.ComputeHeaderChecksum(b1);
            File.WriteAllBytes(g1, b1);

            byte[] b2 = MakeValidGbRom("TINY16", 0x8000)[..0x4000];
            b2[0x104] ^= 0xFF;
            File.WriteAllBytes(g2, b2);

            byte[] b3 = MakeValidGbRom("POKEEXP", 0x140000);
            b3[0x148] = 0x05; // 错写成 1 MiB，实际 1.25 MiB！
            File.WriteAllBytes(g3, b3);

            File.WriteAllBytes(g4, MakeValidGbRom("MARIO2", 0x80000));

            // 故意全部选 KeepAllInBatch（不修复直接硬刚 MAX 合卡镜像构建与模拟器预览！）
            using var s = new Form1
            {
                Confirm = _ => true,
                ConfirmRomHeaderRepairBatch = (_, _) => RomHeaderRepairChoice.KeepAllInBatch,
            };
            s.SetMode(true);
            s.SelectProfile(Mode.BeggarMaxSram);
            s.ChooseMenu(0, null);
            s.ImportWithReport([g1, g2, g3, g4]);

            // 乱切独占/共享存档 + 乱排 + 改名
            for (int i = 0; i < s.GameCount; i++)
            {
                var opt = s.Options(i);
                if (opt.CanEditSave && i % 2 == 0)
                    s.Edit(i, s.GetGameSortTitle(i), opt with { Dedicated = false });
            }
            s.SortGamesByTitle(true);
            s.SortGamesByTitle(false);
            s.SortGamesByTitle(true);

            _ = s.PreviewPng(0);
            _ = s.BuildPreviewCartridgeImage(0, false, CancellationToken.None);
            string maxImg = Path.Combine(dir, "chaos_max_unrepaired.gbc");
            s.ExportImage(maxImg, CancellationToken.None);
        }
        catch (Exception ex)
        {
            findings.Add($"GBC MAX 未修复畸形 ROM 混排+预览+导出崩溃: {ex}");
        }
    }

    private static void RunMixChaos(List<string> findings, string root)
    {
        string dir = Path.Combine(root, "mix_chaos");
        Directory.CreateDirectory(dir);
        string? stagedTestFont = null;
        try
        {
            string fontsDir = GbcFontService.GetBuiltInFontsDirectory();
            Directory.CreateDirectory(fontsDir);
            if (!Directory.EnumerateFiles(fontsDir, "*.ttf").Any() && !Directory.EnumerateFiles(fontsDir, "*.ttc").Any())
            {
                string? sysFont = new[]
                {
                    @"C:\Windows\Fonts\simhei.ttf",
                    @"C:\Windows\Fonts\msyh.ttc",
                    @"C:\Windows\Fonts\arial.ttf",
                }.FirstOrDefault(File.Exists);
                if (sysFont is not null)
                {
                    stagedTestFont = Path.Combine(fontsDir, "chaos_temp_font" + Path.GetExtension(sysFont));
                    File.Copy(sysFont, stagedTestFont, overwrite: true);
                }
            }

            string n1 = Path.Combine(dir, "塞尔达传说.nes");
            string n2 = Path.Combine(dir, "恶魔城 10.nes");
            string n3 = Path.Combine(dir, "恶魔城 2.nes");
            string n4 = Path.Combine(dir, "Contra.nes");
            File.WriteAllBytes(n1, MakeValidNesRom(prgBanks16k: 8, chrBanks8k: 0, mapper: 1, battery: true));
            File.WriteAllBytes(n2, MakeValidNesRom(prgBanks16k: 4, chrBanks8k: 4, mapper: 4, battery: false));
            File.WriteAllBytes(n3, MakeValidNesRom(prgBanks16k: 2, chrBanks8k: 2, mapper: 0, battery: false));
            File.WriteAllBytes(n4, MakeValidNesRom(prgBanks16k: 8, chrBanks8k: 0, mapper: 2, battery: false));

            using var s = new Form1 { Confirm = _ => true };
            if (stagedTestFont is not null)
                s.FontPath = Path.GetFileName(stagedTestFont);
            s.SetMode(true);
            s.SelectProfile(Mode.FcMbcx);
            s.ImportWithReport([n1, n2, n3, n4]);
            s.SetMixGameEnabled(1, false);
            s.SortGamesByTitle(true);
            var titlesAsc = s.Rows().Where(r => r.Index >= 0).Select(r => r.Title).ToArray();
            if (!titlesAsc.SequenceEqual(["Contra", "恶魔城 2", "恶魔城 10", "塞尔达传说"]))
                findings.Add($"MIX 模式排序顺序异常: {string.Join("|", titlesAsc)}");

            // 确认停用标记跟着 "恶魔城 10" 走而不是留在索引 1！
            int c10Idx = Array.IndexOf(titlesAsc, "恶魔城 10");
            if (s.IsMixGameEnabled(c10Idx))
                findings.Add("MIX 模式排序后游戏的启用/停用状态未能随游戏移动！");

            s.SetMixGameEnabled(c10Idx, true);
            string mixBin = Path.Combine(dir, "mix_sorted.bin");
            s.ExportImage(mixBin, CancellationToken.None);

            // 把导出的 MIX .bin 重新导回空工作区校验顺序保持一致！
            s.Clear();
            s.ImportWithReport([mixBin]);
            var reloaded = s.Rows().Where(r => r.Index >= 0).Select(r => r.Title).ToArray();
            if (!reloaded.SequenceEqual(["Contra", "恶魔城 2", "恶魔城 10", "塞尔达传说"]))
                findings.Add($"MIX 镜像导出再导回后游戏排序丢失: {string.Join("|", reloaded)}");
        }
        catch (Exception ex)
        {
            findings.Add($"MIX 模式混沌测试崩溃: {ex}");
        }
        finally
        {
            if (stagedTestFont is not null)
            {
                try { File.Delete(stagedTestFont); } catch { }
            }
        }
    }

    private static void RunMonkeyStateMachineFuzz(List<string> findings, string root)
    {
        string dir = Path.Combine(root, "monkey");
        Directory.CreateDirectory(dir);

        string[] gbaPool =
        [
            CreateFile(Path.Combine(dir, "口袋妖怪 绿宝石.gba"), MakeValidGbaRomWithSave("POKE", "BPEE", "FLASH1M_V103", 0x80000)),
            CreateFile(Path.Combine(dir, "恶魔城 2.gba"), MakeValidGbaRomWithSave("CASTLE2", "A2CE", "SRAM_V113", 0x40000)),
            CreateFile(Path.Combine(dir, "恶魔城 10.gba"), MakeValidGbaRom("CASTLE10", "A10E", 0x40000)),
            CreateFile(Path.Combine(dir, "Advance Wars.gba"), MakeValidGbaRomWithSave("AWARS", "AWRE", "FLASH_V126", 0x40000)),
            CreateFile(Path.Combine(dir, "bad_hdr.gba"), CorruptByte(MakeValidGbaRom("BADGBA", "ABDE", 0x20000), 0xB2, 0x12)),
        ];
        string[] gbPool =
        [
            CreateFile(Path.Combine(dir, "塞尔达-大地之章.gbc"), MakeUnpaddedGbRom("ZELDADIN", 0x140000, 0x06)),
            CreateFile(Path.Combine(dir, "口袋妖怪 水晶.gbc"), MakeValidGbRom("CRYSTAL", 0x80000)),
            CreateFile(Path.Combine(dir, "黄金太阳 GB 10.gbc"), MakeValidGbRom("GOLD10", 0x40000)),
            CreateFile(Path.Combine(dir, "黄金太阳 GB 2.gbc"), MakeValidGbRom("GOLD2", 0x40000)),
            CreateFile(Path.Combine(dir, "bad_logo_16k.gb"), CorruptByte(MakeValidGbRom("TINY", 0x8000)[..0x4000], 0x104, 0x00)),
        ];
        string[] nesPool =
        [
            CreateFile(Path.Combine(dir, "魂斗罗 2.nes"), MakeValidNesRom(4, 0, 2, false)),
            CreateFile(Path.Combine(dir, "魂斗罗 10.nes"), MakeValidNesRom(4, 0, 2, false)),
            CreateFile(Path.Combine(dir, "重装机兵.nes"), MakeValidNesRom(8, 0, 4, true)),
        ];

        string uiCfg = Path.Combine(dir, "monkey_theme.ini");
        var rng = new Random(998244353);
        RomHeaderRepairChoice nextRepairChoice = RomHeaderRepairChoice.RepairOnce;
        var win = new MainWindow(discover: false, themeConfigPath: uiCfg);
        var s = win.Session;

        Mode[] allModes =
        [
            Mode.WaterLinkSram, Mode.WaterLinkMultiNor, Mode.WaterLinkChdr,
            Mode.Chm1, Mode.Chm1NoBattery, Mode.BeggarFram, Mode.BeggarNoBattery,
            Mode.GbaSingle, Mode.ChisFlash10, Mode.ChisFlash12V, Mode.SuperChis,
            Mode.BeggarMaxSram, Mode.BeggarMaxLegacyFree,
            Mode.Mbc5EightMiB, Mode.GbcSixteenInOne,
            Mode.MbcxRtcEightMiB, Mode.MbcxRtcThirtyTwoMiB,
            Mode.FcMbcx, Mode.Vfhram,
        ];

        try
        {
            for (int step = 0; step < 3000; step++)
            {
                int op = rng.Next(16);
                nextRepairChoice = (RomHeaderRepairChoice)rng.Next(5);
                try
                {
                    switch (op)
                    {
                        case 0: // 切 GBA / GB 模式
                            s.SetMode(rng.Next(2) == 1);
                            break;
                        case 1: // 随机切卡型
                            {
                                var target = allModes[rng.Next(allModes.Length)];
                                bool isGbMode = target is Mode.BeggarMaxSram or Mode.BeggarMaxLegacyFree or
                                    Mode.Mbc5EightMiB or Mode.GbcSixteenInOne or Mode.MbcxRtcEightMiB or
                                    Mode.MbcxRtcThirtyTwoMiB or Mode.FcMbcx or Mode.Vfhram;
                                if (s.IsGb != isGbMode) s.SetMode(isGbMode);
                                s.SelectProfile(target);
                                break;
                            }
                        case 2: // 随机加菜单
                            if (s.CanHaveMenu)
                            {
                                if (s.IsFixed) s.ChooseMenu(0, gbPool[1]);
                                else if (s.IsGb) s.ChooseMenu(0, null);
                                else s.ChooseMenu(rng.Next(3), null);
                            }
                            break;
                        case 3: // 随机批量或单文件导入
                        case 4:
                            {
                                string[] pool = s.IsMix ? nesPool : s.IsGb ? gbPool : gbaPool;
                                int cnt = rng.Next(1, 4);
                                var pick = new string[cnt];
                                for (int i = 0; i < cnt; i++) pick[i] = pool[rng.Next(pool.Length)];
                                s.ImportWithReport(pick);
                                break;
                            }
                        case 5: // 排序正/倒/切换
                            {
                                bool? dirFlag = rng.Next(3) switch { 0 => null, 1 => true, _ => false };
                                int sel = rng.Next(-1, Math.Max(1, s.GameCount + 1));
                                var res = s.SortGamesByTitle(dirFlag, sel);
                                if (res.NewSelectedIndex >= s.GameCount && s.GameCount > 0)
                                    findings.Add($"Step {step}: SortGamesByTitle 返回越界选中索引 {res.NewSelectedIndex} / count={s.GameCount}");
                                break;
                            }
                        case 6: // 随机拖拽移动行
                            if (s.GameCount > 0)
                                s.MoveTo(rng.Next(-1, s.GameCount + 1), rng.Next(-1, s.GameCount + 1));
                            break;
                        case 7: // 随机编辑标题与选项
                            if (s.GameCount > 0 && !s.IsRtc && s.Profile != Mode.Vfhram)
                            {
                                int idx = rng.Next(s.GameCount);
                                if (!s.IsFixed || s.Rows().FirstOrDefault(r => r.Index == idx) is { Empty: false })
                                {
                                    string[] titles = ["ZELDA", "口袋妖怪 2", "恶魔城 10", "   Advance   ", "A"];
                                    string t = (s.IsFixed || (!s.HasMenu && !s.IsMix && !s.IsSuperChisSession))
                                        ? "TEST" + rng.Next(100)
                                        : titles[rng.Next(titles.Length)];
                                    var opt = s.IsMix || s.IsFixed ? null : s.Options(idx);
                                    s.Edit(idx, t, opt);
                                }
                            }
                            break;
                        case 8: // 随机移除某行或菜单
                            if (s.GameCount > 0)
                            {
                                int idx = rng.Next(-1, s.GameCount);
                                s.Remove(idx);
                            }
                            break;
                        case 9: // 清空工作区
                            s.Clear();
                            break;
                        case 10: // 切 WAITCNT
                            if (s.CanToggleWaitcntWorkspace)
                                s.ToggleAllWaitcntPatches();
                            break;
                        case 11: // UI 完整重绘 + 预览图生成 + 容量汇总
                            win.Render();
                            Dispatcher.UIThread.RunJobs();
                            _ = s.GetCapacitySummary();
                            _ = s.PreviewPng(rng.Next(-1, Math.Max(1, s.GameCount)));
                            break;
                        case 12: // 随机切中英文重绘 UI
                            if (step % 25 == 0)
                            {
                                string code = rng.Next(2) == 0 ? "zh_CN" : "en_US";
                                LocalizedText.SetCurrent(ChisFlashWaterClient.Services.LanguageService.Load(code));
                                win.Render();
                                Dispatcher.UIThread.RunJobs();
                            }
                            break;
                        case 13: // FlashGBX 配置进入与退出穿插
                            if (step % 40 == 0)
                            {
                                if (s.IsFlashGbxSession) s.ExitFlashGbxMode();
                                else
                                {
                                    var cfg = FlashGbxConfigParser.Parse("fc_AGB_Monkey.txt",
                                        """
                                        {
                                          "type": "AGB",
                                          "names": ["Monkey M29W128GH"],
                                          "flash_ids": [[0x20, 0x00, 0x7E, 0x22]],
                                          "voltage": 3.3,
                                          "flash_size": 0x1000000,
                                          "sector_size": 0x20000,
                                          "buffer_size": 64,
                                          "command_set": "AMD",
                                          "commands": { "reset": [[0, 0xF0]] }
                                        }
                                        """,
                                        FlashGbxConfigSource.OfficialCache);
                                    s.ApplyFlashGbxConfig(cfg, recordRecent: false);
                                }
                                win.Render();
                                Dispatcher.UIThread.RunJobs();
                            }
                            break;
                        case 14: // 随机 MIX 启停切换 / 封面清除或设置
                            if (s.IsMix && s.GameCount > 0)
                            {
                                int idx = rng.Next(s.GameCount);
                                s.SetMixGameEnabled(idx, !s.IsMixGameEnabled(idx));
                            }
                            else if (!s.IsGb && s.GameCount > 0 && s.CanEditCover(0))
                            {
                                s.SetCover(0, null);
                            }
                            break;
                        case 15: // 随机读取游戏 & 烧录前预检计算
                            if (s.GameCount > 0)
                                _ = s.ReadGame(rng.Next(-1, s.GameCount + 1), CancellationToken.None);
                            _ = s.PrepareBurnPreflight();
                            break;
                    }

                    // 每步必检核心不变量！
                    var rows = s.Rows().ToList();
                    var cap = s.GetCapacitySummary();
                    _ = s.FormatCapacitySummaryText(cap);
                    if (s.IsFlashGbxSession && s.CanSortGames)
                        findings.Add($"Step {step}: FlashGBX 模式下 CanSortGames 不应为 true!");
                    if ((s.IsSingle || s.IsFixed || s.IsRtc) && s.CanSortGames)
                        findings.Add($"Step {step}: 单卡/固定槽/RTC 模式 ({s.Profile}) 下 CanSortGames 不应为 true!");
                }
                catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or NotSupportedException or OperationCanceledException)
                {
                    // 正常业务规则拦截（例如未加菜单就加第 2 个游戏、有游戏2时删菜单、空槽移除等）
                }
                catch (Exception ex)
                {
                    findings.Add($"Monkey Step {step} (op={op}, profile={s.Profile}, gb={s.IsGb}, count={s.GameCount}, fgbx={s.IsFlashGbxSession}) 炸出非预期异常: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
                    if (findings.Count >= 15) break;
                }
            }
        }
        finally
        {
            LocalizedText.SetCurrent(ChisFlashWaterClient.Services.LanguageService.Load("zh_CN"));
            win.Close();
        }

        // 追加 3,000 步独立 Form1 会话级随机头部修复策略（RepairOnce / KeepOnce / RepairAll / KeepAll / SkipOnce）混沌轰炸
        using (var fs = new Form1
        {
            Confirm = _ => rng.Next(2) == 0,
            ConfirmRomHeaderRepairBatch = (_, _) => nextRepairChoice,
        })
        {
            for (int step = 0; step < 3000; step++)
            {
                nextRepairChoice = (RomHeaderRepairChoice)rng.Next(5);
                int op = rng.Next(10);
                try
                {
                    switch (op)
                    {
                        case 0:
                            {
                                var target = allModes[rng.Next(allModes.Length)];
                                bool isGbMode = target is Mode.BeggarMaxSram or Mode.BeggarMaxLegacyFree or
                                    Mode.Mbc5EightMiB or Mode.GbcSixteenInOne or Mode.MbcxRtcEightMiB or
                                    Mode.MbcxRtcThirtyTwoMiB or Mode.FcMbcx or Mode.Vfhram;
                                if (fs.IsGb != isGbMode) fs.SetMode(isGbMode);
                                fs.SelectProfile(target);
                                break;
                            }
                        case 1:
                            if (fs.CanHaveMenu)
                            {
                                if (fs.IsFixed) fs.ChooseMenu(0, gbPool[1]);
                                else if (fs.IsGb) fs.ChooseMenu(0, null);
                                else fs.ChooseMenu(rng.Next(3), null);
                            }
                            break;
                        case 2:
                        case 3:
                            {
                                string[] pool = fs.IsMix ? nesPool : fs.IsGb ? gbPool : gbaPool;
                                int cnt = rng.Next(1, 5);
                                var pick = new string[cnt];
                                for (int i = 0; i < cnt; i++) pick[i] = pool[rng.Next(pool.Length)];
                                if (fs.IsFixed && rng.Next(2) == 0)
                                    fs.ImportToFixedSlot(pick, rng.Next(0, 3));
                                else
                                    fs.ImportWithReport(pick, rng.Next(5) == 0 && fs.GameCount > 0 ? rng.Next(fs.GameCount) : null);
                                break;
                            }
                        case 4:
                            fs.SortGamesByTitle(rng.Next(3) switch { 0 => null, 1 => true, _ => false }, rng.Next(-2, fs.GameCount + 2));
                            break;
                        case 5:
                            fs.MoveTo(rng.Next(-2, fs.GameCount + 2), rng.Next(-2, fs.GameCount + 2));
                            break;
                        case 6:
                            fs.Remove(rng.Next(-2, fs.GameCount + 2));
                            break;
                        case 7:
                            fs.Edit(rng.Next(-2, fs.GameCount + 2), rng.Next(4) == 0 ? "   " : "GAME" + rng.Next(99), fs.Options(rng.Next(-1, fs.GameCount + 1)));
                            break;
                        case 8:
                            if (rng.Next(4) == 0) fs.Clear();
                            break;
                        case 9:
                            _ = fs.Rows().ToList();
                            _ = fs.GetCapacitySummary();
                            _ = fs.PrepareBurnPreflight();
                            break;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or NotSupportedException or OperationCanceledException or ArgumentOutOfRangeException { ParamName: "targetSlot" })
                {
                }
                catch (Exception ex)
                {
                    findings.Add($"SessionMonkey Step {step} (op={op}, profile={fs.Profile}, choice={nextRepairChoice}) 炸出非预期异常: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
                    if (findings.Count >= 15) break;
                }
            }
        }
    }

    private static void RunFragmentedReplaceDeleteSortChaos(List<string> findings, string root)
    {
        string dir = Path.Combine(root, "frag_replace_sort");
        Directory.CreateDirectory(dir);
        try
        {
            string repRom = CreateFile(Path.Combine(dir, "火焰之纹章 封印之剑.gba"), MakeValidGbaRomWithSave("FE6", "AFEJ", "SRAM_V113", 0x100000));
            string addRom = CreateFile(Path.Combine(dir, "01 逆转裁判 3.gba"), MakeValidGbaRomWithSave("GYAKUTEN3", "BG3J", "SRAM_V113", 0x100000));

            foreach (var profile in new[] { Mode.WaterLinkSram, Mode.Chm1, Mode.BeggarFram })
            {
                using var s = new Form1 { Confirm = _ => true };
                s.SelectDevice(new DeviceChoice("COM33", "CHAOS-DEV",
                    profile == Mode.WaterLinkSram ? ProgrammerModules.WaterLink : ProgrammerModules.Beggar, "CHAOS"));
                s.SetMode(false);
                s.SelectProfile(profile);

                var menuGame = new DetectedNorGameInfo { StartBucket = 0, EndBucket = 0, Title = "NS MULTIMENU", IsMenu = true };
                var g1 = new DetectedNorGameInfo { StartBucket = 3, EndBucket = 4, Title = "ZELDA", GameCode = "BZLE" };
                var g2 = new DetectedNorGameInfo { StartBucket = 1, EndBucket = 2, Title = "METROID", GameCode = "AMTE" };
                var g3 = new DetectedNorGameInfo { StartBucket = 5, EndBucket = 5, Title = "KIRBY", GameCode = "A8KE" };
                var m1 = new MenuItemConfigInfo { Index = 0, RomOffsetBlocks = 24, RomSizeBlocks = 16, SaveType = 2, SaveIndex = 0, Title = "塞尔达传说", TitleLength = 5 };
                var m2 = new MenuItemConfigInfo { Index = 1, RomOffsetBlocks = 8, RomSizeBlocks = 16, SaveType = 2, SaveIndex = 1, Title = "银河战士 融合", TitleLength = 7 };
                var m3 = new MenuItemConfigInfo { Index = 2, RomOffsetBlocks = 40, RomSizeBlocks = 8, SaveType = 2, SaveIndex = 2, Title = "星之卡比", TitleLength = 4 };

                var scan = new WaterCartScanResult
                {
                    NorId = [0x01, 0x00, 0x7E, 0x22, 0x28, 0x22, 0x01, 0x22],
                    RawNorIdHex = "01 00 7E 22 28 22 01 22",
                    ChipName = "S29GL01GS",
                    IsChipRecognized = true,
                    IsChm1 = profile == Mode.Chm1,
                    IsUniversalGbaMenuDetected = true,
                    Geometry = new NorGeometryInfo { DeviceSizeBytes = 128 * 1024 * 1024, SectorSizeBytes = 128 * 1024, BufferWriteBytes = 512 },
                    MenuConfig = new WaterMenuConfigInfo
                    {
                        IsDetected = true,
                        Status = new MenuFlashStatusInfo { BatteryPresent = true, SectorSize = 128 * 1024, LastBootMenuIndex = 1 },
                        Items = [m1, m2, m3],
                    },
                    WlMapping = new WaterWlMappingInfo
                    {
                        IsDetected = profile is Mode.WaterLinkSram or Mode.Chm1,
                        Header = new WlMappingHeaderInfo { Magic = WaterWlMappingCodec.Magic, BucketOwnerCount = 6 },
                        Records =
                        [
                            new WlRomMapRecordInfo { EntrySlot = 0, LogicalBucketCount = 2, PhysicalBuckets = [3, 4] },
                            new WlRomMapRecordInfo { EntrySlot = 1, LogicalBucketCount = 2, PhysicalBuckets = [1, 2] },
                            new WlRomMapRecordInfo { EntrySlot = 2, LogicalBucketCount = 1, PhysicalBuckets = [5] },
                        ],
                    },
                    Games = [menuGame, g2, g1, g3],
                    Entries =
                    [
                        new WaterCartEntry
                        {
                            HeaderGame = g1, MenuItem = m1,
                            WlRecord = profile is Mode.WaterLinkSram or Mode.Chm1 ? new WlRomMapRecordInfo { EntrySlot = 0, LogicalBucketCount = 2, PhysicalBuckets = [3, 4] } : null,
                        },
                        new WaterCartEntry
                        {
                            HeaderGame = g2, MenuItem = m2,
                            WlRecord = profile is Mode.WaterLinkSram or Mode.Chm1 ? new WlRomMapRecordInfo { EntrySlot = 1, LogicalBucketCount = 2, PhysicalBuckets = [1, 2] } : null,
                        },
                        new WaterCartEntry
                        {
                            HeaderGame = g3, MenuItem = m3,
                            WlRecord = profile is Mode.WaterLinkSram or Mode.Chm1 ? new WlRomMapRecordInfo { EntrySlot = 2, LogicalBucketCount = 1, PhysicalBuckets = [5] } : null,
                        },
                    ],
                };

                s.ApplyScanForPreview(scan);
                LastPortField.SetValue(s, "COM33");
                s.SelectProfile(profile);

                // 1) 先正序排序 -> 2) 原位替换第 1 项 -> 3) 新增 1 项 -> 4) 仅删除某已安装项映射 -> 5) 倒序 + 正序 -> 6) 烧录前预检 + 容量摘要！
                s.SortGamesByTitle(true);
                s.ImportWithReport([repRom], replace: 0);
                s.ImportWithReport([addRom]);
                int deletableIdx = Enumerable.Range(0, s.GameCount).FirstOrDefault(i => s.CanDeleteMappingOnly(i), -1);
                if (deletableIdx >= 0)
                {
                    _ = s.DescribeDeleteMappingOnly(deletableIdx);
                    s.DeleteMappingOnly(deletableIdx);
                }
                s.SortGamesByTitle(false);
                s.SortGamesByTitle(true);

                var rows = s.Rows().ToList();
                var cap = s.GetCapacitySummary();
                _ = s.FormatCapacitySummaryText(cap);
                var pre = s.PrepareBurnPreflight();
                if (!pre.CanProceed)
                    findings.Add($"{profile} 碎片卡替换+删映射+反复排序后 Preflight 意外失败: {pre.BlockedMessage}");
            }
        }
        catch (Exception ex)
        {
            findings.Add($"碎片卡+替换+删映射+排序混沌测试崩溃: {ex}");
        }
    }

    private static void RunSaveAndFlashGbxChaos(List<string> findings, string root)
    {
        string dir = Path.Combine(root, "save_fgbx_chaos");
        Directory.CreateDirectory(dir);
        try
        {
            // 1) 1.0V / 1.2V / 1.2L 虚拟存档单卡默认导出长度必须全部 >= 128 KiB (0x20000)，绝不截断宝可梦改版第二块 64K！
            // 1) 1.0 / 1.2V / 1.2L 单卡导出存档长度选项完整性校验
            foreach (var vMode in new[] { Mode.ChisFlash10, Mode.ChisFlash12V, Mode.ChisFlash12L })
            {
                using var s = new Form1 { Confirm = _ => true };
                s.SelectDevice(new DeviceChoice("COM34", "CHAOS-V", ProgrammerModules.Beggar, "CHAOS-V"));
                s.SetMode(false);
                s.SelectProfile(vMode);
                var g = new DetectedNorGameInfo { StartBucket = 0, EndBucket = 3, Title = "POKEMON SEAGLASS", GameCode = "BPEE" };
                var scan = new WaterCartScanResult
                {
                    NorId = [0x01, 0x00, 0x7E, 0x22],
                    RawNorIdHex = "01 00 7E 22",
                    ChipName = "AG32VF",
                    IsChipRecognized = true,
                    Geometry = new NorGeometryInfo { DeviceSizeBytes = 16 * 1024 * 1024, SectorSizeBytes = 64 * 1024, BufferWriteBytes = 256 },
                    Games = [g],
                    Entries = [new WaterCartEntry { HeaderGame = g }],
                };
                s.ApplyScanForPreview(scan);
                LastPortField.SetValue(s, "COM34");
                s.SelectProfile(vMode);
                var choices = s.GetExportSaveLengthChoices(0);
                if (choices.Count == 0 || choices.All(c => c.Bytes != 0x20000))
                    findings.Add($"{vMode} 导出存档选项缺少 128 KiB 完整容量项！");
            }

            // 2) RTC 尾标畸形长度解码抗造性（空数组、47B、48B、131072B、131120B、随机噪声）
            var rng = new Random(777);
            foreach (int len in new[] { 0, 1, 15, 16, 17, 44, 47, 48, 49, 528, 32768, 32812, 32816, 65536, 131072, 131088, 131120 })
            {
                byte[] noise = new byte[len];
                rng.NextBytes(noise);
                _ = RtcSaveFooterCodec.TryParseGba(noise, out _, out var gbaF);
                _ = gbaF.ToBytes();
                _ = RtcSaveFooterCodec.TryParseMbc3(noise, out _, out var mbcF);
                _ = mbcF.Advance(DateTimeOffset.UtcNow);
            }
        }
        catch (Exception ex)
        {
            findings.Add($"存档与 FlashGBX 边界混沌测试崩溃: {ex}");
        }
    }

    private static string CreateFile(string path, byte[] data)
    {
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] CorruptByte(byte[] data, int offset, byte value)
    {
        byte[] copy = data.ToArray();
        copy[offset] = value;
        return copy;
    }

    private static byte[] MakeValidGbaRom(string title, string code, int size = 0x40000)
    {
        byte[] rom = new byte[size];
        byte[] src = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_ns.gba"));
        Array.Copy(src, 0, rom, 0, 0xC0);
        Array.Clear(rom, 0xA0, 16);
        Encoding.ASCII.GetBytes(title.PadRight(12, '\0')[..12]).CopyTo(rom, 0xA0);
        Encoding.ASCII.GetBytes(code.PadRight(4, '0')[..4]).CopyTo(rom, 0xAC);
        rom[0xB2] = 0x96;
        rom[0xBD] = WaterCartScanner.ComputeGbaHeaderChecksum(rom);
        return rom;
    }

    private static byte[] MakeValidGbaRomWithSave(string title, string code, string saveTag, int size = 0x80000)
    {
        byte[] rom = MakeValidGbaRom(title, code, size);
        Encoding.ASCII.GetBytes(saveTag).CopyTo(rom, 0x200);
        return rom;
    }

    private static byte[] MakeValidGbRom(string title, int size = 0x80000)
    {
        byte[] rom = new byte[size];
        byte[] src = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "menu_en.gb"));
        Array.Copy(src, 0, rom, 0, Math.Min(0x150, rom.Length));
        if (rom.Length >= 0x150)
        {
            Array.Clear(rom, 0x134, 16);
            Encoding.ASCII.GetBytes(title.PadRight(15, '\0')[..15]).CopyTo(rom, 0x134);
            rom[0x147] = 0x1B;
            rom[0x148] = GameBoyRomHeaderService.GetAddressableRomSizeCode(size);
            rom[0x149] = 0x02;
            GameBoyRomHeaderService.RecalculateChecksums(rom);
        }
        return rom;
    }

    private static byte[] MakeUnpaddedGbRom(string title, int actualSize, byte declaredCode)
    {
        byte[] rom = MakeValidGbRom(title, actualSize);
        rom[0x148] = declaredCode;
        rom[0x14D] = GameBoyRomHeaderService.ComputeHeaderChecksum(rom);
        return rom;
    }

    private static byte[] MakeValidNesRom(int prgBanks16k, int chrBanks8k, int mapper, bool battery)
    {
        byte[] nes = new byte[16 + prgBanks16k * 16384 + chrBanks8k * 8192];
        "NES\x1a"u8.CopyTo(nes);
        nes[4] = (byte)prgBanks16k;
        nes[5] = (byte)chrBanks8k;
        nes[6] = (byte)(((mapper & 0x0F) << 4) | (battery ? 0x02 : 0x00));
        nes[7] = (byte)(mapper & 0xF0);
        for (int i = 16; i < nes.Length; i++) nes[i] = (byte)((i * 31 + 7) & 0xFF);
        return nes;
    }

    private static void WriteSolidPng(string path, byte r, byte g, byte b)
    {
        using var bmp = new SkiaSharp.SKBitmap(120, 80);
        bmp.Erase(new SkiaSharp.SKColor(r, g, b));
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        using var fs = File.OpenWrite(path);
        data.SaveTo(fs);
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c < 0x20 || c is '\u200B' or '\uFEFF' or '\u3000' || char.IsSurrogate(c))
                sb.Append($"\\u{(int)c:X4}");
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static string SanitizeFileName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var chars = s.Where(c => !invalid.Contains(c) && !char.IsControl(c) && !char.IsSurrogate(c)).Take(20).ToArray();
        return chars.Length == 0 ? "x" : new string(chars);
    }
}
