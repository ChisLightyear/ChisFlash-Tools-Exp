using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ChisFlash.Preview.Runtime;

/// <summary>
/// Windows 原生 winmm.dll waveOut 低延迟音频输出后端（4 块固定缓冲 + CALLBACK_EVENT）。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsWaveOutAudioSink : IPreviewAudioSink
{
    private const uint WaveFormatPcm = 1;
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const int BufferCount = 4;
    private const int BufferMilliseconds = 20;

    private AudioRingBuffer _ringBuffer = new(32768 * 2);
    private nint _hWaveOut;
    private nint _eventHandle;
    private CancellationTokenSource? _cts;
    private Thread? _pumpThread;
    private BufferSlot[]? _slots;
    private bool _muted;
    private bool _available;
    private bool _disposed;
    private string _statusNote = "Idle";

    public bool IsAvailable => _available;
    public int SampleRate { get; private set; } = 32768;
    public string StatusNote => _statusNote;

    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (value) _ringBuffer.Clear();
        }
    }

    public void Configure(int sampleRate)
    {
        ReleaseDevice();
        if (_disposed) return;

        SampleRate = Math.Clamp(sampleRate, 8000, 96000);
        // 环形缓冲保留约 250ms 音频，平衡延迟与抗抖动。
        _ringBuffer = new AudioRingBuffer(Math.Max(8192, (SampleRate / 4) * 2));

        var format = new WaveFormatEx
        {
            FormatTag = (ushort)WaveFormatPcm,
            Channels = 2,
            SamplesPerSec = (uint)SampleRate,
            BlockAlign = 4,
            AvgBytesPerSec = (uint)(SampleRate * 4),
            BitsPerSample = 16,
            Size = 0,
        };

        _eventHandle = CreateEventW(0, false, false, null);
        if (_eventHandle == 0)
        {
            _available = false;
            _statusNote = "CreateEvent failed";
            return;
        }

        uint mmResult = waveOutOpen(out _hWaveOut, WaveMapper, ref format, _eventHandle, 0, CallbackEvent);
        if (mmResult != 0 || _hWaveOut == 0)
        {
            CloseHandle(_eventHandle);
            _eventHandle = 0;
            _hWaveOut = 0;
            _available = false;
            _statusNote = $"waveOutOpen failed ({mmResult})";
            return;
        }

        int framesPerBuffer = Math.Max(256, SampleRate * BufferMilliseconds / 1000);
        int samplesPerBuffer = framesPerBuffer * 2;
        int bytesPerBuffer = samplesPerBuffer * 2;

        _slots = new BufferSlot[BufferCount];
        for (int i = 0; i < BufferCount; i++)
        {
            var slot = new BufferSlot(samplesPerBuffer, bytesPerBuffer);
            mmResult = waveOutPrepareHeader(_hWaveOut, slot.HeaderPtr, (uint)Marshal.SizeOf<WaveHdr>());
            if (mmResult != 0)
            {
                slot.Dispose();
                ReleaseDevice();
                _available = false;
                _statusNote = $"waveOutPrepareHeader failed ({mmResult})";
                return;
            }
            slot.Prepared = true;
            slot.SetDoneFlag();
            _slots[i] = slot;
        }

        var cts = new CancellationTokenSource();
        CancellationToken token = cts.Token;
        _cts = cts;
        _available = true;
        _statusNote = $"waveOut {SampleRate} Hz";
        _pumpThread = new Thread(() => PumpLoop(token))
        {
            IsBackground = true,
            Name = "ChisFlash.Preview.WaveOut",
        };
        _pumpThread.Start();
    }

    public void SubmitSamples(ReadOnlySpan<short> interleavedStereoPcm)
    {
        if (!_available || _muted || _disposed || interleavedStereoPcm.IsEmpty)
            return;
        _ringBuffer.Write(interleavedStereoPcm);
    }

    public void Clear()
    {
        _ringBuffer.Clear();
    }

    private void PumpLoop(CancellationToken token)
    {
        try
        {
            var slots = _slots;
            if (slots is null || _hWaveOut == 0) return;
            uint hdrSize = (uint)Marshal.SizeOf<WaveHdr>();

            while (!token.IsCancellationRequested)
            {
                bool submittedAny = false;
                for (int i = 0; i < slots.Length; i++)
                {
                    var slot = slots[i];
                    if (!slot.IsDone()) continue;

                    Array.Clear(slot.Data);
                    if (!_muted)
                    {
                        _ringBuffer.Read(slot.Data);
                    }

                    uint mm = waveOutWrite(_hWaveOut, slot.HeaderPtr, hdrSize);
                    if (mm == 0) submittedAny = true;
                }

                if (!submittedAny && _eventHandle != 0)
                    WaitForSingleObject(_eventHandle, 15);
            }
        }
        catch
        {
            // 防止后台音频线程异常击穿进程
        }
    }

    private void ReleaseDevice()
    {
        _available = false;
        var cts = _cts;
        _cts = null;
        bool threadExited = true;
        if (cts is not null)
        {
            cts.Cancel();
            if (_eventHandle != 0) SetEvent(_eventHandle);
            if (_pumpThread is { } thread)
            {
                threadExited = thread.Join(500);
                _pumpThread = null;
            }
            cts.Dispose();
        }

        if (!threadExited)
        {
            // 若写线程仍未退出，保留原生句柄和固定缓冲，防止写入已释放内存导致原生崩溃。
            return;
        }

        if (_hWaveOut != 0)
        {
            uint resetRc = 1;
            try { resetRc = waveOutReset(_hWaveOut); } catch { }
            bool canCloseHandle = true;
            if (_slots is not null)
            {
                // 等待驱动归还全部缓冲后再 unprepare 和释放 GCHandle。
                int waitedMs = 0;
                while (waitedMs < 200)
                {
                    bool allDone = true;
                    foreach (var slot in _slots)
                    {
                        if (slot is { Prepared: true } && !slot.IsDone())
                        {
                            allDone = false;
                            break;
                        }
                    }
                    if (allDone) break;
                    Thread.Sleep(5);
                    waitedMs += 5;
                }

                uint hdrSize = (uint)Marshal.SizeOf<WaveHdr>();
                foreach (var slot in _slots)
                {
                    if (slot is null) continue;
                    if (slot.Prepared)
                    {
                        uint rc = 1;
                        try { rc = waveOutUnprepareHeader(_hWaveOut, slot.HeaderPtr, hdrSize); } catch { }
                        if (rc == 0)
                        {
                            slot.Prepared = false;
                            slot.Dispose();
                        }
                        else
                        {
                            canCloseHandle = false;
                        }
                    }
                    else
                    {
                        slot.Dispose();
                    }
                }
            }
            if (resetRc == 0 && canCloseHandle)
            {
                uint closeRc = 1;
                try { closeRc = waveOutClose(_hWaveOut); } catch { }
                if (closeRc == 0) _hWaveOut = 0;
            }
        }
        else if (_slots is not null)
        {
            foreach (var slot in _slots) slot?.Dispose();
        }

        if (_hWaveOut == 0)
        {
            _slots = null;
            if (_eventHandle != 0)
            {
                CloseHandle(_eventHandle);
                _eventHandle = 0;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseDevice();
    }

    private sealed class BufferSlot : IDisposable
    {
        public readonly short[] Data;
        public readonly nint HeaderPtr;
        public bool Prepared;
        private GCHandle _dataHandle;

        public BufferSlot(int sampleCount, int byteLength)
        {
            Data = new short[sampleCount];
            _dataHandle = GCHandle.Alloc(Data, GCHandleType.Pinned);
            HeaderPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHdr>());
            var hdr = new WaveHdr
            {
                Data = _dataHandle.AddrOfPinnedObject(),
                BufferLength = (uint)byteLength,
            };
            Marshal.StructureToPtr(hdr, HeaderPtr, fDeleteOld: false);
        }

        public bool IsDone()
        {
            var hdr = Marshal.PtrToStructure<WaveHdr>(HeaderPtr);
            return (hdr.Flags & WhdrDone) != 0;
        }

        public void SetDoneFlag()
        {
            var hdr = Marshal.PtrToStructure<WaveHdr>(HeaderPtr);
            hdr.Flags |= WhdrDone;
            Marshal.StructureToPtr(hdr, HeaderPtr, fDeleteOld: false);
        }

        public void Dispose()
        {
            if (HeaderPtr != 0)
                Marshal.FreeHGlobal(HeaderPtr);
            if (_dataHandle.IsAllocated)
                _dataHandle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nuint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nuint Reserved;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveOutOpen(
        out nint hWaveOut,
        uint deviceId,
        ref WaveFormatEx format,
        nint callback,
        nint instance,
        uint flags);

    [DllImport("winmm.dll")]
    private static extern uint waveOutPrepareHeader(nint hWaveOut, nint headerPtr, uint size);

    [DllImport("winmm.dll")]
    private static extern uint waveOutWrite(nint hWaveOut, nint headerPtr, uint size);

    [DllImport("winmm.dll")]
    private static extern uint waveOutReset(nint hWaveOut);

    [DllImport("winmm.dll")]
    private static extern uint waveOutUnprepareHeader(nint hWaveOut, nint headerPtr, uint size);

    [DllImport("winmm.dll")]
    private static extern uint waveOutClose(nint hWaveOut);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateEventW(nint security, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetEvent(nint handle);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
