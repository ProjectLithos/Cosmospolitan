// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System.Runtime.InteropServices;

namespace Cosmospolitan.Runtime.Shared;

/// <summary>Collector-host callback for a reference found in a compiler-described object.</summary>
internal interface IRuntimeReferenceVisitor
{
    void Visit(nint reference);
}

/// <summary>
/// Common 64-bit NativeAOT GCDesc traversal extracted from the existing kernel collector.
/// The MethodTable address and the readable descriptor region must come from a trusted metadata owner.
/// </summary>
internal static unsafe class RuntimeReferenceWalker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Series
    {
        public nint Size;
        public nint Offset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ValueSeries
    {
        public uint Pointers;
        public uint Skip;
    }

    /// <summary>Existing kernel fast path. Metadata and object geometry have already been admitted.</summary>
    internal static void VisitTrusted<TVisitor>(void* obj, nuint methodTable, uint objectSize, int length,
        ref TVisitor visitor) where TVisitor : struct, IRuntimeReferenceVisitor
    {
        nint* mt = (nint*)methodTable;
        nint count = mt[-1];
        if (count > 0)
        {
            Series* current = (Series*)(mt - 1) - 1;
            Series* last = current - count + 1;
            do
            {
                nint size = current->Size + (nint)objectSize;
                nint* slots = (nint*)((byte*)obj + current->Offset);
                for (nint i = 0; i < size / sizeof(nint); i++)
                {
                    visitor.Visit(slots[i]);
                }
                current--;
            } while (current >= last);
        }
        else if (count < 0)
        {
            nint* slot = (nint*)((byte*)obj + mt[-2]);
            ValueSeries* series = (ValueSeries*)(mt - 2) - 1;
            for (int item = 0; item < length; item++)
            {
                for (nint i = 0; i > count; i--)
                {
                    ValueSeries* current = series + i;
                    for (uint j = 0; j < current->Pointers; j++)
                    {
                        visitor.Visit(*slot++);
                    }
                    slot = (nint*)((byte*)slot + current->Skip);
                }
            }
        }
    }

    /// <summary>
    /// Validate all descriptor reads and object reference ranges before visiting any slot.
    /// The supplied region immediately preceding the MethodTable must actually be readable.
    /// This is not a verifier for arbitrary untrusted pointers or native images.
    /// </summary>
    internal static bool TryValidate(nuint methodTable, uint descriptorBytes, uint objectSize, int length)
    {
        if (sizeof(nint) != 8 || methodTable == 0 || (methodTable & 7) != 0 ||
            descriptorBytes < 8 || (descriptorBytes & 7) != 0 ||
            methodTable < descriptorBytes || objectSize < 8 || objectSize > RuntimeObjectLayout.MaximumBytes ||
            length < 0)
        {
            return false;
        }

        nint* mt = (nint*)methodTable;
        long count = mt[-1];
        if (count == 0)
        {
            return true;
        }

        if (count > 0)
        {
            if ((ulong)count > (descriptorBytes - 8u) / 16u)
            {
                return false;
            }

            Series* series = (Series*)(mt - 1) - 1;
            for (long i = 0; i < count; i++)
            {
                long offset = series[-i].Offset;
                long relative = series[-i].Size;
                // Bound relative before addition to prevent signed overflow.
                if (relative < -(long)objectSize || relative > 0 || offset < 8 ||
                    offset > objectSize || (offset & 7) != 0)
                {
                    return false;
                }
                long bytes = relative + objectSize;
                if ((bytes & 7) != 0 || bytes > objectSize - offset)
                {
                    return false;
                }
            }
            return true;
        }

        if (descriptorBytes < 16 || count == long.MinValue ||
            (ulong)(-count) > (descriptorBytes - 16u) / 8u)
        {
            return false;
        }

        long start = mt[-2];
        // A zero-length value-type array has no element storage. Its descriptor still
        // records the first reference offset of a hypothetical element, which may exceed
        // the empty object's size if the element has leading non-reference fields.
        if (start < 8 || start > RuntimeObjectLayout.MaximumBytes ||
            (length != 0 && start > objectSize) || (start & 7) != 0)
        {
            return false;
        }

        ulong stride = 0;
        ulong lastReferenceEnd = 0;
        ValueSeries* values = (ValueSeries*)(mt - 2) - 1;
        for (long i = 0; i > count; i--)
        {
            ulong pointerBytes = (ulong)values[i].Pointers * 8u;
            ulong skip = values[i].Skip;
            // Bound cumulatively before addition, even for a zero-length array.
            if ((skip & 7) != 0 || stride + pointerBytes + skip > RuntimeObjectLayout.MaximumBytes)
            {
                return false;
            }
            if (pointerBytes != 0)
            {
                lastReferenceEnd = stride + pointerBytes;
            }
            stride += pointerBytes + skip;
        }
        if (stride == 0 || lastReferenceEnd == 0)
        {
            return false;
        }
        if (length == 0)
        {
            return true;
        }
        ulong available = (ulong)(objectSize - start);
        return lastReferenceEnd <= available &&
            (ulong)(length - 1) <= (available - lastReferenceEnd) / stride;
    }

    /// <summary>Visit the bounded application object's references only after a complete preflight.</summary>
    internal static bool TryVisit<TVisitor>(void* obj, nuint methodTable, uint descriptorBytes, uint objectSize,
        int length, ref TVisitor visitor) where TVisitor : struct, IRuntimeReferenceVisitor
    {
        if (obj == null || (nuint)obj > nuint.MaxValue - objectSize ||
            !TryValidate(methodTable, descriptorBytes, objectSize, length))
        {
            return false;
        }
        VisitTrusted(obj, methodTable, objectSize, length, ref visitor);
        return true;
    }
}
