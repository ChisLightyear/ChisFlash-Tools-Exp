using Android.Content;
using Android.Provider;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ChisFlashWaterClient.AndroidApp.Services;
using ChisFlashWaterClient.AndroidApp.Usb;
using ChisFlashWaterClient.Services;

using AvBitmap = Avalonia.Media.Imaging.Bitmap;
using AvButton = Avalonia.Controls.Button;
using AvCheckBox = Avalonia.Controls.CheckBox;
using AvColor = Avalonia.Media.Color;
using AvImage = Avalonia.Controls.Image;
using AvOrientation = Avalonia.Layout.Orientation;

namespace ChisFlashWaterClient.AndroidApp.Views;

public sealed partial class MainView
{
    private sealed record ScannedRomItem(
        string DisplayName,
        string RelativePath,
        string Extension,
        long SizeBytes,
        Android.Net.Uri Uri);

    private void RefreshDevices(bool requestPermission)
    {
        var usbList = AndroidUsbSerialManager.RefreshDevices();
        activeUsb = usbList.FirstOrDefault();

        updatingUi = true;
        try
        {
            discoveredDevices = session.Discover(active: false);
            DevicePicker.ItemsSource = discoveredDevices.Select(d => d.Description).ToArray();
            if (discoveredDevices.Count > 0)
            {
                DevicePicker.SelectedIndex = 0;
                session.SelectDevice(discoveredDevices[0]);
            }
            else
            {
                DevicePicker.SelectedIndex = -1;
                session.SelectDevice(null);
            }
        }
        finally { updatingUi = false; }

        if (activeUsb is null)
        {
            ConnBadge.Text = "离线";
            DeviceTitle.Text = "未连接 USB 烧录器";
            DeviceHint.Text = "用 OTG 线插入烧录器（丐中盖 / 碳酸钙 / 水线 / GBxCart / Joey Jr / GB-Link / Game Bub）";
            return;
        }

        ConnBadge.Text = activeUsb.HasPermission ? "已连接" : "待授权";
        DeviceTitle.Text = activeUsb.ProductName;
        DeviceHint.Text = $"{activeUsb.Module?.DisplayName(activeUsb.DeviceId) ?? "未知型号"} · {activeUsb.PortKey}";
    }

    private async Task RefreshAndAuthorizeUsbAsync()
    {
        RefreshDevices(false);
        if (activeUsb is null)
        {
            AddLog("未检测到兼容的 USB OTG 烧录器。");
            return;
        }
        if (!activeUsb.HasPermission)
        {
            AddLog($"请求 USB 权限：{activeUsb.ProductName}…");
            bool ok = await AndroidUsbSerialManager.RequestPermissionAsync(activeUsb.Device);
            RefreshDevices(false);
            AddLog(ok ? "USB 授权成功！" : "用户取消了 USB 授权。");
        }
        else
        {
            AddLog($"已连接：{activeUsb.ProductName}");
        }
    }

    private async Task EnsureReadyForHardwareAsync()
    {
        if (activeUsb is null)
            throw new InvalidOperationException("请先通过 OTG 连接烧录器并点击「刷新/授权」。");
        if (!activeUsb.HasPermission)
        {
            bool granted = await AndroidUsbSerialManager.RequestPermissionAsync(activeUsb.Device);
            if (!granted) throw new UnauthorizedAccessException("未获得 USB 设备权限。");
            RefreshDevices(false);
        }
        if (session.PortName is null)
        {
            RefreshDevices(false);
            if (session.PortName is null)
                throw new InvalidOperationException("烧录器端口尚未就绪，请重试刷新。");
        }
    }

    private void OnDeviceSelectionChanged()
    {
        if (updatingUi || DevicePicker.SelectedIndex < 0 || DevicePicker.SelectedIndex >= discoveredDevices.Count) return;
        session.SelectDevice(discoveredDevices[DevicePicker.SelectedIndex]);
        RefreshProfiles();
        RenderQueue();
    }

    private void OnModeChanged()
    {
        if (updatingUi) return;
        bool gb = ModePicker.SelectedIndex == 1;
        try
        {
            session.SetMode(gb);
        }
        catch (Exception ex)
        {
            AddLog(ex.Message);
            updatingUi = true;
            ModePicker.SelectedIndex = session.IsGb ? 1 : 0;
            updatingUi = false;
            return;
        }
        selectedRowIndex = -1;
        RefreshProfiles();
        RenderQueue();
        RefreshSaveGameList();
    }

