#ifndef CABI_DISPATCH_H
#define CABI_DISPATCH_H
#include "cabi.h"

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
} cabi_provider;

/* One entry from a trusted architecture trap; all six slots are u64. */
int64_t cabi_dispatch(const cabi_provider *provider, uint64_t number, const uint64_t args[6]);
#endif
