// 复用 EEPROM 载荷的 FLASH 命令和忙状态处理。链接时只保留本载荷引用的函数。
#include "flash_eeprom_patch.c"

// 普通 32 KiB SRAM 沿用两组 bank 上的间隔布局。64 KiB 直接读写的驱动使用连续 bank 0。
#ifdef CHIS_TRACKER64_SRAM
#define SRAM_ADDRESS_SHIFT 0u
#define LOGICAL_SIZE 65536u
#else
#define SRAM_ADDRESS_SHIFT 2u
#define LOGICAL_SIZE 32768u
#endif
#define LOGICAL_SECTOR (FLASH_SECTOR_BYTES >> SRAM_ADDRESS_SHIFT)
#define LOGICAL_BANK_SHIFT (16u - SRAM_ADDRESS_SHIFT)
#define LOGICAL_BANK (1u << LOGICAL_BANK_SHIFT)

static void select_bank(u32 bank)
{
    flash_command(0xB0);
    FLASH[0] = bank;
}

static volatile u8 *physical(u32 logical)
{
    return FLASH + ((logical & (LOGICAL_BANK - 1u)) << SRAM_ADDRESS_SHIFT);
}

static int rewrite_sparse_sector(volatile u8 *sector, u32 begin, const u8 *source, u32 count)
{
    u8 data[LOGICAL_SECTOR];
    for (u32 i = 0; i < LOGICAL_SECTOR; i++)
        data[i] = sector[i << SRAM_ADDRESS_SHIFT];
    for (u32 i = 0; i < count; i++)
        data[begin + i] = source[i];
    flash_command(0x80);
    FLASH[0x5555] = 0xAA;
    FLASH[0x2AAA] = 0x55;
    sector[0] = 0x30;
    if (!flash_wait(sector, 0xFF))
        return 0;
    for (u32 i = 0; i < LOGICAL_SECTOR; i++)
        if (data[i] != 0xFF && !flash_program(sector + (i << SRAM_ADDRESS_SHIFT), data[i]))
            return 0;
    return 1;
}

static int update_sparse_sector(u32 logical, const u8 *source, u32 count)
{
    volatile u8 *dest = physical(logical);
    u32 start = logical & ~(LOGICAL_SECTOR - 1u);
    for (u32 i = 0; i < count; i++)
        if (((u8)~dest[i << SRAM_ADDRESS_SHIFT]) & source[i])
            return rewrite_sparse_sector(physical(start), logical - start, source, count);
    for (u32 i = 0; i < count; i++)
        if (dest[i << SRAM_ADDRESS_SHIFT] != source[i] && !flash_program(dest + (i << SRAM_ADDRESS_SHIFT), source[i]))
            return 0;
    return 1;
}

static int sram_sparse_copy(const u8 *source, volatile u8 *destination, u32 count)
{
    u32 read = (u32)source - (u32)FLASH;
    u32 write = (u32)destination - (u32)FLASH;
    if (!count)
        return 1;
    if (read >= LOGICAL_SIZE && write >= LOGICAL_SIZE)
    {
        for (u32 i = 0; i < count; i++)
            destination[i] = source[i];
        return 1;
    }
    u32 logical = write < LOGICAL_SIZE ? write : read;
    if (count > LOGICAL_SIZE - logical)
        return 0;
    u16 interrupts = IME;
    u16 timing = WAITCNT;
    IME = 0;
    WAITCNT = timing | 3u;
    u32 bank = 2;
    int success = 1;
    while (count && success)
    {
        u32 current = logical >> LOGICAL_BANK_SHIFT;
        if (bank != current)
        {
            select_bank(current);
            bank = current;
        }
        u32 size = LOGICAL_SECTOR - (logical & (LOGICAL_SECTOR - 1u));
        if (size > count)
            size = count;
        if (write < LOGICAL_SIZE)
            success = update_sparse_sector(logical, source, size);
        else
        {
            volatile u8 *at = physical(logical);
            for (u32 i = 0; i < size; i++)
                destination[i] = at[i << SRAM_ADDRESS_SHIFT];
        }
        logical += size;
        source += size;
        destination += size;
        count -= size;
    }
    WAITCNT = timing;
    IME = interrupts;
    return success;
}

static u32 sram_sparse_verify(const u8 *source, const u8 *destination, u32 count)
{
    u32 logical = (u32)destination - (u32)FLASH;
    if (logical >= LOGICAL_SIZE || count > LOGICAL_SIZE - logical)
        return (u32)destination;
    u16 interrupts = IME;
    u16 timing = WAITCNT;
    IME = 0;
    WAITCNT = timing | 3u;
    u32 bank = 2;
    u32 result = 0;
    for (u32 i = 0; i < count; i++)
    {
        u32 current = (logical + i) >> LOGICAL_BANK_SHIFT;
        if (bank != current)
        {
            select_bank(current);
            bank = current;
        }
        if (*physical(logical + i) != source[i])
        {
            result = (u32)destination + i;
            break;
        }
    }
    WAITCNT = timing;
    IME = interrupts;
    return result;
}

#if defined(CHIS_CUSTOM_SRAM_COPY)
// 自制驱动的拷贝参数顺序是目标、源、长度，并有单独的四字节读取入口。
static void copy_destination_first(volatile u8 *destination, const u8 *source, u32 count)
{
    sram_sparse_copy(source, destination, count);
}

static u32 read_word(const u8 *source)
{
    u8 data[4] = {0};
    sram_sparse_copy(source, data, sizeof(data));
    return (u32)data[0] | ((u32)data[1] << 8) | ((u32)data[2] << 16) | ((u32)data[3] << 24);
}

__attribute__((used, section(".patch.sram")))
static const struct
{
    u32 magic;
    void (*copy)(volatile u8 *, const u8 *, u32);
    u32 (*read)(const u8 *);
} flash_custom_sram_header = { 0x31464743u, copy_destination_first, read_word };
#elif !defined(CHIS_EMBED_SRAM_ROUTINES)
__attribute__((used, section(".patch.sram")))
static const struct
{
    u32 magic;
    int (*copy)(const u8 *, volatile u8 *, u32);
    u32 (*verify)(const u8 *, const u8 *, u32);
} flash_sram_header = { 0x31465343u, sram_sparse_copy, sram_sparse_verify };
#endif
