// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>
/// Kernel binding of the shared NativeAOT collector. All page ownership and machine
/// synchronization remain in the kernel; the linked engine does not know the page map.
/// </summary>
internal static unsafe class NativeAotGcHost
{
    internal const ulong PageSize = PageAllocator.PageSize;

    internal static void* AllocateSegmentPages(ulong count) => PageAllocator.AllocPages(PageType.GCHeap, count, true);
    internal static void FreeSegmentPages(void* segment) => PageAllocator.Free(segment);
    internal static void* AllocateMetadataPages(ulong count, bool zero) => PageAllocator.AllocPages(PageType.Unmanaged, count, zero);
    internal static void FreeMetadataPages(void* metadata) => PageAllocator.Free(metadata);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryGetGcAllocationStart(void* address, out byte* start)
        => PageAllocator.GetAllocation(address, out start) == PageType.GCHeap;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsAddressLikeHeaderWord(ulong word) => word >= AddressSpace.KernelSpaceStart;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsImageMethodTable(void* address) => (ulong)address >= AddressSpace.KernelImageWindow;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsUnmanagedMethodTableStorage(void* address)
    {
        PageType type = PageAllocator.GetAllocation(address, out _);
        return type is PageType.HeapSmall or PageType.HeapMedium or PageType.HeapLarge;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsNonSegmentGenerationZero(void* address)
    {
        PageType type = PageAllocator.GetPageType(address);
        return type is PageType.HeapSmall or PageType.HeapMedium or PageType.HeapLarge or PageType.SMT;
    }

    internal static ulong GetMemoryLoadBytes()
    {
        ulong totalPages = PageAllocator.TotalPageCount;
        ulong freePages = PageAllocator.FreePageCount;
        ulong usedPages = totalPages - freePages;
        return usedPages * PageSize;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FillMemory(byte* address, byte value, int count) => MemoryOp.MemSet(address, value, count);

    internal static void WriteString(string value) => Serial.WriteString(value);
    internal static void WriteNumber(uint value) => Serial.WriteNumber(value);
    internal static void WriteHex(ulong value) => Serial.WriteHex(value);

    internal static bool CanRunFinalizers => InternalCpu.InterruptsEnabled;
    internal static bool CanCollect => InternalCpu.InterruptsEnabled || SchedulerManager.CpuCount <= 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static InternalCpu.InterruptScope DisableInterruptsScope() => InternalCpu.DisableInterruptsScope();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ManagedGcWorldStop.CollectorOwnership AcquireCollector() => ManagedGcWorldStop.AcquireCollector();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ManagedGcWorldStop.StopScope StopOtherExecutionContexts() => ManagedGcWorldStop.StopOtherCpus();
}

/// <summary>
/// Host-owned lock storage. The scope refers to the original field, never a copied spinlock,
/// and retains the existing kernel IRQ save, unlock and restore order.
/// </summary>
internal struct NativeAotGcLock
{
    private Scheduler.SpinLock _lock;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal IrqLockScope AcquireIrqSafe() => _lock.AcquireIrqSafe();
}
