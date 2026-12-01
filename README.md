# ChisFlash Tools

Windows tools for managing ChisFlash cartridges and building multicarts.

## Download

**[ChisFlash Water Client 2.046 r37 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r37/ChisFlashWaterClient_2.046-r37_win-x64.zip)** (pre-release)

[Release notes](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r37)

## Latest update

**Water Client 2.046 r37 · December 1, 2026**

- **GBA game order and saves.** Reordering or renaming games on a battery-backed multicart keeps each game’s save slot. Removing the active game clears its association with SRAM. The client also updates the launch map when editing a fragment-managed cartridge in Ordinary Card mode.
- **Covers and menu edits.** Replacing a cover at the same index updates only the cover pack. Title edits preserve the cartridge’s current save slots, hidden groups and shared covers.
- **Save import and export.** The client reads the cartridge’s menu and active save assignment before transferring a save. If they no longer match the selected game, it asks you to analyze the cartridge again. Direct SRAM imports on the Carbonate/Beggar legacy backend lock ROM bank 0 before writing the file.
- **GBC Chinese menus.** Place your own Chinese TTF in `Assets/Fonts` next to the EXE. Any TTF filename or nominal size works. The client renders the font into the menu’s 12 × 12 pixel cells. The preview now uses the same title spacing and clipping as the generated menu.
- **In-app updates.** Starting with r37, the client can download and install future Windows x64 releases and restart after confirmation. Startup checks can be switched off in Help.

**Cartridge power:** On the legacy GBA backend, switching ROM banks preserves SRAM bytes `0x02` and `0x03`. After restoring them, the client leaves ROM bank 0 locked. When prompted, power the cartridge off and back on before confirming the next bank switch.

Tested offline with 40 save-transfer scenarios, 48 menu-edit scenarios, 438 cover-protocol scenarios and cartridge RTL simulations. Physical cartridge validation is pending.

For the first upgrade from r36 or earlier, download the ZIP, extract it and run `ChisFlashWaterClient.exe`. The ZIP contains the Windows x64 single-file client and an empty `covers/` folder for your own cover art.

<details>
<summary>中文</summary>

**水线上位机 2.046 r37 · 2026 年 12 月 1 日**

- **GBA 游戏顺序与存档**　有电池合卡调整游戏顺序或改名时，每个游戏保留原存档槽。删除当前游戏会解除 SRAM 的旧关联。已有碎片映射的卡按普通卡模式编辑时，启动表随最终目录同步。
- **封面和菜单编辑**　同编号换图只更新封面包。编辑名称会保留卡上当前的存档槽、隐藏分组和共用封面。
- **存档导入与导出**　传输前读取卡内菜单和当前存档归属。如果与所选游戏不一致，程序会提示重新分析卡带。碳酸钙／盖中盖旧协议直接导入 SRAM 时，先锁定 ROM bank 0，再写入存档文件。
- **GBC 中文菜单**　把自备的中文 TTF 放在 EXE 旁的 `Assets/Fonts` 中，文件名和标称字号均可自选。菜单按 12 × 12 像素字格渲染，预览与生成菜单使用同一套标题字距和裁切规则。
- **程序内更新**　从 r37 起，确认后即可在程序内下载、安装后续 Windows x64 新版并重启。可在「帮助」中关闭启动时检查。

**卡带供电**　旧协议 GBA 合卡换页时会保存 SRAM 的 `0x02`、`0x03`，收尾时锁定 ROM bank 0 并还原原值。出现重新上电提示时，请先给卡带断电再上电，然后确认继续换页。

已完成 40 个存档传输、48 个菜单编辑、438 个封面协议场景的离线测试和卡板 RTL 仿真。实卡验证待完成。

从 r36 或更早版本升级，请先手动下载并解压 ZIP，运行 `ChisFlashWaterClient.exe`。包内为 Windows x64 单文件上位机和一个用于自备封面图的空 `covers/` 文件夹。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
