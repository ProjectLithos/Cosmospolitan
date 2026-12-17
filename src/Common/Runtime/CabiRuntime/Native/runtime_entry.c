/* BSD-3-Clause. Optional fixed-arena managed runtime entry for initial kits. */
#include "runtime_bootstrap.h"
#define RUNTIME_ARENA_BYTES (256u*1024u)
/* Image-local RW/NX BSS. The loader owns the underlying physical pages.
 * No allocation from kernel memory and no host mmap or libc. */
static _Alignas(4096) unsigned char arena[RUNTIME_ARENA_BYTES];
static cabi_runtime_context context;
static int used;
int32_t cabi_managed_runtime_run(const cabi_startup *s,cabi_managed_trap trap,uint32_t arch,cabi_managed_main main) {
    if(used) return 125;
    used=1; /* Single initial application thread; no re-entry permitted. */
    return cabi_runtime_bootstrap(&context,arena,sizeof(arena),s,trap,arch,main,
        cabi_runtime_engine_start,cabi_runtime_engine_stop);
}
