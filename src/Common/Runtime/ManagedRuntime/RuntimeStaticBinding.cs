// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

/// <summary>Compiler adapter provides the actual admitted MethodTable's fixed object layout.</summary>
internal interface IRuntimeStaticTypeProvider
{
    bool TryGetLayout(nuint methodTable, out RuntimeTypeLayout layout);
}

internal struct RuntimeStaticBindingRecord
{
    public RuntimeStaticDescriptor Descriptor;
    public RuntimeTypeLayout Layout;
    public nuint OriginalWord;
    public nint Object;
}

/// <summary>
/// Transactionally prepare one module's fixed GC-static bases in the application heap.
/// All storage is caller-owned and disjoint. The host excludes collection/mutation until binding
/// commits, and provides actual compiler metadata through the type adapter. A mutable binding
/// owns one module and may not be copied. Shared/already initialized static cells are refused.
/// </summary>
internal unsafe struct RuntimeStaticBinding
{
    private RuntimeModuleRegistry _registry;
    private RuntimeStaticBindingRecord* _records;
    private nuint _rootTableIdentity;
    private int _moduleIndex;
    private int _count;
    private bool _active;

    internal readonly bool IsActive => _active;
    internal readonly int Count => _count;

    internal bool TryBind<TProvider>(in RuntimeModuleRegistry registry, int moduleIndex, bool relative,
        ref ApplicationObjectHeap heap, ref RuntimeStaticRootTable roots, ref TProvider provider,
        RuntimeStaticBindingRecord* records, int capacity) where TProvider : struct, IRuntimeStaticTypeProvider
    {
        if (_active || capacity < 0 ||
            !RuntimeModuleStatics.TryGetCount(in registry, moduleIndex, relative, out int count) || count > capacity ||
            !roots.CanBindModule(in registry, moduleIndex, count) ||
            !RuntimeAddressRange.TryElementBytes(capacity, (uint)sizeof(RuntimeStaticBindingRecord), out nuint recordBytes) ||
            (capacity != 0 && (records == null || ((nuint)records & 7) != 0 ||
             roots.OverlapsStorage((nuint)records, recordBytes) || heap.OverlapsStorage((nuint)records, recordBytes))))
        {
            return false;
        }

        RuntimeImageMap image = registry.Image;
        // Preflight every descriptor and real metadata layout. No heap allocations or root writes here.
        for (int i = 0; i < count; i++)
        {
            records[i] = default;
            if (!RuntimeModuleStatics.TryDescribeUninitialized(in registry, moduleIndex, i, relative, out RuntimeStaticDescriptor descriptor) ||
                !provider.TryGetLayout(descriptor.MethodTable, out RuntimeTypeLayout layout) ||
                !ValidateLayout(in image, in descriptor, in layout))
            {
                ClearRecords(records, i + 1);
                return false;
            }

            for (int j = 0; j < i; j++)
            {
                if (records[j].Descriptor.Cell == descriptor.Cell)
                {
                    ClearRecords(records, i + 1);
                    return false;
                }
            }

            records[i] = new RuntimeStaticBindingRecord
            {
                Descriptor = descriptor,
                Layout = layout,
                OriginalWord = *(nuint*)descriptor.Cell
            };
        }

        // Stage all bases with collection excluded. Allocation failure abandons only our unpublished objects.
        for (int i = 0; i < count; i++)
        {
            RuntimeStaticBindingRecord* record = records + i;
            RuntimeTypeLayout layout = record->Layout;
            if (!heap.TryAllocate(in layout, 0, out nint obj))
            {
                Abandon(ref heap, records, i, count);
                return false;
            }
            record->Object = obj;
            if (record->Descriptor.PreinitializedData != 0)
            {
                // Same fixed-object convention as ManagedModule.InitializeStatics:
                // BaseSize includes the two pointer-sized headers; RawData starts after MethodTable.
                uint bytes = record->Layout.BaseSize - 16;
                byte* source = (byte*)record->Descriptor.PreinitializedData;
                byte* destination = (byte*)obj + 8;
                for (uint j = 0; j < bytes; j++)
                {
                    destination[j] = source[j];
                }

                // This early heap does not yet admit frozen/external reference targets.
                // Refuse non-null compiler-preinitialized reference fields before publication.
                if (layout.DescriptorBytes != 0)
                {
                    NullReferenceVisitor visitor = new() { Valid = true };
                    if (!RuntimeReferenceWalker.TryVisit((void*)obj, layout.MethodTable, layout.DescriptorBytes,
                        layout.BaseSize, 0, ref visitor) || !visitor.Valid)
                    {
                        Abandon(ref heap, records, i + 1, count);
                        return false;
                    }
                }
            }
        }

        // Register all cells while still excluding collection. Never publish a partial module.
        for (int i = 0; i < count; i++)
        {
            if (!roots.TryRegister(moduleIndex, i, relative))
            {
                roots.RemoveModule(moduleIndex);
                Abandon(ref heap, records, count, count);
                return false;
            }
        }

        for (int i = 0; i < count; i++)
        {
            *(nint*)records[i].Descriptor.Cell = records[i].Object;
        }

        _registry = registry;
        _records = records;
        _rootTableIdentity = roots.Identity;
        _moduleIndex = moduleIndex;
        _count = count;
        _active = true;
        return true;
    }

