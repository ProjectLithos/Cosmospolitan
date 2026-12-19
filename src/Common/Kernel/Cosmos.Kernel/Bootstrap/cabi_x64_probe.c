/* BSD-3-Clause. Scoped SYSCALL/IRETQ execution of exactly approved images.
 * Unlike the production entry seam this does not swap GS or schedule user code.
 * Kernel GS remains installed throughout. Only exact approved code is admitted.
 * The approved Shell profile uses a private FXSAVE pair for x87/SSE state.
 * Ordinary fixed probes keep interrupts disabled. The explicit IRQ variant
 * escapes to the original kernel context before replaying the interrupt. No C or managed service is invoked in the user-root window.
 * NMI/MC/DF use private emergency IST stacks and native fail-stop gates
 * during the bounded probe. Never generalize this path
 * to arbitrary executables or advertise it as an operational production ABI. */
#include "cabi_x64_probe.h"
#if defined(__x86_64__)
#include "x64_user_entry.h"
#endif
static const uint8_t program[CABI_PROBE_LENGTH]={
    0x49,0x89,0xfc,0xb8,0x01,0x01,0x00,0x00,0x48,0x8d,0x7c,0x24,0xf8,0x0f,0x05,
    0x48,0x85,0xc0,0x75,0x24,0x48,0x83,0x7c,0x24,0xf8,0x00,0x74,0x1c,0xb8,0x01,
    0x01,0x00,0x00,0x4c,0x89,0xe7,0x0f,0x05,0x48,0x83,0xf8,0xf7,0x75,0x0c,0xb8,
    0x00,0x01,0x00,0x00,0xbf,0x2a,0x00,0x00,0x00,0x0f,0x05,0x0f,0x0b};
/* Exact second fixture, assembled independently in the host tests. */
static const uint8_t console_program[CABI_CONSOLE_LENGTH]={
    0x48,0x8b,0x7f,0x28,0xb8,0x02,0x03,0x00,0x00,0x48,0x8d,0x35,0x60,0x00,0x00,0x00,
    0xba,0x10,0x00,0x00,0x00,0x0f,0x05,0x48,0x85,0xc0,0x75,0x52,0xb8,0x00,0x03,0x00,
    0x00,0x48,0x8d,0x35,0x58,0x00,0x00,0x00,0xba,0x25,0x00,0x00,0x00,0x4c,0x8d,0x54,
    0x24,0xf8,0x0f,0x05,0x48,0x85,0xc0,0x75,0x35,0x48,0x81,0x7c,0x24,0xf8,0x25,0x00,
    0x00,0x00,0x75,0x2a,0xb8,0x00,0x03,0x00,0x00,0x49,0xba,0x00,0xf0,0xff,0xff,0xff,
    0x7f,0x00,0x00,0x0f,0x05,0x48,0x83,0xf8,0xf7,0x75,0x13,0xb8,0x00,0x01,0x00,0x00,
    0xbf,0x2a,0x00,0x00,0x00,0x31,0xf6,0x31,0xd2,0x45,0x31,0xd2,0x0f,0x05,0x0f,0x0b,
    0x10,0x00,0x00,0x00,0x55,0xff,0x55,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,
    0x48,0x65,0x6c,0x6c,0x6f,0x20,0x66,0x72,0x6f,0x6d,0x20,0x61,0x20,0x52,0x69,0x6e,
    0x67,0x20,0x33,0x20,0x45,0x4c,0x46,0x20,0x61,0x70,0x70,0x6c,0x69,0x63,0x61,0x74,
    0x69,0x6f,0x6e,0x21,0x0a,};
