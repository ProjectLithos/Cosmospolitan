using System.Threading;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>One process lifetime. Membership and termination are guarded by the scheduler lock.</summary>
internal sealed class ProcessRecord
{
    internal ProcessRecord(ProcessPageAccount account, ulong first, ulong second, ulong leaf)
    {
        Account = account;
        First = first;
        Second = second;
        Leaf = leaf;
    }

    // Application roots are deliberately kept separate from diagnostic roots.
    // No diagnostic worker or existing managed thread may activate this image.
    internal ApplicationLaunchContext? Application { get; init; }

    internal sealed class Channel
    {
        internal InterruptEvent Wake { get; } = new();
        internal InterruptEvent Reply { get; } = new();
        internal object? Work { get; set; }
        internal ulong Root { get; init; }
        internal uint Slot { get; set; }
        internal uint Status { get; set; }
        internal ulong Sequence { get; set; }
    }

    internal Channel[]? Workers { get; init; }
    internal int Index { get; set; }
    internal ulong PeakPages { get; set; }
    internal ulong ExitedNs { get; set; }
    internal InterruptEvent Closed { get; } = new();
    private int _stopRequested;
    private int _busy;
    internal bool TryAcquire() => Interlocked.CompareExchange(ref _busy, 1, 0) == 0;
    internal void Release() => Volatile.Write(ref _busy, 0);
    internal bool StopRequested => Volatile.Read(ref _stopRequested) != 0;
    internal void RequestStop() => Volatile.Write(ref _stopRequested, 1);
    internal ProcessPageAccount.Run? Data { get; init; }
    internal ulong Token { get; set; }

    internal ProcessPageAccount Account { get; }
    internal ulong First { get; }
    internal ulong Second { get; }
    internal ulong Leaf { get; }
    internal ulong Id { get; set; }
    internal int Members { get; set; }
    internal bool Stopping { get; set; }
    internal bool Claimed { get; set; }
}
