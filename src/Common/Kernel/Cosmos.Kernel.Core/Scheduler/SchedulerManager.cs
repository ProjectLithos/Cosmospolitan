using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using SysThread = System.Threading.Thread;

namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>
/// Manages scheduler lifecycle and dispatches to current scheduler.
/// </summary>
[Experimental(Experimentals.SchedulerSeamDiagId)]
public static class SchedulerManager
{

    private static IScheduler? s_currentScheduler;
    private static PerCpuState[]? s_cpuStates;
    private static uint s_cpuCount;
    private static SpinLock s_globalLock;
    private static bool s_enabled;
    private static uint s_nextThreadId;

    // Independent address-space owners. Published slots need no allocation
    // on the interrupt path. Mutations are serialized by s_globalLock.
    private struct RootBinding
    {
        internal SchedulerThread? Owner { get; set; }
        internal bool Active { get; set; }
        internal bool Failed { get; set; }
        internal bool Transferring { get; set; }
        internal uint Destination { get; set; }
        internal ulong StartNs { get; set; }
        internal uint Resumes { get; set; }
        internal ulong Root { get; set; }
        internal ulong Leaf { get; set; }
        internal DiagnosticRootNative? Native { get; set; }
        internal ProcessRecord? Process { get; set; }
    }

    private static RootBinding[] s_roots = null!;
    private static ProcessRecord?[] s_processes = null!;
    private static ulong s_completedProcesses;
    private static int s_processCount;
    private static int s_peakProcesses;
    private static int s_peakMembers;
    private static int s_members;
    private static int s_boundRoots;

    private static ulong s_lastPid;

    internal static bool RegisterProcess(ProcessRecord process)
    {
        while (true)
        {
            EnsureRegistryRoom();
            using var gate = s_globalLock.AcquireIrqSafe();
            if (process.Id != 0 || process.Stopping || s_lastPid == ulong.MaxValue)
            {
                return false;
            }

            for (int i = 0; i < s_processes.Length; i++)
            {
                if (s_processes[i] != null)
                {
                    continue;
                }

                process.Index = i;
                process.PeakPages = process.Account.Pages;
                process.Id = ++s_lastPid;
                s_processes[i] = process;
                s_processCount++;
                if (s_processCount > s_peakProcesses)
                {
                    s_peakProcesses = s_processCount;
                }

                return true;
            }

            // Another creator filled the last slot before the lock was taken.
        }
    }

    // A close request prevents new members. Only the last departing member
    // can claim cleanup. Run the page scrub outside the scheduler lock.
    private static bool ClaimCleanup(ProcessRecord process)
    {
        if (!process.Stopping || process.Members != 0 || process.Claimed)
        {
            return false;
        }

        process.Claimed = true;
        return true;
    }

    private static void FinishProcess(ProcessRecord process)
    {
        process.Account.Close(process, CompleteProcessExit);
    }

    private static void CompleteProcessExit(ProcessRecord process)
    {
        using (s_globalLock.AcquireIrqSafe())
        {
            if (process.Id != 0 && s_processes[process.Index] == process)
            {
                s_processes[process.Index] = null;
                s_processCount--;
                s_completedProcesses++;
            }
        }

        process.Closed.Signal();
    }

    internal static int ProcessCapacity => s_processes?.Length ?? 0;

    internal static ProcessRecord? CurrentMemoryOwner()
    {
        using (s_globalLock.AcquireIrqSafe())
        {
            SchedulerThread? thread = CurrentCpuState?.CurrentThread;
            if (thread == null || thread.AddressSlotPlusOne == 0) { return null; }
            int index = thread.AddressSlotPlusOne - 1;
            ref RootBinding binding = ref s_roots[index];
            return binding.Owner == thread ? binding.Process : null;
        }
    }

    internal static ProcessRecord? FindProcess(ulong pid)
    {
        using (s_globalLock.AcquireIrqSafe())
        {
            foreach (ProcessRecord? item in s_processes)
            {
                if (item != null && item.Id == pid)
                {
                    return item;
                }
            }

            return null;
        }
    }

    internal static void RegistryTotals(out int current, out int peak, out int members,
        out int peakMembers, out ulong completed)
    {
        using (s_globalLock.AcquireIrqSafe())
        {
            current = s_processCount;
            peak = s_peakProcesses;
            members = s_members;
            peakMembers = s_peakMembers;
            completed = s_completedProcesses;
        }
    }

    internal static bool ProcessSnapshot(int index, out ulong pid, out int members,
        out ulong pages, out ulong runtime, out bool stopping)
    {
        pid = pages = runtime = 0;
        members = 0;
        stopping = false;
        using (s_globalLock.AcquireIrqSafe())
        {
            if ((uint)index >= (uint)s_processes.Length || s_processes[index] is not ProcessRecord process)
            {
                return false;
            }

            pid = process.Id;
            members = process.Members;
            // Registration precedes demand allocations and later releases.
            pages = process.Account.Pages;
            stopping = process.Stopping;
            runtime = process.ExitedNs;
            foreach (RootBinding item in s_roots)
            {
                if (item.Process == process && item.Owner != null)
                {
                    runtime += item.Owner.TotalRuntime - item.StartNs;
                }
            }

            return true;
        }
    }

    internal static bool MemberSnapshot(ulong pid, int slot, out uint tid, out uint cpu,
        out ulong runtime, out uint resumes, out bool active)
    {
        tid = cpu = resumes = 0;
        runtime = 0;
        active = false;
        using (s_globalLock.AcquireIrqSafe())
        {
            if ((uint)slot >= (uint)s_roots.Length)
            {
                return false;
            }

            RootBinding item = s_roots[slot];
            if (item.Process == null || item.Process.Id != pid || item.Owner == null)
            {
                return false;
            }

            tid = item.Owner.Id;
            cpu = item.Owner.CpuId;
            runtime = item.Owner.TotalRuntime - item.StartNs;
            resumes = item.Resumes;
            active = item.Active;
            return true;
        }
    }

    internal static void StopProcess(ProcessRecord process)
    {
        bool reclaim;
        using (s_globalLock.AcquireIrqSafe())
        {
            process.Stopping = true;
            reclaim = ClaimCleanup(process);
        }

        if (reclaim)
        {
            FinishProcess(process);
        }
    }

    internal static bool CheckProcessPage(ProcessRecord process, uint slot, int members, ulong token)
    {
        using (s_globalLock.AcquireIrqSafe())
        {
            ref RootBinding binding = ref s_roots[slot];
            return binding.Process == process && binding.Owner == CurrentCpuState?.CurrentThread &&
                (members < 0 || process.Members == members) && binding.Active && !binding.Failed &&
                binding.Native!.ReadProcess(GetCurrentCpuId(), slot, process.Id, token) == 1;
        }
    }

    internal static uint BindDiagnosticRoot(ulong root, ulong leaf, uint slot, ProcessRecord? process = null)
    {
        if (!InternalCpu.InterruptsEnabled || !s_enabled)
        {
            return 6;
        }

        DiagnosticRootNative native = new();
        using (s_globalLock.AcquireIrqSafe())
        {
            uint cpu = GetCurrentCpuId();
            SchedulerThread? owner = GetCpuState(cpu)?.CurrentThread;
            ProcessRecord.Channel? channel = null;
            if (process?.Workers is ProcessRecord.Channel[] workers)
            {
                if (slot >= workers.Length)
                {
                    return 13;
                }

                channel = workers[slot];
                // Services use the highest vacant slot. No slot is reserved.
                int free = s_roots.Length - 1;
                while (free >= 0 && s_roots[free].Owner != null)
                {
                    free--;
                }

                if (free < 0)
                {
                    return 6;
                }

                slot = (uint)free;
            }

            if (slot >= s_roots.Length)
            {
                return 6;
            }

            ref RootBinding binding = ref s_roots[slot];
            if (!s_enabled || s_currentScheduler is not Stride.StrideScheduler ||
                binding.Owner != null || owner == null || owner.IsIdle || owner.CpuId != cpu ||
                owner.State != SchedulerThreadState.Running || owner.AddressSlotPlusOne != 0 ||
                (owner.Flags & (SchedulerThreadFlags.Managed | SchedulerThreadFlags.Pinned)) != SchedulerThreadFlags.Managed)
            {
                return 6;
            }

            if (process != null && (process.Id == 0 || process.Stopping || process.Leaf != leaf ||
                root != (channel?.Root ?? (slot == 0 ? process.First : process.Second))))
            {
                return 13;
            }

            foreach (RootBinding other in s_roots)
            {
                bool shared = process != null && process == other.Process;
                if (other.Owner != null && (root == other.Root || (!shared && leaf == other.Leaf) ||
                    root == other.Leaf || leaf == other.Root))
                {
                    return 3;
                }
            }

            uint result = process == null
                ? native.Bind(root, leaf, cpu, slot)
                : native.BindProcess(root, leaf, cpu, slot, process.Id);
            if (result == 1)
            {
                owner.Flags |= SchedulerThreadFlags.Pinned;
                owner.AddressSlotPlusOne = (int)slot + 1;
                binding = new RootBinding
                {
                    Owner = owner,
                    Active = true,
                    Root = root,
                    Leaf = leaf,
                    Process = process,
                    StartNs = owner.TotalRuntime,
                    Native = native,
                };
                channel?.Slot = slot;

                if (process != null)
                {
                    process.Members++;
                    s_members++;
                    if (s_members > s_peakMembers)
                    {
                        s_peakMembers = s_members;
                    }
                }
                s_boundRoots++;
            }

            return result;
        }
    }

