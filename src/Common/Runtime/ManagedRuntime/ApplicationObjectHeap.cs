// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

/// <summary>Trusted metadata supplied by an application runtime adapter, never by an ELF packet.</summary>
internal readonly struct RuntimeTypeLayout
{
    public readonly nuint MethodTable;
    public readonly uint BaseSize;
    public readonly uint ComponentSize;
    public readonly uint DescriptorBytes;
    public readonly bool Variable;

    internal RuntimeTypeLayout(nuint methodTable, uint baseSize, uint componentSize, bool variable, uint descriptorBytes)
    {
        MethodTable = methodTable;
        BaseSize = baseSize;
        ComponentSize = componentSize;
        Variable = variable;
        DescriptorBytes = descriptorBytes;
    }
}

/// <summary>Side metadata for owned objects; zero BlockBytes denotes a vacant slot.</summary>
internal struct RuntimeHeapRecord
{
    public uint Offset;
    public uint BlockBytes;
    public uint ObjectBytes;
    public int Length;
    public RuntimeTypeLayout Layout;
    public bool Scanned;
}

internal readonly struct RuntimeHeapStatistics
{
    public readonly int LiveObjects;
    public readonly uint UsedBytes;
    public readonly uint FreeBytes;

    internal RuntimeHeapStatistics(int liveObjects, uint usedBytes, uint freeBytes)
    {
        LiveObjects = liveObjects;
        UsedBytes = usedBytes;
        FreeBytes = freeBytes;
    }
}

/// <summary>
/// Bounded single-thread non-moving object storage and explicit-root collection, using the existing
/// kernel's object layout, MethodTable mark bit and GCDesc traversal. No host or managed allocation.
/// This is a source-level application foundation, not a complete NativeAOT heap: no implicit stack roots,
/// finalizers, frozen/external objects, concurrent mutators or runtime exports.
/// </summary>
/// <remarks>Caller owns disjoint writable arena, side table, handle table and root array, supplies trusted
/// immutable metadata and excludes all mutation throughout collection. Do not copy the mutable heap.</remarks>
internal unsafe struct ApplicationObjectHeap
{
    private const uint HeaderBytes = 8;
    private const uint Alignment = 16;

    private byte* _arena;
    private uint _bytes;
    private RuntimeHeapRecord* _records;
    private int _capacity;

    internal bool TryInitialize(void* arena, uint bytes, RuntimeHeapRecord* records, int capacity)
    {
        if (_arena != null || arena == null || records == null || sizeof(nuint) != 8 ||
            ((nuint)arena & (Alignment - 1)) != 0 || ((nuint)records & 7) != 0 ||
            bytes < Alignment || (bytes & (Alignment - 1)) != 0 || bytes > RuntimeObjectLayout.MaximumBytes ||
            capacity <= 0 || (ulong)capacity * (uint)sizeof(RuntimeHeapRecord) > RuntimeObjectLayout.MaximumBytes)
        {
            return false;
        }
        nuint start = (nuint)arena;
        nuint recordStart = (nuint)records;
        nuint recordBytes = (nuint)capacity * (nuint)sizeof(RuntimeHeapRecord);
        if (start > nuint.MaxValue - bytes || recordStart > nuint.MaxValue - recordBytes ||
            (start < recordStart + recordBytes && recordStart < start + bytes))
        {
            return false;
        }

        _arena = (byte*)arena;
        _bytes = bytes;
        _records = records;
        _capacity = capacity;
        Clear(_arena, bytes);
        for (int i = 0; i < capacity; i++)
        {
            _records[i] = default;
        }
        return true;
    }

    internal bool TryAllocate(in RuntimeTypeLayout layout, uint count, out nint result)
    {
        result = 0;
        if (_arena == null || layout.MethodTable == 0 || (layout.MethodTable & 7) != 0 ||
            !RuntimeObjectLayout.TrySize(layout.BaseSize, layout.ComponentSize, count, layout.Variable, out uint size) ||
            (layout.DescriptorBytes != 0 &&
             !RuntimeReferenceWalker.TryValidate(layout.MethodTable, layout.DescriptorBytes, size, (int)count)))
        {
            return false;
        }

        uint blockBytes = (size + HeaderBytes + Alignment - 1) & ~(Alignment - 1);
        if (blockBytes > _bytes)
        {
            return false;
        }

        int freeSlot = -1;
        for (int i = 0; i < _capacity; i++)
        {
            if (_records[i].BlockBytes == 0)
            {
                freeSlot = i;
                break;
            }
        }
        if (freeSlot < 0 || !TryFindGap(blockBytes, out uint offset))
        {
            return false;
        }

        byte* block = _arena + offset;
        byte* obj = block + HeaderBytes;
        Clear(block, blockBytes);
        RuntimeObjectLayout.InitializeHeader(obj, layout.MethodTable, layout.Variable, (int)count);
        _records[freeSlot] = new RuntimeHeapRecord
        {
            Offset = offset,
            BlockBytes = blockBytes,
            ObjectBytes = size,
            Length = (int)count,
            Layout = layout
        };
        result = (nint)obj;
        return true;
    }

