using System.IO.Ports;

namespace ChisFlashWaterClient.Programmers;

internal abstract class GbXCartProgrammer() : ProgrammerModule(
    ProgrammerWorkflow.BeggarCompatible, ProgrammerModeSupport.GbaAndGbc, ProgrammerProtocol.Gbx)
{
    internal abstract LkBoardProfile Profile(GbXCartFirmware firmware, int baudRate);
    internal abstract bool MatchesBoard(byte board);
    internal virtual bool SupportsFastBaud => false;
    internal abstract void ValidateFirmware(GbXCartFirmware firmware);
    internal abstract void PrepareCart(ISerialLink port, bool gb, GbXCartFirmware firmware, Action<byte[]> command);

    internal virtual void ConfigurePort(ISerialLink port, GbXCartFirmware firmware) { }

    internal override void Open(WaterDeviceProtocol protocol, bool initializeCartPower) => protocol.OpenGbXCart(this);
}
