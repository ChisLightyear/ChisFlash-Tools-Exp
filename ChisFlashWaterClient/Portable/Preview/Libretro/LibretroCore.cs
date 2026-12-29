using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace ChisFlash.Preview.Libretro;

/// <summary>
/// 标准 libretro 动态库宿主。
/// 多数 libretro 核心内部持有全局状态，因此使用进程级信号量严格串行化活动会话。
/// </summary>
public sealed unsafe class LibretroCore : IPreviewEmulatorCore
{
    private static readonly SemaphoreSlim SessionGate = new(1, 1);
    private static readonly object ActiveSync = new();
    private static LibretroCore? _active;

    private readonly PreviewCoreDescriptor _descriptor;
    private readonly string _libraryPath;
    private readonly string _sessionTempDir;
    private readonly Dictionary<string, nint> _variableValuePtrs = new(StringComparer.Ordinal);
    private readonly List<nint> _allocatedStrings = [];
    private readonly object _frameLock = new();

    private nint _libraryHandle;
    private bool _gateHeld;
    private bool _coreInitialized;
    private bool _gameLoaded;
    private bool _disposed;
    private bool _variablesDirty;

    private PreviewPixelFormat _pixelFormat = PreviewPixelFormat.Xrgb1555;
    private PreviewButtons _buttons;
    private IPreviewAudioSink? _currentAudioSink;
    private bool _hasNewVideoFrame;
    private int _frameWidth;
    private int _frameHeight;
    private byte[] _backFrame = [];
    private byte[] _frontFrame = [];
    private short[] _singleSamplePair = new short[2];
    private short[] _resampledBuffer = [];
    private double _sourceSampleRate = 48000.0;
    private double _outputSampleRate = 48000.0;
    private double _resamplePhase;
    private double _resampleAccumL;
    private double _resampleAccumR;
    private int _resampleAccumCount;
    private double _prevL;
    private double _prevR;
    private bool _hasPrevSample;
    private volatile bool _shutdownRequested;

    private nint _systemDirPtr;
    private nint _saveDirPtr;
    private nint _coreAssetsDirPtr;
    private nint _libretroPathPtr;
    private string? _tempRomPath;
    private byte[]? _loadedRomBytes;
    private GCHandle _romHandle;

    private delegate* unmanaged[Cdecl]<uint> _retroApiVersion;
    private delegate* unmanaged[Cdecl]<void> _retroInit;
    private delegate* unmanaged[Cdecl]<void> _retroDeinit;
    private delegate* unmanaged[Cdecl]<LibretroAbi.RetroSystemInfo*, void> _retroGetSystemInfo;
    private delegate* unmanaged[Cdecl]<LibretroAbi.RetroSystemAvInfo*, void> _retroGetSystemAvInfo;
    private delegate* unmanaged[Cdecl]<LibretroAbi.RetroGameInfo*, byte> _retroLoadGame;
    private delegate* unmanaged[Cdecl]<void> _retroUnloadGame;
    private delegate* unmanaged[Cdecl]<void> _retroRun;
    private delegate* unmanaged[Cdecl]<void> _retroReset;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, nint, byte>, void> _retroSetEnvironment;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<nint, uint, uint, nuint, void>, void> _retroSetVideoRefresh;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<short, short, void>, void> _retroSetAudioSample;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<nint, nuint, nuint>, void> _retroSetAudioSampleBatch;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<void>, void> _retroSetInputPoll;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, uint, uint, uint, short>, void> _retroSetInputState;

    public PreviewCoreDescriptor Descriptor => _descriptor;
    public PreviewAvInfo AvInfo { get; private set; }
    public bool ShutdownRequested => _shutdownRequested;
    public string? LibraryName { get; private set; }
    public string? LibraryVersion { get; private set; }

