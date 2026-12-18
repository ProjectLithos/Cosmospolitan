// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.GarbageCollector;

internal static unsafe class SharedGcHostTests
{
    internal static void Run()
    {
        // Exercise the real GC allocation page map, using an actual live managed array.
        byte[] payload = new byte[96];
        bool found;
        bool sameStart;
        bool inObjectArea;
        fixed (byte* address = payload)
        {
            found = NativeAotGcHost.TryGetGcAllocationStart(address, out byte* start);
            sameStart = found && PageAllocator.GetAllocation(address, out byte* kernelStart) == PageType.GCHeap
                && start == kernelStart;
            inObjectArea = found && address >= ((GCSegment*)start)->Start && address < ((GCSegment*)start)->End;
        }

        Assert.True(found && sameStart && inObjectArea, "actual GC ownership map and segment bounds");

        // Metadata is not a GC root or an object segment. Check allocator class and zero/fill
        // semantics before releasing through exactly the host service used by the collector.
        byte* metadata = (byte*)NativeAotGcHost.AllocateMetadataPages(1, true);
        Assert.True(metadata != null, "collector metadata page");
        if (metadata == null)
        {
            return;
        }

        bool metadataClass;
        bool zeroed = true;
        bool filled = true;
        try
        {
            metadataClass = PageAllocator.GetPageType(metadata) == PageType.Unmanaged
                && !NativeAotGcHost.TryGetGcAllocationStart(metadata, out _);
            int size = (int)NativeAotGcHost.PageSize;
            for (int i = 0; i < size; i++)
            {
                zeroed &= metadata[i] == 0;
            }

            NativeAotGcHost.FillMemory(metadata, 0xA5, size);
            for (int i = 0; i < size; i++)
            {
                filled &= metadata[i] == 0xA5;
            }
        }
        finally
        {
            NativeAotGcHost.FreeMetadataPages(metadata);
        }

        Assert.True(metadataClass && zeroed && filled, "non-GC metadata ownership, zero and fill");

        // The same lock must be releasable and reacquirable without losing IRQ state.
        // Never allocate or run assertions in the masked section.
        NativeAotGcLock gcLock = default;
        bool initial = NativeAotGcHost.CanRunFinalizers;
        bool firstMasked;
        bool nestedMasked;
        bool stillMasked;
        using (gcLock.AcquireIrqSafe())
        {
            firstMasked = !NativeAotGcHost.CanRunFinalizers;
            using (NativeAotGcHost.DisableInterruptsScope())
            {
                nestedMasked = !NativeAotGcHost.CanRunFinalizers;
            }
            stillMasked = !NativeAotGcHost.CanRunFinalizers;
        }

        bool restored = NativeAotGcHost.CanRunFinalizers == initial;
        bool secondMasked;
        using (gcLock.AcquireIrqSafe())
        {
            secondMasked = !NativeAotGcHost.CanRunFinalizers;
        }
        Assert.True(firstMasked && nestedMasked && stillMasked && restored && secondMasked
            && NativeAotGcHost.CanRunFinalizers == initial, "IRQ-safe GC lock and nested scope restoration");
    }
}
