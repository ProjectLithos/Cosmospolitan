/*
 * Native SMP identity/state preparation for a future managed AP hand-off.
 * A block is stable after publication, independently of Limine's BSP index.
 * No managed code is ever entered from an AP in this module.
 * License: BSD-3-Clause.
 */
#include <stdint.h>

#define COSMOS_RUNTIME_MAX_CPUS 64u
#define COSMOS_RUNTIME_UNSET UINT32_MAX
#define COSMOS_RUNTIME_BLOCK_SIGNATURE UINT64_C(0x43534d5052544231)

extern uint32_t __cosmos_smp_discovered_count(void);
extern uint32_t __cosmos_smp_bsp_index(void);
extern uint32_t __cosmos_smp_cpu_started(uint32_t limine_index);
extern uint32_t __cosmos_smp_cpu_processor_id(uint32_t limine_index);
extern uint32_t __cosmos_smp_cpu_apic_id(uint32_t limine_index);
extern uint32_t __cosmos_smp_current_logical_cpu_id(void);

/* Field order and widths form a native/managed ABI. Do not reorder casually. */
struct cosmos_runtime_cpu_block {
    uint64_t signature;
    uint32_t logical_id;
    uint32_t limine_index;
    uint32_t processor_id;
    uint32_t apic_id;
    uint32_t native_online;
    uint32_t managed_ready;
    uint64_t reserved0;
    uint64_t switch_rsp;
    uint64_t switch_new_thread;
    uint64_t restore_new_thread;
    uint64_t irq_error_code;
};

_Static_assert(__builtin_offsetof(struct cosmos_runtime_cpu_block, switch_rsp) == 40, "IRQ GS layout");
_Static_assert(__builtin_offsetof(struct cosmos_runtime_cpu_block, switch_new_thread) == 48, "IRQ GS layout");
_Static_assert(__builtin_offsetof(struct cosmos_runtime_cpu_block, restore_new_thread) == 56, "IRQ GS layout");
_Static_assert(__builtin_offsetof(struct cosmos_runtime_cpu_block, irq_error_code) == 64, "IRQ GS layout");

static struct cosmos_runtime_cpu_block s_blocks[COSMOS_RUNTIME_MAX_CPUS];
static uint32_t s_block_count;
/* 0 uninitialized, 1 one writer preparing, 2 published, 3 rejected. */
static uint32_t s_prepared;


/* Call from BSP after __cosmos_smp_start(). Thread-safe, allocation-free. */
uint32_t __cosmos_runtime_prepare_cpu_blocks(void)
{
    uint32_t state = __atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE);
    if (state == 2u) return s_block_count;
    if (state == 3u) return 0u;
    uint32_t expected = 0u;
    if (!__atomic_compare_exchange_n(&s_prepared, &expected, 1u, 0,
                                     __ATOMIC_ACQ_REL, __ATOMIC_ACQUIRE))
    {
        /* Fail closed rather than spin from an interrupt/GC-sensitive context. */
        return __atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) == 2u
            ? s_block_count : 0u;
    }
    uint32_t count = __cosmos_smp_discovered_count();
    uint32_t bsp = __cosmos_smp_bsp_index();
    if (count == 0u || count > COSMOS_RUNTIME_MAX_CPUS || bsp >= count)
    {
        __atomic_store_n(&s_prepared, 3u, __ATOMIC_RELEASE);
        return 0u;
    }
    for (uint32_t logical = 0u; logical < count; ++logical)
    {
        uint32_t original = logical == 0u ? bsp
            : (logical <= bsp ? logical - 1u : logical);
        struct cosmos_runtime_cpu_block *block = &s_blocks[logical];
        block->signature = COSMOS_RUNTIME_BLOCK_SIGNATURE;
        block->logical_id = logical;
        block->limine_index = original;
        block->processor_id = __cosmos_smp_cpu_processor_id(original);
        block->apic_id = __cosmos_smp_cpu_apic_id(original);
        block->native_online = __cosmos_smp_cpu_started(original) != 0u;
        /* Only BSP has a managed runtime today. Even BSP's bit indicates
           the installed legacy runtime, NOT full per-CPU scheduler support. */
        block->managed_ready = logical == 0u ? 1u : 0u;
        block->reserved0 = 0u;
    }
    s_block_count = count;
    __atomic_store_n(&s_prepared, 2u, __ATOMIC_RELEASE);
    return count;
}

