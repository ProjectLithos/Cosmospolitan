/* CABI startup block construction. BSD-3-Clause. */
#include "cabi_startup.h"
static void put(uint8_t *p,uint64_t value,unsigned bytes) {
    for(unsigned i=0;i<bytes;i++) { p[i]=(uint8_t)value; value>>=8; }
}
static int valid_utf8(const uint8_t *p,size_t n,int env) {
    if(!p || !n || n>CABI_STARTUP_MAX_BYTES) return 0;
    int equals=0;
    for(size_t i=0;i<n;) {
        uint8_t c=p[i++];
        if(!c) return 0;
        if(c=='=' && i>1) equals=1;
        if(env && c=='=' && i==1) return 0;
        if(c<128) continue;
        unsigned count; uint32_t scalar,min;
        if(c>=0xc2 && c<=0xdf) {count=1; scalar=c&31u; min=0x80;}
        else if(c>=0xe0 && c<=0xef) {count=2; scalar=c&15u; min=0x800;}
        else if(c>=0xf0 && c<=0xf4) {count=3; scalar=c&7u; min=0x10000;}
        else return 0;
        if(count>n-i) return 0;
        for(unsigned j=0;j<count;j++) {
            c=p[i++]; if((c&0xc0)!=0x80) return 0;
            scalar=(scalar<<6)|(c&63u);
        }
        if(scalar<min || scalar>0x10ffff || (scalar>=0xd800 && scalar<=0xdfff)) return 0;
    }
    return !env || equals;
}
int64_t cabi_startup_build(const cabi_startup_request *r,uint8_t *out,size_t capacity,size_t *written) {
    if(!r || !out || !written || !r->argc || !r->argv || (r->envc && !r->envp) ||
       r->argc>CABI_STARTUP_MAX_STRINGS || r->envc>CABI_STARTUP_MAX_STRINGS-r->argc ||
       r->page_size<4096 || r->page_size>65536 || (r->page_size&(r->page_size-1)) ||
       r->user_min<r->page_size || r->user_base<r->user_min || r->user_base>=r->user_end ||
       (r->user_base&(r->page_size-1)) || (r->user_end&(r->page_size-1))) return CABI_STATUS_INVALID_ARGUMENT;
    size_t args=80, env=args+((size_t)r->argc+1)*8, strings=env+((size_t)r->envc+1)*8, total=strings;
    for(unsigned g=0;g<2;g++) {
        const cabi_string *v=g?r->envp:r->argv; uint32_t n=g?r->envc:r->argc;
        for(uint32_t i=0;i<n;i++) {
            /* Empty arguments are valid, except argv[0] and environment entries. */
            if(v[i].length ? !valid_utf8(v[i].bytes,v[i].length,g!=0) : (g!=0 || i==0)) return CABI_STATUS_INVALID_ARGUMENT;
            if(v[i].length>=CABI_STARTUP_MAX_BYTES-total) return CABI_STATUS_RESOURCE_LIMIT;
            total+=v[i].length+1;
        }
    }
    uint64_t rounded=((uint64_t)total+r->page_size-1)&~(r->page_size-1);
    if(rounded>r->user_end-r->user_base) return CABI_STATUS_INVALID_ADDRESS;
    if(rounded>capacity) return CABI_STATUS_BUFFER_TOO_SMALL;
    for(size_t i=0;i<(size_t)rounded;i++) out[i]=0;
    put(out,80,4); put(out+4,CABI_MAJOR,2); put(out+6,CABI_MINOR,2);
    put(out+8,r->argc,4); put(out+12,r->envc,4);
    put(out+16,r->user_base+args,8); put(out+24,r->user_base+env,8);
    put(out+32,r->stdin_handle,8); put(out+40,r->stdout_handle,8); put(out+48,r->stderr_handle,8);
    put(out+56,r->parent_endpoint,8); put(out+64,r->page_size,8);
    for(unsigned g=0;g<2;g++) {
        const cabi_string *v=g?r->envp:r->argv; uint32_t n=g?r->envc:r->argc; size_t table=g?env:args;
        for(uint32_t i=0;i<n;i++) {
            put(out+table+(size_t)i*8,r->user_base+strings,8);
            for(size_t j=0;j<v[i].length;j++) out[strings+j]=v[i].bytes[j];
            strings+=v[i].length+1;
        }
    }
    *written=(size_t)rounded;
    return CABI_STATUS_OK;
}
