using System;
using System.Threading;
using System.Collections.Generic;
using Cosmos.Kernel.Core.Scheduler;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

// A single process worker may edit the table between faults. Resolution runs
// after the native trap has detached the user leaf and returned to the worker.
// The caller must release a successful resolution after removing that leaf.
internal sealed class ProcessFaultMap
{
    private const ulong Page = 4096;
    private const ulong EndOfUser = 1UL << 47;
    private readonly ProcessRecord _owner;
    private Region?[] _regions = new Region?[8];
    private int _active;
    private int _count;
    private bool _published;
    private VfsMappedFile? _held;

    private sealed class Region
    {
        internal readonly ulong Start;
        internal readonly ulong End;
        internal readonly VfsMappedFile Mapping;
        internal readonly int View;
        internal readonly bool Writable;

        internal readonly int FirstPage;
        internal readonly bool MayWrite;
        internal readonly bool Executable;

        internal Region Slice(ulong start, ulong end, ulong destination, bool writable) =>
            new(destination, destination + (end - start), Mapping, View, writable,
                FirstPage + (int)((start - Start) / Page), MayWrite, Executable);

        internal Region(ulong start, ulong end, VfsMappedFile mapping, int view, bool writable,
            int firstPage, bool mayWrite, bool executable = false)
        {
            Start = start;
            End = end;
            Mapping = mapping;
            View = view;
            Writable = writable;
            FirstPage = firstPage;
            MayWrite = mayWrite;
            Executable = executable;
        }
    }

    private sealed class ByStart : IComparer<Region?>
    {
        internal static readonly ByStart Instance = new();
        public int Compare(Region? left, Region? right) =>
            (left?.Start ?? ulong.MaxValue).CompareTo(right?.Start ?? ulong.MaxValue);
    }

    internal ProcessFaultMap(ProcessRecord owner) => _owner = owner;

    // Executable regions are admitted only at initial image construction.
    // They cannot be upgraded to writable by Protect, nor created by Bind.
    internal bool AddImageSegment(ulong address, VfsMappedFile mapping, int view, bool writable, bool executable)
    {
        if (!Begin()) { return false; }
        try { return AddInitial(address, mapping, view, writable, executable); }
        catch (OutOfMemoryException) { return false; }
        finally { End(); }
    }

    // Used in ordinary scheduled context AFTER detaching the previous leaf.
    // No device I/O or allocation may occur directly in the trap handler.
    // The caller must install a user leaf with precisely these grants, then
    // detach it and invalidate the translation before calling Release.
    internal Frame? ResolveApplicationFault(ulong address, ulong error, ulong ip,
        out bool writable, out bool executable)
    {
        writable = executable = false;
        bool fetch = error == 20; // user instruction fetch, non-present
        if (address == 0 || address >= EndOfUser || ip == 0 || ip >= EndOfUser ||
            (!fetch && !ValidFault(error, ip)) || !Begin()) { return null; }
        try
        {
            if (_held != null) { return null; }
            _published = true;
            bool write = (error & 2) != 0;
            Frame? frame = ResolveCore(address, write, false, error == 6, fetch);
            if (frame == null) { return null; }
            writable = write;
            int index = FirstEndingAfter(address);
            executable = !write && index < _count && _regions[index]!.Start <= address && _regions[index]!.Executable;
            return frame;
        }
        finally { End(); }
    }

    // Metadata grows on demand. Allocation failure must not publish a partial edit.
    private bool EnsureCapacity(int required)
    {
        if (required <= _regions.Length) { return true; }
        if (required > Array.MaxLength) { return false; }
        int size = (int)Math.Min(Array.MaxLength, Math.Max((long)required, 2L * _regions.Length));
        try { Array.Resize(ref _regions, size); }
        catch (OutOfMemoryException) { return false; }
        return true;
    }

    private bool IsOwner => !_owner.StopRequested && SchedulerManager.CurrentMemoryOwner() == _owner;

    internal bool Add(ulong address, VfsMappedFile mapping, int view, bool writable)
    {
        if (!Begin()) { return false; }
        try { return AddInitial(address, mapping, view, writable); }
        catch (OutOfMemoryException) { return false; }
        finally { End(); }
    }

