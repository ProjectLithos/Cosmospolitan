/* Host-only structural check using the production CABI ELF parser. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "cabi_elf.h"
#include "managed_entry.h"
int main(int argc,char **argv) {
    if (argc!=3) return 2;
    uint32_t arch=!strcmp(argv[1],"x86_64")?CABI_ARCH_X64:!strcmp(argv[1],"aarch64")?CABI_ARCH_ARM64:0;
    if (!arch) return 2;
    FILE *f=fopen(argv[2],"rb"); if (!f) return 2;
    if (fseek(f,0,SEEK_END)) { fclose(f); return 2; }
    long n=ftell(f); if (n<=0 || n>64*1024*1024 || fseek(f,0,SEEK_SET)) { fclose(f); return 2; }
    uint8_t *bytes=malloc((size_t)n); if (!bytes) { fclose(f); return 2; }
    size_t got=fread(bytes,1,(size_t)n,f); fclose(f);
    cabi_elf_plan plan;
    cabi_elf_policy policy={4096,UINT64_C(0x800000000000),MANAGED_SHELL_FEATURES,64*1024*1024,arch,12};
    int64_t status=got==(size_t)n?cabi_elf_validate(bytes,got,&policy,&plan):CABI_STATUS_IO_ERROR;
    free(bytes);
    if (!status && plan.required_features!=MANAGED_SHELL_FEATURES) status=CABI_STATUS_ABI_MISMATCH;
    if (status) { fprintf(stderr,"CABI managed ELF rejected: %lld\n",(long long)status); return 1; }
    printf("CABI structural validation PASS: entry=0x%llx mapped=%llu features=0x%llx (not runtime admission)\n",
        (unsigned long long)plan.entry,(unsigned long long)plan.mapped_bytes,(unsigned long long)plan.required_features);
    return 0;
}
