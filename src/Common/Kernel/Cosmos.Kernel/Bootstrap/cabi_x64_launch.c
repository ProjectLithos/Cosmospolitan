/* BSD-3-Clause. Initial register state for the freestanding CABI profile. */
#include "cabi_x64_launch.h"
#include "cabi_x64_entry.h"
#if defined(__x86_64__)
int cabi_x64_initial_context(uint64_t entry, uint64_t stack, uint64_t startup,
    uint64_t *words, size_t count)
{
    if (!words || count != CABI_LAUNCH_WORDS ||
        entry < CABI_X64_USER_MIN || entry >= CABI_X64_USER_END ||
        stack <= CABI_X64_USER_MIN || stack >= CABI_X64_USER_END || (stack & 15u) ||
        startup < CABI_X64_USER_MIN || startup >= CABI_X64_USER_END || (startup & 7u)) return 0;
    for (size_t i = 0; i < count; ++i) words[i] = 0;
    words[CABI_LAUNCH_RDI] = startup;
    words[CABI_LAUNCH_RSP] = stack;
    words[CABI_LAUNCH_RIP] = entry;
    words[CABI_LAUNCH_RFLAGS] = CABI_X64_RETURN_FLAGS;
    return 1;
}
#endif
