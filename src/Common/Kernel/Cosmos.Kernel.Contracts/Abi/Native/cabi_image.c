/* Inactive application image bridge. BSD-3-Clause. */
#include "cabi_image.h"
int64_t cabi_prepare_image(const uint8_t *image,size_t size,const uint8_t *name,
    size_t name_size,uint32_t arch,uint64_t *words,size_t word_count,
    uint8_t *startup,size_t startup_capacity)
{
    if(!words || word_count!=CABI_IMAGE_WORDS || !startup ||
       startup_capacity!=CABI_IMAGE_PAGE || !name || !name_size || name_size>1024)
        return CABI_STATUS_INVALID_ARGUMENT;
    const cabi_elf_policy p={CABI_IMAGE_PAGE,CABI_IMAGE_RESERVED,
        CABI_FEATURE_BOOTSTRAP|CABI_FEATURE_CONSOLE_WRITE,
        (CABI_IMAGE_MAX_PAGES-CABI_IMAGE_STACK_PAGES-1)*UINT64_C(4096),arch,12};
    cabi_elf_plan plan;
    int64_t result=cabi_elf_validate(image,size,&p,&plan);
    if(result) return result;
    const cabi_string arg={name,name_size};
    const cabi_startup_request req={&arg,NULL,1,0,0,0,0,0,
        CABI_IMAGE_STARTUP,CABI_IMAGE_PAGE,CABI_IMAGE_END,CABI_IMAGE_PAGE};
    size_t written=0;
    result=cabi_startup_build(&req,startup,startup_capacity,&written);
    if(result) return result;
    for(size_t i=0;i<word_count;i++) words[i]=0;
    words[0]=plan.entry;
    words[1]=CABI_IMAGE_STACK_TOP;
    words[2]=CABI_IMAGE_STARTUP;
    words[3]=written;
    words[4]=plan.count;
    words[5]=plan.mapped_bytes/CABI_IMAGE_PAGE+CABI_IMAGE_STACK_PAGES+1;
    words[6]=plan.required_features;
    words[7]=CABI_IMAGE_STACK_PAGES;
    for(uint32_t i=0;i<plan.count;i++) {
        const cabi_elf_segment *s=&plan.segments[i];
        uint64_t *w=words+8+7*i;
        w[0]=s->address; w[1]=s->file_offset; w[2]=s->file_bytes;
        w[3]=s->memory_bytes; w[4]=s->page_start; w[5]=s->page_bytes; w[6]=s->flags;
    }
    return 0;
}
