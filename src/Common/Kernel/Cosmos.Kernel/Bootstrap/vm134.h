#pragma once
#include <stdint.h>
#include "vm135.h"

/* Supervisor-only continuation. Registers follow the trap push order.
 * Never restore selectors, privilege bits or an unchecked RIP from user data. */
struct vm134 {
    uint64_t reg[15], sp, flags, ip;
    uint64_t tag, sum, base, next;
    uint64_t *stack;
    unsigned active, captured;
    uint64_t fault_address, fault_error;
    uint64_t reserved[38];
    _Alignas(16) struct vm135_image user,kernel;
};
_Static_assert(__builtin_offsetof(struct vm134,sp)==120,"context stack offset");
_Static_assert(__builtin_offsetof(struct vm134,flags)==128,"context flags offset");
_Static_assert(__builtin_offsetof(struct vm134,ip)==136,"context IP offset");
_Static_assert(__builtin_offsetof(struct vm134,user)==512,"user FX offset");
_Static_assert(__builtin_offsetof(struct vm134,kernel)==1024,"kernel FX offset");
_Static_assert(sizeof(struct vm134)<=4096,"context frame");
#define VM134_STEPS 32u
static inline int vm154_stack(uint64_t tag){return (tag>>48)==4;}
static inline unsigned vm134_page(unsigned i,uint64_t tag){
    if(i==VM134_STEPS) return 8u;
    if((tag>>48)==5) return i&7u;
    return vm154_stack(tag)?7u-(i&7u):(i*5u)&7u;
}
static inline uint64_t vm134_word(unsigned page){return page*71u;}
static inline uint64_t vm134_ip(uint64_t base,unsigned i){return base+64+32u*i;}
static inline uint64_t vm134_va(uint64_t base,unsigned i,uint64_t tag){
    unsigned page=vm134_page(i,tag);
    if(vm154_stack(tag)) return base+(page+4u)*4096u-8u*(1+i/8);
    return base+(page+3u)*4096u+(page==8?0:vm134_word(page)*8u);
}
static inline uint64_t vm134_seed(uint64_t tag,unsigned i){
    return tag^((uint64_t)(i+1)*0x9e3779b97f4a7c15ULL);
}

/* Each block consumes carry from the previous block. ADC reads the page,
 * INC changes one word, PUSH records the sum and STC sets the next carry.
 * The terminal read faults on an unallocated sentinel and cannot resume. */
static inline void vm134_emit(uint8_t *code,uint64_t base,uint64_t tag){
    for(unsigned i=0;i<=VM134_STEPS;i++){
        uint8_t *p=code+i*32;
        uint64_t delta=vm134_va(base,i,tag)-vm134_ip(base,i);
        p[0]=0x48; p[1]=0x13; p[2]=0x05;
        p[7]=0x48; p[8]=0xff; p[9]=0x05;
        for(unsigned j=0;j<4;j++){
            p[3+j]=(uint8_t)((delta-7)>>(8*j));
            p[10+j]=(uint8_t)((delta-14)>>(8*j));
        }
        p[14]=0x50; p[15]=0xf9;
        /* PADDQ XMM0,XMM1. ADDSD XMM2,XMM3. FLD1/FADDP.
         * These operations preserve the integer carry for the next ADC. */
        p[16]=0x66; p[17]=0x0f; p[18]=0xd4; p[19]=0xc1;
        p[20]=0xf2; p[21]=0x0f; p[22]=0x58; p[23]=0xd3;
        p[24]=0xd9; p[25]=0xe8; p[26]=0xde; p[27]=0xc1;
        for(unsigned j=28;j<32;j++)p[j]=0x90;
        if(vm154_stack(tag)){
            /* MOVABS RSP,top; PUSH RAX; POP RAX; INC RAX. The suspended
             * instruction is the PUSH. No other user stack is required. */
            uint64_t sp=vm134_va(base,i,tag)+8;
            p[0]=0x48;p[1]=0xbc;
            for(unsigned j=0;j<8;j++) p[2+j]=(uint8_t)(sp>>(8*j));
            p[10]=0x50;p[11]=0x58;p[12]=0x48;p[13]=0xff;p[14]=0xc0;p[15]=0x90;
            if(i==VM134_STEPS){p[11]=0x0f;p[12]=0x0b;}
            continue;
        }
        if(i==VM134_STEPS){p[7]=0x0f;p[8]=0x0b;}
    }
}
static inline int vm134_prepare(struct vm134 *s,uint64_t *pt,uint8_t *code,
    uint64_t *stack,uint64_t base,uint64_t tag,unsigned step,uint64_t frame)
{
    if(!tag || step>=VM134_STEPS || (frame&~0x000ffffffffff000ULL)) return 0;
    for(unsigned i=3;i<=11;i++) if(pt[i]) return 0;
    if(!frame){
        if(step || s->tag) return 0;
        *s=(struct vm134){.tag=tag,.base=base,.ip=base+64,.sp=base+12288,
                          .flags=2,.stack=stack,.sum=tag};
        for(unsigned i=0;i<14;i++) s->reg[i]=vm134_seed(tag,i);
        s->reg[14]=tag;
        vm135_init(&s->user,tag);
    }else{
        if(!vm135_valid(&s->user,tag,step)) return 0;
        if(s->fault_address!=vm134_va(base,step,tag) ||
           s->fault_error!=(vm154_stack(tag)?6u:4u)) return 0;
        if(s->tag!=tag || s->base!=base || s->stack!=stack || s->captured!=1 ||
           s->next!=step || s->ip!=vm134_ip(base,step)+(vm154_stack(tag)?10:0) ||
           s->sp!=(vm154_stack(tag)?vm134_va(base,step,tag)+8:base+12288-8*step) || s->reg[14]!=s->sum ||
           (s->flags&~0x8d7ULL) || !(s->flags&2) || (s->flags&1)!=(!vm154_stack(tag) && step!=0)) return 0;
        for(unsigned i=0;i<14;i++) if(s->reg[i]!=vm134_seed(tag,i)) return 0;
        pt[3+vm134_page(step,tag)]=frame|(1ULL<<63)|7;
    }
    s->active=frame!=0;
    s->captured=0;
    vm134_emit(code,base,tag);
    return 1;
}

