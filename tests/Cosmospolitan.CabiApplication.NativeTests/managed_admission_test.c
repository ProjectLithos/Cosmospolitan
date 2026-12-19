/* BSD-3-Clause. Host-only: validates a linked fixture, never executes it. */
#include "cabi_image.h"
#include "cabi_x64_probe.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
extern int cabi_managed_digest_matches(const uint8_t *,size_t,const uint8_t *,size_t);
static uint64_t get(const uint8_t *p,unsigned n){uint64_t v=0;for(unsigned i=0;i<n;i++)v|=(uint64_t)p[i]<<(8*i);return v;}
static unsigned hex(char c){return c>='a'?(unsigned)(c-'a'+10):(unsigned)(c-'0');}
static void digest(const char *s,uint8_t out[32]){assert(strlen(s)==64);for(unsigned i=0;i<32;i++)out[i]=(uint8_t)((hex(s[2*i])<<4)|hex(s[2*i+1]));}
int main(int argc,char **argv){
    assert(argc==4);
    uint8_t hash[32];digest("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",hash);
    assert(cabi_managed_digest_matches((const uint8_t *)"abc",3,hash,32));
    assert(!cabi_managed_digest_matches((const uint8_t *)"abd",3,hash,32));
    digest("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",hash);
    assert(cabi_managed_digest_matches((const uint8_t *)"",0,hash,32));
    FILE *f=fopen(argv[1],"rb");assert(f);assert(!fseek(f,0,SEEK_END));long size=ftell(f);assert(size>64);rewind(f);
    uint8_t *bytes=malloc((size_t)size);assert(bytes && fread(bytes,1,(size_t)size,f)==(size_t)size);assert(!fclose(f));
    digest(argv[2],hash);assert(cabi_managed_digest_matches(bytes,(size_t)size,hash,32));
    bytes[size-1]^=1;assert(!cabi_managed_digest_matches(bytes,(size_t)size,hash,32));bytes[size-1]^=1;
    assert(!cabi_managed_digest_matches(bytes,(size_t)size,hash,31));
    uint64_t words[CABI_IMAGE_WORDS];uint8_t startup[CABI_IMAGE_PAGE];
    assert(cabi_prepare_managed_image(bytes,(size_t)size,CABI_ARCH_ARM64,words,CABI_IMAGE_WORDS,startup,sizeof(startup))==CABI_STATUS_NOT_SUPPORTED);
    assert(cabi_prepare_managed_image(bytes,(size_t)size,CABI_ARCH_X64,words,CABI_IMAGE_WORDS,startup,sizeof(startup))==0);
    assert(words[0]==get(bytes+24,8) && words[1]==CABI_IMAGE_STACK_TOP && words[2]==CABI_IMAGE_STARTUP);
    assert(words[5]<=CABI_IMAGE_MAX_PAGES && words[6]==CABI_IMAGE_MANAGED_FEATURES && words[7]==16);
    assert(get(startup+32,8)==0 && get(startup+40,8)==1 && get(startup+48,8)==1);
    assert(cabi_prepare_image(bytes,(size_t)size,(const uint8_t *)"app",3,CABI_ARCH_X64,words,CABI_IMAGE_WORDS,startup,sizeof(startup))==CABI_STATUS_ABI_MISMATCH);
    assert(cabi_prepare_managed_image(bytes,(size_t)size,CABI_ARCH_X64,words,CABI_IMAGE_WORDS,startup,sizeof(startup))==0);
    uint64_t end=CABI_PROBE_BASE,ret=strtoull(argv[3],NULL,16);int trap_in_file=0;
    for(uint64_t i=0;i<words[4];i++){
        uint64_t *w=words+8+i*7;if(w[4]+w[5]>end)end=w[4]+w[5];
        if(w[6]==5 && ret>=w[0]+2 && ret-w[0]<w[2]){
            uint64_t off=w[1]+ret-w[0];assert(bytes[off-2]==0x0f && bytes[off-1]==0x05 && bytes[off]==0xc3);trap_in_file=1;
        }
    }
    assert(trap_in_file);
    cabi_managed_execution image={words[0],ret,end};cabi_irq_continuation irq={0};cabi_x64_frame frame={0};
    frame.rip=image.entry;frame.rsp=CABI_PROBE_STACK;frame.rdi=CABI_PROBE_START;frame.flags=0x202;
    assert(cabi_managed_frame_valid(&frame,&irq,0,0,&image));
    frame.rip++;assert(!cabi_managed_frame_valid(&frame,&irq,0,0,&image));
    frame.rip=ret;frame.rsp-=8;frame.cs=27;frame.ss=19;
    assert(cabi_managed_frame_valid(&frame,&irq,0,1,&image));assert(cabi_managed_frame_valid(&frame,&irq,1,0,&image));
    frame.rip++;assert(!cabi_managed_frame_valid(&frame,&irq,1,0,&image));
    irq.vector=239;irq.phase=1;assert(cabi_managed_frame_valid(&frame,&irq,1,0,&image));
    assert(!cabi_managed_frame_valid(&frame,&irq,0,0,&image));
    frame.rip=end;assert(!cabi_managed_frame_valid(&frame,&irq,1,0,&image));frame.rip=ret;
    frame.rsp=CABI_PROBE_STACK-16u*4096u-1;assert(!cabi_managed_frame_valid(&frame,&irq,1,0,&image));
    frame.rsp=CABI_PROBE_STACK-8;frame.flags|=0x3000;assert(!cabi_managed_frame_valid(&frame,&irq,1,0,&image));
    frame.flags=0x202;irq.vector=0;image.image_end=CABI_PROBE_BASE+CABI_MANAGED_IMAGE_MAX_SPAN+4096;
    assert(!cabi_managed_frame_valid(&frame,&irq,1,0,&image));
    free(bytes);puts("PASS: SHA-256, managed ELF staging, exact trap symbol and managed frame rejection (host only)");return 0;
}
