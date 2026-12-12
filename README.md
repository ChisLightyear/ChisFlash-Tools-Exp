# ChisFlash Tools

Windows tools for managing ChisFlash cartridges and building multicarts.

## Download

**[Download ChisFlash Water Client 2.046 r41 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r41/ChisFlashWaterClient_2.046-r41_win-x64.zip)**

[Release notes](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r41)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r41 · December 12, 2026**

- Added GB-Link as a programmer for GB, GBC and GBA cartridges. Connect a GBA or GBA SP with a link cable and turn it on with the cartridge slot empty.
- For GB/GBC, select GB, click Analyze Cart and choose Send Multiboot. Insert the cartridge when the Cart Doctor menu appears, then click OK. To swap cartridges, leave the console on and choose “GBC menu already running”.
- GB-Link now uses the Cart Doctor fast ROM transfer protocol and supports GBA FLASH save backup and restore. The client follows Cart Doctor’s bank switching sequence for 32 MiB MBCX cartridges.
- On supported MBC3 cartridges, GB-Link appends 48 bytes of RTC data to the .sav file when the clock responds. Importing the save leaves the cartridge clock unchanged.
- MBC5 4-in-1 and 16-in-1 layouts start with the menu row and Game 1. Adding a menu reveals all fixed slots. A ROM larger than 1 MiB in Game 1 requires single-game mode. If a menu is present, the client asks you to choose a ROM of 1 MiB or less.
- Fixed an issue where an 8 MiB MBC5 cartridge could show 31 MiB of free space.

Offline tests passed, including a replay of 9,287 GB-Link protocol frames. Physical cartridge testing is pending.

Users on r37 or later can install this update from Help. For a manual installation, extract the ZIP and run `ChisFlashWaterClient.exe`.

<details>
<summary>中文</summary>

- 新增 GB-Link 烧录器支持，可通过 GBA 或 GBA SP 读写 GB、GBC 和 GBA 卡带。接好联机线，空卡槽开机。
- 使用 GB/GBC 卡带时，选择 GB 模式，点击「分析卡带」和「发送引导」。等主机显示 Cart Doctor 菜单后插卡，点「确定」开始分析。换卡时保持开机，选择「已在 GBC 菜单」即可继续。
- GB-Link 支持高速导出 ROM、备份和恢复 GBA FLASH 存档。32 MiB MBCX 卡带按 GB-Link Cart Doctor 的流程切换分区。
- 使用 GB-Link 导出支持 RTC 的 MBC3 存档时，成功读取时钟后会在 .sav 末尾追加 48 字节 RTC 数据。导入时只写游戏存档，保留卡带当前时间。
- MBC5 4 合 1 和 16 合 1 默认只显示菜单行和游戏 1，添加菜单后展开全部固定槽位。无菜单时，游戏 1 超过 1 MiB 会提示只能制作单卡。已有菜单时，程序会提示更换为不超过 1 MiB 的 ROM。
- 修复 8 MiB MBC5 卡带可能显示“最大连续空间 31 MiB”的问题。

离线测试通过，包含 9,287 帧 GB-Link 协议回放。实卡读写待验证。

r37 及以上版本可从「帮助」安装更新。手动安装请解压 ZIP，运行 `ChisFlashWaterClient.exe`。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
