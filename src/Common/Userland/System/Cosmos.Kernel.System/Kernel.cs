// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Hosting;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Sessions;
using CoreGC = Cosmos.Kernel.Core.Memory.GarbageCollector.GarbageCollector;

namespace Cosmos.Kernel.System;

/// <summary>
/// Base class for all Cosmos user kernels.
/// Provides the <see cref="BeforeRun"/>/<see cref="Run"/>/<see cref="AfterRun"/> lifecycle pattern.
/// </summary>
public abstract partial class Kernel
{
    /// <summary>
    /// The running kernel: the instance the generated entry point registered
    /// before calling its <see cref="Start"/>, or <see langword="null"/>
    /// before then. Code that runs from <see cref="Start"/> onwards,
    /// <see cref="OnBoot"/>, <see cref="BeforeRun"/> and <see cref="Run"/>
    /// included, always sees one, so static code with no instance at hand
    /// reaches the kernel here, for example to call <see cref="Stop"/>. The
    /// kernel's own constructor runs before the registration and sees
    /// <see langword="null"/>.
    /// </summary>
    public static Kernel? Current { get; internal set; }

    /// <summary>True once <see cref="BeforeRun"/> has completed and the main loop is active.</summary>
    protected bool Started { get; private set; }

    private volatile bool _stopped;

    /// <summary>
    /// True once <see cref="Stop"/> has been called. The Run loop exits after
    /// the current <see cref="Run"/> returns; call <see cref="Stop"/> to end
    /// the kernel, this is the read side of it.
    /// </summary>
    protected bool Stopped
    {
        get => _stopped;
        private set => _stopped = value;
    }

    /// <summary>Constructs a new Kernel instance.</summary>
    public Kernel()
    {
        Serial.WriteString("[Kernel] Constructing Cosmos.Kernel.System.Kernel instance\n");
    }

    /// <summary>
    /// Starts the kernel lifecycle. Called by the generated entry point.
    /// Interrupts are enabled, the finalizer thread is started when its
    /// switch is on, and the driver stage runs first, returning
    /// once every node, the children a bus driver published from its probe
    /// included, has been offered, so <see cref="OnBoot"/> and everything
    /// after it see the devices the kernel's drivers bound; a kernel that
    /// overrides this method owns that whole sequence.
    /// </summary>
    public virtual void Start()
    {
        Serial.WriteString("[Kernel] Starting kernel...\n");

        if (InterruptManager.IsEnabled)
        {
            Serial.WriteString("[Kernel] Enabling interrupts...\n");
            InternalCpu.EnableInterrupts();
        }

        BootTiming.Mark("Interrupt setup complete");

        // Finalizers on a thread of their own, as in .NET, rather than on the
        // thread that collected or allocated next, which may hold a plain
        // SpinLock a finalizer needs (KernelConsole allocates under its lock).
        if (Core.CosmosFeatures.FinalizerThreadEnabled)
        {
            Serial.WriteString("[Kernel] Starting the finalizer thread...\n");
            CoreGC.ThreadedFinalizer = true;
        }

        BootTiming.Mark("Finalizer setup complete");

        // The driver stage offers every node and its children before OnBoot.
        Serial.WriteString("[Kernel] Starting drivers...\n");
        new MonolithicDriverHost().Start();
        BootTiming.Mark("Driver initialization complete");
        Serial.WriteString("[Kernel] Calling OnBoot()...\n");

        OnBoot();
        BootTiming.Mark("OnBoot complete");
        EarlyGop.Enabled = false;

        Serial.WriteString("[Kernel] Calling BeforeRun()...\n");
        BeforeRun();
        BootTiming.Mark("BeforeRun complete");
        Started = true;

        Serial.WriteString("[Kernel] Entering main loop...\n");

        // A routed local console already has a latched InputSignal supplied
        // by the keyboard ISR. The boot thread is the scheduler's idle
        // fallback, so it cannot park on that signal. Run the interactive
        // lifecycle on an ordinary thread instead. Kernels that did not
        // establish session routing keep the original execution context.
        if (!Stopped && KernelFeatures.Scheduler && SessionManager.IsRoutingKeyboard)
        {
            if (!TryRunScheduledMainLoop())
            {
                Serial.WriteString("[Kernel] Scheduled main loop unavailable; retaining boot-thread recovery path\n");
                RunMainLoop();
            }
        }
        else
        {
            RunMainLoop();
        }

        Serial.WriteString("[Kernel] Main loop exited, calling AfterRun()...\n");
        AfterRun();

        // Halt the CPU to prevent returning to NativeAOT shutdown sequence.
        Serial.WriteString("[Kernel] Halting CPU...\n");
        while (true)
        {
            InternalCpu.Halt();
        }
    }

