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

namespace ChisFlashWaterClient.AndroidApp;

[Activity(
    Label = "ChisFlash Water",
    Theme = "@style/AppTheme",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
[IntentFilter(
    [UsbManager.ActionUsbDeviceAttached],
    Categories = [Intent.CategoryDefault])]
[MetaData(
    UsbManager.ActionUsbDeviceAttached,
    Resource = "@xml/device_filter")]
public sealed class MainActivity : AvaloniaMainActivity<App>
{
    public const string BundledAssetsVersion = "2.046-r47";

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

    public static event Action<Android.Net.Uri, int>? FolderPicked;
    public static event Action<Android.Net.Uri, int>? FilePicked;
    public static event Action<Android.Net.Uri>? FileSavePicked;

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

    public void OpenDocumentPicker(int requestCode, string mimeType = "*/*")
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(mimeType);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission);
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

            string dir = Path.Combine(CacheDir?.AbsolutePath ?? Path.GetTempPath(), subFolder);
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, fileName);

            using var src = ContentResolver?.OpenInputStream(uri)
                ?? throw new IOException($"无法打开所选文件：{fileName}");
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
                ?? throw new IOException("无法读取所选文件内容。");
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
                ?? throw new IOException("无法打开目标文件进行写入。");
            dst.Write(data, 0, data.Length);
            dst.Flush();
        });
    }

    public Task<string> WriteBytesToTreeAsync(Android.Net.Uri treeUri, string fileName, string mimeType, byte[] data)
    {
        return Task.Run(() =>
        {
            var resolver = ContentResolver ?? throw new IOException("ContentResolver 不可用。");
            string rootDocId = DocumentsContract.GetTreeDocumentId(treeUri)
                ?? throw new IOException("无法解析授权目录。");
            var parentUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, rootDocId)
                ?? throw new IOException("无法构建目录 URI。");

            // 同名文件先删除旧文件以避免 SAF 自动加 (1) 后缀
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
                        var existingUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, cursor.GetString(0));
                        if (existingUri is not null)
                        {
                            DocumentsContract.DeleteDocument(resolver, existingUri);
                            break;
                        }
                    }
                }
            }
            catch { }

            var targetUri = DocumentsContract.CreateDocument(resolver, parentUri, mimeType, fileName)
                ?? throw new IOException($"无法在授权目录创建文件：{fileName}");
            using var dst = resolver.OpenOutputStream(targetUri, "wt")
                ?? throw new IOException($"无法写入文件：{fileName}");
            dst.Write(data, 0, data.Length);
            dst.Flush();
            return fileName;
        });
    }

    public string GetWritableDirectory(string relativeFolder)
    {
        string baseDir = AppContext.BaseDirectory;
        string path = Path.Combine(baseDir, relativeFolder);
        Directory.CreateDirectory(path);
        return path;
    }

    public void ClearSafCache()
    {
        try
        {
            string dir = Path.Combine(CacheDir?.AbsolutePath ?? Path.GetTempPath(), "saf_cache");
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data?.Data is not { } uri) return;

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
        BurnForegroundService.Stop(this);
        base.OnDestroy();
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
