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
