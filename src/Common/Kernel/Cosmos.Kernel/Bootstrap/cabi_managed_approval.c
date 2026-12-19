/* BSD-3-Clause. SHA-256 for exact, build-approved CABI image identity.
 * Not a signature verifier. The expected digest belongs to trusted kernel code. */
#include <stdint.h>
#include <stddef.h>
static const uint32_t k[64]={
0x428a2f98u,0x71374491u,0xb5c0fbcfu,0xe9b5dba5u,0x3956c25bu,0x59f111f1u,0x923f82a4u,0xab1c5ed5u,
0xd807aa98u,0x12835b01u,0x243185beu,0x550c7dc3u,0x72be5d74u,0x80deb1feu,0x9bdc06a7u,0xc19bf174u,
0xe49b69c1u,0xefbe4786u,0x0fc19dc6u,0x240ca1ccu,0x2de92c6fu,0x4a7484aau,0x5cb0a9dcu,0x76f988dau,
0x983e5152u,0xa831c66du,0xb00327c8u,0xbf597fc7u,0xc6e00bf3u,0xd5a79147u,0x06ca6351u,0x14292967u,
0x27b70a85u,0x2e1b2138u,0x4d2c6dfcu,0x53380d13u,0x650a7354u,0x766a0abbu,0x81c2c92eu,0x92722c85u,
0xa2bfe8a1u,0xa81a664bu,0xc24b8b70u,0xc76c51a3u,0xd192e819u,0xd6990624u,0xf40e3585u,0x106aa070u,
0x19a4c116u,0x1e376c08u,0x2748774cu,0x34b0bcb5u,0x391c0cb3u,0x4ed8aa4au,0x5b9cca4fu,0x682e6ff3u,
0x748f82eeu,0x78a5636fu,0x84c87814u,0x8cc70208u,0x90befffau,0xa4506cebu,0xbef9a3f7u,0xc67178f2u};
static uint32_t rotate(uint32_t x,unsigned n){return (x>>n)|(x<<(32u-n));}
static void block(uint32_t h[8],const uint8_t p[64]){
    uint32_t w[64];
    for(unsigned i=0;i<16;i++)w[i]=((uint32_t)p[4*i]<<24)|((uint32_t)p[4*i+1]<<16)|((uint32_t)p[4*i+2]<<8)|p[4*i+3];
    for(unsigned i=16;i<64;i++){
        uint32_t a=w[i-15],b=w[i-2];
        w[i]=w[i-16]+(rotate(a,7)^rotate(a,18)^(a>>3))+w[i-7]+(rotate(b,17)^rotate(b,19)^(b>>10));
    }
    uint32_t a=h[0],b=h[1],c=h[2],d=h[3],e=h[4],f=h[5],g=h[6],j=h[7];
    for(unsigned i=0;i<64;i++){
        uint32_t t1=j+(rotate(e,6)^rotate(e,11)^rotate(e,25))+((e&f)^(~e&g))+k[i]+w[i];
        uint32_t t2=(rotate(a,2)^rotate(a,13)^rotate(a,22))+((a&b)^(a&c)^(b&c));
        j=g;g=f;f=e;e=d+t1;d=c;c=b;b=a;a=t1+t2;
    }
    h[0]+=a;h[1]+=b;h[2]+=c;h[3]+=d;h[4]+=e;h[5]+=f;h[6]+=g;h[7]+=j;
}
int cabi_managed_digest_matches(const uint8_t *image,size_t bytes,const uint8_t *expected,size_t expected_bytes){
    if(!image || !expected || expected_bytes!=32 || bytes>8u*1024u*1024u)return 0;
    uint32_t h[8]={0x6a09e667u,0xbb67ae85u,0x3c6ef372u,0xa54ff53au,0x510e527fu,0x9b05688cu,0x1f83d9abu,0x5be0cd19u};
    size_t whole=bytes&~(size_t)63u;
    for(size_t i=0;i<whole;i+=64u)block(h,image+i);
    uint8_t tail[128];for(unsigned i=0;i<128;i++)tail[i]=0;
    size_t remainder=bytes-whole;
    for(size_t i=0;i<remainder;i++)tail[i]=image[whole+i];
    tail[remainder]=0x80u;
    size_t final_bytes=remainder<56?64:128;
    uint64_t bits=(uint64_t)bytes*8u;
    for(unsigned i=0;i<8;i++)tail[final_bytes-1u-i]=(uint8_t)(bits>>(8u*i));
    block(h,tail);if(final_bytes==128)block(h,tail+64);
    unsigned difference=0;
    for(unsigned i=0;i<32;i++)difference|=(unsigned)((uint8_t)(h[i/4]>>(24u-8u*(i%4)))^expected[i]);
    return difference==0;
}