/* Third fixed fixture: prompt, reject bad destination, read key, size, echo, exit. */
static const uint8_t input_program[CABI_INPUT_LENGTH]={
    0x4c, 0x8b, 0x67, 0x20, 0x4c, 0x8b, 0x6f, 0x28, 0x4c, 0x89, 0xef, 0x48,
    0x8d, 0x35, 0xd4, 0x00, 0x00, 0x00, 0xba, 0x1f, 0x00, 0x00, 0x00, 0x4c,
    0x8d, 0x54, 0x24, 0xf8, 0xb8, 0x00, 0x03, 0x00, 0x00, 0x0f, 0x05, 0x48,
    0x85, 0xc0, 0x0f, 0x85, 0xb8, 0x00, 0x00, 0x00, 0x4c, 0x89, 0xe7, 0x48,
    0xbe, 0x00, 0xf0, 0xff, 0xff, 0xff, 0x7f, 0x00, 0x00, 0xba, 0x01, 0x00,
    0x00, 0x00, 0x45, 0x31, 0xd2, 0x4c, 0x8d, 0x44, 0x24, 0xf8, 0xb8, 0x01,
    0x03, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf7, 0x0f, 0x85, 0x8d,
    0x00, 0x00, 0x00, 0x48, 0x8d, 0x74, 0x24, 0xf0, 0xb8, 0x01, 0x03, 0x00,
    0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x7c, 0x48, 0x81, 0x7c, 0x24,
    0xf8, 0x01, 0x00, 0x00, 0x00, 0x75, 0x71, 0x80, 0x7c, 0x24, 0xf0, 0x20,
    0x72, 0x6a, 0x80, 0x7c, 0x24, 0xf0, 0x7e, 0x77, 0x63, 0x4c, 0x89, 0xef,
    0x48, 0x8d, 0x74, 0x24, 0xe8, 0x48, 0x8d, 0x54, 0x24, 0xe4, 0x45, 0x31,
    0xc0, 0xb8, 0x05, 0x03, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75,
    0x47, 0x83, 0x7c, 0x24, 0xe8, 0x00, 0x74, 0x40, 0x83, 0x7c, 0x24, 0xe4,
    0x00, 0x74, 0x39, 0x48, 0x8d, 0x74, 0x24, 0xf0, 0xba, 0x01, 0x00, 0x00,
    0x00, 0x4c, 0x8d, 0x54, 0x24, 0xf8, 0xb8, 0x00, 0x03, 0x00, 0x00, 0x0f,
    0x05, 0x48, 0x85, 0xc0, 0x75, 0x1e, 0x48, 0x81, 0x7c, 0x24, 0xf8, 0x01,
    0x00, 0x00, 0x00, 0x75, 0x13, 0xb8, 0x00, 0x01, 0x00, 0x00, 0xbf, 0x2a,
    0x00, 0x00, 0x00, 0x31, 0xf6, 0x31, 0xd2, 0x45, 0x31, 0xd2, 0x0f, 0x05,
    0x0f, 0x0b, 0x50, 0x72, 0x65, 0x73, 0x73, 0x20, 0x6f, 0x6e, 0x65, 0x20,
    0x70, 0x72, 0x69, 0x6e, 0x74, 0x61, 0x62, 0x6c, 0x65, 0x20, 0x41, 0x53,
    0x43, 0x49, 0x49, 0x20, 0x6b, 0x65, 0x79, 0x3a, 0x20,
};
/* Fourth bounded fixture: spawn, wait, close and reject a stale handle. */
static const uint8_t process_program[CABI_PROCESS_LENGTH]={
    0x48, 0x8d, 0x3d, 0xb1, 0x00, 0x00, 0x00, 0xbe, 0x32, 0x00, 0x00, 0x00,
    0x48, 0xba, 0x00, 0xf0, 0xff, 0xff, 0xff, 0x7f, 0x00, 0x00, 0xb8, 0x02,
    0x01, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf7, 0x0f, 0x85, 0x8d,
    0x00, 0x00, 0x00, 0x48, 0x8d, 0x54, 0x24, 0xf8, 0xb8, 0x02, 0x01, 0x00,
    0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x7c, 0x48, 0x8b, 0x7c, 0x24,
    0xf8, 0x48, 0x83, 0xff, 0x03, 0x75, 0x71, 0x31, 0xf6, 0x48, 0x8d, 0x54,
    0x24, 0xe0, 0x41, 0xba, 0x10, 0x00, 0x00, 0x00, 0xb8, 0x03, 0x01, 0x00,
    0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x58, 0x83, 0x7c, 0x24, 0xe0,
    0x10, 0x75, 0x51, 0x83, 0x7c, 0x24, 0xe4, 0x01, 0x75, 0x4a, 0x83, 0x7c,
    0x24, 0xe8, 0x2a, 0x75, 0x43, 0x83, 0x7c, 0x24, 0xec, 0x00, 0x75, 0x3c,
    0x31, 0xf6, 0x31, 0xd2, 0x45, 0x31, 0xd2, 0xb8, 0x01, 0x00, 0x00, 0x00,
    0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x29, 0x48, 0x8d, 0x54, 0x24, 0xe0,
    0x41, 0xba, 0x10, 0x00, 0x00, 0x00, 0xb8, 0x03, 0x01, 0x00, 0x00, 0x0f,
    0x05, 0x48, 0x83, 0xf8, 0xfc, 0x75, 0x11, 0xbf, 0x2a, 0x00, 0x00, 0x00,
    0x31, 0xd2, 0x45, 0x31, 0xd2, 0xb8, 0x00, 0x01, 0x00, 0x00, 0x0f, 0x05,
    0x0f, 0x0b, 0x00, 0x00, 0x32, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x43, 0x61, 0x62, 0x69,
    0x43, 0x68, 0x69, 0x6c, 0x64, 0x00,
};
int cabi_process_code_valid(const uint8_t *code,size_t size)
{
    if(!code || size!=4096) return 0;
    for(size_t i=0;i<size;i++) if(code[i]!=(i<sizeof(process_program)?process_program[i]:0)) return 0;
    return 1;
}
int cabi_process_frame_valid(const cabi_x64_frame *f,unsigned phase,int captured)
{
    static const unsigned offsets[]={0,0x1d,0x33,0x57,0x86,0x9d,0xb4};
    static const unsigned calls[]={0x102,0x102,0x103,1,0x103,0x100};
    static const int status[]={-9,0,0,0,-4,0};
    if(!f || phase>=6 || (captured!=0 && captured!=1) || f->rsp!=CABI_PROBE_STACK ||
       f->rip!=CABI_PROBE_BASE+offsets[phase+(unsigned)captured] ||
       f->r15 || f->r14 || f->r13 || f->r12 || f->rbp || f->rbx || f->r9 || f->r8) return 0;
    if(!captured && !phase) return !f->rax && !f->rsi && !f->rdx && !f->r10 && f->rdi==CABI_PROBE_START;
    unsigned call=captured?phase:phase-1;
    if(f->rax!=(captured?(uint64_t)calls[call]:(uint64_t)(int64_t)status[call])) return 0;
    switch(call){
    case 0: case 1: return f->rdi==CABI_PROBE_BASE+0xb8 && f->rsi==50 &&
        f->rdx==(call==0?CABI_PROBE_START:CABI_PROBE_STACK-8) && !f->r10;
    case 2: case 4: return f->rdi==3 && !f->rsi && f->rdx==CABI_PROBE_STACK-32 && f->r10==16;
    case 3: return f->rdi==3 && !f->rsi && !f->rdx && !f->r10;
    case 5: return f->rdi==42 && !f->rsi && !f->rdx && !f->r10;
    default: return 0;
    }
}
int cabi_input_code_valid(const uint8_t *code,size_t size)
{
    if(!code || size!=4096) return 0;
    for(size_t i=0;i<size;i++) if(code[i]!=(i<sizeof(input_program)?input_program[i]:0)) return 0;
    return 1;
}
int cabi_input_frame_valid(const cabi_x64_frame *f,unsigned phase,int captured)
{
    static const unsigned offsets[]={0,0x23,0x4d,0x63,0x98,0xc1,0xe4};
    static const unsigned calls[]={0x300,0x301,0x301,0x305,0x300,0x100};
    if(!f || phase>=6 || (captured!=0 && captured!=1) || f->rsp!=CABI_PROBE_STACK ||
       f->rip!=CABI_PROBE_BASE+offsets[phase+(unsigned)captured] ||
       f->r15 || f->r14 || f->rbp || f->rbx || f->r9) return 0;
    if(!captured && !phase) return !f->rax && !f->rsi && !f->rdx && !f->r10 &&
        !f->r8 && !f->r12 && !f->r13 && f->rdi==CABI_PROBE_START;
    if(f->r12!=2 || f->r13!=1) return 0;
    unsigned call=captured?phase:phase-1;
    if(f->rax!=(captured?calls[call]:call==1?(uint64_t)-9:0)) return 0;
    switch(call){
    case 0: return f->rdi==1 && f->rsi==CABI_PROBE_BASE+0xe6 && f->rdx==31 &&
                   f->r10==CABI_PROBE_STACK-8 && !f->r8;
    case 1: case 2: return f->rdi==2 && f->rsi==(call==1?CABI_PROBE_START:CABI_PROBE_STACK-16) &&
                   f->rdx==1 && !f->r10 && f->r8==CABI_PROBE_STACK-8;
    case 3: return f->rdi==1 && f->rsi==CABI_PROBE_STACK-24 && f->rdx==CABI_PROBE_STACK-28 && !f->r10 && !f->r8;
    case 4: return f->rdi==1 && f->rsi==CABI_PROBE_STACK-16 && f->rdx==1 && f->r10==CABI_PROBE_STACK-8 && !f->r8;
    case 5: return f->rdi==42 && !f->rsi && !f->rdx && !f->r10 && !f->r8;
    default: return 0;
    }
}
int cabi_console_code_valid(const uint8_t *code,size_t size)
{
    if(!code || size!=4096) return 0;
    for(size_t i=0;i<size;i++) if(code[i]!=(i<sizeof(console_program)?console_program[i]:0)) return 0;
    return 1;
}
int cabi_console_frame_valid(const cabi_x64_frame *f,unsigned phase,int captured)
{
    static const unsigned offsets[]={0,0x17,0x34,0x55,0x6e};
    if(!f || phase>=4 || (captured!=0 && captured!=1) || f->rsp!=CABI_PROBE_STACK ||
        f->rip!=CABI_PROBE_BASE+offsets[phase+(unsigned)captured] ||
        f->r15 || f->r14 || f->r13 || f->r12 || f->rbp || f->rbx || f->r9 || f->r8) return 0;
    if(!captured && phase==0) return !f->rax && !f->rsi && !f->rdx && !f->r10 && f->rdi==CABI_PROBE_START;
    unsigned call=captured?phase:phase-1;
    uint64_t status=captured?(call==0?0x302u:call==3?0x100u:0x300u):
        (call==2?UINT64_C(0xfffffffffffffff7):0);
    if(f->rax!=status) return 0;
    if(call==3) return f->rdi==42 && !f->rsi && !f->rdx && !f->r10;
    if(f->rdi!=1) return 0;
    if(call==0) return f->rsi==CABI_PROBE_BASE+0x70 && f->rdx==16 && !f->r10;
    return f->rsi==CABI_PROBE_BASE+0x80 && f->rdx==37 &&
        f->r10==(call==1?CABI_PROBE_STACK-8:CABI_PROBE_START);
}
int cabi_probe_code_valid(const uint8_t *code,size_t size)
{
    if(!code || size!=4096) return 0;
    for(size_t i=0;i<size;i++) if(code[i]!=(i<sizeof(program)?program[i]:0)) return 0;
    return 1;
}
int cabi_probe_frame_valid(const cabi_x64_frame *f,unsigned phase,int captured)
{
    static const unsigned offsets[]={0,15,38,56};
    if(!f || phase>=3 || (captured!=0 && captured!=1) || f->rsp!=CABI_PROBE_STACK ||
        f->rip!=CABI_PROBE_BASE+offsets[phase+(unsigned)captured] ||
        f->r15 || f->r14 || f->r13 || f->rbp || f->rbx || f->r9 || f->r8 || f->r10 || f->rdx || f->rsi) return 0;
    if(!captured && phase==0) return !f->r12 && !f->rax && f->rdi==CABI_PROBE_START;
    if(f->r12!=CABI_PROBE_START) return 0;
    if(captured) return f->rax==(phase==2?0x100u:0x101u) &&
        f->rdi==(phase==0?CABI_PROBE_STACK-8:phase==1?CABI_PROBE_START:42u);
    return f->rax==(phase==1?0:UINT64_C(0xfffffffffffffff7)) &&
        f->rdi==(phase==1?CABI_PROBE_STACK-8:CABI_PROBE_START);
}
/* A finite integer workload gives the timer an opportunity to interrupt.
 * No device, timer or event is polled. The rest is the original fixture. */
