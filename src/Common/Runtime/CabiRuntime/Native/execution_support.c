/* BSD-3-Clause. Freestanding x64 application runtime primitives. */
#include "runtime_services.h"
/* Zero advertises no optional instruction-set extensions. Baseline x64 remains available. */
int g_cpuFeatures = 0;
void RhSpinWait(int32_t iterations) {
    for (int32_t i=0;i<iterations;++i) __asm__ volatile("pause" ::: "memory");
}
_Noreturn void RhpFallbackFailFast(void) {
    static const uint8_t message[]="[CABI runtime] Fatal runtime failure\n";
    (void)cabi_runtime_write(message,(uint32_t)(sizeof(message)-1),1);
    cabi_runtime_abort(125);
}
