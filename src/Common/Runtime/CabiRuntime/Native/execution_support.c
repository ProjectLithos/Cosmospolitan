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
    cabi_runtime_abort(CABI_APP_EXIT_FATAL);
}

/* Single-thread application monitor. Opaque generation tokens never alias a
 * retired monitor. No host-library calls, heap allocation or kernel locks. */
#define CABI_MONITOR_SLOTS 256u
static struct { uintptr_t token; unsigned held; } monitors[CABI_MONITOR_SLOTS];
static uintptr_t next_monitor_token=1;
static unsigned monitor_slot(uintptr_t token) {
    if (token) for (unsigned i=0;i<CABI_MONITOR_SLOTS;i++)
        if (monitors[i].token==token) return i;
    RhpFallbackFailFast();
}
uintptr_t cabi_monitor_create(void) {
    if (!next_monitor_token || next_monitor_token==UINTPTR_MAX) return 0;
    for (unsigned i=0;i<CABI_MONITOR_SLOTS;i++) if (!monitors[i].token) {
        monitors[i].held=0;
        return monitors[i].token=next_monitor_token++;
    }
    return 0;
}
void cabi_monitor_destroy(uintptr_t token) {
    unsigned i=monitor_slot(token);
    if (monitors[i].held) RhpFallbackFailFast();
    monitors[i].token=0;
}
void cabi_monitor_acquire(uintptr_t token) {
    unsigned i=monitor_slot(token);
    if (monitors[i].held) RhpFallbackFailFast();
    monitors[i].held=1;
}
void cabi_monitor_release(uintptr_t token) {
    unsigned i=monitor_slot(token);
    if (!monitors[i].held) RhpFallbackFailFast();
    monitors[i].held=0;
}
/* No peer can signal a blocking wait in this profile. Only an immediate
 * timeout is implemented; reject blocking waits instead of faking success. */
int32_t cabi_monitor_timed_wait(uintptr_t token,int32_t milliseconds) {
    unsigned i=monitor_slot(token);
    if (!monitors[i].held || milliseconds!=0) RhpFallbackFailFast();
    return 0;
}
void cabi_monitor_wait(uintptr_t token) {
    (void)cabi_monitor_timed_wait(token,-1);
}
