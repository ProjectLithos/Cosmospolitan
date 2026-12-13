#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>

struct cosmos_runtime_cpu_block {
    uint64_t signature;
    uint32_t logical_id;
    uint32_t limine_index;
    uint32_t processor_id;
    uint32_t apic_id;
    uint32_t native_online;
    uint32_t managed_ready;
    uint64_t reserved0;
};
uint32_t __cosmos_runtime_prepare_cpu_blocks(void);
uint32_t __cosmos_runtime_validate_cpu_blocks(void);
uint32_t __cosmos_runtime_refresh_native_online(void);
uint32_t __cosmos_runtime_native_cpu_online(uint32_t logical);
uint32_t __cosmos_runtime_current_cpu_block_verified(void);
const struct cosmos_runtime_cpu_block *__cosmos_runtime_cpu_block(uint32_t logical);
uint32_t __cosmos_runtime_managed_ap_entry_permitted(uint32_t logical);
uint32_t __cosmos_runtime_current_cpu_block_id(void);
uint32_t __cosmos_runtime_install_ap_gs(uint32_t limine_index);
uint32_t __cosmos_runtime_ap_gs_is_installed(uint32_t logical);
uint32_t __cosmos_runtime_ap_gs_status(uint32_t logical);
void __cosmos_runtime_test_set_gs_base(uintptr_t value);
uint32_t __cosmos_runtime_ap_handoff_preflight(uint32_t limine_index);
uint32_t __cosmos_runtime_ap_handoff_status(uint32_t logical);
uint32_t __cosmos_runtime_ap_managed_start_allowed(uint32_t logical);

