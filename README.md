# ChisFlash Tools

Windows tools for managing ChisFlash cartridges and building multicarts.

## Download

**[ChisFlash Water Client 2.046 r36 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r36/ChisFlashWaterClient_2.046-r36_win-x64.zip)** (pre-release)

[Release notes](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r36)

## Latest update

**Water Client 2.046 r36 · December 1, 2026**

- The toolbar now has equal-width Serial Port and Programmer Type selectors. Refresh detects and selects a supported model. You can override the type on any port or choose it manually when Wine only reports a COM number.
- The serial port list displays the detected programmer or the system device name alongside the COM number, including Bluetooth serial ports. CHISBOY-DMG02 is recognized by its USB product name when it shares the Beggar USB ID, including in USB DAC mode.
- GBFlash and GBxCart RW use FlashGBX LK commands for GBA NOR identification, CFI and erase sequences. Older LK firmware such as GBxCart RW v1.3 L1 uses 0xD2. LK L6 and later use 0xD4.

CHISBOY-DMG02 detection was checked on hardware. The desktop Mori read/write backend is pending. Wine and GBxCart hardware testing are pending.

<details>
<summary>中文</summary>

**水线上位机 2.046 r36 · 2026 年 12 月 1 日**

- 工具栏新增等宽的「串口」和「烧录器类型」下拉。刷新会自动识别并选择受支持的型号。所有串口都支持手动改选，Wine 只提供 COM 号时也可以手选型号。
- 串口列表会同时显示 COM 号和检测到的烧录器型号，或系统提供的设备名称，例如蓝牙串口。CHISBOY-DMG02 即使沿用盖中盖的 USB 编号，也会按实际产品名识别，USB DAC 模式同样适用。
- GBFlash 和 GBxCart RW 的 GBA NOR 识别、CFI 和擦除序列按 FlashGBX LK 指令发送。GBxCart RW v1.3 L1 等早期 LK 固件使用 0xD2，LK L6 及以上使用 0xD4。

CHISBOY-DMG02 设备识别已实机确认，桌面版的 Mori 读写仍待接入。Wine 和 GBxCart 仍待实机复测。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
