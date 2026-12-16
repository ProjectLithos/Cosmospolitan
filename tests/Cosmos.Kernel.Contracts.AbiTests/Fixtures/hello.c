/* Freestanding CABI loader fixture, not the migrated Shell application. */
#include "cabi.h"
__attribute__((section(".note.cabi"),aligned(4),used))
static const struct {
    uint32_t namesz,descsz,type;
    char name[16];
    /* Byte array avoids implicit alignment padding in the ELF note. */
    uint8_t descriptor[24];
} note={14,24,1,"Cosmospolitan",{24,0,0,0,1,0,0,0,3,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0}};
static volatile uint64_t bss_probe;
static volatile uint64_t data_probe=42;
__attribute__((used,noinline,noreturn)) void fixture_main(const cabi_startup *start) {
    static const char message[]="CABI external executable\n";
    uint64_t written=0;
    int64_t status=CABI_STATUS_INVALID_ARGUMENT;
    if(start && start->size==sizeof(*start) && start->major==CABI_MAJOR && !bss_probe && data_probe==42)
        status=cabi_call(CABI_CALL_CONSOLE_WRITE,start->stdout_handle,(uintptr_t)message,sizeof(message)-1,(uintptr_t)&written,0,0);
    cabi_call(CABI_CALL_PROCESS_EXIT,status==0 && written==sizeof(message)-1?0:1,0,0,0,0,0);
    for(;;) { __asm__ volatile("" ::: "memory"); }
}
#if defined(__x86_64__)
__asm__(".text\n.global _start\n_start:\ncall fixture_main\n1: jmp 1b\n");
#elif defined(__aarch64__)
__asm__(".text\n.global _start\n_start:\nbl fixture_main\n1: b 1b\n");
#endif
