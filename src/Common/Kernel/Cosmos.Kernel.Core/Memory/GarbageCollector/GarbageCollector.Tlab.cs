// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>
/// Kernel thread allocation-context ownership, including the boot fallback.
/// </summary>
internal static unsafe partial class GarbageCollector
{
    /// <summary>
    /// Returns a reference to the current thread's allocation context.
    /// Uses the scheduler's current thread when enabled, otherwise falls back to the static context.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref AllocContext GetCurrentAllocContext()
    {
        // SchedulerManager.IsRunning is false during early boot (before scheduler init),
        // so we safely fall back to the static context. CosmosFeatures.SchedulerEnabled
        // alone is a compile-time flag that doesn't guarantee _cpuStates is allocated.
        if (CosmosFeatures.SchedulerEnabled && SchedulerManager.IsRunning)
        {
            PerCpuState? cpuState = SchedulerManager.CurrentCpuState;
            if (cpuState?.CurrentThread is not null)
            {
                return ref cpuState.CurrentThread._allocContext;
            }
        }

        return ref s_fallbackAllocContext;
    }

    /// <summary>
    /// Returns all live threads' TLABs to the GC heap. Called at the start of GC collection.
    /// After this call, all threads have AllocPtr == AllocLimit == null and will refill on next alloc.
    /// </summary>
    internal static void ReturnAllAllocContexts()
    {
        if (CosmosFeatures.SchedulerEnabled)
        {
            SchedulerThread?[]? threads = SchedulerManager.Threads;
            if (threads is not null)
            {
                int count = SchedulerManager.ThreadCount;
                for (int i = 0; i < threads.Length && count > 0; i++)
                {
                    SchedulerThread? thread = threads[i];
                    if (thread is not null)
                    {
                        ReturnAllocContext(ref thread._allocContext);
                        count--;
                    }
                }
            }
        }

        ReturnAllocContext(ref s_fallbackAllocContext);
    }
}
