    @ 使用 arm-none-eabi-as -mcpu=arm7tdmi 汇编，再以 objcopy -O binary -j .text 生成载荷。
    @ 表中依次记录两个入口、辅助函数及待改写的 BL 相对偏移。
    .syntax unified
    .cpu arm7tdmi
    .thumb
    .text
    .align 2
.Lheader:
    .word 0x31494643
    .word .Lidentify - .Lheader
    .word .Lerase - .Lheader
    .word .Lselect_bank_zero - .Lidentify
    .word .Lbank_call - .Lidentify
    .word .Lselect_call - .Lerase
    .word .Lsector_call - .Lerase

.Lidentify:
    push {lr}
    bl .Lselect_bank_zero
    movs r0, #0x1c
    lsls r0, r0, #8
    adds r0, #0xc2
    pop {r1}
    bx r1

.Lselect_bank_zero:
    push {r4-r6, lr}
    ldr r4, =0x04000204
    ldrh r5, [r4]
    ldrh r6, [r4, #4]
    movs r0, #0
    strh r0, [r4, #4]
    movs r1, #3
    orrs r1, r5
    strh r1, [r4]
.Lbank_call:
    @ 写入相对 BL，调用游戏原 SDK 的换页入口。
    .hword 0xf000, 0xf800
    strh r5, [r4]
    strh r6, [r4, #4]
    pop {r4-r6}
    pop {r0}
    bx r0
    .ltorg
    .align 2

.Lerase:
    push {r4, lr}
    movs r4, #0
.Lselect_call:
    .hword 0xf000, 0xf800
.Lnext_sector:
    movs r0, r4
.Lsector_call:
    @ 原单扇区擦除负责时序和等待。先恢复 IME，再用原 SDK 擦除指定扇区。
    .hword 0xf000, 0xf800
    cmp r0, #0
    bne .Lreturn
    adds r4, #1
    cmp r4, #16
    blo .Lnext_sector
.Lreturn:
    pop {r4}
    pop {r1}
    bx r1
