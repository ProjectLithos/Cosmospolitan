/* BSD-3-Clause. Host tests inject a trap; no native syscall is executed. */
#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "application_startup.h"
#include "runtime_services.h"

static unsigned initialized,ran,shutdowns,trap_calls,write_mode,yields;
static uint64_t written,expected_handle=1;
static int fail_init;
static cabi_info offered={40,1,0,CABI_ARCH_X64,12,CABI_APPLICATION_FEATURES,4096,UINT64_C(0x800000000000)};
static int64_t trap(uint32_t number,uint64_t a,uint64_t b,uint64_t c,uint64_t d,uint64_t e,uint64_t f) {
    (void)e; (void)f;
    ++trap_calls;
    if (number==CABI_CALL_ABI_QUERY) { assert(b==sizeof(offered)); *(cabi_info *)(uintptr_t)a=offered; return 0; }
    if (number==CABI_CALL_CLOCK_MONOTONIC) { assert(a && !b && !c && !d); if (write_mode==1) return CABI_STATUS_IO_ERROR; *(uint64_t *)(uintptr_t)a=123456789; return 0; }
    if (number==CABI_CALL_THREAD_YIELD) { assert(!a && !b && !c && !d && !e && !f); ++yields; return CABI_STATUS_NOT_SUPPORTED; }
    assert(number==CABI_CALL_CONSOLE_WRITE && a==expected_handle && b && c>0 && c<=1024 && d);
    if (write_mode==1) return CABI_STATUS_IO_ERROR;
    uint64_t *done=(uint64_t *)(uintptr_t)d;
    if (write_mode==2) { *done=0; return 0; }
    if (write_mode==3) { *done=c+1; return 0; }
    *done=c>17?17:c; written+=*done; return 0;
}
int32_t cabi_runtime_initialize(const cabi_startup *s,cabi_managed_trap t,uint32_t arch) {
    assert(s && t==trap && arch==CABI_ARCH_X64);
    ++initialized;
    assert(cabi_runtime_used()==0);
    return fail_init?CABI_APP_EXIT_MODULE_TABLE:0;
}
void cabi_runtime_shutdown(void) { ++shutdowns; }
static int32_t application(const cabi_startup *s,cabi_managed_trap t,uint32_t arch) {
    assert(initialized==1 && s && t==trap && arch==CABI_ARCH_X64);
    ++ran;
    assert(RhYield()==0 && yields==1);
    assert(cabi_managed_runtime_run(s,t,arch,application)==CABI_APP_EXIT_RUNTIME_ARGUMENTS); /* recursive entry refused */
    assert(cabi_runtime_alloc_pages(0,CABI_RUNTIME_GC_PAGES)==NULL);
    assert(cabi_runtime_alloc_pages(UINT32_MAX,CABI_RUNTIME_GC_PAGES)==NULL);
    assert(cabi_runtime_alloc_pages(1,99)==NULL);
    uint8_t *p=cabi_runtime_alloc_pages(3,CABI_RUNTIME_GC_PAGES);
    uint8_t *q=cabi_runtime_alloc_pages(2,CABI_RUNTIME_METADATA_PAGES);
    assert(p && q && p!=q && ((uintptr_t)p%4096)==0 && ((uintptr_t)q%4096)==0);
    assert(cabi_runtime_used()==5*4096);
    void *head=NULL;
    assert(cabi_runtime_find_pages(p+8193,&head)==CABI_RUNTIME_GC_PAGES && head==p);
    assert(cabi_runtime_find_pages(q+4097,&head)==CABI_RUNTIME_METADATA_PAGES && head==q);
    assert(cabi_runtime_find_pages(NULL,&head)==0 && !head);
    assert(cabi_runtime_is_arena(p) && cabi_runtime_is_arena(q+4097) && !cabi_runtime_is_arena(&head));
    assert(!cabi_runtime_free_pages(p+4096,CABI_RUNTIME_GC_PAGES));
    assert(!cabi_runtime_free_pages(p,CABI_RUNTIME_METADATA_PAGES));
    for (size_t i=0;i<3*4096;++i) assert(p[i]==0);
    p[0]=0xaa; p[12287]=0xbb;
    assert(cabi_runtime_free_pages(p,CABI_RUNTIME_GC_PAGES));
    assert(!cabi_runtime_free_pages(p,CABI_RUNTIME_GC_PAGES));
    assert(cabi_runtime_is_arena(p) && !cabi_runtime_find_pages(p,NULL));
    uint8_t *r=cabi_runtime_alloc_pages(3,CABI_RUNTIME_GC_PAGES);
    assert(r==p && r[0]==0 && r[12287]==0);
    assert(cabi_runtime_free_pages(r,CABI_RUNTIME_GC_PAGES));
    assert(cabi_runtime_free_pages(q,CABI_RUNTIME_METADATA_PAGES));
    assert(cabi_runtime_used()==0);
    uint8_t *b=cabi_runtime_bootstrap_alloc(17), *b2=cabi_runtime_bootstrap_alloc(9);
    assert(b && b2 && b2>=b+17 && (uintptr_t)b%8==0 && (uintptr_t)b2%8==0);
    assert(cabi_runtime_find_pages(b,&head)==CABI_RUNTIME_BOOTSTRAP_PAGES && head);
    assert(!cabi_runtime_free_pages(head,CABI_RUNTIME_BOOTSTRAP_PAGES));
    assert(cabi_runtime_used()==4096);
    assert(!cabi_runtime_bootstrap_alloc(UINT32_MAX));
    uint32_t remaining=(uint32_t)((cabi_runtime_capacity()-cabi_runtime_used())/4096);
    void *full=cabi_runtime_alloc_pages(remaining,CABI_RUNTIME_METADATA_PAGES);
    assert(full && cabi_runtime_used()==cabi_runtime_capacity());
    assert(!cabi_runtime_alloc_pages(1,CABI_RUNTIME_GC_PAGES));
    assert(cabi_runtime_free_pages(full,CABI_RUNTIME_METADATA_PAGES));
    uint8_t overlap[]={0,1,2,3,4,5,6,7};
    cabi_runtime_move(overlap+2,overlap,6); assert(overlap[2]==0 && overlap[7]==5);
    cabi_runtime_move(overlap,overlap+2,6); assert(overlap[0]==0 && overlap[5]==5);
    cabi_runtime_fill(overlap,42,8); for (unsigned i=0;i<8;++i) assert(overlap[i]==42);
    static uint8_t message[2500]; memset(message,'a',sizeof(message));
    written=0; expected_handle=1;
    assert(cabi_runtime_write(message,sizeof(message),0)==0 && written==sizeof(message));
    expected_handle=3; assert(cabi_runtime_write(message,1,1)==0);
    unsigned before=trap_calls; message[2499]=0xff;
    assert(cabi_runtime_write(message,sizeof(message),0)==CABI_STATUS_NOT_SUPPORTED && trap_calls==before);
    assert(cabi_runtime_write(NULL,1,0)==CABI_STATUS_INVALID_ARGUMENT);
    expected_handle=1;
    for (write_mode=1;write_mode<=3;++write_mode) assert(cabi_runtime_write(message,1,0)==CABI_STATUS_IO_ERROR);
    write_mode=0;
    uint64_t now=0; assert(cabi_runtime_monotonic(&now)==0 && now==123456789);
    write_mode=1; now=42; assert(cabi_runtime_monotonic(&now)==CABI_STATUS_IO_ERROR && now==42);
    write_mode=0;
    assert(cabi_runtime_monotonic(NULL)==CABI_STATUS_INVALID_ARGUMENT);
    assert(cabi_runtime_write(NULL,0,0)==0);
    return 42;
}
int main(int argc,char **argv) {
    fail_init=argc>1 && strcmp(argv[1],"fail-init")==0;
    cabi_startup s={80,1,0,1,0,0x1050,0x1060,0,1,3,0,4096,0};
    assert(cabi_application_negotiation_exit(CABI_STATUS_ABI_MISMATCH)==1416);
    assert(cabi_application_negotiation_exit(CABI_STATUS_INVALID_ADDRESS)==1409);
    unsigned output_handles=CABI_STARTUP_OUTPUT|CABI_STARTUP_ERROR;
    assert(cabi_application_check_startup(&s,&offered,CABI_ARCH_X64,CABI_APPLICATION_FEATURES,output_handles)==0);
    assert(cabi_application_check_startup(&s,&offered,CABI_ARCH_X64,CABI_APPLICATION_FEATURES,output_handles|CABI_STARTUP_INPUT)==CABI_STATUS_BAD_HANDLE);
    for (unsigned bit=0;bit<11;++bit) if (CABI_APPLICATION_FEATURES&(UINT64_C(1)<<bit)) {
        offered.features=CABI_APPLICATION_FEATURES&~(UINT64_C(1)<<bit);
        assert(cabi_application_negotiate(&s,trap,CABI_ARCH_X64,CABI_APPLICATION_FEATURES,output_handles)==CABI_STATUS_ABI_MISMATCH);
    }
    offered.features=CABI_APPLICATION_FEATURES;
    assert(cabi_application_negotiate((cabi_startup *)(uintptr_t)8,trap,CABI_ARCH_X64,CABI_APPLICATION_FEATURES,output_handles)==CABI_STATUS_INVALID_ADDRESS);
    assert(cabi_application_negotiate(&s,trap,CABI_ARCH_X64,CABI_APPLICATION_FEATURES,output_handles)==0);
    offered.page_shift=64;
    assert(cabi_application_negotiate(&s,trap,CABI_ARCH_X64,CABI_APPLICATION_FEATURES,output_handles)==CABI_STATUS_ABI_MISMATCH);
    offered.page_shift=12;
    assert(!cabi_runtime_alloc_pages(1,CABI_RUNTIME_GC_PAGES));
    assert(cabi_managed_runtime_run(&s,trap,CABI_ARCH_X64,application)==(fail_init?CABI_APP_EXIT_MODULE_TABLE:42));
    assert(initialized==1 && ran==(unsigned)!fail_init && shutdowns==(unsigned)!fail_init);
    assert(cabi_managed_runtime_run(&s,trap,CABI_ARCH_X64,application)==CABI_APP_EXIT_RUNTIME_ARGUMENTS);
    assert(!cabi_runtime_alloc_pages(1,CABI_RUNTIME_GC_PAGES));
    assert(cabi_runtime_write((const uint8_t *)"x",1,0)==CABI_STATUS_INVALID_ARGUMENT);
    puts(fail_init?"PASS: failed initialization never invokes managed callback":"PASS: CABI negotiation, process arena, bootstrap allocation, console, lifecycle");
    return 0;
}
