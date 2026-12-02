# ChisFlash Tools

Windows tools for managing ChisFlash cartridges and building multicarts.

## Download

**[Download ChisFlash Water Client 2.046 r38 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r38/ChisFlashWaterClient_2.046-r38_win-x64.zip)** (pre-release)

[Release notes](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r38)

## Latest update

**Water Client 2.046 r38 · December 2, 2026**

- The client now uses 54 NOR identification rules across GBA and GB/GBC. It matches the chip ID first, then uses the measured CFI fields to distinguish variants, including Macronix MX68GL1G0F/G and Spansion S29GL256N/P/S. Conflicting measurements keep the family name on screen.
- GB/GBC writes use the byte-mode buffer limit for the identified chip. The limit is applied to the existing programming command.
- Offline simulations reproduced the complete programmed image for three 32 MiB GL256 variants and both 128 MiB MX68 variants. Banked-write tests covered all 32 banks of a 128 MiB cartridge. Physical cartridge verification is pending.

Users on r37 can install this update from Help. On older versions, extract the ZIP and run `ChisFlashWaterClient.exe`. The package includes the Windows x64 client and an empty `covers/` folder.

<details>
<summary>中文</summary>

- 上位机统一使用 54 条 GBA、GB/GBC NOR 识别规则。先匹配芯片 ID，再用 CFI 实测字段区分旺宏 MX68GL1G0F/G、Spansion S29GL256N/P/S 等型号。读数矛盾时显示家族名。
- GB/GBC 烧录使用对应芯片的字节模式写缓冲上限，继续通过现有编程命令发送。
- 离线仿真中，三种 32 MiB GL256 和两种 128 MiB MX68 的整片写入结果均与输入镜像一致。128 MiB 分桶写入测试覆盖全部 32 个 bank。实卡验证待完成。

r37 用户可从「帮助」中安装更新。较早版本请下载并解压 ZIP，运行 `ChisFlashWaterClient.exe`。包内包含 Windows x64 上位机和空的 `covers/` 文件夹。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
