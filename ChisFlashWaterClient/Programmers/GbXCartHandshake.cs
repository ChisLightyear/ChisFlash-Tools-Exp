using System.Buffers.Binary;
using System.IO.Ports;
using System.Text;

namespace ChisFlashWaterClient.Programmers;

internal readonly record struct GbXCartFirmware(byte Board, int LkVersion, string Name, bool CanControlPower);
internal sealed record GbXCartConnection(GbXCartProgrammer Programmer, GbXCartFirmware Firmware);

internal static class GbXCartHandshake
{
    internal const int BaseBaudRate = 1_000_000;
    internal const int FastBaudRate = 1_500_000;

    // v1.3 使用 FlashGBX 5.1 的 L1 识别，v1.4 沿用 5.2.1 的 PCB、原厂固件和 LK 查询。
    internal static GbXCartConnection? TryOpen(ISerialLink port, int baudRate)
    {
        port.BaudRate = baudRate;
        port.ReadTimeout = 75;
        port.Open();
        port.DiscardInBuffer();
        port.DiscardOutBuffer();

        GbXCartConnection? connection;
        try { connection = ReadIdentity(port, baudRate); }
        catch (TimeoutException) { connection = null; }
        if (connection is null) port.Close();
        return connection;
    }

    private static GbXCartConnection? ReadIdentity(ISerialLink port, int baudRate)
    {
        Send(port, [0x68]);
        byte board = (byte)port.ReadByte();
        var programmer = ProgrammerModules.ResolveGbXCartBoard(board);
        if (programmer is null || !programmer.SupportsFastBaud && baudRate != BaseBaudRate) return null;

        port.ReadTimeout = 1000;
        Send(port, [0x56]);
        int originalFirmware = port.ReadByte();
        // XMAS 和 Mini 虽使用旧版传输参数，但按 PCB 编号走新版原厂版本判别。
        if (board == 2 && originalFirmware == 2 || board >= 5 && originalFirmware == 0) return null;
        if (board < 5 && originalFirmware != 0)
            return new(programmer, new(board, 0, string.Empty, false));

        Send(port, [0xA1]);
        if (port.ReadByte() != 8) return null;
        byte[] identity = ReadExact(port, 8);
        if (identity[0] != (byte)'L' || identity[3] != board) return null;

        int version = BinaryPrimitives.ReadUInt16BigEndian(identity.AsSpan(1));
        if (version < 12) return new(programmer, new(board, version, string.Empty, programmer.SupportsFastBaud));

        string name = Encoding.UTF8.GetString(ReadExact(port, port.ReadByte())).Trim('\0', ' ');
        byte[] capabilities = ReadExact(port, 2);
        if (!MatchesLkName(board, name)) return null;
        return new(programmer, new(board, version, name, (capabilities[0] & 1) != 0));
    }

    internal static bool MatchesLkName(byte board, string name) =>
        name.Equals("GBxCart RW", StringComparison.OrdinalIgnoreCase) ||
        board == 101 && name.Equals("GBxCart RW Pro", StringComparison.OrdinalIgnoreCase);

    internal static byte[] ReadExact(ISerialLink port, int size)
    {
        byte[] buffer = new byte[size];
        for (int offset = 0; offset < size;)
            offset += port.Read(buffer, offset, size - offset);
        return buffer;
    }

    internal static void Send(ISerialLink port, byte[] data) => port.Write(data, 0, data.Length);
}