/* Returns null unless the table has been published and index is valid. */
const struct cosmos_runtime_cpu_block *__cosmos_runtime_cpu_block(uint32_t logical)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u
        || logical >= s_block_count)
        return (const struct cosmos_runtime_cpu_block *)0;
    return &s_blocks[logical];
}

/* A hard guard for a future native-to-managed AP trampoline. */
uint32_t __cosmos_runtime_managed_ap_entry_permitted(uint32_t logical)
{
    const struct cosmos_runtime_cpu_block *block =
        __cosmos_runtime_cpu_block(logical);
    return block != 0 && __atomic_load_n(&block->managed_ready, __ATOMIC_ACQUIRE) != 0u;
}

/* Read-only identity; current logical identity is calculated by smp.c. */
uint32_t __cosmos_runtime_current_cpu_block_id(void)
{
    uint32_t id = __cosmos_smp_current_logical_cpu_id();
    return __cosmos_runtime_cpu_block(id) != 0 ? id : COSMOS_RUNTIME_UNSET;
}

/* Verify that published logical identities are unique, the BSP is logical 0,
 * and every published metadata record still matches Limine's original index.
 * This verifies metadata only; it says nothing about managed AP readiness. */
uint32_t __cosmos_runtime_validate_cpu_blocks(void)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u)
        return 0u;
    const uint32_t count = s_block_count;
    const uint32_t bsp = __cosmos_smp_bsp_index();
    if (count == 0u || count > COSMOS_RUNTIME_MAX_CPUS ||
        count != __cosmos_smp_discovered_count() || bsp >= count)
        return 0u;
    for (uint32_t logical = 0u; logical < count; ++logical)
    {
        const struct cosmos_runtime_cpu_block *block = &s_blocks[logical];
        const uint32_t source = logical == 0u ? bsp
            : (logical <= bsp ? logical - 1u : logical);
        if (block->signature != COSMOS_RUNTIME_BLOCK_SIGNATURE ||
            block->logical_id != logical || block->limine_index != source ||
            block->processor_id != __cosmos_smp_cpu_processor_id(source) ||
            block->apic_id != __cosmos_smp_cpu_apic_id(source))
            return 0u;
        for (uint32_t other = 0u; other < logical; ++other)
        {
            /* Repeated APIC identity means the native CPU lookup is ambiguous.
             * Reject the entire topology, rather than aliasing two processors. */
            if (block->apic_id == s_blocks[other].apic_id)
                return 0u;
        }
    }
    return count;
}

/* Read native online state live: an AP may come online after BSP publication.
 * Do not confuse this with managed-ready; managed AP entry stays forbidden. */
uint32_t __cosmos_runtime_native_cpu_online(uint32_t logical)
{
    const struct cosmos_runtime_cpu_block *block =
        __cosmos_runtime_cpu_block(logical);
    if (block == 0) return 0u;
    return __cosmos_smp_cpu_started(block->limine_index) != 0u;
}

/* Atomically update the diagnostic snapshot after the native AP starts.
 * No managed code is involved. Release/acquire guarantees readers see a
 * complete snapshot of the native-online field. */
uint32_t __cosmos_runtime_refresh_native_online(void)
{
    const uint32_t count = __cosmos_runtime_validate_cpu_blocks();
    if (count == 0u) return 0u;
    uint32_t online = 0u;
    for (uint32_t logical = 0u; logical < count; ++logical)
    {
        const uint32_t is_online = __cosmos_runtime_native_cpu_online(logical);
        __atomic_store_n(&s_blocks[logical].native_online, is_online,
                         __ATOMIC_RELEASE);
        online += is_online;
    }
    return online;
}

/* Safe diagnostic: a prepared block can identify its CPU only if the native
 * lookup can uniquely identify the actual executing processor. */
uint32_t __cosmos_runtime_current_cpu_block_verified(void)
{
    const uint32_t logical = __cosmos_runtime_current_cpu_block_id();
    if (logical == COSMOS_RUNTIME_UNSET ||
        __cosmos_runtime_validate_cpu_blocks() == 0u ||
        __cosmos_runtime_native_cpu_online(logical) == 0u)
        return COSMOS_RUNTIME_UNSET;
    return logical;
}


/* Native-only x86-64 CPU-local block binding. APs can read their own record
 * using GS-relative addressing without consulting a global APIC lookup on
 * every access. The boot CPU's GS register is NEVER modified here: it already
 * executes the NativeAOT managed runtime with its own TLS conventions.
 *
 * A nonzero existing AP GS base is left untouched; this prevents overriding
 * bootloader or future runtime state of unknown ownership. APs continue as
 * native workers whether binding succeeds or fails. */
