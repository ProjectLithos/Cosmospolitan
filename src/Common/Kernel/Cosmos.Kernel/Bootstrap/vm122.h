#pragma once
/* Temporary supervisor root, four data pages in two alternating pairs.
 * Only one coordinator may write PTEs. Every CPU must acknowledge a
 * generation before either retired page can be reused. */
#define VM122_FN __attribute__((target("general-regs-only")))
#define VM122_WAIT 4000000u
enum { V122_ARM=1,V122_CLAIM=2,V122_READY=3,V122_EXIT=100,V122_BAD=101,V122_ABORT=102 };
struct vm122_slot { unsigned state; unsigned char pad[60]; };
_Static_assert(sizeof(struct vm122_slot)==64,"IPI dispatch slot stride");
static struct vm122_slot vm122_slots[256] __attribute__((aligned(64)));
static unsigned vm122_generation,vm122_rounds;
static uint64_t vm122_original,vm122_physical;
static volatile uint64_t *vm123_table;

static VM122_FN int vm123_absent(void)
{
    return !__atomic_load_n(vm123_table+1536,__ATOMIC_ACQUIRE) &&
           !__atomic_load_n(vm123_table+1537,__ATOMIC_ACQUIRE) &&
           !__atomic_load_n(vm123_table+1538,__ATOMIC_ACQUIRE);
}

#ifndef VM122_MODEL
static VM122_FN uint64_t vm122_current(void)
{
    uint64_t root;
    __asm__ volatile("mov %%cr3,%0":"=r"(root));
    return root;
}
static VM122_FN int vm122_compatible(void)
{
    uint64_t mode;
    __asm__ volatile("mov %%cr4,%0":"=r"(mode));
    return !(mode&0x21000);
}
static VM122_FN void vm122_load(uint64_t root)
{
    __asm__ volatile("mov %0,%%cr3"::"r"(root):"memory");
    if(vm122_current()!=root) for(;;) __asm__ volatile("cli; hlt");
}
static VM122_FN void vm122_flush(void)
{
    __asm__ volatile("invlpg (%0); invlpg 4096(%0)"::"r"(VM13_ADDR):"memory");
}
static VM122_FN uint64_t vm122_read(unsigned i)
{
    return *(const volatile uint64_t *)(uintptr_t)(VM13_ADDR+4096ULL*i);
}
#endif

static VM122_FN uint64_t vm122_token(unsigned generation,unsigned page)
{
    return 0x12200000ULL+2*generation+page;
}
static VM122_FN int vm122_check(unsigned generation)
{
    return vm122_read(0)==vm122_token(generation,0) &&
           vm122_read(1)==vm122_token(generation,1);
}
static VM122_FN int vm122_await(unsigned *word,unsigned value)
{
    for(unsigned i=0;i<VM122_WAIT;i++){
        unsigned got=__atomic_load_n(word,__ATOMIC_ACQUIRE);
        if(got==value) return 1;
        if(got>value) return 0;
        __asm__ volatile("pause");
    }
    return 0;
}

/* Called from the IPI stub, after hardware delivery accounting. No heap,
 * runtime, vector instructions or scheduler locks in this path. */
__attribute__((used,noinline,sysv_abi)) static VM122_FN void vm122_receive(unsigned id)
{
    if(id>=256) return;
    unsigned *state=&vm122_slots[id].state;
    unsigned expected=V122_ARM;
    if(!__atomic_compare_exchange_n(state,&expected,V122_CLAIM,0,__ATOMIC_ACQ_REL,__ATOMIC_ACQUIRE)) return;
    uint64_t old=vm122_current();
    unsigned finish=V122_BAD;
    if(old==vm122_original && vm122_compatible()){
        vm122_load(vm122_physical);
        if(vm122_check(0)){
            __atomic_store_n(state,V122_READY,__ATOMIC_RELEASE);
            unsigned step=0;
            for(unsigned g=1;g<=vm122_rounds+1;g++){
                if((g&1) || g>vm122_rounds){
                    if(!vm122_await(&vm122_generation,++step)) break;
                    vm122_flush();
                    if(!vm123_absent()) break;
                    if(g>vm122_rounds){
                        finish=V122_EXIT;
                        break;
                    }
                    __atomic_store_n(state,V122_READY+step,__ATOMIC_RELEASE);
                }
                if(!vm122_await(&vm122_generation,++step)) break;
                vm122_flush();
                if(!vm122_check(g)) break;
                __atomic_store_n(state,V122_READY+step,__ATOMIC_RELEASE);
            }
        }
        vm122_load(old);
    }
    __atomic_store_n(state,finish,__ATOMIC_RELEASE);
}

