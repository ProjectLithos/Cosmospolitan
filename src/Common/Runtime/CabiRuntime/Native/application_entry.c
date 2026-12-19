/* BSD-3-Clause. Generic independent application entry, not a host executable. */
#include "application_startup.h"
#ifndef CABI_APPLICATION_MAIN
#define CABI_APPLICATION_MAIN cosmospolitan_application_main
#endif
uintptr_t cabi_runtime_entry_stack_top;
int32_t CABI_APPLICATION_MAIN(const cabi_startup *,cabi_managed_trap,uint32_t);
__attribute__((section(".note.cabi"),aligned(4),used))
static const struct __attribute__((packed)) {uint32_t namesz,descsz,type;char name[16];cabi_elf_note descriptor;} note={
    14,24,1,"Cosmospolitan",{24,CABI_MAJOR,CABI_MINOR,CABI_APPLICATION_FEATURES,0,0}};
static int64_t application_trap(uint32_t n,uint64_t a,uint64_t b,uint64_t c,uint64_t d,uint64_t e,uint64_t f) {
    return cabi_call(n,a,b,c,d,e,f);
}
__attribute__((used,noinline,noreturn)) void cabi_application_entry(const cabi_startup *s) {
#if defined(__x86_64__)
    const uint32_t arch=CABI_ARCH_X64;
#elif defined(__aarch64__)
    const uint32_t arch=CABI_ARCH_ARM64;
#else
#error Unsupported application architecture
#endif
    int32_t code=125;
    if (!cabi_application_negotiate(s,application_trap,arch,CABI_APPLICATION_FEATURES,CABI_STARTUP_OUTPUT|CABI_STARTUP_ERROR))
        code=cabi_managed_runtime_run(s,application_trap,arch,CABI_APPLICATION_MAIN);
    (void)application_trap(CABI_CALL_PROCESS_EXIT,(uint64_t)(int64_t)code,0,0,0,0,0);
    __builtin_trap();
}
#if defined(__x86_64__)
__asm__(".text\n.global _start\n_start:\nmov %rsp, cabi_runtime_entry_stack_top(%rip)\ncall cabi_application_entry\nud2\n");
#elif defined(__aarch64__)
__asm__(".text\n.global _start\n_start:\nadrp x9, cabi_runtime_entry_stack_top\nadd x9, x9, :lo12:cabi_runtime_entry_stack_top\nmov x10, sp\nstr x10, [x9]\nbl cabi_application_entry\nbrk #0\n");
#endif