    public LibretroCore(PreviewCoreDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor.LibraryPath) || !File.Exists(descriptor.LibraryPath))
            throw new FileNotFoundException("Emulator core file was not found.", descriptor.LibraryPath);

        _descriptor = descriptor;
        _libraryPath = Path.GetFullPath(descriptor.LibraryPath);
        _sessionTempDir = Path.Combine(
            Path.GetTempPath(),
            "ChisFlashWaterPreview",
            $"{descriptor.Id}_{Environment.ProcessId}_{Guid.NewGuid():N}");
    }

    public void Load(PreviewCartridgeImage image, IReadOnlyDictionary<string, string>? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_gameLoaded)
            throw new InvalidOperationException("A ROM is already loaded in this core. Dispose or reset it first.");
        if (image.RomBytes is null || image.RomBytes.Length == 0)
            throw new InvalidOperationException("ROM data is empty; cannot start emulator preview.");

        if (!SessionGate.Wait(TimeSpan.FromSeconds(5)))
            throw new InvalidOperationException("Another emulator preview session is already running.");
        _gateHeld = true;

        try
        {
            Directory.CreateDirectory(_sessionTempDir);
            string saveDir = Path.Combine(_sessionTempDir, "saves");
            Directory.CreateDirectory(saveDir);

            _systemDirPtr = AllocUtf8(_sessionTempDir);
            _saveDirPtr = AllocUtf8(saveDir);
            _coreAssetsDirPtr = AllocUtf8(_sessionTempDir);
            _libretroPathPtr = AllocUtf8(_libraryPath);

            PrepareDefaultVariables(image.Platform, options);

            _libraryHandle = NativeLibrary.Load(_libraryPath);
            BindExports();

            uint apiVersion = _retroApiVersion();
            if (apiVersion != LibretroAbi.RetroApiVersion)
                throw new InvalidOperationException($"Unsupported libretro ABI version: {apiVersion} (expected {LibretroAbi.RetroApiVersion}).");

            lock (ActiveSync) _active = this;

            _retroSetEnvironment(&OnEnvironment);
            _retroSetVideoRefresh(&OnVideoRefresh);
            _retroSetAudioSample(&OnAudioSample);
            _retroSetAudioSampleBatch(&OnAudioSampleBatch);
            _retroSetInputPoll(&OnInputPoll);
            _retroSetInputState(&OnInputState);

            LibretroAbi.RetroSystemInfo sysInfo = default;
            _retroGetSystemInfo(&sysInfo);
            LibraryName = ReadUtf8(sysInfo.LibraryName);
            LibraryVersion = ReadUtf8(sysInfo.LibraryVersion);
            bool needFullpath = sysInfo.NeedFullpath != 0;

            _retroInit();
            _coreInitialized = true;

            _loadedRomBytes = (byte[])image.RomBytes.Clone();
            LibretroAbi.RetroGameInfo gameInfo = default;
            nint pathPtr = 0;

            if (needFullpath)
            {
                string safeName = SanitizeFileName(image.SuggestedFileName, image.Platform);
                _tempRomPath = Path.Combine(_sessionTempDir, safeName);
                File.WriteAllBytes(_tempRomPath, _loadedRomBytes);
                pathPtr = AllocUtf8(_tempRomPath);
                gameInfo.Path = pathPtr;
            }
            else
            {
                _romHandle = GCHandle.Alloc(_loadedRomBytes, GCHandleType.Pinned);
                string safeName = SanitizeFileName(image.SuggestedFileName, image.Platform);
                pathPtr = AllocUtf8(Path.Combine(_sessionTempDir, safeName));
                gameInfo.Path = pathPtr;
                gameInfo.Data = _romHandle.AddrOfPinnedObject();
                gameInfo.Size = (nuint)_loadedRomBytes.Length;
            }

            if (_retroLoadGame(&gameInfo) == 0)
                throw new InvalidOperationException($"Core {LibraryName ?? _descriptor.DisplayName} failed to load the ROM.");

            _gameLoaded = true;

            LibretroAbi.RetroSystemAvInfo avInfo = default;
            _retroGetSystemAvInfo(&avInfo);
            ConfigureAudioResampler(avInfo.Timing.SampleRate, image.Platform);
            AvInfo = NormalizeAvInfo(avInfo, image.Platform, _outputSampleRate);
        }
        catch
        {
            CleanupNativeState();
            throw;
        }
    }

    public void SetInputState(PreviewButtons buttons)
    {
        _buttons = buttons;
    }

    public void RunFrame(IPreviewAudioSink? audioSink, out bool hasNewVideoFrame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_gameLoaded)
            throw new InvalidOperationException("No ROM is loaded in this core.");

        _hasNewVideoFrame = false;
        _currentAudioSink = audioSink;
        try
        {
            _retroRun();
            hasNewVideoFrame = _hasNewVideoFrame;
        }
        finally
        {
            _currentAudioSink = null;
        }
    }

    public bool TryCopyLatestFrame(ref byte[] destination, out int width, out int height)
    {
        lock (_frameLock)
        {
            if (_frameWidth <= 0 || _frameHeight <= 0)
            {
                width = 0;
                height = 0;
                return false;
            }
            int byteCount = _frameWidth * _frameHeight * 4;
            if (_frontFrame.Length < byteCount)
            {
                width = 0;
                height = 0;
                return false;
            }
            if (destination.Length < byteCount)
                destination = new byte[byteCount];
            Buffer.BlockCopy(_frontFrame, 0, destination, 0, byteCount);
            width = _frameWidth;
            height = _frameHeight;
            return true;
        }
    }

    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_gameLoaded && _retroReset != null)
            _retroReset();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CleanupNativeState();
    }

    private void CleanupNativeState()
    {
        try
        {
            if (_gameLoaded && _retroUnloadGame != null)
            {
                try { _retroUnloadGame(); } catch { /* 清理期忽略 */ }
                _gameLoaded = false;
            }
            if (_coreInitialized && _retroDeinit != null)
            {
                try { _retroDeinit(); } catch { /* 清理期忽略 */ }
                _coreInitialized = false;
            }
            lock (ActiveSync)
            {
                if (ReferenceEquals(_active, this))
                    _active = null;
            }
            if (_libraryHandle != 0)
            {
                NativeLibrary.Free(_libraryHandle);
                _libraryHandle = 0;
            }
        }
        finally
        {
            if (_romHandle.IsAllocated)
                _romHandle.Free();
            _loadedRomBytes = null;

            foreach (nint ptr in _allocatedStrings)
                Marshal.FreeHGlobal(ptr);
            _allocatedStrings.Clear();
            _variableValuePtrs.Clear();
            _systemDirPtr = _saveDirPtr = _coreAssetsDirPtr = _libretroPathPtr = 0;

            try
            {
                if (!string.IsNullOrEmpty(_sessionTempDir) && Directory.Exists(_sessionTempDir))
                    Directory.Delete(_sessionTempDir, recursive: true);
            }
            catch { /* 临时目录删除失败不影响主流程 */ }

            if (_gateHeld)
            {
                _gateHeld = false;
                SessionGate.Release();
            }
        }
    }

    private void BindExports()
    {
        _retroApiVersion = (delegate* unmanaged[Cdecl]<uint>)GetRequiredExport("retro_api_version");
        _retroInit = (delegate* unmanaged[Cdecl]<void>)GetRequiredExport("retro_init");
        _retroDeinit = (delegate* unmanaged[Cdecl]<void>)GetRequiredExport("retro_deinit");
        _retroGetSystemInfo = (delegate* unmanaged[Cdecl]<LibretroAbi.RetroSystemInfo*, void>)GetRequiredExport("retro_get_system_info");
        _retroGetSystemAvInfo = (delegate* unmanaged[Cdecl]<LibretroAbi.RetroSystemAvInfo*, void>)GetRequiredExport("retro_get_system_av_info");
        _retroLoadGame = (delegate* unmanaged[Cdecl]<LibretroAbi.RetroGameInfo*, byte>)GetRequiredExport("retro_load_game");
        _retroUnloadGame = (delegate* unmanaged[Cdecl]<void>)GetRequiredExport("retro_unload_game");
        _retroRun = (delegate* unmanaged[Cdecl]<void>)GetRequiredExport("retro_run");
        _retroReset = (delegate* unmanaged[Cdecl]<void>)GetRequiredExport("retro_reset");
        _retroSetEnvironment = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, nint, byte>, void>)GetRequiredExport("retro_set_environment");
        _retroSetVideoRefresh = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<nint, uint, uint, nuint, void>, void>)GetRequiredExport("retro_set_video_refresh");
        _retroSetAudioSample = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<short, short, void>, void>)GetRequiredExport("retro_set_audio_sample");
        _retroSetAudioSampleBatch = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<nint, nuint, nuint>, void>)GetRequiredExport("retro_set_audio_sample_batch");
        _retroSetInputPoll = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<void>, void>)GetRequiredExport("retro_set_input_poll");
        _retroSetInputState = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, uint, uint, uint, short>, void>)GetRequiredExport("retro_set_input_state");
    }

    private nint GetRequiredExport(string name)
    {
        if (!NativeLibrary.TryGetExport(_libraryHandle, name, out nint address))
            throw new MissingMethodException($"Core is missing required libretro export: {name}");
        return address;
    }

    private void PrepareDefaultVariables(PreviewPlatform platform, IReadOnlyDictionary<string, string>? options)
    {
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        if (platform is PreviewPlatform.Gbc or PreviewPlatform.Gb)
        {
            defaults["sameboy_model"] = platform == PreviewPlatform.Gbc ? "Game Boy Color" : "Auto";
            defaults["sameboy_color_correction_mode"] = "off";
            defaults["sameboy_high_pass_filter_mode"] = "off";
            defaults["sameboy_rumble"] = "disabled";
        }
        else if (platform == PreviewPlatform.Gba)
        {
            defaults["mgba_skip_bios"] = "ON";
            defaults["mgba_use_bios"] = "OFF";
            defaults["mgba_color_correction"] = "OFF";
            defaults["mgba_solar_sensor_level"] = "0";
            defaults["mgba_frameskip"] = "0";
        }

        if (options is not null)
        {
            foreach (var pair in options)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null)
                    defaults[pair.Key] = pair.Value;
            }
        }

        foreach (var pair in defaults)
            _variableValuePtrs[pair.Key] = AllocUtf8(pair.Value);
    }

    private nint AllocUtf8(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value + "\0");
        nint ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        _allocatedStrings.Add(ptr);
        return ptr;
    }

    private static string? ReadUtf8(nint ptr) => ptr == 0 ? null : Marshal.PtrToStringUTF8(ptr);

    private void ConfigureAudioResampler(double rawSampleRate, PreviewPlatform platform)
    {
        double src = rawSampleRate is >= 4000.0 and < 8_000_000.0
            ? rawSampleRate
            : (platform == PreviewPlatform.Gba ? 65536.0 : 48000.0);
        _sourceSampleRate = src;
        // 与 WindowsWaveOutAudioSink / AndroidPreviewAudioSink 下限对齐（>= 8000 Hz）；
        // 低于 8 kHz 或高于 48 kHz 的核心统一重采样至 48 kHz。
        _outputSampleRate = (src > 48000.0 || src < 8000.0) ? 48000.0 : src;
        _resamplePhase = 0;
        _resampleAccumL = 0;
        _resampleAccumR = 0;
        _resampleAccumCount = 0;
        _prevL = 0;
        _prevR = 0;
        _hasPrevSample = false;
    }

    private static PreviewAvInfo NormalizeAvInfo(LibretroAbi.RetroSystemAvInfo avInfo, PreviewPlatform platform, double outputSampleRate)
    {
        int defaultW = platform == PreviewPlatform.Gba ? 240 : 160;
        int defaultH = platform == PreviewPlatform.Gba ? 160 : 144;
        int baseW = avInfo.Geometry.BaseWidth > 0 ? (int)avInfo.Geometry.BaseWidth : defaultW;
        int baseH = avInfo.Geometry.BaseHeight > 0 ? (int)avInfo.Geometry.BaseHeight : defaultH;
        int maxW = Math.Max(baseW, (int)avInfo.Geometry.MaxWidth);
        int maxH = Math.Max(baseH, (int)avInfo.Geometry.MaxHeight);
        float aspect = avInfo.Geometry.AspectRatio > 0.1f ? avInfo.Geometry.AspectRatio : (float)baseW / baseH;
        double fps = avInfo.Timing.Fps is > 1.0 and < 240.0 ? avInfo.Timing.Fps : 59.7275;
        return new PreviewAvInfo(baseW, baseH, maxW, maxH, aspect, fps, outputSampleRate);
    }

    private static string SanitizeFileName(string? name, PreviewPlatform platform)
    {
        string ext = platform switch
        {
            PreviewPlatform.Gba => ".gba",
            PreviewPlatform.Gb => ".gb",
            _ => ".gbc",
        };
        string raw = string.IsNullOrWhiteSpace(name) ? "preview" + ext : Path.GetFileName(name);
        foreach (char invalid in Path.GetInvalidFileNameChars())
            raw = raw.Replace(invalid, '_');
        if (!Path.HasExtension(raw)) raw += ext;
        return raw;
    }

    private static short ReadButtonBit(PreviewButtons state, uint id)
    {
        return id switch
        {
            LibretroAbi.RetroDeviceIdJoypadB => state.HasFlag(PreviewButtons.B) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadY => state.HasFlag(PreviewButtons.Y) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadSelect => state.HasFlag(PreviewButtons.Select) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadStart => state.HasFlag(PreviewButtons.Start) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadUp => state.HasFlag(PreviewButtons.Up) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadDown => state.HasFlag(PreviewButtons.Down) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadLeft => state.HasFlag(PreviewButtons.Left) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadRight => state.HasFlag(PreviewButtons.Right) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadA => state.HasFlag(PreviewButtons.A) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadX => state.HasFlag(PreviewButtons.X) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadL => state.HasFlag(PreviewButtons.L) ? (short)1 : (short)0,
            LibretroAbi.RetroDeviceIdJoypadR => state.HasFlag(PreviewButtons.R) ? (short)1 : (short)0,
            _ => 0,
        };
    }

    private byte HandleEnvironment(uint cmd, nint data)
    {
        switch (cmd)
        {
            case LibretroAbi.RetroEnvironmentSetPixelFormat:
                if (data == 0) return 0;
                uint format = *(uint*)data;
                if (format <= 2)
                {
                    _pixelFormat = (PreviewPixelFormat)format;
                    return 1;
                }
                return 0;

            case LibretroAbi.RetroEnvironmentGetCanDupe:
                if (data == 0) return 0;
                *(byte*)data = 1;
                return 1;

            case LibretroAbi.RetroEnvironmentGetInputBitmasks:
                return 1;

            case LibretroAbi.RetroEnvironmentGetSystemDirectory:
                if (data == 0) return 0;
                *(nint*)data = _systemDirPtr;
                return 1;

            case LibretroAbi.RetroEnvironmentGetSaveDirectory:
                if (data == 0) return 0;
                *(nint*)data = _saveDirPtr;
                return 1;

            case LibretroAbi.RetroEnvironmentGetCoreAssetsDirectory:
                if (data == 0) return 0;
                *(nint*)data = _coreAssetsDirPtr;
                return 1;

            case LibretroAbi.RetroEnvironmentGetLibretroPath:
                if (data == 0) return 0;
                *(nint*)data = _libretroPathPtr;
                return 1;

            case LibretroAbi.RetroEnvironmentGetVariable:
                if (data == 0) return 0;
                var variable = (LibretroAbi.RetroVariable*)data;
                string? key = ReadUtf8(variable->Key);
                if (key is not null && _variableValuePtrs.TryGetValue(key, out nint valuePtr))
                {
                    variable->Value = valuePtr;
                    return 1;
                }
                variable->Value = 0;
                return 0;

            case LibretroAbi.RetroEnvironmentGetVariableUpdate:
                if (data == 0) return 0;
                *(byte*)data = _variablesDirty ? (byte)1 : (byte)0;
                _variablesDirty = false;
                return 1;

            case LibretroAbi.RetroEnvironmentGetLanguage:
                if (data == 0) return 0;
                *(uint*)data = LibretroAbi.RetroLanguageEnglish;
                return 1;

            case LibretroAbi.RetroEnvironmentGetAudioVideoEnable:
                if (data == 0) return 0;
                *(int*)data = 3; // video | audio
                return 1;

            case LibretroAbi.RetroEnvironmentSetGeometry:
                if (data == 0) return 0;
                var geom = (LibretroAbi.RetroGameGeometry*)data;
                AvInfo = AvInfo with
                {
                    BaseWidth = geom->BaseWidth > 0 ? (int)geom->BaseWidth : AvInfo.BaseWidth,
                    BaseHeight = geom->BaseHeight > 0 ? (int)geom->BaseHeight : AvInfo.BaseHeight,
                    AspectRatio = geom->AspectRatio > 0.1f ? geom->AspectRatio : AvInfo.AspectRatio,
                };
                return 1;

            case LibretroAbi.RetroEnvironmentShutdown:
                _shutdownRequested = true;
                return 1;

            case LibretroAbi.RetroEnvironmentSetSystemAvInfo:
                // 一期不在运行中热变更采样率/FPS，避免与已打开的音频后端和帧时钟脱节。
                return 0;

            case LibretroAbi.RetroEnvironmentSetSupportNoGame:
            case LibretroAbi.RetroEnvironmentSetVariables:
            case LibretroAbi.RetroEnvironmentSetInputDescriptors:
            case LibretroAbi.RetroEnvironmentSetControllerInfo:
            case LibretroAbi.RetroEnvironmentSetPerformanceLevel:
            case LibretroAbi.RetroEnvironmentSetSerializationQuirks:
            case LibretroAbi.RetroEnvironmentSetMinimumAudioLatency:
            case LibretroAbi.RetroEnvironmentSetMessage:
            case LibretroAbi.RetroEnvironmentSetMemoryMaps:
                return 1;

            // 明确拒绝可变参日志接口和硬件渲染，保证托管边界安全。
            case LibretroAbi.RetroEnvironmentGetLogInterface:
            case LibretroAbi.RetroEnvironmentSetHwRender:
            case LibretroAbi.RetroEnvironmentGetCoreOptionsVersion:
            case LibretroAbi.RetroEnvironmentSetCoreOptions:
            case LibretroAbi.RetroEnvironmentSetCoreOptionsDisplay:
            case LibretroAbi.RetroEnvironmentSetCoreOptionsV2:
            case LibretroAbi.RetroEnvironmentGetVfsInterface:
            default:
                return 0;
        }
    }

    private void HandleVideoRefresh(nint data, uint width, uint height, nuint pitch)
    {
        if (data == 0 || width == 0 || height == 0)
            return; // data == null 代表重复上一帧。

        int w = (int)width;
        int h = (int)height;
        int required = checked(w * h * 4);
        if (_backFrame.Length < required)
            _backFrame = new byte[required];

        PixelFormatConverter.ConvertToBgra8888(data, w, h, (int)pitch, _pixelFormat, _backFrame.AsSpan(0, required));

        lock (_frameLock)
        {
            if (_frontFrame.Length < required)
                _frontFrame = new byte[required];
            (_frontFrame, _backFrame) = (_backFrame, _frontFrame);
            _frameWidth = w;
            _frameHeight = h;
        }
        _hasNewVideoFrame = true;
    }

    private void SubmitStereoSamples(IPreviewAudioSink sink, ReadOnlySpan<short> pcm)
    {
        if (pcm.Length < 2) return;
        if (Math.Abs(_sourceSampleRate - _outputSampleRate) <= 1.0)
        {
            sink.SubmitSamples(pcm);
            return;
        }

        double step = _sourceSampleRate / _outputSampleRate;
        int inputFrames = pcm.Length / 2;
        int estOutFrames = (int)Math.Ceiling(inputFrames / step) + 4;
        int needShorts = estOutFrames * 2;
        if (_resampledBuffer.Length < needShorts)
            _resampledBuffer = new short[needShorts];

        int outCount = 0;
        if (step > 2.5)
        {
            // 高倍率降采样（如 SameBoy 2.097 MHz -> 48 kHz）：均值箱式低通滤波 + 连续小数相位。
            for (int i = 0; i < inputFrames; i++)
            {
                _resampleAccumL += pcm[i * 2];
                _resampleAccumR += pcm[i * 2 + 1];
                _resampleAccumCount++;
                _resamplePhase += 1.0;

                if (_resamplePhase >= step)
                {
                    _resamplePhase -= step;
                    if (outCount + 2 > _resampledBuffer.Length)
                    {
                        sink.SubmitSamples(_resampledBuffer.AsSpan(0, outCount));
                        outCount = 0;
                    }
                    _resampledBuffer[outCount++] = (short)Math.Clamp(Math.Round(_resampleAccumL / _resampleAccumCount), short.MinValue, short.MaxValue);
                    _resampledBuffer[outCount++] = (short)Math.Clamp(Math.Round(_resampleAccumR / _resampleAccumCount), short.MinValue, short.MaxValue);
                    _resampleAccumL = 0;
                    _resampleAccumR = 0;
                    _resampleAccumCount = 0;
                }
            }
        }
        else
        {
            // 低倍率降采样/升采样（如 mGBA 65536 -> 48 kHz 或 <8 kHz -> 48 kHz）：跨批次连续相位线性插值，消除交替单双样本失真。
            if (!_hasPrevSample)
            {
                _prevL = pcm[0];
                _prevR = pcm[1];
                _hasPrevSample = true;
            }

            double pos = _resamplePhase;
            while (pos < inputFrames)
            {
                double l, r;
                if (pos < 1.0)
                {
                    double frac = pos;
                    l = _prevL + (pcm[0] - _prevL) * frac;
                    r = _prevR + (pcm[1] - _prevR) * frac;
                }
                else
                {
                    int idx0 = (int)pos - 1;
                    int idx1 = Math.Min(idx0 + 1, inputFrames - 1);
                    double frac = pos - (idx0 + 1);
                    l = pcm[idx0 * 2] + (pcm[idx1 * 2] - pcm[idx0 * 2]) * frac;
                    r = pcm[idx0 * 2 + 1] + (pcm[idx1 * 2 + 1] - pcm[idx0 * 2 + 1]) * frac;
                }
                if (outCount + 2 > _resampledBuffer.Length)
                {
                    sink.SubmitSamples(_resampledBuffer.AsSpan(0, outCount));
                    outCount = 0;
                }
                _resampledBuffer[outCount++] = (short)Math.Clamp(Math.Round(l), short.MinValue, short.MaxValue);
                _resampledBuffer[outCount++] = (short)Math.Clamp(Math.Round(r), short.MinValue, short.MaxValue);
                pos += step;
            }
            _resamplePhase = pos - inputFrames;
            _prevL = pcm[(inputFrames - 1) * 2];
            _prevR = pcm[(inputFrames - 1) * 2 + 1];
        }

        if (outCount > 0)
            sink.SubmitSamples(_resampledBuffer.AsSpan(0, outCount));
    }

    private void HandleAudioSample(short left, short right)
    {
        var sink = _currentAudioSink;
        if (sink is null || sink.Muted || !sink.IsAvailable)
            return;
        _singleSamplePair[0] = left;
        _singleSamplePair[1] = right;
        SubmitStereoSamples(sink, _singleSamplePair);
    }

    private nuint HandleAudioSampleBatch(nint data, nuint frames)
    {
        // 关键：无论静音、无音频设备或缓冲已满，都必须返回 frames，否则 SameBoy 会无限循环提交。
        if (data == 0 || frames == 0)
            return frames;

        var sink = _currentAudioSink;
        if (sink is not null && !sink.Muted && sink.IsAvailable)
        {
            int sampleCount = checked((int)frames * 2);
            SubmitStereoSamples(sink, new ReadOnlySpan<short>((short*)data, sampleCount));
        }
        return frames;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnEnvironment(uint cmd, nint data)
    {
        try
        {
            return _active?.HandleEnvironment(cmd, data) ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnVideoRefresh(nint data, uint width, uint height, nuint pitch)
    {
        try
        {
            _active?.HandleVideoRefresh(data, width, height, pitch);
        }
        catch { /* 禁止异常穿越原生边界 */ }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAudioSample(short left, short right)
    {
        try
        {
            _active?.HandleAudioSample(left, right);
        }
        catch { /* 禁止异常穿越原生边界 */ }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nuint OnAudioSampleBatch(nint data, nuint frames)
    {
        try
        {
            return _active?.HandleAudioSampleBatch(data, frames) ?? frames;
        }
        catch
        {
            return frames;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnInputPoll()
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static short OnInputState(uint port, uint device, uint index, uint id)
    {
        try
        {
            if (port != 0 || device != LibretroAbi.RetroDeviceJoypad)
                return 0;
            var active = _active;
            if (active is null)
                return 0;
            var state = active._buttons;
            if (id == LibretroAbi.RetroDeviceIdJoypadMask)
                return (short)((uint)state & 0x0FFFu);
            return ReadButtonBit(state, id);
        }
        catch
        {
            return 0;
        }
    }
}
