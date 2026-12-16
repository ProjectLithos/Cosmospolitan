using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

// Serialized backing for anonymous pages. Route 0 means demand zero,
// positive values are one-based compressed slots, -1 is the swap store.
// The caller owns the exclusive swap extent for this store's lifetime.
internal sealed class TieredPageStore : PageBacking
{
    private readonly PackedPageStore _packed;
    private readonly SparseSwapStore _disk;
    private readonly int[] _route;
    private readonly bool[] _busy;
    private bool _closed;
    internal int Compressed { get; private set; }
    internal int PackedWrites => _packed.Saves;
    internal int DiskWrites => _disk.Saves;
    internal int DiskPages => _disk.Used;
    internal int Demotions { get; private set; }
    internal int Promotions { get; private set; }
    internal int Overflow { get; private set; }
    internal int FailedWrites { get; private set; }
    internal int ZeroDrops { get; private set; }

    internal TieredPageStore(SparseSwapStore disk, int pages, int compressedSlots)
    {
        _disk = disk;
        _packed = new PackedPageStore(compressedSlots);
        _route = new int[pages];
        _busy = new bool[compressedSlots];
    }

    internal override int Valid(int page) =>
        !_closed && page >= 0 && page < _route.Length ? _disk.Valid(page) : 0;

    internal override bool Load(int page, Frame frame)
    {
        if (Valid(page) == 0)
        {
            return false;
        }

        int route = _route[page];
        if (route > 0)
        {
            return _packed.Load(route - 1, frame);
        }

        if (route < 0)
        {
            return _disk.Load(page, frame);
        }

        for (int i = 0; i < 512; i++)
        {
            frame.WriteWord(i, 0);
        }

        return true;
    }

    private void FreePacked(int slot)
    {
        _packed.Forget(slot);
        _busy[slot] = false;
        Compressed--;
    }

    internal void Forget(int page)
    {
        int old = _route[page];
        if (old > 0)
        {
            FreePacked(old - 1);
        }
        else if (old < 0)
        {
            _disk.Forget(page);
        }

        _route[page] = 0;
    }

    internal override bool Save(int page, Frame frame)
    {
        if (Valid(page) == 0)
        {
            return false;
        }

        int old = _route[page];
        int count = 0;
        for (int i = 0; i < 512 && count <= PackedPageStore.Capacity; i++)
        {
            if (frame.ReadWord(i) != 0)
            {
                count++;
            }
        }

        if (count == 0)
        {
            Forget(page);
            ZeroDrops++;
            return true;
        }

        bool sparse = count <= PackedPageStore.Capacity;
        if (sparse)
        {
            int slot = old > 0 ? old - 1 : global::System.Array.IndexOf(_busy, false);
            if (slot >= 0)
            {
                if (!_packed.Save(slot, frame))
                {
                    FailedWrites++;
                    return false;
                }

                if (old <= 0)
                {
                    _busy[slot] = true;
                    Compressed++;
                }

                _route[page] = slot + 1;
                if (old < 0)
                {
                    _disk.Forget(page);
                    Promotions++;
                }

                return true;
            }
        }

        // SparseSwapStore commits the spare slot only after a full flush.
        // Until then, both the prior route and dirty resident page survive.
        if (!_disk.Save(page, frame))
        {
            FailedWrites++;
            return false;
        }

        _route[page] = -1;
        if (old > 0)
        {
            FreePacked(old - 1);
            Demotions++;
        }

        if (sparse)
        {
            Overflow++;
        }

        return true;
    }

    // Only after all leases are returned and the resident pager has closed.
    internal bool Retire(Frame zero)
    {
        if (!_closed)
        {
            for (int i = 0; i < _route.Length; i++)
            {
                Forget(i);
            }

            _packed.Clear();
            _closed = true;
        }

        return _disk.ClearExtent(zero);
    }
}
