// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

// constant defined in:
// https://github.com/dotnet/runtime/blob/ecc5874fbe7c2f2db3cc7e563bc6e81c7a2c17f6/src/coreclr/gc/gcconfig.h#L65

/// <summary>
/// Information methods
/// </summary>
internal static unsafe partial class GarbageCollector
{
    /// <summary>
    /// Simple snapshot of GC memory statistics used by runtime memory queries.
    /// </summary>
    public struct SimpleMemoryInfo
    {
        public ulong MemoryLoadBytes;
        public ulong HeapSizeBytes;
        public ulong FragmentedBytes;
        public ulong TotalCommittedBytes;
        public ulong PromotedBytes;
        public ulong PinnedObjectsCount;
        public int CollectionIndex;
        public int CondemnedGeneration;
    }

    public static IReadOnlyDictionary<string, object> Variables
    {
        get
        {
            return new Dictionary<string, object>()
            {
                // "Whether we should be using Server GC"
                ["gcServer"] = false,
                // "Whether we should be using Concurrent GC"
                ["gcConcurrent"] = false,
                // When set we put the segments that should be deleted on a standby list (instead of
                // releasing them back to the OS) which will be considered to satisfy new segment requests
                // (note that this is the supported configuration path)
                ["GCRetainVM"] = false,
                ["GCCpuGroup"] = false,
                ["GCLargePages"] = false,
                ["GCName"] = "OrionGC",
                ["GCPath"] = "",
            };
        }
    }

    public static ulong GetHeapSizeBytes()
    {
        if (!s_initialized)
        {
            return 0;
        }

        ulong heapSize = 0;
        for (GCSegment* seg = s_segmentManager.Segments; seg != null; seg = seg->Next)
        {
            heapSize += (ulong)(seg->Bump - seg->Start);
        }

        // Include pinned segments
        for (GCSegment* seg = s_pinnedSegmentManager.Segments; seg != null; seg = seg->Next)
        {
            heapSize += (ulong)(seg->Bump - seg->Start);
        }

        return heapSize;
    }

    public static ulong GetCommittedGcSegmentsBytes()
    {
        if (!s_initialized)
        {
            return 0;
        }

        ulong committedGcSegments = 0;
        for (GCSegment* seg = s_segmentManager.Segments; seg != null; seg = seg->Next)
        {
            // Include the segment header to match dotnet's accumulate_committed_bytes behavior
            committedGcSegments += seg->TotalSize + Align((uint)sizeof(GCSegment));
        }

        return committedGcSegments;
    }

    public static ulong GetFragmentedBytes()
    {
        if (!s_initialized)
        {
            return 0;
        }

        return s_freeListBytes;
    }

    public static ulong GetPinnedObjectsCount()
    {
        if (!s_initialized)
        {
            return 0;
        }

        ulong pinned = s_pinnedHeapObjectCount;

        // Also count GC handles of type Pinned
        pinned += s_gCHandleManager.GCHandleControllers[(int)GCHandleType.Pinned].Count;

        return pinned;
    }

    public static ulong GetTotalCommittedBytes()
    {
        if (!s_initialized)
        {
            return 0;
        }

        ulong totalCommitted = GetCommittedGcSegmentsBytes();

        // Pinned segments (include header)
        for (GCSegment* seg = s_pinnedSegmentManager.Segments; seg != null; seg = seg->Next)
        {
            totalCommitted += seg->TotalSize + Align((uint)sizeof(GCSegment));
        }

        // Frozen segments (committed size)
        FrozenSegmentInfo* fseg = s_frozenSegments;
        while (fseg != null)
        {
            totalCommitted += (ulong)fseg->CommitSize;
            fseg = fseg->Next;
        }

        // Mark stack pages
        totalCommitted += s_markStackPageCount * PageAllocator.PageSize;

        // Free lists array (one page allocated during init)
        if (s_freeListsInitialized && s_freeLists != null)
        {
            totalCommitted += PageAllocator.PageSize;
        }

        totalCommitted += s_gCHandleManager.GetCommitedSize();

        return totalCommitted;
    }

    public static ulong GetPromotedBytes()
    {
        // Not generational yet
        return 0;
    }

    public static ulong GetMemoryLoadBytes()
    {
        ulong totalPages = PageAllocator.TotalPageCount;
        ulong freePages = PageAllocator.FreePageCount;
        ulong usedPages = totalPages - freePages;
        return usedPages * PageAllocator.PageSize;
    }

    public static int GetCollectionIndex()
    {
        return s_totalCollections;
    }

    public static int GetTotalObjectsFreed()
    {
        return s_totalObjectsFreed;
    }

    public static int GetCondemnedGeneration()
    {
        return 0; // only gen 0 exists currently
    }

    /// <summary>
    /// Determine the generation an object belongs to.
    /// Returns 0 for normal GC-managed allocations, and int.MaxValue for
    /// objects that do not belong to any GC-managed generation (frozen segments,
    /// unmanaged pages, or unknown addresses).
    /// </summary>
    public static int GetObjectGeneration(nint objPtr)
    {
        if (objPtr == 0)
        {
            return int.MaxValue;
        }

        // Frozen segments are not part of GC generations
        if (IsInFrozenSegment(objPtr))
        {
            return int.MaxValue;
        }

        byte* p = (byte*)objPtr;

        // Check regular GC segments (bump-allocated)
        for (GCSegment* seg = s_segmentManager.Segments; seg != null; seg = seg->Next)
        {
            if (p >= seg->Start && p < seg->Bump)
            {
                return 0;
            }
        }

        // Check pinned segments
        for (GCSegment* seg = s_pinnedSegmentManager.Segments; seg != null; seg = seg->Next)
        {
            if (p >= seg->Start && p < seg->Bump)
            {
                return 0;
            }
        }

        // The page allocator resolves the address across every physical
        // arena, rather than treating RamStart/RamSize as the whole heap.
        PageType type = PageAllocator.GetPageType(p);
        return type is PageType.HeapSmall or PageType.HeapMedium or PageType.HeapLarge or PageType.SMT
            ? 0 : int.MaxValue;
    }

