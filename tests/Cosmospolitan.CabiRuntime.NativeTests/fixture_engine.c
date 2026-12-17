/* TEST ONLY: validates freestanding linkage, never installed as a runtime. */
#include "runtime_bootstrap.h"
int64_t cabi_runtime_engine_start(cabi_runtime_context *c,cabi_runtime_stage stage) {
    void *result; (void)stage; return cabi_heap_allocate(&c->heap,64,0,&result);
}
void cabi_runtime_engine_stop(cabi_runtime_context *c,cabi_runtime_stage stage) { (void)c;(void)stage; }
