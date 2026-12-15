#pragma once
#include <stdint.h>

/* File data is supplied only in worker context. A miss exits through the
 * original trap stack, then the worker restarts the side-effect-free load. */
struct vm128 {
    uint64_t address, entry;
    unsigned mode, slot, observed;
    uint64_t second;
};

static __attribute__((target("general-regs-only"),noinline))
int vm128_fault(struct vm128 *f,uint64_t *table,uint64_t address,uint64_t error)
{
    if(f->mode==17){
        if(error!=4) return 0;
        unsigned side;
        if(address==f->address) side=0;
        else if(address==f->address+4) side=1;
        else return 0;
        if((f->observed&(1u<<side)) || table[f->slot+side]) return 0;
        table[f->slot+side]=side?f->second:f->entry;
        f->observed|=1u<<side;
        return 1;
    }
    if(address!=f->address) return 0;
    if(f->mode==16 && f->observed==3 && error==7 &&
       table[f->slot]==((f->entry&~2ULL)|32ULL)){
        table[f->slot]=f->entry|32ULL;
        f->observed=4;
        return 1;
    }
    if(f->observed) return 0;
    uint64_t entry=table[f->slot];
    /* A prepared, pinned frame can be installed without allocating or
     * doing I/O here. Retry the original load. A write must subsequently
     * fault on that exact read-only leaf before it can be upgraded. */
    if(f->mode==15 || f->mode==16){
        uint64_t ro=f->entry&~2ULL;
        if(error!=4 || entry || !ro) return 0;
        table[f->slot]=ro;
        f->observed=3;
        return 1;
    }
    if(f->mode==11 && error==4 && !entry) f->observed=1;
    if(f->mode==14 && error==7 && (entry&~32ULL)==f->entry && !(entry&2)) f->observed=2;
    return 0;
}

static inline int vm128_prepare(struct vm128 *f,uint64_t *table,uint8_t *code,
    uint64_t base,uint64_t frame,unsigned mode,unsigned page,unsigned bytes)
{
    if(page>=509 || !bytes || bytes>4096 || mode<11 || mode>16 ||
       ((mode==11)!=(frame==0)) || (frame&~0x000ffffffffff000ULL) ||
       table[3+page]) return 0;
    f->mode=mode;
    f->slot=3+page;
    f->address=base+4096ULL*f->slot;
    f->entry=frame?(frame|(1ULL<<63)|((mode==13 || mode==16)?7ULL:5ULL)):0;
    f->observed=0;
    if(mode<15) table[f->slot]=f->entry;
    /* movabs r10,address; mov al,[r10]. A missing page stops here.
     * A writable view changes the first and last valid bytes only. */
    code[0]=0x49; code[1]=0xba;
    for(unsigned i=0;i<8;i++) code[2+i]=(uint8_t)(f->address>>(8*i));
    code[10]=0x41; code[11]=0x8a; code[12]=0x02;
    unsigned at=13;
    if(mode>=13 && mode!=15){
        code[at++]=0x34; code[at++]=0x5a;
        code[at++]=0x41; code[at++]=0x88; code[at++]=0x02;
        code[at++]=0x41; code[at++]=0x80; code[at++]=0xb2;
        for(unsigned i=0;i<4;i++) code[at++]=(uint8_t)((bytes-1)>>(8*i));
        code[at++]=0xa5;
    }
    code[at++]=0xcd; code[at++]=0x81; code[at++]=0x0f; code[at]=0x0b;
    return 1;
}

/* The old CR3 is restored before detaching the leaf. Require the CPU's
 * dirty bit for writeback. Unexpected dirty bits are errors, never consent. */
static inline unsigned vm128_finish(struct vm128 *f,volatile uint64_t *table,unsigned status)
{
    uint64_t entry=table[f->slot];
    table[f->slot]=0;
    if(status!=1 || table[1] || (entry&~0x60ULL)!=f->entry) return 165;
    if(f->mode==11) return f->observed==1 && !entry?161:166;
    if(!(entry&32)) return 167;
    if(f->mode==14) return f->observed==2 && !(entry&64)?164:168;
    if(f->mode==15) return f->observed==3 && !(entry&64)?1650:169;
    if(f->mode==16) return f->observed==4 && (entry&64)?1660:169;
    if(f->observed || ((entry&64)!=0)!=(f->mode==13)) return 169;
    return (entry&64)?163:162;
}


/* An unaligned 64-bit load and store across two separately leased frames.
 * Both mappings start absent. The register survives both trap returns. */
static inline int vm131_prepare(struct vm128 *f,uint64_t *table,uint8_t *code,
    uint64_t base,uint64_t left,uint64_t right)
{
    if(!left || !right || left==right || ((left|right)&~0x000ffffffffff000ULL) ||
       table[3] || table[4]) return 0;
    f->mode=17;
    f->slot=3;
    f->observed=0;
    f->address=base+4*4096-4;
    f->entry=left|(1ULL<<63)|7;
    f->second=right|(1ULL<<63)|7;
    code[0]=0x49; code[1]=0xba;
    for(unsigned i=0;i<8;i++) code[2+i]=(uint8_t)(f->address>>(8*i));
    code[10]=0x49; code[11]=0x8b; code[12]=0x02;
    code[13]=0x48; code[14]=0xf7; code[15]=0xd0;
    code[16]=0x49; code[17]=0x89; code[18]=0x02;
    code[19]=0xcd; code[20]=0x81; code[21]=0x0f; code[22]=0x0b;
    return 1;
}

static inline unsigned vm131_finish(struct vm128 *f,volatile uint64_t *table,unsigned status)
{
    uint64_t left=table[3],right=table[4];
    table[3]=0;
    table[4]=0;
    if(status!=1 || table[1] || f->observed!=3) return 227;
    return left==(f->entry|96) && right==(f->second|96)?1710:228;
}
