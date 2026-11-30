namespace ChisFlashWaterClient;

internal enum RomTitlePlatform
{
    Gba,
    GbGbc,
    Other,
}

internal enum RomTitleLayout
{
    Single,
    FreeMulticart,
    FixedMulticart,
    Other,
}

internal enum RomTitleStorage
{
    Workspace,
    MenuDirectory,
    RomHeader,
}

internal readonly record struct RomTitlePolicy(RomTitlePlatform Platform, RomTitleLayout Layout, RomTitleStorage Storage)
{
    internal static RomTitlePolicy ForWorkspaceGame(RomTitlePlatform platform, RomTitleLayout layout)
    {
        RomTitleStorage storage = (platform, layout) switch
        {
            (RomTitlePlatform.Gba or RomTitlePlatform.GbGbc, RomTitleLayout.FreeMulticart) => RomTitleStorage.MenuDirectory,
            (RomTitlePlatform.Gba or RomTitlePlatform.GbGbc, RomTitleLayout.Single) => RomTitleStorage.RomHeader,
            _ => RomTitleStorage.Workspace,
        };
        return new(platform, layout, storage);
    }

    internal static RomTitlePolicy ForFixedSlotGame(bool hasMenu) =>
        new(RomTitlePlatform.GbGbc, hasMenu ? RomTitleLayout.FixedMulticart : RomTitleLayout.Single, RomTitleStorage.RomHeader);

    internal static RomTitlePolicy ForRomHeader(RomTitlePlatform platform, RomTitleLayout layout) =>
        new(platform, layout, RomTitleStorage.RomHeader);
}
