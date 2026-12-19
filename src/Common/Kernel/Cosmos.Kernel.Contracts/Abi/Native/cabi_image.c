/* Inactive application image bridge. BSD-3-Clause. */
#include "cabi_image.h"
static int64_t prepare(const uint8_t *image,size_t size,const cabi_string *args,
    uint32_t argc,uint32_t arch,uint64_t allowed,uint64_t required,
    uint64_t in,uint64_t out,uint64_t err,uint64_t *words,size_t word_count,
    uint8_t *startup,size_t startup_capacity)
{
    if(!words || word_count!=CABI_IMAGE_WORDS || !startup ||
       startup_capacity!=CABI_IMAGE_PAGE || !args || !argc || argc>32u)
        return CABI_STATUS_INVALID_ARGUMENT;
    const cabi_elf_policy p={CABI_IMAGE_PAGE,CABI_IMAGE_RESERVED,
        allowed,
        (CABI_IMAGE_MAX_PAGES-CABI_IMAGE_STACK_PAGES-1)*UINT64_C(4096),arch,12};
    cabi_elf_plan plan;
    int64_t result=cabi_elf_validate(image,size,&p,&plan);
    if(result) return result;
    if(required && plan.required_features!=required) return CABI_STATUS_ABI_MISMATCH;
    const cabi_startup_request req={args,NULL,argc,0,in,out,err,0,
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

/* Preserve the original conservative diagnostic profile. */
int64_t cabi_prepare_image(const uint8_t *image,size_t size,const uint8_t *name,
    size_t name_size,uint32_t arch,uint64_t *words,size_t word_count,
    uint8_t *startup,size_t startup_capacity)
{
    if(!name || !name_size || name_size>1024) return CABI_STATUS_INVALID_ARGUMENT;
    const cabi_string arg={name,name_size};
    return prepare(image,size,&arg,1,arch,CABI_FEATURE_BOOTSTRAP|CABI_FEATURE_CONSOLE_WRITE,
        0,0,0,0,words,word_count,startup,startup_capacity);
}

/* Preparing pages is not permission to execute. Only the kernel-side caller
 * may select this staging profile; no runtime capability is published here.
 * Both output streams deliberately alias the same process-local handle. */
int64_t cabi_prepare_shell_image(const uint8_t *image,size_t size,uint32_t arch,
    uint64_t *words,size_t word_count,uint8_t *startup,size_t startup_capacity)
{
    static const uint8_t name[]="System:/Command/Shell.elf";
    const cabi_string arg={name,sizeof(name)-1};
    return prepare(image,size,&arg,1,arch,CABI_IMAGE_SHELL_FEATURES,CABI_IMAGE_SHELL_FEATURES,
        2,1,1,words,word_count,startup,startup_capacity);
}

/* No activation or approval occurs here. The privileged caller separately
 * verifies the complete image digest and the approved native trap address. */
int64_t cabi_prepare_managed_image(const uint8_t *image,size_t size,uint32_t arch,
    uint64_t *words,size_t word_count,uint8_t *startup,size_t startup_capacity)
{
    static const uint8_t name[]="Cosmospolitan.ManagedApplication.elf";
    const cabi_string arg={name,sizeof(name)-1};
    if(arch!=CABI_ARCH_X64) return CABI_STATUS_NOT_SUPPORTED;
    return prepare(image,size,&arg,1,arch,CABI_IMAGE_MANAGED_FEATURES,CABI_IMAGE_MANAGED_FEATURES,
        0,1,1,words,word_count,startup,startup_capacity);
}

static uint16_t trap_u16(const uint8_t *p){return (uint16_t)(p[0]|((uint16_t)p[1]<<8));}
static uint32_t trap_u32(const uint8_t *p){return (uint32_t)trap_u16(p)|((uint32_t)trap_u16(p+2)<<16);}
static uint64_t trap_u64(const uint8_t *p){return (uint64_t)trap_u32(p)|((uint64_t)trap_u32(p+4)<<32);}
static int trap_inside(uint64_t at,uint64_t len,uint64_t max){return at<=max && len<=max-at;}
static int trap_same(const uint8_t *p,const char *s,size_t n){for(size_t i=0;i<n;i++)if(p[i]!=(uint8_t)s[i])return 0;return 1;}

/* Resolve the named CABI trap from an unstripped, structurally validated ELF.
 * Metadata is untrusted; require a unique defined text symbol and file-backed RX bytes.
 * This is format admission, not an authenticity or sandbox-security guarantee. */
int64_t cabi_find_managed_trap(const uint8_t *image,size_t size,uint64_t *trap)
{
    if(!trap) return CABI_STATUS_INVALID_ARGUMENT;
    *trap=0;
    if(!image || size>8u*1024u*1024u) return CABI_STATUS_INVALID_EXECUTABLE;
    const cabi_elf_policy policy={UINT64_C(0x400000000000),UINT64_C(0x400002000000),
        CABI_IMAGE_MANAGED_FEATURES,(CABI_IMAGE_MAX_PAGES-CABI_IMAGE_STACK_PAGES-1)*UINT64_C(4096),CABI_ARCH_X64,12};
    cabi_elf_plan plan;
    int64_t status=cabi_elf_validate(image,size,&policy,&plan);
    if(status) return status;
    if(plan.required_features!=CABI_IMAGE_MANAGED_FEATURES) return CABI_STATUS_ABI_MISMATCH;
    uint64_t shoff=trap_u64(image+40); unsigned count=trap_u16(image+60);
    if(!count || count>4096 || trap_u16(image+58)!=64 || shoff<64 || !trap_inside(shoff,(uint64_t)count*64,size))
        return CABI_STATUS_INVALID_EXECUTABLE;
    static const char name[]="cabi_application_trap_return";
    uint64_t found=0; unsigned tables=0;
    for(unsigned i=1;i<count;i++) {
        const uint8_t *sh=image+shoff+(uint64_t)i*64;
        if(trap_u32(sh+4)!=2) continue; /* SHT_SYMTAB */
        if(++tables!=1) return CABI_STATUS_INVALID_EXECUTABLE;
        uint64_t off=trap_u64(sh+24),len=trap_u64(sh+32); unsigned link=trap_u32(sh+40);
        if(!link || link>=count || trap_u64(sh+56)!=24 || len%24 || !trap_inside(off,len,size))
            return CABI_STATUS_INVALID_EXECUTABLE;
        const uint8_t *strings=image+shoff+(uint64_t)link*64;
        uint64_t so=trap_u64(strings+24),sl=trap_u64(strings+32);
        if(trap_u32(strings+4)!=3 || !trap_inside(so,sl,size)) return CABI_STATUS_INVALID_EXECUTABLE;
        for(uint64_t at=0;at<len;at+=24) {
            const uint8_t *sym=image+off+at; uint64_t sn=trap_u32(sym);
            if(!trap_inside(sn,sizeof(name),sl) || !trap_same(image+so+sn,name,sizeof(name))) continue;
            unsigned ndx=trap_u16(sym+6),type=sym[4]&15u;
            if(found || !ndx || ndx>=count || (type!=0 && type!=2)) return CABI_STATUS_INVALID_EXECUTABLE;
            const uint8_t *section=image+shoff+(uint64_t)ndx*64;
            uint64_t val=trap_u64(sym+8), sa=trap_u64(section+16),ss=trap_u64(section+32);
            if((trap_u64(section+8)&7u)!=6u || val<sa || val-sa<2 || val-sa>=ss) return CABI_STATUS_INVALID_EXECUTABLE;
            for(unsigned j=0;j<plan.count;j++) {
                const cabi_elf_segment *s=&plan.segments[j];
                if(s->flags!=5 || val<s->address || val-s->address<2 || val-s->address>=s->file_bytes) continue;
                uint64_t pos=s->file_offset+val-s->address;
                if(image[pos-2]!=0x0f || image[pos-1]!=0x05 || image[pos]!=0xc3) return CABI_STATUS_INVALID_EXECUTABLE;
                found=val;
            }
            if(!found) return CABI_STATUS_INVALID_EXECUTABLE;
        }
    }
    if(!found) return CABI_STATUS_INVALID_EXECUTABLE;
    *trap=found;
    return CABI_STATUS_OK;
}
