// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;
using Monitor = Cosmos.Kernel.Core.Scheduler.Monitor;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>
/// Kernel finalizer worker lifecycle, monitor coordination and waiting.
/// </summary>
internal static unsafe partial class GarbageCollector
{
    /// <summary>
    /// State of the finalizer thread. <see cref="StartFinalizerThread"/> moves it from Stopped to
    /// Starting, then Running; <see cref="StopFinalizerThread"/> moves it to Stopping, the thread
    /// to Exited once it left its loop, and the stopper back to Stopped.
    /// </summary>
    private enum ThreadFinalizerStatus
    {
        Stopped,
        Starting,
        Running,
        Stopping,
        Exited,
    }
    /// <summary>
    /// The thread that runs the finalizers while <see cref="ThreadedFinalizer"/> is on.
    /// </summary>
    private static SchedulerThread? s_finalizerThread;

    /// <summary>
    /// Monitor of the finalizer thread, created by its first start and kept afterwards. Protects
    /// <see cref="s_finalizerRequested"/>, <see cref="s_finalizerRequestSeq"/> and
    /// <see cref="s_finalizerDoneSeq"/>, and signals the changes of
    /// <see cref="s_threadFinalizerStatus"/>.
    /// </summary>
    private static Monitor? s_finalizerMonitor;

    /// <summary>
    /// Whether a pass was asked of the finalizer thread since its last one began.
    /// </summary>
    private static bool s_finalizerRequested;

    /// <summary>
    /// Number of passes asked of the finalizer thread; a waiter takes the next one as its ticket.
    /// </summary>
    private static ulong s_finalizerRequestSeq;

    /// <summary>
    /// The request number the finalizer thread's last finished pass covered.
    /// </summary>
    private static ulong s_finalizerDoneSeq;

    /// <summary>
    /// State of the finalizer thread. Claimed with <see cref="Interlocked.CompareExchange{T}"/> by a
    /// start; every change is signalled on <see cref="s_finalizerMonitor"/>.
    /// </summary>
    private static volatile ThreadFinalizerStatus s_threadFinalizerStatus;

    // --- Properties ---

    /// <summary>
    /// Whether the finalizers run on a thread of their own instead of the thread that allocates
    /// or collects. Setting it starts or stops that thread and returns once it is done; turning it
    /// on while the thread is stopping waits for the stop, then starts it again.
    /// </summary>
    /// <remarks>
    /// Reads <see langword="true"/> from the start of a start to the start of a stop. Does
    /// nothing without the scheduler, and turning it off from a finalizer is ignored: the
    /// finalizer thread cannot wait for its own exit.
    /// </remarks>
    public static bool ThreadedFinalizer
    {
        get => s_threadFinalizerStatus is ThreadFinalizerStatus.Running or ThreadFinalizerStatus.Starting;
        set
        {
            if (!CosmosFeatures.SchedulerEnabled)
            {
                return;
            }

            if (value)
            {
                StartFinalizerThread();
            }
            else
            {
                StopFinalizerThread();
            }
        }
    }
    /// <summary>
    /// Returns once the finalizers queued so far have run: asks the finalizer thread for a pass
    /// and waits for it when <see cref="ThreadedFinalizer"/> is on, runs them on the calling
    /// thread otherwise.
    /// </summary>
    /// <remarks>
    /// Returns at once when interrupts are masked, and on the finalizer thread itself.
    /// </remarks>
    internal static void WaitPendingFinalizers()
    {
        // Masked (an IRQ handler, a spin-locked section): the monitor would block a CPU nothing
        // preempts any more, and a finalizer is not to run there either. The finalizer thread
        // would wait for itself.
        if (!InternalCpu.InterruptsEnabled
            || !FinalizationPending()
            || IsOnFinalizerThread())
        {
            return;
        }

        // Running, not Starting: the starter holds the monitor, and may not have created it yet
        ThreadFinalizerStatus status = s_threadFinalizerStatus;
        if (status == ThreadFinalizerStatus.Running)
        {
            Monitor monitor = s_finalizerMonitor!;

            monitor.Acquire();
            // Wraps after 2^64 requests; IsPassDone compares across the wrap
            ulong ticket = unchecked(++s_finalizerRequestSeq);
            s_finalizerRequested = true;
            monitor.SignalAll();

            // Until the pass, or until the thread has exited when a stop cuts in: its last pass
            // holds the running flag to its end, and the fallback would return at once
            monitor.Acquire();
            while (!IsPassDone(s_finalizerDoneSeq, ticket) && !HasExited(s_threadFinalizerStatus))
            {
                monitor.Wait();
            }
            bool done = IsPassDone(s_finalizerDoneSeq, ticket);
            monitor.Release();

            if (!done)
            {
                RunPendingFinalizers();
            }
        }
        else if (status == ThreadFinalizerStatus.Stopping)
        {
            // A stop under way: the queue is the thread's until it has exited, for the same
            // reason. A stop means a start ran before, so the monitor exists.
            Monitor monitor = s_finalizerMonitor!;

            monitor.Acquire();
            while (!HasExited(s_threadFinalizerStatus))
            {
                monitor.Wait();
            }
            monitor.Release();

            RunPendingFinalizers();
        }
        else
        {
            RunPendingFinalizers();
        }

        static bool IsPassDone(ulong done, ulong ticket)
        {
            return unchecked((long)(done - ticket)) >= 0;
        }

        // Exited, or Stopped and beyond once the stopper has moved on; Stopping is not enough,
        // the thread's last pass may still be running
        static bool HasExited(ThreadFinalizerStatus status)
        {
            return status is not (ThreadFinalizerStatus.Running or ThreadFinalizerStatus.Stopping);
        }
    }

