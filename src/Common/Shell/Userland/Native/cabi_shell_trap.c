/* BSD-3-Clause. Link into a CABI application, NEVER into a host test process. */
#include "cabi.h"
/* Fixed C ABI export for managed/native userland runtime integration. */
int64_t cabi_shell_trap(uint32_t number, uint64_t a0, uint64_t a1, uint64_t a2,
                        uint64_t a3, uint64_t a4, uint64_t a5)
{
    return cabi_call(number, a0, a1, a2, a3, a4, a5);
}
