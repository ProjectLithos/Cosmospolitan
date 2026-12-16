using System;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "__cosmos_context134")]
    [SuppressGCTransition]
    internal static partial uint ResumeContext(ulong root, uint cpu, ulong frame, uint step, ulong tag);
}

public static partial class MemoryDiagnostics
{
    /// <summary>Verify two independently suspended processes at the same user addresses.</summary>
    public static uint TestContextPair(uint first, uint second, out ulong left, out ulong right, out int completed) =>
        OfflineAddressSpace.ContextPair(first, second, out left, out right, out completed);
}

internal sealed partial class OfflineAddressSpace
{
    private sealed class ContextGroup
    {
        internal readonly int[] Progress = new int[2];
        internal int Cancel;
    }

    private sealed class ContextWorker
    {
        private readonly ContextGroup _group;
        private readonly int _index;
        private readonly uint _target;
        internal ulong Id;
        internal uint Result;
        internal int Completed;

        internal ContextWorker(ContextGroup group, int index, uint target)
        {
            _group = group;
            _index = index;
            _target = target;
        }

        internal void Run()
        {
            try
            {
                Result = FaultOwner(19, out Id, out _, out _, _target, null, null, this);
            }
            catch (Exception)
            {
                Result = 9;
            }
            finally
            {
                if (Result != 1)
                {
                    Volatile.Write(ref _group.Cancel, 1);
                }
            }
        }

        private bool Meet(int phase)
        {
            Volatile.Write(ref _group.Progress[_index], phase);
            for (int wait = 0; wait < 500; wait++)
            {
                if (Volatile.Read(ref _group.Cancel) != 0)
                {
                    return false;
                }

                if (Volatile.Read(ref _group.Progress[1 - _index]) >= phase)
                {
                    return true;
                }

                Thread.Sleep(10);
            }

            return false;
        }

