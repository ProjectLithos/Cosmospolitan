using System;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Mix sparse and dense process pages under a changing frame budget.</summary>
    public static uint TestTieredPages(uint target, out ulong pid, out int packed, out int spilled) =>
        OfflineAddressSpace.FileCycle(out pid, out packed, out spilled, 6, target);
}

internal sealed partial class OfflineAddressSpace
{
    private const int TierLength = 9 * FilePageBytes;

    private sealed class TierDisk : FilePageStore
    {
        internal bool Interrupt { get; set; }
        internal bool DamageNextRead { get; set; }
        internal int Interrupted { get; private set; }

        internal TierDisk(IVfsFileHandle file) : base(file, TierLength)
        {
        }

        internal override bool Load(int page, Frame frame)
        {
            if (!base.Load(page, frame))
            {
                return false;
            }

            if (DamageNextRead)
            {
                // Change only the incoming frame. The stored image stays valid for retry.
                DamageNextRead = false;
                frame.WriteWord(401, frame.ReadWord(401) ^ 1UL);
            }

            return true;
        }

        protected override bool WriteAndFlush(IVfsFileHandle file, byte[] buffer, int count)
        {
            if (!Interrupt)
            {
                return base.WriteAndFlush(file, buffer, count);
            }

            Interrupt = false;
            if (file.Write(buffer.AsSpan(0, 113)) == 113 && file.TryFlush())
            {
                Interrupted++;
            }

            return false;
        }
    }

    private sealed partial class FileWindow
    {
        // The user instruction addresses one counter per page. All other
        // words vary by phase so stale copies and partial writes are visible.
        private static ulong TierWord(ulong tag, int page, int phase, int word)
        {
            if (phase < 0)
            {
                return 0;
            }

            if (word == page * 71)
            {
                return tag + (ulong)(uint)(page + phase + 1);
            }

            if (phase == 0 || phase == 3)
            {
                return word == 511 ? tag + (ulong)(uint)(phase + page + 17) : 0;
            }

            return tag ^ ((ulong)(uint)phase << 32) ^ ((ulong)(uint)page << 16) ^ (ulong)(uint)(word + 1);
        }

