# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r50 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-win-x64.zip)**

**Android** · [ARM64 APK](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-android-arm64.apk)

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-linux-arm64.tar.gz) · [ARM32 (ARMv7)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-linux-arm.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r50/ChisFlash-Water-2.046-r50-Beta-osx-arm64.tar.gz)

[Release notes for r50](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r50) · [Android r49](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r49) · [Previous release (r48)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r48) · [Changelog](CHANGELOG.txt)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r50 · December 28, 2026**

- **Dynamic online GBA menu sync across all 8 platforms**:
  - Restored startup automatic menu sync on Windows, Linux, macOS and Android (previously missing on the Avalonia desktop and Android clients), with **Automatically Sync Menus** toggles and current-version display (`Resources` menu on desktop, `Settings` tab on Android).
  - Upgraded `GbaMenuSync` to a dynamic catalog (`menu-cache/catalog.json`, compatible with legacy `active-release.txt`): discovers and downloads any valid `.gba` menu asset published on `ChisLightyear/ChisFlash-Multicart-Menus` per file, supports hotfix releases, deduplicates legacy aliases, ignores non-menu assets, self-heals missing files, and lists newly synced menus (such as `nacOS`, `Nindows 95`, `Nindows XP`) automatically in the menu picker.
- **English-default bundled NS menus & language preservation**:
  - Restored bundled `menu_NS.gba` and `menu_NSLite.gba` to `v2026.11.30-r6` (fixes the r45/r48 regression that reverted to the Chinese-default R4 build) and packaged `Assets/menu-version.txt` in all desktop and Android releases.
  - Preserved NS menu settings (`SettingsMagic = 0x53`, `SettingsFlags`) in the KUMA status sector across all cartridge write/rebuild paths, and initialized unset NS / NS Lite carts to match the client UI language.
- **Android parity & native USB MTP**:
  - Merged modular cartridge capability alignment, native USB MTP management for WaterLink Chimera (`UsbBulkMtpClient` / `AndroidUsbMtpManager`), and UI smoothness polish.
- **All-platform auto-update retained (r48+)**:
  - Windows `.zip`, Linux/macOS `.tar.gz` (in-place replacement, `0755` executable restore, `config.ini` preserved), and Android `.apk` (`FileProvider` same-key upgrade) all continue to match `ChisFlash-Water-*-Beta-<rid>.*`.

The desktop client passed **1,131 offline checks** (including dynamic multi-menu sync, status-sector language preservation, i18n parity, zero hardcoded CJK scan, 8-platform update matching, and `.zip`/`.tar.gz` extraction & path-traversal tests). Real-hardware verification of in-app upgrades, Android OTG, and Raspberry Pi OS (`linux-arm` / `linux-arm64`) is still pending.

Download the package for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app` (unsigned / not notarized). On Android, install the `.apk` (Android 8.0+ / API 26+, ARM64).

<details>
<summary>中文</summary>

- **全 8 平台恢复并升级动态在线 GBA 菜单同步**：
  - 恢复 Windows / Linux / macOS / Android 启动自动同步 GBA 菜单，并补齐自动同步开关与当前版本显示（桌面端位于「资源」菜单，Android 端位于「设置」页）。
  - 将 `GbaMenuSync` 升级为动态全量目录同步（`menu-cache/catalog.json`，兼容旧版 `active-release.txt`）：按文件拉取 `ChisLightyear/ChisFlash-Multicart-Menus` 发布的全部有效 `.gba` 菜单，支持热修增量发布、历史别名去重、忽略非菜单附件与单文件缺失自愈，新发布的菜单（如 `nacOS`、`Nindows 95`、`Nindows XP`）会自动出现在菜单选择器中。
- **随包 NS 菜单恢复英文默认版并保留语言设置**：
  - 将随包 `menu_NS.gba` / `menu_NSLite.gba` 恢复至 `v2026.11.30-r6`（修复 r45/r48 误回退到中文默认旧 R4 的问题），并在全平台发布包中补齐 `Assets/menu-version.txt`。
  - 全写卡路径保留 KUMA 状态扇区中的 NS 菜单设置（`SettingsMagic = 0x53`、`SettingsFlags`），新卡/未设置时按当前上位机界面语言自动初始化。
- **Android 积木化能力对齐与原生 USB MTP**：
  - 合入水线 Chimera 原生 USB MTP 直管（`UsbBulkMtpClient` / `AndroidUsbMtpManager`）、模块化卡带能力对齐及界面流畅度优化。
- **全平台自动更新完整保留（r48 起）**：
  - Windows `.zip`、Linux/macOS `.tar.gz`（原地替换、恢复 `0755` 权限、保留 `config.ini`）与 Android `.apk`（同密钥 `FileProvider` 覆盖升级）均继续匹配 `ChisFlash-Water-*-Beta-<rid>.*`。

桌面版通过 **1,131 项离线检查**。各平台在线原地升级、Android OTG 实卡与树莓派真机（`linux-arm` / `linux-arm64`）仍待实测验证。

请按系统选择对应安装包。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`（未签名/公证），Android 侧载安装 `.apk`（Android 8.0+ / API 26+，ARM64）。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

- [v2.046-r49 (Android)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r49)
- [v2.046-r48](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r48)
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