    /// <summary>
    /// Retire this module at a quiescent boundary; restore original compiler words and remove roots.
    /// Published objects are not force-freed: ordinary collection must decide reachability.
    /// This does not undo initializer side effects or permit live image unloading.
    /// </summary>
    internal bool TryUnbind(in RuntimeModuleRegistry registry, ref RuntimeStaticRootTable roots)
    {
        if (!_active || !_registry.Matches(in registry) || !roots.Matches(in registry) || _rootTableIdentity != roots.Identity)
        {
            return false;
        }
        // The image and metadata remain mapped/owned and no mutators can access these cells.
        roots.RemoveModule(_moduleIndex);
        for (int i = 0; i < _count; i++)
        {
            *(nuint*)_records[i].Descriptor.Cell = _records[i].OriginalWord;
        }
        ClearRecords(_records, _count);
        this = default;
        return true;
    }

    private struct NullReferenceVisitor : IRuntimeReferenceVisitor
    {
        public bool Valid;

        public void Visit(nint reference)
        {
            if (reference != 0)
            {
                Valid = false;
            }
        }
    }

    private static bool ValidateLayout(in RuntimeImageMap image, in RuntimeStaticDescriptor descriptor,
        in RuntimeTypeLayout layout)
    {
        if (layout.MethodTable != descriptor.MethodTable || layout.Variable || layout.ComponentSize != 0 ||
            layout.BaseSize < 16 || !RuntimeObjectLayout.TrySize(layout.BaseSize, 0, 0, false, out uint size))
        {
            return false;
        }

        if (layout.DescriptorBytes != 0 &&
            (layout.MethodTable < layout.DescriptorBytes ||
             !image.Contains(layout.MethodTable - layout.DescriptorBytes, layout.DescriptorBytes, RuntimeImageAccess.Read) ||
             !RuntimeReferenceWalker.TryValidate(layout.MethodTable, layout.DescriptorBytes, size, 0)))
        {
            return false;
        }

        uint payloadBytes = size - 16;
        return descriptor.PreinitializedData == 0 || payloadBytes == 0 ||
            image.Contains(descriptor.PreinitializedData, payloadBytes, RuntimeImageAccess.Read);
    }

    private static void Abandon(ref ApplicationObjectHeap heap, RuntimeStaticBindingRecord* records, int allocated, int count)
    {
        for (int i = 0; i < allocated; i++)
        {
            // Exclusive ownership of freshly allocated objects; none has been published.
            heap.TryAbandonUnpublished(records[i].Object);
        }
        ClearRecords(records, count);
    }

    private static void ClearRecords(RuntimeStaticBindingRecord* records, int count)
    {
        for (int i = 0; i < count; i++)
        {
            records[i] = default;
        }
    }
}
