using System;
using System.Threading;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

/// <summary>
/// Bounded views of anonymous memory or a stable VFS file. Edits are private to the mapping session.
/// Share aliases an image. Fork shares its current pages until the next write.
/// The owner must exclude external changes to the file until disposal.
/// Operations fail on contention. View IDs are local to one session.
/// </summary>
public sealed partial class VfsMappedFile : IDisposable
{
    private const int PageSize = 4096;
    internal const int MaxPrivatePages = int.MaxValue / PageSize;
    internal const int MaxVirtualPages = int.MaxValue;
    internal const long MaxVirtualBytes = (long)MaxVirtualPages * PageSize;
    private readonly ProcessPageAccount _account;
    private readonly bool _ownsAccount;
    private readonly ProcessRecord? _process;
    private readonly ProcessPageAccount.Mapping? _membership;
    private readonly int _cacheLimit;
    private readonly int _privateLimit;
    private View?[] _views = new View?[8];
    private int _freeView;
    private Cell?[] _pending = Array.Empty<Cell?>();
    private IVfsFileHandle? _owned;
    private IVfsFileHandle? _source;
    private ProcessPager? _cache;
    private SparseSwapStore? _swap;
    private Cell?[]? _slots;
    private int[]? _freeSwapSlots;
    private int _freeSwapCount;
    private int _onDisk;
    private bool _anonymous;
    private int _last;
    private int _live;
    private int _copies;
    private int _splits;
    private int _rollbacks;
    private int _busy;
    private int _closing;
    private bool _disposed;
    private int _borrowed = -1;
    private ProcessPageAccount.Lease? _lease;

    private sealed class Cell
    {
        internal readonly int Page;
        internal Frame? Run;
        internal byte[]? Packed;
        internal uint Check;
        internal int SwapIndex = -1;
        internal int References = 1;

        internal Cell(int page, Frame run)
        {
            Page = page;
            Run = run;
        }
    }

    // Dense sorted metadata for only materialised pages. Empty reservations
    // and snapshots of empty ranges allocate no page-index array. Capacity
    // is reserved before a transactional edit changes any references.
    private sealed class Image
    {
        internal int Owners;
        internal bool Sealed;
        internal readonly long Start;
        internal readonly long Length;
        private readonly int _limit;
        internal Cell?[] Rows = Array.Empty<Cell?>();
        internal int Count;

        internal Image(int capacity, long start, long length)
        {
            Start = start;
            Length = length;
            _limit = (int)Math.Min(capacity, length == 0 ? 0 : 1 + (length - 1) / PageSize);
        }

        internal bool Ensure(int required)
        {
            if (required < 0 || required > _limit) { return false; }
            if (required <= Rows.Length) { return true; }
            int size = Math.Min(_limit, Math.Max(required, Math.Max(4, Rows.Length * 2)));
            try { Array.Resize(ref Rows, size); }
            catch (OutOfMemoryException) { return false; }
            return true;
        }

        private int LowerBound(int page)
        {
            int low = 0;
            int high = Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (Rows[middle]!.Page < page) { low = middle + 1; }
                else { high = middle; }
            }
            return low;
        }

        internal int Index(int page)
        {
            int i = LowerBound(page);
            return i < Count && Rows[i]!.Page == page ? i : -1;
        }

        internal Cell? Find(int page)
        {
            int index = Index(page);
            return index < 0 ? null : Rows[index];
        }

        // All callers reserve capacity before publishing references.
        internal void Add(Cell cell)
        {
            int index = LowerBound(cell.Page);
            if (Count == Rows.Length || (index < Count && Rows[index]!.Page == cell.Page))
            { throw new InvalidOperationException("Invalid private page insertion"); }
            Array.Copy(Rows, index, Rows, index + 1, Count - index);
            Rows[index] = cell;
            Count++;
        }

