using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

[SupportedOSPlatform("windows")]
internal static class WindowsCh347Dll
{
    private const uint MaxDeviceSlots = 16;
    private const int DefaultTimeoutMs = 2000;
    private const int MaxAutoCsPacketBytes = 4096;
    private const int ManualCsChunkBytes = 2048;

    private static readonly object LoadLock = new();
    private static readonly object EnumLock = new();
    private static readonly Dictionary<string, (string DevicePath, string DeviceId)> KnownDevices =
        new(StringComparer.OrdinalIgnoreCase);
    private static NativeApi? cachedApi;
    private static bool missingDllLogged;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct NativeSpiConfig
    {
        public byte Mode;
        public byte Clock;
        public byte ByteOrder;
        public ushort SpiWriteReadInterval;
        public byte SpiOutDefaultData;
        public uint ChipSelect;
        public byte Cs1Polarity;
        public byte Cs2Polarity;
        public ushort IsAutoDeactiveCs;
        public ushort ActiveDelay;
        public uint DelayDeactive;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    private struct NativeDeviceInfo
    {
        public byte Index;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 260)]
        public byte[] DevicePath;
        public byte UsbClass;
        public byte FuncType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string DeviceId;
        public byte ChipMode;
        public IntPtr DevHandle;
        public ushort BulkOutEndpMaxSize;
        public ushort BulkInEndpMaxSize;
        public byte UsbSpeedType;
        public byte Ch347IfNum;
        public byte DataUpEndp;
        public byte DataDnEndp;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ProductString;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ManufacturerString;
        public uint WriteTimeout;
        public uint ReadTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string FuncDescStr;
        public byte FirmwareVer;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr OpenDeviceDelegate(uint index);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool CloseDeviceDelegate(uint index);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool GetDeviceInfoDelegate(uint index, out NativeDeviceInfo info);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool SetTimeoutDelegate(uint index, uint writeTimeoutMs, uint readTimeoutMs);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool SpiInitDelegate(uint index, ref NativeSpiConfig cfg);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool SpiSetChipSelectDelegate(
        uint index,
        ushort enableSelect,
        ushort chipSelect,
        uint isAutoDeactiveCs,
        uint activeDelay,
        uint delayDeactive);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool SpiWriteReadDelegate(
        uint index,
        uint chipSelect,
        uint length,
        [In, Out] byte[] ioBuffer);

    private sealed class NativeApi(IntPtr handle)
    {
        public IntPtr Handle { get; } = handle;
        public OpenDeviceDelegate OpenDevice { get; } = Bind<OpenDeviceDelegate>(handle, "CH347OpenDevice");
        public CloseDeviceDelegate CloseDevice { get; } = Bind<CloseDeviceDelegate>(handle, "CH347CloseDevice");
        public GetDeviceInfoDelegate GetDeviceInfo { get; } = Bind<GetDeviceInfoDelegate>(handle, "CH347GetDeviceInfor");
        public SetTimeoutDelegate SetTimeout { get; } = Bind<SetTimeoutDelegate>(handle, "CH347SetTimeout");
        public SpiInitDelegate SpiInit { get; } = Bind<SpiInitDelegate>(handle, "CH347SPI_Init");
        public SpiSetChipSelectDelegate SpiSetChipSelect { get; } = Bind<SpiSetChipSelectDelegate>(handle, "CH347SPI_SetChipSelect");
        public SpiWriteReadDelegate SpiWriteRead { get; } = Bind<SpiWriteReadDelegate>(handle, "CH347SPI_WriteRead");

        private static T Bind<T>(IntPtr module, string exportName) where T : Delegate
        {
            if (!NativeLibrary.TryGetExport(module, exportName, out IntPtr proc))
                throw new EntryPointNotFoundException($"Missing export {exportName} in CH347 DLL.");
            return Marshal.GetDelegateForFunctionPointer<T>(proc);
        }
    }

    private static string DllFileName => Environment.Is64BitProcess ? "CH347DLLA64.DLL" : "CH347DLL.DLL";

