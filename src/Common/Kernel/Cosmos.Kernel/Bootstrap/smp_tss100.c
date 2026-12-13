/* Native x86-64 AP TSS / IST. Never called by managed code on an AP.
 * Each AP alone owns its table and its dedicated exception stacks.
 * Fail closed for unusual bootloader GDTs; no interrupt enable occurs here.
 */
#include <stdint.h>
#include <stddef.h>
#define TSS100_CPUS 64u
#define TSS100_GDT_BYTES 4096u
#define TSS100_STACK_BYTES 16384u
#define TSS100_STACK_COUNT 7u /* RSP0, DF, NMI, MC, PF, F2 IST5, breakpoint IST6 */
#define TSS100_GDT_MAX_SOURCE 2048u
#if defined(__x86_64__)
struct tss100_gdtr { uint16_t limit; uint64_t base; } __attribute__((packed));
struct tss100_state {
    uint32_t reserved0;
    uint64_t rsp0, rsp1, rsp2, reserved1;
    uint64_t ist1, ist2, ist3, ist4, ist5, ist6, ist7;
    uint64_t reserved2;
    uint16_t reserved3, iopb;
} __attribute__((packed));
_Static_assert(sizeof(struct tss100_state) == 104u, "x86-64 TSS layout must be 104 bytes");
static uint8_t s_gdt100[TSS100_CPUS][TSS100_GDT_BYTES] __attribute__((aligned(16)));
static struct tss100_state s_tss100[TSS100_CPUS] __attribute__((aligned(16)));
static uint8_t s_stacks100[TSS100_CPUS][TSS100_STACK_COUNT][TSS100_STACK_BYTES] __attribute__((aligned(16)));
#endif
/* 0 not attempted, 1 installed and verified, 2 refused unsafe source, 3 CPU state mismatch. */
static uint32_t s_status100[TSS100_CPUS];
static uint32_t s_selector100[TSS100_CPUS];
static uint64_t s_gdtbase100[TSS100_CPUS];
static uint64_t s_ist100[TSS100_CPUS][4];

uint32_t __cosmos_ap_tss_status100(uint32_t cpu)
{ return cpu < TSS100_CPUS ? __atomic_load_n(&s_status100[cpu], __ATOMIC_ACQUIRE) : 0u; }
uint32_t __cosmos_ap_tss_selector100(uint32_t cpu)
{ return cpu < TSS100_CPUS && __cosmos_ap_tss_status100(cpu) == 1u ? s_selector100[cpu] : 0u; }
uint64_t __cosmos_ap_tss_gdt100(uint32_t cpu)
{ return cpu < TSS100_CPUS && __cosmos_ap_tss_status100(cpu) == 1u ? s_gdtbase100[cpu] : 0u; }
/* The isolated IST5 is exclusively used by the opt-in software-IRQ proof.
 * Export bounds only after LTR and GDT installation have succeeded. */
uint64_t __cosmos_ap_tss_ist5_top103(uint32_t cpu)
{
#if defined(__x86_64__)
    return cpu < TSS100_CPUS && __cosmos_ap_tss_status100(cpu) == 1u
        ? (uint64_t)s_tss100[cpu].ist5 : 0u;
#else
    (void)cpu;
    return 0u;
#endif
}

/* Opt-in breakpoint exception (vector 3) uses its own IST6. */
uint64_t __cosmos_ap_tss_ist6_top104(uint32_t cpu)
{
#if defined(__x86_64__)
    return cpu < TSS100_CPUS && __cosmos_ap_tss_status100(cpu) == 1u
        ? (uint64_t)s_tss100[cpu].ist6 : 0u;
#else
    (void)cpu; return 0u;
#endif
}

uint64_t __cosmos_ap_tss_ist100(uint32_t cpu, uint32_t slot)
{ return cpu < TSS100_CPUS && slot < 4u && __cosmos_ap_tss_status100(cpu) == 1u ? s_ist100[cpu][slot] : 0u; }

#if defined(__x86_64__)
/* Descriptor fields deliberately written bytewise: no unaligned aliasing. */
static void tss100_descriptor(uint8_t *d, uintptr_t base, uint32_t limit)
{
    d[0]=(uint8_t)limit; d[1]=(uint8_t)(limit>>8);
    d[2]=(uint8_t)base; d[3]=(uint8_t)(base>>8); d[4]=(uint8_t)(base>>16);
    d[5]=0x89u; /* present ring-0 AVAILABLE 64-bit TSS; LTR sets busy. */
    d[6]=(uint8_t)((limit>>16)&0x0fu); d[7]=(uint8_t)(base>>24);
    d[8]=(uint8_t)(base>>32); d[9]=(uint8_t)(base>>40);
    d[10]=(uint8_t)(base>>48); d[11]=(uint8_t)(base>>56);
    d[12]=0u; d[13]=0u; d[14]=0u; d[15]=0u;
}
static uintptr_t tss100_top(uint32_t cpu, uint32_t slot)
{ return (uintptr_t)&s_stacks100[cpu][slot][TSS100_STACK_BYTES]; }
#endif