    private bool AddInitial(ulong address, VfsMappedFile mapping, int view, bool writable, bool executable = false)
    {
        if (_published || !IsOwner || (writable && executable) || !mapping.BelongsTo(_owner) ||
            address == 0 || address >= EndOfUser || address % Page != 0) { return false; }

        long length = mapping.Length64(view);
        if (length <= 0 || length % 4096 != 0 || (ulong)length > EndOfUser - address) { return false; }
        ulong end = address + (ulong)length;
        if (Reserved(address, end)) { return false; }
        int index = FirstEndingAfter(address);
        if (index < _count && _regions[index]!.Start < end) { return false; }
        if (!IsOwner || _count == Array.MaxLength || !EnsureCapacity(_count + 1)) { return false; }

        Region region = new(address, end, mapping, view, writable, 0, writable, executable);
        for (int i = _count; i > index; i--) { _regions[i] = _regions[i - 1]; }
        _regions[index] = region;
        _count++;
        return true;
    }

    // Reserve the maximum address ranges up front. Only the active portions
    // participate in fault resolution. The two outer pages are never valid.
    private sealed class Arena
    {
        internal readonly ulong Start;
        internal readonly ulong End;
        internal readonly VfsMappedFile Memory;
        internal readonly int View;
        internal readonly bool Down;
        internal int Pages;

        internal Arena(ulong start, int capacity, bool down, VfsMappedFile memory, int view)
        {
            Start = start;
            End = start + (ulong)capacity * Page;
            Down = down;
            Memory = memory;
            View = view;
        }

        internal bool Intersects(ulong start, ulong end) => start < End + Page && end > Start - Page;

        internal static Arena? Create(ProcessRecord owner, ulong start, int capacity, int privatePages, bool down)
        {
            VfsMappedFile memory = new(1, privatePages);
            bool keep = false;
            try
            {
                if (!memory.BelongsTo(owner)) { return null; }
                int view = memory.ReserveAnonymous64((long)capacity * 4096);
                if (view == 0) { return null; }
                Arena arena = new(start, capacity, down, memory, view);
                keep = true;
                return arena;
            }
            finally { if (!keep) { memory.Dispose(); } }
        }

        internal bool Resize(int pages)
        {
            if (pages < 0 || (ulong)pages > (End - Start) / Page || (Down && pages > Pages))
            {
                return false;
            }
            if (pages < Pages)
            {
                long offset = Down ? (long)(End - Start) - (long)Pages * 4096 : (long)pages * 4096;
                if (Memory.DiscardAnonymous64(View, offset, (long)(Pages - pages) * 4096) < 0) { return false; }
            }
            Pages = pages;
            return true;
        }
    }

    private Arena? _heap;
    private Arena? _stack;
    internal int StackPages => _stack?.Pages ?? 0;
    internal int HeapPages => _heap?.Pages ?? 0;

    private bool Reserved(ulong start, ulong end) =>
        _heap?.Intersects(start, end) == true || _stack?.Intersects(start, end) == true;

    private bool Available(ulong start, int capacity)
    {
        if (capacity < 1 || start < Page * 2 ||
            !ValidRange(start, (long)capacity * 4096)) { return false; }
        ulong end = start + (ulong)capacity * Page;
        if (end > EndOfUser - Page) { return false; }
        for (int i = 0; i < _count; i++)
        {
            Region region = _regions[i]!;
            if (region.Start < end + Page && region.End > start - Page) { return false; }
        }
        return true;
    }

    internal bool ReserveLayout(ulong heapStart, int heapCapacity, ulong stackStart, int stackCapacity) =>
        ReserveLayout(heapStart, heapCapacity, stackStart, stackCapacity,
            Math.Min(heapCapacity, VfsMappedFile.MaxPrivatePages), Math.Min(stackCapacity, VfsMappedFile.MaxPrivatePages));

