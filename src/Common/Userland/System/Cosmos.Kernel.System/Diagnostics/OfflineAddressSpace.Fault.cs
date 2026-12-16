using System;
using System.Threading;
using Cosmos.Kernel.Core.Memory;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Scheduler;
using Access = Cosmos.Kernel.Contracts.Memory.UserMappingPermissions;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;
using Channel = Cosmos.Kernel.Core.Scheduler.ProcessRecord.Channel;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Verify two private writers and two refused writes against a shared snapshot.</summary>
    public static uint TestCopyOnWrite(uint first, uint second, out ulong left, out ulong right) =>
        OfflineAddressSpace.SnapshotPair(first, second, out left, out right);

    /// <summary>Read the recorded boot result and current scheduler interrupt readiness.</summary>
    public static uint InterruptBootStatus(uint logical, out uint backend, out bool ready)
    {
        uint snapshot = RootSwitchProbe.InterruptSnapshot(logical);
        backend = (snapshot >> 8) & 255u;
        ready = (snapshot & 65536u) != 0;
        return snapshot & 255u;
    }

    /// <summary>Check a shared temporary mapping between the BSP and one secondary CPU.</summary>
    public static uint TestSharedTranslation(uint target) => RunSharedTranslation(target, 0);

    /// <summary>Replace two leaves per generation while all scheduler CPUs share one temporary root.</summary>
    public static uint TestAllTranslations(uint rounds) =>
        rounds == 0 || rounds > 32 ? 94u : RunSharedTranslation(0, rounds);

    private static uint RunSharedTranslation(uint target, uint rounds)
    {
        uint count = SchedulerManager.CpuCount;
        if (count < 2 || target >= count || (rounds == 0 && target == 0))
        {
            return 94;
        }

        ProcessPageAccount account = new();
        bool release = true;
        uint result = 93;
        try
        {
            Frame? block = account.Allocate(rounds == 0 ? 6UL : 8UL);
            if (block == null)
            {
                return 76;
            }

            for (int attempt = 0; attempt < 3 && result == 93; attempt++)
            {
                if (SchedulerManager.GetCurrentCpuId() != 0 && !SchedulerManager.TryMoveDiagnosticWorker(0))
                {
                    continue;
                }

                // Keep the entire run until every participating CPU has restored its root.
                release = false;
                result = rounds == 0
                    ? RootSwitchProbe.SharedTranslation(block.Physical, target)
                    : RootSwitchProbe.AllTranslations(block.Physical, count, rounds);
                release = result != 99;
            }
        }
        finally
        {
            if (release)
            {
                account.Close();
            }
        }

        return release && account.Pages != 0 ? 50u : result;
    }

    /// <summary>Exercise one shared, inactive page table with scheduler workers.</summary>
    public static uint TestSharedPool(uint workers, out uint observed)
    {
        observed = 0;
        if (workers == 0 || workers > 256)
        {
            return 89;
        }

        int count = (int)workers;
        Thread[] threads = new Thread[count];
        uint[] results = new uint[count];
        int[] seen = new int[count];
        int ready = 0;
        int start = 0;
        int references = 1;
        ProcessPageAccount account = new();
        // A delayed worker retains ownership even if the shell times out.
        void ReleaseReference()
        {
            if (Interlocked.Decrement(ref references) == 0)
            {
                account.Close();
            }
        }

        uint RunBatch(ulong address, uint seed)
        {
            uint code = RootSwitchProbe.SharedPool(address, 1, seed);
            if (code < 256)
            {
                return code == 1 ? 89u : code;
            }

            uint cpu = code - 256;
            if (cpu >= workers)
            {
                return 89;
            }

            Interlocked.Exchange(ref seen[cpu], 1);
            return 1;
        }

        uint status;
        try
        {
            Frame? block = account.Allocate(18);
            if (block == null)
            {
                return 76;
            }

            ulong physical = block.Physical;
            status = RootSwitchProbe.SharedPool(physical, 0, 0);
            if (status != 1)
            {
                return status;
            }

            for (int i = 0; i < count; i++)
            {
                int slot = i;
                threads[i] = new Thread(() =>
                {
                    try
                    {
                        Interlocked.Increment(ref ready);
                        while (Volatile.Read(ref start) == 0)
                        {
                            Thread.Sleep(1);
                        }

                        for (int round = 0; round < 16 && Volatile.Read(ref start) == 1; round++)
                        {
                            results[slot] = RunBatch(physical, (uint)(slot + round));
                            if (results[slot] != 1)
                            {
                                break;
                            }

                            Thread.Sleep(1);
                        }
                    }
                    catch (Exception)
                    {
                        results[slot] = 9;
                    }
                    finally
                    {
                        ReleaseReference();
                    }
                });
                Interlocked.Increment(ref references);
                try
                {
                    threads[i].Start();
                }
                catch
                {
                    ReleaseReference();
                    throw;
                }
            }

            for (int wait = 0; wait < 500 && Volatile.Read(ref ready) < count; wait++)
            {
                Thread.Sleep(10);
            }

            if (Volatile.Read(ref ready) != count)
            {
                return 90;
            }

            Volatile.Write(ref start, 1);
            foreach (Thread thread in threads)
            {
                if (!thread.Join(10000))
                {
                    return 91;
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (results[i] != 1)
                {
                    return results[i];
                }

                if (seen[i] != 0)
                {
                    observed++;
                }
            }

            if (observed < workers)
            {
                // The scheduler admits only one explicit migration at a time.
                // Keep the same pool alive until this worker has also detached.
                uint sweepStatus = 9;
                Thread sweep = new(() =>
                {
                    try
                    {
                        sweepStatus = 1;
                        for (uint target = 0; target < workers; target++)
                        {
                            for (int attempt = 0; attempt < 3 && seen[target] == 0; attempt++)
                            {
                                if (Volatile.Read(ref start) != 1)
                                {
                                    return;
                                }

                                if (SchedulerManager.GetCurrentCpuId() != target &&
                                    !SchedulerManager.TryMoveDiagnosticWorker(target))
                                {
                                    continue;
                                }

                                sweepStatus = RunBatch(physical, target);
                                if (sweepStatus != 1)
                                {
                                    return;
                                }
                            }

                            if (seen[target] == 0)
                            {
                                sweepStatus = 1000 + target;
                                return;
                            }
                        }
                    }
                    catch (Exception)
                    {
                        sweepStatus = 9;
                    }
                    finally
                    {
                        ReleaseReference();
                    }
                });
                Interlocked.Increment(ref references);
                try
                {
                    sweep.Start();
                }
                catch
                {
                    ReleaseReference();
                    throw;
                }

                if (!sweep.Join(10000 + count * 3100))
                {
                    return 91;
                }

                observed = 0;
                foreach (int sample in seen)
                {
                    observed += (uint)sample;
                }

                if (sweepStatus != 1)
                {
                    return sweepStatus;
                }
            }

            status = RootSwitchProbe.SharedPool(physical, 2, 0);
        }
        finally
        {
            Volatile.Write(ref start, -1);
            ReleaseReference();
        }

        return account.Pages == 0 ? status : 50u;
    }

    /// <summary>Move before binding a private process and report the CPU verified by native entry.</summary>
    public static uint TestRegionOnCpu(uint target, out ulong pid, out uint cpu) =>
        OfflineAddressSpace.FaultOwner(6, out pid, out _, out cpu, target);

    /// <summary>Exercise private writable and read-only regions with in-place fault return.</summary>
    public static uint TestRegions(out ulong pid, out ulong pages, out uint cpu) =>
        OfflineAddressSpace.FaultOwner(6, out pid, out pages, out cpu);

    /// <summary>Run one fixed user fault in a dedicated worker and verify process teardown.</summary>
    public static uint TestFaultOwner(bool guard, out ulong pid, out ulong pages) =>
        OfflineAddressSpace.FaultOwner(guard ? 2u : 1u, out pid, out pages);

    /// <summary>Allocate after first access, retry, unmap and release twice.</summary>
    public static uint TestDemandAllocation(out ulong pid, out ulong pages) =>
        OfflineAddressSpace.FaultOwner(4, out pid, out pages);

    /// <summary>Verify a first-write fault, retry and process page reclamation.</summary>
    public static uint TestDemandPage(out ulong pid, out ulong pages) =>
        OfflineAddressSpace.FaultOwner(3, out pid, out pages);
}

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "__cosmos_cow125")]
    [SuppressGCTransition]
    internal static partial uint CopyOnWrite(ulong physical, uint cpu, uint mode, ulong source);

    [LibraryImport("*", EntryPoint = "__cosmos_ipi_boot124")]
    [SuppressGCTransition]
    internal static partial uint InterruptSnapshot(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_all122")]
    [SuppressGCTransition]
    internal static partial uint AllTranslations(ulong physical, uint count, uint rounds);

    [LibraryImport("*", EntryPoint = "__cosmos_shared121")]
    [SuppressGCTransition]
    internal static partial uint SharedTranslation(ulong physical, uint target);

    [LibraryImport("*", EntryPoint = "__cosmos_pool119")]
    [SuppressGCTransition]
    internal static partial uint SharedPool(ulong physical, uint phase, uint worker);

    [LibraryImport("*", EntryPoint = "__cosmos_demand117")]
    [SuppressGCTransition]
    internal static partial uint DemandAccess(ulong physical, uint cpu, ulong frame);

    [LibraryImport("*", EntryPoint = "__cosmos_fault115")]
    [SuppressGCTransition]
    internal static partial uint FaultOnce(ulong physical, uint cpu, uint mode);
}

