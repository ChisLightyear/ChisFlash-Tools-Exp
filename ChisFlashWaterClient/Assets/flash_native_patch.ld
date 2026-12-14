SECTIONS
{
    .text 0 : {
        KEEP(*(.patch.native))
        *(.text .text.*)
    }
}
