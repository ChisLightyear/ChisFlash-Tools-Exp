using System.IO.Ports;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient.Programmers;

internal sealed class GbXCartV13Programmer : GbXCartProgrammer
{
    internal override bool MatchesBoard(byte board) => board == 4;

    internal override string DisplayName(string? pnpDeviceId) => "GBxCart RW v1.3";

    internal override void ValidateFirmware(GbXCartFirmware firmware)
    {
        if (firmware.LkVersion != 1)
            throw new NotSupportedException(ClientText.T("client", "gbxcart_v13_l1_required", "GBxCart RW v1.3 requires FlashGBX LK L1 firmware."));
    }

    internal override void PrepareCart(SerialPort port, bool gb, GbXCartFirmware firmware, Action<byte[]> command)
    {
        // v1.3 的 L1 不能控制卡带电源，GB 读取沿用原版的 MBC 复位。
        if (gb) command([0xB4]);
    }
}