static const uint8_t irq_prefix[CABI_IRQ_PREFIX]={0xb9,0,0,0,4,0xff,0xc9,0x75,0xfc};
int cabi_irq_code_valid(const uint8_t *code,size_t size)
{
    if(!code || size!=4096) return 0;
    for(size_t i=0;i<size;i++){
        uint8_t expected=i<CABI_IRQ_PREFIX?irq_prefix[i]:
            i<CABI_IRQ_LENGTH?program[i-CABI_IRQ_PREFIX]:0;
        if(code[i]!=expected) return 0;
    }
    return 1;
}
int cabi_irq_frame_valid(const cabi_x64_frame *f,unsigned phase,int captured)
{
    if(!f || phase>=3 || (captured!=0 && captured!=1)) return 0;
    if(!phase && !captured) return cabi_probe_frame_valid(f,0,0);
    if(f->rip<CABI_PROBE_BASE+CABI_IRQ_PREFIX) return 0;
    cabi_x64_frame original=*f;
    original.rip-=CABI_IRQ_PREFIX;
    return cabi_probe_frame_valid(&original,phase,captured);
}
int cabi_irq_resume_valid(const cabi_x64_frame *f,const cabi_irq_continuation *state,unsigned phase)
{
    static const unsigned boundaries[]={0,7,14,19};
    static const unsigned instructions[]={0,5,7,9,12,17,22,24,27,29,35,37,42,45,47,51,53,58,63};
    /* Each phase has a disjoint set of legal interrupted instruction starts.
     * The final SYSCALL is included in phase 2; UD2 is never resumable. */
    if(!f || !state || phase>=3 || state->phase!=phase ||
       state->vector<32 || state->vector>=256 || f->rsp!=CABI_PROBE_STACK ||
       (f->cs&7u)!=3 || f->ss<11 || f->ss>UINT16_MAX || (f->ss&7u)!=3 ||
       f->cs!=f->ss+8 || f->cs>UINT16_MAX ||
       (f->flags&UINT64_C(0x202))!=UINT64_C(0x202))return 0;
    unsigned end=boundaries[phase+1];
    for(unsigned i=boundaries[phase];i<end;i++)
        if(f->rip==CABI_PROBE_BASE+instructions[i])return 1;
    return 0;
}
/* Approved Shell build: initial frame, two real syscall return sites, and
 * hardware-captured interrupt continuation. The kernel verifies the complete
 * ELF snapshot before mapping, and owns the immutable RX mappings. */
int cabi_shell_frame_valid(const cabi_x64_frame *f,const cabi_irq_continuation *irq,unsigned phase,int captured)
{
    if(!f || !irq || (captured!=0 && captured!=1) ||
       f->rsp<CABI_PROBE_STACK-16u*4096u || f->rsp>CABI_PROBE_STACK ||
       f->rip<CABI_SHELL_BASE || f->rip>=(CABI_SHELL_BASE+CABI_SHELL_CODE_BYTES))return 0;
    if(!captured && !phase && !irq->vector){
        return f->rip==CABI_SHELL_BASE && f->rsp==CABI_PROBE_STACK &&
            f->rdi==CABI_PROBE_START && !f->rax && !f->cs && !f->ss && f->flags==0x202u;
    }
    if(f->ss<11 || f->ss>UINT16_MAX || (f->ss&7u)!=3 ||
       f->cs!=f->ss+8 || f->cs>UINT16_MAX || (f->flags&0x202u)!=0x202u)return 0;
    if(!captured && irq->vector){return irq->vector>=32 && irq->vector<256 && irq->phase==phase;}
    return !irq->vector && (f->rip==CABI_SHELL_EXIT_RETURN || f->rip==CABI_SHELL_TRAP_RETURN);
}
/* Managed image uses its approved entry and one exact syscall continuation.
 * A separate RX page walk is required for every actual activation/capture. */
unsigned cabi_managed_frame_status(const cabi_x64_frame *f,const cabi_irq_continuation *irq,
    unsigned phase,int captured,const cabi_managed_execution *image)
{
    if(!f || !irq || !image || (captured!=0 && captured!=1)) return 1;
    if(image->image_end<=CABI_PROBE_BASE || image->image_end>CABI_PROBE_BASE+CABI_MANAGED_IMAGE_MAX_SPAN ||
       (image->image_end&4095u) || image->entry<CABI_PROBE_BASE || image->entry>=image->image_end ||
       image->trap_return<CABI_PROBE_BASE+2 || image->trap_return>=image->image_end) return 2;
    if(f->rip<CABI_PROBE_BASE || f->rip>=image->image_end) return 3;
    if(f->rsp<CABI_PROBE_STACK-16u*4096u || f->rsp>CABI_PROBE_STACK) return 4;
    if(!captured && !phase && !irq->vector)
        return f->rip==image->entry && f->rsp==CABI_PROBE_STACK && f->rdi==CABI_PROBE_START &&
            !f->rax && !f->cs && !f->ss && f->flags==0x202u ? 0 : 5;
    if(f->ss<11 || f->ss>UINT16_MAX || (f->ss&7u)!=3 || f->cs!=f->ss+8 || f->cs>UINT16_MAX) return 6;
    /* Asynchronous IRQ frames may contain DF and RF (e.g. an interrupted
     * instruction with resume semantics). Preserve both on IRETQ only;
     * keep initial entry and syscall boundaries strict. Never accept IOPL/TF/AC. */
    const uint64_t allowed=CABI_X64_ARITH_FLAGS|CABI_X64_RETURN_FLAGS|
        ((!captured && irq->vector)?CABI_MANAGED_IRQ_FLAGS:0);
    if((f->flags&0x202u)!=0x202u || (f->flags&~allowed)) return 7;
    if(!captured && irq->vector) return irq->vector>=32 && irq->vector<256 && irq->phase==phase ? 0 : 8;
    return !irq->vector && f->rip==image->trap_return && f->rsp<CABI_PROBE_STACK ? 0 : 9;
}
int cabi_managed_frame_valid(const cabi_x64_frame *f,const cabi_irq_continuation *irq,
    unsigned phase,int captured,const cabi_managed_execution *image)
{
    return cabi_managed_frame_status(f,irq,phase,captured,image)==0;
}
/* The ordinary kernel root has no VM13 diagnostic mapping. Build a new
 * shadow root only when BOTH fixture slots are vacant. An occupied slot
 * is a genuine conflict; never replace an existing kernel mapping.
 * Validate all inputs before writing a single destination entry. */
