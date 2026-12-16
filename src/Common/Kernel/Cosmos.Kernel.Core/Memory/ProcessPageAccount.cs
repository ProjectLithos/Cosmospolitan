namespace Cosmos.Kernel.Core.Memory;

/// <summary>
/// One account per process lifetime. The owner must quiesce users and unmap
/// pages before release. A new account is required even when a PID is reused.
/// </summary>
internal sealed unsafe class ProcessPageAccount
{
    internal sealed class Run
    {
        internal byte* Address { get; set; }
        internal ulong Count { get; init; }
        internal ulong Physical => PageAllocator.VirtualToPhysical((ulong)Address);

        internal ulong ReadWord(int index)
        {
            return Address != null && (uint)index < PageAllocator.PageSize / sizeof(ulong)
                ? ((ulong*)Address)[index] : 0;
        }

        internal void WriteWord(int index, ulong value)
        {
            if (Address != null && (uint)index < PageAllocator.PageSize / sizeof(ulong))
            {
                ((ulong*)Address)[index] = value;
            }
        }

        internal int Borrowers { get; set; }
        // Membership is published and removed only under the owner's gate.
        // A detached run may remain alive through its outstanding leases.
        internal ProcessPageAccount? Owner { get; set; }
        internal Run? Previous { get; set; }
        internal Run? Next { get; set; }
    }

    private Scheduler.SpinLock _gate;
    private Run? _head;
    private bool _closed;
    private bool _retiring;
    private Mapping? _mappings;
    private int _mappingCount;
    private Mapping? _nextVictim;

    // Capture a bounded scan length. Membership may change between probes.
    internal int ReclaimCandidates()
    {
        using (_gate.AcquireIrqSafe())
        {
            return _retiring ? 0 : _mappingCount;
        }
    }

    // Only advance the cursor under the IRQ lock. The caller must acquire
    // the selected session separately before inspecting its page state.
    internal global::System.IDisposable? NextReclaimOwner()
    {
        using (_gate.AcquireIrqSafe())
        {
            if (_retiring) { return null; }
            Mapping? candidate = _nextVictim ?? _mappings;
            _nextVictim = candidate?.Next;
            return candidate?.Owner;
        }
    }

    internal sealed class Mapping
    {
        internal readonly global::System.IDisposable Owner;
        internal Mapping? Previous;
        internal Mapping? Next;
        internal bool Released;
        internal ProcessPageAccount? Account;
        internal int SwapSlots;

        internal Mapping(global::System.IDisposable owner) => Owner = owner;
    }

    private int _swapLimit;
    private int _swapPerMapping;
    private bool _anonymousSwap;
    private int _swapReserved;

    internal int ReservedSwapSlots
    {
        get
        {
            using (_gate.AcquireIrqSafe()) { return _swapReserved; }
        }
    }

    // Per-mapping limits apply at admission. Never revoke a live extent.
    internal bool TryConfigureSwap(int slots, int pagesPerFile, bool includeAnonymous = false)
    {
        if (slots < 0 || slots == 1 || pagesPerFile < 0 || pagesPerFile >= int.MaxValue / (int)PageAllocator.PageSize ||
            (slots == 0) != (pagesPerFile == 0)) { return false; }
        using (_gate.AcquireIrqSafe())
        {
            if (_retiring || _closed || slots < _swapReserved) { return false; }
            _swapLimit = slots;
            _swapPerMapping = pagesPerFile;
            _anonymousSwap = includeAnonymous && slots != 0;
            return true;
        }
    }

    // Charge the spare slot needed to replace a page without losing its old copy.
    internal int ReserveMappingSlots(Mapping item, int privatePages, bool anonymous)
    {
        using (_gate.AcquireIrqSafe())
        {
            if (_retiring || _closed || item.Account != this || item.Released ||
                item.SwapSlots != 0 || privatePages <= 0 || (anonymous && !_anonymousSwap)) { return 0; }
            int available = _swapLimit - _swapReserved;
            if (available < 2) { return 0; }
            int pages = privatePages < _swapPerMapping ? privatePages : _swapPerMapping;
            int slots = pages + 1 < available ? pages + 1 : available;
            item.SwapSlots = slots;
            _swapReserved += slots;
            return slots;
        }
    }

    internal void CancelMappingSlots(Mapping item)
    {
        using (_gate.AcquireIrqSafe())
        {
            if (item.Account == this) { ReturnSlotsLocked(item); }
        }
    }

