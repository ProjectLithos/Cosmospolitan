// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

internal struct RuntimeThreadRootRecord
{
    public ulong Owner;
    public uint Generation;
    public int Depth;
    public int Used;
    public bool Parked;
}

internal struct RuntimeRootFrameRecord
{
    public ulong Token;
    public int Start;
    public int Count;
}

/// <summary>
/// Bounded, explicitly registered thread roots. All operations require external serialization;
/// the runtime scheduler must authenticate thread ownership and stop each mutator before parking it.
/// Parking is a bookkeeping acknowledgement, not a CPU suspension or compiler stack walk.
/// Thread and frame tokens prevent accidental reuse of retired slots. Do not copy this table.
/// </summary>
internal unsafe struct RuntimeThreadRootTable
{
    private RuntimeThreadRootRecord* _threads;
    private RuntimeRootFrameRecord* _frames;
    private nint* _roots;
    private int _threadCapacity;
    private int _framesPerThread;
    private int _rootsPerThread;
    private ulong _nextFrame;
    private int _attached;

    internal readonly int Attached => _attached;
    internal readonly bool IsInitialized => _threads != null;

    internal bool TryInitialize(RuntimeThreadRootRecord* threads, int threadCapacity,
        RuntimeRootFrameRecord* frames, int framesPerThread, nint* roots, int rootsPerThread)
    {
        if (IsInitialized || threadCapacity <= 0 || framesPerThread <= 0 || rootsPerThread <= 0 ||
            (long)threadCapacity * framesPerThread > int.MaxValue || (long)threadCapacity * rootsPerThread > int.MaxValue ||
            !RuntimeAddressRange.TryElementBytes(threadCapacity, (uint)sizeof(RuntimeThreadRootRecord), out nuint threadBytes) ||
            !RuntimeAddressRange.TryElementBytes(threadCapacity * framesPerThread, (uint)sizeof(RuntimeRootFrameRecord), out nuint frameBytes) ||
            !RuntimeAddressRange.TryElementBytes(threadCapacity * rootsPerThread, 8, out nuint rootBytes) ||
            !ValidStorage((nuint)threads, threadBytes) || !ValidStorage((nuint)frames, frameBytes) ||
            !ValidStorage((nuint)roots, rootBytes) ||
            RuntimeAddressRange.Overlaps((nuint)threads, threadBytes, (nuint)frames, frameBytes) ||
            RuntimeAddressRange.Overlaps((nuint)threads, threadBytes, (nuint)roots, rootBytes) ||
            RuntimeAddressRange.Overlaps((nuint)frames, frameBytes, (nuint)roots, rootBytes))
        {
            return false;
        }
        for (int i = 0; i < threadCapacity; i++)
        {
            threads[i] = default;
        }
        for (int i = 0; i < threadCapacity * framesPerThread; i++)
        {
            frames[i] = default;
        }
        for (int i = 0; i < threadCapacity * rootsPerThread; i++)
        {
            roots[i] = 0;
        }
        _threads = threads;
        _frames = frames;
        _roots = roots;
        _threadCapacity = threadCapacity;
        _framesPerThread = framesPerThread;
        _rootsPerThread = rootsPerThread;
        return true;
    }

    internal bool TryAttach(ulong owner, out ulong thread)
    {
        thread = 0;
        if (owner == 0)
        {
            return false;
        }
        int available = -1;
        for (int i = 0; i < _threadCapacity; i++)
        {
            if (_threads[i].Owner == owner)
            {
                return false;
            }
            if (available < 0 && _threads[i].Owner == 0 && _threads[i].Generation != uint.MaxValue)
            {
                available = i;
            }
        }
        if (available < 0)
        {
            return false;
        }
        RuntimeThreadRootRecord* record = _threads + available;
        record->Generation++;
        record->Owner = owner;
        _attached++;
        thread = ((ulong)record->Generation << 32) | (uint)(available + 1);
        return true;
    }

    internal bool TryDetach(ulong thread)
    {
        int index = Resolve(thread);
        if (index < 0 || _threads[index].Depth != 0 || _threads[index].Parked)
        {
            return false;
        }
        _threads[index].Owner = 0;
        _attached--;
        return true;
    }

    internal bool TrySetParked(ulong thread, bool parked)
    {
        int index = Resolve(thread);
        if (index < 0 || _threads[index].Parked == parked)
        {
            return false;
        }
        _threads[index].Parked = parked;
        return true;
    }

