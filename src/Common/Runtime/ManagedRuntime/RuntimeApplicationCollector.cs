// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

/// <summary>
/// Combines registered thread roots, current module static roots, and runtime handles in one
/// collection. The scheduler owns the stop-the-world boundary and excludes all operations on
/// the supplied tables until return. No stack/register scanning or automatic safe points yet.
/// </summary>
internal static unsafe class RuntimeApplicationCollector
{
    internal static bool TryCollect(ref ApplicationObjectHeap heap, ref RuntimeHandleTable handles,
        in RuntimeStaticRootTable statics, in RuntimeThreadRootTable threads,
        nint* threadScratch, int threadCapacity, nint* collectionScratch, int collectionCapacity)
    {
        // Validate both complete scratch regions before writing either one.
        if (!threads.TryCountParkedRoots(out int threadCount) || threadCapacity < threadCount ||
            collectionCapacity < statics.Count || threadCount > collectionCapacity - statics.Count ||
            !RuntimeAddressRange.TryElementBytes(threadCapacity, 8, out nuint threadBytes) ||
            !RuntimeAddressRange.TryElementBytes(collectionCapacity, 8, out nuint collectionBytes) ||
            !ValidScratch((nuint)threadScratch, threadBytes, ref heap, ref handles, in statics, in threads) ||
            !ValidScratch((nuint)collectionScratch, collectionBytes, ref heap, ref handles, in statics, in threads) ||
            RuntimeAddressRange.Overlaps((nuint)threadScratch, threadBytes, (nuint)collectionScratch, collectionBytes) ||
            !threads.TrySnapshot(threadScratch, threadCapacity, out int count))
        {
            return false;
        }
        try
        {
            return statics.TryCollect(ref heap, ref handles, threadScratch, count, collectionScratch, collectionCapacity);
        }
        finally
        {
            for (int i = 0; i < count; i++)
            {
                threadScratch[i] = 0;
            }
        }
    }

    private static bool ValidScratch(nuint address, nuint bytes, ref ApplicationObjectHeap heap,
        ref RuntimeHandleTable handles, in RuntimeStaticRootTable statics, in RuntimeThreadRootTable threads) =>
        bytes == 0 || ((address & 7) == 0 && RuntimeAddressRange.IsValid(address, bytes) &&
        !heap.OverlapsStorage(address, bytes) && !handles.OverlapsStorage(address, bytes) &&
        !statics.OverlapsStorage(address, bytes) && !threads.OverlapsStorage(address, bytes));
}