    /// <summary>
    /// Runs the original lifecycle loop in its selected execution context.
    /// Stop requests take effect between Run calls as before.
    /// </summary>
    private void RunMainLoop()
    {
        while (!Stopped)
        {
            Serial.WriteString("[Kernel] Calling Run()...\n");
            Run();
            Serial.WriteString("[Kernel] Run() returned\n");
        }
    }

    /// <summary>
    /// Starts the main loop once and leaves the boot CPU's idle thread free
    /// to halt. The idle continuation never reads a keyboard queue. It only
    /// observes lifecycle completion after being scheduled, and calls
    /// AfterRun on the boot thread after the worker has finished its body.
    /// </summary>
    private bool TryRunScheduledMainLoop()
    {
        int completed = 0;
        if (!KernelThread.TryStart(() =>
        {
            try
            {
                SchedulerThread? current = SchedulerManager.CurrentCpuState?.CurrentThread;
                if (current is null || current.IsIdle)
                {
                    Serial.WriteString("[Kernel] Main loop refused: no ordinary scheduler thread\n");
                    Stop();
                    return;
                }

                // Default session selection already resolves this thread to
                // tty1, without borrowing any virtual console's session.
                Serial.WriteString("[Kernel] Primary main loop scheduler thread ID=");
                Serial.WriteNumber(current.Id);
                Serial.WriteString("; input waits can block\n");
                RunMainLoop();
            }
            catch (Exception exception)
            {
                Serial.WriteString($"[Kernel] Scheduled main loop failed: {exception.Message}\n");
                Stop();
            }
            finally
            {
                Volatile.Write(ref completed, 1);
            }
        }, out SchedulerThread? worker))
        {
            return false;
        }

        // The worker is created on CPU 0 by the existing KernelThread helper.
        // Do not block the idle thread, which is required by the scheduler.
        // A forcibly terminated main thread cannot strand the lifecycle.
        while (Volatile.Read(ref completed) == 0 && worker.State != SchedulerThreadState.Dead)
        {
            InternalCpu.Halt();
        }

        if (Volatile.Read(ref completed) == 0)
        {
            Serial.WriteString("[Kernel] Primary main loop terminated before completing its body\n");
            Stop();
        }

        return true;
    }

    /// <summary>
    /// Called once during boot, before <see cref="BeforeRun"/>, with interrupts enabled
    /// and the driver stage complete. The default brings up the graphical
    /// <see cref="KernelConsole"/>, which is what makes <c>Console.WriteLine</c>
    /// draw to the screen; every other subsystem is already up by this point,
    /// since the library initializer wires the managers to the HAL before any
    /// managed code runs. Override to customize system initialization.
    /// </summary>
    protected virtual void OnBoot()
    {
        Serial.WriteString("[Kernel] OnBoot() called\n");

        if (Core.CosmosFeatures.GraphicsEnabled)
        {
            Serial.WriteString("[Kernel] Initializing KernelConsole...\n");
            if (KernelConsole.Initialize())
            {
                Serial.WriteString("[Kernel] KernelConsole initialized: ");
                Serial.WriteNumber((ulong)KernelConsole.Default.Cols);
                Serial.WriteString("x");
                Serial.WriteNumber((ulong)KernelConsole.Default.Rows);
                Serial.WriteString(" chars\n");
            }
            else
            {
                Serial.WriteString("[Kernel] WARNING: KernelConsole initialization failed!\n");
            }
        }
        else
        {
            Serial.WriteString("[Kernel] Graphics disabled via feature switch.\n");
        }
    }

    /// <summary>
    /// Called once before the main loop starts.
    /// Override to perform one-time setup.
    /// </summary>
    protected virtual void BeforeRun()
    {
    }

    /// <summary>
    /// Called repeatedly in the main loop.
    /// Override to implement your kernel's main logic.
    /// </summary>
    protected abstract void Run();

    /// <summary>
    /// Called once after the main loop exits.
    /// Override to perform cleanup.
    /// </summary>
    protected virtual void AfterRun()
    {
    }

    /// <summary>Signals the kernel to stop the main loop.</summary>
    public void Stop()
    {
        Stopped = true;
    }
}