/* Pure construction of a supervisor/user composite root. No CR3 writes.
 * Caller owns the page tables and validates descendants and physical ranges.
 * A populated kernel slot is never replaced (even a non-present entry). */
static int root_overlap(const uint64_t *a,const uint64_t *b)
{
    uintptr_t x=(uintptr_t)a,y=(uintptr_t)b;
    return x>=y?x-y<4096u:y-x<4096u;
}
unsigned cabi_merge_application_root(uint64_t *dest,const uint64_t *kernel,const uint64_t *user)
{
    if(!dest || !kernel || !user || root_overlap(dest,kernel) ||
       root_overlap(dest,user) || root_overlap(kernel,user)) return 41;
    unsigned present=0;
    for(unsigned i=0;i<512;i++){
        uint64_t v=user[i];
        if(!v) continue;
        if(i>=256 || (v&~(CABI_PROBE_MASK|UINT64_C(0x20)))!=7 ||
           !(v&CABI_PROBE_MASK)) return 40;
        if(kernel[i]) return i==128?38:i==255?39:43;
        present++;
    }
    if(!present) return 40;
    for(unsigned i=0;i<512;i++) dest[i]=user[i]?user[i]:kernel[i]&~UINT64_C(4);
    return 0;
}
/* Keep the fixed diagnostic's narrower admission policy and reason codes. */
unsigned cabi_probe_merge_status(uint64_t *dest,const uint64_t *kernel,const uint64_t *user)
{
    if(!dest || !kernel || !user || root_overlap(dest,kernel) ||
       root_overlap(dest,user) || root_overlap(kernel,user)) return 41;
    if(kernel[128]) return 38;
    if(kernel[255]) return 39;
    if(!user[128] || !user[255]) return 40;
    for(unsigned i=0;i<512;i++) if(i!=128 && i!=255 && user[i]) return 40;
    return cabi_merge_application_root(dest,kernel,user);
}
/* The live GDT and TSS may be in either canonical half: their contents are
 * copied while the original root is selected. No user mapping is dereferenced. */
