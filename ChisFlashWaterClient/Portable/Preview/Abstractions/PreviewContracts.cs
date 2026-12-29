namespace ChisFlash.Preview;

public enum PreviewPlatform
{
    Gba,
    Gb,
    Gbc,
}

public enum PreviewPixelFormat
{
    Xrgb1555 = 0,
    Xrgb8888 = 1,
    Rgb565 = 2,
}

[Flags]
public enum PreviewButtons : uint
{
    None = 0,
    B = 1u << 0,
    Y = 1u << 1,
    Select = 1u << 2,
    Start = 1u << 3,
    Up = 1u << 4,
    Down = 1u << 5,
    Left = 1u << 6,
    Right = 1u << 7,
    A = 1u << 8,
    X = 1u << 9,
    L = 1u << 10,
    R = 1u << 11,
}

public sealed record PreviewCartridgeImage(
    PreviewPlatform Platform,
    string Title,
    byte[] RomBytes,
    string SuggestedFileName,
    bool IsVirtualMenuPreview,
    string? Notice = null);

public sealed record PreviewCoreDescriptor(
    string Id,
    string DisplayName,
    string License,
    PreviewPlatform[] SupportedPlatforms,
    string LibraryBaseName,
    string ProviderId,
    string? LibraryPath = null,
    string? Version = null,
    string? DownloadUrl = null,
    bool IsUserProvided = false,
    bool IsRecommended = false,
    string? SourceNote = null)
{
    public bool IsInstalled => !string.IsNullOrWhiteSpace(LibraryPath) && File.Exists(LibraryPath);

    public bool Supports(PreviewPlatform platform)
    {
        if (SupportedPlatforms.Length == 0) return true;
        foreach (var item in SupportedPlatforms)
        {
            if (item == platform) return true;
            if (platform is PreviewPlatform.Gb or PreviewPlatform.Gbc && item is PreviewPlatform.Gb or PreviewPlatform.Gbc)
                return true;
        }
        return false;
    }
}

public readonly record struct PreviewAvInfo(
    int BaseWidth,
    int BaseHeight,
    int MaxWidth,
    int MaxHeight,
    float AspectRatio,
    double Fps,
    double SampleRate);

public sealed record PreviewVideoFrame(int Width, int Height, byte[] BgraPixels);

public interface IPreviewAudioSink : IDisposable
{
    bool IsAvailable { get; }
    bool Muted { get; set; }
    int SampleRate { get; }
    string StatusNote { get; }
    void Configure(int sampleRate);
    void SubmitSamples(ReadOnlySpan<short> interleavedStereoPcm);
    void Clear();
}

public interface IPreviewEmulatorCore : IDisposable
{
    PreviewCoreDescriptor Descriptor { get; }
    PreviewAvInfo AvInfo { get; }
    void Load(PreviewCartridgeImage image, IReadOnlyDictionary<string, string>? options = null);
    void SetInputState(PreviewButtons buttons);
    void RunFrame(IPreviewAudioSink? audioSink, out bool hasNewVideoFrame);
    bool TryCopyLatestFrame(ref byte[] destination, out int width, out int height);
    void Reset();
}

public interface IPreviewCoreProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    IReadOnlyList<PreviewCoreDescriptor> DiscoverCores(PreviewPlatform platform);
    IPreviewEmulatorCore CreateCore(PreviewCoreDescriptor descriptor);
}

public sealed record PreviewCoreInstallProgress(
    string Stage,
    long BytesReceived,
    long? TotalBytes)
{
    public double? Fraction => TotalBytes is > 0 ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0d, 1d) : null;
}

public sealed record PreviewCoreInstallResult(
    bool Succeeded,
    string? LibraryPath,
    string? ErrorMessage,
    string? Version = null);