    internal bool TryPushFrame(ulong thread, int count, out ulong frame)
    {
        frame = 0;
        int index = Resolve(thread);
        if (index < 0 || count <= 0 || _nextFrame == ulong.MaxValue)
        {
            return false;
        }
        RuntimeThreadRootRecord* record = _threads + index;
        if (record->Parked || record->Depth == _framesPerThread || count > _rootsPerThread - record->Used)
        {
            return false;
        }
        frame = ++_nextFrame;
        _frames[index * _framesPerThread + record->Depth] = new RuntimeRootFrameRecord
        {
            Token = frame,
            Start = record->Used,
            Count = count
        };
        for (int i = 0; i < count; i++)
        {
            _roots[index * _rootsPerThread + record->Used + i] = 0;
        }
        record->Depth++;
        record->Used += count;
        return true;
    }

    internal bool TrySetRoot(ulong thread, ulong frame, int slot, nint value)
    {
        int index = Resolve(thread);
        if (index < 0 || _threads[index].Parked || !TryFindFrame(index, frame, slot, out int root))
        {
            return false;
        }
        _roots[root] = value;
        return true;
    }

    internal readonly bool TryGetRoot(ulong thread, ulong frame, int slot, out nint value)
    {
        value = 0;
        int index = Resolve(thread);
        if (index < 0 || !TryFindFrame(index, frame, slot, out int root))
        {
            return false;
        }
        value = _roots[root];
        return true;
    }

    internal bool TryPopFrame(ulong thread, ulong frame)
    {
        int index = Resolve(thread);
        if (index < 0 || _threads[index].Parked || _threads[index].Depth == 0 || frame == 0)
        {
            return false;
        }
        RuntimeThreadRootRecord* record = _threads + index;
        RuntimeRootFrameRecord* top = _frames + index * _framesPerThread + record->Depth - 1;
        if (top->Token != frame)
        {
            return false;
        }
        for (int i = 0; i < top->Count; i++)
        {
            _roots[index * _rootsPerThread + top->Start + i] = 0;
        }
        record->Used = top->Start;
        record->Depth--;
        *top = default;
        return true;
    }

    internal readonly bool OverlapsStorage(nuint address, nuint bytes) =>
        RuntimeAddressRange.Overlaps(address, bytes, (nuint)_threads, (nuint)_threadCapacity * (nuint)sizeof(RuntimeThreadRootRecord)) ||
        RuntimeAddressRange.Overlaps(address, bytes, (nuint)_frames, (nuint)_threadCapacity * (nuint)_framesPerThread * (nuint)sizeof(RuntimeRootFrameRecord)) ||
        RuntimeAddressRange.Overlaps(address, bytes, (nuint)_roots, (nuint)_threadCapacity * (nuint)_rootsPerThread * 8u);

    internal readonly bool TryCountParkedRoots(out int count)
    {
        count = 0;
        if (!IsInitialized)
        {
            return false;
        }
        int total = 0;
        for (int i = 0; i < _threadCapacity; i++)
        {
            if (_threads[i].Owner != 0)
            {
                if (!_threads[i].Parked)
                {
                    return false;
                }
                total += _threads[i].Used;
            }
        }
        count = total;
        return true;
    }

    /// <summary>All-or-nothing snapshot of registered roots at a scheduler-owned quiescent boundary.</summary>
    internal readonly bool TrySnapshot(nint* destination, int capacity, out int count)
    {
        count = 0;
        if (!TryCountParkedRoots(out int total) || capacity < total ||
            !RuntimeAddressRange.TryElementBytes(capacity, 8, out nuint bytes) ||
            (capacity != 0 && (!ValidStorage((nuint)destination, bytes) || OverlapsStorage((nuint)destination, bytes))))
        {
            return false;
        }
        for (int i = 0; i < _threadCapacity; i++)
        {
            if (_threads[i].Owner != 0)
            {
                for (int j = 0; j < _threads[i].Used; j++)
                {
                    destination[count++] = _roots[i * _rootsPerThread + j];
                }
            }
        }
        return true;
    }

    private readonly int Resolve(ulong thread)
    {
        uint slot = (uint)thread;
        if (slot == 0 || slot > (uint)_threadCapacity)
        {
            return -1;
        }
        int index = (int)slot - 1;
        return _threads[index].Owner != 0 && _threads[index].Generation == (uint)(thread >> 32) ? index : -1;
    }

    private readonly bool TryFindFrame(int index, ulong frame, int slot, out int root)
    {
        root = 0;
        if (frame == 0 || slot < 0)
        {
            return false;
        }
        for (int i = 0; i < _threads[index].Depth; i++)
        {
            RuntimeRootFrameRecord record = _frames[index * _framesPerThread + i];
            if (record.Token == frame && slot < record.Count)
            {
                root = index * _rootsPerThread + record.Start + slot;
                return true;
            }
        }
        return false;
    }

    private static bool ValidStorage(nuint address, nuint bytes) =>
        (address & 7) == 0 && RuntimeAddressRange.IsValid(address, bytes);
}
