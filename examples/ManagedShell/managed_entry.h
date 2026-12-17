/* BSD-3-Clause. Shell-specific entry layered on the common runtime contract. */
#ifndef COSMOS_MANAGED_ENTRY_H
#define COSMOS_MANAGED_ENTRY_H
#include "../../src/Common/Runtime/CabiRuntime/Native/runtime_contract.h"
#define MANAGED_SHELL_FEATURES (CABI_FEATURE_BOOTSTRAP | CABI_FEATURE_CONSOLE_WRITE | \
    CABI_FEATURE_CONSOLE_STYLE | CABI_FEATURE_PROCESS_SPAWN_WAIT | CABI_FEATURE_CONSOLE_READ | \
    CABI_FEATURE_CONSOLE_EDITING | CABI_FEATURE_MANAGED_RUNTIME)
int32_t cosmospolitan_shell_main(const cabi_startup *, cabi_managed_trap, uint32_t);
int64_t cabi_shell_trap(uint32_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t);
int64_t cabi_managed_check(const cabi_startup *, const cabi_info *, uint32_t);
#endif