    // Virtual reservations and logical committed-page quotas are independent.
    // A large address range need not allocate frames or metadata for every page.
    internal bool ReserveLayout(ulong heapStart, int heapCapacity, ulong stackStart, int stackCapacity,
        int heapPrivatePages, int stackPrivatePages)
    {
        if (heapPrivatePages < 1 || heapPrivatePages > heapCapacity || heapPrivatePages > VfsMappedFile.MaxPrivatePages ||
            stackPrivatePages < 1 || stackPrivatePages > stackCapacity || stackPrivatePages > VfsMappedFile.MaxPrivatePages || !Begin()) { return false; }
        try
        {
            if (_held != null || _heap != null || _stack != null ||
                !Available(heapStart, heapCapacity) || !Available(stackStart, stackCapacity) ||
                heapStart + (ulong)heapCapacity * Page + 2 * Page > stackStart) { return false; }
            Arena? heap = Arena.Create(_owner, heapStart, heapCapacity, heapPrivatePages, false);
            if (heap == null) { return false; }
            try
            {
                Arena? stack = Arena.Create(_owner, stackStart, stackCapacity, stackPrivatePages, true);
                if (stack == null) { return false; }
                _stack = stack;
                _heap = heap;
                return true;
            }
            finally { if (_heap == null) { heap.Memory.Dispose(); } }
        }
        finally { End(); }
    }

    internal bool SetHeapPages(int pages) => ResizeArena(false, pages);
    internal bool TrimStack(int pages) => ResizeArena(true, pages);

    // Seed one zeroed user stack page before the initial user entry. The
    // freestanding image starts with an empty argc/argv/env/auxv record.
    internal bool InitializeApplicationStack()
    {
        if (!Begin()) { return false; }
        try
        {
            if (_held != null || _stack == null || _stack.Pages != 0) { return false; }
            Frame? frame = ResolveArena(_stack, _stack.End - 48, true, false, true);
            if (frame == null) { return false; }
            try
            {
                for (int i = 0; i < 6; i++) { frame.WriteWord(4096 / 8 - 6 + i, 0); }
            }
            finally { ReleaseCore(); }
            return true;
        }
        finally { End(); }
    }

    private bool ResizeArena(bool down, int pages)
    {
        if (!Begin()) { return false; }
        try { return _held == null && (down ? _stack : _heap)?.Resize(pages) == true; }
        finally { End(); }
    }

    internal bool ReleaseLayout()
    {
        if (!Begin()) { return false; }
        try
        {
            if (_held != null || _heap == null || _stack == null) { return false; }
            Arena heap = _heap;
            Arena stack = _stack;
            _heap = null;
            _stack = null;
            try { stack.Memory.Dispose(); }
            finally { heap.Memory.Dispose(); }
            return true;
        }
        finally { End(); }
    }

    private Frame? ResolveArena(Arena arena, ulong address, bool write, bool delegated, bool stackMiss)
    {
        if (address < arena.Start || address >= arena.End) { return null; }
        int page = (int)((address - arena.Start) / Page);
        int depth = arena.Down ? (int)((arena.End - 1 - address) / Page) : page;
        bool grow = depth >= arena.Pages;
        // Only a genuine user non-present write may advance the stack.
        // A read with a speculative write hint cannot advance the boundary.
        if (grow && (!arena.Down || !stackMiss || depth != arena.Pages)) { return null; }
        int bytes;
        Frame? frame = delegated
            ? arena.Memory.PinForPager(_owner, arena.View, page, write, out bytes)
            : arena.Memory.PinHardware(arena.View, page, write, out bytes);
        if (frame == null) { return null; }
        if (bytes != 4096)
        {
            arena.Memory.ReturnHardware();
            return null;
        }
        _held = arena.Memory;
        if (grow) { arena.Pages++; }
        return frame;
    }

    private enum Edit { Bind, Protect, Remove, Move }

    // Changes apply to the software fault map between detached native leaves.
    // Removing an address does not destroy its backing view or aliases.
    internal bool Bind(ulong start, long length, VfsMappedFile mapping, int view, long offset, bool writable) =>
        Change(Edit.Bind, start, length, writable, 0, mapping, view, offset);

    internal bool Protect(ulong start, long length, bool writable) =>
        Change(Edit.Protect, start, length, writable);

    internal bool Unbind(ulong start, long length) => Change(Edit.Remove, start, length, false);

    internal bool Move(ulong start, long length, ulong target) =>
        Change(Edit.Move, start, length, false, target);

    private static bool ValidRange(ulong start, long length) =>
        start != 0 && start < EndOfUser && start % Page == 0 &&
        length > 0 && length % 4096 == 0 && (ulong)length <= EndOfUser - start;

    private bool Begin() => IsOwner && Interlocked.CompareExchange(ref _active, 1, 0) == 0;

    private void End() => Volatile.Write(ref _active, 0);

