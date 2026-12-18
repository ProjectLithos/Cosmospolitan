// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

internal struct RuntimeStaticRootSlot
{
    public int ModuleIndex;
    public nuint Cell;
}

/// <summary>
/// Tracks live compiler GC-static base cells after the host has initialized them.
/// The mutable cell's current value is read on every collection, not cached at binding time.
/// Root table, scratch and heap are caller-owned disjoint storage; all mutators must be stopped.
/// </summary>
internal unsafe struct RuntimeStaticRootTable
{
    private RuntimeModuleRegistry _registry;
    private RuntimeStaticRootSlot* _slots;
    private int _count;
    private int _capacity;

    internal readonly int Count => _count;
    internal readonly nuint Identity => (nuint)_slots;
    internal readonly bool Matches(in RuntimeModuleRegistry registry) => _slots != null && _registry.Matches(in registry);

    internal bool TryInitialize(in RuntimeModuleRegistry registry, RuntimeStaticRootSlot* slots, int capacity)
    {
        if (_slots != null || !registry.IsInitialized || slots == null || ((nuint)slots & 7) != 0 || capacity <= 0 ||
            !RuntimeAddressRange.TryElementBytes(capacity, (uint)sizeof(RuntimeStaticRootSlot), out nuint bytes) ||
            registry.OverlapsStorage((nuint)slots, bytes))
        {
            return false;
        }
        for (int i = 0; i < capacity; i++)
        {
            slots[i] = default;
        }
        _registry = registry;
        _slots = slots;
        _capacity = capacity;
        return true;
    }

    internal readonly bool CanBindModule(in RuntimeModuleRegistry registry, int moduleIndex, int count)
    {
        if (_slots == null || !_registry.Matches(in registry) || !registry.TryGetHeader(moduleIndex, out _) ||
            count < 0 || count > _capacity - _count)
        {
            return false;
        }
        for (int i = 0; i < _count; i++)
        {
            if (_slots[i].ModuleIndex == moduleIndex)
            {
                return false;
            }
        }
        return true;
    }

    internal readonly bool OverlapsStorage(nuint address, nuint bytes) =>
        _registry.OverlapsStorage(address, bytes) ||
        RuntimeAddressRange.Overlaps(address, bytes, (nuint)_slots, (nuint)_capacity * (nuint)sizeof(RuntimeStaticRootSlot));

    /// <summary>
    /// Register an already initialized static cell obtained from the compiler region.
    /// The host must bind all roots before permitting collection, and publish only real object starts.
    /// </summary>
    internal bool TryRegister(int moduleIndex, int staticIndex, bool relative)
    {
        if (_count == _capacity || !RuntimeModuleStatics.TryGetCell(in _registry, moduleIndex, staticIndex, relative, out nuint cell))
        {
            return false;
        }
        for (int i = 0; i < _count; i++)
        {
            if (_slots[i].Cell == cell)
            {
                return false;
            }
        }
        _slots[_count++] = new RuntimeStaticRootSlot { ModuleIndex = moduleIndex, Cell = cell };
        return true;
    }

    /// <summary>Unregister a module's cells; does not change their contents or unload any image.</summary>
    internal int RemoveModule(int moduleIndex)
    {
        int kept = 0;
        for (int i = 0; i < _count; i++)
        {
            if (_slots[i].ModuleIndex != moduleIndex)
            {
                _slots[kept++] = _slots[i];
            }
        }
        int removed = _count - kept;
        for (int i = kept; i < _count; i++)
        {
            _slots[i] = default;
        }
        _count = kept;
        return removed;
    }

    /// <summary>
    /// Snapshot current static roots and explicit mutator roots, then call the application's
    /// shared-layout collector. Scratch may not alias the image, registry, this table or explicit
    /// roots. Invalid roots cause the existing collector to refuse reclamation.
    /// </summary>
    internal readonly bool TryCollect(ref ApplicationObjectHeap heap, ref RuntimeHandleTable handles,
        nint* explicitRoots, int explicitCount, nint* scratch, int scratchCapacity)
    {
        if (_slots == null || explicitCount < 0 || scratchCapacity < _count ||
            explicitCount > scratchCapacity - _count ||
            !RuntimeAddressRange.TryElementBytes(explicitCount, 8, out nuint explicitBytes) ||
            !RuntimeAddressRange.TryElementBytes(scratchCapacity, 8, out nuint scratchBytes) ||
            (explicitCount != 0 && (((nuint)explicitRoots & 7) != 0 ||
                !RuntimeAddressRange.IsValid((nuint)explicitRoots, explicitBytes))) ||
            (scratchCapacity != 0 && (((nuint)scratch & 7) != 0 ||
                _registry.OverlapsStorage((nuint)scratch, scratchBytes) ||
                heap.OverlapsStorage((nuint)scratch, scratchBytes) || handles.OverlapsStorage((nuint)scratch, scratchBytes) ||
                RuntimeAddressRange.Overlaps((nuint)scratch, scratchBytes, (nuint)_slots,
                    (nuint)_capacity * (nuint)sizeof(RuntimeStaticRootSlot)) ||
                RuntimeAddressRange.Overlaps((nuint)scratch, scratchBytes, (nuint)explicitRoots, explicitBytes))))
        {
            return false;
        }

        RuntimeImageMap image = _registry.Image;
        for (int i = 0; i < _count; i++)
        {
            if (!image.Contains(_slots[i].Cell, 8, RuntimeImageAccess.Read | RuntimeImageAccess.Write))
            {
                return false;
            }
        }

        for (int i = 0; i < _count; i++)
        {
            scratch[i] = *(nint*)_slots[i].Cell;
        }
        for (int i = 0; i < explicitCount; i++)
        {
            scratch[_count + i] = explicitRoots[i];
        }
        int total = _count + explicitCount;
        bool collected = heap.TryCollect(scratch, total, ref handles);
        // Root snapshots are temporary; do not retain object addresses in scratch.
        for (int i = 0; i < total; i++)
        {
            scratch[i] = 0;
        }
        return collected;
    }
}
