# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r43 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r43/ChisFlash-Water-2.046-r43-Beta-win-x64.zip)**

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r43/ChisFlash-Water-2.046-r43-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r43/ChisFlash-Water-2.046-r43-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r43/ChisFlash-Water-2.046-r43-Beta-linux-arm64.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r43/ChisFlash-Water-2.046-r43-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r43/ChisFlash-Water-2.046-r43-Beta-osx-arm64.tar.gz)

[Release notes for r43](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r43) · [Previous release (r42)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r42)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r43 · December 18, 2026**

- Fixed an issue where full-cartridge multicart builds and exported images on battery-backed GBA profiles (`ChisFlash 1.0G · Ordinary Card` and `ChisFlash 1.0G · Fragment Management (With Battery)`) omitted menu save slot and save type assignments, causing installed games to appear as `NONE` and lose dedicated battery save slots.
- Multicart image builds now record the exact menu save size (`SRAM 256K`, `SRAM 512K` or `SRAM 1M`) instead of hardcoding `SRAM 512K`, preserving full 128 KiB saves during save import and export on supported 1.0G/2.0G cartridges and keeping 32 KiB exports unpadded.
- Improved the desktop Save and Patches / banks columns: installed games now show save presence (`Has Save`) and assigned slot numbers, WaterLink cartridges show `SPI 128 KiB` slots, batteryless multicarts show detected ROM-tail save sizes, unanalyzed header-only scans show `Not analyzed`, and pending ROM imports show SDK save identifiers or SRAM conversion origins without column truncation.

The desktop client passed 105 offline checks.

Download the archive for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app`. The macOS builds are unsigned and have not been notarized.

<details>
<summary>中文</summary>

- 修复带电池 GBA 合卡（普通带电池卡与 `1.0G 碎片管理（有电池）`）在空卡／单卡转合卡整卡烧录及导出整卡镜像时漏分菜单存档槽与 `SaveType` 的问题；此前该路径写出的游戏会统一显示为 `NONE` 且未分配独立电池存档槽。
- 合卡打包引擎不再将菜单存档规格固定写为 `SRAM 512K`，现按实际存档容量精确写入 `SRAM 256K`（32 KiB）、`SRAM 512K`（64 KiB）或 `SRAM 1M`（128 KiB），确保支持 128 KiB 存档的 1.0G/2.0G 卡带在导入、导出大存档时不被截断，32 KiB 存档导出不再多带空白尾部。
- 优化跨平台桌面端「存档」与「补丁 / 分配」列显示：卡内游戏可直接显示 `有存档` 状态与对应槽位号；水线合卡显示 `SPI 128 KiB` 及槽位，免电池合卡显示检出的尾部存档容量，仅扫头部的单卡或快速识别显示 `未分析`，待写入 ROM 直接显示 SDK 存档特征串或 SRAM 补丁转换来源。

桌面版通过 105 项离线检查。

请按系统和处理器选择对应的压缩包并完整解压。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`。macOS 版本尚未签名和公证。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
