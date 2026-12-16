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
 * Managed APs use their scheduler IDT for normal interrupt delivery. */
static uint32_t s_irq_snapshot[COSMOS_SMP_MAX_CPUS];
static uint32_t s_irq_features[COSMOS_SMP_MAX_CPUS];
static uint64_t s_irq_idtr_base[COSMOS_SMP_MAX_CPUS];
static uint32_t s_irq_idtr_limit[COSMOS_SMP_MAX_CPUS];
static uint32_t s_irq_if_enabled[COSMOS_SMP_MAX_CPUS];

/* Scheduler-owned interprocessor interrupt delivery. Native-only
 * fallback diagnostics have a separate opt-in request flag. */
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
    /* Only the armed receiver may touch the temporary shared root.
     * EAX contains its hardware APIC ID. Preserve the interrupted context
     * without calling C or using the interrupted thread's SIMD state. */
    "vm122_dispatch:\n"
    "cmp $255,%eax; ja 39f; mov %eax,%edx; shl $6,%rdx\n"
    "push %rcx; leaq vm122_slots(%rip),%rcx; cmpl $1,(%rcx,%rdx); pop %rcx; jne 39f\n"
    "cld; push %rbx; push %rcx; push %rdi; push %rsi; push %r8; push %r9; push %r10; push %r11\n"
    "mov %rsp,%rbx; and $-16,%rsp; mov %eax,%edi; call vm122_receive; mov %rbx,%rsp\n"
    "pop %r11; pop %r10; pop %r9; pop %r8; pop %rsi; pop %rdi; pop %rcx; pop %rbx\n"
    "39: ret\n"
    "vm121_receive:\n"
    "cmpl $1, vm121_phase(%rip); jne 29f\n"
    "push %rax; push %rcx; push %rdx; push %r8\n"
    "mov %eax,%r8d; mov $1,%eax; mov $2,%edx\n"
    "lock cmpxchgl %edx,vm121_phase(%rip); jne 28f\n"
    "cmp vm121_dest(%rip),%r8d; jne 27f\n"
    "mov %cr4,%rax; test $0x21000,%eax; jnz 27f\n"
    "mov %cr3,%r8; cmp vm121_old(%rip),%r8; jne 27f\n"
    "mov vm121_root(%rip),%rax; mov %rax,%cr3\n"
    "movabs $0x400000000000,%rdx; cmpq $0x1211,(%rdx); jne 26f\n"
    "movl $3,vm121_phase(%rip); mov $2000000,%ecx\n"
    "21: cmpl $4,vm121_phase(%rip); je 22f; pause; dec %ecx; jnz 21b; jmp 26f\n"
    "22: invlpg (%rdx); cmpq $0x1212,(%rdx); jne 26f\n"
    "mov $5,%ecx; jmp 25f\n"
    "26: mov $6,%ecx\n"
    "25: mov %r8,%cr3; mov %cr3,%rax; cmp %r8,%rax; jne 24f\n"
    "mov %ecx,vm121_phase(%rip); jmp 28f\n"
    "27: movl $6,vm121_phase(%rip)\n"
    "28: pop %r8; pop %rdx; pop %rcx; pop %rax\n"
    "29: ret\n"
    "24: cli; hlt; jmp 24b\n"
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
    "call vm121_receive\n"
    "movl %eax, s_ipi_last_apic_id(%rip)\n"
    "cmpl $255, %eax\n"
    "ja 4f\n"
    "leaq s_ipi_received_by_apic(%rip), %rdx\n"
    "lock incq (%rdx,%rax,8)\n"
    "4:\n"
    "lock incq s_ipi_received(%rip)\n"
    "call vm122_dispatch\n"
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
    "call vm121_receive\n"
    "movl %eax, s_ipi_last_apic_id(%rip)\n"
    "cmpl $255, %eax\n"
    "ja 4f\n"
    "leaq s_ipi_received_by_apic(%rip), %rdx\n"
    "lock incq (%rdx,%rax,8)\n"
    "4:\n"
    "lock incq s_ipi_received(%rip)\n"
    "call vm122_dispatch\n"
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

/* BSP selects the existing hardware mode before publishing the managed entry.
 * Never activate the early native-only IDT as part of scheduler startup. */
static unsigned s_kernel_ipi_owner;
static unsigned s_kernel_ipi_tick[COSMOS_SMP_MAX_CPUS];
static unsigned s_kernel_ipi_report[COSMOS_SMP_MAX_CPUS];
static uint64_t cosmos_send_targeted(uint32_t index,int bounded);
static void cosmos_kernel_ipi_local(unsigned index);

static void cosmos_kernel_ipi_begin(unsigned count)
{
    unsigned backend=cosmos_ipi_choose_backend();
    for(unsigned i=0;i<count;i++){
        __atomic_store_n(&s_ipi_ready[i],0,__ATOMIC_RELEASE);
        __atomic_store_n(&s_kernel_ipi_tick[i],0,__ATOMIC_RELEASE);
        __atomic_store_n(&s_kernel_ipi_report[i],backend?2u:3u,__ATOMIC_RELEASE);
    }
    __atomic_store_n(&s_ipi_backend,backend,__ATOMIC_RELEASE);
    __atomic_store_n(&s_kernel_ipi_owner,1,__ATOMIC_RELEASE);
}

/* Delivery checks use one shared wait budget. Never prevent scheduler
 * startup if local timer service starts later or a destination fails. */