    private void RefreshProfiles()
    {
        updatingUi = true;
        try
        {
            visibleProfiles = session.Profiles(includeCameraTool: true).ToList();
            ProfilePicker.ItemsSource = visibleProfiles.Select(p => session.ProfileName(p)).ToArray();
            int idx = visibleProfiles.IndexOf(session.Profile);
            ProfilePicker.SelectedIndex = idx >= 0 ? idx : (visibleProfiles.Count > 0 ? 0 : -1);
            ModePicker.SelectedIndex = session.IsGb ? 1 : 0;
        }
        finally { updatingUi = false; }
    }

    private void OnProfileChanged()
    {
        if (updatingUi || ProfilePicker.SelectedIndex < 0 || ProfilePicker.SelectedIndex >= visibleProfiles.Count) return;
        var target = visibleProfiles[ProfilePicker.SelectedIndex];
        session.ManualProfile = true;
        session.SelectProfile(target);
        selectedRowIndex = -1;
        RenderQueue();
        RefreshSaveGameList();
    }

    private void OnCapacityChanged()
    {
        if (updatingUi || CapacityPicker.SelectedIndex < 0 || CapacityPicker.SelectedIndex >= OfflineCapacitiesMiB.Length) return;
        session.CapacityMiB = OfflineCapacitiesMiB[CapacityPicker.SelectedIndex];
        RenderQueue();
    }

    private async Task AnalyzeCartAsync()
    {
        await EnsureReadyForHardwareAsync();
        CartInfoText.Text = "正在读取卡带芯片、分区与菜单目录…";
        await session.AnalyzeAsync(configuration: true);
        RefreshProfiles();
        UpdateCartInfoText();
        RenderQueue();
        RefreshSaveGameList();
        AddLog("卡带分析完成。");
    }

    private void UpdateCartInfoText()
    {
        if (session.Scan is not { } scan)
        {
            CartInfoText.Text = "卡带信息：离线模式（可提前排好 ROM 与封面，接上实卡即可烧录）";
            return;
        }
        string modeName = session.IsGb ? "GB/GBC" : "GBA";
        string menuInfo = session.HasMenu ? session.MenuName : "无菜单/单卡";
        string secInfo = scan.Geometry.SectorSizeBytes > 0 ? $"{scan.Geometry.SectorSizeBytes / 1024} KiB 扇区" : "未知扇区";
        CartInfoText.Text =
            $"{modeName} · {scan.ChipName} · NOR {scan.RawNorIdHex}\n" +
            $"容量 {scan.CapacitySummary} · {secInfo} · 菜单：{menuInfo} · 游戏数：{session.GameCount}";
    }

    private void RenderPreview()
    {
        try
        {
            int idx = selectedRowIndex >= 0 ? selectedRowIndex : 0;
            byte[]? png = session.PreviewPng(idx);
            if (png is null || png.Length == 0)
            {
                PreviewCard.IsVisible = false;
                DisposeBitmap(MenuPreviewImage);
                return;
            }
            DisposeBitmap(MenuPreviewImage);
            using var ms = new MemoryStream(png);
            MenuPreviewImage.Source = new AvBitmap(ms);
            PreviewTitleText.Text = $"菜单预览 · {session.MenuName}";
            PreviewCard.IsVisible = true;
        }
        catch
        {
            PreviewCard.IsVisible = false;
        }
    }

