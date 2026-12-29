# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r52 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-win-x64.zip)**

**Android** · [ARM64 APK](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-android-arm64.apk)

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-linux-arm64.tar.gz) · [ARM32 (ARMv7)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-linux-arm.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r52/ChisFlash-Water-2.046-r52-Beta-osx-arm64.tar.gz)

[Release notes for r52](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r52) · [Previous release (r51)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r51) · [r50](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r50) · [Changelog](CHANGELOG.txt)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r52 · December 29, 2026**

- **3-layer modular NOR write engine & dual Bacon CH347 support**:
  - Separated planning, hardware backend, and execution (`NorWritePlan`, `INorFlashBackend`, `NorFlashWriteEngine`), and added support for both ChisBread mainline Bacon and Beggar Bacon CH347 SPI programmers on desktop (`win-x64` ships `CH347DLLA64.DLL`) and Android USB OTG.
- **Modular on-demand libretro emulator preview**:
  - Preview multicart menus and single ROMs with optional libretro cores (`mGBA` / `SameBoy`), including audio playback, pause/resume static-live switching without restarting the core, live menu switching, cover updates, and **Set as Cover** from the current frame. Cores are **not bundled** and are downloaded only on demand (falling back to Skia static preview when missing).
- **SuperChis 128 MiB management & 4 MiB MBC30 RTC**:
  - Full SuperChis block 0 firmware update/export, zero-erase append TOC directory management, 128/64/32 KiB FRAM export, and burn preflight safeguards; expanded GBC MBC30 RTC single-game support to 4 MiB; fixed post-burn rescan leaving GBC RTC workspaces pending.
- **Bug fixes, peripherals & full i18n cleanup**:
  - Restored full 128 KiB automatic save export on ChisFlash 1.1 cartridges, fixed multi-file drag-and-drop sorting, restored cartridge dropdown & Resources menu dividers, added cover CSV missing-column protection with opt-in creation, added live official GBA gyro monitoring/calibration/rumble pulse & cart removal detection, and added an **About & Acknowledgements** dialog (`LICENSES/NOTICE.txt` bundled).
  - Symmetrically expanded `zh_CN.ini` / `en_US.ini` to **2,815 keys** (zero duplicates, zero missing keys, zero CJK in `en_US.ini`), cleaned hardcoded Chinese strings/fallbacks across desktop, Android, shared core, and `GbaMultiMenuBuilder`, and added automated `LocalizationChecks`.

The desktop client passed **1,919 offline checks** (`ChisFlash.DesktopChecks`) and real-hardware verification on GBA 1.0V, GBA 1.1V RTC, official GBA gyro, SuperChis 128 MiB, 1.0G `CHM1` fragment-managed multicart, and GBC 32 MiB `MBCX · RTC` (including full 4 MiB MBC30 flash/readback and original *Pokémon Yellow* restore). Android Release built with 0 warnings / 0 errors and is signed with the existing release key (on-device Android OTG and Raspberry Pi OS verification pending).

Download the package for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app` (unsigned / not notarized). On Android, install the `.apk` (Android 8.0+ / API 26+, ARM64).

<details>
<summary>中文</summary>

- **三层模块化 NOR 写入引擎与双版本 Bacon CH347 支持**：
  - 拆分规划、硬件后端与执行层（`NorWritePlan`、`INorFlashBackend`、`NorFlashWriteEngine`），桌面端（`win-x64` 附带 `CH347DLLA64.DLL`）与 Android USB OTG 均已支持 ChisBread 主线 Bacon 与叫花培根两类 CH347 SPI 烧录器。
- **积木化按需下载 libretro 模拟器核心预览**：
  - 支持在烧录前预览合卡菜单与单游戏 ROM，内置音频输出、静态/动态暂停切换（不重启核心）、实时换菜单、更新封面与「当前帧设为封面」；默认**不打包核心**，首次点击按需下载，未下载时自动降级为 Skia 静态预览。
- **SuperChis 128 MiB 全管理与 4 MiB MBC30 RTC**：
  - 支持块 0 固件更新/导出、零擦除追加目录管理、128/64/32 KiB FRAM 导出及烧录预检保护；放宽 GBC MBC30 RTC 单游戏上限至 4 MiB；修复 GBC RTC 烧录后自动重扫残留「待写入」状态的问题。
- **反馈问题修复、外设增强与全仓双语清零**：
  - 修复 ChisFlash 1.1 默认「自动」导出存档被截断为 64 KiB 的回归（恢复完整 128 KiB）、多文件拖拽排序、烧录卡下拉与「资源」菜单分组分隔线、封面 CSV 缺列保护与询问后新建标准模板；新增正版 GBA 陀螺仪实时监控/零点校准/震动点动、拔卡检测与「关于与致谢」弹窗（交付包附带 `LICENSES/NOTICE.txt`）。
  - `zh_CN.ini` / `en_US.ini` 对称补全至 **2,815 个键**（0 重复、0 缺键、`en_US.ini` 0 中文残留），清空桌面、安卓、共享核心与 `GbaMultiMenuBuilder` 的残留硬编码中文与中文 fallback，并加入 `LocalizationChecks` 自动检查。

桌面版通过 **1,919 项离线检查**（`ChisFlash.DesktopChecks`），并完成 GBA 1.0V、GBA 1.1V RTC、正版陀螺仪、SuperChis 128 MiB、1.0G `CHM1` 碎片管理及 GBC 32 MiB `MBCX · RTC`（含 4 MiB MBC30 全量烧录回读与原卡《宝可梦 黄》无损还原）实卡验证；Android Release 构建 0 警告 0 错误并沿用正式签名密钥（Android OTG 真机与树莓派仍待实测）。

请按系统选择对应安装包。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`（未签名/公证），Android 侧载安装 `.apk`（Android 8.0+ / API 26+，ARM64）。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