        internal Cell RemoveAt(int index)
        {
            Cell old = Rows[index]!;
            Count--;
            Array.Copy(Rows, index + 1, Rows, index, Count - index);
            Rows[Count] = null;
            return old;
        }
    }

    private sealed class View
    {
        internal readonly int Id;
        internal readonly long Start;
        internal readonly long Length;
        internal readonly Image Data;
        internal readonly bool MayWrite;
        internal bool Writable;

        internal View(int id, long start, long length, Image data, bool writable)
        {
            Id = id;
            Start = start;
            Length = length;
            Data = data;
            Writable = MayWrite = writable;
            data.Owners++;
        }
    }

    /// <summary>Create a session with 1–256 cached pages and 0–524287 private pages (logical quota, not preallocated).</summary>
    public VfsMappedFile(int cachePages, int privatePages)
        : this(SchedulerManager.CurrentMemoryOwner(), cachePages, privatePages)
    {
    }

    private VfsMappedFile(ProcessRecord? process, int cachePages, int privatePages)
        : this(process?.Account ?? new ProcessPageAccount(), cachePages, privatePages, process == null)
    {
        if (process == null) { return; }
        _process = process;
        _membership = new ProcessPageAccount.Mapping(this);
        if (process.StopRequested || !process.Account.RegisterMapping(_membership))
        {
            _disposed = true;
            _closing = 1;
        }
    }

    internal bool BelongsTo(ProcessRecord process) => _process == process && !_disposed;

    internal VfsMappedFile(ProcessPageAccount account, int cachePages, int privatePages, bool owns)
    {
        if (cachePages < 1 || cachePages > 256)
        {
            throw new ArgumentOutOfRangeException(nameof(cachePages));
        }

        if (privatePages < 0 || privatePages > MaxPrivatePages)
        {
            throw new ArgumentOutOfRangeException(nameof(privatePages));
        }

        _cacheLimit = cachePages;
        _privateLimit = privatePages;
        _account = account;
        _ownsAccount = owns;
        if (owns)
        {
            account.TrySetLimit((ulong)(uint)(cachePages + privatePages));
        }
    }

    // Do not hold an IRQ lock across allocation or VFS operations. Disposal
    // during a transfer defers reclamation until the final lease is returned.
    private bool Enter(ProcessRecord? delegatedOwner = null)
    {
        if (_process != null && (_process.StopRequested ||
            (delegatedOwner ?? SchedulerManager.CurrentMemoryOwner()) != _process))
        {
            return false;
        }

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            return false;
        }

        if (Volatile.Read(ref _closing) == 0)
        {
            return true;
        }

        Exit();
        return false;
    }

    private void Exit()
    {
        Volatile.Write(ref _busy, 0);
        if (Volatile.Read(ref _closing) != 0 && Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
        {
            try
            {
                Finish();
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }
    }

    /// <summary>Open once and return the root view ID, or zero on failure.</summary>
    public int Open(ReadOnlySpan<char> path)
    {
        if (path.IsEmpty || !Enter())
        {
            return 0;
        }

        try
        {
            if (_cache != null || !VfsManager.TryOpenFile(path.ToString(), out IVfsFileHandle? file))
            {
                return 0;
            }

            try
            {
                int id = Attach(file);
                if (id != 0)
                {
                    _owned = file;
                    RegisterForReclaim();
                }

                return id;
            }
            finally
            {
                if (_owned == null)
                {
                    file.Dispose();
                }
            }
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Reserve a zero-filled anonymous byte range. Returns its root ID or zero.</summary>
    public int ReserveAnonymous(int length) => ReserveAnonymous64(length);

    /// <summary>Reserve a sparse anonymous range up to MaxVirtualPages pages.</summary>
    public int ReserveAnonymous64(long length)
    {
        if (length <= 0 || length > MaxVirtualBytes || !Enter()) { return 0; }
        try
        {
            if (_cache != null || _disposed) { return 0; }
            ProcessPager cache = new(_account, new ZeroBacking(length), _cacheLimit, false);
            View root = new(1, 0, length, new Image(_privateLimit, 0, length), _privateLimit != 0);
            _views[0] = root;
            _cache = cache;
            _anonymous = true;
            _last = root.Id;
            ProvisionSwap();
            RegisterForReclaim();
            return root.Id;
        }
        finally { Exit(); }
    }

    // Only hardware reads and explicit prefetch need a physical zero page.
    private sealed class ZeroBacking : PageBacking
    {
        private readonly long _length;
        internal ZeroBacking(long length) => _length = length;

        internal override int Valid(int page) =>
            page < 0 || page > (_length - 1) / PageSize ? 0 : (int)Math.Min(PageSize, _length - (long)page * PageSize);

        internal override bool Load(int page, Frame frame)
        {
            if (Valid(page) == 0) { return false; }
            for (int i = 0; i < PageSize / 8; i++) { frame.WriteWord(i, 0); }
            return true;
        }

        internal override bool Save(int page, Frame frame) => false;
    }

    /// <summary>Prepare writable private pages covering a byte range, preserving existing data.</summary>
    public bool Commit(int view, int offset, int length) => Commit64(view, offset, length);

    /// <summary>Prepare writable private pages at a 64-bit byte offset.</summary>
    public bool Commit64(int view, long offset, long length)
    {
        if (length <= 0 || !Enter()) { return false; }
        try
        {
            View? item = Lookup(view);
            if (item == null || !item.Writable || !Fits(item, offset, length)) { return false; }
            long start = item.Start + offset;
            return Prepare(item, (int)(start / PageSize), (int)((start + length - 1) / PageSize));
        }
        finally { Exit(); }
    }

    /// <summary>Discard anonymous pages wholly contained in a byte range.
    /// A partial boundary page is retained when it contains bytes outside the range.</summary>
    public int DiscardAnonymous(int view, int offset, int length) => DiscardAnonymous64(view, offset, length);

    /// <summary>Discard whole anonymous pages in a 64-bit byte range.</summary>
    public int DiscardAnonymous64(int view, long offset, long length)
    {
        if (length <= 0 || !Enter()) { return -1; }
        try
        {
            View? item = Lookup(view);
            if (!_anonymous || item == null || !item.Writable || !Fits(item, offset, length)) { return -1; }
            long start = item.Start + offset;
            long end = start + length;
            int removed = 0;
            Cell?[] rows = item.Data.Rows;
            for (int i = item.Data.Count - 1; i >= 0; i--)
            {
                Cell? cell = rows[i];
                if (cell == null || !Contains(item, cell.Page)) { continue; }
                long pageStart = (long)cell.Page * PageSize;
                long valid = Math.Min(PageSize, item.Start + item.Length - pageStart);
                if (pageStart < start || pageStart + valid > end) { continue; }
                Drop(item.Data.RemoveAt(i));
                removed++;
            }

            return removed;
        }
        finally { Exit(); }
    }

    // Diagnostic counts, not frame counts. Aliases report their shared image.
    internal bool MetadataUsage(int view, out int entries, out int capacity, out int staging)
    {
        entries = capacity = staging = 0;
        if (!Enter()) { return false; }
        try
        {
            View? item = Lookup(view);
            if (item == null) { return false; }
            entries = item.Data.Count;
            capacity = item.Data.Rows.Length;
            staging = _pending.Length;
            return true;
        }
        finally { Exit(); }
    }

    /// <summary>Count the private pages visible in this view by backing type.</summary>
    public bool ViewUsage(int view, out int source, out int resident, out int compressed, out int swapped)
    {
        source = resident = compressed = swapped = 0;
        if (!Enter()) { return false; }
        try
        {
            View? item = Lookup(view);
            if (item == null) { return false; }
            source = item.Length == 0 ? 0 : (int)(1 + (item.Length - 1) / PageSize);
            foreach (Cell? cell in item.Data.Rows)
            {
                if (cell == null || !Contains(item, cell.Page)) { continue; }
                source--;
                if (cell.Run != null) { resident++; }
                else if (cell.SwapIndex >= 0) { swapped++; }
                else { compressed++; }
            }

            return true;
        }
        finally { Exit(); }
    }

    internal int Attach(IVfsFileHandle file)
    {
        if (_cache != null || _disposed || !file.TryStat(out VfsStat stat) || !stat.IsRegularFile || stat.Size > (ulong)MaxVirtualBytes)
        {
            return 0;
        }

        long length = (long)stat.Size;
        _cache = new ProcessPager(_account, new FilePageStore(file, length), _cacheLimit, false);
        _views[0] = new View(++_last, 0, length, new Image(_privateLimit, 0, length), _privateLimit != 0);
        _source = file;
        if (length > 0) { ProvisionSwap(); }
        return _last;
    }

    private View? Lookup(int id)
    {
        foreach (View? view in _views)
        {
            if (view != null && view.Id == id)
            {
                return view;
            }
        }

        return null;
    }

    private static bool Fits(View view, long offset, long count) =>
        offset >= 0 && count >= 0 && offset <= view.Length - count;

    /// <summary>Return the number of bytes in a live view, or -1.</summary>
    public int Length(int view)
    {
        long length = Length64(view);
        return length > int.MaxValue ? -1 : (int)length;
    }

    /// <summary>Return the full byte length or -1 for an invalid view.</summary>
    public long Length64(int view)
    {
        if (!Enter()) { return -1; }
        try { return Lookup(view)?.Length ?? -1; }
        finally { Exit(); }
    }

    /// <summary>Alias a page-aligned range. A partial final page must end at the parent boundary.</summary>
    public int Share(int view, int offset, int length, bool writable) =>
        Derive(view, offset, length, writable, false);

    /// <summary>Snapshot a range by reference. A later write splits only the affected pages.</summary>
    public int Fork(int view, int offset, int length, bool writable) =>
        Derive(view, offset, length, writable, true);

    /// <summary>Alias a page-aligned 64-bit byte range.</summary>
    public int Share64(int view, long offset, long length, bool writable) =>
        Derive(view, offset, length, writable, false);

    /// <summary>Snapshot a page-aligned 64-bit byte range by reference.</summary>
    public int Fork64(int view, long offset, long length, bool writable) =>
        Derive(view, offset, length, writable, true);

    private int Derive(int id, long offset, long length, bool writable, bool fork)
    {
        if (!Enter()) { return 0; }
        try
        {
            View? parent = Lookup(id);
            if (parent == null || _last == int.MaxValue || !Fits(parent, offset, length) ||
                length == 0 || offset % PageSize != 0 ||
                (length % PageSize != 0 && offset + length != parent.Length) ||
                (writable && !parent.Writable))
            {
                return 0;
            }

            int index = FindViewSlot();
            if (index < 0) { return 0; }

            long start = parent.Start + offset;
            Image data = fork ? new Image(_privateLimit, start, length) : parent.Data;
            // Check refcount capacity before taking a single reference. All
            // allocations happen before publication or mutation of references.
            if (data.Owners == int.MaxValue) { return 0; }
            if (fork)
            {
                foreach (Cell? cell in parent.Data.Rows)
                {
                    if (cell == null || cell.Page < start / PageSize ||
                        cell.Page > (start + length - 1) / PageSize) { continue; }
                    if (cell.References == int.MaxValue || !data.Ensure(data.Count + 1)) { return 0; }
                    data.Add(cell);
                }
            }
            View derived = new(_last + 1, start, length, data, writable);
            if (fork)
            {
                foreach (Cell? cell in data.Rows)
                {
                    if (cell != null) { cell.References++; }
                }
            }
            _views[index] = derived;
            _last = derived.Id;
            _freeView = index + 1;
            return derived.Id;
        }
        catch (OutOfMemoryException) { return 0; }
        finally { Exit(); }
    }

    // The cursor tracks the earliest vacant slot, so sequential aliases do
    // not repeatedly scan the entire table. IDs are never recycled.
    private int FindViewSlot()
    {
        int index = _freeView;
        while (index < _views.Length && _views[index] != null) { index++; }
        if (index < _views.Length) { return index; }
        if (index == Array.MaxLength) { return -1; }
        int size = (int)Math.Min(Array.MaxLength, 2L * _views.Length);
        Array.Resize(ref _views, size);
        return index;
    }

    /// <summary>Change this view's permission within its original grant.</summary>
    public bool Protect(int view, bool writable)
    {
        if (!Enter()) { return false; }
        try
        {
            View? item = Lookup(view);
            if (item == null || (writable && (!item.MayWrite || item.Data.Sealed))) { return false; }
            item.Writable = writable;
            return true;
        }
        finally { Exit(); }
    }

    // Logical page credits stay charged while compressed. A cold page can
    // always request its original frame credit without increasing the quota.
    private int _cold;
    private int _packedBytes;
    private int _restores;

    private static byte Octet(Frame frame, int index) =>
        (byte)((frame.ReadWord(index >> 3) >> ((index & 7) * 8)) & 255);

    // Measure before allocating. Reject data that would save less than 75%.
    private static int Encode(Frame frame, Span<byte> output)
    {
        int used = 0;
        for (int i = 0; i < PageSize;)
        {
            byte value = Octet(frame, i++);
            int count = 1;
            while (count < 255 && i < PageSize && Octet(frame, i) == value)
            {
                count++;
                i++;
            }

            if (used >= PageSize / 4) { return 0; }
            if (!output.IsEmpty)
            {
                output[used] = (byte)count;
                output[used + 1] = value;
            }

            used += 2;
        }

        return used;
    }

    private static uint Digest(ReadOnlySpan<byte> data)
    {
        uint hash = 2166136261u;
        foreach (byte value in data) { hash = unchecked((hash ^ value) * 16777619u); }
        return hash;
    }

    private static bool Expand(Cell cell, Frame frame)
    {
        byte[]? data = cell.Packed;
        if (data == s_zeroToken)
        {
            for (int i = 0; i < PageSize / 8; i++) { frame.WriteWord(i, 0); }
            return true;
        }
        if (data == null || (data.Length & 1) != 0 || Digest(data) != cell.Check) { return false; }
        int pos = 0;
        ulong word = 0;
        for (int i = 0; i < data.Length; i += 2)
        {
            int count = data[i];
            if (count == 0 || pos > PageSize - count) { return false; }
            for (int j = 0; j < count; j++)
            {
                word |= (ulong)data[i + 1] << ((pos & 7) * 8);
                if ((++pos & 7) == 0)
                {
                    frame.WriteWord((pos - 1) >> 3, word);
                    word = 0;
                }
            }
        }

        return pos == PageSize;
    }

    private void ForgetPacked(Cell cell)
    {
        byte[] data = cell.Packed!;
        _packedBytes -= data.Length;
        _cold--;
        data.AsSpan().Clear();
        cell.Packed = null;
        cell.Check = 0;
        _account.ReturnCompression(data.Length);
    }

    private enum Recovery
    {
        Clean,
        Compress,
        Spill
    }

    // Reclaim before committing a lower resident limit. A failed reduction
    // leaves the old limit intact. Already reclaimed pages remain recoverable.
    internal static bool ResizeResidentBudget(ProcessRecord owner, ulong target, int maxFrames,
        out int evicted, out int packed, out int spilled)
    {
        evicted = packed = spilled = 0;
        if (maxFrames < 0 || owner.StopRequested || SchedulerManager.CurrentMemoryOwner() != owner)
        {
            return false;
        }
        ProcessPageAccount account = owner.Account;
        if (account.TrySetLimit(target)) { return true; }
        for (int rank = 0; rank <= (int)Recovery.Spill && maxFrames > 0; rank++)
        {
            Recovery stage = (Recovery)rank;
            int remaining = account.ReclaimCandidates();
            while (remaining-- > 0 && maxFrames > 0 && account.Pages > target)
            {
                if (owner.StopRequested) { return false; }
                if (account.NextReclaimOwner() is not VfsMappedFile peer ||
                    peer._process != owner || !peer.Enter()) { continue; }
                bool freed;
                try
                {
                    freed = stage == Recovery.Clean ? peer._cache?.EvictOne(false) == true :
                        peer.RecoverPrivate(-1, -1, stage);
                }
                finally { peer.Exit(); }
                if (!freed) { continue; }
                if (stage == Recovery.Clean) { evicted++; }
                else if (stage == Recovery.Compress) { packed++; }
                else { spilled++; }
                maxFrames--;
                remaining = account.ReclaimCandidates();
            }
        }
        return !owner.StopRequested && account.TrySetLimit(target);
    }

    private bool RecoverFromSibling(Recovery stage)
    {
        if (_process == null || _process.StopRequested) { return false; }
        int remaining = _account.ReclaimCandidates();
        while (remaining-- > 0)
        {
            if (_account.NextReclaimOwner() is not VfsMappedFile peer ||
                peer == this || peer._process != _process || !peer.Enter(_process)) { continue; }
            try
            {
                if (stage == Recovery.Clean)
                {
                    if (peer._cache?.EvictOne(false) == true) { return true; }
                }
                else if (peer.RecoverPrivate(-1, -1, stage)) { return true; }
            }
            finally { peer.Exit(); }
        }

        return false;
    }

    private Frame? AllocatePrivate(int first = -1, int last = -1)
    {
        Frame? run = _account.Allocate(1, out bool physicalPressure);
        if (run == null && _cache?.EvictOne(false) == true)
        {
            run = _account.Allocate(1, out physicalPressure);
        }

        if (run == null && RecoverFrame(first, last))
        {
            run = _account.Allocate(1, out physicalPressure);
        }

        if (run == null && physicalPressure && ReclaimAcrossAccounts(1, Tier.Disk))
        {
            run = _account.Allocate(1, out _);
        }
        if (run != null) { MaintainReserve(); }
        return run;
    }

    private Frame? PinSource(int page, int first = -1, int last = -1)
    {
        ProcessPager cache = _cache!;
        int hits = cache.Hits;
        Frame? run = cache.Pin(page, false, out bool allocationFailed, out bool physicalPressure);
        if (run == null && allocationFailed && RecoverFrame(first, last))
        {
            run = cache.Pin(page, false, out _, out physicalPressure);
        }

        if (run == null && physicalPressure && ReclaimAcrossAccounts(1, Tier.Disk))
        {
            run = cache.Pin(page, false);
        }
        if (run != null && cache.Hits == hits) { MaintainReserve(); }
        return run;
    }

    // Run under the session gate. The complete write range is protected
    // until publication, including frames reached through other images.
    private bool RecoverFrame(int first, int last)
    {
        if (!_ownsAccount && _process == null && _swap == null) { return false; }
        return RecoverFromSibling(Recovery.Clean) ||
            RecoverPrivate(first, last, Recovery.Compress) ||
            RecoverFromSibling(Recovery.Compress) ||
            RecoverPrivate(first, last, Recovery.Spill) ||
            RecoverFromSibling(Recovery.Spill);
    }

    private bool RecoverPrivate(int first, int last, Recovery stage)
    {
        int slot = -1;
        if (stage == Recovery.Spill)
        {
            if (_slots == null) { return false; }
            slot = NextSwapSlot();
            if (slot < 0) { return false; }
        }

        foreach (View? view in _views)
        {
            if (view == null) { continue; }
            foreach (Cell? cell in view.Data.Rows)
            {
                Frame? run = cell?.Run;
                if (cell == null || run == null || (cell.Page >= first && cell.Page <= last))
                {
                    continue;
                }

                if (stage == Recovery.Spill)
                {
                    if (SpillCell(cell, run, slot)) { return true; }
                    // A failed spill does not consume the free logical slot.
                    // Another unpinned page may still be reclaimable.
                    continue;
                }
                if (PackCell(cell, run)) { return true; }
            }
        }

        return false;
    }

    // The caller owns a separate, exclusive, pre-sized scratch file.
    // Keep this internal until a kernel service owns its lifetime.
    internal bool EnableSwap(IVfsFileHandle scratch, int slots)
    {
        if (slots < 2 || slots > MaxPrivatePages || slots > _privateLimit + 1 || !Enter()) { return false; }
        try
        {
            return AttachSwap(scratch, slots);
        }
        finally { Exit(); }
    }

    private bool AttachSwap(IVfsFileHandle scratch, int slots, FilePageStore? backing = null)
    {
        if (slots < 2 || slots > MaxPrivatePages || slots > _privateLimit + 1) { return false; }
        int length = slots * PageSize;
        if (_cache == null || _swap != null || scratch == _source ||
            !scratch.TryStat(out VfsStat stat) || !stat.IsRegularFile || stat.Size != (ulong)length)
        {
            return false;
        }

        try
        {
            Cell?[] entries = new Cell?[slots - 1];
            int[] free = new int[entries.Length];
            for (int i = 0; i < free.Length; i++) { free[i] = free.Length - 1 - i; }
            SparseSwapStore store = new(scratch, backing ?? new FilePageStore(scratch, length), 0, slots, entries.Length);
            _slots = entries;
            _freeSwapSlots = free;
            _freeSwapCount = free.Length;
            _swap = store;
            return true;
        }
        catch (OutOfMemoryException) { return false; }
    }

    private int NextSwapSlot() => _freeSwapCount == 0 ? -1 : _freeSwapSlots![_freeSwapCount - 1];

    private bool SpillCell(Cell cell, Frame frame, int slot)
    {
        if (slot != NextSwapSlot() || slot < 0) { return false; }
        if (!_swap!.Save(slot, frame)) { return false; }
        if (!_account.Release(frame))
        {
            _swap.Forget(slot);
            return false;
        }

        _freeSwapCount--;
        _slots![slot] = cell;
        cell.SwapIndex = slot;
        cell.Run = null;
        _onDisk++;
        return true;
    }

    internal int PageOut(int view, int maximum)
    {
        if (maximum < 0 || !Enter()) { return -1; }
        try
        {
            View? item = Lookup(view);
            if (item == null || _swap == null || _slots == null) { return -1; }
            int freed = 0;
            foreach (Cell? cell in item.Data.Rows)
            {
                if (freed == maximum) { break; }
                Frame? frame = cell?.Run;
                if (cell == null || frame == null || !Contains(item, cell.Page)) { continue; }
                int slot = NextSwapSlot();
                if (slot < 0 || !SpillCell(cell, frame, slot)) { break; }
                freed++;
            }

            return freed;
        }
        finally { Exit(); }
    }

    internal bool ClearSwap()
    {
        if (!Enter()) { return false; }
        try
        {
            if (_scratch != null || _swap == null || _onDisk != 0) { return false; }
            Frame? zero = AllocatePrivate();
            if (zero == null) { return false; }
            try
            {
                if (!_swap.ClearExtent(zero)) { return false; }
                _swap = null;
                ResetSwapSlots();
                return true;
            }
            finally { _account.Release(zero); }
        }
        finally { Exit(); }
    }

    private void ResetSwapSlots()
    {
        _slots = null;
        _freeSwapSlots = null;
        _freeSwapCount = 0;
    }

    private void ForgetSwap(Cell cell)
    {
        _swap!.Forget(cell.SwapIndex);
        _slots![cell.SwapIndex] = null;
        _freeSwapSlots![_freeSwapCount++] = cell.SwapIndex;
        cell.SwapIndex = -1;
        _onDisk--;
    }

    private bool LoadPrivate(Cell cell, Frame frame) =>
        cell.SwapIndex >= 0 ? _swap!.Load(cell.SwapIndex, frame) : Expand(cell, frame);

    private Frame? Resident(Cell cell, int first = -1, int last = -1)
    {
        if (cell.Run != null) { return cell.Run; }
        Frame? frame = AllocatePrivate(first, last);
        if (frame == null) { return null; }
        if (!LoadPrivate(cell, frame))
        {
            _account.Release(frame);
            return null;
        }

        cell.Run = frame;
        if (cell.SwapIndex >= 0) { ForgetSwap(cell); }
        else { ForgetPacked(cell); }
        _restores++;
        return frame;
    }

    private bool PackCell(Cell cell, Frame frame)
    {
        int size = Encode(frame, Span<byte>.Empty);
        if (size == 0 || !_account.TryChargeCompression(size)) { return false; }
        byte[]? bytes = null;
        bool published = false;
        try
        {
            bytes = new byte[size];
            if (Encode(frame, bytes) != size) { return false; }
            uint check = Digest(bytes);
            if (!_account.Release(frame)) { return false; }
            cell.Check = check;
            cell.Packed = bytes;
            cell.Run = null;
            _cold++;
            _packedBytes += size;
            published = true;
            return true;
        }
        catch (OutOfMemoryException) { return false; }
        finally
        {
            if (!published)
            {
                bytes.AsSpan().Clear();
                _account.ReturnCompression(size);
            }
        }
    }

    /// <summary>Compress up to maximum private frames in this view. Returns frames freed or -1.</summary>
    public int Compress(int view, int maximum)
    {
        if (maximum < 0 || !Enter()) { return -1; }
        try
        {
            View? item = Lookup(view);
            if (item == null) { return -1; }
            int freed = 0;
            foreach (Cell? cell in item.Data.Rows)
            {
                if (freed == maximum) { break; }
                if (cell == null || cell.Run == null || !Contains(item, cell.Page)) { continue; }
                if (PackCell(cell, cell.Run)) { freed++; }
            }

            return freed;
        }
        finally { Exit(); }
    }

    /// <summary>Session-wide private frame and compressed payload accounting.</summary>
    public bool Residency(out int frames, out int compressed, out int bytes, out int restored)
    {
        frames = compressed = bytes = restored = 0;
        if (!Enter()) { return false; }
        try
        {
            frames = _live - _cold - _onDisk;
            compressed = _cold;
            bytes = _packedBytes;
            restored = _restores;
            return true;
        }
        finally { Exit(); }
    }

    private static bool Contains(View view, int page) =>
        page >= view.Start / PageSize && (long)page * PageSize < view.Start + view.Length;

    /// <summary>Warm a bounded range. Returns pages visited before failure or -1 for invalid input.</summary>
    public int Prefetch(int view, int firstPage, int pageCount)
    {
        if (!Enter()) { return -1; }
        try
        {
            View? item = Lookup(view);
            if (item == null || item.Length == 0 || firstPage < 0 || pageCount < 1 ||
                pageCount > _cacheLimit || firstPage > (item.Length - 1) / PageSize + 1 - pageCount)
            {
                return -1;
            }

            for (int i = 0; i < pageCount; i++)
            {
                int page = (int)(item.Start / PageSize) + firstPage + i;
                Cell? cell = item.Data.Find(page);
                if (cell != null)
                {
                    if (Resident(cell) == null) { return i; }
                }
                else if (PinSource(page) == null || !_cache!.Unpin(page)) { return i; }
            }

            return pageCount;
        }
        finally { Exit(); }
    }

    /// <summary>Irreversibly revoke writes on this image and all aliases. Requires full writable coverage.</summary>
    public bool Seal(int view)
    {
        if (!Enter()) { return false; }
        try
        {
            View? item = Lookup(view);
            if (item == null || !item.Writable || item.Start != item.Data.Start ||
                item.Length != item.Data.Length) { return false; }
            item.Data.Sealed = true;
            foreach (View? alias in _views)
            {
                if (alias != null && alias.Data == item.Data) { alias.Writable = false; }
            }

            return true;
        }
        finally { Exit(); }
    }

    // A checkpoint retains references to every private page at the fork.
    // Any subsequent modification must split, so identity detects changes
    // even after compression, cache eviction or a hardware write.
    private static bool SameRange(View left, View right) =>
        left.Start == right.Start && left.Length == right.Length;

    private static void ConsiderConflict(View target, View baseline, View branch, Cell? cell, ref int first)
    {
        if (cell == null || !Contains(target, cell.Page)) { return; }
        int page = cell.Page;
        Cell? original = baseline.Data.Find(page);
        Cell? current = target.Data.Find(page);
        Cell? proposed = branch.Data.Find(page);
        if (proposed != original && current != original && proposed != current)
        {
            int relative = page - (int)(target.Start / PageSize);
            if (first < 0 || relative < first) { first = relative; }
        }
    }

    /// <summary>Merge page changes relative to a sealed checkpoint. Conflict is view-relative or -1.</summary>
    public bool Merge(int destination, int checkpoint, int branch, out int conflict)
    {
        conflict = -1;
        if (!Enter()) { return false; }
        try
        {
            View? target = Lookup(destination);
            View? basis = Lookup(checkpoint);
            View? source = Lookup(branch);
            if (target == null || basis == null || source == null || !target.Writable ||
                !basis.Data.Sealed || !SameRange(target, basis) || !SameRange(target, source) ||
                target.Data == source.Data || source.Data == basis.Data) { return false; }

            // Only pages present in the checkpoint or branch can have changed
            // in the branch. Visit both sets before publishing any replacements.
            foreach (Cell? cell in basis.Data.Rows)
            {
                ConsiderConflict(target, basis, source, cell, ref conflict);
            }

            foreach (Cell? cell in source.Data.Rows)
            {
                ConsiderConflict(target, basis, source, cell, ref conflict);
            }

            if (conflict >= 0) { return false; }
            int finalCount = target.Data.Count;
            foreach (Cell? cell in basis.Data.Rows)
            {
                if (cell != null && Contains(target, cell.Page) && source.Data.Find(cell.Page) == null &&
                    target.Data.Find(cell.Page) != null) { finalCount--; }
            }
            foreach (Cell? cell in source.Data.Rows)
            {
                if (cell == null || !Contains(target, cell.Page) || basis.Data.Find(cell.Page) == cell) { continue; }
                Cell? old = target.Data.Find(cell.Page);
                if (old == cell) { continue; }
                if (cell.References == int.MaxValue) { return false; }
                if (old == null) { finalCount++; }
            }
            if (!target.Data.Ensure(finalCount)) { return false; }
            foreach (Cell? cell in basis.Data.Rows)
            {
                if (cell == null || !Contains(target, cell.Page) || source.Data.Find(cell.Page) != null) { continue; }
                int index = target.Data.Index(cell.Page);
                if (index >= 0)
                {
                    Drop(target.Data.RemoveAt(index));
                }
            }

            foreach (Cell? cell in source.Data.Rows)
            {
                if (cell == null || !Contains(target, cell.Page) || basis.Data.Find(cell.Page) == cell) { continue; }
                int index = target.Data.Index(cell.Page);
                if (index >= 0)
                {
                    Cell old = target.Data.Rows[index]!;
                    if (old == cell) { continue; }
                    target.Data.Rows[index] = cell;
                    Drop(old);
                }
                else { target.Data.Add(cell); }
                cell.References++;
            }

            return true;
        }
        finally { Exit(); }
    }

    private void Drop(Cell cell)
    {
        if (--cell.References == 0)
        {
            if (cell.SwapIndex >= 0) { ForgetSwap(cell); }
            else if (cell.Run == null) { ForgetPacked(cell); }
            else if (!_account.Release(cell.Run))
            {
                throw new InvalidOperationException("Private page still leased");
            }

            _live--;
        }
    }

    private void Remove(int index)
    {
        View? view = _views[index];
        if (view == null) { return; }
        _views[index] = null;
        _freeView = Math.Min(_freeView, index);
        view.Data.Owners--;
        // A surviving subview must not retain private pages it cannot reach.
        for (int row = view.Data.Count - 1; row >= 0; row--)
        {
            Cell? cell = view.Data.Rows[row];
            if (cell == null) { continue; }
            bool reachable = false;
            if (view.Data.Owners != 0)
            {
                foreach (View? other in _views)
                {
                    if (other != null && other.Data == view.Data &&
                        cell.Page >= other.Start / PageSize &&
                        cell.Page <= (other.Start + other.Length - 1) / PageSize)
                    {
                        reachable = true;
                        break;
                    }
                }
            }

            if (!reachable)
            {
                Drop(view.Data.RemoveAt(row));
            }
        }
        if (view.Data.Owners == 0) { view.Data.Rows = Array.Empty<Cell?>(); }
    }

    /// <summary>Release one view. Other aliases and snapshots remain valid.</summary>
    public bool Unmap(int view)
    {
        if (!Enter()) { return false; }
        try
        {
            for (int i = 0; i < _views.Length; i++)
            {
                if (_views[i]?.Id == view)
                {
                    Remove(i);
                    return true;
                }
            }

            return false;
        }
        finally { Exit(); }
    }

    /// <summary>Discard whole pages, restoring source bytes or anonymous zeros.</summary>
    public bool Revert(int view, int firstPage, int pageCount)
    {
        if (!Enter()) { return false; }
        try
        {
            View? item = Lookup(view);
            if (item == null || !item.Writable || firstPage < 0 || pageCount <= 0 ||
                item.Length == 0 || firstPage > (item.Length - 1) / PageSize + 1 - pageCount)
            {
                return false;
            }

            int first = (int)(item.Start / PageSize) + firstPage;
            Cell?[] rows = item.Data.Rows;
            for (int i = item.Data.Count - 1; i >= 0; i--)
            {
                Cell? cell = rows[i];
                if (cell != null && cell.Page >= first && cell.Page - first < pageCount)
                {
                    Drop(item.Data.RemoveAt(i));
                }
            }

            return true;
        }
        finally { Exit(); }
    }

    // Stage every required frame before replacing a single reference.
    // This includes the last partial page. The VFS store zeroes its padding.
    private bool Prepare(View view, int first, int last)
    {
        // Every page in the transaction requires a private cell. Reject
        // impossible ranges before scanning or allocating any staging data.
        if (first < 0 || last < first || (long)last - first + 1 > _privateLimit) { return false; }
        int staged = 0;
        bool published = false;
        try
        {
            int needed = 0;
            int added = 0;
            for (int page = first; page <= last; page++)
            {
                Cell? old = view.Data.Find(page);
                if (old == null) { added++; }
                if (old == null || old.References != 1)
                {
                    if (++needed > _privateLimit - _live) { return false; }
                }
            }
            if (!view.Data.Ensure(view.Data.Count + added)) { return false; }
            if (needed > _pending.Length)
            {
                Array.Resize(ref _pending, Math.Min(_privateLimit,
                    Math.Max(needed, Math.Max(4, _pending.Length * 2))));
            }
            for (int page = first; page <= last; page++)
            {
                Cell? old = view.Data.Find(page);
                if (old != null && old.References == 1)
                {
                    if (Resident(old, first, last) == null) { return false; }
                    continue;
                }
                if (_live == _privateLimit) { return false; }
                Frame? promoted = null;
                if (old == null && !_anonymous && (_ownsAccount || _process != null))
                {
                    // A cold first write needs just one frame. The session
                    // gate spans unpin and transfer to the staging table.
                    promoted = _cache!.TakeClean(page, _account);
                    if (promoted == null && _process != null)
                    {
                        if (PinSource(page, first, last) == null || !_cache!.Unpin(page)) { return false; }
                        promoted = _cache!.TakeClean(page, _account);
                        if (promoted == null) { return false; }
                    }
                }
                Frame? run = promoted ?? AllocatePrivate(first, last);
                if (run == null) { return false; }
                Cell cell;
                try
                {
                    cell = new Cell(page, run);
                }
                catch
                {
                    _account.Release(run);
                    throw;
                }

                _pending[staged++] = cell;
                _live++;
                // ProcessPageAccount allocates scrubbed frames. A new
                // anonymous page already contains the correct zero bytes.
                if (promoted != null || (_anonymous && old == null)) { continue; }
                if (old != null && old.Run == null)
                {
                    if (!LoadPrivate(old, run)) { return false; }
                    continue;
                }

                Frame? source = old != null ? old.Run : PinSource(page, first, last);
                if (source == null) { return false; }
                try
                {
                    for (int i = 0; i < PageSize / 8; i++)
                    {
                        run.WriteWord(i, source.ReadWord(i));
                    }
                }
                finally
                {
                    if (old == null) { _cache!.Unpin(page); }
                }
            }

            for (int i = 0; i < staged; i++)
            {
                Cell cell = _pending[i]!;
                int index = view.Data.Index(cell.Page);
                if (index < 0)
                {
                    view.Data.Add(cell);
                }
                else
                {
                    Cell old = view.Data.Rows[index]!;
                    view.Data.Rows[index] = cell;
                    Drop(old);
                    _splits++;
                }

                _copies++;
            }

            published = true;
            return true;
        }
        catch (OutOfMemoryException) { return false; }
        finally
        {
            if (!published) { _rollbacks++; }
            for (int i = 0; i < staged; i++)
            {
                if (!published) { Drop(_pending[i]!); }
                _pending[i] = null;
            }
        }
    }

    /// <summary>Write a complete private range, or fail without changing any bytes.</summary>
    public bool Write(int view, int offset, ReadOnlySpan<byte> input) => Write64(view, offset, input);

    /// <summary>Write private bytes at a 64-bit view-relative offset.</summary>
    public bool Write64(int view, long offset, ReadOnlySpan<byte> input)
    {
        if (!Enter()) { return false; }
        try
        {
            View? item = Lookup(view);
            if (item == null || !item.Writable || !Fits(item, offset, input.Length)) { return false; }
            if (input.IsEmpty) { return true; }
            long start = item.Start + offset;
            if (!Prepare(item, (int)(start / PageSize), (int)((start + input.Length - 1) / PageSize))) { return false; }
            int done = 0;
            while (done < input.Length)
            {
                long pos = start + done;
                Frame run = item.Data.Find((int)(pos / PageSize))!.Run!;
                int count = Math.Min(input.Length - done, PageSize - (int)(pos % PageSize));
                for (int i = 0; i < count; i++)
                {
                    int index = (int)((pos + i) % PageSize);
                    int shift = (index & 7) * 8;
                    ulong word = run.ReadWord(index / 8);
                    run.WriteWord(index / 8, (word & ~(255UL << shift)) | ((ulong)input[done + i] << shift));
                }

                done += count;
            }

            return true;
        }
        finally { Exit(); }
    }

    /// <summary>Read the requested bytes. Return a short count on page-in failure, or -1 for an invalid range.</summary>
    public int Read(int view, int offset, Span<byte> output) => Read64(view, offset, output);

    /// <summary>Read bytes at a 64-bit view-relative offset.</summary>
    public int Read64(int view, long offset, Span<byte> output)
    {
        if (!Enter()) { return -1; }
        try
        {
            View? item = Lookup(view);
            if (item == null || !Fits(item, offset, output.Length)) { return -1; }
            int done = 0;
            while (done < output.Length)
            {
                long pos = item.Start + offset + done;
                int page = (int)(pos / PageSize);
                Cell? cell = item.Data.Find(page);
                if (_anonymous && cell == null)
                {
                    int zeros = Math.Min(output.Length - done, PageSize - (int)(pos % PageSize));
                    output.Slice(done, zeros).Clear();
                    done += zeros;
                    continue;
                }

                Frame? run = cell != null ? Resident(cell) : PinSource(page);
                if (run == null) { break; }
                try
                {
                    int count = Math.Min(output.Length - done, PageSize - (int)(pos % PageSize));
                    int index = (int)(pos % PageSize);
                    for (int i = 0; i < count;)
                    {
                        int at = index + i;
                        ulong word = run.ReadWord(at / 8);
                        for (int b = at & 7; b < 8 && i < count; b++)
                        {
                            output[done + i++] = (byte)((word >> (b * 8)) & 255);
                        }
                    }

                    done += count;
                }
                finally
                {
                    if (cell == null) { _cache!.Unpin(page); }
                }
            }

            return done;
        }
        finally { Exit(); }
    }

    /// <summary>Release clean source frames without losing private edits.</summary>
    public bool Trim(int target)
    {
        if (!Enter()) { return false; }
        try { return _cache != null && _cache.Trim(target); }
        finally { Exit(); }
    }

    /// <summary>Obtain the logical private page balance and cumulative copy counters.</summary>
    public bool Statistics(out int cached, out int owned, out int copies, out int splits, out int rollbacks)
    {
        cached = owned = copies = splits = rollbacks = 0;
        if (!Enter()) { return false; }
        try
        {
            cached = _cache?.Resident ?? 0;
            owned = _live;
            copies = _copies;
            splits = _splits;
            rollbacks = _rollbacks;
            return true;
        }
        finally { Exit(); }
    }

    // Retain exclusive ownership across the temporary hardware mapping.
    // ReturnHardware must run after the leaf is detached, even on failure.
    internal Frame? PinHardware(int id, int page, bool write, out int bytes) =>
        PinCore(id, page, write, null, out bytes);

    // Only the kernel pager has an owner record. Never substitute a numeric
    // PID for the original process lifetime when servicing a parked thread.
    internal Frame? PinForPager(ProcessRecord owner, int id, int page, bool write, out int bytes)
    {
        bytes = 0;
        if (owner != _process || owner.StopRequested) { return null; }
        return PinCore(id, page, write, owner, out bytes);
    }

    private Frame? PinCore(int id, int page, bool write, ProcessRecord? delegatedOwner, out int bytes)
    {
        bytes = 0;
        if (!Enter(delegatedOwner)) { return null; }
        bool pinned = false;
        try
        {
            View? view = Lookup(id);
            if (view == null || view.Length == 0 || page < 0 || page > (view.Length - 1) / PageSize ||
                (write && !view.Writable)) { return null; }
            bytes = (int)Math.Min(PageSize, view.Length - (long)page * PageSize);
            int key = (int)(view.Start / PageSize) + page;
            if (write && !Prepare(view, key, key)) { return null; }
            Cell? cell = view.Data.Find(key);
            if (cell != null)
            {
                Frame? run = Resident(cell);
                if (run == null) { return null; }
                _lease = _account.Borrow(run);
                pinned = _lease != null;
                return pinned ? cell.Run : null;
            }

            Frame? frame = PinSource(key);
            pinned = frame != null;
            if (pinned) { _borrowed = key; }
            return frame;
        }
        finally
        {
            if (!pinned) { Exit(); }
        }
    }

    internal bool ReturnHardware()
    {
        try
        {
            bool released = _lease != null ? _lease.Return() : _cache!.Unpin(_borrowed);
            _lease = null;
            _borrowed = -1;
            return released;
        }
        finally { Exit(); }
    }

    private void Finish()
    {
        if (_disposed) { return; }
        _disposed = true;
        UnregisterForReclaim();

        try
        {
            for (int i = 0; i < _views.Length; i++) { Remove(i); }
            _cache?.Close();
            _pending = Array.Empty<Cell?>();
        }
        finally
        {
            try { ReleaseScratch(); }
            finally { ReleaseOwnership(); }
        }
    }

    private void ReleaseOwnership()
    {
        if (_ownsAccount) { _account.Close(); }
        try { _owned?.Dispose(); }
        finally
        {
            if (_membership != null) { _account.ReleaseMapping(_membership); }
        }
    }

    /// <summary>Retire all views and release owned frames and the file handle.</summary>
    public void Dispose()
    {
        Volatile.Write(ref _closing, 1);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
        {
            try { Finish(); }
            finally { Volatile.Write(ref _busy, 0); }
        }
    }
}
