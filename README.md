# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r48 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r48/ChisFlash-Water-2.046-r48-Beta-win-x64.zip)**

**Android** · [ARM64 APK (r49)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r49/ChisFlash-Water-2.046-r49-Beta-android-arm64.apk)

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r48/ChisFlash-Water-2.046-r48-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r48/ChisFlash-Water-2.046-r48-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r48/ChisFlash-Water-2.046-r48-Beta-linux-arm64.tar.gz) · [ARM32 (ARMv7)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r48/ChisFlash-Water-2.046-r48-Beta-linux-arm.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r48/ChisFlash-Water-2.046-r48-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r48/ChisFlash-Water-2.046-r48-Beta-osx-arm64.tar.gz)

[Android r49 release notes](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r49) · [Release notes for r48](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r48) · [Previous release (r47)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r47) · [Changelog](CHANGELOG.txt)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r48 · December 25, 2026**

- **In-app auto-update across all 8 platforms**:
  - Updated shared `ClientReleaseUpdate` to match all `ChisFlash-Water-*-Beta-<rid>` release assets with streaming progress.
  - **Windows / Linux / macOS**: Added the **Help** menu (`Check for updates…`, `Check for client updates on startup`, `View releases on GitHub`) and first-launch release notes dialog. Supports in-place `.zip` (Windows) and `.tar.gz` (Linux & macOS `.app/Contents/` with `0755` executable permission restore, preserving `config.ini`) upgrades with automatic restart.
  - **Android**: Added startup check, top-bar `Update` badge, Settings check button, and in-app APK download & installer launch via `FileProvider` (signed with the same release key for seamless upgrades).
- **Android ARM64 client — full bilingual localization & desktop parity**:
  - Built with Avalonia 11.3.23 and SkiaSharp 3.119.0 sharing the desktop `Form1` session engine via `SharedSession.props`, with all 13/13 native `.so` libraries verified for Android 16 **16 KB ELF page alignment** (zero `XA0141` warnings).
  - Complete English / Chinese UI (`341` synchronized `[mobile]` keys, zero hardcoded CJK strings, enforced by `ChisFlash.DesktopChecks`).
  - Connected all 7 remaining desktop-parity entries: save/ROM length pickers, generic CH340/CDC-ACM serial enumeration with manual programmer override (11 modules) & GB-Link boot button, persistent SAF ROM/save folder URIs, online GBA menu sync (`GbaMenuSync`), MIX mode NES configuration dialog, 120 ms live gyro/tilt polling & Pokémon Gen 2/Gen 3 RTC save offset calculator, background automatic cover matching, and manual theme picker (`System / Light / Dark`).
- **Online cover catalog & capacity overflow highlights (r47+)**:
  - Embedded 3,555-entry GBA game-code index with `jsDelivr CDN` / `libretro-thumbnails` fallback, explicit **Match covers** button (preserves manual/existing covers), and compact list **Manage covers…** view.
  - Automatic 4 MiB bucket allocation warnings (orange expanded labels such as `8.3 → 12M`) and full-row red borders for overflowing games.

The desktop client passed **1,084 offline checks** (including i18n parity, zero hardcoded CJK scan, 8-platform update matching, and `.zip`/`.tar.gz` extraction & path-traversal tests). Real-hardware verification of in-app upgrades, Android OTG, and Raspberry Pi OS (`linux-arm` / `linux-arm64`) is still pending.