        private static bool CheckTier(Frame frame, ulong tag, int page, int phase)
        {
            for (int i = 0; i < 512; i++)
            {
                if (frame.ReadWord(i) != TierWord(tag, page, phase, i))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool RetryTier(ProcessRecord process, ProcessPager pager, TieredPageStore store,
            TierDisk disk, ulong tag, int phase)
        {
            disk.Interrupt = true;
            if (pager.Trim(0) || disk.Interrupted != phase || pager.Resident != 1 ||
                store.FailedWrites != phase)
            {
                return false;
            }

            Frame? probe = process.Account.Allocate(1);
            if (probe == null)
            {
                return false;
            }

            bool old = store.Load(0, probe) && CheckTier(probe, tag, 0, phase - 1);
            if (!process.Account.Release(probe) || !old)
            {
                return false;
            }

            Frame? current = pager.Pin(0, false);
            if (current == null)
            {
                return false;
            }

            bool dirty = CheckTier(current, tag, 0, phase);
            return pager.Unpin(0) && dirty && pager.Trim(0);
        }

        private uint ExerciseTiered(ProcessRecord process, Frame scratch, ulong baseline)
        {
            if (scratch.Count != 15 || !process.Account.TrySetLimit(baseline + 2))
            {
                return 270;
            }

            TierDisk disk = new(_handle);
            SparseSwapStore swap = new(_handle, disk, 0, 9, 8);
            TieredPageStore store = new(swap, 8, 4);
            ResidentBudget group = new(process.Account, 1, 1);
            ProcessPager? pager = group.Open(store, 3, true);
            if (pager == null)
            {
                return 270;
            }

            uint cpu = SchedulerManager.GetCurrentCpuId();
            if (Target != uint.MaxValue && Target != cpu)
            {
                return 244;
            }

            ulong tag = (3UL << 48) | (process.Id & 0x0000ffffffffffffUL);
            uint request = RootSwitchProbe.ResumeContext(scratch.Physical, cpu, 0, 0, tag);
            for (int step = 0; step < 32; step++)
            {
                int phase = step / 8;
                int page = step * 5 & 7;
                if (request != (0x34000000u | ((uint)step << 8) | (uint)page))
                {
                    return request == 250 || request == 251 || (request >= 267 && request <= 269) ? request : 271u;
                }

                if (step % 8 == 0 && !group.Resize(phase == 1 || phase == 2 ? 2 : 1))
                {
                    return 272;
                }

                if (step == 16)
                {
                    disk.DamageNextRead = true;
                    if (pager.Pin(page, false) != null || disk.DamageNextRead || swap.Rejected != 1 ||
                        group.Resident != 0 || process.Account.Pages != baseline)
                    {
                        return 286;
                    }
                }

                Frame? frame = pager.Pin(page, true);
                if (frame == null)
                {
                    return 273;
                }

                bool released;
                bool valid;
                try
                {
                    if (!CheckTier(frame, tag, page, phase - 1))
                    {
                        return 274;
                    }

                    for (int i = 0; i < 512; i++)
                    {
                        ulong value = TierWord(tag, page, phase, i);
                        frame.WriteWord(i, i == page * 71 ? value - 1 : value);
                    }

                    request = RootSwitchProbe.ResumeContext(scratch.Physical, cpu, frame.Physical, (uint)step, tag);
                    if (request == 250 || request == 251 || (request >= 267 && request <= 269))
                    {
                        return request;
                    }

                    valid = CheckTier(frame, tag, page, phase);
                }
                finally
                {
                    released = pager.Unpin(page);
                }

                if (!valid || !released)
                {
                    return 275;
                }

                if ((step == 8 || step == 16) && !RetryTier(process, pager, store, disk, tag, phase))
                {
                    return step == 8 ? 276u : 277u;
                }

                if (step % 8 == 7)
                {
                    int packed = phase == 1 || phase == 2 ? 0 : 4;
                    if (!group.Resize(0) || store.Compressed != packed || store.DiskPages != 8 - packed)
                    {
                        return 278;
                    }
                }
            }

            Reads = store.PackedWrites;
            Writes = store.DiskWrites;
            if (request != 1340 || Reads != 8 || Writes != 24 || store.Demotions != 4 ||
                store.Promotions != 4 || store.Overflow != 8 || pager.Failures != 2 ||
                store.FailedWrites != 2 || swap.Rejected != 1 || !group.Resize(2))
            {
                return 279;
            }

            for (int page = 7; page >= 0; page--)
            {
                Frame? frame = pager.Pin(page, true);
                if (frame == null)
                {
                    return 280;
                }

                bool correct = CheckTier(frame, tag, page, 3);
                for (int i = 0; i < 512; i++)
                {
                    frame.WriteWord(i, 0);
                }

                if (!pager.Unpin(page) || !correct)
                {
                    return 280;
                }
            }

            if (!group.Resize(0) || store.ZeroDrops != 8 || store.DiskPages != 0 ||
                store.Compressed != 0 || !group.Resize(1))
            {
                return 281;
            }

            for (int page = 0; page < 8; page++)
            {
                Frame? frame = pager.Pin(page, false);
                if (frame == null)
                {
                    return 282;
                }

                bool correct = CheckTier(frame, tag, page, -1);
                if (!pager.Unpin(page) || !correct || !pager.DiscardAnonymous(page))
                {
                    return 282;
                }
            }

            if (!group.Close() || pager.Writes != 40)
            {
                return 283;
            }

            Frame? clear = process.Account.Allocate(1);
            if (clear == null || !store.Retire(clear) || !process.Account.Release(clear))
            {
                return 284;
            }

            process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                out ulong denied, out ulong failed, out int leases, out bool closed);
            return pages == baseline && peak == baseline + 2 && pending == 0 && denied == 0 &&
                failed == 0 && leases == 0 && !closed && SchedulerManager.GetCurrentCpuId() == cpu ? 180u : 285u;
        }
    }
}
