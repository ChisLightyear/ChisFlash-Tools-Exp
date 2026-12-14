// 用 devkitARM 编译 ARM7TDMI Thumb 代码，链接 flash_eeprom_patch.ld，
// 以 objcopy -O binary -j .text 生成上位机嵌入的 flash_eeprom_patch.bin。
typedef unsigned char u8;
typedef unsigned short u16;
typedef unsigned int u32;

#define FLASH ((volatile u8 *)0x0E000000)
#define WAITCNT (*(volatile u16 *)0x04000204)
#define IME (*(volatile u16 *)0x04000208)
#define FLASH_SECTOR_BYTES 4096u
#define EEPROM_BLOCK_BYTES 8u
#define EEPROM_BAD_ADDRESS 0x80FFu
#define EEPROM_WRITE_FAILED 0xC001u

static u32 eeprom_bytes(u32 config_address)
{
    // 跳板传入 SDK 的 EEPROM 描述指针变量地址。
    const u32 *descriptor = *(const u32 *volatile *)config_address;
    return *descriptor;
}

static u32 eeprom_flash_shift(u32 capacity)
{
    // 沿用旧补丁第一片 64 KiB 存档区的间隔布局。
    return capacity == 512u ? 7u : 3u;
}

static void flash_command(u8 command)
{
    FLASH[0x5555] = 0xAA;
    FLASH[0x2AAA] = 0x55;
    FLASH[0x5555] = command;
}

static void flash_select_bank_zero(void)
{
    flash_command(0xB0);
    FLASH[0] = 0;
}

// Macronix 的 DQ7 在忙碌时与目标位相反。DQ5 超时时再读一次，
// 以区分操作恰好完成与失败；虚拟 FLASH 的忙状态同样提供反向 DQ7。
static int flash_wait(volatile u8 *address, u8 target)
{
    for (;;)
    {
        u8 status = *address;
        if (((status ^ target) & 0x80) == 0)
            return 1;
        if (status & 0x20)
        {
            if (((*address ^ target) & 0x80) == 0)
                return 1;
            FLASH[0] = 0xF0;
            return 0;
        }
    }
}

static int flash_program(volatile u8 *address, u8 data)
{
    flash_command(0xA0);
    *address = data;
    return flash_wait(address, data);
}

__attribute__((used))
u16 flash_eeprom_read(u16 block, u8 *destination, u32 config_address)
{
    u32 offset = (u32)block * EEPROM_BLOCK_BYTES;
    u32 capacity = eeprom_bytes(config_address);
    if (offset >= capacity)
        return EEPROM_BAD_ADDRESS;
    u32 shift = eeprom_flash_shift(capacity);

    u16 interrupts = IME;
    u16 timing = WAITCNT;
    IME = 0;
    WAITCNT = timing | 3u;
    flash_select_bank_zero();
    for (u32 index = 0; index < EEPROM_BLOCK_BYTES; index++)
        destination[index] = FLASH[(offset + index) << shift];
    WAITCNT = timing;
    IME = interrupts;
    return 0;
}

static int flash_rewrite_sector(u32 offset, const u8 *source, u32 shift)
{
    // 只保留设备实际使用的字节。未分配的间隔随扇区擦除恢复 FF。
    u32 slots = FLASH_SECTOR_BYTES >> shift;
    u8 sector_data[slots];
    u32 sector_start = offset & ~(FLASH_SECTOR_BYTES - 1);
    volatile u8 *sector = FLASH + sector_start;
    for (u32 index = 0; index < slots; index++)
        sector_data[index] = sector[index << shift];
    u32 block_start = (offset - sector_start) >> shift;
    for (u32 index = 0; index < EEPROM_BLOCK_BYTES; index++)
        sector_data[block_start + index] = source[index];

    flash_command(0x80);
    FLASH[0x5555] = 0xAA;
    FLASH[0x2AAA] = 0x55;
    sector[0] = 0x30;
    if (!flash_wait(sector, 0xFF))
        return 0;

    for (u32 index = 0; index < slots; index++)
    {
        if (sector_data[index] != 0xFF && !flash_program(sector + (index << shift), sector_data[index]))
            return 0;
    }
    return 1;
}

__attribute__((used))
u16 flash_eeprom_write(u16 block, const u8 *source, u32 config_address)
{
    u32 offset = (u32)block * EEPROM_BLOCK_BYTES;
    u32 capacity = eeprom_bytes(config_address);
    if (offset >= capacity)
        return EEPROM_BAD_ADDRESS;
    u32 shift = eeprom_flash_shift(capacity);

    u16 interrupts = IME;
    u16 timing = WAITCNT;
    IME = 0;
    WAITCNT = timing | 3u;
    flash_select_bank_zero();

    // 只有出现 0→1 的位变化才擦除对应扇区。
    u32 erase = 0;
    u32 changed = 0;
    for (u32 index = 0; index < EEPROM_BLOCK_BYTES; index++)
    {
        u8 before = FLASH[(offset + index) << shift];
        erase |= (u8)(~before) & source[index];
        changed |= (u32)(before != source[index]) << index;
    }

    int success = 1;
    if (erase)
        success = flash_rewrite_sector(offset << shift, source, shift);
    else
    {
        for (u32 index = 0; index < EEPROM_BLOCK_BYTES && success; index++)
            if (changed & (1u << index))
                success = flash_program(FLASH + ((offset + index) << shift), source[index]);
    }

    WAITCNT = timing;
    IME = interrupts;
    return success ? 0 : EEPROM_WRITE_FAILED;
}

struct PatchHeader
{
    u32 magic;
    u16 (*read)(u16, u8 *, u32);
    u16 (*write)(u16, const u8 *, u32);
};

__attribute__((used, section(".patch.header")))
const struct PatchHeader flash_eeprom_header = {
    0x32464543u, flash_eeprom_read, flash_eeprom_write
};
