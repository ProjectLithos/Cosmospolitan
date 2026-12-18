// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System.Runtime.CompilerServices;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>The existing collector's segment layout and free-list size classes.</summary>
internal static unsafe class GCHeapGeometry
{
    internal const int NumSizeClasses = 12;
    internal const uint MinSizeClass = 16;
    internal const uint MinBlockSize = 24;
    internal const uint ReservedHeaderSlotSize = 8;
    private const ulong MinSegmentPages = 16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Align(uint size) =>
        (size + ((uint)sizeof(nint) - 1)) & ~((uint)sizeof(nint) - 1);

    internal static int FindSizeClass(uint size)
    {
        uint classSize = MinSizeClass;
        for (int i = 0; i < NumSizeClasses; i++, classSize <<= 1)
        {
            if (size <= classSize)
            {
                return i;
            }
        }

        return -1;
    }

    internal static int GetInsertionClass(uint size)
    {
        int sizeClass = FindSizeClass(size);
        return sizeClass < 0 ? NumSizeClasses - 1 : sizeClass;
    }

    /// <summary>
    /// Original 16-page minimum and pointer-aligned brick table, with explicit host page size.
    /// Refuse geometry that cannot be represented by GCSegment's uint size fields.
    /// </summary>
    internal static bool TryGetSegmentLayout(uint requestedSize, ulong pageSize,
        out ulong pageCount, out uint objectOffset, out uint usableBytes)
    {
        pageCount = 0;
        objectOffset = 0;
        usableBytes = 0;
        if (pageSize < (ulong)sizeof(nint) || pageSize > uint.MaxValue ||
            (pageSize & (pageSize - 1)) != 0)
        {
            return false;
        }

        ulong pages = MinSegmentPages;
        while (pages <= uint.MaxValue / pageSize)
        {
            ulong runBytes = pages * pageSize;
            ulong totalSlots = runBytes / (uint)sizeof(nint);
            ulong bricks = (totalSlots + GCSegment.SlotsPerChunk - 1) / GCSegment.SlotsPerChunk;
            ulong alignedBricks = (bricks + (uint)sizeof(nint) - 1) & ~((ulong)sizeof(nint) - 1);
            ulong offset = Align((uint)sizeof(GCSegment)) + ReservedHeaderSlotSize + alignedBricks;
            ulong required = (ulong)requestedSize + offset;
            if (required <= runBytes)
            {
                pageCount = pages;
                objectOffset = (uint)offset;
                usableBytes = (uint)(runBytes - offset);
                return true;
            }

            pages = (required + pageSize - 1) / pageSize;
        }

        return false;
    }

    /// <summary>Initialize the real segment header in host-owned, zeroed pages of the computed size.</summary>
    internal static void InitializeSegment(GCSegment* segment, uint objectOffset, uint usableBytes)
    {
        segment->Next = null;
        segment->Start = (byte*)segment + objectOffset;
        segment->End = segment->Start + usableBytes;
        segment->Bump = segment->Start;
        segment->TotalSize = usableBytes;
        segment->UsedSize = 0;
    }
}
