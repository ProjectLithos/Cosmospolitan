using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Internal.Runtime;
using Cosmospolitan.Runtime.Shared;

namespace Cosmos.Kernel.Core.Runtime;


internal static unsafe class Memory
{
    [RuntimeExport("RhNewArray")]
    internal static unsafe void* RhNewArray(MethodTable* pEEType, int length)
    {
        RhAllocateNewArray(pEEType, (uint)length, 0, out void* result);
        return result;
    }

    [RuntimeExport("RhAllocateNewArray")]
    internal static unsafe void RhAllocateNewArray(MethodTable* pArrayEEType, uint numElements, GC_ALLOC_FLAGS flags,
        out void* pResult)
    {
        uint size = GetArraySize(pArrayEEType, numElements);

        GCObject* result = AllocObject(size, pArrayEEType, (int)numElements, flags);

        pResult = result;
    }

    [RuntimeExport("RhpNewArray")]
    internal static unsafe void* RhpNewArray(MethodTable* pMT, int length)
    {
        if (length < 0)
        {
            return null;
        }

        uint size = GetArraySize(pMT, (uint)length);

        GCObject* result = AllocObject(size, pMT, length);
        return result;
    }

    [RuntimeExport("RhpNewPtrArrayFast")]
    internal static unsafe void* RhpNewPtrArrayFast(MethodTable* pMT, int length)
    {
        return RhpNewArray(pMT, length);
    }
    [RuntimeExport("RhpNewArrayFast")]
    internal static unsafe void* RhpNewArrayFast(MethodTable* pMT, int length)
    {
        return RhpNewArray(pMT, length);
    }

    [RuntimeExport("RhNewVariableSizeObject")]
    internal static unsafe void* RhNewVariableSizeObject(MethodTable* pEEType, int length)
    {
        return RhpNewArray(pEEType, length);
    }

    [RuntimeExport("RhAllocateNewObject")]
    internal static unsafe void RhAllocateNewObject(MethodTable* pEEType, GC_ALLOC_FLAGS flags, void* pResult)
    {
        GCObject* result = AllocObject(GetFixedSize(pEEType), pEEType, 0, flags);

        *(void**)pResult = result;
        // as some point we should set flags   
    }

    [RuntimeExport("RhpGcSafeZeroMemory")]
    internal static unsafe byte* RhpGcSafeZeroMemory(byte* dmem, nuint size)
    {
        NativeAotExecutionHost.FillMemory(dmem, 0, (int)size);
        return dmem;
    }

    [RuntimeExport("RhpNewFast")]
    internal static unsafe void* RhpNewFast(MethodTable* pMT)
    {
        // Use RawBaseSize instead of BaseSize because BaseSize only works for canonical/array types
        // For generic type definitions, BaseSize contains parameter count, not the actual size
        GCObject* result = AllocObject(GetFixedSize(pMT), pMT, 0);
        return (byte*)result;
    }

    [RuntimeExport("RhSpanHelpers_MemCopy")]
    internal static unsafe void RhSpanHelpers_MemCopy(byte* dest, byte* src, UIntPtr len)
    {
        NativeAotExecutionHost.CopyMemory(dest, src, (int)len);
    }

    // memmove and memset return dest, as in C: the C code linked in relies on
    // it (clang tail-calls memset from uACPI's zeroing allocator and hands the
    // result back as the allocation).
    [RuntimeExport("memmove")]
    internal static unsafe byte* memmove(byte* dest, byte* src, UIntPtr len)
    {
        NativeAotExecutionHost.MoveMemory(dest, src, (int)len);
        return dest;
    }

    [RuntimeExport("memset")]
    internal static unsafe byte* memset(byte* dest, int value, UIntPtr len)
    {
        NativeAotExecutionHost.FillMemory(dest, (byte)value, (int)len);
        return dest;
    }

    [RuntimeExport("RhNewString")]
    internal static unsafe void* RhNewString(MethodTable* pEEType, int length)
    {
        return RhpNewArray(pEEType, length);
    }

