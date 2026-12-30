using Avalonia.Threading;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private ClientReleaseUpdate? availableUpdate;
    private bool checkingForUpdates;
    private CancellationTokenSource? autoMenuSyncCts;

    private void CancelAutoGbaMenuSync()
    {
        if (autoMenuSyncCts is null) return;
        try { autoMenuSyncCts.Cancel(); } catch { }
        autoMenuSyncCts = null;
    }

    private Task ShowReleaseNotesOnFirstLaunchAsync()
    {
        string version = App.Activity?.GetDisplayVersion() ?? "2.046 r53";
        if (AppConfigService.HasSeenReleaseNotes(version)) return Task.CompletedTask;
        string key = "release_notes_" + version.Replace(" Beta", "", StringComparison.OrdinalIgnoreCase).Trim().Replace(' ', '_');
        string notes = LocalizedText.T("updates", key, string.Empty);
        if (string.IsNullOrWhiteSpace(notes)) return Task.CompletedTask;

        ShowModalWithCancel(
            LocalizedText.Tf("updates", "release_notes_title", "What's new in {0}", version),
            body =>
            {
                body.Children.Add(new Avalonia.Controls.ScrollViewer
                {
                    MaxHeight = 320,
                    Content = new Avalonia.Controls.TextBlock
                    {
                        Text = notes,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                        FontSize = 13,
                        LineHeight = 20,
                    },
                });
            },
            onCancel: () => AppConfigService.MarkReleaseNotesSeen(version),
            (LocalizedText.T("updates", "release_notes_github", "View releases on GitHub"), "", () =>
            {
                AppConfigService.MarkReleaseNotesSeen(version);
                CloseModal();
                try { App.Activity?.OpenUrl(ClientReleaseUpdate.ReleasesPage); }
                catch (Exception ex) { AddLog(ex.Message); }
            }),
            (TM("btn_ok", "OK"), "primary", () =>
            {
                AppConfigService.MarkReleaseNotesSeen(version);
                CloseModal();
            }));
        return Task.CompletedTask;
    }

    private async Task AutoSyncGbaMenuAsync()
    {
        if (!AppConfigService.LoadGbaMenuAutoSync() || autoMenuSyncCts is { IsCancellationRequested: false }) return;

        using var cts = new CancellationTokenSource();
        autoMenuSyncCts = cts;
        try
        {
            var summary = await GbaMenuSync.SyncLatestAsync(cancellationToken: cts.Token).ConfigureAwait(false);
            if (summary is not null)
                Dispatcher.UIThread.Post(() =>
                {
                    AddLog(TMf("menu_auto_sync_done", "GBA menus auto-synced: {0}", $"{summary.Tag} ({summary.FormatDetails()})"));
                    UpdateMenuVersionLabel();
                });
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException
            or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
        {
            Dispatcher.UIThread.Post(() =>
                AddLog(TMf("menu_auto_sync_failed", "Automatic GBA menu sync failed: {0}", ex.Message)));
        }
        finally
        {
            if (autoMenuSyncCts == cts) autoMenuSyncCts = null;
        }
    }

    private async Task CheckForUpdatesAsync(bool showUpToDate)
    {
        if (checkingForUpdates) return;
        checkingForUpdates = true;
        try
        {
            if (showUpToDate)
                AddLog(TM("upd_checking", "Checking for updates…"));

            string displayVer = App.Activity?.GetDisplayVersion() ?? "2.046 r53";
            Version? currentVersion = ClientReleaseUpdate.ParseVersion(displayVer);
            if (currentVersion is null)
            {
                if (showUpToDate)
                    ShowNoticeModal(TM("settings_check_update", "Check for Updates"), TMf("upd_failed", "Update check or download failed: {0}", displayVer));
                return;
            }

            ClientReleaseUpdate? latest = await ClientReleaseUpdate.FetchLatestAsync("-android-arm64.apk");
            if (latest is null || latest.Version <= currentVersion)
            {
                availableUpdate = null;
                BtnUpdateBadge.IsVisible = false;
                if (showUpToDate)
                    ShowNoticeModal(TM("settings_check_update", "Check for Updates"), TMf("upd_up_to_date", "You are on the latest version (v{0}).", displayVer));
                return;
            }

            availableUpdate = latest;
            BtnUpdateBadge.IsVisible = true;
            AddLog($"{TM("upd_available_title", "Update Available")}: {displayVer} → {latest.Tag}");
            if (showUpToDate)
                await PromptInstallAndroidUpdateAsync(latest);
        }
        catch (Exception ex)
        {
            string msg = TMf("upd_failed", "Update check or download failed: {0}", ex.Message);
            AddLog(msg);
            if (showUpToDate)
                ShowNoticeModal(TM("settings_check_update", "Check for Updates"), msg);
        }
        finally
        {
            checkingForUpdates = false;
        }
    }

    private Task PromptInstallAndroidUpdateAsync(ClientReleaseUpdate update)
    {
        string displayVer = App.Activity?.GetDisplayVersion() ?? "2.046 r52";
        ShowModal(
            TM("upd_available_title", "Update Available"),
            body =>
            {
                body.Children.Add(new Avalonia.Controls.TextBlock
                {
                    Text = TMf("upd_available_msg",
                        "Current version: {0}\nLatest version: {1}\n\nDownload the new APK and launch the installer to upgrade?",
                        displayVer, update.Tag),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    FontSize = 13,
                    LineHeight = 20,
                });
            },
            (TM("btn_cancel", "Cancel"), "", CloseModal),
            (TM("upd_btn_github", "Open GitHub"), "", () =>
            {
                CloseModal();
                try { App.Activity?.OpenUrl(update.DownloadPage); }
                catch (Exception ex) { ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message); }
            }),
            (TM("upd_btn_download", "Download & Install"), "primary", () =>
            {
                CloseModal();
                _ = RunSafe(() => DownloadAndInstallApkAsync(update), showProgress: true);
            }));
        return Task.CompletedTask;
    }

    private async Task DownloadAndInstallApkAsync(ClientReleaseUpdate update)
    {
        if (App.Activity is not { } act) return;
        var ct = activeCts?.Token ?? CancellationToken.None;
        string updateDir = Path.Combine(act.CacheDir?.AbsolutePath ?? Path.GetTempPath(), "updates");
        Directory.CreateDirectory(updateDir);
        string apkPath = Path.Combine(updateDir, update.AssetName);

        ProgressStageText.Text = TMf("upd_downloading", "Downloading {0}…", update.Tag);
        ProgressBarMain.IsIndeterminate = false;
        ProgressBarMain.Value = 0;

        await using (var fs = File.Create(apkPath))
        {
            await update.DownloadPackageAsync(fs, (done, total) => Dispatcher.UIThread.Post(() =>
            {
                if (total is > 0)
                {
                    double pct = Math.Clamp(100.0 * done / total.Value, 0, 100);
                    ProgressBarMain.IsIndeterminate = false;
                    ProgressBarMain.Value = pct;
                    ProgressDetailText.Text = $"{done / 1048576d:0.0} / {total.Value / 1048576d:0.0} MiB ({pct:0}%)";
                }
                else
                {
                    ProgressBarMain.IsIndeterminate = true;
                    ProgressDetailText.Text = $"{done / 1048576d:0.0} MiB";
                }
            }), ct);
        }

        ProgressStageText.Text = TM("upd_installing", "Download complete. Launching installer…");
        AddLog(ProgressStageText.Text);
        act.InstallApk(apkPath);
    }
}
