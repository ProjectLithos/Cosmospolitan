// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using KernelHeap = Cosmos.Kernel.Core.Memory.Heap.Heap;

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>
/// Diagnostic view of the kernel's physical-memory and garbage-collector
/// statistics, plus a forced collection. Every figure is a property, and
/// each is a plain field read with no allocation, so they are safe to poll
/// from a monitor loop at display refresh rate. The two collector counters
/// are read independently rather than as a pair, so a collection landing
/// between two reads shows up in one of them and not the other.
/// Managed-heap figures beyond these counters come from the BCL
/// (<see cref="global::System.GC.GetGCMemoryInfo()"/>).
/// </summary>
public static partial class MemoryDiagnostics
{
    /// <summary>
    /// Size of a physical page in bytes.
    /// </summary>
    public static ulong PageSizeBytes => PageAllocator.PageSize;

    /// <summary>
    /// Total number of physical pages managed by the page allocator.
    /// </summary>
    public static ulong TotalPages => PageAllocator.TotalPageCount;

    /// <summary>
    /// Number of physical pages currently free.
    /// </summary>
    public static ulong FreePages => PageAllocator.FreePageCount;

    /// <summary>Physical pages cleared on release since boot.</summary>
    public static ulong ScrubbedPages => PageAllocator.ScrubbedPages;

    /// <summary>Invalid releases rejected since boot.</summary>
    public static ulong RejectedFrees => PageAllocator.RejectedFrees;

    /// <summary>Currently allocated registry slots for process and member snapshots.</summary>
    public static int ProcessCapacity =>
        SchedulerManager.ProcessCapacity;

    /// <summary>Start an event-driven worker process. Status 1 means ready.</summary>
    public static uint StartWorkers(int count, out ulong pid) =>
        OfflineAddressSpace.StartWorkers(count, out pid);

    /// <summary>Ask every worker to verify a new shared token. Status 1 means success.</summary>
    public static uint PingWorkers(ulong pid) =>
        OfflineAddressSpace.ControlWorkers(pid, false);

    /// <summary>Request shutdown and await page reclamation. Status 1 means complete.</summary>
    public static uint StopWorkers(ulong pid) =>
        OfflineAddressSpace.ControlWorkers(pid, true);

    /// <summary>Read current and peak counts and completed process lifetimes.</summary>
    public static void RegistryTotals(out int current, out int peak, out int members, out int peakMembers, out ulong completed) =>
        SchedulerManager.RegistryTotals(out current, out peak, out members, out peakMembers, out completed);

    /// <summary>Read one live process slot. Runtime is charged CPU time in nanoseconds.</summary>
    public static bool ProcessSnapshot(int index, out ulong pid, out int members, out ulong pages, out ulong runtime, out bool stopping) =>
        SchedulerManager.ProcessSnapshot(index, out pid, out members, out pages, out runtime, out stopping);

    /// <summary>Read one process member slot. Runtime is in nanoseconds.</summary>
    public static bool MemberSnapshot(ulong pid, int slot, out uint tid, out uint cpu, out ulong runtime, out uint resumes, out bool active) =>
        SchedulerManager.MemberSnapshot(pid, slot, out tid, out cpu, out runtime, out resumes, out active);

    /// <summary>Check process identity, shared pages and final-member reclamation.</summary>
    /// <returns>1 for two verified lifetimes or a diagnostic status.</returns>
    public static uint TestProcessLifetime() => OfflineAddressSpace.ProbeProcess();

    /// <summary>Visit every scheduler CPU and return with the same private page and thread.</summary>
    /// <returns>1 after successful migration and detach, otherwise a diagnostic status.</returns>
    public static uint TestRootMigration() => OfflineAddressSpace.ProbeMigration();

    /// <summary>Verify two simultaneous scheduler-owned x64 roots at the same virtual address.</summary>
    /// <returns>1 on success, otherwise the worker or coordination status.</returns>
    public static uint TestRootPair() => OfflineAddressSpace.ProbePair();

    /// <summary>Bind a private x64 root to the calling diagnostic worker across scheduler dispatch.</summary>
    /// <returns>1 for a verified resume and detach, or a diagnostic status code.</returns>
    public static uint TestScheduledRoot() => OfflineAddressSpace.ProbeScheduledRoot();

    /// <summary>Run the synchronous, single-CPU x64 root-switch diagnostic.</summary>
    /// <returns>1 on success, 2 for unsupported paging, 4 for a busy slot, otherwise a failure code.</returns>
    public static uint TestRootSwitch() => OfflineAddressSpace.ProbeRoots();

    /// <summary>Check offline x64 page tables without changing the active CPU root.</summary>
    public static bool TestAddressSpaces() => OfflineAddressSpace.SelfTest();

    /// <summary>Exercise independent page accounts and automatic reclamation.</summary>
    public static bool TestPageOwnership() => ProcessPageAccount.SelfTest();

    /// <summary>
    /// Total usable RAM in bytes, as reported by the bootloader memory map.
    /// </summary>
    public static ulong RamSizeBytes => PageAllocator.RamSize;

    /// <summary>
    /// Percentage of time spent in the garbage collector during the most
    /// recent collection window, from 0 to 100.
    /// </summary>
    public static int GcTimePercent => GarbageCollector.GetLastGCPercentTimeInGC();

    /// <summary>
    /// Number of collections the kernel collector has run since boot.
    /// </summary>
    public static int TotalCollections => GarbageCollector.GetCollectionIndex();

    /// <summary>
    /// Number of objects the sweep phase has freed since boot, summed over
    /// every collection.
    /// </summary>
    public static int TotalObjectsFreed => GarbageCollector.GetTotalObjectsFreed();

    /// <summary>
    /// Forces an immediate garbage collection and returns the number of
    /// objects freed. Unlike <see cref="global::System.GC.Collect()"/>,
    /// the count of freed objects is reported back to the caller.
    /// </summary>
    /// <returns>Number of objects freed by the collection.</returns>
    public static int Collect()
    {
        return KernelHeap.Collect();
    }
}
