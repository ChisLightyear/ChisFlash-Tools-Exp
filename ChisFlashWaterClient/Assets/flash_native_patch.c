// 复用已经用于 EEPROM 转换的 FLASH 总线命令和完成轮询。
#include "flash_eeprom_patch.c"

__attribute__((used))
u16 flash_native_identify_512(void)
{
    u16 interrupts = IME;
    u16 timing = WAITCNT;
    IME = 0;
    WAITCNT = timing | 3u;
    flash_select_bank_zero();
    WAITCNT = timing;
    IME = interrupts;
    // 选择游戏 SDK 中现成的 Macronix 64 KiB 驱动。
    return 0x1CC2;
}

__attribute__((used))
u16 flash_native_erase_512(void)
{
    u16 interrupts = IME;
    u16 timing = WAITCNT;
    IME = 0;
    WAITCNT = timing | 3u;
    flash_select_bank_zero();
    int success = 1;
    // SDK 的全片擦除指逻辑 64 KiB，不能影响物理芯片的 bank 1。
    for (u32 offset = 0; offset < 0x10000u && success; offset += FLASH_SECTOR_BYTES)
    {
        volatile u8 *sector = FLASH + offset;
        flash_command(0x80);
        FLASH[0x5555] = 0xAA;
        FLASH[0x2AAA] = 0x55;
        sector[0] = 0x30;
        success = flash_wait(sector, 0xFF);
    }
    WAITCNT = timing;
    IME = interrupts;
    return success ? 0 : 0xC002u;
}

__attribute__((used, section(".patch.native")))
const struct NativePatchHeader
{
    u32 magic;
    u16 (*identify)(void);
    u16 (*erase)(void);
} flash_native_header = {
    0x314E4643u, flash_native_identify_512, flash_native_erase_512
};
