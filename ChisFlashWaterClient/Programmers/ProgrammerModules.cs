namespace ChisFlashWaterClient.Programmers;

internal static class ProgrammerModules
{
    internal static readonly UsbProgrammerId Ag32CommandUsbId = new("CAFE", "4001", "MI_00");
    internal static readonly GbFlashProgrammer GbFlash = new();
    internal static readonly GbXCartV13Programmer GbXCartV13 = new();
    internal static readonly GbXCartV14Programmer GbXCartV14 = new();

    // 产品名更具体的碳酸钙原生模块先于共用 USB ID 的盖中盖。
    private static readonly ProgrammerModule[] Modules =
    [
        new Dmg02Programmer(),
        new WaterLinkProgrammer(),
        new CarbonateProgrammer(flashGbxCompatibility: false),
        new CarbonateProgrammer(flashGbxCompatibility: true),
        new BeggarProgrammer(),
        GbFlash,
    ];

    internal static ProgrammerModule? Resolve(string? pnpDeviceId, string? productName) =>
        Modules.FirstOrDefault(module => module.Matches(pnpDeviceId, productName));

    internal static GbXCartProgrammer? ResolveGbXCartBoard(byte board) =>
        GbXCartV13.MatchesBoard(board) ? GbXCartV13 : GbXCartV14.MatchesBoard(board) ? GbXCartV14 : null;

    internal static bool NeedsUsbProductName(string pnpDeviceId) =>
        Modules.Any(module => module.UsbProductIdentity?.Matches(pnpDeviceId) == true);

    internal static bool HasMatchingUsbProductParent(string pnpDeviceId, string? parentId) =>
        Modules.Any(module => module.UsbProductIdentity is { } identity &&
            identity.Matches(pnpDeviceId, ignoreInterface: true) && identity.Matches(parentId, ignoreInterface: true));
}