    private bool Change(Edit edit, ulong start, long length, bool writable, ulong target = 0,
        VfsMappedFile? mapping = null, int view = 0, long offset = 0)
    {
        if (!ValidRange(start, length) || !Begin()) { return false; }
        try { return ChangeCore(edit, start, length, writable, target, mapping, view, offset); }
        catch (OutOfMemoryException) { return false; }
        finally { End(); }
    }

    // Select and publish a free virtual range in one owner transaction. The
    // caller supplies an exclusive upper bound and a power-of-two alignment.
    // Zero denotes failure; no physical page is allocated by binding a view.
    internal ulong BindAnywhere(ulong lower, ulong upper, ulong alignment, long length,
        VfsMappedFile mapping, int view, long offset, bool writable)
    {
        if (length <= 0 || length % 4096 != 0 || lower < Page || lower >= upper ||
            upper > EndOfUser || alignment < Page || alignment > EndOfUser ||
            (alignment & (alignment - 1)) != 0 || !Begin()) { return 0; }
        try
        {
            if (_held != null) { return 0; }
            ulong candidate = AlignUp(lower, alignment);
            while (candidate < upper && (ulong)length <= upper - candidate)
            {
                ulong end = candidate + (ulong)length;
                // Reserved arenas include both inaccessible guard pages.
                ulong next = candidate;
                if (_heap is Arena heap && heap.Intersects(candidate, end)) { next = heap.End + Page; }
                if (_stack is Arena stack && stack.Intersects(candidate, end)) { next = Math.Max(next, stack.End + Page); }
                if (next != candidate)
                {
                    candidate = AlignUp(next, alignment);
                    continue;
                }
                int low = FirstEndingAfter(candidate);
                if (low < _count && _regions[low]!.Start < end)
                {
                    candidate = AlignUp(_regions[low]!.End, alignment);
                    continue;
                }
                return ChangeCore(Edit.Bind, candidate, length, writable, 0, mapping, view, offset)
                    ? candidate : 0;
            }
            return 0;
        }
        catch (OutOfMemoryException) { return 0; }
        finally { End(); }
    }

    // Inputs never exceed EndOfUser, so rounding cannot overflow ulong.
    private static ulong AlignUp(ulong value, ulong alignment) =>
        (value + alignment - 1) & ~(alignment - 1);