/* g[15] is the page-fault error. g[16..20] hold the CPU return frame. */
static __attribute__((used,noinline,sysv_abi,target("general-regs-only")))
unsigned vm134_capture(struct vm134 *s,const uint64_t *g,uint64_t address)
{
    unsigned step=(unsigned)s->next;
    unsigned next=step+s->active;
    if(!vm135_valid(&s->user,s->tag,next)) return 0;
    int growing=vm154_stack(s->tag);
    if(s->captured || next>VM134_STEPS || g[15]!=(growing?6u:4u) || (g[17]&3)!=3 ||
       (g[20]&3)!=3 || g[16]!=vm134_ip(s->base,next)+(growing?10:0) ||
       address!=vm134_va(s->base,next,s->tag) || g[19]!=(growing?address+8:s->base+12288-next*8) ||
       (g[18]&1)!=(!growing && next!=0)) return 0;
    for(unsigned i=0;i<14;i++) if(g[i]!=vm134_seed(s->tag,i)) return 0;
    uint64_t sum=s->tag+(growing?next:0);
    for(unsigned i=0;!growing && i<next;i++){
        sum+=s->tag+vm134_page(i,s->tag)+i/8+(i!=0);
        if(s->stack[511-i]!=sum) return 0;
    }
    if(g[14]!=sum || (!growing && s->stack[511-next])) return 0;
    for(unsigned i=0;i<15;i++) s->reg[i]=g[i];
    s->fault_address=address;
    s->fault_error=g[15];
    s->ip=g[16];
    s->sp=g[19];
    s->flags=(g[18]&0x8d5ULL)|2;
    s->sum=sum;
    s->next=next;
    s->captured=1;
    return 1;
}

static inline unsigned vm134_finish(struct vm134 *s,volatile uint64_t *pt,
    unsigned step,uint64_t frame,unsigned status)
{
    unsigned next=step+(frame!=0);
    int ok=status==1 && s->captured==1 && s->next==next && !pt[1];
    for(unsigned i=3;i<=11;i++){
        uint64_t want=frame && i==3+vm134_page(step,s->tag)?frame|(1ULL<<63)|103:0;
        if(pt[i]!=want) ok=0;
        pt[i]=0;
    }
    if(!ok && !vm135_valid(&s->user,s->tag,next)) return 268;
    if(!ok) return 251;
    if(next==VM134_STEPS) return 1340;
    return 0x34000000u|(next<<8)|vm134_page(next,s->tag);
}