    /// <summary>
    /// Runs the queued finalizers on the calling thread when <see cref="ThreadedFinalizer"/> is
    /// off; otherwise asks the finalizer thread for a pass, without waiting for it.
    /// </summary>
    /// <remarks>
    /// Does nothing when interrupts are masked: the queue is left to the next allocation.
    /// </remarks>
    internal static void SignalPendingFinalizers()
    {
        if (!InternalCpu.InterruptsEnabled)
        {
            return;
        }

        if (s_threadFinalizerStatus == ThreadFinalizerStatus.Running)
        {
            // Signalled already, or in a pass, which drains the queue to its end, what a
            // collection queues meanwhile included (a finalizer that collects lands here too)
            if (s_finalizerRequested || s_runningFinalizers)
            {
                return;
            }

            Monitor monitor = s_finalizerMonitor!;
            monitor.Acquire();
            s_finalizerRequested = true;
            monitor.SignalAll();
        }
        else
        {
            RunPendingFinalizers();
        }
    }

    // --- Private methods ---

    /// <summary>
    /// Body of the finalizer thread: runs a pass for each request until the thread is stopped,
    /// then reports <see cref="ThreadFinalizerStatus.Exited"/> to the stopper.
    /// </summary>
    private static void RunFinalizerWorker()
    {
        Monitor monitor = s_finalizerMonitor!;
        monitor.Acquire();

        while (!s_finalizerRequested && ThreadedFinalizer)
        {
            monitor.Wait();
        }

        while (ThreadedFinalizer)
        {
            s_finalizerRequested = false;
            ulong seq = s_finalizerRequestSeq;
            monitor.Release();

            RunPendingFinalizers();

            monitor.Acquire();
            s_finalizerDoneSeq = seq;
            monitor.SignalAll();
            monitor.Acquire();

            while (!s_finalizerRequested && ThreadedFinalizer)
            {
                monitor.Wait();
            }
        }

        s_threadFinalizerStatus = ThreadFinalizerStatus.Exited;
        monitor.SignalAll();
    }

