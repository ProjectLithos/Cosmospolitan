using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Runtime.ExceptionHandling;

/// <summary>Kernel services for the shared exception dispatcher.</summary>
internal static unsafe partial class ExceptionHelper
{
    // Assembly funclet callers - use nint for object reference since P/Invoke doesn't support object.
    [LibraryImport("*", EntryPoint = "RhpCallCatchFunclet")]
    [SuppressGCTransition]
    private static partial void* RhpCallCatchFunclet(nint exceptionPtr, void* handlerAddress, void* pRegDisplay, void* pExInfo);

    [LibraryImport("*", EntryPoint = "RhpCallFilterFunclet")]
    [SuppressGCTransition]
    private static partial nint RhpCallFilterFunclet(nint exceptionPtr, void* filterAddress, void* pRegDisplay);

    [LibraryImport("*", EntryPoint = "RhpCallFinallyFunclet")]
    [SuppressGCTransition]
    private static partial void RhpCallFinallyFunclet(void* handlerAddress, void* pRegDisplay);

    // The dispatcher's state for the boot code, before it is a scheduler thread (see State).
    private static ExceptionDispatchState s_bootState;

    /// <summary>
    /// The dispatcher's state for the running thread: the scheduler thread's own once one runs,
    /// the boot code's before. A thread throws, unwinds and catches on its own stack, so its
    /// ExInfo chain, its dispatch guard and the funclets running on it are its own; shared, a
    /// thread preempted inside a dispatch made the next thread's throw a "recursive" one, and a
    /// <c>throw;</c> rethrew whichever thread had thrown last (valentinbreiz/nativeaot-patcher#440).
    /// </summary>
    internal static ref ExceptionDispatchState State
    {
        get
        {
            if (CosmosFeatures.SchedulerEnabled && SchedulerManager.CurrentCpuState?.CurrentThread is { } current)
            {
                return ref current.GetExceptionDispatchState();
            }

            return ref s_bootState;
        }
    }

    /// <summary>
    /// Fail fast - terminate the system.
    /// </summary>
    public static void FailFast(string message, Exception? exception = null)
    {
        Serial.WriteString("[FAILFAST] ");
        Serial.WriteString(message);
        Serial.WriteString("\n");

        if (exception is not null)
        {
            Serial.WriteString("Exception: ");
            Serial.WriteString(exception.Message);
            Serial.WriteString("\n");
            if (exception.StackTrace is not null)
            {
                Serial.WriteString("Stack Trace:\n");
                Serial.WriteString(exception.StackTrace);
                Serial.WriteString("\n");
            }
        }

        // Halt the system - infinite loop.
        while (true) { }
    }
}
