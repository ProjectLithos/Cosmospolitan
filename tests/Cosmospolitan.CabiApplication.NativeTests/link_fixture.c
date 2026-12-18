/* TEST ONLY: layout fixture. No managed runtime, never install or execute. */
#include "runtime_services.h"
int32_t cabi_runtime_initialize(const cabi_startup *s,cabi_managed_trap t,uint32_t a) {
    (void)s; (void)t; (void)a; return 125;
}
void cabi_runtime_shutdown(void) { }
int32_t cosmospolitan_application_main(const cabi_startup *s,cabi_managed_trap t,uint32_t a) {
    (void)s; (void)t; (void)a; return 125;
}
