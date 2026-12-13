#include "kmain.h"

/* Priority 1: native per-CPU block preparation and topology verification.
 * This does not install CPU-local managed TLS or enable managed AP execution. */
extern uint32_t __cosmos_runtime_prepare_cpu_blocks(void);
extern uint32_t __cosmos_runtime_validate_cpu_blocks(void);
extern uint32_t __cosmos_runtime_refresh_native_online(void);
extern uint32_t __cosmos_runtime_current_cpu_block_verified(void);

int g_cpuFeatures = 0;
static uintptr_t g_bootStackTop = 0;

uintptr_t __cosmos_get_boot_stack_top(void)
{
    return g_bootStackTop;
}

void kmain()
{
    g_bootStackTop = (uintptr_t)__builtin_frame_address(0);
    _native_enable_simd();
    __cosmos_serial_init();
    __cosmos_serial_write("\n========================================\n");
    __cosmos_serial_write("  CosmosOS v" COSMOS_VERSION_STRING " (" COSMOS_CODENAME ")\n");
#ifdef __aarch64__
    __cosmos_serial_write("  Architecture: ARM64/AArch64\n");
#else
    __cosmos_serial_write("  Architecture: x86-64\n");
#endif
    __cosmos_serial_write("========================================\n\n");
    __cosmos_serial_write("[KMAIN] Phase 1: CPU initialization\n");
#ifdef __aarch64__
    __cosmos_serial_write("[KMAIN]   - Disabling alignment check (SCTLR_EL1.A)...\n");
    _native_arm64_disable_alignment_check();
    __cosmos_serial_write("[KMAIN]   - Alignment check disabled\n");
#endif
    __cosmos_serial_write("\n[KMAIN] Phase 2: Platform initialization\n");
    __cosmos_serial_write("[KMAIN]   - Querying Limine for RSDP...\n");
    void* rsdp_address = __get_limine_rsdp_address();
    uint64_t hhdm_offset = __get_limine_hhdm_offset();
    if (rsdp_address != 0)
    {
        __cosmos_serial_write("[KMAIN]   - RSDP found at: 0x");
        __cosmos_serial_write_hex_u64((uint64_t)rsdp_address);
        __cosmos_serial_write("\n[KMAIN]   - HHDM offset: 0x");
        __cosmos_serial_write_hex_u64(hhdm_offset);
        __cosmos_serial_write("\n[KMAIN]   - Initializing ACPI...\n");
        acpi_early_init(rsdp_address, hhdm_offset);
        __cosmos_serial_write("[KMAIN]   - ACPI initialized\n");
    }
    else
    {
        __cosmos_serial_write("[KMAIN]   - WARNING: RSDP not found!\n");
    }

    __cosmos_serial_write("\n[KMAIN] Phase 3: Managed kernel initialization\n");
    RhpRegisterOsModule(__kernel_start);
    __managed__Startup();

    /* APs remain native mailbox workers. This boot integration verifies
     * identity but never invokes managed startup on another CPU. */
    __cosmos_serial_write("[KMAIN] Phase 3b: Starting native application processors\n");
    __cosmos_smp_start();
    __cosmos_serial_write("[KMAIN] SMP CPUs discovered: ");
    __cosmos_serial_write_hex_u64((uint64_t)__cosmos_smp_discovered_count());
    __cosmos_serial_write("\n");

    const uint32_t prepared = __cosmos_runtime_prepare_cpu_blocks();
    const uint32_t validated = __cosmos_runtime_validate_cpu_blocks();
    const uint32_t boot_cpu = __cosmos_runtime_current_cpu_block_verified();
    /* Without a Limine SMP response the native bootstrap deliberately falls
     * back to a single CPU with no APIC metadata. In that fallback state,
     * an APIC-based identity lookup cannot establish the BSP identity. */
    const uint32_t bsp_reported_online =
        __cosmos_smp_cpu_started(__cosmos_smp_bsp_index());
    if (prepared == 0u || validated != prepared ||
        (bsp_reported_online != 0u && boot_cpu != 0u))
    {
        __cosmos_serial_write("[SMP RUNTIME] FAIL: CPU topology invalid; refusing user kernel startup\n");
        for (;;) { __asm__ __volatile__("" ::: "memory"); }
    }
    __cosmos_serial_write("[SMP RUNTIME] PASS: native CPU block topology, count=");
    __cosmos_serial_write_hex_u64((uint64_t)validated);
    __cosmos_serial_write(", online snapshot=");
    __cosmos_serial_write_hex_u64((uint64_t)__cosmos_runtime_refresh_native_online());
    __cosmos_serial_write("; managed AP execution DISABLED\n");

    __cosmos_serial_write("\n[KMAIN] Phase 4: User kernel\n");
    int argc;
    char **argv;
    argv = __build_argv(__get_limine_cmd_line(), &argc);
    __managed__Main(argc, argv);
    __cosmos_serial_write("[KMAIN] ERROR: Main() returned unexpectedly!\n");
    while (1) {}
}

size_t GetModules(void** modules)
{
    *modules = __Modules_start;
    return __Modules_end - __Modules_start;
}
