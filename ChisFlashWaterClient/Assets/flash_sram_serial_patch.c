// ARM GCC 编译使用 -mthumb -mcpu=arm7tdmi -Os -ffreestanding -ffunction-sections -fdata-sections。
// 以 flash_sram_patch.ld 链接汇编对象和 C 对象（汇编在前），使用 -nostdlib -Wl,--gc-sections,-e,0。
// 用 objcopy -O binary -j .text 生成 flash_sram_serial_patch.bin。
#define CHIS_EMBED_SRAM_ROUTINES
#include "flash_sram_patch.c"

#define SHADOW ((u8 *)0x02038000u)
#define PROJECT_BYTES 0x3200u

extern void serial_initialize_original(void *context);
extern u32 serial_initialize_target;
extern void serial_store_project(void);
extern void serial_store_clear(void);

static void serial_load(void *context)
{
    sram_sparse_copy((const u8 *)FLASH, SHADOW, LOGICAL_SIZE);
    serial_initialize_original(context);
}

void serial_commit_project(void)
{
    sram_sparse_copy(SHADOW, FLASH, PROJECT_BYTES);
}

void serial_commit_clear(void)
{
    sram_sparse_copy(SHADOW, FLASH, LOGICAL_SIZE);
}

__attribute__((used, section(".patch.sram")))
static const struct
{
    u32 tag;
    void (*load)(void *);
    void (*save)(void);
    void (*clear)(void);
    const u32 *initialize_target;
} serial_layout = { 0x30333153u, serial_load, serial_store_project, serial_store_clear, &serial_initialize_target };
