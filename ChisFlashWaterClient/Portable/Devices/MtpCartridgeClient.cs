using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace ChisFlashWaterClient;

internal sealed record MtpDeviceInfo(string DeviceId, string FriendlyName, string Manufacturer, string Model, string? FirmwareVersion);
internal sealed record MtpStorageInfo(string StorageId, string Description, ulong TotalBytes, ulong FreeBytes);
internal sealed record MtpObjectInfo(string ObjectId, string FileName, ulong SizeBytes, bool IsFolder);

internal interface IMtpCartridgeClient : IDisposable
{
    MtpDeviceInfo DeviceInfo { get; }
    MtpStorageInfo GetStorageInfo();
    IReadOnlyList<MtpObjectInfo> ListRootObjects();
    byte[] ReadObject(string objectId, Action<int>? onBytesTransferred = null, CancellationToken ct = default);
    string WriteObject(string fileName, byte[] data, Action<int>? onBytesTransferred = null, CancellationToken ct = default);
    void RenameObject(string objectId, string newFileName);
    void DeleteObject(string objectId);
}

internal static class MtpDeviceDiscovery
{
    internal static Func<IReadOnlyList<MtpDeviceInfo>>? TestEnumerator { get; set; }
    internal static Func<string, IMtpCartridgeClient>? TestOpener { get; set; }
    internal static Func<IReadOnlyList<MtpDeviceInfo>>? CustomEnumerator { get; set; }
    internal static Func<string, IMtpCartridgeClient>? CustomOpener { get; set; }

    internal static bool Matches(MtpDeviceInfo d)
    {
        static bool Known(string s) => s.Contains("WaterLink", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("Chimera", StringComparison.OrdinalIgnoreCase);
        return d.DeviceId.Contains("VID_CAFE&PID_4020", StringComparison.OrdinalIgnoreCase) ||
            d.Manufacturer.Equals("Chis", StringComparison.OrdinalIgnoreCase) && (Known(d.Model) || Known(d.FriendlyName));
    }

    internal static IReadOnlyList<MtpDeviceInfo> EnumerateChimeraDevices()
    {
        if (TestEnumerator is { } enumerate) return enumerate().Where(Matches).ToArray();
        if (CustomEnumerator is { } customEnumerate) return customEnumerate().Where(Matches).ToArray();
        return OperatingSystem.IsWindows() ? WindowsWpdMtpClient.Discover() : [];
    }

    internal static IMtpCartridgeClient Open(string deviceId)
    {
        if (TestOpener is { } open) return open(deviceId);
        if (CustomOpener is { } customOpen) return customOpen(deviceId);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(MtpCartridgeSession.Text("mtp_windows"));
        return new WindowsWpdMtpClient(deviceId);
    }
}

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsWpdMtpClient : IMtpCartridgeClient
{
    private const int Chunk = 64 * 1024;
    private static Key ObjectKey(uint id) => new("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C", id);
    private static Key StorageKey(uint id) => new("01A3057A-74D6-4E80-BEA7-DC4C212CE50A", id);
    private static Key ClientKey(uint id) => new("204D9F0C-2292-4080-9F42-40664E70F859", id);
    private static Key DeviceKey(uint id) => new("26D4979A-E643-4626-9E2B-736DC0C92FDC", id);
    private static readonly Key Resource = new("E81E79BE-34F0-41BF-B53F-F1A06AE87842", 0);
    private static readonly Key Category = new("8F052D93-ABCA-4FC5-A5AC-B01DF4DBE598", 2);
    private static readonly Guid Storage = new("23F05BBC-15DE-4C2A-A55B-A9AF5CE412EF");
    private static readonly Guid Folder = new("27E2E392-A111-48E0-AB0C-E17705A05F85");
    private static readonly Guid GenericFile = new("0085E0A6-8D34-45D7-BC5C-447E59C73D48");
    private static readonly Guid Unspecified = new("30000000-AE6C-4804-98BA-C57B46965FE7");

    private static T Create<T>(string clsid) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(new(clsid), true)!)!;
    private static IValues Values() => Create<IValues>("0c15d503-d017-47ce-9016-7b3f978721cc");
    private static void Release(object? rcw)
    {
        if (rcw != null) Marshal.ReleaseComObject(rcw);
    }

