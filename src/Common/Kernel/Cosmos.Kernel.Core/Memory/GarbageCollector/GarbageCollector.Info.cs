// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>
/// Precise allocation statistics requiring enumeration of kernel-owned threads.
/// </summary>
internal static unsafe partial class GarbageCollector
{
    public static ulong GetTotalAllocatedBytesPrecise()
    {
        ulong total = s_totalAllocatedBytes;
        ulong unused = s_deadThreadsNonAllocBytes;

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
                        if (thread._allocContext.AllocLimit != null && thread._allocContext.AllocPtr != null)
                        {
                            unused += (ulong)(thread._allocContext.AllocLimit - thread._allocContext.AllocPtr);
                        }
                        count--;
                    }
                }
            }
        }

        if (s_fallbackAllocContext.AllocLimit != null && s_fallbackAllocContext.AllocPtr != null)
        {
            unused += (ulong)(s_fallbackAllocContext.AllocLimit - s_fallbackAllocContext.AllocPtr);
        }

        if (total > unused)
        {
            total -= unused;
        }
        return total;
    }
}
