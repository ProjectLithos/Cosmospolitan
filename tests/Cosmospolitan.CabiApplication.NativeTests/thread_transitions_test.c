#include <assert.h>
#include <setjmp.h>
#include <stdio.h>
#include "image_layout.h"
extern volatile uint32_t RhpTrapThreads;
void RhpPInvoke(void *);
void RhpPInvokeReturn(void *);
void RhpReversePInvoke(void *);
void RhpReversePInvokeReturn(void *);
void RhpGcPoll(void);
static uint64_t frames[8];
static jmp_buf failure;
uint32_t cabi_runtime_stack_bounds(uint64_t *lo,uint64_t *hi) {
    *lo=(uintptr_t)frames; *hi=(uintptr_t)(frames+8); return 1;
}
_Noreturn void RhpFallbackFailFast(void) { longjmp(failure,1); }
#define REJECT(expr) do { if (setjmp(failure)==0) { expr; assert(0); } } while(0)
int main(void) {
    RhpGcPoll();
    RhpReversePInvoke(frames+1); RhpPInvoke(frames+2);
    RhpReversePInvoke(frames+3);
    REJECT(RhpPInvokeReturn(frames+2));
    REJECT(RhpReversePInvoke(frames+1));
    RhpReversePInvokeReturn(frames+3); RhpPInvokeReturn(frames+2);
    RhpReversePInvokeReturn(frames+1);
    REJECT(RhpPInvokeReturn(frames+1)); REJECT(RhpPInvoke(NULL));
    RhpTrapThreads=1; REJECT(RhpGcPoll()); REJECT(RhpPInvoke(frames+1));
    RhpTrapThreads=0; RhpGcPoll();
    puts("PASS: nested transitions, mismatch rejection, invalid frames and GC trap rejection");
    return 0;
}
