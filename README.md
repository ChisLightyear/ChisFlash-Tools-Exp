# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r53 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-win-x64.zip)**

**Android** · [ARM64 APK](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-android-arm64.apk)

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-linux-arm64.tar.gz) · [ARM32 (ARMv7)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-linux-arm.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r53/ChisFlash-Water-2.046-r53-Beta-osx-arm64.tar.gz)

[Release notes for r53](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r53) · [Previous release (r52)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r52) · [r51](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r51) · [Changelog](CHANGELOG.txt)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r53 · December 30, 2026**

- **FlashGBX custom config library mode & bundled CH347 driver installer**:
  - Sync the official FlashGBX config library or import custom `.txt` scripts on desktop and Android, auto-match cartridges by Flash ID & CFI, and flash/backup AGB & DMG cartridges across Carbonate, chisburner, WaterLink, GB-Link, LK flashers, and Bacon. Windows `win-x64` bundles `Drivers/CH347` with one-click driver installation.
- **One-click title A–Z / Z–A sorting, non-blocking ROM header repair & save fixes**:
  - Sort multicart queues naturally by title first letter (punctuation → numbers → English → Chinese Hanyu Pinyin) by clicking the `Game / Menu` header or sort button. Unpadded or modified GB/GBC/GBA ROMs now show a detailed health warning with one-click staged header & checksum repair (with batch apply, never touching original files). Restored full `128 KiB` default save export and `!flash` Bank 0 reset on `1.0V / 1.2V / 1.2L` AG32 virtual-save carts.
- **macOS `.app` bundle seal & Apple Silicon `.NET 9` crash fix**:
  - Adopted strict Apple TN2206 bundle layout (`Contents/Resources` for read-only assets, `~/Library/Application Support/ChisFlashWaterClient` for mutable `covers` / `Assets/Fonts` / `Cores`), added full `CodeResources` + Mach-O 3-slot ad-hoc sealing (`MacBundleAdHocSigner`) and post-update quarantine cleanup/re-signing, and disabled macOS single-file compression & ReadyToRun (`DOTNET_ReadyToRun=0`) to eliminate random `AccessViolationException` crashes on Apple Silicon.
- **Standalone `ChisFlash.Session` & 9 polymorphic `IWorkspaceMode` behavior blocks**:
  - Extracted a Skia-version-agnostic `ChisFlash.Session` class library, retired `ChisFlash.SourceBridge` (removing 14,500+ lines of dead legacy WinForms code), refactored workspace cascades into 9 dedicated `IWorkspaceMode` blocks, and expanded automated verification to **2,065 offline checks** (including 6,000-step chaos fuzzing).

Download the package for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app` (ad-hoc signed; if Gatekeeper blocks a browser download, run `xattr -dr com.apple.quarantine "/Applications/ChisFlash Water.app"` once). On Android, install the `.apk` (Android 8.0+ / API 26+, ARM64).

<details>
<summary>中文</summary>

- **FlashGBX 自定义配置库模式与 CH347 一键装驱动**：
  - 桌面端与 Android 均支持在线同步官方 FlashGBX 配置库或导入自定义 `.txt` 脚本，按 Flash ID 与 CFI 自动探测匹配，覆盖碳酸钙、chisburner、水线、GB-Link、LK 系与双版 Bacon 的 AGB/DMG 烧录与无损存档探测；Windows `win-x64` 附带 `Drivers/CH347` 一键驱动安装。
- **合卡首字母一键排序、ROM 头部非阻断修复与虚拟存档修正**：
  - 点击「游戏 / 菜单」列表头或排序按钮即可按首字母 `A↓Z` / `Z↑A` 智能排序（支持标点、自然数字、英文与汉语拼音混排）；导入未补齐尾部或头校验异常的 GB/GBC/GBA 改版 ROM 时不再一刀切拦截，支持在临时副本上一键修复头部并重算校验和（支持同批套用，绝不修改原文件）；修复 `1.0V / 1.2V / 1.2L` AG32 虚拟存档默认完整导出 `128 KiB` 及读写后 `!flash` Bank 0 复位。
- **macOS 端「已损坏」与 Apple Silicon 启动随机闪退根治**：
  - 按 Apple TN2206 规范将只读资源迁入 `Contents/Resources`、可写目录隔离至 `~/Library/Application Support/ChisFlashWaterClient`，补齐跨平台 `CodeResources` + Mach-O 三槽完整包封签与自动更新后去隔离重签，并关闭 `osx-*` 单文件压缩与 ReadyToRun（`DOTNET_ReadyToRun=0`），彻底消除 `.NET 9` 在 Apple Silicon 上的 `AccessViolationException` 崩溃。
- **独立 `ChisFlash.Session` 引擎与九大 `IWorkspaceMode` 工作区行为积木**：
  - 抽离无特定 Skia 版本绑定的 `ChisFlash.Session` 类库，退役 `SourceBridge` 并净清退 1.45 万余行旧死代码，将会话层跨模式分支收口为 9 块独立工作区行为积木，全仓离线检查扩充至 **2,065 项**（含 6,000 步混沌猴子压测）。

请按系统选择对应安装包。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`（已完成完整包 Ad-hoc 封签；浏览器下载首次若遇未公证隔离提示，执行一次 `xattr -dr com.apple.quarantine "/Applications/ChisFlash Water.app"` 即可），Android 侧载安装 `.apk`（Android 8.0+ / API 26+，ARM64）。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