static void vm122_map(volatile uint64_t *p,uint64_t phys,unsigned g)
{
    unsigned bank=4+2*(g&1);
    for(unsigned i=0;i<2;i++){
        volatile uint64_t *data=p+512*(bank+i);
        for(unsigned j=0;j<512;j++) data[j]=0;
        data[0]=vm122_token(g,i);
        __atomic_store_n(p+1536+i,(phys+4096ULL*(bank+i))|1,__ATOMIC_RELEASE);
    }
}

/* A retired pair can be inspected and scrubbed only after all CPUs have
 * acknowledged removal or replacement. Keep direct replacements in even rounds. */
static unsigned vm123_retire(volatile uint64_t *p,unsigned previous)
{
    if(p[1538]) return 106;
    unsigned bank=4+2*(previous&1);
    for(unsigned i=0;i<2;i++){
        volatile uint64_t *data=p+512*(bank+i);
        if(data[0]!=vm122_token(previous,i)) return 106;
        for(unsigned j=1;j<512;j++) if(data[j]) return 106;
        for(unsigned j=0;j<512;j++) data[j]=0;
        for(unsigned j=0;j<512;j++) if(data[j]) return 105;
    }
    return 1;
}

static unsigned vm123_barrier(unsigned step,const unsigned *ids,const unsigned *indices,
                              unsigned n,unsigned error)
{
    __atomic_store_n(&vm122_generation,step,__ATOMIC_RELEASE);
    for(unsigned i=0;i<n;i++){
        if(!vm122_await(&vm122_slots[ids[i]].state,V122_READY+step)) return error+indices[i];
    }
    return 1;
}

/* The caller provides validated unique APIC IDs and an eight-page run.
 * On status 99 the run and the transaction lock must both be retained. */
static unsigned vm122_execute(volatile uint64_t *p,uint64_t phys,unsigned rounds,
                              const unsigned *ids,const unsigned *indices,unsigned n)
{
    unsigned result=1, armed=0;
    uint64_t old=vm122_current();
    /* At most 32 mappings, 16 unmaps, and one terminal removal.
     * All acknowledgement values must stay below V122_EXIT. */
    if(!rounds || rounds>32 || !n || n>63) return 94;
    unsigned step=0;
    vm123_table=p;
    vm122_original=old;
    vm122_physical=phys;
    vm122_rounds=rounds;
    __atomic_store_n(&vm122_generation,0,__ATOMIC_RELEASE);
    vm122_map(p,phys,0);
    for(unsigned i=0;i<n;i++){
        unsigned *state=&vm122_slots[ids[i]].state;
        __atomic_store_n(state,V122_ARM,__ATOMIC_RELEASE);
        armed++;
        if(!cosmos_send_targeted(indices[i],1) || !vm122_await(state,V122_READY)){
            result=2000+indices[i];
            goto drain;
        }
    }
    vm122_load(phys);
    if(!vm122_check(0)) result=103;
    for(unsigned g=1;result==1 && g<=rounds;g++){
        if(g&1){
            __atomic_store_n(p+1536,0,__ATOMIC_RELEASE);
            __atomic_store_n(p+1537,0,__ATOMIC_RELEASE);
            vm122_flush();
            if(!vm123_absent()){ result=104; break; }
            result=vm123_barrier(++step,ids,indices,n,5000);
            if(result!=1) break;
            result=vm123_retire(p,g-1);
            if(result!=1) break;
        }
        vm122_map(p,phys,g);
        vm122_flush();
        if(!vm122_check(g)){ result=103; break; }
        result=vm123_barrier(++step,ids,indices,n,3000);
        if(result==1 && !(g&1)) result=vm123_retire(p,g-1);
    }
    if(result==1){
        __atomic_store_n(p+1536,0,__ATOMIC_RELEASE);
        __atomic_store_n(p+1537,0,__ATOMIC_RELEASE);
        vm122_flush();
        __atomic_store_n(&vm122_generation,++step,__ATOMIC_RELEASE);
    }
    vm122_load(old);
drain:
    if(result!=1) __atomic_store_n(&vm122_generation,V122_ABORT,__ATOMIC_RELEASE);
    for(unsigned i=0;i<armed;i++){
        unsigned *state=&vm122_slots[ids[i]].state;
        unsigned expected=V122_ARM;
        if(__atomic_compare_exchange_n(state,&expected,0,0,__ATOMIC_ACQ_REL,__ATOMIC_ACQUIRE)) continue;
        if(!vm122_await(state,V122_EXIT)){
            unsigned final=__atomic_load_n(state,__ATOMIC_ACQUIRE);
            if(final!=V122_BAD && final!=V122_EXIT) result=99;
            else if(result==1) result=4000+indices[i];
        }
    }
    if(result==1){
        if(p[1536] || p[1537] || p[1538]) return 104;
        unsigned cleared=vm123_retire(p,rounds);
        if(cleared!=1) return cleared;
        for(unsigned i=2048;i<4096;i++) if(p[i]) return 105;
    }
    return result;
}
