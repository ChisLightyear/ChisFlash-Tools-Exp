using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChisFlashWaterClient;

internal enum BurnEngine
{
    ReadOnly, GbaSingle, LegacyGba, GbaMulticart, GbcFree, GbcFixed, GbcRtc,
    Chdr, SuperChis, Vfhram, Mix, Mtp, FlashGbx,
}

internal enum BurnDiff { None, Backend, Dedicated }
internal enum BurnVerification
{
    None, OptionalNor, OptionalFlashGbx, RtcAddressSample, ChangedSectors, DirectoryCopy,
    TocAndFirmware, ObjectResponse, BankReadback,
}

// 产品目录只描述布局及要求。这里记录上位机的实际路径，硬件参数在执行时解析。
internal sealed record BurnPolicy(
    string Id, CartridgePlatform? Platform, CartridgeWriteStrategy? Layout, BurnEngine Engine,
    string Addressing, string Allocation, string Erase, string Program, string Order,
    BurnDiff Diff, BurnVerification Verification, string Finish, string Targets, string Preserve,
    string? CartridgeId = null)
{
    internal bool UsesOriginalWindow(bool originalProgrammer) =>
        Layout == CartridgeWriteStrategy.LegacyBucket4M && originalProgrammer;

    internal bool NeedsRtcSample(int sourceBytes, bool gbLink) =>
        Verification == BurnVerification.RtcAddressSample && sourceBytes > 0x200000 && !gbLink;

    // 目录承诺和实际写入路径分开报告。协议 ACK、目录回读、抽样都不代表逐 bank 校验。
    internal bool HasVerificationGap(CartridgeVerifyPolicy requested) =>
        requested == CartridgeVerifyPolicy.BankReadback && Verification != BurnVerification.BankReadback;
}

internal sealed class BurnPolicyCatalog
{
    private const string ResourceName = "ChisFlashWaterClient.burn.policies.json";
    private sealed record Document(int SchemaVersion, BurnPolicy[] Entries);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    private readonly Dictionary<(CartridgePlatform, CartridgeWriteStrategy), BurnPolicy> defaults = [];
    private readonly Dictionary<string, BurnPolicy> overrides = new(StringComparer.Ordinal);
    private readonly Dictionary<BurnEngine, BurnPolicy> sessions = [];

    internal static BurnPolicyCatalog Current { get; } = Load();
    internal IReadOnlyList<BurnPolicy> All { get; }
    internal IReadOnlyList<string> VerificationGaps { get; }

    private static BurnPolicyCatalog Load()
    {
        using var stream = typeof(BurnPolicyCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"Missing resource: {ResourceName}");
        return Read(stream, CartridgeCatalog.All);
    }

    internal static BurnPolicyCatalog Read(Stream stream, IReadOnlyList<CartridgeCatalog.Entry> cards)
    {
        var doc = JsonSerializer.Deserialize<Document>(stream, Options);
        if (doc is not { SchemaVersion: 1, Entries.Length: > 0 })
            throw new InvalidDataException("Invalid burn policy schema or empty catalog.");
        return new(doc.Entries, cards);
    }

