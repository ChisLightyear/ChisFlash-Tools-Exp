using System.Diagnostics;

namespace ChisFlash.Preview.Runtime;

/// <summary>
/// 驱动模拟器核心的后台帧调度会话。
/// 按真实 AvInfo.Fps 节拍运行，UI 线程绝不阻塞等待模拟循环。
/// </summary>
public sealed class PreviewSession : IAsyncDisposable
{
    private readonly IPreviewEmulatorCore _core;
    private readonly IPreviewAudioSink _audioSink;
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _cts = new();

    private Task? _loopTask;
    private volatile bool _paused;
    private volatile bool _resetRequested;
    private PreviewButtons _buttons;
    private long _frameCounter;
    private bool _disposed;
    private byte[] _snapshotBuffer = [];

    public event Action<int, int>? FrameReady;
    public event Action<Exception>? Faulted;

    public PreviewCoreDescriptor CoreDescriptor => _core.Descriptor;
    public PreviewAvInfo AvInfo => _core.AvInfo;
    public IPreviewAudioSink AudioSink => _audioSink;
    public long FrameCount => Interlocked.Read(ref _frameCounter);
    public bool IsPaused => _paused;
    public bool Muted
    {
        get => _audioSink.Muted;
        set
        {
            _audioSink.Muted = value;
            if (value) _audioSink.Clear();
        }
    }

    public PreviewSession(IPreviewEmulatorCore core, IPreviewAudioSink audioSink)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _audioSink = audioSink ?? throw new ArgumentNullException(nameof(audioSink));
    }

    public void Start(PreviewCartridgeImage image, IReadOnlyDictionary<string, string>? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loopTask is not null)
            throw new InvalidOperationException("Preview session is already started.");

        try
        {
            _core.Load(image, options);
            _audioSink.Configure((int)Math.Round(_core.AvInfo.SampleRate));

            _loopTask = Task.Factory.StartNew(
                RunLoop,
                _cts.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
        catch
        {
            lock (_stateLock)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    try { _audioSink.Clear(); } catch { }
                    try { _audioSink.Dispose(); } catch { }
                    try { _core.Dispose(); } catch { }
                    _cts.Dispose();
                }
            }
            throw;
        }
    }

    public void SetButtons(PreviewButtons buttons)
    {
        _buttons = buttons;
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused) _audioSink.Clear();
    }

    public void RequestReset()
    {
        _resetRequested = true;
        _audioSink.Clear();
    }

    public bool TryCopyLatestFrame(ref byte[] destination, out int width, out int height)
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                width = 0;
                height = 0;
                return false;
            }
            return _core.TryCopyLatestFrame(ref destination, out width, out height);
        }
    }

    public PreviewVideoFrame? CaptureSnapshotFrame()
    {
        if (!TryCopyLatestFrame(ref _snapshotBuffer, out int width, out int height))
            return null;
        int len = width * height * 4;
        var copy = new byte[len];
        Buffer.BlockCopy(_snapshotBuffer, 0, copy, 0, len);
        return new PreviewVideoFrame(width, height, copy);
    }

    private void RunLoop()
    {
        var sw = Stopwatch.StartNew();
        double fps = _core.AvInfo.Fps is > 1.0 and < 240.0 ? _core.AvInfo.Fps : 59.7275;
        long frameTicks = Math.Max(1L, (long)Math.Round(Stopwatch.Frequency / fps));
        long nextTick = sw.ElapsedTicks;

        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (_paused)
                {
                    Thread.Sleep(16);
                    nextTick = sw.ElapsedTicks + frameTicks;
                    continue;
                }

                if (_resetRequested)
                {
                    _resetRequested = false;
                    _core.Reset();
                }

                _core.SetInputState(_buttons);
                _core.RunFrame(_audioSink, out bool hasNewFrame);
                Interlocked.Increment(ref _frameCounter);

                if (hasNewFrame)
                    FrameReady?.Invoke(_core.AvInfo.BaseWidth, _core.AvInfo.BaseHeight);

                if (_core is Libretro.LibretroCore { ShutdownRequested: true })
                    break;

                nextTick += frameTicks;
                long now = sw.ElapsedTicks;
                long remaining = nextTick - now;
                if (remaining > 0)
                {
                    double ms = remaining * 1000.0 / Stopwatch.Frequency;
                    if (ms >= 2.0)
                        Thread.Sleep((int)ms - 1);
                    while (!_cts.IsCancellationRequested && sw.ElapsedTicks < nextTick)
                        Thread.SpinWait(32);
                }
                else if (-remaining > frameTicks * 5)
                {
                    // 落后过多时重新对齐时钟，避免连续狂追帧。
                    nextTick = now;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Faulted?.Invoke(ex);
        }
    }

    public async Task StopAsync()
    {
        if (_disposed) return;
        _cts.Cancel();

        if (_loopTask is { } task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // 错误已通过 Faulted 事件上报。
            }
        }

        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            try { _audioSink.Clear(); } catch { }
            try { _audioSink.Dispose(); } catch { }
            try { _core.Dispose(); } catch { }
            _cts.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
