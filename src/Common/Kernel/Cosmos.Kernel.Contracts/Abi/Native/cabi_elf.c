/* Cosmospolitan CABI static executable loader, BSD-3-Clause. */
#include "cabi_elf.h"
static uint16_t u16(const uint8_t *p) { return (uint16_t)(p[0] | ((uint16_t)p[1]<<8)); }
static uint32_t u32(const uint8_t *p) { return (uint32_t)u16(p) | ((uint32_t)u16(p+2)<<16); }
static uint64_t u64(const uint8_t *p) { return (uint64_t)u32(p) | ((uint64_t)u32(p+4)<<32); }
static int inside(uint64_t at, uint64_t n, uint64_t limit) { return at<=limit && n<=limit-at; }
static int power2(uint64_t n) { return n && !(n&(n-1)); }
static int same(const uint8_t *p, const char *s, size_t n) {
    for(size_t i=0;i<n;i++) if(p[i]!=(uint8_t)s[i]) return 0;
    return 1;
}
static int64_t notes(const uint8_t *p, uint64_t n, const cabi_elf_policy *policy,
    unsigned *seen, uint64_t *features) {
    while(n) {
        if(n<12) return CABI_STATUS_INVALID_EXECUTABLE;
        uint64_t name=u32(p), desc=u32(p+4); uint32_t type=u32(p+8);
        uint64_t name_pad=(name+3)&~UINT64_C(3), desc_pad=(desc+3)&~UINT64_C(3);
        uint64_t record=12+name_pad+desc_pad;
        if(record>n) return CABI_STATUS_INVALID_EXECUTABLE;
        if(name==14 && same(p+12,"Cosmospolitan",14)) {
            if(type!=1 || desc!=24 || *seen) return CABI_STATUS_INVALID_EXECUTABLE;
            const uint8_t *d=p+12+name_pad;
            if(u32(d)!=24 || u32(d+20)) return CABI_STATUS_INVALID_EXECUTABLE;
            if(u16(d+4)!=CABI_MAJOR || u16(d+6)>CABI_MINOR || u32(d+16)!=0 ||
                (u64(d+8)&~policy->available_features)) return CABI_STATUS_ABI_MISMATCH;
            *seen=1; *features=u64(d+8);
        }
        p+=record; n-=record;
    }
    return CABI_STATUS_OK;
}
int64_t cabi_elf_validate(const uint8_t *image,size_t size,const cabi_elf_policy *p,cabi_elf_plan *out) {
    if(!image || !p || !out || p->page_shift<12 || p->page_shift>16 ||
        p->user_min>=p->user_end || !p->max_image_bytes ||
        (p->architecture!=CABI_ARCH_X64 && p->architecture!=CABI_ARCH_ARM64)) return CABI_STATUS_INVALID_ARGUMENT;
    const uint64_t page=UINT64_C(1)<<p->page_shift, mask=page-1;
    if(p->user_min<page || (p->user_min&mask) || (p->user_end&mask) ||
        (p->architecture==CABI_ARCH_X64 && p->user_end>UINT64_C(0x800000000000))) return CABI_STATUS_INVALID_ARGUMENT;
    if(size<64 || !same(image,"\177ELF",4) || image[4]!=2 || image[5]!=1 || image[6]!=1 ||
        image[7]!=0 || image[8]!=0 || u16(image+16)!=2 || u32(image+20)!=1 ||
        u16(image+52)!=64 || u16(image+54)!=56 || u32(image+48)!=0) return CABI_STATUS_INVALID_EXECUTABLE;
    if(u16(image+18)!=(p->architecture==CABI_ARCH_X64?62:183)) return CABI_STATUS_ABI_MISMATCH;
    uint64_t phoff=u64(image+32); unsigned phnum=u16(image+56), seen=0; int entry_ok=0;
    if(phoff<64 || !phnum || phnum>CABI_ELF_MAX_PHDR || !inside(phoff,(uint64_t)phnum*56,size)) return CABI_STATUS_INVALID_EXECUTABLE;
    cabi_elf_plan plan={0}; plan.entry=u64(image+24);
    for(unsigned i=0;i<phnum;i++) {
        const uint8_t *h=image+phoff+(uint64_t)i*56;
        uint32_t type=u32(h), flags=u32(h+4);
        uint64_t off=u64(h+8), addr=u64(h+16), filesz=u64(h+32), memsz=u64(h+40), align=u64(h+48);
        switch(type) {
        case 0: continue; /* PT_NULL */
        case 4: { /* PT_NOTE */
            if(!inside(off,filesz,size)) return CABI_STATUS_INVALID_EXECUTABLE;
            int64_t s=notes(image+off,filesz,p,&seen,&plan.required_features);
            if(s) return s;
            continue;
        }
        case 6: /* PT_PHDR, informative */
        case 0x6474e550u: /* PT_GNU_EH_FRAME, informative */
        case 0x6474e552u: /* PT_GNU_RELRO, already-final permissions not supported if nonempty */
            if(type==0x6474e552u && memsz) return CABI_STATUS_NOT_SUPPORTED;
            if(!inside(off,filesz,size)) return CABI_STATUS_INVALID_EXECUTABLE;
            continue;
        case 0x6474e551u: /* PT_GNU_STACK */
            if(flags!= (CABI_ELF_R|CABI_ELF_W) || filesz || memsz) return CABI_STATUS_INVALID_EXECUTABLE;
            continue;
        case 1: break; /* PT_LOAD */
        default: return CABI_STATUS_NOT_SUPPORTED; /* dynamic, TLS, interpreter, unknown */
        }
        if(!memsz || filesz>memsz || !inside(off,filesz,size) || !(flags&CABI_ELF_R) ||
            (flags&~7u) || ((flags&(CABI_ELF_W|CABI_ELF_X))==(CABI_ELF_W|CABI_ELF_X)) ||
            (align>1 && (!power2(align) || ((addr^off)&(align-1)))) || ((addr^off)&mask) ||
            addr<p->user_min || !inside(addr,memsz,p->user_end)) return CABI_STATUS_INVALID_EXECUTABLE;
        if(plan.count==CABI_ELF_MAX_LOAD) return CABI_STATUS_RESOURCE_LIMIT;
        uint64_t end=addr+memsz, start=addr&~mask;
        if(end>UINT64_MAX-mask) return CABI_STATUS_INVALID_EXECUTABLE;
        uint64_t page_end=(end+mask)&~mask, bytes=page_end-start;
        if(start<p->user_min || page_end>p->user_end || bytes>SIZE_MAX ||
            bytes>p->max_image_bytes-plan.mapped_bytes) return CABI_STATUS_RESOURCE_LIMIT;
        for(unsigned j=0;j<plan.count;j++) {
            const cabi_elf_segment *s=&plan.segments[j];
            if(start<s->page_start+s->page_bytes && s->page_start<page_end) return CABI_STATUS_INVALID_EXECUTABLE;
        }
        plan.segments[plan.count++]=(cabi_elf_segment){addr,off,filesz,memsz,start,bytes,flags};
        plan.mapped_bytes+=bytes;
        /* Entry must be in actual executable file bytes, not BSS or page padding. */
        if((flags&CABI_ELF_X) && plan.entry>=addr && plan.entry-addr<filesz) entry_ok=1;
    }
    if(!seen) return CABI_STATUS_ABI_MISMATCH;
    if(!plan.count || !entry_ok || (p->architecture==CABI_ARCH_ARM64 && (plan.entry&3u))) return CABI_STATUS_INVALID_EXECUTABLE;
    *out=plan;
    return CABI_STATUS_OK;
}
int64_t cabi_elf_load(const uint8_t *image,size_t size,const cabi_elf_policy *p,const cabi_elf_backend *b) {
    if(!b || !b->begin || !b->map || !b->protect || !b->commit || !b->rollback) return CABI_STATUS_INVALID_ARGUMENT;
    cabi_elf_plan plan;
    int64_t status=cabi_elf_validate(image,size,p,&plan);
    if(status) return status;
    status=b->begin(b->context);
    if(status) { b->rollback(b->context); return status; }
    for(unsigned i=0;i<plan.count;i++) {
        const cabi_elf_segment *s=&plan.segments[i]; uint8_t *alias=NULL;
        status=b->map(b->context,s->page_start,(size_t)s->page_bytes,&alias);
        if(status || !alias) { if(!status) status=CABI_STATUS_IO_ERROR; goto fail; }
        for(size_t j=0;j<(size_t)s->page_bytes;j++) alias[j]=0;
        size_t delta=(size_t)(s->address-s->page_start);
        for(size_t j=0;j<(size_t)s->file_bytes;j++) alias[delta+j]=image[s->file_offset+j];
        status=b->protect(b->context,s->page_start,(size_t)s->page_bytes,s->flags);
        if(status) goto fail;
    }
    status=b->commit(b->context,&plan);
    if(!status) return CABI_STATUS_OK;
fail:
    b->rollback(b->context);
    return status;
}