/* 0 = never attempted, 1 = GS-relative identity read passed, 2 = rejected.
 * AP-only writes, acquire/release publication for BSP diagnostics.
 * In particular, seeing a matching MSR value is NOT enough: we also read
 * the block signature, logical CPU number and APIC identifier through GS.
 */
static uint32_t s_native_gs_state[COSMOS_RUNTIME_MAX_CPUS];

#ifdef COSMOS_RUNTIME_HOST_TEST
static uintptr_t s_host_gs_base;
static uintptr_t cosmos_runtime_read_gs_base(void) { return s_host_gs_base; }
static void cosmos_runtime_write_gs_base(uintptr_t address) { s_host_gs_base = address; }
void __cosmos_runtime_test_set_gs_base(uintptr_t address) { s_host_gs_base = address; }
#elif defined(__x86_64__)
static uintptr_t cosmos_runtime_read_gs_base(void)
{
    uint32_t low, high;
    __asm__ __volatile__("rdmsr" : "=a"(low), "=d"(high) : "c"(0xc0000101u));
    return (uintptr_t)(((uint64_t)high << 32) | low);
}
static void cosmos_runtime_write_gs_base(uintptr_t address)
{
    __asm__ __volatile__("wrmsr" :: "c"(0xc0000101u),
                         "a"((uint32_t)address),
                         "d"((uint32_t)((uint64_t)address >> 32)) : "memory");
}
#endif

void __cosmos_runtime_install_bsp_gs(void)
{
#if defined(__x86_64__) || defined(COSMOS_RUNTIME_HOST_TEST)
    cosmos_runtime_write_gs_base((uintptr_t)&s_blocks[0]);
#endif
}

uint32_t __cosmos_runtime_ap_handoff_status(uint32_t logical);
uint32_t __cosmos_runtime_ap_thread_context_state109(uint32_t logical);

uint32_t __cosmos_runtime_try_set_managed_ready(uint32_t logical)
{
    /* Reject invalid or unverified APs instead of writing beyond s_blocks.
     * Only the executing AP may publish readiness. This native check cannot
     * itself prove GC/thread attachment or permission to enter managed code. */
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u ||
        logical == 0u || logical >= s_block_count ||
        __cosmos_smp_current_logical_cpu_id() != logical ||
        __cosmos_runtime_ap_handoff_status(logical) != 1u ||
        __cosmos_runtime_ap_thread_context_state109(logical) != 1u)
        return 0u;
    __atomic_store_n(&s_blocks[logical].managed_ready, 1u, __ATOMIC_RELEASE);
    return 1u;
}

/* Preserve the original diagnostic ABI for existing native callers.
 * Only the checked variant is suitable for the AP startup barrier. */
void __cosmos_runtime_set_managed_ready(uint32_t logical)
{
    (void)__cosmos_runtime_try_set_managed_ready(logical);
}

/* Independently read the installed block through the CPU-local address
 * register. These instructions execute only on the AP after GS has been
 * installed; the managed bootstrap CPU never touches GS through this path. */
static uint32_t cosmos_runtime_gs_block_matches(
    const struct cosmos_runtime_cpu_block *expected)
{
#if defined(COSMOS_RUNTIME_HOST_TEST)
    const struct cosmos_runtime_cpu_block *actual =
        (const struct cosmos_runtime_cpu_block *)cosmos_runtime_read_gs_base();
    return actual == expected && actual->signature == COSMOS_RUNTIME_BLOCK_SIGNATURE
        && actual->logical_id == expected->logical_id
        && actual->apic_id == expected->apic_id;
#elif defined(__x86_64__)
    uint64_t signature;
    uint32_t logical;
    uint32_t apic;
    __asm__ __volatile__("movq %%gs:0, %0" : "=r"(signature) :: "memory");
    __asm__ __volatile__("movl %%gs:8, %0" : "=r"(logical) :: "memory");
    __asm__ __volatile__("movl %%gs:20, %0" : "=r"(apic) :: "memory");
    return signature == COSMOS_RUNTIME_BLOCK_SIGNATURE
        && logical == expected->logical_id && apic == expected->apic_id;
#else
    (void)expected;
    return 0u;
#endif
}

