/* Host-only native single-thread monitor tests. BSD-3-Clause. */
#include <assert.h>
#include <setjmp.h>
#include <stdint.h>
#include <stdlib.h>
#include <stdio.h>
#include "runtime_services.h"
uintptr_t cabi_monitor_create(void);
void cabi_monitor_destroy(uintptr_t);
void cabi_monitor_acquire(uintptr_t);
void cabi_monitor_release(uintptr_t);
void cabi_monitor_wait(uintptr_t);
int32_t cabi_monitor_timed_wait(uintptr_t,int32_t);
static jmp_buf failure;
int64_t cabi_runtime_write(const uint8_t *p,uint32_t n,uint32_t e){(void)p;(void)n;(void)e;return 0;}
_Noreturn void cabi_runtime_abort(int32_t code){assert(code==CABI_APP_EXIT_FATAL);longjmp(failure,1);}
#define REJECT(expr) do {if(!setjmp(failure)){expr;assert(!"expected failure");}}while(0)
int main(void){
    uintptr_t a=cabi_monitor_create(), b=cabi_monitor_create(); assert(a && b && a!=b);
    cabi_monitor_acquire(a);cabi_monitor_acquire(b);
    REJECT(cabi_monitor_acquire(a)); REJECT(cabi_monitor_destroy(a));
    assert(cabi_monitor_timed_wait(a,0)==0); REJECT(cabi_monitor_wait(a));
    REJECT(cabi_monitor_timed_wait(a,1));
    cabi_monitor_release(a);cabi_monitor_release(b);
    REJECT(cabi_monitor_release(a)); REJECT(cabi_monitor_timed_wait(a,0));
    cabi_monitor_destroy(a);cabi_monitor_destroy(b);
    uintptr_t tokens[256];for(unsigned i=0;i<256;i++){tokens[i]=cabi_monitor_create();assert(tokens[i] && tokens[i]!=a && tokens[i]!=b);}
    assert(!cabi_monitor_create()); REJECT(cabi_monitor_acquire(a));
    for(unsigned i=0;i<256;i++)cabi_monitor_destroy(tokens[i]);
    assert(cabi_monitor_create());puts("single-thread monitor PASS");return 0;
}
