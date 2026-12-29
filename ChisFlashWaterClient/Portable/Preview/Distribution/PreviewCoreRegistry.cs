using ChisFlash.Preview.Libretro;

namespace ChisFlash.Preview.Distribution;

public sealed class LibretroCoreProvider : IPreviewCoreProvider
{
    private readonly CoreInstaller _installer;
    private readonly Func<string?>? _mirrorUrlProvider;

    public string ProviderId => CoreCatalog.LibretroProviderId;
    public string DisplayName => "Libretro";

    public LibretroCoreProvider(CoreInstaller installer, Func<string?>? mirrorUrlProvider = null)
    {
        _installer = installer;
        _mirrorUrlProvider = mirrorUrlProvider;
    }

    public IReadOnlyList<PreviewCoreDescriptor> DiscoverCores(PreviewPlatform platform)
        => _installer.DiscoverInstalledCores(platform, mirrorBaseUrl: _mirrorUrlProvider?.Invoke());

    public IPreviewEmulatorCore CreateCore(PreviewCoreDescriptor descriptor)
        => new LibretroCore(descriptor);
}

public sealed class PreviewCoreRegistry
{
    private readonly List<IPreviewCoreProvider> _providers = [];

    public CoreInstaller Installer { get; }

    public PreviewCoreRegistry(CoreInstaller? installer = null, Func<string?>? mirrorUrlProvider = null)
    {
        Installer = installer ?? new CoreInstaller();
        _providers.Add(new LibretroCoreProvider(Installer, mirrorUrlProvider));
    }

    public void RegisterProvider(IPreviewCoreProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers.RemoveAll(p => string.Equals(p.ProviderId, provider.ProviderId, StringComparison.OrdinalIgnoreCase));
        _providers.Add(provider);
    }

    public IReadOnlyList<PreviewCoreDescriptor> DiscoverCores(PreviewPlatform platform)
    {
        var all = new List<PreviewCoreDescriptor>();
        foreach (var provider in _providers)
            all.AddRange(provider.DiscoverCores(platform));
        return all;
    }

    public PreviewCoreDescriptor? ResolvePreferredCore(PreviewPlatform platform, string? preferredCoreId)
    {
        var cores = DiscoverCores(platform);
        if (!string.IsNullOrWhiteSpace(preferredCoreId))
        {
            var matched = cores.FirstOrDefault(c => c.IsInstalled && string.Equals(c.Id, preferredCoreId, StringComparison.OrdinalIgnoreCase));
            if (matched is not null) return matched;
        }
        return cores.FirstOrDefault(c => c.IsInstalled && c.IsRecommended)
            ?? cores.FirstOrDefault(c => c.IsInstalled)
            ?? cores.FirstOrDefault(c => c.IsRecommended)
            ?? cores.FirstOrDefault();
    }

    public IPreviewEmulatorCore CreateCore(PreviewCoreDescriptor descriptor)
    {
        var provider = _providers.FirstOrDefault(p => string.Equals(p.ProviderId, descriptor.ProviderId, StringComparison.OrdinalIgnoreCase))
            ?? throw new NotSupportedException($"Unregistered core provider: {descriptor.ProviderId}");
        return provider.CreateCore(descriptor);
    }
}