    /// <summary>
    /// Mark explicit roots and strong/pinned handles, follow compiler-described references, converge
    /// dependent handles, clear weak/dead dependent handles, then reclaim unreachable blocks.
    /// A malformed reference or header aborts without reclaiming objects or altering handle targets.
    /// </summary>
    internal bool TryCollect(nint* roots, int rootCount, ref RuntimeHandleTable handles)
    {
        if (_arena == null || rootCount < 0 || (rootCount != 0 && roots == null) ||
            !ValidateHeaders() || !ValidateHandles(ref handles))
        {
            return false;
        }

        MarkVisitor visitor = new(_arena, _records, _capacity);
        for (int i = 0; i < rootCount; i++)
        {
            visitor.Visit(roots[i]);
        }
        for (int i = 0; i < handles.Capacity; i++)
        {
            RuntimeHandleSlot* slot = handles.GetSlot(i);
            if (slot->Kind is RuntimeHandleKind.Strong or RuntimeHandleKind.Pinned)
            {
                visitor.Visit(slot->Primary);
            }
        }

        bool progress = true;
        while (visitor.Valid && progress)
        {
            progress = false;
            for (int i = 0; i < _capacity && visitor.Valid; i++)
            {
                RuntimeHeapRecord* record = _records + i;
                if (record->BlockBytes == 0 || record->Scanned || !IsMarked(record))
                {
                    continue;
                }
                record->Scanned = true;
                progress = true;
                if (record->Layout.DescriptorBytes != 0 &&
                    !RuntimeReferenceWalker.TryVisit(ObjectAddress(_arena, record), record->Layout.MethodTable,
                        record->Layout.DescriptorBytes, record->ObjectBytes, record->Length, ref visitor))
                {
                    visitor.Valid = false;
                }
            }

            for (int i = 0; i < handles.Capacity && visitor.Valid; i++)
            {
                RuntimeHandleSlot* slot = handles.GetSlot(i);
                if (slot->Kind == RuntimeHandleKind.Dependent && slot->Primary != 0 && slot->Secondary != 0 &&
                    IsLive(slot->Primary) && !IsLive(slot->Secondary))
                {
                    visitor.Visit(slot->Secondary);
                    progress = true;
                }
            }
        }

        if (!visitor.Valid)
        {
            ClearMarks();
            return false;
        }

        // Only after complete validated reachability. Handle slots remain allocated when cleared.
        for (int i = 0; i < handles.Capacity; i++)
        {
            RuntimeHandleSlot* slot = handles.GetSlot(i);
            if ((slot->Kind is RuntimeHandleKind.Weak or RuntimeHandleKind.Dependent) &&
                slot->Primary != 0 && !IsLive(slot->Primary))
            {
                slot->Primary = 0;
                slot->Secondary = 0;
            }
        }

        for (int i = 0; i < _capacity; i++)
        {
            RuntimeHeapRecord* record = _records + i;
            if (record->BlockBytes == 0)
            {
                continue;
            }
            if (IsMarked(record))
            {
                ResetMark(record);
            }
            else
            {
                Clear(_arena + record->Offset, record->BlockBytes);
                *record = default;
            }
        }
        return true;
    }

    internal readonly bool OverlapsStorage(nuint address, nuint bytes) =>
        _arena != null && (RuntimeAddressRange.Overlaps(address, bytes, (nuint)_arena, _bytes) ||
            RuntimeAddressRange.Overlaps(address, bytes, (nuint)_records, (nuint)_capacity * (nuint)sizeof(RuntimeHeapRecord)));

    /// <summary>
    /// Abort allocation of an object that has never been published, rooted or exposed.
    /// Used only by the exclusive static-base preparation transaction. Not a general free API.
    /// </summary>
    internal bool TryAbandonUnpublished(nint address)
    {
        RuntimeHeapRecord* record = Find(_arena, _records, _capacity, address);
        if (record == null || record->Scanned || IsMarked(record))
        {
            return false;
        }
        Clear(_arena + record->Offset, record->BlockBytes);
        *record = default;
        return true;
    }

