#include "cabi_dispatch.h"
#include <assert.h>
#include <string.h>
#include <stdio.h>

typedef struct { uint8_t memory[4096]; unsigned pins, writes; int deny; } fixture;
static int64_t pin(void *ctx, uint64_t a, size_t n, int write, void **alias, void **cookie) {
    fixture *f = ctx;
    if (a < 0x1000 || a >= 0x2000 || n > 0x2000-a || (write && f->deny)) return CABI_STATUS_INVALID_ADDRESS;
    *alias = f->memory + (a-0x1000); *cookie = f; ++f->pins; return 0;
}
static void unpin(void *ctx, void *cookie) { fixture *f = ctx; assert(cookie == ctx && f->pins); --f->pins; }
static int64_t clock_read(void *ctx, uint64_t *v) { (void)ctx; *v = 123456; return 0; }
static int64_t write_console(void *ctx, uint64_t h, const uint8_t *b, size_t n, uint64_t *v) {
    fixture *f = ctx; if (h != 9) return CABI_STATUS_BAD_HANDLE;
    assert(n == 3 && memcmp(b,"abc",3)==0); ++f->writes; *v = n; return 0;
}
static int64_t exit_bad(void *ctx, int32_t code) { (void)ctx; assert(code == -1); return 0; }
int main(void) {
    fixture f = {0};
    cabi_provider p = { .context=&f, .info={40,1,0,1,12,0,0x1000,0x2000}, .pin=pin, .unpin=unpin, .clock_monotonic=clock_read, .console_write=write_console, .process_exit=exit_bad };
    uint64_t a[6] = {0x1000,40};
    assert(cabi_dispatch(&p,CABI_CALL_ABI_QUERY,a)==0 && f.pins==0);
    cabi_info info; memcpy(&info,f.memory,40); assert(info.size==40 && info.features==0 && info.user_end==0x2000);
    a[1]=39; assert(cabi_dispatch(&p,CABI_CALL_ABI_QUERY,a)==CABI_STATUS_BUFFER_TOO_SMALL);
    a[1]=40; a[2]=1; assert(cabi_dispatch(&p,CABI_CALL_ABI_QUERY,a)==CABI_STATUS_INVALID_ARGUMENT); a[2]=0;
    assert(cabi_dispatch(&p,UINT64_C(0x100000000),a)==CABI_STATUS_NOT_SUPPORTED);
    assert(cabi_dispatch(&p,0xffff,a)==CABI_STATUS_NOT_SUPPORTED);
    a[0]=0x1ff0; assert(cabi_dispatch(&p,CABI_CALL_ABI_QUERY,a)==CABI_STATUS_INVALID_ADDRESS);
    a[0]=0x1040; a[1]=0; assert(cabi_dispatch(&p,CABI_CALL_CLOCK_MONOTONIC,a)==0);
    uint64_t v; memcpy(&v,f.memory+64,8); assert(v==123456);
    memcpy(f.memory+128,"abc",3); uint64_t w[6]={9,0x1080,3,0x1090};
    f.deny=1; assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_WRITE,w)==CABI_STATUS_INVALID_ADDRESS && f.writes==0 && f.pins==0); f.deny=0;
    w[1]=0x1fff; assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_WRITE,w)==CABI_STATUS_INVALID_ADDRESS && f.writes==0); w[1]=0x1080;
    w[0]=7; assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_WRITE,w)==CABI_STATUS_BAD_HANDLE && f.writes==0 && f.pins==0); w[0]=9;
    assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_WRITE,w)==0 && f.writes==1 && f.pins==0); memcpy(&v,f.memory+144,8); assert(v==3);
    uint64_t e[6]={UINT64_MAX}; assert(cabi_dispatch(&p,CABI_CALL_PROCESS_EXIT,e)==CABI_STATUS_IO_ERROR);
    e[0]=UINT32_MAX; assert(cabi_dispatch(&p,CABI_CALL_PROCESS_EXIT,e)==CABI_STATUS_INVALID_ARGUMENT);
    p.console_write=NULL; assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_WRITE,w)==CABI_STATUS_NOT_SUPPORTED);
    puts("CABI dispatcher host checks: PASS"); return 0;
}
