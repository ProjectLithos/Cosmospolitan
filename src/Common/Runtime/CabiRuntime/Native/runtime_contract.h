/* BSD-3-Clause. CABI managed application/runtime handoff contract. */
#ifndef COSMOS_CABI_RUNTIME_CONTRACT_H
#define COSMOS_CABI_RUNTIME_CONTRACT_H
#include "cabi.h"
/* Reserved diagnostic application exits; never interpreted as success. */
#define CABI_APP_EXIT_NEGOTIATION 1400
#define CABI_APP_EXIT_RUNTIME_ARGUMENTS 1500
#define CABI_APP_EXIT_LAYOUT_ARGUMENTS 1501
#define CABI_APP_EXIT_STARTUP_ADDRESS 1502
#define CABI_APP_EXIT_STACK_TOP 1503
#define CABI_APP_EXIT_IMAGE_RANGES 1504
#define CABI_APP_EXIT_IMAGE_HEADER 1505
#define CABI_APP_EXIT_MODULE_TABLE 1506
#define CABI_APP_EXIT_EH_FRAME 1507
#define CABI_APP_EXIT_DOTNET_EH 1508
#define CABI_APP_EXIT_MODULE_NAME 1509
#define CABI_APP_EXIT_REGISTER_MODULE 1510
#define CABI_APP_EXIT_NOT_READY 1511
#define CABI_APP_EXIT_FATAL 1512
static inline int32_t cabi_application_negotiation_exit(int64_t status) {
    return (int32_t)(CABI_APP_EXIT_NEGOTIATION + (status < 0 && status >= -99 ? -status : 99));
}
typedef int64_t (*cabi_managed_trap)(uint32_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t);
/* A runtime kit implements this function. It initializes the application-local
 * managed runtime, invokes the supplied application callback and returns its exit code.
 * No privileged kernel entry, Linux CRT, or host syscall is permitted. */
typedef int32_t (*cabi_managed_main)(const cabi_startup *, cabi_managed_trap, uint32_t);
int32_t cabi_managed_runtime_run(const cabi_startup *startup, cabi_managed_trap trap, uint32_t architecture, cabi_managed_main main);
#endif
