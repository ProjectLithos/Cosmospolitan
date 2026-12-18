using System.Runtime;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;

#region Things needed by ILC
// Compiler contracts are source-linked from Common/Runtime/NativeAot/CompilerContracts.cs.
namespace Cosmos.Kernel.Core.Runtime
{
    // Kernel-specific startup, native transitions and transitional compatibility entry points.
    internal static unsafe partial class StartupCodeHelpers
    {
        [RuntimeExport("RhpReversePInvoke")]
        internal static void RhpReversePInvoke(IntPtr frame) { }
        [RuntimeExport("RhpReversePInvokeReturn")]
        internal static void RhpReversePInvokeReturn(IntPtr frame) { }
        [RuntimeExport("RhpPInvoke")]
        internal static void RhpPInvoke(IntPtr frame) { }
        [RuntimeExport("RhpPInvokeReturn")]
        internal static void RhpPInvokeReturn(IntPtr frame) { }

        [RuntimeExport("RhpFallbackFailFast")]
        internal static void RhpFallbackFailFast()
        {
            ExceptionHelper.FailFast("Fallback fail fast called");
        }

        [RuntimeExport("InitializeModules")]
        internal static unsafe void InitializeModules(IntPtr osModule, IntPtr* pModuleHeaders, int count, IntPtr* pClasslibFunctions, int nClasslibFunctions) { }

        [RuntimeExport("RhpTrapThreads")]
        internal static void RhpTrapThreads() { }

        [RuntimeExport("RhpGcPoll")]
        internal static void RhpGcPoll() { }

        [RuntimeExport("RhpStackProbe")]
        internal static void RhpStackProbe()
        {

        }

        [RuntimeExport("RhGetRuntimeVersion")]
        internal static int RhGetRuntimeVersion()
        {
            return 0;
        }

        [RuntimeExport("RhGetProcessCpuCount")]
        internal static int RhGetProcessCpuCount()
        {
            // Before scheduler discovery there is only the bootstrap CPU;
            // afterwards CoreLib sees the cores that Cosmos actually initialized.
            uint online = SchedulerManager.CpuCount;
            return online == 0 ? 1 : (int)online;
        }

        [RuntimeExport("RhCurrentOSThreadId")]
        internal static ulong RhCurrentOSThreadId()
        {
            if (CosmosFeatures.SchedulerEnabled && Scheduler.SchedulerManager.IsRunning)
            {
                Scheduler.PerCpuState? cpuState = Scheduler.SchedulerManager.CurrentCpuState;
                return cpuState?.CurrentThread?.Id ?? 1;
            }

            return 1;
        }

        [RuntimeExport("RhGetCrashInfoBuffer")]
        internal static IntPtr RhGetCrashInfoBuffer()
        {
            return IntPtr.Zero;
        }

        [RuntimeExport("RhCreateCrashDumpIfEnabled")]
        internal static void RhCreateCrashDumpIfEnabled(IntPtr exceptionRecord, IntPtr contextRecord) { }

#if ARCH_ARM64
        [RuntimeExport("RhpByRefAssignRef")]
        internal static unsafe void RhpByRefAssignRef(void** location, void* value)
        {
            RhpByRefAssignRefArm64(location, value);
        }

        [DllImport("*", EntryPoint = "RhpByRefAssignRefArm64")]
        private static extern unsafe void RhpByRefAssignRefArm64(void** location, void* value);
#endif

        // RhpRethrow is now implemented in assembly (CPU/ExceptionHandling.s)

        [RuntimeExport("RhCompatibleReentrantWaitAny")]
        internal static uint RhCompatibleReentrantWaitAny(int alertable, uint timeout, uint handleCount, IntPtr pHandles)
        {
            // Single-threaded kernel: always return success immediately
            return 0x00000000; // WAIT_OBJECT_0 (SUCCESS)
        }

        [RuntimeExport("RhFindMethodStartAddress")]
        internal static IntPtr RhFindMethodStartAddress(IntPtr ip)
        {
            return ip;
        }

        [RuntimeExport("RhGetCurrentThreadStackTrace")]
        internal static IntPtr RhGetCurrentThreadStackTrace(int skipFrames, int maxFrames, out int pFrameCount)
        {
            pFrameCount = 0;
            return IntPtr.Zero;
        }

        [RuntimeExport("RhGetCodeTarget")]
        internal static IntPtr RhGetCodeTarget(IntPtr pCode)
        {
            return pCode;
        }

        [RuntimeExport("RhGetTargetOfUnboxingAndInstantiatingStub")]
        internal static IntPtr RhGetTargetOfUnboxingAndInstantiatingStub(IntPtr pCode)
        {
            return pCode;
        }

    }
}

/*              [RuntimeExport("RhGetGcCollectionCount")]
                static int RhGetGcCollectionCount(int generation) { throw null; }
                [RuntimeExport("RhGetGcTotalMemory")]
                static long RhGetGcTotalMemory(bool forceFullCollection) { throw null; }
                [RuntimeExport("RhCollect")]
                static void RhCollect(int generation, InternalGCCollectionMode mode) { }
                [RuntimeExport("RhWaitForPendingFinalizers")]
                static void RhWaitForPendingFinalizers() { }
                [RuntimeExport("EventPipeInternal_CreateProvider")]
                static IntPtr EventPipeInternal_CreateProvider(string providerName, IntPtr callback, IntPtr callbackContext) { throw null; }
                [RuntimeExport("EventPipeInternal_DeleteProvider")]
                static void EventPipeInternal_DeleteProvider(IntPtr provider) { }
                [RuntimeExport("EventPipeInternal_WriteEventData")]
                static bool EventPipeInternal_WriteEventData(IntPtr provider, int eventID, int eventVersion, int eventLevel, long keywords, IntPtr pMetadata, int metadataLength, IntPtr pData, int dataLength) { throw null; }
                [RuntimeExport("EventPipeInternal_EventActivityIdControl")]
                static bool EventPipeInternal_EventActivityIdControl(int controlCode, ref Guid activityId) { throw null; }
                [RuntimeExport("EventPipeInternal_DefineEvent")]
                static int EventPipeInternal_DefineEvent(IntPtr provider, string eventName, int eventVersion, int eventLevel, long keywords, IntPtr pMetadata, int metadataLength) { throw null; }
                [RuntimeExport("RhGetGenerationBudget")]
                static int RhGetGenerationBudget(int generation) { throw null; }
                [RuntimeExport("RhGetTotalAllocatedBytes")]
                static long RhGetTotalAllocatedBytes() { throw null; }
                [RuntimeExport("RhGetLastGCPercentTimeInGC")]
                static int RhGetLastGCPercentTimeInGC(int generation) { throw null; }
*/

#endregion