#define IPI124_LIMIT 2000000u
static void cosmos_kernel_ipi_verify(unsigned count)
{
    if(!__atomic_load_n(&s_ipi_backend,__ATOMIC_ACQUIRE)) return;
    unsigned budget=IPI124_LIMIT;
    for(unsigned i=0;i<count;i++){
        if(i==s_bsp_index) continue;
        unsigned id=s_cpus[i].lapic_id;
        if(id>=COSMOS_SMP_TRACKED_APIC_IDS){
            __atomic_store_n(&s_kernel_ipi_report[i],4,__ATOMIC_RELEASE);
            continue;
        }
        while(budget && !__atomic_load_n(&s_kernel_ipi_tick[i],__ATOMIC_ACQUIRE)){
            --budget;
            cosmos_pause();
        }
        if(!budget) break;
        if(!__atomic_load_n(&s_ipi_ready[i],__ATOMIC_ACQUIRE)){
            __atomic_store_n(&s_kernel_ipi_report[i],5,__ATOMIC_RELEASE);
            continue;
        }
        uint64_t before=__atomic_load_n(&s_ipi_received_by_apic[id],__ATOMIC_ACQUIRE);
        uint64_t expected=cosmos_send_targeted(i,1);
        if(!expected){
            __atomic_store_n(&s_kernel_ipi_report[i],6,__ATOMIC_RELEASE);
            break;
        }
        while(budget && __atomic_load_n(&s_ipi_received,__ATOMIC_ACQUIRE)<expected){
            --budget;
            cosmos_pause();
        }
        unsigned passed=__atomic_load_n(&s_ipi_received,__ATOMIC_ACQUIRE)==expected &&
            __atomic_load_n(&s_ipi_received_by_apic[id],__ATOMIC_ACQUIRE)==before+1 &&
            __atomic_load_n(&s_ipi_last_apic_id,__ATOMIC_ACQUIRE)==id;
        __atomic_store_n(&s_kernel_ipi_report[i],passed?1u:7u,__ATOMIC_RELEASE);
        if(!passed) break;
    }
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
    unsigned index=logical<=s_bsp_index?logical-1:logical;
    cosmos_kernel_ipi_local(index);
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
    cosmos_kernel_ipi_begin(count);
    __atomic_store_n(&s_managed_entry, entry, __ATOMIC_RELEASE);
    const uint32_t expected = count - 1u;
    for (uint32_t attempt = 0; attempt < 100000000u; ++attempt)
    {
        if (__atomic_load_n(&s_managed_arrived, __ATOMIC_ACQUIRE) == expected)
        {
            __atomic_store_n(&s_managed_release, 1u, __ATOMIC_RELEASE);
            cosmos_kernel_ipi_verify(count);
            return 1u;
        }
        cosmos_pause();
    }
    /* A timeout must not leave a stale callback armed. An AP which has
     * already entered cannot safely be recalled; the managed entry remains
     * experimental and should not be invoked by the recovery boot path. */
    __atomic_store_n(&s_managed_entry, 0, __ATOMIC_RELEASE);
    /* Permit the native-only fallback only if no AP crossed the barrier. */
    if(!__atomic_load_n(&s_managed_arrived,__ATOMIC_ACQUIRE))
        __atomic_store_n(&s_kernel_ipi_owner,0,__ATOMIC_RELEASE);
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

/* Called on the destination itself with its scheduler IDT installed.
 * Check the actual gate and ID, including sparse firmware APIC IDs. */
static void cosmos_kernel_ipi_local(unsigned index)
{
    unsigned backend=__atomic_load_n(&s_ipi_backend,__ATOMIC_ACQUIRE);
    struct cosmos_ipi_idtr live;
    __asm__ volatile("sidt %0":"=m"(live)::"memory");
    if(index>=COSMOS_SMP_MAX_CPUS || index==s_bsp_index ||
       live.address!=(uintptr_t)s_scheduler_idt[index] ||
       live.limit!=sizeof(s_scheduler_idt[index])-1 ||
       cosmos_current_apic_id()!=s_cpus[index].lapic_id) return;
    const struct cosmos_idt_gate *gate=&s_scheduler_idt[index][COSMOS_SMP_TEST_VECTOR];
    uintptr_t handler=gate->offset_low | ((uintptr_t)gate->offset_middle<<16) |
                      ((uintptr_t)gate->offset_high<<32);
    for(unsigned other=0;other<__cosmos_smp_discovered_count();other++){
        if(other!=index && s_cpus[other].lapic_id==s_cpus[index].lapic_id) return;
    }
    if(handler!=(uintptr_t)cosmos_smp_ipi_handler || gate->type_attributes!=0x8e ||
       !gate->selector || (gate->selector&7) || gate->ist || gate->zero) return;
    if(backend==1){
        if(!cosmos_x2apic_active()) return;
    }else if(backend==2){
        uintptr_t mapped=0;
        if(!cosmos_xapic_resolve_mmio(&mapped) || mapped!=s_xapic_mmio_base) return;
    }else return;
    __atomic_store_n(&s_ipi_ready[index],1,__ATOMIC_RELEASE);
}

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
    if(!__atomic_load_n(&s_kernel_ipi_tick[index],__ATOMIC_RELAXED)){
        /* Recheck after the local timer starts. Late arrivals remain usable
         * without rewriting the recorded boot delivery result. */
        __atomic_store_n(&s_ipi_ready[index],0,__ATOMIC_RELEASE);
        cosmos_kernel_ipi_local(index);
        __atomic_store_n(&s_kernel_ipi_tick[index],1,__ATOMIC_RELEASE);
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
        if (!__atomic_load_n(&s_kernel_ipi_owner,__ATOMIC_ACQUIRE) &&
            __atomic_load_n(&s_ipi_enable_requested, __ATOMIC_ACQUIRE) != 0u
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

/* Logical AP snapshot. Low byte is immutable boot result, next byte is
 * backend, bit 16 is live timer-confirmed readiness. No enabling side effects. */
uint32_t __cosmos_ipi_boot124(uint32_t logical)
{
#if defined(__x86_64__)
    if(!logical || logical>=__cosmos_smp_discovered_count() ||
       logical>=COSMOS_SMP_MAX_CPUS || !__atomic_load_n(&s_kernel_ipi_owner,__ATOMIC_ACQUIRE)) return 0;
    unsigned i=logical<=s_bsp_index?logical-1:logical;
    unsigned ready=__atomic_load_n(&s_kernel_ipi_tick[i],__ATOMIC_ACQUIRE) &&
                   __atomic_load_n(&s_ipi_ready[i],__ATOMIC_ACQUIRE);
    return __atomic_load_n(&s_kernel_ipi_report[i],__ATOMIC_ACQUIRE) |
           (__atomic_load_n(&s_ipi_backend,__ATOMIC_ACQUIRE)<<8) | (ready<<16);
#else
    (void)logical;
    return 0;
#endif
}

/* Compatibility for legacy native-only boots. Managed readiness belongs
 * to the kernel and diagnostic calls cannot overwrite its backend. */
void __cosmos_smp_ipi_request_enable(void)
{
#if defined(__x86_64__)
    if(__atomic_load_n(&s_kernel_ipi_owner,__ATOMIC_ACQUIRE)) return;
    uint32_t backend = cosmos_ipi_choose_backend();
    if (backend == 0u) return;
    __atomic_store_n(&s_ipi_backend, backend, __ATOMIC_RELEASE);
    __atomic_store_n(&s_ipi_enable_requested, 1u, __ATOMIC_RELEASE);
#endif
}
uint32_t __cosmos_smp_ipi_supported(void)
{
#if defined(__x86_64__)
    if(__atomic_load_n(&s_kernel_ipi_owner,__ATOMIC_ACQUIRE))
        return __atomic_load_n(&s_ipi_backend,__ATOMIC_ACQUIRE);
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
static uint64_t cosmos_send_targeted(uint32_t index, int bounded)
{
#if defined(__x86_64__)
    if (index >= __cosmos_smp_discovered_count() || index == s_bsp_index
        || __cosmos_smp_ipi_cpu_ready(index) == 0u
        || __atomic_load_n(&s_ipi_backend, __ATOMIC_ACQUIRE) == 0u)
        return 0;
    if (bounded)
    {
        /* Another participant could hold the issue gate when interrupted.
         * Never wait indefinitely while the other receivers are parked. */
        unsigned tries = 4096;
        while (__atomic_exchange_n(&s_issue_gate, 1u, __ATOMIC_ACQUIRE))
        {
            if (--tries == 0) return 0;
            cosmos_pause();
        }
    }
    else
    {
        cosmos_lock_issue();
    }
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
    (void)bounded;
    return 0;
#endif
}

uint64_t __cosmos_smp_ipi_send(uint32_t index)
{
    return cosmos_send_targeted(index,0);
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

/* 0.1.3: local, synchronous CR3 round trip. Only fresh, unpublished roots
 * supplied by OfflineAddressSpace may enter here. Never schedule on them. */
#if defined(__x86_64__)
#define VM13_SLOT 128u
#define VM13_ADDR (128ULL << 39)
#define VM13_MASK 0x000ffffffffff000ULL

static int vm13_frame(uint64_t p, unsigned bits, uint64_t offset)
{
    return p && !(p & 4095u) && !(p >> bits) && p + offset >= offset;
}

/* Accept only the single freshly encoded read-only leaf at [128,0,0,0].
 * Reject aliases across the ten private frames before writing either root. */
static int vm17_walk(int shared, uint64_t root, uint64_t leaf, uint64_t offset, unsigned bits,
                     uint64_t *seen, unsigned *used)
{
    uint64_t current = root;
    for (unsigned level = 0; level < 5; ++level) {
        if (!vm13_frame(current, bits, offset)) return 0;
        for (unsigned j = 0; j < *used; ++j)
            if (seen[j] == current) return 0;
        seen[(*used)++] = current;
        if (level == 4) return current == leaf;
        const volatile uint64_t *page = (const volatile uint64_t *)(uintptr_t)(offset + current);
        uint64_t entry = page[level ? 0u : VM13_SLOT];
        /* An already running peer can set Accessed on the shared lower levels. */
        if (shared && level != 0) entry &= ~(1ULL << 5);
        if ((entry & ~VM13_MASK) != (level == 3 ? 5ULL : 7ULL)) return 0;
        current = entry & VM13_MASK;
    }
    return 0;
}

static int vm13_path(uint64_t root, uint64_t leaf, uint64_t offset, unsigned bits,
                     uint64_t *seen, unsigned *used)
{
    return vm17_walk(0,root,leaf,offset,bits,seen,used);
}

static int vm13_prepare(uint64_t first, uint64_t second, uint64_t a, uint64_t b,
                        uint64_t original, uint64_t offset, unsigned bits, int nx)
{
    uint64_t seen[10];
    unsigned used = 0;
    if (bits < 36 || bits > 52 || offset < 0xffff800000000000ULL || (offset & 4095u) ||
        !vm13_frame(original, bits, offset)) return 2;
    if (!vm13_path(first, a, offset, bits, seen, &used) ||
        !vm13_path(second, b, offset, bits, seen, &used)) return 3;
    for (unsigned i = 0; i < used; ++i)
        if (seen[i] == original) return 3;

    const volatile uint64_t *live = (const volatile uint64_t *)(uintptr_t)(offset + original);
    volatile uint64_t *left = (volatile uint64_t *)(uintptr_t)(offset + first);
    volatile uint64_t *right = (volatile uint64_t *)(uintptr_t)(offset + second);
    if (live[VM13_SLOT] != 0) return 4;
    for (unsigned i = 0; i < 512; ++i) {
        if (i == VM13_SLOT) continue;
        uint64_t entry = live[i];
        left[i] = entry;
        right[i] = entry;
    }
    /* Supervisor-only and read-only at the root, including on SMAP machines. */
    uint64_t flags = 1ULL | (nx ? (1ULL << 63) : 0ULL);
    left[VM13_SLOT] = (left[VM13_SLOT] & VM13_MASK) | flags;
    right[VM13_SLOT] = (right[VM13_SLOT] & VM13_MASK) | flags;
    return 1;
}

static int vm13_local(uint64_t first, uint64_t second, uint64_t a, uint64_t b,
                      uint64_t offset, unsigned bits)
{
    uint64_t cr4, old, check, x, y, z;
    uint32_t lo, hi;
    __asm__ volatile("mov %%cr4,%0" : "=r"(cr4));
    /* Four-level only. No PCID lifetime or deferred invalidations here. */
    if (cr4 & ((1ULL << 12) | (1ULL << 17))) return 2;
    __asm__ volatile("mov %%cr3,%0" : "=r"(old));
    __asm__ volatile("rdmsr" : "=a"(lo), "=d"(hi) : "c"(0xc0000080u));
    int status = vm13_prepare(first, second, a, b, old & VM13_MASK, offset, bits,
                              (lo & (1u << 11)) != 0);
    if (status != 1) return status;

    /* No calls, stack references, branches or managed execution in this window.
     * Restore the full original value before evaluating either marker. */
    __asm__ volatile(
        "mov %[one],%%cr3\n\t"
        "mov (%[va]),%[x]\n\t"
        "mov %[two],%%cr3\n\t"
        "mov (%[va]),%[y]\n\t"
        "mov %[one],%%cr3\n\t"
        "mov (%[va]),%[z]\n\t"
        "mov %[old],%%cr3\n\t"
        "mov %%cr3,%[check]"
        : [x] "=&r"(x), [y] "=&r"(y), [z] "=&r"(z), [check] "=r"(check)
        : [one] "r"(first), [two] "r"(second), [old] "r"(old), [va] "r"(VM13_ADDR)
        : "memory");
    if (check != old) {
        /* Returning to managed cleanup on an unknown root is unsafe. */
        for (;;) __asm__ volatile("cli; hlt" ::: "memory");
    }
    return x == 0x13579bdfULL && y == 0x2468ace0ULL && z == x ? 1 : 5;
}
#endif

uint32_t __cosmos_vm_roundtrip013(uint64_t first, uint64_t second, uint64_t a, uint64_t b)
{
#if defined(__x86_64__)
    uint32_t eax, ebx, ecx, edx;
    uint64_t flags;
    uint64_t offset = __get_limine_hhdm_offset();
    __asm__ volatile("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                     : "a"(0x80000000u), "c"(0u));
    if (eax < 0x80000008u) return 2;
    __asm__ volatile("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                     : "a"(0x80000008u), "c"(0u));
    __asm__ volatile("pushfq; popq %0; cli" : "=r"(flags) :: "memory");
    uint32_t result = (uint32_t)vm13_local(first, second, a, b, offset, eax & 255u);
    if (flags & 512u) __asm__ volatile("sti" ::: "memory");
    return result;
#else
    (void)first; (void)second; (void)a; (void)b;
    return 2;
#endif
}

/* Private, synchronous x64 privilege test. Only the two built-in instruction
 * sequences below may run here. No extension point for untrusted programs.
 * Kernel GS remains active. No managed callbacks or scheduling in this window. */
#if defined(__x86_64__)
#include "x64_user_entry.h"
#include "vm134.h"
#include "vm134_entry.h"
#include "vm118.h"
extern void vm118_gate(void),vm118_trap(void);
extern uint32_t __attribute__((sysv_abi)) vm118_enter(uint64_t,uint64_t,uint64_t,uint64_t,uint64_t);
/* Trusted continuation at aligned RSP0: SS, kernel RSP, pager.
 * Preserve kernel nonvolatiles separately from the full user GPR image. */
__asm__(
".text\n.global vm118_enter\nvm118_enter:\n"
"push %rbp; push %rbx; push %r12; push %r13; push %r14; push %r15\n"
"mov %rsp,8(%rdi); xor %eax,%eax; mov %ss,%ax; mov %rax,(%rdi); mov %rdi,%rsp; mov 24(%rsp),%rax\n"
"push %rdx; push %r8; pushq $2; push %rsi; push %rcx; iretq\n"
".global vm118_trap\nvm118_trap:\n"
"cld; testb $3,16(%rsp); jz 9f\n"
"push %rax; push %rbx; push %rcx; push %rdx; push %rsi; push %rdi; push %rbp; push %r8; push %r9\n"
"push %r10; push %r11; push %r12; push %r13; push %r14; push %r15\n"
"mov %cr2,%rsi; mov 184(%rsp),%rdi; mov 120(%rsp),%rdx; mov 128(%rsp),%rcx; sub $8,%rsp; call vm132_dispatch; add $8,%rsp\n"
"test %eax,%eax; jz 8f; mov %cr2,%rax; invlpg (%rax)\n"
"pop %r15; pop %r14; pop %r13; pop %r12; pop %r11; pop %r10; pop %r9; pop %r8; pop %rbp\n"
"pop %rdi; pop %rsi; pop %rdx; pop %rcx; pop %rbx; pop %rax; add $8,%rsp; iretq\n"
"8: mov 112(%rsp),%rax; mov %rax,192(%rsp); add $168,%rsp; xor %edx,%edx; jmp 7f\n"
".global vm118_gate\nvm118_gate:\n"
"cld; testb $3,8(%rsp); jz 9f; mov %rax,64(%rsp); add $40,%rsp; mov $1,%edx\n"
"7: pop %rax; mov %ax,%ss; pop %rsp; pop %r15; pop %r14; pop %r13; pop %r12; pop %rbx; pop %rbp; mov %edx,%eax; ret\n"
"9: cli; hlt; jmp 9b\n");
extern void ring113_gate(void), ring113_fault(void);
extern uint32_t __attribute__((sysv_abi)) ring113_enter(uint64_t rsp0, uint64_t user_cs,
                                                      uint64_t user_ss, uint64_t ip, uint64_t sp);
/* RSP0 points at a 16-byte aligned continuation on a dedicated supervisor
 * stack. User code cannot address that stack. Only the validated demand fault retries.
 * All terminal paths discard the user frame and return to the worker. */
__asm__(
".text\n"
".global ring113_enter\n"
"ring113_enter:\n"
"mov %rsp,8(%rdi); xor %eax,%eax; mov %ss,%ax; mov %rax,(%rdi); mov %rdi,%rsp\n"
"push %rdx; push %r8; pushq $2; push %rsi; push %rcx; iretq\n"
".global ring113_gate\n"
"ring113_gate:\n"
"pushq $0; mov $1,%r9d; jmp 1f\n"
".global ring113_fault\n"
"ring113_fault:\n"
"mov $2,%r9d\n"
"1: cld; testb $3,16(%rsp); jz 9f\n"
"xor %r10d,%r10d; cmp %rsi,16(%rsp); jne 2f; cmp %rdx,40(%rsp); jne 2f\n"
"cmp %r8,32(%rsp); jne 2f; cmp $2,%r9d; je 3f\n"
"cmp $48,%cx; jne 7f; add $9,%rcx; jmp 4f\n"
"7: cmp $42,%rax; jne 2f; add $5,%rcx; jmp 4f\n"
"3: mov %cr2,%r11; cmp $48,%cx; je 10f; cmp $32,%cx; je 5f; cmpq $7,(%rsp); jne 2f; add $16,%r11; jmp 6f\n"
"5: cmpq $6,(%rsp); jne 2f; sub $4064,%r11\n"
"6: cmp %rcx,%r11; jne 2f\n"
"4: cmp %rcx,8(%rsp); jne 2f; mov %r9d,%r10d; jmp 2f\n"
/* Retry only the fixed byte store at +48, to the missing fourth page.
 * Trusted continuation words at RSP0+16 and +24 supply PTE address/value. */
"10: movabs $0x400000000030,%rax; cmp %rax,%rcx; jne 2f; cmpq $6,(%rsp); jne 2f; cmp %rcx,8(%rsp); jne 2f\n"
"movabs $0x400000003000,%rax; cmp %rax,%r11; jne 2f\n"
/* With no backing frame yet, leave the interrupt-disabled window.
 * Only the trusted request marker can select this path. */
"cmpq $1,72(%rsp); jne 11f; cmpq $0,64(%rsp); jne 2f; mov $3,%r10d; jmp 2f\n"
"11: mov 64(%rsp),%rax; test %rax,%rax; jz 2f; cmpq $0,(%rax); jne 2f\n"
"mov 72(%rsp),%r10; mov %r10,(%rax); invlpg (%r11); movq $0,64(%rsp)\n"
"add $8,%rsp; iretq\n"
"2: add $48,%rsp; pop %rax; mov %ax,%ss\n"
"pop %rsp; mov %r10d,%eax; ret\n"
/* A supervisor fault is never a successful test or a recoverable user error. */
"9: cli; hlt; jmp 9b\n");

static void ring113_pages(uint64_t *root, const uint64_t *live, uint64_t phys, uint64_t nx)
{
    /* 4 tables, RX code, writable stack, private GDT and IDT. */
    for (unsigned i=0; i<6u*512u; ++i) root[i]=0;
    for (unsigned i=0; i<512u; ++i) root[i]=live[i] & ~4ULL;
    root[VM13_SLOT]=(phys+4096)|7;
    root[512]=(phys+8192)|7;
    root[1024]=(phys+12288)|7;
    root[1536]=(phys+16384)|5;
    root[1538]=(phys+20480)|7|nx; /* unmapped stack guard at index 1 */
    static const uint8_t code[]={
        0x6a,42,0x58,0xcd,0x81,0x0f,0x0b,0,0,0,0,0,0,0,0,0,
        0xc6,0x05,0xe9,0xff,0xff,0xff,0,0xcd,0x81,0x0f,0x0b,
        0,0,0,0,0,
        /* Offset 32, RIP after store is 39. 39 + 4057 = guard at 4096. */
        0xc6,0x05,0xd9,0x0f,0,0,0,0xcd,0x81,0x0f,0x0b,
        0,0,0,0,0,
        /* RIP 55 + 0x2fc9 = 12288, the demand page above the stack. */
        0xc6,0x05,0xc9,0x2f,0,0,0x5a,0xcd,0x81,0x0f,0x0b
    };
    uint8_t *dst=(uint8_t *)(root+2048);
    for(unsigned i=0;i<sizeof(code);i++) dst[i]=code[i];
}

static int ring114_has_task(const uint8_t *g, uint16_t limit, uint16_t tr)
{
    if (!g || !tr || (tr&7) || tr+15u>limit) return 0;
    const uint8_t *d=g+tr;
    return (d[5]&0x9f)==0x8b && (unsigned)(d[0]+256u*d[1])>=103u;
}

static int ring117_external(uint64_t workspace, uint64_t frame, uint64_t offset)
{
    if (!frame || (frame & ~VM13_MASK) || offset+frame<offset ||
        offset+frame+4095<offset+frame) return 0;
    return frame<workspace || frame-workspace>=13u*4096u;
}

static uint32_t ring113_local(uint64_t phys, uint32_t cpu, uint64_t offset, uint32_t mode, uint64_t frame,
                              unsigned filePage,unsigned fileBytes,uint64_t secondFrame,
                              struct vm132_miss *miss)
{
    uint64_t old, cr4;
    uint16_t cs,tr,ds,es;
    uint32_t lo,hi;
    __asm__ volatile("mov %%cr3,%0; mov %%cr4,%1":"=r"(old),"=r"(cr4));
    if ((cr4 & ((1ULL<<12)|(1ULL<<17)|(1ULL<<23))) || (old & 4095) ||
        offset<0xffff800000000000ULL || !vm13_frame(phys,52,offset) ||
        phys+offset+(mode==19?15u:mode==6?16u:(mode==3 || mode==7 || mode==8)?14u:13u)*4096-1<phys+offset || cpu!=__cosmos_smp_current_logical_cpu_id()) return 41;
    __asm__ volatile("rdmsr":"=a"(lo),"=d"(hi):"c"(0xc0000080u));
    uint64_t nx=(lo & 2048u) ? (1ULL<<63) : 0;
    uint64_t *root=(uint64_t *)(uintptr_t)(offset+phys);
    const uint64_t *live=(const uint64_t *)(uintptr_t)(offset+old);
    if (!(live[VM13_SLOT]&1) || (live[VM13_SLOT]&4)) return 42;
    ring113_pages(root,live,phys,nx);
    struct cosmos_ipi_idtr gd,id;
    __asm__ volatile("str %0; sgdt %1; sidt %2":"=r"(tr),"=m"(gd),"=m"(id)::"memory");
    if (!gd.address || !id.address || id.limit!=4095) return 43;
    /* A boot loader may leave a nonzero selector belonging to a prior GDT.
     * A selector alone is insufficient evidence of a usable TSS. */
    if (cpu==0 && !ring114_has_task((const uint8_t *)(uintptr_t)gd.address,gd.limit,tr)) {
        __cosmos_ap_tss_install100(s_bsp_index);
        if (__cosmos_ap_tss_status100(s_bsp_index)!=1) return 54;
        __asm__ volatile("str %0; sgdt %1":"=r"(tr),"=m"(gd)::"memory");
    }
    if (!tr || (tr&7) || tr+15u>gd.limit) return 55;
    __asm__ volatile("mov %%cs,%0; mov %%ds,%1; mov %%es,%2":"=r"(cs),"=r"(ds),"=r"(es));
    unsigned next=(gd.limit+8u)&~7u;
    if (next+32>4096 ||
        !gd.address || !id.address || id.limit!=4095 || (cs&7) || !cs) return 43;
    uint8_t *g=(uint8_t *)(root+3072);
    for(unsigned i=0;i<=gd.limit;i++) g[i]=((const uint8_t *)(uintptr_t)gd.address)[i];
    const uint8_t *d=g+tr;
    if (!ring114_has_task(g,gd.limit,tr)) return 56;
    uint64_t tss=d[2]|((uint64_t)d[3]<<8)|((uint64_t)d[4]<<16)|((uint64_t)d[7]<<24);
    for(unsigned i=0;i<4;i++) tss|=(uint64_t)d[8+i]<<(32+i*8);
    if (!tss || tss+104<tss) return 57;
    /* Page 8 holds a private TSS. Pages 9 through 12 are a dedicated
     * supervisor stack. The final 32 bytes hold the trusted continuation. */
    uint8_t *copy=(uint8_t *)(root+4096);
    for(unsigned i=0;i<104;i++) copy[i]=((const uint8_t *)(uintptr_t)tss)[i];
    uint64_t top=(uintptr_t)(root+13*512-4);
    uint64_t *continuation=root+13*512-4;
    continuation[2]=0;
    continuation[3]=0;
    const volatile uint64_t *backing=0;
    struct vm118 pager={.base=VM13_ADDR,.physical=phys+13*4096,.nx=nx,
                        .pt=root+1536,.capacity=3};
    struct vm125 cow={0};
    struct vm128 file={0};
    struct vm132 stream={0};
    struct vm134 *context=0;
    if(mode==19){
        uint64_t cr0;
        __asm__ volatile("mov %%cr0,%0":"=r"(cr0));
        if((cr0&12) || !(cr4&(1ULL<<9))) return 267;
        if(!nx || (frame && (frame==old || !vm13_frame(frame,52,offset) ||
           !ring117_external(phys,frame,offset) || (frame>=phys && frame-phys<15*4096)))) return 250;
        context=(struct vm134 *)(root+13*512);
        uint64_t *stack=root+14*512;
        /* Recycle the diagnostic context only after its terminal fault,
         * with the same process identity and the expected successor. */
        uint64_t streamTag=secondFrame>>48;
        if(!frame && !filePage && (streamTag==4 || streamTag==5) &&
           context->next==VM134_STEPS && context->captured==1 &&
           context->tag+(1ULL<<48)==secondFrame){
            *context=(struct vm134){0};
            for(unsigned i=0;i<512;i++) stack[i]=0;
        }
        pager.pt[2]=vm154_stack(secondFrame)?0:(phys+14*4096)|7|nx;
        if(frame && filePage<VM134_STEPS && !vm135_valid(&context->user,secondFrame,filePage)) return 269;
        if(!vm134_prepare(context,pager.pt,(uint8_t *)(root+2048)+64,stack,
                          VM13_ADDR,secondFrame,filePage,frame)) return 250;
        continuation[2]=(uintptr_t)context;
    }else if(mode>=11){
        if(!nx) return 81;
        if(frame && (!ring117_external(phys,frame,offset) || frame==old ||
            !vm13_frame(frame,52,offset))) return 73;
        if(mode==18){
            if(!vm132_prepare(&stream,pager.pt,(uint8_t *)(root+2048)+64,
                VM13_ADDR,frame,filePage,fileBytes)) return 160;
            pager.stream=&stream;
            continuation[3]=fileBytes;
        }else if(mode==17){
            if(!ring117_external(phys,secondFrame,offset) || secondFrame==old ||
               !vm13_frame(secondFrame,52,offset) ||
               !vm131_prepare(&file,pager.pt,(uint8_t *)(root+2048)+64,
                              VM13_ADDR,frame,secondFrame)) return 160;
        }else if(!vm128_prepare(&file,pager.pt,(uint8_t *)(root+2048)+64,
            VM13_ADDR,frame,mode,filePage,fileBytes)) return 160;
        pager.file=&file;
        continuation[2]=(uintptr_t)&pager;
    }else if(mode>=7){
        if(!nx) return 81;
        if(!ring117_external(phys,frame,offset) || frame==old ||
           (mode<=8 && frame==phys+13*4096) || !vm13_frame(frame,52,offset)) return 73;
        cow.source=frame;
        cow.original=(const volatile uint64_t *)(uintptr_t)(offset+frame);
        if(mode<=8){
            cow.destination=phys+13*4096;
            cow.copy=root+13*512;
            for(unsigned j=0;j<512;j++) if(cow.copy[j]) return 68;
        }
        for(unsigned j=0;j<512;j++) if(cow.original[j]!=vm125_word(j)) return 129;
        pager.cow=&cow;
        continuation[2]=(uintptr_t)&pager;
        vm125_install(&cow,pager.pt,(uint8_t *)(root+2048)+64,mode);
    }else if(mode==6){
        if(!nx) return 81;
        if(!vm118_add(&pager,3,2,1) || !vm118_add(&pager,5,1,0) ||
           vm118_add(&pager,4,2,0) || !vm118_add(&pager,6,1,0) ||
           !vm118_remove(&pager,6)) return 82;
        for(unsigned i=13*512;i<16*512;i++) if(root[i]) return 68;
        continuation[2]=(uintptr_t)&pager;
        /* Store AL at two offsets, read a third, read-only page and
         * store the sum back. R10 and AL must survive the traps. */
        static const uint8_t program[]={0xb8,0x5a,0x0,0x0,0x0,0x49,0xba,0x0,0x30,0x0,0x0,0x0,0x40,0x0,0x0,0x41,0x88,0x42,0x11,0x4,0x1,0x41,0x88,0x82,0xff,0x1f,0x0,0x0,0x41,0xf,0xb6,0x8a,0x0,0x20,0x0,0x0,0x1,0xc8,0x41,0x88,0x42,0x15,0xcd,0x81,0xf,0xb};
        for(unsigned i=0;i<sizeof(program);i++) ((uint8_t *)(root+2048))[64+i]=program[i];
    } else if (mode>=3) {
        if (root[1539]!=0) return 67;
        if (mode==4) {
            continuation[3]=1;
        } else {
            if (mode==3) frame=phys+13*4096;
            if (!ring117_external(phys,frame,offset) || frame==old) return 73;
            backing=(const volatile uint64_t *)(uintptr_t)(offset+frame);
            for(unsigned i=0;i<512;i++) if(backing[i]!=0) return 68;
            if (mode==5) root[1539]=frame|7|nx;
            else continuation[2]=(uintptr_t)(root+1539);
            continuation[3]=frame|7|nx;
        }
    }
    struct cosmos_entry_selectors selectors;
    if (!cosmos_prepare_entry(root+3072,512,gd.limit,copy,104,top,&selectors)) return 58;
    struct cosmos_return_frame frames[2];
    for(unsigned i=0;i<2;i++)
        if (!cosmos_initial_frame(&frames[i],&selectors,VM13_ADDR+(mode>=6?64:mode>=3?48:mode==2?32:16)*i,VM13_ADDR+12288)) return 59;
    if(mode==18) frames[1].rip=vm132_ip(VM13_ADDR,filePage);
    /* LTR requires an available descriptor. Only clear busy in the copy
     * so the original TR can be reloaded before switching the GDT back. */
    g[tr+5]&=(uint8_t)~2u;
    struct cosmos_idt_gate *table=(struct cosmos_idt_gate *)(root+3584);
    for(unsigned i=0;i<256;i++) table[i]=((const struct cosmos_idt_gate *)(uintptr_t)id.address)[i];
    cosmos_set_idt_gate(&table[129],(uintptr_t)(mode==19?vm135_gate:mode>=6?vm118_gate:ring113_gate),cs);
    table[129].type_attributes=0xee;
    cosmos_set_idt_gate(&table[14],(uintptr_t)(mode==19?vm134_trap:mode>=6?vm118_trap:ring113_fault),cs);
    struct cosmos_ipi_idtr ng={selectors.limit,(uintptr_t)g}, ni={4095,(uintptr_t)table};
    uint64_t saved_cr2;
    __asm__ volatile("mov %%cr2,%0":"=r"(saved_cr2));
    __asm__ volatile("lgdt %0; ltr %3; lidt %1; mov %2,%%cr3"::"m"(ng),"m"(ni),"r"(phys),"r"(selectors.tr):"memory");
    uint32_t status=1;
    /* A fault-owned process gets one entry. No restart after the fault. */
    for(unsigned i=mode?1u:0u;i<(mode?2u:3u);i++) {
        const struct cosmos_return_frame *f=&frames[i==1];
        /* The synchronous diagnostic holds IF clear across the transition. */
        uint32_t got=mode==19?vm134_enter(top,f->cs,f->ss):mode>=6?vm118_enter(top,f->cs,f->ss,f->rip,f->rsp):ring113_enter(top,f->cs,f->ss,f->rip,f->rsp);
        if(mode==18){
            if(got!=(frame && filePage+1==VM132_COUNT)) status=46;
        }else if (got!=((mode==12 || mode==13 || mode==15 || mode==16 || mode==17 || mode==19)?1u:mode>=9?0u:mode==4?3u:(i==1 && mode<3)?2u:1u)) { status=45+i; break; }
    }
    __asm__ volatile("mov %0,%%cr3; lidt %1; ltr %6; lgdt %2; mov %3,%%cr2; mov %4,%%ds; mov %5,%%es"
        ::"r"(old),"m"(id),"m"(gd),"r"(saved_cr2),"r"(ds),"r"(es),"r"(tr):"memory");
    uint16_t restored_tr;
    __asm__ volatile("str %0":"=r"(restored_tr));
    if (restored_tr!=tr) for (;;) __asm__ volatile("cli; hlt");
    uint64_t check;
    __asm__ volatile("mov %%cr3,%0":"=r"(check));
    if (check!=old) {
        /* Do not let the managed owner reclaim a still-selected root. */
        __asm__ volatile("mov %1,%%cr3; mov %%cr3,%0":"=r"(check):"r"(old):"memory");
        if (check!=old) for (;;) __asm__ volatile("cli; hlt");
        return 48;
    }
    struct cosmos_ipi_idtr restored_gd,restored_id;
    __asm__ volatile("sgdt %0; sidt %1":"=m"(restored_gd),"=m"(restored_id)::"memory");
    if (restored_gd.address!=gd.address || restored_gd.limit!=gd.limit ||
        restored_id.address!=id.address || restored_id.limit!=id.limit) {
        __asm__ volatile("lgdt %0; lidt %1"::"m"(gd),"m"(id):"memory");
        return 48;
    }
    if (root[2048]%256!=0x6a || root[3071]!=(mode?0u:42u)) return 49;
    if(mode==19){
        uint32_t ticket=vm134_finish(context,pager.pt,filePage,frame,status);
        if(miss && (ticket>>24)==0x34){
            miss->address=context->fault_address;
            miss->error=context->fault_error;
            miss->ip=context->ip;
        }
        return ticket;
    }
    if(mode==18){
        uint32_t ticket=vm132_finish(&stream,pager.pt,status,continuation[3]);
        if(miss && (ticket>>24)==0x32 && stream.missed) *miss=stream.fault;
        return ticket;
    }
    if(mode==17) return vm131_finish(&file,pager.pt,status);
    if(mode>=11) return vm128_finish(&file,pager.pt,status);
    if(mode>=7){
        unsigned checked=vm125_finish(&cow,pager.pt,mode);
        return status==1?checked:status;
    }
    if(mode==6){
        /* Private CR3 is inactive and PCID disabled. No other CPU has
         * loaded it. Retire all leaves before closing the account. */
        volatile uint64_t *pt=pager.pt;
        int ok=status==1 && pager.used==7 && !pt[1];
        for(unsigned j=0;j<3;j++){
            uint64_t entry=pt[3+j];
            pt[3+j]=0;
            uint64_t expected=(pager.physical+j*4096)|nx|(j==2?5ULL:7ULL);
            if((entry&~0x60ULL)!=expected || (entry&0x60)!=(j==2?32u:96u)) ok=0;
        }
        const volatile uint8_t *bytes=(const volatile uint8_t *)(root+13*512);
        for(unsigned j=0;j<12288;j++)
            if(bytes[j]!=(j==17?90:(j==21 || j==8191)?91:0)) ok=0;
        return ok?83u:84u;
    }
    if (mode==4 && status==1) return (!root[1539] && !root[1537])?72u:67u;
    if (mode==5) {
        /* CR3 has been restored. Remove the private non-global mapping
         * before the caller releases the process-owned frame. */
        uint64_t entry=((volatile uint64_t *)root)[1539];
        ((volatile uint64_t *)root)[1539]=0;
        if (status!=1) return status;
        if ((entry&~0x60ULL)!=continuation[3] || !(entry&64) ||
            root[1537] || backing[0]!=0x5a) return 69;
        for(unsigned i=1;i<512;i++) if(backing[i]) return 70;
        return 74;
    }
    if (mode==3 && status==1) {
        if (continuation[2] || (root[1539]&~0x60ULL)!=continuation[3] ||
            !(root[1539]&64) || root[1537] || root[13*512]!=0x5a) return 69;
        for(unsigned i=1;i<512;i++) if(root[13*512+i]) return 70;
        return 71;
    }
    if (mode && status==1) return mode==1?60u:61u;
    return status;
}
#endif

/* One explicit BSP/AP transaction. The AP remains inside its interrupt
 * handler until it has invalidated the changed translation and restored
 * its original CR3. Never release the backing run on an uncertain exit. */
#if defined(__x86_64__)
uint32_t vm121_phase, vm121_dest;
uint64_t vm121_root, vm121_old;
static unsigned vm121_busy;

static uint32_t vm121_run(uint64_t phys,uint32_t target)
{
    uint64_t offset=__get_limine_hhdm_offset(), old, cr4;
    if(__cosmos_smp_current_logical_cpu_id()!=0) return 93;
    if(!target || target>=__cosmos_smp_discovered_count()) return 94;
    uint32_t index=target<=s_bsp_index?target-1:target;
    if(!__cosmos_smp_ipi_cpu_ready(index) || !__atomic_load_n(&s_ipi_backend,__ATOMIC_ACQUIRE)) return 94;
    __asm__ volatile("mov %%cr3,%0; mov %%cr4,%1":"=r"(old),"=r"(cr4));
    if((cr4&0x21000) || !vm13_frame(old,52,offset) || !vm13_frame(phys,52,offset) ||
       offset<0xffff800000000000ULL || (offset&4095) ||
       phys+offset+24575<phys+offset || old-phys<24576) return 95;
    const volatile uint64_t *live=(const volatile uint64_t *)(uintptr_t)(offset+old);
    volatile uint64_t *p=(volatile uint64_t *)(uintptr_t)(offset+phys);
    if(live[VM13_SLOT]) return 95;
    for(unsigned i=0;i<512;i++) p[i]=live[i];
    for(unsigned i=512;i<2048;i++) p[i]=0;
    p[VM13_SLOT]=(phys+4096)|1;
    p[512]=(phys+8192)|1;
    p[1024]=(phys+12288)|1;
    p[1536]=(phys+16384)|1;
    p[2048]=0x1211;
    p[2560]=0x1212;
    vm121_old=old;
    vm121_root=phys;
    vm121_dest=s_cpus[index].lapic_id;
    __atomic_store_n(&vm121_phase,1,__ATOMIC_RELEASE);
    uint64_t expected=__cosmos_smp_ipi_send(index);
    uint32_t result=96;
    if(expected){
        for(unsigned i=0;i<2000000;i++){
            unsigned phase=__atomic_load_n(&vm121_phase,__ATOMIC_ACQUIRE);
            if(phase>=3) break;
            __asm__ volatile("pause");
        }
        if(__atomic_load_n(&vm121_phase,__ATOMIC_ACQUIRE)==3){
            const volatile uint64_t *view=(const volatile uint64_t *)(uintptr_t)VM13_ADDR;
            __asm__ volatile("mov %0,%%cr3"::"r"(phys):"memory");
            uint64_t first=*view;
            __atomic_store_n(p+1536,(phys+20480)|1,__ATOMIC_RELEASE);
            __asm__ volatile("invlpg (%0)"::"r"(view):"memory");
            uint64_t second=*view;
            unsigned ready=3;
            int changed=__atomic_compare_exchange_n(&vm121_phase,&ready,4,0,__ATOMIC_ACQ_REL,__ATOMIC_ACQUIRE);
            __asm__ volatile("mov %0,%%cr3"::"r"(old):"memory");
            uint64_t restored;
            __asm__ volatile("mov %%cr3,%0":"=r"(restored));
            if(restored!=old) for(;;) __asm__ volatile("cli; hlt");
            result=changed && first==0x1211 && second==0x1212 ? 1u:97u;
        }
    }
    unsigned armed=1;
    if(__atomic_compare_exchange_n(&vm121_phase,&armed,0,0,__ATOMIC_ACQ_REL,__ATOMIC_ACQUIRE)) return 96;
    for(unsigned i=0;i<6000000;i++){
        unsigned phase=__atomic_load_n(&vm121_phase,__ATOMIC_ACQUIRE);
        if(phase>=5){
            if(phase!=5) return 98;
            if(__cosmos_smp_ipi_received()>=expected) return result;
        }
        __asm__ volatile("pause");
    }
    return 99;
}
#endif

uint32_t __cosmos_shared121(uint64_t phys,uint32_t target)
{
#if defined(__x86_64__)
    if(__atomic_exchange_n(&vm121_busy,1,__ATOMIC_ACQUIRE)) return 100;
    uint64_t flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=vm121_run(phys,target);
    if(result!=99) __atomic_store_n(&vm121_busy,0,__ATOMIC_RELEASE);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)target; return 2;
#endif
}

#if defined(__x86_64__)
#include "vm122.h"
static unsigned vm122_start(uint64_t phys,unsigned count,unsigned rounds)
{
    if(__cosmos_smp_current_logical_cpu_id()!=0) return 93;
    if(count<2 || count>COSMOS_SMP_MAX_CPUS || count!=__cosmos_smp_discovered_count() ||
       s_bsp_index>=count || !rounds || rounds>32 ||
       !__atomic_load_n(&s_ipi_backend,__ATOMIC_ACQUIRE)) return 94;
    uint64_t old=vm122_current(),offset=__get_limine_hhdm_offset();
    if(!vm122_compatible() || !vm13_frame(old,52,offset) ||
       !vm13_frame(phys,52,offset) || !vm13_frame(phys+28672,52,offset) ||
       offset<0xffff800000000000ULL || (offset&4095) || old-phys<32768 ||
       phys+offset+32767<phys+offset) return 95;
    unsigned ids[COSMOS_SMP_MAX_CPUS],indices[COSMOS_SMP_MAX_CPUS],n=0;
    for(unsigned i=0;i<count;i++){
        if(i==s_bsp_index) continue;
        unsigned id=s_cpus[i].lapic_id;
        if(id>=256 || id==s_cpus[s_bsp_index].lapic_id || !__cosmos_smp_ipi_cpu_ready(i)) return 94;
        for(unsigned j=0;j<n;j++) if(ids[j]==id) return 94;
        ids[n]=id;
        indices[n++]=i;
    }
    const volatile uint64_t *live=(const volatile uint64_t *)(uintptr_t)(offset+old);
    volatile uint64_t *p=(volatile uint64_t *)(uintptr_t)(offset+phys);
    if(live[VM13_SLOT]) return 95;
    for(unsigned i=0;i<512;i++) p[i]=live[i];
    for(unsigned i=512;i<2048;i++) p[i]=0;
    p[VM13_SLOT]=(phys+4096)|1;
    p[512]=(phys+8192)|1;
    p[1024]=(phys+12288)|1;
    unsigned result=vm122_execute(p,phys,rounds,ids,indices,n);
    /* Discard the guard-check pointer only after all receivers have left.
     * Status 99 retains both the run and the transaction lock. */
    if(result!=99) vm123_table=0;
    return result;
}
#endif

uint32_t __cosmos_all122(uint64_t phys,uint32_t count,uint32_t rounds)
{
#if defined(__x86_64__)
    if(__atomic_exchange_n(&vm121_busy,1,__ATOMIC_ACQUIRE)) return 100;
    uint64_t flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    unsigned result=vm122_start(phys,count,rounds);
    if(result!=99) __atomic_store_n(&vm121_busy,0,__ATOMIC_RELEASE);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)count; (void)rounds; return 2;
#endif
}

uint32_t __cosmos_pool119(uint64_t phys,uint32_t phase,uint32_t worker)
{
#if defined(__x86_64__)
    uint64_t offset=__get_limine_hhdm_offset();
    if(offset<0xffff800000000000ULL || !vm13_frame(phys,52,offset) ||
       phys+offset+18*4096-1<phys+offset) return 41;
    struct vm118 *pool=(struct vm118 *)(uintptr_t)(offset+phys);
    if(phase!=1) return vm119_pool(pool,phys,phase,worker);
    /* Attribute only a successful bounded resolver batch to its actual CPU.
     * Keep the worker local through the sample and the batch. */
    uint64_t flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t cpu=__cosmos_smp_current_logical_cpu_id();
    uint32_t result=vm119_pool(pool,phys,phase,worker);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    if(result!=1) return result;
    return cpu<256 ? 256u+cpu : 89u;
#else
    (void)phys; (void)phase; (void)worker;
    return 2;
#endif
}

uint32_t __cosmos_ring113(uint64_t phys, uint32_t cpu)
{
#if defined(__x86_64__)
    uint64_t offset=__get_limine_hhdm_offset(), flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,0,0,0,0,0,0);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; return 2;
#endif
}

/* Export a validated trap only after the kernel root and IDT are restored.
 * The full record is cleared for terminal returns and rejected continuations. */
uint32_t __cosmos_mapped146(uint64_t phys,uint32_t cpu,uint64_t frame,
                            uint32_t step,uint32_t sum,uint64_t *address,
                            uint64_t *error,uint64_t *ip)
{
    if(!address || !error || !ip) return 230;
    *address=0;
    *error=0;
    *ip=0;
#if defined(__x86_64__)
    struct vm132_miss miss={0};
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,18,frame,step,sum,0,&miss);
    *address=miss.address;
    *error=miss.error;
    *ip=miss.ip;
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)frame; (void)step; (void)sum;
    return 2;
#endif
}

uint32_t __cosmos_file128(uint64_t phys,uint32_t cpu,uint32_t mode,uint64_t frame,
                           uint32_t page,uint32_t bytes)
{
#if defined(__x86_64__)
    if(mode<11 || mode==17 || mode>18) return 160;
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,mode,frame,page,bytes,0,0);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)mode; (void)frame; (void)page; (void)bytes;
    return 2;
#endif
}

