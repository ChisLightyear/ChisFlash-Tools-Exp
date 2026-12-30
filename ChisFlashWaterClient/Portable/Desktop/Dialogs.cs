using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ChisFlashWaterClient.Services;
using GbaMultiMenuBuilder.Fc;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private Window Dialog(string title, Control content, int width = 480) => new()
    {
        Title = title, Icon = this.Icon, Width = width, CanResize = false, SizeToContent = SizeToContent.Height,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        Content = new Border { Padding = new Thickness(24), Child = content },
    };

    private static TextBlock Paragraph(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, LineHeight = 23,
    };

    private async Task<int> Ask(string title, string message, bool destructive, params string[] choices)
    {
        var panel = new StackPanel { Spacing = 22 };
        var dialog = Dialog(title, panel, 516);
        panel.Children.Add(Paragraph(message));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 9 };
        for (int i = 0; i < choices.Length; i++)
        {
            int result = i + 1;
            var button = new Button { Content = choices[i], IsCancel = result == choices.Length };
            if (i == 0) button.Classes.Add(destructive ? "danger" : "primary");
            button.Click += (_, _) => dialog.Close(result);
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        return await dialog.ShowDialog<int>(this);
    }

    private async Task<bool> Confirm(string message, bool destructive = false) =>
        await Ask(TClient("desk_confirm_title", "Confirm"), message, destructive, TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) == 1;

    private bool ConfirmFromWorker(string message)
    {
        if (Dispatcher.UIThread.CheckAccess()) throw new InvalidOperationException("Device prompts require a worker thread.");
        return Dispatcher.UIThread.InvokeAsync(async () => await Confirm(message, true)).GetAwaiter().GetResult();
    }

    private bool? ConfirmRtcSyncFromWorker(string message)
    {
        if (Dispatcher.UIThread.CheckAccess()) throw new InvalidOperationException("Device prompts require a worker thread.");
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            int result = await Ask(
                TClient("rtc_import_prompt_title", "RTC Footer Detected"),
                message.Replace("\\n", "\n"),
                false,
                TClient("rtc_import_btn_sync", "Sync & Advance RTC"),
                TClient("rtc_import_btn_raw", "Save Only"),
                TClient("desk_cancel", "Cancel"));
            return result switch
            {
                1 => (bool?)true,
                2 => (bool?)false,
                _ => null,
            };
        }).GetAwaiter().GetResult();
    }

    private bool? ConfirmRomHeaderRepairFromWorker(string message) =>
        ConfirmRomHeaderRepairBatchFromWorker(message, isMultiFileBatch: false) switch
        {
            RomHeaderRepairChoice.RepairOnce or RomHeaderRepairChoice.RepairAllInBatch => true,
            RomHeaderRepairChoice.KeepOnce or RomHeaderRepairChoice.KeepAllInBatch => false,
            _ => null,
        };

    private RomHeaderRepairChoice ConfirmRomHeaderRepairBatchFromWorker(string message, bool isMultiFileBatch)
    {
        if (SuppressSystemNotifications || Dispatcher.UIThread.CheckAccess())
            return RomHeaderRepairChoice.KeepOnce;
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var panel = new StackPanel { Spacing = 18 };
            var dialog = Dialog(TClient("rom_hdr_prompt_title", "ROM Header / Size Warning"), panel, 520);
            panel.Children.Add(Paragraph(message));
            CheckBox? applyBatchBox = null;
            if (isMultiFileBatch)
            {
                applyBatchBox = new CheckBox
                {
                    Content = TClient("rom_hdr_apply_batch", "Apply the same choice (repair all / import all as-is) to remaining warnings in this batch"),
                    IsChecked = true,
                };
                panel.Children.Add(applyBatchBox);
            }

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 9,
            };
            var btnRepair = new Button
            {
                Content = TClient("rom_hdr_btn_repair", "Repair Header & Import"),
                Classes = { "primary" },
            };
            var btnKeep = new Button
            {
                Content = TClient("rom_hdr_btn_keep", "Import As-Is"),
            };
            var btnCancel = new Button
            {
                Content = isMultiFileBatch
                    ? TClient("rom_hdr_btn_skip", "Skip This File")
                    : TClient("desk_cancel", "Cancel"),
                IsCancel = true,
            };
            btnRepair.Click += (_, _) => dialog.Close(1);
            btnKeep.Click += (_, _) => dialog.Close(2);
            btnCancel.Click += (_, _) => dialog.Close(3);
            buttons.Children.Add(btnRepair);
            buttons.Children.Add(btnKeep);
            buttons.Children.Add(btnCancel);
            panel.Children.Add(buttons);

            int result = await dialog.ShowDialog<int>(this);
            bool applyAll = applyBatchBox?.IsChecked == true;
            return result switch
            {
                1 => applyAll ? RomHeaderRepairChoice.RepairAllInBatch : RomHeaderRepairChoice.RepairOnce,
                2 => applyAll ? RomHeaderRepairChoice.KeepAllInBatch : RomHeaderRepairChoice.KeepOnce,
                _ => RomHeaderRepairChoice.SkipOnce,
            };
        }).GetAwaiter().GetResult();
    }

    private async Task<int> Choose(string title, IReadOnlyList<string> choices, int selected = 0)
    {
        if (choices.Count == 0) throw new InvalidOperationException(TClient("desk_no_choices", "No choices available."));
        var panel = new StackPanel { Spacing = 16 };
        var dialog = Dialog(title, panel);
        panel.Children.Add(Paragraph(title));
        var list = new ComboBox { ItemsSource = choices, SelectedIndex = selected };
        panel.Children.Add(list);
        var apply = new Button { Content = TClient("desk_ok", "OK"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = TClient("desk_cancel", "Cancel"), IsCancel = true };
        apply.Click += (_, _) => dialog.Close(list.SelectedIndex + 1);
        cancel.Click += (_, _) => dialog.Close();
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, apply },
        });
        int result = await dialog.ShowDialog<int>(this);
        return result == 0 ? throw new OperationCanceledException() : result - 1;
    }

    private async Task EditRow()
    {
        var row = SelectedGame();
        if (session.IsRtc || session.Profile == Form1.BurnProfileMode.Vfhram)
            throw new InvalidOperationException(TClient("desk_title_preserved", "This profile preserves the original title."));
        var panel = new StackPanel { Spacing = 12 };
        var dialog = Dialog(TClient("desk_edit_game_title", "Edit game"), panel);
        var title = new TextBox { Text = row.Title, Watermark = TClient("desk_game_title", "Game title") };
        panel.Children.Add(Paragraph(session.IsFixed || !session.IsMtpSession && !session.HasMenu && !session.IsMix ?
            TClient("desk_rom_header_title", "ROM header title (printable ASCII)") : TClient("desk_menu_title_label", "Menu title")));
        panel.Children.Add(title);
        GameOptions? options = session.IsFixed || session.IsMix ? null : session.Options(row.Index);
        CheckBox Option(string name, bool visible, bool value)
        {
            var control = new CheckBox { Content = name, IsChecked = value, IsVisible = visible };
            panel.Children.Add(control);
            return control;
        }
        var wait = Option(TClient("desk_opt_waitcnt", "Apply WAITCNT patch"), options is not null && !session.IsGb && !row.Installed, options?.Waitcnt == true);
        var sram = Option(options?.IsFlash1MSram == true
                ? TClient("desk_opt_sram_1m", "1 Mbit SRAM patch")
                : TClient("desk_opt_sram_normal", "Standard SRAM patch"),
            options?.CanSram == true, options?.Sram == true);
        var flash = Option(TClient("desk_opt_flash", "Convert to FLASH"), options?.CanFlash == true, options?.Flash == true);
        var battery = Option(TClient("desk_opt_batteryless", "Batteryless patch"), options?.BatterylessSupported == true, options?.Batteryless == true);
        var dedicated = Option(TClient("desk_opt_dedicated", "Dedicated save banks"), options?.CanEditSave == true, options?.Dedicated == true);
        void SyncBatterylessUi()
        {
            if (options is null || !options.BatterylessSupported) return;
            bool allow = flash.IsChecked != true && (!options.BatterylessRequiresSram || sram.IsChecked == true);
            battery.IsEnabled = allow;
            if (!allow) battery.IsChecked = false;
        }
        SyncBatterylessUi();
        sram.IsCheckedChanged += (_, _) =>
        {
            if (sram.IsChecked == true) flash.IsChecked = false;
            SyncBatterylessUi();
        };
        flash.IsCheckedChanged += (_, _) =>
        {
            if (flash.IsChecked == true) sram.IsChecked = false;
            SyncBatterylessUi();
        };
        bool coverChanged = false;
        string? pendingCoverPath = null;
        if (session.CanEditCover(row.Index))
        {
            var coverText = Paragraph(session.GetCoverSummary(row.Index));
            coverText.VerticalAlignment = VerticalAlignment.Center;
            var pickCover = new Button { Content = TClient("desk_menu_choose_cover", "Choose cover…") };
            var onlineCover = new Button { Content = TClient("desk_online_cover_btn", "Online…") };
            var clearCover = new Button { Content = TClient("desk_clear_cover", "Clear") };
            string rowCode = session.GetGbaGameCode(row.Index);
            onlineCover.IsEnabled = rowCode.Length == 4;
            pickCover.Click += async (_, _) =>
            {
                try
                {
                    string picked = (await Pick(TClient("desk_choose_cover_title", "Choose cover"), false, "png", "jpg", "jpeg", "bmp", "webp"))[0];
                    pendingCoverPath = picked;
                    coverChanged = true;
                    coverText.Text = Path.GetFileName(picked);
                }
                catch (OperationCanceledException) { }
            };
            onlineCover.Click += async (_, _) =>
            {
                var mode = Services.AppConfigService.LoadOnlineCoverSource();
                if (mode == Services.OnlineCoverSourceMode.Off)
                {
                    coverText.Text = TClient("desk_online_cover_disabled", "Online covers are off. Switch to CDN or official source first.");
                    return;
                }
                onlineCover.IsEnabled = false;
                coverText.Text = TClient("desk_online_cover_fetching", "Fetching cover…");
                try
                {
                    var res = await Services.OnlineCoverCatalogService.FetchGbaCoverAsync(
                        rowCode, Services.OnlineCoverArtKind.Boxart, mode);
                    if (res.Found && !string.IsNullOrWhiteSpace(res.LocalPath))
                    {
                        pendingCoverPath = res.LocalPath;
                        coverChanged = true;
                        coverText.Text = Path.GetFileName(res.LocalPath);
                    }
                    else
                    {
                        coverText.Text = TfClient("desk_online_cover_not_found", "No cover found ({0})", rowCode);
                    }
                }
                finally { onlineCover.IsEnabled = rowCode.Length == 4; }
            };
            clearCover.Click += (_, _) =>
            {
                pendingCoverPath = null;
                coverChanged = true;
                coverText.Text = TClient("desk_cover_cleared", "Will clear cover");
            };
            panel.Children.Add(Paragraph(TClient("desk_cover_label", "Menu cover")));
            var coverRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 8 };
            coverRow.Children.Add(coverText);
            Grid.SetColumn(pickCover, 1);
            coverRow.Children.Add(pickCover);
            Grid.SetColumn(onlineCover, 2);
            coverRow.Children.Add(onlineCover);
            Grid.SetColumn(clearCover, 3);
            coverRow.Children.Add(clearCover);
            panel.Children.Add(coverRow);
        }
        var apply = new Button { Content = TClient("desk_save_changes", "Apply"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = TClient("desk_cancel", "Cancel"), IsCancel = true };
        apply.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, apply } });
        if (!await dialog.ShowDialog<bool>(this)) return;
        session.Edit(row.Index, title.Text ?? "", options is null ? null : options with
        {
            Sram = sram.IsChecked == true, Flash = flash.IsChecked == true, Waitcnt = wait.IsChecked == true,
            Batteryless = battery.IsChecked == true, Dedicated = dedicated.IsChecked == true,
        });
        if (coverChanged)
            await Task.Run(() => session.SetCover(row.Index, pendingCoverPath));
    }

    private sealed class CoverDraftItem
    {
        public required int RowIndex { get; init; }
        public required string Title { get; init; }
        public required string CartTitle { get; init; }
        public required string GameCode { get; init; }
        public required string SizeText { get; init; }
        public required bool Installed { get; init; }
        public required bool HadOriginalCartCover { get; init; }
        public required string? InitialWorkspacePath { get; init; }
        public required bool InitialWorkspaceCleared { get; init; }
        public required string InitialWorkspaceTitle { get; init; }

        public string? DraftPath { get; set; }
        public bool DraftCleared { get; set; }
        public string DraftTitle { get; set; } = "";
        public bool IsManual { get; set; }
        public bool IsMatched { get; set; }
        public string? TransientNote { get; set; }

        public bool HasCover => !DraftCleared && (!string.IsNullOrWhiteSpace(DraftPath) || HadOriginalCartCover);
        public bool DraftCoverDirtyForCart => DraftCleared || !string.IsNullOrWhiteSpace(DraftPath);
        public bool DraftTitleDirtyForCart => !string.Equals(DraftTitle.Trim(), CartTitle, StringComparison.Ordinal);
        public bool HasPendingCartCommit => DraftCoverDirtyForCart || DraftTitleDirtyForCart;
        public bool DialogCoverModified =>
            DraftCleared != InitialWorkspaceCleared ||
            !string.Equals(DraftPath ?? "", InitialWorkspacePath ?? "", StringComparison.OrdinalIgnoreCase);
        public bool DialogTitleModified =>
            !string.Equals(DraftTitle.Trim(), InitialWorkspaceTitle, StringComparison.Ordinal);
        public bool HasAnyChange => HasPendingCartCommit || DialogCoverModified || DialogTitleModified;
        public bool IsMatchable =>
            GameCode.Length == 4 &&
            !(!DraftCleared && !string.IsNullOrWhiteSpace(DraftPath)) &&
            (DraftCleared || !HadOriginalCartCover);
    }

    private async Task OpenCoverManagerDialog()
    {
        if (!session.CanBatchMatchCovers)
            throw new InvalidOperationException(TClient("desk_cover_gba_multicart_only", "Covers are available for GBA multicart games."));
        await PromptCoverCsvNormalizationIfNeededAsync();
        var dialog = BuildCoverManagerDialog(Selected?.Index);
        await dialog.ShowDialog<bool>(this);
    }

    internal Window BuildCoverManagerDialog(int? focusIndex = null)
    {
        var gameRows = session.Rows().Where(r => r.Index >= 0 && !r.Empty).ToArray();
        var drafts = gameRows.Select(r =>
        {
            string? curPath = session.GetCurrentCoverFilePath(r.Index);
            bool cleared = session.IsCoverCleared(r.Index);
            bool hadOriginalCart = session.HasOriginalInstalledCartCover(r.Index);
            string cartTitle = session.GetInstalledMenuTitle(r.Index) ?? r.Title;
            return new CoverDraftItem
            {
                RowIndex = r.Index,
                Title = r.Title,
                CartTitle = cartTitle,
                GameCode = session.GetGbaGameCode(r.Index),
                SizeText = r.SizeText,
                Installed = r.Installed,
                HadOriginalCartCover = hadOriginalCart,
                InitialWorkspacePath = curPath,
                InitialWorkspaceCleared = cleared,
                InitialWorkspaceTitle = r.Title,
                DraftPath = curPath,
                DraftCleared = cleared,
                DraftTitle = r.Title,
                IsManual = !cleared && !string.IsNullOrWhiteSpace(curPath),
            };
        }).ToList();

        var thumbCache = new Dictionary<string, Avalonia.Media.Imaging.Bitmap>(StringComparer.OrdinalIgnoreCase);
        var activeCts = new CancellationTokenSource();

        var dialog = new Window
        {
            Title = TClient("desk_cover_mgr_title", "Cover Manager"),
            Icon = this.Icon,
            Width = 880,
            Height = 580,
            MinWidth = 740,
            MinHeight = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };

        Avalonia.Media.Imaging.Bitmap? LoadThumb(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            if (thumbCache.TryGetValue(path, out var existing)) return existing;
            try
            {
                using var stream = File.OpenRead(path);
                var bmp = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 88);
                thumbCache[path] = bmp;
                return bmp;
            }
            catch { return null; }
        }

        // 顶栏：搜索 + 封面源 + 图片类型 + 一键匹配缺失封面
        var searchBox = new TextBox
        {
            Watermark = TClient("desk_cover_mgr_search", "Filter by title or 4-letter code…"),
            VerticalContentAlignment = VerticalAlignment.Center,
            Height = 32,
        };
        var sourceCombo = new ComboBox
        {
            ItemsSource = new[]
            {
                TClient("desk_online_cover_src_cdn", "CDN mirror (Recommended)"),
                TClient("desk_online_cover_src_libretro", "libretro official"),
                TClient("desk_online_cover_src_off", "Local covers/ only"),
            },
            SelectedIndex = AppConfigService.LoadOnlineCoverSource() switch
            {
                OnlineCoverSourceMode.Libretro => 1,
                OnlineCoverSourceMode.Off => 2,
                _ => 0,
            },
            Width = 178,
            Height = 32,
        };
        var artCombo = new ComboBox
        {
            ItemsSource = new[]
            {
                TClient("desk_online_cover_art_boxart", "Boxart"),
                TClient("desk_online_cover_art_title", "Title"),
                TClient("desk_online_cover_art_snap", "Snap"),
            },
            SelectedIndex = 0,
            Width = 92,
            Height = 32,
        };
        var matchAllBtn = new Button
        {
            Content = TClient("desk_cover_mgr_match_all", "Match missing"),
            Classes = { "primary" },
            Height = 32,
            VerticalAlignment = VerticalAlignment.Center,
        };

        OnlineCoverSourceMode CurrentSource() => sourceCombo.SelectedIndex switch
        {
            1 => OnlineCoverSourceMode.Libretro,
            2 => OnlineCoverSourceMode.Off,
            _ => OnlineCoverSourceMode.Cdn,
        };
        OnlineCoverArtKind CurrentArt() => artCombo.SelectedIndex switch
        {
            1 => OnlineCoverArtKind.Title,
            2 => OnlineCoverArtKind.Snap,
            _ => OnlineCoverArtKind.Boxart,
        };

        sourceCombo.SelectionChanged += (_, _) =>
        {
            AppConfigService.SaveOnlineCoverSource(CurrentSource());
        };

        var topBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(16, 14, 16, 10),
        };
        topBar.Children.Add(searchBox);
        Grid.SetColumn(sourceCombo, 1); topBar.Children.Add(sourceCombo);
        Grid.SetColumn(artCombo, 2); topBar.Children.Add(artCombo);
        Grid.SetColumn(matchAllBtn, 3); topBar.Children.Add(matchAllBtn);

        // 表头栏
        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("38,56,*,215,196"),
            ColumnSpacing = 10,
        };
        TextBlock HeadCell(string text, int col, HorizontalAlignment align = HorizontalAlignment.Left)
        {
            var tb = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = align };
            tb.Classes.Add("field");
            Grid.SetColumn(tb, col);
            return tb;
        }
        headerGrid.Children.Add(HeadCell("#", 0));
        headerGrid.Children.Add(HeadCell(TClient("desk_cover_mgr_col_cover", "Cover"), 1));
        headerGrid.Children.Add(HeadCell(TClient("desk_cover_mgr_col_game", "Game / Code"), 2));
        headerGrid.Children.Add(HeadCell(TClient("desk_cover_mgr_col_status", "Status"), 3));
        headerGrid.Children.Add(HeadCell(TClient("desk_cover_mgr_col_actions", "Actions"), 4, HorizontalAlignment.Right));
        var headerBar = new Border
        {
            Padding = new Thickness(16, 8),
            BorderThickness = new Thickness(0, 1),
            Child = headerGrid,
        };
        headerBar.Bind(Border.BackgroundProperty, this.GetResourceObservable("TableHeader"));
        headerBar.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Rule"));

        var listHost = new StackPanel { Spacing = 0 };
        var scroller = new ScrollViewer
        {
            Content = listHost,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        var summaryText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        summaryText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Muted"));
        var cancelBtn = new Button { Content = TClient("desk_cancel", "Cancel"), IsCancel = true };
        var writeCartBtn = new Button
        {
            Content = TClient("desk_cover_mgr_write_cart", "Write to Cart…"),
            IsVisible = session.CanCommitCoversInPlace(out _),
            IsEnabled = false,
        };
        var applyBtn = new Button { Content = TClient("desk_save_changes", "Apply"), Classes = { "primary" }, IsDefault = true };

        var bottomBar = new Border
        {
            Padding = new Thickness(16, 10),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
                ColumnSpacing = 8,
            },
        };
        bottomBar.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Rule"));
        var bottomGrid = (Grid)bottomBar.Child!;
        bottomGrid.Children.Add(summaryText);
        Grid.SetColumn(cancelBtn, 1); bottomGrid.Children.Add(cancelBtn);
        Grid.SetColumn(writeCartBtn, 2); bottomGrid.Children.Add(writeCartBtn);
        Grid.SetColumn(applyBtn, 3); bottomGrid.Children.Add(applyBtn);

        void RenderSummary()
        {
            int total = drafts.Count;
            int covered = drafts.Count(d => d.HasCover);
            int matchable = drafts.Count(d => d.IsMatchable);
            int dirty = drafts.Count(d => d.HasPendingCartCommit);
            summaryText.Text = TfClient("desk_cover_mgr_summary",
                "{0} games · {1} covered · {2} matchable · {3} pending",
                total, covered, matchable, dirty);
            writeCartBtn.IsEnabled = dirty > 0 && session.CanCommitCoversInPlace(out _);
        }

        // M17/M18: 选中项快速预览、标题编辑、左右切项、导出 PNG、单项撤销
        int selectedDraftIdx = Math.Max(0, drafts.FindIndex(d => d.RowIndex == focusIndex));
        if (selectedDraftIdx >= drafts.Count) selectedDraftIdx = 0;
        var selTitleBox = new TextBox { Width = 220, VerticalContentAlignment = VerticalAlignment.Center };
        var selPrevBtn = new Button { Content = "‹", Width = 30 };
        var selNextBtn = new Button { Content = "›", Width = 30 };
        var selExportBtn = new Button { Content = TClient("desk_cover_mgr_btn_export", "Export PNG…") };
        var selUndoBtn = new Button { Content = TClient("desk_cover_mgr_btn_undo", "Undo") };
        var selPosText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace") };
        bool syncingSel = false;
        void RefreshSelBar()
        {
            syncingSel = true;
            try
            {
                bool hasAny = drafts.Count > 0;
                selPrevBtn.IsEnabled = hasAny && selectedDraftIdx > 0;
                selNextBtn.IsEnabled = hasAny && selectedDraftIdx < drafts.Count - 1;
                if (!hasAny) { selTitleBox.IsEnabled = selExportBtn.IsEnabled = selUndoBtn.IsEnabled = false; selPosText.Text = "00/00"; return; }
                var cur = drafts[selectedDraftIdx];
                selPosText.Text = $"{selectedDraftIdx + 1:00}/{drafts.Count:00}";
                selTitleBox.IsEnabled = true;
                selTitleBox.Text = cur.DraftTitle;
                selExportBtn.IsEnabled = cur.HasCover;
                selUndoBtn.IsEnabled = cur.HasAnyChange;
            }
            finally { syncingSel = false; }
        }
        selTitleBox.TextChanged += (_, _) =>
        {
            if (syncingSel || drafts.Count == 0) return;
            var cur = drafts[selectedDraftIdx];
            cur.DraftTitle = selTitleBox.Text ?? "";
            selUndoBtn.IsEnabled = cur.HasAnyChange;
            RenderSummary();
        };
        var selBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(16, 0, 16, 8),
            Children = { selPrevBtn, selPosText, selNextBtn, selTitleBox, selExportBtn, selUndoBtn },
        };

        string DescribeStatus(CoverDraftItem d)
        {
            if (!string.IsNullOrWhiteSpace(d.TransientNote)) return d.TransientNote;
            if (d.DraftCleared) return TClient("desk_cover_mgr_status_cleared", "Cleared (matchable)");
            if (!string.IsNullOrWhiteSpace(d.DraftPath))
            {
                string fn = Path.GetFileName(d.DraftPath);
                return d.IsMatched
                    ? TfClient("desk_cover_mgr_status_matched", "Matched · {0}", fn)
                    : TfClient("desk_cover_mgr_status_manual", "Manual · {0}", fn);
            }
            if (d.HadOriginalCartCover) return TClient("desk_cover_installed", "Installed cover on cart");
            return TClient("desk_cover_none", "No cover");
        }

        void RenderList()
        {
            listHost.Children.Clear();
            string filter = (searchBox.Text ?? "").Trim();
            foreach (var d in drafts)
            {
                if (filter.Length > 0 &&
                    !d.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !d.GameCode.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;

                var rowGrid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("38,56,*,215,196"),
                    ColumnSpacing = 10,
                    Height = 58,
                };

                var num = new TextBlock
                {
                    Text = (d.RowIndex + 1).ToString("00"),
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                };
                num.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Muted"));
                rowGrid.Children.Add(num);

                // 44×44 缩略图
                var thumbBorder = new Border
                {
                    Width = 44,
                    Height = 44,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    ClipToBounds = true,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                thumbBorder.Bind(Border.BackgroundProperty, this.GetResourceObservable("PreviewPanel"));
                thumbBorder.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Rule"));
                var bmp = d.DraftCleared ? null : LoadThumb(d.DraftPath);
                if (bmp is null && !d.DraftCleared && d.HadOriginalCartCover)
                {
                    try
                    {
                        string cacheKey = $"__cart__{d.RowIndex}";
                        if (!thumbCache.TryGetValue(cacheKey, out bmp) && session.ExportInstalledCoverPng(d.RowIndex) is { } pngBytes)
                        {
                            using var ms = new MemoryStream(pngBytes);
                            bmp = new Avalonia.Media.Imaging.Bitmap(ms);
                            thumbCache[cacheKey] = bmp;
                        }
                    }
                    catch { bmp = null; }
                }
                if (bmp is not null)
                {
                    thumbBorder.Child = new Avalonia.Controls.Image { Source = bmp, Stretch = Stretch.UniformToFill };
                }
                else if (!d.DraftCleared && d.HadOriginalCartCover)
                {
                    var badge = new TextBlock
                    {
                        Text = "CART",
                        FontSize = 11,
                        FontWeight = FontWeight.SemiBold,
                        FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    badge.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentInk"));
                    thumbBorder.Child = badge;
                }
                else
                {
                    var empty = new TextBlock
                    {
                        Text = d.DraftCleared ? "CLR" : "—",
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    empty.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Muted"));
                    thumbBorder.Child = empty;
                }
                Grid.SetColumn(thumbBorder, 1);
                rowGrid.Children.Add(thumbBorder);

                // 标题 + 4 位码 / 容量 / 状态
                string stateTag = d.Installed
                    ? TClient("desk_cover_mgr_tag_installed", "On cart")
                    : TClient("desk_cover_mgr_tag_pending", "Pending");
                string codeDisplay = d.GameCode.Length == 4 ? d.GameCode : "----";
                var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                var titleText = new TextBlock
                {
                    Text = d.Title,
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                ToolTip.SetTip(titleText, d.Title);
                var metaText = new TextBlock
                {
                    Text = $"{codeDisplay}  ·  {d.SizeText}  ·  {stateTag}",
                    FontSize = 12,
                    FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                metaText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Muted"));
                infoStack.Children.Add(titleText);
                infoStack.Children.Add(metaText);
                Grid.SetColumn(infoStack, 2);
                rowGrid.Children.Add(infoStack);

                // 封面状态文字
                var statusTb = new TextBlock
                {
                    Text = DescribeStatus(d),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                ToolTip.SetTip(statusTb, statusTb.Text);
                if (d.DraftCleared)
                    statusTb.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("WarnPillFill"));
                else if (d.IsMatched || d.IsManual || d.HadOriginalCartCover)
                    statusTb.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentInk"));
                else
                    statusTb.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Muted"));
                Grid.SetColumn(statusTb, 3);
                rowGrid.Children.Add(statusTb);

                // 行内 3 按钮：在线 / 选图… / 清除
                var onlineBtn = new Button
                {
                    Content = TClient("desk_cover_mgr_btn_online", "Online"),
                    Padding = new Thickness(9, 4),
                    FontSize = 12,
                    IsEnabled = d.GameCode.Length == 4,
                };
                var pickBtn = new Button
                {
                    Content = TClient("desk_cover_mgr_btn_pick", "Browse…"),
                    Padding = new Thickness(9, 4),
                    FontSize = 12,
                };
                var clearBtn = new Button
                {
                    Content = TClient("desk_clear_cover", "Clear"),
                    Padding = new Thickness(9, 4),
                    FontSize = 12,
                    IsEnabled = d.HasCover,
                };
                onlineBtn.Click += async (_, _) =>
                {
                    var mode = CurrentSource();
                    if (mode == OnlineCoverSourceMode.Off)
                    {
                        d.TransientNote = TClient("desk_online_cover_disabled", "Online covers are off. Switch to CDN or official source first.");
                        RenderList();
                        return;
                    }
                    d.TransientNote = TClient("desk_online_cover_fetching", "Fetching cover…");
                    RenderList();
                    try
                    {
                        var res = await OnlineCoverCatalogService.FetchGbaCoverAsync(
                            d.GameCode, CurrentArt(), mode, forceRefresh: false, ct: activeCts.Token);
                        if (res.Found && !string.IsNullOrWhiteSpace(res.LocalPath))
                        {
                            d.DraftPath = res.LocalPath;
                            d.DraftCleared = false;
                            d.IsManual = false;
                            d.IsMatched = true;
                            d.TransientNote = null;
                        }
                        else
                        {
                            d.TransientNote = TfClient("desk_online_cover_not_found", "No cover found ({0})", d.GameCode);
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    RefreshSelBar();
                    RenderList();
                    RenderSummary();
                };
                pickBtn.Click += async (_, _) =>
                {
                    try
                    {
                        string picked = (await Pick(TClient("desk_choose_cover_title", "Choose cover"),
                            false, "png", "jpg", "jpeg", "bmp", "webp"))[0];
                        d.DraftPath = picked;
                        d.DraftCleared = false;
                        d.IsManual = true;
                        d.IsMatched = false;
                        d.TransientNote = null;
                        RefreshSelBar();
                        RenderList();
                        RenderSummary();
                    }
                    catch (OperationCanceledException) { }
                };
                clearBtn.Click += (_, _) =>
                {
                    d.DraftPath = null;
                    d.DraftCleared = true;
                    d.IsManual = false;
                    d.IsMatched = false;
                    d.TransientNote = null;
                    RefreshSelBar();
                    RenderList();
                    RenderSummary();
                };

                var actionPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { onlineBtn, pickBtn, clearBtn },
                };
                Grid.SetColumn(actionPanel, 4);
                rowGrid.Children.Add(actionPanel);

                var rowBorder = new Border
                {
                    Padding = new Thickness(16, 0),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Child = rowGrid,
                };
                rowBorder.Bind(Border.BorderBrushProperty, this.GetResourceObservable("RowLine"));
                int rowDraftIndex = drafts.IndexOf(d);
                if (selectedDraftIdx == rowDraftIndex)
                    rowBorder.Bind(Border.BackgroundProperty, this.GetResourceObservable("TableHeader"));
                rowBorder.PointerPressed += (_, _) =>
                {
                    if (selectedDraftIdx == rowDraftIndex) return;
                    selectedDraftIdx = rowDraftIndex;
                    RefreshSelBar();
                    RenderList();
                };
                listHost.Children.Add(rowBorder);
            }
        }

        matchAllBtn.Click += async (_, _) =>
        {
            var targets = drafts.Where(d => d.IsMatchable).ToList();
            if (targets.Count == 0)
            {
                summaryText.Text = TClient("desk_online_cover_batch_none",
                    "No GBA games need cover matching (existing and manual covers preserved).");
                return;
            }
            matchAllBtn.IsEnabled = false;
            var mode = CurrentSource();
            var art = CurrentArt();
            int hit = 0;
            try
            {
                foreach (var d in targets)
                {
                    d.TransientNote = TClient("desk_online_cover_fetching", "Fetching cover…");
                    RenderList();
                    string? path = art == OnlineCoverArtKind.Boxart ? session.TryFindLocalCatalogCover(d.GameCode) : null;
                    if (path is null)
                    {
                        var cached = OnlineCoverCatalogService.TryGetCachedCoverPath(d.GameCode, art);
                        if (cached is not null) path = cached;
                        else if (mode != OnlineCoverSourceMode.Off)
                        {
                            var res = await OnlineCoverCatalogService.FetchGbaCoverAsync(
                                d.GameCode, art, mode, ct: activeCts.Token);
                            if (res.Found) path = res.LocalPath;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        d.DraftPath = path;
                        d.DraftCleared = false;
                        d.IsManual = false;
                        d.IsMatched = true;
                        d.TransientNote = null;
                        hit++;
                    }
                    else
                    {
                        d.TransientNote = TfClient("desk_online_cover_not_found", "No cover found ({0})", d.GameCode);
                    }
                    RefreshSelBar();
                    RenderList();
                    RenderSummary();
                }
                summaryText.Text = TfClient("desk_online_cover_batch_done",
                    "Cover matching finished: matched {0}/{1} (existing and manual covers preserved)",
                    hit, targets.Count);
            }
            catch (OperationCanceledException) { }
            finally { matchAllBtn.IsEnabled = true; }
        };

        selPrevBtn.Click += (_, _) => { if (selectedDraftIdx > 0) { selectedDraftIdx--; RefreshSelBar(); RenderList(); } };
        selNextBtn.Click += (_, _) => { if (selectedDraftIdx < drafts.Count - 1) { selectedDraftIdx++; RefreshSelBar(); RenderList(); } };
        selExportBtn.Click += async (_, _) =>
        {
            if (drafts.Count == 0) return;
            var cur = drafts[selectedDraftIdx];
            try
            {
                byte[]? png = null;
                if (!cur.DraftCleared && !string.IsNullOrWhiteSpace(cur.DraftPath) && File.Exists(cur.DraftPath))
                {
                    png = Form1.EncodeCoverPngFromFile(cur.DraftPath);
                }
                else if (!cur.DraftCleared && cur.HadOriginalCartCover)
                {
                    png = session.ExportInstalledCoverPng(cur.RowIndex);
                }
                if (png is null) return;
                string savePath = await Destination(TClient("desk_cover_mgr_btn_export", "Export PNG…"), cur.Title, "png");
                await Task.Run(() => Form1.SaveFile(savePath, png));
                AddLog(savePath);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ShowError(ex); }
        };
        selUndoBtn.Click += (_, _) =>
        {
            if (drafts.Count == 0) return;
            var cur = drafts[selectedDraftIdx];
            // 仅重置对话框内草稿，取消时不破坏外部工作区状态
            cur.DraftPath = null;
            cur.DraftCleared = false;
            cur.DraftTitle = cur.CartTitle;
            cur.IsManual = false;
            cur.IsMatched = false;
            cur.TransientNote = null;
            RefreshSelBar();
            RenderList();
            RenderSummary();
        };
        bool isWritingToCart = false;
        dialog.Closing += (_, e) =>
        {
            if (isWritingToCart) e.Cancel = true;
        };
        dialog.KeyDown += (_, e) =>
        {
            if (isWritingToCart || dialog.FocusManager?.GetFocusedElement() is TextBox) return;
            if (e.Key == Avalonia.Input.Key.Left && selectedDraftIdx > 0)
            { selectedDraftIdx--; RefreshSelBar(); RenderList(); e.Handled = true; }
            else if (e.Key == Avalonia.Input.Key.Right && selectedDraftIdx < drafts.Count - 1)
            { selectedDraftIdx++; RefreshSelBar(); RenderList(); e.Handled = true; }
        };

        searchBox.TextChanged += (_, _) => RenderList();
        cancelBtn.Click += (_, _) => { if (!isWritingToCart) dialog.Close(false); };
        writeCartBtn.Click += async (_, _) =>
        {
            if (isWritingToCart) return;
            try
            {
                if (!session.CanCommitCoversInPlace(out string blocked))
                { ShowError(new InvalidOperationException(blocked)); return; }
                var edits = drafts.Select(d => new CoverCommitEntry(
                    d.RowIndex, d.DraftTitle, d.DraftPath, d.DraftCleared,
                    d.DraftCoverDirtyForCart, d.DraftTitleDirtyForCart)).ToArray();
                if (!edits.Any(e => e.CoverChanged || e.TitleChanged)) return;
                if (!await Confirm(TClient("desk_cover_inplace_confirm",
                        "Write these cover/title changes directly to the cartridge menu area? ROM data and saves will not be erased."), true))
                    return;
                isWritingToCart = true;
                topBar.IsEnabled = selBar.IsEnabled = scroller.IsEnabled = false;
                cancelBtn.IsEnabled = writeCartBtn.IsEnabled = applyBtn.IsEnabled = false;
                var ct = operation?.Token ?? CancellationToken.None;
                bool closeAfterWrite = false;
                try
                {
                    await Task.Run(() => session.CommitCoversAndTitlesInPlace(edits, ct), ct);
                    closeAfterWrite = true;
                }
                catch
                {
                    if (session.Scan is null) closeAfterWrite = true;
                    throw;
                }
                finally
                {
                    isWritingToCart = false;
                    topBar.IsEnabled = selBar.IsEnabled = scroller.IsEnabled = true;
                    cancelBtn.IsEnabled = applyBtn.IsEnabled = true;
                    RenderSummary();
                    Render();
                    if (closeAfterWrite) dialog.Close(session.Scan is not null);
                }
            }
            catch (Exception ex) { ShowError(ex); }
        };
        applyBtn.Click += (_, _) =>
        {
            if (isWritingToCart) return;
            try
            {
                foreach (var d in drafts)
                {
                    if (d.DialogCoverModified)
                    {
                        if (!d.DraftCleared && string.IsNullOrWhiteSpace(d.DraftPath))
                            session.RevertCover(d.RowIndex);
                        else
                            session.SetCover(d.RowIndex, d.DraftCleared ? null : d.DraftPath);
                    }
                    if (d.DialogTitleModified)
                        session.Edit(d.RowIndex, d.DraftTitle, null);
                }
                Render();
                dialog.Close(true);
            }
            catch (Exception ex) { ShowError(ex); }
        };
        dialog.Closed += (_, _) =>
        {
            try { activeCts.Cancel(); } catch { }
            activeCts.Dispose();
            foreach (var bmp in thumbCache.Values) bmp.Dispose();
            thumbCache.Clear();
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        root.Children.Add(topBar);
        Grid.SetRow(selBar, 1); root.Children.Add(selBar);
        Grid.SetRow(headerBar, 2); root.Children.Add(headerBar);
        Grid.SetRow(scroller, 3); root.Children.Add(scroller);
        Grid.SetRow(bottomBar, 4); root.Children.Add(bottomBar);
        dialog.Content = root;

        RefreshSelBar();
        RenderList();
        RenderSummary();
        return dialog;
    }

    private async Task EditMenuHeaderTitleDialog()
    {
        if (!session.CanEditMenuHeaderTitle(out int maxLen, out string curTitle, out string reason))
            throw new InvalidOperationException(reason);
        var panel = new StackPanel { Spacing = 12 };
        var dialog = Dialog(TClient("desk_menu_edit_menu_title", "Edit menu header title…"), panel, 420);
        panel.Children.Add(Paragraph(TfClient("desk_menu_title_hint",
            "Menu ROM header title (up to {0} printable ASCII characters):", maxLen)));
        var input = new TextBox { Text = curTitle, MaxLength = maxLen };
        panel.Children.Add(input);
        var ok = new Button { Content = TClient("desk_save_changes", "Apply"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = TClient("desk_cancel", "Cancel"), IsCancel = true };
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, ok } });
        if (!await dialog.ShowDialog<bool>(this)) return;
        session.EditMenuHeaderTitle(input.Text ?? "");
    }

    private async Task OpenGbcMenuPreviewDialog()
    {
        var panel = new StackPanel { Spacing = 12 };
        var dlg = Dialog(TClient("desk_menu_gbc_preview", "GBC preview & font…"), panel, 520);
        var langCombo = new ComboBox
        {
            ItemsSource = new[] { "English", "中文" },
            SelectedIndex = session.PreferredGbcMenuChoiceIndex,
            MinWidth = 130,
        };
        var fontCombo = new ComboBox { MinWidth = 220 };
        var img = new Avalonia.Controls.Image { Width = 320, Height = 288, Stretch = Stretch.Uniform };
        Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(img, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        var hint = Paragraph("");
        bool syncing = false;
        IReadOnlyList<(string FileName, string DisplayName, string FullPath)> fonts = [];

        void ReloadFonts()
        {
            syncing = true;
            try
            {
                fonts = session.ListAvailableGbcFonts();
                fontCombo.ItemsSource = fonts.Select(f => f.DisplayName).ToArray();
                string cur = session.FontPath ?? "";
                int idx = -1;
                for (int i = 0; i < fonts.Count; i++)
                {
                    if (string.Equals(fonts[i].FileName, cur, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fonts[i].FullPath, cur, StringComparison.OrdinalIgnoreCase))
                    { idx = i; break; }
                }
                fontCombo.SelectedIndex = idx >= 0 ? idx : fonts.Count > 0 ? 0 : -1;
            }
            finally { syncing = false; }
        }

        void RefreshGbcImg()
        {
            fontCombo.IsEnabled = langCombo.SelectedIndex == 1 && fonts.Count > 0;
            var old = img.Source;
            img.Source = null;
            (old as IDisposable)?.Dispose();
            try
            {
                if (session.PreviewPng(0) is { } png)
                {
                    using var ms = new MemoryStream(png);
                    img.Source = new Avalonia.Media.Imaging.Bitmap(ms);
                    hint.Text = langCombo.SelectedIndex == 1
                        ? T("ui", "gbc_preview_settings_hint", "Changes are previewed immediately and will be used the next time you burn or update the menu.")
                        : T("ui", "gbc_preview_english_hint", "The English menu uses its built-in font. The selected language will be used the next time you burn or update the menu.");
                }
                else hint.Text = TClient("desk_font_12px", "Select a 12 px menu font.");
            }
            catch (Exception ex) { hint.Text = ex.Message; }
        }

        langCombo.SelectionChanged += (_, _) =>
        {
            if (syncing || langCombo.SelectedIndex < 0) return;
            session.SetGbcPreviewLanguage(langCombo.SelectedIndex);
            RefreshGbcImg();
            Render();
        };
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (syncing || fontCombo.SelectedIndex < 0 || fontCombo.SelectedIndex >= fonts.Count) return;
            var picked = fonts[fontCombo.SelectedIndex];
            session.SetGbcPreviewFont(picked.FullPath, picked.FileName);
            RefreshGbcImg();
            Render();
        };

        var importBtn = new Button { Content = TClient("desk_menu_choose_font", "Import…") };
        importBtn.Click += async (_, _) =>
        {
            try
            {
                await ChooseFont();
                ReloadFonts();
                RefreshGbcImg();
                Render();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ShowError(ex); }
        };

        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { langCombo, fontCombo, importBtn } });
        panel.Children.Add(new Border { Child = img, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(8) });
        panel.Children.Add(hint);
        var closeBtn = new Button { Content = TClient("cfg_close", "Close"), Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };
        closeBtn.Click += (_, _) => dlg.Close();
        panel.Children.Add(closeBtn);
        dlg.Closed += (_, _) => { (img.Source as IDisposable)?.Dispose(); };
        ReloadFonts();
        RefreshGbcImg();
        await dlg.ShowDialog(this);
    }

    private async Task ConfigureNes()
    {
        int index = SelectedGame().Index;
        var game = await Task.Run(() => session.ReadNesConfiguration(index));
        var info = game.Info;
        var panel = new StackPanel { Spacing = 10 };
        var dialog = Dialog("NES · " + game.Name, panel, 540);
        panel.Children.Add(Paragraph(
            $"{T("fc", "header_mapper", "Original Mapper")}: {game.HeaderMapperDisplay} · PRG {info.PrgBytes / 1024} KiB · CHR-ROM {info.ChrBytes / 1024} KiB"));
        NumericUpDown Field(string label, int value, int maximum)
        {
            var field = new NumericUpDown { Minimum = 0, Maximum = maximum, Value = value, FormatString = "0", Width = 180 };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            line.Children.Add(Paragraph(label));
            Grid.SetColumn(field, 1);
            line.Children.Add(field);
            panel.Children.Add(line);
            return field;
        }
        var mapper = Field("Mapper", info.Mapper, 4095);
        var sub = Field("Submapper", info.Submapper, 15);
        var work = Field("WRAM (B)", info.WorkRamBytes, 60 * 8192);
        var save = Field("PRG NVRAM (B)", info.SaveRamBytes, 60 * 8192);
        var chr = Field("CHR RAM (B)", info.ChrRamBytes, int.MaxValue);
        var chrSave = Field("CHR NVRAM (B)", info.SaveChrRamBytes, 60 * 8192);
        var battery = new CheckBox { Content = TClient("desk_nes_battery", "Battery-backed save"), IsChecked = info.Battery };
        panel.Children.Add(battery);
        var desc = Paragraph("");
        desc.FontSize = 12;
        panel.Children.Add(desc);
        NesRomInfo? automatic = info;
        bool syncingFields = false;
        void LoadFields(NesRomInfo target, NesRomInfo? keepAuto = null)
        {
            syncingFields = true;
            try
            {
                mapper.Value = Math.Clamp(target.Mapper, 0, 4095);
                sub.Value = Math.Clamp(target.Submapper, 0, 15);
                work.Value = Math.Clamp(target.WorkRamBytes, 0, 60 * 8192);
                save.Value = Math.Clamp(target.SaveRamBytes, 0, 60 * 8192);
                chr.Value = Math.Clamp(target.ChrRamBytes, 0, int.MaxValue);
                chrSave.Value = Math.Clamp(target.SaveChrRamBytes, 0, 60 * 8192);
                battery.IsChecked = target.Battery;
                desc.Text = session.LocalizeMixMetadata(target.MetadataSource) +
                            (target.Error is not null ? "\n" + target.Error :
                             string.IsNullOrWhiteSpace(target.Warning) ? "" : "\n" + session.LocalizeMixMetadata(target.Warning));
                automatic = keepAuto;
            }
            finally { syncingFields = false; }
        }
        void MarkDirty() { if (!syncingFields) automatic = null; }
        foreach (var n in new[] { mapper, sub, work, save, chr, chrSave }) n.ValueChanged += (_, _) => MarkDirty();
        battery.IsCheckedChanged += (_, _) => MarkDirty();
        LoadFields(info, info);

        static int Number(NumericUpDown field) => field.Value is decimal n && decimal.Truncate(n) == n
            ? (int)n : throw new InvalidDataException(TClient("desk_enter_int", "Enter an integer."));

        var detect = new Button { Content = T("fc", "auto_identify", "Auto-identify") };
        detect.Click += (_, _) =>
        {
            try
            {
                var auto = Form1.ComputeNesAutoIdentify(game);
                LoadFields(auto, auto);
            }
            catch (Exception ex) { ShowError(ex); }
        };
        var defaults = new Button { Content = T("fc", "mapper_defaults", "Mapper RAM defaults") };
        defaults.Click += (_, _) =>
        {
            try { LoadFields(Form1.ComputeNesMapperDefaults(game, Number(mapper), Number(sub))); }
            catch (Exception ex) { ShowError(ex); }
        };
        int? suggestedMapper = Form1.DetectNesSuggestedMapper(game);
        var candidate = new Button
        {
            Content = T("fc", "use_candidate", "Use candidate board"),
            IsVisible = suggestedMapper.HasValue,
        };
        candidate.Click += (_, _) =>
        {
            try
            {
                if (suggestedMapper is int id) LoadFields(Form1.ComputeNesMapperDefaults(game, id, 0));
            }
            catch (Exception ex) { ShowError(ex); }
        };
        var apply = new Button { Content = TClient("desk_apply", "Apply"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = TClient("desk_cancel", "Cancel"), IsCancel = true };
        var btnWrap = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btnWrap.Children.Add(detect);
        btnWrap.Children.Add(defaults);
        btnWrap.Children.Add(candidate);
        btnWrap.Children.Add(cancel);
        btnWrap.Children.Add(apply);
        foreach (Control c in btnWrap.Children) c.Margin = new Thickness(6, 4, 0, 0);
        panel.Children.Add(btnWrap);
        apply.Click += (_, _) => dialog.Close(1);
        cancel.Click += (_, _) => dialog.Close(0);
        int choice = await dialog.ShowDialog<int>(this);
        if (choice != 1) return;
        var selected = Form1.BuildManualNesConfiguration(
            game, Number(mapper), Number(sub), Number(work), Number(save), Number(chr), Number(chrSave),
            battery.IsChecked == true, automatic);
        session.SetNesConfiguration(index, game, selected);
    }

    private async Task PreviewMixTitleDialog()
    {
        int index = SelectedGame().Index;
        var preview = await Task.Run(() => session.BuildMixTitlePreview(index));
        using var listMs = new MemoryStream(preview.ListPng);
        using var detailMs = new MemoryStream(preview.DetailPng);
        using var scrollMs = new MemoryStream(preview.ScrollPng);
        using var listBmp = new Avalonia.Media.Imaging.Bitmap(listMs);
        using var detailBmp = new Avalonia.Media.Imaging.Bitmap(detailMs);
        using var scrollBmp = new Avalonia.Media.Imaging.Bitmap(scrollMs);

        var panel = new StackPanel { Spacing = 10 };
        var dlg = Dialog(T("fc", "title_preview", "12px title preview"), panel, 680);
        panel.Children.Add(Paragraph(preview.Name));
        Avalonia.Controls.Image MakeImg(Avalonia.Media.Imaging.Bitmap bmp)
        {
            var im = new Avalonia.Controls.Image { Source = bmp, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left };
            Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(im, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
            return im;
        }
        panel.Children.Add(new TextBlock { Text = T("fc", "title_list_preview", "List (208 x 12 px, 4x)"), FontSize = 12 });
        panel.Children.Add(new Border { Padding = new Thickness(6), Background = Brushes.White, Child = MakeImg(listBmp) });
        panel.Children.Add(new TextBlock { Text = T("fc", "title_detail_preview", "Details (two 12px lines, 4x)"), FontSize = 12 });
        panel.Children.Add(new Border { Padding = new Thickness(6), Background = Brushes.White, Child = MakeImg(detailBmp) });
        panel.Children.Add(new TextBlock { Text = T("fc", "title_scroll_preview", "Full title (scroll horizontally)"), FontSize = 12 });
        panel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(6), Background = Brushes.White, Child = MakeImg(scrollBmp) },
        });
        panel.Children.Add(Paragraph(string.IsNullOrEmpty(preview.MissingCharacters)
            ? T("fc", "title_exact_preview", "These exact 12px bitmaps are written to the card.")
            : T("fc", "title_missing", "Missing glyphs:") + " " + preview.MissingCharacters));
        var close = new Button { Content = TClient("cfg_close", "Close"), Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => dlg.Close();
        panel.Children.Add(close);
        await dlg.ShowDialog(this);
    }

    private async Task BatchCheckNesConfigurationsDialog()
    {
        var token = operation?.Token ?? CancellationToken.None;
        var report = await Task.Run(() => session.PreviewBatchRebuildNesConfigurations(token), token);
        if (report.Items.Count == 0)
        {
            await Ask(T("fc", "rebuild_config", "Check / rebuild NES configuration"), report.FullText, false, TClient("cfg_close", "Close"));
            return;
        }
        var panel = new StackPanel { Spacing = 12 };
        var dlg = Dialog(T("fc", "rebuild_config", "Check / rebuild NES configuration"), panel, 720);
        panel.Children.Add(new TextBox
        {
            Text = report.FullText,
            IsReadOnly = true,
            AcceptsReturn = true,
            Height = 320,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            FontSize = 12,
        });
        var apply = new Button { Content = T("fc", "apply_config", "Apply to list"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = TClient("desk_cancel", "Cancel"), IsCancel = true };
        apply.Click += (_, _) => dlg.Close(true);
        cancel.Click += (_, _) => dlg.Close(false);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, apply } });
        if (!await dlg.ShowDialog<bool>(this)) return;
        session.ApplyBatchRebuildNesConfigurations(report);
    }

    private string FormatConfigSummary(CartridgeModuleBundle? bundle) =>
        CartridgeConfigSummaryFormatter.FormatSummary(bundle, selectedHapticBankValidation);

    private static string FormatPowerSummary(CartridgePowerPolicy power) =>
        CartridgePowerFormatter.FormatSummary(power);

    internal Window BuildCartridgeConfigDialog(CartridgeModuleBundle bundle)
    {
        var panel = new StackPanel { Spacing = 14 };
        var dialog = Dialog(TClient("cfg_title", "Cartridge Configuration") + " · " + bundle.Entry.Revision, panel, 520);

        // 统一头部：直接展示卡带名、供电策略与三套策略积木
        IBrush? ThemeBrush(string key, IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
        var mutedBrush = ThemeBrush("Muted", Brushes.SlateGray);
        var accentBrush = ThemeBrush("AccentInk", Brushes.Teal);
        var panelBrush = ThemeBrush("PreviewPanel", new SolidColorBrush(Avalonia.Media.Color.FromArgb(24, 128, 128, 128)));

        var headerLines = new StackPanel { Spacing = 4 };
        headerLines.Children.Add(new TextBlock { Text = DefaultNorStrategy.LocalizedDisplayName(bundle.Entry), FontWeight = FontWeight.SemiBold, FontSize = 14 });
        headerLines.Children.Add(new TextBlock
        {
            Text = TfClient("cfg_power_label", "Power: {0}", FormatPowerSummary(bundle.Power)),
            FontSize = 12,
            Foreground = mutedBrush,
        });
        headerLines.Children.Add(new TextBlock
        {
            Text = $"NOR: {bundle.Nor.Strategy}   ·   {TClient("cfg_lbl_save", "Save")}: {bundle.SaveIo.Strategy}   ·   {TClient("cfg_lbl_config", "Config")}: {bundle.Config.Strategy}",
            FontSize = 12,
            Foreground = accentBrush,
        });

        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            Background = panelBrush,
            Child = headerLines,
        });

        if (bundle.Config is HapticBankV2ConfigStrategy haptic)
        {
            panel.Children.Add(Paragraph(TfClient(
                "cfg_haptic_intro",
                "Standalone haptic bank ({0} · {1} slots · {2}). Reads/writes only controller haptic slots, separate from ROM, point files and saves.",
                haptic.Format ?? "", haptic.ExpectedSlotCount, haptic.Protocol ?? "")));

            var fileBox = new TextBox
            {
                IsReadOnly = true,
                Text = selectedHapticBankPath ?? "",
                Watermark = TClient("cfg_haptic_watermark", "No haptic file selected"),
            };
            var statusText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            var cartStatusText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = mutedBrush, IsVisible = false };
            void SetCartStatus(string text, IBrush? brush)
            {
                cartStatusText.Text = text;
                if (brush is not null) cartStatusText.Foreground = brush;
                cartStatusText.IsVisible = !string.IsNullOrEmpty(text);
            }
            var writeProgress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 6, IsVisible = false };
            var writeOnly = new Button { Content = TClient("cfg_haptic_write_only", "Write haptics"), Classes = { "primary" } };
            var readCartBtn = new Button { Content = TClient("cfg_haptic_read_status", "Read cart status") };
            var cancelWriteBtn = new Button { Content = TClient("cfg_haptic_cancel", "Stop"), IsVisible = false };
            var close = new Button { Content = TClient("cfg_close", "Close"), IsCancel = true, IsDefault = true };
            var pickBtn = new Button { Content = TClient("cfg_haptic_pick_btn", "Choose file…") };
            CancellationTokenSource? writeCts = null;
            bool transferring = false;

            void UpdateHapticStatus()
            {
                fileBox.Text = selectedHapticBankPath ?? "";
                if (selectedHapticBankValidation is null)
                {
                    statusText.Text = TfClient(
                        "cfg_haptic_hint",
                        "Select a {0} {1}-slot bank file such as shared-50-slots.json.",
                        haptic.Format ?? "", haptic.ExpectedSlotCount);
                    statusText.Foreground = mutedBrush;
                }
                else if (selectedHapticBankValidation.IsValid)
                {
                    string shaShort = selectedHapticBankValidation.Sha256 is { Length: > 16 } s
                        ? s[..16] + "…" : selectedHapticBankValidation.Sha256 ?? "—";
                    int populated = selectedHapticBankParsed?.PopulatedCount ?? selectedHapticBankValidation.SlotCount;
                    statusText.Text = TfClient(
                        "cfg_haptic_valid_ext",
                        "✓ Loaded: {0} slots ({1} active) · {2} · SHA256 {3}",
                        selectedHapticBankValidation.SlotCount, populated, selectedHapticBankValidation.Schema ?? "json", shaShort);
                    statusText.Foreground = accentBrush;
                }
                else
                {
                    statusText.Text = "✗ " + (selectedHapticBankValidation.Error ?? TClient("cfg_haptic_invalid_default", "Invalid file format"));
                    statusText.Foreground = Brushes.IndianRed;
                }
                writeOnly.IsEnabled = !transferring && selectedHapticBankParsed is not null;
                readCartBtn.IsEnabled = !transferring;
                pickBtn.IsEnabled = !transferring;
                close.IsEnabled = !transferring;
                cancelWriteBtn.IsVisible = transferring && writeCts is not null;
            }
            UpdateHapticStatus();

            pickBtn.Click += async (_, _) =>
            {
                try
                {
                    var files = await Pick(TClient("cfg_haptic_pick_title", "Select haptic file"), false, "json");
                    if (files.Length == 0) return;
                    selectedHapticBankPath = files[0];
                    string json = await File.ReadAllTextAsync(files[0]);
                    try
                    {
                        var parsed = HapticBankCodec.ParseBankJson(json);
                        selectedHapticBankParsed = parsed;
                        selectedHapticBankValidation = new(true, null, parsed.Schema ?? haptic.Format, parsed.Sha256, parsed.Capacity, parsed.FileCrcs.Count);
                    }
                    catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
                    {
                        selectedHapticBankParsed = null;
                        selectedHapticBankValidation = new(false, ex.Message);
                    }
                    UpdateHapticStatus();
                    Render();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    selectedHapticBankParsed = null;
                    selectedHapticBankValidation = new(false, ex.Message);
                    UpdateHapticStatus();
                }
            };

            readCartBtn.Click += async (_, _) =>
            {
                if (transferring) return;
                transferring = true;
                SetCartStatus(TClient("cfg_haptic_reading_status", "Reading CFD8 status from cartridge…"), mutedBrush);
                UpdateHapticStatus();
                try
                {
                    var info = await Task.Run(() => session.QueryHapticsLibraryFromCart());
                    if (!info.Raw.Supported)
                        SetCartStatus(TfClient("haptic_err_unsupported", "Cartridge did not return CFD8 magic (got {0}). Confirm 1.2L firmware.", info.Raw.MagicHex), Brushes.IndianRed);
                    else
                        SetCartStatus(TfClient(
                            "cfg_haptic_cart_status",
                            "Cartridge CFD8 ready · {0} slots ({1} occupied) · driver status 0x{2:X2}",
                            info.Capacity, info.OccupiedCount, info.Raw.DriverStatus), accentBrush);
                }
                catch (Exception ex)
                {
                    SetCartStatus(ex.Message, Brushes.IndianRed);
                }
                finally
                {
                    transferring = false;
                    UpdateHapticStatus();
                }
            };

            cancelWriteBtn.Click += (_, _) => writeCts?.Cancel();

            writeOnly.Click += async (_, _) =>
            {
                if (transferring || selectedHapticBankParsed is not { } parsed) return;
                transferring = true;
                writeCts = new CancellationTokenSource();
                var token = writeCts.Token;
                writeProgress.IsVisible = true;
                writeProgress.Value = 0;
                SetCartStatus(TfClient("cfg_haptic_write_start", "Writing {0} haptic slots via CFD8_MAILBOX…", parsed.Capacity), mutedBrush);
                UpdateHapticStatus();
                try
                {
                    await Task.Run(() => session.WriteHapticsBankToCart(parsed.Slots, (slotId, totalSlots, word, totalWords) =>
                    {
                        double pct = totalSlots <= 0 ? 0 : slotId == 0 ? 0 : ((slotId - 1) + (double)word / totalWords) / totalSlots * 100.0;
                        Dispatcher.UIThread.Post(() =>
                        {
                            writeProgress.Value = Math.Clamp(pct, 0, 100);
                            if (slotId > 0)
                                SetCartStatus(TfClient("cfg_haptic_write_progress", "Writing slot #{0}/{1} (word {2}/{3})…", slotId, totalSlots, word, totalWords), mutedBrush);
                        });
                    }, token), token);

                    writeProgress.Value = 100;
                    string doneText = TfClient("cfg_haptic_write_done", "✓ Wrote {0} haptic slots. ROM and saves were not modified.", parsed.Capacity);
                    SetCartStatus(doneText, accentBrush);
                    AddLog(doneText);
                }
                catch (OperationCanceledException)
                {
                    SetCartStatus(TClient("cfg_haptic_write_cancelled", "Haptic write cancelled."), mutedBrush);
                }
                catch (Exception ex)
                {
                    string errText = "✗ " + ex.Message;
                    SetCartStatus(errText, Brushes.IndianRed);
                    AddLog(errText);
                }
                finally
                {
                    writeCts.Dispose();
                    writeCts = null;
                    transferring = false;
                    UpdateHapticStatus();
                }
            };

            dialog.Closing += (_, e) =>
            {
                if (transferring) e.Cancel = true;
            };

            var fileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            fileRow.Children.Add(fileBox);
            Grid.SetColumn(pickBtn, 1);
            fileRow.Children.Add(pickBtn);
            panel.Children.Add(fileRow);
            panel.Children.Add(statusText);

            var syncCheck = new CheckBox
            {
                Content = TClient("cfg_haptic_sync_burn", "Update haptics when burning games"),
                IsChecked = syncHapticOnBurn,
            };
            syncCheck.IsCheckedChanged += (_, _) => syncHapticOnBurn = syncCheck.IsChecked == true;
            panel.Children.Add(syncCheck);

            panel.Children.Add(writeProgress);
            panel.Children.Add(cartStatusText);

            panel.Children.Add(new TextBlock
            {
                Text = "ⓘ " + haptic.NotReadyReason,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = mutedBrush,
            });

            close.Click += (_, _) => dialog.Close();
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
                Children = { readCartBtn, cancelWriteBtn, writeOnly, close },
            });
        }
        else if (bundle.Config is VirtualClockConfigStrategy clock)
        {
            var modeCheck = new CheckBox { Content = TClient("cfg_rtc_mode", "Clock mode"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            var modeBox = new ComboBox
            {
                ItemsSource = new[] { TClient("cfg_rtc_mode_virtual", "Virtual clock"), TClient("cfg_rtc_mode_real", "Real clock") },
                SelectedIndex = 0,
            };
            var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,200"), ColumnSpacing = 10 };
            modeRow.Children.Add(modeCheck);
            Grid.SetColumn(modeBox, 1);
            modeRow.Children.Add(modeBox);
            panel.Children.Add(modeRow);

            var speedCheck = new CheckBox { Content = TClient("cfg_rtc_speed", "Clock speed"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            var speedInput = new NumericUpDown
            {
                Minimum = 0m,
                Maximum = 1000m,
                Value = 10m,
                Increment = 1m,
                FormatString = "0.#",
                Width = 132,
            };
            var speedUnit = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = accentBrush, Width = 58, TextAlignment = TextAlignment.Right };
            var speedRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { speedInput, speedUnit } };
            var speedRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            speedRow.Children.Add(speedCheck);
            Grid.SetColumn(speedRight, 1);
            speedRow.Children.Add(speedRight);
            panel.Children.Add(speedRow);

            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var (lbl, val) in new[] { (TClient("cfg_rtc_pause", "Pause"), 0m), ("1×", 1m), ("10×", 10m), ("100×", 100m) })
            {
                var pBtn = new Button { Content = lbl, FontSize = 12, Padding = new Thickness(10, 3) };
                pBtn.Click += (_, _) => { speedCheck.IsChecked = true; speedInput.Value = val; };
                presetRow.Children.Add(pBtn);
            }
            panel.Children.Add(presetRow);

            var skipCheck = new CheckBox { Content = TClient("cfg_rtc_skip", "Skip on boot (hours)"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            var skipInput = new NumericUpDown { Minimum = 0, Maximum = 100, Value = 2, FormatString = "0", Width = 200 };
            var skipRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            skipRow.Children.Add(skipCheck);
            Grid.SetColumn(skipInput, 1);
            skipRow.Children.Add(skipInput);
            panel.Children.Add(skipRow);

            var delayCheck = new CheckBox { Content = TClient("cfg_rtc_delay", "Save delay (ms)"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            var delayInput = new NumericUpDown { Minimum = 100, Maximum = 10000, Value = 1000, FormatString = "0", Increment = 100, Width = 200 };
            var delayRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            delayRow.Children.Add(delayCheck);
            Grid.SetColumn(delayInput, 1);
            delayRow.Children.Add(delayInput);
            panel.Children.Add(delayRow);

            var timeCheck = new CheckBox
            {
                Content = new TextBlock { Text = TClient("cfg_rtc_sync_pc", "Sync PC date/time (SET_RTC_TO)") },
                IsChecked = false,
            };
            panel.Children.Add(timeCheck);

            var previewBox = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                FontSize = 12,
                MinHeight = 76,
            };
            var byteStatus = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(previewBox);
            panel.Children.Add(byteStatus);
            panel.Children.Add(new TextBlock
            {
                Text = TClient("cfg_rtc_import_hint", "Import the exported .sav file via Save Import; your original save is restored afterwards."),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = mutedBrush,
            });

            var exportBtn = new Button { Content = TClient("cfg_rtc_export_btn", "Export config…"), Classes = { "primary" } };
            var close = new Button { Content = TClient("cfg_close", "Close"), IsCancel = true };
            close.Click += (_, _) => dialog.Close();

            string latestSavText = "";
            void RefreshPreview()
            {
                modeBox.IsEnabled = modeCheck.IsChecked == true;
                speedInput.IsEnabled = speedCheck.IsChecked == true;
                skipInput.IsEnabled = skipCheck.IsChecked == true;
                delayInput.IsEnabled = delayCheck.IsChecked == true;

                uint? speedRaw = speedCheck.IsChecked == true && speedInput.Value is { } sv
                    ? (uint)Math.Max(0, decimal.Round(sv * 10m))
                    : null;
                speedUnit.Text = speedRaw switch
                {
                    null => "—",
                    0 => TClient("cfg_rtc_paused", "Paused"),
                    _ => $"{speedRaw.Value / 10d:0.#}×",
                };

                var opts = new VirtualRtcConfigOptions(
                    BatteryMode: modeCheck.IsChecked == true ? modeBox.SelectedIndex : null,
                    SpeedRaw: speedRaw,
                    SkipHours: skipCheck.IsChecked == true && skipInput.Value is { } sk ? (int)decimal.Truncate(sk) : null,
                    SaveDelayMs: delayCheck.IsChecked == true && delayInput.Value is { } dl ? (int)decimal.Truncate(dl) : null,
                    DateTime: timeCheck.IsChecked == true ? DateTime.Now : null);

                var res = clock.BuildSavCommand(opts);
                latestSavText = res.Text;
                previewBox.Text = res.Text.TrimEnd('\n');
                exportBtn.IsEnabled = res.IsValid;
                if (res.IsValid)
                {
                    byteStatus.Text = TfClient("cfg_rtc_valid", "✓ Valid · {0} / {1} bytes", res.ByteCount, VirtualClockConfigStrategy.MaxSavBytes);
                    byteStatus.Foreground = accentBrush;
                }
                else
                {
                    byteStatus.Text = "✗ " + (res.Error ?? TClient("cfg_rtc_invalid_default", "Invalid config"));
                    byteStatus.Foreground = Brushes.IndianRed;
                }
            }

            modeCheck.IsCheckedChanged += (_, _) => RefreshPreview();
            modeBox.SelectionChanged += (_, _) => RefreshPreview();
            speedCheck.IsCheckedChanged += (_, _) => RefreshPreview();
            speedInput.ValueChanged += (_, _) => RefreshPreview();
            skipCheck.IsCheckedChanged += (_, _) => RefreshPreview();
            skipInput.ValueChanged += (_, _) => RefreshPreview();
            delayCheck.IsCheckedChanged += (_, _) => RefreshPreview();
            delayInput.ValueChanged += (_, _) => RefreshPreview();
            timeCheck.IsCheckedChanged += (_, _) => RefreshPreview();
            RefreshPreview();

            exportBtn.Click += async (_, _) =>
            {
                try
                {
                    if (string.IsNullOrEmpty(latestSavText)) return;
                    string path = await Destination(TClient("cfg_rtc_export_title", "Export 1.1V RTC config"), "1.1V_RTC_Config", "sav");
                    await File.WriteAllBytesAsync(path, System.Text.Encoding.UTF8.GetBytes(latestSavText));
                    AddLog(TfClient("cfg_rtc_exported_log", "Exported RTC config: {0}", path));
                    dialog.Close();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { ShowError(ex); }
            };

            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
                Children = { close, exportBtn },
            });
        }
        return dialog;
    }

    internal Window? BuildCurrentConfigDialog() =>
        CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()) is { Config.IsAvailable: true } bundle
            ? BuildCartridgeConfigDialog(bundle)
            : null;

    internal void SetSimulatedRtc(GbaRtcFooter? gba, Mbc3RtcFooter? mbc3)
    {
        lastGbaRtc = gba;
        lastMbc3Rtc = mbc3;
        RefreshGpioClockTextOnly();
    }

    internal Window? BuildCurrentRtcDialog() =>
        CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()) is { } bundle &&
        bundle.Gpio.Clock is GbaClockKind.RealTime or GbaClockKind.Virtual
            ? BuildGpioRtcDialog(bundle)
            : null;

    internal void SetSimulatedSensors(GyroSample? gyro, TiltSample? tilt)
    {
        lastGyroSample = gyro;
        lastTiltSample = tilt;
        Render();
    }

    internal Window? BuildCurrentGyroDialog() =>
        CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString()) is { Gpio.Gyro: CartridgeGyroKind.Present } bundle
            ? BuildGyroMonitorDialog(bundle)
            : null;

    private async Task OpenGpioCard()
    {
        if (session.IsPocketCamera)
        {
            await new PocketCameraDialog(session, this).ShowDialog(this);
            return;
        }
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (bundle is null) return;

        if (bundle.Gpio.Clock is GbaClockKind.RealTime or GbaClockKind.Virtual)
        {
            await BuildGpioRtcDialog(bundle).ShowDialog(this);
            Render();
            return;
        }
        if (bundle.Gpio.Gyro == CartridgeGyroKind.Present &&
            bundle.Entry.Id is "gba.official.gyro-rumble" or "chisflash.1.2v" or "chisflash.1.2l" or "gba.official.tilt")
        {
            await BuildGyroMonitorDialog(bundle).ShowDialog(this);
            Render();
            return;
        }
        if (bundle.Config.IsAvailable)
        {
            await BuildCartridgeConfigDialog(bundle).ShowDialog(this);
            Render();
            return;
        }
        await BuildGpioInfoDialog(bundle).ShowDialog(this);
    }

    internal Window BuildGyroMonitorDialog(CartridgeModuleBundle bundle)
    {
        if (bundle.Entry.Id == "gba.official.gyro-rumble")
            return BuildOfficialGbaGyroMonitorDialog(bundle);

        var panel = new StackPanel { Spacing = 12 };
        var dialog = Dialog(TClient("imu_title", "IMU Monitor") + " · " + bundle.Entry.Revision, panel, 520);

        IBrush? ThemeBrush(string key, IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
        var mutedBrush = ThemeBrush("Muted", Brushes.SlateGray);
        var accentBrush = ThemeBrush("AccentInk", Brushes.Teal);
        var inkBrush = ThemeBrush("Ink", Brushes.Black);
        var panelBrush = ThemeBrush("PreviewPanel", new SolidColorBrush(Avalonia.Media.Color.FromArgb(24, 128, 128, 128)));
        var ruleBrush = ThemeBrush("Rule", new SolidColorBrush(Avalonia.Media.Color.FromArgb(70, 128, 128, 128)));

        var headerLines = new StackPanel { Spacing = 3 };
        headerLines.Children.Add(new TextBlock { Text = DefaultNorStrategy.LocalizedDisplayName(bundle.Entry), FontWeight = FontWeight.SemiBold, FontSize = 14 });
        headerLines.Children.Add(new TextBlock
        {
            Text = TClient("imu_header", "LSM6DSR 6-axis · Current firmware exposes Gyro Z (0x8600..8603) & Accel X/Y (0x8000..8500)"),
            FontSize = 11,
            Foreground = accentBrush,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            Background = panelBrush,
            Child = headerLines,
        });

        // ---- 六轴直显格（加速度 X/Y/Z + 陀螺仪 X/Y/Z）----
        TextBlock MakeAxisCell(Grid grid, int row, int col, string label, string initialValue, string note, bool mapped, out TextBlock valueText)
        {
            valueText = new TextBlock
            {
                Text = initialValue,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                Foreground = mapped ? inkBrush : mutedBrush,
            };
            var noteText = new TextBlock { Text = note, FontSize = 10, Foreground = mutedBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            var cell = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7),
                Background = panelBrush,
                Opacity = mapped ? 1.0 : 0.65,
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 11, Foreground = mutedBrush },
                        valueText,
                        noteText,
                    },
                },
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            grid.Children.Add(cell);
            return noteText;
        }

        var axisGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowSpacing = 8,
            ColumnSpacing = 8,
        };
        var axNote = MakeAxisCell(axisGrid, 0, 0, "Accel X", "— g", "0x8200 / 8300", true, out var axVal);
        var ayNote = MakeAxisCell(axisGrid, 0, 1, "Accel Y", "— g", "0x8400 / 8500", true, out var ayVal);
        MakeAxisCell(axisGrid, 0, 2, "Accel Z", "—", TClient("imu_unmapped", "Not exposed"), false, out _);
        MakeAxisCell(axisGrid, 1, 0, "Gyro X", "—", TClient("imu_unmapped", "Not exposed"), false, out _);
        MakeAxisCell(axisGrid, 1, 1, "Gyro Y", "—", TClient("imu_unmapped", "Not exposed"), false, out _);
        var gzNote = MakeAxisCell(axisGrid, 1, 2, "Gyro Z", "— dps", "0x8600..8603", true, out var gzVal);
        panel.Children.Add(axisGrid);

        // ---- 直观图形区：左 2D 倾斜靶盘 + 右 Gyro Z 双向条 ----
        const double padSize = 104;
        var tiltDot = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = accentBrush,
            [Canvas.LeftProperty] = (padSize - 12) / 2,
            [Canvas.TopProperty] = (padSize - 12) / 2,
        };
        var tiltCanvas = new Canvas { Width = padSize, Height = padSize, HorizontalAlignment = HorizontalAlignment.Center };
        tiltCanvas.Children.Add(new Border
        {
            Width = padSize,
            Height = padSize,
            CornerRadius = new CornerRadius(padSize / 2),
            BorderBrush = ruleBrush,
            BorderThickness = new Thickness(1.5),
        });
        tiltCanvas.Children.Add(new Border { Width = padSize, Height = 1, Background = ruleBrush, [Canvas.LeftProperty] = 0d, [Canvas.TopProperty] = padSize / 2 });
        tiltCanvas.Children.Add(new Border { Width = 1, Height = padSize, Background = ruleBrush, [Canvas.LeftProperty] = padSize / 2, [Canvas.TopProperty] = 0d });
        tiltCanvas.Children.Add(tiltDot);

        const double barWidth = 280;
        var gyroThumb = new Border
        {
            Width = 10,
            Height = 20,
            CornerRadius = new CornerRadius(3),
            Background = accentBrush,
            [Canvas.LeftProperty] = (barWidth - 10) / 2,
            [Canvas.TopProperty] = 0d,
        };
        var gyroCanvas = new Canvas { Width = barWidth, Height = 20 };
        gyroCanvas.Children.Add(new Border
        {
            Width = barWidth,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = ruleBrush,
            [Canvas.LeftProperty] = 0d,
            [Canvas.TopProperty] = 7d,
        });
        gyroCanvas.Children.Add(new Border
        {
            Width = 2,
            Height = 20,
            Background = mutedBrush,
            [Canvas.LeftProperty] = (barWidth - 2) / 2,
            [Canvas.TopProperty] = 0d,
        });
        gyroCanvas.Children.Add(gyroThumb);
        var barScale = new Grid
        {
            Width = barWidth,
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            Children =
            {
                new TextBlock { Text = "-250 dps", FontSize = 10, Foreground = mutedBrush },
                new TextBlock { Text = "0", FontSize = 10, Foreground = mutedBrush, HorizontalAlignment = HorizontalAlignment.Center, [Grid.ColumnProperty] = 1 },
                new TextBlock { Text = "+250 dps", FontSize = 10, Foreground = mutedBrush, HorizontalAlignment = HorizontalAlignment.Right, [Grid.ColumnProperty] = 2 },
            },
        };
        var gyroBig = new TextBlock
        {
            Text = "— dps",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var visualRow = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10),
            Background = panelBrush,
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 22,
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 4,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children =
                        {
                            tiltCanvas,
                            new TextBlock { Text = "Accel X / Y", FontSize = 10, Foreground = mutedBrush, HorizontalAlignment = HorizontalAlignment.Center },
                        },
                    },
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Spacing = 8,
                        [Grid.ColumnProperty] = 1,
                        Children = { gyroBig, gyroCanvas, barScale },
                    },
                },
            },
        };
        panel.Children.Add(visualRow);

        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = mutedBrush,
            Text = TClient("imu_hint", "No automatic polling. Auto-detects active cart mode (gyro sig 0x12 / tilt ready)."),
        };
        panel.Children.Add(statusText);

        void RenderGyro(GyroSample g)
        {
            double dps = g.DegreesPerSecond;
            double ratio = Math.Clamp(dps / 250.0, -1.0, 1.0);
            Canvas.SetLeft(gyroThumb, (barWidth - 10) / 2 + ratio * ((barWidth - 10) / 2));
            if (g.IsDetected)
            {
                string s = $"{dps:+0.0;-0.0;0.0} dps";
                gzVal.Text = s;
                gyroBig.Text = s;
                gzVal.Foreground = g.Valid ? inkBrush : mutedBrush;
                gyroBig.Foreground = g.Valid ? inkBrush : mutedBrush;
                gzNote.Text = $"raw {g.RawZ} · {TClient(g.Valid ? "imu_valid" : "imu_invalid", g.Valid ? "valid" : "invalid")} · 0x{g.Signature:X2}";
            }
            else
            {
                gzVal.Text = "— dps";
                gyroBig.Text = TClient("imu_not_mode3", "Not mode 3");
                gzVal.Foreground = mutedBrush;
                gyroBig.Foreground = mutedBrush;
                gzNote.Text = $"sig 0x{g.Signature:X2}";
            }
        }

        void RenderTilt(TiltSample t)
        {
            double nx = Math.Clamp(t.Xg / 1.5, -1.0, 1.0);
            double ny = Math.Clamp(t.Yg / 1.5, -1.0, 1.0);
            double radius = (padSize - 16) / 2;
            Canvas.SetLeft(tiltDot, (padSize - 12) / 2 + nx * radius);
            Canvas.SetTop(tiltDot, (padSize - 12) / 2 + ny * radius);
            axVal.Text = $"{t.Xg:+0.00;-0.00;0.00} g";
            ayVal.Text = $"{t.Yg:+0.00;-0.00;0.00} g";
            axVal.Foreground = t.Ready ? inkBrush : mutedBrush;
            ayVal.Foreground = t.Ready ? inkBrush : mutedBrush;
            axNote.Text = t.Ready ? $"raw {t.X} · ready" : $"raw {t.X} · —";
            ayNote.Text = t.Ready ? $"raw {t.Y} · ready" : $"raw {t.Y} · —";
        }

        if (lastGyroSample is { } cachedGyro) RenderGyro(cachedGyro);
        if (lastTiltSample is { } cachedTilt) RenderTilt(cachedTilt);

        var readOnceBtn = new Button { Content = TClient("imu_btn_read", "Read once") };
        var liveBtn = new Button { Content = TClient("imu_btn_start", "Start live"), Classes = { "primary" } };
        var closeBtn = new Button { Content = TClient("cfg_close", "Close"), IsCancel = true };
        closeBtn.Click += (_, _) => dialog.Close();

        WaterDeviceProtocol? liveProtocol = null;
        bool sampling = false;
        bool stopRequested = false;
        bool dialogClosed = false;
        var pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };

        void DisposeLiveProtocol()
        {
            var toClose = liveProtocol;
            liveProtocol = null;
            toClose?.Dispose();
        }

        void StopLive()
        {
            stopRequested = true;
            pollTimer.Stop();
            if (!sampling) DisposeLiveProtocol();
            if (!dialogClosed) liveBtn.Content = TClient("imu_btn_start", "Start live");
        }

        async Task SampleOnce(bool keepSession)
        {
            if (sampling || dialogClosed) return;
            sampling = true;
            if (keepSession) stopRequested = false;
            try
            {
                WaterDeviceProtocol? tempProto = null;
                try
                {
                    var proto = keepSession ? (liveProtocol ??= await Task.Run(session.OpenSensorSession)) : (tempProto = await Task.Run(session.OpenSensorSession));
                    if (dialogClosed || (keepSession && stopRequested)) return;
                    // 先纯只读探测陀螺仪模式（0x8603 == 0x12）；若不在模式 3 再探测倾斜模式（0x8000/8100）。
                    var g = await Task.Run(() => CartridgeGyroProtocol.ReadGyro(proto));
                    if (dialogClosed) return;
                    lastGyroSample = g;
                    RenderGyro(g);
                    if (g.IsDetected)
                    {
                        previewGyroSensorLost = false;
                        statusText.Text = keepSession && !stopRequested
                            ? TClient("imu_live_gyro", "● Live (120 ms · Gyro mode 3)")
                            : TClient("imu_read_gyro_ok", "✓ Read gyro Z sample (mode 3).");
                        statusText.Foreground = accentBrush;
                    }
                    else
                    {
                        var t = await Task.Run(() => CartridgeGyroProtocol.ReadTilt(proto));
                        if (dialogClosed) return;
                        lastTiltSample = t;
                        RenderTilt(t);
                        if (t.Ready)
                        {
                            previewGyroSensorLost = false;
                            statusText.Text = keepSession && !stopRequested
                                ? TClient("imu_live_tilt", "● Live (120 ms · Tilt mode 1/2)")
                                : TClient("imu_read_tilt_ok", "✓ Read tilt X/Y sample (mode 1/2).");
                            statusText.Foreground = accentBrush;
                        }
                        else
                        {
                            previewGyroSensorLost = true;
                            lastGyroSample = null;
                            lastTiltSample = null;
                            statusText.Text = TClient("imu_cart_removed", "⚠ Cartridge removed or sensor unresponsive (will resume on reinsert).");
                            statusText.Foreground = Brushes.IndianRed;
                        }
                    }
                }
                finally { tempProto?.Dispose(); }
                if (!dialogClosed) UpdateGpioCard(bundle);
            }
            catch (Exception ex)
            {
                if (keepSession) StopLive();
                if (!dialogClosed)
                {
                    statusText.Text = "✗ " + ex.Message;
                    statusText.Foreground = Brushes.IndianRed;
                }
            }
            finally
            {
                sampling = false;
                if (dialogClosed || stopRequested) DisposeLiveProtocol();
            }
        }

        pollTimer.Tick += async (_, _) => await SampleOnce(keepSession: true);
        readOnceBtn.Click += async (_, _) => await SampleOnce(keepSession: liveProtocol is not null && !stopRequested);
        liveBtn.Click += async (_, _) =>
        {
            if (pollTimer.IsEnabled || (liveProtocol is not null && !stopRequested))
            {
                StopLive();
                statusText.Text = TClient("imu_stopped", "Live monitoring stopped.");
                statusText.Foreground = mutedBrush;
                return;
            }
            liveBtn.Content = TClient("imu_btn_stop", "Stop");
            await SampleOnce(keepSession: true);
            if (!dialogClosed && !stopRequested && liveProtocol is not null) pollTimer.Start();
            else if (!dialogClosed) liveBtn.Content = TClient("imu_btn_start", "Start live");
        };
        dialog.Closed += (_, _) => { dialogClosed = true; StopLive(); };

        var leftActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { readOnceBtn, liveBtn } };
        if (bundle.Config.IsAvailable)
        {
            var cfgBtn = new Button { Content = TClient("imu_btn_haptics", "Haptics…") };
            cfgBtn.Click += async (_, _) =>
            {
                StopLive();
                await BuildCartridgeConfigDialog(bundle).ShowDialog(dialog);
                Render();
            };
            leftActions.Children.Add(cfgBtn);
        }

        panel.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children =
            {
                leftActions,
                new StackPanel { [Grid.ColumnProperty] = 2, Children = { closeBtn } },
            },
        });

        return dialog;
    }

    private Window BuildOfficialGbaGyroMonitorDialog(CartridgeModuleBundle bundle)
    {
        var panel = new StackPanel { Spacing = 12 };
        var dialog = Dialog(TClient("imu_title", "IMU Monitor") + " · " + bundle.Entry.Revision, panel, 520);

        IBrush? ThemeBrush(string key, IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
        var mutedBrush = ThemeBrush("Muted", Brushes.SlateGray);
        var accentBrush = ThemeBrush("AccentInk", Brushes.Teal);
        var inkBrush = ThemeBrush("Ink", Brushes.Black);
        var panelBrush = ThemeBrush("PreviewPanel", new SolidColorBrush(Avalonia.Media.Color.FromArgb(24, 128, 128, 128)));
        var ruleBrush = ThemeBrush("Rule", new SolidColorBrush(Avalonia.Media.Color.FromArgb(70, 128, 128, 128)));

        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            Background = panelBrush,
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = DefaultNorStrategy.LocalizedDisplayName(bundle.Entry), FontWeight = FontWeight.SemiBold, FontSize = 14 },
                    new TextBlock
                    {
                        Text = TClient("imu_header_official_gyro", "Official GBA Piezo Gyro + Rumble · GPIO 0x080000C4 (12-bit serial ADC)"),
                        FontSize = 11,
                        Foreground = accentBrush,
                        TextWrapping = TextWrapping.Wrap,
                    },
                },
            },
        });

        TextBlock MakeCell(Grid grid, int row, int col, string label, string initialValue, string note, out TextBlock valueText)
        {
            valueText = new TextBlock
            {
                Text = initialValue,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                Foreground = inkBrush,
            };
            var noteText = new TextBlock { Text = note, FontSize = 10, Foreground = mutedBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            var cell = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7),
                Background = panelBrush,
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 11, Foreground = mutedBrush },
                        valueText,
                        noteText,
                    },
                },
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            grid.Children.Add(cell);
            return noteText;
        }

        var metricsGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowSpacing = 8,
            ColumnSpacing = 8,
        };
        MakeCell(metricsGrid, 0, 0, "Gyro Z (est.)", "— dps", "0.4 dps/LSB", out var dpsVal);
        MakeCell(metricsGrid, 0, 1, "12-bit ADC", "—", "0x001..0xFFE", out var adcVal);
        var zeroNote = MakeCell(metricsGrid, 1, 0, "Zero / Δ", $"0x{officialGyroZeroCenter:X3}", officialGyroZeroCalibrated ? "calibrated" : "default", out var deltaVal);
        MakeCell(metricsGrid, 1, 1, "GPIO Frame", "—", "bit2 DOUT · bit3 rumble=0", out var frameVal);
        panel.Children.Add(metricsGrid);

        const double barWidth = 420;
        var gyroThumb = new Border
        {
            Width = 10,
            Height = 20,
            CornerRadius = new CornerRadius(3),
            Background = accentBrush,
            [Canvas.LeftProperty] = (barWidth - 10) / 2,
            [Canvas.TopProperty] = 0d,
        };
        var gyroCanvas = new Canvas { Width = barWidth, Height = 20, HorizontalAlignment = HorizontalAlignment.Center };
        gyroCanvas.Children.Add(new Border
        {
            Width = barWidth,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = ruleBrush,
            [Canvas.LeftProperty] = 0d,
            [Canvas.TopProperty] = 7d,
        });
        gyroCanvas.Children.Add(new Border
        {
            Width = 2,
            Height = 20,
            Background = mutedBrush,
            [Canvas.LeftProperty] = (barWidth - 2) / 2,
            [Canvas.TopProperty] = 0d,
        });
        gyroCanvas.Children.Add(gyroThumb);
        var gyroBig = new TextBlock
        {
            Text = "— dps",
            FontSize = 24,
            FontWeight = FontWeight.SemiBold,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var barScale = new Grid
        {
            Width = barWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            Children =
            {
                new TextBlock { Text = "-300 dps", FontSize = 10, Foreground = mutedBrush },
                new TextBlock { Text = "0", FontSize = 10, Foreground = mutedBrush, HorizontalAlignment = HorizontalAlignment.Center, [Grid.ColumnProperty] = 1 },
                new TextBlock { Text = "+300 dps", FontSize = 10, Foreground = mutedBrush, HorizontalAlignment = HorizontalAlignment.Right, [Grid.ColumnProperty] = 2 },
            },
        };
        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12),
            Background = panelBrush,
            Child = new StackPanel { Spacing = 8, Children = { gyroBig, gyroCanvas, barScale } },
        });

        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = mutedBrush,
            Text = TClient("imu_official_hint", "Live 12-bit piezo gyro ADC (click Zero while still to calibrate; rumble stays off unless tested)."),
        };
        panel.Children.Add(statusText);

        void RenderSample(OfficialGbaGyroSample s)
        {
            double dps = s.EstimatedDegreesPerSecond;
            double ratio = Math.Clamp(dps / 300.0, -1.0, 1.0);
            Canvas.SetLeft(gyroThumb, (barWidth - 10) / 2 + ratio * ((barWidth - 10) / 2));
            string dpsText = $"{dps:+0.0;-0.0;0.0} dps";
            dpsVal.Text = s.IsDetected ? dpsText : "— dps";
            gyroBig.Text = s.IsDetected ? dpsText : TClient("imu_no_response", "⚠ No sensor response");
            dpsVal.Foreground = s.IsDetected ? inkBrush : mutedBrush;
            gyroBig.Foreground = s.IsDetected ? inkBrush : mutedBrush;
            adcVal.Text = s.IsDetected ? $"0x{s.Adc12:X3} ({s.Adc12})" : "—";
            deltaVal.Text = s.IsDetected ? $"{s.SignedDelta:+0;-0;0}" : "—";
            zeroNote.Text = $"Zero 0x{s.ZeroCenter:X3} ({s.ZeroCenter})";
            frameVal.Text = $"0x{s.Raw16:X4}";
        }

        if (lastOfficialGyroSample is { } cached) RenderSample(cached);

        var readOnceBtn = new Button { Content = TClient("imu_btn_read", "Read once") };
        var liveBtn = new Button { Content = TClient("imu_btn_start", "Start live"), Classes = { "primary" } };
        var zeroBtn = new Button { Content = TClient("imu_btn_zero", "Zero") };
        var rumbleBtn = new Button { Content = TClient("imu_btn_rumble", "Pulse Rumble (120ms)") };
        var closeBtn = new Button { Content = TClient("cfg_close", "Close"), IsCancel = true };
        closeBtn.Click += (_, _) => dialog.Close();

        WaterDeviceProtocol? liveProtocol = null;
        bool sampling = false;
        bool stopRequested = false;
        bool dialogClosed = false;
        var pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };

        void DisposeLiveProtocol()
        {
            var toClose = liveProtocol;
            liveProtocol = null;
            toClose?.Dispose();
        }

        void StopLive()
        {
            stopRequested = true;
            pollTimer.Stop();
            if (!sampling) DisposeLiveProtocol();
            if (!dialogClosed) liveBtn.Content = TClient("imu_btn_start", "Start live");
        }

        async Task SampleOnce(bool keepSession)
        {
            if (sampling || dialogClosed) return;
            sampling = true;
            if (keepSession) stopRequested = false;
            try
            {
                WaterDeviceProtocol? tempProto = null;
                try
                {
                    var proto = keepSession ? (liveProtocol ??= await Task.Run(session.OpenSensorSession)) : (tempProto = await Task.Run(session.OpenSensorSession));
                    if (dialogClosed || (keepSession && stopRequested)) return;
                    ushort? zero = officialGyroZeroCalibrated ? officialGyroZeroCenter : null;
                    var s = await Task.Run(() => CartridgeGyroProtocol.ReadOfficialGbaGyro(
                        proto,
                        zero ?? OfficialGbaGyroSample.DefaultZeroCenter));
                    if (dialogClosed) return;
                    if (s.IsDetected && !officialGyroZeroCalibrated)
                    {
                        officialGyroZeroCenter = s.Adc12;
                        officialGyroZeroCalibrated = true;
                        s = s with { ZeroCenter = s.Adc12 };
                    }
                    lastOfficialGyroSample = s;
                    RenderSample(s);
                    if (s.IsDetected)
                    {
                        previewGyroSensorLost = false;
                        statusText.Text = keepSession && !stopRequested
                            ? TClient("imu_live_official_gyro", "● Live (100 ms · GPIO 12-bit ADC)")
                            : TClient("imu_read_official_gyro_ok", "✓ Read official GPIO gyro sample.");
                        statusText.Foreground = accentBrush;
                    }
                    else
                    {
                        previewGyroSensorLost = true;
                        lastOfficialGyroSample = null;
                        officialGyroZeroCalibrated = false;
                        statusText.Text = TClient("imu_cart_removed", "⚠ Cartridge removed or sensor unresponsive (will resume on reinsert).");
                        statusText.Foreground = Brushes.IndianRed;
                    }
                }
                finally { tempProto?.Dispose(); }
                if (!dialogClosed) UpdateGpioCard(bundle);
            }
            catch (Exception ex)
            {
                if (keepSession) StopLive();
                if (!dialogClosed)
                {
                    statusText.Text = "✗ " + ex.Message;
                    statusText.Foreground = Brushes.IndianRed;
                }
            }
            finally
            {
                sampling = false;
                if (dialogClosed || stopRequested) DisposeLiveProtocol();
            }
        }

        async Task StartLiveAsync()
        {
            liveBtn.Content = TClient("imu_btn_stop", "Stop");
            await SampleOnce(keepSession: true);
            if (!dialogClosed && !stopRequested && liveProtocol is not null) pollTimer.Start();
            else if (!dialogClosed) liveBtn.Content = TClient("imu_btn_start", "Start live");
        }

        pollTimer.Tick += async (_, _) => await SampleOnce(keepSession: true);
        readOnceBtn.Click += async (_, _) => await SampleOnce(keepSession: liveProtocol is not null && !stopRequested);
        liveBtn.Click += async (_, _) =>
        {
            if (pollTimer.IsEnabled || (liveProtocol is not null && !stopRequested))
            {
                StopLive();
                statusText.Text = TClient("imu_stopped", "Live monitoring stopped.");
                statusText.Foreground = mutedBrush;
                return;
            }
            await StartLiveAsync();
        };
        zeroBtn.Click += (_, _) =>
        {
            if (lastOfficialGyroSample is not { IsDetected: true } cur) return;
            officialGyroZeroCenter = cur.Adc12;
            officialGyroZeroCalibrated = true;
            var updated = cur with { ZeroCenter = cur.Adc12 };
            lastOfficialGyroSample = updated;
            RenderSample(updated);
            UpdateGpioCard(bundle);
            statusText.Text = TfClient("imu_zero_calibrated", "✓ Calibrated zero center to 0x{0:X3} ({1}).", cur.Adc12, cur.Adc12);
            statusText.Foreground = accentBrush;
        };
        rumbleBtn.Click += async (_, _) =>
        {
            bool wasLive = pollTimer.IsEnabled || (liveProtocol is not null && !stopRequested);
            if (wasLive) StopLive();
            while (sampling) await Task.Delay(20);
            try
            {
                await Task.Run(() => session.PulseOfficialGbaRumbleOnCart(120));
                if (!dialogClosed)
                {
                    statusText.Text = TClient("imu_rumble_pulsed", "✓ Pulsed rumble motor (120 ms).");
                    statusText.Foreground = accentBrush;
                }
            }
            catch (Exception ex)
            {
                if (!dialogClosed)
                {
                    statusText.Text = "✗ " + ex.Message;
                    statusText.Foreground = Brushes.IndianRed;
                }
            }
            if (wasLive && !dialogClosed) await StartLiveAsync();
        };
        dialog.Opened += async (_, _) =>
        {
            if (session.PortName is not null && session.HasCartResponse && !SuppressSystemNotifications)
                await StartLiveAsync();
        };
        dialog.Closed += (_, _) => { dialogClosed = true; StopLive(); };

        var leftActions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { readOnceBtn, liveBtn, zeroBtn, rumbleBtn },
        };
        foreach (Control c in leftActions.Children) c.Margin = new Thickness(0, 0, 8, 4);

        panel.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                leftActions,
                new StackPanel { [Grid.ColumnProperty] = 1, VerticalAlignment = VerticalAlignment.Top, Children = { closeBtn } },
            },
        });

        return dialog;
    }

    private Window BuildGpioInfoDialog(CartridgeModuleBundle bundle)
    {
        var panel = new StackPanel { Spacing = 12 };
        var dialog = Dialog(TClient("gpio_card_title", "GPIO / Peripherals") + " · " + bundle.Entry.Revision, panel, 420);
        var items = new List<string>();
        if (bundle.Gpio.Gyro == CartridgeGyroKind.Present) items.Add(TClient("gpio_info_gyro", "Gyroscope"));
        if (bundle.Gpio.Rumble == CartridgeRumbleKind.Linear) items.Add(TClient("gpio_info_linear", "Linear rumble (LRA)"));
        else if (bundle.Gpio.Rumble == CartridgeRumbleKind.Standard) items.Add(TClient("gpio_info_standard", "Standard rumble (ERM)"));
        panel.Children.Add(Paragraph(DefaultNorStrategy.LocalizedDisplayName(bundle.Entry)));
        panel.Children.Add(Paragraph(items.Count > 0 ? string.Join(" · ", items) : TClient("gpio_info_none", "No known GPIO peripherals")));
        panel.Children.Add(Paragraph(TClient("gpio_info_empty", "No standalone host parameters for this cartridge yet.")));
        var close = new Button { Content = TClient("cfg_close", "Close"), Classes = { "primary" }, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => dialog.Close();
        panel.Children.Add(close);
        return dialog;
    }

    internal Window BuildGpioRtcDialog(CartridgeModuleBundle bundle)
    {
        bool isGb = bundle.Entry.Platform == CartridgePlatform.GB_GBC;
        var panel = new StackPanel { Spacing = 14 };
        string title = (isGb ? "MBC3 RTC " : "RTC ") + TClient("rtc_dlg_suffix", "Clock") + " · " + bundle.Entry.Revision;
        var dialog = Dialog(title, panel, 520);

        IBrush? ThemeBrush(string key, IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
        var mutedBrush = ThemeBrush("Muted", Brushes.SlateGray);
        var accentBrush = ThemeBrush("AccentInk", Brushes.Teal);
        var panelBrush = ThemeBrush("PreviewPanel", new SolidColorBrush(Avalonia.Media.Color.FromArgb(24, 128, 128, 128)));

        var statusText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = mutedBrush };
        var headerLines = new StackPanel { Spacing = 4 };
        headerLines.Children.Add(new TextBlock { Text = DefaultNorStrategy.LocalizedDisplayName(bundle.Entry), FontWeight = FontWeight.SemiBold, FontSize = 14 });
        headerLines.Children.Add(new TextBlock
        {
            Text = isGb
                ? TClient("rtc_proto_mbc3", "Protocol: MBC3 regs 0x08..0x0C (48B save footer)")
                : TClient("rtc_proto_gba", "Protocol: S3511 GPIO 0xC4/C6/C8 (16B save footer)"),
            FontSize = 12,
            Foreground = accentBrush,
        });
        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            Background = panelBrush,
            Child = headerLines,
        });

        var readBtn = new Button { Content = TClient("rtc_btn_read", "Read cart") };
        var syncBtn = new Button { Content = isGb ? TClient("rtc_btn_reset_zero", "Reset to 0") : TClient("rtc_btn_sync_pc", "Use PC time") };
        var resetBtn = new Button { Content = TClient("rtc_btn_reset", "Reset RTC") };
        var writeBtn = new Button { Content = TClient("rtc_btn_write", "Write cart"), Classes = { "primary" } };
        var closeBtn = new Button { Content = TClient("cfg_close", "Close"), IsCancel = true };
        closeBtn.Click += (_, _) => dialog.Close();

        if (isGb)
        {
            var cur = lastMbc3Rtc ?? new Mbc3RtcFooter(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var dayBox = new NumericUpDown { Minimum = 0, Maximum = 511, Value = cur.Days, FormatString = "0", Width = 140 };
            var hourBox = new NumericUpDown { Minimum = 0, Maximum = 23, Value = cur.Hours, FormatString = "00", Width = 140 };
            var minBox = new NumericUpDown { Minimum = 0, Maximum = 59, Value = cur.Minutes, FormatString = "00", Width = 140 };
            var secBox = new NumericUpDown { Minimum = 0, Maximum = 59, Value = cur.Seconds, FormatString = "00", Width = 140 };
            var haltCheck = new CheckBox
            {
                Content = new TextBlock { Text = TClient("rtc_chk_halt", "Halt clock (bit6)") },
                IsChecked = (cur.DaysHighFlags & Mbc3RtcFooter.HaltFlag) != 0,
            };

            Grid Row(string label, Control input)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
                g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(input, 1);
                g.Children.Add(input);
                return g;
            }
            panel.Children.Add(Row(TClient("rtc_lbl_days", "Days (0–511)"), dayBox));
            panel.Children.Add(Row(TClient("rtc_lbl_hours", "Hours (0–23)"), hourBox));
            panel.Children.Add(Row(TClient("rtc_lbl_minutes", "Minutes (0–59)"), minBox));
            panel.Children.Add(Row(TClient("rtc_lbl_seconds", "Seconds (0–59)"), secBox));
            panel.Children.Add(haltCheck);

            // GBC 按存档偏置调钟区（支持金/银/水晶 .sav 自动解析 + 通用快捷微调）
            Gen2RtcSaveInfo? loadedGen2 = null;
            var gbOffsetStatus = new TextBlock
            {
                Text = TClient("rtc_off_gb_hint", "Load a Gold/Silver/Crystal .sav to compute MBC3 offset, or nudge the clock directly."),
                FontSize = 11.5,
                Foreground = mutedBrush,
                TextWrapping = TextWrapping.Wrap,
            };
            var gbWeekdayBox = new ComboBox
            {
                ItemsSource = new[]
                {
                    TClient("rtc_wd_sun", "Sun"), TClient("rtc_wd_mon", "Mon"), TClient("rtc_wd_tue", "Tue"),
                    TClient("rtc_wd_wed", "Wed"), TClient("rtc_wd_thu", "Thu"), TClient("rtc_wd_fri", "Fri"), TClient("rtc_wd_sat", "Sat"),
                },
                SelectedIndex = (int)DateTime.Now.DayOfWeek,
                Width = 92,
                Height = 30,
                FontSize = 12,
            };
            var gbTargetHm = new TextBox
            {
                Text = DateTime.Now.ToString("HH:mm"),
                Width = 76,
                Height = 30,
                FontSize = 12,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                Watermark = "HH:mm",
            };
            var gbCalcBtn = new Button { Content = TClient("rtc_off_apply_sav", "Apply offset"), Height = 30, FontSize = 12, IsEnabled = false };
            var gbLoadSavBtn = new Button { Content = TClient("rtc_off_load_sav", "Load .sav…"), Height = 28, FontSize = 12 };

            gbLoadSavBtn.Click += async (_, _) =>
            {
                try
                {
                    var files = await Pick(TClient("rtc_off_pick_sav", "Select save file (.sav)"), false, "sav");
                    if (files.Length == 0) return;
                    byte[] raw = await File.ReadAllBytesAsync(files[0]);
                    if (RtcSaveOffsetCodec.TryParseGen2Save(raw, out var info) && info is not null)
                    {
                        loadedGen2 = info;
                        gbCalcBtn.IsEnabled = true;
                        gbOffsetStatus.Foreground = accentBrush;
                        gbOffsetStatus.Text = TfClient("rtc_off_gb_loaded", "✓ {0} · Start offset: Day {1} {2:00}:{3:00}:{4:00}",
                            info.EditionHint, info.StartDay, info.StartHour, info.StartMinute, info.StartSecond);
                    }
                    else
                    {
                        loadedGen2 = null;
                        gbCalcBtn.IsEnabled = false;
                        gbOffsetStatus.Foreground = mutedBrush;
                        gbOffsetStatus.Text = TClient("rtc_off_gb_unmatched", "Not a recognized intl Gold/Silver/Crystal save; use quick nudge below.");
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { gbOffsetStatus.Foreground = Brushes.IndianRed; gbOffsetStatus.Text = "✗ " + ex.Message; }
            };

            gbCalcBtn.Click += (_, _) =>
            {
                if (loadedGen2 is null) return;
                if (!TimeSpan.TryParseExact(gbTargetHm.Text?.Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var hm))
                {
                    gbOffsetStatus.Foreground = Brushes.IndianRed;
                    gbOffsetStatus.Text = TClient("rtc_off_bad_hm", "✗ Enter target time as HH:mm (e.g. 21:30).");
                    return;
                }
                var (d, h, m, s) = RtcSaveOffsetCodec.ComputeGen2Mbc3ForTarget(
                    loadedGen2, Math.Max(0, gbWeekdayBox.SelectedIndex), hm.Hours, hm.Minutes, 0, (int)(dayBox.Value ?? 0));
                dayBox.Value = d; hourBox.Value = h; minBox.Value = m; secBox.Value = s;
                statusText.Foreground = accentBrush;
                statusText.Text = TfClient("rtc_off_filled_mbc3", "✓ Filled MBC3 target: Day {0} {1:00}:{2:00}:{3:00}. Click Write to apply.", d, h, m, s);
            };

            void NudgeMbc3(TimeSpan delta)
            {
                long totalSec = (long)(dayBox.Value ?? 0) * 86400 + (long)(hourBox.Value ?? 0) * 3600 + (long)(minBox.Value ?? 0) * 60 + (long)(secBox.Value ?? 0);
                totalSec = Math.Clamp(totalSec + (long)delta.TotalSeconds, 0, 511L * 86400 + 86399);
                dayBox.Value = totalSec / 86400;
                long rem = totalSec % 86400;
                hourBox.Value = rem / 3600;
                minBox.Value = (rem % 3600) / 60;
                secBox.Value = rem % 60;
            }
            Button GbNudge(string label, TimeSpan delta)
            {
                var b = new Button { Content = label, Height = 26, MinWidth = 44, Padding = new Thickness(8, 0), FontSize = 11.5 };
                b.Click += (_, _) => NudgeMbc3(delta);
                return b;
            }

            var gbOffBody = new StackPanel { Spacing = 8 };
            gbOffBody.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    new TextBlock { Text = TClient("rtc_off_title", "Adjust by Save Offset"), FontWeight = FontWeight.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                    new StackPanel { [Grid.ColumnProperty] = 1, Children = { gbLoadSavBtn } },
                },
            });
            gbOffBody.Children.Add(gbOffsetStatus);
            gbOffBody.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = TClient("rtc_off_target_game", "Target in-game:"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                    gbWeekdayBox,
                    gbTargetHm,
                    gbCalcBtn,
                },
            });
            gbOffBody.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = TClient("rtc_off_nudge", "Quick nudge:"), FontSize = 11.5, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center },
                    GbNudge("-1d", TimeSpan.FromDays(-1)),
                    GbNudge("+1d", TimeSpan.FromDays(1)),
                    GbNudge("-1h", TimeSpan.FromHours(-1)),
                    GbNudge("+1h", TimeSpan.FromHours(1)),
                    GbNudge("+12h", TimeSpan.FromHours(12)),
                },
            });
            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
                Background = panelBrush,
                Child = gbOffBody,
            });

            void ApplyMbc(Mbc3RtcFooter m)
            {
                dayBox.Value = m.Days;
                hourBox.Value = m.Hours;
                minBox.Value = m.Minutes;
                secBox.Value = m.Seconds;
                haltCheck.IsChecked = (m.DaysHighFlags & Mbc3RtcFooter.HaltFlag) != 0;
            }

            statusText.Text = lastMbc3Rtc is { } r
                ? TfClient("rtc_cached_mbc3", "Cached: Day {0} {1:00}:{2:00}:{3:00}", r.Days, r.Hours, r.Minutes, r.Seconds)
                : TClient("rtc_hint_mbc3", "Not read yet. Read from cart or enter a value to write.");

            readBtn.Click += async (_, _) =>
            {
                try
                {
                    var fetched = await Task.Run(session.ReadMbc3RtcFromCart);
                    lastMbc3Rtc = fetched;
                    ApplyMbc(fetched);
                    UpdateGpioCard(bundle);
                    statusText.Text = TfClient("rtc_read_mbc3_ok", "✓ Read: Day {0} {1:00}:{2:00}:{3:00}", fetched.Days, fetched.Hours, fetched.Minutes, fetched.Seconds);
                    statusText.Foreground = accentBrush;
                }
                catch (Exception ex) { statusText.Text = "✗ " + ex.Message; statusText.Foreground = Brushes.IndianRed; }
            };
            syncBtn.Click += (_, _) => { dayBox.Value = 0; hourBox.Value = 0; minBox.Value = 0; secBox.Value = 0; haltCheck.IsChecked = false; };
            writeBtn.Click += async (_, _) =>
            {
                try
                {
                    byte flags = haltCheck.IsChecked == true ? Mbc3RtcFooter.HaltFlag : (byte)0;
                    var target = new Mbc3RtcFooter(
                        (byte)(secBox.Value ?? 0), (byte)(minBox.Value ?? 0), (byte)(hourBox.Value ?? 0),
                        (ushort)(dayBox.Value ?? 0), flags,
                        (byte)(secBox.Value ?? 0), (byte)(minBox.Value ?? 0), (byte)(hourBox.Value ?? 0),
                        (ushort)(dayBox.Value ?? 0), flags,
                        (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    await Task.Run(() => session.WriteMbc3RtcToCart(target));
                    lastMbc3Rtc = target;
                    UpdateGpioCard(bundle);
                    statusText.Text = TClient("rtc_wrote_mbc3_ok", "✓ Wrote MBC3 RTC.");
                    statusText.Foreground = accentBrush;
                }
                catch (Exception ex) { statusText.Text = "✗ " + ex.Message; statusText.Foreground = Brushes.IndianRed; }
            };
            panel.Children.Add(statusText);
            panel.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { readBtn, syncBtn } },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, [Grid.ColumnProperty] = 2, Children = { closeBtn, writeBtn } },
                },
            });
        }
        else
        {
            DateTime initial = lastGbaRtc is { } r && r.TryGetDateTime(out var dt) ? dt : DateTime.Now;
            var timeInput = new TextBox
            {
                Text = initial.ToString("yyyy-MM-dd HH:mm:ss"),
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                Watermark = "yyyy-MM-dd HH:mm:ss",
            };
            panel.Children.Add(new TextBlock { Text = TClient("rtc_lbl_gba_input", "Date & time (2000–2099, yyyy-MM-dd HH:mm:ss)"), FontSize = 12, Foreground = mutedBrush });
            panel.Children.Add(timeInput);

            // GBA 按存档偏置调钟区（自动支持宝可梦红/蓝/绿宝石 .sav，并支持通用“游戏当前→目标”差值平移，适用千年家族等任意游戏）
            Gen3RtcSaveInfo? loadedGen3 = null;
            var gbaOffsetStatus = new TextBlock
            {
                Text = TClient("rtc_off_gba_hint", "Load a Pokémon R/S/E .sav to read its offset, or shift by (target − current in-game) for any RTC game (e.g. Sennen Kazoku)."),
                FontSize = 11.5,
                Foreground = mutedBrush,
                TextWrapping = TextWrapping.Wrap,
            };
            var gbaInGameNow = new TextBox
            {
                Text = "12:00",
                Width = 68,
                Height = 30,
                FontSize = 12,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                Watermark = "HH:mm",
            };
            var gbaInGameTarget = new TextBox
            {
                Text = DateTime.Now.ToString("HH:mm"),
                Width = 68,
                Height = 30,
                FontSize = 12,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                Watermark = "HH:mm",
            };
            var gbaShiftBtn = new Button { Content = TClient("rtc_off_shift_btn", "Shift by delta"), Height = 30, FontSize = 12 };
            var gbaSavCalcBtn = new Button { Content = TClient("rtc_off_apply_sav", "Apply offset"), Height = 30, FontSize = 12, IsVisible = false };
            var gbaLoadSavBtn = new Button { Content = TClient("rtc_off_load_sav", "Load .sav…"), Height = 28, FontSize = 12 };

            bool TryReadGbaInput(out DateTime current) =>
                DateTime.TryParseExact(timeInput.Text?.Trim(), "yyyy-MM-dd HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out current);

            void RefreshGen3OffsetPreview()
            {
                if (loadedGen3 is null) return;
                if (!TryReadGbaInput(out var hw)) hw = DateTime.Now;
                var (local, behind) = RtcSaveOffsetCodec.ComputeGen3LocalTime(hw, loadedGen3);
                string sign = local < TimeSpan.Zero ? "-" : "";
                var abs = local.Duration();
                gbaInGameNow.Text = $"{abs.Hours:00}:{abs.Minutes:00}";
                string baseInfo = TfClient("rtc_off_gen3_loaded",
                    "✓ {0} ({1} #{2}) · Offset {3} · Berry {4} · In-game: {5}{6}d {7:00}:{8:00}",
                    loadedGen3.GameHint, loadedGen3.SlotName, loadedGen3.SaveIndex,
                    loadedGen3.LocalTimeOffset.FormatSigned(), loadedGen3.LastBerryTreeUpdate.FormatSigned(),
                    sign, abs.Days, abs.Hours, abs.Minutes);
                if (behind)
                {
                    gbaOffsetStatus.Text = baseInfo + "\n" + TClient("rtc_off_gen3_behind", "⚠ Hardware RTC is behind last berry update (clock events may be stalled).");
                    gbaOffsetStatus.Foreground = Brushes.IndianRed;
                }
                else
                {
                    gbaOffsetStatus.Text = baseInfo;
                    gbaOffsetStatus.Foreground = accentBrush;
                }
            }

            timeInput.TextChanged += (_, _) => RefreshGen3OffsetPreview();

            gbaLoadSavBtn.Click += async (_, _) =>
            {
                try
                {
                    var files = await Pick(TClient("rtc_off_pick_sav", "Select save file (.sav)"), false, "sav");
                    if (files.Length == 0) return;
                    byte[] raw = await File.ReadAllBytesAsync(files[0]);
                    if (RtcSaveOffsetCodec.TryParseGen3Save(raw, out var info) && info is not null)
                    {
                        loadedGen3 = info;
                        gbaSavCalcBtn.IsVisible = true;
                        RefreshGen3OffsetPreview();
                    }
                    else
                    {
                        loadedGen3 = null;
                        gbaSavCalcBtn.IsVisible = false;
                        gbaOffsetStatus.Foreground = mutedBrush;
                        gbaOffsetStatus.Text = TClient("rtc_off_gba_unmatched", "Not a Pokémon R/S/E save; use the generic delta shift below for Sennen Kazoku or other RTC games.");
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { gbaOffsetStatus.Foreground = Brushes.IndianRed; gbaOffsetStatus.Text = "✗ " + ex.Message; }
            };

            gbaSavCalcBtn.Click += (_, _) =>
            {
                if (loadedGen3 is null) return;
                if (!TimeSpan.TryParseExact(gbaInGameTarget.Text?.Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var hm))
                {
                    gbaOffsetStatus.Foreground = Brushes.IndianRed;
                    gbaOffsetStatus.Text = TClient("rtc_off_bad_hm", "✗ Enter target time as HH:mm (e.g. 21:30).");
                    return;
                }
                if (!TryReadGbaInput(out var hw)) hw = DateTime.Now;
                var computed = RtcSaveOffsetCodec.ComputeGen3SafeHardwareRtc(loadedGen3, hw, hm.Hours, hm.Minutes, 0, extraDaysAfterBerry: 1);
                timeInput.Text = computed.ToString("yyyy-MM-dd HH:mm:ss");
                statusText.Foreground = accentBrush;
                statusText.Text = TfClient("rtc_off_filled_gba", "✓ Computed hardware RTC: {0}. Click Write to apply.", computed.ToString("yyyy-MM-dd HH:mm:ss"));
            };

            gbaShiftBtn.Click += (_, _) =>
            {
                if (!TryReadGbaInput(out var hw))
                {
                    statusText.Foreground = Brushes.IndianRed;
                    statusText.Text = TClient("rtc_bad_format", "✗ Invalid format. Use yyyy-MM-dd HH:mm:ss.");
                    return;
                }
                if (!TimeSpan.TryParseExact(gbaInGameNow.Text?.Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var nowHm) ||
                    !TimeSpan.TryParseExact(gbaInGameTarget.Text?.Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var tgtHm))
                {
                    gbaOffsetStatus.Foreground = Brushes.IndianRed;
                    gbaOffsetStatus.Text = TClient("rtc_off_bad_hm", "✗ Enter target time as HH:mm (e.g. 21:30).");
                    return;
                }
                // 通用差值平移：永远向前平移（若目标时分小于当前时分则 +24h，避免把任何游戏时钟拨倒流）
                TimeSpan delta = tgtHm - nowHm;
                if (delta < TimeSpan.Zero) delta += TimeSpan.FromHours(24);
                var shifted = hw + delta;
                if (shifted.Year > 2099) shifted = new DateTime(2099, 12, 31, shifted.Hour, shifted.Minute, shifted.Second);
                timeInput.Text = shifted.ToString("yyyy-MM-dd HH:mm:ss");
                statusText.Foreground = accentBrush;
                statusText.Text = TfClient("rtc_off_shifted_gba", "✓ Shifted hardware RTC by +{0:00}:{1:00} -> {2}. Click Write to apply.",
                    (int)delta.TotalHours, delta.Minutes, shifted.ToString("yyyy-MM-dd HH:mm:ss"));
            };

            void NudgeGba(TimeSpan delta)
            {
                if (!TryReadGbaInput(out var hw)) hw = DateTime.Now;
                var next = hw + delta;
                if (next.Year < 2000) next = new DateTime(2000, 1, 1, next.Hour, next.Minute, next.Second);
                if (next.Year > 2099) next = new DateTime(2099, 12, 31, next.Hour, next.Minute, next.Second);
                timeInput.Text = next.ToString("yyyy-MM-dd HH:mm:ss");
            }
            Button GbaNudge(string label, TimeSpan delta)
            {
                var b = new Button { Content = label, Height = 26, MinWidth = 44, Padding = new Thickness(8, 0), FontSize = 11.5 };
                b.Click += (_, _) => NudgeGba(delta);
                return b;
            }

            var gbaOffBody = new StackPanel { Spacing = 8 };
            gbaOffBody.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    new TextBlock { Text = TClient("rtc_off_title", "Adjust by Save Offset"), FontWeight = FontWeight.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                    new StackPanel { [Grid.ColumnProperty] = 1, Children = { gbaLoadSavBtn } },
                },
            });
            gbaOffBody.Children.Add(gbaOffsetStatus);
            gbaOffBody.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = TClient("rtc_off_game_now", "In-game now:"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                    gbaInGameNow,
                    new TextBlock { Text = "→", FontSize = 12, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center },
                    gbaInGameTarget,
                    gbaShiftBtn,
                    gbaSavCalcBtn,
                },
            });
            gbaOffBody.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = TClient("rtc_off_nudge", "Quick nudge:"), FontSize = 11.5, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center },
                    GbaNudge("-1d", TimeSpan.FromDays(-1)),
                    GbaNudge("+1d", TimeSpan.FromDays(1)),
                    GbaNudge("-1h", TimeSpan.FromHours(-1)),
                    GbaNudge("+1h", TimeSpan.FromHours(1)),
                    GbaNudge("+12h", TimeSpan.FromHours(12)),
                },
            });
            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
                Background = panelBrush,
                Child = gbaOffBody,
            });

            bool isVirtualClock = bundle.Gpio.Clock == GbaClockKind.Virtual;
            CancellationTokenSource? speedCts = null;
            dialog.Closed += (_, _) => speedCts?.Cancel();

            string FormatCachedGbaStatus(GbaRtcFooter g)
            {
                string baseStr = TfClient("rtc_cached_gba", "Cached: {0} · status 0x{1:X2}{2}",
                    g.TryGetDateTime(out var gdt) ? gdt.ToString("yyyy-MM-dd HH:mm:ss") : "BCD",
                    g.Control,
                    (g.Control & GbaRtcFooter.PowerLossResetFlag) != 0 ? TClient("rtc_power_lost_tag", " (⚠ power lost)") : "");
                if (isVirtualClock && lastMeasuredVirtualRtcSpeed is { } sp)
                    baseStr += " · " + TfClient("rtc_speed_measured_tag", "Speed {0:0.0}x", sp);
                return baseStr;
            }

            statusText.Text = lastGbaRtc is { } g
                ? FormatCachedGbaStatus(g)
                : TClient("rtc_hint_gba", "Not read yet. Read from cart or enter a date/time to write.");

            readBtn.Click += async (_, _) =>
            {
                speedCts?.Cancel();
                speedCts = new CancellationTokenSource();
                var ct = speedCts.Token;
                readBtn.IsEnabled = false;
                try
                {
                    if (isVirtualClock)
                    {
                        var (latest, measuredSpeed, _) = await Task.Run(() => session.ReadAndMeasureGbaRtcFromCart(first =>
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                lastGbaRtc = first;
                                if (first.TryGetDateTime(out var fdt))
                                    timeInput.Text = fdt.ToString("yyyy-MM-dd HH:mm:ss");
                                UpdateGpioCard(bundle);
                                statusText.Text = TClient("rtc_speed_measuring", "✓ Read initial time, auto-measuring speed (2s)…");
                                statusText.Foreground = mutedBrush;
                            });
                        }, 2000, ct), ct);
                        if (latest is null)
                        {
                            statusText.Text = TClient("rtc_no_hw", "✗ No GBA GPIO/RTC detected.");
                            statusText.Foreground = Brushes.IndianRed;
                            return;
                        }
                        lastGbaRtc = latest;
                        lastMeasuredVirtualRtcSpeed = measuredSpeed;
                        if (latest.Value.TryGetDateTime(out var ldt))
                            timeInput.Text = ldt.ToString("yyyy-MM-dd HH:mm:ss");
                        UpdateGpioCard(bundle);
                        string tag = (latest.Value.Control & GbaRtcFooter.PowerLossResetFlag) != 0
                            ? TClient("rtc_power_lost_tag", " (⚠ power lost)")
                            : TClient("rtc_24h_ok_tag", " (24h OK)");
                        string speedText = measuredSpeed is { } sp
                            ? " · " + (sp <= 0.05
                                ? TClient("rtc_speed_paused_tag", "Measured 0.0x (paused)")
                                : TfClient("rtc_speed_measured_tag", "Measured {0:0.0}x", sp))
                            : "";
                        statusText.Text = TfClient("rtc_read_gba_ok", "✓ Read: status 0x{0:X2}{1}", latest.Value.Control, tag) + speedText;
                        statusText.Foreground = accentBrush;
                    }
                    else
                    {
                        var fetched = await Task.Run(session.ReadGbaRtcFromCart);
                        if (fetched is null)
                        {
                            statusText.Text = TClient("rtc_no_hw", "✗ No GBA GPIO/RTC detected.");
                            statusText.Foreground = Brushes.IndianRed;
                            return;
                        }
                        lastGbaRtc = fetched;
                        if (fetched.Value.TryGetDateTime(out var fdt))
                            timeInput.Text = fdt.ToString("yyyy-MM-dd HH:mm:ss");
                        UpdateGpioCard(bundle);
                        string tag = (fetched.Value.Control & GbaRtcFooter.PowerLossResetFlag) != 0
                            ? TClient("rtc_power_lost_tag", " (⚠ power lost)")
                            : TClient("rtc_24h_ok_tag", " (24h OK)");
                        statusText.Text = TfClient("rtc_read_gba_ok", "✓ Read: status 0x{0:X2}{1}", fetched.Value.Control, tag);
                        statusText.Foreground = accentBrush;
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { statusText.Text = "✗ " + ex.Message; statusText.Foreground = Brushes.IndianRed; }
                finally { readBtn.IsEnabled = true; }
            };
            syncBtn.Click += (_, _) => timeInput.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            resetBtn.Click += async (_, _) =>
            {
                try
                {
                    var resetFooter = new GbaRtcFooter(0, 1, 1, 0, 0, 0, 0, GbaRtcFooter.DefaultControl24Hour,
                        (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), IsReset: true);
                    await Task.Run(() => session.WriteGbaRtcToCart(resetFooter));
                    var after = resetFooter.Advance(DateTimeOffset.UtcNow) with { Control = GbaRtcFooter.DefaultControl24Hour };
                    lastGbaRtc = after;
                    timeInput.Text = "2000-01-01 00:00:00";
                    UpdateGpioCard(bundle);
                    statusText.Text = TClient("rtc_reset_gba_ok", "✓ RTC reset to 24h mode.");
                    statusText.Foreground = accentBrush;
                }
                catch (Exception ex) { statusText.Text = "✗ " + ex.Message; statusText.Foreground = Brushes.IndianRed; }
            };
            writeBtn.Click += async (_, _) =>
            {
                try
                {
                    if (!DateTime.TryParseExact(timeInput.Text?.Trim(), "yyyy-MM-dd HH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var parsed))
                    {
                        statusText.Text = TClient("rtc_bad_format", "✗ Invalid format. Use yyyy-MM-dd HH:mm:ss.");
                        statusText.Foreground = Brushes.IndianRed;
                        return;
                    }
                    var target = GbaRtcFooter.FromDateTime(parsed, GbaRtcFooter.DefaultControl24Hour, setPmBit: true);
                    await Task.Run(() => session.WriteGbaRtcToCart(target));
                    lastGbaRtc = target;
                    UpdateGpioCard(bundle);
                    statusText.Text = TfClient("rtc_wrote_gba_ok", "✓ Wrote: {0}", parsed.ToString("yyyy-MM-dd HH:mm:ss"));
                    statusText.Foreground = accentBrush;
                }
                catch (Exception ex) { statusText.Text = "✗ " + ex.Message; statusText.Foreground = Brushes.IndianRed; }
            };
            panel.Children.Add(statusText);
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Left,
                Children = { readBtn, syncBtn, resetBtn },
            });
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
                Children = { closeBtn, writeBtn },
            });
        }

        return dialog;
    }

    private async Task OpenCartridgeConfig()
    {
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (bundle is null || !bundle.Config.IsAvailable)
            throw new InvalidOperationException(TClient("cfg_none_available", "This cartridge has no standalone configuration."));
        var dialog = BuildCartridgeConfigDialog(bundle);
        await dialog.ShowDialog(this);
        Render();
    }

    private async Task<string[]> Pick(string title, bool multiple, params string[] extensions)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = multiple,
            FileTypeFilter = [new FilePickerFileType(title) { Patterns = extensions.Select(e => "*." + e).ToArray() }, FilePickerFileTypes.All],
        });
        if (files.Count == 0) throw new OperationCanceledException();
        return files.Select(f => f.TryGetLocalPath() ?? throw new IOException(TClient("desk_choose_local_file", "Choose a local file."))).ToArray();
    }

    private async Task<string> Destination(string title, string name, string extension)
    {
        string clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c)).Trim();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, DefaultExtension = extension, SuggestedFileName = $"{clean}.{extension}",
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath() ?? throw new OperationCanceledException();
    }

    private void OpenAboutDialog()
    {
        var data = Form1.BuildAboutDialogData(DesktopApp.DisplayVersion);
        IBrush ThemeBrush(string key, IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
        var accentBrush = ThemeBrush("AccentInk", Brushes.Teal);
        var mutedBrush = ThemeBrush("Muted", Brushes.SlateGray);

        Control MakeLinkOrText(AboutLinkEntry entry, double fontSize = 12.5)
        {
            if (Form1.IsSafeExternalUrl(entry.Url))
            {
                var url = entry.Url!;
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = entry.Label,
                        FontSize = fontSize,
                        Foreground = accentBrush,
                        TextDecorations = TextDecorations.Underline,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0, 1),
                    MinHeight = 0,
                    Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                };
                ToolTip.SetTip(btn, url);
                btn.Click += (_, _) =>
                {
                    if (!Form1.IsSafeExternalUrl(url)) return;
                    try { DesktopUpdateInstaller.OpenUrl(url); }
                    catch (Exception ex) { ShowError(ex); }
                };
                return btn;
            }
            return new TextBlock
            {
                Text = entry.Label,
                FontSize = fontSize,
                Opacity = 0.88,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var root = new StackPanel { Spacing = 12 };
        var dialog = Dialog(TClient("desk_about_title", "About & Acknowledgements"), root, 620);

        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock { Text = data.AppTitle, FontSize = 16, FontWeight = FontWeight.SemiBold });
        header.Children.Add(MakeLinkOrText(new AboutLinkEntry(data.ProjectLabel, data.ProjectUrl), 12.5));
        root.Children.Add(header);
        root.Children.Add(new Border { Height = 1, Background = ThemeBrush("Rule", Brushes.LightGray), Opacity = 0.6 });

        var sectionsPanel = new StackPanel { Spacing = 10 };
        foreach (var section in data.Sections)
        {
            var group = new StackPanel { Spacing = 4 };
            group.Children.Add(new TextBlock { Text = section.Title, FontSize = 12.5, FontWeight = FontWeight.SemiBold });
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < section.Items.Count; i++)
            {
                if (i > 0)
                {
                    wrap.Children.Add(new TextBlock
                    {
                        Text = "  ·  ",
                        FontSize = 12,
                        Foreground = mutedBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                wrap.Children.Add(MakeLinkOrText(section.Items[i], 12));
            }
            group.Children.Add(wrap);
            sectionsPanel.Children.Add(group);
        }

        root.Children.Add(new ScrollViewer { MaxHeight = 440, Content = sectionsPanel });
        root.Children.Add(new TextBlock { Text = data.FooterNote, FontSize = 11.5, Foreground = mutedBrush, TextWrapping = TextWrapping.Wrap });

        var openLicensesBtn = new Button { Content = TClient("desk_about_open_licenses", "Open Licenses Folder") };
        openLicensesBtn.Click += (_, _) => OpenLicensesDirectory();
        var closeBtn = new Button { Content = TClient("cfg_close", "Close"), Classes = { "primary" }, IsCancel = true, IsDefault = true };
        closeBtn.Click += (_, _) => dialog.Close();

        var footerBar = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto") };
        Grid.SetColumn(openLicensesBtn, 0);
        Grid.SetColumn(closeBtn, 2);
        footerBar.Children.Add(openLicensesBtn);
        footerBar.Children.Add(closeBtn);
        root.Children.Add(footerBar);

        _ = dialog.ShowDialog(this);
    }

    private void OpenLicensesDirectory()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "LICENSES");
        if (!Directory.Exists(dir))
        {
            ShowError(new DirectoryNotFoundException(
                TClient("desk_about_licenses_missing", "The LICENSES/ folder was not found.")));
            return;
        }
        try
        {
            DesktopUpdateInstaller.OpenUrl(dir);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void OpenDirectoryEnsured(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            DesktopUpdateInstaller.OpenUrl(dir);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }
}
