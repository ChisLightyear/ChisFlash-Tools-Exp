    .syntax unified
    .cpu arm7tdmi
    .thumb

    .section .text.demo_validate_buffer, "ax", %progbits
    .thumb_func
    .global demo_validate_buffer
demo_validate_buffer:
    @ 复现原 0x5818 校验入口的四条指令，再以 RAM 缓冲区调用匹配的 0x5820 续接处。
    push {r4-r7, lr}
    sub sp, #12
    movs r3, #0
    movs r5, r0
    ldr r1, =0x08005821
    bx r1

    .section .text.demo_write_slots, "ax", %progbits
    .thumb_func
    .global demo_write_slots
demo_write_slots:
    @ 原函数已更新校验值和槽序号，这里只替换 SRAM 拷贝并按原尾部返回。
    mov r0, r9
    mov r1, ip
    bl demo_store_slots
    pop {r6, r7}
    mov r9, r7
    mov r8, r6
    pop {r4-r7}
    pop {r0}
    bx r0
