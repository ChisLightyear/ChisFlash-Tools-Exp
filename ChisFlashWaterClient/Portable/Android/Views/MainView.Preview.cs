using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ChisFlash.Preview;
using ChisFlash.Preview.Distribution;
using ChisFlash.Preview.Runtime;
using ChisFlashWaterClient.AndroidApp.Services;
using ChisFlashWaterClient.Services;
using SkiaSharp;

using AvImage = Avalonia.Controls.Image;
using AvButton = Avalonia.Controls.Button;
using AvOrientation = Avalonia.Layout.Orientation;
using AvColor = Avalonia.Media.Color;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private PreviewSession? activePreviewSession;
    private DispatcherTimer? previewFrameTimer;
    private WriteableBitmap? previewWriteableBitmap;
    private Avalonia.Media.Imaging.Bitmap? previewStaticBitmap;
    private byte[] previewFrameBuffer = [];
    private PreviewButtons previewButtons;
    private CancellationTokenSource? previewDownloadCts;
    private int previewSessionGeneration;
    private int previewModalGeneration;
    private Task pendingPreviewStopTask = Task.CompletedTask;
    private bool previewModalOpen;
    private Func<Android.Net.Uri, Task>? previewCorePickedCallback;
    private Func<Android.Net.Uri, Task>? previewCustomMenuPickedCallback;
    private Action? previewCustomMenuCanceledCallback;

    private async Task HandlePreviewCorePickedAsync(Android.Net.Uri uri)
    {
        if (previewCorePickedCallback is { } cb)
            await cb(uri);
    }

    private async Task HandlePreviewCustomMenuPickedAsync(Android.Net.Uri uri)
    {
        if (previewCustomMenuPickedCallback is { } cb)
            await cb(uri);
    }

    private void OnPreviewCustomMenuCanceled()
    {
        previewCustomMenuCanceledCallback?.Invoke();
    }

    private CoreInstaller CreateAndroidCoreInstaller()
    {
        string baseDir = App.Activity?.FilesDir?.AbsolutePath
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string managed = Path.Combine(baseDir, "Cores");
        return new CoreInstaller(managedCoresRoot: managed, manualCoresRoot: Path.Combine(baseDir, "ManualCores"));
    }

    private static byte[] EncodeBgraFrameToPng(PreviewVideoFrame frame)
    {
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var data = SKData.CreateCopy(frame.BgraPixels);
        using var img = SKImage.FromPixels(info, data, frame.Width * 4)
            ?? throw new InvalidOperationException("Failed to encode preview frame.");
        using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private Task StopActivePreviewAsync(bool cancelDownload = true, bool advanceGeneration = true)
    {
        if (advanceGeneration)
            Interlocked.Increment(ref previewSessionGeneration);
        if (cancelDownload)
        {
            try { previewDownloadCts?.Cancel(); } catch { }
        }

        // 在 UI 线程同步快照并清空当前资源，避免旧异步停止任务误释放新会话的位图或计时器
        var oldTimer = previewFrameTimer;
        previewFrameTimer = null;
        oldTimer?.Stop();

        var oldSession = activePreviewSession;
        activePreviewSession = null;

        var oldWriteable = previewWriteableBitmap;
        previewWriteableBitmap = null;
        var oldStatic = previewStaticBitmap;
        previewStaticBitmap = null;
        previewButtons = PreviewButtons.None;

        oldWriteable?.Dispose();
        oldStatic?.Dispose();

        var priorStop = pendingPreviewStopTask;
        Task stopTask = StopSessionsSeriallyAsync(priorStop, oldSession);
        pendingPreviewStopTask = stopTask;
        return stopTask;

        static async Task StopSessionsSeriallyAsync(Task previous, PreviewSession? session)
        {
            try { await previous.ConfigureAwait(false); } catch { }
            if (session is not null)
            {
                try { await session.StopAsync().ConfigureAwait(false); } catch { }
            }
        }
    }

    private void OpenEmulatorPreviewModal(bool preferSelectedGame = false)
    {
        if (busy) return;
        int idx = selectedRowIndex >= 0 ? selectedRowIndex : 0;
        if (!session.CanLaunchEmulatorPreview(idx, preferSelectedGame))
        {
            AddLog(LocalizedText.T("client", "preview_unavailable_hint", "No offline menu or local ROM is available to preview."));
            return;
        }

        var registry = new PreviewCoreRegistry(CreateAndroidCoreInstaller(), AppConfigService.LoadPreviewMirrorUrl);
        PreviewCartridgeImage? image = null;
        List<PreviewCoreDescriptor> cores = [];
        IReadOnlyList<GbaMenuCatalogEntry> gbaMenus = [];
        bool updatingCores = false;
        bool updatingMenuList = false;
        int lastMenuIdx = -1;
        previewModalOpen = true;
        int modalGen = Interlocked.Increment(ref previewModalGeneration);
        int sessionGen = Interlocked.Increment(ref previewSessionGeneration);
        bool IsCurrentModal() => previewModalOpen && modalGen == Volatile.Read(ref previewModalGeneration);

        var screen = new AvImage { Stretch = Stretch.Uniform, Height = 220 };
        RenderOptions.SetBitmapInterpolationMode(screen, BitmapInterpolationMode.None);
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = LocalizedText.T("client", "preview_building", "Preparing offline preview image…"),
        };
        var corePicker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
        var menuPicker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = false };
        var downloadBtn = new AvButton { Content = LocalizedText.T("client", "preview_download_core", "Download Core"), IsEnabled = false };
        var importCoreBtn = new AvButton { Content = LocalizedText.T("client", "preview_import_core", "Import Core…") };
        var pauseBtn = new AvButton { Content = LocalizedText.T("client", "preview_pause", "Pause"), IsEnabled = false };
        var resetBtn = new AvButton { Content = LocalizedText.T("client", "preview_reset", "Reset"), IsEnabled = false };
        var snapshotBtn = new AvButton { Content = LocalizedText.T("client", "preview_snapshot", "Snapshot"), IsEnabled = false };
        var setCoverBtn = new AvButton { Content = LocalizedText.T("client", "preview_set_as_cover", "Set as Cover"), IsVisible = false, IsEnabled = false };
        var updateCoversBtn = new AvButton { Content = LocalizedText.T("client", "preview_update_covers", "Update Covers…"), IsVisible = false, IsEnabled = false };
        var muteBtn = new ToggleSwitch
        {
            OffContent = LocalizedText.T("client", "preview_sound_on", "Sound"),
            OnContent = LocalizedText.T("client", "preview_sound_muted", "Muted"),
            IsChecked = AppConfigService.LoadPreviewMuted(),
        };

        void SetLiveControlsEnabled(bool enabled)
        {
            pauseBtn.IsEnabled = enabled;
            resetBtn.IsEnabled = enabled;
            snapshotBtn.IsEnabled = enabled;
            setCoverBtn.IsEnabled = enabled && setCoverBtn.IsVisible;
            if (!enabled)
                pauseBtn.Content = LocalizedText.T("client", "preview_pause", "Pause");
        }

        void UpdateCoverButtonsState()
        {
            bool isGba = image is { Platform: PreviewPlatform.Gba };
            bool isVirtual = image is { IsVirtualMenuPreview: true };
            bool canCovers = isGba && session.CanBatchMatchCovers;
            updateCoversBtn.IsVisible = canCovers && isVirtual;
            updateCoversBtn.IsEnabled = updateCoversBtn.IsVisible && session.GameCount > 0;
            setCoverBtn.IsVisible = canCovers && !isVirtual && idx >= 0 && idx < session.GameCount && session.CanEditCover(idx);
            setCoverBtn.IsEnabled = setCoverBtn.IsVisible && activePreviewSession is not null;
        }

        void RefreshMenuPicker()
        {
            bool show = image is { IsVirtualMenuPreview: true } && session.CanHaveMenu;
            menuPicker.IsVisible = show;
            if (!show) return;
            updatingMenuList = true;
            try
            {
                if (!session.IsFixed && !session.IsGb)
                    gbaMenus = session.AvailableGbaMenus();
                var (items, selected) = session.BuildPreviewMenuChoices();
                menuPicker.ItemsSource = items.Select(i => i.Label).ToArray();
                menuPicker.SelectedIndex = selected;
                lastMenuIdx = selected;
            }
            finally { updatingMenuList = false; }
        }

        void ShowStaticFallback(string message)
        {
            status.Text = message;
            SetLiveControlsEnabled(false);
            previewStaticBitmap?.Dispose();
            previewStaticBitmap = null;
            try
            {
                if (session.PreviewPng(idx) is { } png)
                {
                    using var ms = new MemoryStream(png);
                    previewStaticBitmap = new Avalonia.Media.Imaging.Bitmap(ms);
                    screen.Source = previewStaticBitmap;
                }
            }
            catch { }
        }

        async Task StartCoreAsync(PreviewCoreDescriptor descriptor)
        {
            if (!IsCurrentModal() || image is null) return;
            int gen = Interlocked.Increment(ref previewSessionGeneration);
            await StopActivePreviewAsync(cancelDownload: false, advanceGeneration: false);
            if (!IsCurrentModal() || gen != Volatile.Read(ref previewSessionGeneration)) return;

            PreviewSession? pending = null;
            try
            {
                var sink = new AndroidPreviewAudioSink { Muted = muteBtn.IsChecked == true };
                var core = registry.CreateCore(descriptor);
                pending = new PreviewSession(core, sink);
                pending.Faulted += ex => Dispatcher.UIThread.Post(() =>
                {
                    if (IsCurrentModal() && gen == Volatile.Read(ref previewSessionGeneration))
                        ShowStaticFallback(LocalizedText.Tf("client", "preview_android_fallback", "Live core unavailable ({0}). Showing static preview.", ex.Message));
                });

                var imgToRun = image;
                var sessionToRun = pending;
                await Task.Run(() => sessionToRun.Start(imgToRun));

                if (!IsCurrentModal() || gen != Volatile.Read(ref previewSessionGeneration))
                {
                    await sessionToRun.StopAsync();
                    pending = null;
                    return;
                }

                previewStaticBitmap?.Dispose();
                previewStaticBitmap = null;
                activePreviewSession = sessionToRun;
                pending = null;
                SetLiveControlsEnabled(true);
                UpdateCoverButtonsState();
                status.Text = $"{descriptor.DisplayName} · {sessionToRun.AvInfo.BaseWidth}×{sessionToRun.AvInfo.BaseHeight} · {sink.StatusNote}";
                previewFrameTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                previewFrameTimer.Tick += (_, _) =>
                {
                    if (!IsCurrentModal()) return;
                    var s = activePreviewSession;
                    if (s is null || !s.TryCopyLatestFrame(ref previewFrameBuffer, out int w, out int h)) return;
                    if (previewWriteableBitmap is null || previewWriteableBitmap.PixelSize.Width != w || previewWriteableBitmap.PixelSize.Height != h)
                    {
                        previewWriteableBitmap?.Dispose();
                        previewWriteableBitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                        screen.Source = previewWriteableBitmap;
                    }
                    using var fb = previewWriteableBitmap.Lock();
                    int srcRow = w * 4;
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(previewFrameBuffer, y * srcRow, fb.Address + y * fb.RowBytes, srcRow);
                    screen.InvalidateVisual();
                };
                previewFrameTimer.Start();
            }
            catch (Exception ex)
            {
                if (pending is not null)
                {
                    try { await pending.StopAsync(); } catch { }
                }
                if (IsCurrentModal() && gen == Volatile.Read(ref previewSessionGeneration))
                    ShowStaticFallback(LocalizedText.Tf("client", "preview_android_fallback", "Live core unavailable ({0}). Showing static preview.", ex.Message));
            }
        }

        void RefreshCorePicker(PreviewPlatform platform, string? selectId = null)
        {
            updatingCores = true;
            try
            {
                cores = registry.DiscoverCores(platform).ToList();
                string? targetId = selectId ?? AppConfigService.LoadPreviewCoreId(platform != PreviewPlatform.Gba);
                var preferred = registry.ResolvePreferredCore(platform, targetId);
                corePicker.ItemsSource = cores.Select(c =>
                    c.IsInstalled ? $"{c.DisplayName} ✓" : $"{c.DisplayName} ({LocalizedText.T("client", "preview_not_installed", "Not downloaded")})").ToArray();
                int foundIdx = preferred is null ? -1 : cores.FindIndex(c => c.Id == preferred.Id && c.LibraryPath == preferred.LibraryPath);
                corePicker.SelectedIndex = foundIdx >= 0 ? foundIdx : (cores.Count > 0 ? 0 : -1);
                corePicker.IsEnabled = cores.Count > 0;
                if (corePicker.SelectedIndex >= 0 && corePicker.SelectedIndex < cores.Count)
                {
                    var selectedCore = cores[corePicker.SelectedIndex];
                    downloadBtn.IsEnabled = !string.IsNullOrWhiteSpace(selectedCore.DownloadUrl);
                    downloadBtn.Content = selectedCore.IsInstalled
                        ? LocalizedText.T("client", "preview_update_core", "Update Core")
                        : LocalizedText.T("client", "preview_download_core", "Download Core");
                }
                else
                {
                    downloadBtn.IsEnabled = false;
                    downloadBtn.Content = LocalizedText.T("client", "preview_download_core", "Download Core");
                }
            }
            finally { updatingCores = false; }
        }

        async Task RebuildAndReloadAsync()
        {
            if (!IsCurrentModal()) return;
            await StopActivePreviewAsync(cancelDownload: false);
            if (!IsCurrentModal()) return;
            int reloadGen = Volatile.Read(ref previewSessionGeneration);
            status.Text = LocalizedText.T("client", "preview_building", "Preparing offline preview image…");
            var built = await Task.Run(() => session.BuildPreviewCartridgeImage(idx, preferSelectedGame));
            if (!IsCurrentModal() || reloadGen != Volatile.Read(ref previewSessionGeneration)) return;
            image = built;
            ModalTitle.Text = $"{LocalizedText.T("client", "preview_title", "Emulator Preview")} · {built.Title}";
            InvalidateWorkspaceMutation();
            RenderQueue();
            RefreshSaveGameList();
            RefreshMenuPicker();
            UpdateCoverButtonsState();
            if (!string.IsNullOrWhiteSpace(built.Notice))
                status.Text = built.Notice;
            RefreshCorePicker(built.Platform);
            if (corePicker.SelectedIndex >= 0 && cores[corePicker.SelectedIndex].IsInstalled)
                await StartCoreAsync(cores[corePicker.SelectedIndex]);
            else
            {
                string missingName = corePicker.SelectedIndex >= 0 && corePicker.SelectedIndex < cores.Count
                    ? cores[corePicker.SelectedIndex].DisplayName
                    : "libretro";
                ShowStaticFallback(LocalizedText.Tf("client", "preview_core_missing_body",
                    "Click \"Download Core\" to install {0} (~1 MB), or import your own libretro core. Showing static preview.", missingName));
            }
        }

        AvButton PadButton(string label, PreviewButtons flag)
        {
            var btn = new AvButton { Content = label, MinWidth = 44, MinHeight = 36, Padding = new Thickness(6, 2) };
            btn.AddHandler(InputElement.PointerPressedEvent, (_, _) =>
            {
                previewButtons |= flag;
                activePreviewSession?.SetButtons(previewButtons);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            btn.AddHandler(InputElement.PointerReleasedEvent, (_, _) =>
            {
                previewButtons &= ~flag;
                activePreviewSession?.SetButtons(previewButtons);
            }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            btn.PointerCaptureLost += (_, _) =>
            {
                previewButtons &= ~flag;
                activePreviewSession?.SetButtons(previewButtons);
            };
            return btn;
        }

        void ClosePreviewModal()
        {
            previewModalOpen = false;
            Interlocked.Increment(ref previewModalGeneration);
            previewCorePickedCallback = null;
            previewCustomMenuPickedCallback = null;
            previewCustomMenuCanceledCallback = null;
            _ = StopActivePreviewAsync();
        }

        previewCorePickedCallback = async uri =>
        {
            if (App.Activity is not { } act || !IsCurrentModal()) return;
            string displayName = act.GetDisplayName(uri);
            if (string.IsNullOrWhiteSpace(displayName)) displayName = "core.so";
            string stagedPath = "";
            try
            {
                stagedPath = await act.CopyUriToCacheAsync(uri, displayName, "cores_stage");
                if (!IsCurrentModal()) return;
                await StopActivePreviewAsync(cancelDownload: false);
                if (!IsCurrentModal()) return;
                var res = await Task.Run(() => registry.Installer.ImportLocalCore(stagedPath));
                if (!IsCurrentModal()) return;
                if (!res.Succeeded || string.IsNullOrWhiteSpace(res.LibraryPath))
                {
                    status.Text = res.ErrorMessage ?? LocalizedText.T("client", "preview_import_failed", "Core import failed.");
                    return;
                }
                string importedId = CoreCatalog.InferCoreIdFromFileName(res.LibraryPath);
                if (image is not null)
                {
                    AppConfigService.SavePreviewCoreId(image.Platform != PreviewPlatform.Gba, importedId);
                    RefreshCorePicker(image.Platform, importedId);
                    if (corePicker.SelectedIndex >= 0 && cores[corePicker.SelectedIndex].IsInstalled)
                        await StartCoreAsync(cores[corePicker.SelectedIndex]);
                }
                AddLog($"Imported local core: {importedId}");
            }
            catch (Exception ex)
            {
                if (IsCurrentModal()) status.Text = ex.Message;
            }
            finally
            {
                try { if (!string.IsNullOrWhiteSpace(stagedPath) && File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
            }
        };

        previewCustomMenuPickedCallback = async uri =>
        {
            if (App.Activity is not { } act || !IsCurrentModal()) return;
            try
            {
                string displayName = act.GetDisplayName(uri);
                string ext = Path.GetExtension(displayName);
                if (string.IsNullOrWhiteSpace(ext)) ext = session.IsFixed ? ".gb" : ".gba";
                string staged = await act.CopyUriToCacheAsync(uri, $"preview_menu_{DateTime.UtcNow.Ticks}{ext}", "menus");
                if (!IsCurrentModal()) return;
                activeWorkspacePaths.Add(staged);
                await Task.Run(() => session.ChooseMenu(session.IsFixed ? 0 : 3, staged));
                if (!IsCurrentModal()) return;
                await RebuildAndReloadAsync();
            }
            catch (Exception ex)
            {
                if (IsCurrentModal()) status.Text = ex.Message;
            }
        };

        previewCustomMenuCanceledCallback = () =>
        {
            if (!IsCurrentModal()) return;
            updatingMenuList = true;
            try { menuPicker.SelectedIndex = lastMenuIdx; }
            finally { updatingMenuList = false; }
        };

        ShowModalWithCancel(
            LocalizedText.T("client", "preview_title", "Emulator Preview"),
            body =>
            {
                body.Children.Add(corePicker);
                body.Children.Add(menuPicker);
                body.Children.Add(new WrapPanel
                {
                    Orientation = AvOrientation.Horizontal,
                    Children =
                    {
                        WrapBtn(downloadBtn),
                        WrapBtn(importCoreBtn),
                        WrapBtn(pauseBtn),
                        WrapBtn(resetBtn),
                        WrapBtn(snapshotBtn),
                        WrapBtn(setCoverBtn),
                        WrapBtn(updateCoversBtn),
                        muteBtn,
                    },
                });
                body.Children.Add(new Border
                {
                    Background = new SolidColorBrush(AvColor.FromRgb(16, 18, 24)),
                    CornerRadius = new CornerRadius(8),
                    Child = screen,
                });
                body.Children.Add(new WrapPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        PadButton("↑", PreviewButtons.Up),
                        PadButton("↓", PreviewButtons.Down),
                        PadButton("←", PreviewButtons.Left),
                        PadButton("→", PreviewButtons.Right),
                        PadButton("B", PreviewButtons.B),
                        PadButton("A", PreviewButtons.A),
                        PadButton("L", PreviewButtons.L),
                        PadButton("R", PreviewButtons.R),
                        PadButton("SEL", PreviewButtons.Select),
                        PadButton("STA", PreviewButtons.Start),
                    },
                });
                body.Children.Add(status);

                muteBtn.IsCheckedChanged += (_, _) =>
                {
                    bool muted = muteBtn.IsChecked == true;
                    AppConfigService.SavePreviewMuted(muted);
                    if (activePreviewSession is not null) activePreviewSession.Muted = muted;
                };
                pauseBtn.Click += (_, _) =>
                {
                    var s = activePreviewSession;
                    if (s is null) return;
                    bool next = !s.IsPaused;
                    s.SetPaused(next);
                    pauseBtn.Content = next
                        ? LocalizedText.T("client", "preview_resume", "Resume")
                        : LocalizedText.T("client", "preview_pause", "Pause");
                };
                resetBtn.Click += (_, _) =>
                {
                    var s = activePreviewSession;
                    if (s is null) return;
                    s.SetPaused(false);
                    s.RequestReset();
                    pauseBtn.Content = LocalizedText.T("client", "preview_pause", "Pause");
                };
                snapshotBtn.Click += (_, _) =>
                {
                    var frame = activePreviewSession?.CaptureSnapshotFrame();
                    if (frame is null)
                    {
                        status.Text = LocalizedText.T("client", "preview_no_frame", "No frame available yet.");
                        return;
                    }
                    try
                    {
                        byte[] png = EncodeBgraFrameToPng(frame);
                        string baseName = SanitizeFileName(image?.Title ?? "preview");
                        string fname = $"{baseName}_preview.png";
                        RequestFileSave(fname, "image/png", png, fname);
                    }
                    catch (Exception ex) { status.Text = ex.Message; }
                };
                setCoverBtn.Click += (_, _) =>
                {
                    var frame = activePreviewSession?.CaptureSnapshotFrame();
                    if (frame is null || !session.CanBatchMatchCovers || !session.CanEditCover(idx)) return;
                    try
                    {
                        byte[] png = EncodeBgraFrameToPng(frame);
                        string baseDir = App.Activity?.FilesDir?.AbsolutePath
                            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        string coverDir = Path.Combine(baseDir, "PreviewCovers");
                        Directory.CreateDirectory(coverDir);
                        string code = SanitizeFileName(session.GetGbaGameCode(idx));
                        if (string.IsNullOrWhiteSpace(code)) code = $"slot{idx + 1}";
                        string coverPath = Path.Combine(coverDir, $"{code}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                        File.WriteAllBytes(coverPath, png);
                        session.SetCover(idx, coverPath);
                        activeWorkspacePaths.Add(coverPath);
                        RenderQueue();
                        status.Text = LocalizedText.T("client", "preview_frame_set_as_cover", "Current frame saved as cover.");
                        AddLog(status.Text);
                    }
                    catch (Exception ex) { status.Text = ex.Message; }
                };
                updateCoversBtn.Click += (_, _) =>
                {
                    ClosePreviewModal();
                    CloseModal();
                    OpenCoverManagerModal(onClosed: () => OpenEmulatorPreviewModal(preferSelectedGame));
                };
                importCoreBtn.Click += (_, _) =>
                    App.Activity?.OpenDocumentPicker(MainActivity.RequestPreviewCoreCode, "*/*");
                menuPicker.SelectionChanged += async (_, _) =>
                {
                    if (updatingMenuList || image is null || menuPicker.SelectedIndex < 0 || menuPicker.SelectedIndex == lastMenuIdx) return;
                    if (session.HeadAtRisk)
                    {
                        status.Text = LocalizedText.T("client", "desk_head_title", "Installed single game");
                        updatingMenuList = true;
                        try { menuPicker.SelectedIndex = lastMenuIdx; }
                        finally { updatingMenuList = false; }
                        return;
                    }
                    int picked = menuPicker.SelectedIndex;
                    try
                    {
                        if (session.IsFixed)
                        {
                            if (picked == 0) return;
                            App.Activity?.OpenDocumentPicker(MainActivity.RequestPreviewCustomMenuCode, "*/*");
                            return;
                        }
                        if (session.IsGb)
                        {
                            lastMenuIdx = picked;
                            await Task.Run(() => session.ChooseMenu(picked, null));
                            await RebuildAndReloadAsync();
                            return;
                        }
                        if (picked >= gbaMenus.Count)
                        {
                            App.Activity?.OpenDocumentPicker(MainActivity.RequestPreviewCustomMenuCode, "*/*");
                            return;
                        }
                        lastMenuIdx = picked;
                        await Task.Run(() => session.ChooseGbaMenu(gbaMenus[picked]));
                        await RebuildAndReloadAsync();
                    }
                    catch (Exception ex)
                    {
                        status.Text = ex.Message;
                        updatingMenuList = true;
                        try { menuPicker.SelectedIndex = lastMenuIdx; }
                        finally { updatingMenuList = false; }
                    }
                };
                corePicker.SelectionChanged += async (_, _) =>
                {
                    if (updatingCores || image is null || corePicker.SelectedIndex < 0 || corePicker.SelectedIndex >= cores.Count) return;
                    try
                    {
                        var chosen = cores[corePicker.SelectedIndex];
                        AppConfigService.SavePreviewCoreId(image.Platform != PreviewPlatform.Gba, chosen.Id);
                        downloadBtn.IsEnabled = !string.IsNullOrWhiteSpace(chosen.DownloadUrl);
                        downloadBtn.Content = chosen.IsInstalled
                            ? LocalizedText.T("client", "preview_update_core", "Update Core")
                            : LocalizedText.T("client", "preview_download_core", "Download Core");
                        if (chosen.IsInstalled)
                            await StartCoreAsync(chosen);
                        else
                        {
                            await StopActivePreviewAsync(cancelDownload: false);
                            ShowStaticFallback(LocalizedText.Tf("client", "preview_core_missing_body",
                                "Click \"Download Core\" to install {0} (~1 MB), or import your own libretro core. Showing static preview.", chosen.DisplayName));
                        }
                    }
                    catch (Exception ex) { status.Text = ex.Message; }
                };
                downloadBtn.Click += async (_, _) =>
                {
                    if (image is null || corePicker.SelectedIndex < 0 || corePicker.SelectedIndex >= cores.Count) return;
                    var target = cores[corePicker.SelectedIndex];
                    downloadBtn.IsEnabled = false;
                    importCoreBtn.IsEnabled = false;
                    corePicker.IsEnabled = false;
                    menuPicker.IsEnabled = false;
                    await StopActivePreviewAsync(cancelDownload: false);
                    using var localCts = new CancellationTokenSource();
                    previewDownloadCts = localCts;
                    try
                    {
                        status.Text = LocalizedText.Tf("client", "preview_downloading_unknown", "Downloading {0}…", target.DisplayName);
                        var progress = new Progress<PreviewCoreInstallProgress>(p =>
                        {
                            if (!IsCurrentModal()) return;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!IsCurrentModal()) return;
                                if (p.Stage == "extracting")
                                {
                                    status.Text = LocalizedText.Tf("client", "preview_extracting",
                                        "Extracting and verifying {0}…", target.DisplayName);
                                }
                                else if (p.TotalBytes is > 0)
                                {
                                    double ratio = Math.Clamp((double)p.BytesReceived / p.TotalBytes.Value, 0d, 1d);
                                    status.Text = LocalizedText.Tf("client", "preview_downloading",
                                        "Downloading {0}… {1:P0}", target.DisplayName, ratio);
                                }
                                else
                                {
                                    status.Text = LocalizedText.Tf("client", "preview_downloading_unknown", "Downloading {0}…", target.DisplayName);
                                }
                            });
                        });
                        var res = await registry.Installer.DownloadAndInstallAsync(
                            target,
                            AppConfigService.LoadPreviewMirrorUrl(),
                            progress,
                            localCts.Token);
                        if (!IsCurrentModal()) return;
                        if (!res.Succeeded)
                        {
                            status.Text = res.ErrorMessage ?? LocalizedText.T("client", "preview_download_failed", "Core download failed.");
                            return;
                        }
                        RefreshCorePicker(image.Platform, target.Id);
                        if (corePicker.SelectedIndex >= 0 && cores[corePicker.SelectedIndex].IsInstalled)
                            await StartCoreAsync(cores[corePicker.SelectedIndex]);
                    }
                    catch (Exception ex)
                    {
                        if (IsCurrentModal()) status.Text = ex.Message;
                    }
                    finally
                    {
                        if (ReferenceEquals(previewDownloadCts, localCts))
                            previewDownloadCts = null;
                        importCoreBtn.IsEnabled = true;
                        corePicker.IsEnabled = cores.Count > 0;
                        menuPicker.IsEnabled = true;
                        downloadBtn.IsEnabled = corePicker.SelectedIndex >= 0 && corePicker.SelectedIndex < cores.Count &&
                                                !string.IsNullOrWhiteSpace(cores[corePicker.SelectedIndex].DownloadUrl);
                    }
                };

                _ = Task.Run(async () =>
                {
                    try
                    {
                        var built = session.BuildPreviewCartridgeImage(idx, preferSelectedGame);
                        await Dispatcher.UIThread.InvokeAsync(async () =>
                        {
                            if (!IsCurrentModal() || sessionGen != Volatile.Read(ref previewSessionGeneration)) return;
                            image = built;
                            ModalTitle.Text = $"{LocalizedText.T("client", "preview_title", "Emulator Preview")} · {built.Title}";
                            if (!string.IsNullOrWhiteSpace(built.Notice))
                                status.Text = built.Notice;
                            RefreshMenuPicker();
                            UpdateCoverButtonsState();
                            RefreshCorePicker(built.Platform);
                            if (corePicker.SelectedIndex >= 0 && cores[corePicker.SelectedIndex].IsInstalled)
                                await StartCoreAsync(cores[corePicker.SelectedIndex]);
                            else
                            {
                                string name = corePicker.SelectedIndex >= 0 ? cores[corePicker.SelectedIndex].DisplayName : "libretro";
                                ShowStaticFallback(LocalizedText.Tf(
                                    "client",
                                    "preview_core_missing_body",
                                    "Click \"Download Core\" to install {0} (~1 MB), or import your own libretro core. Showing static preview in the meantime.",
                                    name));
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (IsCurrentModal()) ShowStaticFallback(ex.Message);
                        });
                    }
                });
            },
            onCancel: ClosePreviewModal,
            (TM("btn_close", "Close"), "", () => { ClosePreviewModal(); CloseModal(); }));

        static Control WrapBtn(AvButton b)
        {
            b.Margin = new Thickness(0, 0, 6, 4);
            b.Padding = new Thickness(8, 4);
            return b;
        }
    }
}
