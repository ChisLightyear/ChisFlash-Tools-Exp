using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;

using AvBitmap = Avalonia.Media.Imaging.Bitmap;
using AvButton = Avalonia.Controls.Button;
using AvColor = Avalonia.Media.Color;
using AvImage = Avalonia.Controls.Image;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private byte[]? camData;
    private byte[]? camLiveFrame;
    private CameraPhoto[] camPhotos = [];
    private CameraPhoto? camSelected;
    private int camRotation;
    private int camNextExposure = 0x1000;
    private bool camDirty;
    private readonly List<AvBitmap> camThumbBitmaps = [];

    private void InitCamera()
    {
        CamPalettePicker.ItemsSource = Enumerable.Range(0, 6).Select(i => CameraText.Get($"palette{i}")).ToArray();
        CamPalettePicker.SelectedIndex = 3;
    }

    private void WireCameraEvents()
    {
        BtnCamRead.Click += async (_, _) => await RunSafe(ReadCameraAlbumAsync);
        BtnCamOpenSav.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestCameraSaveOpenCode, "*/*");
        BtnCamSaveSav.Click += (_, _) => SaveCameraSav();
        BtnCamWrite.Click += async (_, _) => await RunSafe(WriteCameraAlbumAsync);

        CamPalettePicker.SelectionChanged += (_, _) => { RefreshCameraAlbum(); ShowCameraLiveFrame(); };
        CamShowDeleted.IsCheckedChanged += (_, _) => RefreshCameraAlbum();
        BtnCamRotL.Click += (_, _) => { camRotation = (camRotation + 270) % 360; ShowCameraPhoto(); };
        BtnCamRotR.Click += (_, _) => { camRotation = (camRotation + 90) % 360; ShowCameraPhoto(); };
        BtnCamExportPng.Click += (_, _) => ExportCurrentCameraPng();
        BtnCamExportAll.Click += async (_, _) => await RunSafe(ExportAllCameraPngAsync);
        BtnCamRestore.Click += (_, _) =>
        {
            if (camData is null || camSelected is null) return;
            PocketCameraCodec.Restore(camData, camSelected.Slot);
            camDirty = true;
            LoadCameraAlbum(camData, camSelected.Slot);
            AddLog($"已恢复相册槽位：{CameraPhotoName(camSelected)}");
        };
        BtnCamImportImg.Click += (_, _) =>
        {
            if (camData is null || camSelected is null)
            {
                ShowNoticeModal("口袋相机", "请先读取卡带或打开 128 KiB 相册 .sav 文件。");
                return;
            }
            App.Activity?.OpenDocumentPicker(MainActivity.RequestCameraImageCode, "image/*");
        };

        CamBrightSlider.ValueChanged += (_, _) => CamBrightLabel.Text = $"亮度 {(int)CamBrightSlider.Value}";
        CamContrastSlider.ValueChanged += (_, _) => CamContrastLabel.Text = $"对比 {(int)CamContrastSlider.Value}";
        BtnCamCaptureOnce.Click += async (_, _) => await RunSafe(() => CaptureCameraAsync(continuous: false));
        BtnCamStream.Click += async (_, _) =>
        {
            if (camCaptureCts is not null) camCaptureCts.Cancel();
            else await RunSafe(() => CaptureCameraAsync(continuous: true));
        };
        BtnCamSaveFrame.Click += (_, _) => ExportCameraLiveFramePng();
        BtnCamStoreFrame.Click += async (_, _) => await RunSafe(StoreLiveFrameToAlbumAsync);
    }

    private static string CameraPhotoName(CameraPhoto p) => p.Slot switch
    {
        30 => "Game Face",
        31 => "Last Seen",
        _ => $"#{p.Slot + 1:00}{(p.Deleted ? " (删)" : "")}",
    };

    private async Task ReadCameraAlbumAsync()
    {
        await EnsureReadyForHardwareAsync();
        if (camDirty && !await ShowConfirmAsync("放弃修改", "当前相册有未保存的修改，继续读取将覆盖它们。", destructive: true)) return;
        byte[] raw = await Task.Run(() => session.TransferCameraSave());
        camDirty = false;
        LoadCameraAlbum(raw);
        AddLog("已从口袋相机卡带读取 128 KiB 相册。");
    }

    private async Task OpenCameraSaveUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        byte[] raw = await act.ReadBytesFromUriAsync(uri);
        if (raw.Length != PocketCameraCodec.SaveSize)
            throw new InvalidDataException($"口袋相机存档必须为 {PocketCameraCodec.SaveSize:N0} 字节（128 KiB）。");
        if (camDirty && !await ShowConfirmAsync("放弃修改", "当前相册有未保存的修改，继续打开将覆盖它们。", destructive: true)) return;
        camDirty = false;
        LoadCameraAlbum(raw);
        AddLog($"已离线打开口袋相机相册：{act.GetDisplayName(uri)}");
    }

    private void SaveCameraSav()
    {
        if (camData is null) { ShowNoticeModal("口袋相机", "尚未加载相册数据。"); return; }
        pendingSaveBytes = camData.ToArray();
        App.Activity?.OpenCreateFilePicker("camera.sav", "application/octet-stream", "camera_sav");
    }

    private async Task WriteCameraAlbumAsync()
    {
        if (camData is null) throw new InvalidOperationException("尚未加载相册数据。");
        await EnsureReadyForHardwareAsync();
        if (!await ShowConfirmAsync("写回口袋相机", "将把当前 128 KiB 相册覆盖写回实卡，是否继续？", destructive: true)) return;
        byte[] snapshot = camData.ToArray();
        await Task.Run(() => session.TransferCameraSave(snapshot));
        camDirty = false;
        AddLog("口袋相机相册已写回实卡。");
    }

    private void LoadCameraAlbum(byte[] raw, int? selectSlot = null)
    {
        camData = raw;
        camPhotos = PocketCameraCodec.Parse(raw);
        camSelected = (selectSlot.HasValue ? camPhotos.FirstOrDefault(p => p.Slot == selectSlot.Value) : null)
                      ?? camPhotos.FirstOrDefault(p => !p.Deleted && !p.Empty)
                      ?? camPhotos.FirstOrDefault();
        RefreshCameraAlbum();
    }

    private void RefreshCameraAlbum()
    {
        foreach (var bmp in camThumbBitmaps) bmp.Dispose();
        camThumbBitmaps.Clear();
        CamThumbsHost.Children.Clear();
        if (camData is null || camPhotos.Length == 0)
        {
            CamCountText.Text = "未加载相册";
            return;
        }

        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        bool showDel = CamShowDeleted.IsChecked == true;
        var visible = camPhotos.Where(p => showDel || !p.Deleted).ToList();
        CamCountText.Text = $"有效 {camPhotos.Count(p => p.Slot < 30 && !p.Deleted && !p.Empty)}/30";

        foreach (var photo in visible)
        {
            var bmpData = PocketCameraCodec.Render(photo.Pixels, palette, scale: 1, rotation: 0).Png();
            using var ms = new MemoryStream(bmpData);
            var avBmp = new AvBitmap(ms);
            camThumbBitmaps.Add(avBmp);

            bool active = camSelected?.Slot == photo.Slot;
            var btn = new AvButton
            {
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 5, 5),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(active ? 2 : 1),
                BorderBrush = new SolidColorBrush(active ? AvColor.FromRgb(0, 105, 81) : AvColor.FromArgb(40, 128, 128, 128)),
                Opacity = photo.Deleted ? 0.55 : 1.0,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new AvImage { Source = avBmp, Width = 54, Height = 48, Stretch = Stretch.Uniform },
                        new TextBlock { Text = photo.Slot switch { 30 => "Face", 31 => "Last", _ => $"{photo.Slot + 1:00}" }, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center },
                    }
                }
            };
            var captured = photo;
            btn.Click += (_, _) => { camSelected = captured; camRotation = 0; RefreshCameraAlbum(); };
            CamThumbsHost.Children.Add(btn);
        }

        ShowCameraPhoto();
    }

    private void ShowCameraPhoto()
    {
        if (camSelected is null)
        {
            DisposeBitmap(CamPreviewImage);
            return;
        }
        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        byte[] png = PocketCameraCodec.Render(camSelected.Pixels, palette, scale: 2, rotation: camRotation).Png();
        DisposeBitmap(CamPreviewImage);
        using var ms = new MemoryStream(png);
        CamPreviewImage.Source = new AvBitmap(ms);
        CamCaptionText.Text = $"{CameraPhotoName(camSelected)} · 旋转 {camRotation}°{(camDirty ? " · 未保存" : "")}";
    }

    private void ExportCurrentCameraPng()
    {
        if (camSelected is null) { ShowNoticeModal("口袋相机", "请先选择一张照片。"); return; }
        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        byte[] png = PocketCameraCodec.Render(camSelected.Pixels, palette, scale: 4, rotation: camRotation).Png();
        string name = camSelected.Slot switch { 30 => "game-face.png", 31 => "last-seen.png", _ => $"photo-{camSelected.Slot + 1:00}.png" };
        pendingSaveBytes = png;
        App.Activity?.OpenCreateFilePicker(name, "image/png", name);
    }

    private async Task ExportAllCameraPngAsync()
    {
        if (camPhotos.Length == 0) throw new InvalidOperationException("请先加载口袋相机相册。");
        var tree = saveTreeUri ?? romTreeUri;
        if (tree is null || App.Activity is not { } act)
            throw new InvalidOperationException("请先在「存档」或「卡带」页授权一个手机文件夹用于批量导出。");

        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        bool showDel = CamShowDeleted.IsChecked == true;
        var targets = camPhotos.Where(p => !p.Empty && (showDel || !p.Deleted)).ToList();
        foreach (var p in targets)
        {
            byte[] png = PocketCameraCodec.Render(p.Pixels, palette, scale: 4, rotation: camRotation).Png();
            string name = p.Slot switch { 30 => "game-face.png", 31 => "last-seen.png", _ => $"photo-{p.Slot + 1:00}.png" };
            await act.WriteBytesToTreeAsync(tree, name, "image/png", png);
        }
        AddLog($"已批量导出 {targets.Count} 张口袋相机 PNG 到手机目录。");
    }

    private async Task ImportCameraImageUriAsync(Android.Net.Uri uri)
    {
        if (camData is null || camSelected is null) return;
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, $"cam_in_{DateTime.UtcNow.Ticks}.png", "camera");
        int slot = camSelected.Slot;
        byte[] luminance = await Task.Run(() =>
        {
            using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException("图片解码失败。");
            using var target = new SKBitmap(128, 112);
            using var canvas = new SKCanvas(target);
            canvas.Clear(SKColors.White);
            float scale = Math.Max(128f / source.Width, 112f / source.Height);
            float w = source.Width * scale, h = source.Height * scale;
            using var img = SKImage.FromBitmap(source);
            canvas.DrawImage(img, SKRect.Create((128 - w) / 2, (112 - h) / 2, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
            return target.Pixels.Select(c => (byte)((299 * c.Red + 587 * c.Green + 114 * c.Blue + 500) / 1000)).ToArray();
        });
        PocketCameraCodec.Import(camData, slot, luminance);
        camDirty = true;
        camRotation = 0;
        LoadCameraAlbum(camData, slot);
        AddLog($"已将手机照片经 Bayer 4×4 抖动导入槽位：{CameraPhotoName(camSelected!)}");
    }

    private void ShowCameraLiveFrame()
    {
        if (camLiveFrame is null) return;
        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        byte[] png = PocketCameraCodec.Render(camLiveFrame, palette, scale: 2, rotation: 0).Png();
        DisposeBitmap(CamLiveImage);
        using var ms = new MemoryStream(png);
        CamLiveImage.Source = new AvBitmap(ms);
    }

    private async Task CaptureCameraAsync(bool continuous)
    {
        await EnsureReadyForHardwareAsync();
        using var stop = new CancellationTokenSource();
        if (continuous)
        {
            camCaptureCts = stop;
            BtnCamStream.Content = "停止取景";
        }
        try
        {
            int bright = (int)CamBrightSlider.Value;
            int contrast = (int)CamContrastSlider.Value;
            bool sharpen = CamSharpen.IsChecked == true;
            await Task.Run(async () =>
            {
                using var device = session.OpenCameraCaptureSession();
                using var camera = new PocketCameraCaptureSession(WaterPocketCameraSensorBus.Create(device), camNextExposure);
                while (!stop.IsCancellationRequested)
                {
                    var pixels = camera.CaptureFrame(bright, contrast, sharpen);
                    camNextExposure = camera.Exposure;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        camLiveFrame = pixels;
                        ShowCameraLiveFrame();
                        CamExposureText.Text = $"曝光：0x{camera.UsedExposure:X4} ({camera.UsedExposure})";
                    });
                    if (!continuous) break;
                }
            });
        }
        finally
        {
            camCaptureCts = null;
            BtnCamStream.Content = "连续取景";
        }
    }

    private void ExportCameraLiveFramePng()
    {
        if (camLiveFrame is null) { ShowNoticeModal("口袋相机", "尚未抓取实时画面。"); return; }
        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        pendingSaveBytes = PocketCameraCodec.Render(camLiveFrame, palette, scale: 2, rotation: 0).Png();
        App.Activity?.OpenCreateFilePicker("capture.png", "image/png", "capture.png");
    }

    private async Task StoreLiveFrameToAlbumAsync()
    {
        if (camLiveFrame is null) throw new InvalidOperationException("尚未抓取实时画面。");
        if (camData is null) throw new InvalidOperationException("请先加载或读取口袋相机相册。");
        var target = camPhotos.FirstOrDefault(p => p.Deleted) ?? camSelected;
        if (target is null || target.Slot >= 30) throw new InvalidOperationException("请先在相册中选中一个普通槽位（01～30）。");
        if (!await ShowConfirmAsync("存入相册", $"将当前实时帧存入槽位 {CameraPhotoName(target)}？")) return;
        PocketCameraCodec.Store(camData, target.Slot, camLiveFrame.AsSpan(8 * 128, 112 * 128));
        camDirty = true;
        LoadCameraAlbum(camData, target.Slot);
        AddLog($"已将实时帧存入相册槽位：{CameraPhotoName(target)}");
    }
}
