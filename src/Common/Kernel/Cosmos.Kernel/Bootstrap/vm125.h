#pragma once
#include <stdint.h>

/* One pinned writer per private root. Source lifetime is held by the
 * managed owner until all registered users have left their private CR3.
 * PTE bit 9 is software-owned and identifies a copy-on-write leaf. */
#define VM125_TAG 0x200ULL
#define VM125_NX (1ULL<<63)
struct vm125 {
    uint64_t source, destination;
    const volatile uint64_t *original;
    volatile uint64_t *copy;
    unsigned outcome;
};

static inline uint64_t vm125_word(unsigned index)
{
    return 0x1122334455667788ULL ^ index;
}

static __attribute__((target("general-regs-only"),noinline))
int vm125_write(struct vm125 *c,uint64_t *pt,unsigned page,uint64_t error)
{
    if(error!=7 || c->outcome || (page!=3 && page!=4)) return 0;
    uint64_t shared=c->source|VM125_NX|5;
    uint64_t entry=__atomic_load_n(pt+page,__ATOMIC_ACQUIRE);
    if(page==4){
        if((entry&~32ULL)==shared) c->outcome=3;
        return 0;
    }
    if((entry&~32ULL)!=(shared|VM125_TAG)) return 0;
    if(!c->destination){ c->outcome=2; return 0; }
    if(c->destination==c->source || (c->destination&4095) ||
       !c->original || !c->copy || c->original==c->copy) return 0;
    for(unsigned j=0;j<512;j++) c->copy[j]=c->original[j];
    uint64_t value=c->destination|VM125_NX|7;
    if(!__atomic_compare_exchange_n(pt+page,&entry,value,0,__ATOMIC_ACQ_REL,__ATOMIC_ACQUIRE)) return 0;
    c->outcome=1;
    return 1; /* vm118_trap invalidates CR2 and retries the saved RIP */
}

static inline void vm125_install(struct vm125 *c,uint64_t *pt,uint8_t *code,unsigned mode)
{
    pt[3]=c->source|VM125_NX|VM125_TAG|5;
    pt[4]=c->source|VM125_NX|5;
    /* movabs r10, user page; read byte 0; xor; store (fault);
     * read unchanged alias byte 0; store to last private byte; int 81h */
    static const uint8_t bytes[]={
        0x49,0xba,0,0x30,0,0,0,0x40,0,0,
        0x41,0x8a,0x02,0x34,0x55,0x41,0x88,0x02,
        0x41,0x8a,0x82,0,0x10,0,0,
        0x41,0x88,0x82,0xff,0x0f,0,0,0xcd,0x81,0x0f,0x0b
    };
    for(unsigned i=0;i<sizeof(bytes);i++) code[i]=bytes[i];
    if(mode==8) code[14]=0xaa;
    if(mode==10) code[3]=0x40; /* attempt to write the untagged alias */
}

/* Called only after restoring the original root. Check every source and
 * destination byte, including the two stores and hardware A/D flags. */
static inline unsigned vm125_finish(struct vm125 *c,volatile uint64_t *pt,unsigned mode)
{
    uint64_t a=pt[3],b=pt[4],shared=c->source|VM125_NX|5;
    pt[3]=0;
    pt[4]=0;
    unsigned result=125;
    if(pt[1] || pt[5] || (b&~32ULL)!=shared) result=126;
    if(mode<=8){
        if(c->outcome!=1 || a!=(c->destination|VM125_NX|0x67) || !(b&32)) result=127;
    }else if(c->outcome!=(mode==9?2u:3u) || (a&~32ULL)!=(shared|VM125_TAG)){
        result=128;
    }
    for(unsigned j=0;j<512;j++){
        uint64_t original=vm125_word(j);
        if(c->original[j]!=original) result=129;
        if(c->copy){
            uint64_t expected=original;
            if(!j) expected^=mode==7?0x55:0xaa;
            if(j==511) expected=(expected&0x00ffffffffffffffULL)|0x8800000000000000ULL;
            if(c->copy[j]!=expected) result=130;
            c->copy[j]=0;
        }
    }
    if(c->copy) for(unsigned j=0;j<512;j++) if(c->copy[j]) result=131;
    return result;
}
