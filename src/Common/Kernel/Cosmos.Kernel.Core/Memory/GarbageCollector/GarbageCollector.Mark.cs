// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

#pragma warning disable CS8500

/// <summary>
/// Kernel stack enumeration and architecture-specific saved-register root capture.
/// </summary>
internal static unsafe partial class GarbageCollector
{
    /// <summary>
    /// Scans stack roots. The GC-triggering (current) thread is scanned precisely from NativeAOT
    /// GCInfo — it is parked at a call-site safepoint, so the scan is sound — while every other
    /// registered thread (preempted at an arbitrary IP, where its GCInfo lookup may be meaningless)
    /// still gets a conservative word-by-word scan of its saved registers and stack until
    /// return-address hijacking lands. See issue #385.
    /// <para>
    /// <see cref="GarbageCollector.Collect"/> runs this inside <c>InternalCpu.DisableInterruptsScope()</c>,
    /// so the other registered threads are quiescent for the duration.
    /// </para>
    /// </summary>
    private static void ScanStackRoots()
    {
        if (CosmosFeatures.SchedulerEnabled && SchedulerManager.IsEnabled)
        {
            SchedulerThread? current = SchedulerManager.CurrentCpuState?.CurrentThread;

            nuint stackEnd;
            if (current is not null && current.StackBase != 0 && current.StackSize != 0)
            {
                stackEnd = current.StackBase + current.StackSize;
            }
            else
            {
                // Boot/idle thread on the bootloader stack — no StackBase/StackSize.
                stackEnd = GetCurrentStackEndForBootStack();
            }

            PreciseScanCurrentThread(stackEnd);

            var threads = SchedulerManager.Threads;
            if (threads is not null)
            {
                for (int i = 0; i < threads.Length; i++)
                {
                    var thread = threads[i];
                    if (thread is not null && !ReferenceEquals(thread, current) && thread.State != SchedulerThreadState.Dead)
                    {
                        ScanThreadStack(thread);
                    }
                }
            }
        }
        else
        {
            // No scheduler — only one stack, and it is the GC-triggering thread's.
            PreciseScanCurrentThread(GetCurrentStackEndForBootStack());
        }
    }

    /// <summary>
    /// Stack-end bound for the current thread when its <see cref="SchedulerThread"/> has no
    /// allocated <c>StackBase</c>/<c>StackSize</c> — the boot/idle thread runs on the bootloader's
    /// stack, whose top kmain captured before any managed code ran.
    /// </summary>
    private static nuint GetCurrentStackEndForBootStack()
    {
        return Runtime.BootStack.Top;
    }

