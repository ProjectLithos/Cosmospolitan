/* BSD-3-Clause. No kernel memory, scheduler, libc or hardware dependencies. */
#include "runtime_heap.h"
#define LIVE 1u
#define MARK 2u
#define SCANNED 4u
typedef struct { size_t span, bytes; uint32_t refs, flags; uint64_t reserved; } block;
_Static_assert(sizeof(block)==32 && sizeof(void*)==8,"64-bit heap layout");
static void zero(void *ptr,size_t bytes) {
    volatile unsigned char *p=ptr;
    while(bytes--) *p++=0;
}
static block *at(const cabi_heap *h,size_t offset) { return (block *)(void *)(h->base+offset); }
static void free_block(block *b,size_t span) {
    b->span=span; b->bytes=0; b->refs=0; b->flags=0; b->reserved=0;
}
static int valid(const cabi_heap *h) {
    if(!h || !h->base || ((uintptr_t)h->base&15u) || h->bytes<CABI_HEAP_MIN_BYTES ||
       (h->bytes&15u) || h->bytes>UINTPTR_MAX-(uintptr_t)h->base) return 0;
    for(size_t off=0;off<h->bytes;) {
        if(h->bytes-off<sizeof(block)) return 0;
        const block *b=at(h,off);
        if(b->span<CABI_HEAP_MIN_BYTES || (b->span&15u) || b->span>h->bytes-off || b->reserved ||
           (b->flags&~(LIVE|MARK|SCANNED))) return 0;
        if(b->flags&LIVE) {
            if(!b->bytes || b->bytes>b->span-sizeof(block) || b->refs>b->bytes/sizeof(void*)) return 0;
        } else if(b->flags || b->bytes || b->refs) return 0;
        off+=b->span;
    }
    return 1;
}
static block *find(const cabi_heap *h,const void *p) {
    if(!p) return NULL;
    for(size_t off=0;off<h->bytes;) {
        block *b=at(h,off);
        if((b->flags&LIVE) && (const void *)(b+1)==p) return b;
        off+=b->span;
    }
    return NULL;
}
int64_t cabi_runtime_object_size(size_t base,size_t count,size_t element,size_t *result) {
    if(!result || !base) return CABI_STATUS_INVALID_ARGUMENT;
    if(element && count>(SIZE_MAX-base)/element) return CABI_STATUS_RESOURCE_LIMIT;
    *result=base+count*element; return CABI_STATUS_OK;
}
int64_t cabi_heap_init(cabi_heap *h,void *arena,size_t bytes) {
    if(!h || !arena || ((uintptr_t)arena&15u) || bytes<CABI_HEAP_MIN_BYTES || (bytes&15u) ||
       bytes>UINTPTR_MAX-(uintptr_t)arena || sizeof(*h)>UINTPTR_MAX-(uintptr_t)h ||
       ((uintptr_t)h<(uintptr_t)arena+bytes && (uintptr_t)arena<(uintptr_t)h+sizeof(*h)))
        return CABI_STATUS_INVALID_ARGUMENT;
    zero(arena,bytes); h->base=arena; h->bytes=bytes; free_block(at(h,0),bytes);
    return CABI_STATUS_OK;
}
int64_t cabi_heap_allocate(cabi_heap *h,size_t bytes,uint32_t refs,void **result) {
    if(!result || !bytes || refs>bytes/sizeof(void*)) return CABI_STATUS_INVALID_ARGUMENT;
    *result=NULL;
    if(!valid(h)) return CABI_STATUS_INVALID_ARGUMENT;
    if(bytes>SIZE_MAX-sizeof(block)-15u) return CABI_STATUS_RESOURCE_LIMIT;
    size_t needed=(bytes+sizeof(block)+15u)&~(size_t)15u;
    for(size_t off=0;off<h->bytes;) {
        block *b=at(h,off);
        if(!b->flags && b->span>=needed) {
            size_t remaining=b->span-needed;
            if(remaining>=CABI_HEAP_MIN_BYTES) {
                free_block(at(h,off+needed),remaining); b->span=needed;
            }
            zero(b+1,b->span-sizeof(block)); b->bytes=bytes; b->refs=refs; b->flags=LIVE;
            *result=b+1; return CABI_STATUS_OK;
        }
        off+=b->span;
    }
    return CABI_STATUS_OUT_OF_MEMORY;
}
int64_t cabi_heap_set_reference(cabi_heap *h,void *object,uint32_t slot,void *target) {
    if(!valid(h)) return CABI_STATUS_INVALID_ARGUMENT;
    block *b=find(h,object);
    if(!b || (target && !find(h,target))) return CABI_STATUS_INVALID_ADDRESS;
    if(slot>=b->refs) return CABI_STATUS_INVALID_ARGUMENT;
    ((void **)object)[slot]=target; return CABI_STATUS_OK;
}
static void clear_marks(cabi_heap *h) {
    for(size_t off=0;off<h->bytes;) { block *b=at(h,off); b->flags&=LIVE; off+=b->span; }
}
static int mark(cabi_heap *h,const void *p) {
    if(!p) return 1;
    block *b=find(h,p); if(!b) return 0; b->flags|=MARK; return 1;
}
int64_t cabi_heap_collect(cabi_heap *h,void *const *roots,size_t count) {
    if(!valid(h) || (count && !roots)) return CABI_STATUS_INVALID_ARGUMENT;
    clear_marks(h);
    for(size_t i=0;i<count;i++) if(!mark(h,roots[i])) goto bad_reference;
    /* No recursion or allocation during collection. Repeat only while new
     * objects have been scanned (cycles terminate after each block once). */
    int progress;
    do {
        progress=0;
        for(size_t off=0;off<h->bytes;) {
            block *b=at(h,off);
            if((b->flags&(LIVE|MARK|SCANNED))==(LIVE|MARK)) {
                void **refs=(void **)(b+1);
                for(uint32_t j=0;j<b->refs;j++) if(!mark(h,refs[j])) goto bad_reference;
                b->flags|=SCANNED; progress=1;
            }
            off+=b->span;
        }
    } while(progress);
    /* No reclamation takes place until every reachable reference was valid. */
    for(size_t off=0;off<h->bytes;) {
        block *b=at(h,off);
        if(b->flags==LIVE) { zero(b+1,b->span-sizeof(block)); free_block(b,b->span); }
        else b->flags&=LIVE;
        off+=b->span;
    }
    for(size_t off=0;off<h->bytes;) {
        block *b=at(h,off);
        if(!b->flags) {
            while(b->span<h->bytes-off) {
                block *next=at(h,off+b->span);
                if(next->flags) break;
                size_t span=next->span; zero(next,sizeof(*next)); b->span+=span;
            }
        }
        off+=b->span;
    }
    return CABI_STATUS_OK;
bad_reference:
    clear_marks(h); return CABI_STATUS_INVALID_ADDRESS;
}
int64_t cabi_heap_statistics(const cabi_heap *h,cabi_heap_stats *out) {
    if(!out || !valid(h)) return CABI_STATUS_INVALID_ARGUMENT;
    cabi_heap_stats s={0,0,0,0};
    for(size_t off=0;off<h->bytes;) {
        const block *b=at(h,off);
        if(b->flags&LIVE) { s.live_objects++; s.live_bytes+=b->bytes; }
        else { size_t n=b->span-sizeof(block); s.free_bytes+=n; if(n>s.largest_free) s.largest_free=n; }
        off+=b->span;
    }
    *out=s; return CABI_STATUS_OK;
}
