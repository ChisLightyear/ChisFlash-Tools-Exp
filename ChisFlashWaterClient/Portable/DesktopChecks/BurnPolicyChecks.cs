using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;
using Mode = ChisFlashWaterClient.Form1.BurnProfileMode;

internal static class BurnPolicyChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var catalog = BurnPolicyCatalog.Current;
        var used = new HashSet<string>();
        foreach (var card in CartridgeCatalog.All)
        {
            var bundle = CartridgeModuleResolver.Resolve(card);
            var policy = bundle.Burn;
            using var session = new Form1 { Confirm = _ => true };
            if (card.Platform != CartridgePlatform.GBA) session.SetMode(true);
            session.SelectProfile(Enum.Parse<Mode>(card.LegacyMode!));
            used.Add(policy.Id);
            check(policy == session.ActiveBurnPolicy && policy.Platform == card.Platform &&
                policy.Layout == card.WriteStrategy && (policy.Engine == BurnEngine.ReadOnly) == bundle.Nor.IsReadOnly,
                $"烧录策略与卡型不符 {card.Id}");
        }
        foreach (var special in new[] { BurnEngine.Mtp, BurnEngine.FlashGbx })
            used.Add(catalog.ForSession(special).Id);
        check(used.SetEquals(catalog.All.Select(p => p.Id)), "存在没有卡型或会话引用的策略");
        check(catalog.VerificationGaps.SequenceEqual(["gbc.mbc5-max.32m-16in1"]),
            "请核对逐 bank 校验声明与实际执行路径的差异");
        using (var session = new Form1 { Confirm = _ => true })
        {
            session.SetMode(true);
            check(session.ActiveBurnPolicy is null, "未选型状态不得绑定普通烧录策略");
            session.SetMode(false);
            session.SelectProfile(Mode.WaterLinkChdr);
            check(session.ActiveBurnPolicy?.Engine == BurnEngine.Chdr, "CHDR 直连错误路由");
            session.SelectDevice(new("MTP::offline", "offline", ProgrammerModules.WaterLinkMtp, "test"));
            check(session.ActiveBurnPolicy?.Engine == BurnEngine.Mtp && session.ActiveCartridge?.Burn.Engine == BurnEngine.Chdr,
                "USB MTP 应覆盖会话路由，保留产品目录布局");
        }

        BurnPolicy Policy(Mode mode) => CartridgeModuleResolver.ResolveByLegacyMode(mode.ToString())!.Burn;
        var scan = new WaterCartScanResult
        {
            Geometry = new() { DeviceSizeBytes = 32 << 20, BufferWriteBytes = 64, SectorSizeBytes = 0x20000 },
        };
        var single = Policy(Mode.ChisFlash12L);
        var original = Policy(Mode.ChisFlash10);
        check(GbaNorBackends.ResolveImageRoute(original, scan, true, false) == GbaWriteRoute.Legacy &&
              GbaNorBackends.ResolveImageRoute(single, scan, true, false) == GbaWriteRoute.Direct,
            "1.0V 原版写入与线性直写未区分");
        bool rejected = false;
        try { GbaNorBackends.ResolveImageRoute(original, scan, false, false); }
        catch (InvalidOperationException) { rejected = true; }
        check(rejected, "1.0V 未拒绝不兼容的烧录器");
        rejected = false;
        try { GbaNorBackends.ResolveImageRoute(Policy(Mode.OfficialGbaSram), scan, true, false); }
        catch (ArgumentException) { rejected = true; }
        check(rejected, "只读策略不能解析为可写 NOR 后端");
        scan.Geometry.BufferWriteBytes = 0;
        check(GbaNorBackends.ResolveImageRoute(single, scan, true, false) == GbaWriteRoute.Legacy, "无缓冲仍应走原版流程");
        scan.Geometry.BufferWriteBytes = 64;
        var measured = scan.Geometry;
        scan.Geometry = new() { DeviceSizeBytes = 32 << 20, BufferWriteBytes = 64, IsCfiWindowBlank = true };
        check(GbaNorBackends.ResolveImageRoute(single, scan, true, false) == GbaWriteRoute.Legacy, "空 CFI 不得启用直接写入");
        scan.Geometry = measured;
        scan.IsChm1 = true;
        check(GbaNorBackends.ResolveImageRoute(single, scan, true, false) == GbaWriteRoute.Legacy &&
              GbaNorBackends.ResolveImageRoute(Policy(Mode.Chm1), scan, true, true) == GbaWriteRoute.Bucket &&
              GbaNorBackends.ResolveImageRoute(Policy(Mode.WaterLinkSram), scan, false, true) == GbaWriteRoute.WaterLink,
            "CHM1 分桶、非线性单卡或水线直通路由错误");
        check(Policy(Mode.BeggarFram).UsesOriginalWindow(true) && !Policy(Mode.BeggarNoBattery).UsesOriginalWindow(false) &&
            !Policy(Mode.Chm1).UsesOriginalWindow(true), "原版写窗只能用于普通 1.0G 和原版烧录器组合");
        check(Policy(Mode.WaterLinkMultiNor).Id != Policy(Mode.WaterLinkSram).Id, "多目标策略不能与单目标混用");
        var rtc = Policy(Mode.MbcxRtcEightMiB);
        check(!rtc.NeedsRtcSample(2 << 20, false) && rtc.NeedsRtcSample(4 << 20, false) &&
            !rtc.NeedsRtcSample(4 << 20, true) && !Policy(Mode.GbcSixteenInOne).NeedsRtcSample(32 << 20, false),
            "MBC30 寻址抽样条件改变");
        check(Policy(Mode.FcMbcx).Verification == BurnVerification.ChangedSectors &&
              Policy(Mode.SuperChis).Verification == BurnVerification.TocAndFirmware &&
              Policy(Mode.WaterLinkChdr).Verification == BurnVerification.DirectoryCopy,
            "专用提交校验不得作为通用 ROM 校验处理");

        using var stream = typeof(BurnPolicyCatalog).Assembly.GetManifestResourceStream("ChisFlashWaterClient.burn.policies.json")!;
        var source = JsonNode.Parse(stream)!;
        void Invalid(Action<JsonArray> mutate, string label)
        {
            var copy = source.DeepClone();
            mutate(copy["entries"]!.AsArray());
            using var buffer = new MemoryStream(Encoding.UTF8.GetBytes(copy.ToJsonString()));
            try { _ = BurnPolicyCatalog.Read(buffer, CartridgeCatalog.All); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException) { check(true, label); return; }
            check(false, label);
        }
        JsonNode ById(JsonArray records, string id) => records.Single(x => x!["id"]!.GetValue<string>() == id)!;
        Invalid(a => a.Add(a[0]!.DeepClone()), "重复主键");
        Invalid(a => { var extra = a[0]!.DeepClone(); extra["id"] = "other"; a.Add(extra); }, "重复默认绑定");
        Invalid(a => ById(a, "gba.single")["unknown"] = true, "未识别的属性");
        Invalid(a => a.Remove(ById(a, "gba.10v")), "缺少原版 1.0V 专用路径");
        Invalid(a => a.Remove(ById(a, "wl.chimera")), "缺少五路奇美拉策略");
        Invalid(a => a.Remove(ById(a, "session.mtp")), "缺少 MTP 会话");
        Invalid(a => ById(a, "gba.mask")["engine"] = "GbaSingle", "只读卡误配");
        Invalid(a => ById(a, "gb.rtc")["verification"] = "BankReadback", "错误校验方式");
        Invalid(a => ById(a, "wl.chimera")["cartridgeId"] = "missing", "不存在的卡型");
        Invalid(a => ById(a, "gb.free")["diff"] = "invalid", "未知差量模式");
        Invalid(a => ById(a, "gb.fixed5").AsObject().Remove("order"), "缺少提交顺序");
    }
}
