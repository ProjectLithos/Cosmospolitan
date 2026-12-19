// BSD-3-Clause. Host-specific root enumeration and thread-local state only;
// the allocation, marking, sweep and finalization algorithms remain shared.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Runtime;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

internal static unsafe partial class GarbageCollector
{
    public static ref AllocContext GetCurrentAllocContext() => ref s_fallbackAllocContext;
    internal static void ReturnAllAllocContexts() => ReturnAllocContext(ref s_fallbackAllocContext);
    public static ulong GetTotalAllocatedBytesPrecise()
    {
        ulong total = s_totalAllocatedBytes;
        ulong unused = s_deadThreadsNonAllocBytes;
        if (s_fallbackAllocContext.AllocPtr != null && s_fallbackAllocContext.AllocLimit != null)
        {
            unused += (ulong)(s_fallbackAllocContext.AllocLimit - s_fallbackAllocContext.AllocPtr);
        }
        return total >= unused ? total - unused : 0;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ScanStackRoots()
    {
        if (!CabiRuntimeImage.TryStackBounds(out nuint low, out nuint high))
        {
            NativeAotExecutionHost.FailFast("Collector has no registered application stack.");
        }
        REGDISPLAY display = default;
        nuint ip = CabiRegisterCapture.Capture(&display);
        if (ip == 0 || display.SP < low || display.SP >= high)
        {
            NativeAotExecutionHost.FailFast("Collector captured an out-of-range application stack.");
        }
        // Preserve every callee-saved register root, even where the first
        // managed/native boundary has no CFI. Then reuse the existing GCInfo walk.
#if ARCH_X64
        TryMarkConservativeRoot((nint)display.Rbx);
        TryMarkConservativeRoot((nint)display.Rbp);
        TryMarkConservativeRoot((nint)display.R12);
        TryMarkConservativeRoot((nint)display.R13);
        TryMarkConservativeRoot((nint)display.R14);
        TryMarkConservativeRoot((nint)display.R15);
#endif
        // Initial profile also conservatively marks the entire registered live
        // stack, avoiding missing caller roots if a CFI walk terminates early.
        ScanMemoryRange((nint*)display.SP, (nint*)high);
        PreciseScanFrameChain(&display, ip, high);
        ref object[][]? storage = ref global::Cosmos.Kernel.Core.Runtime.Thread.RhGetThreadStaticStorage();
        TryMarkRoot(Unsafe.As<object[][]?, nint>(ref storage));
    }
    internal static void SignalPendingFinalizers()
    {
        if (NativeAotGcHost.CanRunFinalizers) { RunPendingFinalizers(); }
    }
    internal static void WaitPendingFinalizers() => SignalPendingFinalizers();
}

internal static unsafe partial class CabiRegisterCapture
{
    [LibraryImport("*", EntryPoint = "_native_capture_regdisplay")]
    [SuppressGCTransition]
    internal static partial nuint Capture(REGDISPLAY* display);
}
