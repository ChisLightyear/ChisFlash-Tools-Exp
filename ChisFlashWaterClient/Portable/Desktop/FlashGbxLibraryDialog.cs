using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.Desktop;

internal sealed class FlashGbxLibraryDialog : Window
{
    private enum FilterKind { All, Matched, Agb, Dmg, Favorites }

    private readonly Form1 session;
    private readonly Window owner;
    private readonly bool startWithMatchedFilter;

    private FlashGbxCatalogSnapshot snapshot;
    private HashSet<string> favorites;
    private FilterKind activeFilter = FilterKind.All;
    private FlashGbxConfig? selectedConfig;
    private CancellationTokenSource? syncCts;

    private readonly TextBlock countBadge = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock hintText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock syncStatusText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar syncProgress = new() { Height = 5, Minimum = 0, Maximum = 100, IsVisible = false };
    private readonly Button btnSync = new();
    private readonly Button btnImport = new();
    private readonly Button btnOpenDir = new();
    private readonly TextBox searchBox = new();
    private readonly Dictionary<FilterKind, Button> filterButtons = [];
    private readonly StackPanel listHost = new() { Spacing = 0 };
    private readonly StackPanel detailHost = new() { Spacing = 10 };
    private readonly Button btnExitMode = new();
    private readonly Button btnApply = new();
    private readonly Button btnCancel = new();

    internal FlashGbxConfig? AppliedConfig { get; private set; }
    internal bool ExitedMode { get; private set; }