    internal readonly RuntimeHeapStatistics GetStatistics()
    {
        int live = 0;
        uint used = 0;
        for (int i = 0; i < _capacity; i++)
        {
            if (_records[i].BlockBytes != 0)
            {
                live++;
                used += _records[i].BlockBytes;
            }
        }
        return new RuntimeHeapStatistics(live, used, _bytes - used);
    }

    /// <summary>Erase all owned memory. Every pointer and handle target must already be retired.</summary>
    internal void Release()
    {
        if (_arena != null)
        {
            Clear(_arena, _bytes);
            for (int i = 0; i < _capacity; i++)
            {
                _records[i] = default;
            }
        }
        this = default;
    }

    private readonly bool TryFindGap(uint requested, out uint offset)
    {
        offset = 0;
        while (offset <= _bytes - requested)
        {
            uint next = offset;
            for (int i = 0; i < _capacity; i++)
            {
                RuntimeHeapRecord* record = _records + i;
                if (record->BlockBytes != 0 && offset < record->Offset + record->BlockBytes &&
                    record->Offset < offset + requested)
                {
                    uint end = record->Offset + record->BlockBytes;
                    if (end > next)
                    {
                        next = end;
                    }
                }
            }
            if (next == offset)
            {
                return true;
            }
            offset = next;
        }
        return false;
    }

    private readonly bool ValidateHeaders()
    {
        for (int i = 0; i < _capacity; i++)
        {
            RuntimeHeapRecord* record = _records + i;
            if (record->BlockBytes != 0)
            {
                byte* obj = ObjectAddress(_arena, record);
                if (*(nuint*)obj != record->Layout.MethodTable || record->Scanned ||
                    (record->Layout.Variable && *(int*)(obj + sizeof(nuint)) != record->Length))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private readonly bool ValidateHandles(ref RuntimeHandleTable handles)
    {
        for (int i = 0; i < handles.Capacity; i++)
        {
            RuntimeHandleSlot* slot = handles.GetSlot(i);
            if (slot->Kind != RuntimeHandleKind.Free &&
                ((slot->Primary != 0 && Find(_arena, _records, _capacity, slot->Primary) == null) ||
                 (slot->Secondary != 0 && Find(_arena, _records, _capacity, slot->Secondary) == null)))
            {
                return false;
            }
        }
        return true;
    }

    private readonly bool IsLive(nint address)
    {
        RuntimeHeapRecord* record = Find(_arena, _records, _capacity, address);
        return record != null && IsMarked(record);
    }

    private readonly bool IsMarked(RuntimeHeapRecord* record) =>
        RuntimeObjectLayout.IsMarked(*(nuint*)ObjectAddress(_arena, record));

    private readonly void ResetMark(RuntimeHeapRecord* record)
    {
        nuint* word = (nuint*)ObjectAddress(_arena, record);
        *word = RuntimeObjectLayout.CleanMethodTable(*word);
        record->Scanned = false;
    }

    private readonly void ClearMarks()
    {
        for (int i = 0; i < _capacity; i++)
        {
            if (_records[i].BlockBytes != 0)
            {
                ResetMark(_records + i);
            }
        }
    }

    private static byte* ObjectAddress(byte* arena, RuntimeHeapRecord* record) => arena + record->Offset + HeaderBytes;

    private static RuntimeHeapRecord* Find(byte* arena, RuntimeHeapRecord* records, int capacity, nint address)
    {
        if (address == 0)
        {
            return null;
        }
        for (int i = 0; i < capacity; i++)
        {
            if (records[i].BlockBytes != 0 && (nint)ObjectAddress(arena, records + i) == address)
            {
                return records + i;
            }
        }
        return null;
    }

    private static void Clear(byte* address, uint size)
    {
        for (uint i = 0; i < size; i++)
        {
            address[i] = 0;
        }
    }

    private struct MarkVisitor : IRuntimeReferenceVisitor
    {
        private readonly byte* _arena;
        private readonly RuntimeHeapRecord* _records;
        private readonly int _capacity;
        public bool Valid;

        internal MarkVisitor(byte* arena, RuntimeHeapRecord* records, int capacity)
        {
            _arena = arena;
            _records = records;
            _capacity = capacity;
            Valid = true;
        }

        public void Visit(nint reference)
        {
            if (!Valid || reference == 0)
            {
                return;
            }
            RuntimeHeapRecord* record = Find(_arena, _records, _capacity, reference);
            if (record == null)
            {
                Valid = false;
                return;
            }
            nuint* word = (nuint*)ObjectAddress(_arena, record);
            *word = RuntimeObjectLayout.Mark(*word);
        }
    }
}
