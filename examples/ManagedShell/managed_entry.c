/* BSD-3-Clause. Freestanding user-space entry. Never execute on a host OS. */
#include "managed_entry.h"
#include "../../src/Common/Runtime/CabiRuntime/Native/application_startup.h"
__attribute__((section(".note.cabi"),aligned(4),used))
static const struct __attribute__((packed)) {uint32_t namesz,descsz,type;char name[16];cabi_elf_note descriptor;} note={
    14,24,1,"Cosmospolitan",{24,CABI_MAJOR,CABI_MINOR,MANAGED_SHELL_FEATURES,0,0}};
/* The note header occupies exactly 28 bytes: a packed descriptor is required. */
_Static_assert(offsetof(cabi_elf_note,required_features)==8,"note descriptor layout");
__attribute__((used,noinline,noreturn)) void cabi_managed_entry(const cabi_startup *startup) {
#if defined(__x86_64__)
    const uint32_t arch=CABI_ARCH_X64;
#elif defined(__aarch64__)
    const uint32_t arch=CABI_ARCH_ARM64;
#else
#error unsupported application architecture
#endif
    int32_t exit_code=125;
    if (!cabi_application_negotiate(startup,cabi_shell_trap,arch,MANAGED_SHELL_FEATURES,
        CABI_STARTUP_INPUT|CABI_STARTUP_OUTPUT|CABI_STARTUP_ERROR))
        exit_code=cabi_managed_runtime_run(startup,cabi_shell_trap,arch,cosmospolitan_shell_main);
    (void)cabi_shell_trap(CABI_CALL_PROCESS_EXIT,(uint64_t)(int64_t)exit_code,0,0,0,0,0);
    __builtin_trap();
}
#if defined(__x86_64__)
__asm__(".text\n.global _start\n_start:\ncall cabi_managed_entry\nud2\n");
#elif defined(__aarch64__)
__asm__(".text\n.global _start\n_start:\nbl cabi_managed_entry\nbrk #0\n");
#endif
