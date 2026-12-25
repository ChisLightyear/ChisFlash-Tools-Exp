namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private async Task ReadRtcAsync()
    {
        await EnsureReadyForHardwareAsync();
        bool isGb = session.IsGb;
        string text = await Task.Run(() =>
        {
            if (!isGb)
            {
                var rtc = session.ReadGbaRtcFromCart();
                return rtc is { } f && f.TryGetDateTime(out var dt)
                    ? $"GBA S3511：{dt:yyyy-MM-dd HH:mm:ss}"
                    : "未检测到 GBA S3511 RTC";
            }
            var mbc = session.ReadMbc3RtcFromCart();
            return $"MBC3 RTC：Day {mbc.Days}  {mbc.Hours:00}:{mbc.Minutes:00}:{mbc.Seconds:00}";
        });
        RtcCartText.Text = text;
        AddLog(text);
    }

    private async Task MeasureGbaRtcAsync()
    {
        await EnsureReadyForHardwareAsync();
        if (session.IsGb)
            throw new InvalidOperationException("虚拟时钟自动测速仅适用于 GBA（1.1V / S3511 RTC）卡带。");
        var ct = activeCts?.Token ?? CancellationToken.None;
        RtcCartText.Text = "正在连续采样测速（约 2 秒）…";
        var (latest, speed, elapsed) = await Task.Run(() =>
            session.ReadAndMeasureGbaRtcFromCart(sampleDelayMs: 2000, ct: ct));
        if (latest is not { } f || !f.TryGetDateTime(out var dt))
        {
            RtcCartText.Text = "未检测到 GBA S3511 RTC。";
            AddLog(RtcCartText.Text);
            return;
        }
        string speedText = speed is double sp ? $"{sp:0.00}×" : "无法测算";
        string text = $"GBA RTC：{dt:yyyy-MM-dd HH:mm:ss}\n采样 {elapsed:0.0}s · 测得倍速：{speedText}";
        RtcCartText.Text = text;
        AddLog(text.Replace('\n', ' '));
    }

    private async Task SyncRtcAsync()
    {
        await EnsureReadyForHardwareAsync();
        bool isGb = session.IsGb;
        DateTime now = DateTime.Now;
        ulong unix = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await Task.Run(() =>
        {
            if (!isGb)
            {
                session.WriteGbaRtcToCart(GbaRtcFooter.FromDateTime(now, unixSeconds: unix));
            }
            else
            {
                var cur = session.ReadMbc3RtcFromCart();
                session.WriteMbc3RtcToCart(cur with
                {
                    Seconds = (byte)now.Second,
                    Minutes = (byte)now.Minute,
                    Hours = (byte)now.Hour,
                    UnixTimeSeconds = unix,
                });
            }
        });
        RtcCartText.Text = $"已同步：{now:yyyy-MM-dd HH:mm:ss}";
        AddLog($"RTC 已同步至手机时间：{now:yyyy-MM-dd HH:mm:ss}");
    }

    private async Task ReadGyroAsync()
    {
        await EnsureReadyForHardwareAsync();
        string text = await Task.Run(() =>
        {
            var g = session.ReadGyroSampleFromCart();
            return $"陀螺仪：在线={g.IsDetected} · 有效={g.Valid} · rawZ={g.RawZ} · sig=0x{g.Signature:X2}";
        });
        GyroText.Text = text;
        AddLog(text);
    }

    private async Task ReadTiltAsync()
    {
        await EnsureReadyForHardwareAsync();
        string text = await Task.Run(() =>
        {
            var t = session.ReadTiltSampleFromCart();
            return $"倾斜：ready={t.Ready} · X={t.X} ({t.Xg:0.00}g) · Y={t.Y} ({t.Yg:0.00}g)";
        });
        GyroText.Text = text;
        AddLog(text);
    }

    private async Task QueryHapticsAsync()
    {
        await EnsureReadyForHardwareAsync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        var st = await Task.Run(() => session.QueryHapticsLibraryFromCart(ct));
        string text = $"震感库：支持={st.Raw.Supported} · 已占={st.OccupiedCount}/{st.Capacity} · 魔数={st.Raw.MagicHex}";
        HapticsText.Text = text;
        AddLog(text);
    }

    private async Task WriteHapticsFromUriAsync(Android.Net.Uri uri)
    {
        await EnsureReadyForHardwareAsync();
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "haptics.json");
        byte[] raw = await act.ReadBytesFromUriAsync(uri);
        string json = System.Text.Encoding.UTF8.GetString(raw);
        var parsed = HapticBankCodec.ParseBankJson(json);
        bool ok = await ShowConfirmAsync("写入 1.2L 震感库", $"将把「{name}」（{parsed.PopulatedCount}/{parsed.Capacity} 槽）写入卡带震感库？", destructive: true);
        if (!ok) return;
        var ct = activeCts?.Token ?? CancellationToken.None;
        await Task.Run(() => session.WriteHapticsBankToCart(parsed.Slots, null, ct));
        HapticsText.Text = $"已写入震感库：{name}（{parsed.PopulatedCount}/{parsed.Capacity} 槽）";
        AddLog($"已写入 1.2L 震感库：{name}");
    }
}
