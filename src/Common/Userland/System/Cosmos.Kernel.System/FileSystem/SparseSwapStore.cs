using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

// Restrict the visible file prefix while keeping the complete handle size
// check. The remaining pages are owned exclusively by the swap extent.
internal sealed class PrefixPageStore : FilePageStore
{
    private readonly int _pages;

    internal PrefixPageStore(IVfsFileHandle file, int pages, int total)
        : base(file, checked(total * Bytes))
    {
        _pages = pages;
    }

    internal override int Valid(int page) => page >= _pages ? 0 : base.Valid(page);
}

// Serialized sparse anonymous store. Keep one free slot for replacing an
// existing page. Publish the replacement only after the VFS flush succeeds.
internal sealed class SparseSwapStore : FilePageStore
{
    private readonly FilePageStore _disk;
    private readonly int _first;
    private readonly int[] _slot;
    private readonly ulong[] _hash;
    private readonly bool[] _busy;
    private int _cursor;
    internal int Used { get; private set; }
    internal int Saves { get; private set; }
    internal int Restores { get; private set; }
    internal int ZeroDrops { get; private set; }
    internal int Full { get; private set; }
    internal int Rewrites { get; private set; }
    internal int Rejected { get; private set; }

    internal SparseSwapStore(IVfsFileHandle file, FilePageStore disk, int first, int slots, int pages)
        : base(file, checked(pages * Bytes))
    {
        _disk = disk;
        _first = first;
        _slot = new int[pages];
        _hash = new ulong[pages];
        _busy = new bool[slots];
    }

    internal override bool Load(int page, Frame frame)
    {
        if (Valid(page) == 0)
        {
            return false;
        }

        int slot = _slot[page];
        if (slot == 0)
        {
            for (int i = 0; i < Bytes / 8; i++)
            {
                frame.WriteWord(i, 0);
            }

            return true;
        }

        if (!_disk.Load(_first + slot - 1, frame) || AnonymousPageStore.Checksum(frame) != _hash[page])
        {
            Rejected++;
            return false;
        }

        Restores++;
        return true;
    }

    internal override bool Save(int page, Frame frame)
    {
        if (Valid(page) == 0)
        {
            return false;
        }

        ulong bits = 0;
        for (int i = 0; i < Bytes / 8; i++)
        {
            bits |= frame.ReadWord(i);
        }

        if (bits == 0)
        {
            Forget(page);
            ZeroDrops++;
            return true;
        }

        int old = _slot[page];
        if (old == 0 && Used >= _busy.Length - 1)
        {
            Full++;
            return false;
        }

        for (int n = 0; n < _busy.Length; n++)
        {
            int candidate = (_cursor + n) % _busy.Length;
            if (_busy[candidate])
            {
                continue;
            }

            if (!_disk.Save(_first + candidate, frame))
            {
                return false;
            }

            _hash[page] = AnonymousPageStore.Checksum(frame);
            _busy[candidate] = true;
            _slot[page] = candidate + 1;
            _cursor = (candidate + 1) % _busy.Length;
            if (old != 0)
            {
                _busy[old - 1] = false;
                Rewrites++;
            }
            else
            {
                Used++;
            }

            Saves++;
            return true;
        }

        return false;
    }

    internal void Forget(int page)
    {
        int slot = _slot[page];
        if (slot != 0)
        {
            _busy[slot - 1] = false;
            _slot[page] = 0;
            _hash[page] = 0;
            Used--;
        }
    }

    // After detaching the pager, overwrite all slots including discarded
    // copies and failed writes. This is logical clearing, not secure erase.
    internal bool ClearExtent(Frame zero)
    {
        if (Used != 0)
        {
            return false;
        }

        for (int i = 0; i < Bytes / 8; i++)
        {
            zero.WriteWord(i, 0);
        }

        for (int i = 0; i < _busy.Length; i++)
        {
            if (!_disk.Save(_first + i, zero))
            {
                return false;
            }
        }

        return true;
    }
}
