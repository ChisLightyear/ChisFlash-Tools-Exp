using System.Buffers.Binary;
using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Desktop;
using ChisFlashWaterClient.Programmers;

internal static class FlashGbxChecks
{
    private const string SampleAgbAmd = """
        {
          // relaxed JSON comment
          "type": "AGB",
          "names": ["Test M29W128GH", "Alt Alias"],
          "flash_ids": [
            [0x20, 0x00, 0x7E, 0x22],
            [null, [0xC2, 0x00, 0x7E, 0x22], 0x1C, [0x22, 0x01]]
          ],
          "voltage": 3.3,
          "flash_size": 0x1000000,
          "sector_size": 0x20000,
          "buffer_size": 64,
          "command_set": "AMD",
          "commands": {
            "reset": [[0, 0xF0]],
            "read_identifier": [[0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0x90]],
            "read_cfi": [[0xAA, 0x98]],
            "sector_erase": [[0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0x80], [0xAAA, 0xAA], [0x555, 0x55], ["SA", 0x30]],
            "sector_erase_wait_for": [[null,null,null],[null,null,null],[null,null,null],[null,null,null],[null,null,null],["SA", 0xFFFF, 0xFFFF]],
            "chip_erase": [[0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0x80], [0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0x10]],
            "chip_erase_wait_for": [[null,null,null],[null,null,null],[null,null,null],[null,null,null],[null,null,null],[0, 0xFFFF, 0xFFFF]],
            "buffer_write": [[0xAAA, 0xAA], [0x555, 0x55], ["SA", 0x25], ["SA", "BS"], ["PA", "PD"], ["SA", 0x29]],
            "buffer_write_wait_for": [[null,null,null],[null,null,null],[null,null,null],[null,null,null],[null,null,null],["SA", "PD", 0xFFFF]],
            "single_write": [[0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0xA0], ["PA", "PD"]],
            "single_write_wait_for": [[null,null,null],[null,null,null],[null,null,null],[null,null,null]],
          }
        }
        """;

    private const string SampleDmgAudio = """
        {
          "type": "DMG",
          "names": ["Test MBC5 AUDIO 4MB"],
          "flash_ids": [[0xC2, 0xA8]],
          "voltage": 5.0,
          "flash_size": 0x400000,
          "sector_size": 0x10000,
          "write_pin": "AUDIO",
          "mbc": 0x1B,
          "first_bank": 0,
          "start_addr": 0x4000,
          "command_set": "AMD",
          "commands": {
            "reset": [[0, 0xF0]],
            "read_identifier": [[0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0x90]],
            "chip_erase": [[0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0x80], [0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0x10]],
            "chip_erase_wait_for": [[null,null,null],[null,null,null],[null,null,null],[null,null,null],[null,null,null],[0, 0xFF, 0xFF]],
            "single_write": [[0xAAA, 0xAA], [0x555, 0x55], [0xAAA, 0xA0], ["PA", "PD"]],
            "single_write_wait_for": [[null,null,null],[null,null,null],[null,null,null],["PA", "PD", 0xFF]]
          }
        }
        """;

    internal static void Run(Action<bool, string> check, MainWindow window, string tempRoot)
    {
        CheckParser(check);
        CheckAllLocalOfficialConfigsIfPresent(check);
        CheckCfiParser(check);
        CheckCompatibilityMatrix(check);
        CheckModularBusBlocks(check);
        CheckCatalogAndMockSync(check, tempRoot);
        CheckLkPacketEncoding(check);
        CheckEngineEndToEnd(check);
        CheckDesktopUiIntegration(check, window);
    }

    private static void CheckParser(Action<bool, string> check)
    {
        var agb = FlashGbxConfigParser.Parse("fc_AGB_Test.txt", SampleAgbAmd, FlashGbxConfigSource.OfficialCache);
        check(agb.Platform == FlashGbxPlatform.Agb && agb.FlashSizeBytes == 0x1000000 &&
              agb.FixedSectorSizeBytes == 0x20000 && agb.BufferSizeBytes == 64 &&
              agb.FlashIdSets.Count == 2 && agb.FlashIdSets[1].Checks.Count == 2 &&
              agb.SupportsBufferWrite && agb.SupportsSectorErase && agb.SupportsChipErase &&
              agb.Names.Count == 2,
            "FlashGBX 松弛 JSON + 十六进制 + 多段 flash_ids 解析失败");

        var dmg = FlashGbxConfigParser.Parse("fc_DMG_Test.txt", SampleDmgAudio, FlashGbxConfigSource.UserCustom);
        check(dmg.IsDmg && dmg.UsesAudioWritePin && dmg.VoltageVolts == 5.0 &&
              dmg.MbcType == 0x1B && dmg.StartAddr == 0x4000,
            "FlashGBX DMG AUDIO 配置解析失败");

        check(FlashGbxConfigParser.ResolveSymbolicAddress(null, "SA+0x84", 0x1000, 0) == 0x1084 &&
              FlashGbxConfigParser.ResolveSymbolicAddress(null, "SA+16384", 0x4000, 0) == 0x8000 &&
              FlashGbxConfigParser.ResolveSymbolicAddress(null, "PA", 0x1000, 0x2200) == 0x2200,
            "FlashGBX 符号地址解析失败");
    }

