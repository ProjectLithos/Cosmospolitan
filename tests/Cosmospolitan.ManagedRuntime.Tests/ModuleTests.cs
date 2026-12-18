// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using Cosmospolitan.Runtime.Shared;

internal static unsafe class ModuleTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Module runtime: " + message);
        }
    }

    private static void WritePointer(byte* slot, nuint target, bool relative)
    {
        if (relative)
        {
            *(int*)slot = checked((int)((byte*)target - slot));
        }
        else
        {
            *(nuint*)slot = target;
        }
    }

    private static RuntimeModuleSectionRow Row(int id, byte* start, uint bytes)
    {
        return new RuntimeModuleSectionRow
        {
            SectionId = id,
            Flags = RuntimeModuleLayout.HasEndPointer,
            Start = (nuint)start,
            End = (nuint)(start + bytes)
        };
    }

    // Construct the exact 64-bit, little-endian NativeAOT header/row format.
    // The RX region contains synthetic addresses only; no test calls machine code.
    private static void BuildModule(byte* image, int module, bool relative)
    {
        uint width = relative ? 4u : 8u;
        RuntimeModuleHeader* header = (RuntimeModuleHeader*)(image + module * 128);
        *header = new RuntimeModuleHeader
        {
            Signature = RuntimeModuleLayout.Signature,
            MajorVersion = RuntimeModuleLayout.MajorVersion,
            MinorVersion = RuntimeModuleLayout.MinorVersion,
            SectionCount = (ushort)(module == 0 ? 4 : 3),
            EntrySize = RuntimeModuleLayout.EntryBytes,
            EntryType = RuntimeModuleLayout.EntryType
        };
        RuntimeModuleSectionRow* rows = (RuntimeModuleSectionRow*)(header + 1);
        byte* statics = image + 288 + module * 16;
        byte* eager = image + 320 + module * 8;
        byte* initializers = image + 352 + module * 8;
        byte* cell = image + 512 + module * 16;
        rows[0] = Row(RuntimeModuleLayout.GCStaticRegion, statics, module == 0 ? 2u * width : width);
        rows[1] = Row(RuntimeModuleLayout.EagerCctor, eager, width);
        rows[2] = Row(RuntimeModuleLayout.ModuleInitializerList, initializers, width);
        if (module == 0)
        {
            rows[3] = new RuntimeModuleSectionRow { SectionId = 300, Start = (nuint)(image + 384) };
        }
        WritePointer(statics, (nuint)cell, relative);
        WritePointer(eager, (nuint)(image + 768 + module * 16), relative);
        WritePointer(initializers, (nuint)(image + 800 + module * 16), relative);
        WritePointer(cell, (nuint)(image + 400) | (module == 0 ? 3u : 1u), relative);
        if (module == 0)
        {
            WritePointer(cell + width, (nuint)(image + 384), relative);
            WritePointer(statics + width, (nuint)(image + 544), relative);
            WritePointer(image + 544, (nuint)(image + 400) | 1u, relative);
        }
    }

    private struct ModuleHost : IRuntimeModuleHost
    {
        public int* Events;
        public int Count;
        public int Bound;
        public int FailEvent;

        private long Record(int code)
        {
            Events[Count++] = code;
            return FailEvent == code ? -7 : 0;
        }

        public long BindModule(int moduleIndex, nuint header)
        {
            Require(header != 0 && Bound == moduleIndex, "binding order");
            long status = Record(10 + moduleIndex);
            if (status == 0)
            {
                Bound++;
            }
            return status;
        }

        public long InvokeInitializer(in RuntimeInitializer initializer)
        {
            Require(Bound == 2 && initializer.Address != 0, "all bindings visible before initialization");
            return Record((initializer.Phase == RuntimeInitializerPhase.Eager ? 20 : 30) + initializer.ModuleIndex);
        }

        public int RunApplication()
        {
            Require(Bound == 2, "bindings retained during application");
            Record(40);
            return 42;
        }

        public void UnbindModule(int moduleIndex)
        {
            Require(Bound == moduleIndex + 1, "reverse unbind order");
            Bound--;
            Record(50 + moduleIndex);
        }
    }

    private static void CheckPlan(in RuntimeModuleRegistry registry, bool relative, byte* image)
    {
        RuntimeInitializer* entries = stackalloc RuntimeInitializer[4];
        for (int i = 0; i < 4; i++)
        {
            entries[i] = new RuntimeInitializer(-1, RuntimeInitializerPhase.Eager, 1);
        }
        RuntimeInitializerPlan plan = default;
        Require(!plan.TryPrepare(in registry, relative, entries, 3) && entries[0].ModuleIndex == -1,
            "insufficient plan capacity leaves storage unchanged");
        WritePointer(image + 360, (nuint)(image + 512), relative);
        Require(!plan.TryPrepare(in registry, relative, entries, 4) && entries[0].ModuleIndex == -1,
            "late nonexecutable initializer refuses entire plan");
        WritePointer(image + 360, (nuint)(image + 816), relative);

        Require(plan.TryPrepare(in registry, relative, entries, 4) && plan.Count == 4, "prepare four initializers");
        Require(plan.TryGet(0, out RuntimeInitializer first) && first.ModuleIndex == 0 &&
            first.Phase == RuntimeInitializerPhase.Eager && first.Address == (nuint)(image + 768), "first eager");
        Require(plan.TryGet(1, out RuntimeInitializer second) && second.ModuleIndex == 1 &&
            second.Phase == RuntimeInitializerPhase.Eager && second.Address == (nuint)(image + 784), "second eager");
        Require(plan.TryGet(2, out RuntimeInitializer third) && third.ModuleIndex == 0 &&
            third.Phase == RuntimeInitializerPhase.Module && third.Address == (nuint)(image + 800), "first module init");
        Require(plan.TryGet(3, out RuntimeInitializer fourth) && fourth.ModuleIndex == 1 &&
            fourth.Phase == RuntimeInitializerPhase.Module && fourth.Address == (nuint)(image + 816), "second module init");

        int* events = stackalloc int[16];
        ModuleHost host = new() { Events = events };
        RuntimeInitializer preserved = entries[3];
        entries[3] = entries[0]; // valid executable address but not the actual fourth entry.
        Require(RuntimeModuleStartup.Run(in registry, ref plan, ref host, out RuntimeModuleFailure failure) == 125 &&
            failure.Phase == RuntimeModuleFailurePhase.Plan && host.Count == 0, "tampered plan refused before binding");
        entries[3] = preserved;
        Require(RuntimeModuleStartup.Run(in registry, ref plan, ref host, out failure) == 42 &&
            failure.Phase == RuntimeModuleFailurePhase.None && host.Bound == 0 && host.Count == 9, "successful module lifecycle");
        int* expected = stackalloc int[9] { 10, 11, 20, 21, 30, 31, 40, 51, 50 };
        for (int i = 0; i < 9; i++)
        {
            Require(events[i] == expected[i], "bind/eager/module/application/unbind order");
        }
        Require(RuntimeModuleStartup.Run(in registry, ref plan, ref host, out failure) == 125 &&
            failure.Phase == RuntimeModuleFailurePhase.Plan && host.Count == 9, "plan is one shot");

        plan = default;
        Require(plan.TryPrepare(in registry, relative, entries, 4), "new plan binding failure");
        host = new ModuleHost { Events = events, FailEvent = 11 };
        Require(RuntimeModuleStartup.Run(in registry, ref plan, ref host, out failure) == 125 &&
            failure.Phase == RuntimeModuleFailurePhase.Bind && failure.ModuleIndex == 1 && failure.Status == -7 &&
            host.Bound == 0 && host.Count == 3 && events[2] == 50, "bind failure unwinds only successful bindings");

        plan = default;
        Require(plan.TryPrepare(in registry, relative, entries, 4), "new plan initializer failure");
        host = new ModuleHost { Events = events, FailEvent = 21 };
        Require(RuntimeModuleStartup.Run(in registry, ref plan, ref host, out failure) == 125 &&
            failure.Phase == RuntimeModuleFailurePhase.Eager && failure.ModuleIndex == 1 && failure.InitializerIndex == 1 &&
            host.Bound == 0 && host.Count == 6 && events[4] == 51 && events[5] == 50,
            "late eager failure unwinds all bindings and skips remaining phases");

        plan = default;
        Require(plan.TryPrepare(in registry, relative, entries, 4), "new plan module initializer failure");
        host = new ModuleHost { Events = events, FailEvent = 31 };
        Require(RuntimeModuleStartup.Run(in registry, ref plan, ref host, out failure) == 125 &&
            failure.Phase == RuntimeModuleFailurePhase.Module && failure.ModuleIndex == 1 &&
            failure.InitializerIndex == 3 && host.Bound == 0 && host.Count == 8 &&
            events[6] == 51 && events[7] == 50, "module initializer failure prevents application entry");
    }

    private struct FixedTypeProvider : IRuntimeStaticTypeProvider
    {
        public nuint MethodTable;
        public uint BaseSize;
        public uint DescriptorBytes;

        public readonly bool TryGetLayout(nuint methodTable, out RuntimeTypeLayout layout)
        {
            layout = new RuntimeTypeLayout(MethodTable, BaseSize, 0, false, DescriptorBytes);
            return methodTable == MethodTable;
        }
    }

    private static void BindStatics(in RuntimeModuleRegistry registry, bool relative, byte* image)
    {
        byte* raw = stackalloc byte[272];
        byte* arena = (byte*)(((nuint)raw + 15) & ~(nuint)15);
        RuntimeHeapRecord* heapRecords = stackalloc RuntimeHeapRecord[4];
        RuntimeStaticRootSlot* rootSlots = stackalloc RuntimeStaticRootSlot[3];
        RuntimeStaticBindingRecord* staged = stackalloc RuntimeStaticBindingRecord[3];
        nint* scratch = stackalloc nint[3];
        ApplicationObjectHeap heap = default;
        RuntimeStaticRootTable roots = default;
        RuntimeHandleTable handles = default;
        RuntimeStaticBinding first = default;
        RuntimeStaticBinding second = default;
        FixedTypeProvider provider = new() { MethodTable = (nuint)(image + 400), BaseSize = 24 };
        nuint firstWord = *(nuint*)(image + 512);
        nuint secondWord = *(nuint*)(image + 528);
        nuint thirdWord = *(nuint*)(image + 544);
        Require(roots.TryInitialize(in registry, rootSlots, 3), "binding root table");
        Require(heap.TryInitialize(arena, 256, heapRecords, 1), "one-slot heap to force partial allocation failure");
        Require(!first.TryBind(in registry, 0, relative, ref heap, ref roots, ref provider, staged, 2) &&
            !first.IsActive && roots.Count == 0 && heap.GetStatistics().LiveObjects == 0 &&
            *(nuint*)(image + 512) == firstWord && *(nuint*)(image + 544) == thirdWord,
            "second allocation failure rolls back first and leaves compiler cells unmodified");
        heap.Release();
        Require(heap.TryInitialize(arena, 256, heapRecords, 4), "restore full heap");

        Require(!first.TryBind(in registry, 0, relative, ref heap, ref roots, ref provider,
            (RuntimeStaticBindingRecord*)arena, 2), "staging cannot alias the heap");
        provider.BaseSize = 12;
        Require(!first.TryBind(in registry, 0, relative, ref heap, ref roots, ref provider, staged, 2) &&
            roots.Count == 0 && heap.GetStatistics().LiveObjects == 0, "invalid static layout refused");
        provider.BaseSize = 24;
        WritePointer(image + 512 + (relative ? 4 : 8), (nuint)(image + 510), relative);
        Require(!first.TryBind(in registry, 0, relative, ref heap, ref roots, ref provider, staged, 2) &&
            heap.GetStatistics().LiveObjects == 0, "complete preinitialized payload must be within mapping");
        WritePointer(image + 512 + (relative ? 4 : 8), (nuint)(image + 384), relative);
        // Use a true one-reference GCDesc with non-null preinitialized data; this early
        // application heap deliberately refuses frozen/external initial reference values.
        nint* referenceMethodTable = (nint*)(image + 448);
        referenceMethodTable[-1] = 1;
        referenceMethodTable[-2] = 8;
        referenceMethodTable[-3] = -16;
        WritePointer(image + 512, (nuint)referenceMethodTable | 3u, relative);
        WritePointer(image + 544, (nuint)referenceMethodTable | 1u, relative);
        provider.MethodTable = (nuint)referenceMethodTable;
        provider.DescriptorBytes = 24;
        for (int i = 0; i < 8; i++)
        {
            image[384 + i] = (byte)(0x70 + i);
        }
        Require(!first.TryBind(in registry, 0, relative, ref heap, ref roots, ref provider, staged, 2) &&
            roots.Count == 0 && heap.GetStatistics().LiveObjects == 0, "unsupported non-null initial GC reference rolls back");
        *(nuint*)(image + 512) = firstWord;
        *(nuint*)(image + 544) = thirdWord;
        provider.MethodTable = (nuint)(image + 400);
        provider.DescriptorBytes = 0;

        Require(first.TryBind(in registry, 0, relative, ref heap, ref roots, ref provider, staged, 2) &&
            first.IsActive && first.Count == 2 && roots.Count == 2 && heap.GetStatistics().LiveObjects == 2,
            "publish entire first module");
        nint a = *(nint*)(image + 512);
        nint b = *(nint*)(image + 544);
        Require(a != 0 && b != 0 && a != b && *(nuint*)a == provider.MethodTable, "published static object pointers");
        for (int i = 0; i < 8; i++)
        {
            Require(((byte*)a)[8 + i] == image[384 + i] && ((byte*)b)[8 + i] == 0,
                "copy exact primitive preinit payload and keep other base zeroed");
        }
        Require(!first.TryBind(in registry, 0, relative, ref heap, ref roots, ref provider, staged, 2),
            "duplicate bind prevented");
        Require(second.TryBind(in registry, 1, relative, ref heap, ref roots, ref provider, staged + 2, 1) &&
            roots.Count == 3, "publish second module");
        Require(roots.TryCollect(ref heap, ref handles, null, 0, scratch, 3) && heap.GetStatistics().LiveObjects == 3,
            "all module static bases rooted in collector");
        Require(first.TryUnbind(in registry, ref roots) && roots.Count == 1 && *(nuint*)(image + 512) == firstWord &&
            *(nuint*)(image + 544) == thirdWord, "retire first module and restore compiler words");
        Require(roots.TryCollect(ref heap, ref handles, null, 0, scratch, 3) && heap.GetStatistics().LiveObjects == 1,
            "retired static bases reclaimed, second still rooted");
        Require(second.TryUnbind(in registry, ref roots) && roots.Count == 0 && *(nuint*)(image + 528) == secondWord,
            "retire second module");
        Require(roots.TryCollect(ref heap, ref handles, null, 0, null, 0) && heap.GetStatistics().LiveObjects == 0,
            "all static bases reclaimed");
        heap.Release();
    }

    private static void Roots(in RuntimeModuleRegistry registry, bool relative, byte* image)
    {
        Require(RuntimeModuleStatics.TryGetCount(in registry, 0, relative, out int count) && count == 2,
            "static count");
        Require(RuntimeModuleStatics.TryDescribeUninitialized(in registry, 0, 0, relative, out RuntimeStaticDescriptor descriptor) &&
            descriptor.Cell == (nuint)(image + 512) && descriptor.MethodTable == (nuint)(image + 400) &&
            descriptor.PreinitializedData == (nuint)(image + 384), "tagged static cell with preinit data");
        Require(RuntimeModuleStatics.TryDescribeUninitialized(in registry, 1, 0, relative, out RuntimeStaticDescriptor second) &&
            second.Cell == (nuint)(image + 528) && second.MethodTable == descriptor.MethodTable &&
            second.PreinitializedData == 0, "tagged static cell without preinit");
        WritePointer(image + 512, (nuint)(image + 400), relative);
        Require(!RuntimeModuleStatics.TryDescribeUninitialized(in registry, 0, 0, relative, out _),
            "missing uninitialized tag");
        WritePointer(image + 512, (nuint)(image + 400) | 3u, relative);
        WritePointer(image + 512 + (relative ? 4 : 8), (nuint)(image + 2048), relative);
        Require(!RuntimeModuleStatics.TryDescribeUninitialized(in registry, 0, 0, relative, out _),
            "preinit pointer outside image");
        WritePointer(image + 512 + (relative ? 4 : 8), (nuint)(image + 384), relative);

        byte* raw = stackalloc byte[272];
        byte* arena = (byte*)(((nuint)raw + 15) & ~(nuint)15);
        RuntimeHeapRecord* records = stackalloc RuntimeHeapRecord[4];
        RuntimeStaticRootSlot* cells = stackalloc RuntimeStaticRootSlot[2];
        nint* scratch = stackalloc nint[3];
        nint* explicitRoot = stackalloc nint[1];
        ApplicationObjectHeap heap = default;
        RuntimeHandleTable handles = default;
        RuntimeStaticRootTable roots = default;
        Require(heap.TryInitialize(arena, 256, records, 4) && roots.TryInitialize(in registry, cells, 2),
            "heap and root table initialized");
        RuntimeTypeLayout leaf = new(descriptor.MethodTable, 24, 0, false, 0);
        Require(heap.TryAllocate(in leaf, 0, out nint a), "allocate first static base");
        Require(heap.TryAllocate(in leaf, 0, out nint b), "allocate second static base");
        Require(heap.TryAllocate(in leaf, 0, out nint discarded), "allocate unrooted object");
        // Model the future compiler adapter: publish real heap pointers into the writable cells.
        *(nint*)descriptor.Cell = a;
        *(nint*)second.Cell = b;
        Require(roots.TryRegister(0, 0, relative) && !roots.TryRegister(0, 0, relative) &&
            roots.TryRegister(1, 0, relative), "own actual compiler cells and reject duplicate");
        Require(!roots.TryCollect(ref heap, ref handles, null, 0, scratch, 1) &&
            heap.GetStatistics().LiveObjects == 3, "insufficient scratch no reclamation");
        Require(roots.TryCollect(ref heap, ref handles, null, 0, scratch, 3) &&
            heap.GetStatistics().LiveObjects == 2 && *(nuint*)discarded == 0 && scratch[0] == 0 && scratch[1] == 0,
            "statics are roots, dead object reclaimed, scratch wiped");

        Require(heap.TryAllocate(in leaf, 0, out nint replacement), "replacement static object");
        *(nint*)descriptor.Cell = replacement;
        *(nint*)second.Cell = 0;
        explicitRoot[0] = a;
        Require(roots.TryCollect(ref heap, ref handles, explicitRoot, 1, scratch, 3) &&
            heap.GetStatistics().LiveObjects == 2 && *(nuint*)b == 0 && *(nuint*)replacement != 0,
            "reread changed static cells and combine explicit roots");

        *(nint*)descriptor.Cell = replacement + 8;
        Require(!roots.TryCollect(ref heap, ref handles, explicitRoot, 1, scratch, 3) &&
            heap.GetStatistics().LiveObjects == 2 && scratch[0] == 0 && scratch[2] == 0,
            "interior static reference aborts and scratch wiped");
        *(nint*)descriptor.Cell = replacement;
        Require(!roots.TryCollect(ref heap, ref handles, explicitRoot, 1, (nint*)descriptor.Cell, 3),
            "scratch cannot overwrite image");
        Require(!roots.TryCollect(ref heap, ref handles, explicitRoot, 1, (nint*)arena, 3),
            "scratch cannot overwrite heap");
        Require(roots.RemoveModule(0) == 1 && roots.RemoveModule(1) == 1 && roots.Count == 0,
            "unregister module roots");
        *(nint*)descriptor.Cell = 0;
        Require(roots.TryCollect(ref heap, ref handles, null, 0, null, 0) &&
            heap.GetStatistics().LiveObjects == 0, "all roots retired and heap reclaimed");
        heap.Release();
    }

    private static void Fixture(bool relative)
    {
        byte* raw = stackalloc byte[1040];
        byte* image = (byte*)(((nuint)raw + 15) & ~(nuint)15);
        for (int i = 0; i < 1024; i++)
        {
            image[i] = 0;
        }
        RuntimeImageRange* ranges = stackalloc RuntimeImageRange[3];
        ranges[0] = new RuntimeImageRange((nuint)image, 512, RuntimeImageAccess.Read);
        ranges[1] = new RuntimeImageRange((nuint)(image + 512), 256, RuntimeImageAccess.Read | RuntimeImageAccess.Write);
        ranges[2] = new RuntimeImageRange((nuint)(image + 768), 256, RuntimeImageAccess.Read | RuntimeImageAccess.Execute);
        RuntimeImageRange saved = ranges[2];
        ranges[2] = new RuntimeImageRange(saved.Start, saved.Bytes, saved.Access | RuntimeImageAccess.Write);
        Require(!RuntimeImageMap.TryCreate(ranges, 3, out RuntimeImageMap map), "reject W+X ranges");
        ranges[2] = new RuntimeImageRange((nuint)(image + 760), 256, saved.Access);
        Require(!RuntimeImageMap.TryCreate(ranges, 3, out map), "overlap refusal");
        ranges[2] = saved;
        Require(RuntimeImageMap.TryCreate(ranges, 3, out map), "valid separated mappings");
        Require(!map.Contains((nuint)(image + 511), 2, RuntimeImageAccess.Read) &&
            !map.Contains((nuint)image, 1, RuntimeImageAccess.Execute), "cross-range and wrong permission refusal");

        BuildModule(image, 0, relative);
        BuildModule(image, 1, relative);
        nuint* headers = (nuint*)(image + 256);
        headers[0] = 0;
        headers[1] = (nuint)image;
        headers[2] = (nuint)(image + 128);
        headers[3] = 0;
        RuntimeModuleRecord* records = stackalloc RuntimeModuleRecord[2];
        records[0].Header = 0x1234;
        RuntimeModuleRegistry registry = default;
        Require(!registry.TryLoad(in map, headers, 4, records, 1) && records[0].Header == 0x1234,
            "registry capacity refusal is atomic");
        nuint header2 = headers[2];
        headers[2] = headers[1];
        Require(!registry.TryLoad(in map, headers, 4, records, 2) && records[0].Header == 0x1234,
            "duplicate header rejected atomically");
        headers[2] = header2;
        RuntimeModuleHeader* second = (RuntimeModuleHeader*)header2;
        second->MajorVersion++;
        Require(!registry.TryLoad(in map, headers, 4, records, 2), "wrong RTR version");
        second->MajorVersion--;
        second->EntrySize = 16;
        Require(!registry.TryLoad(in map, headers, 4, records, 2), "wrong row size");
        second->EntrySize = RuntimeModuleLayout.EntryBytes;
        RuntimeModuleSectionRow* rows = (RuntimeModuleSectionRow*)(second + 1);
        rows[2].SectionId = rows[1].SectionId;
        Require(!registry.TryLoad(in map, headers, 4, records, 2), "duplicate section ID");
        rows[2].SectionId = RuntimeModuleLayout.ModuleInitializerList;
        nuint end = rows[2].End;
        rows[2].End = (nuint)(image + 2048);
        Require(!registry.TryLoad(in map, headers, 4, records, 2), "section outside mapped regions");
        rows[2].End = end;
        Require(!RuntimeModuleLayout.TryValidate(in map, (nuint)(image + 504), out _), "header crosses mapped span");
        Require(registry.TryLoad(in map, headers, 4, records, 2) && registry.Count == 2, "load two logical modules");
        Require(registry.TryGetHeader(0, out nuint h0) && h0 == (nuint)image &&
            registry.TryGetHeader(1, out nuint h1) && h1 == header2 && !registry.TryGetHeader(2, out _),
            "null padding skipped");
        Require(registry.TryGetSection(0, 300, out RuntimeModuleSection blob) &&
            !blob.HasExtent && blob.Bytes == 0 && blob.Address == (nuint)(image + 384), "unsized section preserved");
        Require(!registry.TryGetSection(0, 999, out _), "unknown section");
        Require(registry.TryGetSection(1, RuntimeModuleLayout.EagerCctor, out RuntimeModuleSection eager) &&
            RuntimeModuleLayout.FindSectionTrusted((void*)header2, 3, RuntimeModuleLayout.EagerCctor, out int length) ==
                (nint)eager.Address && length == (int)eager.Bytes, "trusted and bounded lookup agree");

        CheckPlan(in registry, relative, image);
        MetadataThreadTests.Integration(in registry, relative, image);
        BindStatics(in registry, relative, image);
        Roots(in registry, relative, image);
    }

    internal static void Run()
    {
        Require(RuntimeModuleLayout.TryAddRelative32(0x1000, -8, out nuint result) && result == 0xff8,
            "negative relative displacement");
        Require(RuntimeModuleLayout.TryAddRelative32(0x1000, 8, out result) && result == 0x1008,
            "positive relative displacement");
        Require(!RuntimeModuleLayout.TryAddRelative32(4, -4, out _) &&
            !RuntimeModuleLayout.TryAddRelative32(nuint.MaxValue, 1, out _) &&
            !RuntimeModuleLayout.TryAddRelative32(1, int.MinValue, out _), "relative pointer overflow/underflow");
        Fixture(false);
        Fixture(true);
        Console.WriteLine("Shared module layout, initializer lifecycle and static-root tests passed.");
    }
}