    private int FirstEndingAfter(ulong address)
    {
        int low = 0;
        int high = _count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (_regions[middle]!.End <= address) { low = middle + 1; }
            else { high = middle; }
        }
        return low;
    }

    private static bool CanMerge(Region left, Region right) =>
        left.End == right.Start && left.Mapping == right.Mapping && left.View == right.View &&
        left.Writable == right.Writable && left.MayWrite == right.MayWrite && left.Executable == right.Executable &&
        left.FirstPage + (int)((left.End - left.Start) / Page) == right.FirstPage;

    private static Region Join(Region left, Region right) =>
        new(left.Start, right.End, left.Mapping, left.View, left.Writable, left.FirstPage, left.MayWrite, left.Executable);

    // Bind is the common path. All allocation and validation precede the
    // insertion; only the suffix needs moving. Coalesce both neighbours.
    private bool BindCore(ulong start, ulong end, long length, VfsMappedFile? mapping,
        int view, long offset, bool writable)
    {
        if (mapping == null || !mapping.BelongsTo(_owner) || offset < 0 || offset % 4096 != 0 ||
            offset > mapping.Length64(view) - length) { return false; }
        int index = FirstEndingAfter(start);
        if (index < _count && _regions[index]!.Start < end) { return false; }
        Region region = new(start, end, mapping, view, writable, (int)(offset / 4096), writable);
        int first = index;
        int after = index;
        if (index > 0 && CanMerge(_regions[index - 1]!, region))
        {
            first--;
            region = Join(_regions[first]!, region);
        }
        if (index < _count && CanMerge(region, _regions[index]!))
        {
            region = Join(region, _regions[index]!);
            after++;
        }
        int removed = after - first;
        if (removed == 0 && _count == Array.MaxLength) { return false; }
        int required = _count - removed + 1;
        if (!IsOwner || !EnsureCapacity(required)) { return false; }
        Array.Copy(_regions, after, _regions, first + 1, _count - after);
        _regions[first] = region;
        if (required < _count) { _regions[required] = null; }
        _count = required;
        return true;
    }

    private bool ChangeCore(Edit edit, ulong start, long length, bool writable, ulong target,
        VfsMappedFile? mapping, int view, long offset)
    {
        if (_held != null || (edit == Edit.Move && !ValidRange(target, length))) { return false; }
        ulong end = start + (ulong)length;
        if (Reserved(start, end) ||
            (edit == Edit.Move && Reserved(target, target + (ulong)length))) { return false; }
        if (edit == Edit.Bind) { return BindCore(start, end, length, mapping, view, offset, writable); }
        ulong cursor = start;
        // At most two extra intervals from the boundary splits.
        if (_count > Array.MaxLength - 2) { return false; }
        Region?[] staging = new Region?[_count + 2];
        int count = 0;

        for (int i = 0; i < _count; i++)
        {
            Region old = _regions[i]!;
            if (old.End <= start || old.Start >= end)
            {
                staging[count++] = old;
                continue;
            }

            if (old.Start > cursor ||
                (edit == Edit.Protect && writable && !old.MayWrite)) { return false; }
            ulong stop = old.End < end ? old.End : end;
            if (old.Start < cursor)
            {
                staging[count++] = old.Slice(old.Start, cursor, old.Start, old.Writable);
            }
            if (edit == Edit.Protect || edit == Edit.Move)
            {
                ulong destination = edit == Edit.Move ? target + (cursor - start) : cursor;
                staging[count++] = old.Slice(cursor, stop, destination,
                    edit == Edit.Protect ? writable : old.Writable);
            }
            if (old.End > stop) { staging[count++] = old.Slice(stop, old.End, stop, old.Writable); }
            cursor = stop;
        }
        if (cursor != end) { return false; }

        // The staged intervals can move in either direction; sorting costs
        // O(n log n) instead of quadratic insertion sorting for large maps.
        Array.Sort(staging, 0, count, ByStart.Instance);
        int used = 0;
        for (int i = 0; i < count; i++)
        {
            Region current = staging[i]!;
            if (used != 0)
            {
                Region previous = staging[used - 1]!;
                if (previous.End > current.Start) { return false; }
                if (CanMerge(previous, current))
                {
                    staging[used - 1] = Join(previous, current);
                    continue;
                }
            }
            staging[used++] = current;
        }
        if (!IsOwner || !EnsureCapacity(used)) { return false; }
        for (int i = 0; i < used; i++) { _regions[i] = staging[i]; }
        for (int i = used; i < _count; i++) { _regions[i] = null; }
        _count = used;
        return true;
    }

    // Only user data misses and user write protection faults are eligible.
    // A predeclared read/modify/write stream must split private copies before
    // its read so the native write upgrade cannot affect a shared frame.
    private static bool ValidFault(ulong error, ulong ip) =>
        ip != 0 && ip < EndOfUser && (error == 4 || error == 6 || error == 7);

    // Single producer and consumer. The owner waits only after returning
    // from native code. The pager never installs a user translation.
    internal sealed class Pager : IDisposable
    {
        private readonly ProcessFaultMap _table;
        private readonly InterruptEvent _request = new();
        private readonly InterruptEvent _reply = new();
        private readonly InterruptEvent _drained = new();
        private readonly InterruptEvent _stopped = new();
        private readonly Thread _worker;
        private ulong _address;
        private bool _write;
        private bool _stackMiss;
        private bool _execute;
        private Frame? _result;
        private int _submitted;
        private int _completed;
        private int _closing;
        private int _inFlight;

        internal Pager(ProcessFaultMap table)
        {
            _table = table;
            _worker = new Thread(Run);
            _worker.Start();
        }

        internal int Completed => Volatile.Read(ref _completed);

        internal Frame? ResolveFault(ulong address, ulong error, ulong ip, bool prepareWrite)
        {
            if (!_table.Begin()) { return null; }
            try { return Submit(address, error, ip, prepareWrite); }
            finally { _table.End(); }
        }

        // Application faults use the same scheduled pager, but additionally
        // admit instruction misses in immutable executable regions.
        internal Frame? ResolveApplicationFault(ulong address, ulong error, ulong ip,
            out bool writable, out bool executable)
        {
            writable = executable = false;
            if (address == 0 || !_table.Begin()) { return null; }
            try
            {
                Frame? frame = Submit(address, error, ip, false, true);
                if (frame == null) { return null; }
                writable = (error & 2) != 0;
                int index = _table.FirstEndingAfter(address);
                executable = !writable && index < _table._count &&
                    _table._regions[index]!.Start <= address && _table._regions[index]!.Executable;
                return frame;
            }
            finally { _table.End(); }
        }

        private Frame? Submit(ulong address, ulong error, ulong ip, bool prepareWrite, bool application = false)
        {
            bool fetch = application && error == 20 && ip != 0 && ip < EndOfUser;
            if (!_table.IsOwner || (!fetch && !ValidFault(error, ip)) || address >= EndOfUser ||
                Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) { return null; }
            try
            {
                if (Volatile.Read(ref _closing) != 0 || _table._held != null ||
                    _submitted == int.MaxValue) { return null; }
                _table._published = true;
                _address = address;
                _stackMiss = error == 6;
                _execute = fetch;
                _write = prepareWrite || (error & 2) != 0;
                int sequence = _submitted + 1;
                Volatile.Write(ref _submitted, sequence);
                _request.Signal();
                _reply.Wait();
                Frame? result = _result;
                _result = null;
                if (Completed != sequence || !_table.IsOwner || Volatile.Read(ref _closing) != 0)
                {
                    if (result != null) { _table.ReleaseCore(); }
                    return null;
                }

                return result;
            }
            finally
            {
                Interlocked.Exchange(ref _inFlight, 0);
                if (Volatile.Read(ref _closing) != 0) { _drained.Signal(); }
            }
        }

        private void Run()
        {
            try
            {
                while (true)
                {
                    _request.Wait();
                    int sequence = Volatile.Read(ref _submitted);
                    if (sequence == Completed)
                    {
                        if (Volatile.Read(ref _closing) != 0) { return; }
                        continue;
                    }

                    try
                    {
                        _result = Volatile.Read(ref _closing) == 0 && !_table._owner.StopRequested
                            ? _table.ResolveCore(_address, _write, true, _stackMiss, _execute) : null;
                    }
                    catch (Exception)
                    {
                        _result = null;
                    }
                    finally
                    {
                        Volatile.Write(ref _completed, sequence);
                        _reply.Signal();
                    }
                }
            }
            finally { _stopped.Signal(); }
        }

        // The owner disposes after releasing its last native mapping.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closing, 1) != 0) { return; }
            if (Volatile.Read(ref _inFlight) != 0) { _drained.Wait(); }
            _request.Signal();
            _stopped.Wait();
        }
    }

    // Legacy data-only entry point. Reject gaps, kernel addresses, execute
    // requests and write escalation. PinHardware rechecks current grants.
    internal Frame? Resolve(ulong address, bool write, bool execute)
    {
        if (execute || address >= EndOfUser || !Begin()) { return null; }
        try
        {
            if (_held != null) { return null; }
            _published = true;
            return ResolveCore(address, write, false);
        }
        finally { End(); }
    }

    private Frame? ResolveCore(ulong address, bool write, bool delegated, bool stackMiss = false, bool execute = false)
    {
        if (_stack != null && _stack.Intersects(address, address + 1))
        {
            return execute ? null : ResolveArena(_stack, address, write, delegated, stackMiss);
        }
        if (_heap != null && _heap.Intersects(address, address + 1))
        {
            return execute ? null : ResolveArena(_heap, address, write, delegated, false);
        }
        int low = 0;
        int high = _count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            Region region = _regions[middle]!;
            if (address < region.Start) { high = middle; }
            else if (address >= region.End) { low = middle + 1; }
            else
            {
                if ((write && !region.Writable) || (execute && !region.Executable)) { return null; }
                int page = region.FirstPage + (int)((address - region.Start) / Page);
                int bytes;
                Frame? frame = delegated
                    ? region.Mapping.PinForPager(_owner, region.View, page, write, out bytes)
                    : region.Mapping.PinHardware(region.View, page, write, out bytes);
                if (frame == null) { return null; }
                if (bytes != 4096)
                {
                    region.Mapping.ReturnHardware();
                    return null;
                }

                _held = region.Mapping;
                return frame;
            }
        }

        return null;
    }

    internal bool Release()
    {
        // A retiring owner must still be able to return its lease.
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0) { return false; }
        try { return ReleaseCore(); }
        finally { End(); }
    }

    private bool ReleaseCore()
    {
        VfsMappedFile? mapping = _held;
        if (mapping == null) { return false; }
        _held = null;
        return mapping.ReturnHardware();
    }
}
