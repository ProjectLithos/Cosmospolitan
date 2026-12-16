/* BSD-3-Clause. Trusted initial register image, not a live entry operation. */
#ifndef COSMOS_CABI_X64_LAUNCH_H
#define COSMOS_CABI_X64_LAUNCH_H
#include <stdint.h>
#include <stddef.h>
/* Index order is private to the kernel. All initial GPRs other than RDI/RSP
 * are zero; selectors and TLS are supplied only by the eventual CPU binding. */
enum { CABI_LAUNCH_RAX, CABI_LAUNCH_RBX, CABI_LAUNCH_RCX, CABI_LAUNCH_RDX,
       CABI_LAUNCH_RSI, CABI_LAUNCH_RDI, CABI_LAUNCH_RBP, CABI_LAUNCH_RSP,
       CABI_LAUNCH_R8, CABI_LAUNCH_R9, CABI_LAUNCH_R10, CABI_LAUNCH_R11,
       CABI_LAUNCH_R12, CABI_LAUNCH_R13, CABI_LAUNCH_R14, CABI_LAUNCH_R15,
       CABI_LAUNCH_RIP, CABI_LAUNCH_RFLAGS, CABI_LAUNCH_WORDS };
/* No mapping validation here: the owning address space must prove that
 * RIP is executable, RSP-1 writable and startup readable/non-writable. */
int cabi_x64_initial_context(uint64_t entry, uint64_t stack, uint64_t startup,
    uint64_t *words, size_t count);
#endif
