// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory.GarbageCollector.GcInfo;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>
/// Shared decoding of reported roots into objects, including interior references.
/// </summary>
internal static unsafe partial class GarbageCollector
{
    /// <summary>
    /// <see cref="GcInfoDecoder.EnumerateLiveSlots"/> callback: marks each reported root via
    /// <see cref="TryMarkRoot"/>. <paramref name="pObjRef"/> is null for scratch registers Cosmos's
    /// REGDISPLAY does not track (skipped). An interior pointer (<c>GC_CALL_INTERIOR</c>: a byref or a
    /// span) is resolved to the object that contains it by <see cref="GetParentObject"/>, and marks
    /// nothing when it lies in no object; pinned (<c>GC_CALL_PINNED</c>) is a no-op for the non-moving
    /// mark phase.
    /// </summary>
    private static void PreciseRootTrampoline(void* ctx, nuint* pObjRef, uint gcRefFlags)
    {
        if (pObjRef == null)
        {
            return;
        }

        if ((gcRefFlags & GcRefFlags.GC_CALL_INTERIOR) != 0)
        {
            GCObject* parent = GetParentObject((byte*)*pObjRef);
            if (parent != null)
            {
                TryMarkRoot((nint)parent);
            }

            return;
        }

        TryMarkRoot((nint)(*pObjRef));
    }

    /// <summary>
    /// Resolves an interior pointer to the GC object that contains it.
    /// </summary>
    /// <remarks>
    /// The segment is found by address, in the SOH or the pinned heap. The slot's
    /// <c>GC_CALL_PINNED</c> flag cannot choose the heap: it describes the stack slot (a <c>fixed</c>
    /// local), not the heap the object was allocated on, and the pinned sweep's free runs feed the
    /// shared free lists, so SOH TLABs can sit inside pinned segments.
    /// </remarks>
    /// <param name="interior">
    /// The pointer reported by the GCInfo decoder, or a word found by conservative scanning.
    /// </param>
    /// <returns>
    /// The containing object, or <c>null</c> when the pointer is outside every segment or lies in a
    /// free block, filler or unallocated space.
    /// </returns>
    private static GCObject* GetParentObject(byte* interior)
    {
        GCSegment* segment = GetSegmentContaining(interior);
        return segment != null ? FindObjectContaining(segment, interior) : null;
    }

    /// <summary>
    /// Walks <paramref name="segment"/> from its first object to the object whose extent covers
    /// <paramref name="interior"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The walk steps with <see cref="GetHeapEntrySize"/>, so the object it returns is one the sweep
    /// also visits as an object start and unmarks.
    /// </para>
    /// <para>
    /// It starts at <see cref="GCSegment.Start"/>, not at a brick-table entry. Objects allocated inside
    /// a TLAB, and TLABs refilled from the free list, are never recorded in the brick table, and its
    /// entries are never cleared when a sweep or a free-list refill reshapes the segment, so an entry
    /// can point inside a live object. The cost is one walk of one segment per interior root (a precise
    /// interior slot, or a conservatively scanned word that falls in the heap), and segments are sized
    /// for one TLAB refill or one large allocation.
    /// </para>
    /// </remarks>
    /// <param name="segment">The segment that contains <paramref name="interior"/>.</param>
    /// <param name="interior">The address to resolve.</param>
    /// <returns>The containing object, or <c>null</c> when no object covers the address.</returns>
    private static GCObject* FindObjectContaining(GCSegment* segment, byte* interior)
    {
        if (interior >= segment->Bump)
        {
            return null;
        }

        byte* ptr = segment->Start;
        while (ptr < segment->Bump)
        {
            uint size = GetHeapEntrySize(segment, ptr, out bool isObject);
            if (size == 0)
            {
                return null;
            }

            if (interior < ptr + size)
            {
                return isObject ? (GCObject*)ptr : null;
            }

            ptr += size;
        }

        return null;
    }
}
