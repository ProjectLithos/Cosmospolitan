#pragma once
#include <stdint.h>
#include "vm125.h"
#include "vm128.h"
#include "vm132.h"

/* One private L1 table. Region edits and teardown require a quiescent
 * root. Only additions of absent mappings may race during execution.
 * The owner provides a contiguous, zeroed, exclusive reserve (1..64 pages). */
struct vm118_region { unsigned first, end, write; };
struct vm118 {
    uint64_t base, physical, nx, used;
    uint64_t *pt;
    unsigned capacity, count;
    struct vm118_region ranges[16];
    struct vm125 *cow;
    struct vm128 *file;
    struct vm132 *stream;
    unsigned owner[64]; /* zero or virtual page index, immutable until teardown */
};

static inline int vm118_add(struct vm118 *v,unsigned first,unsigned pages,unsigned write)
{
    if (first<3 || first>=512 || !pages || pages>512-first ||
        write>1 || v->count>=16 || v->nx!=(1ULL<<63)) return 0;
    for(unsigned i=0;i<v->count;i++){
        struct vm118_region r=v->ranges[i];
        if(first<r.end && r.first<first+pages) return 0;
    }
    for(unsigned i=first;i<first+pages;i++) if(v->pt[i]) return 0;
    v->ranges[v->count++]=(struct vm118_region){first,first+pages,write};
    return 1;
}

static inline int vm118_remove(struct vm118 *v,unsigned first)
{
    for(unsigned i=0;i<v->count;i++){
        struct vm118_region r=v->ranges[i];
        if(r.first!=first) continue;
        for(unsigned j=first;j<r.end;j++) if(v->pt[j]) return 0;
        v->ranges[i]=v->ranges[--v->count];
        return 1;
    }
    return 0;
}

/* No calls to the managed heap, no waiting for a preempted lock owner.
 * Only ordinary user data misses are recoverable. */
__attribute__((used,noinline,sysv_abi,target("general-regs-only")))
static int vm118_fault(struct vm118 *v,uint64_t address,uint64_t error)
{
    if(v->file) return vm128_fault(v->file,v->pt,address,error);
    if(v->cow){
        if(address-v->base>=512ULL*4096) return 0;
        return vm125_write(v->cow,v->pt,(unsigned)((address-v->base)>>12),error);
    }
    if((error!=4 && error!=6) || address-v->base>=512ULL*4096 ||
       !v->capacity || v->capacity>64) return 0;
    unsigned page=(unsigned)((address-v->base)>>12);
    for(unsigned i=0;i<v->count;i++){
        const struct vm118_region *r=&v->ranges[i];
        if(page<r->first || page>=r->end) continue;
        if(error==6 && !r->write) return 0;
        uint64_t *slot=v->pt+page;
        uint64_t flags=v->nx|5ULL|(r->write?2ULL:0);
        uint64_t entry=__atomic_load_n(slot,__ATOMIC_ACQUIRE);
        if(entry){
            uint64_t delta=(entry&0x7ffffffffffff000ULL)-v->physical;
            return delta<4096ULL*v->capacity &&
                   (entry&~0x60ULL)==((v->physical+delta)|flags) &&
                   __atomic_load_n(&v->owner[delta>>12],__ATOMIC_ACQUIRE)==page;
        }
        /* All contenders scan in ascending order. A failed strong CAS
         * supplies the winner's page. Never skip a matching claim, even
         * when the claiming CPU has yet to publish its leaf. */
        for(unsigned j=0;j<v->capacity;j++){
            unsigned owner=__atomic_load_n(&v->owner[j],__ATOMIC_ACQUIRE);
            if(!owner && __atomic_compare_exchange_n(&v->owner[j],&owner,page,0,
                                                      __ATOMIC_ACQ_REL,__ATOMIC_ACQUIRE))
                owner=page;
            if(owner!=page) continue;
            __atomic_fetch_or(&v->used,1ULL<<j,__ATOMIC_ACQ_REL);
            uint64_t value=(v->physical+4096ULL*j)|flags;
            return __atomic_compare_exchange_n(slot,&entry,value,0,__ATOMIC_ACQ_REL,
                                                __ATOMIC_ACQUIRE) || (entry&~0x60ULL)==value;
        }
        return 0;
    }
    return 0;
}

/* Uninstalled table for the scheduler stress test. The caller owns
 * 18 contiguous zeroed pages and joins all users before inspection. */
_Static_assert(sizeof(struct vm118)<=4096,"pager metadata exceeds one page");
static inline unsigned vm119_pool(struct vm118 *v,uint64_t phys,unsigned phase,unsigned worker)
{
    if(phase==0){
        v->base=128ULL<<39;
        v->pt=(uint64_t *)((uint8_t *)v+4096);
        v->physical=phys+8192;
        v->nx=1ULL<<63;
        v->capacity=16;
        return vm118_add(v,3,17,1)?1:85;
    }
    if(phase==1){
        for(unsigned i=0;i<256;i++){
            unsigned page=3+((i+worker)&15);
            if(!vm118_fault(v,v->base+4096ULL*page+31,6)) return 86;
        }
        return 1;
    }
    if(phase!=2 || v->used!=65535 || vm118_fault(v,v->base+19*4096,6) ||
       v->pt[19]) return 87;
    unsigned seen=0;
    for(unsigned j=0;j<16;j++){
        unsigned page=v->owner[j];
        if(page<3 || page>18 || (seen&(1u<<page)) ||
           v->pt[page]!=((v->physical+4096ULL*j)|v->nx|7)) return 88;
        seen|=1u<<page;
    }
    return 1;
}


__attribute__((used,noinline,sysv_abi,target("general-regs-only")))
static int vm132_dispatch(struct vm118 *v,uint64_t address,uint64_t error,uint64_t ip)
{
    if(v->stream) return vm132_fault(v->stream,v->pt,address,error,ip);
    return vm118_fault(v,address,error);
}
