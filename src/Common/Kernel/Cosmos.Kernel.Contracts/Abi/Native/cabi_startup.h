/* CABI startup block construction. BSD-3-Clause. */
#ifndef CABI_STARTUP_H
#define CABI_STARTUP_H
#include "cabi.h"
#define CABI_STARTUP_MAX_STRINGS 256u
#define CABI_STARTUP_MAX_BYTES 65536u
/* Trusted snapshots of user arguments, excluding NUL terminators. */
typedef struct { const uint8_t *bytes; size_t length; } cabi_string;
typedef struct {
    const cabi_string *argv, *envp;
    uint32_t argc, envc;
    uint64_t stdin_handle, stdout_handle, stderr_handle, parent_endpoint;
    uint64_t user_base, user_min, user_end, page_size;
} cabi_startup_request;
/* Caller supplies a supervisor-only scratch buffer distinct from input.
 * All string/address/size checks precede output. Map the result read-only
 * into a new process at user_base, after rounding up to complete pages. */
int64_t cabi_startup_build(const cabi_startup_request *r,uint8_t *output,
    size_t capacity,size_t *written);
#endif
