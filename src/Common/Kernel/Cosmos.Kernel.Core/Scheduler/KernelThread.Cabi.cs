// BSD-3-Clause. Queue bounded CABI service work without a startup handshake.
#if ARCH_X64
using System;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.CPU;

namespace Cosmos.Kernel.Core.Scheduler;

internal static unsafe partial class KernelThread
{
    // Same native entry and scheduler admission as TryStart, but no wait
    // for the worker to begin. Only the BSP's ordinary thread context is
    // admitted in this diagnostic profile; no cross-CPU enqueue is added.
    internal static bool TryQueueCabiWorker(Action entry)
    {
        if (!SchedulerManager.IsRunning) { return false; }
        SchedulerThread? caller = SchedulerManager.CurrentCpuState?.CurrentThread;
        if (caller == null || caller.IsIdle ||
            caller.CpuId != 0 || !InternalCpu.InterruptsEnabled)
        {
            return false;
        }

        SchedulerThread worker = new()
        {
            Id = SchedulerManager.AllocateThreadId(),
            CpuId = 0,
            State = SchedulerThreadState.Created,
        };
        GCHandle<Action> handle = new(entry);
        nuint argument = (nuint)GCHandle<Action>.ToIntPtr(handle);
        nuint start = (nuint)(delegate* unmanaged<IntPtr, void>)&ThreadNative.EntryPointStub;
        try
        {
            worker.InitializeStack(start, (ushort)GetCurrentCodeSelector(), argument);
        }
        catch (OutOfMemoryException)
        {
            handle.Dispose();
            return false;
        }
        using (InternalCpu.DisableInterruptsScope())
        {
            SchedulerManager.CreateThread(worker.CpuId, worker);
            SchedulerManager.ReadyThread(worker.CpuId, worker);
        }
        return true;
    }
}
#endif
