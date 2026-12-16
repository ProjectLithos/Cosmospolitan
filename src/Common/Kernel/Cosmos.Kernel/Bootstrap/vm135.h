#pragma once
#include <stdint.h>

/* Only the legacy x87 and SSE region is used. The fixed program never
 * executes AVX. The two images are supervisor-only and 16-byte aligned. */
struct vm135_image {
    uint16_t control,status;
    uint8_t tags,reserved;
    uint16_t opcode;
    uint64_t ip,dp;
    uint32_t mxcsr,mask;
    uint64_t st[8][2];
    uint64_t xmm[16][2];
    uint64_t tail[12];
};
_Static_assert(sizeof(struct vm135_image)==512,"FXSAVE64 image");
_Static_assert(__builtin_offsetof(struct vm135_image,xmm)==160,"XMM offset");

static inline uint64_t vm135_lane(uint64_t tag,unsigned lane)
{
    return (tag*0xd6e8feb86659fd93ULL)^((lane+1)*0x94d049bb133111ebULL);
}

/* Exact representation of the positive integers 1..33. No host floating
 * point operations are needed to construct or validate a user's image. */
static inline unsigned vm135_power(unsigned n)
{
    unsigned k=0;
    while(n>1){k++;n>>=1;}
    return k;
}
static inline uint64_t vm135_double(unsigned n)
{
    unsigned k=vm135_power(n);
    return ((uint64_t)(1023+k)<<52)|(((uint64_t)n-(1ULL<<k))<<(52-k));
}
static inline void vm135_init(struct vm135_image *image,uint64_t tag)
{
    *image=(struct vm135_image){0};
    image->control=0x037f;
    image->tags=1;
    image->mxcsr=0x1f80u|((unsigned)((tag>>48)&3u)<<13);
    image->st[0][0]=1ULL<<63;
    image->st[0][1]=0x3fff;
    for(unsigned i=0;i<16;i++)for(unsigned j=0;j<2;j++)
        image->xmm[i][j]=vm135_lane(tag,2*i+j);
    image->xmm[2][0]=image->xmm[3][0]=vm135_double(1);
}
static __attribute__((noinline,target("general-regs-only")))
int vm135_valid(const struct vm135_image *image,uint64_t tag,unsigned n)
{
    if(n>32 || image->control!=0x037f || image->tags!=1 ||
       (image->status&0x38ffu) || image->mxcsr!=(0x1f80u|((unsigned)((tag>>48)&3u)<<13))) return 0;
    unsigned k=vm135_power(n+1);
    if(image->st[0][0]!=((uint64_t)(n+1)<<(63-k)) ||
       (image->st[0][1]&65535)!=(0x3fffu+k)) return 0;
    for(unsigned i=0;i<16;i++)for(unsigned j=0;j<2;j++){
        uint64_t expected=vm135_lane(tag,2*i+j);
        if(i==0) expected+=n*vm135_lane(tag,2+j);
        if(i==2 && !j) expected=vm135_double(n+1);
        if(i==3 && !j) expected=vm135_double(1);
        if(image->xmm[i][j]!=expected) return 0;
    }
    return 1;
}