    private static void CheckAllLocalOfficialConfigsIfPresent(Action<bool, string> check)
    {
        const string refDir = @"F:\dev\FlashGBX-master\FlashGBX\config";
        if (!Directory.Exists(refDir)) return;
        int ok = 0;
        var failures = new List<string>();
        foreach (string path in Directory.EnumerateFiles(refDir, "fc_*.txt"))
        {
            string name = Path.GetFileName(path);
            string raw = File.ReadAllText(path, Encoding.UTF8);
            if (FlashGbxConfigParser.TryParse(name, raw, FlashGbxConfigSource.OfficialCache, out var cfg, out string err) && cfg is not null)
                ok++;
            else
                failures.Add($"{name}: {err}");
        }
        check(failures.Count == 0 && ok >= 160,
            $"本地参考 FlashGBX 配置文件解析失败（ok={ok}, fail={failures.Count}）: {string.Join(" | ", failures.Take(5))}");
    }

    private static void CheckCfiParser(Action<bool, string> check)
    {
        byte[] buf = new byte[0x100];
        buf[0x20] = (byte)'Q'; buf[0x22] = (byte)'R'; buf[0x24] = (byte)'Y';
        buf[0x2A] = 0x40; buf[0x2C] = 0x00; // pri = 0x80
        buf[0x36] = 0x27; buf[0x38] = 0x36;
        buf[0x3E] = 0x07; buf[0x40] = 0x07; buf[0x42] = 0x0A; buf[0x44] = 0x0D;
        buf[0x4E] = 24; // 16 MiB
        buf[0x54] = 6;  // 64 B buffer
        buf[0x58] = 2;
        buf[0x5A] = 7; buf[0x5E] = 0x20; // 8 * 8 KiB
        buf[0x62] = 15; buf[0x66] = 0x00; buf[0x68] = 0x01; // 16 * 64 KiB
        buf[0x80] = (byte)'P'; buf[0x82] = (byte)'R'; buf[0x84] = (byte)'I';
        buf[0x9E] = 0x03; // reverse boot sector

        check(FlashGbxCfiParser.TryParse(buf, out var info) && info is not null &&
              info.DeviceSizeBytes == (1 << 24) && info.BufferSizeBytes == 64 &&
              info.EraseRegions.Count == 2 && info.EraseRegions[0].SectorSizeBytes == 65536,
            "FlashGBX CFI 解析（含 Top/Bottom Boot 反转）失败");

        // 模拟 D0/D1 互换（QRY -> RQZ）
        byte[] swapped = buf.Select(b =>
        {
            int b0 = b & 1, b1 = (b >> 1) & 1;
            return (b0 ^ b1) == 1 ? (byte)(b ^ 0x03) : b;
        }).ToArray();
        check(FlashGbxCfiParser.TryParse(swapped, out var sInfo) && sInfo?.DeviceSizeBytes == (1 << 24),
            "FlashGBX CFI D0/D1 互换解析失败");
    }

