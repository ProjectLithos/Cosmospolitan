using System;
using Cosmos.Kernel.Core.Memory;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

// A store owns the seek position for the whole mapping. Never call from an
// IRQ or under the account spinlock. The caller retains the file handle.
internal class FilePageStore : PageBacking
{
    internal const int Bytes = 4096;
    private readonly IVfsFileHandle _file;
    private readonly long _length;
    private readonly byte[] _buffer = new byte[Bytes];

    internal FilePageStore(IVfsFileHandle file, long length)
    {
        _file = file;
        _length = length;
    }

    internal override int Valid(int page) => page < 0 ||
        (long)page * Bytes >= _length ? 0 : (int)Math.Min(Bytes, _length - (long)page * Bytes);

    private bool Seek(int page)
    {
        long offset = (long)page * Bytes;
        return _file.TryStat(out VfsStat stat) && stat.Size == (ulong)_length &&
            _file.TrySeek(offset, SeekWhence.Set) && _file.Position == offset;
    }

    internal override bool Load(int page, Frame frame)
    {
        try
        {
            int count = Valid(page);
            if (count == 0 || !Seek(page) || _file.Read(_buffer.AsSpan(0, count)) != count)
            {
                return false;
            }

            Array.Clear(_buffer, count, Bytes - count);
            for (int i = 0; i < Bytes; i += 8)
            {
                ulong word = 0;
                for (int b = 0; b < 8; b++)
                {
                    word |= (ulong)_buffer[i + b] << (8 * b);
                }

                frame.WriteWord(i / 8, word);
            }

            return true;
        }
        finally { ClearTransferBuffer(); }
    }

    internal override bool Save(int page, Frame frame)
    {
        try
        {
            int count = Valid(page);
            if (count == 0 || !Seek(page))
            {
                return false;
            }

            for (int i = 0; i < count; i += 8)
            {
                ulong word = frame.ReadWord(i / 8);
                for (int b = 0; b < 8; b++)
                {
                    _buffer[i + b] = (byte)((word >> (8 * b)) & 255);
                }
            }

            return WriteAndFlush(_file, _buffer, count);
        }
        finally { ClearTransferBuffer(); }
    }

    protected void ClearTransferBuffer() => _buffer.AsSpan().Clear();

    protected virtual bool WriteAndFlush(IVfsFileHandle file, byte[] buffer, int count) =>
        file.Write(buffer.AsSpan(0, count)) == count && file.TryFlush();
}

// Fixed, exclusive scratch extent. A slot is readable only after a complete
// write and flush. Discarding a slot makes the next fault demand-zero.
internal sealed class AnonymousPageStore : FilePageStore
{
    private readonly bool[] _present;
    private readonly ulong[] _checksums;
    internal int Outs { get; private set; }
    internal int Ins { get; private set; }

    internal AnonymousPageStore(IVfsFileHandle file, int slots) : base(file, checked(slots * Bytes))
    {
        _present = new bool[slots];
        _checksums = new ulong[slots];
    }

    internal static ulong Checksum(Frame frame)
    {
        ulong value = 14695981039346656037UL;
        for (int i = 0; i < Bytes / 8; i++)
        {
            value = unchecked((value ^ frame.ReadWord(i)) * 1099511628211UL);
        }

        return value;
    }

    internal override bool Load(int page, Frame frame)
    {
        if (Valid(page) == 0)
        {
            return false;
        }

        if (!_present[page])
        {
            for (int i = 0; i < Bytes / 8; i++)
            {
                frame.WriteWord(i, 0);
            }

            return true;
        }

        if (!base.Load(page, frame) || Checksum(frame) != _checksums[page])
        {
            return false;
        }

        Ins++;
        return true;
    }

    internal override bool Save(int page, Frame frame)
    {
        if (!base.Save(page, frame))
        {
            return false;
        }

        _checksums[page] = Checksum(frame);
        _present[page] = true;
        Outs++;
        return true;
    }

    internal void Forget(int page) => _present[page] = false;
}

// Single worker, exclusive store. Pin before installing a translation and
// unpin only after detaching it. No raw frame survives an unpin.
internal sealed class ProcessPager
{
    private sealed class Entry
    {
        internal int Page;
        internal Frame? Run;
        internal ProcessPageAccount.Lease? Pin;
        internal bool Dirty;
        internal bool Recent;
    }

    private readonly ProcessPageAccount _account;
    private readonly PageBacking _store;
    private readonly Entry[] _entries;
    private readonly ResidentBudget? _budget;
    private readonly bool _writable;
    private int _hand;
    private bool _closed;
    internal int Resident { get; private set; }
    internal int Hits { get; private set; }
    internal int Loads { get; private set; }
    internal int Writes { get; private set; }
    internal int MergedCommits { get; private set; }
    internal int Failures { get; private set; }
    internal int Reclaims { get; private set; }

    internal ProcessPager(ProcessPageAccount account, PageBacking store, int capacity, bool writable, ResidentBudget? budget = null)
    {
        _budget = budget;
        _account = account;
        _store = store;
        _writable = writable;
        _entries = new Entry[capacity];
        for (int i = 0; i < capacity; i++)
        {
            _entries[i] = new Entry();
        }
    }

    private Entry? Find(int page)
    {
        foreach (Entry entry in _entries)
        {
            if (entry.Run != null && entry.Page == page)
            {
                return entry;
            }
        }

        return null;
    }

    private bool FlushEntry(Entry entry)
    {
        if (entry.Pin != null)
        {
            return false;
        }

        if (entry.Dirty)
        {
            if (entry.Run == null || !_store.Save(entry.Page, entry.Run))
            {
                Failures++;
                return false;
            }

            entry.Dirty = false;
            Writes++;
        }

        return true;
    }

