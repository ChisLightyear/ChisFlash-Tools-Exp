// ARM GCC 编译使用 -mthumb -mcpu=arm7tdmi -Os -ffreestanding -ffunction-sections -fdata-sections。
// 以 flash_sram_patch.ld 链接汇编对象和 C 对象（汇编在前），使用 -nostdlib -Wl,--gc-sections,-e,0。
// 用 objcopy -O binary -j .text 生成 flash_sram_demo_patch.bin。
#define CHIS_EMBED_SRAM_ROUTINES
#include "flash_sram_patch.c"

#define SLOT_SIZE 1024u
#define SLOT_START ((u8 *)0x0E000080u)
#define SLOT_RAM ((u8 *)0x02007430u)
#define ACTIVE_SLOT (*(volatile int *)0x030073E8u)
#define MIRROR_SLOT (*(volatile u8 *)0x03002510u)

extern u32 demo_validate_buffer(const u8 *data);
extern void demo_write_slots(void);

static u32 demo_test_marker(void)
{
    const u32 marker = 0xBA55FACEu;
    u32 value;
    sram_sparse_copy((const u8 *)0x0E000880u, (u8 *)&value, sizeof(value));
    if (value == marker) return 1;
    sram_sparse_copy((const u8 *)&marker, (u8 *)0x0E000880u, sizeof(marker));
    return sram_sparse_copy((const u8 *)0x0E000880u, (u8 *)&value, sizeof(value)) && value == marker;
}

static u32 demo_validate_slot(const u8 *slot)
{
    u8 data[SLOT_SIZE];
    sram_sparse_copy(slot, data, SLOT_SIZE);
    return demo_validate_buffer(data);
}

static void demo_load_slot(void)
{
    int slot = ACTIVE_SLOT;
    // GbaSramFlashPatchService 匹配这个初始化函数及相邻的读取入口。
    if (slot == -1)
        ((void (*)(void))0x08005905u)();
    else
        sram_sparse_copy(SLOT_START + slot * SLOT_SIZE, SLOT_RAM, SLOT_SIZE);
}

void demo_store_slots(const u8 *source, u32 slot_offset)
{
    sram_sparse_copy(source, SLOT_START + slot_offset, SLOT_SIZE);
    if (MIRROR_SLOT)
    {
        sram_sparse_copy(source, SLOT_START + (ACTIVE_SLOT ^ 1) * SLOT_SIZE, SLOT_SIZE);
        MIRROR_SLOT = 0;
    }
}

__attribute__((used, section(".patch.sram")))
static const struct
{
    u32 magic;
    u32 (*probe)(void);
    u32 (*check)(const u8 *);
    void (*load)(void);
    void (*write)(void);
} demo_patch = { 0x42444743u, demo_test_marker, demo_validate_slot, demo_load_slot, demo_write_slots };
