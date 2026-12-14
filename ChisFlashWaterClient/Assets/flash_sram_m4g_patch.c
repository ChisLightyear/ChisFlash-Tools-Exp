// 使用 devkitARM 编译 Thumb，按 flash_sram_patch.ld 链接并提取 .text。
#define CHIS_EMBED_SRAM_ROUTINES
#include "flash_sram_patch.c"

#define M4G_SHADOW ((u8 *)0x02038000u)
#define M4G_DIRTY_SECTORS (*(volatile u32 *)0x02037FFCu)

static void m4g_store(u32 offset, u8 value)
{
    offset &= LOGICAL_SIZE - 1u;
    if (M4G_SHADOW[offset] == value)
        return;
    M4G_SHADOW[offset] = value;
    M4G_DIRTY_SECTORS |= 1u << (offset / LOGICAL_SECTOR);
}

static u32 m4g_load(u32 offset)
{
    return M4G_SHADOW[offset & (LOGICAL_SIZE - 1u)];
}

static void m4g_flush(void)
{
    u32 dirty = M4G_DIRTY_SECTORS;
    M4G_DIRTY_SECTORS = 0;
    for (u32 offset = 0; dirty; offset += LOGICAL_SECTOR, dirty >>= 1)
        if (dirty & 1u)
            sram_sparse_copy(M4G_SHADOW + offset, FLASH + offset, LOGICAL_SECTOR);
}

static void m4g_init(void)
{
    sram_sparse_copy((const u8 *)FLASH, M4G_SHADOW, LOGICAL_SIZE);
    M4G_DIRTY_SECTORS = 0;
    ((void (*)(void))0x0800098Du)();
    m4g_flush();
}

static void m4g_tick(void)
{
    ((void (*)(void))0x08000E6Du)();
    m4g_flush();
}

static void m4g_ui(void)
{
    ((void (*)(void))0x08010AB5u)();
    m4g_flush();
}

__attribute__((used, section(".patch.sram")))
static const struct
{
    u32 tag;
    void (*init)(void);
    void (*tick)(void);
    void (*ui)(void);
    void (*store)(u32, u8);
    u32 (*load)(u32);
} m4g_patch = { 0x4234474Du, m4g_init, m4g_tick, m4g_ui, m4g_store, m4g_load };
