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

    private void WireCameraEvents()
    {
        BtnCamRead.Click += async (_, _) => await RunSafe(ReadCameraAlbumAsync);
        BtnCamOpenSav.Click += (_, _) => App.Activity?.OpenDocumentPicker(MainActivity.RequestCameraSaveOpenCode, "*/*");
        BtnCamSaveSav.Click += (_, _) => SaveCameraSav();
        BtnCamWrite.Click += async (_, _) => await RunSafe(WriteCameraAlbumAsync);

        CamPalettePicker.SelectionChanged += (_, _) =>
        {
            if (updatingUi) return;
            RefreshCameraAlbum();
            ShowCameraLiveFrame();
        };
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
            AddLog(TMf("cam_restored_log", "Restored album slot: {0}", CameraPhotoName(camSelected)));
        };
        BtnCamImportImg.Click += (_, _) =>
        {
            if (camData is null || camSelected is null)
            {
                ShowNoticeModal(TM("cam_title", "Game Boy Pocket Camera (MAC-GBD)"),
                    TM("cam_need_album", "Read a cartridge or open a 128 KiB camera .sav first."));
                return;
            }
            App.Activity?.OpenDocumentPicker(MainActivity.RequestCameraImageCode, "image/*");
        };

        CamBrightSlider.ValueChanged += (_, _) => CamBrightLabel.Text = TMf("cam_bright_fmt", "Bright {0}", (int)CamBrightSlider.Value);
        CamContrastSlider.ValueChanged += (_, _) => CamContrastLabel.Text = TMf("cam_contrast_fmt", "Contrast {0}", (int)CamContrastSlider.Value);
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
        _ => $"#{p.Slot + 1:00}{(p.Deleted ? TM("cam_deleted_tag", " (del)") : "")}",
    };

    private async Task ReadCameraAlbumAsync()
    {
        await EnsureReadyForHardwareAsync();
        if (camDirty && !await ShowConfirmAsync(
                TM("cam_discard_title", "Discard Changes"),
                TM("cam_discard_msg", "The current album has unsaved changes. Continue and discard them?"),
                destructive: true)) return;
        byte[] raw = await Task.Run(() => session.TransferCameraSave());
        camDirty = false;
        LoadCameraAlbum(raw);
        AddLog(TM("cam_read_done", "Read 128 KiB album from Pocket Camera cartridge."));
    }

    private async Task OpenCameraSaveUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        byte[] raw = await act.ReadBytesFromUriAsync(uri);
        if (raw.Length != PocketCameraCodec.SaveSize)
            throw new InvalidDataException(TMf("cam_bad_size", "Pocket Camera save must be {0:N0} bytes (128 KiB).", PocketCameraCodec.SaveSize));
        if (camDirty && !await ShowConfirmAsync(
                TM("cam_discard_title", "Discard Changes"),
                TM("cam_discard_msg", "The current album has unsaved changes. Continue and discard them?"),
                destructive: true)) return;
        camDirty = false;
        LoadCameraAlbum(raw);
        AddLog(TMf("cam_opened_log", "Opened Pocket Camera album offline: {0}", act.GetDisplayName(uri)));
    }

    private void SaveCameraSav()
    {
        if (camData is null)
        {
            ShowNoticeModal(TM("cam_title", "Game Boy Pocket Camera (MAC-GBD)"), TM("cam_no_data", "No album data loaded."));
            return;
        }
        pendingSaveBytes = camData.ToArray();
        App.Activity?.OpenCreateFilePicker("camera.sav", "application/octet-stream", "camera_sav");
    }

    private async Task WriteCameraAlbumAsync()
    {
        if (camData is null) throw new InvalidOperationException(TM("cam_no_data", "No album data loaded."));
        await EnsureReadyForHardwareAsync();
        if (!await ShowConfirmAsync(
                TM("cam_write_title", "Write Pocket Camera"),
                TM("cam_write_msg", "Overwrite the cartridge with the current 128 KiB album?"),
                destructive: true)) return;
        byte[] snapshot = camData.ToArray();
        await Task.Run(() => session.TransferCameraSave(snapshot));
        camDirty = false;
        AddLog(TM("cam_write_done", "Wrote Pocket Camera album to cartridge."));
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
            CamCountText.Text = TM("cam_not_loaded", "No album loaded");
            return;
        }

        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        bool showDel = CamShowDeleted.IsChecked == true;
        var visible = camPhotos.Where(p => showDel || !p.Deleted).ToList();
        CamCountText.Text = TMf("cam_count_fmt", "Active {0}/30", camPhotos.Count(p => p.Slot < 30 && !p.Deleted && !p.Empty));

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
        string unsaved = camDirty ? TM("cam_unsaved_tag", " · Unsaved") : "";
        CamCaptionText.Text = TMf("cam_caption_fmt", "{0} · Rot {1}°{2}", CameraPhotoName(camSelected), camRotation, unsaved);
    }

    private void ExportCurrentCameraPng()
    {
        if (camSelected is null)
        {
            ShowNoticeModal(TM("cam_title", "Game Boy Pocket Camera (MAC-GBD)"), TM("cam_pick_photo_first", "Select a photo first."));
            return;
        }
        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        byte[] png = PocketCameraCodec.Render(camSelected.Pixels, palette, scale: 4, rotation: camRotation).Png();
        string name = camSelected.Slot switch { 30 => "game-face.png", 31 => "last-seen.png", _ => $"photo-{camSelected.Slot + 1:00}.png" };
        pendingSaveBytes = png;
        App.Activity?.OpenCreateFilePicker(name, "image/png", name);
    }

    private async Task ExportAllCameraPngAsync()
    {
        if (camPhotos.Length == 0) throw new InvalidOperationException(TM("cam_no_data", "No album data loaded."));
        var tree = saveTreeUri ?? romTreeUri;
        if (tree is null || App.Activity is not { } act)
            throw new InvalidOperationException(TM("cam_need_export_dir", "Grant a folder on the Saves or Cart tab first for batch export."));

        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        bool showDel = CamShowDeleted.IsChecked == true;
        var targets = camPhotos.Where(p => !p.Empty && (showDel || !p.Deleted)).ToList();
        foreach (var p in targets)
        {
            byte[] png = PocketCameraCodec.Render(p.Pixels, palette, scale: 4, rotation: camRotation).Png();
            string name = p.Slot switch { 30 => "game-face.png", 31 => "last-seen.png", _ => $"photo-{p.Slot + 1:00}.png" };
            await act.WriteBytesToTreeAsync(tree, name, "image/png", png);
        }
        AddLog(TMf("cam_exported_all", "Exported {0} Pocket Camera PNGs to folder.", targets.Count));
    }

    private async Task ImportCameraImageUriAsync(Android.Net.Uri uri)
    {
        if (camData is null || camSelected is null) return;
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, $"cam_in_{DateTime.UtcNow.Ticks}.png", "camera");
        int slot = camSelected.Slot;
        byte[] luminance = await Task.Run(() =>
        {
            using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException(TM("cam_decode_failed", "Failed to decode image."));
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
        AddLog(TMf("cam_imported_photo", "Imported phone photo with Bayer 4x4 dithering to slot: {0}", CameraPhotoName(camSelected!)));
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
            BtnCamStream.Content = TM("cam_btn_stop", "Stop");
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
                        CamExposureText.Text = TMf("cam_exposure_fmt", "Exposure: 0x{0:X4} ({1})", camera.UsedExposure, camera.UsedExposure);
                    });
                    if (!continuous) break;
                }
            });
        }
        finally
        {
            camCaptureCts = null;
            BtnCamStream.Content = TM("cam_btn_stream", "Live Stream");
        }
    }

    private void ExportCameraLiveFramePng()
    {
        if (camLiveFrame is null)
        {
            ShowNoticeModal(TM("cam_title", "Game Boy Pocket Camera (MAC-GBD)"), TM("cam_no_live_frame", "No live frame captured yet."));
            return;
        }
        int palette = Math.Clamp(CamPalettePicker.SelectedIndex, 0, 5);
        pendingSaveBytes = PocketCameraCodec.Render(camLiveFrame, palette, scale: 2, rotation: 0).Png();
        App.Activity?.OpenCreateFilePicker("capture.png", "image/png", "capture.png");
    }

    private async Task StoreLiveFrameToAlbumAsync()
    {
        if (camLiveFrame is null) throw new InvalidOperationException(TM("cam_no_live_frame", "No live frame captured yet."));
        if (camData is null) throw new InvalidOperationException(TM("cam_no_data", "No album data loaded."));
        var target = camPhotos.FirstOrDefault(p => p.Deleted) ?? camSelected;
        if (target is null || target.Slot >= 30) throw new InvalidOperationException(TM("cam_need_regular_slot", "Select a regular album slot (01–30) first."));
        if (!await ShowConfirmAsync(
                TM("cam_store_title", "Store Frame"),
                TMf("cam_store_msg", "Store the current live frame into slot {0}?", CameraPhotoName(target)))) return;
        PocketCameraCodec.Store(camData, target.Slot, camLiveFrame.AsSpan(8 * 128, 112 * 128));
        camDirty = true;
        LoadCameraAlbum(camData, target.Slot);
        AddLog(TMf("cam_stored_log", "Stored live frame to slot: {0}", CameraPhotoName(target)));
    }
}
