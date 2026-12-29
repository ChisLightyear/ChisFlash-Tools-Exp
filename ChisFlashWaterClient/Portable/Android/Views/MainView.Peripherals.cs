using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private bool rtcHasRead;
    private bool gyroHasRead;
    private bool hapticsHasRead;
    private int rtcEditModalGeneration;
    private ushort androidOfficialGyroZero = OfficialGbaGyroSample.DefaultZeroCenter;
    private bool androidOfficialGyroZeroCalibrated;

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

    private void OpenEditRtcModal()
    {
        bool isGb = session.IsGb;
        if (!isGb)
        {
            int editGen = Interlocked.Increment(ref rtcEditModalGeneration);
            bool userEdited = false;
            bool modalClosed = false;
            bool applyingBackfill = false;

            var timeInput = new Avalonia.Controls.TextBox
            {
                Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Watermark = "yyyy-MM-dd HH:mm:ss",
            };
            timeInput.TextChanged += (_, _) =>
            {
                if (!applyingBackfill) userEdited = true;
            };
            var statusNote = new Avalonia.Controls.TextBlock
            {
                FontSize = 11,
                Opacity = 0.78,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = LocalizedText.T("client", "rtc_gba_manual_hint", "Format: yyyy-MM-dd HH:mm:ss (2000–2099, 24h mode)."),
            };

            void NudgeGba(TimeSpan delta)
            {
                userEdited = true;
                if (DateTime.TryParseExact(timeInput.Text?.Trim(), "yyyy-MM-dd HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var cur))
                {
                    var next = cur + delta;
                    if (next.Year is >= 2000 and <= 2099)
                        timeInput.Text = next.ToString("yyyy-MM-dd HH:mm:ss");
                }
            }

            void InvalidateGbaEdit()
            {
                modalClosed = true;
                Interlocked.Increment(ref rtcEditModalGeneration);
            }

            ShowModalWithCleanup(
                LocalizedText.T("client", "rtc_title_gba", "GBA S3511 RTC"),
                body =>
                {
                    body.Spacing = 8;
                    body.Children.Add(statusNote);
                    body.Children.Add(timeInput);
                    var nudgeRow = new Avalonia.Controls.WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
                    foreach (var (lbl, delta) in new (string, TimeSpan)[]
                    {
                        ("-1d", TimeSpan.FromDays(-1)),
                        ("+1d", TimeSpan.FromDays(1)),
                        ("-1h", TimeSpan.FromHours(-1)),
                        ("+1h", TimeSpan.FromHours(1)),
                        ("+12h", TimeSpan.FromHours(12)),
                    })
                    {
                        var b = new Avalonia.Controls.Button { Content = lbl, Margin = new Avalonia.Thickness(0, 0, 6, 4), Padding = new Avalonia.Thickness(8, 4) };
                        b.Click += (_, _) => NudgeGba(delta);
                        nudgeRow.Children.Add(b);
                    }
                    body.Children.Add(nudgeRow);

                    var resetBtn = new Avalonia.Controls.Button
                    {
                        Content = LocalizedText.T("client", "rtc_btn_reset_gba", "Reset RTC (2000-01-01 00:00:00)"),
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    };
                    resetBtn.Click += (_, _) =>
                    {
                        InvalidateGbaEdit();
                        CloseModal();
                        _ = RunSafe(async () =>
                        {
                            bool ok = await ShowConfirmAsync(
                                LocalizedText.T("client", "rtc_btn_reset_gba", "Reset RTC"),
                                LocalizedText.T("client", "rtc_reset_confirm_gba", "Reset the GBA S3511 RTC to 2000-01-01 00:00:00 (24h mode)?"),
                                destructive: true);
                            if (!ok) return;
                            await EnsureReadyForHardwareAsync();
                            var footer = new GbaRtcFooter(0, 1, 1, 0, 0, 0, 0, GbaRtcFooter.DefaultControl24Hour,
                                (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), IsReset: true);
                            await Task.Run(() => session.WriteGbaRtcToCart(footer));
                            rtcHasRead = true;
                            RtcCartText.Text = LocalizedText.T("client", "rtc_reset_gba_ok", "✓ RTC reset to 24h mode.");
                            AddLog(RtcCartText.Text);
                        });
                    };
                    body.Children.Add(resetBtn);
                },
                onClosed: InvalidateGbaEdit,
                (TM("btn_cancel", "Cancel"), "", () => { InvalidateGbaEdit(); CloseModal(); }),
                (LocalizedText.T("client", "rtc_btn_write", "Write RTC"), "primary", () =>
                {
                    string rawText = timeInput.Text?.Trim() ?? "";
                    InvalidateGbaEdit();
                    CloseModal();
                    _ = RunSafe(async () =>
                    {
                        if (!DateTime.TryParseExact(rawText, "yyyy-MM-dd HH:mm:ss",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var parsed) || parsed.Year is < 2000 or > 2099)
                            throw new InvalidOperationException(LocalizedText.T("client", "rtc_bad_format", "✗ Invalid format. Use yyyy-MM-dd HH:mm:ss."));
                        await EnsureReadyForHardwareAsync();
                        var target = GbaRtcFooter.FromDateTime(parsed, GbaRtcFooter.DefaultControl24Hour, setPmBit: true);
                        await Task.Run(() => session.WriteGbaRtcToCart(target));
                        rtcHasRead = true;
                        string ts = parsed.ToString("yyyy-MM-dd HH:mm:ss");
                        RtcCartText.Text = LocalizedText.Tf("client", "rtc_wrote_gba_ok", "✓ Wrote: {0}", ts);
                        AddLog(RtcCartText.Text);
                    });
                }));

            // 异步尝试读取硬件当前时间回填（离线、失败或用户已开始编辑时保持原值）
            if (session.PortName is not null && !busy)
            {
                _ = Task.Run(() =>
                {
                    try { return session.ReadGbaRtcFromCart(); }
                    catch { return null; }
                }).ContinueWith(t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion && t.Result is { } f && f.TryGetDateTime(out var dt))
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            if (modalClosed || userEdited || editGen != Volatile.Read(ref rtcEditModalGeneration)) return;
                            applyingBackfill = true;
                            try { timeInput.Text = dt.ToString("yyyy-MM-dd HH:mm:ss"); }
                            finally { applyingBackfill = false; }
                        });
                });
            }
            return;
        }

        // GBC / MBC3 RTC 手动设置与归零复位
        int mbcEditGen = Interlocked.Increment(ref rtcEditModalGeneration);
        bool mbcUserEdited = false;
        bool mbcModalClosed = false;
        bool mbcApplyingBackfill = false;

        var dayBox = new Avalonia.Controls.TextBox { Text = "0", Watermark = "0–511" };
        var hourBox = new Avalonia.Controls.TextBox { Text = DateTime.Now.Hour.ToString(), Watermark = "0–23" };
        var minBox = new Avalonia.Controls.TextBox { Text = DateTime.Now.Minute.ToString(), Watermark = "0–59" };
        var secBox = new Avalonia.Controls.TextBox { Text = DateTime.Now.Second.ToString(), Watermark = "0–59" };
        var haltChk = new Avalonia.Controls.CheckBox { Content = LocalizedText.T("client", "rtc_mbc3_halt", "Halt clock (bit6)"), IsChecked = false };

        void MarkMbcEdited(object? _, object? __)
        {
            if (!mbcApplyingBackfill) mbcUserEdited = true;
        }
        dayBox.TextChanged += MarkMbcEdited;
        hourBox.TextChanged += MarkMbcEdited;
        minBox.TextChanged += MarkMbcEdited;
        secBox.TextChanged += MarkMbcEdited;
        haltChk.IsCheckedChanged += MarkMbcEdited;

        void NudgeMbc3(int deltaSeconds)
        {
            mbcUserEdited = true;
            int d = int.TryParse(dayBox.Text, out var dv) ? dv : 0;
            int h = int.TryParse(hourBox.Text, out var hv) ? hv : 0;
            int m = int.TryParse(minBox.Text, out var mv) ? mv : 0;
            int s = int.TryParse(secBox.Text, out var sv) ? sv : 0;
            long total = ((long)d * 86400) + (h * 3600) + (m * 60) + s + deltaSeconds;
            total = ((total % (512L * 86400)) + (512L * 86400)) % (512L * 86400);
            dayBox.Text = (total / 86400).ToString();
            total %= 86400;
            hourBox.Text = (total / 3600).ToString();
            total %= 3600;
            minBox.Text = (total / 60).ToString();
            secBox.Text = (total % 60).ToString();
        }

        void InvalidateMbcEdit()
        {
            mbcModalClosed = true;
            Interlocked.Increment(ref rtcEditModalGeneration);
        }

        ShowModalWithCleanup(
            LocalizedText.T("client", "rtc_title_mbc3", "GBC MBC3 RTC"),
            body =>
            {
                body.Spacing = 8;
                var grid = new Avalonia.Controls.Grid
                {
                    ColumnDefinitions = Avalonia.Controls.ColumnDefinitions.Parse("*,*"),
                    RowDefinitions = Avalonia.Controls.RowDefinitions.Parse("Auto,Auto,Auto,Auto"),
                    ColumnSpacing = 8,
                    RowSpacing = 4,
                };
                grid.Children.Add(new Avalonia.Controls.TextBlock { Text = LocalizedText.T("client", "rtc_day_label", "Day (0–511)"), FontSize = 11 });
                var lblH = new Avalonia.Controls.TextBlock { Text = LocalizedText.T("client", "rtc_hour_label", "Hour (0–23)"), FontSize = 11 };
                Avalonia.Controls.Grid.SetColumn(lblH, 1); grid.Children.Add(lblH);
                Avalonia.Controls.Grid.SetRow(dayBox, 1); grid.Children.Add(dayBox);
                Avalonia.Controls.Grid.SetRow(hourBox, 1); Avalonia.Controls.Grid.SetColumn(hourBox, 1); grid.Children.Add(hourBox);
                var lblM = new Avalonia.Controls.TextBlock { Text = LocalizedText.T("client", "rtc_minute_label", "Minute (0–59)"), FontSize = 11 };
                Avalonia.Controls.Grid.SetRow(lblM, 2); grid.Children.Add(lblM);
                var lblS = new Avalonia.Controls.TextBlock { Text = LocalizedText.T("client", "rtc_second_label", "Second (0–59)"), FontSize = 11 };
                Avalonia.Controls.Grid.SetRow(lblS, 2); Avalonia.Controls.Grid.SetColumn(lblS, 1); grid.Children.Add(lblS);
                Avalonia.Controls.Grid.SetRow(minBox, 3); grid.Children.Add(minBox);
                Avalonia.Controls.Grid.SetRow(secBox, 3); Avalonia.Controls.Grid.SetColumn(secBox, 1); grid.Children.Add(secBox);
                body.Children.Add(grid);
                body.Children.Add(haltChk);

                var nudgeRow = new Avalonia.Controls.WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
                foreach (var (lbl, deltaSec) in new (string, int)[]
                {
                    ("-1d", -86400),
                    ("+1d", 86400),
                    ("-1h", -3600),
                    ("+1h", 3600),
                    ("+12h", 43200),
                })
                {
                    var b = new Avalonia.Controls.Button { Content = lbl, Margin = new Avalonia.Thickness(0, 0, 6, 4), Padding = new Avalonia.Thickness(8, 4) };
                    b.Click += (_, _) => NudgeMbc3(deltaSec);
                    nudgeRow.Children.Add(b);
                }
                body.Children.Add(nudgeRow);

                var resetZeroBtn = new Avalonia.Controls.Button
                {
                    Content = LocalizedText.T("client", "rtc_btn_reset_zero", "Reset to 0"),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                };
                resetZeroBtn.Click += (_, _) =>
                {
                    mbcUserEdited = true;
                    dayBox.Text = "0";
                    hourBox.Text = "0";
                    minBox.Text = "0";
                    secBox.Text = "0";
                    haltChk.IsChecked = false;
                };
                body.Children.Add(resetZeroBtn);
            },
            onClosed: InvalidateMbcEdit,
            (TM("btn_cancel", "Cancel"), "", () => { InvalidateMbcEdit(); CloseModal(); }),
            (LocalizedText.T("client", "rtc_btn_write", "Write RTC"), "primary", () =>
            {
                string ds = dayBox.Text?.Trim() ?? "0";
                string hs = hourBox.Text?.Trim() ?? "0";
                string ms = minBox.Text?.Trim() ?? "0";
                string ss = secBox.Text?.Trim() ?? "0";
                bool halt = haltChk.IsChecked == true;
                InvalidateMbcEdit();
                CloseModal();
                _ = RunSafe(async () =>
                {
                    if (!int.TryParse(ds, out int d) || d is < 0 or > 511 ||
                        !int.TryParse(hs, out int h) || h is < 0 or > 23 ||
                        !int.TryParse(ms, out int m) || m is < 0 or > 59 ||
                        !int.TryParse(ss, out int s) || s is < 0 or > 59)
                        throw new InvalidOperationException(LocalizedText.T("client", "rtc_mbc3_range_err", "Day 0–511, Hour 0–23, Min/Sec 0–59."));
                    byte flags = (byte)(((d >> 8) & 1) | (halt ? Mbc3RtcFooter.HaltFlag : 0));
                    ulong unix = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    var target = new Mbc3RtcFooter(
                        (byte)s, (byte)m, (byte)h, (ushort)d, flags,
                        (byte)s, (byte)m, (byte)h, (ushort)d, flags, unix);
                    await EnsureReadyForHardwareAsync();
                    await Task.Run(() => session.WriteMbc3RtcToCart(target));
                    rtcHasRead = true;
                    string summary = $"MBC3 RTC: Day {d} {h:00}:{m:00}:{s:00}" + (halt ? " (HALT)" : "");
                    RtcCartText.Text = summary;
                    AddLog(summary);
                });
            }));

        if (session.PortName is not null && !busy)
        {
            _ = Task.Run(() =>
            {
                try { return (Mbc3RtcFooter?)session.ReadMbc3RtcFromCart(); }
                catch { return null; }
            }).ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion && t.Result is { } mbc)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (mbcModalClosed || mbcUserEdited || mbcEditGen != Volatile.Read(ref rtcEditModalGeneration)) return;
                        mbcApplyingBackfill = true;
                        try
                        {
                            dayBox.Text = mbc.Days.ToString();
                            hourBox.Text = mbc.Hours.ToString();
                            minBox.Text = mbc.Minutes.ToString();
                            secBox.Text = mbc.Seconds.ToString();
                            haltChk.IsChecked = (mbc.DaysHighFlags & Mbc3RtcFooter.HaltFlag) != 0;
                        }
                        finally { mbcApplyingBackfill = false; }
                    });
                }
            });
        }
    }

    private async Task ReadGyroAsync()
    {
        await EnsureReadyForHardwareAsync();
        string text = await Task.Run(() =>
        {
            if (session.UsesOfficialGbaGpioGyro)
            {
                var og = session.ReadOfficialGbaGyroFromCart(
                    androidOfficialGyroZeroCalibrated ? androidOfficialGyroZero : OfficialGbaGyroSample.DefaultZeroCenter);
                if (og.IsDetected && !androidOfficialGyroZeroCalibrated)
                {
                    androidOfficialGyroZero = og.Adc12;
                    androidOfficialGyroZeroCalibrated = true;
                    og = og with { ZeroCenter = og.Adc12 };
                }
                return LocalizedText.Tf("client", "imu_gyro_read_official_fmt",
                    "GPIO Gyro: {0} °/s · ADC=0x{1:X3} ({1}) · Δ={2} · detected={3}",
                    og.EstimatedDegreesPerSecond.ToString("+0.0;-0.0;0.0"),
                    og.Adc12,
                    og.SignedDelta.ToString("+0;-0;0"),
                    og.IsDetected);
            }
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
                int consecutiveMisses = 0;
                const int LossThreshold = 3;
                while (!cts.Token.IsCancellationRequested)
                {
                    var reading = session.ReadActiveCartSensor(
                        proto,
                        androidOfficialGyroZeroCalibrated ? androidOfficialGyroZero : null);
                    string line;
                    if (reading.IsDetected)
                    {
                        consecutiveMisses = 0;
                        if (reading.Kind == CartridgeSensorKind.OfficialGbaGpioGyro && reading.OfficialGyro is { } og)
                        {
                            if (!androidOfficialGyroZeroCalibrated)
                            {
                                androidOfficialGyroZero = og.Adc12;
                                androidOfficialGyroZeroCalibrated = true;
                                og = og with { ZeroCenter = og.Adc12 };
                            }
                            line = LocalizedText.Tf("client", "imu_live_official_gyro_fmt",
                                "● Live GPIO Gyro: {0} °/s · ADC=0x{1:X3} ({1}) · Δ={2}",
                                og.EstimatedDegreesPerSecond.ToString("+0.0;-0.0;0.0"),
                                og.Adc12,
                                og.SignedDelta.ToString("+0;-0;0"));
                        }
                        else if (reading.Kind == CartridgeSensorKind.ChisSramGyro && reading.ChisGyro is { } g)
                        {
                            line = TMf("imu_live_gyro", "● Live Gyro: {0} · valid={1} · rawZ={2}",
                                g.DegreesPerSecond.ToString("+0.0;-0.0;0.0") + " °/s", g.Valid, g.RawZ);
                        }
                        else if (reading.Kind == CartridgeSensorKind.ChisSramTilt && reading.ChisTilt is { } t)
                        {
                            line = TMf("imu_live_tilt", "● Live Tilt: X={0} ({1:0.00}g) · Y={2} ({3:0.00}g)", t.X, t.Xg, t.Y, t.Yg);
                        }
                        else
                        {
                            line = TM("imu_no_response", "⚠ No sensor response");
                        }
                    }
                    else
                    {
                        consecutiveMisses++;
                        if (consecutiveMisses >= LossThreshold)
                        {
                            androidOfficialGyroZeroCalibrated = false;
                            line = LocalizedText.T("client", "imu_cart_removed", "⚠ Cartridge removed or sensor unresponsive (will resume on reinsert).");
                        }
                        else
                        {
                            await Task.Delay(120, cts.Token);
                            continue;
                        }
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

    private async Task ZeroOfficialGyroAsync()
    {
        await EnsureReadyForHardwareAsync();
        string text = await Task.Run(() =>
        {
            var og = session.ReadOfficialGbaGyroFromCart(OfficialGbaGyroSample.DefaultZeroCenter);
            if (!og.IsDetected)
                return LocalizedText.T("client", "imu_cart_removed", "⚠ Cartridge removed or sensor unresponsive (will resume on reinsert).");
            androidOfficialGyroZero = og.Adc12;
            androidOfficialGyroZeroCalibrated = true;
            return LocalizedText.Tf("client", "imu_zero_calibrated",
                "✓ Calibrated zero center to 0x{0:X3} ({1}).", og.Adc12, og.Adc12);
        });
        gyroHasRead = true;
        GyroText.Text = text;
        AddLog(text);
    }

    private async Task PulseOfficialRumbleAsync()
    {
        await EnsureReadyForHardwareAsync();
        await Task.Run(() => session.PulseOfficialGbaRumbleOnCart(120));
        string text = LocalizedText.T("client", "imu_rumble_pulsed", "✓ Pulsed rumble motor (120 ms).");
        gyroHasRead = true;
        GyroText.Text = text;
        AddLog(text);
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
