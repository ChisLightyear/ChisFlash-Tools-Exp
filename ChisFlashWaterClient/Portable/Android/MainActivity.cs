using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Usb;
using Android.OS;
using Android.Provider;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using ChisFlashWaterClient.AndroidApp.Services;
using ChisFlashWaterClient.AndroidApp.Usb;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp;

[Activity(
    Label = "ChisFlash Water",
    Theme = "@style/AppTheme",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden |
                           ConfigChanges.UiMode)]
[IntentFilter(
    [UsbManager.ActionUsbDeviceAttached],
    Categories = [Intent.CategoryDefault])]
[MetaData(
    UsbManager.ActionUsbDeviceAttached,
    Resource = "@xml/device_filter")]
public sealed class MainActivity : AvaloniaMainActivity<App>
{
    public const string BundledAssetsVersion = "2.046-r52";

    public const int RequestRomTreeCode = 4001;
    public const int RequestSaveTreeCode = 4002;
    public const int RequestSingleRomCode = 4003;
    public const int RequestNotifyPermCode = 4004;
    public const int RequestCoverImageCode = 4005;
    public const int RequestSaveFileCode = 4006;
    public const int RequestHapticBankCode = 4007;
    public const int RequestCreateFileCode = 4008;
    public const int RequestFontFileCode = 4009;
    public const int RequestMenuRomCode = 4010;
    public const int RequestCameraImageCode = 4011;
    public const int RequestBgImageCode = 4012;
    public const int RequestCameraSaveOpenCode = 4013;
    public const int RequestRtcOffsetSaveCode = 4014;
    public const int RequestChipSaveFileCode = 4015;
    public const int RequestPreviewCoreCode = 4016;
    public const int RequestPreviewCustomMenuCode = 4017;
    public const int RequestFlashGbxConfigCode = 4018;

    public static event Action<Android.Net.Uri, int>? FolderPicked;
    public static event Action<Android.Net.Uri, int>? FilePicked;
    public static event Action<IReadOnlyList<Android.Net.Uri>, int>? FilesPicked;
    public static event Action<Android.Net.Uri>? FileSavePicked;
    public static event Action<int>? PickerCanceled;
    public static event Action? ActivityPaused;
    public static event Action? ActivityStopped;

