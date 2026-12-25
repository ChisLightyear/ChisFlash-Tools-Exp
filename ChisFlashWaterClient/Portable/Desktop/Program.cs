using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ChisFlashWaterClient.Services;
using System.Reflection;

namespace ChisFlashWaterClient.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (DesktopUpdateInstaller.HandleStartup(args)) return;
        AppBuilder.Configure<DesktopApp>()
            .UsePlatformDetect().WithInterFont().LogToTrace().StartWithClassicDesktopLifetime(args);
    }
}

public sealed partial class DesktopApp : Application
{
    internal static string DisplayVersion { get; } = typeof(DesktopApp).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        LocalizedText.Initialize(LanguageService.Load());
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
