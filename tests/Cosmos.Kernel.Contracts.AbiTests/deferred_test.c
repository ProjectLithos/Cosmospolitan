#include <assert.h>
#include <stdio.h>
#include "cabi_x64_deferred.h"
#include "cabi_numbers.h"
int main(void)
{
    cabi_x64_deferred d={0};
    cabi_x64_frame f={.rip=0x400000,.rsp=0x700000,.cs=0x2b,.ss=0x23,
        .flags=UINT64_MAX,.rax=CABI_CALL_CONSOLE_WRITE,.rdi=1,.rsi=2,
        .rdx=3,.r10=4,.r8=5,.r9=6,.rbx=0x1234};
    uint64_t req[8]; cabi_x64_frame back={0};
    assert(!cabi_deferred_capture(&d,0,&f,0x2b,0x23));
    assert(!cabi_deferred_capture(&d,7,&f,0x1b,0x13));
    assert(cabi_deferred_capture(&d,7,&f,0x2b,0x23));
    assert(!cabi_deferred_capture(&d,7,&f,0x2b,0x23));
    assert(!cabi_deferred_claim(&d,8,req,8));
    assert(cabi_deferred_claim(&d,7,req,8));
    assert(req[0]==1 && req[1]==CABI_CALL_CONSOLE_WRITE);
    for(unsigned i=0;i<6;i++) assert(req[i+2]==i+1);
    assert(!cabi_deferred_complete(&d,7,2,0,0));
    assert(!cabi_deferred_complete(&d,8,1,0,0));
    assert(!cabi_deferred_complete(&d,7,1,1,0));
    assert(!cabi_deferred_complete(&d,7,1,0,1));
    assert(cabi_deferred_complete(&d,7,1,CABI_STATUS_BAD_HANDLE,0));
    assert(!cabi_deferred_resume(&d,8,1,&back,0x2b,0x23));
    assert(cabi_deferred_resume(&d,7,1,&back,0x2b,0x23));
    assert((int64_t)back.rax==CABI_STATUS_BAD_HANDLE && back.rbx==0x1234 &&
        back.flags==(CABI_X64_ARITH_FLAGS|CABI_X64_RETURN_FLAGS));
    assert(!cabi_deferred_resume(&d,7,1,&back,0x2b,0x23));
    assert(cabi_deferred_capture(&d,7,&f,0x2b,0x23));
    assert(cabi_deferred_claim(&d,7,req,8) && req[0]==2);
    assert(cabi_deferred_cancel(&d,7) && d.phase==CABI_DEFER_CANCEL_PENDING);
    assert(!cabi_deferred_resume(&d,7,2,&back,0x2b,0x23));
    assert(cabi_deferred_complete(&d,7,2,0,0) && d.phase==CABI_DEFER_TERMINAL);
    assert(!cabi_deferred_capture(&d,7,&f,0x2b,0x23));
    d=(cabi_x64_deferred){0};
    f.rax=CABI_CALL_PROCESS_EXIT; f.rdi=(uint64_t)(int64_t)-42;
    f.rsi=f.rdx=f.r10=f.r8=f.r9=0;
    assert(cabi_deferred_capture(&d,9,&f,0x2b,0x23));
    assert(cabi_deferred_claim(&d,9,req,8));
    assert(!cabi_deferred_complete(&d,9,1,0,0));
    assert(cabi_deferred_complete(&d,9,1,0,1));
    assert(d.phase==CABI_DEFER_TERMINAL && (int64_t)d.exit_code==-42);
    assert(!cabi_deferred_resume(&d,9,1,&back,0x2b,0x23));
    puts("CABI deferred syscall handoff PASS");
}