    private static NativeApi? TryLoadApi(Action<string>? log)
    {
        lock (LoadLock)
        {
            if (cachedApi is not null) return cachedApi;

            string fileName = DllFileName;
            string rid = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.X86 => "win-x86",
                Architecture.Arm64 => "win-arm64",
                _ => "win-x64",
            };

            string[] candidates =
            [
                Path.Combine(AppContext.BaseDirectory, fileName),
                Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", fileName),
                fileName,
            ];

            foreach (string candidate in candidates)
            {
                if (NativeLibrary.TryLoad(candidate, out IntPtr handle))
                {
                    try
                    {
                        cachedApi = new NativeApi(handle);
                        return cachedApi;
                    }
                    catch
                    {
                        NativeLibrary.Free(handle);
                        throw;
                    }
                }
            }

            if (!missingDllLogged && HasCh347PnpDevice())
            {
                missingDllLogged = true;
                if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                {
                    log?.Invoke(LocalizedText.T("client", "ch347_arm64_unsupported",
                        "Detected CH347 USB hardware, but a native Windows ARM64 CH347 driver DLL is not bundled yet. Do not copy the x64 DLL into an ARM64 package."));
                }
                else
                {
                    log?.Invoke(LocalizedText.Tf("client", "ch347_dll_missing",
                        "Detected CH347 USB hardware, but {0} could not be loaded. Place {0} next to the executable to use Bacon programmers.",
                        fileName));
                }
            }
            return null;
        }
    }

    private static bool HasCh347PnpDevice()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_1A86&PID_55D%'");
            using var devices = searcher.Get();
            foreach (ManagementObject device in devices)
            {
                using (device)
                {
                    string id = device["PNPDeviceID"]?.ToString() ?? "";
                    if (id.Contains("PID_55DB", StringComparison.OrdinalIgnoreCase) ||
                        id.Contains("PID_55DC", StringComparison.OrdinalIgnoreCase) ||
                        id.Contains("PID_55DD", StringComparison.OrdinalIgnoreCase) ||
                        id.Contains("PID_55DE", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private static readonly Dictionary<uint, (Ch347DeviceInfo Info, string DevicePath)> ActiveDevices = new();

    private static bool IsSpiCapable(in NativeDeviceInfo info) =>
        info.ChipMode is 1 or 2 or 4 &&
        (info.FuncType is 1 or 3 || info.ChipMode == 2);

    internal static IReadOnlyList<Ch347DeviceInfo> Enumerate(Action<string>? log)
    {
        NativeApi? api = TryLoadApi(log);
        if (api is null) return [];

        var result = new List<Ch347DeviceInfo>();
        lock (EnumLock)
        {
            KnownDevices.Clear();
            for (uint i = 0; i < MaxDeviceSlots; i++)
            {
                if (ActiveDevices.TryGetValue(i, out var active))
                {
                    KnownDevices[active.Info.Locator] = (active.DevicePath, active.Info.DeviceId);
                    result.Add(active.Info);
                    continue;
                }
                IntPtr handle = api.OpenDevice(i);
                if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
                    continue;
                try
                {
                    if (!api.GetDeviceInfo(i, out NativeDeviceInfo info))
                        continue;
                    if (!IsSpiCapable(in info))
                        continue;

                    string locator = i.ToString();
                    string deviceId = (info.DeviceId ?? string.Empty).Trim();
                    string devicePath = ReadDevicePath(info.DevicePath);
                    KnownDevices[locator] = (devicePath, deviceId);

                    result.Add(new Ch347DeviceInfo(
                        Locator: locator,
                        DeviceId: deviceId,
                        ProductName: (info.ProductString ?? string.Empty).Trim(),
                        ChipMode: info.ChipMode,
                        FuncType: info.FuncType,
                        IsHid: info.UsbClass == 2));
                }
                finally
                {
                    try { api.CloseDevice(i); } catch { }
                }
            }
        }
        return result;
    }

    private static string ReadDevicePath(byte[]? raw)
    {
        if (raw is null || raw.Length == 0) return string.Empty;
        int len = Array.IndexOf(raw, (byte)0);
        if (len < 0) len = raw.Length;
        return System.Text.Encoding.ASCII.GetString(raw, 0, len).Trim();
    }

    private static bool MatchesIdentity(in NativeDeviceInfo info, string expectedPath, string expectedId)
    {
        if (!string.IsNullOrEmpty(expectedPath))
            return string.Equals(ReadDevicePath(info.DevicePath), expectedPath, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(expectedId))
            return string.Equals((info.DeviceId ?? string.Empty).Trim(), expectedId, StringComparison.OrdinalIgnoreCase);
        return true;
    }

    internal static ICh347SpiDevice Open(string locator)
    {
        if (!uint.TryParse(locator, out uint index))
            throw new ArgumentException($"Invalid CH347 device index: {locator}", nameof(locator));

        NativeApi api = TryLoadApi(null)
            ?? throw new DllNotFoundException(
                RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? LocalizedText.T("client", "ch347_arm64_unsupported",
                        "Detected CH347 USB hardware, but a native Windows ARM64 CH347 driver DLL is not bundled yet. Do not copy the x64 DLL into an ARM64 package.")
                    : LocalizedText.Tf("client", "ch347_dll_missing",
                        "Detected CH347 USB hardware, but {0} could not be loaded. Place {0} next to the executable to use Bacon programmers.",
                        DllFileName));

        (string DevicePath, string DeviceId)? expected = null;
        lock (EnumLock)
        {
            if (KnownDevices.TryGetValue(locator, out var cached))
                expected = cached;
        }

        if (expected is { } exp && (!string.IsNullOrEmpty(exp.DevicePath) || !string.IsNullOrEmpty(exp.DeviceId)))
        {
            lock (EnumLock)
            {
                var candidate = TryOpenAndVerify(api, index, exp.DevicePath, exp.DeviceId);
                if (candidate is not null) return candidate;

                // 拔插导致索引漂移时按 DevicePath（优先）/ DeviceId 唯一重定位，绝不误操作另一台设备。
                for (uint i = 0; i < MaxDeviceSlots; i++)
                {
                    if (i == index || ActiveDevices.ContainsKey(i)) continue;
                    var relocated = TryOpenAndVerify(api, i, exp.DevicePath, exp.DeviceId);
                    if (relocated is not null) return relocated;
                }
            }
            throw new IOException(LocalizedText.Tf("client", "ch347_device_identity_changed",
                "CH347 device {0} was disconnected or replaced. Refresh the device list before connecting.", locator));
        }

        lock (EnumLock)
        {
            return new WindowsCh347DllSpiDevice(api, index);
        }
    }

    private static ICh347SpiDevice? TryOpenAndVerify(NativeApi api, uint index, string expectedPath, string expectedId)
    {
        IntPtr handle = api.OpenDevice(index);
        if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
            return null;
        try
        {
            if (!api.GetDeviceInfo(index, out NativeDeviceInfo info) ||
                !IsSpiCapable(in info) ||
                !MatchesIdentity(in info, expectedPath, expectedId))
            {
                api.CloseDevice(index);
                return null;
            }
            if (!api.SetTimeout(index, DefaultTimeoutMs, DefaultTimeoutMs))
            {
                api.CloseDevice(index);
                throw new IOException($"CH347SetTimeout failed for device index {index}.");
            }
            var cached = new Ch347DeviceInfo(
                Locator: index.ToString(),
                DeviceId: (info.DeviceId ?? string.Empty).Trim(),
                ProductName: (info.ProductString ?? string.Empty).Trim(),
                ChipMode: info.ChipMode,
                FuncType: info.FuncType,
                IsHid: info.UsbClass == 2);
            ActiveDevices[index] = (cached, ReadDevicePath(info.DevicePath));
            return new WindowsCh347DllSpiDevice(api, index, alreadyOpened: true);
        }
        catch
        {
            try { api.CloseDevice(index); } catch { }
            throw;
        }
    }

    private sealed class WindowsCh347DllSpiDevice : ICh347SpiDevice
    {
        private readonly NativeApi api;
        private readonly uint index;
        private readonly object ioLock = new();
        private bool autoDeassertCs1;
        private bool disposed;

        public string DeviceKey => Ch347DeviceDiscovery.FormatPortName(index.ToString());

        public WindowsCh347DllSpiDevice(NativeApi api, uint index, bool alreadyOpened = false)
        {
            this.api = api;
            this.index = index;
            if (alreadyOpened) return;
            IntPtr handle = api.OpenDevice(index);
            if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
                throw new IOException($"Failed to open CH347 device index {index}.");
            try
            {
                if (!api.SetTimeout(index, DefaultTimeoutMs, DefaultTimeoutMs))
                    throw new IOException($"CH347SetTimeout failed for device index {index}.");
                string path = string.Empty;
                Ch347DeviceInfo cached = new(index.ToString(), string.Empty, "CH347", 2, 1, false);
                if (api.GetDeviceInfo(index, out NativeDeviceInfo info))
                {
                    path = ReadDevicePath(info.DevicePath);
                    cached = new Ch347DeviceInfo(
                        Locator: index.ToString(),
                        DeviceId: (info.DeviceId ?? string.Empty).Trim(),
                        ProductName: (info.ProductString ?? string.Empty).Trim(),
                        ChipMode: info.ChipMode,
                        FuncType: info.FuncType,
                        IsHid: info.UsbClass == 2);
                }
                lock (EnumLock)
                {
                    ActiveDevices[index] = (cached, path);
                }
            }
            catch
            {
                api.CloseDevice(index);
                throw;
            }
        }

        public void Configure(Ch347SpiSettings settings)
        {
            lock (ioLock)
            {
                ThrowIfDisposed();
                autoDeassertCs1 = settings.AutoDeassertCs1;
                var cfg = new NativeSpiConfig
                {
                    Mode = settings.Mode,
                    Clock = settings.ClockDivisor,
                    ByteOrder = (byte)(settings.MsbFirst ? 1 : 0),
                    SpiWriteReadInterval = 0,
                    SpiOutDefaultData = settings.DefaultOutData,
                    ChipSelect = settings.AutoDeassertCs1 ? 0x80u : 0u,
                    Cs1Polarity = 0,
                    Cs2Polarity = 0,
                    IsAutoDeactiveCs = (ushort)(settings.AutoDeassertCs1 ? 1 : 0),
                    ActiveDelay = 0,
                    DelayDeactive = 0,
                };
                if (!api.SpiInit(index, ref cfg))
                    throw new IOException($"CH347SPI_Init failed for device index {index}.");
            }
        }

        public void Transfer(Ch347ChipSelectMode chipSelect, ReadOnlySpan<byte> tx, Span<byte> rx)
        {
            if (tx.IsEmpty) return;
            if (!rx.IsEmpty && rx.Length < tx.Length)
                throw new ArgumentException("Receive buffer is smaller than transmit buffer.", nameof(rx));

            lock (ioLock)
            {
                ThrowIfDisposed();

                if (autoDeassertCs1 && chipSelect == Ch347ChipSelectMode.Cs1)
                {
                    if (tx.Length > MaxAutoCsPacketBytes)
                        throw new ArgumentOutOfRangeException(nameof(tx),
                            $"Auto-CS CH347 SPI transfer exceeds {MaxAutoCsPacketBytes} bytes.");
                    byte[] buffer = tx.ToArray();
                    if (!api.SpiWriteRead(index, 0x80u, (uint)buffer.Length, buffer))
                        throw new IOException($"CH347SPI_WriteRead failed ({buffer.Length} B).");
                    if (!rx.IsEmpty)
                        buffer.AsSpan(0, buffer.Length).CopyTo(rx);
                    return;
                }

                ushort csBits = chipSelect switch
                {
                    Ch347ChipSelectMode.Cs1 => 0x0100,
                    Ch347ChipSelectMode.Cs2 => 0x0001,
                    Ch347ChipSelectMode.Cs1AndCs2 => 0x0000,
                    _ => 0x0101,
                };

                if (!api.SpiSetChipSelect(index, 0x0101, csBits, 0, 0, 0))
                    throw new IOException($"CH347SPI_SetChipSelect assert failed (0x{csBits:X4}).");

                bool bodyFailed = false;
                try
                {
                    int offset = 0;
                    while (offset < tx.Length)
                    {
                        int chunkLen = Math.Min(ManualCsChunkBytes, tx.Length - offset);
                        byte[] chunk = tx.Slice(offset, chunkLen).ToArray();
                        if (!api.SpiWriteRead(index, 0x00u, (uint)chunkLen, chunk))
                            throw new IOException($"CH347SPI_WriteRead failed at offset {offset} ({chunkLen} B).");
                        if (!rx.IsEmpty)
                            chunk.AsSpan(0, chunkLen).CopyTo(rx.Slice(offset, chunkLen));
                        offset += chunkLen;
                    }
                }
                catch
                {
                    bodyFailed = true;
                    throw;
                }
                finally
                {
                    bool deassertOk = false;
                    try { deassertOk = api.SpiSetChipSelect(index, 0x0101, 0x0101, 0, 0, 0); }
                    catch when (bodyFailed) { }
                    if (!bodyFailed && !deassertOk)
                        throw new IOException($"CH347SPI_SetChipSelect deassert failed for device index {index}.");
                }
            }
        }

        private void ThrowIfDisposed() =>
            ObjectDisposedException.ThrowIf(disposed, this);

        public void Dispose()
        {
            lock (ioLock)
            {
                if (disposed) return;
                disposed = true;
                try { api.SpiSetChipSelect(index, 0x0101, 0x0101, 0, 0, 0); } catch { }
                try { api.CloseDevice(index); } catch { }
                lock (EnumLock)
                {
                    ActiveDevices.Remove(index);
                }
            }
        }
    }
}
