// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Cosmos.TestRunner.Framework;
using RuntimeHandle = Cosmos.Kernel.Core.Memory.GarbageCollector.GCHandle;

namespace Cosmos.Kernel.Tests.GarbageCollector;

internal static unsafe class SharedHandleSegmentTests
{
    internal static void Run()
    {
        // Isolated unmanaged page, not linked into the live collector's handle store.
        GCHandleSegment* segment = (GCHandleSegment*)PageAllocator.AllocPages(PageType.Unmanaged, 1, true);
        Assert.True(segment != null, "shared handle segment page");
        if (segment == null)
        {
            return;
        }

        try
        {
            segment->Initialize();
            int capacity = GCHandleSegment.Capacity;
            int expectedCapacity = ((int)PageAllocator.PageSize - sizeof(GCHandleSegment)) / sizeof(RuntimeHandle);
            Assert.True(capacity == expectedCapacity && capacity > 0, "actual segment capacity");
            if (capacity != expectedCapacity || capacity <= 0)
            {
                return;
            }

            RuntimeHandle** slots = stackalloc RuntimeHandle*[capacity];
            for (int i = 0; i < capacity; i++)
            {
                RuntimeHandle* slot = segment->TryAllocate();
                Assert.True(slot != null && segment->ContainsHandle(slot), "allocated within isolated segment");
                if (slot == null || !segment->ContainsHandle(slot))
                {
                    return;
                }

                Assert.True(slot->Object == null && slot->ExtraInfo == 0, "fresh handle payload");
                slot->Type = GCHandleType.Normal;
                slots[i] = slot;
            }

            Assert.True(segment->AliveCount == capacity && segment->TryAllocate() == null, "exhaustion");
            int middle = capacity / 2;
            slots[middle]->ExtraInfo = 123;
            segment->Free(slots[middle]);
            Assert.True(segment->AliveCount == capacity - 1, "freed slot accounting");
            RuntimeHandle* reused = segment->TryAllocate();
            Assert.True(reused == slots[middle] && reused->ExtraInfo == 0 && reused->Object == null,
                "original free-list slot reused and cleared");
            if (reused != slots[middle])
            {
                return;
            }

            reused->Type = GCHandleType.Normal;

            for (int i = 0; i < capacity; i++)
            {
                segment->Free(slots[i]);
            }

            Assert.True(segment->AliveCount == 0, "all slots freed");
        }
        finally
        {
            PageAllocator.Free(segment);
        }
    }
}