    internal static IReadOnlyList<MtpDeviceInfo> Discover()
    {
        var manager = Create<IManager>("0af10cec-2ecd-4b92-9581-34f6ae0637f3");
        IntPtr[] ids = [];
        var result = new List<MtpDeviceInfo>();
        try
        {
            uint count = 0;
            manager.GetDevices(null, ref count);
            if (count == 0) return result;
            ids = new IntPtr[count];
            manager.GetDevices(ids, ref count);
            foreach (var ptr in ids)
            {
                if (Marshal.PtrToStringUni(ptr) is not { Length: > 0 } id) continue;
                string Field(GetText read)
                {
                    uint length = 0;
                    if (read(id, IntPtr.Zero, ref length) < 0 || length == 0) return "";
                    var buf = Marshal.AllocCoTaskMem(checked((int)length * 2));
                    try { return read(id, buf, ref length) >= 0 ? Marshal.PtrToStringUni(buf) ?? "" : ""; }
                    finally { Marshal.FreeCoTaskMem(buf); }
                }
                string name = Field(manager.FriendlyName);
                string model = Field(manager.Description);
                var info = new MtpDeviceInfo(id, name, Field(manager.Manufacturer), model, null);
                if (MtpDeviceDiscovery.Matches(info))
                    result.Add(info with { FriendlyName = name.Length > 0 ? name : model.Length > 0 ? model : "WaterLink" });
                else if (info.Manufacturer.Equals("Chis", StringComparison.OrdinalIgnoreCase))
                {
                    // 管理器的描述有时只有通用驱动名称，此时从设备属性取型号。
                    try
                    {
                        using var client = new WindowsWpdMtpClient(id);
                        var detailed = client.DeviceInfo with { Manufacturer = info.Manufacturer };
                        if (MtpDeviceDiscovery.Matches(detailed)) result.Add(detailed);
                    }
                    catch (COMException) { continue; }
                }
            }
            return result;
        }
        finally
        {
            foreach (var ptr in ids) Marshal.FreeCoTaskMem(ptr);
            Release(manager);
        }
    }

    private delegate int GetText(string device, IntPtr buffer, ref uint chars);
    private readonly IDevice device = Create<IDevice>("f7c0039a-4762-488a-b4b3-760ef9a1ba9b");
    private readonly IContent content;
    private readonly IProperties properties;
    private string? storageId;
    private bool disposed;
    public MtpDeviceInfo DeviceInfo { get; }

