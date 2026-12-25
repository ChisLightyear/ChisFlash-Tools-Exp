# ChisFlash Tools

ChisFlash Water manages games, menus and saves on ChisFlash cartridges. Chis Multicart Builder creates multicart images offline.

## Download

**[Download ChisFlash Water Client 2.046 r46 for Windows x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r46/ChisFlash-Water-2.046-r46-Beta-win-x64.zip)**

**Windows** · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r46/ChisFlash-Water-2.046-r46-Beta-win-arm64.zip)

**Linux** · [x64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r46/ChisFlash-Water-2.046-r46-Beta-linux-x64.tar.gz) · [ARM64](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r46/ChisFlash-Water-2.046-r46-Beta-linux-arm64.tar.gz) · [ARM32 (ARMv7)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r46/ChisFlash-Water-2.046-r46-Beta-linux-arm.tar.gz)

**macOS** · [Intel](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r46/ChisFlash-Water-2.046-r46-Beta-osx-x64.tar.gz) · [Apple silicon](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/download/v2.046-r46/ChisFlash-Water-2.046-r46-Beta-osx-arm64.tar.gz)

[Release notes for r46](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r46) · [Previous release (r45)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/releases/tag/v2.046-r45)

[Download the English GBA game index (CSV)](https://github.com/ChisLightyear/ChisFlash-Tools-Exp/raw/refs/heads/main/docs/gba-game-index.csv) — look up games by four-character code, title and version.

## Latest update

**Water Client 2.046 r46 · December 25, 2026**

- **Linux ARM32 (`linux-arm`, ARMv7/armhf) build**: Added a self-contained 32-bit ARM Linux package for 32-bit Raspberry Pi OS (Pi 2/3/4/5/Zero 2 W; ARMv6 boards such as Pi 1 and Zero 1 are not supported by .NET 9). Both `linux-arm` and `linux-arm64` are cross-compiled and awaiting testing on real Raspberry Pi hardware.
- **Burn completion alerts & automatic rescan**: Added a prominent completion banner at the top of the workspace, a system notification sound and background taskbar flashing when a burn finishes, followed by an automatic cartridge rescan to refresh installed state.
- **Read-only MBCX / MBC3 RTC hardware auto-probe**: Added a two-step read-only RTC probe (`0x2000=0` first to avoid triggering rumble motors) that detects RTC hardware safely without corrupting saves or locking multicart banks.
- **GBC / MIX / GBA catalog review & official EEPROM support**: Completed manual audit of the modular cartridge catalog (46 cartridges, zero warnings) and added official cartridge EEPROM interface support.

The desktop client passed 1,031 offline checks.

Download the archive for your system and extract the entire folder. On Windows, run `ChisFlash.Desktop.exe`. On Linux, run `./ChisFlash.Desktop`. On macOS, open `ChisFlash Water.app`. The macOS builds are unsigned and have not been notarized.

<details>
<summary>中文</summary>

- **新增 Linux ARM32（`linux-arm`，ARMv7 / armhf）自包含包**：适配 32 位 Raspberry Pi OS（Pi 2/3/4/5/Zero 2 W；Pi 1 / Zero 1 等 ARMv6 设备受 .NET 9 运行时限制不支持）。`linux-arm` 与 `linux-arm64` 均为交叉发布，尚未在树莓派真机实测。
- **烧录完成醒目提示与自动重扫**：烧录完成后在工作区顶部显示醒目完成横幅，并配合系统提示音与非前台任务栏闪烁提醒，同时自动触发一次重新扫描以刷新卡内状态。
- **MBCX / MBC3 RTC 两步只读硬件自动探测**：先测 `0x2000=0` 以避开震动马达误抖，零存档损坏、不锁合卡 bank。
- **GBC / MIX / GBA 卡带积木目录人工审核与正版 EEPROM 接口补齐**：46 款卡带零警告。

桌面版通过 1,031 项离线检查。

请按系统和处理器选择对应的压缩包并完整解压。Windows 运行 `ChisFlash.Desktop.exe`，Linux 运行 `./ChisFlash.Desktop`，macOS 打开 `ChisFlash Water.app`。macOS 版本尚未签名和公证。

</details>

<details>
<summary>Previous versions / 历史版本</summary>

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
