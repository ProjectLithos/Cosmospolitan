/* BSD-3-Clause. Deferred, single-owner syscall state transition engine. */
#include "cabi_x64_deferred.h"
#if defined(__x86_64__)
/* Private binding to CABI_CALL_PROCESS_EXIT; host test checks registry. */
#define PROCESS_EXIT UINT64_C(0x0100)
static int user_address(uint64_t address)
{
    return address>=CABI_X64_USER_MIN && address<CABI_X64_USER_END;
}
static int frame_valid(const cabi_x64_frame *f,uint64_t cs,uint64_t ss)
{
    return f && ss>=11 && ss<=UINT16_MAX && cs<=UINT16_MAX &&
        (ss&7u)==3 && cs==ss+8 && f->cs==cs && f->ss==ss &&
        user_address(f->rip) && user_address(f->rsp);
}
/* Byte copy avoids relying on a host libc or using a caller's user stack. */
static void frame_copy(cabi_x64_frame *dst,const cabi_x64_frame *src)
{
    volatile unsigned char *d=(volatile unsigned char *)dst;
    const volatile unsigned char *r=(const volatile unsigned char *)src;
    for(size_t i=0;i<sizeof(*dst);++i) d[i]=r[i];
}
static int owns(const cabi_x64_deferred *s,uint64_t owner)
{
    return s && owner && s->owner==owner;
}
int cabi_deferred_capture(cabi_x64_deferred *s,uint64_t owner,
    const cabi_x64_frame *f,uint64_t cs,uint64_t ss)
{
    if(!s || !owner || (s->owner && s->owner!=owner) ||
       s->phase!=CABI_DEFER_IDLE || s->ticket==UINT64_MAX || !frame_valid(f,cs,ss)) return 0;
    frame_copy(&s->frame,f);
    s->frame.flags=(f->flags&CABI_X64_ARITH_FLAGS)|CABI_X64_RETURN_FLAGS;
    s->owner=owner;
    ++s->ticket;
    s->phase=CABI_DEFER_PENDING;
    return 1;
}
int cabi_deferred_claim(cabi_x64_deferred *s,uint64_t owner,uint64_t *request,size_t count)
{
    if(!owns(s,owner) || s->phase!=CABI_DEFER_PENDING || !request || count!=8) return 0;
    const cabi_x64_frame *f=&s->frame;
    request[0]=s->ticket; request[1]=f->rax; request[2]=f->rdi;
    request[3]=f->rsi; request[4]=f->rdx; request[5]=f->r10;
    request[6]=f->r8; request[7]=f->r9;
    s->phase=CABI_DEFER_CLAIMED;
    return 1;
}
int cabi_deferred_complete(cabi_x64_deferred *s,uint64_t owner,uint64_t ticket,
    int64_t status,int exit_requested)
{
    if(!owns(s,owner) || s->ticket!=ticket || !ticket || status>0 ||
       (exit_requested!=0 && exit_requested!=1)) return 0;
    if(s->phase==CABI_DEFER_CANCEL_PENDING){s->phase=CABI_DEFER_TERMINAL;return 1;}
    if(s->phase!=CABI_DEFER_CLAIMED) return 0;
    const cabi_x64_frame *f=&s->frame;
    if(exit_requested){
        int32_t code=(int32_t)(uint32_t)f->rdi;
        if(status || f->rax!=PROCESS_EXIT || f->rdi!=(uint64_t)(int64_t)code ||
           f->rsi || f->rdx || f->r10 || f->r8 || f->r9) return 0;
        s->exit_code=(uint64_t)(int64_t)code;
        s->phase=CABI_DEFER_TERMINAL;
        return 1;
    }
    /* A successful exit may never publish a resumable frame. */
    if(f->rax==PROCESS_EXIT && status==0) return 0;
    s->frame.rax=(uint64_t)status;
    s->phase=CABI_DEFER_READY;
    return 1;
}
int cabi_deferred_cancel(cabi_x64_deferred *s,uint64_t owner)
{
    if(!owns(s,owner)) return 0;
    if(s->phase==CABI_DEFER_CLAIMED) s->phase=CABI_DEFER_CANCEL_PENDING;
    else if(s->phase==CABI_DEFER_PENDING || s->phase==CABI_DEFER_READY ||
            s->phase==CABI_DEFER_IDLE) s->phase=CABI_DEFER_TERMINAL;
    else return 0;
    return 1;
}
int cabi_deferred_resume(cabi_x64_deferred *s,uint64_t owner,uint64_t ticket,
    cabi_x64_frame *f,uint64_t cs,uint64_t ss)
{
    if(!owns(s,owner) || !ticket || s->ticket!=ticket || s->phase!=CABI_DEFER_READY ||
       !f || !frame_valid(&s->frame,cs,ss)) return 0;
    frame_copy(f,&s->frame);
    s->phase=CABI_DEFER_IDLE;
    return 1;
}
#endif