Download the package for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app` (unsigned / not notarized). On Android, install the `.apk` (Android 8.0+ / API 26+, ARM64).

<details>
<summary>中文</summary>

- **打通全 8 平台应用内自动检查更新与原地升级**：
  - 升级共享 `ClientReleaseUpdate`，支持全部 `ChisFlash-Water-*-Beta-<rid>` 资产后缀匹配与流式下载进度。
  - **Windows / Linux / macOS**：新增顶部「帮助」菜单（`检查更新…`、`启动时检查客户端更新`、`在 GitHub 查看发布版本`）以及升级后首次启动更新日志弹窗。支持 Windows `.zip` 与 Linux/macOS `.tar.gz`（含 `.app/Contents/` 与 `0755` 可执行权限恢复、保留 `config.ini`）下载替换并自动重启。
  - **Android**：新增启动检查、顶部栏 `有更新` 提醒徽章、设置页检查按钮及应用内下载 APK 并通过 `FileProvider` 拉起系统安装器覆盖升级。
- **Android ARM64 客户端全量双语与桌面端功能对齐**：
  - 基于 Avalonia 11.3.23 与 SkiaSharp 3.119.0，通过 `SharedSession.props` 与桌面端共用同一套 `Form1` 会话引擎，`13/13` 个 `lib/arm64-v8a/*.so` 实证满足 Android 16 **16 KB ELF 页对齐**（零 `XA0141` 警告）。
  - 补齐 341 个 `[mobile]` 对齐中英双语键，清空全部硬编码中文字符串，并加入 `ChisFlash.DesktopChecks` 永久防漏门禁。
  - 接齐全部 7 项入口：导出存档/读取 ROM 长度选择、放行 CH340/CDC-ACM 串口并支持手动选烧录器型号（11 种）与 GB-Link 引导、SAF ROM/存档目录持久化恢复、在线同步 GBA 菜单（`GbaMenuSync`）、MIX 模式 NES 配置弹窗、陀螺仪/倾斜 `120 ms` 连续实时监控与宝可梦 Gen 2/Gen 3 存档 RTC 偏置反算、导入 ROM 后后台自动匹配封面及主题切换（跟随系统/浅色/深色）。
- **公共在线封面库与超容整行红框（r47 起）**：
  - 内嵌 3,555 条 GBA 游戏码索引，`jsDelivr CDN` / `libretro` 双源回落与本地缓存，显式「一键匹配封面」（保留手动/已有封面）及紧凑列表式「封面管理…」。
  - 自动按 4 MiB 分桶计算占用并橙色标注跨 4M 行（如 `8.3 → 12M`），超容游戏整行红框与底部红字告警。

桌面版通过 **1,084 项离线检查**。各平台在线原地升级、Android OTG 实卡与树莓派真机（`linux-arm` / `linux-arm64`）仍待实测验证。

请按系统选择对应安装包。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`（未签名/公证），Android 侧载安装 `.apk`（Android 8.0+ / API 26+，ARM64）。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

- [v2.046-r49 (Android)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r49)
- [v2.046-r47](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r47)
- [v2.046-r46](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r46)
- [v2.046-r45](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r45)
- [v2.046-r43](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r43)
- [v2.046-r42](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r42)
- [v2.046-r41](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r41)
- [v2.046-r39](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r39)
- [v2.046-r38](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r38)
- [v2.046-r37](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r37)
- [v2.046-r36](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r36)
- [v2.046-r35](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r35)
- [v2.046-r34](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r34)
- [v2.046-r33](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r33)
- [v2.046-r32](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r32)
- [v2.046-r31](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r31)
- [v2.046-r30](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r30)
- [v2.046-r29 (with Builder 0.92.7)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r29)
- [v2.046-r28 (with Builder 0.92.6)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r28)
- [v2.046-r27](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r27)
- [v2.046-r26](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r26)
- [v2.046-r25](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r25)
- [v2.046-r24](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r24)
- [v2.046-r23](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r23)
- [v2.046-r22](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r22)
- [v2.046-r16-0.92.5](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r16-0.92.5)
- [v2.046-r15-0.92.5](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r15-0.92.5)
- [v2.031-0.91](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.031-0.91)

</details>

## Acknowledgements

- **Online cover art**: [libretro-thumbnails (`Nintendo_-_Game_Boy_Advance`)](https://github.com/libretro-thumbnails/Nintendo_-_Game_Boy_Advance) and the official mirror ([thumbnails.libretro.com](https://thumbnails.libretro.com/)), delivered via [jsDelivr](https://www.jsdelivr.com/). Cover images are not bundled with the app; they are fetched on demand into your local cache and online lookup can be disabled at any time. All artwork rights belong to their respective copyright holders.
- **GBA multicart menus & embedded font**: Lesserkuma / ZainDORp / orzgithub projects ([GPL v3](LICENSES/GBA-menu-GPL-3.0.txt)), and the embedded **Fusion Pixel** font by TakWolf ([SIL OFL 1.1](LICENSES/Fusion-Pixel-OFL-1.1.txt)).
- **Cartridge & programmer protocols**: [FlashGBX](https://github.com/lesserkuma/FlashGBX) by Lesserkuma (official GBA/GBC cartridge handling, GBxCart RW / GBFlash protocol and Pocket Camera references), [GB-Link Cart Doctor](https://github.com/GB-Link/gb-cart-doctor-web) (based on FIX94, Lorenzooone, Chishm and Dark Fader; [GB-Link-NOTICE.txt](ChisFlashWaterClient/Assets/GB-Link-NOTICE.txt)), and [pret/pokeemerald](https://github.com/pret/pokeemerald) (Gen 3 save RTC offset layout reference).
- **NES header database**: `MesenNesDB` from [Mesen2](https://github.com/SourMesen/Mesen2) (based on NES 2.0 header DB / NesCartDB / Nestopia; [Mesen-LICENSE](GbaMultiMenuBuilder/Fc/Mesen-LICENSE)).
- **Cross-platform frameworks & libraries**: [.NET 9](https://github.com/dotnet/runtime), [Avalonia UI](https://github.com/AvaloniaUI/Avalonia) (with Inter font), [SkiaSharp](https://github.com/mono/SkiaSharp) and HarfBuzzSharp.

See [LICENSES/README.md](LICENSES/README.md) and [LICENSES/NOTICE.txt](LICENSES/NOTICE.txt) for full third-party licence notices.

<details>
<summary>致谢（中文）</summary>

- **在线封面库**：[libretro-thumbnails（`Nintendo_-_Game_Boy_Advance`）](https://github.com/libretro-thumbnails/Nintendo_-_Game_Boy_Advance) 及官方镜像（[thumbnails.libretro.com](https://thumbnails.libretro.com/)），并由 [jsDelivr](https://www.jsdelivr.com/) 提供公共 CDN 加速分发服务。客户端安装包不内置封面图片，仅在用户需要时按需拉取到本地缓存，并可随时切换为「仅本地」关闭在线拉取。所有封面图片的版权归原版权方所有。
- **GBA 合卡菜单与内置字体**：Lesserkuma / ZainDORp / orzgithub 相关开源项目（[GPL v3](LICENSES/GBA-menu-GPL-3.0.txt)），以及 TakWolf 提供的 **Fusion Pixel（缝合像素字体）**（[SIL OFL 1.1](LICENSES/Fusion-Pixel-OFL-1.1.txt)）。
- **卡带与烧录器协议参考**：Lesserkuma 的 [FlashGBX](https://github.com/lesserkuma/FlashGBX)（正版 GBA/GBC 卡带读写、GBxCart RW / GBFlash 协议与口袋相机参考）、[GB-Link Cart Doctor](https://github.com/GB-Link/gb-cart-doctor-web)（基于 FIX94、Lorenzooone、Chishm 与 Dark Fader；[GB-Link-NOTICE.txt](ChisFlashWaterClient/Assets/GB-Link-NOTICE.txt)）以及 [pret/pokeemerald](https://github.com/pret/pokeemerald)（Gen 3 存档 RTC 偏置结构参考）。
- **NES 头数据库**：[Mesen2](https://github.com/SourMesen/Mesen2) 的 `MesenNesDB`（基于 NES 2.0 header DB / NesCartDB / Nestopia；[Mesen-LICENSE](GbaMultiMenuBuilder/Fc/Mesen-LICENSE)）。
- **跨平台框架与基础库**：[.NET 9](https://github.com/dotnet/runtime)、[Avalonia UI](https://github.com/AvaloniaUI/Avalonia)（含 Inter 字体）、[SkiaSharp](https://github.com/mono/SkiaSharp) 与 HarfBuzzSharp。

完整第三方许可与来源声明见 [LICENSES/README.md](LICENSES/README.md) 与 [LICENSES/NOTICE.txt](LICENSES/NOTICE.txt)。

</details>
