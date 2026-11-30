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
        menuSyncGbaMenu = new ToolStripMenuItem();
        menuSyncGbaMenu.Click += async (_, _) => await RunUiActionSafelyAsync(SyncGbaMenuAsync);
        menuAutoSyncGbaMenu = new ToolStripMenuItem { Checked = AppConfigService.LoadGbaMenuAutoSync() };
        menuAutoSyncGbaMenu.Click += async (_, _) => await RunUiActionSafelyAsync(ToggleGbaMenuAutoSyncAsync);
        menuHelp.DropDownItems.AddRange([menuCheckForUpdates, menuSyncGbaMenu, menuAutoSyncGbaMenu]);
        mainMenuStrip.Items.Add(menuHelp);
    }

    private void RefreshUpdateMenuText()
    {
        menuHelp.Text = availableUpdate is null
            ? T("updates", "help", "Help")
            : T("updates", "help_available", "Help · Update available");
        menuCheckForUpdates.Text = checkingForUpdates
            ? T("updates", "checking", "Checking for updates…")
            : T("updates", "check", "Check for Updates…");
        menuSyncGbaMenu.Text = T("ui", "sync_gba_menu", "Sync Menus…");
        menuAutoSyncGbaMenu.Text = T("ui", "auto_sync_gba_menu", "Automatically Sync Menus");
    }

    private async Task CheckForUpdatesAsync(bool showResult)
    {
        if (checkingForUpdates) return;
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
            if (!showResult) return;

            if (availableUpdate is null)
            {
                MessageBox.Show(this, Tf("updates", "up_to_date",
                    "You have v{0}. No newer version was found on the public release page.", AppDisplayInfo.Version),
                    T("updates", "title", "Client Updates"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string tag = latest.IsPrerelease ? Tf("updates", "preview", "{0} (pre-release)", latest.Tag) : latest.Tag;
            if (MessageBox.Show(this, Tf("updates", "available",
                "Current version: {0}\nAvailable version: {1}\n\nOpen the GitHub download page?", AppDisplayInfo.Version, tag),
                T("updates", "title", "Client Updates"), MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(latest.DownloadPage) { UseShellExecute = true });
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
}
