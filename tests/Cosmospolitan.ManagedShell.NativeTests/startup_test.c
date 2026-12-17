/* Host-only tests: do not execute the CABI syscall instruction. */
#include <assert.h>
#include <stdio.h>
#include "managed_entry.h"
int main(void) {
    cabi_startup s={80,1,0,1,0,0x1050,0x1060,2,1,1,0,4096,0};
    cabi_info i={40,1,0,CABI_ARCH_X64,12,MANAGED_SHELL_FEATURES,4096,UINT64_C(0x800000000000)};
    assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==0);
    i.architecture=CABI_ARCH_ARM64;
    assert(cabi_managed_check(&s,&i,CABI_ARCH_ARM64)==0);
    assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_ABI_MISMATCH);
    i.architecture=CABI_ARCH_X64;
    for(unsigned bit=0;bit<11;++bit) if(MANAGED_SHELL_FEATURES&(UINT64_C(1)<<bit)) {
        i.features=MANAGED_SHELL_FEATURES&~(UINT64_C(1)<<bit);
        assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_ABI_MISMATCH);
    }
    i.features=MANAGED_SHELL_FEATURES;
    s.stdin_handle=0; assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_BAD_HANDLE); s.stdin_handle=2;
    s.envc=256; assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_INVALID_ARGUMENT); s.envc=0;
    s.argv=i.user_end-8; assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_INVALID_ADDRESS); s.argv=0x1050;
    s.envp=0x1061; assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_INVALID_ADDRESS); s.envp=0x1060;
    s.reserved=1; assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_ABI_MISMATCH); s.reserved=0;
    s.page_size=8192; assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_ABI_MISMATCH); s.page_size=4096;
    i.page_shift=64; assert(cabi_managed_check(&s,&i,CABI_ARCH_X64)==CABI_STATUS_ABI_MISMATCH);
    puts("PASS: managed bootstrap feature negotiation, architecture, startup handles, bounded vectors and page policy");
}
