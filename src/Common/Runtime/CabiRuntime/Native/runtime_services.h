/* BSD-3-Clause. Native process-local services used by the shared managed runtime. */
#ifndef COSMOS_CABI_RUNTIME_SERVICES_H
#define COSMOS_CABI_RUNTIME_SERVICES_H
#include "runtime_contract.h"
#define CABI_RUNTIME_PAGE_SIZE 4096u
#define CABI_RUNTIME_GC_PAGES 1u
#define CABI_RUNTIME_METADATA_PAGES 2u
#define CABI_RUNTIME_BOOTSTRAP_PAGES 3u
/* Implemented by the actual shared-engine application binding. No default or
 * weak implementations: an incomplete runtime must fail to link. */
int32_t cabi_runtime_initialize(const cabi_startup *,cabi_managed_trap,uint32_t);
void cabi_runtime_shutdown(void);
/* These run in the initial single-thread process only. The ELF's writable BSS
 * owns the bounded arena; this is not a second collector or a VM syscall. */
void *cabi_runtime_alloc_pages(uint32_t count,uint32_t kind);
int32_t cabi_runtime_free_pages(void *base,uint32_t kind);
uint32_t cabi_runtime_find_pages(const void *address,void **base);
int32_t cabi_runtime_is_arena(const void *address);
uint64_t cabi_runtime_capacity(void);
uint64_t cabi_runtime_used(void);
void *cabi_runtime_bootstrap_alloc(uint32_t bytes);
void cabi_runtime_fill(void *destination,uint8_t value,int32_t count);
void cabi_runtime_move(void *destination,const void *source,int32_t count);
int64_t cabi_runtime_write(const uint8_t *bytes,uint32_t count,uint32_t error);
int64_t cabi_runtime_monotonic(uint64_t *nanoseconds);
int32_t RhYield(void);
_Noreturn void cabi_runtime_abort(int32_t code);
#endif
