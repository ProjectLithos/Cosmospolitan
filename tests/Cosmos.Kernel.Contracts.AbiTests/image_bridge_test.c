#include "cabi_image.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
static uint64_t get(const uint8_t *p,unsigned n) {uint64_t v=0;for(unsigned i=0;i<n;i++) v|=(uint64_t)p[i]<<(8*i);return v;}
static void put(uint8_t *p,uint64_t v,unsigned n) {for(unsigned i=0;i<n;i++){p[i]=(uint8_t)v;v>>=8;}}
int main(int argc,char **argv) {
    assert(argc==3);
    for(int i=1;i<argc;i++) {
        FILE *f=fopen(argv[i],"rb"); assert(f); assert(!fseek(f,0,SEEK_END)); long length=ftell(f); assert(length>64); rewind(f);
        uint8_t *image=malloc((size_t)length); assert(image && fread(image,1,(size_t)length,f)==(size_t)length); fclose(f);
        uint64_t words[CABI_IMAGE_WORDS];uint8_t startup[CABI_IMAGE_PAGE];const uint8_t name[]="Shell.elf";
        uint32_t arch=i==1?CABI_ARCH_X64:CABI_ARCH_ARM64;
        assert(!cabi_prepare_image(image,(size_t)length,name,sizeof(name)-1,arch,words,CABI_IMAGE_WORDS,startup,sizeof(startup)));
        assert(words[0]>=4096 && words[1]==CABI_IMAGE_STACK_TOP && words[2]==CABI_IMAGE_STARTUP && words[3]==4096 && words[4]>0 && words[7]==16);
        assert(get(startup,4)==80 && get(startup+8,4)==1 && get(startup+16,8)==CABI_IMAGE_STARTUP+80);
        assert(!strcmp((char *)startup+get(startup+80,8)-CABI_IMAGE_STARTUP,"Shell.elf"));
        assert(get(startup+32,8)==0 && get(startup+40,8)==0 && get(startup+48,8)==0);
        uint64_t pages=17;for(unsigned k=0;k<words[4];k++){const uint64_t *w=words+8+7*k;assert(w[4]+w[5]<=CABI_IMAGE_RESERVED);pages+=w[5]/4096;}
        assert(pages==words[5] && pages<=1024);
        memset(words,0x5a,sizeof(words));memset(startup,0x5a,sizeof(startup));
        assert(cabi_prepare_image(image,(size_t)length,name,sizeof(name)-1,arch,words,CABI_IMAGE_WORDS-1,startup,sizeof(startup))==CABI_STATUS_INVALID_ARGUMENT);
        assert(words[0]==UINT64_C(0x5a5a5a5a5a5a5a5a) && startup[0]==0x5a);
        assert(cabi_prepare_image(image,(size_t)length,(const uint8_t*)"\xc0\x80",2,arch,words,CABI_IMAGE_WORDS,startup,sizeof(startup))==CABI_STATUS_INVALID_ARGUMENT);
        assert(words[0]==UINT64_C(0x5a5a5a5a5a5a5a5a) && startup[0]==0x5a);
        uint64_t ph=get(image+32,8); unsigned num=(unsigned)get(image+56,2);
        for(unsigned k=0;k<num;k++) {uint8_t *p=image+ph+56*k;if(get(p,4)==1) {put(p+16,CABI_IMAGE_RESERVED,8);break;}}
        assert(cabi_prepare_image(image,(size_t)length,name,sizeof(name)-1,arch,words,CABI_IMAGE_WORDS,startup,sizeof(startup))!=0);
        assert(words[0]==UINT64_C(0x5a5a5a5a5a5a5a5a) && startup[0]==0x5a);free(image);
    }
    puts("CABI image bridge: linked x64/ARM64, stack reservation, startup and rejection PASS");return 0;
}
