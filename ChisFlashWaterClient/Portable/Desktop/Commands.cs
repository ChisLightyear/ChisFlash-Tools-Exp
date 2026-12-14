using Avalonia.Controls;
using GbaMultiMenuBuilder.Fc;
using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient.Desktop;

public sealed partial class MainWindow
{
    private GameRow SelectedGame(bool allowEmpty = false) =>
        Selected is { Index: >= 0, Disabled: false } row && (!row.Empty || allowEmpty) ? row
            : throw new InvalidOperationException(L("请先选择游戏。", "Select a game first."));

    private async Task AddGames(bool replace)
    {
        int? index = replace && Selected?.Empty != true ? SelectedGame().Index : null;
        if (replace && session.IsFixed) index = SelectedGame(true).Index;
        string[] extensions = session.IsMix ? ["nes", "md", "gen", "smd", "sfc", "smc", "bin", "zip"] :
            session.IsGb ? ["gb", "gbc", "bin", "zip"] : ["gba", "agb", "bin", "zip"];
        var files = await Pick(replace ? L("替换 ROM", "Replace ROM") : L("添加 ROM", "Add ROM"), !replace, extensions);
        await Task.Run(() => session.Import(files, index));
        AddLog(L("已加入工作区", "Added to workspace") + " · " + string.Join(", ", files.Select(Path.GetFileName)));
    }

    private async Task<int> ReadSize()
    {
        int[] sizes = [512 * 1024, 1 << 20, 2 << 20, 4 << 20, 8 << 20, 16 << 20, 32 << 20];
        int index = await Choose(L("选择读取长度", "Select ROM read length"),
            sizes.Select(i => i < 1048576 ? "512 KiB" : $"{i >> 20} MiB").ToList(), 3);
        if (session.Scan?.Geometry is { IsCfiWindowBlank: false, DeviceSizeBytes: > 0 } geometry && sizes[index] > geometry.DeviceSizeBytes)
            throw new InvalidDataException(L("读取长度超过 NOR 容量。", "The read length exceeds NOR capacity."));
        return sizes[index];
    }

    private async Task ResolveHead()
    {
        if (!session.HeadAtRisk) return;
        int answer = await Ask(L("原单卡游戏", "Installed single game"),
            L($"正式烧录菜单会覆盖「{session.HeadName}」。是否先导出原游戏？", $"Programming the menu will overwrite “{session.HeadName}”. Export it first?"),
            false, L("导出", "Export"), L("跳过", "Skip"), L("取消", "Cancel"));
        if (answer is not (1 or 2)) throw new OperationCanceledException();
        if (answer == 1)
        {
            int length = session.AutomaticGbLinkRead ? 0 : await ReadSize();
            string path = await Destination(L("导出 ROM", "Export ROM"), session.HeadName, "gba");
            await Task.Run(() => Form1.SaveFile(path, session.ReadHead(length)));
            AddLog(path);
        }
    }

    private async Task AddMenu()
    {
        if (session.IsFixed)
        {
            string file = (await Pick(L("选择菜单", "Choose menu"), false, "gb", "gbc", "bin"))[0];
            await Task.Run(() => session.ChooseMenu(0, file));
            return;
        }
        if (!session.CanHaveMenu) throw new InvalidOperationException(L("请先选择合卡卡型。", "Select a multicart profile."));
        int choice = await Choose(L("选择菜单", "Choose menu"), session.IsGb ? ["English", "中文"] :
            ["NS", "NS Lite", "LK", L("自定义菜单…", "Custom menu…")]);
        string? custom = choice == 3 ? (await Pick(L("选择菜单", "Choose menu"), false, "gba"))[0] : null;
        bool acknowledge = session.HeadAtRisk;
        if (acknowledge) await ResolveHead();
        await Task.Run(() => session.ChooseMenu(choice, custom));
        if (acknowledge) session.AcknowledgeHead();
    }

    private Task RemoveSelected()
    {
        if (Selected is not { Empty: false } row) throw new InvalidOperationException(L("请选择要移除的项目。", "Select an item to remove."));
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
        var path = await Destination(L("导出 ROM", "Export ROM"), row.Title, session.GameExtension(row.Index));
        var token = operation!.Token;
        await Task.Run(() => Form1.SaveFile(path, session.ReadGame(row.Index, token, size: length)));
        AddLog(path);
    }

    private async Task ExportImage()
    {
        var path = await Destination(L("导出镜像", "Export image"), "ChisFlash", session.ImageExtension);
        var token = operation!.Token;
        await Task.Run(() => session.ExportImage(path, token));
        AddLog(path);
    }

