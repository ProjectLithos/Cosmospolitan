/* BSD-3-Clause. Ordered application runtime initialization. */
#ifndef COSMOS_CABI_RUNTIME_BOOTSTRAP_H
#define COSMOS_CABI_RUNTIME_BOOTSTRAP_H
#include "runtime_contract.h"
#include "runtime_heap.h"
typedef enum {
    CABI_RUNTIME_THREAD=0, CABI_RUNTIME_COLLECTOR=1,
    CABI_RUNTIME_MODULES=2, CABI_RUNTIME_INITIALIZERS=3,
    CABI_RUNTIME_STAGE_COUNT=4
} cabi_runtime_stage;
typedef struct {
    cabi_heap heap;
    const cabi_startup *startup;
    cabi_managed_trap trap;
    uint32_t architecture;
} cabi_runtime_context;
/* Engine hooks are mandatory. A failed start must unwind its own partial
 * stage. Stop is called only for successfully started stages, in reverse
 * order. Neither hook may unwind an exception through this C interface. */
typedef int64_t (*cabi_runtime_start_stage)(cabi_runtime_context *,cabi_runtime_stage);
typedef void (*cabi_runtime_stop_stage)(cabi_runtime_context *,cabi_runtime_stage);
int32_t cabi_runtime_bootstrap(cabi_runtime_context *context,void *arena,size_t bytes,
    const cabi_startup *startup,cabi_managed_trap trap,uint32_t architecture,
    cabi_managed_main main,cabi_runtime_start_stage start,cabi_runtime_stop_stage stop);
/* To be implemented by the compiler-compatible engine, not by fake success
 * stubs. The optional runtime entry object has unresolved references to both. */
int64_t cabi_runtime_engine_start(cabi_runtime_context *,cabi_runtime_stage);
void cabi_runtime_engine_stop(cabi_runtime_context *,cabi_runtime_stage);
#endif