    [RuntimeExport("RhRegisterFrozenSegment")]
    internal static unsafe IntPtr RhRegisterFrozenSegment(void* pSegmentStart, nuint allocSize, nuint commitSize, nuint reservedSize)
    {
        if (GarbageCollector.IsEnabled)
        {
            return GarbageCollector.RegisterFrozenSegment((IntPtr)pSegmentStart, allocSize, commitSize, reservedSize);
        }
        else
        {
            return (IntPtr)pSegmentStart;
        }
    }

    [RuntimeExport("RhUpdateFrozenSegment")]
    internal static unsafe void RhUpdateFrozenSegment(IntPtr seg, void* allocated, void* committed)
    {
        if (GarbageCollector.IsEnabled)
        {
            GarbageCollector.UpdateFrozenSegment((nint)seg, (nint)allocated, (nint)committed);
        }
    }

    [RuntimeExport("RhHandleSet")]
    internal static void RhHandleSet(IntPtr handle, GCObject* obj)
    {
        GarbageCollector.HandleSetPrimary(handle, obj);
    }

    [RuntimeExport("RhHandleFree")]
    internal static void RhHandleFree(IntPtr handle)
    {
        GarbageCollector.FreeHandle(handle);
    }

    [RuntimeExport("RhpHandleAlloc")]
    internal static IntPtr RhpHandleAlloc(GCObject* obj, GCHandleType handleType)
    {
        return GarbageCollector.AllocateHandler(obj, handleType, IntPtr.Zero);
    }

    [RuntimeExport("RhpHandleAllocDependent")]
    internal static IntPtr RhpHandleAllocDependent(GCObject* primary, GCObject* secondary)
    {
        return GarbageCollector.AllocateHandler(primary, (GCHandleType)6, (nint)secondary);
    }

    // Share checked NativeAOT object sizing with the application runtime.
    // Invalid or oversized requests must not wrap into a small allocation.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetArraySize(MethodTable* methodTable, uint count)
    {
        if (!RuntimeObjectLayout.TrySize(methodTable->BaseSize, methodTable->ComponentSize, count, true, out uint size))
        {
            // This is the runtime allocation implementation, not application code.
#pragma warning disable CA2201 // Oversized object allocation must report OutOfMemoryException.
            throw new OutOfMemoryException();
#pragma warning restore CA2201
        }
        return size;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetFixedSize(MethodTable* methodTable)
    {
        if (!RuntimeObjectLayout.TrySize(methodTable->RawBaseSize, 0, 0, false, out uint size))
        {
            // This is the runtime allocation implementation, not application code.
#pragma warning disable CA2201 // Oversized object allocation must report OutOfMemoryException.
            throw new OutOfMemoryException();
#pragma warning restore CA2201
        }
        return size;
    }

    /// <summary>
    /// Allocates an object and stores its header: the MethodTable, and the Length of an array or
    /// a string. With the GC enabled both are stored before interrupts can fire again (see
    /// <see cref="GarbageCollector.AllocObject"/>), so no other thread ever collects while the new
    /// object is still a headerless block.
    /// </summary>
    /// <param name="size">Object size in bytes.</param>
    /// <param name="pMT">The object's MethodTable.</param>
    /// <param name="length">Component count of an array or a string; ignored for any other type.</param>
    /// <param name="flags">Runtime allocation flags.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe GCObject* AllocObject(uint size, MethodTable* pMT, int length, GC_ALLOC_FLAGS flags = GC_ALLOC_FLAGS.GC_ALLOC_NO_FLAGS)
    {
        if (GarbageCollector.IsEnabled)
        {
            return GarbageCollector.AllocObject((nint)size, pMT, length, flags);
        }
        else
        {
            GCObject* result = (GCObject*)NativeAotExecutionHost.AllocateBootstrapMemory(size);
            if (result == null)
            {
                // No managed exception allocation here: this is the pre-GC allocation path.
                return null;
            }
            NativeAotExecutionHost.FillMemory((byte*)result, 0, (int)size);
            RuntimeObjectLayout.InitializeHeader(result, (nuint)pMT, pMT->HasComponentSize, length);
            return result;
        }
    }
}
