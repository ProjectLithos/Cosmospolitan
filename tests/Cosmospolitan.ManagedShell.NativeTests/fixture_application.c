/* TEST ONLY: proves symbol resolution and ELF structure, not managed execution. */
#include "managed_entry.h"
volatile int32_t fixture_result=42;
int32_t cosmospolitan_shell_main(const cabi_startup *startup, cabi_managed_trap trap, uint32_t architecture) {
    (void)startup; (void)trap; (void)architecture; return fixture_result;
}
