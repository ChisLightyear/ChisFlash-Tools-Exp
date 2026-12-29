using BurnProfileMode = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient;

[Flags]
internal enum GbaRomPatch
{
    None = 0,
    Sram = 1 << 0,
    Rtc = 1 << 1,
    Waitcnt = 1 << 2,
    Flash = 1 << 3,
    Batteryless = 1 << 4,
    // 游戏内菜单补丁预留。补丁功能确定后再加入选项和执行入口。
}

internal sealed record GbaCartridgeProfile(
    BurnProfileMode Mode,
    ICartridgeNorStrategy Nor,
    GbaSaveMedium SaveMedium = GbaSaveMedium.Unknown,
    GbaClockKind Clock = GbaClockKind.Unknown,
    bool UsesMulticartSaveBattery = false,
    bool IsBatterylessMulticart = false,
    bool? DefaultWaitcntPatch = null)
{
    public bool IsSingleGame => Nor.IsSingleGame;

    public bool? DefaultSramPatch => SaveMedium switch
    {
        GbaSaveMedium.Sram or GbaSaveMedium.Fram or GbaSaveMedium.VirtualFram => true,
        GbaSaveMedium.Flash or GbaSaveMedium.VirtualFlash => false,
        _ => null,
    };

    public GbaRomPatch DefaultPatches =>
        (DefaultSramPatch == true ? GbaRomPatch.Sram : GbaRomPatch.None) |
        (Clock == GbaClockKind.None ? GbaRomPatch.Rtc : GbaRomPatch.None) |
        (DefaultWaitcntPatch == true ? GbaRomPatch.Waitcnt : GbaRomPatch.None) |
        (SaveMedium is GbaSaveMedium.Flash or GbaSaveMedium.VirtualFlash ? GbaRomPatch.Flash : GbaRomPatch.None) |
        (IsBatterylessMulticart ? GbaRomPatch.Batteryless : GbaRomPatch.None);
}

internal static class GbaCartridgeProfiles
{
    // 单卡属性和 ROM 访问能力与目录装配出的 NOR 策略共用同一份定义。
    private static readonly GbaCartridgeProfile[] Profiles = BuildFromCatalog();

    private static GbaCartridgeProfile[] BuildFromCatalog()
    {
        var list = new List<GbaCartridgeProfile>();
        foreach (var entry in CartridgeCatalog.All)
        {
            if (entry.Platform != CartridgePlatform.GBA || entry.LegacyMode is null) continue;
            if (!Enum.TryParse<BurnProfileMode>(entry.LegacyMode, out var mode))
                throw new InvalidOperationException($"Cartridge catalog entry {entry.Id} legacyMode cannot be mapped to BurnProfileMode: {entry.LegacyMode}");

            list.Add(new GbaCartridgeProfile(
                Mode: mode,
                Nor: CartridgeModuleResolver.Resolve(entry).Nor,
                SaveMedium: entry.SaveMedium,
                Clock: entry.Clock,
                UsesMulticartSaveBattery: entry.UsesMulticartSaveBattery,
                IsBatterylessMulticart: entry.IsBatterylessMulticart,
                DefaultWaitcntPatch: entry.DefaultWaitcntPatch));
        }
        return list.ToArray();
    }

    private static readonly Dictionary<BurnProfileMode, GbaCartridgeProfile> ByMode =
        Profiles.ToDictionary(profile => profile.Mode);

    public static GbaCartridgeProfile? Find(BurnProfileMode mode) => ByMode.GetValueOrDefault(mode);

    public static IEnumerable<GbaCartridgeProfile> WritableSingleGameProfiles =>
        Profiles.Where(profile => profile.IsSingleGame && !profile.Nor.IsReadOnly);
}
