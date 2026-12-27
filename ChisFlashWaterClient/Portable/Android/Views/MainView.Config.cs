using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ChisFlashWaterClient.Services;

using AvButton = Avalonia.Controls.Button;
using AvCheckBox = Avalonia.Controls.CheckBox;
using AvColor = Avalonia.Media.Color;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private string? selectedHapticBankPath;
    private string? selectedHapticBankName;
    private HapticBankValidationResult? selectedHapticBankValidation;
    private HapticBankParseResult? selectedHapticBankParsed;
    private bool syncHapticOnBurn;
    private bool pickingHapticForConfig;

    private static string TC(string key, string fallback) => LocalizedText.T("client", key, fallback);
    private static string TCf(string key, string fallback, params object[] args) => LocalizedText.Tf("client", key, fallback, args);

    private void OpenCartridgeConfigModal()
    {
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (bundle is null || !bundle.Config.IsAvailable) return;

        string title = TMf("cfg_modal_title", "Cartridge Configuration · {0}", bundle.Entry.Revision);
        if (bundle.Config is HapticBankV2ConfigStrategy haptic)
        {
            OpenHapticBankConfigModal(bundle, haptic, title);
            return;
        }
        if (bundle.Config is VirtualClockConfigStrategy clock)
        {
            OpenVirtualClockConfigModal(bundle, clock, title);
        }
    }

    private static void AddConfigModalHeader(StackPanel body, CartridgeModuleBundle bundle)
    {
        var header = new StackPanel { Spacing = 3 };
        header.Children.Add(new TextBlock
        {
            Text = DefaultNorStrategy.LocalizedDisplayName(bundle.Entry),
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(new TextBlock
        {
            Text = TCf("cfg_power_label", "Power: {0}", CartridgePowerFormatter.FormatSummary(bundle.Power)),
            FontSize = 11,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(new TextBlock
        {
            Text = $"NOR: {bundle.Nor.Strategy} · {TC("cfg_lbl_save", "Save")}: {bundle.SaveIo.Strategy} · {TC("cfg_lbl_config", "Config")}: {bundle.Config.Strategy}",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Opacity = 0.9,
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Background = new SolidColorBrush(AvColor.FromArgb(24, 0, 105, 81)),
            Child = header,
        });
    }

    private void OpenVirtualClockConfigModal(CartridgeModuleBundle bundle, VirtualClockConfigStrategy clock, string title)
    {
        var modeCheck = new AvCheckBox { Content = TC("cfg_rtc_mode", "Clock mode"), IsChecked = true };
        var modeBox = new ComboBox
        {
            ItemsSource = new[]
            {
                TC("cfg_rtc_mode_virtual", "Virtual clock"),
                TC("cfg_rtc_mode_real", "Real clock"),
            },
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var speedCheck = new AvCheckBox { Content = TC("cfg_rtc_speed", "Clock speed"), IsChecked = true };
        var speedInput = new NumericUpDown
        {
            Minimum = 0m,
            Maximum = 1000m,
            Value = 10m,
            Increment = 1m,
            FormatString = "0.#",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var speedUnit = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 62,
            TextAlignment = TextAlignment.Right,
        };

        var skipCheck = new AvCheckBox { Content = TC("cfg_rtc_skip", "Skip on boot (hours)"), IsChecked = true };
        var skipInput = new NumericUpDown { Minimum = 0, Maximum = 100, Value = 2, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };

        var delayCheck = new AvCheckBox { Content = TC("cfg_rtc_delay", "Save delay (ms)"), IsChecked = true };
        var delayInput = new NumericUpDown { Minimum = 100, Maximum = 10000, Value = 1000, Increment = 100, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };

        var timeCheck = new AvCheckBox { Content = TC("cfg_rtc_sync_pc", "Sync PC date/time (SET_RTC_TO)"), IsChecked = false };

        var previewBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            FontFamily = new FontFamily("monospace"),
            FontSize = 11,
            MinHeight = 76,
            TextWrapping = TextWrapping.Wrap,
        };
        var byteStatus = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        string latestSavText = "";
        bool latestValid = false;

        void RefreshPreview()
        {
            modeBox.IsEnabled = modeCheck.IsChecked == true;
            speedInput.IsEnabled = speedCheck.IsChecked == true;
            skipInput.IsEnabled = skipCheck.IsChecked == true;
            delayInput.IsEnabled = delayCheck.IsChecked == true;

            uint? speedRaw = speedCheck.IsChecked == true && speedInput.Value is { } sv
                ? (uint)Math.Max(0, decimal.Round(sv * 10m))
                : null;
            speedUnit.Text = speedRaw switch
            {
                null => "—",
                0 => TC("cfg_rtc_paused", "Paused"),
                _ => $"{speedRaw.Value / 10d:0.#}×",
            };

            var opts = new VirtualRtcConfigOptions(
                BatteryMode: modeCheck.IsChecked == true ? modeBox.SelectedIndex : null,
                SpeedRaw: speedRaw,
                SkipHours: skipCheck.IsChecked == true && skipInput.Value is { } sk ? (int)decimal.Truncate(sk) : null,
                SaveDelayMs: delayCheck.IsChecked == true && delayInput.Value is { } dl ? (int)decimal.Truncate(dl) : null,
                DateTime: timeCheck.IsChecked == true ? DateTime.Now : null);

            var res = clock.BuildSavCommand(opts);
            latestSavText = res.Text;
            latestValid = res.IsValid;
            previewBox.Text = res.Text.TrimEnd('\n');
            if (res.IsValid)
            {
                byteStatus.Text = TCf("cfg_rtc_valid", "✓ Valid · {0} / {1} bytes", res.ByteCount, VirtualClockConfigStrategy.MaxSavBytes);
                byteStatus.Foreground = new SolidColorBrush(AvColor.FromRgb(0, 105, 81));
            }
            else
            {
                byteStatus.Text = "✗ " + (res.Error ?? TC("cfg_rtc_invalid_default", "Invalid config"));
                byteStatus.Foreground = new SolidColorBrush(AvColor.FromRgb(220, 38, 38));
            }
        }

        modeCheck.IsCheckedChanged += (_, _) => RefreshPreview();
        modeBox.SelectionChanged += (_, _) => RefreshPreview();
        speedCheck.IsCheckedChanged += (_, _) => RefreshPreview();
        speedInput.ValueChanged += (_, _) => RefreshPreview();
        skipCheck.IsCheckedChanged += (_, _) => RefreshPreview();
        skipInput.ValueChanged += (_, _) => RefreshPreview();
        delayCheck.IsCheckedChanged += (_, _) => RefreshPreview();
        delayInput.ValueChanged += (_, _) => RefreshPreview();
        timeCheck.IsCheckedChanged += (_, _) => RefreshPreview();

        ShowModal(title, body =>
        {
            AddConfigModalHeader(body, bundle);
            body.Children.Add(modeCheck);
            body.Children.Add(modeBox);
            body.Children.Add(speedCheck);
            var speedRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            speedRow.Children.Add(speedInput);
            Grid.SetColumn(speedUnit, 1);
            speedRow.Children.Add(speedUnit);
            body.Children.Add(speedRow);

            var presetRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 5 };
            (string Lbl, decimal Val)[] presets =
            [
                (TC("cfg_rtc_pause", "Pause"), 0m),
                ("1×", 1m),
                ("10×", 10m),
                ("100×", 100m),
            ];
            for (int i = 0; i < presets.Length; i++)
            {
                decimal val = presets[i].Val;
                var btn = new AvButton
                {
                    Content = presets[i].Lbl,
                    FontSize = 11,
                    Padding = new Thickness(4, 4),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                btn.Classes.Add("subtle");
                btn.Click += (_, _) => { speedCheck.IsChecked = true; speedInput.Value = val; };
                Grid.SetColumn(btn, i);
                presetRow.Children.Add(btn);
            }
            body.Children.Add(presetRow);

            body.Children.Add(skipCheck);
            body.Children.Add(skipInput);
            body.Children.Add(delayCheck);
            body.Children.Add(delayInput);
            body.Children.Add(timeCheck);
            body.Children.Add(previewBox);
            body.Children.Add(byteStatus);
            body.Children.Add(new TextBlock
            {
                Text = TC("cfg_rtc_import_hint", "Import the exported .sav file via Save Import; your original save is restored afterwards."),
                FontSize = 11,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap,
            });
            RefreshPreview();
        },
        (TM("btn_close", "Close"), "", CloseModal),
        (TM("cfg_btn_export_rtc", "Export Config .sav"), "primary", () =>
        {
            if (!latestValid || string.IsNullOrEmpty(latestSavText)) return;
            CloseModal();
            byte[] data = Encoding.UTF8.GetBytes(latestSavText);
            RequestFileSave("1.1V_RTC_Config.sav", "application/octet-stream", data, "1.1V_RTC_Config.sav",
                onSaved: () => AddLog(TMf("cfg_rtc_exported", "Exported 1.1V RTC config: {0}", "1.1V_RTC_Config.sav")));
        }));
    }

    private void OpenHapticBankConfigModal(CartridgeModuleBundle bundle, HapticBankV2ConfigStrategy haptic, string title)
    {
        var fileLabel = new TextBlock
        {
            Text = selectedHapticBankName is { Length: > 0 }
                ? TMf("cfg_haptic_selected_fmt", "Selected: {0}", selectedHapticBankName)
                : TM("cfg_haptic_none", "No haptic JSON selected"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        var statusText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        var syncCheck = new AvCheckBox
        {
            Content = TM("cfg_haptic_sync_burn", "Update haptics after burning games"),
            IsChecked = syncHapticOnBurn,
        };
        syncCheck.IsCheckedChanged += (_, _) => syncHapticOnBurn = syncCheck.IsChecked == true;

        void UpdateValidationText()
        {
            if (selectedHapticBankValidation is null)
            {
                statusText.Text = TCf("cfg_haptic_hint",
                    "Select a {0} {1}-slot bank file such as shared-50-slots.json.",
                    haptic.Format ?? "", haptic.ExpectedSlotCount);
                statusText.Foreground = new SolidColorBrush(AvColor.FromArgb(180, 100, 116, 139));
            }
            else if (selectedHapticBankValidation.IsValid)
            {
                string shaShort = selectedHapticBankValidation.Sha256 is { Length: > 16 } s
                    ? s[..16] + "…" : selectedHapticBankValidation.Sha256 ?? "—";
                int populated = selectedHapticBankParsed?.PopulatedCount ?? selectedHapticBankValidation.SlotCount;
                statusText.Text = TCf("cfg_haptic_valid_ext",
                    "✓ Loaded: {0} slots ({1} active) · {2} · SHA256 {3}",
                    selectedHapticBankValidation.SlotCount, populated, selectedHapticBankValidation.Schema ?? "json", shaShort);
                statusText.Foreground = new SolidColorBrush(AvColor.FromRgb(0, 105, 81));
            }
            else
            {
                statusText.Text = "✗ " + (selectedHapticBankValidation.Error ?? TC("cfg_haptic_invalid_default", "Invalid file format"));
                statusText.Foreground = new SolidColorBrush(AvColor.FromRgb(220, 38, 38));
            }
        }
        UpdateValidationText();

        ShowModal(title, body =>
        {
            AddConfigModalHeader(body, bundle);
            body.Children.Add(new TextBlock
            {
                Text = TCf("cfg_haptic_intro",
                    "Standalone haptic bank ({0} · {1} slots · {2}). Reads/writes only controller haptic slots, separate from ROM, point files and saves.",
                    haptic.Format ?? "", haptic.ExpectedSlotCount, haptic.Protocol ?? ""),
                FontSize = 11,
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(fileLabel);
            body.Children.Add(statusText);

            var pickBtn = new AvButton
            {
                Content = TM("cfg_btn_pick_haptic", "Choose JSON…"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            pickBtn.Classes.Add("subtle");
            pickBtn.Click += (_, _) =>
            {
                pickingHapticForConfig = true;
                CloseModal();
                App.Activity?.OpenDocumentPicker(MainActivity.RequestHapticBankCode, "*/*");
            };
            body.Children.Add(pickBtn);
            body.Children.Add(syncCheck);
            if (hapticsHasRead)
            {
                body.Children.Add(new TextBlock
                {
                    Text = HapticsText.Text,
                    FontSize = 11,
                    Opacity = 0.85,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            if (!string.IsNullOrWhiteSpace(haptic.NotReadyReason))
            {
                body.Children.Add(new TextBlock
                {
                    Text = "ⓘ " + haptic.NotReadyReason,
                    FontSize = 11,
                    Opacity = 0.68,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        },
        (TM("cfg_btn_read_haptic", "Read Status"), "", () =>
        {
            CloseModal();
            _ = RunSafe(async () =>
            {
                await QueryHapticsAsync();
                OpenCartridgeConfigModal();
            });
        }),
        (TM("btn_close", "Close"), "", CloseModal),
        (TM("cfg_btn_write_haptic", "Write Haptics"), "primary", () =>
        {
            if (selectedHapticBankParsed is not { } parsed)
            {
                ShowNoticeModal(title, TM("cfg_haptic_none", "No haptic JSON selected"));
                return;
            }
            CloseModal();
            _ = RunSafe(() => WriteParsedHapticBankAsync(parsed, selectedHapticBankName ?? "haptics.json"), showProgress: true);
        }));
    }

    private async Task HandleHapticBankPickedInConfigAsync(Android.Net.Uri uri)
    {
        pickingHapticForConfig = false;
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "haptics.json");
        string cachedPath = await act.CopyUriToCacheAsync(uri, name, "configs");
        string json = await File.ReadAllTextAsync(cachedPath);
        selectedHapticBankPath = cachedPath;
        selectedHapticBankName = name;
        activeWorkspacePaths.Add(cachedPath);

        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        string? schemaFallback = bundle?.Config.Format;
        try
        {
            var parsed = HapticBankCodec.ParseBankJson(json);
            selectedHapticBankParsed = parsed;
            selectedHapticBankValidation = new(true, null, parsed.Schema ?? schemaFallback, parsed.Sha256, parsed.Capacity, parsed.FileCrcs.Count);
            hapticsHasRead = true;
            HapticsText.Text = TMf("cfg_haptic_selected_fmt", "Selected: {0}", $"{name} ({parsed.PopulatedCount}/{parsed.Capacity})");
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
        {
            selectedHapticBankParsed = null;
            selectedHapticBankValidation = new(false, ex.Message);
        }

        UpdateCartInfoText();
        OpenCartridgeConfigModal();
    }

    private async Task WriteParsedHapticBankAsync(HapticBankParseResult parsed, string label, bool requireConfirm = true)
    {
        await EnsureReadyForHardwareAsync();
        if (requireConfirm)
        {
            bool ok = await ShowConfirmAsync(
                TM("haptics_write_title", "Write 1.2L Haptic Bank"),
                TMf("haptics_write_msg", "Write \"{0}\" ({1}/{2} slots) to the cartridge haptic bank?",
                    label, parsed.PopulatedCount, parsed.Capacity),
                destructive: true);
            if (!ok) return;
        }

        var ct = activeCts?.Token ?? CancellationToken.None;
        await Task.Run(() => session.WriteHapticsBankToCart(parsed.Slots, (slotId, totalSlots, word, totalWords) =>
        {
            double pct = totalSlots <= 0 ? 0 : slotId == 0 ? 0 : ((slotId - 1) + (double)word / totalWords) / totalSlots * 100.0;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ProgressHost.IsVisible) ShowProgressBanner(true);
                ProgressBarMain.IsIndeterminate = false;
                ProgressBarMain.Value = Math.Clamp(pct, 0, 100);
                if (slotId > 0)
                    ProgressStageText.Text = TMf("cfg_haptic_progress_fmt", "Writing slot #{0}/{1} (word {2}/{3})…", slotId, totalSlots, word, totalWords);
            });
        }, ct), ct);

        hapticsHasRead = true;
        HapticsText.Text = TMf("haptics_written", "Wrote haptic bank: {0} ({1}/{2} slots)",
            label, parsed.PopulatedCount, parsed.Capacity);
        AddLog(TMf("cfg_haptic_done_fmt", "Wrote {0} haptic slots.", parsed.Capacity));
    }

    private async Task TrySyncHapticAfterBurnAsync(CancellationToken ct)
    {
        if (!syncHapticOnBurn) return;
        var bundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (bundle?.Config is not HapticBankV2ConfigStrategy) return;

        if (selectedHapticBankParsed is not { } parsed)
        {
            AddLog(TM("cfg_haptic_sync_skipped", "Auto haptic sync is enabled, but no valid JSON is selected; skipped."));
            return;
        }

        try
        {
            await WriteParsedHapticBankAsync(parsed, selectedHapticBankName ?? "haptics.json", requireConfirm: false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            string warn = TMf("cfg_haptic_sync_failed", "ROM burn succeeded, but haptic bank write failed: {0}", ex.Message);
            AddLog(warn);
            throw new InvalidOperationException(warn, ex);
        }
    }
}