uint32_t __cosmos_context148(uint64_t phys,uint32_t cpu,uint64_t frame,
                             uint32_t step,uint64_t tag,uint64_t *address,
                             uint64_t *error,uint64_t *ip)
{
    if(!address || !error || !ip) return 251;
    *address=*error=*ip=0;
#if defined(__x86_64__)
    struct vm132_miss miss={0};
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,19,frame,step,0,tag,&miss);
    *address=miss.address;
    *error=miss.error;
    *ip=miss.ip;
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)frame; (void)step; (void)tag;
    return 2;
#endif
}

uint32_t __cosmos_context134(uint64_t phys,uint32_t cpu,uint64_t frame,unsigned step,uint64_t tag)
{
#if defined(__x86_64__)
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,19,frame,step,0,tag,0);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)frame; (void)step; (void)tag;
    return 2;
#endif
}

uint32_t __cosmos_pair131(uint64_t phys,uint32_t cpu,uint64_t left,uint64_t right)
{
#if defined(__x86_64__)
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,17,left,0,0,right,0);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)left; (void)right;
    return 2;
#endif
}

uint32_t __cosmos_cow125(uint64_t phys,uint32_t cpu,uint32_t mode,uint64_t source)
{
#if defined(__x86_64__)
    if(mode<7 || mode>10) return 62;
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,mode,source,0,0,0,0);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)mode; (void)source; return 2;
#endif
}

