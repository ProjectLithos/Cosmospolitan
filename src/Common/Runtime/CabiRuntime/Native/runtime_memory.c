/* BSD-3-Clause. Freestanding memory primitives; shared by runtime kits.
 * Compile with -fno-builtin. No privileged instructions, libc or allocation. */
#include <stddef.h>
#include <stdint.h>
void *memset(void *destination,int value,size_t bytes) {
    volatile unsigned char *d=destination;
    while(bytes--) *d++=(unsigned char)value;
    return destination;
}
void *memcpy(void *destination,const void *source,size_t bytes) {
    volatile unsigned char *d=destination; const unsigned char *s=source;
    while(bytes--) *d++=*s++;
    return destination;
}
void *memmove(void *destination,const void *source,size_t bytes) {
    volatile unsigned char *d=destination; const unsigned char *s=source;
    if((uintptr_t)d>(uintptr_t)s && (uintptr_t)d-(uintptr_t)s<bytes) {
        while(bytes) { --bytes; d[bytes]=s[bytes]; }
    } else {
        while(bytes--) *d++=*s++;
    }
    return destination;
}
int memcmp(const void *left,const void *right,size_t bytes) {
    const unsigned char *a=left,*b=right;
    while(bytes--) { if(*a!=*b) return (int)*a-(int)*b; a++; b++; }
    return 0;
}