- [v2.046-r52](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r52)
- [v2.046-r51](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r51)

- [v2.046-r50](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r50)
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
- **Optional preview cores**: [libretro](https://www.libretro.com/) cores including [mGBA](https://mgba.io/) and [SameBoy](https://sameboy.github.io/). Cores are **not bundled** with the client and are downloaded on demand only when launching emulator preview.
- **Cartridge & programmer protocols**: [ChisFlash & Bacon](https://github.com/ChisBread), [beggar_socket](https://github.com/julpage/beggar_socket), [FlashGBX](https://github.com/lesserkuma/FlashGBX) by Lesserkuma (official GBA/GBC cartridge handling, GBxCart RW / GBFlash protocol and Pocket Camera references), [GB-Link Cart Doctor](https://github.com/GB-Link/gb-cart-doctor-web) (based on FIX94, Lorenzooone, Chishm and Dark Fader; [GB-Link-NOTICE.txt](ChisFlashWaterClient/Assets/GB-Link-NOTICE.txt)), and [pret/pokeemerald](https://github.com/pret/pokeemerald) (Gen 3 save RTC offset layout reference).
- **NES header database**: `MesenNesDB` from [Mesen2](https://github.com/SourMesen/Mesen2) (based on NES 2.0 header DB / NesCartDB / Nestopia; [Mesen-LICENSE](GbaMultiMenuBuilder/Fc/Mesen-LICENSE)).
- **Cross-platform frameworks & libraries**: [.NET 9](https://github.com/dotnet/runtime), [Avalonia UI](https://github.com/AvaloniaUI/Avalonia) (with Inter font), [SkiaSharp](https://github.com/mono/SkiaSharp) and HarfBuzzSharp.

See [LICENSES/README.md](LICENSES/README.md) and [LICENSES/NOTICE.txt](LICENSES/NOTICE.txt) for full third-party licence notices.

<details>
<summary>致谢（中文）</summary>

- **在线封面库**：[libretro-thumbnails（`Nintendo_-_Game_Boy_Advance`）](https://github.com/libretro-thumbnails/Nintendo_-_Game_Boy_Advance) 及官方镜像（[thumbnails.libretro.com](https://thumbnails.libretro.com/)），并由 [jsDelivr](https://www.jsdelivr.com/) 提供公共 CDN 加速分发服务。客户端安装包不内置封面图片，仅在用户需要时按需拉取到本地缓存，并可随时切换为「仅本地」关闭在线拉取。所有封面图片的版权归原版权方所有。
- **GBA 合卡菜单与内置字体**：Lesserkuma / ZainDORp / orzgithub 相关开源项目（[GPL v3](LICENSES/GBA-menu-GPL-3.0.txt)），以及 TakWolf 提供的 **Fusion Pixel（缝合像素字体）**（[SIL OFL 1.1](LICENSES/Fusion-Pixel-OFL-1.1.txt)）。
- **可选预览核心**：[libretro](https://www.libretro.com/) 核心，包括 [mGBA](https://mgba.io/) 与 [SameBoy](https://sameboy.github.io/)。客户端**不内置**任何模拟器核心，仅在用户启动模拟器预览时按需下载。
- **卡带与烧录器协议参考**：[ChisFlash & Bacon](https://github.com/ChisBread)、[beggar_socket](https://github.com/julpage/beggar_socket)、Lesserkuma 的 [FlashGBX](https://github.com/lesserkuma/FlashGBX)（正版 GBA/GBC 卡带读写、GBxCart RW / GBFlash 协议与口袋相机参考）、[GB-Link Cart Doctor](https://github.com/GB-Link/gb-cart-doctor-web)（基于 FIX94、Lorenzooone、Chishm 与 Dark Fader；[GB-Link-NOTICE.txt](ChisFlashWaterClient/Assets/GB-Link-NOTICE.txt)）以及 [pret/pokeemerald](https://github.com/pret/pokeemerald)（Gen 3 存档 RTC 偏置结构参考）。
- **NES 头数据库**：[Mesen2](https://github.com/SourMesen/Mesen2) 的 `MesenNesDB`（基于 NES 2.0 header DB / NesCartDB / Nestopia；[Mesen-LICENSE](GbaMultiMenuBuilder/Fc/Mesen-LICENSE)）。
- **跨平台框架与基础库**：[.NET 9](https://github.com/dotnet/runtime)、[Avalonia UI](https://github.com/AvaloniaUI/Avalonia)（含 Inter 字体）、[SkiaSharp](https://github.com/mono/SkiaSharp) 与 HarfBuzzSharp。

完整第三方许可与来源声明见 [LICENSES/README.md](LICENSES/README.md) 与 [LICENSES/NOTICE.txt](LICENSES/NOTICE.txt)。

</details>
