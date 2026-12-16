using System;
using System.Threading;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

public sealed partial class VfsMappedFile
{
    // Intrusive membership avoids allocating registry entries during pressure.
    // Never hold this lock while acquiring a session or calling into the VFS.
    private static global::Cosmos.Kernel.Core.Scheduler.SpinLock s_registryGate;
    private static VfsMappedFile? s_first;
    private static VfsMappedFile? s_cursor;
    private static int s_count;
    private static int s_sweeping;
    private static int s_belowReserve;
    // One long-lived scheduled worker, created only when the first mapping
    // can donate memory. No allocation or filesystem callback in an IRQ.
    private static int s_pressureWorker;
    private VfsMappedFile? _previous;
    private VfsMappedFile? _next;
    private bool _registered;
    private static readonly byte[] s_zeroToken = Array.Empty<byte>();

    private void RegisterForReclaim()
    {
        ProcessPageAccount.RegisterRecovery(RecoverDirect);
        using (s_registryGate.AcquireIrqSafe())
        {
            if (_registered || _disposed) { return; }
            _next = s_first;
            _next?._previous = this;
            s_first = this;
            _registered = true;
            s_count++;
        }
        StartPressureWorker();
    }

    private void UnregisterForReclaim()
    {
        using (s_registryGate.AcquireIrqSafe())
        {
            if (!_registered) { return; }
            if (_previous == null) { s_first = _next; }
            else { _previous._next = _next; }
            _next?._previous = _previous;
            if (s_cursor == this) { s_cursor = _next; }
            _previous = null;
            _next = null;
            _registered = false;
            s_count--;
        }
    }

    private static VfsMappedFile? NextSession()
    {
        using (s_registryGate.AcquireIrqSafe())
        {
            VfsMappedFile? donor = s_cursor ?? s_first;
            s_cursor = donor?._next;
            return donor;
        }
    }

    private static int SessionCount()
    {
        using (s_registryGate.AcquireIrqSafe()) { return s_count; }
    }

    internal struct PressureResult
    {
        internal int Clean;
        internal int Zero;
        internal int Packed;
        internal int Disk;
        internal int Freed => Clean + Zero + Packed + Disk;
    }

    private enum Tier { Cache, Zero, Pack, Disk }

    // A zero private page can mask nonzero backing bytes. Keep the cell,
    // sharing count and COW identity even though no payload is needed.
    private bool DropZeroFrame()
    {
        foreach (View? view in _views)
        {
            if (view == null) { continue; }
            foreach (Cell? cell in view.Data.Rows)
            {
                Frame? frame = cell?.Run;
                if (cell == null || frame == null) { continue; }
                int word = 0;
                while (word < PageSize / 8 && frame.ReadWord(word) == 0) { word++; }
                if (word != PageSize / 8 || !_account.Release(frame)) { continue; }
                cell.Run = null;
                cell.Packed = s_zeroToken;
                cell.Check = 0;
                _cold++;
                return true;
            }
        }
        return false;
    }

    // The caller receives a count only. The donor retains all backing, keys
    // and ownership. Foreign private pages never use caller-provided handles.
    private bool Donate(Tier tier, ref PressureResult result)
    {
        if (Volatile.Read(ref _closing) != 0 ||
            Interlocked.CompareExchange(ref _busy, 1, 0) != 0) { return false; }
        try
        {
            if (Volatile.Read(ref _closing) != 0 || _process?.StopRequested == true) { return false; }
            if (tier == Tier.Cache)
            {
                if (_cache?.EvictOne(false) != true) { return false; }
                result.Clean++;
                return true;
            }
            if (_process == null || _live == _cold + _onDisk) { return false; }
            if (tier == Tier.Zero)
            {
                if (!DropZeroFrame()) { return false; }
                result.Zero++;
                return true;
            }
            if (tier == Tier.Pack)
            {
                if (!RecoverPrivate(-1, -1, Recovery.Compress)) { return false; }
                result.Packed++;
                return true;
            }
            if (_scratch == null || !RecoverPrivate(-1, -1, Recovery.Spill)) { return false; }
            result.Disk++;
            return true;
        }
        finally { Exit(); }
    }

    // Local requests use the owner's own cursor. Global requests rotate
    // through all sessions and skip the allocation's entire account.
    private static PressureResult Sweep(ProcessPageAccount? account, bool local, int goal, Tier last)
    {
        PressureResult result = default;
        int population = local ? account!.ReclaimCandidates() : SessionCount();
        if (population == 0) { return result; }
        for (int rank = 0; rank <= (int)last && result.Freed < goal; rank++)
        {
            int remaining = population;
            while (remaining-- > 0 && result.Freed < goal)
            {
                VfsMappedFile? donor = local ? account!.NextReclaimOwner() as VfsMappedFile : NextSession();
                if (donor == null || (account != null && (donor._account == account) != local)) { continue; }
                if (donor.Donate((Tier)rank, ref result)) { remaining = population; }
            }
        }
        return result;
    }

