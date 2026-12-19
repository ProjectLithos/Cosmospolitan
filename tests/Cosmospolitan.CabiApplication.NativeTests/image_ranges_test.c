/* BSD-3-Clause. Exercise the process-local mapped header reader, not admission. */
#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "image_layout.h"
static void put(uint8_t *p, uint64_t v, unsigned n) {
    for (unsigned i=0;i<n;++i) { p[i]=(uint8_t)v; v>>=8; }
}
static void load(uint8_t *p,uint32_t flags,uint64_t offset,uint64_t addr,uint64_t file,uint64_t mem) {
    put(p,1,4); put(p+4,flags,4); put(p+8,offset,8); put(p+16,addr,8);
    put(p+32,file,8); put(p+40,mem,8); put(p+48,4096,8);
}
int main(void) {
    uint8_t h[4096]={0};
    const uint64_t base=UINT64_C(0x400000000000);
    put(h,0x464c457f,4); h[4]=2; h[5]=1; h[6]=1;
    put(h+16,2,2); put(h+18,62,2); put(h+20,1,4); put(h+24,base+4096,8);
    put(h+32,64,8); put(h+52,64,2); put(h+54,56,2); put(h+56,3,2);
    load(h+64,4,0,base,232,232); load(h+120,5,4096,base+4096,64,64);
    load(h+176,6,8192,base+8192,64,8192);
    cabi_runtime_range ranges[3];
    assert(cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_X64,ranges,3)==3);
    assert(cabi_runtime_range_contains(ranges,3,base,64,CABI_RUNTIME_IMAGE_R));
    assert(!cabi_runtime_range_contains(ranges,3,base,4096,CABI_RUNTIME_IMAGE_R));
    assert(!cabi_runtime_range_contains(ranges,3,base+4096,1,CABI_RUNTIME_IMAGE_W));
    assert(cabi_runtime_range_contains(ranges,3,base+8192+8191,1,CABI_RUNTIME_IMAGE_W));
    assert(!cabi_runtime_range_contains(ranges,3,UINT64_MAX,2,CABI_RUNTIME_IMAGE_R));
    assert(!cabi_runtime_decode_ranges(h,231,CABI_ARCH_X64,ranges,3));
    assert(!cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_ARM64,ranges,3));
    assert(!cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_X64,ranges,2));
    put(h+124,7,4); assert(!cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_X64,ranges,3)); put(h+124,5,4);
    put(h+192,base+4096,8); assert(!cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_X64,ranges,3)); put(h+192,base+8192,8);
    put(h+96,231,8); assert(!cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_X64,ranges,3)); put(h+96,232,8);
    put(h+24,base,8); assert(!cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_X64,ranges,3)); put(h+24,base+4096,8);
    put(h+192,UINT64_MAX-100,8); assert(!cabi_runtime_decode_ranges(h,sizeof h,CABI_ARCH_X64,ranges,3));
    assert(ranges[2].start==base+8192); /* failures do not publish partial ranges */
    puts("PASS: runtime image ranges, access, overflow and fail-closed parsing");
    return 0;
}