    private BurnPolicyCatalog(BurnPolicy[] entries, IReadOnlyList<CartridgeCatalog.Entry> cards)
    {
        All = Array.AsReadOnly(entries);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in entries)
        {
            if (p is null || string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id))
                throw new InvalidDataException($"Missing or duplicate burn policy ID: {p?.Id}");
            if (!Enum.IsDefined(p.Engine) || !Enum.IsDefined(p.Diff) || !Enum.IsDefined(p.Verification))
                throw new InvalidDataException($"Unknown burn policy option: {p.Id}");
            if (new[] { p.Addressing, p.Allocation, p.Erase, p.Program, p.Order, p.Finish, p.Targets, p.Preserve }
                .Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException($"Incomplete burn policy: {p.Id}");

            if (p.Engine is BurnEngine.Mtp or BurnEngine.FlashGbx)
            {
                if (p.Platform != null || p.Layout != null || p.CartridgeId != null || !sessions.TryAdd(p.Engine, p))
                    throw new InvalidDataException($"Invalid session policy: {p.Id}");
            }
            else
            {
                if (p.Platform is not { } platform || p.Layout is not { } layout ||
                    (p.CartridgeId is { } id
                        ? !overrides.TryAdd(id, p) || !cards.Any(c => c.Id == id && c.Platform == platform && c.WriteStrategy == layout)
                        : !defaults.TryAdd((platform, layout), p)))
                    throw new InvalidDataException($"Invalid or ambiguous cartridge binding: {p.Id}");
            }
            ValidateExecution(p);
        }
        _ = ForSession(BurnEngine.Mtp);
        _ = ForSession(BurnEngine.FlashGbx);
        var boundIds = cards.Select(c => ForCard(c).Id).Concat(sessions.Values.Select(p => p.Id));
        if (!ids.SetEquals(boundIds)) throw new InvalidDataException("Unreferenced burn policy.");
        VerificationGaps = Array.AsReadOnly(cards.Where(card => ForCard(card).HasVerificationGap(card.VerifyPolicy))
            .Select(card => card.Id).ToArray());
    }

    // 防止目录误配把只读卡或专用协议交给普通 NOR 引擎。
    private static void ValidateExecution(BurnPolicy p)
    {
        var expected = (p.Platform, p.Layout) switch
        {
            (null, null) when p.Engine is BurnEngine.Mtp or BurnEngine.FlashGbx => p.Engine,
            (CartridgePlatform.GBA or CartridgePlatform.GB_GBC, CartridgeWriteStrategy.ReadOnlyMaskRom) => BurnEngine.ReadOnly,
            (CartridgePlatform.GBA, CartridgeWriteStrategy.SingleAtZero) when p.CartridgeId == "chisflash.1.0v" => BurnEngine.LegacyGba,
            (CartridgePlatform.GBA, CartridgeWriteStrategy.SingleAtZero) => BurnEngine.GbaSingle,
            (CartridgePlatform.GBA, CartridgeWriteStrategy.LegacyBucket4M or CartridgeWriteStrategy.Chm1Fragment or CartridgeWriteStrategy.WlmiV2) => BurnEngine.GbaMulticart,
            (CartridgePlatform.GBA, CartridgeWriteStrategy.ChdrV2) => BurnEngine.Chdr,
            (CartridgePlatform.GBA, CartridgeWriteStrategy.SuperChisNor) => BurnEngine.SuperChis,
            (CartridgePlatform.GB_GBC, CartridgeWriteStrategy.CustomDevice) => BurnEngine.Vfhram,
            (CartridgePlatform.GB_GBC, CartridgeWriteStrategy.SingleAtZero) => BurnEngine.GbcRtc,
            (CartridgePlatform.GB_GBC, CartridgeWriteStrategy.FixedSlots5 or CartridgeWriteStrategy.FixedSlots16) => BurnEngine.GbcFixed,
            (CartridgePlatform.GB_GBC, CartridgeWriteStrategy.MulticartMenu) => BurnEngine.GbcFree,
            (CartridgePlatform.MIX, CartridgeWriteStrategy.MixV2) => BurnEngine.Mix,
            _ => throw new InvalidDataException($"Unsupported layout: {p.Id}"),
        };
        var behavior = expected switch
        {
            BurnEngine.GbaSingle or BurnEngine.GbaMulticart => (BurnDiff.Backend, BurnVerification.OptionalNor),
            BurnEngine.GbcFree => (BurnDiff.Dedicated, BurnVerification.None),
            BurnEngine.GbcRtc => (BurnDiff.None, BurnVerification.RtcAddressSample),
            BurnEngine.Chdr => (BurnDiff.None, BurnVerification.DirectoryCopy),
            BurnEngine.Mix => (BurnDiff.Dedicated, BurnVerification.ChangedSectors),
            BurnEngine.SuperChis => (BurnDiff.None, BurnVerification.TocAndFirmware),
            BurnEngine.Mtp => (BurnDiff.None, BurnVerification.ObjectResponse),
            BurnEngine.FlashGbx => (BurnDiff.None, BurnVerification.OptionalFlashGbx),
            _ => (BurnDiff.None, BurnVerification.None),
        };
        if (expected != p.Engine || behavior != (p.Diff, p.Verification))
            throw new InvalidDataException($"Incompatible burn engine or options: {p.Id}");
    }

    internal BurnPolicy ForSession(BurnEngine engine) =>
        sessions.TryGetValue(engine, out var policy) ? policy :
            throw new InvalidDataException($"Unknown burn session: {engine}");

    internal BurnPolicy ForCard(CartridgeCatalog.Entry card)
    {
        if (overrides.TryGetValue(card.Id, out var specific) &&
            specific.Platform == card.Platform && specific.Layout == card.WriteStrategy)
            return specific;
        if (card.LegacyMode != "ChisFlash10" && card.Topology != CartridgeTopology.WaterLinkMultiNor &&
            defaults.TryGetValue((card.Platform, card.WriteStrategy), out var policy))
            return policy;
        throw new InvalidDataException($"No burn policy for {card.Id} ({card.Platform}/{card.WriteStrategy})");
    }
}
