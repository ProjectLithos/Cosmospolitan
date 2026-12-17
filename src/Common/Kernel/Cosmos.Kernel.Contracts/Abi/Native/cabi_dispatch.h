#ifndef CABI_DISPATCH_H
#define CABI_DISPATCH_H
#include "cabi_process.h"

/* A trusted kernel supplies one provider per invocation, bound to the actual
 * current process. Never construct it from application data. Pin must validate
 * permissions and retain mappings until unpin, including across blocking I/O.
 * Returned pointer is a kernel-accessible alias. Provider must not return a
 * raw unchecked user pointer. All output pins are acquired before side effects.
 * No capability is advertised merely because a provider callback exists.
 */
typedef struct {
    void *context;
    cabi_info info;
    int64_t (*pin)(void *, uint64_t, size_t, int, void **, void **);
    void (*unpin)(void *, void *);
    int64_t (*clock_monotonic)(void *, uint64_t *);
    int64_t (*console_write)(void *, uint64_t, const uint8_t *, size_t, uint64_t *);
    /* Successful exit must transfer control to scheduler and never return. */
    int64_t (*process_exit)(void *, int32_t);
    int64_t (*handle_close)(void *, uint64_t);
    int64_t (*console_read)(void *, uint64_t, uint8_t *, size_t, uint64_t, uint64_t *);
    int64_t (*console_set_style)(void *, uint64_t, const cabi_console_style *);
    int64_t (*console_get_style)(void *, uint64_t, cabi_console_style *);
    int64_t (*console_clear)(void *, uint64_t);
    int64_t (*console_get_size)(void *, uint64_t, uint32_t *, uint32_t *);
    /* Spawn resolves the basename on trusted System storage, checks parent
     * handle rights, and publishes a child and its handle atomically on OK.
     * No child/handle may survive a failed spawn. Pointers are borrowed only
     * during this callback. Wait returns a stable terminal result; it does
     * not consume it. Close releases the process handle, not the child. */
    int64_t (*process_spawn)(void *, const cabi_spawn_header *, const uint8_t *, size_t, uint64_t *);
    int64_t (*process_wait)(void *, uint64_t, uint64_t, cabi_wait_result *);
    int64_t (*process_get_id)(void *, uint64_t *);
    /* Optional draft structured console profile. Providers own typed handle
     * checks, blocking wait and current screen bounds; no raw user pointers. */
    int64_t (*console_read_key)(void *, uint64_t, uint64_t, cabi_console_key *);
    int64_t (*console_get_cursor)(void *, uint64_t, cabi_console_cursor *);
    int64_t (*console_set_cursor)(void *, uint64_t, uint32_t, uint32_t);
    int64_t (*console_edit_control)(void *, uint64_t, uint32_t);
} cabi_provider;

/* One entry from a trusted architecture trap; all six slots are u64. */
int64_t cabi_dispatch(const cabi_provider *provider, uint64_t number, const uint64_t args[6]);
#endif
