// BSD-3-Clause. Page ownership adapter for the existing collector; no GC here.
using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

internal static unsafe partial class NativeAotGcPageBinding
{
    internal const ulong PageSize = 4096;
    private const uint Segment = 1;
    private const uint Metadata = 2;
    private const uint Bootstrap = 3;

    internal static void* AllocateSegmentPages(ulong count) => Allocate(count, Segment);
    internal static void* AllocateMetadataPages(ulong count) => Allocate(count, Metadata);
    internal static bool FreeSegmentPages(void* address) => Free(address, Segment) != 0;
    internal static bool FreeMetadataPages(void* address) => Free(address, Metadata) != 0;
    internal static ulong GetMemoryLoadBytes() => Used();

    internal static bool TryGetGcAllocationStart(void* address, out byte* start)
    {
        void* head = null;
        bool found = Find(address, &head) == Segment;
        start = found ? (byte*)head : null;
        return found;
    }

    internal static bool IsMetadataStorage(void* address) => Find(address, null) == Metadata;

    internal static bool IsBootstrapStorage(void* address)
    {
        return Find(address, null) == Bootstrap;
    }

    internal static bool IsArena(void* address) => IsArenaNative(address) != 0;
    [LibraryImport("*", EntryPoint = "cabi_runtime_is_arena")]
    [SuppressGCTransition]
    private static partial int IsArenaNative(void* address);

    private static void* Allocate(ulong count, uint kind) => count > uint.MaxValue ? null : AllocateNative((uint)count, kind);

    [LibraryImport("*", EntryPoint = "cabi_runtime_alloc_pages")]
    [SuppressGCTransition]
    private static partial void* AllocateNative(uint count, uint kind);
    [LibraryImport("*", EntryPoint = "cabi_runtime_free_pages")]
    [SuppressGCTransition]
    private static partial int Free(void* address, uint kind);
    [LibraryImport("*", EntryPoint = "cabi_runtime_find_pages")]
    [SuppressGCTransition]
    private static partial uint Find(void* address, void** head);
    [LibraryImport("*", EntryPoint = "cabi_runtime_used")]
    [SuppressGCTransition]
    private static partial ulong Used();
}
