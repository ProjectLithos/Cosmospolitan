namespace Cosmos.Kernel.Core.Scheduler.Stride;

/// <summary>
/// Stride scheduler per-CPU extension data.
/// </summary>
internal class StrideCpuData
{
    /// <summary>
    /// Sum of tickets in run queue.
    /// </summary>
    public ulong TotalTickets { get; internal set; }

    /// <summary>
    /// Global virtual time.
    /// </summary>
    public ulong GlobalPass { get; internal set; }

    /// <summary>
    /// Timestamp of last global pass update.
    /// </summary>
    public ulong LastPassUpdate { get; internal set; }

    /// <summary>
    /// Run queue sorted by pass. The manager replaces it alongside the
    /// registry before a tick could require an allocation.
    /// </summary>
    public List<SchedulerThread> RunQueue { get; internal set; } = new(SchedulerManager.Threads?.Length ?? 0);
}
