using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SkiaSharp;
using static ChisFlashWaterClient.CameraText;

namespace ChisFlashWaterClient.Desktop;

using Image = Avalonia.Controls.Image;
using Bitmap = Avalonia.Media.Imaging.Bitmap;

internal sealed class PocketCameraDialog : Window
{
    private readonly Form1 session;
    private readonly TabControl tabs = new();
    private readonly TabItem album = new() { Header = Get("album") };
    private readonly TabItem live = new() { Header = Get("live") };
    private readonly WrapPanel thumbnails = new();
    private readonly Dictionary<int, Button> buttons = [];
    private readonly List<Bitmap> smallImages = [];
    private readonly Image preview = PixelImage(), finder = PixelImage();
    private readonly TextBlock status = Label(), caption = Label(), count = Label(), exposure = Label(), hint = Label();
    private readonly ComboBox palette = new() { Width = 205, ItemsSource = Enumerable.Range(0, 6).Select(i => Get($"palette{i}")).ToArray(), SelectedIndex = 3 };
    private readonly ComboBox zoom = new() { Width = 78, ItemsSource = new[] { Get("zoom1"), Get("zoom2"), Get("zoom4") }, SelectedIndex = 2 };
    private readonly CheckBox deleted = new() { Content = Get("deleted"), IsChecked = true };
    private readonly CheckBox sharpen = new() { Content = Get("sharpen"), IsChecked = true };
    private readonly Slider brightness = Setting(10), contrast = Setting(8);
    private readonly Button read = Btn("read"), open = Btn("open"), save = Btn("save"), write = Btn("write");
    private readonly Button left = Btn("left"), right = Btn("right"), export = Btn("export"), all = Btn("all");
    private readonly Button import = Btn("import"), restore = Btn("restore"), once = Btn("once"), stream = Btn("start");
    private readonly Button framePng = Btn("framePng"), store = Btn("store");
    private readonly IBrush badgeFill, badgeInk;
    private byte[]? data, frame;
    private CameraPhoto[] photos = [];
    private CameraPhoto? selected;
    private int rotation, nextExposure = 0x1000;
    private bool dirty, busy, closing, supported, checkedDevice;
    private CancellationTokenSource? capture;
    private sealed record Settings(int Brightness, int Contrast, bool Sharpen);
    private volatile Settings settings = new(10, 8, true);

