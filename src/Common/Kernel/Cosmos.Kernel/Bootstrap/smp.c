#include <stdint.h>
extern uint32_t __cosmos_runtime_ap_park_enter110(uint32_t source, uint64_t epoch);
extern uint32_t __cosmos_runtime_ap_park_exit110(uint32_t source, uint64_t epoch);
extern uint32_t __cosmos_runtime_ap_prepare_thread_context109(uint32_t source);
extern uint32_t __cosmos_runtime_ap_handoff_preflight(uint32_t limine_index);
extern uint32_t __cosmos_runtime_install_ap_gs(uint32_t limine_index);

/*
 * First-stage x86-64 application-processor execution.
 *
 * APs start on native stacks. After the runtime handoff, their LAPIC
 * timers service the same one-slot mailboxes before scheduler dispatch.
 */

#define COSMOS_SMP_MAX_CPUS 64u
#define COSMOS_SMP_WORK_ITERATIONS 80000u
/* Fixed, finite shared-memory test. No allocations or managed runtime on APs. */
#define COSMOS_SMP_ATOMIC_ITERATIONS 4096u

struct limine_smp_cpu {
    uint32_t processor_id;
    uint32_t lapic_id;
    uint64_t reserved;
    void (*goto_address)(struct limine_smp_cpu *);
    uint64_t extra_argument;
};
struct limine_smp_response {
    uint64_t revision;
    uint32_t flags;
    uint32_t bsp_lapic_id;
    uint64_t cpu_count;
    struct limine_smp_cpu **cpus;
};

extern struct limine_smp_response *__get_limine_smp_response(void);
extern void _native_enable_simd(void);
extern uint64_t __get_limine_hhdm_offset(void);

/* The zero-initialized fixed array requires no allocation or managed GC. */
struct cosmos_smp_cpu_status {
    uint32_t processor_id;
    uint32_t lapic_id;
    uint32_t started;
    uint32_t observed_lapic_id;
    uint64_t finished_epoch;
    uint64_t digest;
};
static struct cosmos_smp_cpu_status s_cpus[COSMOS_SMP_MAX_CPUS];
static uint32_t s_discovered;
static uint32_t s_online;
static uint32_t s_started;
/* Each AP owns a separate atomic one-slot mailbox. A submitter must not
 * replace a pending job: that would make the AP silently skip a request.
 * The issue gate serializes native submissions from potential future callers.
 */
static uint64_t s_issued_epoch;
static uint64_t s_mailbox_epoch[COSMOS_SMP_MAX_CPUS];
static uint32_t s_issue_gate;
/* Native-only stop-the-world preparation: park AP workers at a quiescent
 * boundary. This does NOT stop managed threads or scan GC roots and is not
 * sufficient to activate managed SMP. The BSP is the sole coordinator.
 * Acquire/release mailbox epochs ensure no native work is half-completed.
 */
static uint32_t s_park_gate;
static uint64_t s_park_serial;
static uint64_t s_park_requested;
static uint64_t s_park_arrived[COSMOS_SMP_MAX_CPUS];

/* Per-CPU native heap experiment: these arenas are owned by individual APs,
 * not by the existing NativeAOT managed GC. No pointers escape an arena.
 * This is deliberately a bounded, non-moving mark/sweep prototype. It lets us
 * validate independent collection without claiming managed heap safety. */
#define COSMOS_AP_HEAP_SLOTS 16u
#define COSMOS_AP_HEAP_ROOTS 4u
struct cosmos_ap_heap_object {
    uint64_t owner_epoch;
    uint64_t value;
    uint8_t reserved[48];
};
static struct cosmos_ap_heap_object s_ap_heap[COSMOS_SMP_MAX_CPUS][COSMOS_AP_HEAP_SLOTS];
static uint32_t s_ap_heap_allocated_mask[COSMOS_SMP_MAX_CPUS];
static uint32_t s_ap_heap_root_mask[COSMOS_SMP_MAX_CPUS];
static uint64_t s_ap_heap_allocations[COSMOS_SMP_MAX_CPUS];
static uint64_t s_ap_heap_reclamations[COSMOS_SMP_MAX_CPUS];
static uint64_t s_ap_heap_collections[COSMOS_SMP_MAX_CPUS];
static uint32_t s_ap_heap_live[COSMOS_SMP_MAX_CPUS];
static uint32_t s_ap_heap_probe_pass[COSMOS_SMP_MAX_CPUS];

/* Only the owner AP writes its arena. Since the native objects contain no
 * references to other objects, marking the explicit roots is sufficient for
 * this narrowly defined experiment; it is NOT a general tracing GC. */
static uint32_t cosmos_ap_heap_collect(uint32_t index)
{
    uint32_t before = s_ap_heap_allocated_mask[index];
    uint32_t retained = before & s_ap_heap_root_mask[index];
    uint32_t reclaimed = before & ~retained;
    uint32_t count = 0u;
    for (uint32_t slot = 0; slot < COSMOS_AP_HEAP_SLOTS; slot++)
    {
        if ((reclaimed & (1u << slot)) != 0u)
        {
            s_ap_heap[index][slot].owner_epoch = 0u;
            s_ap_heap[index][slot].value = 0u;
            count++;
        }
    }
    s_ap_heap_allocated_mask[index] = retained;
    s_ap_heap_reclamations[index] += count;
    s_ap_heap_live[index] -= count;
    s_ap_heap_collections[index]++;
    return count;
}

/* Runs on the chosen AP's own stack. Validates independent per-core allocation
 * and collection, including preserved roots and a completely empty final heap. */
static uint64_t cosmos_ap_heap_probe(uint32_t index, uint64_t epoch)
{
    if (s_ap_heap_live[index] != 0u || s_ap_heap_allocated_mask[index] != 0u)
    {
        s_ap_heap_probe_pass[index] = 0u;
        return UINT64_MAX;
    }
    uint64_t check = 0u;
    for (uint32_t slot = 0u; slot < COSMOS_AP_HEAP_SLOTS; slot++)
    {
        s_ap_heap[index][slot].owner_epoch = epoch;
        s_ap_heap[index][slot].value = (((uint64_t)index + 1u) << 32) | slot;
        s_ap_heap_allocated_mask[index] |= 1u << slot;
        s_ap_heap_live[index]++;
        s_ap_heap_allocations[index]++;
    }
    /* All slots are reachable initially; then drop twelve roots. */
    s_ap_heap_root_mask[index] = (1u << COSMOS_AP_HEAP_SLOTS) - 1u;
    if (cosmos_ap_heap_collect(index) != 0u || s_ap_heap_live[index] != COSMOS_AP_HEAP_SLOTS)
    {
        s_ap_heap_probe_pass[index] = 0u;
        return UINT64_MAX;
    }
    s_ap_heap_root_mask[index] = (1u << COSMOS_AP_HEAP_ROOTS) - 1u;
    if (cosmos_ap_heap_collect(index) != COSMOS_AP_HEAP_SLOTS - COSMOS_AP_HEAP_ROOTS
        || s_ap_heap_live[index] != COSMOS_AP_HEAP_ROOTS)
    {
        s_ap_heap_probe_pass[index] = 0u;
        return UINT64_MAX;
    }
    for (uint32_t slot = 0u; slot < COSMOS_AP_HEAP_ROOTS; slot++)
    {
        if (s_ap_heap[index][slot].owner_epoch != epoch)
        {
            s_ap_heap_probe_pass[index] = 0u;
            return UINT64_MAX;
        }
        check += s_ap_heap[index][slot].value;
    }
    s_ap_heap_root_mask[index] = 0u;
    if (cosmos_ap_heap_collect(index) != COSMOS_AP_HEAP_ROOTS
        || s_ap_heap_live[index] != 0u || s_ap_heap_allocated_mask[index] != 0u)
    {
        s_ap_heap_probe_pass[index] = 0u;
        return UINT64_MAX;
    }
    s_ap_heap_probe_pass[index] = 1u;
    return check;
}

static uint32_t s_bsp_index;
static uint64_t s_completed_jobs[COSMOS_SMP_MAX_CPUS];
/* Per-AP native task kind published before mailbox epoch. Kind 1 adds a
 * fixed number of increments to the same shared atomic counter. */
static uint32_t s_mailbox_kind[COSMOS_SMP_MAX_CPUS];
static uint64_t s_atomic_total;
static uint64_t s_atomic_done[COSMOS_SMP_MAX_CPUS];
static uint64_t s_atomic_epoch;
/* Interrupt bring-up prerequisites, sampled independently on each CPU.
 * Do NOT assume a bootloader IDT is safe for AP-local interrupt delivery.
 * AP interrupts are enabled only after an explicit diagnostic request. */
static uint32_t s_irq_snapshot[COSMOS_SMP_MAX_CPUS];
static uint32_t s_irq_features[COSMOS_SMP_MAX_CPUS];
static uint64_t s_irq_idtr_base[COSMOS_SMP_MAX_CPUS];
static uint32_t s_irq_idtr_limit[COSMOS_SMP_MAX_CPUS];
static uint32_t s_irq_if_enabled[COSMOS_SMP_MAX_CPUS];

/* Experimental x2APIC interrupt delivery. This is explicitly armed from
 * a kernel shell command; no AP enables IF during ordinary boot. The APs
 * remain native workers. It does not enable managed SMP or AP preemption. */
#define COSMOS_SMP_TEST_VECTOR 0xF1u
static uint32_t s_ipi_enable_requested;
static uint32_t s_ipi_ready[COSMOS_SMP_MAX_CPUS];
/* A safe AP-local software interrupt test that does not depend on x2APIC
 * mode or enable external interrupts. This is NOT hardware IPI delivery. */