        private static bool Correct(Frame frame, int page, ulong expected)
        {
            for (int i = 0; i < 512; i++)
            {
                if (frame.ReadWord(i) != (i == page * 71 ? expected : 0UL))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool VerifyDenseRetry(ProcessRecord process, ulong tag)
        {
            PackedPageStore backing = new(1);
            ProcessPager pager = new(process.Account, backing, 1, true);
            try
            {
                Frame? frame = pager.Pin(0, true);
                if (frame == null)
                {
                    return false;
                }

                frame.WriteWord(0, tag);
                if (!pager.Unpin(0) || !pager.Flush())
                {
                    return false;
                }

                frame = pager.Pin(0, true);
                if (frame == null)
                {
                    return false;
                }

                for (int i = 0; i < 17; i++)
                {
                    frame.WriteWord(i, tag + 1 + (ulong)(uint)i);
                }

                if (!pager.Unpin(0) || pager.Trim(0) || pager.Resident != 1 ||
                    pager.Failures != 1 || backing.Rejected != 1)
                {
                    return false;
                }

                Frame? previous = process.Account.Allocate(1);
                if (previous == null)
                {
                    return false;
                }

                bool preserved = backing.Load(0, previous) && Correct(previous, 0, tag);
                if (!process.Account.Release(previous) || !preserved)
                {
                    return false;
                }

                frame = pager.Pin(0, true);
                if (frame == null)
                {
                    return false;
                }

                bool intact = true;
                for (int i = 0; i < 17; i++)
                {
                    intact &= frame.ReadWord(i) == tag + 1 + (ulong)(uint)i;
                }

                frame.WriteWord(16, 0);
                if (!pager.Unpin(0) || !intact || !pager.Trim(0))
                {
                    return false;
                }

                frame = pager.Pin(0, false);
                if (frame == null)
                {
                    return false;
                }

                for (int i = 0; i < 512; i++)
                {
                    intact &= frame.ReadWord(i) == (i < 16 ? tag + 1 + (ulong)(uint)i : 0UL);
                }

                return pager.Unpin(0) && pager.Close() && intact && backing.Saves == 2;
            }
            finally
            {
                backing.Clear();
            }
        }

        internal uint Execute(ProcessRecord process, Frame scratch, ulong baseline, uint cpu, ulong pid)
        {
            if (pid == 0 || !process.Account.TrySetLimit(baseline + 2))
            {
                return 252;
            }

            ulong tag = ((ulong)(uint)(_index + 1) << 48) | (pid & 0x0000ffffffffffffUL);
            PackedPageStore store = new(8);
            ResidentBudget budget = new(process.Account, 1, 2);
            ProcessPager? pager = budget.Open(store, 3, true);
            if (pager == null)
            {
                return 252;
            }

            try
            {
                uint request = RootSwitchProbe.ResumeContext(scratch.Physical, cpu, 0, 0, tag);
                for (int step = 0; step < 32; step++)
                {
                    int page = step * 5 & 7;
                    if (request != (0x34000000u | ((uint)step << 8) | (uint)page))
                    {
                        return request == 250 || request == 251 || (request >= 267 && request <= 269) ? request : 253u;
                    }

                    if (step % 8 == 0)
                    {
                        if (!budget.Resize(0) || !budget.Resize(step == 8 ? 1 : 2) ||
                            !Meet(1 + step / 8))
                        {
                            return 254;
                        }
                    }

                    if (Volatile.Read(ref _group.Cancel) != 0 || SchedulerManager.GetCurrentCpuId() != cpu)
                    {
                        return 255;
                    }

                    Frame? frame = pager.Pin(page, false);
                    if (frame == null)
                    {
                        return 256;
                    }

                    bool released;
                    bool valid;
                    try
                    {
                        ulong expected = tag + (ulong)(uint)page + (ulong)(uint)(step / 8);
                        if (step < 8)
                        {
                            if (!Correct(frame, page, 0))
                            {
                                return 257;
                            }

                            frame.WriteWord(page * 71, expected);
                        }

                        if (!Correct(frame, page, expected))
                        {
                            return 258;
                        }

                        request = RootSwitchProbe.ResumeContext(scratch.Physical, cpu, frame.Physical, (uint)step, tag);
                        if (request == 250 || request == 251 || (request >= 267 && request <= 269))
                        {
                            return request;
                        }

                        valid = Correct(frame, page, expected + 1) && pager.CommitDirty(page);
                    }
                    finally
                    {
                        released = pager.Unpin(page);
                    }

                    if (!valid || !released)
                    {
                        return 259;
                    }

                    Completed++;
                }

                if (request != 1340 || !budget.Resize(0) || !Meet(5) || !budget.Resize(2))
                {
                    return 260;
                }

                for (int page = 7; page >= 0; page--)
                {
                    Frame? frame = pager.Pin(page, false);
                    if (frame == null)
                    {
                        return 261;
                    }

                    bool correct = Correct(frame, page, tag + (ulong)(uint)page + 4);
                    if (!pager.Unpin(page) || !correct)
                    {
                        return 261;
                    }
                }

                if (!budget.Close() || store.Saves != pager.Writes || store.Saves + pager.MergedCommits != 32 ||
                    store.Rejected != 0 || store.Restores < 8 || pager.Failures != 0)
                {
                    return 262;
                }

                if (!VerifyDenseRetry(process, tag))
                {
                    return 266;
                }

                process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                    out ulong denied, out ulong failed, out int leases, out bool closed);
                return pages == baseline && peak == baseline + 2 && pending == 0 && denied == 0 &&
                    failed == 0 && leases == 0 && !closed ? 1340u : 263u;
            }
            finally
            {
                store.Clear();
            }
        }
    }

    internal static uint ContextPair(uint first, uint second, out ulong left, out ulong right, out int completed)
    {
        left = right = 0;
        completed = 0;
        if (first >= SchedulerManager.CpuCount || second >= SchedulerManager.CpuCount)
        {
            return 92;
        }

        ContextGroup group = new();
        ContextWorker a = new(group, 0, first);
        ContextWorker b = new(group, 1, second);
        Thread one = new(a.Run);
        Thread two = new(b.Run);
        try
        {
            one.Start();
            // Only one scheduler migration request may be pending at once.
            for (int wait = 0; wait < 400 && Volatile.Read(ref group.Progress[0]) == 0 &&
                Volatile.Read(ref group.Cancel) == 0; wait++)
            {
                Thread.Sleep(10);
            }

            if (Volatile.Read(ref group.Progress[0]) == 0)
            {
                Volatile.Write(ref group.Cancel, 1);
                return one.Join(6000) && a.Result != 0 ? a.Result : 264u;
            }

            two.Start();
            bool joinedA = one.Join(30000);
            bool joinedB = two.Join(30000);
            if (!joinedA || !joinedB)
            {
                return 264;
            }

            left = a.Id;
            right = b.Id;
            completed = a.Completed + b.Completed;
            if (a.Result != 1 || b.Result != 1)
            {
                return a.Result == 1 || ((a.Result == 254 || a.Result == 255) && b.Result != 1)
                    ? b.Result : a.Result;
            }

            return left != 0 && right != 0 && left != right && completed == 64 ? 1u : 265u;
        }
        finally
        {
            Volatile.Write(ref group.Cancel, 1);
        }
    }
}
