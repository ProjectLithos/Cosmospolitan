// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using Cosmospolitan.Runtime.Shared;

internal static unsafe class ModuleTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Shared module metadata: " + message);
        }
    }

    internal static void Run()
    {
        byte* storage = stackalloc byte[520];
        byte* image = (byte*)(((nuint)storage + 7u) & ~(nuint)7u);
        RuntimeImageRange* ranges = stackalloc RuntimeImageRange[2];
        ranges[0] = new RuntimeImageRange((nuint)image, 256, RuntimeImageAccess.Read | RuntimeImageAccess.Write);
        ranges[1] = new RuntimeImageRange((nuint)(image + 256), 256, RuntimeImageAccess.Read | RuntimeImageAccess.Execute);
        Require(RuntimeImageMap.TryCreate(ranges, 2, out RuntimeImageMap map), "valid mapped ranges");
        Require(!map.Contains((nuint)(image + 248), 16, RuntimeImageAccess.Read), "cross-range reads rejected");
        RuntimeModuleHeader* header = (RuntimeModuleHeader*)image;
        *header = new RuntimeModuleHeader
        {
            Signature = RuntimeModuleLayout.Signature,
            MajorVersion = RuntimeModuleLayout.MajorVersion,
            MinorVersion = RuntimeModuleLayout.MinorVersion,
            SectionCount = 2,
            EntrySize = RuntimeModuleLayout.EntryBytes,
            EntryType = RuntimeModuleLayout.EntryType
        };
        RuntimeModuleSectionRow* rows = (RuntimeModuleSectionRow*)(header + 1);
        rows[0] = new RuntimeModuleSectionRow
        {
            SectionId = RuntimeModuleLayout.GCStaticRegion,
            Flags = RuntimeModuleLayout.HasEndPointer,
            Start = (nuint)(image + 128),
            End = (nuint)(image + 144)
        };
        rows[1] = new RuntimeModuleSectionRow
        {
            SectionId = RuntimeModuleLayout.EagerCctor,
            Start = (nuint)(image + 160)
        };
        Require(RuntimeModuleLayout.TryValidate(in map, (nuint)header, out int count) && count == 2, "actual header and section row geometry");
        Require(RuntimeModuleLayout.TryFind(in map, (nuint)header, count, RuntimeModuleLayout.GCStaticRegion,
            out RuntimeModuleSection section) && section.Address == (nuint)(image + 128) && section.Bytes == 16 && section.HasExtent, "sized section");
        Require(RuntimeModuleLayout.FindSectionTrusted(header, count, RuntimeModuleLayout.GCStaticRegion, out int length) ==
            (nint)section.Address && length == 16, "existing kernel lookup agrees");
        Require(RuntimeModuleLayout.TryFind(in map, (nuint)header, count, RuntimeModuleLayout.EagerCctor,
            out section) && !section.HasExtent && section.Bytes == 0, "unsized section");
        Require(!RuntimeModuleLayout.TryFind(in map, (nuint)header, count, 999, out _), "unknown section");
        *(nuint*)(image + 128) = (nuint)(image + 256);
        Require(RuntimeModuleLayout.TryResolvePointer(in map, (nuint)(image + 128), false,
            RuntimeImageAccess.Execute, 1, out nuint target) && target == (nuint)(image + 256), "absolute pointer");
        *(int*)(image + 136) = 120;
        Require(RuntimeModuleLayout.TryResolvePointer(in map, (nuint)(image + 136), true,
            RuntimeImageAccess.Execute, 1, out target) && target == (nuint)(image + 256), "relative pointer");
        Require(RuntimeModuleLayout.ReadRelative32Trusted(image + 136) == image + 256, "kernel relative decoding agrees");
        Require(!RuntimeModuleLayout.TryResolvePointer(in map, (nuint)(image + 136), true,
            RuntimeImageAccess.Write, 1, out _), "target write protection");
        Require(!RuntimeModuleLayout.TryAddRelative32(1, -1, out _) &&
            !RuntimeModuleLayout.TryAddRelative32(nuint.MaxValue, 1, out _), "relative overflow");
        header->MajorVersion++;
        Require(!RuntimeModuleLayout.TryValidate(in map, (nuint)header, out _), "wrong version");
        header->MajorVersion--;
        rows[1].SectionId = rows[0].SectionId;
        Require(!RuntimeModuleLayout.TryValidate(in map, (nuint)header, out _), "duplicate section");
        rows[1].SectionId = RuntimeModuleLayout.EagerCctor;
        rows[0].End = (nuint)(image + 257);
        Require(!RuntimeModuleLayout.TryValidate(in map, (nuint)header, out _), "cross-range section");
        ranges[1] = new RuntimeImageRange((nuint)(image + 256), 256,
            RuntimeImageAccess.Read | RuntimeImageAccess.Write | RuntimeImageAccess.Execute);
        Require(!RuntimeImageMap.TryCreate(ranges, 2, out _), "writable executable region");
        Console.WriteLine("Shared NativeAOT image and module layout tests passed.");
    }
}
