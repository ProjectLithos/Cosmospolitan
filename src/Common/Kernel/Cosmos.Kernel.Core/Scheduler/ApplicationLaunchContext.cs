// BSD-3-Clause. Scheduler-owned initial state for a prepared application.
namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>An inactive, validated application image. This is not a runnable thread.</summary>
internal sealed class ApplicationLaunchContext
{
    private readonly ulong[] _registers;

    internal ApplicationLaunchContext(ulong root, ulong[] registers, bool console, bool input, bool diagnostic = false)
    {
        Root = root;
        _registers = (ulong[])registers.Clone();
        Handles = new ApplicationHandles(console, input, diagnostic);
    }

    // One inactive thread in this development profile. Native handoff state
    // is private to the kernel; never expose the array or its address to user mode.
    internal ulong[] DeferredCall { get; } = new ulong[22];

    // Required by this image; deliberately distinct from operational ABI flags.
    internal ulong RequiredFeatures { get; init; }
    internal ApplicationHandles Handles { get; }
    internal ulong Root { get; }
    internal global::System.ReadOnlySpan<ulong> Registers => _registers;
}