internal sealed partial class OfflineAddressSpace
{
    // Each active worker leases the source frame directly. Close may race
    // a delayed start, but a worker without a lease never uses Source.
    private sealed class SnapshotRun
    {
        internal readonly ProcessPageAccount Account = new();
        internal int Arrived;
        internal int Cancel;
        internal ulong Source;

        internal bool Meet()
        {
            Interlocked.Increment(ref Arrived);
            for (int wait = 0; wait < 500 && Volatile.Read(ref Cancel) == 0; wait++)
            {
                if (Volatile.Read(ref Arrived) == 2)
                {
                    return true;
                }

                Thread.Sleep(10);
            }

            return false;
        }
    }

    internal static uint SnapshotPair(uint first, uint second, out ulong left, out ulong right)
    {
        left = 0;
        right = 0;
        if (first >= SchedulerManager.CpuCount || second >= SchedulerManager.CpuCount)
        {
            return 92;
        }

        SnapshotRun run = new();
        uint[] results = new uint[4];
        ulong[] ids = new ulong[4];
        uint[] actual = new uint[4];
        Thread[] workers = new Thread[4];
        try
        {
            if (!run.Account.TrySetLimit(1))
            {
                return 136;
            }

            Frame? shared = run.Account.Allocate(1);
            if (shared == null)
            {
                return 76;
            }

            for (int i = 0; i < 512; i++)
            {
                shared.WriteWord(i, 0x1122334455667788UL ^ (ulong)i);
            }

            run.Source = shared.Physical;
            for (int i = 0; i < workers.Length; i++)
            {
                int slot = i;
                uint target = (i & 1) == 0 ? first : second;
                workers[i] = new Thread(() =>
                {
                    ProcessPageAccount.Lease? lease = null;
                    try
                    {
                        lease = run.Account.Borrow(shared);
                        if (lease == null)
                        {
                            results[slot] = 136;
                            return;
                        }

                        results[slot] = FaultOwner((uint)(7 + slot), out ids[slot], out _,
                            out actual[slot], target, run);
                    }
                    catch (Exception)
                    {
                        results[slot] = 9;
                    }
                    finally
                    {
                        if (results[slot] != 1)
                        {
                            Volatile.Write(ref run.Cancel, 1);
                        }

                        if (lease != null && !lease.Return())
                        {
                            results[slot] = 136;
                        }
                    }
                });

                workers[i].Start();

                if (i == 0)
                {
                    // Serialise migration requests, then let the two registered
                    // writers run together. The scheduler has one migration slot.
                    for (int wait = 0; wait < 400 && Volatile.Read(ref run.Arrived) == 0 &&
                        Volatile.Read(ref run.Cancel) == 0; wait++)
                    {
                        Thread.Sleep(10);
                    }

                    if (Volatile.Read(ref run.Arrived) == 0)
                    {
                        return Volatile.Read(ref run.Cancel) == 0 ? 132u : results[0];
                    }

                    continue;
                }

                if (!workers[i].Join(12000) || (i == 1 && !workers[0].Join(12000)))
                {
                    return 133;
                }

                left = ids[0];
                right = ids[1];
                if (results[i] != 1)
                {
                    return results[i];
                }

                if (results[0] != 1)
                {
                    return results[0];
                }

                if (ids[i] == 0 || left == 0 || actual[0] != first || actual[i] != target)
                {
                    return 134;
                }

                for (int before = 0; before < i; before++)
                {
                    if (ids[i] == ids[before])
                    {
                        return 135;
                    }
                }

                run.Account.Snapshot(out ulong sourcePages, out _, out _, out _, out _, out _,
                    out int leases, out bool closed);
                if (sourcePages != 1 || leases != 0 || closed)
                {
                    return 136;
                }

                for (int j = 0; j < 512; j++)
                {
                    if (shared.ReadWord(j) != (0x1122334455667788UL ^ (ulong)j))
                    {
                        return 129;
                    }
                }
            }

            if (!run.Account.Release(shared) || run.Account.Release(shared))
            {
                return 137;
            }
        }
        finally
        {
            Volatile.Write(ref run.Cancel, 1);
            run.Account.Close();
        }

        return run.Account.Pages == 0 ? 1u : 138u;
    }

