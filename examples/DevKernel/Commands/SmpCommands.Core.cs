using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Timers;
using DevKernel.Shell;

namespace DevKernel.Commands;

internal static partial class SmpCommands
{
    public static void Print()
    {
        Write("[SMP] Limine CPUs discovered=" + SmpHardwareDiagnostics.DiscoveredCount
            + " native online=" + SmpHardwareDiagnostics.OnlineCount
            + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);

        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        for (uint i = 0; i < count; i++)
        {
            Write("[SMP] record " + i
                + " processor=" + SmpHardwareDiagnostics.ProcessorId(i)
                + " LAPIC=" + SmpHardwareDiagnostics.ApicId(i)
                + " native started=" + SmpHardwareDiagnostics.HasStarted(i)
                + " CPU-reported LAPIC=" + SmpHardwareDiagnostics.ObservedApicId(i)
                + " completed epoch=" + SmpHardwareDiagnostics.CompletedEpoch(i));
        }

        if (SchedulerDiagnostics.CpuCount < SmpHardwareDiagnostics.OnlineCount)
        {
            Write("[SMP] WARNING: native APs online but managed scheduling is still BSP-only.");
        }
    }

    /// <summary>
    /// Read-only interrupt bring-up audit; successful snapshots are not proof
    /// that secondary CPUs can receive an interrupt.
    /// </summary>
    public static bool InterruptInfo()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL irq capabilities: not all discovered CPUs are online.");
            return false;
        }

        bool success = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            bool snapshot = SmpHardwareDiagnostics.HasInterruptSnapshot(cpu);
            bool apic = SmpHardwareDiagnostics.SupportsLocalApic(cpu);
            bool identity = SmpHardwareDiagnostics.ObservedApicId(cpu) == SmpHardwareDiagnostics.ApicId(cpu);
            // The BSP can be sampled before its final IDT has been installed.
            bool bootstrap = cpu == SmpHardwareDiagnostics.BootstrapCpuIndex;
            bool tableMatches = !bootstrap && BootIdtMatches(cpu) == 1u;
            bool ok = snapshot && apic && identity && (bootstrap || tableMatches);
            if (!ok)
            {
                success = false;
            }
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " irq-discovery CPU=" + cpu
                + " APIC=" + apic + " x2APIC=" + SmpHardwareDiagnostics.SupportsX2Apic(cpu)
                + " IDTR.base=0x" + SmpHardwareDiagnostics.InterruptTableBase(cpu).ToString("X16")
                + " IDTR.limit=" + SmpHardwareDiagnostics.InterruptTableLimit(cpu)
                + " IF=" + SmpHardwareDiagnostics.InterruptFlagAtStartup(cpu)
                + " CPU identity=" + identity
                + " boot IDT=" + (bootstrap ? "early BSP snapshot" : tableMatches ? "matches" : "MISMATCH"));
        }
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " startup interrupt snapshot and CPU identities.");
        return success;
    }

    public static void Probe()
    {
        uint discovered = SmpHardwareDiagnostics.DiscoveredCount;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        if (discovered < 2 || online < 2)
        {
            Write("[SMP] FAIL: no secondary CPUs executing native code.");
            return;
        }

        ulong epoch = SmpHardwareDiagnostics.BeginProbe();
        if (epoch == 0)
        {
            Write("[SMP] FAIL: native mailboxes busy or no APs available.");
            return;
        }
        TimerManager.Wait(ProbeWaitMs);
        int completed = 0;
        for (uint i = 0; i < discovered; i++)
        {
            ulong done = SmpHardwareDiagnostics.CompletedEpoch(i);
            if (i == SmpHardwareDiagnostics.BootstrapCpuIndex || !SmpHardwareDiagnostics.HasStarted(i))
            {
                continue;
            }
            if (done == epoch)
            {
                ulong actual = SmpHardwareDiagnostics.Digest(i);
                ulong expectedDigest = SmpHardwareDiagnostics.ExpectedDigest(i, epoch);
                if (actual == expectedDigest
                    && SmpHardwareDiagnostics.ApicId(i) == SmpHardwareDiagnostics.ObservedApicId(i))
                {
                    completed++;
                }
                Write("[SMP] AP record " + i + " completed epoch " + done
                    + " digest=0x" + actual.ToString("X16")
                    + " expected=0x" + expectedDigest.ToString("X16")
                    + " CPU identity=" + SmpHardwareDiagnostics.ObservedApicId(i)
                    + (actual == expectedDigest
                        && SmpHardwareDiagnostics.ApicId(i) == SmpHardwareDiagnostics.ObservedApicId(i)
                        ? " PASS" : " FAIL"));
            }
        }

        int expected = (int)online - 1;
        Write("[SMP] " + (completed >= expected ? "PASS" : "FAIL")
            + " native AP execution: completed=" + completed + " expected=" + expected);
        Write("[SMP] Managed SMP remains separate: scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>Exercise one outstanding request per AP with no silent overwrite.</summary>
    private static void Mailboxes()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL: not all processors are online.");
            return;
        }
        // Queue each CPU independently without waiting after each submission.
        ulong[] epochs = new ulong[(int)count];
        ulong[] jobsBefore = new ulong[(int)count];
        int queued = 0;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            jobsBefore[(int)cpu] = SmpHardwareDiagnostics.CompletedJobs(cpu);
            epochs[(int)cpu] = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
            if (epochs[(int)cpu] != 0)
            {
                queued++;
            }
        }
        TimerManager.Wait(ProbeWaitMs);
        int passed = 0;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong epoch = epochs[(int)cpu];
            bool ok = epoch != 0
                && SmpHardwareDiagnostics.PendingEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.CompletedJobs(cpu) == jobsBefore[(int)cpu] + 1
                && SmpHardwareDiagnostics.Digest(cpu) == SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch)
                && SmpHardwareDiagnostics.ObservedApicId(cpu) == SmpHardwareDiagnostics.ApicId(cpu);
            if (ok)
            {
                passed++;
            }
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " mailbox CPU=" + cpu
                + " epoch=" + epoch + " hardware-APIC=" + SmpHardwareDiagnostics.ObservedApicId(cpu));
        }
        Write("[SMP] MAILBOX SUMMARY queued=" + queued + " passed=" + passed
            + " expected=" + (count - 1) + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>Checks deterministic output and affinity on each AP, repeatedly.</summary>
    private static void Stress()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL: Not all native CPUs are online.");
            return;
        }

        int passed = 0;
        int failed = 0;
        for (int round = 0; round < 4; round++)
        {
            for (uint cpu = 0; cpu < count; cpu++)
            {
                if (cpu == bsp)
                {
                    continue;
                }
                ulong before = SmpHardwareDiagnostics.CompletedJobs(cpu);
                ulong epoch = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
                if (epoch == 0)
                {
                    failed++;
                    Write("[SMP] FAIL: CPU " + cpu + " refused targeted dispatch.");
                    continue;
                }
                TimerManager.Wait(ProbeWaitMs);
                ulong actual = SmpHardwareDiagnostics.Digest(cpu);
                bool ok = SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                    && SmpHardwareDiagnostics.CompletedJobs(cpu) == before + 1
                    && actual == SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch);
                for (uint other = 0; other < count; other++)
                {
                    if (other != cpu && other != bsp
                        && SmpHardwareDiagnostics.CompletedEpoch(other) == epoch)
                    {
                        ok = false;
                    }
                }
                if (ok)
                {
                    passed++;
                }
                else
                {
                    failed++;
                }
                Write("[SMP] " + (ok ? "PASS" : "FAIL") + " round=" + (round + 1)
                    + " CPU=" + cpu + " epoch=" + epoch + " completed-jobs="
                    + SmpHardwareDiagnostics.CompletedJobs(cpu));
            }
        }
        Write("[SMP] STRESS SUMMARY passed=" + passed + " failed=" + failed
            + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>
    /// Verifies a single atomic counter under concurrent native AP writes.
    /// All writes are performed on APs; BSP only checks the final answer.
    /// </summary>
    public static bool AtomicTest()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL atomic: all discovered APs must be online.");
            return false;
        }
        ulong epoch = SmpHardwareDiagnostics.BeginAtomicProbe();
        if (epoch == 0)
        {
            Write("[SMP] FAIL atomic: native AP mailboxes are busy.");
            return false;
        }
        TimerManager.Wait(ProbeWaitMs);
        uint workers = 0;
        bool success = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            workers++;
            bool ok = SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.AtomicContribution(cpu) == SmpHardwareDiagnostics.AtomicIterations
                && SmpHardwareDiagnostics.ApicId(cpu) == SmpHardwareDiagnostics.ObservedApicId(cpu);
            if (!ok)
            {
                success = false;
            }
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " atomic CPU=" + cpu
                + " contribution=" + SmpHardwareDiagnostics.AtomicContribution(cpu)
                + " completed epoch=" + SmpHardwareDiagnostics.CompletedEpoch(cpu));
        }
        ulong expected = (ulong)workers * SmpHardwareDiagnostics.AtomicIterations;
        ulong actual = SmpHardwareDiagnostics.AtomicTotal;
        success = success && actual == expected;
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " atomic shared memory: observed=" + actual + " expected=" + expected
            + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
        return success;
    }


    /// <summary>
    /// Verify software interrupt dispatch and IRETQ on every native AP.
    /// Unlike smpipi, this never changes APIC mode or enables external IRQs.
    /// </summary>
    public static bool SoftwareInterruptTest()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL software IRQ: APs not all online.");
            return false;
        }
        SmpHardwareDiagnostics.EnableSoftwareInterruptTest();
        TimerManager.Wait(ProbeWaitMs);
        bool success = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            if (!SmpHardwareDiagnostics.IsSoftwareInterruptReady(cpu))
            {
                Write("[SMP] FAIL software IRQ: CPU=" + cpu + " did not install its IDT.");
                success = false;
                continue;
            }
            ulong previous = SmpHardwareDiagnostics.SoftwareInterruptCount;
            ulong epoch = SmpHardwareDiagnostics.RequestSoftwareInterrupt(cpu);
            if (epoch == 0)
            {
                Write("[SMP] FAIL software IRQ: mailbox busy or invalid CPU=" + cpu);
                success = false;
                continue;
            }
            TimerManager.Wait(ProbeWaitMs);
            ulong actual = SmpHardwareDiagnostics.SoftwareInterruptCount;
            uint observedId = SmpHardwareDiagnostics.ObservedApicId(cpu);
            ulong returnedId = SmpHardwareDiagnostics.Digest(cpu);
            uint expectedId = SmpHardwareDiagnostics.ApicId(cpu);
            bool ok = SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && actual == previous + 1u && returnedId == observedId
                && returnedId == expectedId;
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " software IRQ CPU=" + cpu
                + " handler count=" + actual + " expected=" + (previous + 1u)
                + " APIC=" + returnedId + " expected APIC=" + expectedId);
            if (!ok)
            {
                success = false;
                break;
            }
        }
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " AP-local software interrupts (INT 0xF2).");
        return success;
    }

    /// <summary>
    /// Opt-in test of actual AP-local interrupt delivery. In contrast to
    /// smpirq (read-only), this arms a dedicated AP IDT and sends fixed IPIs.
    /// The routine does not modify the APIC mode, start managed AP threads,
    /// or claim that timer-driven scheduling has been implemented.
    /// </summary>
    public static bool InterruptDelivery()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL IPI: secondary processors not all online.");
            return false;
        }
        if (!SmpHardwareDiagnostics.IsIpiTestSupported)
        {
            Write("[SMP] SKIP IPI: no safely mapped, enabled xAPIC or x2APIC controller on the BSP.");
            return false;
        }
        // This is deliberately opt-in, not a startup action.
        SmpHardwareDiagnostics.EnableIpiTest();
        TimerManager.Wait(ProbeWaitMs);
        bool success = true;
        ulong spuriousBefore = SmpHardwareDiagnostics.IpiSpuriousReceivedCount;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            if (!SmpHardwareDiagnostics.IsIpiTestReady(cpu))
            {
                Write("[SMP] FAIL IPI: CPU=" + cpu + " did not confirm IPI readiness.");
                success = false;
                continue;
            }
            uint expectedId = SmpHardwareDiagnostics.ApicId(cpu);
            ulong targetBefore = SmpHardwareDiagnostics.IpiReceivedForApicId(expectedId);
            ulong expected = SmpHardwareDiagnostics.SendTestIpi(cpu);
            if (expected == 0)
            {
                Write("[SMP] FAIL IPI: CPU=" + cpu + " did not accept a targeted IPI.");
                success = false;
                continue;
            }
            TimerManager.Wait(ProbeWaitMs);
            ulong observed = SmpHardwareDiagnostics.IpiReceivedCount;
            uint actualId = SmpHardwareDiagnostics.LastIpiReceiverApicId;
            ulong targetAfter = SmpHardwareDiagnostics.IpiReceivedForApicId(expectedId);
            // The target-indexed counter is tracked for APIC IDs 0..255.
            // For wider x2APIC identities, retain the global+identity check.
            bool targeted = expectedId >= 256u || targetAfter == targetBefore + 1u;
            bool ok = observed == expected && actualId == expectedId && targeted;
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " IPI CPU=" + cpu
                + " delivery=" + observed + "/" + expected
                + " receiver APIC=" + actualId + " expected APIC=" + expectedId
                + " target count=" + targetBefore + "->" + targetAfter
                + (expectedId >= 256u ? " (untracked wide APIC ID)" : ""));
            if (!ok)
            {
                success = false;
                // Do not issue further IPIs if an earlier request is unacknowledged.
                break;
            }
        }
        Write("[SMP] Spurious APIC vectors=" + SmpHardwareDiagnostics.IpiSpuriousReceivedCount
            + " (before=" + spuriousBefore + ").");
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " targeted hardware IPI delivery (vector 0xF1).");
        return success;
    }

    /// <summary>Read-only interrupt statistics. Never arms or sends an IPI.</summary>
    public static void PrintIpiStatistics()
    {
        Write("[SMP IPI] Hardware test acknowledgements=" + SmpHardwareDiagnostics.IpiReceivedCount
            + " spurious vectors=" + SmpHardwareDiagnostics.IpiSpuriousReceivedCount);
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            uint apicId = SmpHardwareDiagnostics.ApicId(cpu);
            string received = apicId < 256u
                ? SmpHardwareDiagnostics.IpiReceivedForApicId(apicId).ToString()
                : "untracked (wide APIC ID)";
            Write("[SMP IPI] CPU=" + cpu + " APIC=" + apicId
                + " ready=" + SmpHardwareDiagnostics.IsIpiTestReady(cpu)
                + " received=" + received);
        }
        Write("[SMP IPI] Counters are native diagnostics, not proof of managed SMP.");
    }

    /// <summary>
    /// End-to-end validation of native AP work with no implicit hardware IPI
    /// activation. This is deliberately separate from smpipi: interrupt
    /// enablement always requires a dedicated user command.
    /// </summary>
    public static bool VerifyNativeSmp()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        Write("[SMP VERIFY] CPUs discovered=" + count + " native online=" + online
            + " managed scheduler=" + SchedulerDiagnostics.CpuCount);
        if (count == 0u || count > 64u || online != count || bsp >= count)
        {
            Write("[SMP VERIFY] FAIL topology; require 1..64 discovered CPUs, every CPU online and a valid BSP index.");
            return false;
        }
        bool passed = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            bool ok = SmpHardwareDiagnostics.HasStarted(cpu)
                && SmpHardwareDiagnostics.ApicId(cpu) == SmpHardwareDiagnostics.ObservedApicId(cpu)
                && SmpHardwareDiagnostics.HasInterruptSnapshot(cpu)
                && SmpHardwareDiagnostics.SupportsLocalApic(cpu);
            Write("[SMP VERIFY] " + (ok ? "PASS" : "FAIL") + " CPU=" + cpu
                + " APIC=" + SmpHardwareDiagnostics.ApicId(cpu)
                + " completed jobs=" + SmpHardwareDiagnostics.CompletedJobs(cpu));
            if (!ok)
            {
                passed = false;
            }
        }
        if (!passed)
        {
            return false;
        }

        // A one-CPU machine has no application processors to dispatch work to.
        // Passing the topology baseline is not evidence of multicore execution.
        // Do not attempt an AP mailbox or atomic probe with zero AP workers.
        if (count == 1u)
        {
            Write("[SMP VERIFY] PASS uniprocessor topology; AP workloads NOT APPLICABLE (0 secondary CPUs).");
            Write("[SMP VERIFY] Managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount
                + "; multicore managed scheduling NOT verified.");
            return true;
        }

        // Issue one targeted job for each AP, then verify actual digest and
        // monotonically increasing completed-job counts at the destination.
        ulong[] epochs = new ulong[(int)count];
        ulong[] before = new ulong[(int)count];
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            before[(int)cpu] = SmpHardwareDiagnostics.CompletedJobs(cpu);
            epochs[(int)cpu] = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
            if (epochs[(int)cpu] == 0u)
            {
                Write("[SMP VERIFY] FAIL busy mailbox CPU=" + cpu);
                passed = false;
            }
        }
        TimerManager.Wait(ProbeWaitMs);
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong epoch = epochs[(int)cpu];
            bool ok = epoch != 0u
                && SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.CompletedJobs(cpu) == before[(int)cpu] + 1u
                && SmpHardwareDiagnostics.Digest(cpu) == SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch);
            Write("[SMP VERIFY] " + (ok ? "PASS" : "FAIL")
                + " targeted native execution CPU=" + cpu);
            if (!ok)
            {
                passed = false;
            }
        }
        if (!passed)
        {
            return false;
        }
        // All AP mailboxes must be free before the shared atomic probe.
        ulong atomicEpoch = SmpHardwareDiagnostics.BeginAtomicProbe();
        if (atomicEpoch == 0u)
        {
            Write("[SMP VERIFY] FAIL cannot start shared atomic workload.");
            return false;
        }
        TimerManager.Wait(ProbeWaitMs);
        ulong expectedTotal = 0u;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            bool ok = SmpHardwareDiagnostics.CompletedEpoch(cpu) == atomicEpoch
                && SmpHardwareDiagnostics.AtomicContribution(cpu) == SmpHardwareDiagnostics.AtomicIterations;
            if (!ok)
            {
                passed = false;
            }
            expectedTotal += SmpHardwareDiagnostics.AtomicIterations;
            Write("[SMP VERIFY] " + (ok ? "PASS" : "FAIL") + " native atomic CPU=" + cpu);
        }
        bool totalOk = SmpHardwareDiagnostics.AtomicTotal == expectedTotal;
        if (!totalOk)
        {
            passed = false;
        }
        Write("[SMP VERIFY] " + (totalOk ? "PASS" : "FAIL")
            + " shared atomic total=" + SmpHardwareDiagnostics.AtomicTotal
            + " expected=" + expectedTotal);
        Write("[SMP VERIFY] " + (passed ? "PASS" : "FAIL")
            + " native SMP verification. No hardware IPI was sent or enabled.");
        return passed;
    }

}
