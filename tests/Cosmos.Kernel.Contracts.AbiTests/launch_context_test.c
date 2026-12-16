/* BSD-3-Clause. Host-only checks, no privileged instructions executed. */
#include "cabi_x64_launch.h"
#include <assert.h>
#include <stdio.h>
int main(void)
{
    uint64_t a[CABI_LAUNCH_WORDS];
    for (size_t i=0;i<CABI_LAUNCH_WORDS;i++) a[i]=UINT64_MAX;
    assert(!cabi_x64_initial_context(0,0x9000,0xa000,a,CABI_LAUNCH_WORDS));
    assert(!cabi_x64_initial_context(0x400000,0x9001,0xa000,a,CABI_LAUNCH_WORDS));
    assert(!cabi_x64_initial_context(0x400000,0x9000,0xa001,a,CABI_LAUNCH_WORDS));
    assert(!cabi_x64_initial_context(0x400000,0x9000,0xa000,a,CABI_LAUNCH_WORDS-1));
    assert(!cabi_x64_initial_context(0xffff800000000000ULL,0x9000,0xa000,a,CABI_LAUNCH_WORDS));
    assert(!cabi_x64_initial_context(0x400000,0x800000000000ULL,0xa000,a,CABI_LAUNCH_WORDS));
    assert(!cabi_x64_initial_context(0x400000,0x9000,0x800000000000ULL,a,CABI_LAUNCH_WORDS));
    for (size_t i=0;i<CABI_LAUNCH_WORDS;i++) assert(a[i]==UINT64_MAX);
    assert(cabi_x64_initial_context(0x400000,0x9000,0xa000,a,CABI_LAUNCH_WORDS));
    for(size_t i=0;i<CABI_LAUNCH_WORDS;i++) {
        uint64_t expected=i==CABI_LAUNCH_RDI?0xa000:i==CABI_LAUNCH_RSP?0x9000:
            i==CABI_LAUNCH_RIP?0x400000:i==CABI_LAUNCH_RFLAGS?0x202:0;
        assert(a[i]==expected);
    }
    puts("CABI initial register context: PASS");
}
