// BSD-3-Clause. Scheduler-owned initial state for a prepared application.
namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>An inactive, validated application image. This is not a runnable thread.</summary>
internal sealed class ApplicationLaunchContext
{
    private readonly ulong[] _registers;

    internal ApplicationLaunchContext(ulong root, ulong[] registers)
    {
        Root = root;
        _registers = (ulong[])registers.Clone();
    }

    internal ulong Root { get; }
    internal global::System.ReadOnlySpan<ulong> Registers => _registers;
}
