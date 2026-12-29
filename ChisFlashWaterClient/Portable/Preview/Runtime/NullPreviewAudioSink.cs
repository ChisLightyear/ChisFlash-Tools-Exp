namespace ChisFlash.Preview.Runtime;

public sealed class NullPreviewAudioSink : IPreviewAudioSink
{
    public NullPreviewAudioSink(string statusNote = "Audio unavailable")
    {
        StatusNote = statusNote;
    }

    public bool IsAvailable => false;
    public bool Muted { get; set; }
    public int SampleRate { get; private set; } = 32768;
    public string StatusNote { get; }

    public void Configure(int sampleRate)
    {
        SampleRate = sampleRate;
    }

    public void SubmitSamples(ReadOnlySpan<short> interleavedStereoPcm)
    {
    }

    public void Clear()
    {
    }

    public void Dispose()
    {
    }
}
