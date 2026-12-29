using System.IO.Ports;
using ChisFlashWaterClient.Programmers;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed record DiscoveredProgrammer(string PortName, string DeviceId, ProgrammerModule? Module,
    string DisplayLabel, string? FirmwareBadge = null)
{
    internal ProgrammerRuntimeInfo? RuntimeInfo { get; init; }
}

internal interface ISerialHandshakeProbe
{
    bool CanProbe(ProgrammerPort port);
    ProgrammerPort Probe(ProgrammerPort port, Action<string>? log);
}

internal sealed class Ch340LkHandshakeProbe : ISerialHandshakeProbe
{
    internal delegate ProgrammerModule IdentifyPort(string name, out ProgrammerRuntimeInfo runtime);
    private readonly IdentifyPort identify;

    internal Ch340LkHandshakeProbe(IdentifyPort? identify = null) =>
        this.identify = identify ?? Ch340Programmer.Identify;

    public bool CanProbe(ProgrammerPort port) => Ch340Programmer.MatchesUsbId(port.DeviceId);

    public ProgrammerPort Probe(ProgrammerPort port, Action<string>? log)
    {
        var module = identify(port.PortName, out var runtime);
        return port with { Module = module, RuntimeInfo = runtime };
    }
}

internal sealed class CarbonateFirmwareProbe(Func<string, string?>? readVersion = null) : ISerialHandshakeProbe
{
    public bool CanProbe(ProgrammerPort port) => port.Module is CarbonateProgrammer;

    public ProgrammerPort Probe(ProgrammerPort port, Action<string>? log)
    {
        string? badge = (readVersion ?? CarbonateProgrammer.ReadFirmwareVersion)(port.PortName);
        if (string.IsNullOrWhiteSpace(badge))
        {
            log?.Invoke(LocalizedText.Tf("client", "carbonate_version_unknown", "", port.PortName));
            return port;
        }
        return port with { FirmwareBadge = badge };
    }
}

internal interface IProgrammerDiscoveryProvider
{
    IEnumerable<DiscoveredProgrammer> Discover(bool activeProbe, Action<string>? log);
}

internal sealed class SerialProgrammerDiscoveryProvider : IProgrammerDiscoveryProvider
{
    private readonly Func<IEnumerable<ProgrammerPort>> metadata;
    private readonly Func<IEnumerable<string>> fallback;
    private readonly IReadOnlyList<ISerialHandshakeProbe> probes;

    internal SerialProgrammerDiscoveryProvider(Func<IEnumerable<ProgrammerPort>>? metadata = null,
        Func<IEnumerable<string>>? fallback = null, IReadOnlyList<ISerialHandshakeProbe>? probes = null)
    {
        this.metadata = metadata ?? ProgrammerPorts.EnumerateMetadata;
        this.fallback = fallback ?? (() => OperatingSystem.IsWindows() ? SerialLinkFactory.GetPortNames() : []);
        this.probes = probes ?? [new Ch340LkHandshakeProbe(), new CarbonateFirmwareProbe()];
    }

    public IEnumerable<DiscoveredProgrammer> Discover(bool activeProbe, Action<string>? log)
    {
        // WMI 中途失败时保留已读元数据，并继续补齐系统串口。每个端口最多握手一次。
        var ports = new Dictionary<string, ProgrammerPort>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var port in metadata()) ports.TryAdd(port.PortName, port);
        }
        catch (Exception ex) { log?.Invoke(ex.Message); }
        try
        {
            foreach (string name in fallback()) ports.TryAdd(name, new(name, "", "", name));
        }
        catch (Exception ex) { log?.Invoke(ex.Message); }

        foreach (var item in ports.Values)
        {
            var port = item;
            if (activeProbe)
            {
                foreach (var probe in probes)
                {
                    try
                    {
                        if (probe.CanProbe(port)) port = probe.Probe(port, log);
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke(LocalizedText.Tf("client", "serial_probe_failed", "", port.PortName, ex.Message));
                    }
                }
            }
            string label = port.ProgrammerName ?? port.ProductName;
            string display = LocalizedText.Tf("value", "programmer_port_label", "",
                port.PortName, label, port.FirmwareBadge ?? "").Trim();
            yield return new(port.PortName, port.DeviceId, port.Module, display, port.FirmwareBadge)
            {
                RuntimeInfo = port.RuntimeInfo,
            };
        }
    }
}

