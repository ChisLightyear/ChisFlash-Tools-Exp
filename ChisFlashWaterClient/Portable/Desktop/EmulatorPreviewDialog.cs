using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ChisFlash.Preview;
using ChisFlash.Preview.Distribution;
using ChisFlash.Preview.Runtime;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.Desktop;

using Bitmap = Avalonia.Media.Imaging.Bitmap;
using Image = Avalonia.Controls.Image;

internal sealed class EmulatorPreviewDialog : Window
{
    private readonly Form1 form;
    private readonly MainWindow ownerWindow;
    private readonly int selectedIndex;
    private readonly bool preferSelectedGame;
    private readonly PreviewCoreRegistry registry;
    private readonly ComboBox coreBox = new() { MinWidth = 220 };
    private readonly ComboBox zoomBox = new() { Width = 78, ItemsSource = new[] { "2x", "3x", "4x" }, SelectedIndex = 1 };
    private readonly Button downloadBtn = new();
    private readonly Button importBtn = new();
    private readonly Button pauseBtn = new();
    private readonly Button resetBtn = new();
    private readonly ToggleSwitch muteToggle = new();
    private readonly Button snapshotBtn = new();
    private readonly Button updateCoversBtn = new() { IsVisible = false };
    private readonly Button setFrameAsCoverBtn = new() { IsVisible = false };
    private readonly ComboBox menuBox = new() { MinWidth = 150, IsVisible = false };
    private readonly Button staticToggleBtn = new();
    private readonly ProgressBar progressBar = new() { Height = 6, Minimum = 0, Maximum = 1, IsVisible = false };
    private readonly Image screen = new() { Stretch = Stretch.Uniform };
    private readonly Border fallbackCard = new() { IsVisible = false, Padding = new Thickness(18) };
    private readonly TextBlock fallbackTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center };
    private readonly TextBlock fallbackBody = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button fallbackDownloadBtn = new();
    private readonly Image fallbackImage = new() { Stretch = Stretch.Uniform, MaxHeight = 280 };
    private readonly TextBlock noticeText = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock audioText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock keyHintText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer uiTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };

    private PreviewCartridgeImage? cartridgeImage;
    private PreviewSession? previewSession;
    private WriteableBitmap? writeableBitmap;
    private Bitmap? staticFallbackBitmap;
    private byte[] frameBuffer = [];
    private PreviewButtons currentButtons;
    private List<PreviewCoreDescriptor> availableCores = [];
    private IReadOnlyList<GbaMenuCatalogEntry> availableGbaMenus = [];
    private CancellationTokenSource? downloadCts;
    private bool updatingCoreList;
    private bool updatingMenuList;
    private int lastMenuBoxIndex = -1;
    private bool showingStaticFallback;
    private bool wasPausedBeforeStatic;
    private bool closingConfirmed;
    private bool shuttingDown;
    private int sessionGeneration;

    internal EmulatorPreviewDialog(Form1 form, MainWindow owner, int selectedIndex, bool preferSelectedGame = false)
    {
        this.form = form;
        ownerWindow = owner;
        this.selectedIndex = selectedIndex;
        this.preferSelectedGame = preferSelectedGame;
        registry = new PreviewCoreRegistry(mirrorUrlProvider: AppConfigService.LoadPreviewMirrorUrl);

        Title = T("preview_title", "Emulator Preview");
        Icon = owner.Icon;
        RequestedThemeVariant = owner.ActualThemeVariant;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 860;
        Height = 680;
        MinWidth = 640;
        MinHeight = 520;
        Focusable = true;

        IBrush Brush(string key) => owner.TryFindResource(key, owner.ActualThemeVariant, out var v) && v is IBrush b
            ? b
            : Brushes.Transparent;

        RenderOptions.SetBitmapInterpolationMode(screen, BitmapInterpolationMode.None);
        RenderOptions.SetBitmapInterpolationMode(fallbackImage, BitmapInterpolationMode.None);

        downloadBtn.Content = T("preview_download_core", "Download Core");
        downloadBtn.Classes.Add("primary");
        importBtn.Content = T("preview_import_core", "Import Core…");
        pauseBtn.Content = T("preview_pause", "Pause");
        resetBtn.Content = T("preview_reset", "Reset");
        snapshotBtn.Content = T("preview_snapshot", "Screenshot");
        updateCoversBtn.Content = T("preview_update_covers", "Update Covers…");
        setFrameAsCoverBtn.Content = T("preview_set_as_cover", "Set as Cover");
        staticToggleBtn.Content = T("preview_static_view", "Static");
        muteToggle.OffContent = T("preview_sound_on", "Sound");
        muteToggle.OnContent = T("preview_sound_muted", "Muted");
        muteToggle.IsChecked = AppConfigService.LoadPreviewMuted();
        fallbackDownloadBtn.Content = T("preview_download_core", "Download Core");
        fallbackDownloadBtn.Classes.Add("primary");
        keyHintText.Text = T("preview_keys_hint", "Keys: Arrows D-Pad · Z=B · X=A · A=L · S=R · Enter=Start · RightShift=Select");
        keyHintText.Foreground = Brush("Muted");
        keyHintText.FontSize = 12;
        audioText.Foreground = Brush("Muted");
        audioText.FontSize = 12;
        statusText.FontSize = 12;
        noticeText.Foreground = Brush("AccentInk");
        noticeText.FontSize = 12;

        var topBar = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (Control c in new Control[] { coreBox, downloadBtn, importBtn, pauseBtn, resetBtn, zoomBox, snapshotBtn, menuBox, updateCoversBtn, setFrameAsCoverBtn, staticToggleBtn, muteToggle })
        {
            c.Margin = new Thickness(0, 0, 8, 6);
            topBar.Children.Add(c);
        }

        fallbackCard.Background = Brush("PreviewPanel");
        fallbackCard.BorderBrush = Brush("Rule");
        fallbackCard.BorderThickness = new Thickness(1);
        fallbackCard.CornerRadius = new CornerRadius(10);
        fallbackCard.Child = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                fallbackImage,
                fallbackTitle,
                fallbackBody,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Spacing = 10,
                    Children = { fallbackDownloadBtn },
                },
            },
        };

        var screenBorder = new Border
        {
            Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(16, 18, 24)),
            CornerRadius = new CornerRadius(8),
            BorderBrush = Brush("Rule"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new Grid
            {
                Children =
                {
                    screen,
                    fallbackCard,
                },
            },
        };

        var statusBar = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            Margin = new Thickness(0, 6, 0, 0),
        };
        statusBar.Children.Add(statusText);
        Grid.SetColumn(audioText, 1);
        statusBar.Children.Add(audioText);

        var root = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,Auto,Auto,*,Auto,Auto"),
            Margin = new Thickness(16),
        };
        root.Children.Add(topBar);
        Grid.SetRow(progressBar, 1);
        root.Children.Add(progressBar);
        Grid.SetRow(noticeText, 2);
        root.Children.Add(noticeText);
        Grid.SetRow(screenBorder, 3);
        root.Children.Add(screenBorder);
        Grid.SetRow(keyHintText, 4);
        keyHintText.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(keyHintText);
        Grid.SetRow(statusBar, 5);
        root.Children.Add(statusBar);

        Content = root;

        coreBox.SelectionChanged += async (_, _) =>
        {
            if (updatingCoreList || coreBox.SelectedIndex < 0 || coreBox.SelectedIndex >= availableCores.Count) return;
            try
            {
                var chosen = availableCores[coreBox.SelectedIndex];
                if (cartridgeImage is not null)
                    AppConfigService.SavePreviewCoreId(cartridgeImage.Platform != PreviewPlatform.Gba, chosen.Id);
                UpdateDownloadButtonState();
                if (chosen.IsInstalled && !showingStaticFallback)
                    await StartSelectedCoreAsync(chosen);
                else if (!chosen.IsInstalled)
                    await ShowFallbackAsync(T("preview_core_missing_title", "Emulator core not installed"),
                        Tf("preview_core_missing_body", "Click \"Download Core\" to install {0} (~1 MB), or import your own libretro core. Showing static preview in the meantime.", chosen.DisplayName));
            }
            catch (Exception ex)
            {
                statusText.Text = ex.Message;
            }
        };

        downloadBtn.Click += async (_, _) => await DownloadSelectedCoreAsync();
        fallbackDownloadBtn.Click += async (_, _) => await DownloadSelectedCoreAsync();
        importBtn.Click += async (_, _) => await ImportLocalCoreAsync();
        pauseBtn.Click += (_, _) =>
        {
            if (previewSession is null) return;
            bool next = !previewSession.IsPaused;
            previewSession.SetPaused(next);
            pauseBtn.Content = next ? T("preview_resume", "Resume") : T("preview_pause", "Pause");
        };
        resetBtn.Click += (_, _) => previewSession?.RequestReset();
        muteToggle.IsCheckedChanged += (_, _) =>
        {
            bool muted = muteToggle.IsChecked == true;
            AppConfigService.SavePreviewMuted(muted);
            if (previewSession is not null) previewSession.Muted = muted;
        };
        zoomBox.SelectionChanged += (_, _) => ApplyZoomSize();
        snapshotBtn.Click += async (_, _) => await SaveSnapshotAsync();
        updateCoversBtn.Click += async (_, _) => await UpdateCoversAndReloadAsync();
        setFrameAsCoverBtn.Click += async (_, _) => await SetCurrentFrameAsCoverAsync();
        menuBox.SelectionChanged += async (_, _) =>
        {
            if (updatingMenuList || shuttingDown || menuBox.SelectedIndex < 0) return;
            await SwitchMenuAndReloadAsync(menuBox.SelectedIndex);
        };
        staticToggleBtn.Click += async (_, _) =>
        {
            try
            {
                if (showingStaticFallback)
                {
                    showingStaticFallback = false;
                    staticToggleBtn.Content = T("preview_static_view", "Static");
                    if (previewSession is not null)
                    {
                        // 直接从暂停态原地恢复，不销毁也不重启核心。
                        fallbackCard.IsVisible = false;
                        screen.IsVisible = true;
                        previewSession.SetPaused(wasPausedBeforeStatic);
                        pauseBtn.IsEnabled = resetBtn.IsEnabled = snapshotBtn.IsEnabled = true;
                        pauseBtn.Content = wasPausedBeforeStatic ? T("preview_resume", "Resume") : T("preview_pause", "Pause");
                        UpdateCoverButtonsState();
                        uiTimer.Start();
                        Focus();
                    }
                    else if (GetSelectedCore() is { IsInstalled: true } c)
                    {
                        await StartSelectedCoreAsync(c);
                    }
                }
                else
                {
                    showingStaticFallback = true;
                    staticToggleBtn.Content = T("preview_live_view", "Live");
                    if (previewSession is not null)
                    {
                        wasPausedBeforeStatic = previewSession.IsPaused;
                        previewSession.SetPaused(true);
                    }
                    uiTimer.Stop();
                    LoadStaticFallbackBitmap();
                    ShowStaticOnly();
                }
            }
            catch (Exception ex)
            {
                statusText.Text = ex.Message;
            }
        };

        KeyDown += OnPreviewKeyDown;
        KeyUp += OnPreviewKeyUp;
        Deactivated += (_, _) =>
        {
            currentButtons = PreviewButtons.None;
            previewSession?.SetButtons(currentButtons);
        };

        uiTimer.Tick += (_, _) => RenderLatestFrame();
        Opened += async (_, _) => await InitializeAsync();
        Closing += async (_, e) =>
        {
            if (closingConfirmed) return;
            e.Cancel = true;
            if (shuttingDown) return;
            shuttingDown = true;
            Interlocked.Increment(ref sessionGeneration);
            uiTimer.Stop();
            downloadCts?.Cancel();
            await StopSessionAsync();
            staticFallbackBitmap?.Dispose();
            staticFallbackBitmap = null;
            writeableBitmap?.Dispose();
            writeableBitmap = null;
            closingConfirmed = true;
            Close();
        };
    }

    private async Task InitializeAsync()
    {
        LoadStaticFallbackBitmap();
        try
        {
            statusText.Text = T("preview_building", "Preparing offline preview image…");
            cartridgeImage = await Task.Run(() => form.BuildPreviewCartridgeImage(selectedIndex, preferSelectedGame));
            Title = $"{T("preview_title", "Emulator Preview")} · {cartridgeImage.Title}";
            if (!string.IsNullOrWhiteSpace(cartridgeImage.Notice))
            {
                noticeText.Text = cartridgeImage.Notice;
                noticeText.IsVisible = true;
            }
            UpdateCoverButtonsState();
        }
        catch (Exception ex)
        {
            await ShowFallbackAsync(T("preview_build_failed", "Unable to build emulator image"), ex.Message);
            return;
        }

        RefreshCoreList();
        RefreshMenuSelector();
        var preferred = GetSelectedCore();
        if (preferred is { IsInstalled: true })
        {
            await StartSelectedCoreAsync(preferred);
        }
        else
        {
            string coreName = preferred?.DisplayName ?? "libretro";
            await ShowFallbackAsync(
                T("preview_core_missing_title", "Emulator core not installed"),
                Tf("preview_core_missing_body", "Click \"Download Core\" to install {0} (~1 MB), or import your own libretro core. Showing static preview in the meantime.", coreName));
        }
    }

    private void LoadStaticFallbackBitmap()
    {
        try
        {
            fallbackImage.Source = null;
            staticFallbackBitmap?.Dispose();
            staticFallbackBitmap = null;
            if (form.PreviewPng(selectedIndex) is { } png)
            {
                using var ms = new MemoryStream(png);
                staticFallbackBitmap = new Bitmap(ms);
                fallbackImage.Source = staticFallbackBitmap;
                fallbackImage.IsVisible = true;
            }
            else
            {
                fallbackImage.IsVisible = false;
            }
        }
        catch
        {
            fallbackImage.IsVisible = false;
        }
    }

    private void RefreshCoreList(string? selectCoreId = null)
    {
        if (cartridgeImage is null) return;
        updatingCoreList = true;
        try
        {
            availableCores = registry.DiscoverCores(cartridgeImage.Platform).ToList();
            string? targetId = selectCoreId ?? AppConfigService.LoadPreviewCoreId(cartridgeImage.Platform != PreviewPlatform.Gba);
            var resolved = registry.ResolvePreferredCore(cartridgeImage.Platform, targetId);

            coreBox.ItemsSource = availableCores.Select(c =>
                c.IsInstalled
                    ? $"{c.DisplayName} ✓"
                    : $"{c.DisplayName} ({T("preview_not_installed", "Not downloaded")})").ToArray();

            int idx = resolved is null ? -1 : availableCores.FindIndex(c => c.Id == resolved.Id && c.LibraryPath == resolved.LibraryPath);
            if (idx < 0 && availableCores.Count > 0) idx = 0;
            coreBox.SelectedIndex = idx;
            UpdateDownloadButtonState();
        }
        finally
        {
            updatingCoreList = false;
        }
    }

    private PreviewCoreDescriptor? GetSelectedCore()
        => coreBox.SelectedIndex >= 0 && coreBox.SelectedIndex < availableCores.Count
            ? availableCores[coreBox.SelectedIndex]
            : null;

    private void UpdateDownloadButtonState()
    {
        var core = GetSelectedCore();
        bool canDownload = core is not null && !string.IsNullOrWhiteSpace(core.DownloadUrl);
        downloadBtn.IsEnabled = canDownload;
        fallbackDownloadBtn.IsEnabled = canDownload;
        downloadBtn.Content = core is { IsInstalled: true }
            ? T("preview_update_core", "Re-download Core")
            : T("preview_download_core", "Download Core");
    }

    private async Task StartSelectedCoreAsync(PreviewCoreDescriptor descriptor)
    {
        if (cartridgeImage is null || shuttingDown) return;
        int gen = Interlocked.Increment(ref sessionGeneration);
        await StopSessionAsync(advanceGeneration: false);
        if (shuttingDown || gen != Volatile.Read(ref sessionGeneration)) return;

        PreviewSession? pendingSession = null;
        try
        {
            statusText.Text = Tf("preview_loading_core", "Loading {0}…", descriptor.DisplayName);
            IPreviewAudioSink audioSink = OperatingSystem.IsWindows()
                ? new WindowsWaveOutAudioSink()
                : new NullPreviewAudioSink(T("preview_audio_unavailable", "Audio output unavailable on this OS"));
            audioSink.Muted = muteToggle.IsChecked == true;

            var core = registry.CreateCore(descriptor);
            pendingSession = new PreviewSession(core, audioSink);
            pendingSession.Faulted += ex => Dispatcher.UIThread.Post(async () =>
            {
                if (gen != Volatile.Read(ref sessionGeneration) || shuttingDown) return;
                await ShowFallbackAsync(T("preview_core_error", "Emulator runtime error"), ex.Message);
            });

            var imageToLoad = cartridgeImage;
            var sessionToStart = pendingSession;
            await Task.Run(() => sessionToStart.Start(imageToLoad));

            // 启动期间若窗口已关闭或被新的切换请求替代，立即释放过期会话。
            if (shuttingDown || gen != Volatile.Read(ref sessionGeneration))
            {
                await sessionToStart.StopAsync();
                pendingSession = null;
                return;
            }

            previewSession = sessionToStart;
            pendingSession = null;
            showingStaticFallback = false;
            staticToggleBtn.Content = T("preview_static_view", "Static");
            fallbackCard.IsVisible = false;
            screen.IsVisible = true;
            pauseBtn.IsEnabled = resetBtn.IsEnabled = snapshotBtn.IsEnabled = true;
            pauseBtn.Content = T("preview_pause", "Pause");
            UpdateCoverButtonsState();
            audioText.Text = audioSink.IsAvailable
                ? audioSink.StatusNote
                : T("preview_audio_unavailable", "Muted / no audio backend");
            statusText.Text = $"{descriptor.DisplayName} · {sessionToStart.AvInfo.BaseWidth}×{sessionToStart.AvInfo.BaseHeight} · {sessionToStart.AvInfo.Fps:F2} FPS";
            ApplyZoomSize();
            uiTimer.Start();
            Focus();
        }
        catch (Exception ex)
        {
            if (pendingSession is not null)
            {
                try { await pendingSession.StopAsync(); } catch { }
            }
            if (!shuttingDown && gen == Volatile.Read(ref sessionGeneration))
                await ShowFallbackAsync(T("preview_core_error", "Failed to start emulator core"), ex.Message);
        }
    }

    private async Task DownloadSelectedCoreAsync()
    {
        var core = GetSelectedCore();
        if (core is null || string.IsNullOrWhiteSpace(core.DownloadUrl)) return;

        downloadCts?.Cancel();
        using var localCts = new CancellationTokenSource();
        downloadCts = localCts;
        downloadBtn.IsEnabled = fallbackDownloadBtn.IsEnabled = importBtn.IsEnabled = false;
        progressBar.IsVisible = true;
        progressBar.IsIndeterminate = true;

        try
        {
            await StopSessionAsync();
            var progress = new Progress<PreviewCoreInstallProgress>(p =>
            {
                if (p.Fraction is double f)
                {
                    progressBar.IsIndeterminate = false;
                    progressBar.Value = f;
                    statusText.Text = Tf("preview_downloading", "Downloading {0}… {1:P0}", core.DisplayName, f);
                }
                else
                {
                    progressBar.IsIndeterminate = true;
                    statusText.Text = p.Stage == "extracting"
                        ? T("preview_extracting", "Verifying and installing core…")
                        : Tf("preview_downloading_unknown", "Downloading {0}…", core.DisplayName);
                }
            });

            var result = await registry.Installer.DownloadAndInstallAsync(
                core,
                AppConfigService.LoadPreviewMirrorUrl(),
                progress,
                localCts.Token);

            if (shuttingDown) return;
            if (!result.Succeeded)
            {
                statusText.Text = result.ErrorMessage ?? T("preview_download_failed", "Core download failed.");
                return;
            }

            RefreshCoreList(core.Id);
            if (GetSelectedCore() is { IsInstalled: true } installed)
                await StartSelectedCoreAsync(installed);
        }
        catch (Exception ex)
        {
            if (!shuttingDown)
                statusText.Text = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(downloadCts, localCts))
                downloadCts = null;
            progressBar.IsVisible = false;
            importBtn.IsEnabled = true;
            UpdateDownloadButtonState();
        }
    }

    private async Task ImportLocalCoreAsync()
    {
        try
        {
            string ext = CoreCatalog.GetNativeExtension().TrimStart('.');
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("preview_import_core", "Import Core…"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType($"libretro core (*.{ext}, *.zip)") { Patterns = [$"*.{ext}", "*.zip"] }],
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;

            await StopSessionAsync();
            var result = registry.Installer.ImportLocalCore(path);
            if (!result.Succeeded)
            {
                statusText.Text = result.ErrorMessage ?? T("preview_import_failed", "Failed to import core.");
                return;
            }
            string importedId = CoreCatalog.InferCoreIdFromFileName(result.LibraryPath ?? path);
            RefreshCoreList(importedId);
            if (GetSelectedCore() is { IsInstalled: true } installed)
                await StartSelectedCoreAsync(installed);
        }
        catch (Exception ex)
        {
            if (!shuttingDown)
                statusText.Text = ex.Message;
        }
    }

    private void RenderLatestFrame()
    {
        var session = previewSession;
        if (session is null || showingStaticFallback) return;
        if (!session.TryCopyLatestFrame(ref frameBuffer, out int width, out int height)) return;

        if (writeableBitmap is null || writeableBitmap.PixelSize.Width != width || writeableBitmap.PixelSize.Height != height)
        {
            writeableBitmap?.Dispose();
            writeableBitmap = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            screen.Source = writeableBitmap;
        }

        using (var fb = writeableBitmap.Lock())
        {
            int srcRowBytes = width * 4;
            if (fb.RowBytes == srcRowBytes)
            {
                Marshal.Copy(frameBuffer, 0, fb.Address, srcRowBytes * height);
            }
            else
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(frameBuffer, y * srcRowBytes, fb.Address + y * fb.RowBytes, srcRowBytes);
            }
        }
        screen.InvalidateVisual();
    }

    private void ApplyZoomSize()
    {
        if (previewSession is null) return;
        int scale = zoomBox.SelectedIndex switch { 0 => 2, 2 => 4, _ => 3 };
        screen.MaxWidth = previewSession.AvInfo.BaseWidth * scale;
        screen.MaxHeight = previewSession.AvInfo.BaseHeight * scale;
    }

    private async Task SaveSnapshotAsync()
    {
        try
        {
            var frame = previewSession?.CaptureSnapshotFrame();
            if (frame is null) return;

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("preview_snapshot", "Screenshot"),
                SuggestedFileName = "chisflash_preview.png",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
            });
            if (file?.TryGetLocalPath() is not string path) return;

            using var wb = new WriteableBitmap(
                new PixelSize(frame.Width, frame.Height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            using (var fb = wb.Lock())
            {
                int rowBytes = frame.Width * 4;
                for (int y = 0; y < frame.Height; y++)
                    Marshal.Copy(frame.BgraPixels, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
            }
            wb.Save(path);
            statusText.Text = path;
        }
        catch (Exception ex)
        {
            statusText.Text = ex.Message;
        }
    }

    private void UpdateCoverButtonsState()
    {
        bool canCover = cartridgeImage is { Platform: PreviewPlatform.Gba } && form.CanBatchMatchCovers;
        bool isMenu = cartridgeImage is { IsVirtualMenuPreview: true };
        updateCoversBtn.IsVisible = canCover && isMenu;
        updateCoversBtn.IsEnabled = canCover && isMenu && form.GameCount > 0;

        bool canSetFrame = canCover && !isMenu && selectedIndex >= 0 && selectedIndex < form.GameCount &&
                           form.CanEditCover(selectedIndex);
        setFrameAsCoverBtn.IsVisible = canSetFrame;
        setFrameAsCoverBtn.IsEnabled = canSetFrame && previewSession is not null && !showingStaticFallback;
    }

    private async Task UpdateCoversAndReloadAsync()
    {
        if (shuttingDown || !form.CanBatchMatchCovers) return;
        updateCoversBtn.IsEnabled = false;
        var active = previewSession;
        bool wasPaused = active?.IsPaused ?? false;
        try
        {
            if (active is not null && !wasPaused)
                active.SetPaused(true);

            var dialog = ownerWindow.BuildCoverManagerDialog(selectedIndex >= 0 ? selectedIndex : null);
            bool applied = await dialog.ShowDialog<bool>(this);
            if (!applied || shuttingDown)
            {
                if (active is not null && ReferenceEquals(previewSession, active) && !wasPaused)
                    active.SetPaused(false);
                return;
            }

            // 重新构建含最新封面的 4 MiB 虚拟预览 ROM，并刷新主窗口与静态降级图。
            await StopSessionAsync();
            statusText.Text = T("preview_building", "Preparing offline preview image…");
            cartridgeImage = await Task.Run(() => form.BuildPreviewCartridgeImage(selectedIndex, preferSelectedGame));
            LoadStaticFallbackBitmap();
            ownerWindow.Render();

            if (!showingStaticFallback && GetSelectedCore() is { IsInstalled: true } installed)
            {
                await StartSelectedCoreAsync(installed);
            }
            statusText.Text = T("preview_covers_updated", "Covers updated and preview reloaded.");
        }
        catch (Exception ex)
        {
            if (!shuttingDown)
                statusText.Text = ex.Message;
        }
        finally
        {
            UpdateCoverButtonsState();
            Focus();
        }
    }

    private async Task SetCurrentFrameAsCoverAsync()
    {
        try
        {
            if (selectedIndex < 0 || selectedIndex >= form.GameCount || !form.CanBatchMatchCovers) return;
            var frame = previewSession?.CaptureSnapshotFrame();
            if (frame is null) return;

            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChisFlashWaterClient",
                "PreviewCovers");
            Directory.CreateDirectory(dir);
            string rawCode = form.GetGbaGameCode(selectedIndex);
            string safeCode = string.IsNullOrWhiteSpace(rawCode) ? $"game{selectedIndex}" : rawCode.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars())
                safeCode = safeCode.Replace(invalid, '_');
            string path = Path.Combine(dir, $"{safeCode}_{DateTime.Now:yyyyMMdd_HHmmss}.png");

            await Task.Run(() =>
            {
                using var wb = new WriteableBitmap(
                    new PixelSize(frame.Width, frame.Height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Premul);
                using (var fb = wb.Lock())
                {
                    int rowBytes = frame.Width * 4;
                    for (int y = 0; y < frame.Height; y++)
                        Marshal.Copy(frame.BgraPixels, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
                }
                wb.Save(path);
            });

            form.SetCover(selectedIndex, path);
            ownerWindow.Render();
            statusText.Text = T("preview_frame_set_as_cover", "Current frame set as game cover.");
        }
        catch (Exception ex)
        {
            statusText.Text = ex.Message;
        }
        finally
        {
            Focus();
        }
    }

    private void RefreshMenuSelector()
    {
        bool show = cartridgeImage is { IsVirtualMenuPreview: true } && form.CanHaveMenu;
        menuBox.IsVisible = show;
        if (!show) return;

        updatingMenuList = true;
        try
        {
            if (!form.IsFixed && !form.IsGb)
                availableGbaMenus = form.AvailableGbaMenus();
            var (choices, selectedIdx) = form.BuildPreviewMenuChoices();
            menuBox.ItemsSource = choices.Select(c => c.Label).ToArray();
            menuBox.SelectedIndex = selectedIdx;
            lastMenuBoxIndex = selectedIdx;
        }
        finally
        {
            updatingMenuList = false;
        }
    }

    private async Task SwitchMenuAndReloadAsync(int index)
    {
        if (shuttingDown || index < 0 || index == lastMenuBoxIndex) return;

        void RestoreSelection()
        {
            updatingMenuList = true;
            try { menuBox.SelectedIndex = lastMenuBoxIndex; }
            finally { updatingMenuList = false; }
        }

        if (form.HeadAtRisk)
        {
            statusText.Text = T("desk_head_title", "Installed single game");
            RestoreSelection();
            return;
        }

        menuBox.IsEnabled = false;
        try
        {
            string? customPath = null;
            if (form.IsFixed)
            {
                if (index == 0) { RestoreSelection(); return; }
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = T("desk_choose_menu_title", "Choose menu"),
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("GB / GBC") { Patterns = ["*.gb", "*.gbc", "*.bin"] }],
                });
                if (files.Count == 0 || files[0].TryGetLocalPath() is not string p) { RestoreSelection(); return; }
                customPath = p;
                await Task.Run(() => form.ChooseMenu(0, customPath));
            }
            else if (form.IsGb)
            {
                await Task.Run(() => form.ChooseMenu(index, null));
            }
            else
            {
                bool isCustom = index >= availableGbaMenus.Count;
                if (isCustom)
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = T("desk_choose_menu_title", "Choose menu"),
                        AllowMultiple = false,
                        FileTypeFilter = [new FilePickerFileType("GBA") { Patterns = ["*.gba"] }],
                    });
                    if (files.Count == 0 || files[0].TryGetLocalPath() is not string p) { RestoreSelection(); return; }
                    customPath = p;
                    await Task.Run(() => form.ChooseMenu(3, customPath));
                }
                else
                {
                    var entry = availableGbaMenus[index];
                    await Task.Run(() => form.ChooseGbaMenu(entry));
                }
            }

            if (shuttingDown) return;
            await StopSessionAsync();
            statusText.Text = T("preview_building", "Preparing offline preview image…");
            cartridgeImage = await Task.Run(() => form.BuildPreviewCartridgeImage(selectedIndex, preferSelectedGame));
            Title = $"{T("preview_title", "Emulator Preview")} · {cartridgeImage.Title}";
            noticeText.Text = cartridgeImage.Notice ?? string.Empty;
            noticeText.IsVisible = !string.IsNullOrWhiteSpace(cartridgeImage.Notice);
            LoadStaticFallbackBitmap();
            ownerWindow.Render();
            RefreshMenuSelector();
            UpdateCoverButtonsState();

            if (!showingStaticFallback && GetSelectedCore() is { IsInstalled: true } installed)
            {
                await StartSelectedCoreAsync(installed);
            }
            else if (showingStaticFallback)
            {
                ShowStaticOnly();
            }
            statusText.Text = Tf("preview_menu_switched", "Switched to {0} and reloaded preview.", cartridgeImage.Title);
        }
        catch (Exception ex)
        {
            RestoreSelection();
            if (!shuttingDown)
                statusText.Text = ex.Message;
        }
        finally
        {
            menuBox.IsEnabled = true;
            Focus();
        }
    }

    private void ShowStaticOnly()
    {
        screen.IsVisible = false;
        pauseBtn.IsEnabled = resetBtn.IsEnabled = snapshotBtn.IsEnabled = false;
        UpdateCoverButtonsState();
        fallbackTitle.Text = T("preview_static_mode_title", "Static preview mode");
        fallbackBody.Text = previewSession is not null
            ? T("preview_static_paused_body", "Emulation is paused. Click \"Live\" to resume right where you left off without restarting.")
            : (cartridgeImage?.Notice ?? T("preview_static_mode_body", "Click \"Live\" to resume the emulator core."));
        fallbackDownloadBtn.IsVisible = GetSelectedCore() is not { IsInstalled: true };
        fallbackCard.IsVisible = true;
    }

    private async Task ShowFallbackAsync(string title, string body)
    {
        await StopSessionAsync();
        screen.IsVisible = false;
        pauseBtn.IsEnabled = resetBtn.IsEnabled = snapshotBtn.IsEnabled = false;
        UpdateCoverButtonsState();
        fallbackTitle.Text = title;
        fallbackBody.Text = body;
        fallbackDownloadBtn.IsVisible = GetSelectedCore() is { DownloadUrl: not null };
        fallbackCard.IsVisible = true;
        statusText.Text = title;
    }

    private async Task StopSessionAsync(bool advanceGeneration = true)
    {
        if (advanceGeneration)
            Interlocked.Increment(ref sessionGeneration);
        uiTimer.Stop();
        var old = previewSession;
        previewSession = null;
        if (old is not null)
            await old.StopAsync();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var btn = MapKey(e.Key);
        if (btn == PreviewButtons.None) return;
        currentButtons |= btn;
        previewSession?.SetButtons(currentButtons);
        e.Handled = true;
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        var btn = MapKey(e.Key);
        if (btn == PreviewButtons.None) return;
        currentButtons &= ~btn;
        previewSession?.SetButtons(currentButtons);
        e.Handled = true;
    }

    private static PreviewButtons MapKey(Key key) => key switch
    {
        Key.Up => PreviewButtons.Up,
        Key.Down => PreviewButtons.Down,
        Key.Left => PreviewButtons.Left,
        Key.Right => PreviewButtons.Right,
        Key.Z or Key.J => PreviewButtons.B,
        Key.X or Key.K => PreviewButtons.A,
        Key.A or Key.Q => PreviewButtons.L,
        Key.S or Key.E => PreviewButtons.R,
        Key.Enter => PreviewButtons.Start,
        Key.RightShift or Key.Back => PreviewButtons.Select,
        _ => PreviewButtons.None,
    };

    private static string T(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string Tf(string key, string fallback, params object[] args) => LocalizedText.Tf("client", key, fallback, args);
}