uint32_t __cosmos_fault115(uint64_t phys, uint32_t cpu, uint32_t mode)
{
#if defined(__x86_64__)
    if (mode!=1 && mode!=2 && mode!=3 && mode!=6) return 62;
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,mode,0,0,0,0,0);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)mode; return 2;
#endif
}

/* A zero frame requests the initial missing-page trap. A nonzero frame
 * retries the fixed instruction after allocation in managed worker context. */
uint32_t __cosmos_demand117(uint64_t phys, uint32_t cpu, uint64_t frame)
{
#if defined(__x86_64__)
    uint64_t offset=__get_limine_hhdm_offset(),flags;
    __asm__ volatile("pushfq; popq %0; cli":"=r"(flags)::"memory");
    uint32_t result=ring113_local(phys,cpu,offset,frame?5u:4u,frame,0,0,0,0);
    if(flags&512u) __asm__ volatile("sti":::"memory");
    return result;
#else
    (void)phys; (void)cpu; (void)frame; return 2;
#endif
}

/* Two independent scheduler-owned diagnostic bindings. Every entry point is serialized
 * by the scheduler gate with local interrupts masked. No AP shares a root. */
#if defined(__x86_64__)
struct vm14_binding {
    uint64_t original, root, offset;
    uint32_t cpu, failed, active;
    uint64_t frames[5], pid;
};


