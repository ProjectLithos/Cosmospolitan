// BSD-3-Clause. The application consumes the same validated runtime image map
// and ReadyToRun metadata helpers as the kernel, with process-owned ranges.
using System.Runtime.InteropServices;
using Cosmospolitan.Runtime.Shared;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

internal static unsafe partial class CabiRuntimeImage
{
    private const int MaxRanges = 32;
    private const int MaxModules = 256;
    #pragma warning disable CS0649 // Populated by native code.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRange
    {
        internal ulong Start;
        internal ulong Bytes;
        internal ulong Access;
    }

    #pragma warning restore CS0649

    internal static bool ValidateModules()
    {
        NativeRange* native = stackalloc NativeRange[MaxRanges];
        uint count = GetRanges(native, MaxRanges);
        if (count == 0 || count > MaxRanges) { return false; }
        RuntimeImageRange* ranges = stackalloc RuntimeImageRange[(int)count];
        for (int i = 0; i < count; i++)
        {
            if (native[i].Access > 7) { return false; }
            ranges[i] = new((nuint)native[i].Start, (nuint)native[i].Bytes, (RuntimeImageAccess)native[i].Access);
        }
        if (!RuntimeImageMap.TryCreate(ranges, (int)count, out RuntimeImageMap map)) { return false; }
        uint modules = GetModules(out nint* table);
        if (modules == 0 || modules > MaxModules || !map.Contains((nuint)table, (nuint)modules * 8, RuntimeImageAccess.Read))
        {
            return false;
        }
        int valid = 0;
        for (int i = 0; i < modules; i++)
        {
            nuint header = (nuint)table[i];
            if (header == 0) { continue; }
            for (int j = 0; j < i; j++)
            {
                if (table[j] == table[i]) { return false; }
            }
            if (!RuntimeModuleLayout.TryValidate(in map, header, out int sections) ||
                !RuntimeModuleLayout.TryFind(in map, header, sections, RuntimeModuleLayout.TypeManagerIndirection, out RuntimeModuleSection slot) ||
                !map.Contains(slot.Address, (nuint)sizeof(TypeManagerSlot), RuntimeImageAccess.Write))
            {
                return false;
            }
            // The existing engine implements statics, frozen objects and module
            // initializers, but not NativeAOT dehydration. Fail closed if present.
            if (RuntimeModuleLayout.TryFind(in map, header, sections, RuntimeModuleLayout.DehydratedData, out RuntimeModuleSection dehydration) && dehydration.Bytes != 0)
            {
                return false;
            }
            valid++;
        }
        return valid > 0;
    }

    internal static bool Contains(nuint address, nuint size, RuntimeImageAccess access) =>
        ContainsNative(address, size, (uint)access) != 0;

    internal static bool TryStackBounds(out nuint low, out nuint high)
    {
        ulong l = 0, h = 0;
        bool result = GetStack(&l, &h) == 1 && l != 0 && h > l;
        low = result ? (nuint)l : 0;
        high = result ? (nuint)h : 0;
        return result;
    }

    [LibraryImport("*", EntryPoint = "cabi_runtime_image_ranges")]
    [SuppressGCTransition]
    private static partial uint GetRanges(NativeRange* ranges, uint count);
    [LibraryImport("*", EntryPoint = "cabi_runtime_modules")]
    [SuppressGCTransition]
    internal static partial uint GetModules(out nint* table);
    [LibraryImport("*", EntryPoint = "cabi_runtime_image_contains")]
    [SuppressGCTransition]
    private static partial uint ContainsNative(ulong address, ulong bytes, uint access);
    [LibraryImport("*", EntryPoint = "cabi_runtime_stack_bounds")]
    [SuppressGCTransition]
    private static partial uint GetStack(ulong* low, ulong* high);
    [LibraryImport("*", EntryPoint = "cabi_runtime_image_base")]
    [SuppressGCTransition]
    internal static partial ulong GetImageBase();
    [LibraryImport("*", EntryPoint = "cabi_runtime_eh_start")]
    [SuppressGCTransition]
    internal static partial byte* GetEhStart();
    [LibraryImport("*", EntryPoint = "cabi_runtime_eh_end")]
    [SuppressGCTransition]
    internal static partial byte* GetEhEnd();
}
