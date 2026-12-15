#include "../../src/Common/Kernel/Cosmos.Kernel/Bootstrap/x64_user_entry.h"
#include <assert.h>
#include <string.h>
#include <stdio.h>
int main(void)
{
    static uint64_t g[8192];
    uint8_t t[104]={0};
    struct cosmos_entry_selectors s={0};
    struct cosmos_return_frame f={0};
    const uint64_t top=UINT64_C(0xffff900000010000);
    g[1]=42;
    t[36]=99;
    assert(!cosmos_prepare_entry(g,6,15,t,104,top,&s));
    t[102]=104;
    assert(!cosmos_prepare_entry(g,5,15,t,104,top,&s));
    assert(!cosmos_prepare_entry(g,6,14,t,104,top,&s));
    assert(!cosmos_prepare_entry(g,6,15,t,103,top,&s));
    assert(!cosmos_prepare_entry(g,6,15,t,104,top+1,&s));
    assert(!cosmos_prepare_entry(g,6,15,t,104,4096,&s));
    assert(!cosmos_prepare_entry(g,8192,65511,t,104,top,&s));
    assert(!s.cs && !g[2] && !t[11]);
    for (unsigned n=2;n<=8188;n++) {
        assert(cosmos_prepare_entry(g,8192,(uint16_t)(8*n-1),t,104,top,&s));
        assert(g[1]==42 && t[36]==99 && !memcmp(t+4,&top,8));
        assert(s.ss==8*n+3 && s.cs==8*n+11 && s.tr==8*n+16);
        assert(s.limit==8*n+31);
        assert((g[n]>>40)==0xcff3 && (g[n+1]>>40)==0xaffb);
        uint64_t d=g[n+2];
        assert((d&65535)==103 && ((d>>40)&65535)==0x89);
        assert((((d>>16)&0xffffff)|((d>>32)&0xff000000)|(g[n+3]<<32))==(uintptr_t)t);
        assert(cosmos_initial_frame(&f,&s,4096,8192));
        assert(f.cs==s.cs && f.ss==s.ss && f.flags==0x202 && f.rip==4096 && f.rsp==8192);
    }
    assert(!cosmos_initial_frame(&f,&s,0,8192));
    assert(!cosmos_initial_frame(&f,&s,top,8192));
    assert(!cosmos_initial_frame(&f,&s,4096,top));
    assert(!cosmos_initial_frame(&f,&s,4096,8193));
    s.cs=8;
    assert(!cosmos_initial_frame(&f,&s,4096,8192));
    assert(f.cs!=8);
    puts("PASS: 8187 GDT sizes and invalid input checks");
}
