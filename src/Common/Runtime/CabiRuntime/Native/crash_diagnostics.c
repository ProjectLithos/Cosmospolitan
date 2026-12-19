/* BSD-3-Clause. Process-local crash diagnostics for the CABI runtime.
 * NativeAOT returns byte pointers and writes lengths through out parameters.
 * No host filesystem, Linux dump generator or kernel memory access is assumed. */
#include "runtime_services.h"
static uint8_t crash_info[8192];
static uint8_t runtime_version[] = "Cosmospolitan 0.2.61 (NativeAOT .NET 10)";
uint8_t *RhGetRuntimeVersion(int32_t *length) {
    *length = (int32_t)(sizeof runtime_version - 1u);
    return runtime_version;
}
uint8_t *RhGetCrashInfoBuffer(int32_t *capacity) {
    *capacity = (int32_t)sizeof crash_info;
    return crash_info;
}
/* CABI has no full process-dump service. Emit the serialized crash payload
 * as bounded diagnostic text, escaping non-ASCII bytes for the console ABI.
 * The caller remains responsible for its normal fatal termination path. */
void RhCreateCrashDumpIfEnabled(void *exception_record) {
    (void)exception_record;
    static const uint8_t header[] = "[CABI crash information; no core dump service]\n";
    static const uint8_t hex[] = "0123456789abcdef";
    if (cabi_runtime_write(header, sizeof header - 1u, 1)) return;
    uint8_t chunk[256];
    uint32_t used = 0;
    for (uint32_t i = 0; i < sizeof crash_info && crash_info[i]; ++i) {
        uint8_t c = crash_info[i];
        if (c >= 32 && c <= 126) chunk[used++] = c;
        else { chunk[used++] = '\\'; chunk[used++] = 'x'; chunk[used++] = hex[c >> 4]; chunk[used++] = hex[c & 15]; }
        if (used >= sizeof chunk - 4u) {
            if (cabi_runtime_write(chunk, used, 1)) return;
            used = 0;
        }
    }
    chunk[used++] = '\n';
    (void)cabi_runtime_write(chunk, used, 1);
}
