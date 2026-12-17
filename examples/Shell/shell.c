/* BSD-3-Clause. No kernel object references, libc, or embedded command registry. */
#include "shell.h"
static size_t length_of(const char *p) { size_t n=0;while(p[n]) n++;return n; }
static int equal(const uint8_t *a,const char *b) {size_t i=0;while(a[i] && b[i] && a[i]==(uint8_t)b[i])i++;return a[i]==(uint8_t)b[i];}
static int space(uint8_t c) {return c==' ' || c=='\t';}
int64_t shell_parse(const char *line,size_t length,cabi_spawn_header *header,uint8_t *args,size_t capacity) {
    if(!line || !header || !args || length>=SHELL_LINE_BYTES || capacity>CABI_SPAWN_MAX_BYTES-sizeof(*header))return CABI_STATUS_INVALID_ARGUMENT;
    size_t i=0,n=0;uint32_t argc=0;
    while(i<length) {
        while(i<length && space((uint8_t)line[i]))i++;
        if(i==length)break;
        if(argc==CABI_SPAWN_MAX_ARGS)return CABI_STATUS_RESOURCE_LIMIT;
        uint8_t quote=0;
        while(i<length) {
            uint8_t c=(uint8_t)line[i];
            if(!quote && space(c))break;
            i++;
            if(c=='\'' || c=='"') {
                if(!quote){quote=c;continue;}
                if(quote==c){quote=0;continue;}
            }
            if(c=='\\' && quote!='\'') {
                /* Only escape a quote, space, tab or another backslash.
                 * Keep ordinary path backslashes literal. */
                if(i<length) {uint8_t d=(uint8_t)line[i];if(d=='\\'||d=='"'||d=='\''||space(d)){c=d;i++;}}
            }
            if(!c || c<0x20 || c==0x7f)return CABI_STATUS_INVALID_ARGUMENT;
            if(n>=capacity)return CABI_STATUS_BUFFER_TOO_SMALL;
            args[n++]=c;
        }
        if(quote)return CABI_STATUS_INVALID_ARGUMENT;
        if(n>=capacity)return CABI_STATUS_BUFFER_TOO_SMALL;
        args[n++]=0;argc++;
    }
    header->size=(uint32_t)(sizeof(*header)+n);header->argc=argc;header->flags=0;header->reserved=0;
    if(!argc)return 0;
    return cabi_spawn_valid(header,args,n)?0:CABI_STATUS_INVALID_ARGUMENT;
}
static int64_t call(shell_session *s,uint32_t op,uint64_t a,uint64_t b,uint64_t c,uint64_t d,uint64_t e) {
    const uint64_t args[6]={a,b,c,d,e,0};return s->call(s->context,op,args);
}
static int64_t write_bytes(shell_session *s,uint64_t h,const char *p,size_t n) {
    while(n) {
        uint64_t done=0;
        int64_t status=call(s,CABI_CALL_CONSOLE_WRITE,h,(uintptr_t)p,n,(uintptr_t)&done,0);
        if(status)return status;
        if(!done || done>n)return CABI_STATUS_IO_ERROR;
        p+=(size_t)done;n-=(size_t)done;
    }
    return 0;
}
static int64_t text(shell_session *s,uint64_t h,const char *p) {return write_bytes(s,h,p,length_of(p));}
static int64_t style(shell_session *s,uint64_t h,uint32_t fg) {
    const cabi_console_style v={sizeof(v),fg,0,0};return call(s,CABI_CALL_CONSOLE_SET_STYLE,h,(uintptr_t)&v,sizeof(v),0,0);
}
static void number(shell_session *s,uint64_t h,int64_t v) {
    char b[21];size_t n=0;uint64_t magnitude=(uint64_t)v;
    if(v<0){(void)text(s,h,"-");magnitude=0-magnitude;}
    do{b[n++]=(char)('0'+magnitude%10);magnitude/=10;}while(magnitude);
    while(n)(void)write_bytes(s,h,b+--n,1);
}
static void report(shell_session *s,const char *message,int64_t value) {
    (void)style(s,s->error,0xff5555);(void)text(s,s->error,message);number(s,s->error,value);
    (void)text(s,s->error,"\n");(void)style(s,s->error,0xffffff);
}
static void remember(shell_session *s,const char *line,size_t n) {
    for(size_t i=0;i<n;i++)s->history[s->history_next][i]=line[i];
    s->history[s->history_next][n]=0;
    s->history_next=(s->history_next+1)%SHELL_HISTORY_COUNT;
    if(s->history_count<SHELL_HISTORY_COUNT)s->history_count++;
}
/* The console read contract for this bootstrap profile supplies raw UTF-8
 * bytes, CR/LF, backspace and DEL, with no service-side echo. */
