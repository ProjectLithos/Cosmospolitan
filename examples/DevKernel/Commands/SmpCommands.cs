using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Timers;
using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>
/// Native and managed multicore diagnostics.
/// </summary>
internal static partial class SmpCommands
{
    private const uint ProbeWaitMs = 300;

    public static void Register(CommandShell shell)
    {
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpendure",
            Usage = "smpendure",
            Description = "Run 100 equal-load rounds with worker churn, GC and multicore checks",
            Execute = static (context, args) => SoakProbe(true),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpmigrate",
            Usage = "smpmigrate",
            Description = "Move a managed worker across every CPU and back",
            Execute = static (context, args) => MigrationProbe(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpsoak",
            Usage = "smpsoak",
            Description = "Exercise uneven managed work, lock contention and repeated collection",
            Execute = static (context, args) => SoakProbe(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpthreads",
            Usage = "smpthreads",
            Description = "Exercise managed threads, thread statics and GC across scheduler CPUs",
            Execute = static (context, args) => ManagedThreads(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpgcboundary",
            Usage = "smpgcboundary",
            Description = "Verify AP native park-stack rendezvous; does not start managed GC",
            Execute = static (context, args) => ParkContext110(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpattach",
            Usage = "smpattach",
            Description = "Verify AP-owned native thread contexts; managed attachment remains disabled",
            Execute = static (context, args) => NativeThreadContext109(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpmanaged",
            Usage = "smpmanaged",
            Description = "Inspect native AP handoff ownership and managed-runtime entry gates",
            Execute = static (context, args) => ManagedHandoff108(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpdispatch",
            Usage = "smpdispatch",
            Description = "Verify normalized vector/error-code records from real AP breakpoint exceptions",
            Execute = static (context, args) => ExceptionRecord107(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpframe",
            Usage = "smpframe",
            Description = "Opt-in capture and verify the actual native AP breakpoint exception return frame",
            Execute = static (context, args) => ExceptionFrame105(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpbplive",
            Usage = "smpbplive",
            Description = "Opt-in nested breakpoint exception with actual IST6 stack-switch proof",
            Execute = static (context, args) => LiveBreakpoint104(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpistlive",
            Usage = "smpistlive",
            Description = "Opt-in real INT F2 test on each AP dedicated IST5 exception-test stack",
            Execute = static (context, args) => LiveIstTest103(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpistverify",
            Usage = "smpistverify",
            Description = "Audit all native AP TSS, distinct GDTs and disjoint IST stack ranges",
            Execute = static (context, args) => AuditIstIsolation102(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpist",
            Usage = "smpist",
            Description = "Verify AP-local TSS, GDT selector and four dedicated exception stacks",
            Execute = static (context, args) => AuditInstalledTss100(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smptss",
            Usage = "smptss",
            Description = "Inspect AP GDT, task register and stack prerequisites (read-only)",
            Execute = static (context, args) => AuditNativeTssPrerequisites(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpidt",
            Usage = "smpidt",
            Description = "Read-only AP-local IDT ownership and layout audit (not exception delivery)",
            Execute = static (context, args) => AuditNativeApIdt(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpprereq",
            Usage = "smpprereq",
            Description = "Audit native AP GS and interrupt snapshots without enabling IRQs",
            Execute = static (context, args) => AuditNativeCpuPrerequisites(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpgs",
            Usage = "smpgs",
            Description = "Verify AP CPU-local GS-relative memory reads",
            Execute = static (context, args) => VerifyGsBinding(),
        });
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpheap",
            Usage = "smpheap",
            Description = "Test independent native per-CPU fixed-slot heap reclamation (not managed GC)",
            Execute = static (context, args) => NativeHeapTest(),
        }, new ShellCommand
        {
            Name = "smpinfo",
            Usage = "smpinfo",
            Description = "Report physical AP startup versus managed scheduler CPU support",
            Execute = static (context, args) => Print(),
        }, new ShellCommand
        {
            Name = "smpstress",
            Usage = "smpstress",
            Description = "Run four rounds of CPU-targeted native arithmetic with digest validation",
            Execute = static (context, args) => Stress(),
        }, new ShellCommand
        {
            Name = "smpmailbox",
            Usage = "smpmailbox",
            Description = "Dispatch independent AP jobs and verify busy-mailbox rejection",
            Execute = static (context, args) => Mailboxes(),
        }, new ShellCommand
        {
            Name = "smpatomic",
            Usage = "smpatomic",
            Description = "Verify atomic shared memory increments from all native application processors",
            Execute = static (context, args) => AtomicTest(),
        }, new ShellCommand
        {
            Name = "smpirq",
            Usage = "smpirq",
            Description = "Read AP-local interrupt capability, IDTR and IF snapshots (no IPIs sent)",
            Execute = static (context, args) => InterruptInfo(),
        }, new ShellCommand
        {
            Name = "smpsoftirq",
            Usage = "smpsoftirq",
            Description = "Verify AP-local software interrupt handlers without enabling external IRQs",
            Execute = static (context, args) => SoftwareInterruptTest(),
        }, new ShellCommand
        {
            Name = "smpipi",
            Usage = "smpipi",
            Description = "Opt-in xAPIC/x2APIC hardware IPI delivery to each native AP (experimental)",
            Execute = static (context, args) => InterruptDelivery(),
        }, new ShellCommand
        {
            Name = "smpipistats",
            Usage = "smpipistats",
            Description = "Read per-destination native hardware IPI and spurious-vector counters",
            Execute = static (context, args) => PrintIpiStatistics(),
        }, new ShellCommand
        {
            Name = "smppark",
            Usage = "smppark",
            Description = "Test native AP stop/resume rendezvous (not managed GC)",
            Execute = static (context, args) => NativeParkTest(),
        }, new ShellCommand
        {
            Name = "smpverify",
            Usage = "smpverify",
            Description = "Verify native AP topology, mailboxes, arithmetic, atomics and interrupt prerequisites",
            Execute = static (context, args) => VerifyNativeSmp(),
        }, new ShellCommand
        {
            Name = "smpprobe",
            Usage = "smpprobe",
            Description = "Dispatch native arithmetic to secondary processors (non-destructive)",
            Execute = static (context, args) => Probe(),
        });
    }

}