    private static void LeaveRoot(uint cpu, uint slot, ref RootBinding binding)
    {
        if (binding.Active)
        {
            binding.Failed |= binding.Native!.Dispatch(cpu, 0, slot) != 1;
            binding.Active = false;
        }
    }

    private static void EnterRoot(uint cpu, uint slot, ref RootBinding binding)
    {
        if (!binding.Failed)
        {
            if (binding.Transferring)
            {
                binding.Active = cpu == binding.Destination &&
                    binding.Native!.Arrive(binding.Root, binding.Leaf, cpu, slot) == 1;
                binding.Transferring = false;
            }
            else
            {
                binding.Active = binding.Native!.Dispatch(cpu, 1, slot) == 1;
            }

            if (binding.Active)
            {
                binding.Resumes++;
            }
            else
            {
                binding.Failed = true;
            }
        }
    }

    private static void DispatchDiagnosticRoot(uint cpu, SchedulerThread? prev, SchedulerThread next)
    {
        if (s_boundRoots == 0)
        {
            return;
        }

        // Constant time regardless of the number of registered processes.
        if (prev != null && prev.AddressSlotPlusOne != 0)
        {
            uint outgoing = (uint)(prev.AddressSlotPlusOne - 1);
            LeaveRoot(cpu, outgoing, ref s_roots[outgoing]);
        }

        if (next.AddressSlotPlusOne != 0)
        {
            uint incoming = (uint)(next.AddressSlotPlusOne - 1);
            EnterRoot(cpu, incoming, ref s_roots[incoming]);
        }
    }

    private static uint ClearDiagnosticRoot(SchedulerThread owner, out ProcessRecord? cleanup)
    {
        cleanup = null;
        if (owner.AddressSlotPlusOne == 0)
        {
            return 8;
        }

        uint slot = (uint)(owner.AddressSlotPlusOne - 1);
        ref RootBinding binding = ref s_roots[slot];
        if (binding.Owner != owner || (binding.Active && CurrentCpuState?.CurrentThread != owner))
        {
            return 8;
        }

        LeaveRoot(GetCurrentCpuId(), slot, ref binding);
        owner.Flags &= ~SchedulerThreadFlags.Pinned;
        uint status = binding.Resumes == 0 ? 7u : 1u;
        if (binding.Failed)
        {
            status = 5;
        }

        if (binding.Process is ProcessRecord process)
        {
            process.ExitedNs += owner.TotalRuntime - binding.StartNs;
            process.Members--;
            s_members--;
            if (ClaimCleanup(process))
            {
                cleanup = process;
            }
        }

        owner.AddressSlotPlusOne = 0;
        binding = default;
        s_boundRoots--;
        return status;
    }

    // Require a fresh switch-out and resume after both bindings exist.
    internal static bool StartRootObservation(uint slot)
    {
        using (s_globalLock.AcquireIrqSafe())
        {
            ref RootBinding binding = ref s_roots[slot];
            if (s_roots[0].Owner == null || s_roots[1].Owner == null || !binding.Active || binding.Owner != CurrentCpuState?.CurrentThread)
            {
                return false;
            }

            binding.Resumes = 0;
            return true;
        }
    }

    internal static uint UnbindDiagnosticRoot()
    {
        ProcessRecord? cleanup;
        uint status;
        using (s_globalLock.AcquireIrqSafe())
        {
            SchedulerThread? owner = CurrentCpuState?.CurrentThread;
            if (owner == null)
            {
                return 8;
            }

            status = ClearDiagnosticRoot(owner, out cleanup);
        }

        if (cleanup != null)
        {
            FinishProcess(cleanup);
        }
        return status;
    }

    // Global thread registry: tracks ALL live threads across all states
    // (Running, Ready, Blocked, Sleeping). Used by GC to scan all thread stacks.
    // Allocated once at init to avoid heap allocations during GC.
    private static SchedulerThread?[]? s_allThreads;
    private static int s_allThreadCount;

    // Cumulative TotalRuntime of exited non-idle threads. Live-thread runtime
    // disappears from s_allThreads on UnregisterThread, so we move it here to
    // keep GetBusyCpuTimeNs monotonic across thread lifecycle.
    private static ulong s_exitedNonIdleRuntimeNs;

    /// <summary>
    /// The interval the boot path asks the platform to arm the scheduler
    /// timer at, in nanoseconds (10 ms), and the slice the built-in Stride
    /// policy tunes itself against. It is a starting value, not a running
    /// fact: a driver can retune the timer afterwards, so read
    /// <see cref="TickPeriodNs"/> for what the kernel is actually ticking
    /// at. A policy is free to preempt on its own terms and need not treat
    /// either number as its slice.
    /// </summary>
    public const ulong DefaultQuantumNs = 10_000_000;

    /// <summary>
    /// Nanoseconds per millisecond, used to convert sleep timeouts to timestamp units.
    /// Public so other kernel components (e.g. timer drivers) can share the unit conversion.
    /// </summary>
    public const ulong NanosecondsPerMillisecond = 1_000_000UL;

    /// <summary>Timer ticks between debug-live snapshot refreshes (~100ms at 100Hz).</summary>
    private const uint SnapshotRefreshTickInterval = 10;

    /// <summary>Number of initial timer ticks logged to serial, to show at boot that the tick is live.</summary>
    private const uint InitialTickLogCount = 10;

    /// <summary>
    /// Whether scheduler support is compiled into this kernel
    /// (the <c>CosmosEnableScheduler</c> feature switch). Internal: the ring
    /// already publishes this fact as <c>KernelFeatures.Scheduler</c> and
    /// <c>SchedulerDiagnostics.IsSupported</c>, so a policy author reads it there.
    /// </summary>
    internal static bool IsEnabled => CosmosFeatures.SchedulerEnabled;

    /// <summary>
    /// Whether the boot path has built the per-CPU state, which is what
    /// makes the rest of this class usable. Blocking primitives (and
    /// drivers built on them) must check this before touching
    /// <see cref="GetCpuState"/>: with the scheduler feature compiled out,
    /// or before its library initializer runs, there is exactly one
    /// execution context, so callers fall back to spin/polled paths
    /// instead of blocking.
    /// </summary>
    public static bool IsReady => IsEnabled && s_cpuStates is not null;

    private static void ThrowIfDisabled()
    {
        if (!IsEnabled)
        {
            throw new InvalidOperationException("Scheduler support is disabled. Set CosmosEnableScheduler=true in your csproj to enable it.");
        }
    }

    // ========== Initialization ==========

    internal static void Initialize(uint cpuCount)
    {
        ThrowIfDisabled();

        s_cpuCount = cpuCount;
        s_cpuStates = new PerCpuState[cpuCount];

        for (uint i = 0; i < cpuCount; i++)
        {
            s_cpuStates[i] = new PerCpuState { CpuId = i };
        }

        // Boot storage follows discovered CPUs. Subsequent growth is demand driven.
        int initial = checked((int)cpuCount + 1);
        s_roots = new RootBinding[initial];
        s_processes = new ProcessRecord?[initial];
        s_allThreads = new SchedulerThread?[initial];
        s_allThreadCount = 0;

        Runtime.DebugLiveSnapshot.Initialize();
        Runtime.DebugLiveGCSnapshot.Initialize();
        Runtime.DebugLiveMemorySnapshot.Initialize();
    }