    private void ReturnSlotsLocked(Mapping item)
    {
        _swapReserved -= item.SwapSlots;
        item.SwapSlots = 0;
    }

    internal bool RegisterMapping(Mapping item)
    {
        using (_gate.AcquireIrqSafe())
        {
            if (_retiring || _closed || _mappingCount == int.MaxValue) { return false; }
            if (item.Released || item.Account != null) { return false; }
            item.Account = this;
            item.Previous = null;
            item.Next = _mappings;
            _mappings?.Previous = item;
            _mappings = item;
            _mappingCount++;
            return true;
        }
    }

    internal void ReleaseMapping(Mapping item)
    {
        bool close;
        using (_gate.AcquireIrqSafe())
        {
            if (item.Released || item.Account != this) { return; }
            ReturnSlotsLocked(item);
            item.Account = null;
            item.Released = true;
            if (_nextVictim == item) { _nextVictim = item.Next; }
            if (!_retiring)
            {
                if (item.Previous == null) { _mappings = item.Next; }
                else { item.Previous.Next = item.Next; }
                item.Next?.Previous = item.Previous;
                item.Previous = null;
                item.Next = null;
            }

            _mappingCount--;
            close = _retiring && _mappingCount == 0;
        }

        if (close) { CloseFrames(); }
    }

    // Compressed storage is managed memory, not a free physical frame. Bound
    // aggregate payload plus a conservative per-array overhead, across all
    // mappings (including kernel-owned sessions). Zero tokens allocate nothing.
    private static Scheduler.SpinLock s_compressionGate;
    private static ulong s_compressedCharge;
    private ulong _compressedCharge;
    private const ulong CompressionOverhead = 32;

    private static ulong GlobalCompressionLimit => global::System.Math.Min(64UL * 1024 * 1024,
        PageAllocator.TotalPageCount / 32 * PageAllocator.PageSize);

    internal bool TryChargeCompression(int bytes)
    {
        if (bytes <= 0 || bytes > 1024) { return false; }
        ulong charge = (ulong)bytes + CompressionOverhead;
        ulong globalLimit = GlobalCompressionLimit;
        ulong accountLimit = global::System.Math.Min(8UL * 1024 * 1024, globalLimit / 4);
        using (s_compressionGate.AcquireIrqSafe())
        {
            if (charge > globalLimit || s_compressedCharge > globalLimit - charge ||
                charge > accountLimit || _compressedCharge > accountLimit - charge) { return false; }
            s_compressedCharge += charge;
            _compressedCharge += charge;
            return true;
        }
    }

    internal void ReturnCompression(int bytes)
    {
        if (bytes == 0) { return; }
        ulong charge = (ulong)bytes + CompressionOverhead;
        using (s_compressionGate.AcquireIrqSafe())
        {
            if (bytes < 0 || charge > _compressedCharge || charge > s_compressedCharge)
            { throw new global::System.InvalidOperationException("Invalid compressed page charge"); }
            _compressedCharge -= charge;
            s_compressedCharge -= charge;
        }
    }

    private ulong _pages;
    private ulong _pending;
    // Runs removed from the ownership list but not yet scrubbed/freed.
    private ulong _reclaiming;
    private bool _retirementPublished;
    private ulong _peak;
    private ulong _limit = ulong.MaxValue;
    private ulong _denied;
    private ulong _unavailable;
    private int _leases;

    internal ulong Pages
    {
        get
        {
            using (_gate.AcquireIrqSafe())
            {
                return _pages;
            }
        }
    }

    // One lock acquisition gives observers a consistent point-in-time view.
    internal void Snapshot(out ulong pages, out ulong peak, out ulong limit, out ulong pending,
        out ulong denied, out ulong unavailable, out int leases, out bool closed)
    {
        using (_gate.AcquireIrqSafe())
        {
            pages = _pages;
            peak = _peak;
            limit = _limit;
            pending = _pending;
            denied = _denied;
            unavailable = _unavailable;
            leases = _leases;
            closed = _closed;
        }
    }

    // A zero limit freezes an empty account. Existing processes are uncapped
    // unless their owner explicitly selects a budget.
    internal bool TrySetLimit(ulong pages)
    {
        using (_gate.AcquireIrqSafe())
        {
            if (_retiring || _closed || pages < _pages || pages - _pages < _pending)
            {
                return false;
            }

            _limit = pages;
            return true;
        }
    }

