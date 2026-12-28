using ChisFlashWaterClient;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class OfficialRomReadChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var session = new Form1 { Confirm = _ => true };
        foreach (string name in OfficialCartridgeDetector.GbaOfficialLegacyModes)
        {
            var mode = Enum.Parse<Mode>(name);
            session.SelectProfile(mode);
            check(GbaCartridgeProfiles.Find(mode) is { IsSingleGame: true, Nor.IsReadOnly: true } &&
                session.IsSingle && !session.CanHaveMenu && !session.Rows().Any() &&
                session.Profiles().Count(p => p == mode) == 1, $"{name} 应只显示一次，且不提供合卡菜单。");
        }

        session.SetMode(gb: true);
        foreach (string name in OfficialCartridgeDetector.GbcOfficialLegacyModes)
        {
            session.SelectProfile(Enum.Parse<Mode>(name));
            check(session.IsSingle && !session.CanHaveMenu && !session.IsRtc,
                $"{name} 应使用单卡工作区并保留 Mapper 寻址。");
        }

        session.SetMode(gb: false);
        session.SelectProfile(Mode.BeggarFram);
        session.ManualProfile = true;
        var scan = new WaterCartScanResult
        {
            IsChipRecognized = false,
            Games = [new DetectedNorGameInfo { Title = "LINEAR", GameCode = "BPEE" }],
        };
        check(session.TryApplyOfficialDetection(scan) && session.Profile == Mode.BeggarFram &&
            scan.IsOfficialMaskRomDetected, "保留手选卡型时也必须记录正版卡的读取方式。");

        const int bucket = 4 << 20;
        // 不同 4 MiB 区段返回不同内容，同时核对不对齐的起点、尾块和进度。
        foreach ((uint start, int length) in new (uint, int)[] { (0, 8 << 20), (bucket - 513, 8195), ((32 << 20) - 4096, 4096) })
        {
            int progress = 0;
            byte[] rom = new byte[length];
            bool Read(uint address, byte[] data, int timeout)
            {
                if (address != start + progress || data.Length > 4096) return false;
                for (int i = 0; i < data.Length; i++) data[i] = (byte)((address + i) / bucket);
                return true;
            }
            bool ok = RomRangeReader.TryReadGbaExport(scan, start, rom, Read,
                () => throw new InvalidOperationException("正版卡进入了合卡换页路径。"), count => progress += count);
            check(ok && progress == length && rom[0] == start / bucket &&
                rom[^1] == (start + length - 1) / bucket, $"正版 ROM 线性读取错误，起点 0x{start:X}，长度 {length}。");
        }

        int completed = 0;
        check(!RomRangeReader.TryReadGbaExport(scan, 0, new byte[8192], (address, _, _) => address == 0,
                () => throw new InvalidOperationException("读取失败后不能切换到分桶读取。"), count => completed += count)
            && completed == 4096, "线性读取失败应停止并保留已完成进度。");

        foreach (var other in new WaterCartScanResult[]
        {
            new(), new() { IsChm1 = true }, new() { IsChwq = true },
            new() { IsBeggarMaxGbcMode = true, DetectedOfficialLegacyMode = "OfficialGbcMbc5" },
        })
        {
            bool routed = false;
            check(RomRangeReader.TryReadGbaExport(other, 0, new byte[16], (_, _, _) => false,
                () => routed = true, _ => { }) && routed, "非正版 GBA 的原寻址路径被替换。");
        }

        // 32 MiB 单卡 / 1.0V / 正版 GBA 免分桶直接线性寻址判定
        var single32 = new WaterCartScanResult
        {
            Geometry = new NorGeometryInfo { DeviceSizeBytes = 32 * 1024 * 1024, SectorSizeBytes = 128 * 1024 },
        };
        var singleByWordId = new WaterCartScanResult
        {
            NorId = [0x01, 0x00, 0x7E, 0x22, 0x22, 0x22, 0x01, 0x22], // S29GL256S
            Geometry = new NorGeometryInfo { IsCfiWindowBlank = true },
        };
        check(RomRangeReader.UsesDirectLinearGbaAddressing(single32, isGbaSingleProfile: true),
            "32 MiB 单卡应使用直接线性寻址。");
        check(RomRangeReader.UsesDirectLinearGbaAddressing(singleByWordId, isGbaSingleProfile: true),
            "已知 32 MiB 单卡芯片（空白 CFI）应使用直接线性寻址。");
        check(RomRangeReader.UsesDirectLinearGbaAddressing(scan, isGbaSingleProfile: false),
            "正版 GBA 卡即使未选单卡 profile 也应使用直接线性寻址。");

        var nor01G = new WaterCartScanResult
        {
            NorId = [0xC2, 0x00, 0x7E, 0x22, 0x48, 0x22, 0x01, 0x22],
            Geometry = new NorGeometryInfo { IsCfiWindowBlank = true },
        };
        var cap64M = new WaterCartScanResult
        {
            Geometry = new NorGeometryInfo { DeviceSizeBytes = 64 * 1024 * 1024, SectorSizeBytes = 128 * 1024 },
        };
        var withMenu = new WaterCartScanResult
        {
            Geometry = new NorGeometryInfo { DeviceSizeBytes = 32 * 1024 * 1024, SectorSizeBytes = 128 * 1024 },
            MenuConfig = new WaterMenuConfigInfo { IsDetected = true },
        };
        foreach (var (candidate, isSingle, desc) in new (WaterCartScanResult?, bool, string)[]
        {
            (new WaterCartScanResult(), true, "空扫描结果"),
            (nor01G, true, "01G NOR"),
            (cap64M, true, "64 MiB 容量"),
            (new WaterCartScanResult { IsChm1 = true, Geometry = single32.Geometry }, true, "CHM1"),
            (new WaterCartScanResult { IsChwq = true, Geometry = single32.Geometry }, true, "CHWQ"),
            (new WaterCartScanResult { IsVfhram = true, Geometry = single32.Geometry }, true, "VFHRAM"),
            (new WaterCartScanResult { Has01GSaveBackup = true, Geometry = single32.Geometry }, true, "已标记 01G 存档备份"),
            (new WaterCartScanResult { IsBeggarMaxGbcMode = true, Geometry = single32.Geometry }, true, "GBC MAX"),
            (withMenu, true, "带合卡菜单"),
            (single32, false, "非单卡 profile"),
        })
        {
            check(!RomRangeReader.UsesDirectLinearGbaAddressing(candidate, isSingle),
                $"{desc} 不应跳过分桶切页。");
        }

        byte[] directBuf = new byte[8192];
        int directRead = 0;
        bool directOk = RomRangeReader.TryReadGbaExport(single32, 0x1000, directBuf,
            (addr, buf, _) => { if (addr != 0x1000 + (uint)directRead) return false; Array.Fill(buf, (byte)0x5A); return true; },
            () => throw new InvalidOperationException("allowDirectLinear=true 不应进入分桶路径。"),
            count => directRead += count,
            allowDirectLinear: true);
        check(directOk && directRead == directBuf.Length && directBuf[0] == 0x5A && directBuf[^1] == 0x5A,
            "allowDirectLinear=true 应直接按线性地址读取。");
    }
}
