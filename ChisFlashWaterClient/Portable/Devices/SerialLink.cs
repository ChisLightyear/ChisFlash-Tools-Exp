using System.IO.Ports;

namespace ChisFlashWaterClient;

/// <summary>
/// 跨平台串口链路抽象：桌面端默认包装 <see cref="SerialPort"/>，
/// 安卓端可注入基于 Android USB Host（CDC-ACM / CH340）的实现。
/// </summary>
public interface ISerialLink : IDisposable
{
    string PortName { get; }
    int BaudRate { get; set; }
    int ReadTimeout { get; set; }
    int WriteTimeout { get; set; }
    bool DtrEnable { get; set; }
    bool RtsEnable { get; set; }
    bool IsOpen { get; }
    int BytesToRead { get; }
    Stream BaseStream { get; }

    void Open();
    void Close();
    int Read(byte[] buffer, int offset, int count);
    int ReadByte();
    string ReadTo(string value);
    void Write(byte[] buffer, int offset, int count);
    void DiscardInBuffer();
    void DiscardOutBuffer();
}

internal sealed class SystemSerialLink : ISerialLink
{
    private readonly SerialPort inner;

    public SystemSerialLink(string portName)
    {
        inner = new SerialPort
        {
            PortName = portName,
            BaudRate = 115200,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One,
            ReadTimeout = 3000,
            WriteTimeout = 3000,
        };
    }

    public SystemSerialLink(SerialPort existing)
    {
        inner = existing ?? throw new ArgumentNullException(nameof(existing));
    }

    public string PortName => inner.PortName;
    public int BaudRate { get => inner.BaudRate; set => inner.BaudRate = value; }
    public int ReadTimeout { get => inner.ReadTimeout; set => inner.ReadTimeout = value; }
    public int WriteTimeout { get => inner.WriteTimeout; set => inner.WriteTimeout = value; }
    public bool DtrEnable { get => inner.DtrEnable; set => inner.DtrEnable = value; }
    public bool RtsEnable { get => inner.RtsEnable; set => inner.RtsEnable = value; }
    public bool IsOpen => inner.IsOpen;
    public int BytesToRead => inner.BytesToRead;
    public Stream BaseStream => inner.BaseStream;

    public void Open() => inner.Open();
    public void Close() => inner.Close();
    public int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public int ReadByte() => inner.ReadByte();
    public string ReadTo(string value) => inner.ReadTo(value);
    public void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    public void DiscardInBuffer() => inner.DiscardInBuffer();
    public void DiscardOutBuffer() => inner.DiscardOutBuffer();
    public void Dispose() => inner.Dispose();
}

public static class SerialLinkFactory
{
    public static Func<string, ISerialLink> Create { get; set; } = portName => new SystemSerialLink(portName);
    public static Func<IEnumerable<string>>? GetPortNamesOverride { get; set; }

    public static ISerialLink OpenNew(string portName) => Create(portName);
    public static string[] GetPortNames() =>
        GetPortNamesOverride is { } custom ? custom().ToArray() : SerialPort.GetPortNames();
}
