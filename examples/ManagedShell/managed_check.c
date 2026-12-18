/* BSD-3-Clause. Shell-specific requirements over the common application checks. */
#include "managed_entry.h"
#include "../../src/Common/Runtime/CabiRuntime/Native/application_startup.h"
int64_t cabi_managed_check(const cabi_startup *s, const cabi_info *i, uint32_t arch) {
    return cabi_application_check_startup(s,i,arch,MANAGED_SHELL_FEATURES,
        CABI_STARTUP_INPUT|CABI_STARTUP_OUTPUT|CABI_STARTUP_ERROR);
}
