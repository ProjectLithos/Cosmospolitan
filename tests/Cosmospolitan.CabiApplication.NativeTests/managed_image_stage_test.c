/* Verify staging of real linked ELF fixtures, not execution. */
#include "cabi_image.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
static uint64_t get(const uint8_t *p, unsigned n) {
    uint64_t v=0; for(unsigned i=0;i<n;i++) v|=(uint64_t)p[i]<<(8*i); return v;
}
int main(int argc,char **argv) {
    assert(argc==3);
    FILE *f=NULL;
#if defined(_WIN32) && defined(_MSC_VER)
    assert(fopen_s(&f,argv[2],"rb")==0);
#else
    f=fopen(argv[2],"rb");
#endif
    assert(f && !fseek(f,0,SEEK_END)); long n=ftell(f); assert(n>64); rewind(f);
    uint8_t *image=malloc((size_t)n); assert(image && fread(image,1,(size_t)n,f)==(size_t)n); fclose(f);
    uint64_t w[CABI_IMAGE_WORDS]; uint8_t startup[CABI_IMAGE_PAGE];
    const uint8_t name[]="ManagedApplication.elf";
    uint32_t arch=strcmp(argv[1],"x64")==0?CABI_ARCH_X64:CABI_ARCH_ARM64;
    assert(cabi_prepare_image(image,(size_t)n,name,sizeof(name)-1,arch,w,CABI_IMAGE_WORDS,startup,sizeof(startup))==0);
    assert(w[6]==(CABI_FEATURE_BOOTSTRAP|CABI_FEATURE_CONSOLE_WRITE|CABI_FEATURE_MANAGED_RUNTIME));
    assert(w[1]==CABI_IMAGE_STACK_TOP && w[2]==CABI_IMAGE_STARTUP && w[7]==16);
    assert(get(startup+32,8)==0 && get(startup+40,8)==0 && get(startup+48,8)==0);
    assert(!strcmp((char*)startup+get(startup+80,8)-CABI_IMAGE_STARTUP,(const char*)name));
    uint64_t pages=17; for(uint64_t i=0;i<w[4];i++) pages+=w[8+7*i+5]/4096;
    assert(pages==w[5] && pages<=CABI_IMAGE_MAX_PAGES);
    assert(cabi_prepare_shell_image(image,(size_t)n,arch,w,CABI_IMAGE_WORDS,startup,sizeof(startup))!=0);
    free(image); puts("PASS: managed ELF staging, startup identity, page accounting, no live handles"); return 0;
}
