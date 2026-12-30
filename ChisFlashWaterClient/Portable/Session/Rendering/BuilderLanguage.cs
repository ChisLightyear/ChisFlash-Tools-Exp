namespace GbaMultiMenuBuilder.Services;

// 合卡器的中文菜单格式以 zh_CN 为固定标记，与宿主系统的显示语言无关。
internal static class LanguageService
{
    internal const string DefaultLanguageCode = "zh_CN";
}

internal static class AppConfigService
{
    internal static string LoadLanguageCode() => ChisFlashWaterClient.Services.LocalizedText.CurrentLanguage.Code;
}
