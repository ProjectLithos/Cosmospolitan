/* TEST ONLY: structural linker fixture, not a managed runtime. Never install. */
#include "managed_entry.h"
int32_t cabi_managed_runtime_run(const cabi_startup *startup, cabi_managed_trap trap, uint32_t architecture, cabi_managed_main main) {
    return main(startup,trap,architecture);
}