/* Called by each native AP during its mailbox loop, AFTER the BSP has
 * published the topology. A zero response before publication is retryable.
 * Return 1 only after this processor has installed and verified its GS base.
 * No heap allocation, C# call, GC operation or interrupt-mode change. */
uint32_t __cosmos_runtime_install_ap_gs(uint32_t limine_index)
{
#if defined(__x86_64__) || defined(COSMOS_RUNTIME_HOST_TEST)
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u)
        return 0u;
    uint32_t logical = __cosmos_smp_current_logical_cpu_id();
    if (logical == 0u || logical >= s_block_count ||
        limine_index >= s_block_count)
        return 0u;
    const struct cosmos_runtime_cpu_block *block = &s_blocks[logical];
    if (block->signature != COSMOS_RUNTIME_BLOCK_SIGNATURE ||
        block->logical_id != logical || block->limine_index != limine_index ||
        block->apic_id != __cosmos_smp_cpu_apic_id(limine_index))
        return 0u;
    uint32_t prior = __atomic_load_n(&s_native_gs_state[logical], __ATOMIC_ACQUIRE);
    if (prior == 2u) return 0u; /* Existing GS use: do not overwrite. */
    uintptr_t desired = (uintptr_t)block;
    uintptr_t current_base = cosmos_runtime_read_gs_base();
    if (prior == 1u)
        return current_base == desired
            && cosmos_runtime_gs_block_matches(block) ? 1u : 0u;
    if (current_base != 0u && current_base != desired)
    {
        __atomic_store_n(&s_native_gs_state[logical], 2u, __ATOMIC_RELEASE);
        return 0u;
    }
    if (current_base == 0u)
        cosmos_runtime_write_gs_base(desired);
    if (cosmos_runtime_read_gs_base() != desired ||
        !cosmos_runtime_gs_block_matches(block))
    {
        __atomic_store_n(&s_native_gs_state[logical], 2u, __ATOMIC_RELEASE);
        return 0u;
    }
    __atomic_store_n(&s_native_gs_state[logical], 1u, __ATOMIC_RELEASE);
    return 1u;
#else
    (void)limine_index;
    return 0u;
#endif
}

/* BSP-safe diagnostic: AP may have completed native GS binding. This is not
 * a managed-runtime readiness flag and never authorises managed AP entry. */
uint32_t __cosmos_runtime_ap_gs_is_installed(uint32_t logical)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u ||
        logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_native_gs_state[logical], __ATOMIC_ACQUIRE) == 1u;
}

/* 0 = pending, 1 = verified via actual GS-relative memory, 2 = failed.
 * The BSP queries this through a regular native interop call; no managed
 * delegate ever executes on an AP in this milestone. */
uint32_t __cosmos_runtime_ap_gs_status(uint32_t logical)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u ||
        logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_native_gs_state[logical], __ATOMIC_ACQUIRE);
}

/* Cosmos 0.0.108: AP-owned native preflight for a future managed thread
 * attachment. This is NOT a managed-thread attachment or activation.
 * Only the executing AP can publish status for its own logical CPU.
 * 0 = pending; 1 = native identity and GS preflight passed; 2 = rejected.
 * Status 1 does not imply GC, scheduler, TLS or managed runtime readiness.
 */
static uint32_t s_managed_handoff_preflight[ COSMOS_RUNTIME_MAX_CPUS ];
uint32_t __cosmos_runtime_ap_handoff_preflight(uint32_t limine_index)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u)
        return 0u;
    const uint32_t logical = __cosmos_smp_current_logical_cpu_id();
    if (logical == 0u || logical >= s_block_count ||
        limine_index >= s_block_count)
        return 0u;
    const struct cosmos_runtime_cpu_block *block = &s_blocks[logical];
    if (block->limine_index != limine_index ||
        block->signature != COSMOS_RUNTIME_BLOCK_SIGNATURE ||
        block->logical_id != logical ||
        block->apic_id != __cosmos_smp_cpu_apic_id(limine_index))
    {
        __atomic_store_n(&s_managed_handoff_preflight[logical], 2u,
                         __ATOMIC_RELEASE);
        return 0u;
    }
    if (__atomic_load_n(&s_managed_handoff_preflight[logical],
                        __ATOMIC_ACQUIRE) == 2u)
        return 0u;
    /* The AP's GS address must actually resolve to its own block. */
