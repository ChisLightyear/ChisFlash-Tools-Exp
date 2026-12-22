// 旧 D 卡把 EEPROM SDK 的 8 字节块倒序放进 SRAM。沿用同一份存档布局。
#define CHIS_EMBED_SRAM_ROUTINES
#include "flash_sram_patch.c"

static u32 read_dcard_eeprom(u16 block, u8 *destination)
{
    u32 offset = (u32)block * EEPROM_BLOCK_BYTES;
    if (offset >= LOGICAL_SIZE)
        return EEPROM_BAD_ADDRESS;

    u8 bytes[EEPROM_BLOCK_BYTES];
    sram_sparse_copy((const u8 *)(FLASH + offset), bytes, EEPROM_BLOCK_BYTES);
    for (u32 i = 0; i < EEPROM_BLOCK_BYTES; i++)
        destination[i] = bytes[EEPROM_BLOCK_BYTES - 1u - i];
    return 0;
}

static u32 write_dcard_eeprom(u16 block, const u8 *source)
{
    u32 offset = (u32)block * EEPROM_BLOCK_BYTES;
    if (offset >= LOGICAL_SIZE)
        return EEPROM_BAD_ADDRESS;

    u8 bytes[EEPROM_BLOCK_BYTES];
    for (u32 i = 0; i < EEPROM_BLOCK_BYTES; i++)
        bytes[EEPROM_BLOCK_BYTES - 1u - i] = source[i];
    return sram_sparse_copy(bytes, FLASH + offset, EEPROM_BLOCK_BYTES) ? 0 : EEPROM_WRITE_FAILED;
}

__attribute__((used, section(".patch.sram")))
static const struct
{
    u32 magic;
    u32 (*read)(u16, u8 *);
    u32 (*write)(u16, const u8 *);
} flash_sram_dcard_eeprom_header = { 0x31454643u, read_dcard_eeprom, write_dcard_eeprom };

