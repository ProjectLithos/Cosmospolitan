/* BSD-3-Clause. Host-only validation with the production CABI parser. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "cabi_image.h"
#include "application_startup.h"
int main(int argc,char **argv) {
    if (argc!=3) return 2;
    uint32_t arch=!strcmp(argv[1],"x64")?CABI_ARCH_X64:!strcmp(argv[1],"arm64")?CABI_ARCH_ARM64:0;
    if (!arch) return 2;
    FILE *file = NULL;
#if defined(_WIN32) && defined(_MSC_VER)
    /* Use the Microsoft CRT's checked file-opening interface on Windows. */
    if (fopen_s(&file, argv[2], "rb") != 0 || file == NULL) return 2;
#else
    file = fopen(argv[2], "rb");
    if (file == NULL) return 2;
#endif
    if (fseek(file,0,SEEK_END)) { fclose(file); return 2; }
    long length=ftell(file);
    if (length<=0 || length>64*1024*1024 || fseek(file,0,SEEK_SET)) { fclose(file); return 2; }
    uint8_t *bytes=malloc((size_t)length); if (!bytes) { fclose(file); return 2; }
    size_t got=fread(bytes,1,(size_t)length,file); fclose(file);
    cabi_elf_policy policy={CABI_IMAGE_PAGE,CABI_IMAGE_RESERVED,CABI_APPLICATION_FEATURES,
        (CABI_IMAGE_MAX_PAGES-CABI_IMAGE_STACK_PAGES-1)*UINT64_C(4096),arch,12};
    cabi_elf_plan plan;
    int64_t status=got==(size_t)length?cabi_elf_validate(bytes,got,&policy,&plan):CABI_STATUS_IO_ERROR;
    free(bytes);
    if (!status && plan.required_features!=CABI_APPLICATION_FEATURES) status=CABI_STATUS_ABI_MISMATCH;
    if (status) { fprintf(stderr,"CABI application layout rejected: %lld\n",(long long)status); return 1; }
    printf("PASS: CABI application ELF structure, %llu mapped bytes; not guest admission\n",(unsigned long long)plan.mapped_bytes);
    return 0;
}
