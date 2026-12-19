// BSD-3-Clause. Single managed execution context. No kernel IRQ/scheduler access.
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Runtime;
using Cosmospolitan.Runtime.Shared;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

internal static unsafe class NativeAotGcHost
{
    internal const ulong PageSize = NativeAotGcPageBinding.PageSize;
    private static bool s_ready;
    private static bool s_collecting;
    private static int s_criticalDepth;
    internal static void MarkReady() => s_ready = true;
    internal static void Retire() => s_ready = false;
    internal static void* AllocateSegmentPages(ulong count) => NativeAotGcPageBinding.AllocateSegmentPages(count);
    internal static void FreeSegmentPages(void* segment)
    {
        if (!NativeAotGcPageBinding.FreeSegmentPages(segment)) { NativeAotExecutionHost.FailFast("Invalid GC segment release."); }
    }
    internal static void* AllocateMetadataPages(ulong count, bool zero)
    {
        // Native page allocation always clears memory, including requests that
        // would permit dirty pages. The shared collector never requires dirt.
        _ = zero;
        return NativeAotGcPageBinding.AllocateMetadataPages(count);
    }
    internal static void FreeMetadataPages(void* metadata)
    {
        if (!NativeAotGcPageBinding.FreeMetadataPages(metadata)) { NativeAotExecutionHost.FailFast("Invalid GC metadata release."); }
    }
    internal static bool TryGetGcAllocationStart(void* address, out byte* start) => NativeAotGcPageBinding.TryGetGcAllocationStart(address, out start);
    // A lower-half address can alias a valid object-header bit pattern. Preserve
    // the high half of filler slots instead of applying the kernel threshold.
    internal static bool IsAddressLikeHeaderWord(ulong word) { _ = word; return false; }
    internal static bool IsImageMethodTable(void* address) =>
        ((nuint)address & uint.MaxValue) != 0 && ((nuint)address & 7) == 0 &&
        !NativeAotGcPageBinding.IsArena(address) &&
        CabiRuntimeImage.Contains((nuint)address, (nuint)sizeof(nuint), RuntimeImageAccess.Read) &&
        !CabiRuntimeImage.Contains((nuint)address, 1, RuntimeImageAccess.Execute);
    // No dynamic type loader storage is admitted in this first profile.
    internal static bool IsUnmanagedMethodTableStorage(void* address) { _ = address; return false; }
    internal static bool IsNonSegmentGenerationZero(void* address) => NativeAotGcPageBinding.IsBootstrapStorage(address);
    internal static ulong GetMemoryLoadBytes() => NativeAotGcPageBinding.GetMemoryLoadBytes();
    internal static void FillMemory(byte* address, byte value, int count) => NativeAotExecutionHost.FillMemory(address, value, count);
    internal static void WriteString(string value) => NativeAotExecutionHost.WriteString(value);
    internal static void WriteNumber(uint value) => NativeAotExecutionHost.WriteNumber(value);
    internal static void WriteHex(ulong value) => NativeAotExecutionHost.WriteHex((nuint)value);
    internal static bool CanRunFinalizers => s_ready && !s_collecting && s_criticalDepth == 0;
    internal static bool CanCollect => s_ready && !s_collecting && s_criticalDepth == 0;
    internal static CriticalScope DisableInterruptsScope() => new(true);
    internal static CollectorScope AcquireCollector() => new(true);
    internal static ContextScope StopOtherExecutionContexts()
    {
        if (!s_collecting || s_criticalDepth == 0) { NativeAotExecutionHost.FailFast("GC rendezvous outside collector scope."); }
        return default;
    }
    internal readonly struct CriticalScope : IDisposable
    {
        internal CriticalScope(bool enter)
        {
            if (enter) { s_criticalDepth++; }
        }
        public void Dispose()
        {
            if (s_criticalDepth <= 0) { NativeAotExecutionHost.FailFast("Unbalanced GC critical scope."); }
            s_criticalDepth--;
        }
    }
    internal readonly struct CollectorScope : IDisposable
    {
        internal CollectorScope(bool enter)
        {
            if (!enter || !CanCollect) { NativeAotExecutionHost.FailFast("GC entered before roots were ready or during a collection."); }
            s_collecting = true;
        }
        public void Dispose() => s_collecting = false;
    }
    // Exactly one admitted managed thread: there are no peer contexts to stop.
    internal readonly struct ContextScope : IDisposable { public void Dispose() { } }
}

internal struct NativeAotGcLock
{
    private int _held;
    [UnscopedRef]
    internal Scope AcquireIrqSafe()
    {
        if (_held != 0) { NativeAotExecutionHost.FailFast("Recursive runtime lock."); }
        _held = 1;
        return new Scope(ref _held);
    }
    internal ref struct Scope
    {
        private ref int _held;
        private NativeAotGcHost.CriticalScope _critical;
        internal Scope(ref int held)
        {
            _held = ref held;
            _critical = NativeAotGcHost.DisableInterruptsScope();
        }
        public void Dispose()
        {
            _held = 0;
            _critical.Dispose();
        }
    }
}
