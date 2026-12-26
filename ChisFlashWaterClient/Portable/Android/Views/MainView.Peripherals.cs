namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private bool rtcHasRead;
    private bool gyroHasRead;
    private bool hapticsHasRead;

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
                    ? $"GBA S3511: {dt:yyyy-MM-dd HH:mm:ss}"
                    : TM("rtc_gba_none", "No GBA S3511 RTC detected");
            }
            var mbc = session.ReadMbc3RtcFromCart();
            return $"MBC3 RTC: Day {mbc.Days}  {mbc.Hours:00}:{mbc.Minutes:00}:{mbc.Seconds:00}";
        });
        rtcHasRead = true;
        RtcCartText.Text = text;
        AddLog(text);
    }

    private async Task MeasureGbaRtcAsync()
    {
        await EnsureReadyForHardwareAsync();
        if (session.IsGb)
            throw new InvalidOperationException(TM("rtc_gba_only", "Virtual clock speed measurement is only supported on GBA (1.1V / S3511 RTC) cartridges."));
        var ct = activeCts?.Token ?? CancellationToken.None;
        rtcHasRead = true;
        RtcCartText.Text = TM("rtc_measuring", "Sampling clock speed (~2 s)…");
        var (latest, speed, elapsed) = await Task.Run(() =>
            session.ReadAndMeasureGbaRtcFromCart(sampleDelayMs: 2000, ct: ct));
        if (latest is not { } f || !f.TryGetDateTime(out var dt))
        {
            RtcCartText.Text = TM("rtc_gba_none", "No GBA S3511 RTC detected");
            AddLog(RtcCartText.Text);
            return;
        }
        string speedText = speed is double sp ? $"{sp:0.00}×" : TM("rtc_speed_unknown", "Unavailable");
        string text = TMf("rtc_measured_fmt", "GBA RTC: {0}\nSample {1:0.0}s · Measured speed: {2}",
            dt.ToString("yyyy-MM-dd HH:mm:ss"), elapsed, speedText);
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
        rtcHasRead = true;
        string ts = now.ToString("yyyy-MM-dd HH:mm:ss");
        RtcCartText.Text = TMf("rtc_synced_fmt", "Synced: {0}", ts);
        AddLog(TMf("rtc_synced_log", "RTC synced to phone time: {0}", ts));
    }

    private async Task ReadGyroAsync()
    {
        await EnsureReadyForHardwareAsync();
        string text = await Task.Run(() =>
        {
            var g = session.ReadGyroSampleFromCart();
            return TMf("gyro_read_fmt", "Gyro: detected={0} · valid={1} · rawZ={2} · sig=0x{3:X2}",
                g.IsDetected, g.Valid, g.RawZ, g.Signature);
        });
        gyroHasRead = true;
        GyroText.Text = text;
        AddLog(text);
    }

    private async Task ReadTiltAsync()
    {
        await EnsureReadyForHardwareAsync();
        string text = await Task.Run(() =>
        {
            var t = session.ReadTiltSampleFromCart();
            return TMf("tilt_read_fmt", "Tilt: ready={0} · X={1} ({2:0.00}g) · Y={3} ({4:0.00}g)",
                t.Ready, t.X, t.Xg, t.Y, t.Yg);
        });
        gyroHasRead = true;
        GyroText.Text = text;
        AddLog(text);
    }

    private void ToggleSensorMonitor()
    {
        if (sensorMonitorCts is not null)
        {
            sensorMonitorCts.Cancel();
            return;
        }
        if (busy)
        {
            AddLog(TM("op_busy", "Another operation is already in progress. Please wait."));
            return;
        }
        _ = RunSensorMonitorAsync();
    }

    private async Task RunSensorMonitorAsync()
    {
        if (busy) return;
        busy = true;
        SetBusyUi(true, allowMonitorStop: true);
        using var cts = new CancellationTokenSource();
        sensorMonitorCts = cts;
        BtnMonitorGyro.Content = TM("btn_stop_monitor", "Stop Monitor");
        try
        {
            await EnsureReadyForHardwareAsync();
            await Task.Run(async () =>
            {
                using var proto = session.OpenSensorSession();
                while (!cts.Token.IsCancellationRequested)
                {
                    var g = CartridgeGyroProtocol.ReadGyro(proto);
                    string line;
                    if (g.IsDetected)
                    {
                        line = TMf("imu_live_gyro", "● Live Gyro: {0} · valid={1} · rawZ={2}",
                            g.DegreesPerSecond.ToString("+0.0;-0.0;0.0") + " °/s", g.Valid, g.RawZ);
                    }
                    else
                    {
                        var t = CartridgeGyroProtocol.ReadTilt(proto);
                        line = t.Ready
                            ? TMf("imu_live_tilt", "● Live Tilt: X={0} ({1:0.00}g) · Y={2} ({3:0.00}g)", t.X, t.Xg, t.Y, t.Yg)
                            : TM("imu_no_response", "⚠ No sensor response (confirm gyro or tilt mode is enabled)");
                    }
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        gyroHasRead = true;
                        GyroText.Text = line;
                    });
                    await Task.Delay(120, cts.Token);
                }
            }, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AddLog(TMf("err_prefix", "Error: {0}", ex.Message));
            ShowNoticeModal(TM("op_failed_title", "Operation Failed"), ex.Message);
        }
        finally
        {
            sensorMonitorCts = null;
            busy = false;
            SetBusyUi(false);
            BtnMonitorGyro.Content = TM("btn_auto_monitor", "Live Monitor");
        }
    }

    private async Task ComputeAndApplyRtcOffsetFromUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        byte[] raw = await act.ReadBytesFromUriAsync(uri);
        DateTime now = DateTime.Now;
        ulong unix = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (RtcSaveOffsetCodec.TryParseGen3Save(raw, out var gen3) && gen3 is not null)
        {
            DateTime computedHw = RtcSaveOffsetCodec.ComputeGen3SafeHardwareRtc(gen3, now, now.Hour, now.Minute, now.Second, extraDaysAfterBerry: 1);
            bool ok = await ShowConfirmAsync(
                TM("rtc_offset_title", "RTC Save Offset"),
                TMf("rtc_offset_gen3",
                    "Detected {0} (Slot {1} · SaveIndex {2})\nLocal offset: {3}\nTarget phone time: {4}\nComputed hardware RTC: {5}\n\nWrite this computed time to the cartridge RTC?",
                    gen3.GameHint, gen3.SlotName, gen3.SaveIndex,
                    gen3.LocalTimeOffset.FormatSigned(),
                    now.ToString("yyyy-MM-dd HH:mm:ss"),
                    computedHw.ToString("yyyy-MM-dd HH:mm:ss")));
            if (!ok) return;
            await EnsureReadyForHardwareAsync();
            await Task.Run(() => session.WriteGbaRtcToCart(GbaRtcFooter.FromDateTime(computedHw, unixSeconds: unix)));
            rtcHasRead = true;
            string ts = computedHw.ToString("yyyy-MM-dd HH:mm:ss");
            RtcCartText.Text = TMf("rtc_synced_fmt", "Synced: {0}", ts);
            AddLog(TMf("rtc_offset_applied", "Applied offset-computed RTC to cartridge: {0}", ts));
            return;
        }

        if (RtcSaveOffsetCodec.TryParseGen2Save(raw, out var gen2) && gen2 is not null)
        {
            var cur = new Mbc3RtcFooter { UnixTimeSeconds = unix };
            try
            {
                await EnsureReadyForHardwareAsync();
                cur = await Task.Run(() => session.ReadMbc3RtcFromCart());
            }
            catch { }
            var (d, h, m, s) = RtcSaveOffsetCodec.ComputeGen2Mbc3ForTarget(gen2, (int)now.DayOfWeek, now.Hour, now.Minute, now.Second, cur.Days);
            bool ok = await ShowConfirmAsync(
                TM("rtc_offset_title", "RTC Save Offset"),
                TMf("rtc_offset_gen2",
                    "Detected {0}\nStart offset: Day {1} {2:00}:{3:00}:{4:00}\nComputed MBC3: Day {5} {6:00}:{7:00}:{8:00}\n\nWrite this computed time to the cartridge MBC3 RTC?",
                    gen2.EditionHint, gen2.StartDay, gen2.StartHour, gen2.StartMinute, gen2.StartSecond,
                    d, h, m, s));
            if (!ok) return;
            await EnsureReadyForHardwareAsync();
            await Task.Run(() => session.WriteMbc3RtcToCart(cur with
            {
                Days = d,
                Hours = h,
                Minutes = m,
                Seconds = s,
                UnixTimeSeconds = unix,
            }));
            rtcHasRead = true;
            string summary = $"Day {d} {h:00}:{m:00}:{s:00}";
            RtcCartText.Text = TMf("rtc_synced_fmt", "Synced: {0}", summary);
            AddLog(TMf("rtc_offset_applied", "Applied offset-computed RTC to cartridge: {0}", summary));
            return;
        }

        ShowNoticeModal(TM("rtc_offset_title", "RTC Save Offset"),
            TM("rtc_offset_not_found", "No Pokémon Gen 2 / Gen 3 RTC offset found in this save."));
    }

    private async Task QueryHapticsAsync()
    {
        await EnsureReadyForHardwareAsync();
        var ct = activeCts?.Token ?? CancellationToken.None;
        var st = await Task.Run(() => session.QueryHapticsLibraryFromCart(ct));
        hapticsHasRead = true;
        string text = TMf("haptics_status_fmt", "Haptic bank: supported={0} · used={1}/{2} · magic={3}",
            st.Raw.Supported, st.OccupiedCount, st.Capacity, st.Raw.MagicHex);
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
        bool ok = await ShowConfirmAsync(
            TM("haptics_write_title", "Write 1.2L Haptic Bank"),
            TMf("haptics_write_msg", "Write \"{0}\" ({1}/{2} slots) to the cartridge haptic bank?",
                name, parsed.PopulatedCount, parsed.Capacity),
            destructive: true);
        if (!ok) return;
        var ct = activeCts?.Token ?? CancellationToken.None;
        await Task.Run(() => session.WriteHapticsBankToCart(parsed.Slots, null, ct));
        hapticsHasRead = true;
        HapticsText.Text = TMf("haptics_written", "Wrote haptic bank: {0} ({1}/{2} slots)",
            name, parsed.PopulatedCount, parsed.Capacity);
        AddLog(TMf("haptics_written_log", "Wrote 1.2L haptic bank: {0}", name));
    }
}
