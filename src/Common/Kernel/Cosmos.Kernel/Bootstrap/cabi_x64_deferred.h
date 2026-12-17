/* BSD-3-Clause. Scheduler-owned syscall handoff; not an interrupt installer. */
#ifndef COSMOS_CABI_X64_DEFERRED_H
#define COSMOS_CABI_X64_DEFERRED_H
#include "cabi_x64_entry.h"
/* Caller serializes access using the owning scheduler context. No allocations,
 * blocking, user-pointer dereferences or callbacks occur in this transport.
 * The worker must hold a process lifetime reference until completion, and
 * must not allow mapping changes while validating/copying user buffers. */
enum cabi_deferred_phase { CABI_DEFER_IDLE, CABI_DEFER_PENDING,
    CABI_DEFER_CLAIMED, CABI_DEFER_READY, CABI_DEFER_CANCEL_PENDING,
    CABI_DEFER_TERMINAL };
typedef struct {
    cabi_x64_frame frame;
    uint64_t owner, ticket, phase, exit_code;
} cabi_x64_deferred;
_Static_assert(sizeof(cabi_x64_deferred)==22*8,"private deferred layout");
/* Input frame is a trusted kernel snapshot. Selectors must come from the
 * installed per-CPU descriptor policy, never from application arguments. */
int cabi_deferred_capture(cabi_x64_deferred *s,uint64_t owner,
    const cabi_x64_frame *f,uint64_t cs,uint64_t ss);
/* Request words: ticket, call number, six ABI arguments. */
int cabi_deferred_claim(cabi_x64_deferred *s,uint64_t owner,uint64_t *request,size_t count);
/* A normal result is a signed status <=0. Exit disposition is valid only
 * for a well-formed ProcessExit. Cancellation wins over worker completion. */
int cabi_deferred_complete(cabi_x64_deferred *s,uint64_t owner,uint64_t ticket,
    int64_t status,int exit_requested);
int cabi_deferred_cancel(cabi_x64_deferred *s,uint64_t owner);
/* Return a frame exactly once. The caller must separately validate the live
 * mappings, descriptors, xstate and CPU entry state before executing IRETQ. */
int cabi_deferred_resume(cabi_x64_deferred *s,uint64_t owner,uint64_t ticket,
    cabi_x64_frame *f,uint64_t cs,uint64_t ss);
#endif