#define COSMOS_SMP_SOFT_VECTOR 0xF2u
static uint32_t s_softirq_enable_requested;
static uint32_t s_softirq_ready[COSMOS_SMP_MAX_CPUS];
uint64_t s_softirq_received;
/* COSMOS_IST_LIVE103 */
uint64_t s_softirq_rsp_by_apic103[256];
/* COSMOS_BP_LIVE104 */
/* Set only by the BSP during an explicit diagnostic. Never enables IF. */
#define COSMOS_SMP_BP_VECTOR104 3u
uint32_t s_bp_probe_enabled104; /* referenced by file-scope assembly: stable ELF symbol */
uint64_t s_bp_rsp104[256];
uint64_t s_bp_count104[256];
/* COSMOS_EXCEPTION_FRAME105 */
/* Written by the actual #BP handler; indexed by the executing APIC ID. */
uint64_t s_bp_frame_rip105[256];
uint64_t s_bp_frame_cs105[256];
uint64_t s_bp_frame_flags105[256];
uint64_t s_bp_frame_previous_rsp105[256];
/* COSMOS_EXCEPTION_RECORD107 */
/* Vector 3 has NO processor-pushed error code. The zero below is an
 * explicitly synthesized normalization value, not a value read from a CPU frame.
 * These records are diagnostic-only until a full exception dispatcher exists. */
uint64_t s_bp_frame_vector107[256];
uint64_t s_bp_frame_error107[256];
uint64_t __cosmos_smp_bp_vector107(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_frame_vector107[apic], __ATOMIC_ACQUIRE) : 0u; }
uint64_t __cosmos_smp_bp_error107(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_frame_error107[apic], __ATOMIC_ACQUIRE) : UINT64_MAX; }
uint64_t __cosmos_smp_bp_frame_rip105(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_frame_rip105[apic], __ATOMIC_ACQUIRE) : 0u; }
uint64_t __cosmos_smp_bp_frame_cs105(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_frame_cs105[apic], __ATOMIC_ACQUIRE) : 0u; }
uint64_t __cosmos_smp_bp_frame_flags105(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_frame_flags105[apic], __ATOMIC_ACQUIRE) : 0u; }
uint64_t __cosmos_smp_bp_frame_previous_rsp105(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_frame_previous_rsp105[apic], __ATOMIC_ACQUIRE) : 0u; }
uint32_t __cosmos_smp_bp_arm104(uint32_t enabled)
{
    if (enabled > 1u) return 0u;
    __atomic_store_n(&s_bp_probe_enabled104, enabled, __ATOMIC_RELEASE);
    return 1u;
}
uint64_t __cosmos_smp_bp_rsp104(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_rsp104[apic], __ATOMIC_ACQUIRE) : 0u; }
uint64_t __cosmos_smp_bp_count104(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_bp_count104[apic], __ATOMIC_ACQUIRE) : 0u; }
extern uint64_t __cosmos_ap_tss_ist6_top104(uint32_t cpu);
extern void cosmos_smp_breakpoint_handler104(void);
uint64_t __cosmos_smp_softirq_rsp103(uint32_t apic)
{ return apic < 256u ? __atomic_load_n(&s_softirq_rsp_by_apic103[apic], __ATOMIC_ACQUIRE) : 0u; }
/* These two counters are also referenced from the file-scope assembly IPI
 * handler below. They require externally visible ELF symbol names: with
 * internal linkage, Clang may rename or remove their original spellings,
 * leaving unresolved references in the assembler-generated object.
 * They remain private to the native SMP implementation by convention. */
uint64_t s_ipi_received;
/* Hardware-IRQ-only receive counters indexed by APIC ID. The first-stage
 * QEMU topology uses IDs 0..3; wider x2APIC IDs are still recorded by
 * s_ipi_received / s_ipi_last_apic_id, but cannot index this bounded table. */
#define COSMOS_SMP_TRACKED_APIC_IDS 256u
uint64_t s_ipi_received_by_apic[COSMOS_SMP_TRACKED_APIC_IDS];
uint64_t s_ipi_spurious_received;
static uint64_t s_ipi_pending_expected;
uint32_t s_ipi_last_apic_id = UINT32_MAX;
/* 1 = x2APIC MSR, 2 = legacy xAPIC MMIO; 0 = unarmed. These
 * globals are referenced by the self-contained native interrupt stub. */
uint32_t s_ipi_backend;
uintptr_t s_xapic_mmio_base;


#if defined(__x86_64__)
struct cosmos_idt_gate {
    uint16_t offset_low;
    uint16_t selector;
    uint8_t ist;
    uint8_t type_attributes;
    uint16_t offset_middle;
    uint32_t offset_high;
    uint32_t zero;
} __attribute__((packed));
struct cosmos_ipi_idtr {
    uint16_t limit;
    uint64_t address;
} __attribute__((packed));
/* Every AP has its own permanently allocated exception-safe test IDT.
 * Unexpected vectors halt the AP instead of returning through an invalid
 * stack frame. This is not a general-purpose interrupt subsystem. */
static struct cosmos_idt_gate s_ap_test_idt[COSMOS_SMP_MAX_CPUS][256]
    __attribute__((aligned(16)));
extern void cosmos_smp_softirq_handler(void);
extern void cosmos_smp_ipi_handler(void);
extern void cosmos_smp_ipi_spurious_handler(void);
extern void cosmos_smp_ipi_fatal_handler(void);

__asm__(
    ".text\n"
    ".global cosmos_smp_softirq_handler\n"
    ".type cosmos_smp_softirq_handler,@function\n"
    "cosmos_smp_softirq_handler:\n"
    /* Save all registers changed by CPUID; interrupt return frame stays on IST5. */
    "pushq %rax\n"
    "pushq %rbx\n"
    "pushq %rcx\n"
    "pushq %rdx\n"
    "pushq %r8\n"
    "leaq 40(%rsp), %r8\n"
    "movl $1, %eax\n"
    "xorl %ecx, %ecx\n"
    "cpuid\n"
    "shrl $24, %ebx\n"
    "cmpl $255, %ebx\n"
    "ja 9f\n"
    "leaq s_softirq_rsp_by_apic103(%rip), %rax\n"
    "movq %r8, (%rax,%rbx,8)\n"
    "9:\n"
    /* Execute #BP only when the BSP arms the explicit diagnostic. */
    "cmpl $0, s_bp_probe_enabled104(%rip)\n"
    "je 8f\n"
    "int3\n"
    "8:\n"    "lock incq s_softirq_received(%rip)\n"
    "popq %r8\n"
    "popq %rdx\n"
    "popq %rcx\n"
    "popq %rbx\n"
    "popq %rax\n"
    "iretq\n"
    /* A real x86 breakpoint exception, nested from the F2 IST5 handler. */
    ".global cosmos_smp_breakpoint_handler104\n"
    ".type cosmos_smp_breakpoint_handler104,@function\n"
    "cosmos_smp_breakpoint_handler104:\n"
    "pushq %rax\n"
    "pushq %rbx\n"
    "pushq %rcx\n"
    "pushq %rdx\n"
    "pushq %r8\n"
    "leaq 40(%rsp), %r8\n"
    "movl $1, %eax\n"
    "xorl %ecx, %ecx\n"
    "cpuid\n"
    "shrl $24, %ebx\n"
    "cmpl $255, %ebx\n"
    "ja 7f\n"
    "leaq s_bp_rsp104(%rip), %rax\n"
    "movq %r8, (%rax,%rbx,8)\n"
    /* r8 points to the CPU-pushed frame, before our five saved registers.
       IST delivery pushes RIP, CS, RFLAGS, previous RSP, previous SS. */
    "leaq s_bp_frame_rip105(%rip), %rax\n"
    "movq 0(%r8), %rdx\n"
    "movq %rdx, (%rax,%rbx,8)\n"
    "leaq s_bp_frame_cs105(%rip), %rax\n"
    "movq 8(%r8), %rdx\n"
    "movq %rdx, (%rax,%rbx,8)\n"
    "leaq s_bp_frame_flags105(%rip), %rax\n"
    "movq 16(%r8), %rdx\n"
    "movq %rdx, (%rax,%rbx,8)\n"
    "leaq s_bp_frame_previous_rsp105(%rip), %rax\n"
    "movq 24(%r8), %rdx\n"
    "movq %rdx, (%rax,%rbx,8)\n"    /* #BP has no hardware error code; synthesize zero for the record. */
    "leaq s_bp_frame_vector107(%rip), %rax\n"
    "movq $3, (%rax,%rbx,8)\n"
    "leaq s_bp_frame_error107(%rip), %rax\n"
    "movq $0, (%rax,%rbx,8)\n"    "leaq s_bp_count104(%rip), %rax\n"
    "lock incq (%rax,%rbx,8)\n"
    "7:\n"
    "popq %r8\n"
    "popq %rdx\n"
    "popq %rcx\n"
    "popq %rbx\n"
    "popq %rax\n"
    "iretq\n"    ".global cosmos_smp_ipi_handler\n"
    ".type cosmos_smp_ipi_handler,@function\n"
    "cosmos_smp_ipi_handler:\n"
    "pushq %rax\n"
    "pushq %rcx\n"
    "pushq %rdx\n"
    /* Both backends use the hardware APIC ID of the RECEIVING CPU. */
    "cmpl $2, s_ipi_backend(%rip)\n"
    "je 2f\n"
    /* x2APIC: ID and EOI are model-specific registers. */
    "movl $0x802, %ecx\n"
    "rdmsr\n"
    "movl %eax, s_ipi_last_apic_id(%rip)\n"
    "cmpl $255, %eax\n"
    "ja 4f\n"
    "leaq s_ipi_received_by_apic(%rip), %rdx\n"
    "lock incq (%rdx,%rax,8)\n"
    "4:\n"
    "lock incq s_ipi_received(%rip)\n"
    "movl $0x80b, %ecx\n"
    "xorl %eax, %eax\n"
    "xorl %edx, %edx\n"
    "wrmsr\n"
    "jmp 3f\n"
    /* xAPIC: APIC-ID register 0x20, EOI register 0xB0. */
    "2:\n"
    "movq s_xapic_mmio_base(%rip), %rcx\n"
    "movl 0x20(%rcx), %eax\n"
    "shrl $24, %eax\n"
    "movl %eax, s_ipi_last_apic_id(%rip)\n"
    "cmpl $255, %eax\n"
    "ja 4f\n"
    "leaq s_ipi_received_by_apic(%rip), %rdx\n"
    "lock incq (%rdx,%rax,8)\n"
    "4:\n"
    "lock incq s_ipi_received(%rip)\n"
    "movl $0, 0xb0(%rcx)\n"
    "3:\n"
    "popq %rdx\n"
    "popq %rcx\n"
    "popq %rax\n"
    "iretq\n"
    /* An APIC spurious vector does not enter the in-service register and
     * MUST NOT receive an EOI. No managed runtime is invoked here. */
    ".global cosmos_smp_ipi_spurious_handler\n"
    ".type cosmos_smp_ipi_spurious_handler,@function\n"
    "cosmos_smp_ipi_spurious_handler:\n"
    "lock incq s_ipi_spurious_received(%rip)\n"
    "iretq\n"
    ".global cosmos_smp_ipi_fatal_handler\n"
    ".type cosmos_smp_ipi_fatal_handler,@function\n"
    "cosmos_smp_ipi_fatal_handler:\n"
    "cli\n"
    "1: hlt\n"
    "jmp 1b\n"
);

