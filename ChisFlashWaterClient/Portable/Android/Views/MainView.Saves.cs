using Android.Provider;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

using AvButton = Avalonia.Controls.Button;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private List<GameRow> saveTargetRows = [];

    private void RefreshSaveGameList()
    {
        saveTargetRows = session.Rows().Where(r => r.Index >= 0 && !r.Empty && r.Installed).ToList();
        SaveGamePicker.ItemsSource = saveTargetRows.Select(r => $"#{r.Number} {r.Title}").ToArray();
        SaveGamePicker.SelectedIndex = saveTargetRows.Count > 0 ? 0 : -1;
    }

    private GameRow RequireSaveTargetRow()
    {
        if (session.IsMix) return new GameRow(-1, "", "MIX", "MIX_ALL", "", 0, "", "", "", true);
        if (SaveGamePicker.SelectedIndex < 0 || SaveGamePicker.SelectedIndex >= saveTargetRows.Count)
            throw new InvalidOperationException("请先分析卡带并在下拉框中选择已安装的游戏。");
        return saveTargetRows[SaveGamePicker.SelectedIndex];
    }

    private async Task ExportSelectedSaveAsync()
    {
        var row = RequireSaveTargetRow();
        await ExportSaveByIndexAsync(row.Index, row.Title);
    }

    private async Task ExportSaveByIndexAsync(int index, string title)
    {
        await EnsureReadyForHardwareAsync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        byte[] bytes = await Task.Run(() => session.ExportSave(index, null, ct), ct);
        string ext = session.IsMix ? "json" : "sav";
        string fileName = $"{SanitizeFileName(title)}.{ext}";

        if (saveTreeUri is not null && App.Activity is { } act)
        {
            await act.WriteBytesToTreeAsync(saveTreeUri, fileName, "application/octet-stream", bytes);
            SaveStatusText.Text = $"已导出到授权目录：{fileName}（{bytes.Length:N0} 字节）";
            AddLog(SaveStatusText.Text);
        }
        else
        {
            pendingSaveBytes = bytes;
            App.Activity?.OpenCreateFilePicker(fileName, "application/octet-stream", fileName);
            SaveStatusText.Text = $"已读取存档 {fileName}（{bytes.Length:N0} 字节），请选择保存位置。";
            AddLog(SaveStatusText.Text);
        }
    }

    private async Task ImportSaveUriAsync(Android.Net.Uri uri)
    {
        var row = RequireSaveTargetRow();
        await EnsureReadyForHardwareAsync();
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "save.sav");
        string tempPath = await act.CopyUriToCacheAsync(uri, name, "saves");
        var ct = activeCts?.Token ?? CancellationToken.None;
        await Task.Run(() => session.ImportSave(row.Index, tempPath, ct), ct);
        SaveStatusText.Text = $"已写回存档：{name} → {row.Title}";
        AddLog(SaveStatusText.Text);
        RenderQueue();
    }

    private async Task ClearSelectedSaveAsync()
    {
        var row = RequireSaveTargetRow();
        await EnsureReadyForHardwareAsync();
        await Task.Run(() => session.ClearSave(row.Index));
        SaveStatusText.Text = $"已清除存档：{row.Title}";
        AddLog(SaveStatusText.Text);
        RenderQueue();
    }

    private async Task RefreshSaveDirListAsync(Android.Net.Uri treeUri)
    {
        var act = App.Activity;
        if (act?.ContentResolver is not { } resolver) return;

        var files = await Task.Run(() =>
        {
            var result = new List<(string Name, long Size, Android.Net.Uri Uri)>();
            string? rootDocId = DocumentsContract.GetTreeDocumentId(treeUri);
            if (string.IsNullOrEmpty(rootDocId)) return result;
            var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, rootDocId);
            string[] proj =
            [
                DocumentsContract.Document.ColumnDocumentId,
                DocumentsContract.Document.ColumnDisplayName,
                DocumentsContract.Document.ColumnMimeType,
                DocumentsContract.Document.ColumnSize,
            ];
            using var cursor = resolver.Query(childrenUri!, proj, null, null, null);
            if (cursor is null) return result;
            while (cursor.MoveToNext())
            {
                string id = cursor.GetString(0) ?? "";
                string name = cursor.GetString(1) ?? "";
                string mime = cursor.GetString(2) ?? "";
                long size = cursor.GetLong(3);
                if (mime == DocumentsContract.Document.MimeTypeDir) continue;
                string ext = Path.GetExtension(name).ToLowerInvariant();
                if (ext is not (".sav" or ".srm" or ".json")) continue;
                var fileUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, id)!;
                result.Add((name, size, fileUri));
            }
            return result.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        });

        SaveFilesHost.Children.Clear();
        SaveFilesEmptyText.IsVisible = files.Count == 0;
        foreach (var (name, size, uri) in files)
        {
            var card = new Border { Classes = { "row-card" }, Padding = new Thickness(10, 7) };
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = name, FontSize = 12, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = $"{size / 1024d:0.#} KiB", FontSize = 11, Opacity = 0.68 });
            g.Children.Add(info);

            var writeBtn = new AvButton { Content = "写回", Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Center };
            var capUri = uri;
            writeBtn.Click += async (_, _) => await RunSafe(() => ImportSaveUriAsync(capUri), showProgress: true);
            Grid.SetColumn(writeBtn, 1); g.Children.Add(writeBtn);

            card.Child = g;
            SaveFilesHost.Children.Add(card);
        }
    }
}
