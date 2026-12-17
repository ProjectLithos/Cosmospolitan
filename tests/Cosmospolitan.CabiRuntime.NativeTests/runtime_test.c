/* BSD-3-Clause. Host tests use explicit roots, never host syscalls. */
#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "runtime_bootstrap.h"
static _Alignas(16) unsigned char arena[8192];
static void *allocate(cabi_heap *h,size_t n,uint32_t refs) {
    void *p=NULL; assert(cabi_heap_allocate(h,n,refs,&p)==0); assert(p && !((uintptr_t)p&15));
    for(size_t i=0;i<n;i++) assert(((unsigned char*)p)[i]==0);
    return p;
}
static void heap_test(void) {
    cabi_heap h; cabi_heap_stats s; size_t size=7;
    assert(cabi_heap_init(&h,arena+1,sizeof(arena)-1)==CABI_STATUS_INVALID_ARGUMENT);
    assert(cabi_heap_init(&h,arena,sizeof(arena))==0);
    assert(cabi_runtime_object_size(32,8,16,&size)==0 && size==160);
    assert(cabi_runtime_object_size(32,SIZE_MAX,16,&size)==CABI_STATUS_RESOURCE_LIMIT && size==160);
    void *a=allocate(&h,40,2),*b=allocate(&h,32,1),*c=allocate(&h,100,0),*d=allocate(&h,80,1);
    assert(cabi_heap_set_reference(&h,a,0,b)==0); assert(cabi_heap_set_reference(&h,b,0,a)==0);
    assert(cabi_heap_set_reference(&h,a,1,c)==0); assert(cabi_heap_set_reference(&h,d,0,d)==0);
    assert(cabi_heap_set_reference(&h,a,2,b)==CABI_STATUS_INVALID_ARGUMENT);
    assert(cabi_heap_set_reference(&h,a,1,(char*)c+1)==CABI_STATUS_INVALID_ADDRESS);
    memset(c,0x5a,100); memset((char*)d+8,0x3b,72);
    void *roots[]={a,NULL,a}; assert(cabi_heap_collect(&h,roots,3)==0);
    assert(cabi_heap_statistics(&h,&s)==0 && s.live_objects==3 && s.live_bytes==172);
    assert(((unsigned char*)c)[99]==0x5a); assert(allocate(&h,80,0)==d);
    /* Corrupt a reachable edge: collection must fail without reclaiming anything. */
    ((void**)a)[0]=(char*)b+1;
    assert(cabi_heap_collect(&h,roots,1)==CABI_STATUS_INVALID_ADDRESS);
    assert(cabi_heap_statistics(&h,&s)==0 && s.live_objects==4);
    ((void**)a)[0]=b; void *bad[]={ (char*)a+1 };
    assert(cabi_heap_collect(&h,bad,1)==CABI_STATUS_INVALID_ADDRESS);
    assert(cabi_heap_collect(&h,NULL,0)==0);
    assert(cabi_heap_statistics(&h,&s)==0 && !s.live_objects && s.free_bytes==sizeof(arena)-32 && s.largest_free==s.free_bytes);
    assert(allocate(&h,sizeof(arena)-32,0)==a);
    void *out=(void*)1; assert(cabi_heap_allocate(&h,1,0,&out)==CABI_STATUS_OUT_OF_MEMORY && !out);
    assert(cabi_heap_collect(&h,NULL,0)==0);
    assert(cabi_heap_allocate(&h,SIZE_MAX,0,&out)==CABI_STATUS_RESOURCE_LIMIT && !out);
    /* Reverse-address chain, forcing repeated scans; cycle and deep graph. */
    void *last=NULL;
    for(int i=0;i<128;i++) { void *p=allocate(&h,8,1); assert(cabi_heap_set_reference(&h,p,0,last)==0); last=p; }
    assert(cabi_heap_collect(&h,&last,1)==0);
    assert(cabi_heap_statistics(&h,&s)==0 && s.live_objects==128);
    assert(cabi_heap_collect(&h,NULL,0)==0);
    assert(cabi_heap_statistics(&h,&s)==0 && s.free_bytes==sizeof(arena)-32);
}
static int sequence[16],n,fail;
static int64_t trap(uint32_t nr,uint64_t a,uint64_t b,uint64_t c,uint64_t d,uint64_t e,uint64_t f) {
    (void)nr;(void)a;(void)b;(void)c;(void)d;(void)e;(void)f; return CABI_STATUS_NOT_SUPPORTED;
}
static int64_t start(cabi_runtime_context *c,cabi_runtime_stage stage) {
    sequence[n++]=(int)stage+1;
    assert(c->startup && c->trap==trap && c->architecture==CABI_ARCH_X64);
    if((int)stage==fail) return CABI_STATUS_OUT_OF_MEMORY;
    (void)allocate(&c->heap,64,0); return 0;
}
static void stop(cabi_runtime_context *c,cabi_runtime_stage stage) { assert(c->heap.base==arena); sequence[n++]=-((int)stage+1); }
static int32_t main_callback(const cabi_startup *s,cabi_managed_trap t,uint32_t arch) {
    assert(s && t==trap && arch==CABI_ARCH_X64); sequence[n++]=99; return 42;
}
static void lifecycle_test(void) {
    cabi_runtime_context c; cabi_startup s={0};
    for(fail=0;fail<=CABI_RUNTIME_STAGE_COUNT;fail++) {
        n=0; int rc=cabi_runtime_bootstrap(&c,arena,sizeof(arena),&s,trap,CABI_ARCH_X64,main_callback,start,stop);
        assert(rc==(fail==CABI_RUNTIME_STAGE_COUNT?42:125));
        int started=fail==CABI_RUNTIME_STAGE_COUNT?fail:fail+1;
        for(int i=0;i<started;i++) assert(sequence[i]==i+1);
        int pos=started; if(fail==CABI_RUNTIME_STAGE_COUNT) assert(sequence[pos++]==99);
        for(int i=fail;i>0;i--) assert(sequence[pos++]==-i);
        assert(n==pos && !c.heap.base && !c.startup && !c.trap);
        for(size_t i=0;i<sizeof(arena);i++) assert(!arena[i]);
    }
    n=0; assert(cabi_runtime_bootstrap(&c,arena,sizeof(arena),&s,trap,0,main_callback,start,stop)==125 && n==0);
}
static void memory_test(void) {
    unsigned char a[16],b[16];
    assert(memset(a,0x123,sizeof(a))==a);
    for(size_t i=0;i<sizeof(a);i++) assert(a[i]==0x23);
    for(size_t i=0;i<sizeof(b);i++) b[i]=(unsigned char)i;
    assert(memcpy(a,b,sizeof(a))==a && !memcmp(a,b,sizeof(a)));
    assert(memmove(a+2,a,10)==a+2);
    for(size_t i=0;i<10;i++) assert(a[2+i]==i);
    assert(memmove(a,a+2,10)==a);
    for(size_t i=0;i<10;i++) assert(a[i]==i);
    a[0]=255; assert(memcmp(a,b,1)>0 && memcmp(b,a,1)<0);
    assert(!memcmp(a,b,0));
}
int main(void) { heap_test(); lifecycle_test(); memory_test(); puts("PASS: isolated heap, checked sizes, root tracing, cycles, failed-collection rollback, lifecycle and reverse teardown"); }
