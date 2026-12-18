// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

internal unsafe struct GCSegmentManager
{
    public GCSegment* Segments { get; internal set; }
    public GCSegment* TailSegment { get; internal set; }

    /// <summary>
    /// Allocates a new GC segment backed by page-allocated memory.
    /// </summary>
    /// <param name="requestedSize">Minimum usable size in bytes.</param>
    /// <returns>Pointer to the initialized segment, or <c>null</c> if page allocation fails.</returns>
    public GCSegment* AllocateSegment(uint requestedSize)
    {
        if (!GCHeapGeometry.TryGetSegmentLayout(requestedSize, NativeAotGcHost.PageSize,
            out ulong pageCount, out uint objectOffset, out uint usableBytes))
        {
            return null;
        }

        var memory = (byte*)NativeAotGcHost.AllocateSegmentPages(pageCount);
        if (memory == null)
        {
            return null;
        }

        var segment = (GCSegment*)memory;
        GCHeapGeometry.InitializeSegment(segment, objectOffset, usableBytes);
        AppendSegment(segment);

        return segment;
    }

    /// <summary>
    /// Adds a new segment to the end of the linked list of segments managed by this instance.
    /// </summary>
    /// <param name="segment">The segment to add.</param>
    public void AppendSegment(GCSegment* segment)
    {
        if (Segments == null)
        {
            Segments = segment;
            TailSegment = segment;
        }
        else
        {
            TailSegment->Next = segment;
            TailSegment = segment;
        }
    }

    /// <summary>
    /// Frees a GC segment.
    /// </summary>
    /// <param name="segment">The segment to free.</param>
    public void FreeSegment(GCSegment* segment)
    {
        // Segment pointer is the same as the page pointer.
        NativeAotGcHost.FreeSegmentPages(segment);
    }

}
