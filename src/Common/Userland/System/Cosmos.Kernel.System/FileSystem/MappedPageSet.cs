using System;
using Cosmos.Kernel.Core.Memory;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

// Single-owner mapping domain. The exclusive backing extent contains the
// shared pages followed by equal-sized reserved private spill areas.
// Only a published private page can be read from a spill area.
internal sealed class MappedPageSet
{
    private sealed class ViewStore : FilePageStore
    {
        private readonly int _shared;
        private readonly bool[] _saved;
        private readonly ulong[] _expected;
        internal int Rejected { get; private set; }

        internal ViewStore(IVfsFileHandle file, int length, int shared) : base(file, length)
        {
            _shared = shared;
            _saved = new bool[length / Bytes];
            _expected = new ulong[_saved.Length];
        }

        internal override bool Load(int page, Frame frame)
        {
            // An unused private slot will be overwritten with a full page.
            // Never read stale disk bytes into a new owner's frame.
            if (page >= _shared && !_saved[page])
            {
                return true;
            }

            if (!base.Load(page, frame))
            {
                return false;
            }

            if (_saved[page] && AnonymousPageStore.Checksum(frame) != _expected[page])
            {
                Rejected++;
                return false;
            }

            return true;
        }

        internal override bool Save(int page, Frame frame)
        {
            if (!base.Save(page, frame))
            {
                return false;
            }

            _expected[page] = AnonymousPageStore.Checksum(frame);
            _saved[page] = true;
            return true;
        }

        internal void Forget(int page) => _saved[page] = false;
    }

    private readonly ViewStore _store;
    private readonly ProcessPager _pager;
    private readonly int _pages;
    private readonly bool[] _used;
    private int _active;
    private bool _closed;

    internal MappedPageSet(ProcessPageAccount account, IVfsFileHandle file, int pages,
        int privateAreas, int frames)
    {
        _pages = pages;
        _used = new bool[privateAreas];
        int length = checked((privateAreas + 1) * pages * FilePageStore.Bytes);
        _store = new ViewStore(file, length, pages);
        _pager = new ProcessPager(account, _store, frames, true);
    }

    internal int Rejected => _store.Rejected;
    internal int Loads => _pager.Loads;
    internal int Writes => _pager.Writes;
    internal int Reclaims => _pager.Reclaims;
    internal int Copies { get; private set; }
    internal bool Trim(int target) => !_closed && _pager.Trim(target);
    internal bool Sync() => !_closed && _pager.Flush();

    internal View? Map(int first, int count, bool privateCopy, bool mayWrite)
    {
        if (_closed || first < 0 || count <= 0 || first > _pages - count)
        {
            return null;
        }

        int area = -1;
        if (privateCopy)
        {
            area = Array.IndexOf(_used, false);
            if (area < 0)
            {
                return null;
            }
        }

        View view = new(this, first, count, area, mayWrite);
        if (area >= 0)
        {
            _used[area] = true;
        }

        _active++;
        return view;
    }

    internal bool Close()
    {
        if (_active != 0 || !_pager.Close())
        {
            return false;
        }

        _closed = true;
        return true;
    }

    internal sealed class View
    {
        private readonly MappedPageSet _owner;
        private readonly int _first;
        private readonly int _area;
        private readonly bool _mayWrite;
        private readonly bool[] _private;
        private readonly bool[] _write;
        private bool _unmapped;
        private int _held = -1;

        internal View(MappedPageSet owner, int first, int count, int area, bool mayWrite)
        {
            _owner = owner;
            _first = first;
            _area = area;
            _mayWrite = mayWrite;
            _private = new bool[count];
            _write = new bool[count];
            Array.Fill(_write, mayWrite);
        }

        private bool Available(int page, int count) => !_unmapped && _held < 0 &&
            page >= 0 && count > 0 && page <= _write.Length - count;

        internal bool Protect(int first, int count, bool writable)
        {
            if (!Available(first, count) || (writable && !_mayWrite))
            {
                return false;
            }

            Array.Fill(_write, writable, first, count);
            return true;
        }

