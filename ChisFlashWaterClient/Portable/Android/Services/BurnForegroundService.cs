using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Services;

/// <summary>
/// 烧录 / 大文件读取时的前台保活服务（connectedDevice 类型），
/// 配合 PARTIAL_WAKE_LOCK 防止切后台或熄屏导致 USB 通信中断。
/// </summary>
[Service(ForegroundServiceType = ForegroundService.TypeConnectedDevice, Exported = false)]
public sealed class BurnForegroundService : Service
{
    public const string ChannelId = "chisflash_burn_channel";
    public const int NotificationId = 2046;
    public const string ActionCancel = "com.chislightyear.chisflash.water.CANCEL_BURN";

    public static event Action? CancelRequested;

    private const long NotifyThrottleMs = 300;
    private static bool isRunning;
    private static long lastNotifyTick;

    private PowerManager.WakeLock? wakeLock;

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        EnsureChannel(this);
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionCancel)
        {
            CancelRequested?.Invoke();
            return StartCommandResult.NotSticky;
        }

        string title = intent?.GetStringExtra("title") ?? "ChisFlash Water";
        string detail = intent?.GetStringExtra("detail") ?? LocalizedText.T("mobile", "fg_default_detail", "Communicating with cartridge…");
        int percent = intent?.GetIntExtra("percent", -1) ?? -1;

        var notification = BuildNotification(this, title, detail, percent);
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, ForegroundService.TypeConnectedDevice);
        else
            StartForeground(NotificationId, notification);

        isRunning = true;
        lastNotifyTick = System.Environment.TickCount64;
        AcquireWakeLock();
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        isRunning = false;
        ReleaseWakeLock();
        base.OnDestroy();
    }

    public static void StartOrUpdate(Context context, string title, string detail, int percent = -1)
    {
        EnsureChannel(context);
        if (isRunning)
        {
            long now = System.Environment.TickCount64;
            if (percent is > 0 and < 100 && now - lastNotifyTick < NotifyThrottleMs)
                return;
            lastNotifyTick = now;
            var nm = (NotificationManager?)context.GetSystemService(NotificationService);
            nm?.Notify(NotificationId, BuildNotification(context, title, detail, percent));
            return;
        }

        var intent = new Intent(context, typeof(BurnForegroundService));
        intent.PutExtra("title", title);
        intent.PutExtra("detail", detail);
        intent.PutExtra("percent", percent);
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            context.StartForegroundService(intent);
        else
            context.StartService(intent);
    }

    public static void Stop(Context context, string? completeTitle = null, string? completeDetail = null)
    {
        isRunning = false;
        lastNotifyTick = 0;
        try
        {
            context.StopService(new Intent(context, typeof(BurnForegroundService)));
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(completeTitle))
        {
            EnsureChannel(context);
            var nm = (NotificationManager?)context.GetSystemService(NotificationService);
            var done = new Notification.Builder(context, ChannelId)
                .SetContentTitle(completeTitle)
                .SetContentText(completeDetail ?? "")
                .SetSmallIcon(global::Android.Resource.Drawable.StatSysDownloadDone)
                .SetAutoCancel(true)
                .Build();
            nm?.Notify(NotificationId + 1, done);
        }
    }

    public static void VibrateDone(Context context)
    {
        try
        {
            var vibrator = OperatingSystem.IsAndroidVersionAtLeast(31)
                ? ((VibratorManager?)context.GetSystemService(VibratorManagerService))?.DefaultVibrator
                : (Vibrator?)context.GetSystemService(VibratorService);
            if (vibrator?.HasVibrator != true) return;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                vibrator.Vibrate(VibrationEffect.CreateOneShot(180, VibrationEffect.DefaultAmplitude));
            else
#pragma warning disable CA1422
                vibrator.Vibrate(180);
#pragma warning restore CA1422
        }
        catch { }
    }

    private static void EnsureChannel(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var nm = (NotificationManager?)context.GetSystemService(NotificationService);
        if (nm?.GetNotificationChannel(ChannelId) is not null) return;
        var ch = new NotificationChannel(ChannelId,
            LocalizedText.T("mobile", "fg_channel_name", "Cartridge Burn Keep-Alive"),
            NotificationImportance.Low)
        {
            Description = LocalizedText.T("mobile", "fg_channel_desc", "Keeps the USB connection active during burns and save transfers"),
        };
        nm?.CreateNotificationChannel(ch);
    }

    private static Notification BuildNotification(Context context, string title, string detail, int percent)
    {
        var cancelIntent = new Intent(context, typeof(BurnForegroundService)).SetAction(ActionCancel);
        var cancelFlags = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent
            : PendingIntentFlags.UpdateCurrent;
        var cancelPending = PendingIntent.GetService(context, 1, cancelIntent, cancelFlags);

        var openIntent = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName!);
        var openPending = openIntent is null
            ? null
            : PendingIntent.GetActivity(context, 0, openIntent, cancelFlags);

        var builder = (OperatingSystem.IsAndroidVersionAtLeast(26)
                ? new Notification.Builder(context, ChannelId)
                : new Notification.Builder(context))
            .SetContentTitle(title)
            .SetContentText(detail)
            .SetSmallIcon(global::Android.Resource.Drawable.StatNotifySync)
            .SetOngoing(true)
            .SetProgress(100, Math.Clamp(percent, 0, 100), percent < 0);
        if (openPending is not null) builder.SetContentIntent(openPending);
        builder.AddAction(new Notification.Action.Builder(null, LocalizedText.T("mobile", "fg_cancel", "Cancel"), cancelPending).Build());
        return builder.Build();
    }

    private void AcquireWakeLock()
    {
        if (wakeLock?.IsHeld == true) return;
        var pm = (PowerManager?)GetSystemService(PowerService);
        wakeLock = pm?.NewWakeLock(WakeLockFlags.Partial, "ChisFlashWater::BurnLock");
        wakeLock?.Acquire(30 * 60 * 1000L);
    }

    private void ReleaseWakeLock()
    {
        try
        {
            if (wakeLock?.IsHeld == true) wakeLock.Release();
        }
        catch { }
        wakeLock = null;
    }
}