    public static ulong GetLastGenSizeBefore(int gen)
    {
        if (gen != 0)
        {
            return 0;
        }

        return s_lastGen0SizeBefore;
    }

    public static ulong GetLastGenFragmentationBefore(int gen)
    {
        if (gen != 0)
        {
            return 0;
        }

        return s_lastGen0FragmentationBefore;
    }

    public static ulong GetLastGenSizeAfter(int gen)
    {
        if (gen != 0)
        {
            return 0;
        }

        return s_lastGen0SizeAfter;
    }

    public static ulong GetLastGenFragmentationAfter(int gen)
    {
        if (gen != 0)
        {
            return 0;
        }

        return s_lastGen0FragmentationAfter;
    }

    /// <summary>
    /// Returns the configured per-segment GC size in bytes.
    /// </summary>
    public static ulong GetGCSegmentSizeBytes()
    {
        return MaxSegmentSize;
    }

    /// <summary>
    /// Computes every heap-wide metric from the current state of the GC, parsing the
    /// segments, the free lists and the handle store at call time.
    /// </summary>
    public static SimpleMemoryInfo GetSimpleMemoryInfo()
    {
        SimpleMemoryInfo info = default;
        if (!s_initialized)
        {
            return info;
        }

        info.MemoryLoadBytes = GetMemoryLoadBytes();
        info.HeapSizeBytes = GetHeapSizeBytes();
        info.FragmentedBytes = GetFragmentedBytes();
        info.PinnedObjectsCount = GetPinnedObjectsCount();
        info.TotalCommittedBytes = GetTotalCommittedBytes();
        info.PromotedBytes = GetPromotedBytes();
        info.CollectionIndex = GetCollectionIndex();
        info.CondemnedGeneration = GetCondemnedGeneration();
        return info;
    }

    /// <summary>
    /// Returns the heap-wide metrics taken at the end of the last collection.
    /// </summary>
    public static SimpleMemoryInfo GetLastGCMemoryInfo()
    {
        return s_lastGCMemoryInfo;
    }

    /// <summary>
    /// Returns percentage of time spent in GC during the last GC interval (0-100).
    /// </summary>
    public static int GetLastGCPercentTimeInGC()
    {
        if (s_lastGCDurationTicks == 0 || s_lastGCIntervalTicks == 0)
        {
            return 0;
        }

        long percent = (s_lastGCDurationTicks * 100) / s_lastGCIntervalTicks;
        if (percent > 100)
        {
            percent = 100;
        }
        if (percent < 0)
        {
            percent = 0;
        }
        return (int)percent;
    }

    /// <summary>
    /// Returns the total size in bytes of the specified generation.
    /// This GC is non-generational currently, so generation 0 returns
    /// the current occupied range in regular GC segments.
    /// Other generations return 0.
    /// </summary>
    public static ulong GetGenerationSize(int gen)
    {
        if (gen != 0)
        {
            return 0;
        }

        ulong used = 0;
        for (GCSegment* seg = s_segmentManager.Segments; seg != null; seg = seg->Next)
        {
            used += (ulong)(seg->Bump - seg->Start);
        }

        return used;
    }

    public static ulong GetCurrentFragmentation(int gen)
    {
        return gen == 0 ? s_freeListBytes : 0;
    }

    public static ulong GetTotalAllocatedBytes()
    {
        ulong total = s_totalAllocatedBytes;
        if (total > s_deadThreadsNonAllocBytes)
        {
            total -= s_deadThreadsNonAllocBytes;
        }
        return total;
    }

    public static ulong GetTotalAllocatedBytesPrecise()
    {
        ulong total = s_totalAllocatedBytes;
        ulong unused = s_deadThreadsNonAllocBytes;

        if (CosmosFeatures.SchedulerEnabled)
        {
            SchedulerThread?[]? threads = SchedulerManager.Threads;
            if (threads is not null)
            {
                int count = SchedulerManager.ThreadCount;
                for (int i = 0; i < threads.Length && count > 0; i++)
                {
                    SchedulerThread? thread = threads[i];
                    if (thread is not null)
                    {
                        if (thread._allocContext.AllocLimit != null && thread._allocContext.AllocPtr != null)
                        {
                            unused += (ulong)(thread._allocContext.AllocLimit - thread._allocContext.AllocPtr);
                        }
                        count--;
                    }
                }
            }
        }

        if (s_fallbackAllocContext.AllocLimit != null && s_fallbackAllocContext.AllocPtr != null)
        {
            unused += (ulong)(s_fallbackAllocContext.AllocLimit - s_fallbackAllocContext.AllocPtr);
        }

        if (total > unused)
        {
            total -= unused;
        }
        return total;
    }

    public static void GetStats(out int totalCollections, out int totalObjectsFreed)
    {
        totalCollections = s_totalCollections;
        totalObjectsFreed = s_totalObjectsFreed;
    }

    internal static void RecordLastGCMemoryInfo()
    {
        s_lastGCMemoryInfo = GetSimpleMemoryInfo();
    }
}
