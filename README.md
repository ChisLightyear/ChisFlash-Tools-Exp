# ChisFlash Tools

Windows tools for managing ChisFlash cartridges and building multicarts.

## Download

**[ChisFlash Water Client 2.046 r35 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r35/ChisFlashWaterClient_2.046-r35_win-x64.zip)** (pre-release)

[Release notes](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r35)

## Latest update

**Water Client 2.046 r35 · December 1, 2026**

- The client backs up the full 128 KiB SRAM/FRAM before the first ROM bank switch on every **Analyze Cart** run for standard and fragment-managed ChisFlash 1.0G carts connected through a Beggar-compatible programmer. Each run saves a separate `.sav` file. If the backup fails, the scan stops before switching ROM banks.
- Backup files are saved to `%LOCALAPPDATA%\ChisFlashWaterClient\GBA-01G-Save-Backups`. The log shows the full path.
- **Auto** save export now uses the active SRAM/FRAM bank count or the full NOR archive save area. A 128 KiB save is no longer cut to 64 KiB by the menu's save-type flag.

<details>
<summary>中文</summary>

**水线上位机 2.046 r35 · 2026 年 12 月 1 日**

- 使用盖中盖兼容烧录器分析 ChisFlash 1.0G 普通卡或碎片管理卡时，每次点「分析卡带」都会在第一次切换 ROM bank 前备份完整的 128 KiB SRAM／FRAM。每次各存一份 `.sav`，备份失败就停止分桶扫描。
- 备份文件保存在 `%LOCALAPPDATA%\ChisFlashWaterClient\GBA-01G-Save-Backups`，日志会显示完整路径。
- 存档「自动」导出按当前 SRAM／FRAM 的 bank 数或 NOR 归档的完整存档区取长度，128 KiB 存档不会因菜单的存档类型标记被截成 64 KiB。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
