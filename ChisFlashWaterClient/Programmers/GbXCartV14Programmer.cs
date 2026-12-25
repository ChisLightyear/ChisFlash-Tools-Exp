using System.IO.Ports;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class GbXCartV14Programmer : GbXCartProgrammer
{
    internal override LkBoardProfile Profile(GbXCartFirmware firmware, int baudRate) =>
        new GbXCartV14Profile(firmware, baudRate);

    internal override bool MatchesBoard(byte board) => board is 5 or 6 or 101;
    internal override bool SupportsFastBaud => true;

    internal override ProgrammerCapabilities DescribeCapabilities(ProgrammerRuntimeInfo? runtime = null) =>
        LkCapabilities(runtime, cameraClock: runtime?.PcbBoard is null or 5 or 6 or 101);

    internal override string DisplayName(string? pnpDeviceId) => "GBxCart RW v1.4";

    internal override void ValidateFirmware(GbXCartFirmware firmware)
    {
        if (firmware.LkVersion == 0)
            throw new NotSupportedException(ClientText.T("client", "gbxcart_v14_lk_required", "GBxCart RW v1.4 requires FlashGBX LK firmware."));
    }

    internal override void ConfigurePort(ISerialLink port, GbXCartFirmware firmware)
    {
        if (port.BaudRate != GbXCartHandshake.FastBaudRate)
        {
            GbXCartHandshake.Send(port, [0x3E]);
            port.BaseStream.Flush();
            port.BaudRate = GbXCartHandshake.FastBaudRate;
        }
        if (firmware.LkVersion >= 16)
        {
            // FlashGBX 默认使用未启用 UART ACK 流控的字节流。
            GbXCartHandshake.Send(port, [0xFF, 0x18, 0xFF, 0x18, 0xFF, 0x18]);
            port.BaseStream.Flush();
            Thread.Sleep(200);
            port.DiscardInBuffer();
        }
    }

    internal override void PrepareCart(ISerialLink port, bool gb, GbXCartFirmware firmware, Action<byte[]> command)
    {
        if (!firmware.CanControlPower)
        {
            if (firmware.LkVersion >= 12)
                command([0xF5, 0x40, 0, 0, 0, gb ? (byte)1 : (byte)0]);
            return;
        }
        if (firmware.LkVersion < 12)
        {
            GbXCartHandshake.Send(port, [0x5D]);
            if (port.ReadByte() == 0)
            {
                GbXCartHandshake.Send(port, [0x2F]);
                Thread.Sleep(1000);
                port.DiscardInBuffer();
            }
            return;
        }

        GbXCartHandshake.Send(port, [0xF4]);
        if (port.ReadByte() != 0) return;
        command([gb ? (byte)0xA3 : (byte)0xA2]);
        if (GbXCartHandshake.MatchesLkName(firmware.Board, firmware.Name))
        {
            // FlashGBX 等待 v1.4 上电时串入的字节结束，再取最后一个 ACK。
            GbXCartHandshake.Send(port, [0xF2]);
            Thread.Sleep(200);
            WaitForPowerAck(port);
        }
        else command([0xF2]);
        GbXCartHandshake.Send(port, [0xF4]);
        port.ReadByte();
        command([gb ? (byte)0xB4 : (byte)0xC9]);
        if (GbXCartHandshake.MatchesLkName(firmware.Board, firmware.Name))
            command(gb ? [0xB2, 0, 0, 0, 0, 0xFF] : [0xC2, 0, 0, 0, 0, 0, 0xFF]);
    }

    private static void WaitForPowerAck(ISerialLink port)
    {
        for (int remaining = 10; remaining > 0; remaining--)
        {
            int available = port.BytesToRead;
            if (available == 0)
            {
                Thread.Sleep(100);
                continue;
            }
            byte[] reply = GbXCartHandshake.ReadExact(port, available);
            if (reply[^1] == 1) return;
            GbXCartHandshake.Send(port, [0xF4]);
            Thread.Sleep(50);
        }
        throw new IOException(ClientText.T("client", "gbxcart_power_on_failed", "GBxCart RW could not power on the cartridge."));
    }
}
