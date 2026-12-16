using System;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Return the per-worker file and swap writeback totals and merged commits.</summary>
    public static uint TestResumeAccounting(uint target, out ulong pid, out int misses, out int upgrades,
        out int fileWrites, out int fileMerged, out int swapWrites, out int swapMerged)
    {
        pid = 0;
        misses = upgrades = 0;
        OfflineAddressSpace.ResumeReport report = new();
        uint status = target != uint.MaxValue && target >= SchedulerManager.CpuCount ? 244u :
            OfflineAddressSpace.FileCycle(out pid, out misses, out upgrades, 5, target, report);
        fileWrites = report.FileWrites;
        fileMerged = report.FileMerged;
        swapWrites = report.SwapWrites;
        swapMerged = report.SwapMerged;
        return status;
    }

    /// <summary>Run the restartable user stream and count validated guest trap events.</summary>
    public static uint TestResume(out ulong pid, out int misses, out int upgrades) =>
        OfflineAddressSpace.FileCycle(out pid, out misses, out upgrades, 5);

    /// <summary>Check every native entry against one requested online logical processor.</summary>
    public static uint TestResumeOnCpu(uint target, out ulong pid, out int misses, out int upgrades)
    {
        pid = 0;
        misses = upgrades = 0;
        return target < SchedulerManager.CpuCount
            ? OfflineAddressSpace.FileCycle(out pid, out misses, out upgrades, 5, target) : 244u;
    }
}

internal sealed partial class OfflineAddressSpace
{
    internal sealed class ResumeReport
    {
        internal int FileWrites;
        internal int FileMerged;
        internal int SwapWrites;
        internal int SwapMerged;
    }

    private const int ResumeLength = 9 * FilePageBytes;
    private static int StreamOffset(int page) => page == 7 ? 4095 : page * 497;

    private static byte ResumeByte(int index)
    {
        int page = index / FilePageBytes;
        if (page >= 4)
        {
            return 0;
        }

        int delta = index % FilePageBytes == StreamOffset(page) ? 8 : 0;
        return (byte)((FilePattern(index) + delta) & 255);
    }

    // The short transfer is confined to the scratch diagnostic. The pager
    // must not publish this frame or advance the pending instruction.
    private sealed class ResumePrefix : PrefixPageStore
    {
        private readonly IVfsFileHandle _file;
        internal bool InterruptRead { get; set; }
        internal bool ShortRead { get; private set; }

        internal ResumePrefix(IVfsFileHandle file) : base(file, 4, 9)
        {
            _file = file;
        }

        internal override bool Load(int page, Frame frame)
        {
            if (!InterruptRead)
            {
                return base.Load(page, frame);
            }

            InterruptRead = false;
            byte[] partial = new byte[31];
            ShortRead = _file.TrySeek(page * Bytes, SeekWhence.Set) && _file.Read(partial) == partial.Length;
            frame.WriteWord(0, ulong.MaxValue);
            return false;
        }
    }

