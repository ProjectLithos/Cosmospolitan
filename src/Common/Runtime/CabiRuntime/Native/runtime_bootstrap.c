/* BSD-3-Clause. Runtime-independent lifecycle, no privileged code. */
#include "runtime_bootstrap.h"
int32_t cabi_runtime_bootstrap(cabi_runtime_context *c,void *arena,size_t bytes,
    const cabi_startup *s,cabi_managed_trap trap,uint32_t arch,cabi_managed_main main,
    cabi_runtime_start_stage start,cabi_runtime_stop_stage stop) {
    if(!c || !s || !trap || !main || !start || !stop ||
       (arch!=CABI_ARCH_X64 && arch!=CABI_ARCH_ARM64)) return 125;
    if(!arena || bytes>UINTPTR_MAX-(uintptr_t)arena || sizeof(*c)>UINTPTR_MAX-(uintptr_t)c ||
       ((uintptr_t)c<(uintptr_t)arena+bytes && (uintptr_t)arena<(uintptr_t)c+sizeof(*c))) return 125;
    if(cabi_heap_init(&c->heap,arena,bytes)) return 125;
    c->startup=s; c->trap=trap; c->architecture=arch;
    unsigned done=0;
    int32_t result=125;
    while(done<CABI_RUNTIME_STAGE_COUNT) {
        if(start(c,(cabi_runtime_stage)done)!=CABI_STATUS_OK) goto finish;
        done++;
    }
    result=main(s,trap,arch);
finish:
    while(done) stop(c,(cabi_runtime_stage)--done);
    /* Clear application-owned scratch space only after engine teardown. */
    volatile unsigned char *p=arena;
    for(size_t i=0;i<bytes;i++) p[i]=0;
    c->heap.base=NULL; c->heap.bytes=0; c->startup=NULL; c->trap=NULL; c->architecture=0;
    return result;
}