    /// <summary>
    /// Installs a scheduling policy. Every live thread moves with it. The
    /// outgoing policy, if any, gets <see cref="IScheduler.OnThreadExit"/>
    /// for each thread it was managing and then
    /// <see cref="IScheduler.ShutdownCpu"/> on every CPU. The incoming policy
    /// gets <see cref="IScheduler.InitializeCpu"/> on every CPU, then
    /// <see cref="IScheduler.OnThreadCreate"/> for each live thread and
    /// <see cref="IScheduler.OnThreadReady"/> for those that were waiting in
    /// a run queue, so no thread is left behind in a run structure that no
    /// longer exists. The whole swap runs with interrupts masked, so no tick
    /// can land in the window where the incoming policy is installed but its
    /// per-CPU state does not exist yet, and every CPU reschedules on its
    /// next interrupt exit so the incoming policy picks from its own queue.
    /// </summary>
    /// <param name="scheduler">Scheduler to install.</param>
    public static void SetScheduler(IScheduler scheduler)
    {
        ThrowIfCpuStateNotInitialized();

        // IRQ-safe, not the plain pair: between the ShutdownCpu loop nulling
        // every per-CPU slot and the InitializeCpu loop refilling them, the
        // installed policy is already the one the timer dispatches to. A tick
        // in that window reaches its hooks with an empty slot, and the
        // outgoing thread can be dropped from a run structure that no longer
        // exists.
        using (s_globalLock.AcquireIrqSafe())
        {
            SchedulerThread?[]? threads = s_allThreads;
            IScheduler? outgoing = s_currentScheduler;

            if (outgoing is not null)
            {
                if (threads is not null)
                {
                    for (int i = 0; i < threads.Length; i++)
                    {
                        SchedulerThread? thread = threads[i];
                        if (thread is null || thread.State == SchedulerThreadState.Dead)
                        {
                            continue;
                        }

                        outgoing.OnThreadExit(s_cpuStates[thread.CpuId], thread);
                    }
                }

                for (uint i = 0; i < s_cpuCount; i++)
                {
                    outgoing.ShutdownCpu(s_cpuStates[i]);
                }
            }

            s_currentScheduler = scheduler;

            for (uint i = 0; i < s_cpuCount; i++)
            {
                scheduler.InitializeCpu(s_cpuStates[i]);
            }

            if (threads is not null)
            {
                // Same hand-over a thread gets at creation: a record first,
                // then a place in the run queue if it is waiting for the CPU.
                // A running thread keeps running and blocked or sleeping ones
                // come back through ReadyThread when they wake, so only the
                // Ready ones are queued here. Without this walk the threads
                // sitting in the outgoing policy's run queue would stay Ready
                // and never be picked again.
                for (int i = 0; i < threads.Length; i++)
                {
                    SchedulerThread? thread = threads[i];
                    if (thread is null || thread.State == SchedulerThreadState.Dead)
                    {
                        continue;
                    }

                    PerCpuState state = s_cpuStates[thread.CpuId];
                    scheduler.OnThreadCreate(state, thread);
                    if (thread.State == SchedulerThreadState.Ready)
                    {
                        scheduler.OnThreadReady(state, thread);
                    }
                }
            }

            for (uint i = 0; i < s_cpuCount; i++)
            {
                s_cpuStates[i]._needReschedule = true;
            }
        }
    }

    // ========== Accessors ==========

    /// <summary>
    /// The installed scheduler, or <see langword="null"/> before
    /// <see cref="SetScheduler"/> has run.
    /// </summary>
    public static IScheduler? Current => s_currentScheduler;

    /// <summary>
    /// Number of CPUs the scheduler manages.
    /// </summary>
    internal static uint CpuCount => s_cpuCount;

    /// <summary>
    /// Returns the scheduling state of a CPU, or <see langword="null"/>
    /// when <see cref="IsReady"/> is false.
    /// </summary>
    /// <param name="cpuId">
    /// CPU to look up. The count is on the ring as
    /// <c>SchedulerDiagnostics.CpuCount</c>; a policy normally takes the state it
    /// needs from its hook parameters instead.
    /// </param>
    /// <exception cref="IndexOutOfRangeException">
    /// <paramref name="cpuId"/> is not a managed CPU and the scheduler is
    /// ready. Before it is ready this returns null for any value.
    /// </exception>
    public static PerCpuState? GetCpuState(uint cpuId)
    {
        PerCpuState[]? states = s_cpuStates;
        return states is not null && cpuId < (uint)states.Length ? states[cpuId] : null;
    }

    /// <summary>
    /// The scheduling state of the CPU running this code, or
    /// <see langword="null"/> when <see cref="IsReady"/> is false. Internal:
    /// a policy is handed the <see cref="PerCpuState"/> it operates on by
    /// every hook, so it never has to ask which CPU it is on.
    /// </summary>
    internal static PerCpuState? CurrentCpuState => GetCpuState(GetCurrentCpuId());

    /// <summary>
    /// Returns the per-CPU state array, or <see langword="null"/> before
    /// initialization.
    /// </summary>
    internal static PerCpuState[]? GetAllCpuStates() => s_cpuStates;

    /// <summary>
    /// Makes <paramref name="idleThread"/> the idle and current thread of a CPU
    /// and registers it. Boot calls this before the first policy is installed:
    /// from here on the CPU has a current thread, so thread statics resolve
    /// and a policy hook may run a class constructor. <see cref="SetScheduler"/>
    /// then hands the thread to the policy like any other live thread.
    /// </summary>
    internal static void SetupIdleThread(uint cpuId, SchedulerThread idleThread)
    {
        ThrowIfCpuStateNotInitialized();

        var state = s_cpuStates[cpuId];
        state.IdleThread = idleThread;
        state.CurrentThread = idleThread;
        while (true)
        {
            EnsureRegistryRoom();
            using var gate = s_globalLock.AcquireIrqSafe();
            if (s_allThreadCount < s_allThreads!.Length)
            {
                RegisterThread(idleThread);
                break;
            }
        }
    }

    /// <summary>
    /// Whether the scheduler is processing timer ticks and preempting
    /// threads. The boot path arms it once the manager, the policy and the
    /// idle threads are all wired, so the first tick cannot race a
    /// half-built scheduler. Surfaced on the ring as
    /// <c>SchedulerDiagnostics.IsRunning</c>.
    /// </summary>
    internal static bool IsRunning
    {
        get => s_enabled;
        set => s_enabled = value;
    }

    /// <summary>
    /// Allocates a new unique thread ID. Atomic: threads are created from any
    /// thread, and a bare increment read by two of them handed out one id twice.
    /// </summary>
    internal static uint AllocateThreadId() => Interlocked.Increment(ref s_nextThreadId) - 1;

