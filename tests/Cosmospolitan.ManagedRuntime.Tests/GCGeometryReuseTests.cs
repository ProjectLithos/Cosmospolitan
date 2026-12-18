// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory.GarbageCollector;

internal static unsafe class GCGeometryReuseTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Shared GC geometry: " + message);
        }
    }

    private static void CheckLayout(uint request, ulong pageSize)
    {
        Require(GCHeapGeometry.TryGetSegmentLayout(request, pageSize, out ulong pages,
            out uint start, out uint capacity), "valid segment geometry");
        Require(pages >= 16 && start % (uint)sizeof(nint) == 0 && capacity >= request &&
            pages * pageSize == (ulong)start + capacity, "page sizing and object alignment");
        ulong slots = pages * pageSize / (uint)sizeof(nint);
        ulong bricks = (slots + GCSegment.SlotsPerChunk - 1) / GCSegment.SlotsPerChunk;
        Require(start >= (ulong)sizeof(GCSegment) + bricks + GCHeapGeometry.ReservedHeaderSlotSize,
            "brick table and reserved object word");

        if (pages > 16)
        {
            ulong previousBytes = (pages - 1) * pageSize;
            ulong previousBricks = (previousBytes / (uint)sizeof(nint) + GCSegment.SlotsPerChunk - 1) / GCSegment.SlotsPerChunk;
            ulong previousOffset = GCHeapGeometry.Align((uint)sizeof(GCSegment)) +
                GCHeapGeometry.ReservedHeaderSlotSize + ((previousBricks + 7) & ~7UL);
            Require(previousBytes < (ulong)request + previousOffset, "minimal page run");
        }
    }

    internal static void Run()
    {
        Require(sizeof(GCSegment) == 40 && sizeof(AllocContext) == 32, "existing GC ABI layout");
        for (int i = 0; i < GCHeapGeometry.NumSizeClasses; i++)
        {
            uint size = GCHeapGeometry.MinSizeClass << i;
            Require(GCHeapGeometry.FindSizeClass(size) == i, "class upper boundary");
            if (i + 1 < GCHeapGeometry.NumSizeClasses)
            {
                Require(GCHeapGeometry.FindSizeClass(size + 1) == i + 1, "next class boundary");
            }
        }
        Require(GCHeapGeometry.FindSizeClass(32769) == -1 &&
            GCHeapGeometry.GetInsertionClass(32769) == 11 &&
            GCHeapGeometry.Align(25) == 32, "original large-block and alignment policy");

        CheckLayout(8192, 4096);
        CheckLayout(65536, 4096);
        CheckLayout(300000, 4096);
        CheckLayout(1000000, 16384);
        Require(!GCHeapGeometry.TryGetSegmentLayout(uint.MaxValue, 4096, out _, out _, out _) &&
            !GCHeapGeometry.TryGetSegmentLayout(24, 0, out _, out _, out _) &&
            !GCHeapGeometry.TryGetSegmentLayout(24, 3000, out _, out _, out _), "overflow or invalid page size");

        Require(GCHeapGeometry.TryGetSegmentLayout(8192, 4096, out ulong pages, out uint start,
            out uint capacity), "native segment fixture geometry");
        void* memory = NativeMemory.AllocZeroed((nuint)(pages * 4096));
        try
        {
            GCSegment* segment = (GCSegment*)memory;
            GCHeapGeometry.InitializeSegment(segment, start, capacity);
            Require(segment->Start == (byte*)memory + start && segment->Bump == segment->Start &&
                segment->End == segment->Start + capacity && segment->UsedSize == 0 &&
                segment->TotalSize == capacity && segment->Next == null, "actual segment initialization");
            segment->MarkObject((nint)segment->Start);
            segment->MarkObject((nint)(segment->Start + 254 * sizeof(nint)));
            segment->MarkObject((nint)(segment->Start + 255 * sizeof(nint)));
            segment->MarkObject((nint)(segment->Start + 2 * sizeof(nint)));
            Span<byte> brickTable = segment->GetBrickTable();
            Require(brickTable[0] == 255 && brickTable[1] == 1 && brickTable[2] == 0, "actual brick table update");
        }
        finally
        {
            NativeMemory.Free(memory);
        }
        Console.WriteLine("Original GC segment geometry, brick table and allocation size-class tests passed.");
    }
}
