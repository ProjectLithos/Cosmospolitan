#include "cabi.h"
/* Compiled only; do not run against a host OS's incompatible syscall table. */
int64_t cabi_trap_fixture(uint32_t n, const uint64_t a[6]) {
    return cabi_call(n,a[0],a[1],a[2],a[3],a[4],a[5]);
}
