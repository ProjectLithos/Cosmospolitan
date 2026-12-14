using System;
using System.Diagnostics;
using System.Threading;
using Cosmos.Kernel.System.Diagnostics;

namespace DevKernel.Commands;

internal static partial class SmpCommands
{
    private static bool CheckProbeTopology(uint count)
    {
        if (count < 2 || count > 64 || !SchedulerDiagnostics.IsRunning ||
            count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            Write("[SMP] SKIP requires 2 to 64 online scheduler CPUs matching discovery");
            return false;
        }
        return true;
    }

    private static void MigrationProbe()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (!CheckProbeTopology(count))
        {
            return;
        }

        uint[] path = new uint[count + 1];
        int completed = 0;
        int stop = 0;
        Write("[SMP MOVE] Starting one worker across " + count + " CPUs");
        Thread worker = new(() =>
        {
            uint start = SampleWorkerCpu();
            path[0] = start;
            if (start >= count || t_threadMarker != 0 ||
                !SchedulerDiagnostics.TryGetCurrentThread(start, out KernelThreadInfo original))
            {
                return;
            }
            t_threadMarker = 160;
            int[] root = new int[] { 160 };
            for (int step = 1; step <= count && Volatile.Read(ref stop) == 0; step++)
            {
                uint target = (start + (uint)step) % count;
                bool moved = SchedulerDiagnostics.TryMoveDiagnosticWorker(target);
                uint actual = SampleWorkerCpu();
                path[step] = actual;
                if (!moved || actual != target || t_threadMarker != 160 || root[0] != 160 ||
                    !SchedulerDiagnostics.TryGetCurrentThread(actual, out KernelThreadInfo current) ||
                    current.Id != original.Id || current.CpuId != actual)
                {
                    return;
                }
                Volatile.Write(ref completed, step);
            }
            GC.KeepAlive(root);
        });
        worker.Start();
        bool joined = worker.Join(5000 + (int)count * 1000);
        Volatile.Write(ref stop, 1);
        int done = Volatile.Read(ref completed);
        for (int i = 0; i <= done && joined; i++)
        {
            Write("[SMP MOVE] step=" + i + " CPU=" + path[i]);
        }
        bool ok = joined && done == count && path[count] == path[0];
        Write($"[SMP MOVE] {(ok ? "PASS" : "FAIL")} moves={done}/{count} joined={joined}");
    }

    private sealed class SoakRun
    {
        internal readonly ulong[] RuntimeNs;
        internal readonly long[] Priority;
        internal readonly int[] Work;
        internal readonly int[] Entries;
        internal readonly int[] Misses;
        internal readonly int[] Seen;
        internal readonly int[] Moves;
        internal readonly string?[] Fault;
        internal readonly long[] Detail;
        internal readonly uint[] LastCpu;
        internal bool Endurance;
        internal long StartTick;
        internal int Released;
        internal int Stop;
        internal int Started;
        internal int Errors;
        internal int Gate;
        internal int Total;

        internal SoakRun(int workers, int cpus)
        {
            Fault = new string?[workers];
            Detail = new long[workers];
            LastCpu = new uint[workers];
            RuntimeNs = new ulong[workers];
            Priority = new long[workers];
            Work = new int[workers];
            Entries = new int[workers];
            Misses = new int[workers];
            Seen = new int[cpus];
            Moves = new int[workers];
        }
    }

    // Each worker owns its diagnostic slot. Print only after joining so
    // that serial output cannot block a worker holding the test gate.
    private static void SoakFault(SoakRun run, int index, string cause, long value)
    {
        if (run.Fault[index] is null)
        {
            run.Fault[index] = cause;
            run.Detail[index] = value;
            Interlocked.Increment(ref run.Errors);
        }
    }

    private static void SoakWorker(SoakRun run, int index)
    {
        int marker = index + 1;
        run.LastCpu[index] = uint.MaxValue;
        if (t_threadMarker != 0)
        {
            SoakFault(run, index, "initial TLS", t_threadMarker);
        }
        t_threadMarker = marker;
        int[] root = new int[] { marker };
        uint previous = uint.MaxValue;
        int batches = 0;
        long readyTick = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref run.Started);
        while (Volatile.Read(ref run.Released) == 0)
        {
            if (Volatile.Read(ref run.Stop) != 0)
            {
                return;
            }
            long waiting = Stopwatch.GetTimestamp() - readyTick;
            if (waiting >= 45L * Stopwatch.Frequency)
            {
                SoakFault(run, index, "startup timeout ticks", waiting);
                return;
            }
            // Keep startup workers runnable. Sleeping removes their tickets
            // from Stride and makes an occupied CPU look idle to SelectCpu.
            Thread.SpinWait(2048);
        }
        KernelThreadInfo initial = default;
        if (run.Endurance && !SchedulerDiagnostics.TryGetCurrentThread(SampleWorkerCpu(), out initial))
        {
            SoakFault(run, index, "missing initial runtime snapshot", index);
            return;
        }
        while (Volatile.Read(ref run.Stop) == 0)
        {
            long elapsed = Stopwatch.GetTimestamp() - run.StartTick;
            if (elapsed < 0 || elapsed >= (run.Endurance ? 600L : 45L) * Stopwatch.Frequency)
            {
                SoakFault(run, index, "clock or timeout ticks", elapsed);
                break;
            }
            if (t_threadMarker != marker)
            {
                SoakFault(run, index, "TLS changed", t_threadMarker);
                break;
            }
            if (root[0] != marker)
            {
                SoakFault(run, index, "root changed", root[0]);
                break;
            }
            uint cpu = SampleWorkerCpu();
            if (cpu >= run.Seen.Length)
            {
                SoakFault(run, index, "CPU or live IDT", cpu);
                break;
            }
            run.LastCpu[index] = cpu;
            Volatile.Write(ref run.Seen[cpu], 1);
            if (previous != uint.MaxValue && previous != cpu)
            {
                run.Moves[index]++;
            }
            previous = cpu;

            // A failed acquisition does useful work instead of spinning on a preempted owner.
            if (Interlocked.CompareExchange(ref run.Gate, 1, 0) == 0)
            {
                try
                {
                    run.Total++;
                    run.Entries[index]++;
                }
                finally
                {
                    Volatile.Write(ref run.Gate, 0);
                }
            }
            else
            {
                run.Misses[index]++;
            }

            Volatile.Write(ref run.Work[index], ++batches);
            if (run.Endurance || (index & 1) == 0)
            {
                Thread.SpinWait(2048);
            }
            else if ((batches & 15) == 0)
            {
                Thread.Sleep(2);
            }
        }
        if (run.Endurance)
        {
            if (!SchedulerDiagnostics.TryGetCurrentThread(SampleWorkerCpu(), out KernelThreadInfo final) ||
                final.Id != initial.Id || final.TotalRuntimeNs <= initial.TotalRuntimeNs)
            {
                SoakFault(run, index, "invalid runtime snapshot", index);
            }
            else
            {
                run.RuntimeNs[index] = final.TotalRuntimeNs - initial.TotalRuntimeNs;
                run.Priority[index] = final.Priority;
            }
        }
        if (t_threadMarker != marker || root[0] != marker)
        {
            SoakFault(run, index, "final TLS or root", t_threadMarker);
        }
        GC.KeepAlive(root);
    }

    // Keep a fresh managed thread alive across each collection. On SMP,
    // resume its route after GC and verify both scheduler and hardware identity.
    private static bool ExerciseRound(uint count, int round, ref int collections)
    {
        int ready = 0;
        int resume = 0;
        int finished = 0;
        Thread visitor = new(() =>
        {
            uint start = SampleWorkerCpu();
            if (start >= count || t_threadMarker != 0 ||
                !SchedulerDiagnostics.TryGetCurrentThread(start, out KernelThreadInfo original))
            {
                return;
            }
            int[] root = new int[] { round };
            t_threadMarker = round;
            for (uint step = 1; step <= count; step++)
            {
                uint target = (start + step) % count;
                if (count > 1 && !SchedulerDiagnostics.TryMoveDiagnosticWorker(target))
                {
                    return;
                }
                if (step == 1)
                {
                    Volatile.Write(ref ready, 1);
                    long deadline = Stopwatch.GetTimestamp() + 30L * Stopwatch.Frequency;
                    while (Volatile.Read(ref resume) == 0)
                    {
                        if (Stopwatch.GetTimestamp() >= deadline)
                        {
                            return;
                        }
                        Thread.Sleep(2);
                    }
                }
                if (SampleWorkerCpu() != target || t_threadMarker != round || root[0] != round ||
                    !SchedulerDiagnostics.TryGetCurrentThread(target, out KernelThreadInfo current) ||
                    current.Id != original.Id || current.CpuId != target)
                {
                    return;
                }
            }
            GC.KeepAlive(root);
            Volatile.Write(ref finished, 1);
        });
        visitor.Start();
        bool armed;
        bool interrupts = true;
        try
        {
            long deadline = Stopwatch.GetTimestamp() + 10L * Stopwatch.Frequency;
            while (Volatile.Read(ref ready) == 0 && Stopwatch.GetTimestamp() < deadline)
            {
                Thread.Sleep(5);
            }
            armed = Volatile.Read(ref ready) != 0;
            if (armed)
            {
                if (count > 1 && round % 10 == 0)
                {
                    ulong before = SmpHardwareDiagnostics.IpiSpuriousReceivedCount;
                    interrupts = InterruptDelivery() && before == SmpHardwareDiagnostics.IpiSpuriousReceivedCount;
                }
                CollectRound(ref collections);
            }
        }
        finally
        {
            Volatile.Write(ref resume, 1);
        }
        bool joined = visitor.Join(5000 + (int)count * 1000);
        bool ok = armed && interrupts && joined && Volatile.Read(ref finished) == 1;
        if (!ok)
        {
            Write($"[SMP ENDURE] FAIL round={round} ready={armed} interrupts={interrupts} joined={joined} finished={finished}");
        }
        return ok;
    }

    private static void CollectRound(ref int collections)
    {
        int before = GC.CollectionCount(0);
        GC.Collect();
        if (GC.CollectionCount(0) > before)
        {
            collections++;
        }
    }

    private static void SoakProbe(bool endurance = false)
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (endurance)
        {
            if (count == 0 || count > 64 || !SchedulerDiagnostics.IsRunning ||
                count != SmpHardwareDiagnostics.DiscoveredCount || count != SmpHardwareDiagnostics.OnlineCount)
            {
                Write($"[SMP ENDURE] FAIL scheduler={count} discovered={SmpHardwareDiagnostics.DiscoveredCount} online={SmpHardwareDiagnostics.OnlineCount}");
                return;
            }
            if (count == 1)
            {
                Write("[SMP ENDURE] Single CPU control. Migration and IPI inapplicable.");
            }
        }
        else if (!CheckProbeTopology(count))
        {
            return;
        }
        int goal = endurance ? 100 : 10;
        int workers = (int)count * 2;
        SoakRun run = new(workers, (int)count) { Endurance = endurance };
        Thread[] threads = new Thread[workers];
        int[] prior = new int[workers];
        int started = 0;
        int rounds = 0;
        int collections = 0;
        int stalled = 0;
        Write($"[SMP SOAK] workers={workers} equalLoad={endurance} goal={goal}");
        try
        {
            for (int i = 0; i < workers; i++)
            {
                int slot = i;
                threads[i] = new Thread(() => SoakWorker(run, slot));
                threads[i].Start();
                started++;
            }
            long deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            while (Volatile.Read(ref run.Started) != workers && Stopwatch.GetTimestamp() < deadline)
            {
                Thread.Sleep(5);
            }
            int ready = Volatile.Read(ref run.Started);
            Write($"[SMP SOAK] ready={ready}/{workers} ticks/sec={Stopwatch.Frequency}");
            if (ready == workers && Volatile.Read(ref run.Errors) == 0)
            {
                run.StartTick = Stopwatch.GetTimestamp();
                Volatile.Write(ref run.Released, 1);
            }
            for (int round = 1; round <= goal && run.Released != 0; round++)
            {
                Thread.Sleep(1000);
                int preGcErrors = Volatile.Read(ref run.Errors);
                if (endurance)
                {
                    if (!ExerciseRound(count, round, ref collections))
                    {
                        Interlocked.Increment(ref run.Errors);
                        break;
                    }
                }
                else
                {
                    CollectRound(ref collections);
                }
                int active = 0;
                for (int i = 0; i < workers; i++)
                {
                    int value = Volatile.Read(ref run.Work[i]);
                    if (value > prior[i])
                    {
                        active++;
                    }
                    prior[i] = value;
                }
                long ticks = Stopwatch.GetTimestamp() - run.StartTick;
                Write($"[SMP SOAK] elapsed ticks={ticks} errors before GC={preGcErrors}");
                stalled += workers - active;
                rounds++;
                Write($"[SMP SOAK] round={round} progressing={active}/{workers} collections={collections}");
                if (Volatile.Read(ref run.Errors) != 0)
                {
                    break;
                }
            }
        }
        finally
        {
            Volatile.Write(ref run.Stop, 1);
        }

        for (int i = 0; i < started; i++)
        {
            if (!threads[i].Join(5000))
            {
                Write("[SMP SOAK] FAIL timeout joining worker " + i);
                return;
            }
        }
        int covered = 0;
        int entries = 0;
        int misses = 0;
        int moves = 0;
        for (int i = 0; i < run.Seen.Length; i++)
        {
            covered += run.Seen[i];
        }
        for (int i = 0; i < workers; i++)
        {
            entries += run.Entries[i];
            misses += run.Misses[i];
            moves += run.Moves[i];
            if (run.Entries[i] == 0 || run.Entries[i] + run.Misses[i] != run.Work[i])
            {
                SoakFault(run, i, "gate accounting or no entries", run.Entries[i]);
            }
            Write($"[SMP SOAK] worker={i} lastCPU={run.LastCpu[i]} batches={run.Work[i]} entries={run.Entries[i]} busy={run.Misses[i]}");
            if (endurance && run.RuntimeNs[i] != 0)
            {
                ulong rate = (ulong)run.Work[i] * 1000000000UL / run.RuntimeNs[i];
                long busyPermille = run.Work[i] > 0 ? 1000L * run.Misses[i] / run.Work[i] : 0;
                Write($"[SMP FAIR] worker={i} CPU={run.LastCpu[i]} priority={run.Priority[i]} runtimeNs={run.RuntimeNs[i]} batchesPerCpuSecond={rate} busyPerThousand={busyPermille}");
            }
            if (run.Fault[i] is not null)
            {
                Write($"[SMP SOAK] FAIL worker={i} expected marker={i + 1} cause={run.Fault[i]} value={run.Detail[i]}");
            }
        }
        string label = endurance ? "ENDURE" : "SOAK";
        if (endurance)
        {
            int low = run.Work[0];
            int high = low;
            for (int i = 1; i < workers; i++)
            {
                low = Math.Min(low, run.Work[i]);
                high = Math.Max(high, run.Work[i]);
            }
            long percent = high > 0 ? 100L * low / high : 0;
            Write($"[SMP ENDURE] equal work min={low} max={high} min/max percent={percent} joined visitors={rounds}");
        }
        bool ok = rounds == goal && collections == rounds && stalled == 0 && covered == count &&
            run.Errors == 0 && entries == run.Total && run.Gate == 0;
        Write($"[SMP SOAK] entries={entries} protected total={run.Total} busy={misses} observed moves={moves}");
        Write($"[SMP {label}] {(ok ? "PASS" : "FAIL")} CPUs={covered}/{count} rounds={rounds} collections={collections} stalled={stalled} errors={run.Errors}");
    }
}