    internal WindowsWpdMtpClient(string id)
    {
        try
        {
            var options = Values();
            try
            {
                options.SetString(ClientKey(2), "ChisFlash.Desktop");
                options.SetUInt(ClientKey(3), 1);
                options.SetUInt(ClientKey(4), 0);
                options.SetUInt(ClientKey(5), 0);
                device.Open(id, options);
            }
            finally { Release(options); }
            device.Content(out content);
            content.Properties(out properties);
            DeviceInfo = Inspect("DEVICE", v => new MtpDeviceInfo(id, Field(v, DeviceKey(12)) ?? Field(v, DeviceKey(8)) ?? "",
                Field(v, DeviceKey(7)) ?? "", Field(v, DeviceKey(8)) ?? "", Field(v, DeviceKey(3))));
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Release(properties);
        Release(content);
        try { device.Close(); }
        catch (COMException) { }
        finally { Release(device); }
    }

    private static string? Field(IValues v, Key key) => v.GetString(key, out var value) >= 0 ? value : null;

    private T Inspect<T>(string id, Func<IValues, T> read)
    {
        properties.GetValues(id, IntPtr.Zero, out var values);
        try { return read(values); }
        finally { Release(values); }
    }

    private IEnumerable<string> Children(string parent)
    {
        content.EnumObjects(0, parent, IntPtr.Zero, out var items);
        try
        {
            while (true)
            {
                Marshal.ThrowExceptionForHR(items.Next(1, out var ptr, out uint fetched));
                if (fetched == 0) yield break;
                string? id;
                try { id = Marshal.PtrToStringUni(ptr); }
                finally { Marshal.FreeCoTaskMem(ptr); }
                if (id != null) yield return id;
            }
        }
        finally { Release(items); }
    }

    private string StorageId => storageId ??= Children("DEVICE").FirstOrDefault(id =>
        Inspect(id, v => v.GetGuid(Category, out var category) >= 0 && category == Storage))
        ?? throw new IOException(MtpCartridgeSession.Text("mtp_storage"));

    public MtpStorageInfo GetStorageInfo() => Inspect(StorageId, v =>
    {
        if (v.GetULong(StorageKey(4), out var total) < 0) total = 0;
        if (v.GetULong(StorageKey(5), out var free) < 0) free = 0;
        return new MtpStorageInfo(StorageId, Field(v, StorageKey(7)) ?? "NOR", total, free);
    });

    public IReadOnlyList<MtpObjectInfo> ListRootObjects() => Children(StorageId).Select(id => Inspect(id, v =>
    {
        bool folder = v.GetGuid(ObjectKey(7), out var type) >= 0 && type == Folder;
        ulong size = 0;
        if (!folder && v.GetULong(ObjectKey(11), out size) < 0) size = 0;
        return new MtpObjectInfo(id, Field(v, ObjectKey(12)) ?? Field(v, ObjectKey(4)) ?? "", size, folder);
    })).ToArray();

    public byte[] ReadObject(string objectId, Action<int>? onBytesTransferred = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        content.Transfer(out var resources);
        try
        {
            resources.GetStream(objectId, Resource, 0, out _, out var stream);
            try
            {
                using var output = new MemoryStream();
                var buffer = new byte[Chunk];
                var count = Marshal.AllocCoTaskMem(4);
                try
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        stream.Read(buffer, Chunk, count);
                        int n = Marshal.ReadInt32(count);
                        if (n == 0) return output.ToArray();
                        output.Write(buffer, 0, n);
                        onBytesTransferred?.Invoke(n);
                    }
                }
                finally { Marshal.FreeCoTaskMem(count); }
            }
            finally { Release(stream); }
        }
        finally { Release(resources); }
    }

    public string WriteObject(string fileName, byte[] data, Action<int>? onBytesTransferred = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var v = Values();
        try
        {
            v.SetString(ObjectKey(3), StorageId);
            v.SetString(ObjectKey(4), Path.GetFileNameWithoutExtension(fileName));
            v.SetString(ObjectKey(12), fileName);
            v.SetULong(ObjectKey(11), (ulong)data.Length);
            v.SetGuid(ObjectKey(7), GenericFile);
            v.SetGuid(ObjectKey(6), Unspecified);
            content.CreateObjectWithPropertiesAndData(v, out var stream, out _, IntPtr.Zero);
            bool committed = false;
            try
            {
                var count = Marshal.AllocCoTaskMem(4);
                try
                {
                    var buffer = new byte[Chunk];
                    for (int pos = 0; pos < data.Length;)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = Math.Min(Chunk, data.Length - pos);
                        Buffer.BlockCopy(data, pos, buffer, 0, n);
                        stream.Write(buffer, n, count);
                        if (Marshal.ReadInt32(count) != n) throw new IOException(MtpCartridgeSession.Text("mtp_short"));
                        pos += n;
                        onBytesTransferred?.Invoke(n);
                    }
                }
                finally { Marshal.FreeCoTaskMem(count); }
                ct.ThrowIfCancellationRequested();
                stream.Commit(0);
                committed = true;
                ((IDataStream)stream).GetObjectID(out var id);
                return id;
            }
            catch
            {
                if (!committed)
                    try { ((IDataStream)stream).Cancel(); } catch (COMException) { }
                throw;
            }
            finally { Release(stream); }
        }
        finally { Release(v); }
    }

    public void RenameObject(string objectId, string newFileName)
    {
        var v = Values();
        try
        {
            var key = ObjectKey(12);
            v.SetString(key, newFileName);
            properties.SetValues(objectId, v, out var results);
            try
            {
                results.GetError(key, out int hr);
                Marshal.ThrowExceptionForHR(hr);
            }
            finally { Release(results); }
        }
        finally { Release(v); }
    }

    public void DeleteObject(string objectId)
    {
        var ids = Create<IVariants>("08a99e2f-6d6d-4b80-af5a-baf2bcbe4cb9");
        try
        {
            var id = new Variant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(objectId) };
            try { ids.Add(id); }
            finally { Marshal.FreeCoTaskMem(id.Pointer); }
            int hr = content.Delete(0, ids, out var results);
            try
            {
                Marshal.ThrowExceptionForHR(hr);
                if (hr != 0) throw new IOException(MtpCartridgeSession.Text("mtp_delete"));
            }
            finally { Release(results); }
        }
        finally { Release(ids); }
    }
}