        private int Shadow(int page) => (_area + 1) * _owner._pages + _first + page;

        internal Frame? Pin(int page, bool write)
        {
            if (!Available(page, 1) || (write && !_write[page]))
            {
                return null;
            }

            ProcessPager pager = _owner._pager;
            int shared = _first + page;
            int slot = _private[page] ? Shadow(page) : shared;
            Frame? frame;
            if (_area >= 0 && write && !_private[page])
            {
                Frame? source = pager.Pin(shared, false);
                if (source == null)
                {
                    return null;
                }

                slot = Shadow(page);
                try
                {
                    frame = pager.Pin(slot, true);
                    if (frame == null)
                    {
                        return null;
                    }

                    for (int i = 0; i < FilePageStore.Bytes / 8; i++)
                    {
                        frame.WriteWord(i, source.ReadWord(i));
                    }

                    _private[page] = true;
                    _owner.Copies++;
                }
                finally
                {
                    pager.Unpin(shared);
                }
            }
            else
            {
                frame = pager.Pin(slot, write);
            }

            if (frame != null)
            {
                _held = slot;
            }

            return frame;
        }

        internal bool Release()
        {
            if (_held < 0 || !_owner._pager.Unpin(_held))
            {
                return false;
            }

            _held = -1;
            return true;
        }

        // A discarded private page reattaches to the current shared contents.
        // Old spill bytes stay inaccessible until a fresh whole-page copy.
        internal bool Discard(int first, int count)
        {
            if (_area < 0 || !Available(first, count))
            {
                return false;
            }

            for (int i = first; i < first + count; i++)
            {
                if (_private[i] && !_owner._pager.DropShadow(Shadow(i)))
                {
                    return false;
                }

                _owner._store.Forget(Shadow(i));
                _private[i] = false;
            }

            return true;
        }

        internal bool Unmap()
        {
            if (_unmapped || _held >= 0)
            {
                return false;
            }

            if (_area >= 0)
            {
                if (!Discard(0, _private.Length))
                {
                    return false;
                }

                _owner._used[_area] = false;
            }

            _owner._active--;
            _unmapped = true;
            return true;
        }

        // Check bounds and every page permission before touching any byte.
        // A later I/O failure returns the completed prefix for a retry.
        internal int Read(int offset, Span<byte> bytes) =>
            Transfer(offset, bytes, default, false);

        internal int Write(int offset, ReadOnlySpan<byte> bytes) =>
            Transfer(offset, default, bytes, true);

        private int Transfer(int offset, Span<byte> output, ReadOnlySpan<byte> input, bool write)
        {
            const int size = FilePageStore.Bytes;
            int count = write ? input.Length : output.Length;
            if (_unmapped || _held >= 0 || offset < 0 || offset > _write.Length * size - count)
            {
                return -1;
            }

            if (write && count > 0)
            {
                for (int i = offset / size; i <= (offset + count - 1) / size; i++)
                {
                    if (!_write[i])
                    {
                        return -1;
                    }
                }
            }

            int done = 0;
            while (done < count)
            {
                int at = offset + done;
                Frame? frame = Pin(at / size, write);
                if (frame == null)
                {
                    break;
                }

                bool released;
                try
                {
                    int end = done + Math.Min(count - done, size - at % size);
                    while (done < end)
                    {
                        int index = (offset + done) % size;
                        int shift = (index & 7) * 8;
                        ulong word = frame.ReadWord(index / 8);
                        if (write)
                        {
                            frame.WriteWord(index / 8, (word & ~(255UL << shift)) | ((ulong)input[done] << shift));
                        }
                        else
                        {
                            output[done] = (byte)((word >> shift) & 255);
                        }

                        done++;
                    }
                }
                finally
                {
                    released = Release();
                }

                if (!released)
                {
                    break;
                }
            }

            return done;
        }
    }
}
