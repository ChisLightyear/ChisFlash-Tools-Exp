SECTIONS
{
    .text 0 : {
        KEEP(*(.patch.sram))
        *(.text .text.*)
    }
}
