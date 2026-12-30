using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private string ShellText(string zh, string en) => language.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;
}
