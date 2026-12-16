/* CABI x64 entry foundation. BSD-3-Clause. */
#include "cabi_x64_entry.h"
#if defined(__x86_64__)
int cabi_x64_plan_msrs(uint16_t kernel_cs,uint16_t kernel_ss,
    uint16_t user_cs,uint16_t user_ss,uint64_t entry,uint64_t efer,
    cabi_x64_msr_plan *plan)
{
    /* Long mode active/enabled, and no LDT selectors. This does not prove
     * that the supplied selectors actually describe executable/data segments. */
    if(!plan || (efer & UINT64_C(0x500))!=UINT64_C(0x500) ||
        kernel_cs<8 || (kernel_cs&7u) || (kernel_ss&7u) ||
        (unsigned)kernel_ss!=(unsigned)kernel_cs+8 ||
        user_ss<11 || (user_ss&7u)!=3 || (user_cs&7u)!=3 ||
        (unsigned)user_cs!=(unsigned)user_ss+8 ||
        (unsigned)(user_ss&~3u)<(unsigned)kernel_ss+8 ||
        entry<UINT64_C(0xffff800000001000)) return 0;
    const cabi_x64_msr_plan result={
        ((uint64_t)(user_cs-16u)<<48)|((uint64_t)kernel_cs<<32),
        entry,CABI_X64_FMASK,efer|1u};
    *plan=result;
    return 1;
}
static int valid_frame(const cabi_x64_frame *f,const cabi_x64_anchor *a)
{
    return f && a && a->validate_return && a->dispatch &&
        a->ss <= UINT16_MAX && a->cs <= UINT16_MAX &&
        (a->ss & 7u)==3 && (a->cs & 7u)==3 && a->ss>=11 &&
        a->cs==a->ss+8 && f->ss==a->ss && f->cs==a->cs &&
        f->rip>=CABI_X64_USER_MIN && f->rip<CABI_X64_USER_END &&
        f->rsp>=CABI_X64_USER_MIN && f->rsp<CABI_X64_USER_END &&
        a->validate_return(a->context,f->rip,f->rsp);
}
int cabi_x64_dispatch_frame(cabi_x64_frame *f,const cabi_x64_anchor *a)
{
    if(!valid_frame(f,a)) return 0;
    const uint64_t args[6]={f->rdi,f->rsi,f->rdx,f->r10,f->r8,f->r9};
    f->rax=(uint64_t)a->dispatch(a->context,f->rax,args);
    /* A provider may revoke mappings, so revalidate before IRETQ. */
    if(!valid_frame(f,a)) return 0;
    f->flags=(f->flags & CABI_X64_ARITH_FLAGS)|CABI_X64_RETURN_FLAGS;
    return 1;
}
/* Call only on the scheduler-owned supervisor stack, with IF clear. The
 * initial profile preserves x87/SSE, not AVX/extended xstate; user launch
 * must not enable that profile until an XSAVE policy is implemented. */
__attribute__((used,noinline,sysv_abi))
void cabi_x64_handle(cabi_x64_frame *f,const cabi_x64_anchor *a)
{
    if(cabi_x64_dispatch_frame(f,a)) return;
    if(a && a->terminate_invalid) a->terminate_invalid(a->context);
    /* A returning termination callback violates the trusted kernel contract. */
    for(;;) __asm__ volatile("cli; hlt" ::: "memory");
}
/* SYSCALL does not switch RSP. SWAPGS selects the supervisor GS block,
 * XCHG acquires the trusted stack before any push or user-memory access.
 * The anchor lies directly above the saved frame, in supervisor memory.
 * All general-purpose registers other than RAX/RCX/R11 survive. IRETQ is
 * used rather than SYSRETQ. This entry is deliberately not activated yet:
 * NMI/IRQ SWAPGS discipline, per-thread lifetime and root mapping are gates.
 * The calling profile must compile all kernel code without a red zone. */
__asm__(
".text\n.p2align 4\n.global cabi_x64_syscall_entry\n"
"cabi_x64_syscall_entry:\n"
"swapgs\n"
"xchg %rsp,%gs:32\n"
"pushq 0(%rsp)\n" /* SS from anchor */
"pushq %gs:32\n" /* user RSP */
"push %r11\n" /* user flags */
"pushq 32(%rsp)\n" /* CS at anchor+8 */
"push %rcx\n" /* user RIP */
"push %rax; push %rdi; push %rsi; push %rdx; push %r10; push %r8; push %r9\n"
"push %rbx; push %rbp; push %r12; push %r13; push %r14; push %r15\n"
"cld\n"
"sub $512,%rsp\n"
"fxsave64 (%rsp)\n"
"fninit\n"
"ldmxcsr cabi_x64_default_mxcsr(%rip)\n"
"lea 512(%rsp),%rdi\n"
"lea 656(%rsp),%rsi\n"
"call cabi_x64_handle\n"
"fxrstor64 (%rsp)\n"
"add $512,%rsp\n"
"lea 144(%rsp),%rax\n"
"mov %rax,%gs:32\n"
"pop %r15; pop %r14; pop %r13; pop %r12; pop %rbp; pop %rbx\n"
"pop %r9; pop %r8; pop %r10; pop %rdx; pop %rsi; pop %rdi; pop %rax\n"
"swapgs\n"
"iretq\n"
".p2align 2\n"
"cabi_x64_default_mxcsr: .long 0x1f80\n");
#endif
