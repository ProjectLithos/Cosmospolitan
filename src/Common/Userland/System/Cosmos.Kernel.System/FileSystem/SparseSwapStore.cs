using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

// Restrict the visible file prefix while keeping the complete handle size
// check. The remaining pages are owned exclusively by the swap extent.
internal class PrefixPageStore : FilePageStore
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
// The free list is entirely preallocated; page-out never allocates metadata.
internal sealed class SparseSwapStore : FilePageStore
{
    private readonly FilePageStore _disk;
    private readonly int _first;
    private readonly int[] _slot;
    private readonly ulong[] _hash;
    private readonly int[] _nextFree;
    // Slot IDs are one-based, zero means end of list / no backing.
    private int _freeHead;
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
        _nextFree = new int[slots];
        for (int i = 0; i < slots - 1; i++)
        {
            _nextFree[i] = i + 2;
        }
        _freeHead = slots == 0 ? 0 : 1;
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
        int candidate = _freeHead;
        if (candidate == 0 || (old == 0 && Used >= _nextFree.Length - 1))
        {
            Full++;
            return false;
        }

        // Do not pop the free slot or alter the previous page until the
        // replacement is durable. A failed write leaves it available for
        // a full-page overwrite on retry and preserves the previous copy.
        ulong checksum = AnonymousPageStore.Checksum(frame);
        if (!_disk.Save(_first + candidate - 1, frame))
        {
            return false;
        }

        _freeHead = _nextFree[candidate - 1];
        _nextFree[candidate - 1] = 0;
        _hash[page] = checksum;
        _slot[page] = candidate;
        if (old != 0)
        {
            ReturnSlot(old);
            Rewrites++;
        }
        else
        {
            Used++;
        }

        Saves++;
        return true;
    }

    private void ReturnSlot(int slot)
    {
        _nextFree[slot - 1] = _freeHead;
        _freeHead = slot;
    }

    internal void Forget(int page)
    {
        int slot = _slot[page];
        if (slot != 0)
        {
            _slot[page] = 0;
            _hash[page] = 0;
            ReturnSlot(slot);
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

        for (int i = 0; i < _nextFree.Length; i++)
        {
            if (!_disk.Save(_first + i, zero))
            {
                return false;
            }
        }

        return true;
    }
}
