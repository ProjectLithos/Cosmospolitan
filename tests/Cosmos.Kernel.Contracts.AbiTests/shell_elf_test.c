/* Validate actual independently linked Shell ELF files. BSD-3-Clause. */
#include "cabi_image.h"
#include <string.h>
#include "shell.h"
#include "cabi_x64_probe.h"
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
    assert(plan.required_features==SHELL_REQUIRED && plan.count==3 && plan.entry==(arch==CABI_ARCH_X64?UINT64_C(0x400000000000):UINT64_C(0x400000)));
    if(arch==CABI_ARCH_X64){
        assert(plan.entry==CABI_SHELL_BASE && (plan.entry>>39)==128);
        const cabi_elf_segment *rx=&plan.segments[0];
        assert(rx->address==CABI_SHELL_BASE && rx->flags==5 && rx->file_bytes==CABI_SHELL_CODE_BYTES);
        const uint64_t returns[]={CABI_SHELL_EXIT_RETURN,CABI_SHELL_TRAP_RETURN};
        for(unsigned i=0;i<2;i++){
            uint64_t at=rx->file_offset+returns[i]-rx->address;
            assert(at>=2 && at<(uint64_t)size && data[at-2]==0x0f && data[at-1]==0x05);
        }
        for(unsigned i=0;i<plan.count;i++){
            const cabi_elf_segment *seg=&plan.segments[i];
            assert(seg->page_start>=CABI_SHELL_BASE && seg->page_start+seg->page_bytes<=CABI_SHELL_BASE+CABI_SHELL_IMAGE_BYTES);
        }
    }
    policy.available_features=CABI_FEATURE_BOOTSTRAP|CABI_FEATURE_CONSOLE_WRITE;
    assert(cabi_elf_validate(data,(size_t)size,&policy,&plan)==CABI_STATUS_ABI_MISMATCH);
    policy.available_features=SHELL_REQUIRED;policy.architecture=arch==CABI_ARCH_X64?CABI_ARCH_ARM64:CABI_ARCH_X64;
    assert(cabi_elf_validate(data,(size_t)size,&policy,&plan)==CABI_STATUS_ABI_MISMATCH);
    uint64_t words[CABI_IMAGE_WORDS];uint8_t startup[CABI_IMAGE_PAGE];
    memset(words,0x5a,sizeof(words));memset(startup,0x5a,sizeof(startup));
    assert(cabi_prepare_image(data,(size_t)size,(const uint8_t*)"Shell.elf",9,arch,
        words,CABI_IMAGE_WORDS,startup,sizeof(startup))==CABI_STATUS_ABI_MISMATCH);
    assert(words[0]==UINT64_C(0x5a5a5a5a5a5a5a5a) && startup[0]==0x5a);
    assert(cabi_prepare_shell_image(data,(size_t)size,arch,words,CABI_IMAGE_WORDS,startup,sizeof(startup))==0);
    assert(words[0]==plan.entry && words[6]==SHELL_REQUIRED && words[4]==3 && words[7]==16);
    assert(startup[32]==2 && startup[40]==1 && startup[48]==1);
    for(unsigned j=1;j<8;j++) assert(!startup[32+j] && !startup[40+j] && !startup[48+j]);
    assert(!strcmp((char *)startup+96+8,"System:/Command/Shell.elf"));
    memset(words,0x5a,sizeof(words));memset(startup,0x5a,sizeof(startup));
    assert(cabi_prepare_shell_image(data,(size_t)size,policy.architecture,words,CABI_IMAGE_WORDS,startup,sizeof(startup))==CABI_STATUS_ABI_MISMATCH);
    assert(words[0]==UINT64_C(0x5a5a5a5a5a5a5a5a) && startup[0]==0x5a);
    free(data);
}
int main(int argc,char **argv){assert(argc==3);check(argv[1],CABI_ARCH_X64);check(argv[2],CABI_ARCH_ARM64);puts("Actual linked Shell ELF validation, inactive launch preparation, handles and capability rejection: PASS");return 0;}