    private static uint AllocateAfterFault(ProcessRecord process, Frame scratch, ulong baseline)
    {
        uint cpu = SchedulerManager.GetCurrentCpuId();
        uint trap = RootSwitchProbe.DemandAccess(scratch.Physical, cpu, 0);
        if (trap != 72)
        {
            return trap == 1 || trap == 80 ? 75u : trap;
        }

        if (process.Account.Pages != baseline)
        {
            return 75;
        }

        // Refuse a demand allocation while the process is at its limit.
        // The absent leaf must remain untouched. Allow one more frame and
        // complete the original access in the same registered process.
        if (!process.Account.TrySetLimit(baseline) || process.Account.Allocate(1) != null ||
            !process.Account.TrySetLimit(baseline + 1))
        {
            return 140;
        }

        // This path runs with the normal worker root, stack and interrupts.
        Frame? frame = process.Account.Allocate(1);
        if (frame == null)
        {
            return 76;
        }

        if (process.Account.Pages != baseline + 1 || SchedulerManager.GetCurrentCpuId() != cpu ||
            frame.Physical == 0 || frame.Physical == process.Leaf || frame.Physical == process.First)
        {
            return 77;
        }

        if (!SchedulerManager.ProcessSnapshot(process.Index, out ulong owner, out _, out ulong live,
            out _, out _) || owner != process.Id || live != baseline + 1 ||
            process.Account.TrySetLimit(baseline))
        {
            return 141;
        }

        uint retry = RootSwitchProbe.DemandAccess(scratch.Physical, cpu, frame.Physical);
        if (retry != 74)
        {
            return retry == 1 || retry == 80 ? 78u : retry;
        }

        if (frame.ReadWord(0) != 0x5a || !process.Account.Release(frame) ||
            process.Account.Pages != baseline || process.Account.Release(frame))
        {
            return 79;
        }

        process.Account.Snapshot(out ulong now, out ulong peak, out _, out ulong pending,
            out ulong denied, out ulong failed, out _, out bool closed);
        if (now != baseline || peak != baseline + 1 || pending != 0 || denied == 0 ||
            failed != 0 || closed || !SchedulerManager.ProcessSnapshot(process.Index, out owner,
                out _, out live, out _, out _) || owner != process.Id || live != baseline)
        {
            return 142;
        }

        return 80;
    }

