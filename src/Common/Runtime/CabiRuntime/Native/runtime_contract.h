/* BSD-3-Clause. CABI managed application/runtime handoff contract. */
#ifndef COSMOS_CABI_RUNTIME_CONTRACT_H
#define COSMOS_CABI_RUNTIME_CONTRACT_H
#include "cabi.h"
typedef int64_t (*cabi_managed_trap)(uint32_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t);
/* A runtime kit implements this function. It initializes the application-local
 * managed runtime, invokes the supplied application callback and returns its exit code.
 * No privileged kernel entry, Linux CRT, or host syscall is permitted. */
typedef int32_t (*cabi_managed_main)(const cabi_startup *, cabi_managed_trap, uint32_t);
int32_t cabi_managed_runtime_run(const cabi_startup *startup, cabi_managed_trap trap, uint32_t architecture, cabi_managed_main main);
#endif
