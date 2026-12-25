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
    }
}
