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
        internal Run? Next { get; set; }
    }

    private Scheduler.SpinLock _gate;
    private Run? _head;
    private bool _closed;
    private ulong _pages;
    private ulong _pending;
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
            if (_closed || pages < _pages || pages - _pages < _pending)
            {
                return false;
            }

            _limit = pages;
            return true;
        }
    }

    internal Run? Allocate(ulong count)
    {
        if (count == 0 || count > PageAllocator.TotalPageCount)
        {
            return null;
        }

        using (_gate.AcquireIrqSafe())
        {
            if (_closed)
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
            run.Address = (byte*)PageAllocator.AllocPages(PageType.Unmanaged, count, zero: true);
            if (run.Address == null)
            {
                return null;
            }

            using (_gate.AcquireIrqSafe())
            {
                if (_closed)
                {
                    return null;
                }

                _pending -= count;
                run.Next = _head;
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
                }

                if (run != null && allocated)
                {
                    Reclaim(run);
                }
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
                if (owner._closed || owner._leases == int.MaxValue)
                {
                    return null;
                }

                for (Run? current = owner._head; current != null; current = current.Next)
                {
                    if (current == run)
                    {
                        current.Borrowers++;
                        owner._leases++;
                        return lease;
                    }
                }

                return null;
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
                }
            }

            if (free)
            {
                Reclaim(_run);
            }

            return true;
        }
    }

    internal Lease? Borrow(Run run) => Lease.Acquire(this, run);

    internal bool Release(Run run)
    {
        using (_gate.AcquireIrqSafe())
        {
            Run? previous = null;
            Run? current = _head;
            while (current != null && current != run)
            {
                previous = current;
                current = current.Next;
            }

            if (current == null || current.Borrowers != 0)
            {
                return false;
            }

            if (previous == null)
            {
                _head = current.Next;
            }
            else
            {
                previous.Next = current.Next;
            }

            _pages -= current.Count;
        }

        Reclaim(run);
        return true;
    }

    internal void Close()
    {
        Run? reclaim = null;
        using (_gate.AcquireIrqSafe())
        {
            _closed = true;
            while (_head != null)
            {
                Run current = _head;
                _head = current.Next;
                current.Next = null;
                if (current.Borrowers == 0)
                {
                    _pages -= current.Count;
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
            Reclaim(reclaim);
            reclaim = next;
        }
    }

    private static void Reclaim(Run run)
    {
        byte* address = run.Address;
        run.Address = null;
        run.Next = null;
        PageAllocator.Free(address);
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