static int64_t read_line(shell_session *s,char *line,size_t *n) {
    *n=0;int overflow=0;
    for(;;) {
        uint8_t c=0;uint64_t got=0;
        int64_t status=call(s,CABI_CALL_CONSOLE_READ,s->input,(uintptr_t)&c,1,UINT64_MAX,(uintptr_t)&got);
        if(status)return status;
        if(!got)return *n? (overflow?CABI_STATUS_RESOURCE_LIMIT:0):CABI_STATUS_END_OF_STREAM;
        if(got!=1)return CABI_STATUS_IO_ERROR;
        if(s->skip_lf){s->skip_lf=0;if(c=='\n')continue;}
        if(c=='\r' || c=='\n') {s->skip_lf=c=='\r';status=text(s,s->output,"\n");return status?status:overflow?CABI_STATUS_RESOURCE_LIMIT:0;}
        if(c==8 || c==127) {
            if(!overflow && *n) {
                /* Remove the entire preceding UTF-8 code point. */
                do{--*n;}while(*n && ((uint8_t)line[*n]&0xc0)==0x80);
                status=text(s,s->output,"\b \b");if(status)return status;
            }
            continue;
        }
        if(c<0x20 && c!='\t')continue;
        if(*n==SHELL_LINE_BYTES-1){overflow=1;continue;}
        if(!overflow){line[(*n)++]=(char)c;status=write_bytes(s,s->output,(const char *)&c,1);if(status)return status;}
    }
}
static int32_t run_command(shell_session *s,char *line,size_t n,int *quit) {
    /* Header and byte payload are contiguous; no process pointers in packet. */
    struct {cabi_spawn_header header;uint8_t bytes[SHELL_LINE_BYTES];} req;
    req.header.stdin_handle=s->input;req.header.stdout_handle=s->output;req.header.stderr_handle=s->error;
    int64_t status=shell_parse(line,n,&req.header,req.bytes,sizeof(req.bytes));
    if(status){report(s,"Invalid command: ",status);return 2;}
    if(!req.header.argc)return s->last_exit;
    remember(s,line,n);
    if(equal(req.bytes,"exit") && req.header.argc==1){*quit=1;return s->last_exit;}
    if(equal(req.bytes,"history") && req.header.argc==1){
        unsigned first=(s->history_next+SHELL_HISTORY_COUNT-s->history_count)%SHELL_HISTORY_COUNT;
        for(unsigned i=0;i<s->history_count;i++){(void)text(s,s->output,s->history[(first+i)%SHELL_HISTORY_COUNT]);(void)text(s,s->output,"\n");}
        return 0;
    }
    uint64_t handle=0;
    status=call(s,CABI_CALL_PROCESS_SPAWN,(uintptr_t)&req,req.header.size,(uintptr_t)&handle,0,0);
    if(status || !handle){report(s,"Cannot launch command: ",status?status:CABI_STATUS_IO_ERROR);return 127;}
    cabi_wait_result result={0};
    status=call(s,CABI_CALL_PROCESS_WAIT,handle,UINT64_MAX,(uintptr_t)&result,sizeof(result),0);
    int64_t closed=call(s,CABI_CALL_HANDLE_CLOSE,handle,0,0,0,0);
    if(status || !cabi_wait_valid(&result)){report(s,"Cannot wait for command: ",status?status:CABI_STATUS_IO_ERROR);return 126;}
    if(closed){report(s,"Cannot close child handle: ",closed);return 126;}
    if(result.kind!=CABI_WAIT_EXITED){report(s,"Command terminated abnormally: ",result.kind);return 125;}
    return result.exit_code;
}
int32_t shell_run(shell_session *s) {
    if(!s || !s->call || !s->input || !s->output || !s->error)return 1;
    cabi_info info={0};
    if(call(s,CABI_CALL_ABI_QUERY,(uintptr_t)&info,sizeof(info),0,0,0) || info.size!=sizeof(info) || info.major!=CABI_MAJOR ||
       (info.features&SHELL_REQUIRED)!=SHELL_REQUIRED){(void)text(s,s->error,"Required CABI services unavailable.\n");return 1;}
    s->history_next=0;s->history_count=0;s->skip_lf=0;s->last_exit=0;
    if(style(s,s->output,0x55ffff) || text(s,s->output,"Cosmospolitan Shell (CABI bootstrap)\n"))return 1;
    char line[SHELL_LINE_BYTES];
    for(;;) {
        if(style(s,s->output,0x55ff55) || text(s,s->output,"System:> ") || style(s,s->output,0x55ffff))return 1;
        size_t n=0;int64_t status=read_line(s,line,&n);
        if(status==CABI_STATUS_END_OF_STREAM)return s->last_exit;
        if(status==CABI_STATUS_RESOURCE_LIMIT){report(s,"Input too long: ",status);s->last_exit=2;continue;}
        if(status){report(s,"Console read failed: ",status);return 1;}
        if(style(s,s->output,0xffffff))return 1;
        int quit=0;s->last_exit=run_command(s,line,n,&quit);
        if(quit)return s->last_exit;
    }
}