    private bool Remove(Entry entry, bool discard)
    {
        Frame? run = entry.Run;
        if (run == null || entry.Pin != null || (!discard && !FlushEntry(entry)) || !_account.Release(run))
        {
            return false;
        }

        entry.Run = null;
        entry.Dirty = false;
        Resident--;
        return true;
    }

    // Two clock passes give referenced frames a second chance and prefer
    // clean victims. A failed write leaves the original dirty frame intact.
    private bool Reclaim(bool allowDirty = true)
    {
        Entry? dirty = null;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < _entries.Length; i++)
            {
                Entry entry = _entries[_hand];
                _hand = (_hand + 1) % _entries.Length;
                if (entry.Run == null || entry.Pin != null)
                {
                    continue;
                }

                if (entry.Recent)
                {
                    entry.Recent = false;
                    continue;
                }

                if (entry.Dirty)
                {
                    dirty ??= entry;
                    continue;
                }

                return Remove(entry, false);
            }
        }

        return allowDirty && dirty != null && Remove(dirty, false);
    }

    internal bool EvictOne(bool allowDirty)
    {
        if (_closed || !Reclaim(allowDirty))
        {
            return false;
        }

        Reclaims++;
        return true;
    }

    // Transfer a clean cached frame to its existing account. No outstanding
    // hardware lease or shared resident budget may follow the transfer.
    internal Frame? TakeClean(int page, ProcessPageAccount owner)
    {
        if (_closed || _writable || _budget != null || owner != _account ||
            _store is not FilePageStore) { return null; }
        Entry? entry = Find(page);
        if (entry == null || entry.Pin != null || entry.Dirty) { return null; }
        Frame? frame = entry.Run;
        entry.Run = null;
        entry.Recent = false;
        Resident--;
        return frame;
    }

    internal Frame? Pin(int page, bool write) => Pin(page, write, out _, out _);

    internal Frame? Pin(int page, bool write, out bool allocationFailed, out bool physicalPressure)
    {
        allocationFailed = false;
        physicalPressure = false;
        if (_closed || _entries.Length == 0 || _store.Valid(page) == 0 || (write && !_writable))
        {
            return null;
        }

        Entry? entry = Find(page);
        if (entry != null)
        {
            if (entry.Pin != null)
            {
                return null;
            }

            Hits++;
        }
        else
        {
            if (Resident == _entries.Length)
            {
                if (!EvictOne(true))
                {
                    return null;
                }
            }
            else if (_budget != null && !_budget.Reserve(this, false))
            {
                return null;
            }

            Frame? run = _account.Allocate(1, out physicalPressure);
            if (run == null)
            {
                if (!(_budget != null ? _budget.Reserve(this, true) : EvictOne(true)))
                {
                    allocationFailed = true;
                    return null;
                }

                run = _account.Allocate(1, out physicalPressure);
                if (run == null)
                {
                    allocationFailed = true;
                    return null;
                }
            }

            bool installed = false;
            try
            {
                if (!_store.Load(page, run))
                {
                    return null;
                }

                foreach (Entry candidate in _entries)
                {
                    if (candidate.Run == null)
                    {
                        entry = candidate;
                        entry.Run = run;
                        entry.Page = page;
                        Resident++;
                        Loads++;
                        installed = true;
                        break;
                    }
                }
            }
            finally
            {
                if (!installed)
                {
                    _account.Release(run);
                }
            }
        }

        if (entry == null || entry.Run == null)
        {
            return null;
        }

        entry.Pin = _account.Borrow(entry.Run);
        if (entry.Pin == null)
        {
            return null;
        }

        entry.Recent = true;
        entry.Dirty |= write;
        return entry.Run;
    }

    // A read lease may be upgraded after a validated hardware write fault.
    // The leaf must already be detached. Never dirty a rejected write.
    internal bool CommitDirty(int page)
    {
        Entry? entry = Find(page);
        if (!_writable || _closed || entry == null || entry.Pin == null)
        {
            return false;
        }

        // An additional validated store to a dirty resident page shares
        // its pending writeback. Failed flushes also retain that dirty bit.
        if (entry.Dirty)
        {
            MergedCommits++;
        }

        entry.Dirty = true;
        return true;
    }

    internal bool Unpin(int page)
    {
        Entry? entry = Find(page);
        if (entry == null || entry.Pin == null || !entry.Pin.Return())
        {
            return false;
        }

        entry.Pin = null;
        return true;
    }

    // Only the exclusive mapping owner can retire a private spill slot.
    internal bool DropShadow(int page)
    {
        Entry? entry = Find(page);
        return !_closed && (entry == null || Remove(entry, true));
    }

    internal bool DiscardAnonymous(int page)
    {
        if (_closed || (_store is not AnonymousPageStore && _store is not SparseSwapStore && _store is not TieredPageStore) || _store.Valid(page) == 0)
        {
            return false;
        }

        Entry? entry = Find(page);
        if (entry != null && !Remove(entry, true))
        {
            return false;
        }

        if (_store is TieredPageStore tiered)
        {
            tiered.Forget(page);
        }
        else if (_store is SparseSwapStore sparse)
        {
            sparse.Forget(page);
        }
        else
        {
            ((AnonymousPageStore)_store).Forget(page);
        }
        return true;
    }

    internal bool Flush()
    {
        foreach (Entry entry in _entries)
        {
            if (!FlushEntry(entry))
            {
                return false;
            }
        }

        return true;
    }

    internal bool Trim(int target)
    {
        if (target < 0)
        {
            return false;
        }

        while (Resident > target)
        {
            if (!Reclaim())
            {
                return false;
            }

            Reclaims++;
        }

        return true;
    }

    internal bool Close()
    {
        if (!Trim(0))
        {
            return false;
        }

        _closed = true;
        return true;
    }
}
