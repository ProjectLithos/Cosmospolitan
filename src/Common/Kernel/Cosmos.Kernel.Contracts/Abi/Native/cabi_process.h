/* CABI draft command spawn/wait packet. BSD-3-Clause. */
#ifndef CABI_PROCESS_H
#define CABI_PROCESS_H
#include "cabi.h"
#define CABI_SPAWN_MAX_BYTES 4096u
#define CABI_SPAWN_MAX_ARGS 32u
#define CABI_COMMAND_MAX 64u
#define CABI_WAIT_EXITED 1u
#define CABI_WAIT_FAULTED 2u
#define CABI_WAIT_TERMINATED 3u
/* Followed by argc consecutive UTF-8 NUL-terminated strings, no padding.
 * argv[0] is a trusted System Command basename, not an arbitrary path.
 * Parent handles are requests for authorized duplication, never grants. */
typedef struct {
    uint32_t size, argc, flags, reserved;
    uint64_t stdin_handle, stdout_handle, stderr_handle;
} cabi_spawn_header;
typedef struct {
    uint32_t size, kind;
    int32_t exit_code;
    uint32_t reserved;
} cabi_wait_result;
_Static_assert(sizeof(cabi_spawn_header)==40 && offsetof(cabi_spawn_header,stdin_handle)==16,"spawn header layout");
_Static_assert(sizeof(cabi_wait_result)==16 && offsetof(cabi_wait_result,exit_code)==8,"wait layout");
static inline int cabi_command_char(uint8_t c) {
    return (c>='a' && c<='z') || (c>='A' && c<='Z') || (c>='0' && c<='9') || c=='_' || c=='-';
}
static inline int cabi_utf8_arg(const uint8_t *p,size_t n) {
    for(size_t i=0;i<n;) {
        uint8_t c=p[i++];
        if(c<0x80) { if(!c) return 0; continue; }
        unsigned k; uint32_t v,min;
        if(c>=0xc2 && c<=0xdf) {k=1;v=c&31u;min=0x80;}
        else if(c>=0xe0 && c<=0xef) {k=2;v=c&15u;min=0x800;}
        else if(c>=0xf0 && c<=0xf4) {k=3;v=c&7u;min=0x10000;}
        else return 0;
        if(k>n-i) return 0;
        while(k--) {c=p[i++];if((c&0xc0)!=0x80) return 0;v=(v<<6)|(c&63u);}
        if(v<min || v>0x10ffff || (v>=0xd800 && v<=0xdfff)) return 0;
    }
    return 1;
}
/* The caller supplies an aligned private header and an immutable byte snapshot. */
static inline int cabi_spawn_valid(const cabi_spawn_header *h,const uint8_t *args,size_t bytes) {
    if(!h || !args || bytes>CABI_SPAWN_MAX_BYTES-sizeof(*h) || h->size!=sizeof(*h)+bytes ||
        !h->argc || h->argc>CABI_SPAWN_MAX_ARGS || h->flags || h->reserved) return 0;
    size_t at=0;
    for(uint32_t a=0;a<h->argc;a++) {
        size_t start=at;
        while(at<bytes && args[at]) at++;
        if(at==bytes) return 0;
        size_t n=at-start;
        if(a==0) {
            if(!n || n>CABI_COMMAND_MAX) return 0;
            for(size_t i=start;i<at;i++) if(!cabi_command_char(args[i])) return 0;
        } else if(!cabi_utf8_arg(args+start,n)) return 0;
        at++;
    }
    return at==bytes;
}
static inline int cabi_wait_valid(const cabi_wait_result *r) {
    return r->size==sizeof(*r) && r->kind>=CABI_WAIT_EXITED && r->kind<=CABI_WAIT_TERMINATED && !r->reserved;
}
#endif
