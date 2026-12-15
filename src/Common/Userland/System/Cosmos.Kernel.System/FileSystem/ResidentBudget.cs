using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.System.FileSystem;

// One serialized worker owns the group. Never enter from an IRQ or while
// another worker has a mapping installed. A lease makes its frame ineligible.
internal sealed class ResidentBudget
{
    private readonly ProcessPageAccount _account;
    private readonly ProcessPager?[] _clients;
    private int _next;
    private int _limit;
    private bool _closed;
    internal int Clean { get; private set; }
    internal int Dirty { get; private set; }
    internal int Transfers { get; private set; }
    internal int Blocked { get; private set; }
    internal int Limit => _limit;

    internal ResidentBudget(ProcessPageAccount account, int clients, int limit)
    {
        _account = account;
        _clients = new ProcessPager?[clients];
        _limit = limit;
    }

    internal int Resident
    {
        get
        {
            int total = 0;
            foreach (ProcessPager? pager in _clients)
            {
                total += pager?.Resident ?? 0;
            }

            return total;
        }
    }

    internal ProcessPager? Open(FilePageStore store, int capacity, bool writable)
    {
        if (!_closed && capacity > 0)
        {
            for (int i = 0; i < _clients.Length; i++)
            {
                if (_clients[i] == null)
                {
                    ProcessPager pager = new(_account, store, capacity, writable, this);
                    _clients[i] = pager;
                    return pager;
                }
            }
        }

        return null;
    }

    private bool Evict(ProcessPager? requester)
    {
        // Prefer clean pages across all clients before any backing write.
        // Rotate the starting client to prevent a busy stream monopolising RAM.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int n = 0; n < _clients.Length; n++)
            {
                int index = (_next + n) % _clients.Length;
                ProcessPager? client = _clients[index];
                if (client == null || !client.EvictOne(pass != 0))
                {
                    continue;
                }

                _next = (index + 1) % _clients.Length;
                if (pass == 0)
                {
                    Clean++;
                }
                else
                {
                    Dirty++;
                }

                if (requester != null && requester != client)
                {
                    Transfers++;
                }

                return true;
            }
        }

        Blocked++;
        return false;
    }

    internal bool Reserve(ProcessPager requester, bool force)
    {
        if (_closed || _limit <= 0)
        {
            return false;
        }

        return (!force && Resident < _limit) || Evict(requester);
    }

    // A failed shrink can release some frames but never publishes a limit
    // smaller than the remaining non-evictable working set.
    internal bool Resize(int target)
    {
        if (_closed || target < 0)
        {
            return false;
        }

        while (Resident > target)
        {
            if (!Evict(null))
            {
                return false;
            }
        }

        _limit = target;
        return true;
    }

    internal bool Sync()
    {
        foreach (ProcessPager? pager in _clients)
        {
            if (pager != null && !pager.Flush())
            {
                return false;
            }
        }

        return true;
    }

    internal bool Close()
    {
        if (_closed)
        {
            return true;
        }

        if (!Sync() || !Resize(0))
        {
            return false;
        }

        foreach (ProcessPager? pager in _clients)
        {
            if (pager != null && !pager.Close())
            {
                return false;
            }
        }

        _closed = true;
        return true;
    }
}
