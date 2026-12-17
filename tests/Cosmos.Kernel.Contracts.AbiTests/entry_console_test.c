#include "cabi_dispatch.h"
#include "cabi_x64_entry.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>
typedef struct {
    uint8_t bytes[4096]; unsigned pins,calls,closes,clears;
    int deny, fail, revoke;
    cabi_console_style style;
} fixture;
static int64_t pin(void *c,uint64_t addr,size_t n,int write,void **alias,void **cookie) {
    fixture *f=c;
    if(addr<0x1000 || addr>=0x2000 || n>0x2000-addr || (write && f->deny)) return CABI_STATUS_INVALID_ADDRESS;
    *alias=f->bytes+(addr-0x1000); *cookie=f; ++f->pins; return 0;
}
static void unpin(void *c,void *cookie) { fixture *f=c; assert(c==cookie && f->pins); --f->pins; }
static int64_t read_console(void *c,uint64_t h,uint8_t *b,size_t n,uint64_t deadline,uint64_t *got) {
    fixture *f=c; if(h!=9) return CABI_STATUS_BAD_HANDLE; ++f->calls;
    assert(deadline==123); if(f->fail) { if(n) b[0]=0x77; return CABI_STATUS_TIMED_OUT; }
    if(n>=2) { b[0]='o'; b[1]='k'; *got=2; } return 0;
}
static int64_t set_style(void *c,uint64_t h,const cabi_console_style *s) { fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE; f->style=*s; return 0; }
static int64_t get_style(void *c,uint64_t h,cabi_console_style *s) { fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE; *s=f->style; return 0; }
static int64_t clear_console(void *c,uint64_t h) { fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE; ++f->clears; return 0; }
static int64_t size_console(void *c,uint64_t h,uint32_t *cols,uint32_t *rows) { (void)c; if(h!=9)return CABI_STATUS_BAD_HANDLE; *cols=80; *rows=25; return 0; }
static int64_t close_handle(void *c,uint64_t h) { fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE; ++f->closes; return 0; }
static int64_t read_key(void *c,uint64_t h,uint64_t deadline,cabi_console_key *key) {
    fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE; assert(deadline==UINT64_MAX && f->pins==1); ++f->calls;
    *key=(cabi_console_key){f->fail?12u:8u,0}; return f->revoke?CABI_STATUS_END_OF_STREAM:0;
}
static int64_t get_cursor(void *c,uint64_t h,cabi_console_cursor *cursor) {
    fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE; ++f->calls;
    *cursor=(cabi_console_cursor){24,80,25,f->fail?80u:17u,2,0}; return 0;
}
static int64_t set_cursor(void *c,uint64_t h,uint32_t x,uint32_t y) {
    fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE;
    if(x>=80 || y>=25)return CABI_STATUS_INVALID_ARGUMENT;
    ++f->calls;return 0;
}
static int64_t edit_control(void *c,uint64_t h,uint32_t action) {
    fixture *f=c; if(h!=9)return CABI_STATUS_BAD_HANDLE;assert(action<=5);++f->calls;return 0;
}
static int validate(void *c,uint64_t ip,uint64_t sp) { cabi_provider *p=c; fixture *f=p->context; return !f->revoke && ip==0x1800 && sp==0x1900; }
static int64_t bridge(void *c,uint64_t n,const uint64_t a[6]) { return cabi_dispatch(c,n,a); }
static int64_t revoke_on_call(void *c,uint64_t n,const uint64_t a[6]) { cabi_provider *p=c; fixture *f=p->context; (void)n;(void)a;f->revoke=1;return 0; }
static int64_t check_args(void *c,uint64_t n,const uint64_t a[6]) { (void)c;assert(n==0x12345678);for(unsigned i=0;i<6;++i)assert(a[i]==i+1);return -19; }
static uint64_t get64(fixture *f,size_t i) { uint64_t v;memcpy(&v,f->bytes+i,8);return v; }
int main(void) {
    cabi_x64_msr_plan plan={0};
    assert(cabi_x64_plan_msrs(8,16,0x2b,0x23,UINT64_C(0xffff800000001000),0x500,&plan));
    assert(plan.star==((UINT64_C(0x1b)<<48)|(UINT64_C(8)<<32)) && plan.fmask==CABI_X64_FMASK && plan.efer==0x501);
    assert(!cabi_x64_plan_msrs(8,24,0x2b,0x23,UINT64_C(0xffff800000001000),0x500,&plan));
    assert(!cabi_x64_plan_msrs(8,16,0x2b,0x23,0x1000,0x500,&plan));
    fixture f={0};
    cabi_provider p={.context=&f,.info={40,1,0,1,12,0,0x1000,0x2000},.pin=pin,.unpin=unpin,.handle_close=close_handle,.console_read=read_console,.console_set_style=set_style,.console_get_style=get_style,.console_clear=clear_console,.console_get_size=size_console};
    uint64_t a[6]={9,0x1100,16,123,0x1200};
    assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ,a)==0 && f.pins==0 && f.calls==1 && get64(&f,0x200)==2 && !memcmp(f.bytes+0x100,"ok",2));
    f.fail=1; memset(f.bytes+0x100,0x5a,16); memset(f.bytes+0x200,0x5a,8);
    assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ,a)==CABI_STATUS_TIMED_OUT && f.pins==0 && f.bytes[0x100]==0x5a && f.bytes[0x200]==0x5a); f.fail=0;
    f.deny=1;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ,a)==CABI_STATUS_INVALID_ADDRESS && f.calls==2 && f.pins==0); f.deny=0;
    a[4]=0x1101;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ,a)==CABI_STATUS_INVALID_ARGUMENT && f.calls==2); a[4]=0x1200;
    a[1]=0x1fff;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ,a)==CABI_STATUS_INVALID_ADDRESS && f.calls==2);
    cabi_console_style s={16,0x00ffff,0,0};memcpy(f.bytes+0x100,&s,16);
    uint64_t st[6]={9,0x1100,16};assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_SET_STYLE,st)==0 && f.style.foreground==0x00ffff);
    s.flags=1;memcpy(f.bytes+0x100,&s,16);assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_SET_STYLE,st)==CABI_STATUS_INVALID_ARGUMENT && !f.style.flags);
    st[1]=0x1300;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_GET_STYLE,st)==0 && !memcmp(f.bytes+0x300,&f.style,16));
    uint64_t dims[6]={9,0x1400,0x1404};assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_GET_SIZE,dims)==0 && get64(&f,0x400)==((UINT64_C(25)<<32)|80));
    dims[2]=0x1402;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_GET_SIZE,dims)==CABI_STATUS_INVALID_ARGUMENT);
    uint64_t h[6]={9};assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_CLEAR,h)==0 && f.clears==1);assert(cabi_dispatch(&p,CABI_CALL_HANDLE_CLOSE,h)==0 && f.closes==1);
    h[0]=8;assert(cabi_dispatch(&p,CABI_CALL_HANDLE_CLOSE,h)==CABI_STATUS_BAD_HANDLE && f.closes==1);
    uint64_t edit[6]={9,0x1500,8,UINT64_MAX};
    p.info.features=CABI_FEATURE_CONSOLE_EDITING;
    assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ_KEY,edit)==CABI_STATUS_NOT_SUPPORTED);
    uint64_t query[6]={0x1600,40};
    assert(cabi_dispatch(&p,CABI_CALL_ABI_QUERY,query)==0 && !(get64(&f,0x610)&CABI_FEATURE_CONSOLE_EDITING));
    p.console_read_key=read_key;p.console_get_cursor=get_cursor;p.console_set_cursor=set_cursor;p.console_edit_control=edit_control;
    assert(cabi_dispatch(&p,CABI_CALL_ABI_QUERY,query)==0 && (get64(&f,0x610)&CABI_FEATURE_CONSOLE_EDITING));
    unsigned before=f.calls;
    assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ_KEY,edit)==0 && get64(&f,0x500)==8 && f.pins==0 && f.calls==before+1);
    f.deny=1;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ_KEY,edit)==CABI_STATUS_INVALID_ADDRESS && f.calls==before+1 && !f.pins);f.deny=0;
    f.fail=1;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ_KEY,edit)==CABI_STATUS_IO_ERROR && get64(&f,0x500)==8);f.fail=0;
    f.revoke=1;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ_KEY,edit)==CABI_STATUS_END_OF_STREAM && get64(&f,0x500)==8);f.revoke=0;
    edit[3]=0;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_READ_KEY,edit)==CABI_STATUS_INVALID_ARGUMENT);
    edit[2]=24;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_GET_CURSOR,edit)==0 && get64(&f,0x500)==((UINT64_C(80)<<32)|24));
    f.fail=1;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_GET_CURSOR,edit)==CABI_STATUS_IO_ERROR && get64(&f,0x500)==((UINT64_C(80)<<32)|24));f.fail=0;
    uint64_t move[6]={9,17,2};assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_SET_CURSOR,move)==0);
    move[1]=UINT64_MAX;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_SET_CURSOR,move)==CABI_STATUS_INVALID_ARGUMENT);
    move[1]=80;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_SET_CURSOR,move)==CABI_STATUS_INVALID_ARGUMENT);
    move[1]=5;move[2]=0;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_EDIT_CONTROL,move)==0);
    move[1]=6;assert(cabi_dispatch(&p,CABI_CALL_CONSOLE_EDIT_CONTROL,move)==CABI_STATUS_INVALID_ARGUMENT);
    cabi_x64_anchor anchor={.ss=0x23,.cs=0x2b,.context=&p,.validate_return=validate,.dispatch=bridge};
    cabi_x64_frame frame={.rip=0x1800,.rsp=0x1900,.ss=0x23,.cs=0x2b,.flags=UINT64_MAX,.rax=CABI_CALL_ABI_QUERY,.rdi=0x1000,.rsi=40};
    assert(cabi_x64_dispatch_frame(&frame,&anchor)==1 && frame.rax==0 && frame.flags==(CABI_X64_ARITH_FLAGS|CABI_X64_RETURN_FLAGS));
    frame.rip=UINT64_C(0xffff800000001000);assert(!cabi_x64_dispatch_frame(&frame,&anchor)); frame.rip=0x1800;
    frame.cs=8;assert(!cabi_x64_dispatch_frame(&frame,&anchor)); frame.cs=0x2b;
    frame.rsp=0x1800;assert(!cabi_x64_dispatch_frame(&frame,&anchor)); frame.rsp=0x1900;
    anchor.dispatch=check_args;frame.rax=0x12345678;frame.rdi=1;frame.rsi=2;frame.rdx=3;frame.r10=4;frame.r8=5;frame.r9=6;
    assert(cabi_x64_dispatch_frame(&frame,&anchor)==1 && (int64_t)frame.rax==-19);
    anchor.dispatch=revoke_on_call;assert(!cabi_x64_dispatch_frame(&frame,&anchor));
    assert(!f.pins);puts("CABI console + x64 frame dispatch host checks: PASS");return 0;
}
