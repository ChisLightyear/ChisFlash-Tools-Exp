using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ChisFlashWaterClient.AndroidApp.Views;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp;

public sealed partial class App : Avalonia.Application
{
    public static MainActivity? Activity { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        try { LocalizedText.Initialize(LanguageService.Load()); } catch { }
        if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new MainView();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
