# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r45 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r45/ChisFlash-Water-2.046-r45-Beta-win-x64.zip)**

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r45/ChisFlash-Water-2.046-r45-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r45/ChisFlash-Water-2.046-r45-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r45/ChisFlash-Water-2.046-r45-Beta-linux-arm64.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r45/ChisFlash-Water-2.046-r45-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r45/ChisFlash-Water-2.046-r45-Beta-osx-arm64.tar.gz)

[Release notes for r45](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r45) · [Previous release (r43)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r43)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r45 · December 22, 2026**

- **Modular building-block architecture**: Re-architected both the cartridge layer (`CartridgeCatalog`, `CartridgeStrategies`, unified `CartridgeIdentity` covering 46 flash and official cartridges) and the programmer layer (`ICartridgeBusTransport`, `ChisCartTransport`, `LkCartTransport` + 5 `LkBoardProfile` profiles, `GbLinkBusTransport`, unified `ProgrammerDiscoveryPipeline` and runtime `ProgrammerCapabilities`). Removed the redundant Quick Identify button, moved all desktop UI strings into external `Languages/*.ini` files (1,870 synchronized keys), and archived the legacy WinForms shell.
- **Official cartridges & Chis software save protocols**: Added FlashGBX 5.2.1-aligned detection, read-only protection, ROM dumping (13 GB/GBC mappers) and full-medium save transfer for official GBA and GB/GBC cartridges. Added software protocols so Beggar (`chisburner`) and Carbonate (`newflasher`) support GBA 4K/64K EEPROM, GBC MBC7 EEPROM, GBA Atmel AT29LV512, GBA 8M DACS and GBC MBC6 Flash writes without firmware updates.
- **Game Boy Pocket Camera, WaterLink USB MTP, peripherals & new programmers**: Added Pocket Camera album editing/recovery/dithering import and Live View (LK L16+ and ChisFlash Carbonate dual-path C15 `0xA9` / native `0xA1` 1 MHz PHI clock), native Windows WPD MTP management for WaterLink Chimera + CHDR v2 directory support, top-right RTC sync (with save offset tuning & 1.1V speed auto-calibration), live 6-axis gyro monitor, 1.2L `CFD8_MAILBOX` haptic writes, Carbonate FlashGBX registration, GBxCart PCB `101/2/90/100` detection and **Game Bub** support.
- **Bug fixes**: Fixed the regression blocking cover art edits/clearing after GBA multicart games are flashed (now supports incremental cover-pack + directory writes without reflashing ROMs), fixed burn speed display showing `0` during erase or fixed-step increments during write, fixed gyro polling stalling after the first read, fixed ComboBox vertical text alignment, and fixed GB/GBC mapper/RTC/MBC7 block-size edge cases.

The desktop client passed 990 offline checks.

Download the archive for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app`. The macOS builds are unsigned and have not been notarized.

<details>
<summary>中文</summary>

- **积木式模块化架构大改**：全面重构卡带层（`CartridgeCatalog`、`CartridgeStrategies` 与统一识别画像 `CartridgeIdentity`，覆盖 46 款烧录卡与全系正版卡）与烧录器层（`ICartridgeBusTransport`、`ChisCartTransport`、配 5 类 `LkBoardProfile` 的 `LkCartTransport`、`GbLinkBusTransport`、统一设备发现管道 `ProgrammerDiscoveryPipeline` 与 Step 0 动态能力画像 `ProgrammerCapabilities`）；移除冗余的「快速识别」入口，全部桌面端文案外置至 `Languages/*.ini`（1,870 键 0 差异），旧 WinForms 入口归档。
- **全系正版卡支持与丐中盖/碳酸钙软件全存档**：对齐 FlashGBX 5.2.1 新增正版 GBA 与 GB/GBC（13 种 Mapper）识别、只读保护、ROM 导出与全介质存档读写；为丐中盖 (`chisburner`) 与碳酸钙 (`newflasher`) 纯软件补齐 GBA 4K/64K EEPROM、GBC MBC7 EEPROM、GBA Atmel AT29LV512、GBA 8M DACS 与 GBC MBC6 写能力（无需改固件）。
- **口袋相机、水线 USB MTP 直管、外设与新烧录器**：右上角新增 Game Boy 口袋相机相册管理（恢复已删除照片、6 套调色板、抖动导入与 Magic 校验和）及实时取景（支持 LK L16+ 与 **ChisFlash 碳酸钙** 双通道 C15 `0xA9` / 原生 `0xA1` 1 MHz 硬件方波）；新增水线 Chimera 原生 Windows WPD MTP 管理和 CHDR v2 支持；新增右上角 RTC 校时（支持存档偏置调钟、1.1V 虚拟时钟自动测速、mGBA/BGB/FlashGBX RTC 尾部互通）、六轴陀螺仪实时监控与 1.2L 震感库直写；补齐碳酸钙 FlashGBX 兼容版注册、GBxCart 全板号识别，并新增 **Game Bub** 烧录器支持。
- **Bug 修复**：修复 GBA 合卡游戏烧录完成后无法补设/更换/清除封面的问题（现支持右键、资源菜单与「编辑游戏」弹窗烧录后改封面，并仅增量重写封面区与目录扇区，不重烧游戏 ROM）；修复实时烧录速度在擦除期恒为 `0` 或写入期假自增的问题；修复陀螺仪（1.2L / 睡美人）仅首次读取有效的问题；修复下拉框文字偏上未垂直居中对齐；修复多项正版 GB/GBC Mapper/RTC 识别与 MBC7 块长边界问题。

桌面版通过 990 项离线检查。

请按系统和处理器选择对应的压缩包并完整解压。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`。macOS 版本尚未签名和公证。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
