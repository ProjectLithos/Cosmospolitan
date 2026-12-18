// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using Cosmospolitan.Runtime.Shared;

internal static unsafe class CollectorTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private struct Visitor : IRuntimeReferenceVisitor
    {
        public int Count;
        public nint First;
        public nint Second;
        public nint Third;
        public nint Fourth;

        public void Visit(nint reference)
        {
            switch (Count++)
            {
                case 0: First = reference; break;
                case 1: Second = reference; break;
                case 2: Third = reference; break;
                case 3: Fourth = reference; break;
            }
        }
    }

    private static void Descriptors()
    {
        nint* metadata = stackalloc nint[8];
        nint* mt = metadata + 7;
        nint* obj = stackalloc nint[10];
        for (int i = 0; i < 10; i++)
        {
            obj[i] = 100 + i;
        }

        // Fixed positive series: size = objectSize - 48 = 16, offset 16.
        mt[-1] = 1;
        mt[-2] = 16;
        mt[-3] = -48;
        Visitor visitor = default;
        Require(RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 24, 64, 0, ref visitor), "positive series");
        Require(visitor.Count == 2 && visitor.First == 102 && visitor.Second == 103, "positive offsets");
        Visitor trusted = default;
        RuntimeReferenceWalker.VisitTrusted(obj, (nuint)mt, 64, 0, ref trusted);
        Require(trusted.Count == visitor.Count && trusted.First == visitor.First && trusted.Second == visitor.Second,
            "kernel and bounded traversal agree");

        // Second series (backwards in the compiler descriptor).
        mt[-1] = 2;
        mt[-4] = 40;
        mt[-5] = -56;
        visitor = default;
        Require(RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 40, 64, 0, ref visitor) &&
            visitor.Count == 3 && visitor.Third == 105, "two positive series");
        visitor = default;
        Require(!RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 24, 64, 0, ref visitor) && visitor.Count == 0,
            "truncated series descriptor");
        mt[-4] = 64;
        Require(!RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 40, 64, 0, ref visitor) && visitor.Count == 0,
            "invalid last series does not partially visit");
        mt[-4] = 40;
        mt[-5] = nint.MaxValue;
        Require(!RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 40, 64, 0, ref visitor), "overflowing series size");

        // Negative series: two reference runs per item, each with one pointer.
        // Object payload is two 24-byte elements beginning at byte offset 16:
        // ref, skip 8 bytes, ref. Fields are read at 16, 32, 40, 56.
        mt[-1] = -2;
        mt[-2] = 16;
        uint* first = (uint*)(mt - 3);
        first[0] = 1;
        first[1] = 8;
        uint* second = (uint*)(mt - 4);
        second[0] = 1;
        second[1] = 0;
        visitor = default;
        Require(RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 32, 64, 2, ref visitor),
            "array of two reference-bearing value types");
        Require(visitor.Count == 4 && visitor.First == 102 && visitor.Second == 104 &&
            visitor.Third == 105 && visitor.Fourth == 107, "repeated series order");
        trusted = default;
        RuntimeReferenceWalker.VisitTrusted(obj, (nuint)mt, 64, 2, ref trusted);
        Require(trusted.Count == visitor.Count && trusted.Fourth == visitor.Fourth,
            "kernel and bounded repeated traversal agree");
        visitor = default;
        Require(RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 32, 24, 0, ref visitor) && visitor.Count == 0,
            "empty value-type array");
        Require(!RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 32, 56, 2, ref visitor) && visitor.Count == 0,
            "array series outside object");
        Require(!RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 24, 64, 2, ref visitor), "truncated value series");
        first[1] = 1;
        Require(!RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 32, 64, 2, ref visitor), "misaligned skip");
        first[1] = 8;
        mt[-1] = nint.MinValue;
        Require(!RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 32, 64, 2, ref visitor), "series count overflow");
        mt[-1] = 0;
        Require(RuntimeReferenceWalker.TryVisit(obj, (nuint)mt, 8, 64, 0, ref visitor) && visitor.Count == 0,
            "no series");
        Require(!RuntimeReferenceWalker.TryVisit(null, (nuint)mt, 8, 64, 0, ref visitor), "null object");

        Require(RuntimeObjectLayout.Mark(0x1000) == 0x1001 &&
            RuntimeObjectLayout.IsMarked(0x1001) && RuntimeObjectLayout.CleanMethodTable(0x1001) == 0x1000 &&
            !RuntimeObjectLayout.IsMarked(0x1000), "common mark word");
    }

    private static void Handles()
    {
        RuntimeHandleSlot* storage = stackalloc RuntimeHandleSlot[2];
        RuntimeHandleTable table = default;
        Require(table.TryInitialize(storage, 2), "initialize handles");
        Require(table.TryAllocate(RuntimeHandleKind.Strong, 1, 0, out ulong first), "strong");
        Require(table.TryAllocate(RuntimeHandleKind.Dependent, 2, 3, out ulong second), "dependent");
        Require(!table.TryAllocate(RuntimeHandleKind.Weak, 4, 0, out ulong full) && full == 0, "capacity");
        Require(table.TryGet(second, out nint primary, out nint secondary) && primary == 2 && secondary == 3, "targets");
        Require(!table.TrySet(first, 1, 9), "strong cannot carry secondary");
        Require(table.TryFree(first) && !table.TryFree(first) && !table.TrySet(first, 1, 0), "stale handle");
        Require(table.TryAllocate(RuntimeHandleKind.Weak, 5, 0, out ulong reused) && reused != first, "generation");
        Require(!table.TryGet(first, out primary, out secondary) && primary == 0 && secondary == 0, "stale token refused");
        Require(table.TryFree(reused), "release reused");
        Require(!table.TryAllocate(RuntimeHandleKind.Free, 0, 0, out _), "invalid kind");
        Require(!table.TryAllocate(RuntimeHandleKind.Dependent, 0, 7, out _), "secondary without primary");
        Require(table.TryFree(second), "release dependent");
    }

    private static void Heap()
    {
        byte* raw = stackalloc byte[1040];
        byte* arena = (byte*)(((nuint)raw + 15) & ~(nuint)15);
        RuntimeHeapRecord* records = stackalloc RuntimeHeapRecord[12];
        RuntimeHandleSlot* slots = stackalloc RuntimeHandleSlot[8];
        ApplicationObjectHeap heap = default;
        RuntimeHandleTable handles = default;
        Require(!heap.TryInitialize(arena, 1024, (RuntimeHeapRecord*)arena, 1), "reject overlapping arena and records");
        Require(heap.TryInitialize(arena, 1024, records, 12), "initialize heap");
        Require(handles.TryInitialize(slots, 8), "initialize heap handles");

        nint* metadata = stackalloc nint[4];
        nint* mt = metadata + 3;
        mt[-1] = 1;
        mt[-2] = 8;
        mt[-3] = -16; // fixed 24-byte object, one reference at offset 8.
        RuntimeTypeLayout node = new((nuint)mt, 24, 0, false, 24);
        RuntimeTypeLayout leaf = new(0x1000, 24, 0, false, 0);
        Require(heap.TryAllocate(node, 0, out nint a), "root object");
        Require(heap.TryAllocate(node, 0, out nint b), "reachable node");
        Require(heap.TryAllocate(node, 0, out nint c), "dead cycle 1");
        Require(heap.TryAllocate(node, 0, out nint d), "dead cycle 2");
        Require(heap.TryAllocate(leaf, 0, out nint e), "dependent secondary");
        Require(heap.TryAllocate(leaf, 0, out nint f), "transitive dependent secondary");
        Require(heap.TryAllocate(leaf, 0, out nint g), "pinned target");
        Require(a != b && ((nuint)a & 7) == 0 && *(nuint*)a == node.MethodTable, "object geometry");
        // Reference slots are the compiler-described pointer at offset eight.
        ((nint*)a)[1] = b;
        ((nint*)b)[1] = a;
        ((nint*)c)[1] = d;
        ((nint*)d)[1] = c;
        // Reverse order requires dependent-chain convergence.
        Require(handles.TryAllocate(RuntimeHandleKind.Dependent, e, f, out ulong chain), "dependent chain");
        Require(handles.TryAllocate(RuntimeHandleKind.Dependent, b, e, out ulong dependency), "dependent");
        Require(handles.TryAllocate(RuntimeHandleKind.Weak, c, 0, out ulong weak), "weak");
        Require(handles.TryAllocate(RuntimeHandleKind.Dependent, d, g, out ulong deadDependency), "dead dependent");
        Require(handles.TryAllocate(RuntimeHandleKind.Pinned, g, 0, out ulong pinned), "pinned");
        Require(handles.TryAllocate(RuntimeHandleKind.Strong, a, 0, out ulong strong), "strong root");
        RuntimeHeapStatistics before = heap.GetStatistics();
        Require(before.LiveObjects == 7 && before.UsedBytes == 224 && before.FreeBytes == 800, "initial statistics");

        // A non-start reference must abort and leave all allocations/handles alive.
        ((nint*)b)[1] = a + 8;
        Require(!heap.TryCollect(null, 0, ref handles), "interior reference rejected");
        Require(heap.GetStatistics().LiveObjects == 7 && *(nuint*)a == node.MethodTable &&
            handles.TryGet(weak, out nint primary, out _) && primary == c, "failed collection leaves state intact");
        ((nint*)b)[1] = a;
        Require(heap.TryCollect(null, 0, ref handles), "collect from handles");
        Require(heap.GetStatistics().LiveObjects == 5 && heap.GetStatistics().UsedBytes == 160, "dead cycle reclaimed");
        Require(handles.TryGet(weak, out primary, out _) && primary == 0, "weak target cleared, token remains");
        Require(handles.TryGet(deadDependency, out primary, out nint secondary) && primary == 0 && secondary == 0,
            "dead dependent cleared");
        Require(handles.TryGet(chain, out primary, out secondary) && primary == e && secondary == f, "dependent fixed point");
        Require(*(nuint*)c == 0 && *(nuint*)d == 0, "reclaimed storage zeroed");

        Require(heap.TryAllocate(leaf, 0, out nint reused) && reused == c, "first-fit reclaimed storage reuse");
        nint* roots = stackalloc nint[1];
        roots[0] = reused;
        Require(heap.TryCollect(roots, 1, ref handles) && heap.GetStatistics().LiveObjects == 6, "explicit root");
        Require(handles.TryFree(strong) && handles.TryFree(pinned), "remove strong pins");
        Require(heap.TryCollect(roots, 1, ref handles) && heap.GetStatistics().LiveObjects == 1, "only explicit root remains");
        Require(handles.TryGet(dependency, out primary, out secondary) && primary == 0 && secondary == 0, "dependent chain cleared");
        Require(heap.TryCollect(null, 0, ref handles) && heap.GetStatistics().LiveObjects == 0, "everything reclaimed");
        RuntimeTypeLayout array = new(0x1000, 24, 8, true, 0);
        Require(!heap.TryAllocate(array, uint.MaxValue, out nint bad) && bad == 0, "oversize array rejected");
        Require(heap.TryAllocate(array, 3, out nint arr) && *(int*)((byte*)arr + 8) == 3, "array header");
        *(int*)((byte*)arr + 8) = 4;
        Require(!heap.TryCollect(null, 0, ref handles) && heap.GetStatistics().LiveObjects == 1, "corrupt length aborts");
        *(int*)((byte*)arr + 8) = 3;
        Require(heap.TryCollect(null, 0, ref handles), "collect array after repair");

        nint* arrayMetadata = stackalloc nint[4];
        nint* arrayMt = arrayMetadata + 3;
        arrayMt[-1] = 1;
        arrayMt[-2] = 16;
        arrayMt[-3] = -24; // object size 40: two reference slots starting at offset 16.
        RuntimeTypeLayout referenceArray = new((nuint)arrayMt, 24, 8, true, 24);
        Require(heap.TryAllocate(referenceArray, 2, out arr), "reference array allocation");
        Require(heap.TryAllocate(leaf, 0, out nint item1), "first array element");
        Require(heap.TryAllocate(leaf, 0, out nint item2), "second array element");
        ((nint*)arr)[2] = item1;
        ((nint*)arr)[3] = item2;
        roots[0] = arr;
        Require(heap.TryCollect(roots, 1, ref handles) && heap.GetStatistics().LiveObjects == 3,
            "collector follows actual array descriptor");
        Require(heap.TryCollect(null, 0, ref handles) && heap.GetStatistics().LiveObjects == 0, "collect reference array");

        // Exhaust side table before arena; failure is transactional.
        for (int i = 0; i < 12; i++)
        {
            Require(heap.TryAllocate(leaf, 0, out _), "fill side table");
        }
        Require(!heap.TryAllocate(leaf, 0, out bad) && bad == 0 && heap.GetStatistics().LiveObjects == 12, "full table");
        Require(heap.TryCollect(null, 0, ref handles) && heap.GetStatistics().FreeBytes == 1024, "reuse entire heap");

        Require(handles.TryFree(chain) && handles.TryFree(dependency) && handles.TryFree(weak) &&
            handles.TryFree(deadDependency), "retire cleared handle slots");
        heap.Release();
        for (int i = 0; i < 1024; i++)
        {
            Require(arena[i] == 0, "release zeroes arena");
        }
        Require(!heap.TryAllocate(leaf, 0, out _), "released heap denies allocation");
    }

    private static void GraphSoak()
    {
        const int Nodes = 24;
        const int Rounds = 64;
        byte* raw = stackalloc byte[2064];
        byte* arena = (byte*)(((nuint)raw + 15) & ~(nuint)15);
        RuntimeHeapRecord* records = stackalloc RuntimeHeapRecord[Nodes];
        nint* objects = stackalloc nint[Nodes];
        int* edges = stackalloc int[Nodes];
        byte* expected = stackalloc byte[Nodes];
        nint* roots = stackalloc nint[4];
        nint* metadata = stackalloc nint[4];
        nint* mt = metadata + 3;
        mt[-1] = 1;
        mt[-2] = 8;
        mt[-3] = -16;
        RuntimeTypeLayout node = new((nuint)mt, 24, 0, false, 24);
        RuntimeHandleTable noHandles = default;
        Random random = new(0x43504249);
        for (int round = 0; round < Rounds; round++)
        {
            ApplicationObjectHeap heap = default;
            Require(heap.TryInitialize(arena, 2048, records, Nodes), "soak initialization");
            for (int i = 0; i < Nodes; i++)
            {
                Require(heap.TryAllocate(node, 0, out nint obj), "soak allocation");
                objects[i] = obj;
                edges[i] = random.Next(-1, Nodes);
                expected[i] = 0;
            }
            for (int i = 0; i < Nodes; i++)
            {
                ((nint*)objects[i])[1] = edges[i] < 0 ? 0 : objects[edges[i]];
            }
            for (int i = 0; i < 4; i++)
            {
                int root = random.Next(Nodes);
                roots[i] = objects[root];
                // Independent graph oracle: follow each single-successor chain until repeated.
                for (int cursor = root; cursor >= 0 && expected[cursor] == 0; cursor = edges[cursor])
                {
                    expected[cursor] = 1;
                }
            }
            Require(heap.TryCollect(roots, 4, ref noHandles), "soak collection");
            int live = 0;
            for (int i = 0; i < Nodes; i++)
            {
                if (expected[i] != 0)
                {
                    live++;
                }
                Require(*(nuint*)objects[i] == (expected[i] != 0 ? (nuint)mt : 0), "soak reachability oracle");
            }
            Require(heap.GetStatistics().LiveObjects == live, "soak live count");
            Require(heap.TryCollect(null, 0, ref noHandles) && heap.GetStatistics().FreeBytes == 2048,
                "soak all free");
            heap.Release();
        }
    }

    internal static void Run()
    {
        Descriptors();
        Handles();
        Heap();
        GraphSoak();
        Console.WriteLine("Shared GC descriptor, handle, and explicit-root heap tests passed.");
    }
}