    // The system layer installs this once when reclaimable mappings exist.
    // Keep the pager's explicit-pressure overload independent so it can
    // recover within its own mapping before asking other processes.
    private static global::System.Func<ProcessPageAccount, int, bool>? s_recover;

    internal static void RegisterRecovery(global::System.Func<ProcessPageAccount, int, bool> callback)
    {
        global::System.Threading.Interlocked.CompareExchange(ref s_recover, callback, null);
    }

    internal Run? Allocate(ulong count)
    {
        Run? frame = Allocate(count, out bool pressure);
        if (frame != null || !pressure || count > 32) { return frame; }
        // Allocate has unwound its reservation and released the account lock.
        // A contiguous retry can still fail even after enough pages are free.
        global::System.Func<ProcessPageAccount, int, bool>? recover =
            global::System.Threading.Volatile.Read(ref s_recover);
        return recover != null && recover(this, (int)count) ? Allocate(count, out _) : null;
    }

    // Distinguish physical pressure from a closed account or a quota denial.
    internal Run? Allocate(ulong count, out bool physicalPressure)
    {
        physicalPressure = false;
        if (count == 0 || count > PageAllocator.TotalPageCount)
        {
            return null;
        }

        using (_gate.AcquireIrqSafe())
        {
            if (_closed || _retiring)
            {
                return null;
            }

            // Competing callers must see reservations before either can
            // leave the lock to enter the physical allocator.
            if (count > _limit - _pages - _pending)
            {
                _denied++;
                return null;
            }

            _pending += count;
        }

        Run? run = null;
        bool published = false;
        try
        {
            run = new Run { Count = count };
            run.Address = (byte*)PageAllocator.AllocProcessPages(count);
            if (run.Address == null)
            {
                physicalPressure = true;
                return null;
            }

            using (_gate.AcquireIrqSafe())
            {
                if (_closed || _retiring)
                {
                    return null;
                }

                _pending -= count;
                run.Owner = this;
                run.Previous = null;
                run.Next = _head;
                _head?.Previous = run;
                _head = run;
                _pages += count;
                if (_pages > _peak)
                {
                    _peak = _pages;
                }

                published = true;
            }

            return run;
        }
        finally
        {
            if (!published)
            {
                bool allocated = run != null && run.Address != null;
                using (_gate.AcquireIrqSafe())
                {
                    _pending -= count;
                    if (!allocated)
                    {
                        _unavailable++;
                    }
                    else { _reclaiming++; }
                }

                if (run != null && allocated)
                {
                    ReclaimTracked(run);
                }
                else { CompleteRetirementIfReady(); }
            }
        }
    }

    // A lease pins the physical run, not its virtual mappings. Callers must
    // first remove their mappings and complete any required TLB invalidation.
    internal sealed class Lease
    {
        private readonly ProcessPageAccount _owner;
        private readonly Run _run;
        private bool _returned;

        private Lease(ProcessPageAccount owner, Run run)
        {
            _owner = owner;
            _run = run;
        }

        internal static Lease? Acquire(ProcessPageAccount owner, Run run)
        {
            Lease lease = new(owner, run);
            using (owner._gate.AcquireIrqSafe())
            {
                if (owner._retiring || owner._closed || owner._leases == int.MaxValue)
                {
                    return null;
                }

                if (run.Owner != owner || run.Borrowers == int.MaxValue) { return null; }
                run.Borrowers++;
                owner._leases++;
                return lease;
            }
        }

        internal bool Return()
        {
            bool free;
            using (_owner._gate.AcquireIrqSafe())
            {
                if (_returned)
                {
                    return false;
                }

                _returned = true;
                _run.Borrowers--;
                _owner._leases--;
                free = _owner._closed && _run.Borrowers == 0;
                if (free)
                {
                    _owner._pages -= _run.Count;
                    _owner._reclaiming++;
                }
            }

            if (free)
            {
                _owner.ReclaimTracked(_run);
            }

            return true;
        }
    }

    internal Lease? Borrow(Run run) => Lease.Acquire(this, run);

