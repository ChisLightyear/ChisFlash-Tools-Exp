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
    private int camRevision;
    private volatile int liveBright = 10;
    private volatile int liveContrast = 8;
    private volatile bool liveSharpen = true;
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
            if (busy || camData is null || camSelected is null) return;
            PocketCameraCodec.Restore(camData, camSelected.Slot);
            camDirty = true;
            camRevision++;
            LoadCameraAlbum(camData, camSelected.Slot);
            AddLog(TMf("cam_restored_log", "Restored album slot: {0}", CameraPhotoName(camSelected)));
        };
        BtnCamImportImg.Click += (_, _) =>
        {
            if (busy) return;
            if (camData is null || camSelected is null)
            {
                ShowNoticeModal(TM("cam_title", "Game Boy Pocket Camera (MAC-GBD)"),
                    TM("cam_need_album", "Read a cartridge or open a 128 KiB camera .sav first."));
                return;
            }
            App.Activity?.OpenDocumentPicker(MainActivity.RequestCameraImageCode, "image/*");
        };

        CamBrightSlider.ValueChanged += (_, _) =>
        {
            int val = (int)CamBrightSlider.Value;
            liveBright = val;
            CamBrightLabel.Text = TMf("cam_bright_fmt", "Bright {0}", val);
        };
        CamContrastSlider.ValueChanged += (_, _) =>
        {
            int val = (int)CamContrastSlider.Value;
            liveContrast = val;
            CamContrastLabel.Text = TMf("cam_contrast_fmt", "Contrast {0}", val);
        };
        CamSharpen.IsCheckedChanged += (_, _) => liveSharpen = CamSharpen.IsChecked == true;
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
        BeginSessionOperation();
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
        int saveRev = camRevision;
        RequestFileSave("camera.sav", "application/octet-stream", camData.ToArray(), "camera_sav", onSaved: () =>
        {
            if (camRevision == saveRev)
                camDirty = false;
        });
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
        int startRev = camRevision;
        BeginSessionOperation();
        await Task.Run(() => session.TransferCameraSave(snapshot));
        if (camRevision == startRev)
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
                Classes = { "cam-thumb" },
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
            btn.Classes.Set("active", active);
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
        RequestFileSave(name, "image/png", png, name);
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
            using var source = DecodeOrientedBitmap(path) ?? throw new InvalidDataException(TM("cam_decode_failed", "Failed to decode image."));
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
        camRevision++;
        camRotation = 0;
        LoadCameraAlbum(camData, slot);
        AddLog(TMf("cam_imported_photo", "Imported phone photo with Bayer 4x4 dithering to slot: {0}", CameraPhotoName(camSelected!)));
    }

    private static SKBitmap? DecodeOrientedBitmap(string path)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null) return SKBitmap.Decode(path);
        var info = codec.Info;
        var decoded = new SKBitmap(info.Width, info.Height, info.ColorType == SKColorType.Unknown ? SKColorType.Rgba8888 : info.ColorType, info.AlphaType);
        if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
        {
            decoded.Dispose();
            return SKBitmap.Decode(path);
        }

        var origin = codec.EncodedOrigin;
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
            return decoded;

        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = swap ? decoded.Height : decoded.Width;
        int h = swap ? decoded.Width : decoded.Height;
        var rotated = new SKBitmap(w, h, decoded.ColorType, decoded.AlphaType);
        using (var canvas = new SKCanvas(rotated))
        {
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Scale(-1, 1);
                    canvas.Translate(-w, 0);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.Translate(w, h);
                    canvas.RotateDegrees(180);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Scale(1, -1);
                    canvas.Translate(0, -h);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.Translate(w, 0);
                    canvas.RotateDegrees(90);
                    canvas.Scale(1, -1);
                    canvas.Translate(0, -decoded.Height);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(w, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Translate(0, h);
                    canvas.RotateDegrees(270);
                    canvas.Scale(-1, 1);
                    canvas.Translate(-decoded.Width, 0);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0, h);
                    canvas.RotateDegrees(270);
                    break;
            }
            canvas.DrawBitmap(decoded, 0, 0);
        }
        decoded.Dispose();
        return rotated;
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
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(activeCts?.Token ?? CancellationToken.None);
        if (continuous)
        {
            camCaptureCts = stop;
            BtnCamStream.IsEnabled = true;
            BtnCamStream.Content = TM("cam_btn_stop", "Stop");
        }
        try
        {
            liveBright = (int)CamBrightSlider.Value;
            liveContrast = (int)CamContrastSlider.Value;
            liveSharpen = CamSharpen.IsChecked == true;
            await Task.Run(async () =>
            {
                using var device = session.OpenCameraCaptureSession();
                using var camera = new PocketCameraCaptureSession(WaterPocketCameraSensorBus.Create(device), camNextExposure);
                while (!stop.IsCancellationRequested)
                {
                    var pixels = camera.CaptureFrame(liveBright, liveContrast, liveSharpen);
                    camNextExposure = camera.Exposure;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        camLiveFrame = pixels;
                        ShowCameraLiveFrame();
                        CamExposureText.Text = TMf("cam_exposure_fmt", "Exposure: 0x{0:X4} ({1})", camera.UsedExposure, camera.UsedExposure);
                    });
                    if (!continuous) break;
                }
            }, stop.Token);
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
        byte[] png = PocketCameraCodec.Render(camLiveFrame, palette, scale: 2, rotation: 0).Png();
        RequestFileSave("capture.png", "image/png", png, "capture.png");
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
        camRevision++;
        LoadCameraAlbum(camData, target.Slot);
        AddLog(TMf("cam_stored_log", "Stored live frame to slot: {0}", CameraPhotoName(target)));
    }
}
