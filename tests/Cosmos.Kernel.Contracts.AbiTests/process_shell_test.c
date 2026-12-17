/* Exercise real shell logic through the reference ABI dispatcher. BSD-3-Clause. */
#include "cabi_dispatch.h"
#include "shell.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>
typedef struct {
    const char *input;size_t at;
    char output[32768];size_t used;
    unsigned pins,spawns,waits,closes,styles;
    int open,deny,wrong_result,fail_spawn;
} fixture;
/* Host-only identity mapping for addresses from our trusted test process.
 * This is NOT an example of safe kernel pinning. */
static int64_t pin(void *ctx,uint64_t addr,size_t n,int write,void **alias,void **cookie) {
    fixture *f=ctx;
    if(addr<4096 || n>4096 || (write && f->deny))return CABI_STATUS_INVALID_ADDRESS;
    *alias=(void *)(uintptr_t)addr;*cookie=ctx;f->pins++;return 0;
}
static void unpin(void *ctx,void *cookie){fixture *f=ctx;assert(cookie==ctx && f->pins);f->pins--;}
static int64_t write_console(void *ctx,uint64_t h,const uint8_t *p,size_t n,uint64_t *done) {
    fixture *f=ctx;if(h!=2 && h!=3)return CABI_STATUS_BAD_HANDLE;
    /* deliberately short writes */
    if(n>3)n=3;
    assert(n<sizeof(f->output)-f->used);
    memcpy(f->output+f->used,p,n);f->used+=n;f->output[f->used]=0;*done=n;return 0;
}
static int64_t read_console(void *ctx,uint64_t h,uint8_t *p,size_t n,uint64_t deadline,uint64_t *got) {
    fixture *f=ctx;assert(h==1 && n==1 && deadline==UINT64_MAX);
    if(!f->input[f->at]){*got=0;return 0;}
    *p=(uint8_t)f->input[f->at++];*got=1;return 0;
}
static int64_t set_style(void *ctx,uint64_t h,const cabi_console_style *s){fixture *f=ctx;assert(h==2 || h==3);assert(s->size==16);f->styles++;return 0;}
static int64_t spawn(void *ctx,const cabi_spawn_header *h,const uint8_t *args,size_t n,uint64_t *child) {
    fixture *f=ctx;assert(cabi_spawn_valid(h,args,n));assert(!f->open);
    if(h->stdin_handle!=1 || h->stdout_handle!=2 || h->stderr_handle!=3)return CABI_STATUS_ACCESS_DENIED;
    f->spawns++;
    if(f->fail_spawn || !strcmp((const char *)args,"missing"))return CABI_STATUS_NOT_FOUND;
    if(!strcmp((const char *)args,"echo")){
        const char expected[]="echo\0hello world\0\0";
        assert(n==sizeof(expected)-1 && !memcmp(args,expected,n));
    }
    f->open=1;*child=77;return 0;
}
static int64_t wait_child(void *ctx,uint64_t h,uint64_t deadline,cabi_wait_result *r){fixture *f=ctx;if(!f->open||h!=77)return CABI_STATUS_BAD_HANDLE;assert(deadline==UINT64_MAX);f->waits++;*r=(cabi_wait_result){16,f->wrong_result?99:1,7,0};return 0;}
static int64_t close_child(void *ctx,uint64_t h){fixture *f=ctx;if(!f->open||h!=77)return CABI_STATUS_BAD_HANDLE;f->closes++;f->open=0;return 0;}
static int64_t pid(void *ctx,uint64_t *out){(void)ctx;*out=101;return 0;}
static int64_t trap(void *ctx,uint32_t op,const uint64_t args[6]){return cabi_dispatch(ctx,op,args);}
int main(void) {
    fixture f={0};
    cabi_provider p={.context=&f,.info={40,1,0,1,12,SHELL_REQUIRED,4096,UINT64_MAX},.pin=pin,.unpin=unpin,.console_write=write_console,.console_read=read_console,.console_set_style=set_style,.process_spawn=spawn,.process_wait=wait_child,.handle_close=close_child,.process_get_id=pid};
    shell_session session={.call=trap,.context=&p,.input=1,.output=2,.error=3};
    f.input="echo \"hello world\" ''\r\nmissing\n../bad\nhi\b\bexit\n";
    assert(shell_run(&session)==2);assert(f.spawns==2 && f.waits==1 && f.closes==1 && !f.open && !f.pins);
    assert(f.styles>5 && strstr(f.output,"Cannot launch command: -5") && strstr(f.output,"Invalid command: -1"));
    struct {cabi_spawn_header header;uint8_t args[64];} req={.header={.stdin_handle=1,.stdout_handle=2,.stderr_handle=3}};
    const char *line="dir 'a b' \"\"";
    assert(shell_parse(line,strlen(line),&req.header,req.args,sizeof(req.args))==0);
    assert(req.header.argc==3 && !memcmp(req.args,"dir\0a b\0\0",9));
    uint64_t h=99;uint64_t a[6]={(uintptr_t)&req,req.header.size,(uintptr_t)&h};
    f.deny=1;assert(cabi_dispatch(&p,CABI_CALL_PROCESS_SPAWN,a)==CABI_STATUS_INVALID_ADDRESS && h==99 && f.spawns==2);f.deny=0;
    req.header.reserved=1;assert(cabi_dispatch(&p,CABI_CALL_PROCESS_SPAWN,a)==CABI_STATUS_INVALID_ARGUMENT && h==99);req.header.reserved=0;
    req.args[0]='/';assert(cabi_dispatch(&p,CABI_CALL_PROCESS_SPAWN,a)==CABI_STATUS_INVALID_ARGUMENT);req.args[0]='d';
    req.args[4]=0xc0;assert(cabi_dispatch(&p,CABI_CALL_PROCESS_SPAWN,a)==CABI_STATUS_INVALID_ARGUMENT);req.args[4]='a';
    a[2]=(uintptr_t)&req;assert(cabi_dispatch(&p,CABI_CALL_PROCESS_SPAWN,a)==CABI_STATUS_INVALID_ARGUMENT);a[2]=(uintptr_t)&h;
    f.fail_spawn=1;assert(cabi_dispatch(&p,CABI_CALL_PROCESS_SPAWN,a)==CABI_STATUS_NOT_FOUND && h==99);f.fail_spawn=0;
    assert(cabi_dispatch(&p,CABI_CALL_PROCESS_SPAWN,a)==0 && h==77 && f.open);
    cabi_wait_result result={0};uint64_t w[6]={h,UINT64_MAX,(uintptr_t)&result,sizeof(result)};
    f.wrong_result=1;assert(cabi_dispatch(&p,CABI_CALL_PROCESS_WAIT,w)==CABI_STATUS_IO_ERROR && result.size==0);f.wrong_result=0;
    w[3]=15;assert(cabi_dispatch(&p,CABI_CALL_PROCESS_WAIT,w)==CABI_STATUS_BUFFER_TOO_SMALL);w[3]=16;
    assert(cabi_dispatch(&p,CABI_CALL_PROCESS_WAIT,w)==0 && result.exit_code==7);
    assert(cabi_dispatch(&p,CABI_CALL_PROCESS_WAIT,w)==0 && result.exit_code==7);
    uint64_t close[6]={h};assert(cabi_dispatch(&p,CABI_CALL_HANDLE_CLOSE,close)==0 && !f.open);
    uint64_t id=0;uint64_t get[6]={(uintptr_t)&id};assert(cabi_dispatch(&p,CABI_CALL_PROCESS_GET_ID,get)==0 && id==101);
    assert(!f.pins);
    assert(shell_parse("dir \"unterminated",17,&req.header,req.args,sizeof(req.args))==CABI_STATUS_INVALID_ARGUMENT);
    assert(shell_parse("../bad",6,&req.header,req.args,sizeof(req.args))==CABI_STATUS_INVALID_ARGUMENT);
    /* The live console bridge supplies CR for Enter, BS for Backspace and
     * DEL for Delete. The bootstrap end-of-line editor treats both erases
     * as backward deletion. Exercise actual command submission after edits. */
    f.at=0;f.used=0;f.output[0]=0;f.spawns=0;f.waits=0;f.closes=0;
    f.input="CabiChilx\bd\r\ncabichildx\177\rhistory\rexitz\b\r";
    assert(shell_run(&session)==0);
    assert(f.spawns==2 && f.waits==2 && f.closes==2 && !f.open && !f.pins);
    assert(strstr(f.output,"\b \b") && strstr(f.output,"CabiChild\n") && strstr(f.output,"cabichild\n"));
    p.info.features=0;f.at=0;assert(shell_run(&session)==1 && strstr(f.output,"Required CABI services unavailable."));
    puts("CABI process dispatch and independent Shell host integration: PASS");return 0;
}