static uint64_t cosmos_read_msr(uint32_t msr)
{
    uint32_t low, high;
    __asm__ __volatile__("rdmsr" : "=a"(low), "=d"(high) : "c"(msr));
    return ((uint64_t)high << 32) | low;
}
static void cosmos_write_msr(uint32_t msr, uint64_t value)
{
    __asm__ __volatile__("wrmsr" :: "c"(msr),
                         "a"((uint32_t)value), "d"((uint32_t)(value >> 32)) : "memory");
}
static int cosmos_x2apic_active(void)
{
    uint32_t eax, ebx, ecx, edx;
    __asm__ __volatile__("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                         : "a"(1u), "c"(0u));
    if ((ecx & (1u << 21)) == 0u || (edx & (1u << 9)) == 0u)
        return 0;
    uint64_t apic_base = cosmos_read_msr(0x1bu);
    /* Do not change firmware/bootloader-selected APIC operating mode. */
    return (apic_base & ((1ULL << 11) | (1ULL << 10)))
        == ((1ULL << 11) | (1ULL << 10));
}
/* Do not change the current APIC mode: the managed BSP timer and
 * external-interrupt code already uses xAPIC MMIO on these QEMU guests.
 * A legacy APIC register page can be accessed only when the higher-half
 * direct map contains a PRESENT mapping to its physical address.
 * Walk the existing 4-level page tables; do not install mappings from a
 * command handler or assume that firmware MMIO is directly accessible.
 */
static int cosmos_xapic_active(void)
{
    uint32_t eax, ebx, ecx, edx;
    __asm__ __volatile__("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                         : "a"(1u), "c"(0u));
    if ((edx & (1u << 9)) == 0u) return 0;
    uint64_t apic = cosmos_read_msr(0x1bu);
    return (apic & (3ULL << 10)) == (1ULL << 11);
}

static int cosmos_xapic_resolve_mmio(uintptr_t *mapped)
{
    if (!cosmos_xapic_active()) return 0;
    uint64_t cr4;
    __asm__ __volatile__("mov %%cr4,%0" : "=r"(cr4));
    if ((cr4 & (1ULL << 12)) != 0u) return 0; /* 5-level paging not handled */
    uint64_t physical = cosmos_read_msr(0x1bu) & 0x000ffffffffff000ULL;
    uint64_t hhdm = __get_limine_hhdm_offset();
    if (hhdm == 0u || physical == 0u) return 0;
    uint64_t address = hhdm + physical;
    if (address < hhdm) return 0;
    uint64_t cr3;
    __asm__ __volatile__("mov %%cr3,%0" : "=r"(cr3));
    uint64_t table = cr3 & 0x000ffffffffff000ULL;
    const unsigned shifts[4] = {39u, 30u, 21u, 12u};
    for (unsigned level = 0; level < 4; ++level)
    {
        /* Page tables are RAM, accessible through the Limine HHDM. */
        volatile const uint64_t *entries =
            (volatile const uint64_t *)(uintptr_t)(hhdm + table);
        uint64_t entry = entries[(address >> shifts[level]) & 511u];
        if ((entry & 1ULL) == 0u) return 0;
        if (level == 1u && (entry & (1ULL << 7)) != 0u)
        {
            if ((entry & 0x000fffffc0000000ULL) + (address & 0x3fffffffULL)
                != physical) return 0;
            *mapped = (uintptr_t)address;
            return 1;
        }
        if (level == 2u && (entry & (1ULL << 7)) != 0u)
        {
            if ((entry & 0x000fffffffe00000ULL) + (address & 0x1fffffULL)
                != physical) return 0;
            *mapped = (uintptr_t)address;
            return 1;
        }
        table = entry & 0x000ffffffffff000ULL;
        if (level == 3u)
        {
            if (table + (address & 4095ULL) != physical) return 0;
            *mapped = (uintptr_t)address;
            return 1;
        }
    }
    return 0;
}

static uint32_t cosmos_ipi_choose_backend(void)
{
    if (cosmos_x2apic_active()) return 1u;
    uintptr_t mmio = 0;
    if (!cosmos_xapic_resolve_mmio(&mmio)) return 0u;
    s_xapic_mmio_base = mmio;
    return 2u;
}

static uint32_t cosmos_xapic_read(uint32_t offset)
{
    return *(volatile const uint32_t *)(s_xapic_mmio_base + offset);
}
static void cosmos_xapic_write(uint32_t offset, uint32_t value)
{
    *(volatile uint32_t *)(s_xapic_mmio_base + offset) = value;
}

static void cosmos_set_idt_gate(struct cosmos_idt_gate *gate,
                               uintptr_t address, uint16_t selector)
{
    gate->offset_low = (uint16_t)address;
    gate->selector = selector;
    gate->ist = 0;
    gate->type_attributes = 0x8eu; /* present, ring zero, interrupt gate */
    gate->offset_middle = (uint16_t)(address >> 16);
    gate->offset_high = (uint32_t)(address >> 32);
    gate->zero = 0;
}
/* COSMOS_AP_TSS100_INTEGRATED */
extern void __cosmos_ap_tss_install100(uint32_t cpu);
extern uint32_t __cosmos_ap_tss_status100(uint32_t cpu);
/* Exception IST slots: 1=double fault; 2=NMI; 3=machine check; 4=page fault.
 * The native fatal handler halts on unexpected vectors; no managed exception
 * handling is attempted on APs. */
static void cosmos_ap_apply_ist100(uint32_t cpu)
{
#if defined(__x86_64__)
    if (cpu >= COSMOS_SMP_MAX_CPUS || __cosmos_ap_tss_status100(cpu) != 1u) return;
    s_ap_test_idt[cpu][8u].ist = 1u;
    s_ap_test_idt[cpu][2u].ist = 2u;
    s_ap_test_idt[cpu][18u].ist = 3u;
    s_ap_test_idt[cpu][14u].ist = 4u;
#else
    (void)cpu;
#endif
}
/* Installs a complete IDT but keeps IF clear; the only invoked vector is
 * the explicit INT F2 self-test. No APIC MMIO/MSR changes are required. */
static void cosmos_arm_ap_software_interrupt(uint32_t index)
{
    if (index >= COSMOS_SMP_MAX_CPUS) return;
    /* If the hardware IPI test was armed first, its IDT already contains
     * the F2 gate. Never replace that IDT or clear IF behind its back. */
    if (__atomic_load_n(&s_ipi_ready[index], __ATOMIC_ACQUIRE) != 0u)
    {
        __atomic_store_n(&s_softirq_ready[index], 1u, __ATOMIC_RELEASE);
        return;
    }
    uint16_t selector;
    __asm__ __volatile__("movw %%cs, %0" : "=r"(selector));
    for (uint32_t i = 0; i < 256; i++)
        cosmos_set_idt_gate(&s_ap_test_idt[index][i],
                            (uintptr_t)cosmos_smp_ipi_fatal_handler, selector);
    cosmos_set_idt_gate(&s_ap_test_idt[index][COSMOS_SMP_SOFT_VECTOR],
                        (uintptr_t)cosmos_smp_softirq_handler, selector);    /* F2 is opt-in, with its own stack, never a production exception. */
    s_ap_test_idt[index][COSMOS_SMP_SOFT_VECTOR].ist =
        __cosmos_ap_tss_status100(index) == 1u ? 5u : 0u;

    cosmos_ap_apply_ist100(index);
    /* Dedicated #BP gate only: no change to normal interrupt-enable state. */
    cosmos_set_idt_gate(&s_ap_test_idt[index][COSMOS_SMP_BP_VECTOR104],
                        (uintptr_t)cosmos_smp_breakpoint_handler104, selector);
    s_ap_test_idt[index][COSMOS_SMP_BP_VECTOR104].ist =
        __cosmos_ap_tss_status100(index) == 1u ? 6u : 0u;    struct cosmos_ipi_idtr idtr = {
        (uint16_t)(sizeof(s_ap_test_idt[index]) - 1u),
        (uint64_t)(uintptr_t)&s_ap_test_idt[index][0]
    };
    __asm__ __volatile__("cli; lidt %0" :: "m"(idtr) : "memory");
    __atomic_store_n(&s_softirq_ready[index], 1u, __ATOMIC_RELEASE);
}

static void cosmos_arm_ap_ipi(uint32_t index)
{
    if (index >= COSMOS_SMP_MAX_CPUS) return;
    uint32_t backend = __atomic_load_n(&s_ipi_backend, __ATOMIC_ACQUIRE);
    if (backend == 0u || (backend == 1u && !cosmos_x2apic_active())
        || (backend == 2u && !cosmos_xapic_active())) return;
    /* Record the selected AP-local spurious vector while interrupts remain
     * disabled. APIC spurious interrupts require IRETQ, not EOI. Preserve
     * the bootloader's vector when usable; avoid our F1/F2 test vectors. */
    uint32_t svr = backend == 1u
        ? (uint32_t)cosmos_read_msr(0x80fu)
        : cosmos_xapic_read(0xf0u);
    uint32_t spurious_vector = svr & 0xffu;
    if (spurious_vector < 0x10u || spurious_vector == COSMOS_SMP_TEST_VECTOR
        || spurious_vector == COSMOS_SMP_SOFT_VECTOR)
        spurious_vector = 0xffu;
    uint16_t selector;
    __asm__ __volatile__("movw %%cs, %0" : "=r"(selector));
    for (uint32_t i = 0; i < 256; i++)
        cosmos_set_idt_gate(&s_ap_test_idt[index][i],
                            (uintptr_t)cosmos_smp_ipi_fatal_handler, selector);
    cosmos_set_idt_gate(&s_ap_test_idt[index][COSMOS_SMP_TEST_VECTOR],
                        (uintptr_t)cosmos_smp_ipi_handler, selector);
    cosmos_set_idt_gate(&s_ap_test_idt[index][COSMOS_SMP_SOFT_VECTOR],
                        (uintptr_t)cosmos_smp_softirq_handler, selector);    /* F2 is opt-in, with its own stack, never a production exception. */
    s_ap_test_idt[index][COSMOS_SMP_SOFT_VECTOR].ist =
        __cosmos_ap_tss_status100(index) == 1u ? 5u : 0u;

    cosmos_set_idt_gate(&s_ap_test_idt[index][spurious_vector],
                        (uintptr_t)cosmos_smp_ipi_spurious_handler, selector);
    cosmos_ap_apply_ist100(index);
    /* Dedicated #BP gate only: no change to normal interrupt-enable state. */
    cosmos_set_idt_gate(&s_ap_test_idt[index][COSMOS_SMP_BP_VECTOR104],
                        (uintptr_t)cosmos_smp_breakpoint_handler104, selector);
    s_ap_test_idt[index][COSMOS_SMP_BP_VECTOR104].ist =
        __cosmos_ap_tss_status100(index) == 1u ? 6u : 0u;    struct cosmos_ipi_idtr idtr = {
        (uint16_t)(sizeof(s_ap_test_idt[index]) - 1u),
        (uint64_t)(uintptr_t)&s_ap_test_idt[index][0]
    };
    /* Install the complete IDT BEFORE enabling the local APIC or IF.
     * Each AP touches its own APIC only; the BSP is not reconfigured. */
    __asm__ __volatile__("cli; lidt %0" :: "m"(idtr) : "memory");
    if (backend == 1u)
    {
        cosmos_write_msr(0x80fu, (uint64_t)((svr & ~0xffu)
                        | spurious_vector | 0x100u));
        cosmos_write_msr(0x808u, 0u); /* AP-local task priority */
    }
    else
    {
        cosmos_xapic_write(0xf0u, (svr & ~0xffu)
                          | spurious_vector | 0x100u);
        cosmos_xapic_write(0x80u, 0u);
    }
    __atomic_store_n(&s_ipi_ready[index], 1u, __ATOMIC_RELEASE);
    __asm__ __volatile__("sti" ::: "memory");
}
#endif

#if defined(__x86_64__)
struct cosmos_idtr_register {
    uint16_t limit;
    uint64_t base;
} __attribute__((packed));
#endif

/* COSMOS_AP_DESCRIPTOR_SNAPSHOT_99 */
/* Read-only AP startup audit. Never loads a GDT, TR, or TSS and never changes IF. */
static uint32_t s_ap_descriptor_snapshot[ COSMOS_SMP_MAX_CPUS ];
static uint64_t s_ap_gdtr_base[ COSMOS_SMP_MAX_CPUS ];
static uint32_t s_ap_gdtr_limit[ COSMOS_SMP_MAX_CPUS ];
static uint32_t s_ap_tr_selector[ COSMOS_SMP_MAX_CPUS ];
static uint64_t s_ap_initial_rsp[ COSMOS_SMP_MAX_CPUS ];
#if defined(__x86_64__)
struct cosmos_ap_gdtr99 { uint16_t limit; uint64_t base; } __attribute__((packed));
#endif
static void cosmos_capture_ap_descriptors99(uint32_t index)
{
    if (index >= COSMOS_SMP_MAX_CPUS) return;
#if defined(__x86_64__)
    struct cosmos_ap_gdtr99 gdtr = { 0u, 0u };
    uint16_t tr = 0u;
    uintptr_t rsp = 0u;
    __asm__ __volatile__("sgdt %0" : "=m"(gdtr));
    __asm__ __volatile__("str %0" : "=r"(tr));
    __asm__ __volatile__("movq %%rsp, %0" : "=r"(rsp));
    __atomic_store_n(&s_ap_gdtr_base[index], gdtr.base, __ATOMIC_RELAXED);
    __atomic_store_n(&s_ap_gdtr_limit[index], (uint32_t)gdtr.limit, __ATOMIC_RELAXED);
    __atomic_store_n(&s_ap_tr_selector[index], (uint32_t)tr, __ATOMIC_RELAXED);
    __atomic_store_n(&s_ap_initial_rsp[index], (uint64_t)rsp, __ATOMIC_RELAXED);
#endif
    __atomic_store_n(&s_ap_descriptor_snapshot[index], 1u, __ATOMIC_RELEASE);
}
uint32_t __cosmos_smp_ap_descriptor_snapshot(uint32_t i)
{ return i < COSMOS_SMP_MAX_CPUS ? __atomic_load_n(&s_ap_descriptor_snapshot[i], __ATOMIC_ACQUIRE) : 0u; }
uint64_t __cosmos_smp_ap_gdtr_base(uint32_t i)
{ return i < COSMOS_SMP_MAX_CPUS && __cosmos_smp_ap_descriptor_snapshot(i) ? __atomic_load_n(&s_ap_gdtr_base[i], __ATOMIC_RELAXED) : 0u; }
uint32_t __cosmos_smp_ap_gdtr_limit(uint32_t i)
{ return i < COSMOS_SMP_MAX_CPUS && __cosmos_smp_ap_descriptor_snapshot(i) ? __atomic_load_n(&s_ap_gdtr_limit[i], __ATOMIC_RELAXED) : 0u; }
uint32_t __cosmos_smp_ap_tr_selector(uint32_t i)
{ return i < COSMOS_SMP_MAX_CPUS && __cosmos_smp_ap_descriptor_snapshot(i) ? __atomic_load_n(&s_ap_tr_selector[i], __ATOMIC_RELAXED) : 0u; }
uint64_t __cosmos_smp_ap_initial_rsp(uint32_t i)
{ return i < COSMOS_SMP_MAX_CPUS && __cosmos_smp_ap_descriptor_snapshot(i) ? __atomic_load_n(&s_ap_initial_rsp[i], __ATOMIC_RELAXED) : 0u; }
static void cosmos_capture_interrupt_prerequisites(uint32_t index)
{
    if (index >= COSMOS_SMP_MAX_CPUS) return;
#if defined(__x86_64__)
    uint32_t eax, ebx, ecx, edx;
    struct cosmos_idtr_register idtr;
    uint64_t flags;
    __asm__ __volatile__("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                         : "a"(1u), "c"(0u));
    uint32_t features = ((edx >> 9) & 1u) | (((ecx >> 21) & 1u) << 1);
    __asm__ __volatile__("sidt %0" : "=m"(idtr));
    /* PUSHFQ writes below RSP. Keep it clear of the 128-byte SysV red
     * zone, which can contain the base of the packed SIDT output. LEA
     * leaves RFLAGS unchanged. No memory operands use the temporary RSP. */
    __asm__ __volatile__("leaq -128(%%rsp), %%rsp; pushfq; popq %0; "
                         "leaq 128(%%rsp), %%rsp" : "=r"(flags) :: "memory");
    __atomic_store_n(&s_irq_features[index], features, __ATOMIC_RELAXED);
    __atomic_store_n(&s_irq_idtr_base[index], idtr.base, __ATOMIC_RELAXED);
    __atomic_store_n(&s_irq_idtr_limit[index], (uint32_t)idtr.limit, __ATOMIC_RELAXED);
    __atomic_store_n(&s_irq_if_enabled[index], (uint32_t)((flags >> 9) & 1u), __ATOMIC_RELAXED);
#endif
    __atomic_store_n(&s_irq_snapshot[index], 1u, __ATOMIC_RELEASE);
}

static void cosmos_pause(void)
{
#if defined(__x86_64__)
    __asm__ __volatile__("pause" ::: "memory");
#endif
}

/* Read the APIC identifier from THIS executing CPU rather than only trusting
 * its Limine descriptor. CPUID leaf 0x1F/0x0B reports the x2APIC ID; leaf
 * 1 provides a legacy eight-bit ID on older machines. */
static uint32_t cosmos_current_apic_id(void)
{
#if defined(__x86_64__)
    uint32_t eax, ebx, ecx, edx;
    __asm__ __volatile__("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                         : "a"(0u), "c"(0u));
    uint32_t max_leaf = eax;
    uint32_t leaf = max_leaf >= 0x1Fu ? 0x1Fu : (max_leaf >= 0x0Bu ? 0x0Bu : 0u);
    if (leaf != 0u)
    {
        __asm__ __volatile__("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                             : "a"(leaf), "c"(0u));
        if ((ebx & 0xFFFFu) != 0u) return edx;
    }
    __asm__ __volatile__("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                         : "a"(1u), "c"(0u));
    return (ebx >> 24) & 0xFFu;
#else
    return UINT32_MAX;
#endif
}

static uint64_t cosmos_work(uint32_t processor, uint64_t epoch)
{
    uint64_t value = (0x9e3779b97f4a7c15ULL ^ ((uint64_t)processor << 32)) + epoch;
    for (uint32_t i = 0; i < COSMOS_SMP_WORK_ITERATIONS; i++)
    {
        value ^= value >> 12;
        value ^= value << 25;
        value ^= value >> 27;
        value += (uint64_t)i + 0x2545f4914f6cdd1dULL;
    }
    return value;
}

/* Limine transfers APs here on their separate bootloader-provided stacks. */
#if defined(__x86_64__)
#define COSMOS_AP_STACK_SIZE (128u * 1024u)
static _Alignas(16) unsigned char s_managed_ap_stack[COSMOS_SMP_MAX_CPUS - 1u][COSMOS_AP_STACK_SIZE];
static struct cosmos_ipi_idtr s_managed_idtr;
static void (*s_managed_entry)(uint32_t, uintptr_t, uintptr_t);
static uint32_t s_managed_arrived;
/* Exactly one confirmed registration per secondary processor. */
static uint32_t s_managed_arrived_cpu[COSMOS_SMP_MAX_CPUS];
static uint32_t s_managed_release;

extern uint32_t __cosmos_smp_current_logical_cpu_id(void);
extern uint32_t __cosmos_smp_discovered_count(void);
extern uint32_t __cosmos_runtime_try_set_managed_ready(uint32_t logical);
extern uint32_t __cosmos_runtime_ap_handoff_preflight(uint32_t source);
extern uint32_t __cosmos_runtime_ap_prepare_thread_context109(uint32_t source);
extern uint32_t __cosmos_runtime_ap_handoff_status(uint32_t logical);
extern uint32_t __cosmos_runtime_ap_thread_context_state109(uint32_t logical);

__attribute__((naked, noreturn))
static void cosmos_enter_managed_ap(void (*entry)(uint32_t, uintptr_t, uintptr_t) __attribute__((unused)),
                                   uint32_t logical __attribute__((unused)),
                                   uintptr_t base __attribute__((unused)),
                                   uintptr_t size __attribute__((unused)))
{
    __asm__ volatile(
        "mov %rdi, %rax\n"
        "mov %rdx, %rsp\n"
        "add %rcx, %rsp\n"
        "mov %esi, %edi\n"
        "mov %rdx, %rsi\n"
        "mov %rcx, %rdx\n"
        "xor %ebp, %ebp\n"
        "cld\n"
        "call *%rax\n"
        "ud2");
}

void __cosmos_smp_ap_scheduler_ready(uint32_t logical)
{
    /* A rejected or duplicate registration must never satisfy the BSP's
     * startup barrier. In particular, a CPU is not managed-ready merely
     * because it entered the native trampoline. */
    const uint32_t count = __cosmos_smp_discovered_count();
    if (logical == 0u || logical >= count || logical >= COSMOS_SMP_MAX_CPUS ||
        __cosmos_smp_current_logical_cpu_id() != logical ||
        __cosmos_runtime_try_set_managed_ready(logical) != 1u)
    {
        for (;;) cosmos_pause();
    }
    uint32_t expected = 0u;
    if (!__atomic_compare_exchange_n(&s_managed_arrived_cpu[logical],
                                     &expected, 1u, 0,
                                     __ATOMIC_ACQ_REL, __ATOMIC_ACQUIRE))
    {
        for (;;) cosmos_pause();
    }
    __atomic_add_fetch(&s_managed_arrived, 1u, __ATOMIC_ACQ_REL);
    while (!__atomic_load_n(&s_managed_release, __ATOMIC_ACQUIRE))
        cosmos_pause();
}

uint32_t __cosmos_smp_start_managed(void (*entry)(uint32_t, uintptr_t, uintptr_t))
{
    /* Do not publish a callback that native APs could execute without an
     * actual processor topology. In particular, count - 1 must not wrap. */
    const uint32_t count = __cosmos_smp_discovered_count();
    if (entry == 0 || count == 0u || count > COSMOS_SMP_MAX_CPUS)
        return 0u;
    if (count == 1u)
        return 1u; /* BSP-only machine: no AP handoff required. */
    if (__atomic_load_n(&s_managed_entry, __ATOMIC_ACQUIRE) != 0)
        return 0u; /* Never overwrite an outstanding request. */
    __asm__ volatile("sidt %0" : "=m"(s_managed_idtr));
    if (!s_managed_idtr.address || s_managed_idtr.limit != 256u * sizeof(struct cosmos_idt_gate) - 1u)
        return 0u;
    __atomic_store_n(&s_managed_entry, entry, __ATOMIC_RELEASE);
    const uint32_t expected = count - 1u;
    for (uint32_t attempt = 0; attempt < 100000000u; ++attempt)
    {
        if (__atomic_load_n(&s_managed_arrived, __ATOMIC_ACQUIRE) == expected)
        {
            __atomic_store_n(&s_managed_release, 1u, __ATOMIC_RELEASE);
            return 1u;
        }
        cosmos_pause();
    }
    /* A timeout must not leave a stale callback armed. An AP which has
     * already entered cannot safely be recalled; the managed entry remains
     * experimental and should not be invoked by the recovery boot path. */
    __atomic_store_n(&s_managed_entry, 0, __ATOMIC_RELEASE);
    return 0u;
}
#endif

static int cosmos_mailbox_free(uint32_t index);

/* Single consumer. Before handoff the boot loop owns the mailbox.
 * After handoff only the local LAPIC timer calls this, with IF clear. */
static void cosmos_service_mailbox(uint32_t index)
{
    /* Only this CPU's mailbox can wake it with work. Other CPU requests
     * cannot overwrite or disturb this CPU's pending workload. */
    uint64_t epoch = __atomic_load_n(&s_mailbox_epoch[index], __ATOMIC_ACQUIRE);
    if (epoch != __atomic_load_n(&s_cpus[index].finished_epoch, __ATOMIC_ACQUIRE))
    {
        uint32_t kind = __atomic_load_n(&s_mailbox_kind[index], __ATOMIC_RELAXED);
        uint64_t digest;
        if (kind == 2u)
        {
            /* Software interrupt executes on this AP with IF=0; the
             * handler's atomic counter is changed by IRETQ completion. */
            if (__atomic_load_n(&s_softirq_ready[index], __ATOMIC_ACQUIRE) == 0u)
                digest = UINT64_MAX;
            else
            {
#if defined(__x86_64__)
                __asm__ __volatile__("int $0xf2" ::: "memory");
                digest = cosmos_current_apic_id();
#else
                digest = UINT64_MAX;
#endif
            }
        }
        else if (kind == 3u)
        {
            digest = cosmos_ap_heap_probe(index, epoch);
        }
        else if (kind == 1u)
        {
            /* All APs contend on one shared cache line. A non-atomic
             * increment would lose updates and fail the kernel test. */
            for (uint32_t n = 0; n < COSMOS_SMP_ATOMIC_ITERATIONS; n++)
                __atomic_fetch_add(&s_atomic_total, 1u, __ATOMIC_RELAXED);
            __atomic_store_n(&s_atomic_done[index],
                             COSMOS_SMP_ATOMIC_ITERATIONS, __ATOMIC_RELAXED);
            digest = COSMOS_SMP_ATOMIC_ITERATIONS;
        }
        else
            digest = cosmos_work(s_cpus[index].processor_id, epoch);
        __atomic_store_n(&s_cpus[index].digest, digest, __ATOMIC_RELAXED);
        __atomic_add_fetch(&s_completed_jobs[index], 1u, __ATOMIC_RELAXED);
        __atomic_store_n(&s_cpus[index].finished_epoch, epoch, __ATOMIC_RELEASE);
    }
}

#if defined(__x86_64__)
/* Preserve scheduler vectors and exception gates. Never modify the BSP IDT
 * or load the native-only fatal-handler table on a running scheduler. */
static struct cosmos_idt_gate s_scheduler_idt[COSMOS_SMP_MAX_CPUS][256]
    __attribute__((aligned(16)));

static void cosmos_prepare_scheduler_idt(uint32_t index, uint16_t selector)
{
    struct cosmos_idt_gate *table = s_scheduler_idt[index];
    const struct cosmos_idt_gate *source =
        (const struct cosmos_idt_gate *)(uintptr_t)s_managed_idtr.address;
    for (uint32_t i = 0; i < 256u; ++i)
        table[i] = source[i];
    cosmos_set_idt_gate(&table[COSMOS_SMP_TEST_VECTOR],
                        (uintptr_t)cosmos_smp_ipi_handler, selector);
    table[COSMOS_SMP_SOFT_VECTOR] = s_ap_test_idt[index][COSMOS_SMP_SOFT_VECTOR];
}

/* Called from a running worker. A migration between CPUID and SIDT
 * could mix observations, so mask local interrupts only for this sample.
 * Complete the comparisons before restoring IF. SIDT can write its
 * ten bytes below RSP on older builds that allow the SysV red zone.
 * A timer interrupt there can overwrite a live, unchecked snapshot. */
uint32_t __cosmos_smp_sample_worker(void)
{
    struct cosmos_ipi_idtr live;
    uint64_t flags;
    __asm__ volatile("leaq -128(%%rsp), %%rsp; pushfq; popq %0; "
                     "leaq 128(%%rsp), %%rsp; cli" : "=r"(flags) :: "memory");
    const uint32_t logical = __cosmos_smp_current_logical_cpu_id();
    __asm__ volatile("sidt %0" : "=m"(live) :: "memory");
    const uint32_t count = __cosmos_smp_discovered_count();
    uint32_t result = UINT32_MAX;
    if (logical < count && count <= COSMOS_SMP_MAX_CPUS &&
        live.limit == sizeof(s_scheduler_idt[0]) - 1u && live.address)
    {
        if (logical == 0u)
        {
            if (count == 1u || live.address == s_managed_idtr.address)
                result = 0u;
        }
        else
        {
            uint32_t index = logical <= s_bsp_index ? logical - 1u : logical;
            if (index < count && live.address == (uintptr_t)s_scheduler_idt[index] &&
                __atomic_load_n(&s_managed_arrived_cpu[logical], __ATOMIC_ACQUIRE))
                result = logical;
        }
    }
    /* Require the final result in a register before STI, even with LTO. */
    if (flags & (1ULL << 9))
        __asm__ volatile("sti" : "+r"(result) :: "memory");
    return result;
}

uint32_t __cosmos_smp_boot_idt_matches(uint32_t index)
{
    if (index >= COSMOS_SMP_MAX_CPUS || index >= __cosmos_smp_discovered_count() ||
        index == s_bsp_index || !__atomic_load_n(&s_irq_snapshot[index], __ATOMIC_ACQUIRE))
        return 0u;
    return s_irq_idtr_base[index] == (uintptr_t)s_ap_test_idt[index] &&
           s_irq_idtr_limit[index] == sizeof(s_ap_test_idt[index]) - 1u;
}

void __cosmos_smp_service_managed(uint32_t logical)
{
    if (!logical || logical >= COSMOS_SMP_MAX_CPUS ||
        !__atomic_load_n(&s_managed_arrived_cpu[logical], __ATOMIC_ACQUIRE))
        return;
    /* Invert the logical numbering that puts the BSP first. */
    uint32_t index = logical <= s_bsp_index ? logical - 1u : logical;
    if (index >= __cosmos_smp_discovered_count()) return;
    if (__atomic_load_n(&s_ipi_enable_requested, __ATOMIC_ACQUIRE) &&
        !__atomic_load_n(&s_ipi_ready[index], __ATOMIC_RELAXED))
    {
        uint32_t backend = __atomic_load_n(&s_ipi_backend, __ATOMIC_ACQUIRE);
        if (((backend == 1u && cosmos_x2apic_active()) ||
             (backend == 2u && cosmos_xapic_active())) &&
            cosmos_current_apic_id() == s_cpus[index].lapic_id)
            __atomic_store_n(&s_ipi_ready[index], 1u, __ATOMIC_RELEASE);
    }
    if (cosmos_mailbox_free(index) ||
        cosmos_current_apic_id() != s_cpus[index].lapic_id) return;

    /* F2 can explicitly request a nested breakpoint. Keep the managed
     * debugger gate intact outside this CPU-local diagnostic. */
    if (__atomic_load_n(&s_mailbox_kind[index], __ATOMIC_RELAXED) == 2u)
    {
        struct cosmos_idt_gate *bp = &s_scheduler_idt[index][COSMOS_SMP_BP_VECTOR104];
        struct cosmos_idt_gate saved = *bp;
        *bp = s_ap_test_idt[index][COSMOS_SMP_BP_VECTOR104];
        __asm__ volatile("" ::: "memory");
        cosmos_service_mailbox(index);
        *bp = saved;
        __asm__ volatile("" ::: "memory");
        return;
    }
    cosmos_service_mailbox(index);
}
#endif

static void cosmos_smp_ap_entry(struct limine_smp_cpu *cpu)
{
    uint32_t index = (uint32_t)cpu->extra_argument;
    if (index >= COSMOS_SMP_MAX_CPUS)
        for (;;) { cosmos_pause(); }

    _native_enable_simd();
    __cosmos_ap_tss_install100(index);
    /* Cosmos native AP bootstrap: provisional per-AP fault-catching IDT.
     * IF stays disabled. No TSS/IST, managed AP or external IRQs. */
#if defined(__x86_64__)
    cosmos_arm_ap_software_interrupt(index);
#endif
    cosmos_capture_interrupt_prerequisites(index);
    cosmos_capture_ap_descriptors99(index);
    __atomic_store_n(&s_cpus[index].observed_lapic_id,
                     cosmos_current_apic_id(), __ATOMIC_RELEASE);
    __atomic_store_n(&s_cpus[index].started, 1u, __ATOMIC_RELEASE);
    __atomic_add_fetch(&s_online, 1u, __ATOMIC_ACQ_REL);

    for (;;)
    {
        uint32_t gs_ready = __cosmos_runtime_install_ap_gs(index);
#if defined(__x86_64__)
        void (*entry)(uint32_t, uintptr_t, uintptr_t) =
            __atomic_load_n(&s_managed_entry, __ATOMIC_ACQUIRE);
        if (entry && gs_ready)
        {
            const uint32_t logical = __cosmos_smp_current_logical_cpu_id();
            const uint32_t count = __cosmos_smp_discovered_count();
            /* Verify the CPU-local identity and its published native thread
             * context before indexing the AP stack array or changing IDT.
             * This is necessary, not sufficient, for safe NativeAOT entry. */
            if (logical != 0u && logical < count && logical < COSMOS_SMP_MAX_CPUS &&
                __cosmos_runtime_ap_handoff_preflight(index) == 1u &&
                __cosmos_runtime_ap_prepare_thread_context109(index) == 1u &&
                __cosmos_runtime_ap_handoff_status(logical) == 1u &&
                __cosmos_runtime_ap_thread_context_state109(logical) == 1u)
            {
                uint16_t selector;
                __asm__ volatile("cli; movw %%cs, %0" : "=r"(selector) :: "memory");
                cosmos_prepare_scheduler_idt(index, selector);
                struct cosmos_ipi_idtr local = {
                    s_managed_idtr.limit, (uintptr_t)s_scheduler_idt[index]
                };
                __asm__ volatile("lidt %0" :: "m"(local) : "memory");
                cosmos_enter_managed_ap(entry, logical,
                    (uintptr_t)s_managed_ap_stack[logical - 1u], COSMOS_AP_STACK_SIZE);
            }
        }
#else
        (void)gs_ready;
#endif
        (void)__cosmos_runtime_ap_handoff_preflight(index);
        (void)__cosmos_runtime_ap_prepare_thread_context109(index);
#if defined(__x86_64__)
        /* Only an explicit in-kernel test requests AP interrupt activation. */
        if (__atomic_load_n(&s_ipi_enable_requested, __ATOMIC_ACQUIRE) != 0u
            && __atomic_load_n(&s_ipi_ready[index], __ATOMIC_RELAXED) == 0u)
            cosmos_arm_ap_ipi(index);
        if (__atomic_load_n(&s_softirq_enable_requested, __ATOMIC_ACQUIRE) != 0u
            && __atomic_load_n(&s_softirq_ready[index], __ATOMIC_RELAXED) == 0u)
            cosmos_arm_ap_software_interrupt(index);
#endif
        /* Park only BETWEEN native jobs. A running job finishes and publishes
         * finished_epoch before acknowledging this stop request. Neither GC
         * nor managed code is executed on these native worker stacks. */
        uint64_t park_epoch = __atomic_load_n(&s_park_requested, __ATOMIC_ACQUIRE);
        if (park_epoch != 0u)
        {
            uint64_t prior_job = __atomic_load_n(&s_mailbox_epoch[index], __ATOMIC_ACQUIRE);
            uint64_t finished_job = __atomic_load_n(&s_cpus[index].finished_epoch, __ATOMIC_ACQUIRE);
            if (prior_job == finished_job)
            {
                uint32_t park110 = __cosmos_runtime_ap_park_enter110(index, park_epoch);
                __atomic_store_n(&s_park_arrived[index], park_epoch, __ATOMIC_RELEASE);
                while (__atomic_load_n(&s_park_requested, __ATOMIC_ACQUIRE) == park_epoch)
                    cosmos_pause();
                if (park110 != 0u)
                {
                (void)__cosmos_runtime_ap_park_exit110(index, park_epoch);
                }
                continue;
            }
        }
        cosmos_service_mailbox(index);
        cosmos_pause();
    }
}

void __cosmos_smp_start(void)
{
    if (__atomic_exchange_n(&s_started, 1u, __ATOMIC_ACQ_REL) != 0)
        return;

    /* The bootstrap CPU always counts as online. */
    __atomic_store_n(&s_online, 1u, __ATOMIC_RELEASE);
    __atomic_store_n(&s_discovered, 1u, __ATOMIC_RELEASE);

#if defined(__x86_64__)
    struct limine_smp_response *response = __get_limine_smp_response();
    if (response == 0 || response->cpus == 0 || response->cpu_count == 0)
        return;

    uint32_t count = response->cpu_count > COSMOS_SMP_MAX_CPUS
        ? COSMOS_SMP_MAX_CPUS : (uint32_t)response->cpu_count;
    __atomic_store_n(&s_discovered, count, __ATOMIC_RELEASE);

    /* Publish all metadata before starting the first AP: APs can run as
       soon as the goto_address pointer is set by the boot CPU. */
    for (uint32_t i = 0; i < count; i++)
    {
        struct limine_smp_cpu *cpu = response->cpus[i];
        if (cpu == 0) continue;
        s_cpus[i].processor_id = cpu->processor_id;
        s_cpus[i].lapic_id = cpu->lapic_id;
        if (cpu->lapic_id == response->bsp_lapic_id)
        {
            s_bsp_index = i;
            s_cpus[i].observed_lapic_id = cosmos_current_apic_id();
            cosmos_capture_interrupt_prerequisites(i);
            __atomic_store_n(&s_cpus[i].started, 1u, __ATOMIC_RELEASE);
        }
    }

    for (uint32_t i = 0; i < count; i++)
    {
        struct limine_smp_cpu *cpu = response->cpus[i];
        if (cpu == 0 || cpu->lapic_id == response->bsp_lapic_id)
            continue;
        cpu->extra_argument = i;
        __atomic_store_n(&cpu->goto_address, cosmos_smp_ap_entry, __ATOMIC_RELEASE);
    }
#endif
}

uint32_t __cosmos_smp_discovered_count(void)
{
    return __atomic_load_n(&s_discovered, __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_online_count(void)
{
    return __atomic_load_n(&s_online, __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_cpu_started(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_cpus[index].started, __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_cpu_processor_id(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return UINT32_MAX;
    return s_cpus[index].processor_id;
}
uint32_t __cosmos_smp_cpu_apic_id(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return UINT32_MAX;
    return s_cpus[index].lapic_id;
}
/* The BSP is not one of the AP workers. 0 is reserved for invalid epochs. */
uint32_t __cosmos_smp_discovered_count(void);
uint32_t __cosmos_smp_cpu_started(uint32_t index);

/* A single producer at a time; protects global epoch allocation and a
 * multi-CPU broadcast against concurrent targeted submissions. */
static void cosmos_lock_issue(void)
{
    while (__atomic_exchange_n(&s_issue_gate, 1u, __ATOMIC_ACQUIRE) != 0)
        cosmos_pause();
}

static void cosmos_unlock_issue(void)
{
    __atomic_store_n(&s_issue_gate, 0u, __ATOMIC_RELEASE);
}

static int cosmos_mailbox_free(uint32_t index)
{
    uint64_t requested = __atomic_load_n(&s_mailbox_epoch[index], __ATOMIC_ACQUIRE);
    uint64_t finished = __atomic_load_n(&s_cpus[index].finished_epoch, __ATOMIC_ACQUIRE);
    return requested == finished;
}

/* Returns zero rather than silently losing an unfinished request. */
uint64_t __cosmos_smp_begin_targeted_probe(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count() || index == s_bsp_index
        || __cosmos_smp_cpu_started(index) == 0)
        return 0;
    cosmos_lock_issue();
    if (!cosmos_mailbox_free(index))
    {
        cosmos_unlock_issue();
        return 0;
    }
    uint64_t epoch = __atomic_add_fetch(&s_issued_epoch, 1u, __ATOMIC_ACQ_REL);
    __atomic_store_n(&s_mailbox_kind[index], 0u, __ATOMIC_RELAXED);
    __atomic_store_n(&s_mailbox_epoch[index], epoch, __ATOMIC_RELEASE);
    cosmos_unlock_issue();
    return epoch;
}

/* All-or-none broadcast: do not overwrite any AP's unfinished job. */
uint64_t __cosmos_smp_begin_probe(void)
{
    uint32_t count = __cosmos_smp_discovered_count();
    cosmos_lock_issue();
    uint32_t targets = 0;
    for (uint32_t i = 0; i < count; i++)
    {
        if (i == s_bsp_index || __cosmos_smp_cpu_started(i) == 0) continue;
        if (!cosmos_mailbox_free(i))
        {
            cosmos_unlock_issue();
            return 0;
        }
        targets++;
    }
    if (targets == 0)
    {
        cosmos_unlock_issue();
        return 0;
    }
    uint64_t epoch = __atomic_add_fetch(&s_issued_epoch, 1u, __ATOMIC_ACQ_REL);
    for (uint32_t i = 0; i < count; i++)
    {
        if (i != s_bsp_index && __cosmos_smp_cpu_started(i) != 0)
        {
            __atomic_store_n(&s_mailbox_kind[i], 0u, __ATOMIC_RELAXED);
            __atomic_store_n(&s_mailbox_epoch[i], epoch, __ATOMIC_RELEASE);
        }
    }
    cosmos_unlock_issue();
    return epoch;
}

uint64_t __cosmos_smp_pending_epoch(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_mailbox_epoch[index], __ATOMIC_ACQUIRE);
}

uint32_t __cosmos_smp_cpu_observed_apic_id(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return UINT32_MAX;
    return __atomic_load_n(&s_cpus[index].observed_lapic_id, __ATOMIC_ACQUIRE);
}

/* Scheduler CPU 0 is always the BSP, independently of Limine order.
 * Hardware APIC identity is read on the executing CPU. Unknown identities
 * fail closed; they must never alias CPU zero's managed thread state. */
uint32_t __cosmos_smp_current_logical_cpu_id(void)
{
    if (__atomic_load_n(&s_discovered, __ATOMIC_ACQUIRE) == 0u)
    {
        return 0u; /* Early BSP initialization, before SMP discovery. */
    }
    uint32_t count = __cosmos_smp_discovered_count();
    if (count == 1u) return 0u;
    uint32_t apic = cosmos_current_apic_id();
    for (uint32_t i = 0u; i < count; ++i)
    {
        if (s_cpus[i].lapic_id == apic)
        {
            if (i == s_bsp_index) return 0u;
            return i < s_bsp_index ? i + 1u : i;
        }
    }
    return UINT32_MAX;
}

uint32_t __cosmos_smp_bsp_index(void)
{
    return s_bsp_index;
}

uint64_t __cosmos_smp_expected_digest(uint32_t index, uint64_t epoch)
{
    if (index >= __cosmos_smp_discovered_count() || epoch == 0) return 0;
    return cosmos_work(s_cpus[index].processor_id, epoch);
}

uint64_t __cosmos_smp_completed_jobs(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_completed_jobs[index], __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_cpu_completed(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_cpus[index].finished_epoch, __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_cpu_digest(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_cpus[index].digest, __ATOMIC_ACQUIRE);
}

/* Shared-memory synchronization proof: dispatch one atomic increment job to
 * every started AP. Must refuse to run if any AP still has pending work.
 * The issuing lock covers reset and publication, so a concurrent producer
 * cannot mix normal digest jobs with this test. No unmanaged heap is used. */
uint64_t __cosmos_smp_begin_atomic_probe(void)
{
    uint32_t count = __cosmos_smp_discovered_count();
    cosmos_lock_issue();
    uint32_t targets = 0;
    for (uint32_t i = 0; i < count; i++)
    {
        if (i == s_bsp_index || __cosmos_smp_cpu_started(i) == 0) continue;
        if (!cosmos_mailbox_free(i))
        {
            cosmos_unlock_issue();
            return 0;
        }
        targets++;
    }
    if (targets == 0)
    {
        cosmos_unlock_issue();
        return 0;
    }
    __atomic_store_n(&s_atomic_total, 0u, __ATOMIC_RELAXED);
    for (uint32_t i = 0; i < count; i++)
        __atomic_store_n(&s_atomic_done[i], 0u, __ATOMIC_RELAXED);
    uint64_t epoch = __atomic_add_fetch(&s_issued_epoch, 1u, __ATOMIC_ACQ_REL);
    __atomic_store_n(&s_atomic_epoch, epoch, __ATOMIC_RELEASE);
    for (uint32_t i = 0; i < count; i++)
    {
        if (i == s_bsp_index || __cosmos_smp_cpu_started(i) == 0) continue;
        __atomic_store_n(&s_mailbox_kind[i], 1u, __ATOMIC_RELAXED);
        __atomic_store_n(&s_mailbox_epoch[i], epoch, __ATOMIC_RELEASE);
    }
    cosmos_unlock_issue();
    return epoch;
}

uint64_t __cosmos_smp_atomic_total(void)
{
    return __atomic_load_n(&s_atomic_total, __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_atomic_done(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_atomic_done[index], __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_atomic_iterations(void)
{
    return COSMOS_SMP_ATOMIC_ITERATIONS;
}

/* Read-only per-core interrupt capability snapshots. These functions NEVER
 * enable interrupts, install an IDT, change APIC state or send IPIs. */
uint32_t __cosmos_smp_irq_snapshot(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_irq_snapshot[index], __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_irq_features(uint32_t index)
{
    if (__cosmos_smp_irq_snapshot(index) == 0) return 0;
    return __atomic_load_n(&s_irq_features[index], __ATOMIC_RELAXED);
}
uint64_t __cosmos_smp_irq_idtr_base(uint32_t index)
{
    if (__cosmos_smp_irq_snapshot(index) == 0) return 0;
    return __atomic_load_n(&s_irq_idtr_base[index], __ATOMIC_RELAXED);
}
uint32_t __cosmos_smp_irq_idtr_limit(uint32_t index)
{
    if (__cosmos_smp_irq_snapshot(index) == 0) return 0;
    return __atomic_load_n(&s_irq_idtr_limit[index], __ATOMIC_RELAXED);
}
uint32_t __cosmos_smp_irq_if_enabled(uint32_t index)
{
    if (__cosmos_smp_irq_snapshot(index) == 0) return 0;
    return __atomic_load_n(&s_irq_if_enabled[index], __ATOMIC_RELAXED);
}

/* AP-local software interrupt test. No external IRQ delivery is enabled,
 * and the BSP never modifies the APIC operating mode. */
void __cosmos_smp_softirq_request_enable(void)
{
    __atomic_store_n(&s_softirq_enable_requested, 1u, __ATOMIC_RELEASE);
}
uint32_t __cosmos_smp_softirq_cpu_ready(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_softirq_ready[index], __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_softirq_received(void)
{
    return __atomic_load_n(&s_softirq_received, __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_softirq_send(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count() || index == s_bsp_index
        || __cosmos_smp_cpu_started(index) == 0u
        || __cosmos_smp_softirq_cpu_ready(index) == 0u)
        return 0u;
    cosmos_lock_issue();
    if (!cosmos_mailbox_free(index))
    {
        cosmos_unlock_issue();
        return 0u;
    }
    uint64_t epoch = __atomic_add_fetch(&s_issued_epoch, 1u, __ATOMIC_ACQ_REL);
    __atomic_store_n(&s_mailbox_kind[index], 2u, __ATOMIC_RELAXED);
    __atomic_store_n(&s_mailbox_epoch[index], epoch, __ATOMIC_RELEASE);
    cosmos_unlock_issue();
    return epoch;
}

/* Experimental x2APIC IPI test interface. No startup-time activation.
 * The shell must request it explicitly and verify AP readiness first.
 * A permanently outstanding IPI prevents the next send: no implicit reset
 * may hide a missing interrupt. These calls execute on the BSP only. */
void __cosmos_smp_ipi_request_enable(void)
{
#if defined(__x86_64__)
    uint32_t backend = cosmos_ipi_choose_backend();
    if (backend == 0u) return;
    __atomic_store_n(&s_ipi_backend, backend, __ATOMIC_RELEASE);
    __atomic_store_n(&s_ipi_enable_requested, 1u, __ATOMIC_RELEASE);
#endif
}
uint32_t __cosmos_smp_ipi_supported(void)
{
#if defined(__x86_64__)
    return cosmos_ipi_choose_backend();
#else
    return 0u;
#endif
}
uint32_t __cosmos_smp_ipi_cpu_ready(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_ipi_ready[index], __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_ipi_received(void)
{
    return __atomic_load_n(&s_ipi_received, __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_ipi_last_apic_id(void)
{
    return __atomic_load_n(&s_ipi_last_apic_id, __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_ipi_send(uint32_t index)
{
#if defined(__x86_64__)
    if (index >= __cosmos_smp_discovered_count() || index == s_bsp_index
        || __cosmos_smp_ipi_cpu_ready(index) == 0u
        || __atomic_load_n(&s_ipi_backend, __ATOMIC_ACQUIRE) == 0u)
        return 0;
    cosmos_lock_issue();
    uint64_t received = __atomic_load_n(&s_ipi_received, __ATOMIC_ACQUIRE);
    if (__atomic_load_n(&s_ipi_pending_expected, __ATOMIC_ACQUIRE) > received)
    {
        cosmos_unlock_issue();
        return 0;
    }
    uint64_t expected = received + 1u;
    __atomic_store_n(&s_ipi_last_apic_id, UINT32_MAX, __ATOMIC_RELAXED);
    __atomic_store_n(&s_ipi_pending_expected, expected, __ATOMIC_RELEASE);
    /* One fixed delivery to one specific AP, never INIT/SIPI or a mode change. */
    if (__atomic_load_n(&s_ipi_backend, __ATOMIC_ACQUIRE) == 1u)
    {
        cosmos_write_msr(0x830u, ((uint64_t)s_cpus[index].lapic_id << 32)
                        | COSMOS_SMP_TEST_VECTOR);
    }
    else
    {
        /* Legacy xAPIC destination ID occupies ICR-high bits 31:24. */
        uint32_t dest = s_cpus[index].lapic_id;
        if (dest > 255u)
        {
            __atomic_store_n(&s_ipi_pending_expected, received, __ATOMIC_RELEASE);
            cosmos_unlock_issue();
            return 0u;
        }
        /* Avoid colliding with an outstanding LAPIC command. */
        uint32_t tries = 1000000u;
        while (tries != 0u && (cosmos_xapic_read(0x300u) & (1u << 12)) != 0u)
        {
            --tries;
            __asm__ __volatile__("pause");
        }
        /* Always inspect hardware state after the bounded wait. A postfix
         * decrement in the loop condition could wrap an unsigned counter to
         * UINT32_MAX and mistakenly allow an IPI while ICR remained busy. */
        if ((cosmos_xapic_read(0x300u) & (1u << 12)) != 0u)
        {
            __atomic_store_n(&s_ipi_pending_expected, received, __ATOMIC_RELEASE);
            cosmos_unlock_issue();
            return 0u;
        }
        cosmos_xapic_write(0x310u, dest << 24);
        cosmos_xapic_write(0x300u, COSMOS_SMP_TEST_VECTOR);
    }
    cosmos_unlock_issue();
    return expected;
#else
    (void)index;
    return 0;
#endif
}

/* Read-only counters: no APIC register writes, memory allocations or interrupts.
 * The managed diagnostic shell uses these to verify the intended destination,
 * rather than assuming a global receive count proves a targeted delivery. */
uint64_t __cosmos_smp_ipi_received_for_apic(uint32_t apic_id)
{
    if (apic_id >= COSMOS_SMP_TRACKED_APIC_IDS) return 0u;
    return __atomic_load_n(&s_ipi_received_by_apic[apic_id], __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_ipi_spurious_received(void)
{
    return __atomic_load_n(&s_ipi_spurious_received, __ATOMIC_ACQUIRE);
}

/* BSP-controlled native AP rendezvous. Refuse concurrent probes, a busy
 * mailbox, or a previous stop request rather than lose a synchronization. */
uint64_t __cosmos_smp_park_begin(void)
{
    if (__atomic_exchange_n(&s_park_gate, 1u, __ATOMIC_ACQUIRE) != 0u)
        return 0u;
    uint32_t count = __cosmos_smp_discovered_count();
    if (count < 2u || __cosmos_smp_online_count() != count
        || __atomic_load_n(&s_park_requested, __ATOMIC_ACQUIRE) != 0u)
    {
        __atomic_store_n(&s_park_gate, 0u, __ATOMIC_RELEASE);
        return 0u;
    }
    /* Hold the mailbox issue gate while publishing the park request.
     * No new workload may be issued after the all-idle inspection. */
    cosmos_lock_issue();
    for (uint32_t i = 0u; i < count; i++)
    {
        if (i == s_bsp_index) continue;
        if (__cosmos_smp_cpu_started(i) == 0u || !cosmos_mailbox_free(i))
        {
            cosmos_unlock_issue();
            __atomic_store_n(&s_park_gate, 0u, __ATOMIC_RELEASE);
            return 0u;
        }
    }
    uint64_t epoch = __atomic_add_fetch(&s_park_serial, 1u, __ATOMIC_ACQ_REL);
    if (epoch == 0u)
    {
        cosmos_unlock_issue();
        __atomic_store_n(&s_park_gate, 0u, __ATOMIC_RELEASE);
        return 0u;
    }
    __atomic_store_n(&s_park_requested, epoch, __ATOMIC_RELEASE);
    /* Do not release the producer gate until the APs are unparked. */
    return epoch;
}

uint64_t __cosmos_smp_park_arrived(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_park_arrived[index], __ATOMIC_ACQUIRE);
}

uint32_t __cosmos_smp_park_end(uint64_t epoch)
{
    if (epoch == 0u || __atomic_load_n(&s_park_requested, __ATOMIC_ACQUIRE) != epoch)
        return 0u;
    __atomic_store_n(&s_park_requested, 0u, __ATOMIC_RELEASE);
    cosmos_unlock_issue();
    __atomic_store_n(&s_park_gate, 0u, __ATOMIC_RELEASE);
    return 1u;
}

uint64_t __cosmos_smp_park_current(void)
{
    return __atomic_load_n(&s_park_requested, __ATOMIC_ACQUIRE);
}


/* The caller schedules a native heap experiment on each online AP. This
 * function is diagnostic-only: it does not invoke or replace the managed GC. */
uint64_t __cosmos_smp_heap_begin_probe(void)
{
    uint32_t count = __cosmos_smp_discovered_count();
    cosmos_lock_issue();
    uint32_t targets = 0u;
    for (uint32_t i = 0u; i < count; i++)
    {
        if (i == s_bsp_index || __cosmos_smp_cpu_started(i) == 0u) continue;
        if (!cosmos_mailbox_free(i))
        {
            cosmos_unlock_issue();
            return 0u;
        }
        targets++;
    }
    if (targets == 0u)
    {
        cosmos_unlock_issue();
        return 0u;
    }
    uint64_t epoch = __atomic_add_fetch(&s_issued_epoch, 1u, __ATOMIC_ACQ_REL);
    if (epoch == 0u)
    {
        cosmos_unlock_issue();
        return 0u;
    }
    for (uint32_t i = 0u; i < count; i++)
    {
        if (i != s_bsp_index && __cosmos_smp_cpu_started(i) != 0u)
        {
            __atomic_store_n(&s_ap_heap_probe_pass[i], 0u, __ATOMIC_RELAXED);
            __atomic_store_n(&s_mailbox_kind[i], 3u, __ATOMIC_RELAXED);
            __atomic_store_n(&s_mailbox_epoch[i], epoch, __ATOMIC_RELEASE);
        }
    }
    cosmos_unlock_issue();
    return epoch;
}
uint32_t __cosmos_smp_heap_probe_pass(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_ap_heap_probe_pass[index], __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_heap_collections(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_ap_heap_collections[index], __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_heap_allocations(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_ap_heap_allocations[index], __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_heap_reclamations(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_ap_heap_reclamations[index], __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_heap_live(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0u;
    return __atomic_load_n(&s_ap_heap_live[index], __ATOMIC_ACQUIRE);
}