    private static void CheckCompatibilityMatrix(Action<bool, string> check)
    {
        var agb = FlashGbxConfigParser.Parse("fc_AGB_Test.txt", SampleAgbAmd, FlashGbxConfigSource.OfficialCache);
        var dmgWr = FlashGbxConfigParser.Parse("fc_DMG_WR.txt", SampleDmgAudio.Replace("\"AUDIO\"", "\"WR\""), FlashGbxConfigSource.OfficialCache);
        var dmgAudio = FlashGbxConfigParser.Parse("fc_DMG_Test.txt", SampleDmgAudio, FlashGbxConfigSource.OfficialCache);
        var prop = FlashGbxConfigParser.Parse("fc_DMG_Prop.txt",
            """{"type":"DMG","names":["Prop"],"voltage":5.0,"command_set":"GBMEMORY","commands":{"single_write":[[0,"PD"]]}}""",
            FlashGbxConfigSource.OfficialCache);

        // 全员 ProgrammerModules.All 积木声明校验
        check(ProgrammerModules.All.Count >= 14, "ProgrammerModules.All 清单异常");
        check(ProgrammerModules.Carbonate.FlashGbxProfile == FlashGbxProgrammerProfile.CarbonateDualMode &&
              ProgrammerModules.CarbonateFlashGbx.FlashGbxProfile == FlashGbxProgrammerProfile.CarbonateDualMode,
            "碳酸钙双模应挂载 CarbonateDualMode 积木");
        check(ProgrammerModules.Beggar.FlashGbxProfile == FlashGbxProgrammerProfile.BeggarChis,
            "chisburner 应挂载 BeggarChis 积木");
        check(ProgrammerModules.WaterLink.FlashGbxProfile == FlashGbxProgrammerProfile.WaterLinkCdc,
            "水线 CDC 应挂载 WaterLinkCdc 积木");
        check(ProgrammerModules.GbLink.FlashGbxProfile == FlashGbxProgrammerProfile.GbLink,
            "GB-Link 应挂载 GbLink 积木");
        check(ProgrammerModules.BeggarBacon.FlashGbxProfile == FlashGbxProgrammerProfile.BeggarBacon &&
              ProgrammerModules.ChisBreadBacon.FlashGbxProfile == FlashGbxProgrammerProfile.ChisBreadBacon,
            "Bacon 系列应挂载对应积木");
        check(!ProgrammerModules.Dmg02.FlashGbxProfile.Supported &&
              !ProgrammerModules.WaterLinkMtp.FlashGbxProfile.Supported,
            "DMG02 与水线 MTP 应声明不支持底层 FlashGBX 总线");

        // 兼容性评估矩阵（按 ProgrammerModule 积木）
        check(FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.GbFlash).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.GbXCartV14).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.JoeyJr).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.GameBub).Level == FlashGbxCompatLevel.Full,
            "LK/FlashGBX 协议系应完全支持 DMG AUDIO 配置");
        check(FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.Carbonate).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgWr, ProgrammerModules.Carbonate).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.Carbonate).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.CarbonateFlashGbx).Level == FlashGbxCompatLevel.Full,
            "碳酸钙（原版 + FlashGBX 兼容）应完全支持 AGB/DMG/AUDIO");

        var chisAgb = FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.Beggar);
        var chisDmg = FlashGbxCompatibility.Evaluate(dmgWr, ProgrammerModules.Beggar);
        var chisAudio = FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.Beggar);
        check(chisAgb.Level == FlashGbxCompatLevel.Full && !string.IsNullOrEmpty(chisAgb.Notice) &&
              chisDmg.Level == FlashGbxCompatLevel.Full && !string.IsNullOrEmpty(chisDmg.Notice) &&
              chisAudio.Level == FlashGbxCompatLevel.ReadOnlyOrBlocked,
            "chisburner 应支持 AGB/DMG /WR（带手动电压提示）并拦截 AUDIO");

        var wlAgb = FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.WaterLink);
        var wlDmg = FlashGbxCompatibility.Evaluate(dmgWr, ProgrammerModules.WaterLink);
        var wlAudio = FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.WaterLink);
        check(wlAgb.Level == FlashGbxCompatLevel.Full && !string.IsNullOrEmpty(wlAgb.Notice) &&
              wlDmg.Level == FlashGbxCompatLevel.ReadOnlyOrBlocked &&
              wlAudio.Level == FlashGbxCompatLevel.ReadOnlyOrBlocked,
            "水线 CDC 应仅支持 AGB /WR（带无存档总线提示）并拦截 DMG/AUDIO");

        check(FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.GbLink).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgWr, ProgrammerModules.GbLink).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.GbLink).Level == FlashGbxCompatLevel.ReadOnlyOrBlocked,
            "GB-Link 应支持 AGB/DMG /WR 并拦截 AUDIO");

        check(FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.BeggarBacon).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgAudio, ProgrammerModules.BeggarBacon).Level == FlashGbxCompatLevel.ReadOnlyOrBlocked,
            "叫花培根应支持标准 WR 并拦截 AUDIO");
        check(FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.ChisBreadBacon).Level == FlashGbxCompatLevel.Full &&
              FlashGbxCompatibility.Evaluate(dmgWr, ProgrammerModules.ChisBreadBacon).Level == FlashGbxCompatLevel.ReadOnlyOrBlocked,
            "ChisBread Bacon 应仅允许 GBA 3.3V");
        check(FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.Dmg02).Level == FlashGbxCompatLevel.UnsupportedProgrammer &&
              FlashGbxCompatibility.Evaluate(agb, ProgrammerModules.WaterLinkMtp).Level == FlashGbxCompatLevel.UnsupportedProgrammer,
            "DMG02 与水线 MTP 应标记不支持");
        check(FlashGbxCompatibility.Evaluate(prop, ProgrammerModules.GbFlash).Level == FlashGbxCompatLevel.ReadOnlyOrBlocked,
            "专有命令集（GBMEMORY）应标记只读拦截");
    }

    private static void CheckModularBusBlocks(Action<bool, string> check)
    {
        var agbAmd = FlashGbxConfigParser.Parse("fc_AGB_Test.txt", SampleAgbAmd, FlashGbxConfigSource.OfficialCache);
        var dmgAmd = FlashGbxConfigParser.Parse("fc_DMG_WR.txt", SampleDmgAudio.Replace("\"AUDIO\"", "\"WR\""), FlashGbxConfigSource.OfficialCache);
        var agbIntel = FlashGbxConfigParser.Parse("fc_AGB_Intel.txt",
            """{"type":"AGB","names":["Intel"],"voltage":3.3,"command_set":"INTEL","commands":{"single_write":[[0,0x40],["PA","PD"]]}}""",
            FlashGbxConfigSource.OfficialCache);
        var nonStdAmd = FlashGbxConfigParser.Parse("fc_AGB_AltAmd.txt",
            """{"type":"AGB","names":["AltAmd"],"voltage":3.3,"command_set":"AMD","commands":{"single_write":[[0x555,0xAA],[0xAAA,0x55],[0x555,0xA0],["PA","PD"]]}}""",
            FlashGbxConfigSource.OfficialCache);

        // 1. WriteStandardBusCommands：AGB 地址右移 1 位，DMG 不移位
        var rec = new RecordingCartBus();
        FlashGbxBusPrimitives.WriteStandardBusCommands(rec, isDmg: false, [(0xAAAu, 0xAA), (0x555u, 0x55)]);
        check(rec.GbaCommands.SequenceEqual([(0x555u, (ushort)0xAA), (0x2AAu, (ushort)0x55)]),
            "WriteStandardBusCommands AGB 应将字节地址右移 1 位");
        FlashGbxBusPrimitives.WriteStandardBusCommands(rec, isDmg: true, [(0xAAAu, 0xAA)]);
        check(rec.GbcWrites.Count == 1 && rec.GbcWrites[0].Address == 0xAAAu && rec.GbcWrites[0].Value == 0xAA,
            "WriteStandardBusCommands DMG 不得移位地址");

        // 2. TryProgramStandardAmdChunked：切片、回退与 buffer 限制
        byte[] data16k = new byte[16384];
        bool okAgb = FlashGbxBusPrimitives.TryProgramStandardAmdChunked(rec, false, agbAmd, 0x10000, data16k, 64, true, 4096, 512, default);
        check(okAgb && rec.GbaPrograms.Count == 4 && rec.GbaPrograms.All(p => p.Length == 4096 && p.BufferBytes == 64),
            "TryProgramStandardAmdChunked 应将 16 KiB 切为 4 次 4096 B");

        bool okGbLinkDmg = FlashGbxBusPrimitives.TryProgramStandardAmdChunked(rec, true, dmgAmd, 0x4000, new byte[8192], 64, true, 4096, 0, default);
        check(okGbLinkDmg && rec.GbcPrograms.Count == 2 && rec.GbcPrograms.All(p => p.Length == 4096 && p.BufferBytes == 0),
            "GB-Link DMG（maxBufferBytes=0）应走单字节缓冲参数 0");

        check(!FlashGbxBusPrimitives.TryProgramStandardAmdChunked(rec, false, agbIntel, 0, new byte[64], 0, false, 4096, 512, default) &&
              !FlashGbxBusPrimitives.TryProgramStandardAmdChunked(rec, false, nonStdAmd, 0, new byte[64], 0, false, 4096, 512, default),
            "Intel 与非标 AMD 序列必须返回 false 回退通用执行器");

        // 3. WaterFlashGbxBus 自动按 FlashGbxMaxReadChunkBytes 分块读取
        using (var proto = new WaterDeviceProtocol(rec))
        {
            var wbus = new WaterFlashGbxBus(proto);
            byte[] rom = wbus.ReadRom(0, 16384);
            byte[] gbc = wbus.ReadGbc(0, 16384);
            check(rom.Length == 16384 && gbc.Length == 16384 &&
                  rec.GbaReadLengths.SequenceEqual([4096, 4096, 4096, 4096]) &&
                  rec.GbcReadLengths.SequenceEqual([4096, 4096, 4096, 4096]),
                "WaterFlashGbxBus 应按 FlashGbxMaxReadChunkBytes 自动分块读取");
        }

        // 4. ChisCartTransport 供电积木：chisburner 严禁发 0xA0；碳酸钙按需发 0xA0 且去重；水线拦截 DMG/5V；碳酸钙回退拦截 AUDIO
        var beggarLink = new RecordingSerialLink();
        var beggarTr = new ChisCartTransport(beggarLink, null, default, _ => { }, ProgrammerModules.Beggar);
        beggarTr.ConfigureFlashGbxBus(isDmg: false, 3.3, "WR");
        beggarTr.ConfigureFlashGbxBus(isDmg: true, 5.0, "WR");
        beggarTr.PowerCycleFlashGbxCart(isDmg: true, 5.0);
        check(beggarLink.WrittenFrames.Count == 0, "chisburner 严禁发送 0xA0 软件供电指令");

        var wlLink = new RecordingSerialLink();
        var wlTr = new ChisCartTransport(wlLink, null, default, _ => { }, ProgrammerModules.WaterLink);
        wlTr.ConfigureFlashGbxBus(isDmg: false, 3.3, "WR");
        bool wlBlockedDmg = false;
        try { wlTr.ConfigureFlashGbxBus(isDmg: true, 5.0, "WR"); }
        catch (NotSupportedException) { wlBlockedDmg = true; }
        check(wlLink.WrittenFrames.Count == 0 && wlBlockedDmg, "水线 CDC 应禁止发 0xA0 并拦截 DMG/5V");

        var carbLink = new RecordingSerialLink();
        var carbTr = new ChisCartTransport(carbLink, null, default, _ => { }, ProgrammerModules.Carbonate);
        carbTr.ConfigureFlashGbxBus(isDmg: false, 3.3, "WR");
        carbTr.ConfigureFlashGbxBus(isDmg: false, 3.3, "WR"); // 同压去重
        carbTr.ConfigureFlashGbxBus(isDmg: true, 5.0, "WR");
        int powerFrameCount = carbLink.WrittenFrames.Count(f => f.Length >= 4 && f[2] == 0xA0);
        check(powerFrameCount == 2 && carbLink.WrittenFrames[0][3] == 1 && carbLink.WrittenFrames[1][3] == 2,
            $"碳酸钙 Chis 模式应仅在电压变化时发 0xA0（实际={powerFrameCount}）");

        bool carbFallbackBlockedAudio = false;
        try { carbTr.ConfigureFlashGbxBus(isDmg: true, 5.0, "AUDIO"); }
        catch (NotSupportedException ex) { carbFallbackBlockedAudio = ex.Message.Contains("C12") || ex.Message.Contains("LK"); }
        check(carbFallbackBlockedAudio, "碳酸钙在老 Chis 回退模式下必须拦截 AUDIO 并提示升级 C12+/LK");
    }

    private sealed class RecordingCartBus : ICartridgeBusTransport
    {
        public ProgrammerModule? Programmer => null;
        public int FlashGbxMaxReadChunkBytes => 4096;
        public List<(uint WordAddress, ushort Value)> GbaCommands { get; } = [];
        public List<(uint Address, byte Value)> GbcWrites { get; } = [];
        public List<(uint Address, int Length, ushort BufferBytes)> GbaPrograms { get; } = [];
        public List<(uint Address, int Length, ushort BufferBytes)> GbcPrograms { get; } = [];
        public List<int> GbaReadLengths { get; } = [];
        public List<int> GbcReadLengths { get; } = [];

        public bool TryReadLegacyNorId(out byte[] id, int timeoutMs) { id = new byte[8]; return true; }
        public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs) { GbaReadLengths.Add(buffer.Length); return true; }
        public bool TryWriteRom(uint wordAddress, byte[] bytes, int timeoutMs) => true;
        public bool TryWriteGbaNorCommands(ReadOnlySpan<(uint WordAddress, ushort Value)> commands, int timeoutMs)
        {
            foreach (var c in commands) GbaCommands.Add(c);
            return true;
        }
        public bool TryProgramRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
        {
            GbaPrograms.Add((byteAddress, bytes.Length, bufferWriteBytes));
            return true;
        }
        public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs) => true;
        public bool TryWriteRam(uint byteAddress, byte[] bytes, int timeoutMs) => true;
        public bool TryProgramFlashSave(uint byteAddress, byte[] data) => true;
        public bool TryReadGbc(uint byteAddress, byte[] buffer, int timeoutMs) { GbcReadLengths.Add(buffer.Length); return true; }
        public bool TryWriteGbc(uint byteAddress, byte[] bytes, int timeoutMs)
        {
            foreach (byte b in bytes) GbcWrites.Add((byteAddress, b));
            return true;
        }
        public bool TryProgramGbcRom(uint byteAddress, byte[] bytes, ushort bufferWriteBytes, int timeoutMs)
        {
            GbcPrograms.Add((byteAddress, bytes.Length, bufferWriteBytes));
            return true;
        }
        public bool SendVendorCommand(ChisCommand command, int timeoutMs, uint address = 0, byte[]? data = null, byte[]? response = null) => true;
        public void Close() { }
    }

    private sealed class RecordingSerialLink : ISerialLink
    {
        public List<byte[]> WrittenFrames { get; } = [];
        public string PortName => "MOCK";
        public int BaudRate { get; set; }
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }
        public bool DtrEnable { get; set; }
        public bool RtsEnable { get; set; }
        public bool IsOpen => true;
        public int BytesToRead => 0;
        public Stream BaseStream => throw new NotSupportedException();
        public void Open() { }
        public void Close() { }
        public int Read(byte[] buffer, int offset, int count) => 0;
        public int ReadByte() => -1;
        public string ReadTo(string value) => "";
        public void Write(byte[] buffer, int offset, int count) => WrittenFrames.Add(buffer.AsSpan(offset, count).ToArray());
        public void DiscardInBuffer() { }
        public void DiscardOutBuffer() { }
        public void Dispose() { }
    }

    private static void CheckCatalogAndMockSync(Action<bool, string> check, string tempRoot)
    {
        string root = Path.Combine(tempRoot, "fgbx-cat-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. 默认空目录：零内置 GPL 文件
            var empty = FlashGbxConfigCatalog.LoadCatalog(root);
            check(empty.Configs.Count == 0 && empty.OfficialCount == 0 && empty.CustomCount == 0,
                "FlashGBX 默认目录必须为空（不内置 GPL 配置文件）");

            // 2. Mock HttpClient 按需同步
            using var http = new HttpClient(new FakeGitHubHandler());
            var syncRes = FlashGbxConfigCatalog.SyncOfficialFromGitHubAsync(null, default, http, root).GetAwaiter().GetResult();
            check(syncRes.DownloadedCount == 2 && syncRes.SourceChannel == "jsDelivr",
                "FlashGBX Mock jsDelivr 同步失败");

            // 3. 用户导入同名覆盖 + 收藏/最近
            string overrideRaw = SampleAgbAmd.Replace("Test M29W128GH", "USER OVERRIDE M29W");
            FlashGbxConfigCatalog.ImportConfigText("fc_AGB_M29W128GH.txt", overrideRaw, root);
            var after = FlashGbxConfigCatalog.LoadCatalog(root);
            var overridden = after.Configs.Single(c => c.FileName == "fc_AGB_M29W128GH.txt");
            check(overridden.Source == FlashGbxConfigSource.UserCustom && overridden.PrimaryName == "USER OVERRIDE M29W",
                "用户导入的同名配置未优先覆盖官方缓存");

            check(FlashGbxConfigCatalog.ToggleFavorite("fc_AGB_M29W128GH.txt", root) &&
                  FlashGbxConfigCatalog.GetFavorites(root).Contains("fc_AGB_M29W128GH.txt"),
                "FlashGBX 收藏持久化失败");
            FlashGbxConfigCatalog.RecordRecent("fc_DMG_AUDIO.txt", root);
            check(FlashGbxConfigCatalog.GetRecent(root)[0] == "fc_DMG_AUDIO.txt",
                "FlashGBX 最近使用记录失败");

            check(!FlashGbxConfigCatalog.DeleteCustomConfig("fc_DMG_AUDIO.txt", root) &&
                  FlashGbxConfigCatalog.DeleteCustomConfig("fc_AGB_M29W128GH.txt", root),
                "DeleteCustomConfig 应仅允许删除用户自定义配置");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void CheckLkPacketEncoding(Action<bool, string> check)
    {
        // 1. 0xD4 字节级检查：AGB 地址 >> 1，DMG 地址不移位
        byte[] agbPkt = LkCartTransport.BuildFlashGbxCommandPacket(isDmg: false, 14, [(0xAAAu, 0xAA)], useFlashChannel: true);
        check(agbPkt[0] == 0xD4 && agbPkt[1] == 1 && agbPkt[2] == 1 &&
              BinaryPrimitives.ReadUInt32BigEndian(agbPkt.AsSpan(3, 4)) == 0x555u &&
              BinaryPrimitives.ReadUInt16BigEndian(agbPkt.AsSpan(7, 2)) == 0xAA,
            "LK 0xD4 AGB 应将字节地址右移 1 位");

        byte[] dmgPkt = LkCartTransport.BuildFlashGbxCommandPacket(isDmg: true, 14, [(0xAAAu, 0xAA)], useFlashChannel: true);
        check(dmgPkt[0] == 0xD4 && BinaryPrimitives.ReadUInt32BigEndian(dmgPkt.AsSpan(3, 4)) == 0xAAAu,
            "LK 0xD4 DMG 不得移位地址");

        // 2. 0xA7 字节级检查：WE 引脚编码与 AGB 右移
        var agb = FlashGbxConfigParser.Parse("fc_AGB_Test.txt", SampleAgbAmd, FlashGbxConfigSource.OfficialCache);
        byte[] setAgb = LkCartTransport.BuildFlashGbxSetCmdPacket(isDmg: false, agb, useBufferWrite: true, bufferSize: 64);
        check(setAgb.Length == 40 && setAgb[0] == 0xA7 && setAgb[1] == 1 && setAgb[2] == 2 && setAgb[3] == 0 &&
              BinaryPrimitives.ReadUInt32BigEndian(setAgb.AsSpan(4, 4)) == 0x555u,
            "LK 0xA7 AGB 缓冲写包编码错误");

        var dmg = FlashGbxConfigParser.Parse("fc_DMG_Test.txt", SampleDmgAudio, FlashGbxConfigSource.OfficialCache);
        byte[] setDmg = LkCartTransport.BuildFlashGbxSetCmdPacket(isDmg: true, dmg, useBufferWrite: false, bufferSize: 0);
        check(setDmg[0] == 0xA7 && setDmg[1] == 1 && setDmg[2] == 1 && setDmg[3] == 2 &&
              BinaryPrimitives.ReadUInt32BigEndian(setDmg.AsSpan(4, 4)) == 0xAAAu,
            "LK 0xA7 DMG AUDIO 单字节写包编码错误");
    }

    private static void CheckEngineEndToEnd(Action<bool, string> check)
    {
        var agb = FlashGbxConfigParser.Parse("fc_AGB_Test.txt", SampleAgbAmd, FlashGbxConfigSource.OfficialCache);
        var bus = new FakeFlashGbxBus([0x20, 0x00, 0x7E, 0x22]);

        var probe = FlashGbxFlasherEngine.ProbeCatalog(bus, [agb], isDmg: false);
        check(probe.Matches.Count == 1 && probe.Matches[0].FileName == agb.FileName,
            "FlashGBX 目录去重探测未命中预期 AGB 配置");

        byte[] rom = Enumerable.Range(0, 0x8000).Select(i => (byte)(i * 17 + 5)).ToArray();
        FlashGbxFlasherEngine.WriteRom(bus, agb, rom, new FlashGbxWriteOptions(PreferChipErase: false, VerifyAfterWrite: true, Delay: _ => { }));
        check(bus.Memory.AsSpan(0, rom.Length).SequenceEqual(rom) && bus.EraseCount == 1,
            "FlashGBX 端到端擦写校验失败");

        // 强制校验失败应抛 InvalidDataException（仅在编程写入时破坏数据，避免污染擦除状态轮询）
        bus.CorruptProgram = true;
        bool failedVerify = false;
        try
        {
            FlashGbxFlasherEngine.WriteRom(bus, agb, rom, new FlashGbxWriteOptions(PreferChipErase: true, VerifyAfterWrite: true, Delay: _ => { }));
        }
        catch (InvalidDataException) { failedVerify = true; }
        check(failedVerify, "FlashGBX 回读校验不一致时必须抛出异常");
    }

    private static void CheckDesktopUiIntegration(Action<bool, string> check, MainWindow window)
    {
        var menu = window.FindControl<Menu>("Commands")!;
        check(menu.Items.Count == 5, $"现有顶栏 5 个菜单不得被增删夺舍，实际={menu.Items.Count}");
        var btn = window.FindControl<Button>("FlashGbxButton")!;
        var bar = window.FindControl<Grid>("FlashGbxBar")!;
        check(btn.IsVisible && !bar.IsVisible, "默认未启用 FlashGBX 时按钮应可见、工作区横条应隐藏");

        var agb = FlashGbxConfigParser.Parse("fc_AGB_Test.txt", SampleAgbAmd, FlashGbxConfigSource.OfficialCache);
        window.Session.ApplyFlashGbxConfig(agb, recordRecent: false);
        window.Render();
        Dispatcher.UIThread.RunJobs();
        check(bar.IsVisible && (btn.Content?.ToString()?.Contains("FlashGBX") == true),
            "启用 FlashGBX 后顶栏按钮应高亮且工作区横条应显示");

        check(!window.FindControl<ComboBox>("Profiles")!.IsEnabled &&
            !window.FindControl<ComboBox>("Modes")!.IsEnabled && !window.Session.CanEditWorkspaceGame,
            "FlashGBX 会话不得同时修改普通卡型和平台");
        var autoChoices = window.Session.GetExportSaveLengthChoices(-1);
        check(autoChoices.Count == 6 && autoChoices[0].Bytes is null && autoChoices[^1].Bytes == 0x20000,
            "FlashGBX AGB Auto 模式应提供自动与 512 B..128 KiB 导出选项");
        window.Session.FlashGbxSaveMode = FlashGbxSaveOverride.GbaFlash1M;
        check(window.Session.GetExportSaveLengthChoices(-1).Count == 0,
            "FlashGBX 显式固定存档容量模式不应重复弹容量选择");

        // RewriteAgbRange 单扇区无损改写（保留相邻扇区与同扇区未覆盖区）
        var rangeBus = new FakeFlashGbxBus([0x20, 0x00, 0x7E, 0x22]);
        for (int i = 0; i < rangeBus.Memory.Length; i++)
            rangeBus.Memory[i] = (byte)(i & 0xFF);
        byte[] beforeSector0 = rangeBus.Memory[..0x20000].ToArray();
        byte[] beforeHeadOfSector1 = rangeBus.Memory.AsSpan(0x20000, 0x1000).ToArray();
        byte[] patch = Enumerable.Range(0, 0x2000).Select(i => (byte)((i * 17 + 0xA5) & 0xFF)).ToArray();
        FlashGbxFlasherEngine.RewriteAgbRange(rangeBus, agb, 0x21000, patch,
            new FlashGbxWriteOptions(false, true, Delay: _ => { }));
        check(rangeBus.EraseCount == 1 &&
              rangeBus.Memory.AsSpan(0, 0x20000).SequenceEqual(beforeSector0) &&
              rangeBus.Memory.AsSpan(0x20000, 0x1000).SequenceEqual(beforeHeadOfSector1) &&
              rangeBus.Memory.AsSpan(0x21000, patch.Length).SequenceEqual(patch),
            "FlashGbxFlasherEngine.RewriteAgbRange 应仅重擦目标扇区并完整保留扇区外及扇区内相邻字节");

        window.Session.ExitFlashGbxMode();
        window.Render();
        Dispatcher.UIThread.RunJobs();
        check(!bar.IsVisible, "退出 FlashGBX 模式后工作区横条应隐藏");
    }

    private sealed class FakeGitHubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? "";
            string body;
            if (url.Contains("data.jsdelivr.com"))
            {
                body = """
                    {"files":[
                      {"name":"/FlashGBX/config/fc_AGB_M29W128GH.txt"},
                      {"name":"/FlashGBX/config/fc_DMG_AUDIO.txt"},
                      {"name":"/FlashGBX/config/db_AGB.json"}
                    ]}
                    """;
            }
            else if (url.EndsWith("fc_AGB_M29W128GH.txt"))
                body = SampleAgbAmd;
            else if (url.EndsWith("fc_DMG_AUDIO.txt"))
                body = SampleDmgAudio;
            else
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/plain"),
            });
        }
    }

    private sealed class FakeFlashGbxBus(byte[] idBytes) : IFlashGbxBus
    {
        public byte[] Memory = new byte[0x40000];
        private bool idMode;
        public int EraseCount;
        public bool CorruptProgram;
        public bool SupportsAudioWritePin => true;

        public void ConfigureBus(bool dmg, double voltageVolts, string writePin) { }
        public void PowerCycle(bool dmg, double voltageVolts) { }

        public void WriteCommands(bool dmg, ReadOnlySpan<(uint Address, ushort Value)> commands, bool useFlashChannel)
        {
            foreach (var (addr, val) in commands)
            {
                if (val == 0x90) idMode = true;
                else if (val == 0xF0) idMode = false;
                else if (val == 0x10)
                {
                    Array.Fill(Memory, (byte)0xFF);
                    EraseCount++;
                }
                else if (val == 0x30)
                {
                    int secStart = (int)(addr & ~0x1FFFFu);
                    int len = Math.Min(0x20000, Math.Max(0, Memory.Length - secStart));
                    if (len > 0) Array.Fill(Memory, (byte)0xFF, secStart, len);
                    EraseCount++;
                }
            }
        }

        public byte[] ReadRom(uint byteAddress, int length)
        {
            if (idMode)
            {
                byte[] res = new byte[length];
                Array.Fill(res, (byte)0xFF);
                idBytes.AsSpan(0, Math.Min(idBytes.Length, length)).CopyTo(res);
                return res;
            }
            byte[] data = Memory.AsSpan((int)byteAddress, length).ToArray();
            return data;
        }

        public byte[] ReadGbc(uint byteAddress, int length) => ReadRom(byteAddress, length);
        public void WriteRam(uint byteAddress, byte[] data) { }

        public bool TryProgramChunk(bool dmg, FlashGbxConfig config, uint startAddress, byte[] data, int bufferSize, bool useBufferWrite, CancellationToken ct)
        {
            data.CopyTo(Memory.AsSpan((int)startAddress, data.Length));
            if (CorruptProgram && data.Length > 0) Memory[(int)startAddress] ^= 0x55;
            return true;
        }

        public byte[] ReadGbcMapperRom(GbcMapperSubtype mapper, int romSizeBytes, Action<int, int>? onProgress) =>
            ReadRom(0, romSizeBytes);

        public void ReportProgressBytes(int bytes) { }
    }
}
