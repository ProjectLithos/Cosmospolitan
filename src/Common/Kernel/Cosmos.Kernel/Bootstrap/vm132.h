#pragma once
#include <stdint.h>

/* Fixed, auditable stream. Only AL is live across a miss. No user stack
 * operands or control flow. All addresses are RIP-relative to the RX page.
 * A full pass touches all eight pages. The final pass is read-only. */
#define VM132_COUNT 72u
#define VM132_WRITES 64u
struct vm132_miss {
    uint64_t address, error, ip;
};
struct vm132 {
    struct vm132_miss fault;
    uint64_t base, leaf;
    unsigned step, mapped, wrote, missed, invalid;
};

static inline unsigned vm132_page(unsigned step){return (step*5u)&7u;}
static inline unsigned vm132_offset(unsigned page){return page==7?4095u:page*497u;}
static inline uint64_t vm132_ip(uint64_t base,unsigned step){return base+64+12u*step;}
static inline uint64_t vm132_address(uint64_t base,unsigned step)
{
    unsigned page=vm132_page(step);
    return base+(3u+page)*4096u+vm132_offset(page);
}

static inline int vm132_prepare(struct vm132 *s,uint64_t *pt,uint8_t *code,
    uint64_t base,uint64_t frame,unsigned step,unsigned sum)
{
    if(step>=VM132_COUNT || sum>255 || (!frame && (step || sum)) ||
       (frame&~0x000ffffffffff000ULL)) return 0;
    for(unsigned i=3;i<11;i++) if(pt[i]) return 0;
    *s=(struct vm132){.base=base,.step=step,.mapped=frame!=0};
    if(frame){
        s->leaf=frame|(1ULL<<63)|5;
        pt[3+vm132_page(step)]=s->leaf;
    }
    for(unsigned i=0;i<VM132_COUNT;i++){
        uint8_t *p=code+12*i;
        uint64_t delta=vm132_address(base,i)-vm132_ip(base,i);
        p[0]=0x02; p[1]=0x05; /* add al,[rip+disp32] */
        p[6]=0xfe; p[7]=0x05; /* inc byte [rip+disp32] */
        for(unsigned b=0;b<4;b++){
            p[2+b]=(uint8_t)((delta-6)>>(8*b));
            p[8+b]=(uint8_t)((delta-12)>>(8*b));
        }
        if(i>=VM132_WRITES) for(unsigned b=6;b<12;b++) p[b]=0x90;
    }
    code[12*VM132_COUNT]=0xcd;
    code[12*VM132_COUNT+1]=0x81;
    code[12*VM132_COUNT+2]=0x0f;
    code[12*VM132_COUNT+3]=0x0b;
    return 1;
}

/* A missing page must leave the trap for normal worker context. A write
 * upgrade is confined to the pinned, previously accessed page. */
static __attribute__((target("general-regs-only"),noinline))
int vm132_fault(struct vm132 *s,uint64_t *pt,uint64_t address,uint64_t error,uint64_t ip)
{
    unsigned i=s->step, next=i+s->mapped;
    unsigned slot=3+vm132_page(i);
    if(!s->invalid && !s->missed){
        if(s->mapped && i<VM132_WRITES && !s->wrote && error==7 &&
           ip==vm132_ip(s->base,i)+6 && address==vm132_address(s->base,i) &&
           pt[slot]==(s->leaf|32)){
            pt[slot]=s->leaf|34;
            s->wrote=1;
            return 1;
        }
        if(next<VM132_COUNT && error==4 && ip==vm132_ip(s->base,next) &&
           address==vm132_address(s->base,next) && !pt[3+vm132_page(next)] &&
           (!s->mapped || i>=VM132_WRITES || s->wrote)){
            s->fault=(struct vm132_miss){.address=address,.error=error,.ip=ip};
            s->missed=1;
            return 0;
        }
    }
    s->invalid=1;
    return 0;
}

static inline unsigned vm132_finish(struct vm132 *s,volatile uint64_t *pt,
    unsigned status,uint64_t accumulator)
{
    unsigned next=s->step+s->mapped;
    unsigned slot=3+vm132_page(s->step);
    int dirty=s->mapped && s->step<VM132_WRITES;
    uint64_t expected=s->mapped?(s->leaf|(dirty?98u:32u)):0;
    int ok=status==1 && !s->invalid && !pt[1] && accumulator<256 &&
           s->wrote==(unsigned)dirty && s->missed==(next<VM132_COUNT);
    for(unsigned i=3;i<11;i++){
        if(pt[i]!=(i==slot?expected:0)) ok=0;
        pt[i]=0;
    }
    if(!ok) return 230;
    /* Only a verified trap or terminal gate can issue a continuation. */
    return 0x32000000u|(next<<16)|(s->missed<<15)|(s->wrote<<14)|
           (vm132_page(next)<<8)|(unsigned)accumulator;
}
