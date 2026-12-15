using System;
using System.Threading;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Sample the current account of a live PID. All sizes are in pages.</summary>
    public static bool TryReadPageAccount(ulong pid, out ulong pages, out ulong peak,
        out ulong limit, out ulong pending, out ulong denied, out ulong unavailable, out int leases)
    {
        ProcessRecord? process = SchedulerManager.FindProcess(pid);
        if (process == null)
        {
            pages = peak = limit = pending = denied = unavailable = 0;
            leases = 0;
            return false;
        }

        process.Account.Snapshot(out pages, out peak, out limit, out pending, out denied,
            out unavailable, out leases, out bool closed);
        return !closed;
    }

    /// <summary>Check release, close and final return on a multiply borrowed physical run.</summary>
    public static uint TestPageLeases()
    {
        ProcessPageAccount owner = new();
        ProcessPageAccount stranger = new();
        ProcessPageAccount.Lease? first = null;
        ProcessPageAccount.Lease? second = null;
        try
        {
            Frame? pair = owner.Allocate(2);
            Frame? extra = owner.Allocate(1);
            if (pair == null || extra == null)
            {
                return 76;
            }

            pair.WriteWord(0, 0x12345678UL);
            first = owner.Borrow(pair);
            second = owner.Borrow(pair);
            if (first == null || second == null || stranger.Borrow(pair) != null ||
                owner.Release(pair) || stranger.Release(pair))
            {
                return 143;
            }

            owner.Close();
            owner.Close();
            owner.Snapshot(out ulong pages, out ulong peak, out _, out _, out _, out _,
                out int leases, out bool closed);
            if (!closed || pages != 2 || peak != 3 || leases != 2 || owner.Borrow(pair) != null ||
                owner.Allocate(1) != null || owner.TrySetLimit(4) || owner.Release(extra))
            {
                return 144;
            }

            if (!second.Return() || second.Return() || owner.Pages != 2 ||
                pair.ReadWord(0) != 0x12345678UL)
            {
                return 145;
            }

            ulong before = PageAllocator.ScrubbedPages;
            if (!first.Return() || first.Return() || owner.Pages != 0 ||
                PageAllocator.ScrubbedPages - before < 2)
            {
                return 146;
            }

            return 1;
        }
        finally
        {
            first?.Return();
            second?.Return();
            owner.Close();
            stranger.Close();
        }
    }

    /// <summary>Compete for a bounded account without exhausting global physical memory.</summary>
    public static uint TestPagePressure(out ulong peak, out ulong denied)
    {
        peak = denied = 0;
        uint online = SchedulerManager.CpuCount;
        if (online == 0 || online > 64)
        {
            return 89;
        }

        int count = (int)online;
        Thread[] workers = new Thread[count];
        Frame?[] held = new Frame?[count * 2];
        ProcessPageAccount account = new();
        ProcessPageAccount other = new();
        int ready = 0;
        int start = 0;
        int failed = 0;
        try
        {
            if (!account.TrySetLimit(online))
            {
                return 147;
            }

            for (int i = 0; i < count; i++)
            {
                int slot = i;
                workers[i] = new Thread(() =>
                {
                    try
                    {
                        Interlocked.Increment(ref ready);
                        while (Volatile.Read(ref start) == 0)
                        {
                            Thread.Sleep(1);
                        }

                        if (Volatile.Read(ref start) == 1)
                        {
                            // Do not dereference returned runs in this worker.
                            // On timeout the coordinator may already be closing.
                            held[slot * 2] = account.Allocate(1);
                            held[slot * 2 + 1] = account.Allocate(1);
                        }
                    }
                    catch (Exception)
                    {
                        Interlocked.Exchange(ref failed, 1);
                    }
                });
                workers[i].Start();
            }

            for (int wait = 0; wait < 500 && Volatile.Read(ref ready) != count; wait++)
            {
                Thread.Sleep(10);
            }

            if (Volatile.Read(ref ready) != count)
            {
                return 90;
            }

            Volatile.Write(ref start, 1);
            foreach (Thread thread in workers)
            {
                if (!thread.Join(10000))
                {
                    return 91;
                }
            }

            account.Snapshot(out ulong pages, out peak, out ulong limit, out ulong pending,
                out denied, out ulong unavailable, out int leases, out bool closed);
            if (Volatile.Read(ref failed) != 0 || unavailable != 0)
            {
                return 148;
            }

            if (pages != online || peak != online || limit != online || pending != 0 ||
                denied != online || leases != 0 || closed || account.TrySetLimit(online - 1))
            {
                return 149;
            }

            Frame? independent = other.Allocate(1);
            if (independent == null)
            {
                return 76;
            }

            independent.WriteWord(0, 0x2600UL);
            int granted = 0;
            for (int i = 0; i < held.Length; i++)
            {
                Frame? frame = held[i];
                if (frame == null)
                {
                    continue;
                }

                if (frame.Physical == 0 || frame.ReadWord(0) != 0 || other.Release(frame))
                {
                    return 150;
                }

                frame.WriteWord(0, (ulong)i + 1);
                granted++;
            }

            for (int i = 0; i < held.Length; i++)
            {
                Frame? frame = held[i];
                if (frame != null && (frame.ReadWord(0) != (ulong)i + 1 || !account.Release(frame)))
                {
                    return 151;
                }
            }

            if (granted != count || account.Pages != 0 || !account.TrySetLimit(0) ||
                account.Allocate(1) != null || !account.TrySetLimit(2))
            {
                return 152;
            }

            Frame? recovered = account.Allocate(2);
            if (recovered == null || recovered.ReadWord(0) != 0 || account.Allocate(1) != null ||
                !account.Release(recovered) || independent.ReadWord(0) != 0x2600UL)
            {
                return 153;
            }

            return 1;
        }
        finally
        {
            Volatile.Write(ref start, -1);
            account.Close();
            other.Close();
        }
    }
}
