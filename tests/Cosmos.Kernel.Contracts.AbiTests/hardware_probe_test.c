/* Host tests for the fixed instruction sequence and privileged-entry preflight.
 * Never executes SYSCALL or IRETQ on the host. BSD-3-Clause. */
#include "cabi_x64_probe.h"
#include "cabi_numbers.h"
_Static_assert(CABI_CALL_PROCESS_GET_ID==0x101 && CABI_CALL_PROCESS_EXIT==0x100 && CABI_STATUS_INVALID_ADDRESS==-9,"fixture ABI constants");
#include <assert.h>
#include <stdio.h>
#include <string.h>
static void frame_tests(void)
{
    cabi_x64_frame f={0};f.rip=CABI_PROBE_BASE;f.rsp=CABI_PROBE_STACK;f.rdi=CABI_PROBE_START;
    assert(cabi_probe_frame_valid(&f,0,0));
    f.rip++;assert(!cabi_probe_frame_valid(&f,0,0));f.rip--;
    f.r8=1;assert(!cabi_probe_frame_valid(&f,0,0));f.r8=0;
    f.r12=CABI_PROBE_START;f.rax=0x101;f.rdi=CABI_PROBE_STACK-8;f.rip=CABI_PROBE_BASE+15;
    assert(cabi_probe_frame_valid(&f,0,1));
    f.rdi++;assert(!cabi_probe_frame_valid(&f,0,1));f.rdi--;
    f.rax=0;assert(cabi_probe_frame_valid(&f,1,0));
    f.rax=0x101;f.rdi=CABI_PROBE_START;f.rip=CABI_PROBE_BASE+38;
    assert(cabi_probe_frame_valid(&f,1,1));
    f.rax=(uint64_t)-9;assert(cabi_probe_frame_valid(&f,2,0));
    f.rax=0x100;f.rdi=42;f.rip=CABI_PROBE_BASE+56;
    assert(cabi_probe_frame_valid(&f,2,1));
    assert(!cabi_probe_frame_valid(&f,3,0));
    f.rsp--;assert(!cabi_probe_frame_valid(&f,2,1));
}
static void irq_tests(void)
{
    cabi_x64_frame f={0};
    f.rip=CABI_PROBE_BASE;f.rsp=CABI_PROBE_STACK;f.rdi=CABI_PROBE_START;
    assert(cabi_irq_frame_valid(&f,0,0));
    f.rip+=5;f.cs=27;f.ss=19;f.flags=0x202;
    cabi_irq_continuation state={239,1,2,0};
    assert(cabi_irq_resume_valid(&f,&state,0));
    state.vector=31;assert(!cabi_irq_resume_valid(&f,&state,0));state.vector=239;
    state.phase=1;assert(!cabi_irq_resume_valid(&f,&state,0));state.phase=0;
    f.rip=CABI_PROBE_BASE+24;assert(!cabi_irq_resume_valid(&f,&state,0));
    f.rip=CABI_PROBE_BASE+6;assert(!cabi_irq_resume_valid(&f,&state,0));
    f.rip=CABI_PROBE_BASE+5;f.flags=2;assert(!cabi_irq_resume_valid(&f,&state,0));
    f.flags=0x202;f.rsp--;assert(!cabi_irq_resume_valid(&f,&state,0));f.rsp++;
    f.rip=CABI_PROBE_BASE+24;f.r12=CABI_PROBE_START;f.rax=0x101;f.rdi=CABI_PROBE_STACK-8;
    assert(cabi_irq_frame_valid(&f,0,1));
    f.rip--;assert(!cabi_irq_frame_valid(&f,0,1));
}
static void shell_frame_tests(void)
{
    cabi_x64_frame f={0};cabi_irq_continuation c={0};
    f.rip=CABI_SHELL_BASE;f.rsp=CABI_PROBE_STACK;f.rdi=CABI_PROBE_START;f.flags=0x202;
    assert(cabi_shell_frame_valid(&f,&c,0,0));
    f.rdi++;assert(!cabi_shell_frame_valid(&f,&c,0,0));f.rdi--;
    f.rsp-=1024;f.cs=27;f.ss=19;f.rip=CABI_SHELL_TRAP_RETURN;
    assert(cabi_shell_frame_valid(&f,&c,0,1));
    assert(cabi_shell_frame_valid(&f,&c,1,0));
    f.rip=CABI_SHELL_EXIT_RETURN;assert(cabi_shell_frame_valid(&f,&c,71,1));
    f.rip++;assert(!cabi_shell_frame_valid(&f,&c,71,1));
    f.rip=CABI_SHELL_BASE+0x1234;c.vector=239;c.phase=71;c.rcx=123;c.r11=456;
    assert(cabi_shell_frame_valid(&f,&c,71,0));
    assert(!cabi_shell_frame_valid(&f,&c,70,0));
    c.vector=31;assert(!cabi_shell_frame_valid(&f,&c,71,0));c.vector=239;
    f.rsp=CABI_PROBE_STACK-16u*4096u-1;assert(!cabi_shell_frame_valid(&f,&c,71,0));
    f.rsp=CABI_PROBE_STACK-16u*4096u;assert(cabi_shell_frame_valid(&f,&c,71,0));
    f.rip=CABI_SHELL_BASE+CABI_SHELL_CODE_BYTES;assert(!cabi_shell_frame_valid(&f,&c,71,0));
    f.rip=CABI_SHELL_BASE+0x1234;f.ss=16;assert(!cabi_shell_frame_valid(&f,&c,71,0));
    f.ss=19;f.flags=2;assert(!cabi_shell_frame_valid(&f,&c,71,0));
}
static void root_tests(void)
{
    uint64_t k[512]={0},u[512]={0},d[512]={0},before[512];
    k[256]=0x2007;k[511]=0x3003;u[128]=0x4007;u[255]=0x5007;
    /* Regression: normal CR3 has both slots empty, not an active VM13 binding. */
    assert(cabi_probe_merge_status(d,k,u)==0);
    assert(d[128]==u[128] && d[255]==u[255] && d[256]==0x2003 && d[511]==k[511]);
    assert(k[128]==0 && k[255]==0 && k[256]==0x2007);
    memcpy(before,d,sizeof(d));
    k[128]=0x1003;assert(cabi_probe_merge_status(d,k,u)==38);k[128]=0;
    k[128]=0x1007;assert(cabi_probe_merge_status(d,k,u)==38);k[128]=0;
    k[128]=0x1000;assert(cabi_probe_merge_status(d,k,u)==38);k[128]=0;
    k[255]=1;assert(cabi_probe_merge_status(d,k,u)==39);k[255]=0;
    u[256]=7;assert(cabi_probe_merge_status(d,k,u)==40);u[256]=0;
    u[128]|=128;assert(cabi_probe_merge_status(d,k,u)==40);u[128]&=~UINT64_C(128);
    u[255]=0;assert(cabi_probe_merge_status(d,k,u)==40);u[255]=0x5007;
    u[128]=7;assert(cabi_probe_merge_status(d,k,u)==40);u[128]=0x4007;
    assert(cabi_probe_merge_status(d,k,k)==41);
    assert(!memcmp(before,d,sizeof(d)));
    u[128]|=32;assert(cabi_probe_merge_status(d,k,u)==0);
    assert(cabi_probe_merge_status(k,k,u)==41);
    /* General constructor refuses the former low-linked Shell collision. */
    u[128]=0;u[0]=0x6007;
    assert(cabi_merge_application_root(d,k,u)==0);
    assert(d[0]==u[0] && d[255]==u[255] && d[256]==0x2003 && !d[128]);
    memcpy(before,d,sizeof(d));
    k[0]=0x7003;assert(cabi_merge_application_root(d,k,u)==43);k[0]=0;
    u[400]=0x8007;assert(cabi_merge_application_root(d,k,u)==40);u[400]=0;
    u[0]=7;assert(cabi_merge_application_root(d,k,u)==40);u[0]=0x6007;
    assert(cabi_merge_application_root(d,k,k+1)==41);
    assert(!memcmp(before,d,sizeof(d)));
    assert(cabi_probe_merge_status(d,k,u)==40);
    /* 0.2.26 regression: relocated Shell occupies 128 and 255 only.
     * Retain the live kernel low slot, including supervisor permissions. */
    k[0]=0x7007;u[0]=0;u[128]=0x6007;
    assert(cabi_merge_application_root(d,k,u)==0);
    assert(d[0]==0x7003 && k[0]==0x7007 && d[128]==u[128] && d[255]==u[255]);
}
static void descriptor_tests(void)
{
    /* A valid GDT with a busy 64-bit TSS. Descriptor base is synthetic;
     * the helper never dereferences it. */
    uint8_t gdt[40]={0};
    gdt[13]=0x9a;gdt[14]=0x20;gdt[21]=0x92;
    gdt[24]=103;gdt[29]=0x8b;gdt[33]=0x80;gdt[34]=0xff;gdt[35]=0xff;
    assert(cabi_probe_descriptor_status(gdt,39,8,16,24)==0);
    assert(cabi_probe_descriptor_status(gdt,39,8,0,24)==0);
    assert(cabi_probe_descriptor_status(gdt,39,8,16,0)==33);
    assert(cabi_probe_descriptor_status(gdt,39,8,16,40)==33);
    assert(cabi_probe_descriptor_status(gdt,39,8,24,24)==31);
    assert(cabi_probe_descriptor_status(gdt,38,8,16,24)==31);
    gdt[29]=0x89;assert(cabi_probe_descriptor_status(gdt,39,8,16,24)==33);gdt[29]=0x8b;
    gdt[24]=102;assert(cabi_probe_descriptor_status(gdt,39,8,16,24)==33);gdt[24]=103;
    gdt[21]=0x9a;assert(cabi_probe_descriptor_status(gdt,39,8,16,24)==32);gdt[21]=0x92;
    gdt[33]=0;gdt[34]=0;gdt[35]=0;
    assert(cabi_probe_descriptor_status(gdt,39,8,16,24)==34);
    gdt[26]=0x80;assert(cabi_probe_descriptor_status(gdt,39,8,16,24)==0);
    gdt[33]=0x80;assert(cabi_probe_descriptor_status(gdt,39,8,16,24)==34);
    assert(CABI_PROBE_PAGES==CABI_PROBE_ANCHOR_PAGES+3u);
}
static void console_tests(const char *path)
{
    FILE *file=fopen(path,"rb");assert(file);
    uint8_t code[4096]={0};assert(fread(code,1,sizeof(code),file)==CABI_CONSOLE_LENGTH);assert(feof(file));assert(!fclose(file));
    assert(cabi_console_code_valid(code,sizeof(code)));
    assert(!cabi_probe_code_valid(code,sizeof(code)));
    for(size_t i=0;i<sizeof(code);i++){code[i]^=1;assert(!cabi_console_code_valid(code,sizeof(code)));code[i]^=1;}
    cabi_x64_frame f={0};f.rip=CABI_PROBE_BASE;f.rsp=CABI_PROBE_STACK;f.rdi=CABI_PROBE_START;
    assert(cabi_console_frame_valid(&f,0,0));
    f.rdi=1;f.rax=0x302;f.rsi=CABI_PROBE_BASE+0x70;f.rdx=16;f.rip=CABI_PROBE_BASE+0x17;
    assert(cabi_console_frame_valid(&f,0,1));f.rdi=2;assert(!cabi_console_frame_valid(&f,0,1));f.rdi=1;
    f.rax=0;assert(cabi_console_frame_valid(&f,1,0));
    f.rax=0x300;f.rsi=CABI_PROBE_BASE+0x80;f.rdx=37;f.r10=CABI_PROBE_STACK-8;f.rip=CABI_PROBE_BASE+0x34;
    assert(cabi_console_frame_valid(&f,1,1));f.rdx++;assert(!cabi_console_frame_valid(&f,1,1));f.rdx--;
    f.rax=0;assert(cabi_console_frame_valid(&f,2,0));
    f.rax=0x300;f.r10=CABI_PROBE_START;f.rip=CABI_PROBE_BASE+0x55;
    assert(cabi_console_frame_valid(&f,2,1));f.rax=(uint64_t)-9;assert(cabi_console_frame_valid(&f,3,0));
    f.rax=0x100;f.rdi=42;f.rsi=f.rdx=f.r10=0;f.rip=CABI_PROBE_BASE+0x6e;
    assert(cabi_console_frame_valid(&f,3,1));assert(!cabi_console_frame_valid(&f,4,0));
    f.r8=1;assert(!cabi_console_frame_valid(&f,3,1));
}
static void input_tests(const char *path)
{
    FILE *file=fopen(path,"rb");assert(file);
    uint8_t code[4096]={0};assert(fread(code,1,sizeof(code),file)==CABI_INPUT_LENGTH);assert(feof(file));assert(!fclose(file));
    assert(cabi_input_code_valid(code,sizeof(code)));
    assert(!cabi_console_code_valid(code,sizeof(code)) && !cabi_probe_code_valid(code,sizeof(code)));
    for(size_t i=0;i<sizeof(code);i++){code[i]^=1;assert(!cabi_input_code_valid(code,sizeof(code)));code[i]^=1;}
    cabi_x64_frame f={0};f.rip=CABI_PROBE_BASE;f.rsp=CABI_PROBE_STACK;f.rdi=CABI_PROBE_START;
    assert(cabi_input_frame_valid(&f,0,0));f.r12=2;f.r13=1;
    f.rdi=1;f.rax=0x300;f.rsi=CABI_PROBE_BASE+0xe6;f.rdx=31;f.r10=CABI_PROBE_STACK-8;f.rip=CABI_PROBE_BASE+0x23;
    assert(cabi_input_frame_valid(&f,0,1));f.rax=0;assert(cabi_input_frame_valid(&f,1,0));
    f.rdi=2;f.rax=0x301;f.rsi=CABI_PROBE_START;f.rdx=1;f.r10=0;f.r8=CABI_PROBE_STACK-8;f.rip=CABI_PROBE_BASE+0x4d;
    assert(cabi_input_frame_valid(&f,1,1));f.rdi=1;assert(!cabi_input_frame_valid(&f,1,1));f.rdi=2;
    f.rax=(uint64_t)-9;assert(cabi_input_frame_valid(&f,2,0));
    f.rax=0x301;f.rsi=CABI_PROBE_STACK-16;f.rip=CABI_PROBE_BASE+0x63;
    assert(cabi_input_frame_valid(&f,2,1));f.r8++;assert(!cabi_input_frame_valid(&f,2,1));f.r8--;
    f.rax=0;assert(cabi_input_frame_valid(&f,3,0));
    f.rdi=1;f.rax=0x305;f.rsi=CABI_PROBE_STACK-24;f.rdx=CABI_PROBE_STACK-28;f.r8=0;f.rip=CABI_PROBE_BASE+0x98;
    assert(cabi_input_frame_valid(&f,3,1));f.rax=0;assert(cabi_input_frame_valid(&f,4,0));
    f.rax=0x300;f.rsi=CABI_PROBE_STACK-16;f.rdx=1;f.r10=CABI_PROBE_STACK-8;f.rip=CABI_PROBE_BASE+0xc1;
    assert(cabi_input_frame_valid(&f,4,1));f.rax=0;assert(cabi_input_frame_valid(&f,5,0));
    f.rax=0x100;f.rdi=42;f.rsi=f.rdx=f.r10=0;f.rip=CABI_PROBE_BASE+0xe4;
    assert(cabi_input_frame_valid(&f,5,1));assert(!cabi_input_frame_valid(&f,6,0));
    f.r13=0;assert(!cabi_input_frame_valid(&f,5,1));
}
static void process_tests(const char *path)
{
    FILE *file=fopen(path,"rb"); assert(file);
    uint8_t code[4096]={0}; assert(fread(code,1,sizeof(code),file)==CABI_PROCESS_LENGTH); assert(feof(file)); assert(!fclose(file));
    assert(cabi_process_code_valid(code,sizeof(code)));
    for(size_t i=0;i<sizeof(code);i++){code[i]^=1;assert(!cabi_process_code_valid(code,sizeof(code)));code[i]^=1;}
    cabi_x64_frame f={0};f.rip=CABI_PROBE_BASE;f.rsp=CABI_PROBE_STACK;f.rdi=CABI_PROBE_START;
    assert(cabi_process_frame_valid(&f,0,0));
    const unsigned offsets[]={0x1d,0x33,0x57,0x86,0x9d,0xb4};
    const unsigned calls[]={0x102,0x102,0x103,1,0x103,0x100};
    const int status[]={-9,0,0,0,-4,0};
    for(unsigned i=0;i<6;i++){
        f.rip=CABI_PROBE_BASE+offsets[i];f.rax=calls[i];
        f.rdi=i<2?CABI_PROBE_BASE+0xb8:i==5?42:3;f.rsi=i<2?50:0;
        f.rdx=i==0?CABI_PROBE_START:i==1?CABI_PROBE_STACK-8:(i==2||i==4)?CABI_PROBE_STACK-32:0;
        f.r10=i==2||i==4?16:0;
        assert(cabi_process_frame_valid(&f,i,1));f.rdi++;assert(!cabi_process_frame_valid(&f,i,1));f.rdi--;
        f.rax=(uint64_t)(int64_t)status[i];
        if(i<5)assert(cabi_process_frame_valid(&f,i+1,0));
    }
    assert(!cabi_process_frame_valid(&f,6,0));
}
int main(int argc,char **argv)
{
    assert(argc==6);FILE *file=fopen(argv[1],"rb");assert(file);
    uint8_t code[4096]={0};assert(fread(code,1,sizeof(code),file)==CABI_PROBE_LENGTH);assert(feof(file));assert(!fclose(file));
    assert(cabi_probe_code_valid(code,sizeof(code)));
    assert(!cabi_probe_code_valid(code,CABI_PROBE_LENGTH));
    for(size_t i=0;i<sizeof(code);i++){code[i]^=1;assert(!cabi_probe_code_valid(code,sizeof(code)));code[i]^=1;}
    file=fopen(argv[5],"rb");assert(file);
    memset(code,0,sizeof(code));
    assert(fread(code,1,sizeof(code),file)==CABI_IRQ_LENGTH);assert(feof(file));assert(!fclose(file));
    assert(cabi_irq_code_valid(code,sizeof(code)));
    for(size_t i=0;i<sizeof(code);i++){code[i]^=1;assert(!cabi_irq_code_valid(code,sizeof(code)));code[i]^=1;}
    irq_tests();shell_frame_tests();frame_tests();root_tests();descriptor_tests();console_tests(argv[2]);input_tests(argv[3]);process_tests(argv[4]);
    puts("CABI hardware fixture, frame, descriptor and shadow-root preflight PASS (host only)");
    return 0;
}