    private async Task ExportSave()
    {
        var row = session.IsMix ? null : SelectedGame();
        int? length = null;
        if (!session.IsMix && !session.IsGb && row!.Installed)
        {
            int[] sizes = [0, 8, 32, 64, 128];
            var names = sizes.Select(i => i == 0 ? L("自动", "Automatic") : $"{i} KiB").ToList();
            int choice = await Choose(L("选择存档大小", "Choose save size"), names);
            length = choice == 0 ? null : sizes[choice] * 1024;
        }
        string path = await Destination(L("导出存档", "Export save"), row?.Title ?? "MIX", session.IsMix ? "json" : "sav");
        var token = operation!.Token;
        await Task.Run(() => Form1.SaveFile(path, session.ExportSave(row?.Index ?? -1, length, token)));
        AddLog(path);
    }

    private async Task ImportSave()
    {
        int index = session.IsMix ? -1 : SelectedGame().Index;
        string file = (await Pick(L("导入存档", "Import save"), false, session.IsMix ? "json" : "sav"))[0];
        var token = operation!.Token;
        await Task.Run(() => session.ImportSave(index, file, token));
        AddLog(L("已导入存档", "Imported save") + " · " + Path.GetFileName(file));
    }

    private async Task ChooseCover()
    {
        var row = SelectedGame();
        if (session.IsGb || row.Installed) throw new InvalidOperationException(L("请选择待写入的 GBA 游戏。", "Select a pending GBA game."));
        var path = (await Pick(L("选择封面", "Choose cover"), false, "png", "jpg", "jpeg", "bmp", "webp"))[0];
        await Task.Run(() => session.SetCover(row.Index, path));
    }

    private async Task ChooseBackground()
    {
        string path = (await Pick(L("选择 240 × 160 的 LK 背景", "Choose a 240 × 160 LK background"), false, "png", "bmp"))[0];
        await Task.Run(() => session.SetBackground(path));
    }

    private async Task ChooseFont()
    {
        string path = (await Pick(L("选择菜单字体", "Select menu font"), false, "ttf", "otf", "bdf"))[0];
        if (GbcFontService.FindFontPath(path) is null)
            throw new InvalidDataException(L("请选择支持 12 像素字形的字体。", "Select a 12 px menu font."));
        session.FontPath = path;
        Services.AppConfigService.SaveGbcFontName(path);
        AddLog(Path.GetFileName(path));
    }

    private async Task SyncMenu()
    {
        var token = operation!.Token;
        var releases = await Services.GbaMenuSync.GetReleasesAsync(token);
        int selected = await Choose(L("选择 NS 和 NS Lite 菜单版本", "Choose NS and NS Lite release"),
            releases.Select(r => r.Tag + (r.IsPrerelease ? " · Preview" : "")).ToList());
        await Services.GbaMenuSync.SyncAsync(releases[selected], cancellationToken: token);
        AddLog(L("菜单同步完成，请重新选择菜单以使用新版本。", "Menus synced. Select a menu again to use the new version.") + " " + releases[selected].Tag);
    }

    private async Task ProgramCard()
    {
        string description = session.DescribeWrite();
        if (session.HasMenu && session.HeadAtRisk)
        {
            await ResolveHead();
            session.AcknowledgeHead();
        }
        if (!await Confirm(description, true)) throw new OperationCanceledException();
        var token = operation!.Token;
        try { await Task.Run(() => session.Burn(token)); }
        catch { session.InvalidateAfterFailedWrite(); throw; }
        AddLog(L("烧录完成。", "Programming complete."));
    }

    private async Task Maintain(Maintenance action)
    {
        if (session.Scan?.HasNorId != true) throw new InvalidOperationException(L("请先分析卡带。", "Analyze the cartridge first."));
        if (action == Maintenance.RebuildMix && !session.IsMix) throw new InvalidOperationException(L("请选择 MIX 卡型。", "Select the MIX profile."));
        string impact = action switch
        {
            Maintenance.EraseNor => L("将永久擦除整片 NOR，包括游戏、菜单、免电池存档和 NOR 内的存档。", "Permanently erase the entire NOR, including ROMs, menus and saves stored in NOR."),
            Maintenance.EraseConfiguration => session.IsGb ? L("将擦除前 1 MiB 的菜单和配置。", "Erase the first 1 MiB of menu and configuration data.") :
                L("将擦除前 4 MiB，包括菜单、目录和该区域内的游戏及存档。", "Erase the first 4 MiB, including any menu, ROM and save data in this range."),
            Maintenance.UnlockPpb => L("将清除全部持久扇区保护位，使 NOR 扇区可写。", "Clear persistent sector protection to make the NOR writable."),
            _ => L("将重新生成并写入卡内 MIX 目录配置。", "Rebuild and write the MIX directory configuration."),
        };
        if (!await Confirm($"{session.PortName} · {session.Scan.ChipName}\n{impact}", true)) throw new OperationCanceledException();
        var token = operation!.Token;
        try { await Task.Run(() => session.Maintain(action, token)); }
        catch { session.InvalidateAfterFailedWrite(); throw; }
        AddLog(L("卡带维护完成。", "Cartridge maintenance complete."));
    }
}
