using Avalonia.Controls;
using Avalonia.Threading;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private GameRow SelectedGame(bool allowEmpty = false) =>
        Selected is { Index: >= 0, Disabled: false } row && (!row.Empty || allowEmpty) ? row
            : throw new InvalidOperationException(TClient("desk_select_game_first", "Select a game first."));

    private async Task AddGames(bool replace)
    {
        int? index = replace && Selected?.Empty != true ? SelectedGame().Index : null;
        if (replace && session.IsFixed) index = SelectedGame(true).Index;
        string[] extensions = session.IsMix ? ["nes", "md", "gen", "smd", "sfc", "smc", "bin", "zip"] :
            session.IsGb ? ["gb", "gbc", "bin", "zip"] : ["gba", "agb", "bin", "zip"];
        var files = await Pick(replace ? TClient("desk_replace_rom_title", "Replace ROM") : TClient("desk_add_rom_title", "Add ROM"), !replace, extensions);
        await Task.Run(() => session.Import(files, index));
        AddLog(TClient("desk_added_ws", "Added to workspace") + " · " + string.Join(", ", files.Select(Path.GetFileName)));
    }

    private async Task<int> ReadSize()
    {
        int[] sizes = [512 * 1024, 1 << 20, 2 << 20, 4 << 20, 8 << 20, 16 << 20, 32 << 20];
        int index = await Choose(TClient("desk_select_read_len", "Select ROM read length"),
            sizes.Select(i => i < 1048576 ? "512 KiB" : $"{i >> 20} MiB").ToList(), 3);
        if (session.Scan is { IsOfficialMaskRomDetected: false, Geometry: { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } geometry } &&
            sizes[index] > geometry.DeviceSizeBytes)
            throw new InvalidDataException(TClient("desk_read_len_exceed", "The read length exceeds NOR capacity."));
        return sizes[index];
    }

    private async Task ResolveHead()
    {
        if (!session.HeadAtRisk) return;
        int answer = await Ask(TClient("desk_head_title", "Installed single game"),
            TfClient("desk_head_overwrite", "Programming the menu will overwrite “{0}”. Export it first?", session.HeadName),
            false, TClient("desk_export", "Export"), TClient("desk_skip", "Skip"), TClient("desk_cancel", "Cancel"));
        if (answer is not (1 or 2)) throw new OperationCanceledException();
        if (answer == 1)
        {
            int length = session.AutomaticGbLinkRead ? 0 : await ReadSize();
            string path = await Destination(TClient("desk_export_rom", "Export ROM"), session.HeadName, "gba");
            await Task.Run(() => Form1.SaveFile(path, session.ReadHead(length)));
            AddLog(path);
        }
    }

    private async Task AddMenu()
    {
        if (session.IsFixed)
        {
            string file = (await Pick(TClient("desk_choose_menu_title", "Choose menu"), false, "gb", "gbc", "bin"))[0];
            await Task.Run(() => session.ChooseMenu(0, file));
            return;
        }
        if (!session.CanHaveMenu) throw new InvalidOperationException(TClient("desk_select_multicart", "Select a multicart profile."));
        int choice = await Choose(TClient("desk_choose_menu_title", "Choose menu"), session.IsGb ? ["English", "中文"] :
            ["NS", "NS Lite", "LK", TClient("desk_custom_menu", "Custom menu…")]);
        string? custom = choice == 3 ? (await Pick(TClient("desk_choose_menu_title", "Choose menu"), false, "gba"))[0] : null;
        bool acknowledge = session.HeadAtRisk;
        if (acknowledge) await ResolveHead();
        await Task.Run(() => session.ChooseMenu(choice, custom));
        if (acknowledge) session.AcknowledgeHead();
    }

    private Task RemoveSelected()
    {
        if (Selected is not { Empty: false } row) throw new InvalidOperationException(TClient("desk_select_remove", "Select an item to remove."));
        session.Remove(row.Index);
        return Task.CompletedTask;
    }

    private Task ClearWorkspace() { session.Clear(); return Task.CompletedTask; }

    private async Task Shift(int direction)
    {
        int index = SelectedGame().Index;
        await Run(() => { session.Move(index, direction); return Task.CompletedTask; });
        Games.SelectedItem = Games.Items.OfType<GameRow>().FirstOrDefault(r => r.Index == index + direction);
    }

    private async Task ExportGame()
    {
        var row = SelectedGame();
        int? length = session.NeedsReadSize(row.Index) ? await ReadSize() : null;
        var path = await Destination(TClient("desk_export_rom", "Export ROM"), row.Title, session.GameExtension(row.Index));
        var token = operation!.Token;
        await Task.Run(() => Form1.SaveFile(path, session.ReadGame(row.Index, token, size: length)));
        AddLog(path);
    }

    private async Task ExportImage()
    {
        var path = await Destination(TClient("desk_export_image", "Export image"), "ChisFlash", session.ImageExtension);
        var token = operation!.Token;
        await Task.Run(() => session.ExportImage(path, token));
        AddLog(path);
    }

    private async Task ExportSave()
    {
        var row = session.IsMix ? null : SelectedGame();
        int? length = null;
        if (session.OfficialEeprom && session.Scan?.DetectedGbaEepromBytes is null && row?.Installed == true)
        {
            int choice = await Choose(TClient("desk_choose_save_size", "Choose save size"),
                [TClient("desk_auto", "Automatic"), "512 B", "8 KiB"]);
            length = choice switch { 1 => 512, 2 => 8192, _ => null };
        }
        else if (session.OfficialMbc7 && row?.Installed == true)
        {
            int choice = await Choose(TClient("desk_choose_save_size", "Choose save size"),
                ["256 B (2K)", "512 B (4K)"]);
            length = choice == 1 ? 512 : 256;
        }
        else if (!session.IsMtpSession && !session.IsOfficialGba && !session.IsOfficialGbc && !session.IsMix && !session.IsGb && row!.Installed)
        {
            int[] sizes = [0, 8, 32, 64, 128];
            var names = sizes.Select(i => i == 0 ? TClient("desk_auto", "Automatic") : $"{i} KiB").ToList();
            int choice = await Choose(TClient("desk_choose_save_size", "Choose save size"), names);
            length = choice == 0 ? null : sizes[choice] * 1024;
        }
        string path = await Destination(TClient("desk_export_save", "Export save"), row?.Title ?? "MIX", session.IsMix ? "json" : "sav");
        var token = operation!.Token;
        await Task.Run(() => Form1.SaveFile(path, session.ExportSave(row?.Index ?? -1, length, token)));
        AddLog(path);
    }

    private async Task ImportSave()
    {
        int index = session.IsMix ? -1 : SelectedGame().Index;
        string file = (await Pick(TClient("desk_import_save_title", "Import save"), false, session.IsMix ? "json" : "sav"))[0];
        var token = operation!.Token;
        await Task.Run(() => session.ImportSave(index, file, token));
        AddLog(TClient("desk_imported_save", "Imported save") + " · " + Path.GetFileName(file));
    }

    private async Task ChooseCover()
    {
        var row = SelectedGame();
        session.EnsureCanEditCover(row.Index);
        var path = (await Pick(TClient("desk_choose_cover_title", "Choose cover"), false, "png", "jpg", "jpeg", "bmp", "webp"))[0];
        await Task.Run(() => session.SetCover(row.Index, path));
    }

    private Task ClearCover()
    {
        var row = SelectedGame();
        session.EnsureCanEditCover(row.Index);
        session.SetCover(row.Index, null);
        return Task.CompletedTask;
    }

    private async Task ChooseBackground()
    {
        string path = (await Pick(TClient("desk_choose_bg_title", "Choose a 240 × 160 LK background"), false, "png", "bmp"))[0];
        await Task.Run(() => session.SetBackground(path));
    }

    private async Task ChooseFont()
    {
        string path = (await Pick(TClient("desk_choose_font_title", "Select menu font"), false, "ttf", "otf", "bdf"))[0];
        if (GbcFontService.FindFontPath(path) is null)
            throw new InvalidDataException(TClient("desk_font_12px", "Select a 12 px menu font."));
        session.FontPath = path;
        Services.AppConfigService.SaveGbcFontName(path);
        AddLog(Path.GetFileName(path));
    }

    private async Task SyncMenu()
    {
        var token = operation!.Token;
        var releases = await Services.GbaMenuSync.GetReleasesAsync(token);
        int selected = await Choose(TClient("desk_sync_menu_title", "Choose NS and NS Lite release"),
            releases.Select(r => r.Tag + (r.IsPrerelease ? " · Preview" : "")).ToList());
        await Services.GbaMenuSync.SyncAsync(releases[selected], cancellationToken: token);
        AddLog(TClient("desk_menus_synced", "Menus synced. Select a menu again to use the new version.") + " " + releases[selected].Tag);
    }

    private async Task ProgramCard()
    {
        session.EnsureWritableGbaRom();
        var activeBundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (activeBundle is { Nor.IsReadOnly: true })
            throw new InvalidOperationException(activeBundle.Nor.ValidateRomCount(1).Error
                ?? TClient("strat_rom_readonly_generic", "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only)."));

        string description = session.DescribeWrite();
        if (session.HasMenu && session.HeadAtRisk)
        {
            await ResolveHead();
            session.AcknowledgeHead();
        }
        if (!await Confirm(description, true)) throw new OperationCanceledException();
        var token = operation!.Token;
        var burnWatch = System.Diagnostics.Stopwatch.StartNew();
        try { await Task.Run(() => session.Burn(token)); }
        catch
        {
            if (!session.IsMtpSession) session.InvalidateAfterFailedWrite();
            throw;
        }
        AddLog(TClient("desk_burn_done", "Programming complete."));

        if (syncHapticOnBurn &&
            CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString())?.Config is HapticBankV2ConfigStrategy)
        {
            if (selectedHapticBankParsed is not { } bank)
            {
                AddLog(TClient("cfg_haptic_burn_sync_no_file", "Update haptics after burn is checked, but no haptic file is selected; skipped."));
            }
            else
            {
                AddLog(TfClient("cfg_haptic_burn_sync_start", "ROM burned. Writing {0} haptic slots…", bank.Capacity));
                try
                {
                    await Task.Run(() => session.WriteHapticsBankToCart(bank.Slots, (slotId, totalSlots, word, totalWords) =>
                    {
                        double pct = totalSlots <= 0 ? 0 : slotId == 0 ? 0 : ((slotId - 1) + (double)word / totalWords) / totalSlots * 100.0;
                        Dispatcher.UIThread.Post(() =>
                        {
                            ShowProgress(new TransferProgress(
                                slotId > 0
                                    ? TfClient("cfg_haptic_write_progress", "Writing slot #{0}/{1} (word {2}/{3})…", slotId, totalSlots, word, totalWords)
                                    : TfClient("cfg_haptic_burn_sync_start", "ROM burned. Writing {0} haptic slots…", totalSlots),
                                pct, 0, TimeSpan.Zero));
                        });
                    }, token), token);
                    AddLog(TfClient("cfg_haptic_burn_sync_done", "✓ Haptic slots updated after burn ({0} slots).", bank.Capacity));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    string warn = TfClient("cfg_haptic_burn_sync_failed", "⚠ ROM burn succeeded, but haptic bank write failed: {0}", ex.Message);
                    AddLog(warn);
                    throw new InvalidOperationException(warn, ex);
                }
            }
        }

        burnWatch.Stop();
        TimeSpan burnElapsed = burnWatch.Elapsed;
        long burnBytes = session.OperationBytes;
        string elapsedText = $"{burnElapsed.TotalSeconds:F1}s";
        string rateDetail = elapsedText;
        if (burnBytes > 0 && burnElapsed.TotalSeconds >= 0.05)
        {
            double bps = burnBytes / burnElapsed.TotalSeconds;
            string speedStr = bps >= 1048576.0 ? $"{bps / 1048576.0:F2} MiB/s" : $"{bps / 1024.0:F1} KiB/s";
            rateDetail = $"{elapsedText} · {speedStr}";
        }
        string rateText = TfClient("desk_burn_rate_done", "Done · {0}", rateDetail);

        // 烧录完成后自动执行一次重新扫描（保留当前卡型，重扫失败不覆盖烧录成功状态）。
        string rescanMsg = TClient("desk_burn_rescanning", "Programming complete. Rescanning cartridge…");
        AddLog(TClient("desk_burn_rescan_start", "Programming complete. Rescanning cartridge automatically…"));
        ShowProgress(new TransferProgress(rescanMsg, null, 0, burnElapsed));
        bool rescanOk = false;
        try
        {
            await session.AnalyzeAsync(configuration: true, preserveProfile: true);
            lastMbc3Rtc = session.Scan?.DetectedGbcRtcFooter;
            if (!session.HasCartResponse)
                throw new IOException(TClient("desk_no_nor_id", "No valid NOR ID."));
            rescanOk = true;
            AddLog(TClient("desk_burn_rescan_done", "Automatic post-burn rescan complete."));
        }
        catch (OperationCanceledException)
        {
            AddLog(TClient("desk_burn_rescan_cancelled", "Programming complete. Automatic rescan skipped."));
        }
        catch (Exception ex)
        {
            string reason = session.IsMtpSession ? ex.Message : ex.GetBaseException().Message;
            AddLog(TfClient("desk_burn_rescan_failed", "Programming complete, but automatic rescan failed: {0}", reason));
        }

        pendingCompletionNotice = rescanOk
            ? new(FooterNoticeKind.Success,
                TfClient("desk_burn_done_rescanned", "✓ Burn complete · Rescanned ({0})", elapsedText),
                rateText,
                TClient("desk_burn_badge_done", "✓ Burn complete"))
            : new(FooterNoticeKind.Warning,
                TfClient("desk_burn_done_rescan_warn", "✓ Burn complete ({0}) · Auto-rescan failed, analyze manually", elapsedText),
                rateText,
                TClient("desk_burn_badge_warn", "✓ Burn complete (rescan)"));
    }

    private async Task Maintain(Maintenance action)
    {
        session.EnsureWritableGbaRom();
        if (session.IsMtpSession) throw new NotSupportedException(MtpCartridgeSession.Text("mtp_maintenance"));
        if (session.Scan?.HasNorId != true) throw new InvalidOperationException(TClient("desk_analyze_first", "Analyze the cartridge first."));
        if (action == Maintenance.RebuildMix && !session.IsMix) throw new InvalidOperationException(TClient("desk_select_mix", "Select the MIX profile."));
        string impact = action switch
        {
            Maintenance.EraseNor => TClient("desk_erase_nor_warn", "Permanently erase the entire NOR, including ROMs, menus and saves stored in NOR."),
            Maintenance.EraseConfiguration => session.IsGb
                ? TClient("desk_erase_cfg_gb", "Erase the first 1 MiB of menu and configuration data.")
                : TClient("desk_erase_cfg_gba", "Erase the first 4 MiB, including any menu, ROM and save data in this range."),
            Maintenance.UnlockPpb => TClient("desk_unlock_ppb_warn", "Clear persistent sector protection to make the NOR writable."),
            _ => TClient("desk_rebuild_mix_warn", "Rebuild and write the MIX directory configuration."),
        };
        if (!await Confirm($"{session.PortName} · {session.Scan.ChipName}\n{impact}", true)) throw new OperationCanceledException();
        var token = operation!.Token;
        try { await Task.Run(() => session.Maintain(action, token)); }
        catch { session.InvalidateAfterFailedWrite(); throw; }
        AddLog(TClient("desk_maint_done", "Cartridge maintenance complete."));
    }
}