    private static string TClient(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string TfClient(string key, string fallback, params object[] args) => LocalizedText.Tf("client", key, fallback, args);

    internal FlashGbxLibraryDialog(Form1 session, Window owner, bool startWithMatchedFilter = false)
    {
        this.session = session;
        this.owner = owner;
        this.startWithMatchedFilter = startWithMatchedFilter;
        Title = TClient("fgbx_lib_title", "FlashGBX Config Library");
        Icon = owner.Icon;
        Width = 960;
        Height = 680;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        snapshot = FlashGbxConfigCatalog.LoadCatalog();
        favorites = FlashGbxConfigCatalog.GetFavorites();
        if (this.startWithMatchedFilter && session.LastFlashGbxMatches.Count > 0)
            activeFilter = FilterKind.Matched;

        selectedConfig = session.ActiveFlashGbxConfig
                         ?? session.LastFlashGbxMatches.FirstOrDefault()
                         ?? snapshot.Configs.FirstOrDefault();

        Content = BuildLayout();
        Closing += (_, _) => syncCts?.Cancel();
        RefreshHeaderAndFilters();
        RenderList();
        RenderDetail();
    }

    private IBrush BrushRes(string key, IBrush fallback) =>
        Application.Current?.TryFindResource(key, ActualThemeVariant, out var v) == true && v is IBrush b
            ? b
            : fallback;

    private Control BuildLayout()
    {
        var root = new Grid { RowDefinitions = RowDefinitions.Parse("Auto,*,Auto") };

        // Header
        var headerBorder = new Border
        {
            Padding = new Thickness(18, 14),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = BrushRes("Rule", Brushes.Gray),
            Background = BrushRes("Masthead", Brushes.Transparent),
        };
        var headerGrid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 12 };
        var titleStack = new StackPanel { Spacing = 4 };
        var titleRow = new WrapPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = TClient("fgbx_lib_title", "FlashGBX Config Library"),
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2),
            Background = BrushRes("Selection", Brushes.LightGray),
            Child = countBadge,
        });
        titleStack.Children.Add(titleRow);
        hintText.Foreground = BrushRes("Muted", Brushes.Gray);
        titleStack.Children.Add(hintText);
        titleStack.Children.Add(syncStatusText);
        titleStack.Children.Add(syncProgress);
        headerGrid.Children.Add(titleStack);

        btnImport.Content = TClient("fgbx_btn_import", "+ Import .txt…");
        btnImport.Click += async (_, _) => await ImportCustomFilesAsync();
        btnSync.Content = TClient("fgbx_btn_sync", "↻ Sync Official Library");
        btnSync.Click += async (_, _) => await ToggleSyncAsync();
        btnOpenDir.Content = TClient("fgbx_btn_open_folder", "Open Folder");
        btnOpenDir.Click += (_, _) => OpenCustomFolder();

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Top,
        };
        actionRow.Children.Add(btnImport);
        actionRow.Children.Add(btnSync);
        actionRow.Children.Add(btnOpenDir);
        Grid.SetColumn(actionRow, 1);
        headerGrid.Children.Add(actionRow);
        headerBorder.Child = headerGrid;
        root.Children.Add(headerBorder);

        // Body: Master-Detail
        var body = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("370,*") };
        Grid.SetRow(body, 1);

        var leftPane = new Grid { RowDefinitions = RowDefinitions.Parse("Auto,*") };
        var filterArea = new Border
        {
            Padding = new Thickness(12, 10),
            BorderThickness = new Thickness(0, 0, 1, 1),
            BorderBrush = BrushRes("Rule", Brushes.Gray),
        };
        var filterStack = new StackPanel { Spacing = 8 };
        searchBox.Watermark = TClient("fgbx_search_hint", "Search name / chip / Flash ID / file…");
        searchBox.TextChanged += (_, _) => RenderList();
        filterStack.Children.Add(searchBox);

        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        void AddFilter(FilterKind kind, string label)
        {
            var btn = new Button
            {
                Content = label,
                FontSize = 12,
                Padding = new Thickness(9, 4),
                Margin = new Thickness(0, 0, 6, 4),
            };
            btn.Click += (_, _) =>
            {
                activeFilter = kind;
                RefreshHeaderAndFilters();
                RenderList();
            };
            filterButtons[kind] = btn;
            chips.Children.Add(btn);
        }
        AddFilter(FilterKind.All, TClient("fgbx_filter_all", "All"));
        AddFilter(FilterKind.Matched, TClient("fgbx_filter_match", "⚡ Matched ID"));
        AddFilter(FilterKind.Agb, "GBA (AGB)");
        AddFilter(FilterKind.Dmg, "GB/GBC (DMG)");
        AddFilter(FilterKind.Favorites, TClient("fgbx_filter_fav", "★ Favorites"));
        filterStack.Children.Add(chips);
        filterArea.Child = filterStack;
        leftPane.Children.Add(filterArea);

        var listBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
            BorderBrush = BrushRes("Rule", Brushes.Gray),
            Child = new ScrollViewer { Content = listHost },
        };
        Grid.SetRow(listBorder, 1);
        leftPane.Children.Add(listBorder);
        body.Children.Add(leftPane);

        var rightScroll = new ScrollViewer
        {
            Padding = new Thickness(18, 14),
            Content = detailHost,
        };
        Grid.SetColumn(rightScroll, 1);
        body.Children.Add(rightScroll);
        root.Children.Add(body);

        // Footer
        var footerBorder = new Border
        {
            Padding = new Thickness(18, 12),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = BrushRes("Rule", Brushes.Gray),
            Background = BrushRes("Masthead", Brushes.Transparent),
        };
        var footerGrid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 12 };
        var leftFoot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        btnExitMode.Content = TClient("fgbx_btn_exit_mode", "Exit FlashGBX Mode");
        btnExitMode.IsVisible = session.IsFlashGbxSession;
        btnExitMode.Click += (_, _) =>
        {
            ExitedMode = true;
            Close(true);
        };
        leftFoot.Children.Add(btnExitMode);
        leftFoot.Children.Add(new TextBlock
        {
            Text = TClient("fgbx_footer_note", "Custom configs in flashgbx-configs/ override cached official entries."),
            FontSize = 12,
            Foreground = BrushRes("Muted", Brushes.Gray),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        footerGrid.Children.Add(leftFoot);

        var rightFoot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        btnCancel.Content = TClient("desk_cancel", "Cancel");
        btnCancel.IsCancel = true;
        btnCancel.Click += (_, _) => Close(false);
        btnApply.Content = TClient("fgbx_btn_apply", "Apply Profile to Cartridge");
        btnApply.Classes.Add("guide");
        btnApply.Classes.Add("primary");
        btnApply.IsEnabled = session.CanApplyFlashGbxConfig && selectedConfig is not null;
        btnApply.Click += (_, _) =>
        {
            if (selectedConfig is null) return;
            AppliedConfig = selectedConfig;
            Close(true);
        };
        rightFoot.Children.Add(btnCancel);
        rightFoot.Children.Add(btnApply);
        Grid.SetColumn(rightFoot, 1);
        footerGrid.Children.Add(rightFoot);
        footerBorder.Child = footerGrid;
        Grid.SetRow(footerBorder, 2);
        root.Children.Add(footerBorder);

        return root;
    }

    private void RefreshHeaderAndFilters()
    {
        int agb = snapshot.Configs.Count(c => !c.IsDmg);
        int dmg = snapshot.Configs.Count(c => c.IsDmg);
        countBadge.Text = TfClient("fgbx_count_badge", "{0} AGB · {1} DMG · {2} Custom", agb, dmg, snapshot.CustomCount);

        string idText = session.LastFlashGbxObservedId is { Length: > 0 } id
            ? FlashGbxConfig.FormatBytesHex(id)
            : "—";
        hintText.Text = session.LastFlashGbxMatches.Count > 0
            ? TfClient("fgbx_lib_hint_matched", "Current Flash ID: {0} · Found {1} matching candidate(s).", idText, session.LastFlashGbxMatches.Count)
            : snapshot.Configs.Count == 0
                ? TClient("fgbx_lib_hint_empty", "Official configs are not bundled (GPL v3). Click Sync Official Library or import a .txt file.")
                : TfClient("fgbx_lib_hint_sync", "Official configs are cached locally ({0} total). Last sync: {1}",
                    snapshot.Configs.Count,
                    snapshot.LastSyncedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—");

        foreach (var (kind, btn) in filterButtons)
        {
            bool on = kind == activeFilter;
            btn.Classes.Set("primary", on);
        }
    }

    private IReadOnlyList<FlashGbxConfig> FilteredConfigs()
    {
        var matchedSet = new HashSet<string>(session.LastFlashGbxMatches.Select(m => m.FileName), StringComparer.OrdinalIgnoreCase);
        string q = (searchBox.Text ?? "").Trim();

        return snapshot.Configs.Where(c =>
        {
            if (activeFilter == FilterKind.Matched && !matchedSet.Contains(c.FileName)) return false;
            if (activeFilter == FilterKind.Agb && c.IsDmg) return false;
            if (activeFilter == FilterKind.Dmg && !c.IsDmg) return false;
            if (activeFilter == FilterKind.Favorites && !favorites.Contains(c.FileName)) return false;
            if (q.Length > 0)
            {
                bool hit = c.PrimaryName.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.PrimaryFlashIdHex.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.CommandSet.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.Names.Any(n => n.Contains(q, StringComparison.OrdinalIgnoreCase));
                if (!hit) return false;
            }
            return true;
        })
        .OrderByDescending(c => matchedSet.Contains(c.FileName))
        .ThenByDescending(c => favorites.Contains(c.FileName))
        .ThenByDescending(c => c.Source == FlashGbxConfigSource.UserCustom)
        .ThenBy(c => c.Platform)
        .ThenBy(c => c.PrimaryName, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    }

    private void RenderList()
    {
        listHost.Children.Clear();
        var matchedSet = new HashSet<string>(session.LastFlashGbxMatches.Select(m => m.FileName), StringComparer.OrdinalIgnoreCase);
        var items = FilteredConfigs();
        if (items.Count == 0)
        {
            listHost.Children.Add(new TextBlock
            {
                Text = snapshot.Configs.Count == 0
                    ? TClient("fgbx_catalog_empty", "Local FlashGBX config library is empty. Click Sync Official Library or import a .txt file first.")
                    : TClient("fgbx_no_search_hit", "No matching configs found. Try another keyword or import a .txt file."),
                Margin = new Thickness(16, 28),
                TextWrapping = TextWrapping.Wrap,
                Foreground = BrushRes("Muted", Brushes.Gray),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            });
            return;
        }

        foreach (var cfg in items)
        {
            bool isSelected = selectedConfig is not null &&
                              string.Equals(selectedConfig.FileName, cfg.FileName, StringComparison.OrdinalIgnoreCase);
            bool isFav = favorites.Contains(cfg.FileName);
            bool isMatch = matchedSet.Contains(cfg.FileName);

            var rowBorder = new Border
            {
                Padding = new Thickness(12, 9),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = BrushRes("RowLine", Brushes.LightGray),
                Background = isSelected ? BrushRes("Selection", Brushes.LightBlue) : Brushes.Transparent,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            var stack = new StackPanel { Spacing = 4 };
            var top = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 6 };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            nameRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                Background = cfg.IsDmg ? BrushRes("PreviewPanel", Brushes.LightGray) : BrushRes("PrimaryFill", Brushes.Teal),
                Child = new TextBlock
                {
                    Text = cfg.IsDmg ? "DMG" : "AGB",
                    FontSize = 11,
                    FontWeight = FontWeight.Bold,
                    Foreground = cfg.IsDmg ? BrushRes("Ink", Brushes.Black) : BrushRes("PrimaryInk", Brushes.White),
                },
            });
            nameRow.Children.Add(new TextBlock
            {
                Text = cfg.PrimaryName,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 240,
            });
            top.Children.Add(nameRow);

            var favBtn = new Button
            {
                Content = isFav ? "★" : "☆",
                Padding = new Thickness(4, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 15,
                Foreground = isFav ? BrushRes("WarnPillFill", Brushes.Orange) : BrushRes("Muted", Brushes.Gray),
            };
            favBtn.Click += (_, e) =>
            {
                e.Handled = true;
                FlashGbxConfigCatalog.ToggleFavorite(cfg.FileName);
                favorites = FlashGbxConfigCatalog.GetFavorites();
                RenderList();
            };
            Grid.SetColumn(favBtn, 1);
            top.Children.Add(favBtn);
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = $"{cfg.FileName} · ID {cfg.PrimaryFlashIdHex}",
                FontSize = 12,
                FontFamily = new FontFamily("Consolas, monospace"),
                Foreground = BrushRes("Muted", Brushes.Gray),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var pills = new WrapPanel { Orientation = Orientation.Horizontal };
            void Pill(string text, IBrush bg, IBrush fg)
            {
                pills.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1),
                    Margin = new Thickness(0, 2, 5, 0),
                    Background = bg,
                    Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = fg, FontWeight = FontWeight.Medium },
                });
            }
            if (isMatch) Pill(TClient("fgbx_badge_match", "⚡ Matched"), BrushRes("SuccessPillFill", Brushes.Green), BrushRes("SuccessPillInk", Brushes.White));
            if (cfg.Source == FlashGbxConfigSource.UserCustom) Pill(TClient("fgbx_badge_custom", "Custom"), BrushRes("WarnPillFill", Brushes.Orange), BrushRes("WarnPillInk", Brushes.White));
            if (cfg.FlashSizeBytes > 0) Pill($"{cfg.FlashSizeBytes / 1048576d:0.##} MiB", BrushRes("PreviewPanel", Brushes.LightGray), BrushRes("Ink", Brushes.Black));
            Pill($"{cfg.VoltageVolts:0.#}V", BrushRes("PreviewPanel", Brushes.LightGray), BrushRes("Ink", Brushes.Black));
            if (!string.IsNullOrEmpty(cfg.CommandSet)) Pill(cfg.CommandSet, BrushRes("PreviewPanel", Brushes.LightGray), BrushRes("Ink", Brushes.Black));
            if (cfg.UsesAudioWritePin) Pill("AUDIO", BrushRes("WarnPillFill", Brushes.Orange), BrushRes("WarnPillInk", Brushes.White));
            stack.Children.Add(pills);

            rowBorder.Child = stack;
            rowBorder.PointerPressed += (_, _) =>
            {
                selectedConfig = cfg;
                RenderList();
                RenderDetail();
            };
            listHost.Children.Add(rowBorder);
        }
    }

    private void RenderDetail()
    {
        detailHost.Children.Clear();
        btnApply.IsEnabled = session.CanApplyFlashGbxConfig && selectedConfig is not null;
        if (selectedConfig is not { } cfg)
        {
            detailHost.Children.Add(new TextBlock
            {
                Text = TClient("fgbx_select_hint", "Select a config on the left to inspect its parameters and command sequence."),
                Foreground = BrushRes("Muted", Brushes.Gray),
                Margin = new Thickness(0, 40),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var headGrid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 12 };
        var headLeft = new StackPanel { Spacing = 3 };
        headLeft.Children.Add(new TextBlock { Text = cfg.PrimaryName, FontSize = 16, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        headLeft.Children.Add(new TextBlock
        {
            Text = $"{cfg.FileName} · {(cfg.Source == FlashGbxConfigSource.UserCustom ? TClient("fgbx_badge_custom", "Custom") : TClient("fgbx_badge_official", "Official cache"))}",
            FontSize = 12,
            FontFamily = new FontFamily("Consolas, monospace"),
            Foreground = BrushRes("Muted", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
        });
        headGrid.Children.Add(headLeft);

        var voltBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 4),
            VerticalAlignment = VerticalAlignment.Top,
            Background = cfg.VoltageVolts >= 4.0 ? BrushRes("WarnPillFill", Brushes.Orange) : BrushRes("Selection", Brushes.LightGreen),
            Child = new TextBlock
            {
                Text = $"{cfg.VoltageVolts:0.#}V",
                FontSize = 13,
                FontWeight = FontWeight.Bold,
                Foreground = cfg.VoltageVolts >= 4.0 ? BrushRes("WarnPillInk", Brushes.White) : BrushRes("AccentInk", Brushes.Teal),
            },
        };
        Grid.SetColumn(voltBadge, 1);
        headGrid.Children.Add(voltBadge);
        detailHost.Children.Add(headGrid);

        // Compatibility notice
        var compat = FlashGbxCompatibility.Evaluate(cfg, session.Module);
        var compatBg = compat.CanWrite ? BrushRes("Selection", Brushes.LightGreen) : BrushRes("DangerRowFill", Brushes.MistyRose);
        var compatFg = compat.CanWrite ? BrushRes("AccentInk", Brushes.Teal) : BrushRes("DangerInk", Brushes.Red);
        string? extraText = compat.BlockReason ?? compat.Notice;
        detailHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7),
            Background = compatBg,
            Child = new TextBlock
            {
                Text = extraText is null ? compat.BadgeText : $"{compat.BadgeText} — {extraText}",
                FontSize = 12,
                Foreground = compatFg,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.Medium,
            },
        });

        // 2x3 specs grid
        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,*,*"),
            RowDefinitions = RowDefinitions.Parse("Auto,Auto"),
            ColumnSpacing = 8,
            RowSpacing = 8,
        };
        void Cell(int r, int c, string label, string val)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                Background = BrushRes("PreviewPanel", Brushes.WhiteSmoke),
                BorderThickness = new Thickness(1),
                BorderBrush = BrushRes("Rule", Brushes.LightGray),
                Child = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 12, Foreground = BrushRes("Muted", Brushes.Gray) },
                        new TextBlock { Text = val, FontSize = 12.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            Grid.SetRow(card, r);
            Grid.SetColumn(card, c);
            grid.Children.Add(card);
        }
        Cell(0, 0, "Flash ID", cfg.PrimaryFlashIdHex);
        Cell(0, 1, TClient("fgbx_spec_cap_sec", "Capacity / Sector"),
            $"{(cfg.FlashSizeBytes > 0 ? $"{cfg.FlashSizeBytes / 1048576d:0.##} MiB" : "—")} · {cfg.SectorSummaryText}");
        Cell(0, 2, TClient("fgbx_spec_cmd_buf", "Cmd set / Buffer"),
            $"{(string.IsNullOrEmpty(cfg.CommandSet) ? "—" : cfg.CommandSet)} · {(cfg.BufferSizeBytes is > 0 ? $"{cfg.BufferSizeBytes} B" : TClient("fgbx_single_word", "Single"))}");
        Cell(1, 0, TClient("fgbx_spec_mapper", "Mapper / Arch"), cfg.MapperLabel);
        Cell(1, 1, TClient("fgbx_spec_wepin", "Write pin"), cfg.NormalizedWritePin);
        Cell(1, 2, TClient("fgbx_spec_ops", "Operations"),
            $"{(cfg.SupportsSectorErase ? "SE " : "")}{(cfg.SupportsChipErase ? "CE " : "")}{(cfg.SupportsBufferWrite ? "BUF " : "")}{(cfg.SupportsSingleWrite ? "SGL" : "")}".Trim());
        detailHost.Children.Add(grid);

        if (cfg.Names.Count > 1)
        {
            detailHost.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                Background = BrushRes("PreviewPanel", Brushes.WhiteSmoke),
                Child = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = TClient("fgbx_spec_aliases", "Aliases / Boards"), FontSize = 12, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = string.Join("  ·  ", cfg.Names.Skip(1)), FontSize = 12, Foreground = BrushRes("Muted", Brushes.Gray), TextWrapping = TextWrapping.Wrap },
                    },
                },
            });
        }

        if (cfg.Source == FlashGbxConfigSource.UserCustom)
        {
            var delBtn = new Button
            {
                Content = TClient("fgbx_btn_delete_custom", "Delete Custom Config"),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            delBtn.Classes.Add("danger");
            delBtn.Click += (_, _) =>
            {
                FlashGbxConfigCatalog.DeleteCustomConfig(cfg.FileName);
                snapshot = FlashGbxConfigCatalog.LoadCatalog();
                selectedConfig = snapshot.Configs.FirstOrDefault();
                RefreshHeaderAndFilters();
                RenderList();
                RenderDetail();
            };
            detailHost.Children.Add(delBtn);
        }

        detailHost.Children.Add(new Expander
        {
            Header = TClient("fgbx_raw_preview", "Raw FlashGBX config preview (read-only)"),
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new TextBox
            {
                Text = cfg.RawText,
                IsReadOnly = true,
                AcceptsReturn = true,
                FontFamily = new FontFamily("Consolas, monospace"),
                FontSize = 12,
                MinHeight = 180,
                MaxHeight = 280,
            },
        });
    }

    private async Task ImportCustomFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = TClient("fgbx_btn_import", "+ Import .txt…"),
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("FlashGBX Config") { Patterns = ["*.txt"] }],
        });
        if (files.Count == 0) return;

        int imported = 0;
        var errors = new List<string>();
        foreach (var file in files)
        {
            try
            {
                string? path = file.TryGetLocalPath();
                string raw = path is not null
                    ? await File.ReadAllTextAsync(path)
                    : await new StreamReader(await file.OpenReadAsync()).ReadToEndAsync();
                var cfg = FlashGbxConfigCatalog.ImportConfigText(file.Name, raw);
                selectedConfig = cfg;
                imported++;
            }
            catch (Exception ex)
            {
                errors.Add($"{file.Name}: {ex.Message}");
            }
        }
        snapshot = FlashGbxConfigCatalog.LoadCatalog();
        RefreshHeaderAndFilters();
        RenderList();
        RenderDetail();
        syncStatusText.Text = errors.Count == 0
            ? TfClient("fgbx_import_ok", "Imported {0} custom config(s).", imported)
            : $"{TfClient("fgbx_import_ok", "Imported {0} custom config(s).", imported)} · {string.Join(" | ", errors)}";
    }

    private async Task ToggleSyncAsync()
    {
        if (syncCts is not null)
        {
            syncCts.Cancel();
            return;
        }
        syncCts = new CancellationTokenSource();
        btnSync.Content = TClient("desk_cancel", "Cancel");
        btnImport.IsEnabled = false;
        syncProgress.IsVisible = true;
        syncProgress.Value = 0;
        syncStatusText.Text = TClient("fgbx_sync_listing", "Fetching official config list from GitHub / jsDelivr…");

        try
        {
            var res = await FlashGbxConfigCatalog.SyncOfficialFromGitHubAsync(
                (done, total, fileName) => Dispatcher.UIThread.Post(() =>
                {
                    syncProgress.Value = 100.0 * done / Math.Max(1, total);
                    syncStatusText.Text = TfClient("fgbx_sync_progress", "Syncing {0}/{1}: {2}", done, total, fileName);
                }),
                syncCts.Token);
            snapshot = FlashGbxConfigCatalog.LoadCatalog();
            selectedConfig ??= snapshot.Configs.FirstOrDefault();
            syncStatusText.Text = TfClient("fgbx_sync_done",
                "Synced {0} official configs via {1}.", res.DownloadedCount, res.SourceChannel);
            RefreshHeaderAndFilters();
            RenderList();
            RenderDetail();
        }
        catch (OperationCanceledException)
        {
            syncStatusText.Text = TClient("fgbx_sync_canceled", "Sync canceled.");
        }
        catch (Exception ex)
        {
            syncStatusText.Text = TfClient("fgbx_sync_failed", "Sync failed: {0}", ex.Message);
        }
        finally
        {
            syncCts.Dispose();
            syncCts = null;
            btnSync.Content = TClient("fgbx_btn_sync", "↻ Sync Official Library");
            btnImport.IsEnabled = true;
            syncProgress.IsVisible = false;
        }
    }

    private void OpenCustomFolder()
    {
        string dir = FlashGbxConfigCatalog.GetCustomConfigDirectory();
        Directory.CreateDirectory(dir);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            syncStatusText.Text = ex.Message;
        }
    }
}