    internal PocketCameraDialog(Form1 session, Window owner)
    {
        this.session = session;
        Title = Get("title");
        Icon = owner.Icon;
        RequestedThemeVariant = owner.ActualThemeVariant;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 1120;
        Height = 800;
        MinWidth = 800;
        MinHeight = 580;
        IBrush Brush(string key) => owner.TryFindResource(key, owner.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Transparent;
        Border Panel(Control content) => new()
        {
            Background = Brush("PreviewPanel"), CornerRadius = new CornerRadius(8),
            BorderBrush = Brush("Rule"), BorderThickness = new Thickness(1), Child = content, ClipToBounds = true
        };

        badgeFill = Brush("PrimaryFill");
        badgeInk = Brush("PrimaryInk");
        count.Foreground = caption.Foreground = exposure.Foreground = Brush("AccentInk");
        count.FontWeight = caption.FontWeight = exposure.FontWeight = FontWeight.SemiBold;
        status.Foreground = Brush("Muted");
        status.TextWrapping = hint.TextWrapping = TextWrapping.Wrap;
        var toolbar = Flow(read, open, save, write, palette, deleted);
        var thumbnailsBox = Rows("Auto,*", count, new ScrollViewer { Content = thumbnails });
        var details = Rows("Auto,*,Auto", Row(caption, left, right, zoom),
            Panel(preview), Flow(export, all, import, restore));
        album.Content = Rows("Auto,*", toolbar, Columns("*,546", thumbnailsBox, details));
        var controls = new StackPanel { Spacing = 15, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(exposure);
        controls.Children.Add(ScaleControl("brightness", brightness));
        controls.Children.Add(ScaleControl("contrast", contrast));
        controls.Children.Add(sharpen);
        controls.Children.Add(Flow(once, stream));
        controls.Children.Add(Flow(framePng, store));
        controls.Children.Add(hint);
        live.Content = Columns("1.5*,*", Panel(finder), new ScrollViewer { Content = controls });
        tabs.ItemsSource = new[] { album, live };
        tabs.SelectedIndex = 0;
        Content = new Border { Padding = new Thickness(20, 8, 20, 14), Child = Rows("*,Auto", tabs, status) };
        open.Classes.Add("primary");
        write.Classes.Add("danger");
        once.Classes.Add("primary");
        status.Text = Get(session.CameraOnline ? "ready" : "offline");
        hint.Text = Get("requires");
        exposure.Text = Get("exposure") + " —";

        palette.SelectionChanged += (_, _) => { RefreshAlbum(); ShowFrame(); };
        zoom.SelectionChanged += (_, _) => ShowPhoto();
        deleted.IsCheckedChanged += (_, _) => RefreshAlbum();
        sharpen.IsCheckedChanged += (_, _) => UpdateSettings();
        left.Click += (_, _) => Rotate(270);
        right.Click += (_, _) => Rotate(90);
        Bind(open, OpenSave);
        Bind(save, SaveAlbum);
        Bind(read, ReadAlbum);
        Bind(write, WriteAlbum);
        Bind(export, () => Export(false));
        Bind(all, ExportAll);
        Bind(import, ImportImage);
        restore.Click += (_, _) =>
        {
            PocketCameraCodec.Restore(data!, selected!.Slot);
            Edited(selected.Slot);
        };
        Bind(once, () => Capture(false));
        stream.Click += async (_, _) =>
        {
            if (capture != null) capture.Cancel();
            else await Run(() => Capture(true));
        };
        Bind(framePng, () => Export(true));
        Bind(store, StoreFrame);
        tabs.SelectionChanged += async (sender, e) =>
        {
            if (e.Source != tabs || tabs.SelectedItem != live || checkedDevice || !session.CameraLk) return;
            await Run(CheckDevice);
        };
        Closing += async (_, e) =>
        {
            if (busy)
            {
                e.Cancel = true;
                closing = true;
                capture?.Cancel();
            }
            else if (dirty)
            {
                e.Cancel = true;
                closing = false;
                if (await Confirm(Get("discard")))
                {
                    dirty = false;
                    Close();
                }
            }
        };
        Closed += (_, _) =>
        {
            ClearThumbnails();
            Replace(preview, null);
            Replace(finder, null);
        };
        UpdateButtons();
    }

    private static Button Btn(string key) => new() { Content = Get(key), Padding = new Thickness(10, 0) };
    private static TextBlock Label() => new() { VerticalAlignment = VerticalAlignment.Center };
    private static StackPanel Row(params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static WrapPanel Flow(params Control[] children)
    {
        var panel = new WrapPanel();
        foreach (var child in children)
        {
            child.Margin = new Thickness(0, 0, 8, 4);
            panel.Children.Add(child);
        }
        return panel;
    }

    private static Grid Rows(string sizes, params Control[] children)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(sizes), RowSpacing = 10 };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetRow(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    private static Grid Columns(string sizes, Control a, Control b)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(sizes), ColumnSpacing = 18 };
        grid.Children.Add(a);
        Grid.SetColumn(b, 1);
        grid.Children.Add(b);
        return grid;
    }

    private static Slider Setting(int value) => new() { Minimum = 1, Maximum = 16, TickFrequency = 1, IsSnapToTickEnabled = true, Value = value };
    private Control ScaleControl(string key, Slider slider)
    {
        var label = Label();
        void Update()
        {
            label.Text = $"{Get(key)}   {(int)slider.Value} / 16";
            UpdateSettings();
        }
        slider.ValueChanged += (_, _) => Update();
        Update();
        return Rows("Auto,Auto", label, slider);
    }

    private void UpdateSettings() => settings = new((int)brightness.Value, (int)contrast.Value, sharpen.IsChecked == true);

    private static Image PixelImage()
    {
        var image = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
        return image;
    }

    private Bitmap BitmapFor(byte[] pixels, int angle = 0)
    {
        var bitmap = PocketCameraCodec.Render(pixels, palette.SelectedIndex, 1, angle);
        var result = new WriteableBitmap(new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = result.Lock();
        for (int y = 0; y < bitmap.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(bitmap.Bgra, y * bitmap.Width * 4,
                buffer.Address + y * buffer.RowBytes, bitmap.Width * 4);
        return result;
    }

    private static void Replace(Image target, Bitmap? bitmap, int scale = 1)
    {
        var old = target.Source;
        target.Source = bitmap;
        target.MaxWidth = (bitmap?.PixelSize.Width ?? 1) * scale;
        target.MaxHeight = (bitmap?.PixelSize.Height ?? 1) * scale;
        (old as IDisposable)?.Dispose();
    }

    private void ClearThumbnails()
    {
        thumbnails.Children.Clear();
        buttons.Clear();
        foreach (var image in smallImages) image.Dispose();
        smallImages.Clear();
    }

    private static string NameOf(CameraPhoto photo) => photo.Slot switch
    {
        30 => Get("face"), 31 => Get("last"), _ => $"{photo.Slot + 1:00}"
    };

    internal void LoadAlbum(byte[] saveData)
    {
        photos = PocketCameraCodec.Parse(saveData);
        data = saveData;
        dirty = false;
        rotation = 0;
        RefreshAlbum(photos[0].Slot);
        status.Text = Get("loaded");
    }

    private void Edited(int slot)
    {
        dirty = true;
        photos = PocketCameraCodec.Parse(data!);
        RefreshAlbum(slot);
        status.Text = Get("edited");
    }

    private void RefreshAlbum(int? slot = null)
    {
        ClearThumbnails();
        count.Text = $"{Get("album")}   {photos.Count(p => !p.Deleted && p.Slot < 30)} / 30";
        foreach (var photo in photos.Where(p => !p.Deleted || deleted.IsChecked == true))
        {
            var image = PixelImage();
            image.Source = BitmapFor(photo.Pixels);
            smallImages.Add((Bitmap)image.Source);
            image.Width = 84;
            image.Height = 74;
            var label = Label();
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.FontSize = 11;
            label.Text = NameOf(photo) + (photo.Empty && photo.Slot < 30 ? " · " + Get("empty") : "");
            var picture = new Grid { Children = { image } };
            if (photo.Deleted)
                picture.Children.Add(new Border
                {
                    Background = badgeFill, Padding = new Thickness(4, 1), CornerRadius = new CornerRadius(3),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock { Text = Get("removed"), Foreground = badgeInk, FontSize = 10 }
                });
            var tile = new Button
            {
                Content = new StackPanel { Spacing = 3, Children = { picture, label } },
                Width = 91, Height = 106, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(2)
            };
            tile.Click += (_, _) => { rotation = 0; Select(photo); };
            thumbnails.Children.Add(tile);
            buttons.Add(photo.Slot, tile);
        }
        int? target = slot ?? selected?.Slot;
        Select(photos.FirstOrDefault(p => p.Slot == target && buttons.ContainsKey(p.Slot)) ??
            photos.FirstOrDefault(p => buttons.ContainsKey(p.Slot)));
    }

    private void Select(CameraPhoto? photo)
    {
        selected = photo;
        foreach (var (slot, button) in buttons) button.Classes.Set("primary", slot == selected?.Slot);
        caption.Text = photo == null ? Get("preview") : NameOf(photo) + (photo.Deleted ? " · " + Get("removed") : "");
        ShowPhoto();
        UpdateButtons();
    }

    private void ShowPhoto() => Replace(preview, selected == null ? null : BitmapFor(selected.Pixels, rotation), 1 << zoom.SelectedIndex);
    private void ShowFrame() => Replace(finder, frame == null ? null : BitmapFor(frame), 4);
    private void Rotate(int delta)
    {
        rotation = (rotation + delta) % 360;
        ShowPhoto();
    }

    private void UpdateButtons()
    {
        album.IsEnabled = !busy || tabs.SelectedItem == album;
        live.IsEnabled = !busy || tabs.SelectedItem == live;
        open.IsEnabled = !busy;
        read.IsEnabled = !busy && session.CameraOnline;
        save.IsEnabled = !busy && data != null;
        write.IsEnabled = save.IsEnabled && session.CameraOnline;
        left.IsEnabled = right.IsEnabled = export.IsEnabled = all.IsEnabled = !busy && selected != null;
        import.IsEnabled = !busy && selected is { Slot: < 31 };
        restore.IsVisible = selected?.Deleted == true;
        restore.IsEnabled = !busy;
        thumbnails.IsEnabled = palette.IsEnabled = deleted.IsEnabled = zoom.IsEnabled = !busy;
        once.IsEnabled = !busy && supported;
        stream.IsEnabled = once.IsEnabled || capture != null;
        framePng.IsEnabled = store.IsEnabled = !busy && frame != null;
    }

    private void Bind(Button button, Func<Task> work) => button.Click += async (_, _) => await Run(work);

    private async Task Run(Func<Task> work)
    {
        if (busy) return;
        busy = true;
        UpdateButtons();
        try { await work(); }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            busy = false;
            UpdateButtons();
            if (closing) Close();
        }
    }

    private async Task<bool> Confirm(string text)
    {
        var yes = Btn("confirm");
        yes.Classes.Add("danger");
        var no = Btn("cancel");
        no.IsCancel = true;
        var dialog = new Window
        {
            Title = Title, Width = 430, CanResize = false, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, RequestedThemeVariant = ActualThemeVariant,
            Content = new Border { Padding = new Thickness(22), Child = Rows("Auto,Auto",
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Row(yes, no)) }
        };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task<string?> Pick(string key, params string[] patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Get(key), FileTypeFilter = [new FilePickerFileType(Get(key)) { Patterns = patterns }]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> Destination(string key, string name, params string[] extensions)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Get(key), SuggestedFileName = name + "." + extensions[0], DefaultExtension = extensions[0],
            ShowOverwritePrompt = true,
            FileTypeChoices = extensions.Select(ext => new FilePickerFileType(ext.ToUpperInvariant()) { Patterns = ["*." + ext] }).ToArray()
        });
        return file?.TryGetLocalPath();
    }

    private async Task OpenSave()
    {
        if (await Pick("open", "*.sav") is not { } path || dirty && !await Confirm(Get("discard"))) return;
        if (new FileInfo(path).Length != PocketCameraCodec.SaveSize) throw new InvalidDataException(Get("size"));
        LoadAlbum(await File.ReadAllBytesAsync(path));
    }

    private async Task SaveAlbum()
    {
        if (await Destination("save", "camera", "sav") is not { } path) return;
        await File.WriteAllBytesAsync(path, data!);
        dirty = false;
        status.Text = path;
    }

    private async Task ReadAlbum()
    {
        if (dirty && !await Confirm(Get("discard"))) return;
        status.Text = Get("reading");
        LoadAlbum(await Task.Run(() => session.TransferCameraSave()));
    }

    private async Task WriteAlbum()
    {
        if (!await Confirm(Get("overwrite"))) return;
        status.Text = Get("writing");
        byte[] snapshot = data!;
        await Task.Run(() => session.TransferCameraSave(snapshot));
        dirty = false;
        status.Text = Get("written");
    }

    private static string FileName(CameraPhoto photo) => photo.Slot switch
    {
        30 => "game-face", 31 => "last-seen", _ => $"photo-{photo.Slot + 1:00}"
    };

    private async Task Export(bool fromLive)
    {
        string? path = fromLive ? await Destination("framePng", "capture", "png")
            : await Destination("export", FileName(selected!), "png", "bmp");
        if (path == null) return;
        var bitmap = PocketCameraCodec.Render(fromLive ? frame! : selected!.Pixels, palette.SelectedIndex,
            fromLive ? 1 : 1 << zoom.SelectedIndex, fromLive ? 0 : rotation);
        await File.WriteAllBytesAsync(path, Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            ? bitmap.Bmp() : bitmap.Png());
        status.Text = path;
    }

    private async Task ExportAll()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Get("all") });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        var items = photos.Where(p => buttons.ContainsKey(p.Slot)).Select(p =>
            (p.Pixels, Path: Path.Combine(folder, FileName(p) + ".png"))).ToArray();
        if (items.Any(i => File.Exists(i.Path)) && !await Confirm(Get("replaceFiles"))) return;
        int colors = palette.SelectedIndex, scale = 1 << zoom.SelectedIndex;
        await Task.Run(() =>
        {
            foreach (var item in items)
                File.WriteAllBytes(item.Path, PocketCameraCodec.Render(item.Pixels, colors, scale, rotation).Png());
        });
        status.Text = folder;
    }

    // 使用 Avalonia 已依赖的 Skia 解码，按中心裁切后在白色背景上合成透明像素。
    internal static byte[] Luminance(string path)
    {
        using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException(Get("image"));
        using var target = new SKBitmap(128, 112);
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);
        float scale = Math.Max(128f / source.Width, 112f / source.Height);
        float w = source.Width * scale, h = source.Height * scale;
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(source, SKRect.Create((128 - w) / 2, (112 - h) / 2, w, h), paint);
        return target.Pixels.Select(c => (byte)((299 * c.Red + 587 * c.Green + 114 * c.Blue + 500) / 1000)).ToArray();
    }

    private async Task ImportImage()
    {
        if (await Pick("import", "*.png", "*.jpg", "*.jpeg", "*.bmp") is not { } path) return;
        int slot = selected!.Slot;
        byte[] luminance = await Task.Run(() => Luminance(path));
        PocketCameraCodec.Import(data!, slot, luminance);
        rotation = 0;
        Edited(slot);
    }

    private async Task StoreFrame()
    {
        if (data == null)
        {
            status.Text = Get("loadFirst");
            tabs.SelectedItem = album;
            return;
        }
        var target = photos.FirstOrDefault(p => p.Deleted) ?? selected!;
        if (target.Slot >= 30)
        {
            status.Text = Get("choose");
            tabs.SelectedItem = album;
            return;
        }
        if (!await Confirm(string.Format(Get("target"), NameOf(target)))) return;
        // 真机相册只保留传感器的第 8 至 119 行，直接复制索引，避免二次抖动。
        PocketCameraCodec.Store(data, target.Slot, frame.AsSpan(8 * 128, 112 * 128));
        rotation = 0;
        Edited(target.Slot);
        tabs.SelectedItem = album;
    }

    private async Task CheckDevice()
    {
        hint.Text = Get("checking");
        try
        {
            await Task.Run(() =>
            {
                using var device = session.OpenCameraCaptureSession();
                _ = WaterPocketCameraSensorBus.Create(device);
            });
            checkedDevice = supported = true;
            hint.Text = Get("liveHint");
        }
        catch
        {
            hint.Text = Get("requires");
            throw;
        }
    }

    private async Task Capture(bool continuous)
    {
        using var stop = new CancellationTokenSource();
        if (continuous)
        {
            capture = stop;
            stream.Content = Get("stop");
            UpdateButtons();
        }
        status.Text = Get("capturing");
        try
        {
            // 工作线程独占协议及串口。取消只在帧边界生效，释放完成后才允许下一次操作或关窗。
            await Task.Run(async () =>
            {
                using var device = session.OpenCameraCaptureSession();
                using var camera = new PocketCameraCaptureSession(WaterPocketCameraSensorBus.Create(device), nextExposure);
                while (!stop.IsCancellationRequested)
                {
                    var options = settings;
                    var pixels = camera.CaptureFrame(options.Brightness, options.Contrast, options.Sharpen);
                    nextExposure = camera.Exposure;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        frame = pixels;
                        ShowFrame();
                        exposure.Text = $"{Get("exposure")}   0x{camera.UsedExposure:X4}  ·  {camera.UsedExposure}";
                    });
                    if (!continuous) break;
                }
            });
            status.Text = Get("captured");
        }
        catch
        {
            checkedDevice = supported = false;
            hint.Text = Get("requires");
            throw;
        }
        finally
        {
            capture = null;
            stream.Content = Get("start");
        }
    }
}
