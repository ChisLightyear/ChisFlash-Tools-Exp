using System.IO.Ports;

namespace ChisFlashWaterClient.Programmers;

internal abstract class GbXCartProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Gbx)
{
    internal abstract bool MatchesBoard(byte board);
    internal virtual bool SupportsFastBaud => false;
    internal abstract void ValidateFirmware(GbXCartFirmware firmware);
    internal abstract void PrepareCart(SerialPort port, bool gb, GbXCartFirmware firmware, Action<byte[]> command);

    internal virtual void ConfigurePort(SerialPort port, GbXCartFirmware firmware) { }

    internal override ProgrammerModule ConfirmPort(string portName)
    {
        using var connection = new WaterDeviceProtocol(portName);
        Open(connection, initializeCartPower: false);
        return this;
    }

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) => protocol.OpenGbXCart(this);
}
