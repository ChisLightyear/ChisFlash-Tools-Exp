using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ChisFlashWaterClient.Services;

using AvButton = Avalonia.Controls.Button;
using AvColor = Avalonia.Media.Color;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private bool reopenFlashGbxAfterImport;
    private int flashGbxModalFilter; // 0=All, 1=Match, 2=AGB, 3=DMG, 4=Fav

    private void WireFlashGbxEvents()
    {
        BtnFlashGbxConfigs.Click += (_, _) => OpenFlashGbxLibraryModal();
        BtnFlashGbxSwitch.Click += (_, _) => OpenFlashGbxLibraryModal();
        BtnSyncFlashGbx.Click += async (_, _) => await RunSafe(SyncFlashGbxLibraryAsync, showProgress: true);
        BtnImportFlashGbx.Click += (_, _) =>
        {
            reopenFlashGbxAfterImport = false;
            App.Activity?.OpenDocumentPicker(MainActivity.RequestFlashGbxConfigCode, "*/*", allowMultiple: true);
        };
        FlashGbxSavePicker.SelectionChanged += (_, _) =>
        {
            if (updatingUi || session.ActiveFlashGbxConfig is not { } cfg) return;
            var choices = FlashGbxConfig.GetSaveChoices(cfg.Platform);
            if (FlashGbxSavePicker.SelectedIndex >= 0 && FlashGbxSavePicker.SelectedIndex < choices.Count)
            {
                session.FlashGbxSaveMode = choices[FlashGbxSavePicker.SelectedIndex];
                RenderQueue();
                UpdateCartInfoText();
            }
        };
        ChkFlashGbxVerify.IsCheckedChanged += (_, _) =>
        {
            if (updatingUi) return;
            session.FlashGbxVerifyAfterWrite = ChkFlashGbxVerify.IsChecked == true;
            RenderQueue();
        };
        ChkFlashGbxChipErase.IsCheckedChanged += (_, _) =>
        {
            if (updatingUi) return;
            session.FlashGbxPreferChipErase = ChkFlashGbxChipErase.IsChecked == true;
            RenderQueue();
        };
        BtnFlashGbxEraseChip.Click += async (_, _) =>
        {
            if (!await ShowConfirmAsync(
                    TC("fgbx_btn_erase_chip", "Erase chip"),
                    TC("fgbx_confirm_chip_erase", "Erase the entire flash chip using the active FlashGBX config? This cannot be undone."),
                    destructive: true))
                return;
            await RunSafe(async () =>
            {
                await Task.Run(() => session.EraseFlashGbxChip(activeCts?.Token ?? CancellationToken.None));
                AddLog(TC("fgbx_stage_sector_erase_done", "Erase complete"));
                RenderQueue();
                UpdateCartInfoText();
            }, showProgress: true);
        };
    }

    private void UpdateFlashGbxUi()
    {
        var snap = FlashGbxConfigCatalog.LoadCatalog();
        FlashGbxSettingsInfoText.Text = TCf("fgbx_mobile_settings_fmt",
            "FlashGBX configs: {0} ({1} custom)", snap.Configs.Count, snap.CustomCount);

        if (session.IsFlashGbxSession && session.ActiveFlashGbxConfig is { } cfg)
        {
            var compat = session.EvaluateActiveFlashGbxCompat();
            BtnFlashGbxConfigs.Content = $"● FlashGBX · {cfg.ShortDisplayName}";
            BtnFlashGbxConfigs.Classes.Set("primary", true);
            BtnFlashGbxConfigs.Classes.Set("subtle", false);

            FlashGbxBannerCard.IsVisible = true;
            FlashGbxBannerText.Text = compat.BlockReason is not null
                ? $"⚠ {compat.BadgeText} — {compat.BlockReason}"
                : TCf("fgbx_banner_line", "FlashGBX: {0} · {1:0.##} MiB · {2:0.#}V · WE={3} · {4}",
                    cfg.FileName,
                    (session.LastFlashGbxCfi?.DeviceSizeBytes ?? cfg.FlashSizeBytes) / 1048576d,
                    cfg.VoltageVolts,
                    cfg.NormalizedWritePin,
                    compat.BadgeText) + (string.IsNullOrWhiteSpace(compat.Notice) ? "" : $" · ⚠ {compat.Notice}");

            bool prev = updatingUi;
            updatingUi = true;
            try
            {
                var saveItems = FlashGbxConfig.GetSaveChoices(cfg.Platform);
                FlashGbxSavePicker.ItemsSource = saveItems.Select(FlashGbxConfig.FormatSaveOverrideLabel).ToArray();
                int idx = -1;
                for (int i = 0; i < saveItems.Count; i++)
                    if (saveItems[i] == session.FlashGbxSaveMode) { idx = i; break; }
                FlashGbxSavePicker.SelectedIndex = Math.Max(0, idx);
                FlashGbxSavePicker.IsEnabled = session.Module?.FlashGbxProfile.SupportsStandaloneSaveBus != false;
                ChkFlashGbxVerify.IsChecked = session.FlashGbxVerifyAfterWrite;
                ChkFlashGbxChipErase.IsChecked = session.FlashGbxPreferChipErase;
                BtnFlashGbxEraseChip.IsEnabled = compat.CanWrite && cfg.SupportsChipErase;
            }
            finally { updatingUi = prev; }
        }
        else
        {
            BtnFlashGbxConfigs.Content = TC("fgbx_btn_top", "FlashGBX Configs");
            BtnFlashGbxConfigs.Classes.Set("primary", false);
            BtnFlashGbxConfigs.Classes.Set("subtle", true);
            FlashGbxBannerCard.IsVisible = session.LastFlashGbxMatches.Count > 1;
            if (session.LastFlashGbxMatches.Count > 1)
            {
                FlashGbxBannerText.Text = TCf("fgbx_probe_multi_hit",
                    "FlashGBX ID matched {0} candidate profiles. Open FlashGBX Configs to confirm.",
                    session.LastFlashGbxMatches.Count);
            }
        }
    }

    private async Task SyncFlashGbxLibraryAsync()
    {
        var res = await FlashGbxConfigCatalog.SyncOfficialFromGitHubAsync(
            (done, total, name) => Dispatcher.UIThread.Post(() =>
            {
                ProgressStageText.Text = TCf("fgbx_sync_progress", "Syncing {0}/{1}: {2}", done, total, name);
                ProgressBarMain.Value = 100.0 * done / Math.Max(1, total);
            }),
            activeCts?.Token ?? CancellationToken.None);
        AddLog(TCf("fgbx_sync_done", "Synced {0} official configs via {1}.", res.DownloadedCount, res.SourceChannel));
        UpdateFlashGbxUi();
    }

    private async Task ImportFlashGbxUrisAsync(IReadOnlyList<Android.Net.Uri> uris)
    {
        if (App.Activity is not { } act || uris.Count == 0) return;
        int ok = 0;
        var errs = new List<string>();
        foreach (var uri in uris)
        {
            string name = act.GetDisplayName(uri, "custom.txt");
            try
            {
                byte[] raw = await act.ReadBytesFromUriAsync(uri);
                string text = System.Text.Encoding.UTF8.GetString(raw);
                FlashGbxConfigCatalog.ImportConfigText(name, text);
                ok++;
            }
            catch (Exception ex)
            {
                errs.Add($"{name}: {ex.Message}");
            }
        }
        AddLog(TCf("fgbx_import_ok", "Imported {0} custom config(s).", ok));
        if (errs.Count > 0)
            AddLog(string.Join(" | ", errs));
        UpdateFlashGbxUi();
        if (reopenFlashGbxAfterImport)
        {
            reopenFlashGbxAfterImport = false;
            OpenFlashGbxLibraryModal();
        }
    }

    private void OpenFlashGbxLibraryModal()
    {
        var snap = FlashGbxConfigCatalog.LoadCatalog();
        var favs = FlashGbxConfigCatalog.GetFavorites();
        if (session.LastFlashGbxMatches.Count > 1) flashGbxModalFilter = 1;

        var search = new TextBox
        {
            Watermark = TC("fgbx_search_hint", "Search name / chip / Flash ID / file…"),
        };
        var listPanel = new StackPanel { Spacing = 6 };
        var detailText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
        var statusLine = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.78 };
        FlashGbxConfig? selected = session.ActiveFlashGbxConfig
                                   ?? session.LastFlashGbxMatches.FirstOrDefault()
                                   ?? snap.Configs.FirstOrDefault();

        void RenderModalList()
        {
            listPanel.Children.Clear();
            var matchedSet = new HashSet<string>(session.LastFlashGbxMatches.Select(m => m.FileName), StringComparer.OrdinalIgnoreCase);
            string q = (search.Text ?? "").Trim();
            var items = snap.Configs.Where(c =>
            {
                if (flashGbxModalFilter == 1 && !matchedSet.Contains(c.FileName)) return false;
                if (flashGbxModalFilter == 2 && c.IsDmg) return false;
                if (flashGbxModalFilter == 3 && !c.IsDmg) return false;
                if (flashGbxModalFilter == 4 && !favs.Contains(c.FileName)) return false;
                if (q.Length > 0 &&
                    !c.PrimaryName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !c.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !c.PrimaryFlashIdHex.Contains(q, StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            }).Take(60).ToArray();

            statusLine.Text = TCf("fgbx_count_badge", "{0} AGB · {1} DMG · {2} Custom",
                snap.Configs.Count(c => !c.IsDmg), snap.Configs.Count(c => c.IsDmg), snap.CustomCount);

            if (items.Length == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = snap.Configs.Count == 0
                        ? TC("fgbx_catalog_empty", "Local FlashGBX config library is empty. Click Sync Official Library or import a .txt file first.")
                        : TC("fgbx_no_search_hit", "No matching configs found. Try another keyword or import a .txt file."),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.72,
                    Margin = new Thickness(0, 10),
                });
                detailText.Text = "";
                return;
            }

            foreach (var cfg in items)
            {
                bool isSel = selected is not null && string.Equals(selected.FileName, cfg.FileName, StringComparison.OrdinalIgnoreCase);
                bool isFav = favs.Contains(cfg.FileName);
                var rowBtn = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8),
                    Background = isSel ? new SolidColorBrush(AvColor.FromArgb(46, 0, 119, 93)) : new SolidColorBrush(AvColor.FromArgb(14, 128, 128, 128)),
                    Child = new Grid
                    {
                        ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
                        ColumnSpacing = 8,
                        Children =
                        {
                            new StackPanel
                            {
                                Spacing = 2,
                                Children =
                                {
                                    new TextBlock
                                    {
                                        Text = $"[{(cfg.IsDmg ? "DMG" : "AGB")}] {cfg.PrimaryName}",
                                        FontSize = 12.5,
                                        FontWeight = FontWeight.SemiBold,
                                        TextTrimming = TextTrimming.CharacterEllipsis,
                                    },
                                    new TextBlock
                                    {
                                        Text = $"{cfg.PrimaryFlashIdHex} · {cfg.VoltageVolts:0.#}V · {cfg.NormalizedWritePin} · {(cfg.FlashSizeBytes > 0 ? $"{cfg.FlashSizeBytes / 1048576d:0.##} MiB" : "—")}",
                                        FontSize = 11,
                                        Opacity = 0.76,
                                    },
                                },
                            },
                        },
                    },
                };
                var grid = (Grid)rowBtn.Child;
                var favBtn = new AvButton { Content = isFav ? "★" : "☆", Padding = new Thickness(6, 2), Classes = { "subtle" } };
                favBtn.Click += (_, _) =>
                {
                    FlashGbxConfigCatalog.ToggleFavorite(cfg.FileName);
                    favs = FlashGbxConfigCatalog.GetFavorites();
                    RenderModalList();
                };
                Grid.SetColumn(favBtn, 1);
                grid.Children.Add(favBtn);
                rowBtn.PointerPressed += (_, _) =>
                {
                    selected = cfg;
                    RenderModalList();
                };
                listPanel.Children.Add(rowBtn);
            }

            if (selected is { } sc)
            {
                var compat = FlashGbxCompatibility.Evaluate(sc, session.Module);
                string? extraText = compat.BlockReason ?? compat.Notice;
                detailText.Text = $"{sc.FileName}\n{compat.BadgeText}" + (extraText is null ? "" : $" — {extraText}");
            }
        }

        search.TextChanged += (_, _) => RenderModalList();

        var actionsList = new List<(string, string, Action)>();
        if (session.IsFlashGbxSession)
        {
            actionsList.Add((TC("fgbx_btn_exit_mode", "Exit FlashGBX Mode"), "danger", () =>
            {
                session.ExitFlashGbxMode();
                UpdateFlashGbxUi();
                UpdateCartInfoText();
                RenderQueue();
                CloseModal();
            }));
        }
        actionsList.Add((TC("desk_cancel", "Cancel"), "subtle", CloseModal));
        if (session.CanApplyFlashGbxConfig)
        {
            actionsList.Add((TC("fgbx_btn_apply", "Apply Profile to Cartridge"), "primary", () =>
            {
                if (selected is null) return;
                session.ApplyFlashGbxConfig(selected);
                UpdateFlashGbxUi();
                UpdateCartInfoText();
                RenderQueue();
                CloseModal();
            }));
        }

        ShowModal(TC("fgbx_lib_title", "FlashGBX Config Library"), body =>
        {
            body.Spacing = 8;
            body.Children.Add(statusLine);
            var topBtns = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,*"), ColumnSpacing = 8 };
            var btnImp = new AvButton { Content = TC("fgbx_btn_import", "+ Import .txt…"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            btnImp.Classes.Add("subtle");
            btnImp.Click += (_, _) =>
            {
                reopenFlashGbxAfterImport = true;
                CloseModal();
                App.Activity?.OpenDocumentPicker(MainActivity.RequestFlashGbxConfigCode, "*/*", allowMultiple: true);
            };
            var btnSyn = new AvButton { Content = TC("fgbx_btn_sync", "↻ Sync Official Library"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            btnSyn.Classes.Add("subtle");
            btnSyn.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    await SyncFlashGbxLibraryAsync();
                    OpenFlashGbxLibraryModal();
                }, showProgress: true);
            };
            Grid.SetColumn(btnSyn, 1);
            topBtns.Children.Add(btnImp);
            topBtns.Children.Add(btnSyn);
            body.Children.Add(topBtns);

            body.Children.Add(search);

            var filterRow = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
            string[] filterLabels =
            [
                TC("fgbx_filter_all", "All"),
                TC("fgbx_filter_match", "⚡ Matched ID"),
                "AGB",
                "DMG",
                TC("fgbx_filter_fav", "★ Favorites"),
            ];
            var filterBtns = new List<AvButton>(filterLabels.Length);
            for (int i = 0; i < filterLabels.Length; i++)
            {
                int kind = i;
                var chip = new AvButton { Content = filterLabels[i], FontSize = 11, Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 5, 4) };
                chip.Classes.Add(flashGbxModalFilter == kind ? "primary" : "subtle");
                chip.Click += (_, _) =>
                {
                    flashGbxModalFilter = kind;
                    for (int k = 0; k < filterBtns.Count; k++)
                    {
                        filterBtns[k].Classes.Set("primary", k == kind);
                        filterBtns[k].Classes.Set("subtle", k != kind);
                    }
                    RenderModalList();
                };
                filterBtns.Add(chip);
                filterRow.Children.Add(chip);
            }
            body.Children.Add(filterRow);
            body.Children.Add(listPanel);
            body.Children.Add(detailText);
            RenderModalList();
        }, actionsList.ToArray());
    }
}
