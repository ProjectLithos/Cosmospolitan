/* Host-only regression for asynchronous managed frame validation. BSD-3-Clause. */
#include "cabi_x64_probe.h"
#include <assert.h>
#include <stdio.h>
int main(void)
{
    const cabi_managed_execution image={CABI_PROBE_BASE,CABI_PROBE_BASE+0x200,CABI_PROBE_BASE+0x1000};
    cabi_irq_continuation irq={0};
    cabi_x64_frame f={0};
    f.rip=image.entry; f.rsp=CABI_PROBE_STACK; f.rdi=CABI_PROBE_START; f.flags=0x202;
    assert(cabi_managed_frame_status(&f,&irq,0,0,&image)==0);
    f.rip=image.trap_return; f.rsp-=16; f.cs=27; f.ss=19;
    assert(cabi_managed_frame_status(&f,&irq,0,1,&image)==0);
    f.flags|=UINT64_C(0x400);
    assert(cabi_managed_frame_status(&f,&irq,0,1,&image)==7);
    irq.vector=239; irq.phase=0; f.rip=image.entry+16;
    assert(cabi_managed_frame_status(&f,&irq,0,0,&image)==0);
    /* Reproduce the actual 0.2.69 serial capture. */
    irq.vector=0x20; irq.phase=1; f.flags=0x10202; f.cs=0x63; f.ss=0x5b;
    assert(cabi_managed_frame_status(&f,&irq,1,0,&image)==0);
    f.flags=0x10602;
    assert(cabi_managed_frame_status(&f,&irq,1,0,&image)==0);
    irq.vector=0; f.rip=image.trap_return;
    assert(cabi_managed_frame_status(&f,&irq,1,1,&image)==7);
    irq.vector=239; irq.phase=0; f.rip=image.entry+16; f.cs=27; f.ss=19;
    for(unsigned i=0;i<64;i++) {
        uint64_t bit=UINT64_C(1)<<i;
        if(bit&(CABI_X64_ARITH_FLAGS|CABI_X64_RETURN_FLAGS|CABI_MANAGED_IRQ_FLAGS)) continue;
        f.flags=0x602|bit; assert(cabi_managed_frame_status(&f,&irq,0,0,&image)==7);
    }
    f.flags=0x602; assert(cabi_managed_frame_status(&f,&irq,1,0,&image)==8);
    f.rip=image.image_end; assert(cabi_managed_frame_status(&f,&irq,0,0,&image)==3);
    f.rip=image.entry; f.rsp=CABI_PROBE_STACK-65537;
    assert(cabi_managed_frame_status(&f,&irq,0,0,&image)==4);
    f.rsp=CABI_PROBE_STACK-8; f.cs=8; assert(cabi_managed_frame_status(&f,&irq,0,0,&image)==6);
    f.cs=27; f.flags=0x202; irq.vector=0;
    assert(cabi_managed_frame_status(&f,&irq,0,1,&image)==9);
    puts("PASS: managed IRQ direction/resume flags and strict syscall/frame rejection (host only)");
    return 0;
}