    // ========== Thread Entry Dispatch ==========
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "StartThread")]
    private static extern void StartThread(SysThread aThis, IntPtr parameter);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "StopThread")]
    private static extern void StopThread(SysThread aThis, SysThread thread);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_stopped")]
    private static extern ref ManualResetEvent GetStoppedEvent(SysThread thread);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_startException")]
    private static extern ref Exception? GetStartException(SysThread thread);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_WaitInfo")]
    [return: UnsafeAccessorType("System.Threading.WaitSubsystem+ThreadWaitInfo, System.Private.CoreLib")]
    private static extern object GetWaitInfo(SysThread thread);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnThreadExiting")]
    private static extern void OnThreadExiting([UnsafeAccessorType("System.Threading.WaitSubsystem+ThreadWaitInfo, System.Private.CoreLib")] object waitInfo);

    /// <summary>
    /// Stop <paramref name="thread"/> on the managed side from another
    /// thread's context. Mirrors CoreLib's <c>Thread.OnThreadExit</c>, which
    /// cannot be pointed at a thread other than the one it runs on: abandon
    /// the mutexes the thread holds, mark it stopped, and release its
    /// joiners. A thread killed before <c>StartThread</c> ever ran on it is
    /// still unstarted on the managed side, so it takes the path CoreLib
    /// uses for a start that failed: its creator, still inside
    /// <c>Start()</c>, is released and throws a
    /// <see cref="ThreadStartException"/> carrying the reason.
    /// </summary>
    private static void StopManagedThread(SysThread thread)
    {
        if ((thread.ThreadState & global::System.Threading.ThreadState.Unstarted) != 0)
        {
            GetStartException(thread) = new ThreadStateException("The thread was killed before it started.");
            GetStoppedEvent(thread).Set();
            return;
        }

        OnThreadExiting(GetWaitInfo(thread));
        StopThread(null!, thread);
        GetStoppedEvent(thread).Set();
    }

    /// <summary>
    /// <para>
    /// Entry body for newly scheduled threads. Called from
    /// <see cref="Cosmos.Kernel.Core.Bridge.ThreadNative.EntryPointStub"/>,
    /// whose address is passed as the initial RIP / PC to the context-switch
    /// assembly by whoever creates the thread (e.g. SystemNative_CreateThread).
    /// </para>
    ///
    /// This method handles exceptions, marks the thread as exited, and halts. The scheduler will
    /// never re-pick a halted thread; the halt loop is a safety net in case
    /// the exit path ever races with a context switch.
    /// </summary>
    /// <param name="parameter">Generic parameter of the Thread Start, it is decoded based on the <see cref="SchedulerThreadFlags"/> set in the thread.</param>
    internal static void InvokeCurrentThreadStart(IntPtr parameter)
    {
        PerCpuState? cpuState = CurrentCpuState;
        SchedulerThread? currentThread = cpuState?.CurrentThread;

        if (currentThread is null)
        {
            Panic.Halt("No current thread in InvokeCurrentThreadStart");
        }

        uint threadId = currentThread.Id;
        Serial.WriteString("[SCHED] Running thread ");
        Serial.WriteNumber(threadId);
        Serial.WriteString("\n");

        int exitCode = 0;
        if (parameter != IntPtr.Zero)
        {
            try
            {
                Serial.WriteString("[SCHED] Invoking thread entry\n");

                // Evaluate flags, if SchedulerThreadFlags.Managed is set then this thread comes from a managed thread,
                // if not then we assume it's a gc handle holding a delegate.
                if ((currentThread.Flags & SchedulerThreadFlags.Managed) != 0)
                {
                    StartThread(null!, parameter);
                }
                else
                {
                    var handle = GCHandle<Action>.FromIntPtr(parameter);
                    Action start = handle.Target;
                    handle.Dispose();
                    start();
                }
                Serial.WriteString("[SCHED] Thread entry completed\n");
            }
            catch (Exception ex)
            {
                exitCode = 1;
                // Re-query thread ID — locals may be clobbered across the catch funclet.
                PerCpuState? exCpuState = CurrentCpuState;
                uint exThreadId = exCpuState?.CurrentThread?.Id ?? 0;
                Serial.WriteString("[SCHED] Thread ");
                Serial.WriteNumber(exThreadId);
                Serial.WriteString(" threw exception: ");
                Serial.WriteString(ex.Message);
                Serial.WriteString("\n");
            }
        }
        else
        {
            Serial.WriteString("[SCHED] No entry delegate on thread ");
            Serial.WriteNumber(threadId);
            Serial.WriteString("\n");
        }

        // Re-query current thread for exit — locals may be corrupted after the catch funclet.
        PerCpuState? exitCpuState = CurrentCpuState;
        SchedulerThread? exitThread = exitCpuState?.CurrentThread;
        uint exitThreadId = exitThread?.Id ?? 0;

        Serial.WriteString("[SCHED] Thread ");
        Serial.WriteNumber(exitThreadId);
        Serial.WriteString(" exiting with code ");
        Serial.WriteNumber((uint)exitCode);
        Serial.WriteString("\n");

        if (exitThread is not null)
        {
            ExitThread(GetCurrentCpuId(), exitThread);
        }

        // Halt forever — scheduler should not pick this thread again.
        while (true)
        {
            InternalCpu.Halt();
        }
    }

    // ========== Thread Registry (for GC stack scanning) ==========

    /// <summary>
    /// Returns the thread registry array. Safe to call from GC (no allocations).
    /// </summary>
    internal static SchedulerThread?[]? Threads => Volatile.Read(ref s_allThreads);

    /// <summary>
    /// Returns the number of registered threads. Safe to call from GC.
    /// </summary>
    internal static int ThreadCount => s_allThreadCount;

    /// <summary>
    /// Returns the CPU ID currently executing this code path. Single-CPU
    /// today. Internal: a policy is handed the CPU it operates on by every
    /// hook, and a caller holding a <see cref="SchedulerThread"/> reads
    /// <see cref="SchedulerThread.CpuId"/>, which stays correct under SMP where this
    /// constant does not.
    /// TODO(SMP): replace with x86_64 GS-relative per-CPU storage or ARM64 MPIDR_EL1
    /// affinity read once application processors are brought online.
    /// </summary>
    internal static uint GetCurrentCpuId() => Cosmos.Kernel.Core.CPU.SmpRuntimeCpu.GetCurrentLogicalCpuId();

    /// <summary>
    /// Sum of TotalRuntime across all non-idle threads, in nanoseconds.
    /// One timer tick is charged to exactly one current thread per CPU, so this sum
    /// over a wall-clock window equals total busy CPU time for that window.
    /// The walk masks interrupts because the exiting half of the same figure is
    /// split across two stores: <see cref="UnregisterThread"/> folds the thread's
    /// runtime into the exited total and then empties its slot, both inside
    /// <see cref="ExitThread"/>'s own scope. An unmasked walk that read the exited
    /// total first and met that pair mid-scan would count the thread in neither
    /// term and report less than the previous call, which is the one thing
    /// <c>SchedulerDiagnostics.BusyCpuTimeNs</c> promises never happens.
    /// </summary>
    internal static ulong GetBusyCpuTimeNs()
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            SchedulerThread?[]? threads = s_allThreads;
            if (threads is null)
            {
                return 0;
            }

            ulong sum = s_exitedNonIdleRuntimeNs;
            for (int i = 0; i < threads.Length; i++)
            {
                SchedulerThread? t = threads[i];
                if (t is null)
                {
                    continue;
                }
                if (t.IsIdle)
                {
                    continue;
                }
                sum += t.TotalRuntime;
            }
            return sum;
        }
    }

    internal static nint OnThreadExitCallback
    {
        get;
        set
        {
            Serial.WriteString("[SCHED] Setting thread exit callback: ");
            Serial.WriteHexWithPrefix((ulong)value);
            Serial.WriteString("\n");
            field = value;
        }
    }

    /// <summary>
    /// Registers a thread in the global registry. Called during thread
    /// creation. Runs with interrupts masked: the scan for a free slot and
    /// the store into it have to be one step, or two creators racing (or one
    /// preempted between them) both pick the same slot, the second store
    /// wins, and the thread it displaced runs unregistered with a stack the
    /// GC never scans.
    /// </summary>
    private static void RegisterThread(SchedulerThread thread)
    {
        if (s_allThreads is null)
        {
            return;
        }

        using (InternalCpu.DisableInterruptsScope())
        {
            // Idempotent: SetScheduler hands every registry entry to the
            // incoming policy exactly once, so a thread must hold one slot.
            for (int i = 0; i < s_allThreads.Length; i++)
            {
                if (s_allThreads[i] == thread)
                {
                    return;
                }
            }

            for (int i = 0; i < s_allThreads.Length; i++)
            {
                if (s_allThreads[i] is null)
                {
                    s_allThreads[i] = thread;
                    s_allThreadCount++;
                    return;
                }
            }
        }

        Panic.Halt("Thread registration lost its scheduler slot");
    }

    /// <summary>
    /// Unregisters a thread from the global registry. Called during thread exit.
    /// </summary>
    private static void UnregisterThread(SchedulerThread thread)
    {
        if (s_allThreads is null)
        {
            return;
        }

        for (int i = 0; i < s_allThreads.Length; i++)
        {
            if (s_allThreads[i] == thread)
            {
                if (!thread.IsIdle)
                {
                    s_exitedNonIdleRuntimeNs += thread.TotalRuntime;
                }
                s_allThreads[i] = null;
                s_allThreadCount--;
                return;
            }
        }
    }

    [MemberNotNull(nameof(s_cpuStates))]
    private static void ThrowIfCpuStateNotInitialized()
    {
        // The switch first: with the scheduler compiled out the per-CPU state
        // is never built, so every member guarded here would otherwise report
        // "not initialized" for a kernel whose only mistake is a csproj line.
        ThrowIfDisabled();

        if (s_cpuStates is null)
        {
            throw new InvalidOperationException("The scheduler has not been initialized; the boot path builds its per-CPU state.");
        }
    }

    [MemberNotNull(nameof(s_currentScheduler))]
    private static void ThrowIfSchedulerNotSet()
    {
        ThrowIfDisabled();

        if (s_currentScheduler is null)
        {
            throw new InvalidOperationException("No scheduling policy is installed; call SchedulerManager.SetScheduler first.");
        }
    }


    // Allocate replacements before taking the IRQ-safe scheduler gate. On a
    // racing resize discard the unused buffers. Never grow in an IRQ callback.
    private static void EnsureRegistryRoom()
    {
        int old;
        using (s_globalLock.AcquireIrqSafe())
        {
            old = s_allThreads!.Length;
            if (s_allThreadCount < old && s_processCount < old)
            {
                return;
            }
        }

        int size = (int)Math.Min((long)Array.MaxLength, old + Math.Max(1L, old / 2L));
        if (size <= old)
        {
            throw new InvalidOperationException("The runtime cannot represent a larger registry array.");
        }

        SchedulerThread?[] threads = new SchedulerThread?[size];
        RootBinding[] roots = new RootBinding[size];
        ProcessRecord?[] records = new ProcessRecord?[size];
        PerCpuState[] cpus = s_cpuStates!;
        List<SchedulerThread>[] queues = new List<SchedulerThread>[cpus.Length];
        for (int i = 0; i < cpus.Length; i++)
        {
            queues[i] = new List<SchedulerThread>(size);
        }

        using (s_globalLock.AcquireIrqSafe())
        {
            SchedulerThread?[] current = s_allThreads!;
            if (current.Length != old)
            {
                return;
            }

            for (int i = 0; i < old; i++)
            {
                threads[i] = current[i];
                roots[i] = s_roots[i];
                records[i] = s_processes[i];
            }

            for (int i = 0; i < cpus.Length; i++)
            {
                if (cpus[i].SchedulerData is Stride.StrideCpuData stride)
                {
                    List<SchedulerThread> oldQueue = stride.RunQueue;
                    for (int j = 0; j < oldQueue.Count; j++)
                    {
                        queues[i].Add(oldQueue[j]);
                    }

                    stride.RunQueue = queues[i];
                }
            }

            s_roots = roots;
            s_processes = records;
            Volatile.Write(ref s_allThreads, threads);
        }
    }

    // ========== Thread Operations ==========

    internal static void CreateThread(uint cpuId, SchedulerThread thread)
    {
        ThrowIfDisabled();
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        Serial.WriteString("[SCHED] CreateThread: entering\n");
        while (true)
        {
            EnsureRegistryRoom();
            using var gate = s_globalLock.AcquireIrqSafe();
            if (s_allThreadCount == s_allThreads!.Length)
            {
                continue;
            }

            RegisterThread(thread);
            var state = s_cpuStates[cpuId];
            s_currentScheduler.OnThreadCreate(state, thread);
            break;
        }
        Serial.WriteString("[SCHED] CreateThread: done\n");
    }

    internal static void ReadyThread(uint cpuId, SchedulerThread thread)
    {
        ThrowIfDisabled();
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        using (s_globalLock.AcquireIrqSafe())
        {
            ReadyThreadLocked(cpuId, thread);
        }
    }

    private static void ReadyThreadLocked(uint cpuId, SchedulerThread thread)
    {
        PerCpuState state = s_cpuStates![cpuId];

        // A wake for a thread that is already runnable does nothing: a
        // Ready thread is queued and a Running one is on its CPU, and
        // the run queue must never hold a thread twice (see
        // ScheduleFromInterrupt for what a second entry does).
        if (thread.State is SchedulerThreadState.Ready or SchedulerThreadState.Running or SchedulerThreadState.Dead)
        {
            return;
        }

        // The hook runs before the state changes, so the policy sees what
        // the thread is waking from (Blocked, Sleeping, or Created for a
        // first start), the same order MarkSleeping keeps for
        // OnThreadBlocked. Interrupts are masked, so nothing observes the
        // thread queued but not yet Ready.
        if (ReferenceEquals(s_moveProbe, thread))
        {
            s_moveProbe = null;
        }
        s_currentScheduler!.OnThreadReady(state, thread);

        // Only set to Ready if not a new thread (Created).
        // New threads stay Created until they actually start running.
        // This allows ScheduleFromInterrupt to detect first-time execution.
        if (thread.State != SchedulerThreadState.Created)
        {
            thread.State = SchedulerThreadState.Ready;
        }

        // Ask the next hardware-IRQ exit to reschedule: when this wake
        // comes from an ISR (InterruptEvent.Signal), the woken thread
        // would otherwise sit in the run queue until the next timer tick.
        // No per-wake log here: this runs with interrupts masked, often
        // from an ISR, and each polled UART byte would stall every IRQ.
        state._needReschedule = true;
    }

    internal static void BlockThread(uint cpuId, SchedulerThread thread)
    {
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        using (s_globalLock.AcquireIrqSafe())
        {
            PerCpuState state = s_cpuStates[cpuId];

            thread.State = SchedulerThreadState.Blocked;
            s_currentScheduler.OnThreadBlocked(state, thread);

            // Ask the next IRQ exit to switch away (same as ReadyThread);
            // Park raises that interrupt at once. Without the flag, a
            // blocked current thread would wait for the quantum tick, or
            // forever when the periodic tick is not running. Not logged, for
            // the same reason as ReadyThread: interrupts are masked here.
            state._needReschedule = true;
        }
    }

    internal static void ExitThread(uint cpuId, SchedulerThread thread)
    {
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        // The managed side of the thread has to be stopped too: its Stopped
        // state, its joiners' event, and any mutex it held. CoreLib's exit
        // callback does all three, but it takes no argument and reads
        // t_currentThread, so it can only clean the thread it runs on. A
        // thread exiting itself gets that callback; a thread reaped from
        // someone else's context (SchedulerDiagnostics.RequestKill on a queued
        // thread) gets the same three steps addressed at it explicitly.
        if (ReferenceEquals(GetCpuState(cpuId)?.CurrentThread, thread))
        {
            nint managedCallback = OnThreadExitCallback;
            if (managedCallback != IntPtr.Zero)
            {
                Serial.WriteString("[SCHED] ExitThread: managed exit callback for thread ");
                Serial.WriteNumber(thread.Id);
                Serial.WriteString("\n");
                unsafe
                {
                    delegate* unmanaged<void> callback = (delegate* unmanaged<void>)managedCallback;
                    callback();
                }
            }
        }
        else if (thread._managedThread.IsAllocated)
        {
            Serial.WriteString("[SCHED] ExitThread: stopping managed thread ");
            Serial.WriteNumber(thread.Id);
            Serial.WriteString(" from another context\n");
            StopManagedThread(thread._managedThread.Target);
        }

        if (thread._managedThread.IsAllocated)
        {
            thread._managedThread.Dispose();
            thread._managedThread = default;
        }

        Serial.WriteString("[SCHED] ExitThread: entering DisableInterruptsScope for thread ");
        Serial.WriteNumber(thread.Id);
        Serial.WriteString("\n");

        ProcessRecord? cleanup = null;
        using (s_globalLock.AcquireIrqSafe())
        {
            PerCpuState state = s_cpuStates[cpuId];

            if (thread.AddressSlotPlusOne != 0)
            {
                ClearDiagnosticRoot(thread, out cleanup);
            }

            // Return TLAB and track unused bytes before unregistering
            if (GarbageCollector.IsEnabled)
            {
                unsafe
                {
                    ulong unused = (ulong)(thread._allocContext.AllocLimit - thread._allocContext.AllocPtr);
                    GarbageCollector.AddDeadThreadNonAllocBytes(unused);
                    GarbageCollector.ReturnAllocContext(ref thread._allocContext);
                }
            }

            thread.State = SchedulerThreadState.Dead;
            s_currentScheduler.OnThreadExit(state, thread);
            UnregisterThread(thread);
            Serial.WriteString("[SCHED] ExitThread: OnThreadExit done\n");
        }

        if (cleanup != null)
        {
            FinishProcess(cleanup);
        }
    }

    /// <summary>
    /// Gives up the CPU at the next interrupt exit: sets the request
    /// <see cref="BlockThread"/> makes, so that exit switches even when the
    /// quantum has not run out. The switch re-queues the thread through
    /// <see cref="IScheduler.OnThreadYield"/> after the policy picked another,
    /// as a preemption does. Returns at once: nothing switches outside an
    /// interrupt exit, and waiting for one would cost every call up to a
    /// tick, while CoreLib's spin-then-block loops call Thread.Yield once per
    /// spin (70 times before an idle thread pool worker parks on one CPU).
    /// </summary>
    /// <param name="cpuId">CPU ID of the calling thread.</param>
    internal static void YieldThread(uint cpuId)
    {
        ThrowIfCpuStateNotInitialized();

        Volatile.Write(ref s_cpuStates[cpuId]._needReschedule, true);
    }

    /// <summary>
    /// Puts a thread to sleep with a timeout.
    /// The thread may be woken up either by the timeout expires or when signaled.
    /// </summary>
    /// <param name="cpuId">CPU ID of the thread.</param>
    /// <param name="thread">Thread to sleep.</param>
    /// <param name="timeoutMs">Timeout in milliseconds. 0 does not mean "forever": it sets a deadline of now, so the next tick wakes the thread.</param>
    internal static void Sleep(uint cpuId, SchedulerThread thread, uint timeoutMs)
    {
        MarkSleeping(cpuId, thread, timeoutMs);
        Park(thread);
    }

    /// <summary>
    /// Takes the CPU from <paramref name="thread"/>, the caller, once it has
    /// marked itself Blocked (<see cref="BlockThread"/>) or Sleeping
    /// (<see cref="MarkSleeping"/>) and left its IRQ-off section, and
    /// returns once a wake has readied it and the scheduler has put it back
    /// on the CPU. The switch happens now: the controller raises its
    /// reschedule interrupt on this CPU and the exit of that interrupt runs
    /// the next thread. A halt would leave the CPU idle until the next tick,
    /// which every thread that blocks pays, up to a whole tick period each
    /// time, out of the time of the threads that could run. Returns at once
    /// when a wake already landed. The idle thread, and any thread before the
    /// controller can raise the interrupt, halts instead. Thread context,
    /// interrupts enabled: a thread that parks with interrupts masked is
    /// stopped with a panic naming the wait it came from, since the
    /// reschedule interrupt and the tick both stay pending and nothing can
    /// switch away from it or wake it.
    /// </summary>
    /// <param name="thread">The calling thread.</param>
    /// <param name="waiter">The member that parks, for the panic. Filled in by the compiler.</param>
    /// <param name="file">Its source file. Filled in by the compiler.</param>
    /// <param name="line">Its line. Filled in by the compiler.</param>
    internal static void Park(
        SchedulerThread thread,
        [CallerMemberName] string waiter = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (!IsParked(thread))
        {
            return;
        }

        if (!InternalCpu.InterruptsEnabled)
        {
            PanicMaskedPark(thread, waiter, file, line);
        }

        PerCpuState[]? states = s_cpuStates;
        if (states is not null && thread.CpuId < s_cpuCount && !thread.IsIdle)
        {
            Volatile.Write(ref states[thread.CpuId]._needReschedule, true);
            if (InterruptManager.TryRaiseReschedule())
            {
                // The interrupt lands within a few instructions and switches
                // away; this thread is back here once it runs again.
                while (IsParked(thread))
                {
                }

                return;
            }
        }

        // Only halt while still parked: if a wake already landed between
        // scope-dispose and this point, halting would sleep past it.
        if (IsParked(thread))
        {
            InternalCpu.Halt();
        }
    }

    /// <summary>
    /// Stops the kernel for a thread that parked with interrupts masked, the
    /// freeze of #3387: a wait under an interrupt mask, or under a spinlock
    /// taken with <see cref="SpinLock.AcquireIrqSafe"/>, spun with the timer
    /// masked until a watchdog killed the machine, and the log ended on the
    /// wait without saying who waited. Allocation-free.
    /// </summary>
    [DoesNotReturn]
    private static void PanicMaskedPark(SchedulerThread thread, string waiter, string file, int line)
    {
        Serial.WriteString("[SCHED] Thread ");
        Serial.WriteNumber(thread.Id);
        Serial.WriteString(" parked with interrupts masked\n");
        Panic.Halt(
            "A thread blocked with interrupts masked: the reschedule interrupt and the tick stay pending, "
            + "so nothing can switch away from it or wake it. Leave the masked section (or the IRQ-safe "
            + "spinlock) before waiting, or take a lock that blocks instead.",
            waiter,
            file,
            line);
    }

    /// <summary>
    /// Whether <paramref name="thread"/> is still Blocked or Sleeping. Not
    /// inlined, so <see cref="Park"/>'s wait reads the state on every pass:
    /// the interrupt that changes it is invisible to the compiler.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsParked(SchedulerThread thread)
    {
        return thread.State is SchedulerThreadState.Blocked or SchedulerThreadState.Sleeping;
    }

    /// <summary>
    /// Marks a thread Sleeping with a wake deadline without halting — for callers that must
    /// make the state change atomic with their own IRQ-off section (ConditionVariable.WaitTimeout)
    /// and park afterwards under a state guard.
    /// </summary>
    /// <param name="cpuId">CPU ID of the thread.</param>
    /// <param name="thread">Thread to sleep.</param>
    /// <param name="timeoutMs">Timeout in milliseconds. 0 does not mean "forever": it sets a deadline of now, so the next tick wakes the thread.</param>
    internal static void MarkSleeping(uint cpuId, SchedulerThread thread, uint timeoutMs)
    {
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        using (s_globalLock.AcquireIrqSafe())
        {
            PerCpuState cpuState = s_cpuStates[cpuId];

            ulong timestamp = GetTimestamp();
            // WakeupTime is compared against GetTimestamp() — Stopwatch ticks —
            // so the offset must be in ticks too. Adding nanoseconds stretched
            // timeouts 16x on ARM64 (62.5 MHz generic timer) and shrank them
            // on multi-GHz x64 TSCs.
            ulong ticksPerMs = (ulong)Stopwatch.Frequency / 1000;
            thread.WakeupTime = timestamp + timeoutMs * ticksPerMs;

            s_currentScheduler.OnThreadBlocked(cpuState, thread);
            thread.State = SchedulerThreadState.Sleeping;
        }
    }

    /// <summary>
    /// Puts the current thread to sleep with a timeout.
    /// </summary>
    /// <param name="timeoutMs">Timeout in milliseconds. 0 does not mean "forever": the next tick wakes the thread.</param>
    internal static void Sleep(uint timeoutMs)
    {
        SchedulerThread? currentThread = CurrentCpuState?.CurrentThread;
        if (currentThread is not null)
        {
            Sleep(currentThread.CpuId, currentThread, timeoutMs);
        }
    }

    // ========== Scheduling ==========

    internal static bool OnTick(uint cpuId, ulong elapsedNs)
    {
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        var state = s_cpuStates[cpuId];
        return s_currentScheduler.OnTick(state, state.CurrentThread, elapsedNs);
    }

    internal static void Schedule(uint cpuId)
    {
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        // The legacy non-interrupt path cannot transfer a live diagnostic root.
        if (Volatile.Read(ref s_boundRoots) != 0)
        {
            return;
        }

        var state = s_cpuStates[cpuId];
        state._lock.Acquire();

        var prev = state.CurrentThread;
        var next = s_currentScheduler.PickNext(state) ?? state.IdleThread;

        if (next is null)
        {
            state._lock.Release();
            return;
        }

        if (next != prev)
        {
            state.CurrentThread = next;
            next.State = SchedulerThreadState.Running;
            next.LastScheduledAt = GetTimestamp();

            state._lock.Release();
            DoContextSwitch(prev, next);
        }
        else
        {
            state._lock.Release();
        }
    }

    /// <summary>
    /// Changes a thread's priority through the installed scheduler
    /// (<see cref="IScheduler.SetPriority"/>). Interpretation is
    /// scheduler-specific.
    /// </summary>
    /// <param name="cpuId">CPU whose run structure the update rewrites.</param>
    /// <param name="thread">Thread to reprioritize.</param>
    /// <param name="priority">New priority value.</param>
    public static void SetPriority(uint cpuId, SchedulerThread thread, long priority)
    {
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        var state = s_cpuStates[cpuId];
        state._lock.Acquire();
        try
        {
            s_currentScheduler.SetPriority(state, thread, priority);
        }
        finally
        {
            state._lock.Release();
        }
    }

    /// <summary>
    /// Returns a thread's priority as reported by the installed scheduler
    /// (<see cref="IScheduler.GetPriority"/>).
    /// </summary>
    /// <param name="thread">Thread to query.</param>
    public static long GetPriority(SchedulerThread thread)
    {
        ThrowIfSchedulerNotSet();

        return s_currentScheduler.GetPriority(thread);
    }

    // ========== Load Balancing ==========

    // A single opt-in round trip. Only the caller can request its own move.
    // All fields are protected by s_globalLock. The ordinary timeout path
    // wakes the worker on its original CPU if the transfer cannot complete.
    private static SchedulerThread? s_moveProbe;
    private static uint s_moveTarget;

    internal static bool TryMoveDiagnosticWorker(uint target) => TryMoveWorker(target, false);

    internal static bool TryMoveRootOwner(uint target, ulong token)
    {
        if (!TryMoveWorker(target, true))
        {
            return false;
        }

        using (s_globalLock.AcquireIrqSafe())
        {
            return GetCurrentCpuId() == target && s_roots[0].Owner != null &&
                CurrentCpuState?.CurrentThread == s_roots[0].Owner && s_roots[0].Active &&
                !s_roots[0].Failed && !s_roots[0].Transferring &&
                s_roots[0].Native!.VerifyToken(target, token) == 1;
        }
    }

    private static bool TryMoveWorker(uint target, bool withRoot)
    {
        if (!InternalCpu.InterruptsEnabled)
        {
            return false;
        }

        SchedulerThread worker;
        using (s_globalLock.AcquireIrqSafe())
        {
            uint source = GetCurrentCpuId();
            if (!s_enabled || s_currentScheduler is not Stride.StrideScheduler ||
                s_cpuStates is null || source >= s_cpuCount || target >= s_cpuCount ||
                source == target || s_moveProbe is not null ||
                s_cpuStates[target].IdleThread is null)
            {
                return false;
            }

            SchedulerThread? current = s_cpuStates[source].CurrentThread;
            if (current is null || current.CpuId != source || current.IsIdle ||
                current.State != SchedulerThreadState.Running ||
                (current.Flags & SchedulerThreadFlags.Managed) == 0)
            {
                return false;
            }

            // Only the explicit private-root test can transfer a pinned owner.
            // Automatic balancing and the ordinary SMP probe stay excluded.
            if (withRoot)
            {
                if (s_roots[0].Process != null || current != s_roots[0].Owner || !s_roots[0].Active || s_roots[0].Failed ||
                    s_roots[0].Transferring || (current.Flags & SchedulerThreadFlags.Pinned) == 0)
                {
                    return false;
                }
            }
            else if ((current.Flags & SchedulerThreadFlags.Pinned) != 0)
            {
                return false;
            }

            worker = current;
            worker.WakeupTime = GetTimestamp() + (ulong)Stopwatch.Frequency;
            s_currentScheduler.OnThreadBlocked(s_cpuStates[source], worker);
            worker.State = SchedulerThreadState.Sleeping;
            s_moveTarget = target;
            s_moveProbe = worker;
        }

        Park(worker);
        return worker.CpuId == target && GetCurrentCpuId() == target &&
            ReferenceEquals(CurrentCpuState?.CurrentThread, worker);
    }

    // Wait for a later hardware tick on the SOURCE. Updating CurrentThread
    // alone does not guarantee that the interrupt epilogue has left the old stack.
    private static void CompleteDiagnosticMoveLocked(PerCpuState source)
    {
        SchedulerThread? worker = s_moveProbe;
        if (worker is null || worker.CpuId != source.CpuId ||
            ReferenceEquals(source.CurrentThread, worker))
        {
            return;
        }
        if (worker.State != SchedulerThreadState.Sleeping)
        {
            s_moveProbe = null;
            return;
        }

        s_moveProbe = null;
        if (worker.StackPointer != 0 && s_moveTarget < s_cpuCount &&
            s_currentScheduler is Stride.StrideScheduler && GetTimestamp() < worker.WakeupTime)
        {
            if (worker == s_roots[0].Owner)
            {
                // A later source tick proves the stack switch completed.
                // LeaveRoot has already verified restoration of the source CR3.
                if (!s_roots[0].Active && !s_roots[0].Failed && !s_roots[0].Transferring &&
                    (worker.Flags & SchedulerThreadFlags.Pinned) != 0)
                {
                    s_roots[0].Destination = s_moveTarget;
                    s_roots[0].Transferring = true;
                    worker.CpuId = s_moveTarget;
                }
            }
            else if ((worker.Flags & SchedulerThreadFlags.Pinned) == 0)
            {
                worker.CpuId = s_moveTarget;
            }
        }
        worker.WakeupTime = 0;
        ReadyThreadLocked(worker.CpuId, worker);
    }

    /// <summary>
    /// Asks the installed scheduler to pick the best CPU for a new or
    /// migrating thread (<see cref="IScheduler.SelectCpu"/>).
    /// </summary>
    /// <param name="thread">Thread being placed.</param>
    /// <param name="currentCpu">CPU the thread is currently on.</param>
    internal static uint SelectCpu(SchedulerThread thread, uint currentCpu)
    {
        ThrowIfSchedulerNotSet();

        using var schedulerLock = s_globalLock.AcquireIrqSafe();
        return s_currentScheduler.SelectCpu(thread, currentCpu, s_cpuCount);
    }

    /// <summary>
    /// Masks maskable interrupts on the current CPU until the returned
    /// scope is disposed. Schedulers use this around the entry points the
    /// manager does not guard: <see cref="IScheduler.SetPriority"/>,
    /// <see cref="IScheduler.GetPriority"/>, the two run-queue diagnostics
    /// hooks, and any tuning setters the policy exposes of its own. The
    /// spinlock <see cref="SetPriority"/> holds is not a substitute: it
    /// excludes another caller, and the tick path takes no lock at all. The
    /// tick hooks, the thread-lifecycle hooks and the two per-CPU lifecycle
    /// hooks are already called with interrupts masked.
    /// </summary>
    public static InterruptMaskScope MaskInterrupts() => new(InternalCpu.DisableInterruptsScope());

    /// <summary>
    /// Gives the installed scheduler a load-balancing opportunity for one
    /// CPU (<see cref="IScheduler.Balance"/>).
    /// </summary>
    /// <param name="cpuId">CPU to balance.</param>
    internal static void Balance(uint cpuId)
    {
        ThrowIfCpuStateNotInitialized();
        ThrowIfSchedulerNotSet();

        var state = s_cpuStates[cpuId];
        s_currentScheduler.Balance(state, s_cpuStates);
    }

    // ========== Timer Interrupt Handling ==========

    private static uint s_tickCount;

    private static uint s_switchCount;

    private static ulong s_tickPeriodNs;

    /// <summary>
    /// Timer interrupts handled since boot, counted before every early
    /// return of <see cref="OnTimerInterrupt"/>, so a tick that schedules
    /// nothing still counts. Wraps: compare differences. Any context.
    /// </summary>
    internal static uint TickCount => Volatile.Read(ref s_tickCount);

    /// <summary>
    /// Context switches staged since boot, by <see cref="ScheduleFromInterrupt"/>,
    /// the one path that switches threads. Wraps: compare differences. Any
    /// context.
    /// </summary>
    internal static uint SwitchCount => Volatile.Read(ref s_switchCount);

    /// <summary>
    /// Interval between scheduler ticks in nanoseconds, as the timer last
    /// reported it, or 0 before the first tick. This is the real preemption
    /// granularity: whatever slice a policy believes it is handing out, it
    /// cannot preempt more finely than the timer fires. Surfaced on the ring
    /// as <c>SchedulerDiagnostics.TickPeriodNs</c>.
    /// </summary>
    internal static ulong TickPeriodNs => s_tickPeriodNs;

    /// <summary>
    /// Called from timer interrupt handler to process scheduling.
    /// This is the main entry point for preemptive scheduling.
    /// </summary>
    /// <param name="cpuId">Current CPU ID.</param>
    /// <param name="currentRsp">Current RSP from IRQ context (pointer to saved context).</param>
    /// <param name="elapsedNs">Nanoseconds since last tick.</param>
    internal static void OnTimerInterrupt(uint cpuId, nuint currentRsp, ulong elapsedNs)
    {
        // Atomic: one tick per CPU, and the counters are read from any thread.
        uint tick = Interlocked.Increment(ref s_tickCount);

        // The interrupted context is scan-ready before acknowledging a GC stop.
        // Poll does nothing on single-core builds or without a GC request.
        global::Cosmos.Kernel.Core.Memory.GarbageCollector.ManagedGcWorldStop.PollFromTimer(cpuId, currentRsp);

        // Recorded before the early returns below, so the period is readable
        // whether or not the scheduler is armed yet. The timer owns this
        // number: the boot path asks for DefaultQuantumNs, but a driver can
        // retune the device afterwards, and on ARM64 the scheduler tick and
        // the ring's TimerManager are the same device.
        s_tickPeriodNs = elapsedNs;

        // Refresh the debug-live snapshot every 10 ticks (~100ms at 100Hz)
        // so the host-side QMP poller sees fresh thread state without
        // pausing the kernel.
        if (cpuId == 0 && (tick % SnapshotRefreshTickInterval) == 0)
        {
            Runtime.DebugLiveSnapshot.Update();
            Runtime.DebugLiveGCSnapshot.Update();
            Runtime.DebugLiveMemorySnapshot.Update();
        }

        // Only the first ticks are logged, to show at boot that the tick is
        // live. This runs in the timer ISR with interrupts masked, and a
        // periodic line would stall every IRQ on polled UART bytes for the
        // whole uptime.
        if (tick <= InitialTickLogCount)
        {
            Serial.WriteString("[SCHED] Tick ");
            Serial.WriteNumber(tick);
            Serial.WriteString(" enabled=");
            Serial.WriteString(s_enabled ? "1" : "0");
            Serial.WriteString("\n");
        }

        if (!s_enabled || s_currentScheduler is null || s_cpuStates is null)
        {
            return;
        }

        if (cpuId >= s_cpuCount)
        {
            return;
        }

        PerCpuState state = s_cpuStates[cpuId];

        // Expired sleepers must be readied even if this CPU currently has no
        // running thread. The wake requests a reschedule on interrupt exit.
        bool needsReschedule;
        using (s_globalLock.AcquireIrqSafe())
        {
            if (s_moveProbe is not null)
            {
                CompleteDiagnosticMoveLocked(state);
            }
            if (cpuId == 0)
            {
                CheckSleepingThreads();
            }

            needsReschedule = state.CurrentThread is not null &&
                s_currentScheduler.OnTick(state, state.CurrentThread, elapsedNs);
        }

        if (needsReschedule)
        {
            ScheduleFromInterrupt(cpuId, currentRsp);
        }
    }

    /// <summary>
    /// Checks all sleeping threads and wakes those whose wakeup time has expired.
    /// Called from timer interrupt handler to implement timed waits.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CheckSleepingThreads()
    {
        if (s_allThreads is null)
        {
            return;
        }

        ulong currentTime = GetTimestamp();

        for (int i = 0; i < s_allThreads.Length; i++)
        {
            SchedulerThread? thread = s_allThreads[i];
            if (thread is null || thread.State != SchedulerThreadState.Sleeping)
            {
                continue;
            }

            // Check if wakeup time has been reached
            if (currentTime >= thread.WakeupTime)
            {
                // Wake the thread by marking it as ready. Not logged, for the
                // same reason as ReadyThread: this is the timer ISR, with
                // interrupts masked.
                thread.WakeupTime = 0;
                ReadyThreadLocked(thread.CpuId, thread);
            }
        }
    }

    /// <summary>
    /// Runs a pending reschedule request on hardware-IRQ exit. ReadyThread
    /// sets the request when it wakes a thread (typically an ISR-side
    /// <see cref="InterruptEvent.Signal"/>); device-IRQ exit doesn't
    /// otherwise reschedule — only the timer tick does — so a woken waiter
    /// would sit in the run queue for up to a full quantum. No-op when the
    /// timer path already staged a context switch for this interrupt: a
    /// second ScheduleFromInterrupt would save this frame's stack pointer
    /// into a thread whose real context lives elsewhere.
    /// </summary>
    /// <param name="cpuId">Current CPU ID.</param>
    /// <param name="currentRsp">Current RSP (pointer to saved context on stack).</param>
    internal static void ReschedulePendingFromIrq(uint cpuId, nuint currentRsp)
    {
        if (!s_enabled || s_currentScheduler is null || s_cpuStates is null || cpuId >= s_cpuCount)
        {
            return;
        }

        PerCpuState state = s_cpuStates[cpuId];
        if (!Interlocked.Exchange(ref state._needReschedule, false))
        {
            return;
        }

        if (ContextSwitchNative.GetContextSwitchSp() != 0)
        {
            return;
        }

        ScheduleFromInterrupt(cpuId, currentRsp);
    }

    /// <summary>
    /// Performs scheduling from within an interrupt context.
    /// Picks next thread and sets up context switch if needed.
    /// </summary>
    /// <remarks>
    /// Nothing on this path may throw. It runs on the interrupt stack with
    /// interrupts masked, where a throw has no handler to unwind to and the
    /// dispatcher would walk an IRQ frame the CFI unwinder cannot describe.
    /// The state the body needs is therefore checked and answered with a
    /// no-op, not with the <c>ThrowIf</c> guards the callable members use.
    /// Both callers already establish these conditions, so a check that
    /// fails here is a bug elsewhere, not a caller error to report.
    /// </remarks>
    /// <param name="cpuId">Current CPU ID.</param>
    /// <param name="currentRsp">Current RSP (pointer to saved context on stack).</param>
    internal static void ScheduleFromInterrupt(uint cpuId, nuint currentRsp)
    {
        if (s_cpuStates is null || s_currentScheduler is null || cpuId >= s_cpuCount)
        {
            return;
        }

        PerCpuState state = s_cpuStates[cpuId];

        using var schedulerLock = s_globalLock.AcquireIrqSafe();
        SchedulerThread? prev = state.CurrentThread;
        SchedulerThread? next = s_currentScheduler.PickNext(state) ?? state.IdleThread;

        if (next is null)
        {
            // No thread to switch to - just continue with current
            // This happens when all threads have exited
            return;
        }

        if (next != prev)
        {
            Interlocked.Increment(ref s_switchCount);

            /*
            Serial.WriteString("[SCHED] Context switch: thread ");
            Serial.WriteNumber(prev?.Id ?? 0);
            Serial.WriteString(" -> ");
            Serial.WriteNumber(next.Id);
            Serial.WriteString(" RSP=");
            Serial.WriteHexWithPrefix((ulong)next.StackPointer);
            Serial.WriteString("\n");
            */

            // A prev that is already Ready is queued: it parked itself
            // (blocked or slept) and a wake readied it before this switch
            // took it off the CPU. Yielding it again would leave a second
            // entry behind, whose pass keeps rising with the thread while its
            // place in the queue does not move, so the queue stops being
            // sorted and every thread queued behind that entry, a newly
            // created one included, never reaches the head.
            if (prev is not null)
            {
                prev.StackPointer = currentRsp;
                if (prev.State == SchedulerThreadState.Running)
                {
                    prev.State = SchedulerThreadState.Ready;
                    s_currentScheduler.OnThreadYield(state, prev);
                }
            }

            DispatchDiagnosticRoot(cpuId, prev, next);
            // Switch to next thread
            state.CurrentThread = next;

            // Check if this is a NEW thread (never run before) or RESUMED
            bool isNewThread = next.State == SchedulerThreadState.Created;

            next.State = SchedulerThreadState.Running;
            next.LastScheduledAt = GetTimestamp();

            // Request context switch - set new thread flag and target RSP
            ContextSwitchNative.SetContextSwitchNewThread(isNewThread ? 1 : 0);
            ContextSwitchNative.SetContextSwitchSp(next.StackPointer);
        }
        else if (next.State == SchedulerThreadState.Ready)
        {
            // The policy handed back the current thread's own entry, queued
            // by a wake that came before it left the CPU: it stays on.
            next.State = SchedulerThreadState.Running;
        }
    }

    // ========== Platform-specific ==========

    private static void DoContextSwitch(SchedulerThread? prev, SchedulerThread? next)
    {
        // This is for non-interrupt context switches (e.g., voluntary yield)
        // Not fully implemented - use ScheduleFromInterrupt for preemptive switching
        if (next is null)
        {
            return;
        }

        prev?.State = SchedulerThreadState.Ready;

        next.State = SchedulerThreadState.Running;
        ContextSwitchNative.SetContextSwitchSp(next.StackPointer);
    }

    private static ulong GetTimestamp()
    {
        return (ulong)Stopwatch.GetTimestamp();
    }
}