    private string? pendingCreateTag;
    public string? ConsumePendingCreateTag()
    {
        var tag = pendingCreateTag;
        pendingCreateTag = null;
        return tag;
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).WithInterFont();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        App.Activity = this;
        ExtractBundledAssetsIfNeeded();
        AndroidUsbSerialManager.Initialize(this);
        base.OnCreate(savedInstanceState);

        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            RequestPermissions([Manifest.Permission.PostNotifications], RequestNotifyPermCode);
        }
    }

    public void SetKeepScreenOn(bool enabled)
    {
        RunOnUiThread(() =>
        {
            if (enabled) Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            else Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        });
    }

    public int GetBatteryPercent()
    {
        try
        {
            var bm = (BatteryManager?)GetSystemService(BatteryService);
            return bm?.GetIntProperty((int)BatteryProperty.Capacity) ?? 100;
        }
        catch { return 100; }
    }

    public void OpenFolderPicker(int requestCode)
    {
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission |
                        ActivityFlags.GrantWriteUriPermission |
                        ActivityFlags.GrantPersistableUriPermission);
        StartActivityForResult(intent, requestCode);
    }

    public void OpenDocumentPicker(int requestCode, string mimeType = "*/*", bool allowMultiple = false)
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(mimeType);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        if (allowMultiple)
            intent.PutExtra(Intent.ExtraAllowMultiple, true);
        StartActivityForResult(intent, requestCode);
    }

    public void OpenSingleRomPicker() => OpenDocumentPicker(RequestSingleRomCode, "*/*");

    public void OpenCreateFilePicker(string suggestedFileName, string mimeType = "application/octet-stream", string? tag = null)
    {
        pendingCreateTag = tag;
        var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(mimeType);
        intent.PutExtra(Intent.ExtraTitle, suggestedFileName);
        StartActivityForResult(intent, RequestCreateFileCode);
    }

    public string GetDisplayName(Android.Net.Uri uri, string fallback = "file.bin")
    {
        try
        {
            using var cursor = ContentResolver?.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (cursor?.MoveToFirst() == true)
            {
                string? name = cursor.GetString(0);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
        }
        catch { }
        string last = uri.LastPathSegment ?? fallback;
        int colon = last.LastIndexOf(':');
        if (colon >= 0 && colon + 1 < last.Length) last = last[(colon + 1)..];
        int slash = last.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < last.Length) last = last[(slash + 1)..];
        return string.IsNullOrWhiteSpace(last) ? fallback : last;
    }

    public Task<string> CopyUriToCacheAsync(Android.Net.Uri uri, string? preferredFileName = null, string subFolder = "saf_cache")
    {
        return Task.Run(() =>
        {
            string fileName = string.IsNullOrWhiteSpace(preferredFileName)
                ? GetDisplayName(uri, $"file_{Guid.NewGuid():N}.bin")
                : preferredFileName;
            foreach (char bad in Path.GetInvalidFileNameChars())
                fileName = fileName.Replace(bad, '_');

            string dir = Path.Combine(CacheDir?.AbsolutePath ?? Path.GetTempPath(), subFolder, Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, fileName);

            using var src = ContentResolver?.OpenInputStream(uri)
                ?? throw new IOException(LocalizedText.Tf("mobile", "saf_open_failed", "Could not open selected file: {0}", fileName));
            using var dst = File.Create(target);
            src.CopyTo(dst);
            return target;
        });
    }

    public Task<byte[]> ReadBytesFromUriAsync(Android.Net.Uri uri)
    {
        return Task.Run(() =>
        {
            using var src = ContentResolver?.OpenInputStream(uri)
                ?? throw new IOException(LocalizedText.T("mobile", "saf_read_failed", "Could not read selected file."));
            using var ms = new MemoryStream();
            src.CopyTo(ms);
            return ms.ToArray();
        });
    }

    public Task WriteBytesToUriAsync(Android.Net.Uri uri, byte[] data)
    {
        return Task.Run(() =>
        {
            using var dst = ContentResolver?.OpenOutputStream(uri, "wt")
                ?? throw new IOException(LocalizedText.T("mobile", "saf_write_failed", "Could not open destination file for writing."));
            dst.Write(data, 0, data.Length);
            dst.Flush();
        });
    }

    public Task CopyFileToUriAsync(string sourcePath, Android.Net.Uri destUri)
    {
        return Task.Run(() =>
        {
            using var src = File.OpenRead(sourcePath);
            using var dst = ContentResolver?.OpenOutputStream(destUri, "wt")
                ?? throw new IOException(LocalizedText.T("mobile", "saf_write_failed", "Could not open destination file for writing."));
            byte[] buffer = new byte[64 * 1024];
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                dst.Write(buffer, 0, read);
            dst.Flush();
        });
    }

    public Task<string> WriteBytesToTreeAsync(Android.Net.Uri treeUri, string fileName, string mimeType, byte[] data)
    {
        return Task.Run(() =>
        {
            var resolver = ContentResolver ?? throw new IOException(LocalizedText.T("mobile", "saf_resolver_unavailable", "ContentResolver is unavailable."));
            string rootDocId = DocumentsContract.GetTreeDocumentId(treeUri)
                ?? throw new IOException(LocalizedText.T("mobile", "saf_tree_invalid", "Could not resolve granted folder."));
            var parentUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, rootDocId)
                ?? throw new IOException(LocalizedText.T("mobile", "saf_dir_uri_failed", "Could not build folder URI."));

            // 先记录旧同名文件，写入新文件完全成功后再替换，防止失败丢失原存档
            Android.Net.Uri? existingUri = null;
            try
            {
                var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, rootDocId);
                using var cursor = resolver.Query(
                    childrenUri!,
                    [DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName],
                    null, null, null);
                while (cursor?.MoveToNext() == true)
                {
                    if (string.Equals(cursor.GetString(1), fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        existingUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, cursor.GetString(0));
                        break;
                    }
                }
            }
            catch { }

            if (existingUri is not null)
            {
                try
                {
                    using var dst = resolver.OpenOutputStream(existingUri, "wt")
                        ?? throw new IOException(LocalizedText.Tf("mobile", "saf_write_file_failed", "Could not write file: {0}", fileName));
                    dst.Write(data, 0, data.Length);
                    dst.Flush();
                    return GetDisplayName(existingUri, fileName);
                }
                catch { }
            }

            var targetUri = DocumentsContract.CreateDocument(resolver, parentUri, mimeType, fileName)
                ?? throw new IOException(LocalizedText.Tf("mobile", "saf_create_failed", "Could not create file in granted folder: {0}", fileName));
            try
            {
                using var dst = resolver.OpenOutputStream(targetUri, "wt")
                    ?? throw new IOException(LocalizedText.Tf("mobile", "saf_write_file_failed", "Could not write file: {0}", fileName));
                dst.Write(data, 0, data.Length);
                dst.Flush();
            }
            catch
            {
                try { DocumentsContract.DeleteDocument(resolver, targetUri); } catch { }
                throw;
            }

            if (existingUri is not null && !string.Equals(existingUri.ToString(), targetUri.ToString(), StringComparison.Ordinal))
            {
                bool deletedOld = false;
                try { deletedOld = DocumentsContract.DeleteDocument(resolver, existingUri); } catch { }
                if (deletedOld)
                {
                    try
                    {
                        var renamed = DocumentsContract.RenameDocument(resolver, targetUri, fileName);
                        if (renamed is not null) targetUri = renamed;
                    }
                    catch { }
                }
            }
            return GetDisplayName(targetUri, fileName);
        });
    }

    public string GetWritableDirectory(string relativeFolder)
    {
        string baseDir = AppContext.BaseDirectory;
        string path = Path.Combine(baseDir, relativeFolder);
        Directory.CreateDirectory(path);
        return path;
    }

    public string GetDisplayVersion()
    {
        try
        {
            var info = PackageManager?.GetPackageInfo(PackageName!, 0);
            if (!string.IsNullOrWhiteSpace(info?.VersionName)) return info.VersionName;
        }
        catch { }
        return "2.046 r52";
    }

    public bool HasPersistedTreePermission(Android.Net.Uri uri)
    {
        try
        {
            return ContentResolver?.PersistedUriPermissions?.Any(p =>
                p.IsReadPermission && string.Equals(p.Uri?.ToString(), uri.ToString(), StringComparison.Ordinal)) == true;
        }
        catch { return false; }
    }

    public void OpenUrl(string url)
    {
        try
        {
            var intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse(url));
            intent.AddFlags(ActivityFlags.NewTask);
            StartActivity(intent);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                LocalizedText.Tf("mobile", "upd_open_url_failed", "Could not open browser: {0}", ex.Message), ex);
        }
    }

    public void InstallApk(string apkPath)
    {
        try
        {
            var file = new Java.IO.File(apkPath);
            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(this, $"{PackageName}.fileprovider", file);
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "application/vnd.android.package-archive");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
            StartActivity(intent);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                LocalizedText.Tf("mobile", "upd_install_failed", "Could not launch installer: {0}", ex.Message), ex);
        }
    }

    public (int RemovedFiles, long FreedBytes) ClearTemporaryCaches(IEnumerable<string>? activeReferencedPaths = null)
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (activeReferencedPaths is not null)
        {
            foreach (string p in activeReferencedPaths)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                try { active.Add(Path.GetFullPath(p)); } catch { }
            }
        }

        string cacheRoot = CacheDir?.AbsolutePath ?? Path.GetTempPath();
        string[] subFolders = ["saf_cache", "roms", "saves", "menus", "covers", "camera", "updates"];
        int removed = 0;
        long freed = 0;

        foreach (string sub in subFolders)
        {
            string dir = Path.Combine(cacheRoot, sub);
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    string full;
                    try { full = Path.GetFullPath(file); } catch { continue; }
                    if (active.Contains(full)) continue;
                    try
                    {
                        long len = new FileInfo(full).Length;
                        File.Delete(full);
                        removed++;
                        freed += len;
                    }
                    catch { }
                }
                foreach (string childDir in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)
                             .OrderByDescending(d => d.Length))
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(childDir).Any())
                            Directory.Delete(childDir);
                    }
                    catch { }
                }
            }
            catch { }
        }
        return (removed, freed);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data is null)
        {
            PickerCanceled?.Invoke(requestCode);
            return;
        }

        if (requestCode == RequestFontFileCode)
        {
            var picked = new List<Android.Net.Uri>();
            if (data.ClipData is { ItemCount: > 0 } clip)
            {
                for (int i = 0; i < clip.ItemCount; i++)
                {
                    if (clip.GetItemAt(i)?.Uri is { } itemUri)
                        picked.Add(itemUri);
                }
            }
            else if (data.Data is { } singleUri)
            {
                picked.Add(singleUri);
            }
            if (picked.Count == 0)
            {
                PickerCanceled?.Invoke(requestCode);
                return;
            }
            FilesPicked?.Invoke(picked, requestCode);
            return;
        }

        if (data.Data is not { } uri)
        {
            PickerCanceled?.Invoke(requestCode);
            return;
        }

        if (requestCode is RequestRomTreeCode or RequestSaveTreeCode)
        {
            try
            {
                var takeFlags = data.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
                ContentResolver?.TakePersistableUriPermission(uri, takeFlags);
            }
            catch { }
            FolderPicked?.Invoke(uri, requestCode);
        }
        else if (requestCode == RequestCreateFileCode)
        {
            FileSavePicked?.Invoke(uri);
        }
        else
        {
            FilePicked?.Invoke(uri, requestCode);
        }
    }

    protected override void OnDestroy()
    {
        if (IsFinishing)
            BurnForegroundService.Stop(this);
        ActivityStopped?.Invoke();
        base.OnDestroy();
    }

    protected override void OnPause()
    {
        ActivityPaused?.Invoke();
        base.OnPause();
    }

    protected override void OnStop()
    {
        ActivityStopped?.Invoke();
        base.OnStop();
    }

    private void ExtractBundledAssetsIfNeeded()
    {
        try
        {
            string baseDir = AppContext.BaseDirectory;
            string stampPath = Path.Combine(baseDir, ".assets_version");
            bool overwrite = !File.Exists(stampPath) ||
                             !string.Equals(File.ReadAllText(stampPath).Trim(), BundledAssetsVersion, StringComparison.Ordinal);

            ExtractAssetTree("Languages", Path.Combine(baseDir, "Languages"), overwrite);
            ExtractAssetTree("Assets", Path.Combine(baseDir, "Assets"), overwrite);
            Directory.CreateDirectory(Path.Combine(baseDir, "Assets", "Fonts"));
            Directory.CreateDirectory(Path.Combine(baseDir, "covers"));

            string saveIni = Path.Combine(baseDir, "save_types.ini");
            if (overwrite || !File.Exists(saveIni))
            {
                using var src = Assets!.Open("save_types.ini");
                using var dst = File.Create(saveIni);
                src.CopyTo(dst);
            }

            File.WriteAllText(stampPath, BundledAssetsVersion);
        }
        catch { }
    }

    private void ExtractAssetTree(string assetPath, string targetPath, bool overwrite)
    {
        string[] entries = Assets?.List(assetPath) ?? [];
        if (entries.Length == 0)
        {
            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (!overwrite && File.Exists(targetPath)) return;
            using var src = Assets!.Open(assetPath);
            using var dst = File.Create(targetPath);
            src.CopyTo(dst);
            return;
        }

        Directory.CreateDirectory(targetPath);
        foreach (string entry in entries)
        {
            ExtractAssetTree($"{assetPath}/{entry}", Path.Combine(targetPath, entry), overwrite);
        }
    }
}