uint32_t __cosmos_runtime_ap_prepare_thread_context109(uint32_t source);
uint32_t __cosmos_runtime_ap_thread_context_state109(uint32_t logical);
uint64_t __cosmos_runtime_ap_thread_stack109(uint32_t logical);
uint64_t __cosmos_runtime_ap_thread_gs109(uint32_t logical);
uint32_t __cosmos_runtime_ap_thread_apic109(uint32_t logical);
uint32_t __cosmos_runtime_ap_park_enter110(uint32_t source, uint64_t epoch);
uint32_t __cosmos_runtime_ap_park_exit110(uint32_t source, uint64_t epoch);
uint32_t __cosmos_runtime_ap_park_state110(uint32_t logical);
uint64_t __cosmos_runtime_ap_park_entered110(uint32_t logical);
uint64_t __cosmos_runtime_ap_park_exited110(uint32_t logical);
uint64_t __cosmos_runtime_ap_park_stack110(uint32_t logical);
static uint32_t count, bsp, current;
static uint32_t started[64];
uint32_t __cosmos_smp_discovered_count(void) { return count; }
uint32_t __cosmos_smp_bsp_index(void) { return bsp; }
uint32_t __cosmos_smp_cpu_started(uint32_t i) { return i<count && started[i]; }
uint32_t __cosmos_smp_cpu_processor_id(uint32_t i) { return 20u+i; }
uint32_t __cosmos_smp_cpu_apic_id(uint32_t i) { return 40u+i; }
uint32_t __cosmos_smp_current_logical_cpu_id(void) { return current; }
static void check(int pass)
{
    if (!pass) { fputs("FAIL: SMP native block check\n", stderr); exit(1); }
}
int main(int argc, char **argv)
{
    if (argc != 3 && argc != 4) return 2;
    count = (uint32_t)strtoul(argv[1], NULL, 10);
    bsp = (uint32_t)strtoul(argv[2], NULL, 10);
    check(count >= 1 && count <= 64 && bsp < count);
    started[bsp] = 1;
    check(__cosmos_runtime_cpu_block(0) == NULL);
    check(__cosmos_runtime_ap_handoff_preflight(0u) == 0u);
    check(__cosmos_runtime_ap_handoff_status(0u) == 0u);
    check(__cosmos_runtime_prepare_cpu_blocks() == count);
    check(__cosmos_runtime_prepare_cpu_blocks() == count);
    check(__cosmos_runtime_validate_cpu_blocks() == count);
    check(__cosmos_runtime_refresh_native_online() == 1);
    if (argc == 4)
    {
        /* Check nonzero foreign GS before any AP binds its own block. */
        check(count > 1);
        current = 1u;
        uint32_t source = 1u <= bsp ? 0u : 1u;
        __cosmos_runtime_test_set_gs_base((uintptr_t)0x12340000u);
        check(__cosmos_runtime_install_ap_gs(source) == 0u);
        check(__cosmos_runtime_ap_gs_is_installed(1u) == 0u);
        check(__cosmos_runtime_ap_gs_status(1u) == 2u);
        __cosmos_runtime_test_set_gs_base(0);
        check(__cosmos_runtime_install_ap_gs(source) == 0u);
        check(__cosmos_runtime_managed_ap_entry_permitted(1u) == 0u);
        puts("PASS: existing AP GS value preserved; managed AP entry forbidden");
        return 0;
    }

    for (uint32_t cpu = 0; cpu < count; ++cpu)
    {
        uint32_t source = cpu == 0 ? bsp : (cpu <= bsp ? cpu - 1u : cpu);
        const struct cosmos_runtime_cpu_block *block = __cosmos_runtime_cpu_block(cpu);
        check(block != NULL);
        check(block->logical_id == cpu && block->limine_index == source);
        check(block->apic_id == 40u + source && block->processor_id == 20u + source);
        check(block->native_online == (cpu == 0));
        check(block->managed_ready == (cpu == 0));
        check(__cosmos_runtime_managed_ap_entry_permitted(cpu) == (cpu == 0));
        check(__cosmos_runtime_native_cpu_online(cpu) == (cpu == 0));
        current = cpu;
        check(__cosmos_runtime_current_cpu_block_id() == cpu);
        check(__cosmos_runtime_current_cpu_block_verified() == (cpu == 0 ? cpu : UINT32_MAX));
    }
    for (uint32_t cpu = 0; cpu < count; ++cpu) started[cpu] = 1;
    check(__cosmos_runtime_refresh_native_online() == count);
    for (uint32_t cpu = 0; cpu < count; ++cpu)
    {
        check(__cosmos_runtime_cpu_block(cpu)->native_online == 1);
        check(__cosmos_runtime_native_cpu_online(cpu) == 1);
        current = cpu;
        check(__cosmos_runtime_current_cpu_block_verified() == cpu);
        check(__cosmos_runtime_managed_ap_entry_permitted(cpu) == (cpu == 0));
    }
    /* GS binding is per executing AP. Simulate each CPU's initial GS state;
     * source index must match the current AP, BSP is always rejected. */
    for (uint32_t cpu = 0; cpu < count; ++cpu)
    {
        uint32_t source = cpu == 0 ? bsp : (cpu <= bsp ? cpu - 1u : cpu);
        current = cpu;
        __cosmos_runtime_test_set_gs_base(0);
        check(__cosmos_runtime_ap_gs_is_installed(cpu) == 0);
        check(__cosmos_runtime_install_ap_gs(source) == (cpu == 0 ? 0u : 1u));
        check(__cosmos_runtime_ap_gs_is_installed(cpu) == (cpu == 0 ? 0u : 1u));
        check(__cosmos_runtime_ap_gs_status(cpu) == (cpu == 0 ? 0u : 1u));
        if (cpu != 0)
        {
            check(__cosmos_runtime_install_ap_gs(source) == 1u);
            check(__cosmos_runtime_install_ap_gs(bsp) == (source == bsp ? 1u : 0u));
        }
        check(__cosmos_runtime_managed_ap_entry_permitted(cpu) == (cpu == 0));
        check(__cosmos_runtime_ap_handoff_status(cpu) == (cpu == 0 ? 0u : 0u));
        check(__cosmos_runtime_ap_managed_start_allowed(cpu) == 0u);
        if (cpu != 0)
        {
            check(__cosmos_runtime_ap_handoff_preflight(source) == 1u);
            check(__cosmos_runtime_ap_handoff_status(cpu) == 1u);
            check(__cosmos_runtime_ap_handoff_preflight(source) == 1u);
            check(__cosmos_runtime_ap_prepare_thread_context109(source) == 1u);
            check(__cosmos_runtime_ap_thread_context_state109(cpu) == 1u);
            check(__cosmos_runtime_ap_thread_stack109(cpu) != 0u);
            check(__cosmos_runtime_ap_thread_gs109(cpu) ==
                  (uint64_t)(uintptr_t)__cosmos_runtime_cpu_block(cpu));
            check(__cosmos_runtime_ap_thread_apic109(cpu) == 40u + source);
            check(__cosmos_runtime_ap_prepare_thread_context109(bsp) ==
                  (source == bsp ? 1u : 0u));
            check(__cosmos_runtime_ap_handoff_preflight(bsp) == (source == bsp ? 1u : 0u));
            check(__cosmos_runtime_ap_park_enter110(source, 0u) == 0u);
            check(__cosmos_runtime_ap_park_enter110(source, 101u) == 1u);
            check(__cosmos_runtime_ap_park_state110(cpu) == 1u);
            check(__cosmos_runtime_ap_park_entered110(cpu) == 101u);
            check(__cosmos_runtime_ap_park_exited110(cpu) == 0u);
            check(__cosmos_runtime_ap_park_stack110(cpu) != 0u);
            check(__cosmos_runtime_ap_park_enter110(source, 102u) == 0u);
            check(__cosmos_runtime_ap_park_exit110(source, 100u) == 0u);
            check(__cosmos_runtime_ap_park_exit110(source, 101u) == 1u);
            check(__cosmos_runtime_ap_park_state110(cpu) == 2u);
            check(__cosmos_runtime_ap_park_exited110(cpu) == 101u);
            check(__cosmos_runtime_ap_park_enter110(source, 102u) == 1u);
            check(__cosmos_runtime_ap_park_exit110(source, 102u) == 1u);
            check(__cosmos_runtime_ap_managed_start_allowed(cpu) == 0u);
        }
    }
    check(__cosmos_runtime_ap_thread_context_state109(count) == 0u);
    check(__cosmos_runtime_ap_thread_stack109(count) == 0u);
    check(__cosmos_runtime_cpu_block(count) == NULL);
    check(__cosmos_runtime_managed_ap_entry_permitted(count) == 0);
    check(__cosmos_runtime_native_cpu_online(count) == 0);
    /* An AP with an existing, foreign GS value must not be overwritten. */
    if (count > 1)
    {
        current = 1u;
        __cosmos_runtime_test_set_gs_base((uintptr_t)0x12340000u);
        check(__cosmos_runtime_install_ap_gs(1u <= bsp ? 0u : 1u) == 0u);
    }
    current = UINT32_MAX;
    check(__cosmos_runtime_current_cpu_block_verified() == UINT32_MAX);
    printf("PASS: %u CPUs, BSP source index %u, native AP publication and managed-AP guard\n", count, bsp);
    return 0;
}
