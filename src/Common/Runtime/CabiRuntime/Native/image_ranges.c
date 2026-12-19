/* BSD-3-Clause. Decode the mapped ELF64 program headers into the runtime's
 * shared image-map representation. No allocations and no OS dependencies. */
#include "image_layout.h"
static uint16_t u16(const uint8_t *p) { return (uint16_t)(p[0]|((uint16_t)p[1]<<8)); }
static uint32_t u32(const uint8_t *p) { return (uint32_t)u16(p)|((uint32_t)u16(p+2)<<16); }
static uint64_t u64(const uint8_t *p) { return (uint64_t)u32(p)|((uint64_t)u32(p+4)<<32); }
static int valid(uint64_t start,uint64_t bytes) { return start && bytes && bytes<=UINT64_MAX-start; }
int cabi_runtime_range_contains(const cabi_runtime_range *r,uint32_t count,uint64_t at,uint64_t bytes,uint32_t access) {
    if (!r || !count || count>CABI_RUNTIME_MAX_RANGES || !valid(at,bytes) || !access || (access&~7u)) return 0;
    for (uint32_t i=0;i<count;++i) {
        if (valid(r[i].start,r[i].bytes) && (r[i].access&access)==access && at>=r[i].start &&
            bytes<=r[i].bytes && at-r[i].start<=r[i].bytes-bytes) return 1;
    }
    return 0;
}
uint32_t cabi_runtime_decode_ranges(const void *header,size_t bytes,uint32_t arch,cabi_runtime_range *out,uint32_t capacity) {
    if (!header || !out || bytes<64 || !capacity || capacity>CABI_RUNTIME_MAX_RANGES) return 0;
    const uint8_t *h=header;
    const uint16_t machine=arch==CABI_ARCH_X64?62:arch==CABI_ARCH_ARM64?183:0;
    if (!machine || u32(h)!=UINT32_C(0x464c457f) || h[4]!=2 || h[5]!=1 || h[6]!=1 ||
        u16(h+16)!=2 || u16(h+18)!=machine || u32(h+20)!=1 || u16(h+52)!=64 || u16(h+54)!=56) return 0;
    const uint64_t offset=u64(h+32);
    const uint16_t phnum=u16(h+56);
    if (!phnum || phnum>128 || offset<64 || offset>bytes || (uint64_t)phnum*56>bytes-offset) return 0;
    cabi_runtime_range pending[CABI_RUNTIME_MAX_RANGES];
    uint32_t count=0;
    int header_load=0;
    for (uint32_t i=0;i<phnum;++i) {
        const uint8_t *p=h+offset+i*56u;
        if (u32(p)!=1) continue; /* PT_LOAD */
        uint32_t flags=u32(p+4);
        uint64_t address=u64(p+16), file_bytes=u64(p+32), mem_bytes=u64(p+40);
        if (count==capacity || !valid(address,mem_bytes) || file_bytes>mem_bytes || !(flags&4u) ||
            (flags&~7u) || (flags&3u)==3u) return 0;
        uint64_t access=CABI_RUNTIME_IMAGE_R | ((flags&2u)?CABI_RUNTIME_IMAGE_W:0u) |
            ((flags&1u)?CABI_RUNTIME_IMAGE_X:0u);
        for (uint32_t j=0;j<count;++j) {
            if (address<pending[j].start+pending[j].bytes && pending[j].start<address+mem_bytes) return 0;
        }
        if (u64(p+8)==0 && file_bytes>=offset+(uint64_t)phnum*56) header_load=1;
        pending[count++]=(cabi_runtime_range){address,mem_bytes,access};
    }
    if (!header_load || !count || !cabi_runtime_range_contains(pending,count,u64(h+24),1,CABI_RUNTIME_IMAGE_X)) return 0;
    for (uint32_t i=0;i<count;++i) out[i]=pending[i];
    return count;
}
