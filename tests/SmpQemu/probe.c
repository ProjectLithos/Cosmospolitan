// Standalone QEMU integration test. Use native code in place of the C#
// callback, exercising the real handoff, IDT, GS, TSS and mailbox paths.
#include "smp.c"
#ifndef PROBE_ROUNDS
#define PROBE_ROUNDS 3
#endif
extern uint32_t __cosmos_runtime_prepare_cpu_blocks(void);
extern uint32_t __cosmos_runtime_refresh_native_online(void);
extern void timer(void);
static struct limine_smp_response response;
static struct limine_smp_cpu cpus[64], *list[64];
static struct cosmos_idt_gate idt[256];
struct limine_smp_response *__get_limine_smp_response(void) { return &response; }
uint64_t __get_limine_hhdm_offset(void) { return 0xffff800000000000ULL; }
void _native_enable_simd(void) {} // CR4 set by boot.S
static void logline(const char *s)
{
    while (*s) __asm__ volatile("outb %b0,$0xe9"::"a"(*s++));
    __asm__ volatile("outb %b0,$0xe9"::"a"('\n'));
}
#define CHECK(x) do { if (!(x)) { logline("FAIL " #x); __asm__ volatile("outl %0,$0xf4"::"a"(1)); } } while (0)
#define WAIT(x) do { unsigned limit=10000000; while (!(x) && --limit) cosmos_pause(); CHECK(limit && (x)); } while (0)
#define LAPIC(off) (*(volatile uint32_t *)(uintptr_t)(0xfee00000u+(off)))
void tick(void)
{
    __cosmos_smp_service_managed(__cosmos_smp_current_logical_cpu_id());
    LAPIC(0xb0)=0;
}
static uint32_t sampled;
static void secondary(uint32_t logical, uintptr_t base, uintptr_t size)
{
    uintptr_t sp;
    __asm__ volatile("mov %%rsp,%0":"=r"(sp));
    CHECK(sp>=base && sp<base+size);
    LAPIC(0xf0)=0x1ff;
    LAPIC(0x80)=0;
    LAPIC(0x3e0)=3;
    LAPIC(0x320)=0x20040;
    LAPIC(0x380)=300000;
    __cosmos_smp_ap_scheduler_ready(logical);
    __asm__ volatile("sti" ::: "memory");
    for(unsigned k=0;k<50000;k++) {
        CHECK(__cosmos_smp_sample_worker()==logical);
    }
    __atomic_add_fetch(&sampled,1u,__ATOMIC_RELEASE);
    for (;;) __asm__ volatile("hlt");
}
static void verify(uint32_t n)
{
    uint64_t e=__cosmos_smp_begin_probe();
    CHECK(e);
    for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
        WAIT(cosmos_mailbox_free(i));
        CHECK(s_cpus[i].digest==cosmos_work(s_cpus[i].processor_id,e));
    }
    logline("PASS native broadcast");
    uint64_t jobs[64], requests[64];
    for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
        jobs[i]=__atomic_load_n(&s_completed_jobs[i],__ATOMIC_ACQUIRE);
        requests[i]=__cosmos_smp_begin_targeted_probe(i);
        CHECK(requests[i]);
    }
    for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
        WAIT(cosmos_mailbox_free(i));
        CHECK(s_cpus[i].finished_epoch==requests[i]);
        CHECK(s_completed_jobs[i]==jobs[i]+1);
        CHECK(s_cpus[i].digest==cosmos_work(s_cpus[i].processor_id,requests[i]));
        CHECK(s_cpus[i].observed_lapic_id==list[i]->lapic_id);
    }
    logline("PASS independent mailboxes and APIC identities");
    e=__cosmos_smp_begin_atomic_probe();
    CHECK(e);
    for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
        WAIT(cosmos_mailbox_free(i));
        CHECK(s_atomic_done[i]==COSMOS_SMP_ATOMIC_ITERATIONS);
    }
    CHECK(__cosmos_smp_atomic_total()==(n-1)*COSMOS_SMP_ATOMIC_ITERATIONS);
    logline("PASS atomic");
    __cosmos_smp_softirq_request_enable();
    for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
        uint64_t before=__cosmos_smp_softirq_received();
        CHECK(__cosmos_smp_softirq_send(i));
        WAIT(cosmos_mailbox_free(i));
        CHECK(__cosmos_smp_softirq_received()==before+1 && s_cpus[i].digest==list[i]->lapic_id);
    }
    logline("PASS software interrupt");
    __cosmos_smp_ipi_request_enable();
    for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
        WAIT(__cosmos_smp_ipi_cpu_ready(i));
        unsigned id=list[i]->lapic_id;
        uint64_t before=__cosmos_smp_ipi_received_for_apic(id);
        e=__cosmos_smp_ipi_send(i);
        CHECK(e);
        WAIT(__cosmos_smp_ipi_received()==e);
        CHECK(__cosmos_smp_ipi_last_apic_id()==id && __cosmos_smp_ipi_received_for_apic(id)==before+1);
    }
    logline("PASS targeted hardware IPI");
    for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
        jobs[i]=__atomic_load_n(&s_completed_jobs[i],__ATOMIC_ACQUIRE);
        e=__cosmos_smp_begin_targeted_probe(i);
        CHECK(e);
        WAIT(cosmos_mailbox_free(i));
        CHECK(s_cpus[i].digest==cosmos_work(s_cpus[i].processor_id,e));
        CHECK(s_completed_jobs[i]==jobs[i]+1 && s_cpus[i].finished_epoch==e);
        for(unsigned j=0;j<n;j++) if(j!=i) CHECK(s_cpus[j].finished_epoch!=e);
    }
    logline("PASS targeted work");
}
void boot(unsigned id)
{
    if(id) {
        cpus[id].goto_address(&cpus[id]);
        __builtin_trap();
    }
    logline("Boot");
    unsigned char extra;
    __asm__ volatile("outb %1,$0x70; inb $0x71,%0":"=a"(extra):"a"((unsigned char)0x5f));
    unsigned n=extra+1u;
    CHECK(n<=64);
    char count[]={(char)(48+n/10),(char)(48+n%10),0}; logline(count);
    response.cpu_count=n;
    response.cpus=list;
    for(unsigned i=0;i<n;i++) {
        cpus[i].lapic_id=i;
        cpus[i].processor_id=20+i;
        list[(i+n/2)%n]=&cpus[i];
    }
    cosmos_set_idt_gate(&idt[0x40],(uintptr_t)timer,8);
    struct cosmos_ipi_idtr table={4095,(uintptr_t)idt};
    __asm__ volatile("lidt %0"::"m"(table):"memory");
    LAPIC(0xf0)=0x1ff;
    __cosmos_smp_start();
    CHECK(__cosmos_runtime_prepare_cpu_blocks()==n);
    if(n>1) {
        LAPIC(0x300)=0xc4500;
        for(unsigned i=0;i<50000;i++) cosmos_pause();
        LAPIC(0x300)=0xc4608;
        WAIT(__cosmos_smp_online_count()==n);
        CHECK(__cosmos_runtime_refresh_native_online()==n);
        for(unsigned i=0;i<n;i++) if(i!=s_bsp_index) {
            CHECK(__cosmos_smp_irq_idtr_base(i)==(uintptr_t)s_ap_test_idt[i]);
            CHECK(__cosmos_smp_irq_idtr_limit(i)==4095);
            CHECK(__cosmos_smp_boot_idt_matches(i));
            uint64_t saved=s_irq_idtr_base[i];
            s_irq_idtr_base[i]=6;
            CHECK(!__cosmos_smp_boot_idt_matches(i));
            s_irq_idtr_base[i]=saved;
        }
    }
    logline("Online");
    CHECK(__cosmos_smp_start_managed(secondary));
    CHECK(__cosmos_smp_sample_worker()==0);
    WAIT(__atomic_load_n(&sampled,__ATOMIC_ACQUIRE)==n-1);
    if(n>1) logline("PASS 50000 live IDT checks per AP under timer load");
    struct cosmos_ipi_idtr wrong={4095,(uintptr_t)s_ap_test_idt[s_bsp_index]};
    if(n>1) {
        __asm__ volatile("lidt %0"::"m"(wrong):"memory");
        CHECK(__cosmos_smp_sample_worker()==UINT32_MAX);
        __asm__ volatile("lidt %0"::"m"(table):"memory");
    }
    logline("PASS handoff and IDT validation");
    if(n>1) for(unsigned r=0;r<PROBE_ROUNDS;r++) verify(n);
    logline("PASS complete");
    __asm__ volatile("outl %0,$0xf4"::"a"(0));
    for(;;) cosmos_pause();
}
