namespace ChisFlashWaterClient.Programmers;

internal static class ProgrammerModules
{
    internal static readonly UsbProgrammerId Ag32CommandUsbId = new("CAFE", "4001", "MI_00");
    internal static readonly GbFlashProgrammer GbFlash = new();
    internal static readonly GbXCartV13Programmer GbXCartV13 = new();
    internal static readonly GbXCartV14Programmer GbXCartV14 = new();
    private static readonly BeggarProgrammer Beggar = new();
    private static readonly CarbonateProgrammer Carbonate = new(flashGbxCompatibility: false);
    internal static readonly JoeyJrProgrammer JoeyJr = new();
    internal static readonly GbLinkProgrammer GbLink = new();
    private static readonly WaterLinkProgrammer WaterLink = new();
    private static readonly Dmg02Programmer Dmg02 = new();

    internal static IReadOnlyList<ProgrammerModule> Choices { get; } =
        [Beggar, Carbonate, JoeyJr, GbLink, WaterLink, GbFlash, GbXCartV13, GbXCartV14, Dmg02];

    // CHISBOY-DMG02 和碳酸钙按产品名识别，优先于使用相同 USB ID 的盖中盖。
    private static readonly ProgrammerModule[] Modules =
    [
        Dmg02, WaterLink, Carbonate, JoeyJr, GbLink, Beggar, GbFlash,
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
