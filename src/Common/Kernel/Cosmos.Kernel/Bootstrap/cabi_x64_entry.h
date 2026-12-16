/* CABI x64 hardware entry foundation. BSD-3-Clause. */
#ifndef COSMOS_CABI_X64_ENTRY_H
#define COSMOS_CABI_X64_ENTRY_H
#include <stdint.h>
#include <stddef.h>
/* Matches the existing cosmos_runtime_cpu_block reserved0 at GS+32.
 * The scheduler must exclusively reserve that slot for the duration of a
 * user activation. No activation code may publish it until all IRQ/NMI
 * entry paths are SWAPGS-safe and the user root maps the trusted entry area. */
#define CABI_X64_GS_STACK_SLOT 32
#define CABI_X64_USER_END UINT64_C(0x0000800000000000)
#define CABI_X64_USER_MIN UINT64_C(0x1000)
#define CABI_X64_FMASK UINT64_C(0x0000000000077700)
/* RFLAGS on return: fixed bit 1 and IF, with no IOPL/NT/TF/DF/AC/RF/VM. */
#define CABI_X64_RETURN_FLAGS UINT64_C(0x202)
#define CABI_X64_ARITH_FLAGS UINT64_C(0x8d5)
typedef struct {
    uint64_t r15,r14,r13,r12,rbp,rbx,r9,r8,r10,rdx,rsi,rdi,rax;
    uint64_t rip,cs,flags,rsp,ss;
} cabi_x64_frame;
typedef struct {
    uint64_t ss,cs; /* Must be first: assembly consumes these selectors. */
    void *context; /* trusted current-thread service context */
    int (*validate_return)(void *, uint64_t rip, uint64_t rsp);
    int64_t (*dispatch)(void *, uint64_t number, const uint64_t args[6]);
    void (*terminate_invalid)(void *); /* must never return in guest */
} cabi_x64_anchor;
_Static_assert(sizeof(cabi_x64_frame)==144,"entry frame size");
_Static_assert(offsetof(cabi_x64_frame,rax)==96,"RAX offset");
_Static_assert(offsetof(cabi_x64_frame,rip)==104,"IRET frame offset");
_Static_assert(offsetof(cabi_x64_frame,rsp)==128,"user RSP offset");
_Static_assert(offsetof(cabi_x64_anchor,cs)==8,"anchor CS offset");
/* Pure plan: does not perform privileged MSR writes. Installer must check
 * CPUID SYSCALL support, GDT descriptor types, EFER, GS ownership, stack
 * mapping and IRQ/NMI safety before applying on each actual CPU. */
typedef struct { uint64_t star,lstar,fmask,efer; } cabi_x64_msr_plan;
int cabi_x64_plan_msrs(uint16_t kernel_cs,uint16_t kernel_ss,
    uint16_t user_cs,uint16_t user_ss,uint64_t entry,uint64_t efer,
    cabi_x64_msr_plan *plan);
int cabi_x64_dispatch_frame(cabi_x64_frame *f,const cabi_x64_anchor *a);
#if defined(__x86_64__)
/* Linkable entry only: no MSRs are written, no live gate is installed. */
void cabi_x64_syscall_entry(void);
#endif
#endif