    internal bool Release(Run run)
    {
        using (_gate.AcquireIrqSafe())
        {
            if (run.Owner != this || run.Borrowers != 0) { return false; }
            if (run.Previous == null) { _head = run.Next; }
            else { run.Previous.Next = run.Next; }
            run.Next?.Previous = run.Previous;
            run.Owner = null;
            run.Previous = null;
            run.Next = null;
            _pages -= run.Count;
            _reclaiming++;
        }

        ReclaimTracked(run);
        return true;
    }

    private Scheduler.ProcessRecord? _exiting;
    private global::System.Action<Scheduler.ProcessRecord>? _onRetired;

    internal void Close() => Close(null, null);

    internal void Close(Scheduler.ProcessRecord? exiting, global::System.Action<Scheduler.ProcessRecord>? onRetired)
    {
        Mapping? list;
        bool close;
        using (_gate.AcquireIrqSafe())
        {
            if (_retiring) { return; }
            _retiring = true;
            _exiting = exiting;
            _onRetired = onRetired;
            list = _mappings;
            _mappings = null;
            _nextVictim = null;
            close = _mappingCount == 0;
        }

        // Never dispose a mapping under the account lock. An active operation
        // retains all account frames until its final Exit releases membership.
        if (close) { CloseFrames(); }
        while (list != null)
        {
            Mapping item = list;
            list = item.Next;
            item.Next = null;
            item.Previous = null;
            item.Owner.Dispose();
        }
    }

    private void CloseFrames()
    {
        Run? reclaim = null;
        using (_gate.AcquireIrqSafe())
        {
            _closed = true;
            while (_head != null)
            {
                Run current = _head;
                _head = current.Next;
                _head?.Previous = null;
                current.Owner = null;
                current.Previous = null;
                current.Next = null;
                if (current.Borrowers == 0)
                {
                    _pages -= current.Count;
                    _reclaiming++;
                    current.Next = reclaim;
                    reclaim = current;
                }
                // Outstanding leases keep detached runs alive. Their final
                // return performs exactly one physical release.
            }
        }

        while (reclaim != null)
        {
            Run? next = reclaim.Next;
            ReclaimTracked(reclaim);
            reclaim = next;
        }
        CompleteRetirementIfReady();
    }

    // A closed account rejects new work immediately, but process exit is not
    // complete until pending allocations have unwound and every physical run
    // (including detached borrowed runs) has actually been scrubbed and freed.
    private void CompleteRetirementIfReady()
    {
        Scheduler.ProcessRecord? exiting;
        global::System.Action<Scheduler.ProcessRecord>? callback;
        using (_gate.AcquireIrqSafe())
        {
            if (!_closed || _retirementPublished || _mappingCount != 0 ||
                _pending != 0 || _pages != 0 || _leases != 0 || _reclaiming != 0) { return; }
            _retirementPublished = true;
            exiting = _exiting;
            callback = _onRetired;
            _exiting = null;
            _onRetired = null;
        }
        if (exiting != null) { callback?.Invoke(exiting); }
    }

    private void ReclaimTracked(Run run)
    {
        byte* address = run.Address;
        run.Address = null;
        run.Next = null;
        PageAllocator.Free(address);
        using (_gate.AcquireIrqSafe()) { _reclaiming--; }
        CompleteRetirementIfReady();
    }

    internal static bool SelfTest()
    {
        ProcessPageAccount first = new();
        ProcessPageAccount second = new();
        try
        {
            if (first.Allocate(0) != null || first.Allocate(ulong.MaxValue) != null)
            {
                return false;
            }

            Run? pair = first.Allocate(2);
            Run? single = first.Allocate(1);
            Run? other = second.Allocate(1);
            if (pair == null || single == null || other == null ||
                first.Pages != 3 || second.Pages != 1 || second.Release(pair))
            {
                return false;
            }

            other.Address[0] = 42;
            for (ulong i = 0; i < pair.Count * PageAllocator.PageSize; i++)
            {
                if (pair.Address[i] != 0)
                {
                    return false;
                }

                pair.Address[i] = 123;
            }

            ulong before = PageAllocator.ScrubbedPages;
            if (!first.Release(pair) || first.Release(pair) || first.Pages != 1 ||
                PageAllocator.ScrubbedPages - before < 2)
            {
                return false;
            }

            first.Close();
            return first.Pages == 0 && single.Address == null && !first.Release(single) &&
                first.Allocate(1) == null && second.Pages == 1 && other.Address[0] == 42;
        }
        finally
        {
            first.Close();
            second.Close();
        }
    }
}
