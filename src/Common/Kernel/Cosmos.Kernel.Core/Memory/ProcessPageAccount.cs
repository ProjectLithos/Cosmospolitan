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

        internal Run? Next { get; set; }
    }

    private Scheduler.SpinLock _gate;
    private Run? _head;
    private bool _closed;
    private ulong _pages;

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
        }

        // Allocate metadata first. Neither the managed heap nor the page
        // allocator is entered while holding the account lock.
        Run run = new() { Count = count };
        run.Address = (byte*)PageAllocator.AllocPages(PageType.Unmanaged, count, zero: true);
        if (run.Address == null)
        {
            return null;
        }

        using (_gate.AcquireIrqSafe())
        {
            if (!_closed)
            {
                run.Next = _head;
                _head = run;
                _pages += count;
                return run;
            }
        }

        // Close won the race before publication.
        Reclaim(run);
        return null;
    }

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

            if (current == null)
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
        Run? current;
        using (_gate.AcquireIrqSafe())
        {
            _closed = true;
            current = _head;
            _head = null;
            _pages = 0;
        }

        while (current != null)
        {
            Run? next = current.Next;
            Reclaim(current);
            current = next;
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
