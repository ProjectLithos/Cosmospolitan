#ifndef COSMOS_X64_USER_ENTRY_H
#define COSMOS_X64_USER_ENTRY_H
#include <stdint.h>
#include <stddef.h>

/* Prepare an OFFLINE copy of a CPU's GDT and 64-bit TSS.
 * Caller owns distinct writable buffers, pins the target TSS at its final
 * address and supplies a dedicated mapped supervisor stack. Never edit a
 * live TSS here. Preserve the existing selectors, ISTs and require disabled port access.
 * Target uses four-level paging. Installation and mapping checks are separate. */
struct cosmos_entry_selectors {
    uint16_t ss, cs, tr, limit;
};

static inline int cosmos_prepare_entry(uint64_t *gdt, size_t capacity,
    uint16_t old_limit, uint8_t *tss, size_t bytes, uint64_t stack_top,
    struct cosmos_entry_selectors *result)
{
    size_t n = ((size_t)old_limit + 1u) / 8u;
    uint64_t base = (uintptr_t)tss;
    if (!gdt || !tss || !result || (old_limit & 7u) != 7u ||
        n < 1 || n > 8192u - 4u || capacity < n + 4u ||
        bytes < 104u || bytes > 65535u ||
        stack_top < UINT64_C(0xffff800000001000) || (stack_top & 15u))
        return 0;
    /* An absent I/O bitmap starts beyond the segment limit. */
    uint32_t bitmap = tss[102] | ((uint32_t)tss[103] << 8);
    if (bitmap < bytes) return 0;
    for (unsigned i = 0; i < 8; ++i)
        tss[4+i] = (uint8_t)(stack_top >> (8*i));
    /* DPL 3 data followed by long code. Set accessed bits in advance. */
    gdt[n] = UINT64_C(0x00cff3000000ffff);
    gdt[n+1] = UINT64_C(0x00affb000000ffff);
    gdt[n+2] = (bytes-1u) | ((base & 0xffffffu) << 16) |
        (UINT64_C(0x89) << 40) | ((base & 0xff000000u) << 32);
    gdt[n+3] = base >> 32;
    result->ss = (uint16_t)(8*n+3);
    result->cs = (uint16_t)(8*n+11);
    result->tr = (uint16_t)(8*n+16);
    result->limit = (uint16_t)(8*n+31);
    return 1;
}

/* IRETQ consumes words in this order. Initial tasks start with IF set,
 * IOPL zero and no caller-supplied flags. Validate mappings separately. */
struct cosmos_return_frame { uint64_t rip, cs, flags, rsp, ss; };
_Static_assert(sizeof(struct cosmos_return_frame)==40, "x64 return frame");
static inline int cosmos_initial_frame(struct cosmos_return_frame *frame,
    const struct cosmos_entry_selectors *s, uint64_t pc, uint64_t sp)
{
    if (!frame || !s || s->ss < 11 || (s->ss & 7u) != 3 ||
        s->cs != s->ss + 8u || s->tr != s->ss + 13u ||
        s->limit != s->ss + 28u || pc < 4096 || sp <= 4096 ||
        pc >> 47 || sp >> 47 || (sp & 15u)) return 0;
    *frame = (struct cosmos_return_frame){pc,s->cs,0x202u,sp,s->ss};
    return 1;
}
#endif
