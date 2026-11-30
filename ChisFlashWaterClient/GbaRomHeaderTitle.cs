using System.Text;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

internal static class GbaRomHeaderTitle
{
    internal const int Capacity = 12;

    internal static void Write(Span<byte> rom, string title)
    {
        Span<byte> field = rom.Slice(0xA0, Capacity);
        field.Clear();
        Encoding.ASCII.GetBytes(title, field);
        CompilationBuilder.WriteGbaHeaderComplement(rom);
    }
}
