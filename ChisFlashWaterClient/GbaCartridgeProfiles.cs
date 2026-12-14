using BurnProfileMode = ChisFlashWaterClient.Form1.BurnProfileMode;

namespace ChisFlashWaterClient;

internal enum GbaSaveMedium
{
    Unknown,
    Sram,
    Fram,
    Flash,
    VirtualFram,
    VirtualFlash,
}

internal enum GbaClockKind
{
    Unknown,
    None,
    RealTime,
    Virtual,
}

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
    bool IsSingleGame,
    GbaSaveMedium SaveMedium = GbaSaveMedium.Unknown,
    GbaClockKind Clock = GbaClockKind.Unknown,
    bool UsesMulticartSaveBattery = false,
    bool IsBatterylessMulticart = false,
    bool? DefaultWaitcntPatch = null)
{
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
    // 卡型描述决定默认选择。补丁是否适用于当前 ROM 由各补丁服务识别。
    // 未指定默认项的卡型继续沿用现有工作区设置。
    private static readonly GbaCartridgeProfile[] Profiles =
    [
        new(BurnProfileMode.GbaSingle, IsSingleGame: true),
        new(BurnProfileMode.ChisFlashFram10, IsSingleGame: true, GbaSaveMedium.Fram),
        new(BurnProfileMode.ChisFlashFlash11, IsSingleGame: true, GbaSaveMedium.Flash, GbaClockKind.None),
        new(BurnProfileMode.ChisFlashFlash11Rtc, IsSingleGame: true, GbaSaveMedium.Flash, GbaClockKind.RealTime),
        new(BurnProfileMode.ChisFlashFram12, IsSingleGame: true, GbaSaveMedium.Fram),
        new(BurnProfileMode.ChisFlash10, IsSingleGame: true, GbaSaveMedium.Sram, GbaClockKind.None,
            DefaultWaitcntPatch: false),
        new(BurnProfileMode.ChisFlash11VRealClock, IsSingleGame: true, GbaSaveMedium.VirtualFlash, GbaClockKind.RealTime),
        new(BurnProfileMode.ChisFlash11VVirtualClock, IsSingleGame: true, GbaSaveMedium.VirtualFlash, GbaClockKind.Virtual),
        new(BurnProfileMode.ChisFlash12V, IsSingleGame: true, GbaSaveMedium.VirtualFram),
        new(BurnProfileMode.BeggarNoBattery, IsSingleGame: false, IsBatterylessMulticart: true),
        new(BurnProfileMode.BeggarFram, IsSingleGame: false, UsesMulticartSaveBattery: true),
        new(BurnProfileMode.BeggarWithBattery, IsSingleGame: false, UsesMulticartSaveBattery: true),
        new(BurnProfileMode.Chm1, IsSingleGame: false, UsesMulticartSaveBattery: true),
        new(BurnProfileMode.Chm1NoBattery, IsSingleGame: false, IsBatterylessMulticart: true),
        new(BurnProfileMode.WaterLinkSram, IsSingleGame: false, GbaSaveMedium.Sram),
        new(BurnProfileMode.WaterLinkMultiNor, IsSingleGame: false),
    ];

    private static readonly Dictionary<BurnProfileMode, GbaCartridgeProfile> ByMode =
        Profiles.ToDictionary(profile => profile.Mode);

    public static GbaCartridgeProfile? Find(BurnProfileMode mode) => ByMode.GetValueOrDefault(mode);

    public static IEnumerable<GbaCartridgeProfile> SingleGameProfiles => Profiles.Where(profile => profile.IsSingleGame);
}
