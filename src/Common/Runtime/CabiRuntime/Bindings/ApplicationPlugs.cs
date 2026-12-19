// BSD-3-Clause. Application-only BCL adapters; never use the kernel plug set.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.Core.Runtime;
using Internal.Runtime;

namespace Cosmospolitan.CabiRuntime;

[Plug("Internal.Runtime.CompilerHelpers.StartupCodeHelpers")]
internal static class StartupPlug
{
    [PlugMember]
    public static void RunModuleInitializers() => ManagedModule.RunModuleInitializers();
    [PlugMember]
    internal static int GetLoadedModules(TypeManagerHandle[] outputModules) => ManagedModule.GetLoadedModules(outputModules);
}

[Plug(typeof(Console))]
internal static class ConsolePlug
{
    [PlugMember]
    public static void Write(string? value) => Output(value, false);
    [PlugMember]
    public static void WriteLine(string? value) => Output(value, true);
    [PlugMember]
    public static void WriteLine() => Output(null, true);
    private static void Output(string? value, bool newline)
    {
        if (!NativeAotExecutionHost.TryWriteConsole(value, newline)) { throw new IOException("CABI console write failed or requires unsupported text encoding."); }
    }
}

[Plug(typeof(Stopwatch))]
internal static unsafe partial class StopwatchPlug
{
    [PlugMember]
    public static long GetTimestamp()
    {
        ulong nanoseconds = 0;
        if (ReadTimestamp(&nanoseconds) != 0 || nanoseconds > long.MaxValue)
        {
            NativeAotExecutionHost.FailFast("Monotonic clock unavailable.");
        }
        return (long)nanoseconds;
    }
    [PlugMember]
    public static long GetFrequency() => 1_000_000_000;
    // Frequency and IsHighResolution are fields in the target CoreLib.
    // Its static initializer uses the patched GetFrequency method.
    [LibraryImport("*", EntryPoint = "cabi_runtime_monotonic")]
    [SuppressGCTransition]
    private static partial long ReadTimestamp(ulong* value);
}

// CoreLib's eager WaitSubsystem constructor needs a process-local monitor.
// Do not resolve Linux libSystem.Native or import the kernel scheduler.
[Plug("Interop/Sys")]
internal static partial class ApplicationMonitorPlug
{
    [PlugMember] internal static IntPtr LowLevelMonitor_Create() => Create();
    [PlugMember] internal static void LowLevelMonitor_Destroy(IntPtr monitor) => Destroy(monitor);
    [PlugMember] internal static void LowLevelMonitor_Acquire(IntPtr monitor) => Acquire(monitor);
    [PlugMember] internal static void LowLevelMonitor_Release(IntPtr monitor) => Release(monitor);
    [PlugMember] internal static void LowLevelMonitor_Signal_Release(IntPtr monitor) => Release(monitor);
    [PlugMember] internal static void LowLevelMonitor_Wait(IntPtr monitor) => Wait(monitor);
    [PlugMember] internal static bool LowLevelMonitor_TimedWait(IntPtr monitor, int timeoutMilliseconds) =>
        TimedWait(monitor, timeoutMilliseconds) != 0;
    [LibraryImport("*", EntryPoint = "cabi_monitor_create")]
    [SuppressGCTransition] private static partial IntPtr Create();
    [LibraryImport("*", EntryPoint = "cabi_monitor_destroy")]
    [SuppressGCTransition] private static partial void Destroy(IntPtr monitor);
    [LibraryImport("*", EntryPoint = "cabi_monitor_acquire")]
    [SuppressGCTransition] private static partial void Acquire(IntPtr monitor);
    [LibraryImport("*", EntryPoint = "cabi_monitor_release")]
    [SuppressGCTransition] private static partial void Release(IntPtr monitor);
    [LibraryImport("*", EntryPoint = "cabi_monitor_wait")]
    [SuppressGCTransition] private static partial void Wait(IntPtr monitor);
    [LibraryImport("*", EntryPoint = "cabi_monitor_timed_wait")]
    [SuppressGCTransition] private static partial int TimedWait(IntPtr monitor, int milliseconds);
}