    internal static uint FaultOwner(uint mode, out ulong pid, out ulong pages) =>
        FaultOwner(mode, out pid, out pages, out _);

    internal static uint FaultOwner(uint mode, out ulong pid, out ulong pages, out uint cpu,
        uint target = uint.MaxValue) => FaultOwner(mode, out pid, out pages, out cpu, target, null);

    private static uint FaultOwner(uint mode, out ulong pid, out ulong pages, out uint cpu,
        uint target, SnapshotRun? snapshot, FileWindow? file = null, ContextWorker? context = null)
    {
        cpu = uint.MaxValue;
        pid = 0;
        pages = 0;
        const ulong address = 128UL << 39;
        OfflineAddressSpace space = new(5, 52, false);
        ProcessRecord? registered = null;
        bool attached = false;
        uint detach = 0;
        uint result;
        try
        {
            if (space._root == null || !space.Map(address, Code))
            {
                return 0;
            }

            Frame? data = space.Walk(address, out Access access);
            // The four user tables, two user pages, GDT, IDT, TSS and four
            // kernel stack pages share the process lifetime with its pinned root.
            Frame? scratch = space._account.Allocate(mode == 19 ? 15UL : mode == 6 ? 16UL : (mode == 3 || mode == 7 || mode == 8) ? 14UL : 13UL);
            if (data == null || access != Code || scratch == null)
            {
                return 3;
            }

            // A bound process owner is pinned. Migrate only while unbound.
            if (target != uint.MaxValue)
            {
                for (int attempt = 0; attempt < 3 && SchedulerManager.GetCurrentCpuId() != target; attempt++)
                {
                    if (SchedulerManager.TryMoveDiagnosticWorker(target))
                    {
                        break;
                    }
                }

                if (SchedulerManager.GetCurrentCpuId() != target)
                {
                    return 92;
                }
            }

            Channel channel = new() { Root = space._root.Physical };
            ProcessRecord process = new(space._account, channel.Root, 0, data.Physical)
            {
                Workers = new Channel[] { channel },
                Data = data,
            };
            // No external control request may race startup or termination.
            if (!process.TryAcquire() || !SchedulerManager.RegisterProcess(process))
            {
                return 20;
            }

            registered = process;
            pid = process.Id;
            pages = process.Account.Pages;
            process.Token = pid;
            data.WriteWord(0, pid);
            data.WriteWord(1, pid);
            uint bind = SchedulerManager.BindDiagnosticRoot(channel.Root, data.Physical, 0, process);
            if (bind != 1)
            {
                return bind;
            }

            attached = true;
            if (!SchedulerManager.CheckProcessPage(process, channel.Slot, 1, pid))
            {
                return 63;
            }

            if (context != null)
            {
                cpu = SchedulerManager.GetCurrentCpuId();
                if (mode != 19 || cpu != target)
                {
                    return 134;
                }

                result = context.Execute(process, scratch, pages, cpu, pid);
            }
            else if (file != null)
            {
                result = file.Exercise(process, scratch, pages);
                if (result == 180) { result = file.CheckOwnerExit(process, scratch, pages); }
            }
            else if (snapshot != null)
            {
                if (mode <= 8 && !snapshot.Meet())
                {
                    return 132;
                }

                cpu = SchedulerManager.GetCurrentCpuId();
                if (cpu != target)
                {
                    return 134;
                }

                result = RootSwitchProbe.CopyOnWrite(scratch.Physical, cpu, mode, snapshot.Source);
            }
            else if (mode == 4)
            {
                result = AllocateAfterFault(process, scratch, pages);
                if (result == 80)
                {
                    result = AllocateAfterFault(process, scratch, pages);
                }
            }
            else
            {
                cpu = SchedulerManager.GetCurrentCpuId();
                result = RootSwitchProbe.FaultOnce(scratch.Physical, cpu, mode);
            }
            if (!SchedulerManager.CheckProcessPage(process, channel.Slot, 1, pid))
            {
                return 64;
            }
        }
        finally
        {
            if (registered == null)
            {
                space._account.Close();
            }
            else
            {
                registered.RequestStop();
                SchedulerManager.StopProcess(registered);
                if (attached)
                {
                    // The last member detaches before the scheduler closes its account.
                    detach = SchedulerManager.UnbindDiagnosticRoot();
                }

                registered.Release();
            }
        }

        // A synchronous fault can exit before its first redispatch (7).
        // Both outcomes still require the expected hardware fault and cleanup.
        if (detach != 1 && detach != 7)
        {
            return detach;
        }

        if (result != (context != null ? 1340u : file != null ? 180u : snapshot != null ? 125u : mode == 6 ? 83u : mode == 4 ? 80u : mode == 3 ? 71u : mode == 2 ? 61u : 60u))
        {
            return result == 1 ? 65u : result;
        }

        return registered.Claimed && registered.Stopping && registered.Members == 0 &&
            registered.Account.Pages == 0 && registered.Account.Allocate(1) == null &&
            SchedulerManager.FindProcess(pid) == null ? 1u : 66u;
    }
}