    private sealed partial class FileWindow
    {
        private static bool MatchStream(Frame frame, int page, int changes)
        {
            int offset = StreamOffset(page);
            for (int i = 0; i < FilePageBytes; i += 8)
            {
                ulong word = frame.ReadWord(i / 8);
                for (int b = 0; b < 8; b++)
                {
                    int at = i + b;
                    int expected = page < 4 ? FilePattern(page * FilePageBytes + at) : 0;
                    if (at == offset)
                    {
                        expected = (expected + changes) & 255;
                    }

                    if (((word >> (8 * b)) & 255) != (ulong)(uint)expected)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static uint Dispatch(Frame scratch, uint cpu, ulong physical, int step, uint sum) =>
            RootSwitchProbe.FileAccess(scratch.Physical, cpu, 18,
                physical, (uint)step, sum);

        private uint ExerciseResume(ProcessRecord process, Frame scratch, ulong baseline)
        {
            if (!process.Account.TrySetLimit(baseline + 3))
            {
                return 176;
            }

            ResidentBudget group = new(process.Account, 2, 3);
            ResumePrefix source = new(_handle);
            FilePageStore disk = new(_handle, ResumeLength);
            SparseSwapStore slots = new(_handle, disk, 4, 5, 4);
            ProcessPager? file = group.Open(source, 4, true);
            ProcessPager? heap = group.Open(slots, 4, true);
            if (file == null || heap == null || file.CommitDirty(0))
            {
                return 231;
            }

            // Enter with no data frame. Only a hardware miss may request I/O.
            uint cpu = SchedulerManager.GetCurrentCpuId();
            if (Target != uint.MaxValue && cpu != Target)
            {
                return 244;
            }

            uint ticket = Dispatch(scratch, cpu, 0, 0, 0);
            uint sum = 0;
            for (int step = 0; step < 72; step++)
            {
                int page = (int)((ticket >> 8) & 7);
                if ((ticket & 0xff00b8ffu) != (0x32008000u | sum) ||
                    ((ticket >> 16) & 255) != (uint)step || page != (step * 5 & 7))
                {
                    return 232;
                }

                Reads++;
                ProcessPager pager = page < 4 ? file : heap;
                int local = page & 3;
                if (step == 16 || step == 32 || step == 48 || step == 64)
                {
                    int limit = step == 16 ? 1 : step == 32 ? 2 : 3;
                    if (!group.Resize(0) || !group.Resize(limit))
                    {
                        return 233;
                    }
                }

                if (step == 32)
                {
                    source.InterruptRead = true;
                    if (pager.Pin(local, false) != null || !source.ShortRead || group.Resident != 0 ||
                        process.Account.Pages != baseline)
                    {
                        return 234;
                    }
                }

                Frame? frame = pager.Pin(local, false);
                if (frame == null)
                {
                    return 235;
                }

                bool released;
                uint failure = 0;
                try
                {
                    int changes = step / 8;
                    bool write = step < 64;
                    if (!MatchStream(frame, page, changes))
                    {
                        return 236;
                    }

                    int first = page < 4 ? FilePattern(page * FilePageBytes + StreamOffset(page)) : 0;
                    uint expected = (sum + (uint)(first + changes)) & 255u;
                    ticket = Dispatch(scratch, cpu, frame.Physical, step, sum);
                    if ((ticket >> 24) != 0x32 || ((ticket >> 16) & 255) != (uint)(step + 1) ||
                        (ticket & 255) != expected || ((ticket & 0x4000) != 0) != write ||
                        ((ticket & 0x8000) != 0) != (step < 71))
                    {
                        failure = 237;
                    }
                    else if (!MatchStream(frame, page, changes + (write ? 1 : 0)))
                    {
                        failure = 238;
                    }
                    else if (write)
                    {
                        if (!pager.CommitDirty(local))
                        {
                            failure = 239;
                        }
                        else
                        {
                            Writes++;
                        }
                    }

                    sum = ticket & 255;
                }
                finally
                {
                    released = pager.Unpin(local);
                }

                if (!released || failure != 0)
                {
                    return failure == 0 ? 240u : failure;
                }
            }

            if (SchedulerManager.GetCurrentCpuId() != cpu)
            {
                return 244;
            }

            bool closedGroup = group.Close();
            if (Report is ResumeReport report)
            {
                report.FileWrites = file.Writes;
                report.FileMerged = file.MergedCommits;
                report.SwapWrites = slots.Saves;
                report.SwapMerged = heap.MergedCommits;
            }

            if (!closedGroup || group.Resident != 0)
            {
                return 245;
            }

            if (Reads != 72 || Writes != 64)
            {
                return 241;
            }

            // Each half receives exactly 32 stores. A fault on an absent
            // translation can still find a resident, already dirty frame.
            if (file.Writes + file.MergedCommits != 32 || file.Failures != 0)
            {
                return 246;
            }

            if (heap.Writes + heap.MergedCommits != 32 || heap.Failures != 0 ||
                slots.Saves != heap.Writes || slots.ZeroDrops != 0)
            {
                return 247;
            }

            // Four first-time allocations. Every further successful save
            // must replace one of those slots. The last pass reloaded all four.
            if (slots.Used != 4 || slots.Rewrites + slots.Used != slots.Saves ||
                slots.Rejected != 0 || slots.Restores < 4)
            {
                return 248;
            }

            for (int page = 0; page < 4; page++)
            {
                slots.Forget(page);
            }

            Frame? zero = process.Account.Allocate(1);
            if (zero == null || !slots.ClearExtent(zero) || !process.Account.Release(zero))
            {
                return 242;
            }

            process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                out ulong denied, out ulong failed, out int leases, out bool closed);
            return pages == baseline && peak == baseline + 3 && pending == 0 && denied == 0 &&
                failed == 0 && leases == 0 && !closed ? 180u : 243u;
        }
    }
}
