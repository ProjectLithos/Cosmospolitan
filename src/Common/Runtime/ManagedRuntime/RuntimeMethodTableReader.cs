// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

/// <summary>
/// Reads the allocation prefix of a 64-bit .NET 10 NativeAOT MethodTable, after admission
/// by a trusted loader. Flag values follow Internal.Runtime.MethodTable.Constants.cs.
/// This is an allocation/GC adapter, not a complete MethodTable or image verifier.
/// </summary>
internal static unsafe class RuntimeMethodTableReader
{
    internal const uint KindMask = 0x00030000;
    internal const uint ParameterizedKind = 0x00020000;
    internal const uint DynamicType = 0x00080000;
    internal const uint HasFinalizer = 0x00100000;
    internal const uint HasPointers = 0x01000000;
    internal const uint HasComponentSize = 0x80000000;
    internal const uint ElementTypeMask = 0x7c000000;
    private const uint ClassElement = 0x14;
    private const uint SzArrayElement = 0x18;
    private const uint ByRefLike = 0x0010;
    private const uint FixedPrefixBytes = 24;

    internal static bool TryRead(in RuntimeImageMap image, nuint methodTable, out RuntimeTypeLayout layout) =>
        TryReadCore(in image, methodTable, false, out layout);

    // GCStaticEETypeNode emits only flags, base size and related System.Object pointer (16 bytes).
    // Unlike ordinary EETypes, it normally leaves ElementType at Unknown.
    internal static bool TryReadStatic(in RuntimeImageMap image, nuint methodTable, out RuntimeTypeLayout layout) =>
        TryReadCore(in image, methodTable, true, out layout);

    private static bool TryReadCore(in RuntimeImageMap image, nuint methodTable, bool staticBase, out RuntimeTypeLayout layout)
    {
        layout = default;
        if ((methodTable & 7) != 0 || !image.Contains(methodTable, staticBase ? 16u : FixedPrefixBytes, RuntimeImageAccess.Read))
        {
            return false;
        }
        uint flags = *(uint*)methodTable;
        uint baseSize = *(uint*)(methodTable + 4);
        uint kind = flags & KindMask;
        uint element = (flags & ElementTypeMask) >> 26;
        bool variable = (flags & HasComponentSize) != 0;
        uint component = variable ? flags & 0xffffu : 0;
        if (!RuntimeObjectLayout.TrySize(baseSize, component, 0, variable, out _))
        {
            return false;
        }
        if (staticBase)
        {
            // Exact synthetic GC-static encoding, including the compiler's optional alignment flag.
            uint shape = flags & ~HasPointers;
            if ((shape != 0 && shape != ((ClassElement << 26) | 0x1000u)) || baseSize < 24 || (baseSize & 7) != 0)
            {
                return false;
            }
        }
        else
        {
            // No finalization, dynamic metadata, open generics, interfaces, pointer types, or byref-like boxes.
            if ((flags & (DynamicType | HasFinalizer)) != 0 || (kind != 0 && kind != ParameterizedKind))
            {
                return false;
            }
            if (variable)
            {
                bool isString = kind == 0 && element == ClassElement && component == 2 &&
                    baseSize == 22 && (flags & HasPointers) == 0;
                bool isArray = kind == ParameterizedKind && element == SzArrayElement && baseSize == 24;
                if (!isString && !isArray)
                {
                    return false;
                }
            }
            else if ((flags & ByRefLike) != 0 || kind != 0 || element < 2 || element > ClassElement ||
                element == 0x11 || element == 0x13 || baseSize < 24 || (baseSize & 7) != 0)
            {
                return false;
            }
        }

        uint descriptorBytes = 0;
        if ((flags & HasPointers) != 0)
        {
            if (methodTable < 8 || !image.Contains(methodTable - 8, 8, RuntimeImageAccess.Read))
            {
                return false;
            }
            long count = ((nint*)methodTable)[-1];
            if (count == 0 || count == long.MinValue || (count < 0 && !variable))
            {
                return false;
            }
            ulong series = (ulong)(count < 0 ? -count : count);
            uint overhead = count < 0 ? 16u : 8u;
            uint width = count < 0 ? 8u : 16u;
            if (series > (RuntimeObjectLayout.MaximumBytes - overhead) / width)
            {
                return false;
            }
            descriptorBytes = overhead + (uint)series * width;
            if (methodTable < descriptorBytes ||
                !image.Contains(methodTable - descriptorBytes, descriptorBytes, RuntimeImageAccess.Read) ||
                !RuntimeReferenceWalker.TryValidate(methodTable, descriptorBytes, baseSize, 0))
            {
                return false;
            }
            if (count < 0)
            {
                // Repeating GCDesc series must advance exactly one array component per item.
                long start = ((nint*)methodTable)[-2];
                if (start < 16 || (ulong)(start - 16) >= component)
                {
                    return false;
                }
                ulong stride = 0;
                ulong lastReferenceEnd = 0;
                uint* last = (uint*)(methodTable - 24);
                for (long i = 0; i < (long)series; i++)
                {
                    uint* entry = last - i * 2;
                    ulong pointerBytes = (ulong)entry[0] * 8u;
                    if (pointerBytes != 0)
                    {
                        lastReferenceEnd = stride + pointerBytes;
                    }
                    stride += pointerBytes + entry[1];
                }
                if (stride != component || (ulong)(start - 16) + lastReferenceEnd > component)
                {
                    return false;
                }
            }
            else if (variable)
            {
                // The compiler's all-reference SZ array encoding is exactly one growing run.
                nint* mt = (nint*)methodTable;
                if (count != 1 || mt[-2] != 16 || mt[-3] != -(long)baseSize || (component & 7) != 0)
                {
                    return false;
                }
            }
            else
            {
                // BaseSize includes the preceding sync block; reference slots must fit in the
                // actual object after that header, not in the extra allocation/alignment padding.
                nint* mt = (nint*)methodTable;
                for (long i = 0; i < count; i++)
                {
                    long offset = mt[-2 - i * 2];
                    long bytes = mt[-3 - i * 2] + (long)baseSize;
                    if (offset + bytes > baseSize - 8)
                    {
                        return false;
                    }
                }
            }
            if (variable && (!RuntimeObjectLayout.TrySize(baseSize, component, 1, true, out uint sampleSize) ||
                !RuntimeReferenceWalker.TryValidate(methodTable, descriptorBytes, sampleSize, 1)))
            {
                return false;
            }
        }
        layout = new RuntimeTypeLayout(methodTable, baseSize, component, variable, descriptorBytes);
        return true;
    }

    /// <summary>Admit a real compiler layout and allocate it without caller-synthesized sizes.</summary>
    internal static bool TryAllocate(in RuntimeImageMap image, nuint methodTable, uint length,
        ref ApplicationObjectHeap heap, out nint result)
    {
        result = 0;
        return TryRead(in image, methodTable, out RuntimeTypeLayout layout) &&
            !heap.OverlapsStorage(methodTable - layout.DescriptorBytes, layout.DescriptorBytes + FixedPrefixBytes) &&
            heap.TryAllocate(in layout, length, out result);
    }
}

internal readonly struct RuntimeMetadataTypeProvider : IRuntimeStaticTypeProvider
{
    private readonly RuntimeImageMap _image;

    internal RuntimeMetadataTypeProvider(in RuntimeImageMap image)
    {
        _image = image;
    }

    public bool TryGetLayout(nuint methodTable, out RuntimeTypeLayout layout) =>
        RuntimeMethodTableReader.TryReadStatic(in _image, methodTable, out layout);
}
