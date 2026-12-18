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

    internal static void Run()
    {
        Descriptors();
        Console.WriteLine("Shared GC descriptor and mark-word tests passed.");
    }
}
