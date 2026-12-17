/* Independent freestanding entry; CABI 1.0 draft. BSD-3-Clause. */
#include "shell.h"
/* Note descriptor is little-endian, deliberately independent of struct padding. */
__attribute__((section(".note.cabi"),aligned(4),used))
static const struct {uint32_t namesz,descsz,type;char name[16];uint8_t descriptor[24];} note={
    14,24,1,"Cosmospolitan",{24,0,0,0,1,0,0,0,(uint8_t)SHELL_REQUIRED,(uint8_t)(SHELL_REQUIRED>>8),0,0,0,0,0,0,0,0,0,0,0,0,0,0}};
static int64_t trap(void *context,uint32_t op,const uint64_t args[6]) {
    (void)context;return cabi_call(op,args[0],args[1],args[2],args[3],args[4],args[5]);
}
static shell_session session;
__attribute__((used,noinline,noreturn)) void shell_main(const cabi_startup *start) {
    int32_t code=1;
    if(start && start->size==sizeof(*start) && start->major==CABI_MAJOR && !start->reserved){
        session.call=trap;session.input=start->stdin_handle;session.output=start->stdout_handle;session.error=start->stderr_handle;
        code=shell_run(&session);
    }
    (void)cabi_call(CABI_CALL_PROCESS_EXIT,(uint64_t)(int64_t)code,0,0,0,0,0);
    /* Exit must not return; force an application fault if the kernel violates it. */
    __builtin_trap();
}
#if defined(__x86_64__)
__asm__(".text\n.global _start\n_start:\ncall shell_main\nud2\n");
#elif defined(__aarch64__)
__asm__(".text\n.global _start\n_start:\nbl shell_main\nbrk #0\n");
#endif
