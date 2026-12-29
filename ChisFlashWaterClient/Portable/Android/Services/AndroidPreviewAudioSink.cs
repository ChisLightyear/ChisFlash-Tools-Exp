using Android.Media;
using ChisFlash.Preview;
using ChisFlash.Preview.Runtime;
using Encoding = Android.Media.Encoding;

namespace ChisFlashWaterClient.AndroidApp.Services;

/// <summary>
/// Android 原生 AudioTrack 流式音频输出后端（独立写线程 + Pause -> Flush -> Release）。
/// </summary>
public sealed class AndroidPreviewAudioSink : IPreviewAudioSink
{
    private AudioRingBuffer _ringBuffer = new(32768 * 2);
    private AudioTrack? _track;
    private CancellationTokenSource? _cts;
    private Thread? _pumpThread;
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
        ReleaseTrack();
        if (_disposed) return;

        SampleRate = Math.Clamp(sampleRate, 8000, 96000);
        _ringBuffer = new AudioRingBuffer(Math.Max(8192, (SampleRate / 4) * 2));

        try
        {
            int minBytes = AudioTrack.GetMinBufferSize(SampleRate, ChannelOut.Stereo, Encoding.Pcm16bit);
            if (minBytes <= 0)
            {
                _available = false;
                _statusNote = $"AudioTrack minBytes={minBytes}";
                return;
            }
            int bufferBytes = Math.Max(minBytes * 2, SampleRate / 10 * 4);

            var attrs = new AudioAttributes.Builder()
                ?.SetUsage(AudioUsageKind.Game)
                ?.SetContentType(AudioContentType.Music)
                ?.Build();
            var format = new AudioFormat.Builder()
                ?.SetEncoding(Encoding.Pcm16bit)
                ?.SetSampleRate(SampleRate)
                ?.SetChannelMask(ChannelOut.Stereo)
                ?.Build();

            if (attrs is null || format is null)
            {
                _available = false;
                _statusNote = "AudioFormat init failed";
                return;
            }

            _track = new AudioTrack.Builder()
                .SetAudioAttributes(attrs)
                .SetAudioFormat(format)
                .SetBufferSizeInBytes(bufferBytes)
                .SetTransferMode(AudioTrackMode.Stream)
                .Build();

            if (_track.State != AudioTrackState.Initialized)
            {
                _track.Release();
                _track.Dispose();
                _track = null;
                _available = false;
                _statusNote = "AudioTrack not initialized";
                return;
            }

            _track.Play();
            var cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            _cts = cts;
            _available = true;
            _statusNote = $"AudioTrack {SampleRate} Hz";
            _pumpThread = new Thread(() => PumpLoop(token))
            {
                IsBackground = true,
                Name = "ChisFlash.Preview.AudioTrack",
            };
            _pumpThread.Start();
        }
        catch (Exception ex)
        {
            _available = false;
            _statusNote = ex.Message;
            ReleaseTrack();
        }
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
            var track = _track;
            if (track is null) return;
            var scratch = new short[1024];

            while (!token.IsCancellationRequested)
            {
                if (_muted)
                {
                    _ringBuffer.Clear();
                    Thread.Sleep(15);
                    continue;
                }

                int read = _ringBuffer.Read(scratch);
                if (read <= 0)
                {
                    Thread.Sleep(5);
                    continue;
                }

                int offset = 0;
                while (offset < read && !token.IsCancellationRequested)
                {
                    int written = track.Write(scratch, offset, read - offset);
                    if (written <= 0)
                    {
                        Thread.Sleep(5);
                        break;
                    }
                    offset += written;
                }
            }
        }
        catch
        {
            // 防止后台音频线程异常击穿应用
        }
    }

    private void ReleaseTrack()
    {
        _available = false;
        var cts = _cts;
        _cts = null;
        cts?.Cancel();

        var track = _track;
        _track = null;
        // 先解除阻塞中的 AudioTrack.Write()，再等待写线程退出。
        if (track is not null)
        {
            try { track.Pause(); } catch { }
            try { track.Flush(); } catch { }
            try { track.Stop(); } catch { }
        }

        bool joined = true;
        if (_pumpThread is { } thread)
        {
            joined = thread.Join(800);
            _pumpThread = null;
        }
        cts?.Dispose();

        if (track is not null && joined)
        {
            try { track.Release(); } catch { }
            try { track.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseTrack();
    }
}
