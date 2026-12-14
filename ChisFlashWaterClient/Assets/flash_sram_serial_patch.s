    .syntax unified
    .cpu arm7tdmi
    .thumb

    .section .text.serial_initialize_original, "ax", %progbits
    .thumb_func
    .global serial_initialize_original
serial_initialize_original:
    @ 上位机从原启动 BL 解析原初始化函数，写入此处的 Thumb 地址。
    ldr r1, serial_initialize_target
    bx r1
    .align 2
    .global serial_initialize_target
serial_initialize_target:
    .word 0

    .section .text.serial_store_project, "ax", %progbits
    .thumb_func
    .global serial_store_project
serial_store_project:
    bl serial_commit_project
    pop {r4-r7}
    pop {r0}
    bx r0

    .section .text.serial_store_clear, "ax", %progbits
    .thumb_func
    .global serial_store_clear
serial_store_clear:
    bl serial_commit_clear
    pop {r4-r6}
    pop {r0}
    bx r0
