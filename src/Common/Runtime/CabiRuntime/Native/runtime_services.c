/* BSD-3-Clause. Fixed, process-owned bootstrap memory and CABI stream binding. */
#include "runtime_services.h"
#ifndef CABI_RUNTIME_ARENA_PAGES
#define CABI_RUNTIME_ARENA_PAGES 128u
#endif
_Static_assert(CABI_RUNTIME_ARENA_PAGES>0 && CABI_RUNTIME_ARENA_PAGES<=1000,"arena size");
static _Alignas(CABI_RUNTIME_PAGE_SIZE) uint8_t arena[CABI_RUNTIME_ARENA_PAGES*CABI_RUNTIME_PAGE_SIZE];
/* Owner is the first page plus one. Zero means free. Length/kind live on the head. */
static uint16_t owners[CABI_RUNTIME_ARENA_PAGES], lengths[CABI_RUNTIME_ARENA_PAGES];
static uint8_t kinds[CABI_RUNTIME_ARENA_PAGES];
static uint32_t used_pages;
static uint8_t *bootstrap_next;
static size_t bootstrap_remaining;
static cabi_managed_trap runtime_trap;
static uint64_t stdout_handle,stderr_handle;
static unsigned state; /* 0=new, 1=initializing/running, 2=retired */
void cabi_runtime_fill(void *destination,uint8_t value,int32_t count) {
    uint8_t *p=destination;
    for (int32_t i=0;i<count;++i) p[i]=value;
}
void cabi_runtime_move(void *destination,const void *source,int32_t count) {
    uint8_t *d=destination; const uint8_t *s=source;
    if (count<=0 || d==s) return;
    if ((uintptr_t)d>(uintptr_t)s && (uintptr_t)d-(uintptr_t)s<(uint32_t)count) {
        for (int32_t i=count;i>0;--i) d[i-1]=s[i-1];
    } else for (int32_t i=0;i<count;++i) d[i]=s[i];
}
void *cabi_runtime_alloc_pages(uint32_t count,uint32_t kind) {
    if (state!=1 || !count || count>CABI_RUNTIME_ARENA_PAGES-used_pages ||
        kind<CABI_RUNTIME_GC_PAGES || kind>CABI_RUNTIME_BOOTSTRAP_PAGES) return NULL;
    uint32_t run=0;
    for (uint32_t i=0;i<CABI_RUNTIME_ARENA_PAGES;++i) {
        run=owners[i]?0:run+1;
        if (run!=count) continue;
        uint32_t first=i+1-count;
        for (uint32_t j=first;j<=i;++j) owners[j]=(uint16_t)(first+1);
        lengths[first]=(uint16_t)count; kinds[first]=(uint8_t)kind; used_pages+=count;
        void *result=arena+first*CABI_RUNTIME_PAGE_SIZE;
        cabi_runtime_fill(result,0,(int32_t)(count*CABI_RUNTIME_PAGE_SIZE));
        return result;
    }
    return NULL;
}
uint32_t cabi_runtime_find_pages(const void *address,void **base) {
    if (base) *base=NULL;
    uintptr_t at=(uintptr_t)address, start=(uintptr_t)arena;
    if (state!=1 || at<start || at-start>=sizeof(arena)) return 0;
    uint32_t owner=owners[(at-start)/CABI_RUNTIME_PAGE_SIZE];
    if (!owner) return 0;
    if (base) *base=arena+(owner-1)*CABI_RUNTIME_PAGE_SIZE;
    return kinds[owner-1];
}
int32_t cabi_runtime_free_pages(void *base,uint32_t kind) {
    void *head=NULL;
    uint32_t actual=cabi_runtime_find_pages(base,&head);
    if (!actual || actual!=kind || head!=base || kind==CABI_RUNTIME_BOOTSTRAP_PAGES) return 0;
    uint32_t first=(uint32_t)(((uintptr_t)base-(uintptr_t)arena)/CABI_RUNTIME_PAGE_SIZE), count=lengths[first];
    cabi_runtime_fill(base,0,(int32_t)(count*CABI_RUNTIME_PAGE_SIZE));
    for (uint32_t i=first;i<first+count;++i) owners[i]=0;
    lengths[first]=0; kinds[first]=0; used_pages-=count;
    return 1;
}
int32_t cabi_runtime_is_arena(const void *address) {
    uintptr_t at=(uintptr_t)address, start=(uintptr_t)arena;
    return at>=start && at-start<sizeof(arena);
}
uint64_t cabi_runtime_capacity(void) { return sizeof(arena); }
uint64_t cabi_runtime_used(void) { return (uint64_t)used_pages*CABI_RUNTIME_PAGE_SIZE; }
void *cabi_runtime_bootstrap_alloc(uint32_t bytes) {
    /* Reserve a pointer-sized header slot before each returned reference. */
    if (state!=1 || !bytes || bytes>sizeof(arena)-16u) return NULL;
    size_t total=((size_t)bytes+15u)&~(size_t)7u;
    if (total>bootstrap_remaining) {
        uint32_t pages=(uint32_t)((total+CABI_RUNTIME_PAGE_SIZE-1)/CABI_RUNTIME_PAGE_SIZE);
        uint8_t *p=cabi_runtime_alloc_pages(pages,CABI_RUNTIME_BOOTSTRAP_PAGES);
        if (!p) return NULL;
        bootstrap_next=p; bootstrap_remaining=(size_t)pages*CABI_RUNTIME_PAGE_SIZE;
    }
    void *result=bootstrap_next+8;
    bootstrap_next+=total; bootstrap_remaining-=total;
    return result;
}
int64_t cabi_runtime_write(const uint8_t *bytes,uint32_t count,uint32_t error) {
    if (state!=1 || !runtime_trap || (!bytes && count)) return CABI_STATUS_INVALID_ARGUMENT;
    for (uint32_t i=0;i<count;++i) {
        uint8_t c=bytes[i];
        if (c!='\b' && c!='\t' && c!='\n' && c!='\r' && (c<32 || c>126)) return CABI_STATUS_NOT_SUPPORTED;
    }
    uint32_t offset=0;
    while (offset<count) {
        uint64_t done=0, n=count-offset;
        if (n>1024) n=1024;
        int64_t result=runtime_trap(CABI_CALL_CONSOLE_WRITE,error?stderr_handle:stdout_handle,
            (uintptr_t)(bytes+offset),n,(uintptr_t)&done,0,0);
        if (result) return result;
        if (!done || done>n) return CABI_STATUS_IO_ERROR;
        offset+=(uint32_t)done;
    }
    return CABI_STATUS_OK;
}
int32_t cabi_managed_runtime_run(const cabi_startup *s,cabi_managed_trap trap,uint32_t arch,cabi_managed_main main) {
    if (state || !s || !trap || !main || !s->stdout_handle || !s->stderr_handle ||
        s->page_size!=CABI_RUNTIME_PAGE_SIZE || (arch!=CABI_ARCH_X64 && arch!=CABI_ARCH_ARM64)) return CABI_APP_EXIT_RUNTIME_ARGUMENTS;
    state=1; runtime_trap=trap; stdout_handle=s->stdout_handle; stderr_handle=s->stderr_handle;
    int32_t status=cabi_runtime_initialize(s,trap,arch);
    int32_t result=status;
    if (!status) { result=main(s,trap,arch); cabi_runtime_shutdown(); }
    /* Nothing may use the retired runtime. The process loader reclaims the BSS. */
    state=2; runtime_trap=NULL; stdout_handle=stderr_handle=0;
    return result;
}

int64_t cabi_runtime_monotonic(uint64_t *nanoseconds) {
    if (state!=1 || !runtime_trap || !nanoseconds) return CABI_STATUS_INVALID_ARGUMENT;
    uint64_t value=0;
    int64_t status=runtime_trap(CABI_CALL_CLOCK_MONOTONIC,(uintptr_t)&value,0,0,0,0,0);
    if (!status) *nanoseconds=value;
    return status;
}
_Noreturn void cabi_runtime_abort(int32_t code) {
    if (state==1 && runtime_trap)
        (void)runtime_trap(CABI_CALL_PROCESS_EXIT,(uint64_t)(int64_t)code,0,0,0,0,0);
    __builtin_trap();
}

/* A yield request is optional in the current CABI dispatcher. A successful
 * request does not prove another thread was scheduled. */
int32_t RhYield(void) {
    if (state==1 && runtime_trap)
        (void)runtime_trap(CABI_CALL_THREAD_YIELD,0,0,0,0,0,0);
    return 0;
}
