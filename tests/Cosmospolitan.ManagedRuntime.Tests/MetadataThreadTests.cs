// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using Cosmospolitan.Runtime.Shared;

internal static unsafe class MetadataThreadTests
{
    private const uint ClassFlags = 0x50000000;
    private const uint ArrayFlags = 0x60020000;

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Metadata/thread runtime: " + message);
        }
    }

    private static void WriteType(nuint methodTable, uint flags, uint size)
    {
        *(uint*)methodTable = flags;
        *(uint*)(methodTable + 4) = size;
    }

    private static void Metadata()
    {
        byte* raw = stackalloc byte[288];
        byte* bytes = (byte*)(((nuint)raw + 15) & ~(nuint)15);
        for (int i = 0; i < 256; i++)
        {
            bytes[i] = 0;
        }
        RuntimeImageRange* mapping = stackalloc RuntimeImageRange[1];
        mapping[0] = new RuntimeImageRange((nuint)bytes, 256, RuntimeImageAccess.Read);
        Require(RuntimeImageMap.TryCreate(mapping, 1, out RuntimeImageMap image), "readable metadata mapping");
        nuint mt = (nuint)(bytes + 64);
        WriteType(mt, ClassFlags, 24);
        Require(RuntimeMethodTableReader.TryRead(in image, mt, out RuntimeTypeLayout layout) &&
            layout.MethodTable == mt && layout.BaseSize == 24 && !layout.Variable && layout.DescriptorBytes == 0,
            "fixed compiler class");
        WriteType(mt, ClassFlags | RuntimeMethodTableReader.HasPointers, 32);
        nint* descriptor = (nint*)mt;
        descriptor[-1] = 1;
        descriptor[-2] = 8;
        descriptor[-3] = -24;
        Require(RuntimeMethodTableReader.TryRead(in image, mt, out layout) && layout.DescriptorBytes == 24,
            "positive reference descriptor size");
        descriptor[-1] = nint.MinValue;
        Require(!RuntimeMethodTableReader.TryRead(in image, mt, out _), "signed count overflow");
        descriptor[-1] = 0;
        Require(!RuntimeMethodTableReader.TryRead(in image, mt, out _), "flag without descriptor rejected");
        descriptor[-1] = 5;
        Require(!RuntimeMethodTableReader.TryRead(in image, mt, out _), "truncated descriptor refused");
        WriteType(mt, ClassFlags | RuntimeMethodTableReader.HasFinalizer, 24);
        Require(!RuntimeMethodTableReader.TryRead(in image, mt, out _), "finalization unsupported");
        WriteType(mt, ClassFlags | RuntimeMethodTableReader.DynamicType, 24);
        Require(!RuntimeMethodTableReader.TryRead(in image, mt, out _), "dynamic metadata unsupported");
        WriteType(mt, ClassFlags | RuntimeMethodTableReader.KindMask, 24);
        Require(!RuntimeMethodTableReader.TryRead(in image, mt, out _), "open generic refused");
        WriteType(mt, ClassFlags | RuntimeMethodTableReader.HasComponentSize | 2u, 22);
        Require(RuntimeMethodTableReader.TryRead(in image, mt, out layout) && layout.Variable &&
            layout.ComponentSize == 2 && layout.BaseSize == 22, "UTF-16 string with terminator base size");
        WriteType(mt, ArrayFlags | RuntimeMethodTableReader.HasComponentSize | RuntimeMethodTableReader.HasPointers | 8u, 24);
        descriptor[-1] = 1;
        descriptor[-2] = 16;
        descriptor[-3] = -24;
        Require(RuntimeMethodTableReader.TryRead(in image, mt, out layout) && layout.Variable &&
            layout.DescriptorBytes == 24 && layout.ComponentSize == 8, "reference array");
        WriteType(mt, ArrayFlags | RuntimeMethodTableReader.HasComponentSize | RuntimeMethodTableReader.HasPointers | 16u, 24);
        descriptor[-1] = -1;
        descriptor[-2] = 16;
        uint* series = (uint*)(mt - 24);
        series[0] = 1;
        series[1] = 8;
        Require(RuntimeMethodTableReader.TryRead(in image, mt, out layout) && layout.DescriptorBytes == 24 &&
            layout.ComponentSize == 16, "reference-bearing value array");
        series[1] = 0;
        Require(!RuntimeMethodTableReader.TryRead(in image, mt, out _), "incorrect repeat stride refused");
        // An array element with two leading non-reference words, followed by a reference.
        // NativeAOT starts at offset 32 and includes the leading 16 bytes in its final skip.
        WriteType(mt, ArrayFlags | RuntimeMethodTableReader.HasComponentSize | RuntimeMethodTableReader.HasPointers | 24u, 24);
        descriptor[-2] = 32;
        series[1] = 16;
        Require(RuntimeMethodTableReader.TryRead(in image, mt, out layout) && layout.ComponentSize == 24 &&
            RuntimeReferenceWalker.TryValidate(mt, 24, 24, 0), "leading fields in an empty value-type array");
        Require(!RuntimeMethodTableReader.TryRead(in image, mt + 1, out _) &&
            !RuntimeMethodTableReader.TryRead(in image, (nuint)(bytes + 240), out _), "unaligned/truncated normal prefix");
        // A synthetic GC static MethodTable at the very end of a mapping has only 16 bytes.
        nuint staticMt = (nuint)(bytes + 240);
        WriteType(staticMt, 0, 24);
        Require(RuntimeMethodTableReader.TryReadStatic(in image, staticMt, out layout) &&
            layout.BaseSize == 24 && !layout.Variable, "exact compiler GC static prefix");
        Require(!RuntimeMethodTableReader.TryRead(in image, staticMt, out _), "GC static is not a normal type");
        WriteType(staticMt, RuntimeMethodTableReader.HasPointers, 24);
        ((nint*)staticMt)[-1] = 1;
        ((nint*)staticMt)[-2] = 8;
        ((nint*)staticMt)[-3] = -16;
        Require(RuntimeMethodTableReader.TryReadStatic(in image, staticMt, out layout) && layout.DescriptorBytes == 24,
            "compiler static reference descriptor");

        byte* heapRaw = stackalloc byte[272];
        byte* arena = (byte*)(((nuint)heapRaw + 15) & ~(nuint)15);
        RuntimeHeapRecord* heapRecords = stackalloc RuntimeHeapRecord[4];
        ApplicationObjectHeap heap = default;
        Require(heap.TryInitialize(arena, 256, heapRecords, 4), "metadata allocation heap");
        Require(RuntimeMethodTableReader.TryAllocate(in image, mt, 2, ref heap, out nint array) &&
            *(nuint*)array == mt && *(int*)(array + 8) == 2, "allocate array directly from mapped MethodTable");
        Require(RuntimeMethodTableReader.TryAllocate(in image, mt, 0, ref heap, out nint empty) &&
            *(int*)(empty + 8) == 0, "allocate empty array with leading non-reference fields");
        Require(!RuntimeMethodTableReader.TryAllocate(in image, mt, uint.MaxValue, ref heap, out _) &&
            heap.GetStatistics().LiveObjects == 2, "oversize fails without allocation");
        heap.Release();
    }

    private static void Frames()
    {
        RuntimeThreadRootRecord* owners = stackalloc RuntimeThreadRootRecord[2];
        RuntimeRootFrameRecord* frames = stackalloc RuntimeRootFrameRecord[4];
        nint* storage = stackalloc nint[6];
        nint* scratch = stackalloc nint[6];
        RuntimeThreadRootTable table = default;
        Require(!table.TryInitialize(owners, 2, frames, 2, (nint*)frames, 3), "overlapping storage rejected");
        Require(table.TryInitialize(owners, 2, frames, 2, storage, 3), "initialize two thread slots");
        Require(table.TryAttach(10, out ulong a), "attach first");
        Require(!table.TryAttach(10, out _) && !table.TryAttach(0, out _), "invalid or duplicate owner");
        Require(table.TryAttach(20, out ulong b) && !table.TryAttach(30, out _), "attach limit");
        Require(table.TryPushFrame(a, 2, out ulong fa), "push parent");
        Require(table.TryPushFrame(a, 1, out ulong nested), "push child");
        Require(table.TryPushFrame(b, 1, out ulong fb), "second thread frame");
        Require(!table.TryPushFrame(a, 1, out _) && !table.TryPopFrame(a, fa) && !table.TryDetach(a),
            "capacity and LIFO and active-frame detach protections");
        Require(table.TrySetRoot(a, fa, 1, 101) && table.TrySetRoot(a, nested, 0, 102) &&
            table.TrySetRoot(b, fb, 0, 201) && !table.TrySetRoot(b, fa, 0, 999), "independent frame slots");
        scratch[0] = 999;
        Require(table.TrySetParked(a, true) && !table.TrySnapshot(scratch, 6, out _) && scratch[0] == 999,
            "no partial snapshot while any thread runs");
        Require(table.TrySetParked(b, true) && !table.TrySetRoot(a, fa, 0, 55) && !table.TryPopFrame(a, nested),
            "parked mutation blocked");
        Require(!table.TrySnapshot(scratch, 3, out _) && scratch[0] == 999, "short snapshot atomic");
        Require(!table.TrySnapshot(storage, 6, out _), "scratch cannot alias root slots");
        Require(table.TrySnapshot(scratch, 6, out int count) && count == 4 && scratch[0] == 0 &&
            scratch[1] == 101 && scratch[2] == 102 && scratch[3] == 201, "ordered multi-thread snapshot");
        Require(table.TrySetParked(a, false) && table.TryPopFrame(a, nested) && storage[2] == 0 &&
            !table.TryGetRoot(a, nested, 0, out _), "popped frame wiped and token invalid");
        Require(table.TryPushFrame(a, 1, out ulong reused) && reused != nested &&
            table.TryGetRoot(a, reused, 0, out nint value) && value == 0, "frame reuse starts empty");
        Require(table.TryPopFrame(a, reused) && table.TryPopFrame(a, fa) && table.TryDetach(a), "detach empty thread");
        Require(table.TryAttach(10, out ulong newA) && newA != a && !table.TryPushFrame(a, 1, out _), "stale thread rejected");
        Require(table.TryDetach(newA) && table.TrySetParked(b, false) && table.TryPopFrame(b, fb) &&
            table.TryDetach(b) && table.Attached == 0, "retire all thread state");
    }

    private struct Invoker : IRuntimeApplicationInvoker
    {
        public ApplicationObjectHeap* Heap;
        public RuntimeStaticRootTable* Statics;
        public RuntimeThreadRootTable* Threads;
        public RuntimeHandleTable* Handles;
        public nint* ThreadScratch;
        public nint* CollectionScratch;
        public int Calls;

        public long InvokeInitializer(in RuntimeInitializer initializer)
        {
            Require(Statics->Count == 3 && Heap->GetStatistics().LiveObjects >= 6,
                "real static bases bound before calling an initializer");
            Calls++;
            return 0;
        }

        public int RunApplication()
        {
            Require(Calls == 4, "all four initializers ran before entry");
            Require(RuntimeApplicationCollector.TryCollect(ref *Heap, ref *Handles, in *Statics, in *Threads,
                ThreadScratch, 3, CollectionScratch, 6) && Heap->GetStatistics().LiveObjects == 6,
                "static/thread/strong roots preserved, dead object swept during application");
            Require(ThreadScratch[0] == 0 && ThreadScratch[1] == 0 && CollectionScratch[0] == 0 &&
                CollectionScratch[4] == 0, "combined snapshots wiped");
            return 42;
        }
    }

    // Called with the existing exact module/section fixture in both pointer encodings.
    internal static void Integration(in RuntimeModuleRegistry registry, bool relative, byte* image)
    {
        RuntimeImageMap map = registry.Image;
        nuint staticMt = (nuint)(image + 400);
        nuint classMt = (nuint)(image + 448);
        WriteType(staticMt, 0, 24);
        WriteType(classMt, ClassFlags, 24);
        nuint originalFirst = *(nuint*)(image + 512);
        nuint originalSecond = *(nuint*)(image + 528);
        nuint originalThird = *(nuint*)(image + 544);

        byte* raw = stackalloc byte[528];
        byte* arena = (byte*)(((nuint)raw + 15) & ~(nuint)15);
        RuntimeHeapRecord* heapRecords = stackalloc RuntimeHeapRecord[12];
        RuntimeStaticRootSlot* staticSlots = stackalloc RuntimeStaticRootSlot[3];
        RuntimeThreadRootRecord* threadSlots = stackalloc RuntimeThreadRootRecord[2];
        RuntimeRootFrameRecord* frames = stackalloc RuntimeRootFrameRecord[2];
        nint* threadRoots = stackalloc nint[4];
        RuntimeHandleSlot* handleSlots = stackalloc RuntimeHandleSlot[1];
        RuntimeInitializer* initializers = stackalloc RuntimeInitializer[4];
        RuntimeStaticBinding* bindings = stackalloc RuntimeStaticBinding[2];
        bindings[0] = default;
        bindings[1] = default;
        RuntimeStaticBindingRecord* bindingRecords = stackalloc RuntimeStaticBindingRecord[4];
        nint* snapshot = stackalloc nint[3];
        nint* combined = stackalloc nint[6];
        RuntimeStaticRootTable statics = default;
        RuntimeThreadRootTable threads = default;
        ApplicationObjectHeap heap = default;
        RuntimeHandleTable handles = default;
        Require(heap.TryInitialize(arena, 512, heapRecords, 12) && statics.TryInitialize(in registry, staticSlots, 3) &&
            threads.TryInitialize(threadSlots, 2, frames, 1, threadRoots, 2) && handles.TryInitialize(handleSlots, 1),
            "initialize all application-owned tables");
        Require(RuntimeMethodTableReader.TryAllocate(in map, classMt, 0, ref heap, out nint a), "allocate first thread object");
        Require(RuntimeMethodTableReader.TryAllocate(in map, classMt, 0, ref heap, out nint b), "allocate second thread object");
        Require(RuntimeMethodTableReader.TryAllocate(in map, classMt, 0, ref heap, out nint c), "allocate handle object");
        Require(RuntimeMethodTableReader.TryAllocate(in map, classMt, 0, ref heap, out _), "allocate unreachable object");
        Require(handles.TryAllocate(RuntimeHandleKind.Strong, c, 0, out ulong handle), "root strong handle");
        Require(threads.TryAttach(1, out ulong t1), "thread 1");
        Require(threads.TryAttach(2, out ulong t2), "thread 2");
        Require(threads.TryPushFrame(t1, 1, out ulong f1), "frame 1");
        Require(threads.TryPushFrame(t2, 1, out ulong f2), "frame 2");
        Require(threads.TrySetRoot(t1, f1, 0, a) && threads.TrySetRoot(t2, f2, 0, b), "publish thread roots");
        Require(!RuntimeApplicationCollector.TryCollect(ref heap, ref handles, in statics, in threads, snapshot, 3, combined, 6),
            "running threads refuse collection");
        Require(threads.TrySetParked(t1, true) && threads.TrySetParked(t2, true), "park both mutators");
        Require(!RuntimeApplicationCollector.TryCollect(ref heap, ref handles, in statics, in threads, combined, 3, combined, 6) &&
            heap.GetStatistics().LiveObjects == 4, "overlapping snapshots refuse collection");
        RuntimeInitializerPlan plan = default;
        Require(plan.TryPrepare(in registry, relative, initializers, 4), "prepare real startup plan");
        Invoker invoker = new()
        {
            Heap = &heap,
            Statics = &statics,
            Threads = &threads,
            Handles = &handles,
            ThreadScratch = snapshot,
            CollectionScratch = combined
        };
        Require(RuntimeStaticModuleStartup.Run(in registry, ref plan, !relative, &heap, &statics, bindings, 2, bindingRecords, 2,
            ref invoker, out _) == 125 && invoker.Calls == 0, "mode mismatch refuses startup without consuming plan");
        Require(RuntimeStaticModuleStartup.Run(in registry, ref plan, relative, &heap, &statics, bindings, 2, bindingRecords, 2,
            ref invoker, out RuntimeModuleFailure failure) == 42 && failure.Phase == RuntimeModuleFailurePhase.None &&
            statics.Count == 0 && invoker.Calls == 4 && !bindings[0].IsActive && !bindings[1].IsActive,
            "successful startup, collection and reverse teardown");
        Require(*(nuint*)(image + 512) == originalFirst && *(nuint*)(image + 528) == originalSecond &&
            *(nuint*)(image + 544) == originalThird, "compiler cell words restored on exit");
        Require(RuntimeApplicationCollector.TryCollect(ref heap, ref handles, in statics, in threads, snapshot, 3, combined, 6) &&
            heap.GetStatistics().LiveObjects == 3, "retired static objects reclaimed, other roots survive");

        // Invalid reference in an explicit root fails without reclaiming anything.
        Require(threads.TrySetParked(t1, false) && threads.TrySetRoot(t1, f1, 0, a + 8) && threads.TrySetParked(t1, true),
            "install invalid interior root");
        Require(!RuntimeApplicationCollector.TryCollect(ref heap, ref handles, in statics, in threads, snapshot, 3, combined, 6) &&
            heap.GetStatistics().LiveObjects == 3 && snapshot[0] == 0 && combined[0] == 0, "invalid root refused, scratch cleared");
        Require(threads.TrySetParked(t1, false) && threads.TryPopFrame(t1, f1) && threads.TryDetach(t1) &&
            threads.TrySetParked(t2, false) && threads.TryPopFrame(t2, f2) && threads.TryDetach(t2) && handles.TryFree(handle),
            "drop remaining roots");
        Require(RuntimeApplicationCollector.TryCollect(ref heap, ref handles, in statics, in threads, snapshot, 3, combined, 6) &&
            heap.GetStatistics().LiveObjects == 0, "all objects reclaimed");

        // A later module fails after the first was actually bound, not just a mock callback.
        byte* cell = image + 528;
        if (relative)
        {
            *(int*)cell = checked((int)((byte*)classMt - cell)) | 1;
        }
        else
        {
            *(nuint*)cell = classMt | 1u;
        }
        plan = default;
        invoker.Calls = 0;
        Require(plan.TryPrepare(in registry, relative, initializers, 4), "prepare failure plan");
        Require(RuntimeStaticModuleStartup.Run(in registry, ref plan, relative, &heap, &statics, bindings, 2, bindingRecords, 2,
            ref invoker, out failure) == 125 && failure.Phase == RuntimeModuleFailurePhase.Bind && failure.ModuleIndex == 1 &&
            statics.Count == 0 && invoker.Calls == 0 && !bindings[0].IsActive && *(nuint*)(image + 512) == originalFirst &&
            *(nuint*)(image + 544) == originalThird, "later real binding failure unwinds first module");
        *(nuint*)cell = originalSecond;
        Require(RuntimeApplicationCollector.TryCollect(ref heap, ref handles, in statics, in threads, snapshot, 3, combined, 6) &&
            heap.GetStatistics().LiveObjects == 0, "rollback leaves no rooted allocations");
        heap.Release();
    }

    internal static void Run()
    {
        Metadata();
        Frames();
        Console.WriteLine("NativeAOT metadata, application startup and multi-thread root tests passed.");
    }
}
