#include "cabi_elf.h"
#include "cabi_startup.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
static void put(uint8_t *p,uint64_t v,unsigned n){for(unsigned i=0;i<n;i++){p[i]=(uint8_t)v;v>>=8;}}
static uint64_t get64(const uint8_t *p){uint64_t v=0;for(unsigned i=0;i<8;i++)v|=(uint64_t)p[i]<<(8*i);return v;}
static uint8_t file[0x3000];
static cabi_elf_policy policy={0x1000,0x800000000000ULL,CABI_FEATURE_BOOTSTRAP|CABI_FEATURE_CONSOLE_WRITE,0x10000,CABI_ARCH_X64,12};
static void ph(unsigned i,uint32_t type,uint32_t flags,uint64_t off,uint64_t addr,uint64_t filesz,uint64_t memsz,uint64_t align){
    uint8_t *h=file+64+56*i;put(h,type,4);put(h+4,flags,4);put(h+8,off,8);put(h+16,addr,8);put(h+32,filesz,8);put(h+40,memsz,8);put(h+48,align,8);
}
static void init(void){
    memset(file,0,sizeof(file));memcpy(file,"\177ELF\2\1\1",7);put(file+16,2,2);put(file+18,62,2);put(file+20,1,4);put(file+24,0x400000,8);put(file+32,64,8);put(file+52,64,2);put(file+54,56,2);put(file+56,4,2);
    ph(0,1,5,0x1000,0x400000,4,0x1000,0x1000);ph(1,1,6,0x2000,0x402000,3,0x2000,0x1000);ph(2,4,4,0x300,0,52,52,4);ph(3,0x6474e551,6,0,0,0,0,16);
    put(file+0x300,14,4);put(file+0x304,24,4);put(file+0x308,1,4);memcpy(file+0x30c,"Cosmospolitan",14);put(file+0x31c,24,4);put(file+0x320,1,2);put(file+0x324,CABI_FEATURE_BOOTSTRAP,8);
    memcpy(file+0x1000,"CODE",4);memcpy(file+0x2000,"DAT",3);
}
typedef struct {unsigned step,fail,maps,protects,rollbacks,commits;uint8_t data[2][8192];} state;
static int64_t step(state *s){return ++s->step==s->fail?CABI_STATUS_OUT_OF_MEMORY:0;}
static int64_t begin(void *x){return step(x);}
static int64_t map(void *x,uint64_t addr,size_t n,uint8_t **a){state *s=x;assert(s->maps<2 && n<=8192);assert(addr==(s->maps?0x402000u:0x400000u));*a=s->data[s->maps++];memset(*a,0xff,n);return step(s);}
static int64_t protect(void *x,uint64_t addr,size_t n,uint32_t f){state *s=x;assert(addr==(s->protects?0x402000u:0x400000u));assert(n==(s->protects?8192u:4096u));assert(f==(s->protects?6u:5u));s->protects++;return step(s);}
static int64_t commit(void *x,const cabi_elf_plan *p){state *s=x;assert(p->entry==0x400000 && p->count==2);s->commits++;return step(s);}
static void rollback(void *x){state *s=x;s->rollbacks++;s->maps=0;s->protects=0;memset(s->data,0,sizeof(s->data));}
static void invalid(size_t off,uint64_t value,unsigned n,int64_t expected){init();put(file+off,value,n);cabi_elf_plan p;memset(&p,0xa5,sizeof(p));cabi_elf_plan before=p;assert(cabi_elf_validate(file,sizeof(file),&policy,&p)==expected);assert(!memcmp(&before,&p,sizeof(p)));}
int main(int argc,char **argv){
    init();cabi_elf_plan p;assert(!cabi_elf_validate(file,sizeof(file),&policy,&p));assert(p.count==2 && p.mapped_bytes==12288);
    invalid(18,183,2,CABI_STATUS_ABI_MISMATCH);invalid(32,UINT64_MAX,8,CABI_STATUS_INVALID_EXECUTABLE);invalid(56,0,2,CABI_STATUS_INVALID_EXECUTABLE);invalid(24,0x400004,8,CABI_STATUS_INVALID_EXECUTABLE);invalid(64+4,7,4,CABI_STATUS_INVALID_EXECUTABLE);invalid(64+32,0x2000,8,CABI_STATUS_INVALID_EXECUTABLE);invalid(64+56+16,0x400000,8,CABI_STATUS_INVALID_EXECUTABLE);invalid(64+56+48,3,8,CABI_STATUS_INVALID_EXECUTABLE);invalid(64+56+16,0x800000000000ULL,8,CABI_STATUS_INVALID_EXECUTABLE);invalid(64+168+4,7,4,CABI_STATUS_INVALID_EXECUTABLE);invalid(64+112,3,4,CABI_STATUS_NOT_SUPPORTED);invalid(64+112,0,4,CABI_STATUS_ABI_MISMATCH);invalid(0x320,2,2,CABI_STATUS_ABI_MISMATCH);invalid(0x324,1ull<<63,8,CABI_STATUS_ABI_MISMATCH);invalid(0x300,0xffffffffu,4,CABI_STATUS_INVALID_EXECUTABLE);invalid(0x330,1,4,CABI_STATUS_INVALID_EXECUTABLE);
    init(); for(size_t i=0;i<64;i++)assert(cabi_elf_validate(file,i,&policy,&p));
    cabi_elf_policy limited=policy;limited.max_image_bytes=8192;assert(cabi_elf_validate(file,sizeof(file),&limited,&p)==CABI_STATUS_RESOURCE_LIMIT);
    for(unsigned fail=0;fail<=6;fail++){
        state s={0};s.fail=fail;cabi_elf_backend b={&s,begin,map,protect,commit,rollback};
        int64_t r=cabi_elf_load(file,sizeof(file),&policy,&b);
        if(fail){assert(r==CABI_STATUS_OUT_OF_MEMORY && s.rollbacks==1 && s.maps==0);}else{assert(!r && s.maps==2 && s.protects==2 && s.commits==1 && !s.rollbacks);assert(!memcmp(s.data[0],"CODE",4));assert(!memcmp(s.data[1],"DAT",3));for(unsigned i=4;i<4096;i++)assert(!s.data[0][i]);for(unsigned i=3;i<8192;i++)assert(!s.data[1][i]);}
    }
    state s={0};cabi_elf_backend b={&s,begin,map,protect,commit,rollback};file[0]=0;assert(cabi_elf_load(file,sizeof(file),&policy,&b)==CABI_STATUS_INVALID_EXECUTABLE && !s.step);
    static const cabi_string args[]={{(const uint8_t*)"Shell",5},{(const uint8_t*)"\xc3\xa9",2},{NULL,0}};
    static const cabi_string env[]={{(const uint8_t*)"LANG=en_GB",10}};
    cabi_startup_request q={args,env,3,1,1,2,3,4,0x500000,0x1000,0x800000000000ULL,4096};
    uint8_t startup[8192];size_t written=0;assert(!cabi_startup_build(&q,startup,sizeof(startup),&written));assert(written==4096 && get64(startup+16)==0x500050 && get64(startup+24)==0x500070);assert(get64(startup+104)==0 && get64(startup+120)==0);assert(!strcmp((char*)startup+get64(startup+80)-q.user_base,"Shell"));assert(!strcmp((char*)startup+get64(startup+112)-q.user_base,"LANG=en_GB"));assert(get64(startup+56)==4);assert(!startup[4095]);
    memset(startup,0xaa,sizeof(startup));written=123;assert(cabi_startup_build(&q,startup,10,&written)==CABI_STATUS_BUFFER_TOO_SMALL && written==123 && startup[0]==0xaa);q.user_base++;assert(cabi_startup_build(&q,startup,sizeof(startup),&written)==CABI_STATUS_INVALID_ARGUMENT);q.user_base--;cabi_string bad={(const uint8_t*)"\xc0\x80",2};q.argv=&bad;q.argc=1;assert(cabi_startup_build(&q,startup,sizeof(startup),&written)==CABI_STATUS_INVALID_ARGUMENT);
    for(int i=1;i<argc;i++){FILE *f=fopen(argv[i],"rb");assert(f);assert(!fseek(f,0,SEEK_END));long n=ftell(f);assert(n>0 && n<10000000);rewind(f);uint8_t *buf=malloc((size_t)n);assert(buf && fread(buf,1,(size_t)n,f)==(size_t)n);fclose(f);cabi_elf_policy actual=policy;actual.architecture=buf[18]==62?CABI_ARCH_X64:CABI_ARCH_ARM64;assert(!cabi_elf_validate(buf,(size_t)n,&actual,&p));printf("Linked fixture validated: %s (%u segments)\n",argv[i],p.count);free(buf);}
    puts("CABI ELF validation, transactional mapping and startup block: PASS");return 0;
}
