/* BSD-3-Clause. No runtime initialization until CABI negotiation succeeds. */
#include "managed_entry.h"
static int range(uint64_t at, uint64_t bytes, const cabi_info *info) {
    return at >= info->user_min && at < info->user_end && bytes <= info->user_end-at;
}
int64_t cabi_managed_check(const cabi_startup *s, const cabi_info *i, uint32_t arch) {
    if (!s || !i) return CABI_STATUS_INVALID_ARGUMENT;
    if ((arch!=CABI_ARCH_X64 && arch!=CABI_ARCH_ARM64) || i->size!=sizeof(*i) ||
        i->major!=CABI_MAJOR || i->minor!=CABI_MINOR || i->architecture!=arch ||
        (i->features&MANAGED_SHELL_FEATURES)!=MANAGED_SHELL_FEATURES ||
        i->page_shift<12 || i->page_shift>16 || i->user_min>=i->user_end ||
        (arch==CABI_ARCH_X64 && i->user_end>UINT64_C(0x800000000000))) return CABI_STATUS_ABI_MISMATCH;
    uint64_t page=UINT64_C(1)<<i->page_shift;
    if (i->user_min<page || (i->user_min&(page-1)) || (i->user_end&(page-1)) ||
        s->size!=sizeof(*s) || s->major!=CABI_MAJOR || s->minor!=CABI_MINOR ||
        s->reserved || s->page_size!=page) return CABI_STATUS_ABI_MISMATCH;
    if (!s->stdin_handle || !s->stdout_handle || !s->stderr_handle) return CABI_STATUS_BAD_HANDLE;
    if (!s->argc || s->argc>256 || s->envc>256-s->argc) return CABI_STATUS_INVALID_ARGUMENT;
    if ((s->argv&7u) || (s->envp&7u) || !range(s->argv,((uint64_t)s->argc+1)*8,i) ||
        !range(s->envp,((uint64_t)s->envc+1)*8,i)) return CABI_STATUS_INVALID_ADDRESS;
    return CABI_STATUS_OK;
}
