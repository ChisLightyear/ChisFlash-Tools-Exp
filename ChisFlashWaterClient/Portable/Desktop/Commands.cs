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
        if (session.IsFlashGbxSession && session.ActiveFlashGbxConfig is { } fgCfg)
        {
            string[] fgbxExt = fgCfg.IsDmg ? ["gb", "gbc", "bin"] : ["gba", "agb", "bin"];
            var fgbxPicked = await Pick(TClient("desk_add_rom_title", "Add ROM"), false, fgbxExt);
            if (fgbxPicked.Length > 0)
                await Task.Run(() => session.StageFlashGbxRom(fgbxPicked[0]));
            return;
        }
        int? index = replace && Selected?.Empty != true ? SelectedGame().Index : null;
        if (replace && session.IsFixed) index = SelectedGame(true).Index;
        string[] extensions = session.IsMix ? ["nes", "md", "gen", "smd", "sfc", "smc", "bin", "zip"] :
            session.IsGb ? ["gb", "gbc", "bin", "zip"] : ["gba", "agb", "bin", "zip"];
        var picked = await Pick(replace ? TClient("desk_replace_rom_title", "Replace ROM") : TClient("desk_add_rom_title", "Add ROM"), !replace, extensions);
        var files = replace ? picked : RomArchiveImportService.SortPathsNaturally(picked);
        var report = await Task.Run(() => session.ImportWithReport(files, index));
        if (report.AddedCount > 0)
            AddLog(TClient("desk_added_ws", "Added to workspace") + " · " + string.Join(", ", report.AddedNames));
        if (report.SkippedDuplicates.Count > 0 || report.FailedFiles.Count > 0)
            AddLog(TfClient("desk_import_summary_fmt", "Import result: {0} added, {1} duplicate skipped, {2} failed",
                report.AddedCount, report.SkippedDuplicates.Count, report.FailedFiles.Count));
        StartAutoOnlineCoverFetchIfNeeded();
        await PromptCoverCsvNormalizationIfNeededAsync();
    }

    private async Task PromptCoverCsvNormalizationIfNeededAsync()
    {
        if (SuppressSystemNotifications) return;
        if (session.CheckCoverCatalogSchemaIssueOnce() is not { } issue) return;
        int choice = await Ask(
            TClient("desk_cover_csv_issue_title", "Non-standard Cover Index CSV Detected"),
            TfClient("desk_cover_csv_issue_msg",
                "Detected covers/cover_index.csv is missing standard column(s): {0}.\n\nYour original file will NOT be modified (the app automatically handles it in memory). Would you like to create a new standalone normalized CSV file (game_code, canonical_title, cover_file, primary_for_code) so you can place cover images and replace it yourself?",
                string.Join(", ", issue.MissingColumns)),
            false,
            TClient("desk_cover_csv_create_btn", "Create Standard CSV"),
            TClient("desk_cancel", "Cancel"));
        if (choice != 1) return;
        string created = session.CreateNormalizedCoverCsvBesideSource(issue);
        int openChoice = await Ask(
            TClient("desk_cover_csv_created_title", "Standard Cover Index Created"),
            TfClient("desk_cover_csv_created_msg",
                "Created file:\n{0}\n\nYour original cover_index.csv was left untouched. You can place matching images (e.g. BPEE.png) in the covers/ folder and replace the original CSV whenever you wish.",
                created),
            false,
            TClient("desk_cover_csv_open_folder", "Open Covers Folder"),
            TClient("desk_ok", "OK"));
        if (openChoice == 1 && Path.GetDirectoryName(created) is { Length: > 0 } dir)
            OpenDirectoryEnsured(dir);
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
        if (session.IsSuperChisSession)
        {
            string file = (await Pick(TClient("superchis_menu_update_fw", "Update SuperFW firmware…"), false, "fw", "gba", "bin"))[0];
            await Task.Run(() => session.ChooseSuperChisFirmware(file));
            return;
        }
        if (session.IsFixed)
        {
            string file = (await Pick(TClient("desk_choose_menu_title", "Choose menu"), false, "gb", "gbc", "bin"))[0];
            await Task.Run(() => session.ChooseMenu(0, file));
            return;
        }
        if (!session.CanHaveMenu) throw new InvalidOperationException(TClient("desk_select_multicart", "Select a multicart profile."));
        if (session.IsGb)
        {
            int gbChoice = await Choose(TClient("desk_choose_menu_title", "Choose menu"), ["English", "中文"],
                session.PreferredGbcMenuChoiceIndex);
            await Task.Run(() => session.ChooseMenu(gbChoice, null));
            return;
        }
        var menus = session.AvailableGbaMenus();
        var options = menus.Select(m => m.DisplayName).Append(TClient("desk_custom_menu", "Custom menu…")).ToList();
        int choice = await Choose(TClient("desk_choose_menu_title", "Choose menu"), options,
            session.GetPreferredGbaMenuIndex(menus));
        bool isCustom = choice == menus.Count;
        string? custom = isCustom ? (await Pick(TClient("desk_choose_menu_title", "Choose menu"), false, "gba"))[0] : null;
        bool acknowledge = session.HeadAtRisk;
        if (acknowledge) await ResolveHead();
        if (isCustom)
            await Task.Run(() => session.ChooseMenu(3, custom));
        else
            await Task.Run(() => session.ChooseGbaMenu(menus[choice]));
        if (acknowledge) session.AcknowledgeHead();
    }

    private Task RemoveSelected()
    {
        if (session.IsFlashGbxSession)
        {
            session.ClearFlashGbxDraft();
            return Task.CompletedTask;
        }
        if (Selected is not { Empty: false } row) throw new InvalidOperationException(TClient("desk_select_remove", "Select an item to remove."));
        session.Remove(row.Index);
        return Task.CompletedTask;
    }

    private async Task DeleteSelectedMappingOnly()
    {
        var row = SelectedGame();
        string message = session.DescribeDeleteMappingOnly(row.Index);
        if (!await Confirm(message, true)) throw new OperationCanceledException();
        session.DeleteMappingOnly(row.Index);
    }

    private async Task ExportChipSave()
    {
        var chip = session.DescribeChipSave();
        if (!chip.CanExport) throw new InvalidOperationException(chip.Reason);
        string path = await Destination(TClient("desk_export_save", "Export save"), chip.EntryTitle, "sav");
        var token = operation!.Token;
        var (_, data) = await Task.Run(() => session.ExportChipSave(token));
        await Task.Run(() => Form1.SaveFile(path, data));
        AddLog(path);
    }

    private async Task ImportChipSave()
    {
        var chip = session.DescribeChipSave();
        if (!chip.CanImport) throw new InvalidOperationException(chip.Reason);
        string file = (await Pick(TClient("desk_import_save_title", "Import save"), false, "sav"))[0];
        var token = operation!.Token;
        await Task.Run(() => session.ImportChipSave(file, token));
        AddLog(TClient("desk_imported_save", "Imported save") + " · " + Path.GetFileName(file));
    }

    private async Task ClearChipSave()
    {
        var chip = session.DescribeChipSave();
        if (!chip.CanClear) throw new InvalidOperationException(chip.Reason);
        var token = operation!.Token;
        string title = await Task.Run(() => session.ClearChipSave(token));
        AddLog(title);
    }

    private async Task ClearWorkspace()
    {
        if (session.IsFlashGbxSession)
        {
            session.ClearFlashGbxDraft();
            return;
        }
        if (session.RequiresClearWorkspaceConfirm(out _, out string msg) && !await Confirm(msg, true))
            return;
        session.Clear();
    }

    private Task ToggleSelectedMixGameEnabled()
    {
        int index = SelectedGame().Index;
        session.SetMixGameEnabled(index, !session.IsMixGameEnabled(index));
        return Task.CompletedTask;
    }

    private async Task Shift(int direction)
    {
        int index = SelectedGame().Index;
        await Run(() => { session.Move(index, direction); return Task.CompletedTask; });
        Games.SelectedItem = Games.Items.OfType<GameRow>().FirstOrDefault(r => r.Index == index + direction);
    }

    private async Task SortWorkspaceByTitle(bool? ascending)
    {
        int selectedIdx = Selected is { Index: >= 0, Empty: false } row ? row.Index : -1;
        int nextSelected = selectedIdx;
        await Run(() =>
        {
            var res = session.SortGamesByTitle(ascending, selectedIdx);
            nextSelected = res.NewSelectedIndex;
            return Task.CompletedTask;
        });
        if (nextSelected >= 0)
            Games.SelectedItem = Games.Items.OfType<GameRow>().FirstOrDefault(r => r.Index == nextSelected);
    }

    private async Task ExportGame()
    {
        if (Selected?.Index == -1 && session.IsSuperChisSession)
        {
            await ExportSuperChisFirmware();
            return;
        }
        if (Selected?.Index == -1 && session.CanExportFixedMenuSlot())
        {
            var (suggested, data) = session.ExportFixedMenuSlot();
            var menuPath = await Destination(TClient("desk_export_rom", "Export ROM"), suggested, "gb");
            await Task.Run(() => Form1.SaveFile(menuPath, data));
            AddLog(menuPath);
            return;
        }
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
        if (session.IsFlashGbxSession)
        {
            var fgChoices = session.GetExportSaveLengthChoices(-1);
            int? fgLen = null;
            if (fgChoices.Count > 0)
            {
                int fgChoice = await Choose(TClient("desk_choose_save_size", "Choose save size"),
                    fgChoices.Select(c => c.Label).ToList());
                fgLen = fgChoices[fgChoice].Bytes;
            }
            string defaultName = session.ActiveFlashGbxConfig?.PrimaryName ?? "FlashGBX";
            string fgPath = await Destination(TClient("desk_export_save", "Export save"), defaultName, "sav");
            var fgToken = operation!.Token;
            await Task.Run(() => Form1.SaveFile(fgPath, session.ExportSave(-1, fgLen, fgToken)));
            AddLog(fgPath);
            return;
        }
        if (session.IsSuperChisSession)
        {
            var scChoices = session.GetExportSaveLengthChoices(-1);
            int? scLen = null;
            if (scChoices.Count > 0)
            {
                int scChoice = await Choose(TClient("desk_choose_save_size", "Choose save size"),
                    scChoices.Select(c => c.Label).ToList());
                scLen = scChoices[scChoice].Bytes;
            }
            string scPath = await Destination(TClient("desk_export_save", "Export save"), "SuperChis_FRAM", "sav");
            var scToken = operation!.Token;
            await Task.Run(() => Form1.SaveFile(scPath, session.ExportSave(-1, scLen, scToken)));
            AddLog(scPath);
            return;
        }
        var row = session.IsMix ? null : SelectedGame();
        int? length = null;
        if (row is { Installed: true })
        {
            var choices = session.GetExportSaveLengthChoices(row.Index);
            if (choices.Count > 0)
            {
                int choice = await Choose(TClient("desk_choose_save_size", "Choose save size"),
                    choices.Select(c => c.Label).ToList());
                length = choices[choice].Bytes;
            }
        }
        string path = await Destination(TClient("desk_export_save", "Export save"), row?.Title ?? "MIX", session.IsMix ? "json" : "sav");
        var token = operation!.Token;
        await Task.Run(() => Form1.SaveFile(path, session.ExportSave(row?.Index ?? -1, length, token)));
        AddLog(path);
    }

    private async Task ImportSave()
    {
        int index = session.IsMix || session.IsSuperChisSession || session.IsFlashGbxSession ? -1 : SelectedGame().Index;
        string file = (await Pick(TClient("desk_import_save_title", "Import save"), false, session.IsMix ? "json" : "sav"))[0];
        var token = operation!.Token;
        await Task.Run(() => session.ImportSave(index, file, token));
        AddLog(TClient("desk_imported_save", "Imported save") + " · " + Path.GetFileName(file));
    }

    private CancellationTokenSource? autoCoverCts;

    private void CancelAutoOnlineCoverFetch()
    {
        if (autoCoverCts is null) return;
        try { autoCoverCts.Cancel(); } catch { }
        autoCoverCts.Dispose();
        autoCoverCts = null;
    }

    private void StartAutoOnlineCoverFetchIfNeeded()
    {
        if (SuppressSystemNotifications || session.IsGb || session.IsMix || session.IsSingle || session.IsSuperChisSession) return;
        if (!session.CanBatchMatchCovers) return;
        var mode = Services.AppConfigService.LoadOnlineCoverSource();
        if (mode == Services.OnlineCoverSourceMode.Off) return;

        var targets = new List<(int Index, string Code)>();
        for (int i = 0; i < session.GameCount; i++)
        {
            if (session.NeedsCoverMatch(i, includeCleared: false))
                targets.Add((i, session.GetGbaGameCode(i)));
        }
        if (targets.Count == 0) return;

        CancelAutoOnlineCoverFetch();
        var cts = new CancellationTokenSource();
        autoCoverCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            int matched = 0;
            using var gate = new SemaphoreSlim(3, 3);
            var tasks = targets.Select(async target =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string? path = session.TryFindLocalCatalogCover(target.Code);
                    if (path is null)
                    {
                        var res = await Services.OnlineCoverCatalogService.FetchGbaCoverAsync(
                            target.Code, Services.OnlineCoverArtKind.Boxart, mode, ct: ct).ConfigureAwait(false);
                        if (res.Found) path = res.LocalPath;
                    }
                    if (string.IsNullOrWhiteSpace(path)) return;

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested || busy) return;
                        if (session.GetGbaGameCode(target.Index) != target.Code) return;
                        if (session.ApplyMatchedCoverIfEligible(target.Index, path, includeCleared: false))
                        {
                            Interlocked.Increment(ref matched);
                            Render();
                        }
                    });
                }
                catch (OperationCanceledException) { }
                catch { }
                finally { gate.Release(); }
            });
            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch (OperationCanceledException) { }

            if (matched > 0 && !ct.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(() =>
                    AddLog(TfClient("desk_online_cover_batch_done",
                        "Cover matching finished: matched {0}/{1} (existing and manual covers preserved)",
                        matched, targets.Count)));
            }
        }, ct);
    }

    private async Task BatchFetchOnlineCovers()
    {
        if (!session.CanBatchMatchCovers)
            throw new InvalidOperationException(TClient("desk_cover_gba_multicart_only", "Covers are available for GBA multicart games."));
        await PromptCoverCsvNormalizationIfNeededAsync();

        var targets = new List<(int Index, string Code)>();
        for (int i = 0; i < session.GameCount; i++)
        {
            if (session.NeedsCoverMatch(i, includeCleared: true))
                targets.Add((i, session.GetGbaGameCode(i)));
        }
        if (targets.Count == 0)
        {
            AddLog(TClient("desk_online_cover_batch_none",
                "No GBA games need cover matching (existing and manual covers preserved)."));
            return;
        }

        var mode = Services.AppConfigService.LoadOnlineCoverSource();
        var token = operation?.Token ?? CancellationToken.None;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int matched = 0;
        int done = 0;
        using var gate = new SemaphoreSlim(3, 3);
        var found = new List<(int Index, string Code, string Path)>();
        object sync = new();

        await Task.Run(async () =>
        {
            var tasks = targets.Select(async target =>
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    string? path = session.TryFindLocalCatalogCover(target.Code);
                    if (path is null)
                    {
                        var cached = Services.OnlineCoverCatalogService.TryGetCachedCoverPath(target.Code);
                        if (cached is not null) path = cached;
                        else if (mode != Services.OnlineCoverSourceMode.Off)
                        {
                            var res = await Services.OnlineCoverCatalogService.FetchGbaCoverAsync(
                                target.Code, Services.OnlineCoverArtKind.Boxart, mode, ct: token).ConfigureAwait(false);
                            if (res.Found) path = res.LocalPath;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        lock (sync) found.Add((target.Index, target.Code, path));
                    }
                }
                finally
                {
                    int current = Interlocked.Increment(ref done);
                    Dispatcher.UIThread.Post(() =>
                        ShowProgress(new TransferProgress(
                            TClient("desk_online_cover_fetching", "Fetching cover…"),
                            current * 100d / targets.Count, current, sw.Elapsed)));
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }, token);

        foreach (var item in found)
        {
            if (session.GetGbaGameCode(item.Index) != item.Code) continue;
            if (session.ApplyMatchedCoverIfEligible(item.Index, item.Path, includeCleared: true))
                matched++;
        }
        AddLog(TfClient("desk_online_cover_batch_done",
            "Cover matching finished: matched {0}/{1} (existing and manual covers preserved)",
            matched, targets.Count));
    }

    private async Task ChooseOnlineCoverSource()
    {
        var current = Services.AppConfigService.LoadOnlineCoverSource();
        int initial = current switch
        {
            Services.OnlineCoverSourceMode.Libretro => 1,
            Services.OnlineCoverSourceMode.Off => 2,
            _ => 0,
        };
        int choice = await Choose(TClient("desk_online_cover_source_title", "Choose Online Cover Source"),
            [
                TClient("desk_online_cover_src_cdn", "CDN mirror (Recommended)"),
                TClient("desk_online_cover_src_libretro", "libretro official"),
                TClient("desk_online_cover_src_off", "Local covers/ only"),
            ], initial);
        var next = choice switch
        {
            1 => Services.OnlineCoverSourceMode.Libretro,
            2 => Services.OnlineCoverSourceMode.Off,
            _ => Services.OnlineCoverSourceMode.Cdn,
        };
        Services.AppConfigService.SaveOnlineCoverSource(next);
        AddLog(TClient("desk_menu_online_cover_source", "Online cover source…") + " · " + next);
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
        if (!session.CanReplaceLkBackground(out bool inPlace, out string reason))
            throw new InvalidOperationException(reason);
        string path = (await Pick(TClient("desk_choose_bg_title", "Choose a 240 × 160 LK background"), false, "png", "bmp"))[0];
        if (!inPlace)
        {
            await Task.Run(() => session.SetBackground(path));
            return;
        }
        string msg = TClient("desk_bg_inplace_confirm",
            "Write this 240 × 160 background image directly into the LK menu on the cartridge? Game ROMs and saves will not be erased.");
        if (!await Confirm(msg, true)) throw new OperationCanceledException();
        var token = operation!.Token;
        BeginSessionOperation();
        await Task.Run(() => session.UpdateInstalledLkBackground(path, token), token);
        AddLog(TClient("desk_bg_updated", "LK menu background updated."));
    }

    private async Task ExportBackground()
    {
        byte[] png = session.ExportLkBackgroundPng();
        string path = await Destination(TClient("desk_menu_export_bg", "Export LK background…"), "menu_background", "png");
        await Task.Run(() => Form1.SaveFile(path, png));
        AddLog(path);
    }

    private async Task ChooseFont()
    {
        var paths = await Pick(TClient("desk_choose_font_title", "Select menu font"), true, "ttf", "otf", "bdf");
        var report = await session.ImportGbcFontsAsync(paths, name =>
            Confirm(Tf("resources", "replace_font", "Replace the existing font {0}?", name), true));
        if (report.ImportedNames.Count > 0)
            AddLog(string.Join(", ", report.ImportedNames));
    }

    private async Task SyncMenu()
    {
        CancelAutoGbaMenuSync();
        var token = operation!.Token;
        var releases = await Services.GbaMenuSync.GetReleasesAsync(token);
        if (releases.Count == 0)
            throw new InvalidOperationException(T("ui", "sync_gba_menu_empty", "No published release contains valid GBA menu files."));
        string current = Services.GbaMenuSync.GetActiveTag()
            ?? Services.GbaMenuSync.GetBundledTag()
            ?? T("ui", "sync_gba_menu_bundled", "Bundled menus");
        string title = $"{TClient("desk_sync_menu_title", "Choose GBA menu release")} ({Tf("ui", "sync_gba_menu_current", "Current: {0}", current)})";
        var options = new List<string> { T("ui", "sync_gba_menu_latest_all", "Sync latest (all menus)") };
        options.AddRange(releases.Select(r => $"{r.Tag} ({r.EffectiveAssets.Count})" + (r.IsPrerelease ? " · Preview" : "")));
        int selected = await Choose(title, options);
        if (selected == 0)
        {
            var summary = await Services.GbaMenuSync.SyncLatestAsync(cancellationToken: token);
            if (summary is null)
                AddLog(T("ui", "sync_gba_menu_up_to_date", "All GBA menus are already up to date."));
            else
                AddLog(TClient("desk_menus_synced", "Menus synced. Select a menu again to use the new version.") + $" {summary.Tag} ({summary.FormatDetails()})");
            return;
        }
        var target = releases[selected - 1];
        var result = await Services.GbaMenuSync.SyncAsync(target, cancellationToken: token);
        AddLog(TClient("desk_menus_synced", "Menus synced. Select a menu again to use the new version.") + $" {result.Tag} ({result.FormatDetails()})");
    }

    private async Task ProgramCard()
    {
        session.EnsureWritableGbaRom();
        var activeBundle = CartridgeModuleResolver.ResolveByLegacyMode(session.Profile.ToString());
        if (activeBundle is { Nor.IsReadOnly: true })
            throw new InvalidOperationException(activeBundle.Nor.ValidateRomCount(1).Error
                ?? TClient("strat_rom_readonly_generic", "This official cartridge has a read-only Mask ROM (export ROM and transfer saves only)."));

        if (session.HasMenu && session.HeadAtRisk)
        {
            await ResolveHead();
            session.AcknowledgeHead();
        }
        var preflight = session.PrepareBurnPreflight();
        if (!preflight.CanProceed)
        {
            await Ask(preflight.BlockedTitle, preflight.BlockedMessage, false, TClient("desk_ok", "OK"));
            throw new OperationCanceledException();
        }
        bool? keepCurrentGbaGame = null;
        if (preflight.GbaConversionChoice is { } conv)
        {
            string convMsg = TfClient("desk_conv_choice_msg",
                "Existing cartridge game: {0}\n\n• Keep: {1}\n• Discard: {2}\n\n{3}",
                conv.CurrentGameTitle, conv.KeepDetail, conv.DiscardDetail, conv.SummaryNotice);
            int choice = await Ask(T("client", "conversion_title", "Convert to Multicart"),
                convMsg, true,
                TClient("desk_conv_keep_btn", "Keep on-cart game"),
                TClient("desk_conv_discard_btn", "Discard old game"),
                TClient("desk_cancel", "Cancel"));
            if (choice is not (1 or 2)) throw new OperationCanceledException();
            keepCurrentGbaGame = choice == 1;
            preflight = session.PrepareBurnPreflight(keepCurrentGbaGame);
            if (!preflight.CanProceed)
            {
                await Ask(preflight.BlockedTitle, preflight.BlockedMessage, false, TClient("desk_ok", "OK"));
                throw new OperationCanceledException();
            }
        }
        if (preflight.RequiresGbcEnglishMenuConfirm &&
            await Ask(preflight.GbcEnglishConfirmTitle, preflight.GbcEnglishConfirmMessage, true,
                TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) != 1)
            throw new OperationCanceledException();
        if (await Ask(preflight.ConfirmTitle, preflight.ConfirmMessage, true,
                TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) != 1)
            throw new OperationCanceledException();
        var token = operation!.Token;
        BeginSessionOperation();
        var burnWatch = System.Diagnostics.Stopwatch.StartNew();
        try { await Task.Run(() => session.Burn(token, keepCurrentGbaGame)); }
        catch
        {
            if (!session.IsMtpSession) session.InvalidateAfterFailedWrite();
            throw;
        }
        AddLog(TClient("desk_burn_done", "Programming complete."));

        string? delayedNotice = session.BuildDelayedPowerOffBurnNotice();
        bool delayedAlertShown = false;
        async Task EmitDelayedPowerOffNoticeIfNeeded()
        {
            if (delayedAlertShown || string.IsNullOrWhiteSpace(delayedNotice)) return;
            delayedAlertShown = true;
            AddLog(delayedNotice);
            if (!SuppressSystemNotifications)
                await Ask(TClient("desk_burn_done", "Programming complete."), delayedNotice, false, TClient("desk_ok", "OK"));
        }

        try
        {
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
        }
        catch
        {
            await EmitDelayedPowerOffNoticeIfNeeded();
            throw;
        }

        burnWatch.Stop();
        TimeSpan burnElapsed = burnWatch.Elapsed;
        string elapsedText = $"{burnElapsed.TotalSeconds:F1}s";
        string rateDetail = session.FormatBurnFooterRateDetail(burnElapsed);
        string rateText = TfClient("desk_burn_rate_done", "Done · {0}", rateDetail);

        if (session.ShouldSkipAutoRescanAfterBurn)
        {
            session.CompleteBurnPostStateForSkippedRescan();
            lastMbc3Rtc = null;
            string skipMsg = TClient("desk_burn_10v_no_rescan",
                "1.0V burn complete. Skipped automatic rescan and cleared stale scan state per original flow; analyze the cartridge again manually.");
            AddLog(skipMsg);
            pendingCompletionNotice = new(FooterNoticeKind.Warning,
                string.IsNullOrWhiteSpace(delayedNotice) ? skipMsg : $"{skipMsg} · {delayedNotice}",
                rateText,
                TClient("desk_burn_10v_badge", "✓ Burn complete (rescan)"));
            ApplyFooterNotice(pendingCompletionNotice);
            await EmitDelayedPowerOffNoticeIfNeeded();
            return;
        }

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

        string statusLine = rescanOk
            ? TfClient("desk_burn_done_rescanned", "✓ Burn complete · Rescanned ({0})", elapsedText)
            : TfClient("desk_burn_done_rescan_warn", "✓ Burn complete ({0}) · Auto-rescan failed, analyze manually", elapsedText);
        if (!string.IsNullOrWhiteSpace(delayedNotice))
            statusLine += " · " + delayedNotice;

        pendingCompletionNotice = rescanOk
            ? new(FooterNoticeKind.Success,
                statusLine,
                rateText,
                TClient("desk_burn_badge_done", "✓ Burn complete"))
            : new(FooterNoticeKind.Warning,
                statusLine,
                rateText,
                TClient("desk_burn_badge_warn", "✓ Burn complete (rescan)"));

        ApplyFooterNotice(pendingCompletionNotice);
        await EmitDelayedPowerOffNoticeIfNeeded();
    }

    private async Task Maintain(Maintenance action)
    {
        var plan = session.PlanMaintenance(action);
        if (!plan.Allowed)
            throw new InvalidOperationException(plan.BlockedReason);
        if (await Ask(plan.PrimaryTitle, plan.PrimaryMessage, plan.IsDestructive,
                TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) != 1)
            throw new OperationCanceledException();
        if (plan.RequiresFinalConfirm &&
            await Ask(plan.FinalTitle!, plan.FinalMessage!, true,
                TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) != 1)
            throw new OperationCanceledException();
        var token = operation!.Token;
        BeginSessionOperation();
        try { await Task.Run(() => session.Maintain(action, token)); }
        catch { session.InvalidateAfterFailedWrite(); throw; }
        AddLog(TClient("desk_maint_done", "Cartridge maintenance complete."));
    }

    private async Task DetectMagicSupport()
    {
        if (!session.CanDetectMagicSupport(out string blocked))
            throw new InvalidOperationException(blocked);
        var token = operation!.Token;
        BeginSessionOperation();
        var report = await Task.Run(() => session.DetectMagicSupport(token), token);
        await Ask(TClient("desk_magic_detect_title", "Detect Magic Support"),
            report.Summary, false, TClient("desk_ok", "OK"));
    }

    private async Task RunFragmentedSaveSlotTest()
    {
        if (!session.CanRunFragmentedSaveSlotTest(out string blocked))
            throw new InvalidOperationException(blocked);
        var token = operation!.Token;
        BeginSessionOperation();
        var report = await Task.Run(() => session.RunFragmentedSaveSlotTest(token), token);
        var box = new TextBox
        {
            Text = report.Summary + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, report.Lines),
            IsReadOnly = true,
            AcceptsReturn = true,
            FontFamily = new Avalonia.Media.FontFamily("Consolas,Menlo,monospace"),
            FontSize = 12,
            MinHeight = 260,
            MaxHeight = 420,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        var panel = new StackPanel { Spacing = 14 };
        var dlg = Dialog(TClient("desk_fragment_test_title", "Fragmented Save Test (Read-only)"), panel, 720);
        panel.Children.Add(box);
        var ok = new Button { Content = TClient("desk_ok", "OK"), Classes = { "primary" }, IsDefault = true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        ok.Click += (_, _) => dlg.Close();
        panel.Children.Add(ok);
        await dlg.ShowDialog(this);
    }

    private async Task RepairOrRecoverMenu()
    {
        var kind = session.ResolvePrimaryRepairAction(out string reason);
        if (kind == RepairActionKind.None)
            throw new InvalidOperationException(reason);
        if (kind == RepairActionKind.Chm1LayoutConvert)
        {
            await ConvertChm1Layout();
            return;
        }
        if (kind == RepairActionKind.RebuildBeggarMaxMenu)
        {
            await RebuildBeggarMaxMenu();
            return;
        }
        var plan = session.PlanRepair(kind);
        if (!plan.Allowed)
            throw new InvalidOperationException(plan.BlockedReason);
        if (await Ask(plan.Title, plan.Message, plan.IsDestructive,
                TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) != 1)
            throw new OperationCanceledException();
        var token = operation!.Token;
        BeginSessionOperation();
        try { await Task.Run(() => session.ExecuteRepair(kind, token), token); }
        catch { session.InvalidateAfterFailedWrite(); throw; }
        AddLog(TClient("desk_repair_done", "Menu repair / recovery complete."));
    }

    private async Task ConvertChm1Layout()
    {
        var token = operation!.Token;
        BeginSessionOperation();
        var prepared = await Task.Run(() => session.PrepareChm1Conversion(token), token);
        if (await Ask(prepared.ConfirmTitle, prepared.ConfirmMessage, true,
                TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) != 1)
            throw new OperationCanceledException();
        BeginSessionOperation();
        try { await Task.Run(() => session.ExecuteChm1Conversion(prepared, token), token); }
        catch { session.InvalidateAfterFailedWrite(); throw; }
        AddLog(TClient("desk_repair_done", "Menu repair / recovery complete."));
    }

    private async Task RebuildBeggarMaxMenu()
    {
        var plan = session.PlanRepair(RepairActionKind.RebuildBeggarMaxMenu);
        if (!plan.Allowed)
            throw new InvalidOperationException(plan.BlockedReason);
        bool clearConfig;
        if (plan.SupportsChoiceClearVsKeep)
        {
            int choice = await Ask(plan.Title, plan.Message, false,
                plan.KeepChoiceLabel ?? TClient("desk_max_keep_rebuild", "Keep & rebuild index"),
                plan.ClearChoiceLabel ?? TClient("desk_max_clear_empty", "Clear & empty menu"),
                TClient("desk_cancel", "Cancel"));
            if (choice is not (1 or 2)) throw new OperationCanceledException();
            clearConfig = choice == 2;
        }
        else
        {
            if (await Ask(plan.Title, plan.Message, true,
                    TClient("desk_continue", "Continue"), TClient("desk_cancel", "Cancel")) != 1)
                throw new OperationCanceledException();
            clearConfig = true;
        }
        var token = operation!.Token;
        BeginSessionOperation();
        try { await Task.Run(() => session.ExecuteRepair(RepairActionKind.RebuildBeggarMaxMenu, token, clearConfig), token); }
        catch { session.InvalidateAfterFailedWrite(); throw; }
        AddLog(TClient("desk_repair_done", "Menu repair / recovery complete."));
    }

    private async Task ExportSuperChisFirmware()
    {
        string path = await Destination(TClient("superchis_menu_export_fw", "Export SuperFW firmware…"), "superfw", "fw");
        var token = operation!.Token;
        BeginSessionOperation();
        var data = await Task.Run(() => session.ExportSuperChisFirmware(token), token);
        await Task.Run(() => Form1.SaveFile(path, data), token);
        AddLog(path);
    }

    private async Task RunSuperChisSdramTest()
    {
        var token = operation!.Token;
        BeginSessionOperation();
        var report = await Task.Run(() => session.RunSuperChisSdramDiagnostic(token), token);
        string title = TClient("superchis_sdram_title", "SuperChis SDRAM Self-Test");
        string body = string.Join("\n", report.Details);
        await Ask(title, (report.Passed ? "✓ PASS\n\n" : "✗ FAIL\n\n") + body, !report.Passed,
            TClient("desk_ok", "OK"));
    }
}