static int canonical_range(uint64_t base,uint64_t last_offset)
{
    if(!base || last_offset>UINT64_MAX-base) return 0;
    uint64_t end=base+last_offset;
    return end<UINT64_C(0x0000800000000000) || base>=UINT64_C(0xffff800000000000);
}
static uint64_t tss_base(const uint8_t *d)
{
    return (uint64_t)d[2]|((uint64_t)d[3]<<8)|((uint64_t)d[4]<<16)|((uint64_t)d[7]<<24)|
        ((uint64_t)d[8]<<32)|((uint64_t)d[9]<<40)|((uint64_t)d[10]<<48)|((uint64_t)d[11]<<56);
}
unsigned cabi_probe_descriptor_status(const uint8_t *gdt,uint16_t limit,
    uint16_t cs,uint16_t ss,uint16_t tr)
{
    if(!gdt || (limit&7u)!=7u || limit>4063u || !cs || (cs&7u) ||
        (unsigned)cs+15u>limit || (ss && ss!=cs+8u)) return 31;
    if((gdt[cs+5]&0xfeu)!=0x9au || (gdt[cs+6]&0x60u)!=0x20u ||
        (gdt[cs+13]&0xfeu)!=0x92u) return 32;
    if(!tr || (tr&7u) || (unsigned)tr+15u>limit ||
        gdt[tr+5]!=0x8bu || (gdt[tr+6]&0x80u) ||
        (unsigned)(gdt[tr]+256u*gdt[tr+1]+65536u*(gdt[tr+6]&15u))<103u) return 33;
    if(!canonical_range(tss_base(gdt+tr),103u)) return 34;
    return 0;
}
#if defined(__x86_64__) && !defined(CABI_PROBE_HOST_TEST)
static int selected_frame_valid(const cabi_x64_frame *f,unsigned phase,int captured)
{
    return phase>=CABI_PROCESS_PHASE?cabi_process_frame_valid(f,phase-CABI_PROCESS_PHASE,captured):
        phase>=CABI_INPUT_PHASE?cabi_input_frame_valid(f,phase-CABI_INPUT_PHASE,captured):
        phase>=CABI_CONSOLE_PHASE?cabi_console_frame_valid(f,phase-CABI_CONSOLE_PHASE,captured):
        cabi_probe_frame_valid(f,phase,captured);
}
extern uint64_t __get_limine_hhdm_offset(void);
extern uint32_t __cosmos_runtime_current_cpu_block_verified(void);
extern const void *__cosmos_runtime_cpu_block(uint32_t logical);
extern uint32_t __cosmos_smp_bsp_index(void);
extern void __cosmos_ap_tss_install100(uint32_t cpu);
extern uint32_t __cosmos_ap_tss_status100(uint32_t cpu);
extern void __cosmos_serial_write(const char *message);
extern void __cosmos_serial_write_hex_u64(uint64_t value);
/* Descriptor layout and stack continuation are private to this diagnostic. */
struct __attribute__((packed)) descriptor_ptr {uint16_t limit;uint64_t base;};
struct __attribute__((packed)) gate {uint16_t lo,selector;uint8_t ist,attr;uint16_t mid;uint32_t hi,zero;};
struct probe_anchor {uint64_t saved_rsp,kernel_ss,cs,ss,rcx,r11,vector,reserved;};
_Static_assert(sizeof(struct gate)==16,"IDT gate");
_Static_assert(sizeof(struct probe_anchor)==64,"assembly continuation");
extern uint32_t __attribute__((sysv_abi)) cabi_probe_enter(struct probe_anchor *a);
extern void cabi_probe_gate(void),cabi_probe_emergency(void);
extern const uint8_t cabi_irq_gate_base[],cabi_irq_replay_base[],cabi_fault_gate_base[];
extern uintptr_t _native_x64_get_irq_stub(int index);
_Static_assert(offsetof(struct probe_anchor,rcx)==32 && offsetof(struct probe_anchor,vector)==48,"IRQ anchor offsets");
__asm__(
".text\n.p2align 4\n.global cabi_probe_enter\ncabi_probe_enter:\n"
"push %rbp; push %rbx; push %r12; push %r13; push %r14; push %r15\n"
"mov %rsp,0(%rdi); xor %eax,%eax; mov %ss,%ax; mov %rax,8(%rdi)\n"
/* Optional FXSAVE pair, wholly supervisor-owned. No C code between
 * loading user x87/SSE and IRET, or between capture and restoring kernel. */
"mov 56(%rdi),%rax; test %rax,%rax; jz 7f; fxsave64 (%rax); fxrstor64 512(%rax)\n"
"7: mov %rdi,%gs:32; lea -144(%rdi),%rsp\n"
"pop %r15; pop %r14; pop %r13; pop %r12; pop %rbp; pop %rbx; pop %r9; pop %r8\n"
"pop %r10; pop %rdx; pop %rsi; pop %rdi; pop %rax; mov %gs:32,%rcx; mov 40(%rcx),%r11; mov 32(%rcx),%rcx; iretq\n"
".global cabi_probe_gate\ncabi_probe_gate:\n"
/* SYSCALL has not switched RSP. The trusted anchor is in the existing GS block. */
"xchg %rsp,%gs:32; pushq 24(%rsp); pushq %gs:32; push %r11; pushq 40(%rsp); push %rcx\n"
"push %rax; push %rdi; push %rsi; push %rdx; push %r10; push %r8; push %r9\n"
"push %rbx; push %rbp; push %r12; push %r13; push %r14; push %r15; cld\n"
"lea 144(%rsp),%rax; mov $1,%edx; jmp 8f\n"
/* A real external interrupt uses RSP0 and pushes five words. Save the
 * two extra GPRs in the anchor before consuming the vector word. */
"cabi_irq_escape:\n"
"testb $3,16(%rsp); jz 9f; mov %rcx,80(%rsp); mov %r11,88(%rsp); pop %rcx; mov %rcx,88(%rsp)\n"
"push %rax; push %rdi; push %rsi; push %rdx; push %r10; push %r8; push %r9\n"
"push %rbx; push %rbp; push %r12; push %r13; push %r14; push %r15; cld\n"
"lea 144(%rsp),%rax; mov $3,%edx; jmp 8f\n"
/* Normalized fault frame: vector, error, RIP, CS, RFLAGS, RSP, SS.
 * Save only diagnostic words in the existing supervisor anchor. */
"cabi_fault_escape:\n"
"cld; testb $3,24(%rsp); jz 9f; lea 56(%rsp),%rax\n"
"mov 0(%rsp),%rcx; mov %rcx,48(%rax); mov 8(%rsp),%rcx; mov %rcx,32(%rax)\n"
"mov 16(%rsp),%rcx; mov %rcx,40(%rax); mov 40(%rsp),%rcx; mov %rcx,16(%rax)\n"
"mov 32(%rsp),%rcx; mov %rcx,24(%rax); mov $2,%edx\n"
"8: mov 56(%rax),%rcx; test %rcx,%rcx; jz 6f; fxsave64 512(%rcx); fxrstor64 (%rcx)\n"
"6: movq $0,%gs:32; mov 8(%rax),%rcx; mov %cx,%ss; mov 0(%rax),%rsp\n"
"pop %r15; pop %r14; pop %r13; pop %r12; pop %rbx; pop %rbp; mov %edx,%eax; ret\n"
".global cabi_probe_emergency\ncabi_probe_emergency:\n"
"9: cli; hlt; jmp 9b\n"
/* Fault vector stubs preserve real CPU error codes, and supply zero for
 * vectors without one. Emergency IST vectors retain their fail-stop gates. */
".balign 16,0x90\n.global cabi_fault_gate_base\ncabi_fault_gate_base:\n"
".set .Lcabi_fault,0\n.rept 32\n"
".if (.Lcabi_fault!=8)&&(.Lcabi_fault!=10)&&(.Lcabi_fault!=11)&&(.Lcabi_fault!=12)&&(.Lcabi_fault!=13)&&(.Lcabi_fault!=14)&&(.Lcabi_fault!=17)&&(.Lcabi_fault!=21)&&(.Lcabi_fault!=29)&&(.Lcabi_fault!=30)\npushq $0\n.endif\n"
".byte 0x68\n.long .Lcabi_fault\njmp cabi_fault_escape\n.balign 16,0x90\n.set .Lcabi_fault,.Lcabi_fault+1\n.endr\n"
/* 224 fixed-stride private gates, each pushes the actual vector. */
".balign 16,0x90\n.global cabi_irq_gate_base\ncabi_irq_gate_base:\n"
".set .Lcabi_vector,32\n.rept 224\n.byte 0x68\n.long .Lcabi_vector\njmp cabi_irq_escape\n.balign 16,0x90\n.set .Lcabi_vector,.Lcabi_vector+1\n.endr\n"
/* Re-deliver exactly once through the restored ordinary IDT, with the
 * original hardware interrupt still in service. Its real handler owns EOI. */
".balign 4,0x90\n.global cabi_irq_replay_base\ncabi_irq_replay_base:\n"
".set .Lcabi_vector,32\n.rept 224\n.byte 0xcd,.Lcabi_vector,0xc3,0x90\n.set .Lcabi_vector,.Lcabi_vector+1\n.endr\n");
static uint64_t read_msr(uint32_t id){uint32_t lo,hi;__asm__ volatile("rdmsr":"=a"(lo),"=d"(hi):"c"(id));return ((uint64_t)hi<<32)|lo;}
static void write_msr(uint32_t id,uint64_t v){__asm__ volatile("wrmsr"::"c"(id),"a"((uint32_t)v),"d"((uint32_t)(v>>32)):"memory");}
static int high(uint64_t a){return a>=UINT64_C(0xffff800000000000);}
static int physical(uint64_t p,uint64_t offset,unsigned bits){return p && !(p&~CABI_PROBE_MASK) && bits>=32 && bits<=52 && !(p>>bits) && offset<=UINT64_MAX-p-4095;}
static void bytes_copy(void *d,const void *s,size_t n){volatile uint8_t *dst=d;const volatile uint8_t *src=s;for(size_t i=0;i<n;i++)dst[i]=src[i];}
static void gate_set(struct gate *g,void (*target)(void),uint16_t cs){uint64_t a=(uintptr_t)target;*g=(struct gate){(uint16_t)a,cs,0,0x8e,(uint16_t)(a>>16),(uint32_t)(a>>32),0};}
static void fatal(void){for(;;)__asm__ volatile("cli; hlt":::"memory");}
static const uint8_t *code_page_at(const uint64_t *root,uint64_t offset,unsigned bits,uint64_t address)
{
    /* Intermediate pointers must be ordinary user tables, not large pages. */
    uint64_t v=root[(address>>39)&511u];
    for(unsigned i=0;i<3;i++){
        uint64_t p=v&CABI_PROBE_MASK;
        if(!physical(p,offset,bits) || (v&~(CABI_PROBE_MASK|UINT64_C(0x20)))!=7) return 0;
        v=((const uint64_t *)(uintptr_t)(offset+p))[(address>>(30u-9u*i))&511u];
    }
    uint64_t p=v&CABI_PROBE_MASK;
    return physical(p,offset,bits) && (v&~(CABI_PROBE_MASK|UINT64_C(0x20)))==5?(const uint8_t *)(uintptr_t)(offset+p):0;
}
static int managed_code_valid(const uint64_t *root,uint64_t offset,unsigned bits,
    const cabi_x64_frame *frame,const cabi_managed_execution *image)
{
    const uint8_t *first=code_page_at(root,offset,bits,image->trap_return-2);
    const uint8_t *second=code_page_at(root,offset,bits,image->trap_return-1);
    return first && second && first[(image->trap_return-2)&4095u]==0x0f &&
        second[(image->trap_return-1)&4095u]==0x05 &&
        code_page_at(root,offset,bits,image->entry) && code_page_at(root,offset,bits,frame->rip);
}
static uint32_t probe_hardware(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase,
    cabi_irq_continuation *irq,int shell,const cabi_managed_execution *managed)
{
    if(managed ? !cabi_managed_frame_valid(frame,irq,phase,0,managed) : shell ? !cabi_shell_frame_valid(frame,irq,phase,0) : irq ? (irq->vector ? !cabi_irq_resume_valid(frame,irq,phase) : !cabi_irq_frame_valid(frame,phase,0)) :
        !selected_frame_valid(frame,phase,0))return 20;
    uint64_t flags;__asm__ volatile("pushfq; pop %0; cli":"=r"(flags)::"memory");
    uint32_t result=21,cpu=UINT32_MAX;
    unsigned managed_reason=0, managed_capture=0;
    uint64_t kernel_rsp=0, kernel_slot128=0, kernel_slot255=0, user_slot128=0, user_slot255=0;
    uint64_t old,cr4,cr2;uint16_t cs,ss,tr,ds,es;
    struct descriptor_ptr gd,id;
    __asm__ volatile("mov %%cr3,%0; mov %%cr4,%1; mov %%cr2,%2":"=r"(old),"=r"(cr4),"=r"(cr2));
    __asm__ volatile("mov %%cs,%0; mov %%ss,%1; str %2; mov %%ds,%3; mov %%es,%4":"=r"(cs),"=r"(ss),"=r"(tr),"=r"(ds),"=r"(es));
    __asm__ volatile("sgdt %0; sidt %1":"=m"(gd),"=m"(id)::"memory");
    uint32_t a,b,c,d;__asm__ volatile("cpuid":"=a"(a),"=b"(b),"=c"(c),"=d"(d):"a"(0x80000000u),"c"(0));
    if(a<0x80000008u)goto done;
    __asm__ volatile("cpuid":"=a"(a),"=b"(b),"=c"(c),"=d"(d):"a"(0x80000001u),"c"(0));
    if(!(d&(1u<<11)) || !(d&(1u<<20)))goto done;
    __asm__ volatile("cpuid":"=a"(a),"=b"(b),"=c"(c),"=d"(d):"a"(0x80000008u),"c"(0));
    unsigned bits=a&255u;
    uint64_t offset=__get_limine_hhdm_offset(),efer=read_msr(0xc0000080u);
    /* Four-level paging, no PCID or CET in this diagnostic profile; NX is mandatory.
     * Do not alter these CPU policies. SMEP/SMAP stay unchanged. */
    if(!high(offset) || (offset&4095) || (cr4&((1ULL<<12)|(1ULL<<17)|(1ULL<<23))) ||
        (efer&0xd00)!=0xd00 || !physical(old,offset,bits) || !physical(root,offset,bits) ||
        !physical(workspace,offset,bits) || workspace>UINT64_MAX-(CABI_PROBE_PAGES-1u)*4096u ||
        !physical(workspace+(CABI_PROBE_PAGES-1u)*4096u,offset,bits) || root==old ||
        (root>=workspace && root-workspace<CABI_PROBE_PAGES*4096u) || (old>=workspace && old-workspace<CABI_PROBE_PAGES*4096u))goto done;
    result=22;
    cpu=__cosmos_runtime_current_cpu_block_verified();
    const void *block=__cosmos_runtime_cpu_block(cpu);uint64_t slot;
    if((irq && (cpu!=0 || !(flags&0x200u))) || !block || !high((uintptr_t)block) || read_msr(0xc0000101u)!=(uintptr_t)block)goto done;
    __asm__ volatile("mov %%gs:32,%0":"=r"(slot));if(slot)goto done;
    result=30;
    __asm__ volatile("mov %%rsp,%0":"=r"(kernel_rsp));
    if(!high(kernel_rsp) || !canonical_range(gd.base,gd.limit) ||
        !canonical_range(id.base,id.limit) || id.limit!=4095 ||
        (gd.limit&7u)!=7u || gd.limit>4063u)goto done;
    const uint8_t *liveg=(const uint8_t *)(uintptr_t)gd.base;
    unsigned descriptor=cabi_probe_descriptor_status(liveg,gd.limit,cs,ss,tr);
    /* Limine may leave TR unset (or referencing a prior GDT) on the BSP.
     * Use the same checked installer as ring113_local, only on logical CPU 0.
     * The installer uses the Limine index, not the scheduler logical index.
     * It preserves existing code/data descriptors. Refresh all live state
     * before constructing a private GDT; the installed TSS is retained. */
    if(descriptor==33u && cpu==0u){
        uint32_t bsp=__cosmos_smp_bsp_index();
        __cosmos_ap_tss_install100(bsp);
        result=35;
        if(__cosmos_ap_tss_status100(bsp)!=1u)goto done;
        __asm__ volatile("str %0; sgdt %1":"=r"(tr),"=m"(gd)::"memory");
        result=36;
        if(!canonical_range(gd.base,gd.limit))goto done;
        liveg=(const uint8_t *)(uintptr_t)gd.base;
        descriptor=cabi_probe_descriptor_status(liveg,gd.limit,cs,ss,tr);
    }
    if(descriptor){result=descriptor;goto done;}
    uint64_t oldtss=tss_base(liveg+tr);
    uint8_t *w=(uint8_t *)(uintptr_t)(offset+workspace),*g=w+4096,*tss=w+3*4096;
    struct gate *table=(struct gate *)(void *)(w+2*4096);
    struct probe_anchor *anchor=(struct probe_anchor *)(void *)(w+CABI_PROBE_ANCHOR_PAGES*4096u-sizeof(*anchor));
    cabi_x64_frame *saved=(cabi_x64_frame *)(void *)((uint8_t *)anchor-sizeof(*saved));
    const uint64_t *user=(const uint64_t *)(uintptr_t)(offset+root);
    const uint64_t *kernel=(const uint64_t *)(uintptr_t)(offset+old);
    kernel_slot128=kernel[128];kernel_slot255=kernel[255];
    user_slot128=user[128];user_slot255=user[255];
    result=shell?cabi_merge_application_root((uint64_t *)(void *)w,kernel,user):cabi_probe_merge_status((uint64_t *)(void *)w,kernel,user);
    if(result)goto done;
    if(managed){
        result=37;
        if(!managed_code_valid(user,offset,bits,frame,managed))goto done;
    }else if(shell){
        result=37;
        /* Check both immutable RX leaves on every activation. The complete
         * image bytes are independently admitted by the kernel caller. */
        if(!code_page_at(user,offset,bits,CABI_SHELL_BASE) ||
           !code_page_at(user,offset,bits,(CABI_SHELL_BASE+4096u)))goto done;
    }else{
        const uint8_t *code=code_page_at(user,offset,bits,CABI_PROBE_BASE);
        result=37;
        if(!code)goto done;
        result=42;
        if(!(irq?cabi_irq_code_valid(code,4096):phase>=CABI_PROCESS_PHASE?cabi_process_code_valid(code,4096):
            phase>=CABI_INPUT_PHASE?cabi_input_code_valid(code,4096):
            phase>=CABI_CONSOLE_PHASE?cabi_console_code_valid(code,4096):cabi_probe_code_valid(code,4096)))goto done;
    }
    bytes_copy(g,liveg,(size_t)gd.limit+1);bytes_copy(table,(const void *)(uintptr_t)id.base,4096);
    bytes_copy(tss,(const void *)(uintptr_t)oldtss,104);
    result=25;
    /* The BSP IDT is permitted to have IST=0 during ordinary kernel work.
     * The temporary user-root window cannot rely on such a gate: SYSCALL
     * initially retains the user RSP. Allocate three dedicated, supervisor
     * emergency stacks in the pinned workspace and install private fail-stop
     * gates. Do not modify the live IDT or invoke managed IRQ code here. */
    static const unsigned emergency_vectors[]={8u,2u,18u};
    for(unsigned i=0;i<3u;i++){
        uint64_t top=(uintptr_t)(w+(CABI_PROBE_ANCHOR_PAGES+i+1u)*4096u);
        if(!high(top) || (top&15u))goto done;
        bytes_copy(tss+36u+8u*i,&top,8u);
        gate_set(&table[emergency_vectors[i]],cabi_probe_emergency,cs);
        table[emergency_vectors[i]].ist=(uint8_t)(i+1u);
    }
    /* The private TSS is exactly 104 bytes; disable user port access. */
    tss[102]=104u;tss[103]=0u;
    struct cosmos_entry_selectors sel;
    if(!cosmos_prepare_entry((uint64_t *)(void *)g,512,gd.limit,tss,104,(uintptr_t)anchor,&sel))goto done;
    /* Existing TSS descriptor is made available in the copy only. */
    g[tr+5]&=(uint8_t)~2u;
    static const unsigned noerror[]={0,1,3,4,5,6,7,16,19};
    static const unsigned error[]={10,11,12,13,14,17,21,29,30};
    for(unsigned i=0;i<sizeof(noerror)/sizeof(noerror[0]);i++)gate_set(&table[noerror[i]],(void(*)(void))(uintptr_t)(cabi_fault_gate_base+16u*noerror[i]),cs);
    for(unsigned i=0;i<sizeof(error)/sizeof(error[0]);i++)gate_set(&table[error[i]],(void(*)(void))(uintptr_t)(cabi_fault_gate_base+16u*error[i]),cs);
    /* A fixed fixture never invokes an INT gate. Remove all DPL3 gates. */
    for(unsigned i=0;i<256;i++)table[i].attr&=(uint8_t)~0x60u;
    /* Only replay native, present, ordinary interrupt gates. Do not
     * reinterpret an unknown gate or an IST-specific entry as an IRQ. */
    if(irq){
        result=44;
        for(unsigned i=32;i<256;i++){
            const struct gate *original=&((const struct gate *)(uintptr_t)id.base)[i];
            if(!(original->attr&0x80u))continue;
            uint64_t target=(uint64_t)original->lo|((uint64_t)original->mid<<16)|((uint64_t)original->hi<<32);
            if(original->attr!=0x8eu || original->selector!=cs || original->ist || original->zero ||
               target!=_native_x64_get_irq_stub((int)i))goto done;
            gate_set(&table[i],(void(*)(void))(uintptr_t)(cabi_irq_gate_base+16u*(i-32u)),cs);
        }
    }
    cabi_x64_msr_plan plan;
    result=26;
    if(!cabi_x64_plan_msrs(cs,(uint16_t)(cs+8),sel.cs,sel.ss,(uintptr_t)cabi_probe_gate,efer,&plan))goto done;
    const uint64_t star=read_msr(0xc0000081u),lstar=read_msr(0xc0000082u),fmask=read_msr(0xc0000084u);
    bytes_copy(saved,frame,sizeof(*saved));saved->cs=sel.cs;saved->ss=sel.ss;
    saved->flags=(saved->flags&(CABI_X64_ARITH_FLAGS|
        ((managed && irq && irq->vector)?CABI_MANAGED_IRQ_FLAGS:0)))|(irq?CABI_X64_RETURN_FLAGS:2u);
    anchor->cs=sel.cs;anchor->ss=sel.ss;
    anchor->rcx=irq && irq->vector?irq->rcx:0;
    anchor->r11=irq && irq->vector?irq->r11:0;
    anchor->vector=0;anchor->reserved=0;
    if(shell){
        uint64_t cr0;__asm__ volatile("mov %%cr0,%0":"=r"(cr0));
        /* FXSAVE covers this approved SSE2-only executable; no AVX/TLS
         * support advertised. Reject disabled FPU or missing OSFXSR. */
        result=45;
        if((cr0&12u) || !(cr4&(1u<<9)))goto done;
        uint8_t *fx=tss+512;
        if(!phase && !irq->vector){
            volatile uint8_t *u=fx+512;
            for(unsigned i=0;i<512;i++)u[i]=0;
            u[0]=0x7f;u[1]=3; /* x87 control word */
            u[24]=0x80;u[25]=0x1f; /* default MXCSR */
        }
        anchor->reserved=(uintptr_t)fx;
    }
    struct descriptor_ptr newg={sel.limit,(uintptr_t)g},newid={4095,(uintptr_t)table};
    /* No provider invocation or scheduler call while the temporary root is active. */
    write_msr(0xc0000081u,plan.star);write_msr(0xc0000082u,plan.lstar);write_msr(0xc0000084u,plan.fmask);write_msr(0xc0000080u,plan.efer);
    __asm__ volatile("lgdt %0; ltr %3; lidt %1; mov %2,%%cr3"::"m"(newg),"m"(newid),"r"(workspace),"r"(sel.tr):"memory");
    /* Invalidate the fixed user pages even if the old root used global
     * entries at those virtual addresses. No user mapping is global. */
    __asm__ volatile("invlpg (%0); invlpg (%1); invlpg (%2)"::"r"(CABI_PROBE_BASE),"r"(CABI_PROBE_STACK-8),"r"(CABI_PROBE_START):"memory");
    if(shell){
        /* Managed pages are non-global and their PML4 slot is vacant in the
         * normal root. Invalidate the approved span on first activation;
         * later CR3 switches flush the non-global entries. */
        uint64_t end=managed?managed->image_end:CABI_SHELL_BASE+CABI_SHELL_IMAGE_BYTES;
        for(uint64_t a=CABI_SHELL_BASE;(!managed || (!phase && !irq->vector)) && a<end;a+=4096u)
            __asm__ volatile("invlpg (%0)"::"r"(a):"memory");
        for(uint64_t a=CABI_PROBE_STACK-16u*4096u;a<CABI_PROBE_STACK;a+=4096u)
            __asm__ volatile("invlpg (%0)"::"r"(a):"memory");
    }
    result=cabi_probe_enter(anchor);
    uint64_t fault_cr2; __asm__ volatile("mov %%cr2,%0":"=r"(fault_cr2)::"memory");
    __asm__ volatile("mov %0,%%cr3; lidt %1; ltr %6; lgdt %2; mov %3,%%cr2; mov %4,%%ds; mov %5,%%es"::"r"(old),"m"(id),"m"(gd),"r"(cr2),"r"(ds),"r"(es),"r"(tr):"memory");
    write_msr(0xc0000080u,efer);write_msr(0xc0000081u,star);write_msr(0xc0000082u,lstar);write_msr(0xc0000084u,fmask);
    uint64_t actual;uint16_t actualtr,actualss;struct descriptor_ptr actualg,actualid;
    __asm__ volatile("mov %%cr3,%0; str %1; mov %%ss,%2; sgdt %3; sidt %4; mov %%gs:32,%5":"=r"(actual),"=r"(actualtr),"=r"(actualss),"=m"(actualg),"=m"(actualid),"=r"(slot)::"memory");
    if(actual!=old || actualtr!=tr || actualss!=ss || actualg.base!=gd.base || actualg.limit!=gd.limit ||
       actualid.base!=id.base || actualid.limit!=id.limit || slot || read_msr(0xc0000080u)!=efer ||
       read_msr(0xc0000081u)!=star || read_msr(0xc0000082u)!=lstar || read_msr(0xc0000084u)!=fmask ||
       read_msr(0xc0000101u)!=(uintptr_t)block)fatal();
    if(result==2 && managed){
        __cosmos_serial_write("[CABI MANAGED FAULT] vector=");__cosmos_serial_write_hex_u64(anchor->vector);
        __cosmos_serial_write(" error=");__cosmos_serial_write_hex_u64(anchor->rcx);
        __cosmos_serial_write(" rip=");__cosmos_serial_write_hex_u64(anchor->r11);
        __cosmos_serial_write(" rsp=");__cosmos_serial_write_hex_u64(anchor->cs);
        __cosmos_serial_write(" flags=");__cosmos_serial_write_hex_u64(anchor->ss);
        if(anchor->vector==14){__cosmos_serial_write(" cr2=");__cosmos_serial_write_hex_u64(fault_cr2);}
        __cosmos_serial_write(" phase=");__cosmos_serial_write_hex_u64(phase);
        __cosmos_serial_write("\n");
    }
    if(result==1){
        bytes_copy(frame,saved,sizeof(*frame));
        if(irq){irq->vector=0;irq->rcx=0;irq->r11=0;irq->phase=0;}
        if(managed){
            managed_capture=1; managed_reason=cabi_managed_frame_status(frame,irq,phase,1,managed);
            if(!managed_reason && !managed_code_valid(user,offset,bits,frame,managed)) managed_reason=10;
            if(managed_reason)result=27;
        }else if(!(shell?cabi_shell_frame_valid(frame,irq,phase,1):irq?cabi_irq_frame_valid(frame,phase,1):selected_frame_valid(frame,phase,1)))result=27;
    }else if(result==3){
        if(!irq || anchor->vector<32 || anchor->vector>=256)fatal();
        unsigned vector=(unsigned)anchor->vector;
        bytes_copy(frame,saved,sizeof(*frame));
        irq->vector=vector;irq->rcx=anchor->rcx;irq->r11=anchor->r11;irq->phase=phase;
        /* The user root and private descriptor tables are gone. The same
         * ordinary IRQ stub runs as if interrupted in this kernel worker.
         * No early EOI; no managed code executes under the user root. */
        void (*replay)(void)=(void(*)(void))(uintptr_t)(cabi_irq_replay_base+4u*(vector-32u));
        replay();
        if(managed){
            managed_capture=3; managed_reason=cabi_managed_frame_status(frame,irq,phase,0,managed);
            if(!managed_reason && !managed_code_valid(user,offset,bits,frame,managed)) managed_reason=10;
            if(managed_reason)result=27;
        }else if(!(shell?cabi_shell_frame_valid(frame,irq,phase,0):cabi_irq_resume_valid(frame,irq,phase)))result=27;
    }
done:
    __asm__ volatile("push %0; popfq"::"r"(flags):"cc","memory");
    /* Emit the snapshot only after restoring the interrupt state. It contains
     * no user data, and gives an actionable reason if this CPU differs. */
    if(managed && result==27){
        __cosmos_serial_write("[CABI MANAGED FRAME] reason=0x");__cosmos_serial_write_hex_u64(managed_reason);
        __cosmos_serial_write(" capture=0x");__cosmos_serial_write_hex_u64(managed_capture);
        __cosmos_serial_write(" phase=0x");__cosmos_serial_write_hex_u64(phase);
        __cosmos_serial_write(" rip=0x");__cosmos_serial_write_hex_u64(frame->rip);
        __cosmos_serial_write(" rsp=0x");__cosmos_serial_write_hex_u64(frame->rsp);
        __cosmos_serial_write(" flags=0x");__cosmos_serial_write_hex_u64(frame->flags);
        __cosmos_serial_write(" cs=0x");__cosmos_serial_write_hex_u64(frame->cs);
        __cosmos_serial_write(" ss=0x");__cosmos_serial_write_hex_u64(frame->ss);
        __cosmos_serial_write(" trap=0x");__cosmos_serial_write_hex_u64(managed->trap_return);
        __cosmos_serial_write(" vector=0x");__cosmos_serial_write_hex_u64(irq->vector);
        __cosmos_serial_write("\n");
    }
    if(result>=30u && result<=36u){
        __cosmos_serial_write("[CABI PREFLIGHT] reason=0x");__cosmos_serial_write_hex_u64(result);
        __cosmos_serial_write(" cpu=0x");__cosmos_serial_write_hex_u64(cpu);
        __cosmos_serial_write(" cs=0x");__cosmos_serial_write_hex_u64(cs);
        __cosmos_serial_write(" ss=0x");__cosmos_serial_write_hex_u64(ss);
        __cosmos_serial_write(" tr=0x");__cosmos_serial_write_hex_u64(tr);
        __cosmos_serial_write(" gd.limit=0x");__cosmos_serial_write_hex_u64(gd.limit);
        __cosmos_serial_write(" id.limit=0x");__cosmos_serial_write_hex_u64(id.limit);
        __cosmos_serial_write(" highStack=0x");__cosmos_serial_write_hex_u64((uint64_t)high(kernel_rsp));
        __cosmos_serial_write("\n");
    }
    if(result>=37u && result<=43u){
        __cosmos_serial_write("[CABI PAGING] reason=0x");__cosmos_serial_write_hex_u64(result);
        __cosmos_serial_write(" kernel128=0x");__cosmos_serial_write_hex_u64(kernel_slot128);
        __cosmos_serial_write(" kernel255=0x");__cosmos_serial_write_hex_u64(kernel_slot255);
        __cosmos_serial_write(" user128=0x");__cosmos_serial_write_hex_u64(user_slot128);
        __cosmos_serial_write(" user255=0x");__cosmos_serial_write_hex_u64(user_slot255);
        __cosmos_serial_write("\n");
    }
    return result;
}
uint32_t cabi_probe_hardware(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase)
{
    return probe_hardware(root,workspace,frame,phase,0,0,0);
}
uint32_t cabi_probe_hardware_irq(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase,cabi_irq_continuation *irq)
{
    if(!irq || phase>=3)return 20;
    return probe_hardware(root,workspace,frame,phase,irq,0,0);
}
/* Privileged caller must have admitted and pinned the approved Shell image. */
uint32_t cabi_probe_hardware_shell(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase,cabi_irq_continuation *irq)
{
    if(!irq)return 20;
    return probe_hardware(root,workspace,frame,phase,irq,1,0);
}
/* Privileged caller has verified a build-approved digest, validated the ELF,
 * and pinned every owned mapping. Do not expose this entry to user mode. */
uint32_t cabi_probe_hardware_managed(uint64_t root,uint64_t workspace,cabi_x64_frame *frame,unsigned phase,
    cabi_irq_continuation *irq,const cabi_managed_execution *image)
{
    if(!irq || !image)return 20;
    return probe_hardware(root,workspace,frame,phase,irq,1,image);
}
#endif
