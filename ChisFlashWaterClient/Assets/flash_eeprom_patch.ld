SECTIONS
{
    .text 0 : {
        *(.patch.header)
        *(.text .text.*)
    }
}
