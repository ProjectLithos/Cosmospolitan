/* Validate actual independently linked Shell ELF files. BSD-3-Clause. */
#include "cabi_elf.h"
#include "shell.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
static void check(const char *path,uint32_t arch){
    FILE *file=fopen(path,"rb");assert(file);
    assert(!fseek(file,0,SEEK_END));long size=ftell(file);assert(size>0 && size<1024*1024);
    rewind(file);uint8_t *data=malloc((size_t)size);assert(data);
    assert(fread(data,1,(size_t)size,file)==(size_t)size);assert(!fclose(file));
    cabi_elf_policy policy={4096,UINT64_C(0x800000000000),SHELL_REQUIRED,UINT64_C(4)*1024*1024,arch,12};
    cabi_elf_plan plan;
    assert(cabi_elf_validate(data,(size_t)size,&policy,&plan)==0);
    assert(plan.required_features==SHELL_REQUIRED && plan.count==3 && plan.entry==0x400000);
    policy.available_features=CABI_FEATURE_BOOTSTRAP|CABI_FEATURE_CONSOLE_WRITE;
    assert(cabi_elf_validate(data,(size_t)size,&policy,&plan)==CABI_STATUS_ABI_MISMATCH);
    policy.available_features=SHELL_REQUIRED;policy.architecture=arch==CABI_ARCH_X64?CABI_ARCH_ARM64:CABI_ARCH_X64;
    assert(cabi_elf_validate(data,(size_t)size,&policy,&plan)==CABI_STATUS_ABI_MISMATCH);
    free(data);
}
int main(int argc,char **argv){assert(argc==3);check(argv[1],CABI_ARCH_X64);check(argv[2],CABI_ARCH_ARM64);puts("Actual linked Shell ELF validation and capability rejection: PASS");return 0;}
