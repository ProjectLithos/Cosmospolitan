/* BSD-3-Clause. Shared native admission checks, before any managed code runs. */
#ifndef COSMOS_CABI_APPLICATION_STARTUP_H
#define COSMOS_CABI_APPLICATION_STARTUP_H
#include "runtime_contract.h"
#define CABI_APPLICATION_FEATURES (CABI_FEATURE_BOOTSTRAP | CABI_FEATURE_CONSOLE_WRITE | CABI_FEATURE_MANAGED_RUNTIME)
#define CABI_STARTUP_INPUT 1u
#define CABI_STARTUP_OUTPUT 2u
#define CABI_STARTUP_ERROR 4u
static inline int cabi_application_range(uint64_t at, uint64_t bytes, const cabi_info *i) {
    return at >= i->user_min && at < i->user_end && bytes <= i->user_end-at;
}
static inline int64_t cabi_application_check_info(const cabi_info *i, uint32_t arch, uint64_t required) {
    if (!i || (arch!=CABI_ARCH_X64 && arch!=CABI_ARCH_ARM64) || i->size!=sizeof(*i) ||
        i->major!=CABI_MAJOR || i->minor!=CABI_MINOR || i->architecture!=arch ||
        (i->features&required)!=required || i->page_shift<12 || i->page_shift>16 ||
        i->user_min>=i->user_end || (arch==CABI_ARCH_X64 && i->user_end>UINT64_C(0x800000000000)))
        return CABI_STATUS_ABI_MISMATCH;
    const uint64_t page=UINT64_C(1)<<i->page_shift;
    return i->user_min<page || (i->user_min&(page-1)) || (i->user_end&(page-1))
        ? CABI_STATUS_ABI_MISMATCH : CABI_STATUS_OK;
}
static inline int64_t cabi_application_check_startup(const cabi_startup *s, const cabi_info *i,
    uint32_t arch, uint64_t required, unsigned handles) {
    if (!s || !i) return CABI_STATUS_INVALID_ARGUMENT;
    int64_t status=cabi_application_check_info(i,arch,required);
    if (status) return status;
    if (s->size!=sizeof(*s) || s->major!=CABI_MAJOR || s->minor!=CABI_MINOR ||
        s->reserved || s->page_size!=(UINT64_C(1)<<i->page_shift)) return CABI_STATUS_ABI_MISMATCH;
    if (((handles&CABI_STARTUP_INPUT) && !s->stdin_handle) ||
        ((handles&CABI_STARTUP_OUTPUT) && !s->stdout_handle) ||
        ((handles&CABI_STARTUP_ERROR) && !s->stderr_handle)) return CABI_STATUS_BAD_HANDLE;
    if (!s->argc || s->argc>256 || s->envc>256-s->argc) return CABI_STATUS_INVALID_ARGUMENT;
    if ((s->argv&7u) || (s->envp&7u) || !cabi_application_range(s->argv,((uint64_t)s->argc+1)*8,i) ||
        !cabi_application_range(s->envp,((uint64_t)s->envc+1)*8,i)) return CABI_STATUS_INVALID_ADDRESS;
    return CABI_STATUS_OK;
}
/* Validate the pointer before dereferencing the startup record. Mapping validity
 * is guaranteed by the admitting kernel, not by this arithmetic check. */
static inline int64_t cabi_application_negotiate(const cabi_startup *s, cabi_managed_trap trap,
    uint32_t arch, uint64_t required, unsigned handles) {
    if (!s || !trap) return CABI_STATUS_INVALID_ARGUMENT;
    cabi_info i={0};
    int64_t status=trap(CABI_CALL_ABI_QUERY,(uintptr_t)&i,sizeof(i),0,0,0,0);
    if (status) return status;
    status=cabi_application_check_info(&i,arch,required);
    if (status) return status;
    uint64_t at=(uintptr_t)s;
    if ((at&7u) || !cabi_application_range(at,sizeof(*s),&i)) return CABI_STATUS_INVALID_ADDRESS;
    return cabi_application_check_startup(s,&i,arch,required,handles);
}
#endif
