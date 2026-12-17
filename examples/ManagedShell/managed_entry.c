/* BSD-3-Clause. Freestanding user-space entry. Never execute on a host OS. */
#include "managed_entry.h"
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
    cabi_info info={0};
    int32_t exit_code=125;
    int64_t status=cabi_shell_trap(CABI_CALL_ABI_QUERY,(uintptr_t)&info,sizeof(info),0,0,0,0);
    const uint64_t at=(uintptr_t)startup;
    if (!status && at>=info.user_min && at<info.user_end &&
        sizeof(*startup)<=info.user_end-at && !(at&7u) &&
        !cabi_managed_check(startup,&info,arch))
        exit_code=cabi_managed_runtime_run(startup,cabi_shell_trap,arch,cosmospolitan_shell_main);
    (void)cabi_shell_trap(CABI_CALL_PROCESS_EXIT,(uint64_t)(int64_t)exit_code,0,0,0,0,0);
    __builtin_trap();
}
#if defined(__x86_64__)
__asm__(".text\n.global _start\n_start:\ncall cabi_managed_entry\nud2\n");
#elif defined(__aarch64__)
__asm__(".text\n.global _start\n_start:\nbl cabi_managed_entry\nbrk #0\n");
#endif