void __cosmos_ap_tss_install100(uint32_t cpu)
{
    if (cpu >= TSS100_CPUS) return;
#if defined(__x86_64__)
    if (__atomic_load_n(&s_status100[cpu], __ATOMIC_ACQUIRE) != 0u) return;
    struct tss100_gdtr old = { 0u, 0u };
    uint16_t cs=0u, ss=0u;
    __asm__ __volatile__("sgdt %0" : "=m"(old));
    __asm__ __volatile__("movw %%cs,%0" : "=r"(cs));
    __asm__ __volatile__("movw %%ss,%0" : "=r"(ss));
    uint32_t used=(uint32_t)old.limit+1u;
    uint32_t new_index=(used+7u)&~7u;
    /* Reject nonstandard layouts instead of switching a live AP to an
       incomplete or overlapping GDT. Require present code/stack selectors. */
    if (old.base==0u || used<24u || used>TSS100_GDT_MAX_SOURCE ||
        new_index+16u>TSS100_GDT_BYTES || (cs & 4u)!=0u ||
        (uint32_t)(cs & ~7u)+8u>used ||
        (ss!=0u && ((ss & 4u)!=0u || (uint32_t)(ss & ~7u)+8u>used))) {
        __atomic_store_n(&s_status100[cpu],2u,__ATOMIC_RELEASE);return;
    }
    const uint8_t *src=(const uint8_t *)(uintptr_t)old.base;
    uint8_t *dst=s_gdt100[cpu];
    for(uint32_t j=0;j<used;j++) dst[j]=src[j];
    for(uint32_t j=used;j<new_index+16u;j++) dst[j]=0u;
    struct tss100_state *t=&s_tss100[cpu];
    t->rsp0=(uint64_t)tss100_top(cpu,0u);
    t->ist1=(uint64_t)tss100_top(cpu,1u); /* vector 8, double fault */
    t->ist2=(uint64_t)tss100_top(cpu,2u); /* vector 2, NMI */
    t->ist3=(uint64_t)tss100_top(cpu,3u); /* vector 18, machine check */
    t->ist4=(uint64_t)tss100_top(cpu,4u); /* vector 14, page fault */
    t->ist5=(uint64_t)tss100_top(cpu,5u); /* vector F2, opt-in test only */
    t->ist6=(uint64_t)tss100_top(cpu,6u); /* vector 3 breakpoint, opt-in nested test */
    t->iopb=(uint16_t)sizeof(*t); /* I/O bitmap absent */
    tss100_descriptor(dst+new_index,(uintptr_t)t,103u);
    struct tss100_gdtr next={(uint16_t)(new_index+15u),(uint64_t)(uintptr_t)dst};
    uint16_t selector=(uint16_t)new_index;
    /* Must be called at AP startup with IF=0, before any external IRQs. */
#ifndef COSMOS_TSS100_HOST_TEST
    __asm__ __volatile__("lgdt %0" :: "m"(next) : "memory");
    __asm__ __volatile__("ltr %0" :: "r"(selector) : "memory");
    uint16_t actual=0u;
    struct tss100_gdtr verify={0u,0u};
    __asm__ __volatile__("str %0" : "=r"(actual));
    __asm__ __volatile__("sgdt %0" : "=m"(verify));
    if(actual!=selector || verify.base!=next.base || verify.limit!=next.limit) {
        __atomic_store_n(&s_status100[cpu],3u,__ATOMIC_RELEASE);return;
    }
#endif
    s_selector100[cpu]=selector;
    s_gdtbase100[cpu]=next.base;
    s_ist100[cpu][0]=t->ist1; s_ist100[cpu][1]=t->ist2;
    s_ist100[cpu][2]=t->ist3; s_ist100[cpu][3]=t->ist4;
    __atomic_store_n(&s_status100[cpu],1u,__ATOMIC_RELEASE);
#else
    __atomic_store_n(&s_status100[cpu],2u,__ATOMIC_RELEASE);
#endif
}

#ifdef COSMOS_TSS100_HOST_TEST
/* Exercise descriptor construction and stack independence without privileged operations. */
int cosmos_tss100_host_test(void)
{
#if defined(__x86_64__)
    uint8_t descriptor[16]={0};
    uintptr_t b=(uintptr_t)&s_tss100[1];
    tss100_descriptor(descriptor,b,103u);
    if(descriptor[0]!=103u || descriptor[5]!=0x89u || descriptor[6]!=0u) return 1;
    if(descriptor[2]!=(uint8_t)b || descriptor[9]!=(uint8_t)(b>>40)) return 2;
    for(uint32_t i=1;i<8u;i++) {
        for(uint32_t j=0;j<7u;j++) {
            uintptr_t top=tss100_top(i,j);
            if((top&15u)!=0u) return 3;
            if(i>1u && top==tss100_top(i-1u,j)) return 4;
            if(j>0u && top==tss100_top(i,j-1u)) return 5;
        }
    }
    for(uint32_t i=1u;i<8u;i++) {
        uintptr_t testTop=tss100_top(i,5u);
        if(testTop!=(uintptr_t)&s_stacks100[i][5u][TSS100_STACK_BYTES]) return 8;
        if(testTop==tss100_top(i,4u) || testTop==tss100_top(i-1u,5u)) return 9;
        uintptr_t bpTop=tss100_top(i,6u);
        if(bpTop==testTop || bpTop==tss100_top(i-1u,6u)) return 10;
    }
    if(__cosmos_ap_tss_status100(64u)!=0u) return 6;
    if(__cosmos_ap_tss_ist100(65u,1u)!=0u) return 7;
#endif
    return 0;
}
#endif
