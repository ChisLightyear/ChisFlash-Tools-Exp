using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace ChisFlashWaterClient;

static class Program
{
    private static int unhandledDialogShowing;

    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
#if CLIENT_SINGLE_EXE
        if (args.Length > 0)
        {
            try { if (Services.ClientUpdateInstaller.HandleStartup(args)) return; }
            catch (Exception ex)
            {
                ShowUnhandledException(ex);
                if (args[0] != "--finish-client-update") return;
            }
        }
#endif
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, args) => RecoverFromUiThreadException(args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => ShowUnhandledException(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            RecoverFromUiThreadException(args.Exception);
            args.SetObserved();
        };

        ApplicationConfiguration.Initialize();
#if CLIENT_SINGLE_EXE
        // 用户单独复制 EXE 时也预留本地封面目录。
        GbaCoverCatalog.FindCatalogDirectory();
#endif
        Application.Run(new Form1());
    }

    private static void RecoverFromUiThreadException(Exception exception)
    {
        Debug.WriteLine(exception);

        try
        {
            Form1? mainForm = Application.OpenForms
                .OfType<Form1>()
                .FirstOrDefault(form => !form.IsDisposed && !form.Disposing);
            if (mainForm is not null)
            {
                mainForm.RecoverFromUiException(exception);
                return;
            }
        }
        catch
        {
        }

        ShowUnhandledException(exception);
    }

    private static void ShowUnhandledException(Exception? exception)
    {
        Exception actual = exception?.GetBaseException() ?? exception ?? new Exception("Unknown error.");
        Debug.WriteLine(actual);

        if (Interlocked.Exchange(ref unhandledDialogShowing, 1) != 0)
        {
            return;
        }

        try
        {
            string heading;
            try
            {
                heading = Services.LocalizedText.T("client", "unhandled_exception", "The application encountered an unhandled exception.");
            }
            catch
            {
                // 语言资源加载失败时仍显示异常，避免错误窗口再次依赖同一资源。
                heading = "The application encountered an unhandled exception.";
            }
            string message = string.IsNullOrWhiteSpace(actual.Message)
                ? heading
                : actual.Message;

            MessageBox.Show(
                $"{heading}\n\n{message}",
                AppDisplayInfo.EnglishTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref unhandledDialogShowing, 0);
        }
    }
}

internal static class AppDisplayInfo
{
    public static string Version { get; } = ResolveVersion();

    public static string EnglishTitle => $"ChisFlash Water Client v{Version} Test Build";

    public static string ChineseTitle => $"ChisFlash 水线客户端 v{Version} 测试版";

    private static string ResolveVersion()
    {
        string? informationalVersion = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            return informationalVersion.Split('+', 2)[0].Trim();
        }

        string versionText = Application.ProductVersion ?? "0.0";

        versionText = versionText.Split('+', 2)[0];
        if (System.Version.TryParse(versionText, out var version))
        {
            if (version.Build == 0 && version.Revision < 0)
            {
                return $"{version.Major}.{version.Minor}";
            }

            if (version.Revision < 0)
            {
                return $"{version.Major}.{version.Minor}.{version.Build}";
            }
        }

        return versionText;
    }
}
