using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private ClientReleaseUpdate? availableUpdate;
    private bool checkingForUpdates;
    private CancellationTokenSource? automaticGbaMenuSync;

    private void CancelAutoGbaMenuSync()
    {
        if (automaticGbaMenuSync is null) return;
        try { automaticGbaMenuSync.Cancel(); } catch { }
        automaticGbaMenuSync = null;
    }

    private async Task AutoSyncGbaMenuAsync()
    {
        if (!AppConfigService.LoadGbaMenuAutoSync() || automaticGbaMenuSync is { IsCancellationRequested: false }) return;

        using var cancellation = new CancellationTokenSource();
        automaticGbaMenuSync = cancellation;
        try
        {
            var summary = await GbaMenuSync.SyncLatestAsync(cancellationToken: cancellation.Token).ConfigureAwait(false);
            if (summary is not null)
                Dispatcher.UIThread.Post(() =>
                    AddLog(Tf("ui", "sync_gba_menu_done", "Menu sync complete: {0}", $"{summary.Tag} ({summary.FormatDetails()})")));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException
            or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
        {
            Dispatcher.UIThread.Post(() =>
                AddLog(Tf("ui", "auto_sync_gba_menu_failed", "Automatic menu sync failed: {0}", ex.Message)));
        }
        finally
        {
            if (automaticGbaMenuSync == cancellation) automaticGbaMenuSync = null;
        }
    }

    private static string T(string section, string key, string fallback) => LocalizedText.T(section, key, fallback);
    private static string Tf(string section, string key, string fallback, params object[] args) => LocalizedText.Tf(section, key, fallback, args);

    private async Task ShowReleaseNotesOnFirstLaunchAsync()
    {
        string version = DesktopApp.DisplayVersion;
        string key = "release_notes_" + version.Replace(" Beta", "", StringComparison.OrdinalIgnoreCase).Trim().Replace(' ', '_');
        if (AppConfigService.HasSeenReleaseNotes(version)) return;
        string notes = T("updates", key, string.Empty);
        if (string.IsNullOrWhiteSpace(notes)) return;

        var panel = new StackPanel { Spacing = 18 };
        var dialog = Dialog(Tf("updates", "release_notes_title", "What's new in {0}", version), panel, 560);
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 380,
            Content = new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, LineHeight = 22 },
        });
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 9 };
        var okBtn = new Avalonia.Controls.Button { Content = TClient("desk_ok", "OK"), Classes = { "primary" }, IsDefault = true };
        var ghBtn = new Avalonia.Controls.Button { Content = T("updates", "release_notes_github", "View releases on GitHub"), IsCancel = true };
        okBtn.Click += (_, _) => dialog.Close(1);
        ghBtn.Click += (_, _) => dialog.Close(2);
        buttons.Children.Add(okBtn);
        buttons.Children.Add(ghBtn);
        panel.Children.Add(buttons);
        int choice = await dialog.ShowDialog<int>(this);
        AppConfigService.MarkReleaseNotesSeen(version);
        if (choice == 2) OpenReleasesPage(ClientReleaseUpdate.ReleasesPage);
    }

    private async Task CheckForUpdatesAsync(bool showResult)
    {
        if (checkingForUpdates) return;
        checkingForUpdates = true;
        try
        {
            if (showResult)
                Status.Text = T("updates", "checking", "Checking for updates…");

            Version? currentVersion = ClientReleaseUpdate.ParseVersion(DesktopApp.DisplayVersion);
            if (currentVersion is null)
            {
                if (showResult) ShowError(new InvalidOperationException(T("updates", "invalid_version", "Could not read the current client version.")));
                return;
            }

            ClientReleaseUpdate? latest = await ClientReleaseUpdate.FetchLatestAsync();
            if (latest is null)
            {
                if (showResult)
                    await Ask(T("updates", "title", "Client Updates"),
                        T("updates", "no_package", "No downloadable package was found on the public releases page."),
                        false, TClient("desk_ok", "OK"));
                return;
            }

            if (latest.Version <= currentVersion)
            {
                availableUpdate = null;
                BuildMenus();
                if (showResult)
                    await Ask(T("updates", "title", "Client Updates"),
                        Tf("updates", "up_to_date", "You are on v{0}. No newer release was found.", DesktopApp.DisplayVersion),
                        false, TClient("desk_ok", "OK"));
                return;
            }

            availableUpdate = latest;
            BuildMenus();
            AddLog($"{T("updates", "title", "Client Updates")}: {DesktopApp.DisplayVersion} → {latest.Tag}");
            if (showResult)
                await PromptInstallUpdateAsync(latest);
        }
        catch (Exception ex)
        {
            AddLog(Tf("updates", "failed", "Update check failed.\n{0}", ex.Message).Replace('\n', ' '));
            if (showResult)
                await Ask(T("updates", "title", "Client Updates"),
                    Tf("updates", "failed", "Update check failed.\n{0}", ex.Message),
                    false, TClient("desk_ok", "OK"));
        }
        finally
        {
            checkingForUpdates = false;
        }
    }

    private async Task PromptInstallUpdateAsync(ClientReleaseUpdate update)
    {
        string versionLabel = update.IsPrerelease
            ? Tf("updates", "preview", "{0} (pre-release)", update.Tag)
            : update.Tag;

        if (Environment.ProcessPath is null)
        {
            int choice = await Ask(
                T("updates", "title", "Client Updates"),
                Tf("updates", "available", "Current version: {0}\nAvailable version: {1}\n\nOpen the GitHub download page?",
                    DesktopApp.DisplayVersion, versionLabel),
                false,
                T("updates", "release_notes_github", "View releases on GitHub"),
                TClient("desk_cancel", "Cancel"));
            if (choice == 1) OpenReleasesPage(update.DownloadPage);
            return;
        }

        int answer = await Ask(
            T("updates", "title", "Client Updates"),
            Tf("updates", "install_prompt", "Update client from {0} to {1}?\n\nConfirmed updates download, install and restart automatically. Unsaved workspace changes will be lost.",
                DesktopApp.DisplayVersion, versionLabel),
            false,
            TClient("desk_continue", "Continue"),
            T("updates", "release_notes_github", "View releases on GitHub"),
            TClient("desk_cancel", "Cancel"));

        if (answer == 2)
        {
            OpenReleasesPage(update.DownloadPage);
            return;
        }
        if (answer != 1) return;
        if (busy)
        {
            await Ask(T("updates", "title", "Client Updates"),
                T("updates", "busy", "Wait for the current operation to finish before installing an update."),
                false, TClient("desk_ok", "OK"));
            return;
        }

        await Run(async () =>
        {
            string exe = Environment.ProcessPath!;
            string stage = await DesktopUpdateInstaller.PreparePackageAsync(
                exe,
                update.AssetName,
                (stream, onProgress, ct) => update.DownloadPackageAsync(stream, onProgress, ct),
                (done, total) => Dispatcher.UIThread.Post(() =>
                {
                    string dlText = Tf("updates", "downloading", "Downloading and preparing {0}…", update.Tag);
                    double pct = total is > 0 ? Math.Clamp(100.0 * done / total.Value, 0, 100) : 0;
                    Status.Text = total is > 0 ? $"{dlText} {pct:0}%" : $"{dlText} {done / 1048576d:0.0} MiB";
                }),
                operation!.Token);

            DesktopUpdateInstaller.StartInstaller(exe, stage);
            Dispatcher.UIThread.Post(Close);
        }, true);
    }

    private void OpenReleasesPage(string url)
    {
        try
        {
            DesktopUpdateInstaller.OpenUrl(url);
        }
        catch (Exception ex)
        {
            ShowError(new InvalidOperationException(
                Tf("updates", "release_notes_link_failed", "Could not open GitHub.\n{0}", ex.Message)));
        }
    }
}