#if defined(__x86_64__) || defined(COSMOS_RUNTIME_HOST_TEST)
    if (__atomic_load_n(&s_native_gs_state[logical], __ATOMIC_ACQUIRE) != 1u ||
        cosmos_runtime_read_gs_base() != (uintptr_t)block ||
        !cosmos_runtime_gs_block_matches(block) ||
        __cosmos_smp_cpu_started(limine_index) == 0u)
        return 0u;
    __atomic_store_n(&s_managed_handoff_preflight[logical], 1u,
                     __ATOMIC_RELEASE);
    return 1u;
#else
    (void)block;
    return 0u;
#endif
}

uint32_t __cosmos_runtime_ap_handoff_status(uint32_t logical)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u ||
        logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_managed_handoff_preflight[logical],
                           __ATOMIC_ACQUIRE);
}

/* Managed scheduler attachment is published independently of native preflight. */
uint32_t __cosmos_runtime_ap_managed_start_allowed(uint32_t logical)
{
    return logical != 0u && __cosmos_runtime_managed_ap_entry_permitted(logical);
}

/* 0.0.109: native AP-owned thread-context publication.
 * This is a bootstrap record, NOT a NativeAOT Thread instance. In particular,
 * no managed TLS, shadow stack, GC root set or runtime thread attachment is
 * implied by state=1. Never enable managed AP entry based on this record.
 * Limine owns the current native AP stack, whose bounds are not known here.
 */
struct cosmos_ap_thread_context109 {
    uint64_t stack_snapshot;
    uint64_t gs_snapshot;
    uint32_t limine_index;
    uint32_t logical_index;
    uint32_t apic_id;
    uint32_t state; /* 0 absent, 1 captured, 2 refused */
};
static struct cosmos_ap_thread_context109 s_thread_context109[COSMOS_RUNTIME_MAX_CPUS];

uint32_t __cosmos_runtime_ap_prepare_thread_context109(uint32_t source)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u)
        return 0u;
    const uint32_t logical = __cosmos_smp_current_logical_cpu_id();
    if (logical == 0u || logical >= s_block_count || source >= s_block_count)
        return 0u;
    const struct cosmos_runtime_cpu_block *block = &s_blocks[logical];
    struct cosmos_ap_thread_context109 *record = &s_thread_context109[logical];
    if (block->limine_index != source || block->logical_id != logical ||
        __atomic_load_n(&s_managed_handoff_preflight[logical], __ATOMIC_ACQUIRE) != 1u ||
        __cosmos_smp_cpu_apic_id(source) != block->apic_id)
        return 0u;
    if (__atomic_load_n(&record->state, __ATOMIC_ACQUIRE) == 1u)
        return record->limine_index == source && record->logical_index == logical;
#if defined(__x86_64__) || defined(COSMOS_RUNTIME_HOST_TEST)
    uintptr_t gs = cosmos_runtime_read_gs_base();
    if (gs != (uintptr_t)block || !cosmos_runtime_gs_block_matches(block))
        return 0u;
    uintptr_t rsp = 0u;
#if defined(COSMOS_RUNTIME_HOST_TEST)
    /* The test itself has a valid native stack and runs without privileges. */
    rsp = (uintptr_t)&rsp;
#else
    __asm__ __volatile__("movq %%rsp, %0" : "=r"(rsp) :: "memory");
#endif
    if (rsp == 0u || ((rsp >> 47u) != 0u && (rsp >> 47u) != 0x1ffffu))
        return 0u;
    record->stack_snapshot = (uint64_t)rsp;
    record->gs_snapshot = (uint64_t)gs;
    record->limine_index = source;
    record->logical_index = logical;
    record->apic_id = block->apic_id;
    __atomic_store_n(&record->state, 1u, __ATOMIC_RELEASE);
    return 1u;
#else
    return 0u;