    /// <summary>
    /// Scans a thread's saved register state and stack for potential object references.
    /// </summary>
    /// <param name="thread">The thread whose stack and registers to scan.</param>
    private static void ScanThreadStack(SchedulerThread thread)
    {
        if (thread is null)
        {
            return;
        }

        // A running peer's stack is stable only after it acknowledges this
        // collection and publishes the interrupted register frame.
        if (thread.State == SchedulerThreadState.Running && !ManagedGcWorldStop.IsStopped(thread.CpuId))
        {
            return;
        }

        Scheduler.ThreadContext* ctx = thread.GetContext();
        if (ctx != null)
        {
#if ARCH_ARM64
            // Scan all general-purpose registers X0-X30
            TryMarkConservativeRoot((nint)ctx->X0);
            TryMarkConservativeRoot((nint)ctx->X1);
            TryMarkConservativeRoot((nint)ctx->X2);
            TryMarkConservativeRoot((nint)ctx->X3);
            TryMarkConservativeRoot((nint)ctx->X4);
            TryMarkConservativeRoot((nint)ctx->X5);
            TryMarkConservativeRoot((nint)ctx->X6);
            TryMarkConservativeRoot((nint)ctx->X7);
            TryMarkConservativeRoot((nint)ctx->X8);
            TryMarkConservativeRoot((nint)ctx->X9);
            TryMarkConservativeRoot((nint)ctx->X10);
            TryMarkConservativeRoot((nint)ctx->X11);
            TryMarkConservativeRoot((nint)ctx->X12);
            TryMarkConservativeRoot((nint)ctx->X13);
            TryMarkConservativeRoot((nint)ctx->X14);
            TryMarkConservativeRoot((nint)ctx->X15);
            TryMarkConservativeRoot((nint)ctx->X16);
            TryMarkConservativeRoot((nint)ctx->X17);
            TryMarkConservativeRoot((nint)ctx->X18);
            TryMarkConservativeRoot((nint)ctx->X19);
            TryMarkConservativeRoot((nint)ctx->X20);
            TryMarkConservativeRoot((nint)ctx->X21);
            TryMarkConservativeRoot((nint)ctx->X22);
            TryMarkConservativeRoot((nint)ctx->X23);
            TryMarkConservativeRoot((nint)ctx->X24);
            TryMarkConservativeRoot((nint)ctx->X25);
            TryMarkConservativeRoot((nint)ctx->X26);
            TryMarkConservativeRoot((nint)ctx->X27);
            TryMarkConservativeRoot((nint)ctx->X28);
            TryMarkConservativeRoot((nint)ctx->X29);  // FP (Frame Pointer)
            TryMarkConservativeRoot((nint)ctx->X30);  // LR (Link Register)
            TryMarkConservativeRoot((nint)ctx->Sp);   // Stack Pointer
            TryMarkConservativeRoot((nint)ctx->Elr);  // Exception Link Register (return address)
#else
            // x64: Scan all general-purpose registers
            TryMarkConservativeRoot((nint)ctx->Rax);
            TryMarkConservativeRoot((nint)ctx->Rbx);
            TryMarkConservativeRoot((nint)ctx->Rcx);
            TryMarkConservativeRoot((nint)ctx->Rdx);
            TryMarkConservativeRoot((nint)ctx->Rsi);
            TryMarkConservativeRoot((nint)ctx->Rdi);
            TryMarkConservativeRoot((nint)ctx->Rbp);
            TryMarkConservativeRoot((nint)ctx->R8);
            TryMarkConservativeRoot((nint)ctx->R9);
            TryMarkConservativeRoot((nint)ctx->R10);
            TryMarkConservativeRoot((nint)ctx->R11);
            TryMarkConservativeRoot((nint)ctx->R12);
            TryMarkConservativeRoot((nint)ctx->R13);
            TryMarkConservativeRoot((nint)ctx->R14);
            TryMarkConservativeRoot((nint)ctx->R15);
#endif
        }

        // The saved context, and the suspended thread's frames above it, start at StackPointer.
        nuint stackStart = thread.StackPointer;
        nuint stackEnd;
        if (thread.StackBase != 0 && thread.StackSize != 0)
        {
            stackEnd = thread.StackBase + thread.StackSize;
        }
        else if (stackStart != 0 && thread.CpuId == 0 && thread.IsIdle)
        {
            // The boot/idle thread (the kernel's main thread) has no StackBase/StackSize: it
            // runs on the bootloader stack, where the IRQ stub that switched it out saved its
            // context, at StackPointer. Skipping it lost every main-thread stack root whenever
            // another thread collected.
            stackEnd = GetCurrentStackEndForBootStack();
#if ARCH_ARM64
            // It runs in EL1t, on SP_EL0: the IRQ stub saved its context on the SP_EL1 stack, not
            // on the bootloader one, and its stack pointer in the context. Scanning from the
            // context up to the boot stack top read most of the address space and hung the CPU.
            if (ctx != null && (ctx->Spsr & 1) == 0)
            {
                stackStart = (nuint)ctx->Sp;
            }
#endif
        }
        else
        {
            return;
        }

        if (stackStart < stackEnd)
        {
            ScanMemoryRange((nint*)stackStart, (nint*)stackEnd);
        }
    }
}
