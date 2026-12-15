using System;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "__cosmos_pair131")]
    [SuppressGCTransition]
    internal static partial uint PairAccess(ulong root, uint cpu, ulong left, ulong right);
}

public static partial class MemoryDiagnostics
{
    /// <summary>Exercise a common frame budget and a bounded sparse swap extent.</summary>
    public static uint TestWorkingSet(out ulong pid, out int reads, out int writes) =>
        OfflineAddressSpace.FileCycle(out pid, out reads, out writes, 4);
}

internal sealed partial class OfflineAddressSpace
{
    private const int PrefixPages = 4;
    private const int SpillSlots = 9;
    private const int VirtualPages = 64;
    private const int BudgetLength = (PrefixPages + SpillSlots) * FilePageBytes;

    private static byte BudgetByte(int index) => index < PrefixPages * FilePageBytes
        ? PagerByte(index, PrefixPages * FilePageBytes, false, true) : (byte)0;

    private sealed class SpillDisk : FilePageStore
    {
        internal bool InterruptNext { get; set; }
        internal bool Partial { get; private set; }

        internal SpillDisk(IVfsFileHandle file) : base(file, BudgetLength)
        {
        }

        protected override bool WriteAndFlush(IVfsFileHandle file, byte[] buffer, int count)
        {
            if (!InterruptNext)
            {
                return base.WriteAndFlush(file, buffer, count);
            }

            InterruptNext = false;
            Partial = file.Write(buffer.AsSpan(0, 77)) == 77 && file.TryFlush();
            return false;
        }
    }

    private sealed partial class FileWindow
    {
        private static bool Mark(ProcessPager pager, int page, ulong before, ulong after)
        {
            Frame? frame = pager.Pin(page, true);
            if (frame == null)
            {
                return false;
            }

            bool ok = true;
            for (int i = 0; i < FilePageBytes / 8; i++)
            {
                ulong expected = before == 0 ? 0 : before + (ulong)(uint)i;
                if (frame.ReadWord(i) != expected)
                {
                    ok = false;
                    break;
                }

                frame.WriteWord(i, after == 0 ? 0 : after + (ulong)(uint)i);
            }

            return pager.Unpin(page) && ok;
        }

        private static bool CheckMark(ProcessPager pager, int page, ulong value, Frame scratch)
        {
            Frame? frame = pager.Pin(page, false);
            if (frame == null)
            {
                return false;
            }

            bool ok;
            bool released;
            try
            {
                ok = RootSwitchProbe.FileAccess(scratch.Physical, SchedulerManager.GetCurrentCpuId(),
                    15, frame.Physical, (uint)(page + PrefixPages), FilePageBytes) == 1650;
                for (int i = 0; ok && i < FilePageBytes / 8; i++)
                {
                    ok = frame.ReadWord(i) == (value == 0 ? 0 : value + (ulong)(uint)i);
                }
            }
            finally
            {
                released = pager.Unpin(page);
            }

            return ok && released;
        }

        private static bool ChangeFile(ProcessPager pager, int page, Frame scratch)
        {
            Frame? frame = pager.Pin(page, true);
            if (frame == null)
            {
                return false;
            }

            bool ok;
            bool released;
            try
            {
                ok = RootSwitchProbe.FileAccess(scratch.Physical, SchedulerManager.GetCurrentCpuId(),
                    16, frame.Physical, (uint)page, FilePageBytes) == 1660;
            }
            finally
            {
                released = pager.Unpin(page);
            }

            return ok && released;
        }

        private static bool CrossBoundary(ProcessPager cache, ProcessPager heap, Frame scratch, bool inverted)
        {
            Frame? left = cache.Pin(0, true);
            if (left == null)
            {
                return false;
            }

            bool ok = false;
            bool released;
            try
            {
                Frame? right = heap.Pin(0, true);
                if (right != null)
                {
                    bool other;
                    try
                    {
                        ulong tail = 0;
                        for (int i = 0; i < 8; i++)
                        {
                            tail |= (ulong)BudgetByte(FilePageBytes - 8 + i) << (8 * i);
                        }

                        const ulong high = 0xffffffff00000000UL;
                        const ulong low = 0x00000000ffffffffUL;
                        ulong a = tail ^ (inverted ? high : 0UL);
                        ulong b = 7000UL ^ (inverted ? low : 0UL);
                        ok = left.ReadWord(511) == a && right.ReadWord(0) == b &&
                            RootSwitchProbe.PairAccess(scratch.Physical, SchedulerManager.GetCurrentCpuId(),
                                left.Physical, right.Physical) == 1710 &&
                            left.ReadWord(511) == (a ^ high) && right.ReadWord(0) == (b ^ low);
                    }
                    finally
                    {
                        other = heap.Unpin(0);
                    }

                    ok &= other;
                }
            }
            finally
            {
                released = cache.Unpin(0);
            }

            return ok && released;
        }

