// BSD-3-Clause. The process's initial managed thread owns one exception chain.
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Cosmospolitan.Runtime.Shared;

namespace Cosmos.Kernel.Core.Runtime.ExceptionHandling
{
    internal static unsafe partial class ExceptionHelper
    {
        private static ExceptionDispatchState s_initialThread;
        internal static ref ExceptionDispatchState State => ref s_initialThread;
        public static void FailFast(string message, Exception? exception = null)
        {
            // Avoid constructing stack traces or allocating during a fatal exit.
            _ = exception;
            NativeAotExecutionHost.FailFast(message);
        }
        // NativeAOT expects a managed array and a signed frame count. Capture in
        // this non-inlined export so the first unwind skips the export itself.
        [RuntimeExport("RhGetCurrentThreadStackTrace")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static int RhGetCurrentThreadStackTrace(nint[]? outputBuffer)
        {
            if (!CabiRuntimeImage.TryStackBounds(out nuint low, out nuint high))
            {
                return 0;
            }
            REGDISPLAY display = default;
            nuint ip = CabiRegisterCapture.Capture(&display);
            if (ip == 0 || display.SP < low || display.SP >= high)
            {
                return 0;
            }
            UnwindState state = default;
            SeedUnwindStateFromRegDisplay(ref state, &display, ip);
            int count = 0;
            int capacity = outputBuffer?.Length ?? 0;
            // Bound work even on a damaged frame chain. Report only managed
            // frames, not the native assembly trampolines with CFI alone.
            for (int i = 0; i < 256; i++)
            {
                if (ip == 0 || !CabiRuntimeImage.Contains(ip - 1, 1, RuntimeImageAccess.Execute) ||
                    !UnwindOneFrameWithCFI(ref state, ip - 1, low, high))
                {
                    break;
                }
                ip = state.ReturnAddress;
                if (ip == 0 || state.StackPointer >= high ||
                    !CabiRuntimeImage.Contains(ip - 1, 1, RuntimeImageAccess.Execute))
                {
                    break;
                }
                if (GcInfo.MethodGcInfoLookup.TryGetMethodCFI(ip - 1, out GcInfo.MethodGcInfoLookup.MethodCFIInfo frame) &&
                    frame.pLSDA != null)
                {
                    if (count < capacity)
                    {
                        outputBuffer![count] = (nint)ip;
                    }
                    count++;
                }
            }
            return count > capacity ? -count : count;
        }

        [LibraryImport("*", EntryPoint = "RhpCallCatchFunclet")]
        [SuppressGCTransition]
        private static partial void* RhpCallCatchFunclet(nint exceptionPtr, void* handlerAddress, void* pRegDisplay, void* pExInfo);
        [LibraryImport("*", EntryPoint = "RhpCallFilterFunclet")]
        [SuppressGCTransition]
        private static partial nint RhpCallFilterFunclet(nint exceptionPtr, void* filterAddress, void* pRegDisplay);
        [LibraryImport("*", EntryPoint = "RhpCallFinallyFunclet")]
        [SuppressGCTransition]
        private static partial void RhpCallFinallyFunclet(void* handlerAddress, void* pRegDisplay);
        [UnmanagedCallersOnly(EntryPoint = "__cosmos_exinfo_head")]
        internal static nuint* GetExInfoHead() => (nuint*)Unsafe.AsPointer(ref State.ExInfoHead);
    }
}

namespace Cosmos.Kernel.Core.Runtime.GcInfo
{
    internal static unsafe partial class MethodGcInfoLookup
    {
        public static bool TryGetMethodGcInfo(nuint ip, out MethodGcInfo info) =>
            TryGetMethodGcInfo(CabiRuntimeImage.GetEhStart(), CabiRuntimeImage.GetEhEnd(), ip, out info);
        public static bool TryGetMethodLSDA(nuint ip, out nuint methodStart, out byte* pLSDA) =>
            TryGetMethodLSDA(CabiRuntimeImage.GetEhStart(), CabiRuntimeImage.GetEhEnd(), ip, out methodStart, out pLSDA);
        internal static bool TryGetMethodCFI(nuint ip, out MethodCFIInfo info) =>
            TryGetMethodCFI(CabiRuntimeImage.GetEhStart(), CabiRuntimeImage.GetEhEnd(), ip, out info);
    }
}

namespace Cosmos.Kernel.Core.Runtime
{
    internal static unsafe partial class StartupCodeHelpers
    {
        // Resolve through the same validated EH metadata used for GC and exception unwinding.
        [RuntimeExport("RhFindMethodStartAddress")]
        internal static nint RhFindMethodStartAddress(nint ip)
        {
            return GcInfo.MethodGcInfoLookup.TryGetMethodGcInfo((nuint)ip, out GcInfo.MethodGcInfoLookup.MethodGcInfo info)
                ? (nint)((nuint)ip - info.CodeOffset) : 0;
        }
    }
}
