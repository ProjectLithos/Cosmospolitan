using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Timers;
using DevKernel.Shell;

namespace DevKernel.Commands;

internal static partial class SmpCommands
{
    /// <summary>
    /// Native-only AP parking validation. Uses a bounded observation interval
    /// and ALWAYS releases the rendezvous in finally, even after a failure.
    /// This does not stop the managed BSP, the allocator or a managed GC.
    /// </summary>
    private static void NativeParkTest()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        ulong epoch = SmpHardwareDiagnostics.BeginNativePark();
        if (epoch == 0u)
        {
            Write("[SMP PARK] FAIL: CPUs not ready, mailboxes busy or stop already active.");
            return;
        }
        bool success = true;
        try
        {
            TimerManager.Wait(ProbeWaitMs);
            for (uint cpu = 0; cpu < count; cpu++)
            {
                if (cpu == bsp)
                {
                    continue;
                }
                bool arrived = SmpHardwareDiagnostics.NativeParkArrived(cpu) == epoch;
                Write("[SMP PARK] " + (arrived ? "PASS" : "FAIL")
                    + " native AP " + cpu + " rendezvous epoch=" + epoch);
                if (!arrived)
                {
                    success = false;
                }
            }
        }
        finally
        {
            bool released = SmpHardwareDiagnostics.EndNativePark(epoch);
            Write("[SMP PARK] " + (released ? "PASS" : "FAIL") + " release epoch=" + epoch);
            if (!released)
            {
                success = false;
            }
        }
        Write("[SMP PARK] " + (success ? "PASS" : "FAIL")
            + " native stop/resume. Managed GC coordination remains disabled.");
    }

    /// <summary>
    /// Tests nonmoving, bounded AP-owned native heap arenas. Does not imply
    /// NativeAOT managed GC is multi-CPU safe or activate managed AP threads.
    /// </summary>
    private static void NativeHeapTest()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2u || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP HEAP] FAIL: native APs are not all online.");
            return;
        }
        ulong[] baseline = new ulong[(int)count];
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            baseline[(int)cpu] = SmpHardwareDiagnostics.NativeHeapCollections(cpu);
        }
        ulong epoch = SmpHardwareDiagnostics.BeginNativeHeapProbe();
        if (epoch == 0u)
        {
            Write("[SMP HEAP] FAIL: native job mailboxes busy or unavailable.");
            return;
        }
        TimerManager.Wait(ProbeWaitMs);
        bool allPassed = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong collections = SmpHardwareDiagnostics.NativeHeapCollections(cpu);
            ulong allocations = SmpHardwareDiagnostics.NativeHeapAllocations(cpu);
            ulong reclaimed = SmpHardwareDiagnostics.NativeHeapReclamations(cpu);
            uint live = SmpHardwareDiagnostics.NativeHeapLive(cpu);
            bool passed = SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.NativeHeapProbePassed(cpu)
                && collections == baseline[(int)cpu] + 3u
                && allocations == reclaimed
                && live == 0u;
            if (!passed)
            {
                allPassed = false;
            }
            Write("[SMP HEAP] " + (passed ? "PASS" : "FAIL") + " CPU=" + cpu
                + " cycles=" + collections + " allocated=" + allocations
                + " freed=" + reclaimed + " live=" + live);
        }
        Write("[SMP HEAP] " + (allPassed ? "PASS" : "FAIL")
            + " AP-owned native heap isolation. Managed GC remains BSP-only.");
    }

    private static void VerifyGsBinding()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        uint tested = 0;
        uint passed = 0;
        for (uint source = 0; source < count; ++source)
        {
            if (source == bsp)
            {
                continue;
            }
            uint logical = source < bsp ? source + 1u : source;
            uint state = SmpGsDiagnostics.Status(logical);
            bool online = SmpHardwareDiagnostics.HasStarted(source);
            bool ok = online && state == 1u;
            tested++;
            if (ok)
            {
                passed++;
            }
            Write("[SMP GS] " + (ok ? "PASS" : "FAIL") + " logical=" + logical
                + " APIC=" + SmpHardwareDiagnostics.ApicId(source)
                + " native online=" + online + " GS status=" + state);
        }
        if (tested == 0u)
        {
            Write("[SMP GS] SKIP: no application processors detected; BSP GS untouched.");
        }
        else
        {
            Write("[SMP GS] " + (passed == tested ? "PASS" : "FAIL")
                + " verified=" + passed + "/" + tested
                + "; managed AP execution remains DISABLED.");
        }
    }
    /// <summary>
    /// SMP PREREQ v96: separate the already-working native AP baseline from
    /// IDT readiness. We NEVER accept an absent IDT as interrupt-ready.
    /// This audit is read-only: no IDT installs, IF changes or AP managed entry.
    /// </summary>
    private static void AuditNativeCpuPrerequisites()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        if (count == 0u || bsp >= count)
        {
            Write("[SMP PREREQ] FAIL invalid CPU topology.");
            return;
        }

        uint tested = 0u;
        uint nativePassed = 0u;
        uint idtPresent = 0u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }

            // The native Limine record order may differ from BSP-first logical IDs.
            uint logical = cpu < bsp ? cpu + 1u : cpu;
            bool started = SmpHardwareDiagnostics.HasStarted(cpu);
            bool identity = SmpHardwareDiagnostics.ApicId(cpu)
                == SmpHardwareDiagnostics.ObservedApicId(cpu);
            bool gs = SmpGsDiagnostics.Status(logical) == 1u;
            bool snapshot = SmpHardwareDiagnostics.HasInterruptSnapshot(cpu);
            bool apic = SmpHardwareDiagnostics.SupportsLocalApic(cpu);
            bool irqDisabled = snapshot && !SmpHardwareDiagnostics.InterruptFlagAtStartup(cpu);
            ulong idtrBase = SmpHardwareDiagnostics.InterruptTableBase(cpu);
            uint idtrLimit = SmpHardwareDiagnostics.InterruptTableLimit(cpu);
            bool idt = snapshot && idtrBase != 0u && idtrLimit != 0u;

            bool nativeOk = started && identity && gs && snapshot && apic && irqDisabled;
            tested++;
            if (nativeOk)
            {
                nativePassed++;
            }
            if (idt)
            {
                idtPresent++;
            }

            Write("[SMP PREREQ] " + (nativeOk ? "PASS" : "FAIL")
                + " native CPU=" + cpu + " logical=" + logical
                + " online=" + started + " identity=" + identity
                + " GS=" + gs + " LAPIC=" + apic
                + " snapshot=" + snapshot + " IF-disabled=" + irqDisabled);
            Write("[SMP PREREQ] " + (idt ? "PRESENT" : "BLOCKED")
                + " IDTR CPU=" + cpu
                + " base=0x" + idtrBase.ToString("X16")
                + " limit=" + idtrLimit
                + " (presence alone does NOT prove AP-local IDT safety)");
        }

        if (tested == 0u)
        {
            Write("[SMP PREREQ] SKIP no APs discovered (single-CPU configuration).");
        }
        else
        {
            bool nativeAll = nativePassed == tested && online == count;
            Write("[SMP PREREQ] " + (nativeAll ? "PASS" : "FAIL")
                + " native baseline=" + nativePassed + "/" + tested);
            Write("[SMP PREREQ] " + (idtPresent == tested ? "PRESENT" : "BLOCKED")
                + " IDTR snapshots=" + idtPresent + "/" + tested
                + "; independent AP-local IDT/TSS NOT VERIFIED.");
        }
        Write("[SMP PREREQ] Managed AP execution remains DISABLED; interrupt"
            + " handling, exception stacks, scheduler and GC remain unverified.");
    }    /// <summary>
    /// Audit each native AP's startup IDTR snapshot, including distinct ownership
    /// and the expected full 256-entry x64 descriptor-table footprint.
    /// Presence and separation do not prove valid gates, TSS/IST or exception delivery.
    /// Never changes IF, IDTR or any AP's execution state.
    /// </summary>
    private static void AuditNativeApIdt()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || bsp >= count || count > 64u)
        {
            Write("[SMP IDT] FAIL invalid or unsupported CPU topology.");
            return;
        }

        ulong[] bases = new ulong[(int)count];
        uint[] limits = new uint[(int)count];
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            // Read only. Do not inspect memory at IDTR.base, because one bad
            // snapshot must never trigger a page fault from the diagnostic.
            bases[(int)cpu] = SmpHardwareDiagnostics.InterruptTableBase(cpu);
            limits[(int)cpu] = SmpHardwareDiagnostics.InterruptTableLimit(cpu);
        }

        uint total = 0u;
        uint passed = 0u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint logical = cpu < bsp ? cpu + 1u : cpu;
            bool online = SmpHardwareDiagnostics.HasStarted(cpu);
            bool identity = SmpHardwareDiagnostics.ApicId(cpu) == SmpHardwareDiagnostics.ObservedApicId(cpu);
            bool gs = SmpGsDiagnostics.Status(logical) == 1u;
            bool snapshot = SmpHardwareDiagnostics.HasInterruptSnapshot(cpu);
            bool disabled = snapshot && !SmpHardwareDiagnostics.InterruptFlagAtStartup(cpu);
            ulong address = bases[(int)cpu];
            uint limit = limits[(int)cpu];
            // 256 x 16-byte x86-64 IDT gates, limit is size minus one.
            bool layout = address != 0u && limit == 4095u && (address & 15u) == 0u;
            bool separate = address != 0u;
            for (uint other = 0u; other < count; other++)
            {
                if (other != cpu && other != bsp && bases[(int)other] == address)
                {
                    separate = false;
                }
            }
            bool ok = online && identity && gs && disabled && layout && separate;
            total++;
            if (ok)
            {
                passed++;
            }
            Write("[SMP IDT] " + (ok ? "PASS" : "FAIL") + " CPU=" + cpu
                + " logical=" + logical + " GS=" + gs + " identity=" + identity
                + " IF-disabled=" + disabled + " unique=" + separate
                + " layout=" + layout + " base=0x" + address.ToString("X16")
                + " limit=" + limit);
        }
        if (total == 0u)
        {
            Write("[SMP IDT] SKIP single-CPU configuration; no AP-local IDT to check.");
            return;
        }
        bool all = passed == total && SmpHardwareDiagnostics.OnlineCount == count;
        Write("[SMP IDT] " + (all ? "PASS" : "FAIL") + " AP-local IDT snapshots="
            + passed + "/" + total);
        Write("[SMP IDT] TSS/IST, exception delivery, handler correctness and managed APs remain UNVERIFIED/DISABLED.");
    }
    /// <summary>
    /// Read-only GDT, task-register and native stack snapshots. No claim of
    /// working TSS, IST, exception stacks or interrupt delivery is made.
    /// </summary>
    private static void AuditNativeTssPrerequisites()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || bsp >= count || count > 64u)
        {
            Write("[SMP TSS] FAIL unsupported topology.");
            return;
        }
        uint total = 0u;
        uint snapshots = 0u;
        uint withTaskRegister = 0u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong baseAddress = SmpGsDiagnostics.GdtBase(cpu);
            uint limit = SmpGsDiagnostics.GdtLimit(cpu);
            uint taskRegister = SmpGsDiagnostics.TaskRegister(cpu);
            ulong stackPointer = SmpGsDiagnostics.InitialStackPointer(cpu);
            bool snapshot = SmpGsDiagnostics.HasDescriptorSnapshot(cpu);
            bool gdt = snapshot && baseAddress != 0u && limit >= 7u;
            bool stack = snapshot && stackPointer != 0u;
            bool trLoaded = snapshot && (taskRegister & 0xfff8u) != 0u;
            bool ready = SmpHardwareDiagnostics.HasStarted(cpu) && gdt && stack;
            total++;
            if (ready)
            {
                snapshots++;
            }
            if (trLoaded)
            {
                withTaskRegister++;
            }
            Write("[SMP TSS] " + (ready ? "PASS" : "FAIL") + " snapshot CPU=" + cpu
                + " GDT=0x" + baseAddress.ToString("X16") + " limit=" + limit
                + " TR=0x" + taskRegister.ToString("X4")
                + " RSP=0x" + stackPointer.ToString("X16")
                + " TR-loaded=" + trLoaded);
        }
        if (total == 0u)
        {
            Write("[SMP TSS] SKIP single-CPU guest: no secondary CPU.");
            return;
        }
        bool all = snapshots == total && SmpHardwareDiagnostics.OnlineCount == count;
        Write("[SMP TSS] " + (all ? "PASS" : "FAIL")
            + " native descriptor/stack snapshots=" + snapshots + "/" + total);
        Write("[SMP TSS] Task register selectors loaded=" + withTaskRegister + "/" + total
            + "; valid TSS descriptors and IST stacks NOT verified.");
        Write("[SMP TSS] Managed AP execution remains DISABLED.");
    }
    /// <summary>Read-only native AP TSS/IST hardware installation audit.</summary>
    private static void AuditInstalledTss100()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count)
        {
            Write("[SMP IST] FAIL invalid processor topology.");
            return;
        }
        uint passed = 0u;
        uint checkedCpus = 0u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            checkedCpus++;
            uint status = SmpGsDiagnostics.TssStatus(cpu);
            uint selector = SmpGsDiagnostics.TssSelector(cpu);
            ulong gdt = SmpGsDiagnostics.TssGdtBase(cpu);
            bool ok = status == 1u && selector >= 8u && (selector & 7u) == 0u
                && gdt != 0u && SmpHardwareDiagnostics.HasStarted(cpu);
            for (uint slot = 0u; slot < 4u; slot++)
            {
                ulong top = SmpGsDiagnostics.IstStackTop(cpu, slot);
                if (top == 0u || (top & 15u) != 0u)
                {
                    ok = false;
                }
                for (uint previous = 0u; previous < cpu; previous++)
                {
                    if (previous != bsp && top == SmpGsDiagnostics.IstStackTop(previous, slot))
                    {
                        ok = false;
                    }
                }
            }
            if (ok)
            {
                passed++;
            }
            Write("[SMP IST] " + (ok ? "PASS" : "FAIL") + " CPU=" + cpu
                + " TSS status=" + status + " TR=0x" + selector.ToString("X4")
                + " GDT=0x" + gdt.ToString("X16")
                + " IST1=0x" + SmpGsDiagnostics.IstStackTop(cpu, 0u).ToString("X16")
                + " IST2=0x" + SmpGsDiagnostics.IstStackTop(cpu, 1u).ToString("X16")
                + " IST3=0x" + SmpGsDiagnostics.IstStackTop(cpu, 2u).ToString("X16")
                + " IST4=0x" + SmpGsDiagnostics.IstStackTop(cpu, 3u).ToString("X16"));
        }
        if (checkedCpus == 0u)
        {
            Write("[SMP IST] SKIP: single CPU, no AP TSS to verify.");
            return;
        }
        bool all = passed == checkedCpus && SmpHardwareDiagnostics.OnlineCount == count;
        Write("[SMP IST] " + (all ? "PASS" : "FAIL") + " TSS/IST installed=" + passed + "/" + checkedCpus);
        Write("[SMP IST] IST hardware snapshots do not prove exception dispatch or managed GC safety.");
    }
    /// <summary>
    /// Cross-AP TSS/IST isolation audit. This is read-only; it validates
    /// snapshots but does not trigger faults or enable managed AP execution.
    /// </summary>
    private static void AuditIstIsolation102()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count || online != count)
        {
            Write("[SMP IST VERIFY] FAIL invalid or incomplete native topology.");
            return;
        }
        if (count == 1u)
        {
            Write("[SMP IST VERIFY] SKIP: one CPU; no application processors to audit.");
            return;
        }

        const ulong StackSize = 16384u;
        ulong[] stackTops = new ulong[(int)(count * 4u)];
        uint passed = 0u;
        uint checkedCpus = 0u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            checkedCpus++;
            uint state = SmpGsDiagnostics.TssStatus(cpu);
            uint selector = SmpGsDiagnostics.TssSelector(cpu);
            ulong gdt = SmpGsDiagnostics.TssGdtBase(cpu);
            ulong idt = SmpHardwareDiagnostics.InterruptTableBase(cpu);
            uint limit = SmpHardwareDiagnostics.InterruptTableLimit(cpu);
            bool valid = state == 1u && SmpGsDiagnostics.Status(cpu) == 1u
                && SmpHardwareDiagnostics.HasStarted(cpu)
                && SmpHardwareDiagnostics.ObservedApicId(cpu) == SmpHardwareDiagnostics.ApicId(cpu)
                && selector >= 8u && (selector & 7u) == 0u
                && gdt != 0u && idt != 0u && limit == 4095u
                && !SmpHardwareDiagnostics.InterruptFlagAtStartup(cpu);

            for (uint previous = 0u; previous < cpu; previous++)
            {
                if (previous != bsp && gdt == SmpGsDiagnostics.TssGdtBase(previous))
                {
                    valid = false;
                }
            }
            for (uint slot = 0u; slot < 4u; slot++)
            {
                ulong top = SmpGsDiagnostics.IstStackTop(cpu, slot);
                stackTops[(int)(cpu * 4u + slot)] = top;
                if (top < StackSize || (top & 15u) != 0u)
                {
                    valid = false;
                    continue;
                }
                // Enforce non-overlap across ALL four ISTs on ALL APs.
                // The source declares 16KiB per stack, ending at 'top'.
                for (uint earlierCpu = 0u; earlierCpu <= cpu; earlierCpu++)
                {
                    if (earlierCpu == bsp)
                    {
                        continue;
                    }
                    uint earlierSlots = earlierCpu == cpu ? slot : 4u;
                    for (uint earlierSlot = 0u; earlierSlot < earlierSlots; earlierSlot++)
                    {
                        ulong earlierTop = stackTops[(int)(earlierCpu * 4u + earlierSlot)];
                        if (earlierTop < StackSize)
                        {
                            valid = false;
                            continue;
                        }
                        // Two half-open 16KiB ranges overlap iff each end
                        // exceeds the other's start. Subtract only after the
                        // preceding lower-bound checks to avoid underflow.
                        if (top > earlierTop - StackSize && earlierTop > top - StackSize)
                        {
                            valid = false;
                        }
                    }
                }
            }
            if (valid)
            {
                passed++;
            }
            Write("[SMP IST VERIFY] " + (valid ? "PASS" : "FAIL") + " CPU=" + cpu
                + " TSS=" + state + " TR=0x" + selector.ToString("X4")
                + " GDT=0x" + gdt.ToString("X16")
                + " IDT=0x" + idt.ToString("X16") + " limit=" + limit);
        }
        Write("[SMP IST VERIFY] " + (passed == checkedCpus ? "PASS" : "FAIL")
            + " disjoint TSS/GDT/IST snapshots=" + passed + "/" + checkedCpus);
        Write("[SMP IST VERIFY] This does not verify live exception stack switching or managed GC.");
    }
}