        private uint ExerciseBudget(ProcessRecord process, Frame scratch, ulong baseline)
        {
            if (!process.Account.TrySetLimit(baseline + 3))
            {
                return 176;
            }

            SpillDisk disk = new(_handle);
            SparseSwapStore store = new(_handle, disk, PrefixPages, SpillSlots, VirtualPages);
            PrefixPageStore file = new(_handle, PrefixPages, PrefixPages + SpillSlots);
            ResidentBudget group = new(process.Account, 2, 3);
            ProcessPager? cache = group.Open(file, 4, true);
            ProcessPager? heap = group.Open(store, 6, true);
            if (cache == null || heap == null || group.Open(file, 1, false) != null ||
                cache.Pin(PrefixPages, false) != null || heap.Pin(VirtualPages, false) != null)
            {
                return 211;
            }

            for (int i = 0; i < 3; i++)
            {
                if (cache.Pin(i, false) == null)
                {
                    return 212;
                }
            }

            if (group.Resize(2) || group.Limit != 3 || heap.Pin(0, false) != null ||
                group.Blocked != 2 || group.Close() || !cache.Unpin(0) || !cache.Unpin(1) ||
                !cache.Unpin(2) || !Mark(heap, 0, 0, 1000) || group.Transfers != 1 ||
                group.Clean != 1 || !group.Resize(0) || group.Resident != 0 ||
                heap.Pin(0, false) != null || !group.Resize(3))
            {
                return 213;
            }

            // Full rotation leaves eight pages in nine slots. Sparse virtual
            // indices catch accidental direct use of a page number as a slot.
            for (int i = 1; i < 8; i++)
            {
                if (!Mark(heap, i * 9, 0, (ulong)(uint)(1000 + i)) || group.Resident > 3)
                {
                    return 214;
                }
            }

            if (!group.Resize(0) || store.Used != 8 || group.Dirty == 0 || !group.Resize(2) ||
                !Mark(heap, 1, 0, 9000) || group.Sync() || store.Full != 1 ||
                !CheckMark(heap, 1, 9000, scratch) || !heap.DiscardAnonymous(1))
            {
                return 215;
            }

            if (!Mark(heap, 0, 1000, 7000))
            {
                return 216;
            }

            disk.InterruptNext = true;
            if (group.Sync() || !disk.Partial || store.Used != 8 || store.Rewrites != 0 ||
                !CheckMark(heap, 0, 7000, scratch))
            {
                return 217;
            }

            Frame? probe = process.Account.Allocate(1);
            if (probe == null)
            {
                return 218;
            }

            bool previous = store.Load(0, probe) && probe.ReadWord(0) == 1000 && probe.ReadWord(511) == 1511;
            if (!process.Account.Release(probe) || !previous || !group.Sync() || store.Rewrites != 1 ||
                !group.Resize(0) || !group.Resize(1) || !CheckMark(heap, 0, 7000, scratch))
            {
                return 218;
            }

            if (!Mark(heap, 9, 1001, 0) || !group.Sync() || store.ZeroDrops != 1 || store.Used != 7 ||
                !Mark(heap, 1, 0, 9000) || !group.Sync() || store.Used != 8)
            {
                return 219;
            }

            for (int i = 0; i < PrefixPages; i++)
            {
                if (!ChangeFile(cache, i, scratch) || !CheckMark(heap, i * 9,
                    i == 0 ? 7000UL : i == 1 ? 0UL : (ulong)(uint)(1000 + i), scratch))
                {
                    return 220;
                }
            }

            if (group.Transfers < 9 || !group.Resize(3) || !CheckMark(heap, 1, 9000, scratch))
            {
                return 221;
            }

            for (int i = 7; i >= 2; i--)
            {
                if (!CheckMark(heap, i * 9, (ulong)(uint)(1000 + i), scratch))
                {
                    return 222;
                }
            }

            if (!group.Resize(0) || !group.Resize(2) || !CrossBoundary(cache, heap, scratch, false) ||
                !group.Resize(0) || !group.Resize(2) || !CrossBoundary(cache, heap, scratch, true) ||
                !group.Resize(0) || !group.Resize(1) || !CheckMark(heap, 0, 7000, scratch))
            {
                return 229;
            }

            for (int page = 0; page < VirtualPages; page++)
            {
                if (!heap.DiscardAnonymous(page))
                {
                    return 223;
                }
            }

            if (store.Used != 0 || store.Rejected != 0 || store.Restores < 8 ||
                !group.Close() || group.Resident != 0 || cache.Pin(0, false) != null ||
                group.Resize(1) || !group.Close())
            {
                return 224;
            }

            Frame? clear = process.Account.Allocate(1);
            if (clear == null)
            {
                return 225;
            }

            bool cleared = store.ClearExtent(clear);
            if (!process.Account.Release(clear) || !cleared)
            {
                return 225;
            }

            Reads = cache.Loads + heap.Loads;
            Writes = cache.Writes + store.Saves;
            process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                out ulong denied, out ulong failed, out int leases, out bool closed);
            return pages == baseline && peak == baseline + 3 && pending == 0 && denied == 0 &&
                failed == 0 && leases == 0 && !closed && cache.Writes == 6 && store.Saves == 12 &&
                heap.Failures == 2 ? 180u : 226u;
        }
    }
}
