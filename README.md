# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r42 Beta for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r42/ChisFlash-Water-2.046-r42-Beta-win-x64.zip)**

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r42/ChisFlash-Water-2.046-r42-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r42/ChisFlash-Water-2.046-r42-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r42/ChisFlash-Water-2.046-r42-Beta-linux-arm64.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r42/ChisFlash-Water-2.046-r42-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r42/ChisFlash-Water-2.046-r42-Beta-osx-arm64.tar.gz)

[Release notes for r42 Beta](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r42) · [Stable Windows x64 client (r41)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r41)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r42 Beta · December 14, 2026**

- ChisFlash Water now runs on Windows, Linux and macOS. The desktop client includes four themes and highlights the next action in the cartridge workflow.
- Added FLASH save patches for supported GBA games on ChisFlash 1.1 and 1.1V single-game cartridges. Select the cartridge profile and review the patch options for each ROM. The patch source code is included in this release.
- On 1.0G cartridges, the client backs up all 128 KiB of SRAM before scanning the 4 MiB banks. After the scan, it returns to bank 0 and leaves bank switching available for programming or replacing a game. On older boards, the original bytes at SRAM offsets `0x02` and `0x03` are in the backup file.
- If a GBA burn stalls while waiting for a response from the programmer, click Cancel. Closing the window also requests cancellation and exits after the operation stops.

**Known issue on 1.0G cartridges.** We received a report of programming still stalling in r42. A cartridge with its ROM bank already locked can appear as an ordinary card and write to the same bank again. If a CHM1 cartridge appears as an ordinary card, power the cartridge off and back on, then analyze it again before programming. Selecting the profile manually cannot unlock the bank.

The desktop client passed 95 offline checks. Simulated programming and game replacement crossed the 4 MiB boundary. The cause of the reported hardware stall is still unconfirmed.

Download the archive for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app`. The macOS builds are unsigned and have not been notarized.

<details>
<summary>中文</summary>

- ChisFlash Water 现已支持 Windows、Linux 和 macOS。新版桌面上位机提供四款主题，并高亮提示下一步操作。
- 为 ChisFlash 1.1 和 1.1V 单卡增加 GBA FLASH 存档补丁。选择卡型后，可逐个查看支持的 ROM 及其补丁选项。本次同步公开补丁源码。
- 1.0G 卡带在按 4 MiB 分区扫描前完整备份 128 KiB SRAM。扫描结束后回到 bank 0，保留换页能力，可直接烧录或替换游戏。老款直通 SRAM 卡的 `0x02`、`0x03` 两个字节的原值保存在备份文件中。
- GBA 烧录等待烧录器应答时卡住，可点击「取消」。关闭窗口也会请求取消，操作停止后自动退出。

**1.0G 已知问题。** 收到 r42 烧录仍然卡住的反馈。已锁定 ROM bank 的卡带可能显示为普通卡，继续烧录可能重复写入同一分区。如果 CHM1 碎片管理卡显示为普通卡，请先将卡带断电再上电，重新分析后再烧录。手动选择卡型无法解除锁定。

桌面版通过 95 项离线检查，模拟新烧录和替换游戏均已跨过 4 MiB 边界。此次实卡卡住的原因仍待确认。

请按系统和处理器选择对应的压缩包并完整解压。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`。macOS 版本尚未签名和公证。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