internal sealed class Ch347ProgrammerDiscoveryProvider(
    Func<Action<string>?, IReadOnlyList<Ch347DeviceInfo>>? enumerate = null,
    Func<string, Action<string>?, ProgrammerModule?>? probe = null)
    : IProgrammerDiscoveryProvider
{
    public IEnumerable<DiscoveredProgrammer> Discover(bool activeProbe, Action<string>? log)
    {
        foreach (var device in (enumerate ?? Ch347DeviceDiscovery.EnumerateDevices)(log))
        {
            string portName = Ch347DeviceDiscovery.FormatPortName(device.Locator);
            ProgrammerModule? module = null;
            if (activeProbe)
            {
                if (!OperatingSystem.IsWindows() && device.IsHid)
                {
                    log?.Invoke(LocalizedText.T("mobile", "ch347_hid_unsupported",
                        "CH347 HID mode (Mode 2) is not yet supported on Android. Switch the CH347 to Vendor SPI mode (Mode 1)."));
                }
                else
                {
                    try
                    {
                        if (probe is not null)
                        {
                            module = probe(device.Locator, log);
                        }
                        else
                        {
                            using var spi = Ch347DeviceDiscovery.Open(device.Locator);
                            module = BaconFirmwareProbe.Identify(spi, log);
                        }
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke(LocalizedText.Tf("client", "serial_probe_failed", "", portName, ex.Message));
                    }
                }
            }

            string display = module is not null
                ? LocalizedText.Tf("value", "ch347_device_identified", "USB SPI · {0} ({1})", module.DisplayName(device.DeviceId), device.Locator)
                : LocalizedText.Tf("value", "ch347_device", "USB SPI · CH347 ({0})", device.Locator);
            yield return new(portName, device.DeviceId, module, display);
        }
    }
}

internal sealed class MtpProgrammerDiscoveryProvider(Func<IEnumerable<MtpDeviceInfo>>? enumerate = null)
    : IProgrammerDiscoveryProvider
{
    public IEnumerable<DiscoveredProgrammer> Discover(bool activeProbe, Action<string>? log)
    {
        foreach (var device in (enumerate ?? MtpDeviceDiscovery.EnumerateChimeraDevices)())
            yield return new("MTP::" + device.DeviceId, device.DeviceId, ProgrammerModules.WaterLinkMtp,
                LocalizedText.Tf("value", "mtp_device", "", device.FriendlyName), device.FirmwareVersion);
    }
}

internal sealed class ProgrammerDiscoveryPipeline
{
    private readonly IReadOnlyList<IProgrammerDiscoveryProvider> providers;

    internal ProgrammerDiscoveryPipeline(IReadOnlyList<IProgrammerDiscoveryProvider>? providers = null) =>
        this.providers = providers ?? [new SerialProgrammerDiscoveryProvider(), new Ch347ProgrammerDiscoveryProvider(), new MtpProgrammerDiscoveryProvider()];

    internal IReadOnlyList<DiscoveredProgrammer> Discover(bool activeProbe, string? lastPort, Action<string>? log = null)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var devices = new Dictionary<string, DiscoveredProgrammer>(comparer);
        foreach (var provider in providers)
        {
            try
            {
                foreach (var item in provider.Discover(activeProbe, log))
                {
                    if (!devices.TryGetValue(item.PortName, out var known) || known.Module is null && item.Module != null)
                        devices[item.PortName] = item;
                }
            }
            catch (Exception ex) { log?.Invoke(ex.Message); }
        }
        return devices.Values.OrderByDescending(d => d.Module is BeggarProgrammer)
            .ThenByDescending(d => comparer.Equals(d.PortName, lastPort))
            .ThenBy(d => d.PortName, comparer).ToArray();
    }
}
