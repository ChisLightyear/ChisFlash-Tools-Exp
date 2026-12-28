# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r51 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-win-x64.zip)**

**Android** · [ARM64 APK](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-android-arm64.apk)

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-linux-arm64.tar.gz) · [ARM32 (ARMv7)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-linux-arm.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r51/ChisFlash-Water-2.046-r51-Beta-osx-arm64.tar.gz)

[Release notes for r51](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r51) · [Previous release (r50)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r50) · [Android r49](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r49) · [Changelog](CHANGELOG.txt)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r51 · December 28, 2026**

- **Generic GBA FLASH 1M → SRAM save patching**:
  - Added static Thumb/JEDEC control-flow analysis (`GbaGenericFlashSramPatchService`) to patch homebrew/hack FLASH 1M ROMs (such as *Diablo*) without relying on hardcoded game lists, with dominance-checked bank-switch rewrites preventing blank-cart/empty-save corruption.
- **Unified transfer metrics, logs & real-cartridge fixes**:
  - Extracted `TransferMetricsTracker` to separate protocol bytes, phase progress bytes, image range, and actual NOR programmed bytes (excluding skipped `0xFF` sectors); restored per-sector erase/write logs and fixed post-burn rescan overwriting erase/write speed summaries.
  - Enabled direct linear GBA addressing for 32 MiB single, 1.0V, and official GBA carts; restored Bank 0 after 128 KiB flashcart FLASH save transfers; fixed progress stalls on `CHM1`/multicart ROM exports, single-sector writes, `clear-head`, and menu archive save transfers.
- **Android progress & wake-lock polish**:
  - Added percentage and adaptive byte units (`B` / `KiB` / `MiB`) to the progress banner; extended foreground keep-alive through 1.2L haptic sync, post-burn rescan, and large ROM exports; added explicit rescanning state; and reset timers after confirmation/size dialogs and cache copies.
- **All-platform auto-update & dynamic menu sync retained (r48–r50)**:
  - All 8 platforms keep startup dynamic GBA menu catalog sync (`ChisFlash-Multicart-Menus`), English-default bundled NS menus with KUMA language preservation, Android native USB MTP, and in-place auto-updates.

The desktop client passed **1,228 offline checks** and real-hardware regression tests on GBA 32 MiB single (`MX29GL256E/F`), GBC 32 MiB `MBCX · RTC`, GBA 32 MiB `S29GL256S` 1.0V virtual 128 KiB FLASH, and 128 MiB `S29GL01GS` `CHM1` fragment-managed multicart cartridges. Android Release built with 0 warnings / 0 errors (on-device Android OTG and Raspberry Pi OS verification pending).

Download the package for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app` (unsigned / not notarized). On Android, install the `.apk` (Android 8.0+ / API 26+, ARM64).

<details>
<summary>中文</summary>

- **通用 GBA FLASH 1M → SRAM 存档补丁升级**：
  - 新增基于静态 Thumb/JEDEC 控制流分析的通用补丁引擎（`GbaGenericFlashSramPatchService`），无需硬编码游戏库即可泛用支持 `Diablo` 等自制/改版 ROM；补齐切页改写支配性检查，消除空卡/无存档路径误写 Bank 1 或非法地址的问题。
- **统一传输统计、烧录日志与实卡专项修复**：
  - 抽取 `TransferMetricsTracker` 状态机，严格区分协议字节、阶段逻辑字节、镜像范围与实际写入 NOR 字节（不含跳空 `0xFF`）；补齐分段擦除/写入日志，修复烧录后自动重扫顶掉速率汇总与底部速率口径误差。
  - 32 MiB 单卡 / 1.0V / 正版 GBA 启用直连线性寻址；烧录卡 128 KiB FLASH 存档读写结束自动切回 Bank 0；修复 `CHM1`/合卡分桶导出、单扇区/存档槽写入、`clear-head` 卡 `0%` 跳 `100%`（或台阶跳 `50%`），并补齐菜单存档槽导出与芯片 SRAM 读写的完整进度生命周期。
- **Android 端进度与防息屏体验优化**：
  - 进度详情栏补齐百分比数字与自适应字节单位（`B` / `KiB` / `MiB`）；前台防息屏保活完整覆盖烧录、1.2L 震动库同步、自动重扫及大 ROM 导出；重扫期间显式切为「正在重扫」；修正弹窗选长度/确认与缓存复制后的计时起点。
- **完整保留 r48–r50 全部既有功能**：
  - 全 8 平台继续保留动态在线 GBA 菜单同步（`ChisFlash-Multicart-Menus`）、随包英文默认 NS 菜单与 KUMA 语言保留、Android 原生 USB MTP 与应用内原地自动更新。

桌面版通过 **1,228 项离线检查**，并在实机完成 GBA 32 MiB 单卡（`MX29GL256E/F`）、GBC 32 MiB `MBCX · RTC` 单卡、GBA 32 MiB `S29GL256S` 1.0V 虚拟 128 KiB FLASH 卡与 128 MiB `S29GL01GS` `CHM1` 碎片管理合卡的全链路回归测试；Android Release 构建 0 警告 0 错误（Android OTG 真机与树莓派仍待实测）。

请按系统选择对应安装包。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`（未签名/公证），Android 侧载安装 `.apk`（Android 8.0+ / API 26+，ARM64）。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