static inline uint64_t vm14_read(void)
{
    uint64_t value;
    __asm__ volatile("mov %%cr3,%0" : "=r"(value) :: "memory");
    return value;
}

static inline void vm14_load(uint64_t value)
{
    __asm__ volatile("mov %0,%%cr3" :: "r"(value) : "memory");
    if (vm14_read() != value)
        for (;;) __asm__ volatile("cli; hlt" ::: "memory");
}

/* Refresh borrowed top-level entries on every dispatch. Never propagate
 * private entries to the live kernel root or free borrowed subtrees. */
static int vm14_refresh(uint64_t *private_root, const volatile uint64_t *live)
{
    if (live[VM13_SLOT] != 0) return 0;
    for (unsigned i = 0; i < 512; ++i)
        if (i != VM13_SLOT) private_root[i] = live[i];
    return 1;
}

static int vm14_marker(const struct vm14_binding *binding, unsigned slot)
{
    return vm14_read() == binding->root &&
           *(const volatile uint64_t *)(uintptr_t)VM13_ADDR ==
            (binding->pid ? binding->pid :
             (slot == 0 ? 0x13579bdfULL : 0x2468ace0ULL));
}
#endif

/* Verify the exact private path recorded before first activation. Hardware
 * may set Accessed. Neither Dirty nor a change to the frame chain is valid. */
