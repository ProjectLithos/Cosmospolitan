using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Timers;
using DevKernel.Shell;

namespace DevKernel.Commands;

internal static partial class SmpCommands
{
    [ThreadStatic]
    private static int t_threadMarker;

    [DllImport("*", EntryPoint = "__cosmos_smp_current_logical_cpu_id")]
    [SuppressGCTransition]
    private static extern uint CurrentLogicalCpu();

    [DllImport("*", EntryPoint = "__cosmos_smp_sample_worker")]
    [SuppressGCTransition]
    internal static extern uint SampleWorkerCpu();

    [DllImport("*", EntryPoint = "__cosmos_smp_boot_idt_matches")]
    [SuppressGCTransition]
    private static extern uint BootIdtMatches(uint index);

    private static void ManagedThreads()
    {
        uint cpuCount = SchedulerDiagnostics.CpuCount;
        if (cpuCount < 2)
        {
            Write("[SMP THREADS] FAIL: at least two scheduler CPUs are required.");
            return;
        }

        if (cpuCount > 64 || cpuCount != SmpHardwareDiagnostics.DiscoveredCount)
        {
            Write("[SMP THREADS] FAIL inconsistent CPU topology");
            return;
        }
        Write("[SMP THREADS] Starting thread-local storage and GC checks");
        var workers = new Thread[cpuCount * 2];
        var seen = new int[cpuCount];
        int release = 0;
        int failures = 0;
        int exercising = 0;
        int collectOnAp = 0;

        for (int i = 0; i < workers.Length; i++)
        {
            int marker = i + 1;
            workers[i] = new Thread(() =>
            {
                if (t_threadMarker != 0)
                {
                    Interlocked.Increment(ref failures);
                }

                t_threadMarker = marker;
                var root = new int[64];
                root[marker % root.Length] = marker;
                uint cpu = SampleWorkerCpu();
                if (cpu < cpuCount)
                {
                    Volatile.Write(ref seen[cpu], 1);
                }

                if (cpu >= cpuCount)
                {
                    Interlocked.Increment(ref failures);
                }
                long workerDeadline = Stopwatch.GetTimestamp() + 20 * Stopwatch.Frequency;
                Interlocked.Increment(ref exercising);
                while (Volatile.Read(ref release) == 0)
                {
                    if (Stopwatch.GetTimestamp() >= workerDeadline)
                    {
                        Interlocked.Increment(ref failures);
                        break;
                    }
                    cpu = CurrentLogicalCpu();
                    if (cpu != 0 && cpu < cpuCount && Interlocked.CompareExchange(ref collectOnAp, 2, 1) == 1)
                    {
                        GC.Collect();
                        Volatile.Write(ref collectOnAp, 3);
                    }

                    var temporary = new byte[256];
                    temporary[0] = (byte)marker;
                    GC.KeepAlive(temporary);
                    Thread.SpinWait(2048);
                }

                Thread.Sleep(2);
                if (t_threadMarker != marker || root[marker % root.Length] != marker)
                {
                    Interlocked.Increment(ref failures);
                }

                GC.KeepAlive(root);
            });
            workers[i].Start();
        }

        long deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        while (Volatile.Read(ref exercising) != workers.Length && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(1);
        }

        int collections = GC.CollectionCount(0);
        try
        {
            Write("[SMP THREADS] Requesting controller collection");
            GC.Collect();
            Write("[SMP THREADS] Requesting secondary CPU collection");
            Volatile.Write(ref collectOnAp, 1);
            deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            while (Volatile.Read(ref collectOnAp) != 3 && Stopwatch.GetTimestamp() < deadline)
            {
                Thread.Sleep(1);
            }
        }
        finally
        {
            Volatile.Write(ref release, 1);
        }

        foreach (Thread worker in workers)
        {
            if (!worker.Join(5000))
            {
                Interlocked.Increment(ref failures);
            }
        }

        int covered = 0;
        for (int cpu = 0; cpu < seen.Length; cpu++)
        {
            covered += Volatile.Read(ref seen[cpu]);
        }

        int collected = GC.CollectionCount(0) - collections;
        bool passed = covered == cpuCount && exercising == workers.Length && failures == 0 &&
            collected >= 2 && collectOnAp == 3;
        Write($"[SMP THREADS] {(passed ? "PASS" : "FAIL")} CPUs={covered}/{cpuCount} workers={exercising}/{workers.Length} collections={collected} AP collection={collectOnAp == 3} failures={failures}");
    }

    /// <summary>Opt-in native AP stack snapshot at a park boundary; not a GC safepoint.</summary>
    private static void ParkContext110()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2u || count > 64u || bsp >= count ||
            SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP GC BOUNDARY] FAIL: incomplete native AP topology.");
            return;
        }
        ulong epoch = SmpHardwareDiagnostics.BeginNativePark();
        if (epoch == 0uL)
        {
            Write("[SMP GC BOUNDARY] FAIL: APs busy or native park gate unavailable.");
            return;
        }
        uint passed = 0u;
        bool releaseSucceeded = false;
        try
        {
            TimerManager.Wait(ProbeWaitMs);
            for (uint cpu = 0u; cpu < count; cpu++)
            {
                if (cpu == bsp)
                {
                    continue;
                }
                uint logical = cpu < bsp ? cpu + 1u : cpu;
                bool arrived = SmpHardwareDiagnostics.NativeParkArrived(cpu) == epoch;
                bool context = SmpGsDiagnostics.ParkState110(logical) == 1u &&
                    SmpGsDiagnostics.ParkEntered110(logical) == epoch &&
                    SmpGsDiagnostics.ParkExited110(logical) == 0uL &&
                    SmpGsDiagnostics.ParkStack110(logical) != 0uL &&
                    !SmpGsDiagnostics.ManagedApEntryAllowed108(logical);
                bool ok = arrived && context;
                if (ok)
                {
                    passed++;
                }
                Write("[SMP GC BOUNDARY] " + (ok ? "PASS" : "FAIL") +
                    " CPU=" + cpu + " epoch=" + epoch + " stack=" +
                    SmpGsDiagnostics.ParkStack110(logical));
            }
        }
        finally
        {
            releaseSucceeded = SmpHardwareDiagnostics.EndNativePark(epoch);
        }
        TimerManager.Wait(ProbeWaitMs);
        uint resumed = 0u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint logical = cpu < bsp ? cpu + 1u : cpu;
            if (SmpGsDiagnostics.ParkState110(logical) == 2u &&
                SmpGsDiagnostics.ParkExited110(logical) == epoch)
            {
                resumed++;
            }
        }
        uint expected = count - 1u;
        bool success = passed == expected && resumed == expected && releaseSucceeded;
        Write("[SMP GC BOUNDARY] " + (success ? "PASS" : "FAIL") +
            " AP native park/resume context=" + passed + "/" + expected +
            " resumed=" + resumed + "/" + expected);
        Write("[SMP GC BOUNDARY] Native only: managed GC root scanning and AP attachment DISABLED.");
    }
    private static void Write(string value)
    {
        Console.WriteLine(value);
        Cosmos.Kernel.System.Diagnostics.Log.WriteString(value + "\n");
    }}