    internal static PressureResult TrimWorkingSet(ProcessRecord process, int maximum)
    {
        if (maximum < 1 || maximum > 256 || process.StopRequested ||
            SchedulerManager.CurrentMemoryOwner() != process) { return default; }
        return Sweep(process.Account, true, maximum, Tier.Disk);
    }

    // Sample only after new frame allocations. Hysteresis prevents repeated
    // entry at the boundary. Routine sweeps avoid disk I/O and managed packing.
    private void MaintainReserve()
    {
        ulong low = Math.Min(256UL, PageAllocator.TotalPageCount / 128);
        if (low == 0) { return; }
        ulong free = PageAllocator.FreePageCount;
        ulong high = low + Math.Max(1UL, low / 2);
        if (free >= high)
        {
            Volatile.Write(ref s_belowReserve, 0);
            return;
        }
        if (free > low && Volatile.Read(ref s_belowReserve) == 0) { return; }
        Volatile.Write(ref s_belowReserve, 1);
        ReclaimAcrossAccounts((int)Math.Min(16UL, high - free), Tier.Zero);
        // This call site is a scheduled mapping operation, not a raw page
        // allocator or interrupt path. Under critical pressure allow bounded
        // compressed/disk recovery after clean/zero donation was exhausted.
        free = PageAllocator.FreePageCount;
        if (free < Math.Max(1UL, low / 2))
        {
            ReclaimAcrossAccounts((int)Math.Min(16UL, high - free), Tier.Disk);
        }
    }

    private static void StartPressureWorker()
    {
        if (!SchedulerManager.IsReady || Interlocked.CompareExchange(ref s_pressureWorker, 1, 0) != 0)
        {
            return;
        }

        try
        {
            Thread worker = new(PressureWorker);
            worker.Start();
        }
        catch (Exception)
        {
            // Mapping admission must not fail merely because the optional
            // service could not start. The next mapping retries startup.
            Volatile.Write(ref s_pressureWorker, 0);
        }
    }

    // Observe the same physical free-page count used by the raw allocator.
    // This also catches pressure from GC, stacks, page tables and drivers,
    // even when there are no new process-page allocations. All reclaim runs
    // in normal scheduled context. A bounded pass cannot monopolise a CPU.
    private static void PressureWorker()
    {
        while (true)
        {
            int delay = 250;
            try
            {
                ulong low = Math.Min(256UL, PageAllocator.TotalPageCount / 128);
                ulong free = PageAllocator.FreePageCount;
                ulong high = low + Math.Max(1UL, low / 2);
                // Contiguous allocation can fail even with ample free RAM.
                // Reclaim movable pager frames asynchronously; never move
                // a pinned frame or invoke the pager from the allocator.
                ulong fragmented = PageAllocator.TakeFragmentationRequest();
                if (fragmented != 0 && SessionCount() != 0)
                {
                    int goal = (int)Math.Min(64UL, fragmented);
                    if (RunSweep(null, goal, Tier.Disk)) { delay = 20; }
                }
                if (low != 0 && free < high && SessionCount() != 0 &&
                    (free <= low || Volatile.Read(ref s_belowReserve) != 0))
                {
                    Volatile.Write(ref s_belowReserve, 1);
                    // No excluded account: the kernel does not own any
                    // specific process's working set. Always evict clean
                    // and zero pages before allocating compressed buffers.
                    int goal = (int)Math.Min(32UL, high - free);
                    bool recovered = RunSweep(null, goal, Tier.Zero);
                    free = PageAllocator.FreePageCount;
                    if (free < Math.Max(1UL, low / 2))
                    {
                        recovered |= RunSweep(null, (int)Math.Min(32UL, high - free), Tier.Disk);
                    }
                    delay = recovered ? 20 : 100;
                }
                else if (free >= high)
                {
                    Volatile.Write(ref s_belowReserve, 0);
                }
            }
            catch (Exception)
            {
                // A failing backing store must not kill the global service.
                // Each donor releases its gate in finally; retry with backoff.
                delay = 1000;
            }
            Thread.Sleep(delay);
        }
    }

    // Direct physical allocations can reclaim clean/zero pages from their
    // own idle mappings before crossing account boundaries. No packing or
    // disk I/O on this generic path, and no recovery for a quota denial.
    private static bool RecoverDirect(ProcessPageAccount account, int goal)
    {
        if (Interlocked.CompareExchange(ref s_sweeping, 1, 0) != 0) { return false; }
        try
        {
            PressureResult own = Sweep(account, true, goal, Tier.Zero);
            int remaining = goal - own.Freed;
            return remaining <= 0 || Sweep(account, false, remaining, Tier.Zero).Freed != 0 ||
                own.Freed != 0;
        }
        finally { Volatile.Write(ref s_sweeping, 0); }
    }

    private bool ReclaimAcrossAccounts(int goal, Tier last) => RunSweep(_account, goal, last);

    private static bool RunSweep(ProcessPageAccount? account, int goal, Tier last)
    {
        if (Interlocked.CompareExchange(ref s_sweeping, 1, 0) != 0) { return false; }
        try { return Sweep(account, false, goal, last).Freed != 0; }
        finally { Volatile.Write(ref s_sweeping, 0); }
    }
}