#if defined(__x86_64__)
static int vm16_path(const struct vm14_binding *binding, uint64_t live, unsigned bits)
{
    const struct vm14_binding *b = binding;
    for (unsigned i = 0; i < 5; i++) {
        uint64_t p = b->frames[i];
        if (!vm13_frame(p, bits, b->offset) || p == live) return 0;
        if (i == 4) break;
        const volatile uint64_t *page = (const volatile uint64_t *)(uintptr_t)(b->offset + p);
        uint64_t entry = page[i ? 0u : VM13_SLOT] & ~(1ULL << 5);
        if (!i) entry &= ~(1ULL << 63);
        uint64_t flags = !i ? 1ULL : (i == 3 ? 5ULL : 7ULL);
        if (entry != (b->frames[i+1] | flags)) return 0;
    }
    return 1;
}
#endif

struct vm14_binding;
uint32_t __cosmos_vm_words018(void)
{
#if defined(__x86_64__)
    return (uint32_t)((sizeof(struct vm14_binding) + 7u) / 8u);
#else
    return 1u;
#endif
}

static uint32_t vm16_activate(struct vm14_binding *binding, uint64_t root, uint64_t leaf, uint32_t cpu, uint32_t slot, int moving, uint64_t pid)
{
#if defined(__x86_64__)
    if (!binding || cpu != __cosmos_smp_current_logical_cpu_id()) return 3;

    if (binding->active) return 3;
    uint64_t cr4, original = vm14_read(), offset = __get_limine_hhdm_offset();
    uint32_t eax, ebx, ecx, edx;
    __asm__ volatile("mov %%cr4,%0" : "=r"(cr4));
    if ((cr4 & ((1ULL << 12) | (1ULL << 17))) ||
        offset < 0xffff800000000000ULL || (offset & 4095u)) return 2;
    __asm__ volatile("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                     : "a"(0x80000000u), "c"(0u));
    if (eax < 0x80000008u) return 2;
    __asm__ volatile("cpuid" : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
                     : "a"(0x80000008u), "c"(0u));
    unsigned bits = eax & 255u, used = 0;
    uint64_t seen[5], live = original & VM13_MASK;
    if (bits < 36 || bits > 52 || !vm13_frame(live,bits,offset)) return 2;
    if (moving) {
        if (binding->cpu == cpu || binding->failed || binding->offset != offset ||
            binding->root != root || binding->frames[4] != leaf ||
            !vm16_path(binding,live,bits)) return 3;
    } else {
        if (!vm17_walk(pid != 0,root,leaf,offset,bits,seen,&used)) return 3;
        binding->pid = pid;
        for (unsigned i = 0; i < used; ++i)
            binding->frames[i] = seen[i];
    }
    for (unsigned i = 0; i < used; ++i)
        if (seen[i] == live) return 3;
    uint64_t *table = (uint64_t *)(uintptr_t)(offset + root);
    if (!vm14_refresh(table,(const volatile uint64_t *)(uintptr_t)(offset + live))) return 4;
    __asm__ volatile("rdmsr" : "=a"(eax), "=d"(edx) : "c"(0xc0000080u));
    table[VM13_SLOT] = (table[VM13_SLOT] & VM13_MASK) | 1ULL |
                       ((eax & (1u << 11)) ? (1ULL << 63) : 0ULL);
    binding->original = original;
    binding->root = root;
    binding->offset = offset;
    binding->cpu = cpu;
    binding->failed = 0;
    vm14_load(root);
    if (vm14_marker(binding,slot)) { binding->active = 1; return 1; }
    vm14_load(original);
    return 5;
#else
    (void)binding; (void)pid; (void)moving; (void)root; (void)leaf; (void)slot; (void)cpu;
    return 2;
#endif
}

uint32_t __cosmos_vm_bind018(struct vm14_binding *binding, uint64_t root, uint64_t leaf, uint32_t cpu, uint32_t slot)
{
    return vm16_activate(binding,root,leaf,cpu,slot,0,0);
}

uint32_t __cosmos_vm_arrive018(struct vm14_binding *binding, uint64_t root, uint64_t leaf, uint32_t cpu, uint32_t slot)
{
    return vm16_activate(binding,root,leaf,cpu,slot,1,0);
}

uint32_t __cosmos_vm_dispatch018(struct vm14_binding *binding, uint32_t cpu, uint32_t entering, uint32_t slot)
{
#if defined(__x86_64__)
    if (!binding) return 0;
    if (cpu != binding->cpu || cpu != __cosmos_smp_current_logical_cpu_id()) {
        /* A rejected incoming migration has no private mapping. Never let
         * a mismatched outgoing CPU continue on an owned root. */
        if (!entering && vm14_read() == binding->root)
            for (;;) __asm__ volatile("cli; hlt" ::: "memory");
        binding->failed = 1;
        return 0;
    }
    if (!entering) {
        if (!binding->active) return 0;
        if (!vm14_marker(binding,slot)) binding->failed = 1;
        vm14_load(binding->original);
        binding->active = 0;
        return !binding->failed;
    }
    if (binding->active || binding->failed || vm14_read() != binding->original ||
        !vm14_refresh((uint64_t *)(uintptr_t)(binding->offset + binding->root),
           (const volatile uint64_t *)(uintptr_t)(binding->offset + (binding->original & VM13_MASK)))) {
        binding->failed = 1;
        return 0;
    }
    vm14_load(binding->root);
    if (vm14_marker(binding,slot)) { binding->active = 1; return 1; }
    binding->failed = 1;
    vm14_load(binding->original);
    return 0;
#else
    (void)binding; (void)slot; (void)cpu; (void)entering;
    return 0;
#endif
}

uint32_t __cosmos_vm_token018(struct vm14_binding *binding, uint32_t cpu, uint64_t expected)
{
#if defined(__x86_64__)
    if (!binding || !binding->active || binding->failed || cpu != binding->cpu ||
        cpu != __cosmos_smp_current_logical_cpu_id() || !vm14_marker(binding,0)) return 0;
    return *(const volatile uint64_t *)(uintptr_t)(VM13_ADDR + 8ULL) == expected;
#else
    (void)binding; (void)cpu; (void)expected;
    return 0;
#endif
}

uint32_t __cosmos_process_bind018(struct vm14_binding *binding, uint64_t root, uint64_t leaf, uint32_t cpu, uint32_t slot, uint64_t pid)
{
    if (!pid) return 3;
    return vm16_activate(binding,root,leaf,cpu,slot,0,pid);
}

uint32_t __cosmos_process_read018(struct vm14_binding *binding, uint32_t cpu, uint32_t slot, uint64_t pid, uint64_t expected)
{
#if defined(__x86_64__)
    if (!binding || !pid || cpu != __cosmos_smp_current_logical_cpu_id()) return 0;
    const struct vm14_binding *b = binding;
    if (!b->active || b->failed || b->cpu != cpu || b->pid != pid || !vm14_marker(binding,slot)) return 0;
    return *(const volatile uint64_t *)(uintptr_t)(VM13_ADDR + 8ULL) == expected;
#else
    (void)binding; (void)cpu; (void)slot; (void)pid; (void)expected;
    return 0;
#endif
}