    /// <summary>
    /// Starts the finalizer thread, the setter of <see cref="ThreadedFinalizer"/> turning it on.
    /// Does nothing when it is starting or running already.
    /// </summary>
    private static void StartFinalizerThread()
    {
        ThreadFinalizerStatus prev = Interlocked.CompareExchange(ref s_threadFinalizerStatus,
                                                                 ThreadFinalizerStatus.Starting, ThreadFinalizerStatus.Stopped);
        if (prev is ThreadFinalizerStatus.Starting or ThreadFinalizerStatus.Running)
        {
            return;
        }

        if (prev != ThreadFinalizerStatus.Stopped)
        {
            // Stopping or Exited: wait for the stopper to publish Stopped, then claim it. A stop
            // means a start ran before, so the monitor exists. The loop ends on the state word:
            // either this start claims Stopped, or another waiting start claimed it first. The
            // claim under the monitor comes before the first wait: a Stopped published, and
            // signalled, between the claim above and the acquire would otherwise be missed.
            Monitor m = s_finalizerMonitor!;
            m.Acquire();
            prev = Interlocked.CompareExchange(ref s_threadFinalizerStatus,
                                               ThreadFinalizerStatus.Starting, ThreadFinalizerStatus.Stopped);
            while (prev is ThreadFinalizerStatus.Stopping or ThreadFinalizerStatus.Exited)
            {
                m.Wait();
                prev = Interlocked.CompareExchange(ref s_threadFinalizerStatus,
                                                   ThreadFinalizerStatus.Starting, ThreadFinalizerStatus.Stopped);
            }

            m.Release();
            if (prev != ThreadFinalizerStatus.Stopped)
            {
                // Another waiting start claimed it first: Starting or Running
                return;
            }
        }

        // Only the CAS winner reaches here, so the lazy ??= is not racy.
        s_finalizerMonitor ??= new Monitor();
        Monitor monitor = s_finalizerMonitor;

        monitor.Acquire();
        s_finalizerRequested = false;
        s_finalizerDoneSeq = s_finalizerRequestSeq;

        if (KernelThread.TryStart(RunFinalizerWorker, out s_finalizerThread))
        {
            s_threadFinalizerStatus = ThreadFinalizerStatus.Running;
        }
        else
        {
            Serial.WriteString("[GC] WARNING: finalizer thread did not start, finalizers run on the collecting thread\n");
            s_threadFinalizerStatus = ThreadFinalizerStatus.Stopped;
        }

        monitor.SignalAll();
    }

    /// <summary>
    /// Stops the finalizer thread, the setter of <see cref="ThreadedFinalizer"/> turning it off,
    /// and returns once the thread has exited. Its current pass ends first.
    /// </summary>
    private static void StopFinalizerThread()
    {
        Monitor? monitor = s_finalizerMonitor;
        if (monitor is null)
        {
            return;
        }

        // From a finalizer: the thread would wait for its own exit
        if (IsOnFinalizerThread())
        {
            Serial.WriteString("[GC] WARNING: the finalizer thread cannot stop itself, ThreadedFinalizer stays on\n");
            return;
        }

        monitor.Acquire();

        while (s_threadFinalizerStatus == ThreadFinalizerStatus.Starting)
        {
            monitor.Wait();
        }

        if (s_threadFinalizerStatus != ThreadFinalizerStatus.Running)
        {
            // already Stopping/Exited/Stopped
            monitor.Release();
            return;
        }

        s_threadFinalizerStatus = ThreadFinalizerStatus.Stopping;
        monitor.SignalAll();

        monitor.Acquire();
        while (s_threadFinalizerStatus != ThreadFinalizerStatus.Exited)
        {
            monitor.Wait();
        }

        s_finalizerThread = null;
        s_threadFinalizerStatus = ThreadFinalizerStatus.Stopped;
        monitor.SignalAll();
    }

    /// <summary>
    /// Whether the calling thread is the finalizer thread. False while there is none: without
    /// the scheduler both it and the current thread are null, which is no finalizer thread.
    /// </summary>
    private static bool IsOnFinalizerThread()
    {
        SchedulerThread? finalizerThread = s_finalizerThread;
        return finalizerThread is not null
            && ReferenceEquals(SchedulerManager.CurrentCpuState?.CurrentThread, finalizerThread);
    }
}
