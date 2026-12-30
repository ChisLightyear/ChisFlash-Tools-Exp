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
        int prevIndex = SaveGamePicker.SelectedIndex >= 0 && SaveGamePicker.SelectedIndex < saveTargetRows.Count
            ? saveTargetRows[SaveGamePicker.SelectedIndex].Index
            : -1;
        string prevTitle = SaveGamePicker.SelectedIndex >= 0 && SaveGamePicker.SelectedIndex < saveTargetRows.Count
            ? saveTargetRows[SaveGamePicker.SelectedIndex].Title
            : string.Empty;

        saveTargetRows = session.Rows().Where(r => r.Index >= 0 && !r.Empty && (r.Installed || session.HasEmbeddedDCardSave(r.Index))).ToList();
        SaveGamePicker.ItemsSource = saveTargetRows.Select(r =>
            r.Installed
                ? $"#{r.Number} {r.Title}"
                : $"#{r.Number} {r.Title} [{TM("save_embedded_tag", "D-Card Embedded")}]").ToArray();
        int keep = prevIndex >= 0
            ? saveTargetRows.FindIndex(r => r.Index == prevIndex && r.Title == prevTitle)
            : -1;
        SaveGamePicker.SelectedIndex = keep >= 0 ? keep : saveTargetRows.Count > 0 ? 0 : -1;
        UpdateSaveActionButtons();
        RefreshChipSaveCard();
    }

    private void UpdateSaveActionButtons()
    {
        if (busy) return;
        if (session.IsFlashGbxSession)
        {
            bool enabled = session.FlashGbxSaveMode != FlashGbxSaveOverride.None;
            BtnExportSave.IsEnabled = enabled;
            BtnImportSave.IsEnabled = enabled;
            BtnClearSave.IsEnabled = enabled;
            return;
        }
        if (session.IsMix)
        {
            BtnExportSave.IsEnabled = true;
            BtnClearSave.IsEnabled = false;
            BtnImportSave.IsEnabled = true;
            return;
        }
        int idx = SaveGamePicker.SelectedIndex;
        if (idx >= 0 && idx < saveTargetRows.Count)
        {
            var target = saveTargetRows[idx];
            BtnExportSave.IsEnabled = true;
            BtnImportSave.IsEnabled = target.Installed;
            BtnClearSave.IsEnabled = target.Installed && session.CanClearEntrySave(target.Index, out _);
        }
        else
        {
            BtnExportSave.IsEnabled = false;
            BtnImportSave.IsEnabled = false;
            BtnClearSave.IsEnabled = false;
        }
    }

    private void RefreshChipSaveCard()
    {
        var chip = session.DescribeChipSave();
        ChipSaveCard.IsVisible = chip.CanExport;
        if (!chip.CanExport) return;
        ChipSaveDescText.Text = TMf("chip_save_desc_fmt", "Active game: {0} ({1} KiB)",
            chip.EntryTitle, chip.SaveSizeBytes / 1024);
        if (!busy)
        {
            BtnExportChipSave.IsEnabled = chip.CanExport;
            BtnImportChipSave.IsEnabled = chip.CanImport;
            BtnClearChipSave.IsEnabled = chip.CanClear;
        }
    }

    private GameRow RequireSaveTargetRow(bool forExport = false)
    {
        if (session.IsFlashGbxSession)
            return new GameRow(-1, "", session.ActiveFlashGbxConfig?.IsDmg == true ? "GB/GBC" : "GBA",
                session.ActiveFlashGbxConfig?.PrimaryName ?? "FlashGBX", "", 0, "", "", "", true);
        if (session.IsMix) return new GameRow(-1, "", "MIX", "MIX_ALL", "", 0, "", "", "", true);
        if (SaveGamePicker.SelectedIndex < 0 || SaveGamePicker.SelectedIndex >= saveTargetRows.Count)
            throw new InvalidOperationException(TM("save_need_game", "Analyze the cartridge and select an installed game first."));
        var cached = saveTargetRows[SaveGamePicker.SelectedIndex];
        var live = session.Rows().FirstOrDefault(r => r.Index == cached.Index && !r.Empty &&
            (r.Installed || (forExport && session.HasEmbeddedDCardSave(r.Index))));
        if (live is null || !string.Equals(live.Title, cached.Title, StringComparison.Ordinal))
        {
            RefreshSaveGameList();
            throw new InvalidOperationException(TM("save_need_game", "Analyze the cartridge and select an installed game first."));
        }
        return live;
    }

    private async Task ExportSelectedSaveAsync()
    {
        var row = RequireSaveTargetRow(forExport: true);
        await ExportSaveByIndexAsync(row.Index, row.Title);
    }

    private async Task ExportSaveByIndexAsync(int index, string title)
    {
        bool isEmbeddedOffline = session.HasEmbeddedDCardSave(index);
        if (!isEmbeddedOffline)
            await EnsureReadyForHardwareAsync();
        int? requestedBytes = isEmbeddedOffline ? null : await ResolveExportSaveLengthAsync(index);
        var ct = activeCts?.Token ?? CancellationToken.None;
        BeginSessionOperation();
        SetProgressIndeterminate(TM("btn_export_save", "Export Save"));
        byte[] bytes = await Task.Run(() => session.ExportSave(index, requestedBytes, ct), ct);
        string ext = session.IsMix ? "json" : "sav";
        string fileName = $"{SanitizeFileName(title)}.{ext}";

        if (saveTreeUri is not null && App.Activity is { } act)
        {
            await act.WriteBytesToTreeAsync(saveTreeUri, fileName, "application/octet-stream", bytes);
            SaveStatusText.Text = TMf("save_exported_tree", "Exported to granted folder: {0} ({1:N0} bytes)", fileName, bytes.Length);
            AddLog(SaveStatusText.Text);
        }
        else
        {
            RequestFileSave(fileName, "application/octet-stream", bytes, fileName);
            SaveStatusText.Text = TMf("save_exported_picker", "Read save {0} ({1:N0} bytes). Choose a destination to save.", fileName, bytes.Length);
            AddLog(SaveStatusText.Text);
        }
    }

    private async Task<int?> ResolveExportSaveLengthAsync(int index)
    {
        bool installed = session.IsFlashGbxSession ||
            (index >= 0 && session.Rows().Any(r => r.Index == index && r.Installed));
        if (!installed) return null;

        var choices = session.GetExportSaveLengthChoices(index);
        if (choices.Count == 0) return null;
        int choice = await ShowChoiceModalAsync(
            TM("save_len_title", "Choose Save Size"),
            choices.Select(c => c.Label).ToArray());
        return choices[choice].Bytes;
    }

    private async Task ImportSaveUriAsync(Android.Net.Uri uri)
    {
        var row = RequireSaveTargetRow();
        await EnsureReadyForHardwareAsync();
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "save.sav");
        string tempPath = await act.CopyUriToCacheAsync(uri, name, "saves");
        var ct = activeCts?.Token ?? CancellationToken.None;
        BeginSessionOperation();
        await Task.Run(() => session.ImportSave(row.Index, tempPath, ct), ct);
        SaveStatusText.Text = TMf("save_imported_log", "Imported save: {0} → {1}", name, row.Title);
        AddLog(SaveStatusText.Text);
        RenderQueue();
    }

    private async Task ClearSelectedSaveAsync()
    {
        var row = RequireSaveTargetRow();
        await EnsureReadyForHardwareAsync();
        await Task.Run(() => session.ClearSave(row.Index));
        SaveStatusText.Text = TMf("save_cleared_log", "Cleared save: {0}", row.Title);
        AddLog(SaveStatusText.Text);
        RenderQueue();
        RefreshSaveGameList();
    }

    private async Task ExportChipSaveAsync()
    {
        if (session.IsSuperChisSession)
        {
            ShowModal(
                TM("chip_save_export", "Export Chip"),
                body =>
                {
                    body.Spacing = 8;
                    foreach (var choice in new (string Label, int Bytes)[]
                    {
                        ("128 KiB (Auto)", SuperChisLayout.FramCapacityBytes),
                        ("64 KiB", 0x10000),
                        ("32 KiB", 0x8000),
                    })
                    {
                        var btn = new Avalonia.Controls.Button
                        {
                            Content = choice.Label,
                            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                            Padding = new Avalonia.Thickness(12, 10),
                        };
                        int exportBytes = choice.Bytes;
                        btn.Click += (_, _) =>
                        {
                            CloseModal();
                            _ = RunSafe(async () =>
                            {
                                await EnsureReadyForHardwareAsync();
                                var ct = activeCts?.Token ?? CancellationToken.None;
                                BeginSessionOperation();
                                SetProgressIndeterminate(TM("chip_save_export", "Export Chip"));
                                byte[] data = await Task.Run(() => session.ExportSuperChisFram(exportBytes, ct), ct);
                                string fileName = $"SuperChis_FRAM_{exportBytes / 1024}K.sav";
                                if (saveTreeUri is not null && App.Activity is { } act)
                                {
                                    await act.WriteBytesToTreeAsync(saveTreeUri, fileName, "application/octet-stream", data);
                                    SaveStatusText.Text = TMf("chip_save_exported", "Exported chip save: {0} ({1:N0} bytes)", fileName, data.Length);
                                    AddLog(SaveStatusText.Text);
                                }
                                else
                                {
                                    RequestFileSave(fileName, "application/octet-stream", data, fileName, onSaved: () =>
                                    {
                                        SaveStatusText.Text = TMf("chip_save_exported", "Exported chip save: {0} ({1:N0} bytes)", fileName, data.Length);
                                        AddLog(SaveStatusText.Text);
                                    });
                                }
                            }, showProgress: true);
                        };
                        body.Children.Add(btn);
                    }
                },
                (TM("btn_cancel", "Cancel"), "", CloseModal));
            return;
        }
        await EnsureReadyForHardwareAsync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        BeginSessionOperation();
        SetProgressIndeterminate(TM("chip_save_export", "Export Chip"));
        var (title, data) = await Task.Run(() => session.ExportChipSave(ct), ct);
        string fileName = $"{SanitizeFileName(title)}_chip.sav";
        if (saveTreeUri is not null && App.Activity is { } act)
        {
            await act.WriteBytesToTreeAsync(saveTreeUri, fileName, "application/octet-stream", data);
            SaveStatusText.Text = TMf("chip_save_exported", "Exported chip save: {0} ({1:N0} bytes)", fileName, data.Length);
            AddLog(SaveStatusText.Text);
        }
        else
        {
            RequestFileSave(fileName, "application/octet-stream", data, fileName, onSaved: () =>
            {
                SaveStatusText.Text = TMf("chip_save_exported", "Exported chip save: {0} ({1:N0} bytes)", fileName, data.Length);
                AddLog(SaveStatusText.Text);
            });
        }
    }

    private async Task ImportChipSaveUriAsync(Android.Net.Uri uri)
    {
        await EnsureReadyForHardwareAsync();
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "chip.sav");
        string tempPath = await act.CopyUriToCacheAsync(uri, name, "saves");
        var ct = activeCts?.Token ?? CancellationToken.None;
        BeginSessionOperation();
        string title = await Task.Run(() => session.ImportChipSave(tempPath, ct), ct);
        SaveStatusText.Text = TMf("chip_save_imported", "Imported chip save: {0} → {1}", name, title);
        AddLog(SaveStatusText.Text);
        RenderQueue();
        RefreshSaveGameList();
    }

    private async Task ClearChipSaveAsync()
    {
        await EnsureReadyForHardwareAsync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        BeginSessionOperation();
        string title = await Task.Run(() => session.ClearChipSave(ct), ct);
        SaveStatusText.Text = TMf("chip_save_cleared", "Cleared chip save: {0}", title);
        AddLog(SaveStatusText.Text);
        RenderQueue();
        RefreshSaveGameList();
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

            var writeBtn = new AvButton { Content = TM("save_btn_write", "Write"), Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Center };
            var capUri = uri;
            writeBtn.Click += async (_, _) => await RunSafe(() => ImportSaveUriAsync(capUri));
            Grid.SetColumn(writeBtn, 1); g.Children.Add(writeBtn);

            card.Child = g;
            SaveFilesHost.Children.Add(card);
        }
    }
}