#endif
}
uint32_t __cosmos_runtime_ap_thread_context_state109(uint32_t logical)
{
    if (__atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u ||
        logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_thread_context109[logical].state, __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_runtime_ap_thread_stack109(uint32_t logical)
{
    return __cosmos_runtime_ap_thread_context_state109(logical) == 1u
        ? s_thread_context109[logical].stack_snapshot : 0u;
}
uint64_t __cosmos_runtime_ap_thread_gs109(uint32_t logical)
{
    return __cosmos_runtime_ap_thread_context_state109(logical) == 1u
        ? s_thread_context109[logical].gs_snapshot : 0u;
}
uint32_t __cosmos_runtime_ap_thread_apic109(uint32_t logical)
{
    return __cosmos_runtime_ap_thread_context_state109(logical) == 1u
        ? s_thread_context109[logical].apic_id : UINT32_MAX;
}

/* 0.0.110 native AP park-frame publication. This is NOT a managed GC
 * safepoint. It captures a native stack pointer and ties the snapshot to
 * an existing BSP-issued native rendezvous epoch. Only the owning AP writes
 * its record. Release is recorded by that same AP after the park loop.
 */
struct cosmos_ap_park_context110 {
    uint64_t entered_epoch;
    uint64_t exited_epoch;
    uint64_t stack_snapshot;
    uint64_t gs_snapshot;
    uint32_t apic_id;
    uint32_t state; /* 0 unobserved, 1 parked, 2 released */
};
static struct cosmos_ap_park_context110 s_park_context110[COSMOS_RUNTIME_MAX_CPUS];
uint32_t __cosmos_runtime_ap_park_enter110(uint32_t source, uint64_t epoch)
{
    if (epoch == 0u || __atomic_load_n(&s_prepared, __ATOMIC_ACQUIRE) != 2u)
        return 0u;
    uint32_t logical = __cosmos_smp_current_logical_cpu_id();
    if (logical == 0u || logical >= s_block_count || source >= s_block_count)
        return 0u;
    if (__cosmos_runtime_ap_thread_context_state109(logical) != 1u ||
        s_thread_context109[logical].limine_index != source ||
        s_blocks[logical].limine_index != source ||
        __cosmos_runtime_ap_managed_start_allowed(logical) != 0u)
        return 0u;
    uintptr_t gs = cosmos_runtime_read_gs_base();
    if (gs != (uintptr_t)&s_blocks[logical])
        return 0u;
    uintptr_t rsp = 0u;
#if defined(COSMOS_RUNTIME_HOST_TEST)
    rsp = (uintptr_t)&rsp;
#else
    __asm__ __volatile__("movq %%rsp, %0" : "=r"(rsp) :: "memory");
#endif
    if (rsp == 0u)
        return 0u;
    struct cosmos_ap_park_context110 *r = &s_park_context110[logical];
    /* No second epoch may overwrite a still-parked AP's first snapshot. */
    if (__atomic_load_n(&r->state, __ATOMIC_ACQUIRE) == 1u)
        return 0u;
    r->stack_snapshot = (uint64_t)rsp;
    r->gs_snapshot = (uint64_t)gs;
    r->apic_id = s_blocks[logical].apic_id;
    r->exited_epoch = 0u;
    r->entered_epoch = epoch;
    __atomic_store_n(&r->state, 1u, __ATOMIC_RELEASE);
    return 1u;
}
uint32_t __cosmos_runtime_ap_park_exit110(uint32_t source, uint64_t epoch)
{
    uint32_t logical = __cosmos_smp_current_logical_cpu_id();
    if (epoch == 0u || logical == 0u || logical >= s_block_count ||
        source >= s_block_count || s_blocks[logical].limine_index != source)
        return 0u;
    struct cosmos_ap_park_context110 *r = &s_park_context110[logical];
    if (__atomic_load_n(&r->state, __ATOMIC_ACQUIRE) != 1u ||
        r->entered_epoch != epoch)
        return 0u;
    r->exited_epoch = epoch;
    __atomic_store_n(&r->state, 2u, __ATOMIC_RELEASE);
    return 1u;
}
uint64_t __cosmos_runtime_ap_park_entered110(uint32_t logical)
{
    if (logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_park_context110[logical].state, __ATOMIC_ACQUIRE) != 0u
        ? s_park_context110[logical].entered_epoch : 0u;
}
uint64_t __cosmos_runtime_ap_park_exited110(uint32_t logical)
{
    if (logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_park_context110[logical].state, __ATOMIC_ACQUIRE) == 2u
        ? s_park_context110[logical].exited_epoch : 0u;
}
uint64_t __cosmos_runtime_ap_park_stack110(uint32_t logical)
{
    if (logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_park_context110[logical].state, __ATOMIC_ACQUIRE) != 0u
        ? s_park_context110[logical].stack_snapshot : 0u;
}
uint32_t __cosmos_runtime_ap_park_state110(uint32_t logical)
{
    if (logical == 0u || logical >= s_block_count)
        return 0u;
    return __atomic_load_n(&s_park_context110[logical].state, __ATOMIC_ACQUIRE);
}
