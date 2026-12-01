using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private ToolStripMenuItem menuHelp = null!;
    private ToolStripMenuItem menuCheckForUpdates = null!;
    private ToolStripMenuItem menuAutoUpdateClient = null!;
    private ToolStripMenuItem menuSyncGbaMenu = null!;
    private ToolStripMenuItem menuAutoSyncGbaMenu = null!;
    private ClientReleaseUpdate? availableUpdate;
    private bool checkingForUpdates;

    private string GetUnseenReleaseNotes()
    {
        string version = AppDisplayInfo.Version;
        return AppConfigService.HasSeenReleaseNotes(version)
            ? string.Empty
            : T("updates", "release_notes_" + version.Replace(' ', '_'), string.Empty);
    }

    private void ShowReleaseNotesOnFirstLaunch()
    {
        string notes = GetUnseenReleaseNotes();
        if (string.IsNullOrWhiteSpace(notes)) return;

        using var dialog = CreateReleaseNotesDialog(notes);
        dialog.ShowDialog(this);
        AppConfigService.MarkReleaseNotesSeen(AppDisplayInfo.Version);
    }

    private Form CreateReleaseNotesDialog(string notes)
    {
        var dialog = new Form
        {
            Text = Tf("updates", "release_notes_title", "What's new in {0}", AppDisplayInfo.Version),
            Font = Font,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
        };
        int padding = LogicalToDeviceUnits(16);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(padding),
        };
        var body = new Label
        {
            Text = notes, AutoSize = true, MaximumSize = new Size(LogicalToDeviceUnits(520), 0),
            Margin = new Padding(0, 0, 0, padding), UseMnemonic = false,
        };
        var link = new LinkLabel
        {
            Text = T("updates", "release_notes_github", "View releases on GitHub"),
            AutoSize = true, Margin = new Padding(0, 0, 0, padding),
        };
        link.Links.Clear();
        link.Links.Add(0, link.Text.Length, ClientReleaseUpdate.ReleasesPage);
        link.LinkClicked += (_, e) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo((string)e.Link!.LinkData!) { UseShellExecute = true });
            }
            catch (Win32Exception ex)
            {
                MessageBox.Show(dialog, Tf("updates", "release_notes_link_failed", "Could not open GitHub.\n{0}", ex.Message),
                    dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var close = new Button { Text = T("dialog", "button_ok", "OK"), AutoSize = true, Anchor = AnchorStyles.Right, DialogResult = DialogResult.OK };
        layout.Controls.Add(body, 0, 0);
        layout.Controls.Add(link, 0, 1);
        layout.Controls.Add(close, 0, 2);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = close;
        dialog.CancelButton = close;
        return dialog;
    }

    private void BuildUpdateMenu()
    {
        menuHelp = new ToolStripMenuItem();
        menuCheckForUpdates = new ToolStripMenuItem();
        menuCheckForUpdates.Click += async (_, _) => await CheckForUpdatesAsync(showResult: true);
        menuAutoUpdateClient = new ToolStripMenuItem { CheckOnClick = true, Checked = AppConfigService.LoadClientAutoUpdate() };
        menuAutoUpdateClient.Click += (_, _) => AppConfigService.SaveClientAutoUpdate(menuAutoUpdateClient.Checked);
        menuSyncGbaMenu = new ToolStripMenuItem();
        menuSyncGbaMenu.Click += async (_, _) => await RunUiActionSafelyAsync(SyncGbaMenuAsync);
        menuAutoSyncGbaMenu = new ToolStripMenuItem { Checked = AppConfigService.LoadGbaMenuAutoSync() };
        menuAutoSyncGbaMenu.Click += async (_, _) => await RunUiActionSafelyAsync(ToggleGbaMenuAutoSyncAsync);
        menuHelp.DropDownItems.AddRange([menuCheckForUpdates, menuAutoUpdateClient, menuSyncGbaMenu, menuAutoSyncGbaMenu]);
        mainMenuStrip.Items.Add(menuHelp);
    }

    private void RefreshUpdateMenuText()
    {
        menuHelp.Text = availableUpdate is null
            ? T("updates", "help", "Help")
            : T("updates", "help_available", "Help · Update available");
        menuAutoUpdateClient.Text = T("updates", "auto_update", "Check for client updates at startup");
        menuCheckForUpdates.Text = checkingForUpdates
            ? T("updates", "checking", "Checking for updates…")
            : T("updates", "check", "Check for Updates…");
        menuSyncGbaMenu.Text = T("ui", "sync_gba_menu", "Sync Menus…");
        menuAutoSyncGbaMenu.Text = T("ui", "auto_sync_gba_menu", "Automatically Sync Menus");
    }

    private async Task CheckForUpdatesAsync(bool showResult)
    {
        if (checkingForUpdates || !showResult && !menuAutoUpdateClient.Checked) return;
        checkingForUpdates = true;
        menuCheckForUpdates.Enabled = false;
        RefreshUpdateMenuText();
        try
        {
            Version current = ClientReleaseUpdate.ParseVersion(AppDisplayInfo.Version)
                ?? throw new InvalidOperationException(T("updates", "invalid_version", "The current client version could not be read."));
            ClientReleaseUpdate latest = await ClientReleaseUpdate.FetchLatestAsync()
                ?? throw new InvalidOperationException(T("updates", "no_package", "No client package was found on the public release page."));
            if (IsDisposed || Disposing) return;
            availableUpdate = latest.Version > current ? latest : null;
            if (availableUpdate is null)
            {
                if (!showResult) return;
                MessageBox.Show(this, Tf("updates", "up_to_date",
                    "You have v{0}. No newer version was found on the public release page.", AppDisplayInfo.Version),
                    T("updates", "title", "Client Updates"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string tag = latest.IsPrerelease ? Tf("updates", "preview", "{0} (pre-release)", latest.Tag) : latest.Tag;
#if CLIENT_SINGLE_EXE
            if (isBusy || isAnalyzingQueueImports || fcWorkspace?.IsBusy == true || !Enabled)
            {
                if (showResult)
                    MessageBox.Show(this, T("updates", "busy", "Finish the current operation before installing the update."),
                        T("updates", "title", "Client Updates"));
                return;
            }
            if (!showResult && !menuAutoUpdateClient.Checked) return;
            if (MessageBox.Show(this, Tf("updates", "install_prompt",
                "Update from {0} to {1}? The client will download the update and restart. Unapplied workspace changes will be lost.",
                AppDisplayInfo.Version, tag), T("updates", "title", "Client Updates"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            InstallClientUpdate(latest);
#else
            if (!showResult) return;
            if (MessageBox.Show(this, Tf("updates", "available",
                "Current version: {0}\nAvailable version: {1}\n\nOpen the GitHub download page?", AppDisplayInfo.Version, tag),
                T("updates", "title", "Client Updates"), MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(latest.DownloadPage) { UseShellExecute = true });
#endif
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException
            or InvalidOperationException or KeyNotFoundException or Win32Exception)
        {
            if (showResult && !IsDisposed && !Disposing)
                MessageBox.Show(this, Tf("updates", "failed", "Could not check for updates.\n{0}", ex.Message),
                    T("updates", "title", "Client Updates"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            checkingForUpdates = false;
            if (!IsDisposed && !Disposing)
            {
                menuCheckForUpdates.Enabled = true;
                RefreshUpdateMenuText();
            }
        }
    }

    private void InstallClientUpdate(ClientReleaseUpdate release)
    {
        string executable = Environment.ProcessPath!;
        string caption = T("updates", "title", "Client Updates");
        using var cancellation = new CancellationTokenSource();
        using var dialog = new Form
        {
            Text = caption, Font = Font, AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(360, 104), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
        };
        var status = new Label { AutoSize = true, Left = 14, Top = 12,
            Text = Tf("updates", "downloading", "Downloading and preparing {0}…", release.Tag) };
        var progress = new ProgressBar { Left = 14, Top = 36, Width = 332, Height = 15, Style = ProgressBarStyle.Marquee };
        var cancel = new Button { Left = 254, Top = 66, Width = 92, Text = T("dialog", "button_cancel", "Cancel") };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Controls.AddRange([status, progress, cancel]);
        dialog.CancelButton = cancel;
        bool finished = false;
        string? stage = null;
        Exception? failure = null;
        dialog.FormClosing += (_, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            cancel.Enabled = false;
            cancellation.Cancel();
        };
        dialog.Shown += async (_, _) =>
        {
            try { stage = await ClientUpdateInstaller.PrepareAsync(executable, release.DownloadPackageAsync, cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception ex) { failure = ex; }
            finally { finished = true; dialog.Close(); }
        };
        dialog.ShowDialog(this);
        if (stage is not null)
        {
            void InstallOnClose(object? sender, FormClosingEventArgs e)
            {
                if (e.Cancel) return;
                try
                {
                    ClientUpdateInstaller.StartInstaller(executable, stage!);
                    stage = null;
                }
                catch (Exception ex) { failure = ex; e.Cancel = true; }
            }
            FormClosing += InstallOnClose;
            try { if (!cancellation.IsCancellationRequested) Close(); }
            finally
            {
                FormClosing -= InstallOnClose;
                if (stage is not null) ClientUpdateInstaller.RemoveStage(stage, Path.GetFileName(executable));
            }
        }
        if (failure is not null)
        {
            MessageBox.Show(this, Tf("updates", "install_failed", "Could not install the update.\n{0}", failure.Message),
                caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