    private void RenderQueue()
    {
        var rows = session.Rows().ToList();
        var cap = session.GetCapacitySummary();
        QueueHost.Children.Clear();
        QueueEmptyText.IsVisible = rows.Count == 0;

        static string FmtMiB(long bytes) => $"{bytes / 1048576d:0.##}";
        if (cap.IsOverCapacity)
        {
            QueueCapText.Text = $"超容 +{FmtMiB(cap.OverflowBytes)} MiB · 已占 {FmtMiB(cap.AllocatedTotalBytes)} / {FmtMiB(cap.CapacityBytes)} MiB";
            QueueCapText.Classes.Set("over-capacity", true);
        }
        else if (cap.CapacityBytes > 0)
        {
            QueueCapText.Text = $"{session.GameCount} 款 · 已占 {FmtMiB(cap.AllocatedTotalBytes)} / {FmtMiB(cap.CapacityBytes)} MiB";
            QueueCapText.Classes.Set("over-capacity", false);
        }
        else
        {
            QueueCapText.Text = $"{session.GameCount} 款 · {FmtMiB(cap.RawGamesBytes)} MiB";
            QueueCapText.Classes.Set("over-capacity", false);
        }

        foreach (var row in rows)
        {
            var card = new Border();
            card.Classes.Add(row.IsOverflowRow ? "row-overflow" : "row-card");

            var outer = new StackPanel { Spacing = 4 };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("44,*,Auto"), ColumnSpacing = 9 };

            // 左侧缩略图 / 序号徽章
            var thumb = new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(row.Index < 0
                    ? AvColor.FromArgb(40, 0, 105, 81)
                    : row.IsOverflowRow
                        ? AvColor.FromArgb(35, 220, 38, 38)
                        : AvColor.FromArgb(24, 100, 116, 139)),
                ClipToBounds = true,
            };
            string? coverPath = row.Index >= 0 && !session.IsGb && !session.IsMix ? session.GetCurrentCoverFilePath(row.Index) : null;
            if (!string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath))
            {
                try
                {
                    using var fs = File.OpenRead(coverPath);
                    thumb.Child = new AvImage { Source = AvBitmap.DecodeToWidth(fs, 84), Stretch = Stretch.UniformToFill };
                }
                catch { }
            }
            if (thumb.Child is null)
            {
                thumb.Child = new TextBlock
                {
                    Text = row.Number,
                    FontSize = 12,
                    FontWeight = FontWeight.Bold,
                    FontFamily = new FontFamily("monospace"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
            grid.Children.Add(thumb);

            // 中间信息
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = row.Title,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = row.Disabled ? 0.55 : 1.0,
            });
            string meta = row.Index < 0
                ? $"{row.Platform} · {row.State}"
                : string.Join(" · ", new[] { row.State, row.Save, row.Patches }.Where(s => !string.IsNullOrWhiteSpace(s)));
            info.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            // 右侧容量（支持橙色跨 4M 与红色超容）
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 2 };
            var sizeText = new TextBlock
            {
                Text = row.SizeText,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            if (row.IsOverflowRow) sizeText.Classes.Add("size-overflow");
            else if (row.IsExpandedOnly) sizeText.Classes.Add("size-expanded");
            right.Children.Add(sizeText);
            if (!string.IsNullOrWhiteSpace(row.Location) && row.Location != "—")
            {
                right.Children.Add(new TextBlock
                {
                    Text = row.Location,
                    FontSize = 10,
                    Opacity = 0.58,
                    FontFamily = new FontFamily("monospace"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                });
            }
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            outer.Children.Add(grid);

            if (!string.IsNullOrWhiteSpace(row.SizeTooltip))
            {
                outer.Children.Add(new TextBlock
                {
                    Text = row.SizeTooltip.Replace("\n", " · "),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(row.IsOverflowRow
                        ? AvColor.FromRgb(220, 38, 38)
                        : AvColor.FromRgb(217, 119, 6)),
                });
            }

            card.Child = outer;
            if (!row.Disabled)
            {
                var captured = row;
                card.PointerPressed += (_, _) =>
                {
                    if (captured.Index < 0)
                    {
                        OpenMenuChooserModal();
                        return;
                    }
                    selectedRowIndex = captured.Index;
                    RenderPreview();
                    if (!captured.Empty) OpenGameActionModal(captured);
                    else if (session.IsFixed)
                    {
                        pendingReplaceIndex = captured.Index;
                        App.Activity?.OpenSingleRomPicker();
                    }
                };
            }

            QueueHost.Children.Add(card);
        }

        RenderPreview();
        UpdateCartInfoText();
    }

    private void OpenMenuChooserModal()
    {
        if (session.IsFixed)
        {
            ShowModal("固定槽位菜单", body =>
            {
                body.Children.Add(new TextBlock { Text = "从手机选择兼容的 MBC5 固定槽位菜单 ROM（.gb/.gbc/.bin）。", TextWrapping = TextWrapping.Wrap, FontSize = 13 });
            },
            ("取消", "", CloseModal),
            ("选择菜单 ROM", "primary", () =>
            {
                CloseModal();
                App.Activity?.OpenDocumentPicker(MainActivity.RequestMenuRomCode, "*/*");
            }));
            return;
        }
        if (!session.CanHaveMenu)
        {
            ShowNoticeModal("无法添加菜单", "请先在下拉框中选择合卡卡型。");
            return;
        }

        string[] options = session.IsGb ? ["English 菜单", "中文 菜单"] : ["NS 通用菜单（支持封面）", "NS Lite 精简菜单（支持封面）", "LK 传统菜单（支持背景图）"];
        var bodyActions = new List<(string Label, string Style, Action OnClick)> { ("取消", "", CloseModal) };
        if (session.HasMenu)
            bodyActions.Add(("移除菜单", "danger", () =>
            {
                CloseModal();
                try { session.Remove(-1); RenderQueue(); }
                catch (Exception ex) { ShowNoticeModal("移除失败", ex.Message); }
            }));

        ShowModal("选择菜单", body =>
        {
            for (int i = 0; i < options.Length; i++)
            {
                int choice = i;
                var btn = new AvButton { Content = options[i], HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                btn.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(async () =>
                    {
                        bool ack = session.HeadAtRisk;
                        if (ack)
                        {
                            bool ok = await ShowConfirmAsync("覆盖提示", $"写入菜单将覆盖单卡游戏「{session.HeadName}」，确认继续？", destructive: true);
                            if (!ok) return;
                        }
                        await Task.Run(() => session.ChooseMenu(choice));
                        if (ack) session.AcknowledgeHead();
                        RenderQueue();
                        AddLog($"已应用菜单：{session.MenuName}");
                    });
                };
                body.Children.Add(btn);
            }
            if (!session.IsGb)
            {
                var customBtn = new AvButton { Content = "从文件导入自定义 GBA 菜单…", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                customBtn.Click += (_, _) =>
                {
                    CloseModal();
                    App.Activity?.OpenDocumentPicker(MainActivity.RequestMenuRomCode, "*/*");
                };
                body.Children.Add(customBtn);

                if (session.HasMenu && session.MenuName == "LK")
                {
                    var bgBtn = new AvButton { Content = "更换 LK 菜单背景图…", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10) };
                    bgBtn.Click += (_, _) =>
                    {
                        CloseModal();
                        App.Activity?.OpenDocumentPicker(MainActivity.RequestBgImageCode, "image/*");
                    };
                    body.Children.Add(bgBtn);
                }
            }
        }, bodyActions.ToArray());
    }

    private async Task ImportCustomMenuUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, act.GetDisplayName(uri, "menu.gba"), "menus");
        await Task.Run(() => session.ChooseMenu(session.IsFixed ? 0 : 3, path));
        RenderQueue();
        AddLog($"已载入自定义菜单：{Path.GetFileName(path)}");
    }

    private async Task ApplyLkBackgroundUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, act.GetDisplayName(uri, "bg.png"), "covers");
        await Task.Run(() => session.SetBackground(path));
        RenderQueue();
        AddLog("已更新 LK 菜单背景图。");
    }

    private void OpenGameActionModal(GameRow row)
    {
        int index = row.Index;
        bool editable = !session.IsRtc && session.Profile != Form1.BurnProfileMode.Vfhram;
        GameOptions? opts = session.IsFixed || session.IsMix ? null : session.Options(index);

        TextBox titleBox = new() { Text = row.Title, Watermark = "游戏标题" };
        AvCheckBox chkWait = new() { Content = "WAITCNT 加速补丁", IsChecked = opts?.Waitcnt == true, IsVisible = opts is not null && !session.IsGb && !row.Installed };
        AvCheckBox chkSram = new() { Content = "转换为 SRAM 存档", IsChecked = opts?.Sram == true, IsVisible = opts?.CanSram == true };
        AvCheckBox chkFlash = new() { Content = "转换为 FLASH 存档", IsChecked = opts?.Flash == true, IsVisible = opts?.CanFlash == true };
        AvCheckBox chkBatt = new() { Content = "免电池补丁", IsChecked = opts?.Batteryless == true, IsVisible = opts?.CanBatteryless == true };
        AvCheckBox chkDed = new() { Content = "独占存档 Bank", IsChecked = opts?.Dedicated == true, IsVisible = opts?.CanEditSave == true };
        chkSram.IsCheckedChanged += (_, _) => { if (chkSram.IsChecked == true) chkFlash.IsChecked = false; };
        chkFlash.IsCheckedChanged += (_, _) => { if (chkFlash.IsChecked == true) chkSram.IsChecked = false; };

        ShowModal($"#{row.Number} · {row.Title}", body =>
        {
            if (editable)
            {
                body.Children.Add(new TextBlock { Text = "标题（无菜单/固定槽限 ASCII 头部标题）", FontSize = 11, Opacity = 0.72 });
                body.Children.Add(titleBox);
            }
            if (chkWait.IsVisible) body.Children.Add(chkWait);
            if (chkSram.IsVisible) body.Children.Add(chkSram);
            if (chkFlash.IsVisible) body.Children.Add(chkFlash);
            if (chkBatt.IsVisible) body.Children.Add(chkBatt);
            if (chkDed.IsVisible) body.Children.Add(chkDed);

            var moveRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 6 };
            var btnUp = new AvButton { Content = "上移", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            var btnDown = new AvButton { Content = "下移", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            var btnRep = new AvButton { Content = "替换 ROM", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            btnUp.Click += (_, _) => { CloseModal(); session.Move(index, -1); RenderQueue(); };
            btnDown.Click += (_, _) => { CloseModal(); session.Move(index, 1); RenderQueue(); };
            btnRep.Click += (_, _) => { CloseModal(); pendingReplaceIndex = index; App.Activity?.OpenSingleRomPicker(); };
            moveRow.Children.Add(btnUp);
            Grid.SetColumn(btnDown, 1); moveRow.Children.Add(btnDown);
            Grid.SetColumn(btnRep, 2); moveRow.Children.Add(btnRep);
            body.Children.Add(moveRow);

            var extraRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6 };
            var btnExpRom = new AvButton { Content = "导出 ROM", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            var btnPickCov = new AvButton { Content = "换封面…", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = session.CanEditCover(index) };
            btnExpRom.Click += async (_, _) =>
            {
                CloseModal();
                await RunSafe(async () =>
                {
                    var ct = activeCts?.Token ?? CancellationToken.None;
                    byte[] rom = await Task.Run(() => session.ReadGame(index, ct));
                    string fname = $"{SanitizeFileName(row.Title)}.{session.GameExtension(index)}";
                    pendingSaveBytes = rom;
                    App.Activity?.OpenCreateFilePicker(fname, "application/octet-stream", fname);
                }, showProgress: true);
            };
            btnPickCov.Click += (_, _) =>
            {
                CloseModal();
                pendingCoverEditIndex = index;
                App.Activity?.OpenDocumentPicker(MainActivity.RequestCoverImageCode, "image/*");
            };
            extraRow.Children.Add(btnExpRom);
            Grid.SetColumn(btnPickCov, 1); extraRow.Children.Add(btnPickCov);
            body.Children.Add(extraRow);

            if (row.Installed)
            {
                var saveRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6 };
                var btnExpSav = new AvButton { Content = "导出存档", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                var btnClrSav = new AvButton { Content = "清除存档", Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                btnExpSav.Click += async (_, _) => { CloseModal(); await RunSafe(() => ExportSaveByIndexAsync(index, row.Title)); };
                btnClrSav.Click += async (_, _) => { CloseModal(); await RunSafe(async () => { await Task.Run(() => session.ClearSave(index)); RenderQueue(); AddLog($"已清除存档：{row.Title}"); }); };
                saveRow.Children.Add(btnExpSav);
                Grid.SetColumn(btnClrSav, 1); saveRow.Children.Add(btnClrSav);
                body.Children.Add(saveRow);
            }
        },
        ("移除", "danger", () =>
        {
            CloseModal();
            try { session.Remove(index); selectedRowIndex = -1; RenderQueue(); RefreshSaveGameList(); }
            catch (Exception ex) { ShowNoticeModal("移除失败", ex.Message); }
        }),
        ("取消", "", CloseModal),
        ("保存", "primary", () =>
        {
            CloseModal();
            try
            {
                GameOptions? updated = opts is null ? null : opts with
                {
                    Waitcnt = chkWait.IsChecked == true,
                    Sram = chkSram.IsChecked == true,
                    Flash = chkFlash.IsChecked == true,
                    Batteryless = chkBatt.IsChecked == true,
                    Dedicated = chkDed.IsChecked == true,
                };
                if (editable) session.Edit(index, titleBox.Text ?? row.Title, updated);
                RenderQueue();
                RefreshSaveGameList();
            }
            catch (Exception ex) { ShowNoticeModal("保存失败", ex.Message); }
        }));
    }

    private async Task ScanRomTreeAndShowPickerAsync(Android.Net.Uri treeUri)
    {
        var act = App.Activity;
        if (act?.ContentResolver is not { } resolver) return;

        var found = await Task.Run(() =>
        {
            var list = new List<ScannedRomItem>();
            string? rootDocId = DocumentsContract.GetTreeDocumentId(treeUri);
            if (string.IsNullOrEmpty(rootDocId)) return list;
            var stack = new Stack<(string Id, string Rel)>();
            stack.Push((rootDocId, ""));
            string[] proj =
            [
                DocumentsContract.Document.ColumnDocumentId,
                DocumentsContract.Document.ColumnDisplayName,
                DocumentsContract.Document.ColumnMimeType,
                DocumentsContract.Document.ColumnSize,
            ];
            while (stack.Count > 0)
            {
                var (docId, rel) = stack.Pop();
                var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, docId);
                using var cursor = resolver.Query(childrenUri!, proj, null, null, null);
                if (cursor is null) continue;
                while (cursor.MoveToNext())
                {
                    string childId = cursor.GetString(0) ?? "";
                    string name = cursor.GetString(1) ?? "";
                    string mime = cursor.GetString(2) ?? "";
                    long size = cursor.GetLong(3);
                    string childRel = string.IsNullOrEmpty(rel) ? name : $"{rel}/{name}";
                    if (mime == DocumentsContract.Document.MimeTypeDir)
                    {
                        stack.Push((childId, childRel));
                        continue;
                    }
                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    if (ext is not (".gba" or ".agb" or ".gbc" or ".gb" or ".nes" or ".sfc" or ".smc" or ".md" or ".gen" or ".smd" or ".zip"))
                        continue;
                    var fileUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, childId)!;
                    list.Add(new ScannedRomItem(name, childRel, ext, size, fileUri));
                }
            }
            return list.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        });

        if (found.Count == 0)
        {
            ShowNoticeModal("ROM 扫描结果", "该目录内未找到兼容的 ROM 文件（.gba/.gb/.gbc/.nes/.sfc/.md/.zip）。");
            return;
        }

        var selectedSet = new HashSet<ScannedRomItem>();
        ShowModal($"ROM 库（共 {found.Count} 款）", body =>
        {
            var filterBox = new TextBox { Watermark = "搜索文件名…" };
            var listHost = new StackPanel { Spacing = 6 };
            void Rebuild()
            {
                listHost.Children.Clear();
                string kw = (filterBox.Text ?? "").Trim();
                foreach (var item in found)
                {
                    if (kw.Length > 0 && !item.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
                    var chk = new AvCheckBox
                    {
                        Content = $"{item.DisplayName} ({item.SizeBytes / 1048576d:0.##} MiB)",
                        IsChecked = selectedSet.Contains(item),
                        FontSize = 12,
                    };
                    var capItem = item;
                    chk.IsCheckedChanged += (_, _) =>
                    {
                        if (chk.IsChecked == true) selectedSet.Add(capItem);
                        else selectedSet.Remove(capItem);
                    };
                    listHost.Children.Add(chk);
                }
            }
            filterBox.TextChanged += (_, _) => Rebuild();
            body.Children.Add(filterBox);
            body.Children.Add(listHost);
            Rebuild();
        },
        ("重选目录", "", () => { CloseModal(); App.Activity?.OpenFolderPicker(MainActivity.RequestRomTreeCode); }),
        ("取消", "", CloseModal),
        ("导入选中", "primary", () =>
        {
            CloseModal();
            if (selectedSet.Count == 0) return;
            _ = RunSafe(async () =>
            {
                var paths = new List<string>();
                foreach (var item in selectedSet)
                    paths.Add(await act.CopyUriToCacheAsync(item.Uri, item.DisplayName, "roms"));
                await Task.Run(() => session.Import(paths));
                RenderQueue();
                RefreshSaveGameList();
                AddLog($"已从目录导入 {paths.Count} 款 ROM。");
            });
        }));
    }

    private async Task ImportSingleRomUriAsync(Android.Net.Uri uri)
    {
        if (App.Activity is not { } act) return;
        string name = act.GetDisplayName(uri, "rom.gba");
        string path = await act.CopyUriToCacheAsync(uri, name, "roms");
        int? replaceIdx = pendingReplaceIndex >= 0 ? pendingReplaceIndex : null;
        pendingReplaceIndex = -1;
        await Task.Run(() => session.Import([path], replaceIdx));
        RenderQueue();
        RefreshSaveGameList();
        AddLog($"{(replaceIdx.HasValue ? "已替换" : "已添加")} ROM：{name}");
    }

    private async Task ApplyPickedCoverUriAsync(Android.Net.Uri uri)
    {
        if (pendingCoverEditIndex < 0) return;
        int idx = pendingCoverEditIndex;
        pendingCoverEditIndex = -1;
        if (App.Activity is not { } act) return;
        string path = await act.CopyUriToCacheAsync(uri, $"manual_{idx}_{DateTime.UtcNow.Ticks}.png", "covers");
        await Task.Run(() => session.SetCover(idx, path));
        RenderQueue();
        AddLog($"已手动设置封面：#{idx + 1:00}");
    }

    private async Task MatchMissingCoversAsync(bool includeCleared)
    {
        if (!session.CanBatchMatchCovers)
        {
            AddLog("当前卡型/菜单不支持封面匹配（需 GBA 合卡 + NS/NS Lite 菜单）。");
            return;
        }
        var mode = AppConfigService.LoadOnlineCoverSource();
        var targets = new List<(int Index, string Code)>();
        for (int i = 0; i < session.GameCount; i++)
            if (session.NeedsCoverMatch(i, includeCleared))
                targets.Add((i, session.GetGbaGameCode(i)));
        if (targets.Count == 0)
        {
            AddLog("没有需要匹配封面的游戏（已有/手动封面已保留）。");
            return;
        }
        int hit = 0;
        foreach (var (idx, code) in targets)
        {
            string? local = session.TryFindLocalCatalogCover(code);
            if (local is null)
            {
                var res = await OnlineCoverCatalogService.FetchGbaCoverAsync(code, OnlineCoverArtKind.Boxart, mode);
                if (res.Found) local = res.LocalPath;
            }
            if (!string.IsNullOrWhiteSpace(local) && session.ApplyMatchedCoverIfEligible(idx, local, includeCleared))
                hit++;
        }
        RenderQueue();
        AddLog($"一键匹配封面完成：成功 {hit}/{targets.Count}（已有和手动封面已保留）。");
    }

    private void OpenCoverManagerModal()
    {
        if (session.IsGb || session.IsMix || session.IsSingle)
        {
            ShowNoticeModal("封面管理", "封面管理仅适用于 GBA 合卡（NS / NS Lite 菜单）。");
            return;
        }
        var rows = session.Rows().Where(r => r.Index >= 0 && !r.Empty).ToList();
        ShowModal($"封面管理（{rows.Count} 款）", body =>
        {
            foreach (var row in rows)
            {
                int idx = row.Index;
                string code = session.GetGbaGameCode(idx);
                string? cover = session.GetCurrentCoverFilePath(idx);
                bool cleared = session.IsCoverCleared(idx);
                bool installedCover = session.HasInstalledCartCover(idx);
                string status = cover is not null ? "已有封面"
                    : installedCover ? "卡内封面"
                    : cleared ? "已清除"
                    : code.Length == 4 ? "待匹配" : "无官方码";

                var itemCard = new Border { Classes = { "row-card" }, Padding = new Thickness(8, 6) };
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("44,*,Auto"), ColumnSpacing = 8 };
                var thumb = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(AvColor.FromArgb(26, 0, 105, 81)), ClipToBounds = true };
                if (cover is not null && File.Exists(cover))
                {
                    try { using var fs = File.OpenRead(cover); thumb.Child = new AvImage { Source = AvBitmap.DecodeToWidth(fs, 80), Stretch = Stretch.UniformToFill }; }
                    catch { }
                }
                if (thumb.Child is null)
                    thumb.Child = new TextBlock { Text = code.Length == 4 ? code : "—", FontSize = 10, FontFamily = new FontFamily("monospace"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                g.Children.Add(thumb);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                info.Children.Add(new TextBlock { Text = row.Title, FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock { Text = $"{(code.Length == 4 ? code : "----")} · {status}", FontSize = 11, Opacity = 0.7 });
                Grid.SetColumn(info, 1); g.Children.Add(info);

                var ops = new StackPanel { Orientation = AvOrientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                var bPick = new AvButton { Content = "选图", Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = session.CanEditCover(idx) };
                var bClr = new AvButton { Content = "清除", Padding = new Thickness(6, 3), FontSize = 11, IsEnabled = session.CanEditCover(idx) };
                bPick.Click += (_, _) => { CloseModal(); pendingCoverEditIndex = idx; App.Activity?.OpenDocumentPicker(MainActivity.RequestCoverImageCode, "image/*"); };
                bClr.Click += (_, _) => { try { session.SetCover(idx, null); CloseModal(); RenderQueue(); OpenCoverManagerModal(); } catch (Exception ex) { ShowNoticeModal("清除失败", ex.Message); } };
                ops.Children.Add(bPick);
                ops.Children.Add(bClr);
                Grid.SetColumn(ops, 2); g.Children.Add(ops);

                itemCard.Child = g;
                body.Children.Add(itemCard);
            }
        },
        ("关闭", "", CloseModal),
        ("匹配缺失", "primary", () =>
        {
            CloseModal();
            _ = RunSafe(() => MatchMissingCoversAsync(includeCleared: true));
        }));
    }

    private async Task ExportImageAsync()
    {
        if (!session.HasContent)
            throw new InvalidOperationException("工作区为空，无法导出镜像。");
        var ct = activeCts?.Token ?? CancellationToken.None;
        string ext = session.ImageExtension;
        string temp = Path.Combine(AppContext.BaseDirectory, $"export_{Guid.NewGuid():N}.{ext}");
        try
        {
            await Task.Run(() => session.ExportImage(temp, ct));
            pendingSaveBytes = await File.ReadAllBytesAsync(temp, ct);
            string suggested = $"ChisFlash.{ext}";
            App.Activity?.OpenCreateFilePicker(suggested, "application/octet-stream", suggested);
            AddLog($"镜像构建完成：{suggested}（{pendingSaveBytes.Length / 1048576d:0.00} MiB）");
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private async Task BurnAsync()
    {
        await EnsureReadyForHardwareAsync();
        if (ChkLowBatt.IsChecked == true && App.Activity is { } act)
        {
            int batt = act.GetBatteryPercent();
            if (batt is > 0 and < 20)
                throw new InvalidOperationException($"手机电量仅 {batt}%，建议充电后再烧录以防 OTG 供电跌落。");
        }

        string desc = session.DescribeWrite();
        bool ok = await ShowConfirmAsync("确认写入卡带", desc, destructive: true);
        if (!ok) return;

        var ct = activeCts?.Token ?? CancellationToken.None;
        var activity = App.Activity;
        isBurningForeground = true;
        if (activity is not null)
        {
            activity.SetKeepScreenOn(true);
            BurnForegroundService.StartOrUpdate(activity, "ChisFlash Water", "准备写入卡带…", 0);
        }

        bool burnedOk = false;
        try
        {
            session.BeginOperation();
            await Task.Run(() => session.Burn(ct), ct);
            burnedOk = true;
        }
        catch
        {
            session.InvalidateAfterFailedWrite();
            throw;
        }
        finally
        {
            isBurningForeground = false;
            if (activity is not null)
            {
                activity.SetKeepScreenOn(false);
                if (burnedOk)
                {
                    BurnForegroundService.VibrateDone(activity);
                    BurnForegroundService.Stop(activity, "ChisFlash Water", "烧录完成，正在自动重新扫描…");
                }
                else
                {
                    BurnForegroundService.Stop(activity);
                }
            }
        }

        AddLog("烧录完成！正在自动重新扫描卡带…");
        try
        {
            await session.AnalyzeAsync(configuration: true, preserveProfile: true);
        }
        catch (Exception ex)
        {
            AddLog($"烧录已完成，但自动重扫失败：{ex.Message}");
        }
        RenderQueue();
        RefreshSaveGameList();
        ShowNoticeModal("烧录完成", "已成功写入卡带并完成自动重新扫描。");
    }

    private void OpenMaintenanceModal()
    {
        ShowModal("卡带维护工具", body =>
        {
            var tasks = new (Maintenance Task, string Label, string Style)[]
            {
                (Maintenance.UnlockPpb, "解锁 PPB 写保护", ""),
                (Maintenance.EraseConfiguration, "擦除菜单配置区", ""),
                (Maintenance.RebuildMix, "重建 MIX 配置目录", ""),
                (Maintenance.EraseNor, "全片擦除 NOR（危险）", "danger"),
            };
            foreach (var (task, label, style) in tasks)
            {
                var btn = new AvButton { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 10) };
                if (!string.IsNullOrEmpty(style)) btn.Classes.Add(style);
                btn.Click += async (_, _) =>
                {
                    CloseModal();
                    await RunSafe(async () =>
                    {
                        await EnsureReadyForHardwareAsync();
                        bool ok = await ShowConfirmAsync("确认维护操作", $"即将执行「{label}」，是否继续？", destructive: task == Maintenance.EraseNor);
                        if (!ok) return;
                        var ct = activeCts?.Token ?? CancellationToken.None;
                        await Task.Run(() => session.Maintain(task, ct), ct);
                        RenderQueue();
                        AddLog($"维护操作已完成：{label}");
                    }, showProgress: true);
                };
                body.Children.Add(btn);
            }
        }, ("关闭", "", CloseModal));
    }

    private static string SanitizeFileName(string raw)
    {
        string name = string.IsNullOrWhiteSpace(raw) ? "rom" : raw.Trim();
        foreach (char bad in Path.GetInvalidFileNameChars())
            name = name.Replace(bad, '_');
        return name;
    }
}
