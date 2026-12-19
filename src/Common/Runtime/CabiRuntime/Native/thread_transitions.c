/* BSD-3-Clause. Execution boundaries for the single admitted CABI thread.
 * Compiler frame addresses are opaque: the shared collector scans the live
 * stack and saved registers, rather than interpreting host Thread objects. */
#include "image_layout.h"
extern _Noreturn void RhpFallbackFailFast(void);
/* NativeAOT-generated polls read this data symbol, not a function address.
 * Collection is synchronous on this one execution context; no peer traps. */
volatile uint32_t RhpTrapThreads = 0;
#define MAX_TRANSITIONS 256u
struct transition { uintptr_t frame; uint32_t reverse; };
static struct transition transitions[MAX_TRANSITIONS];
static uint32_t depth;
static void enter(void *frame,uint32_t reverse) {
    uint64_t low=0,high=0;
    uintptr_t at=(uintptr_t)frame;
    if (!cabi_runtime_stack_bounds(&low,&high) || at<low || at>=high ||
        (at&7u) || depth>=MAX_TRANSITIONS || RhpTrapThreads)
        RhpFallbackFailFast();
    for (uint32_t i=0;i<depth;++i)
        if (transitions[i].frame==at) RhpFallbackFailFast();
    transitions[depth++]=(struct transition){at,reverse};
}
static void leave(void *frame,uint32_t reverse) {
    if (!depth || transitions[depth-1].frame!=(uintptr_t)frame ||
        transitions[depth-1].reverse!=reverse || RhpTrapThreads)
        RhpFallbackFailFast();
    transitions[--depth]=(struct transition){0,0};
}
void RhpPInvoke(void *frame) { enter(frame,0); }
void RhpPInvokeReturn(void *frame) { leave(frame,0); }
void RhpReversePInvoke(void *frame) { enter(frame,1); }
void RhpReversePInvokeReturn(void *frame) { leave(frame,1); }
/* An asynchronous trap is outside the current execution profile. Never
 * silently continue if one is requested. Normal polls do not collect. */
void RhpGcPoll(void) { if (RhpTrapThreads) RhpFallbackFailFast(); }
