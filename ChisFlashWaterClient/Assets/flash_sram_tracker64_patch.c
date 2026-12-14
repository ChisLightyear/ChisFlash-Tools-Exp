// 使用 devkitARM 编译 Thumb，按 flash_sram_patch.ld 链接并提取 .text。
#define CHIS_TRACKER64_SRAM
#define CHIS_EMBED_SRAM_ROUTINES
#include "flash_sram_patch.c"

static void store_tracker_block(const u8 *source, u16 offset, u16 count)
{
    sram_sparse_copy(source, FLASH + 0x40u + offset, count);
}

static void store_tracker_header(void (*serialize)(u8 **))
{
    // 原档头例程仍负责生成九个字节，其余档头数据由扇区更新保留。
    u8 header[9];
    u8 *destination = header;
    serialize(&destination);
    sram_sparse_copy(header, FLASH, sizeof(header));
}

__attribute__((used, section(".patch.sram")))
static const struct
{
    u32 magic;
    void (*store)(const u8 *, u16, u16);
    void (*header)(void (*)(u8 **));
} tracker_patch = { 0x34364B54u, store_tracker_block, store_tracker_header };
