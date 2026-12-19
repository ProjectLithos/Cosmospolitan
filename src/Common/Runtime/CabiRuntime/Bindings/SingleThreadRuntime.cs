// BSD-3-Clause. Runtime exports for the initial (and only) managed thread.
using System.Runtime;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory.GarbageCollector;

namespace Cosmos.Kernel.Core.Runtime
{
    internal static unsafe class Thread
    {
        private static object[][]? s_threadStorage;
        private static nint s_exitCallback;
        [RuntimeExport("RhSetThreadExitCallback")]
        internal static void RhSetThreadExitCallback(nint callback)
        {
            if (callback != 0 && !CabiRuntimeImage.Contains((nuint)callback, 1, Cosmospolitan.Runtime.Shared.RuntimeImageAccess.Execute))
            {
                NativeAotExecutionHost.FailFast("Invalid managed thread exit callback.");
            }
            s_exitCallback = callback;
        }
        internal static void RunExitCallback()
        {
            nint callback = s_exitCallback;
            s_exitCallback = 0;
            if (callback != 0) { ((delegate* unmanaged<void>)callback)(); }
            s_threadStorage = null;
        }
        [RuntimeExport("RhGetThreadStaticStorage")]
        internal static ref object[][]? RhGetThreadStaticStorage() => ref s_threadStorage;
        [RuntimeExport("RhGetCurrentThreadStackBounds")]
        internal static void RhGetCurrentThreadStackBounds(out nint low, out nint high)
        {
            if (!CabiRuntimeImage.TryStackBounds(out nuint l, out nuint h)) { NativeAotExecutionHost.FailFast("No registered application stack."); }
            low = (nint)l;
            high = (nint)h;
        }
        [RuntimeExport("RhGetProcessCpuCount")]
        internal static int RhGetProcessCpuCount() => 1; // one supported managed execution context, not host CPU topology
        [RuntimeExport("RhCurrentOSThreadId")]
        internal static ulong RhCurrentOSThreadId() => 1; // initial thread's process-local identity
    }

    internal static class CabiRuntimeLifecycle
    {
        private static bool s_ready;
        internal static void Initialize()
        {
            if (s_ready || !CabiRuntimeImage.ValidateModules()) { NativeAotExecutionHost.FailFast("Application module metadata rejected."); }
            GarbageCollector.Initialize();
            if (!GarbageCollector.IsEnabled) { NativeAotExecutionHost.FailFast("Shared collector initialization failed."); }
            ManagedModule.InitializeModules();
            if (ManagedModule.ModuleCount <= 0) { NativeAotExecutionHost.FailFast("No managed application modules."); }
            // Enable collection only after static bases and their handles exist.
            NativeAotGcHost.MarkReady();
            s_ready = true;
        }
        [UnmanagedCallersOnly(EntryPoint = "cabi_managed_runtime_ready")]
        internal static int Ready() => s_ready ? 1 : 0;
        [UnmanagedCallersOnly(EntryPoint = "cabi_managed_shutdown")]
        internal static void Shutdown()
        {
            if (!s_ready) { NativeAotExecutionHost.FailFast("Runtime shutdown before initialization."); }
            GarbageCollector.WaitPendingFinalizers();
            Thread.RunExitCallback();
            NativeAotGcHost.Retire();
            s_ready = false;
        }
    }
}

namespace Internal.Runtime.CompilerHelpers
{
    // ILC's existing --initassembly Runtime stage calls this library entry.
    internal static class LibraryInitializer
    {
        public static void InitializeLibrary() => Cosmos.Kernel.Core.Runtime.CabiRuntimeLifecycle.Initialize();
    }
}
