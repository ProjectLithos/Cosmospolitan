/*
 * Minimal NativeAOT exports required by the Cosmos bare-metal runtime.
 *
 * These are deliberately not imported from the Windows host runtime.
 * GC configuration: Cosmospolitan does not currently expose a set of native
 * GC tuning values.  Enumeration therefore invokes no callback, allowing
 * the CoreLib caller to retain its own defaults.  This MUST be extended when
 * the runtime implements configurable GC settings.
 *
 * Debug break: raise the actual x86-64 breakpoint exception. This is not a
 * no-op: the OS exception/interrupt handler must deal with vector 3.
 */

/* Matches NativeAOT's callback ABI, with context and opaque config type. */
typedef unsigned char cosmos_uint8;
typedef long long cosmos_int64;
typedef void (*cosmos_gc_config_callback)(void *context,
                                          cosmos_uint8 *name,
                                          cosmos_uint8 *public_key,
                                          int type,
                                          cosmos_int64 value);

void RhEnumerateConfigurationValues(void *configuration_context,
                                    cosmos_gc_config_callback callback)
{
    /* No native GC configuration entries are registered yet. */
    (void)configuration_context;
    (void)callback;
}

void RhDebugBreak(void)
{
#if defined(__x86_64__) || defined(_M_X64)
    __asm__ volatile("int3");
#else
#error "RhDebugBreak requires an architecture-specific breakpoint implementation"
#endif
}
