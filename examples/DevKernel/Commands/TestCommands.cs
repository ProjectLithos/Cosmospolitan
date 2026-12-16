using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.HAL.Devices.Audio;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.Audio;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Storage;
using Cosmos.Kernel.System.Timers;
// Explicitly route in-guest tests through the public System-layer diagnostic facade.
// The Core-layer implementation has the same type name, but must not be used
// directly by a User-layer DevKernel command.
using SmpHardwareDiagnostics = Cosmos.Kernel.System.Diagnostics.SmpHardwareDiagnostics;
using DevKernel.Diagnostics;
using DevKernel.Shell;
using DevKernel.Storage;

namespace DevKernel.Commands;

/// <summary>
/// In-guest kernel regression tests. Results are emitted on the interactive
/// console and the QEMU serial debug port; no host-side script is the test
/// executor. All default tests are bounded and non-destructive.
/// </summary>
internal static class TestCommands
{
    private const string Category = "Tests";
    private const string GroupCore = "core";
    private const string GroupRuntime = "runtime";
    private const string GroupKernel = "kernel";
    private const string GroupHardware = "hardware";
    private const string GroupNetwork = "network";
    private const string GroupStorage = "storage";
    private const int MaxReadBlockBytes = 65536;
    private const int TestFileBytes = 64;
    private const uint TimerWaitMs = 250;
    private const uint WorkerWaitMs = 1000;
    private const string TestFileName = "cosmos-kernel-selftest.tmp";
    private static volatile int s_timerFired;
    private static volatile int s_threadFired;
    // A delayed worker cannot write into the next invocation's counters.
    private sealed class WorkerRun
    {
        internal readonly int[] Progress;
        internal readonly int[] Samples;
        internal readonly int[] Moves;
        internal int Window = -1;
        internal int Stop;
        internal int Invalid;
        internal int Finished;

        internal WorkerRun(int count)
        {
            Progress = new int[count];
            Samples = new int[count * 2];
            Moves = new int[count];
        }
    }

    private const uint SmpObservationMs = 1200;
    private const uint SmpShutdownMs = 200;
    private static int s_running;
    private static bool s_haveReport;
    private static int s_previousPassed;
    private static int s_previousFailed;
    private static int s_previousSkipped;
    private static int s_previousTotal;

    private enum Status { Pass, Fail, Skip }

    private readonly struct Result
    {
        public readonly Status State;
        public readonly string Detail;
        private Result(Status state, string detail) { State = state; Detail = detail; }
        public static Result Pass(string detail = "") => new(Status.Pass, detail);
        public static Result Fail(string detail) => new(Status.Fail, detail);
        public static Result Skip(string reason) => new(Status.Skip, reason);
        public static Result Check(bool ok, string description) => ok ? Pass(description) : Fail(description);
    }

    private sealed class Case
    {
        public readonly string Name;
        public readonly string Group;
        public readonly string Description;
        public readonly bool Extended;
        public readonly Func<Result> Execute;

        public Case(string name, string group, string description, Func<Result> execute, bool extended = false)
        {
            Name = name;
            Group = group;
            Description = description;
            Execute = execute;
            Extended = extended;
        }
    }

    /// <summary>
    /// Static registration avoids reflection, discovery assemblies, and extra
    /// dependencies in the NativeAOT kernel. Add checks with a distinct name.
    /// </summary>
    private static readonly Case[] s_cases =
    [
        new("arithmetic", GroupCore, "Signed addition, multiplication, division and subtraction", Arithmetic),
        new("checked", GroupCore, "Checked integer arithmetic detects overflow", CheckedOverflow),
        new("unsigned", GroupCore, "Unsigned arithmetic and remainder", UnsignedMath),
        new("bits", GroupCore, "Bitwise AND, OR, XOR and NOT", Bitwise),
        new("shifts", GroupCore, "Logical shifts and bit masks", ShiftOperations),
        new("comparison", GroupCore, "Relational and boolean expressions", Comparisons),
        new("floating", GroupCore, "Floating-point computations", FloatingPoint),
        new("arrays", GroupCore, "Array indexing, length, and mutation", Arrays),
        new("arraycopy", GroupCore, "Array.Copy preserves the source", ArrayCopy),
        new("spans", GroupCore, "Span slicing and mutation", Spans),
        new("stackalloc", GroupCore, "Stack-allocated byte span", StackAllocation),
        new("strings", GroupCore, "Concatenation, length and substring", Strings),
        new("stringcase", GroupCore, "Ordinal string comparison", StringCase),
        new("stringtrim", GroupCore, "String trim and prefix checking", StringTrim),
        new("stringsplit", GroupCore, "Token splitting", StringSplit),
        new("numberparse", GroupCore, "Numeric TryParse without exceptions", NumberParse),
        new("hexformat", GroupCore, "Integer hexadecimal formatting", HexFormat),
        new("list", GroupRuntime, "Generic list add, index and remove", ListOperations),
        new("dictionary", GroupRuntime, "Dictionary key lookup and overwrite", DictionaryOperations),
        new("exceptions", GroupRuntime, "Exception propagation and catch", Exceptions),
        new("finally", GroupRuntime, "Finally executes on return", FinallyBlock),
        new("delegates", GroupRuntime, "Delegate invocation", Delegates),
        new("objects", GroupRuntime, "Object allocation and reference identity", ObjectIdentity),
        new("memorycopy", GroupRuntime, "Managed buffer copy has expected contents", ManagedMemoryCopy),
        new("heapalloc", GroupRuntime, "Short-lived managed allocations retain data", HeapAllocation),
        new("boot", GroupKernel, "Boot timing reached the interactive shell", Boot),
        new("console", GroupKernel, "Kernel console has positive dimensions", ConsoleState),
        new("ipc", GroupKernel, "Process messaging, replies, echo and teardown", ProcessIpcTest, extended: true),
        new("procreg", GroupKernel, "Concurrent processes, event replies, PID and ownership checks", ProcessRegistryTest, extended: true),
        new("proclife", GroupKernel, "Process IDs, shared pages and last-thread cleanup", ProcessLifetimeTest, extended: true),
        new("ipiboot", GroupKernel, "Read kernel IPI startup and current readiness", InterruptBootTest, extended: true),
        new("vmmap", GroupKernel, "Explicit only, shared views, forks, protection and rollback", MappingTest, extended: true),
        new("vmmapall", GroupKernel, "Explicit only, application mapping on every scheduler CPU", MappingAllTest, extended: true),
        new("vmmapsoak", GroupKernel, "Explicit only, eight file mapping lifecycles", MappingSoak, extended: true),
        new("vmtier", GroupKernel, "Explicit only, compressed paging and disk spill with SIMD", TierTest, extended: true),
        new("vmtierall", GroupKernel, "Explicit only, tiered paging on each online CPU", TierAllTest, extended: true),
        new("vmtiersoak", GroupKernel, "Explicit only, eight compression and spill cycles", TierSoak, extended: true),
        new("vmcontext", GroupKernel, "Explicit only, two independently suspended processes", ContextTest, extended: true),
        new("vmcontextall", GroupKernel, "Explicit only, context pairs across all online CPUs", ContextAllTest, extended: true),
        new("vmcontextsoak", GroupKernel, "Explicit only, eight rotating all-CPU context sweeps", ContextSoak, extended: true),
        new("vmresumeall", GroupKernel, "Explicit only, guest stream on every online CPU", ResumeAllTest, extended: true),
        new("vmresume", GroupKernel, "Explicit only, count guest misses and write faults", ResumeTest, extended: true),
        new("vmresumesoak", GroupKernel, "Explicit only, eight demand streams", ResumeSoak, extended: true),
        new("vmcomplete", GroupKernel, "Explicit only, full VM suite, process contexts and sixteen storage workers", CompleteMemoryTest, extended: true),
        new("vmbudget", GroupKernel, "Explicit only, shared frame pressure and sparse swap", BudgetTest, extended: true),
        new("vmmarathon", GroupKernel, "Explicit only, four passes through all five storage workloads", MemoryMarathon, extended: true),
        new("vmviews", GroupKernel, "Explicit only, shared views, private copies and fault restart", ViewTest, extended: true),
        new("vmstorage", GroupKernel, "Explicit only, file, cache, swap and mapped views twice", StorageTest, extended: true),
        new("vmcache", GroupKernel, "Explicit only, file reclaim and write retry", CacheTest, extended: true),
        new("vmswap", GroupKernel, "Explicit only, anonymous spill and restore", SwapTest, extended: true),
        new("vmpagersoak", GroupKernel, "Explicit only, four cache and swap cycles", PagerSoak, extended: true),
        new("vmfile", GroupKernel, "Explicit only, file-backed pages on Users", FilePageTest, extended: true),
        new("vmfilesoak", GroupKernel, "Explicit only, repeat file-backed paging four times", FilePageSoak, extended: true),
        new("vmstats", GroupKernel, "Explicit only, live process page budgets and peaks", PageAccountReport, extended: true),
        new("vmleases", GroupKernel, "Explicit only, delayed reclamation and final return", PageLeaseTest, extended: true),
        new("vmpressure", GroupKernel, "Explicit only, compete for a bounded process page account", PagePressureTest, extended: true),
        new("vmfull", GroupKernel, "Explicit only, full VM regression and soak", FullMemoryTest, extended: true),
        new("vmall", GroupKernel, "Explicit only, all-CPU mapping replacement and retirement", AllTranslationTest, extended: true),
        new("vmsoak", GroupKernel, "Explicit only, repeat all-CPU mapping and cleanup", TranslationSoak, extended: true),
        new("vmshared", GroupKernel, "Explicit only, BSP/AP shared mapping and invalidation", SharedTranslationTest, extended: true),
        new("vmpool", GroupKernel, "Explicit only, shared page pool and ownership", SharedPoolTest, extended: true),
        new("vmcow", GroupKernel, "Explicit only, copy-on-write isolation and refusal", CopyOnWriteTest, extended: true),
        new("vmcowsoak", GroupKernel, "Explicit only, repeat snapshot ownership and release", CopyOnWriteSoak, extended: true),
        new("vmregions", GroupKernel, "Explicit only, concurrent private demand paging", RegionTest, extended: true),
        new("demandalloc", GroupKernel, "Explicit only, allocate after a user fault and reclaim twice", DemandAllocationTest, extended: true),
        new("demandpage", GroupKernel, "Explicit only, map and retry a first user write", DemandPageTest, extended: true),
        new("faultlife", GroupKernel, "Explicit only, terminate faulting PIDs and verify reclamation", FaultLifeTest, extended: true),
        new("ring3", GroupKernel, "Explicit only, x64 user return and write fault on every CPU", RingTransitionTest, extended: true),
        new("vmmigrate", GroupKernel, "Carry a private page across all scheduler CPUs and back", RootMigrationTest, extended: true),
        new("vmpair", GroupKernel, "Two overlapping workers with separate private roots", RootPairTest, extended: true),
        new("vmsched", GroupKernel, "Private CR3 across scheduled sleep and resume", ScheduledRootTest, extended: true),
        new("vmcr3", GroupKernel, "Switch private x64 roots and restore the original", RootSwitchTest, extended: true),
        new("vmspace", GroupKernel, "Independent offline x64 page tables", AddressSpaceTest),
        new("pageowner", GroupKernel, "Page ownership, clearing and reclamation", PageOwnership),
        new("memory", GroupKernel, "Physical page counts and page size are valid", MemoryStatistics),
        new("scheduler", GroupKernel, "Scheduler is initialized and running", SchedulerState),
        new("cpu-count", GroupKernel, "Scheduler reports at least one processor", CpuCount),
        new("smp-native", GroupKernel, "Execute and verify native arithmetic on each application processor", SmpNative),
        new("smp-mailbox", GroupKernel, "Verify per-AP mailboxes and hardware CPU identities", SmpMailbox),
        new("smp-atomic", GroupKernel, "Concurrent AP atomic increments on one shared counter", SmpAtomic),
        new("smp-irq-discovery", GroupKernel, "Read APIC capability and per-CPU IDT/IF snapshots without enabling interrupts", SmpInterruptDiscovery),
        new("smp-softirq", GroupKernel, "AP-local software interrupt handler with hardware identity and IRETQ", SmpSoftwareInterrupt, extended: true),
        new("smp-ipi", GroupKernel, "Verify targeted kernel IPI delivery on secondary CPUs", SmpIpi, extended: true),
        new("smp-affinity", GroupKernel, "Target each native AP and verify work and CPU affinity", SmpAffinity, extended: true),
        new("smp-identities", GroupKernel, "Discovered CPUs have distinct APIC identities and online APs have started", SmpIdentities),
        new("smp-topology", GroupKernel, "Managed scheduler CPUs match discovered online CPUs", SmpTopology),
        new("smp-execute", GroupKernel, "Run managed workers and verify CPU-time on each discovered CPU", SmpExecute, extended: true),
        new("threads", GroupKernel, "A managed thread executes its callback", ThreadDispatch),
        new("timer", GroupKernel, "Kernel timer delivers a callback", TimerCallback),
        new("drivers", GroupHardware, "Driver kit is started with registered drivers", DriverState),
        new("devices", GroupHardware, "Driver kit publishes device descriptors", DeviceState),
        new("audio", GroupHardware, "An audio output is published", AudioState),
        new("audioformat", GroupHardware, "Primary audio output has a valid format", AudioFormatState),
        new("network", GroupNetwork, "Network adapter is discoverable", NetworkState),
        new("netlink", GroupNetwork, "Network link is up and ready", NetworkLink),
        new("netconfig", GroupNetwork, "Primary adapter has an IPv4 configuration", NetworkConfig),
        new("disk", GroupStorage, "Block storage geometry is valid", DiskState),
        new("diskread", GroupStorage, "Read first block without modifying disk", DiskRead),
        new("bootprotect", GroupStorage, "Provisioned boot disk and partition remain protected", BootProtection),
        new("mounts", GroupStorage, "VFS mount registry is readable", MountRegistry),
        new("users", GroupStorage, "Users volume is mounted and accessible", UsersMount),
        new("read-dir", GroupStorage, "List the Users directory without modification", ReadDirectory),
        new("path", GroupStorage, "Normalize absolute and logical-volume paths", PathOperations),
        new("shell", GroupKernel, "Command registry resolves core commands", ShellRegistry),
        new("audio-beep", GroupHardware, "Issue a short test tone (audible side effect)", Beep, extended: true),
        new("file-roundtrip", GroupStorage, "Create, write, read and remove a unique test file on Users", FileRoundtrip, extended: true),
    ];

    public static void Register(CommandShell shell)
    {
        MappedFileCommands.Register(shell);
        shell.Register(Category,
            new ShellCommand
            {
                Name = "tests", Usage = "tests", Description = "Show kernel tests (help tests)",
                Execute = static (context, args) => PrintHelp(),
            },
            new ShellCommand
            {
                Name = "test", Usage = "test <name|all>", Description = "Run one named kernel self-test",
                MinArgs = 1, MaxArgs = 1,
                Execute = static (context, args) =>
                {
                    if (!context.IsAdministrator && (string.Equals(args[0], "ring3", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmmap", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmmapall", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmmapsoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmtier", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmtierall", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmtiersoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmcontext", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmcontextall", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmcontextsoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmresumeall", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmresume", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmresumesoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmcomplete", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmbudget", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmmarathon", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmviews", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmstorage", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmcache", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmswap", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmpagersoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmfile", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmfilesoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmstats", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmleases", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmpressure", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmfull", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmall", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmsoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmshared", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmpool", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmcow", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmcowsoak", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "vmregions", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "demandalloc", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "demandpage", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[0], "faultlife", StringComparison.OrdinalIgnoreCase)))
                    {
                        Terminal.Error("The Ring 3 probe requires the administrator console.");
                        return;
                    }

                    RunNamed(args[0]);
                },
            },
            new ShellCommand
            {
                Name = "testgroup", Usage = "testgroup <group> [full]", Description = "Run a category of kernel tests",
                MinArgs = 1, MaxArgs = 2,
                Execute = static (context, args) => RunGroup(args[0], args.Count == 2 ? args[1] : ""),
            },
            new ShellCommand
            {
                Name = "testall", Usage = "testall [full]", Description = "Run the kernel self-test suite",
                MaxArgs = 1,
                Execute = static (context, args) => RunAll(args.Count == 1 ? args[0] : ""),
            },
            new ShellCommand
            {
                Name = "testreport", Usage = "testreport", Description = "Show the last in-kernel test summary",
                Execute = static (context, args) => PrintLastReport(),
            });
    }

    /// <summary>Ordinary help shows only the Tests category. This lists every check.</summary>
    public static void PrintHelp()
    {
        Console.WriteLine("Cosmos in-kernel self-tests; results go to the screen and serial port.");
        Console.WriteLine("  test <name>              Run one check (including extended checks)");
        Console.WriteLine("  testgroup <group>         Run safe tests in one group");
        Console.WriteLine("  testgroup <group> full    Include extended tests in the group");
        Console.WriteLine("  testall                  Run safe tests in every group");
        Console.WriteLine("  testall full             Also run extended tests (CPU stress, temporary file and beep)");
        Console.WriteLine("  testreport               Show the most recent PASS/FAIL/SKIP summary");
        Console.WriteLine("  tests                    Display this catalogue");
        Console.WriteLine("SKIP means a required service/device is unavailable, not a successful test.");
        Console.WriteLine("The test suite does not format or repartition disks or transmit network traffic.");
        string lastGroup = "";
        for (int i = 0; i < s_cases.Length; i++)
        {
            Case current = s_cases[i];
            if (current.Group != lastGroup)
            {
                lastGroup = current.Group;
                Console.WriteLine();
                Console.WriteLine("[" + lastGroup + "]");
            }
            Console.WriteLine("  test " + current.Name.PadRight(18) + current.Description
                + (current.Extended ? " [EXTENDED]" : ""));
        }
    }

    private static void RunNamed(string name)
    {
        if (string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
        {
            RunAll("");
            return;
        }
        for (int i = 0; i < s_cases.Length; i++)
        {
            if (string.Equals(s_cases[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                RunSelection(s_cases[i].Name, null, true, exact: true);
                return;
            }
        }
        WriteLine("[TEST] Unknown test '" + name + "'. Use 'help tests'.");
    }

    private static void RunAll(string mode)
    {
        if (!TryGetFullMode(mode, out bool full))
        {
            return;
        }
        RunSelection(full ? "all/full" : "all/safe", null, full, exact: false);
    }

    private static void RunGroup(string group, string mode)
    {
        if (!TryGetFullMode(mode, out bool full))
        {
            return;
        }
        bool known = false;
        for (int i = 0; i < s_cases.Length; i++)
        {
            if (string.Equals(group, s_cases[i].Group, StringComparison.OrdinalIgnoreCase))
            {
                known = true;
                break;
            }
        }
        if (!known)
        {
            WriteLine("[TEST] Unknown test group '" + group + "'. Use 'help tests'.");
            return;
        }
        RunSelection(full ? group + "/full" : group + "/safe", group, full, exact: false);
    }

    private static bool TryGetFullMode(string value, out bool full)
    {
        full = string.Equals(value, "full", StringComparison.OrdinalIgnoreCase);
        if (value.Length == 0 || full)
        {
            return true;
        }
        WriteLine("[TEST] Invalid mode. Use 'testall [full]' or 'testgroup <group> [full]'.");
        return false;
    }

    /// <summary>Guard against re-entrant test runs from simultaneous consoles.</summary>
    private static void RunSelection(string title, string? group, bool full, bool exact)
    {
        if (Interlocked.CompareExchange(ref s_running, 1, 0) != 0)
        {
            WriteLine("[TEST] Another kernel test run is already in progress.");
            return;
        }
        int passed = 0;
        int failed = 0;
        int skipped = 0;
        int total = 0;
        try
        {
            WriteLine("[TEST] BEGIN " + title);
            for (int i = 0; i < s_cases.Length; i++)
            {
                Case item = s_cases[i];
                if (exact)
                {
                    if (item.Name != title) { continue; }
                }
                else if (item.Name == "ring3" || item.Name == "faultlife" || item.Name == "demandpage" || item.Name == "vmmap" || item.Name == "vmmapall" || item.Name == "vmmapsoak" || item.Name == "vmtier" || item.Name == "vmtierall" || item.Name == "vmtiersoak" || item.Name == "vmcontext" || item.Name == "vmcontextall" || item.Name == "vmcontextsoak" || item.Name == "vmresumeall" || item.Name == "vmresume" || item.Name == "vmresumesoak" || item.Name == "vmcomplete" || item.Name == "vmbudget" || item.Name == "vmmarathon" || item.Name == "vmviews" || item.Name == "vmstorage" || item.Name == "vmcache" || item.Name == "vmswap" || item.Name == "vmpagersoak" || item.Name == "vmfile" || item.Name == "vmfilesoak" || item.Name == "vmstats" || item.Name == "vmleases" || item.Name == "vmpressure" || item.Name == "vmfull" || item.Name == "ipiboot" || item.Name == "vmall" || item.Name == "vmsoak" || item.Name == "vmshared" || item.Name == "vmpool" || item.Name == "vmcow" || item.Name == "vmcowsoak" || item.Name == "vmregions" || item.Name == "demandalloc" || (group is not null && !string.Equals(item.Group, group, StringComparison.OrdinalIgnoreCase))
                    || (!full && item.Extended))
                {
                    continue;
                }
                total++;
                Result result = ExecuteCase(item);
                switch (result.State)
                {
                    case Status.Pass: passed++; break;
                    case Status.Fail: failed++; break;
                    case Status.Skip: skipped++; break;
                }
            }
            s_haveReport = true;
            s_previousPassed = passed;
            s_previousFailed = failed;
            s_previousSkipped = skipped;
            s_previousTotal = total;
            WriteLine("[TEST] SUMMARY total=" + total + " passed=" + passed
                + " failed=" + failed + " skipped=" + skipped);
        }
        finally
        {
            Interlocked.Exchange(ref s_running, 0);
        }
    }

    private static Result ExecuteCase(Case item)
    {
        Result result;
        try
        {
            result = item.Execute();
        }
        catch (Exception ex)
        {
            result = Result.Fail(ex.GetType().Name + ": " + ex.Message);
        }
        string state = result.State == Status.Pass ? "PASS" : result.State == Status.Fail ? "FAIL" : "SKIP";
        WriteLine("[TEST] " + state + " " + item.Group + "/" + item.Name
            + (result.Detail.Length == 0 ? "" : " - " + result.Detail));
        return result;
    }

    private static void PrintLastReport()
    {
        if (!s_haveReport)
        {
            WriteLine("[TEST] No tests have been run yet.");
            return;
        }
        WriteLine("[TEST] LAST total=" + s_previousTotal + " passed=" + s_previousPassed
            + " failed=" + s_previousFailed + " skipped=" + s_previousSkipped);
    }

    private static void WriteLine(string message)
    {
        Console.WriteLine(message);
        Log.WriteString(message);
        Log.WriteString("\n");
    }

    private static Result Arithmetic()
    {
        int a = 17, b = 23;
        return Result.Check(a + b == 40 && a * b == 391 && b - a == 6
            && b / a == 1 && b % a == 6, "signed math");
    }

    private static Result CheckedOverflow()
    {
        try
        {
            int max = int.MaxValue;
            int overflow = checked(max + 1);
            return Result.Fail("overflow was not detected: " + overflow);
        }
        catch (OverflowException) { return Result.Pass("overflow trapped"); }
    }

    private static Result UnsignedMath()
    {
        ulong a = 4_000_000_000UL;
        return Result.Check(a + 100UL == 4_000_000_100UL && a % 3UL == 1UL,
            "64-bit unsigned arithmetic");
    }

    private static Result Bitwise()
    {
        uint a = 0xAA55;
        uint b = 0x0FF0;
        return Result.Check((a & b) == 0x0A50 && (a | b) == 0xAFF5
            && (a ^ b) == 0xA5A5 && (~0u) == uint.MaxValue, "bit operations");
    }

    private static Result ShiftOperations()
    {
        uint value = 1;
        return Result.Check((value << 8) == 256 && (256u >> 4) == 16
            && ((0x80000000u >> 31) == 1), "bit shifts");
    }

    private static Result Comparisons()
    {
        int a = -2, b = 5;
        return Result.Check(a < b && b > a && a != b && !(a == b) && (a < 0 || b < 0),
            "relational expressions");
    }

    private static Result FloatingPoint()
    {
        double value = 1.5d * 4d;
        float small = 2.5f + 0.5f;
        return Result.Check(value == 6d && small == 3f, "double/float operations");
    }

    private static Result Arrays()
    {
        int[] values = [2, 3, 5, 7];
        values[1] = 11;
        return Result.Check(values.Length == 4 && values[1] == 11 && values[3] == 7,
            "array indexing");
    }

    private static Result ArrayCopy()
    {
        byte[] source = [1, 2, 3, 4];
        byte[] destination = new byte[4];
        Array.Copy(source, destination, source.Length);
        destination[0] = 9;
        return Result.Check(source[0] == 1 && destination[0] == 9 && destination[3] == 4,
            "array copy isolation");
    }

    private static Result Spans()
    {
        byte[] data = [1, 2, 3, 4, 5];
        Span<byte> span = data.AsSpan(1, 3);
        span[1] = 8;
        return Result.Check(span.Length == 3 && data[2] == 8 && data[0] == 1,
            "span slicing");
    }

    private static Result StackAllocation()
    {
        Span<byte> bytes = stackalloc byte[8];
        bytes.Fill(0x5A);
        bytes[7] = 0x11;
        return Result.Check(bytes[0] == 0x5A && bytes[7] == 0x11, "stack span");
    }

    private static Result Strings()
    {
        string value = string.Concat("Cos", "mos");
        return Result.Check(value.Length == 6 && value.Substring(3) == "mos",
            "string construction");
    }

    private static Result StringCase()
    {
        return Result.Check(string.Equals("Cosmos", "Cosmos", StringComparison.Ordinal)
            && !string.Equals("Cosmos", "cosmos", StringComparison.Ordinal), "ordinal equality");
    }

    private static Result StringTrim()
    {
        string value = "  Cosmos  ".Trim();
        return Result.Check(value == "Cosmos" && value.StartsWith("Cos", StringComparison.Ordinal),
            "trim/prefix");
    }

    private static Result StringSplit()
    {
        string[] parts = "one two three".Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Result.Check(parts.Length == 3 && parts[0] == "one" && parts[2] == "three",
            "split tokens");
    }

    private static Result NumberParse()
    {
        return Result.Check(int.TryParse("12345", out int a) && a == 12345
            && !int.TryParse("not-a-number", out _), "int parsing");
    }

    private static Result HexFormat()
    {
        return Result.Check(255.ToString("X2") == "FF" && 16.ToString("X2") == "10",
            "hexadecimal formatting");
    }

    private static Result ListOperations()
    {
        List<int> list = [3, 5, 7];
        list.RemoveAt(1);
        list.Add(11);
        return Result.Check(list.Count == 3 && list[1] == 7 && list[2] == 11,
            "List<int> operations");
    }

    private static Result DictionaryOperations()
    {
        Dictionary<string, int> values = new();
        values.Add("alpha", 1);
        values["alpha"] = 4;
        return Result.Check(values.TryGetValue("alpha", out int result)
            && result == 4 && !values.ContainsKey("beta"), "dictionary lookup");
    }

    private static Result Exceptions()
    {
        try { ThrowKnownException(); }
        catch (InvalidOperationException ex)
        {
            return Result.Check(ex.Message == "cosmos-test", "caught correct exception");
        }
        return Result.Fail("exception not thrown");
    }

    private static void ThrowKnownException() => throw new InvalidOperationException("cosmos-test");

    private static Result FinallyBlock()
    {
        int value = 0;
        try { value++; }
        finally { value++; }
        return Result.Check(value == 2, "finally executed");
    }

    private static Result Delegates()
    {
        Func<int, int> multiply = static value => value * 3;
        return Result.Check(multiply(7) == 21, "delegate invocation");
    }

    private static Result ObjectIdentity()
    {
        object first = new();
        object second = new();
        return Result.Check(ReferenceEquals(first, first) && !ReferenceEquals(first, second),
            "distinct object identities");
    }

    private static Result ManagedMemoryCopy()
    {
        byte[] input = new byte[128];
        byte[] output = new byte[128];
        for (int i = 0; i < input.Length; i++) { input[i] = (byte)(i ^ 0x55); }
        Array.Copy(input, output, input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] != output[i]) { return Result.Fail("byte mismatch at " + i); }
        }
        return Result.Pass("128 bytes copied");
    }

    private static Result HeapAllocation()
    {
        byte[] values = new byte[4096];
        values[0] = 0x12;
        values[2048] = 0x34;
        values[4095] = 0x56;
        return Result.Check(values[0] == 0x12 && values[2048] == 0x34
            && values[4095] == 0x56, "4096-byte managed object");
    }

    private static Result Boot() => Result.Check(BootTiming.IsComplete, "primary shell ready");

    private static Result ConsoleState() => Result.Check(KernelConsole.IsInitialized
        && KernelConsole.Default.Cols > 0 && KernelConsole.Default.Rows > 0,
        "console initialized");

    private static bool VerifyMembers(ulong pid, int expected)
    {
        int limit = MemoryDiagnostics.ProcessCapacity;
        int threads = 0;
        bool found = false;
        for (int i = 0; i < limit; i++)
        {
            if (MemoryDiagnostics.ProcessSnapshot(i, out ulong current, out int members,
                out ulong pages, out _, out bool stopping) && current == pid)
            {
                found = !stopping && members == expected && pages == (ulong)expected + 4;
            }

            if (MemoryDiagnostics.MemberSnapshot(pid, i, out _, out uint cpu, out _, out _, out _))
            {
                if (cpu >= SchedulerDiagnostics.CpuCount)
                {
                    return false;
                }

                threads++;
            }
        }

        return found && threads == expected;
    }

    private static Result ProcessIpcTest()
    {
        ulong first = 0;
        ulong second = 0;
        try
        {
            uint status = MemoryDiagnostics.StartWorkers(1, out first);
            if (status is 2 or 4 or 6)
            {
                return Result.Skip("worker setup unavailable, status " + status);
            }

            if (status != 1 || MemoryDiagnostics.StartWorkers(2, out second) != 1)
            {
                return Result.Fail("IPC process startup");
            }

            byte[] body = new byte[65537];
            body[0] = 42;
            body[^1] = 99;
            byte[] small = new byte[] { 7 };
            byte[] output = new byte[body.Length];
            if (MemoryDiagnostics.IpcSend(first, second, body, out ulong request) != 1 || request == 0 ||
                MemoryDiagnostics.IpcSend(first, second, small, out ulong next) != 1 || next <= request ||
                MemoryDiagnostics.IpcCall(first, second, body, out ulong call) != 1 || call <= next ||
                MemoryDiagnostics.IpcStats(second, out int count, out ulong bytes, out _, out _, out _) != 1 ||
                count != 2 || bytes != (ulong)body.Length + 1)
            {
                return Result.Fail("queued bytes, IDs or direct echo");
            }

            if (MemoryDiagnostics.IpcRead(second, true, Span<byte>.Empty, out int size, out ulong peer,
                out ulong id, out bool reply) != 1 || size != body.Length || peer != first || id != request || reply ||
                MemoryDiagnostics.IpcRead(second, false, small, out size, out _, out _, out _) != 31 || size != body.Length ||
                MemoryDiagnostics.IpcRead(second, false, output, out size, out peer, out id, out reply) != 1 ||
                size != body.Length || peer != first || id != request || reply || !output.AsSpan().SequenceEqual(body))
            {
                return Result.Fail("peek, short buffer or binary message");
            }

            if (MemoryDiagnostics.IpcReply(second, small, out id) != 1 || id != request ||
                MemoryDiagnostics.IpcReply(second, small, out _) != 32 ||
                MemoryDiagnostics.IpcRead(first, false, output, out size, out peer, out id, out reply) != 1 ||
                size != 1 || output[0] != 7 || peer != second || id != request || !reply ||
                MemoryDiagnostics.IpcRead(second, false, output, out size, out peer, out id, out reply) != 1 ||
                size != 1 || peer != first || id != next || reply || output[0] != 7)
            {
                return Result.Fail("one-shot reply, correlation or FIFO order");
            }

            if (MemoryDiagnostics.IpcStats(first, out count, out bytes, out ulong sent, out ulong received,
                out ulong calls) != 1 || count != 0 || bytes != 0 || sent != 2 || received != 1 || calls != 1 ||
                MemoryDiagnostics.IpcSend(second, second, small, out _) != 1 ||
                MemoryDiagnostics.IpcClear(second, out int discarded) != 1 || discarded != 1 ||
                MemoryDiagnostics.IpcReply(second, small, out _) != 32 ||
                MemoryDiagnostics.IpcRead(second, true, Span<byte>.Empty, out _, out _, out _, out _) != 30)
            {
                return Result.Fail("IPC counters, loopback or clear");
            }

            if (MemoryDiagnostics.IpcSend(first, second, small, out _) != 1 ||
                MemoryDiagnostics.StopWorkers(second) != 1 ||
                MemoryDiagnostics.IpcSend(first, second, small, out _) != 22 ||
                MemoryDiagnostics.PingWorkers(first) != 1 || MemoryDiagnostics.StopWorkers(first) != 1)
            {
                return Result.Fail("pending shutdown, expired target or surviving sender");
            }

            first = second = 0;
            return Result.Pass("binary FIFO, short read, reply IDs, echo, counters, clear and shutdown");
        }
        finally
        {
            if (first != 0)
            {
                MemoryDiagnostics.StopWorkers(first);
            }

            if (second != 0)
            {
                MemoryDiagnostics.StopWorkers(second);
            }
        }
    }

    private static Result ProcessRegistryTest()
    {
        if (MemoryDiagnostics.StartWorkers(0, out _) == 1 || MemoryDiagnostics.StopWorkers(0) == 1)
        {
            return Result.Fail("invalid worker count or PID accepted");
        }

        ulong first = 0;
        ulong second = 0;
        try
        {
            uint status = MemoryDiagnostics.StartWorkers(3, out first);
            if (status is 2 or 4 or 6)
            {
                return Result.Skip("worker setup unavailable, status " + status);
            }

            if (status != 1)
            {
                return Result.Fail("first process startup status " + status);
            }

            status = MemoryDiagnostics.StartWorkers(2, out second);
            if (status != 1 || second <= first || !VerifyMembers(first, 3) || !VerifyMembers(second, 2))
            {
                return Result.Fail("two-process accounting or startup status " + status);
            }

            if (MemoryDiagnostics.PingWorkers(first) != 1 || MemoryDiagnostics.PingWorkers(second) != 1 ||
                MemoryDiagnostics.StopWorkers(first) != 1 || MemoryDiagnostics.PingWorkers(first) != 22 ||
                MemoryDiagnostics.StopWorkers(first) != 22)
            {
                return Result.Fail("worker replies, shutdown or expired PID");
            }

            first = 0;
            if (!VerifyMembers(second, 2) || MemoryDiagnostics.PingWorkers(second) != 1 ||
                MemoryDiagnostics.StopWorkers(second) != 1 || MemoryDiagnostics.PingWorkers(second) != 22)
            {
                return Result.Fail("surviving process or final cleanup");
            }

            second = 0;
            return Result.Pass("five workers, two PIDs, independent shutdown and stale PID rejection");
        }
        finally
        {
            if (first != 0)
            {
                MemoryDiagnostics.StopWorkers(first);
            }

            if (second != 0)
            {
                MemoryDiagnostics.StopWorkers(second);
            }
        }
    }

    private static Result ProcessLifetimeTest()
    {
        uint status = MemoryDiagnostics.TestProcessLifetime();
        return status switch
        {
            1 => Result.Pass("two distinct PIDs, shared mapping survived writer exit, final pages reclaimed"),
            2 => Result.Skip("requires four-level x64 paging without PCID"),
            4 => Result.Skip("scratch slot occupied"),
            6 => Result.Skip("requires two free root slots and managed Stride workers"),
            7 => Result.Fail("worker did not resume"),
            8 => Result.Fail("owner mismatch during detach"),
            10 => Result.Fail("process workers did not rendezvous"),
            11 => Result.Fail("process worker timeout"),
            13 => Result.Fail("process rejected attachment"),
            14 => Result.Fail("process ID allocation or uniqueness"),
            15 => Result.Fail("last-thread cleanup or account closure"),
            16 => Result.Fail("shared token or premature page release"),
            17 => Result.Fail("reader lost its mapping after writer exit"),
            _ => Result.Fail("process lifetime diagnostic status " + status),
        };
    }

    private static Result InterruptBootTest() => CheckInterruptState(true);

    private static Result CheckInterruptState(bool requireBoot)
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("scheduler and hardware topology disagree");
        }

        if (count == 1)
        {
            return Result.Skip("single CPU, no remote interrupt target");
        }

        uint verified = 0;
        uint available = 0;
        for (uint cpu = 1; cpu < count; cpu++)
        {
            uint status = MemoryDiagnostics.InterruptBootStatus(cpu, out uint backend, out bool ready);
            string mode = backend == 1 ? "x2APIC" : backend == 2 ? "xAPIC" : "unavailable";
            string detail = status switch
            {
                1 => "delivered",
                2 => "boot check incomplete",
                3 => "no supported controller",
                4 => "untracked APIC identity",
                5 => "local gate or controller check failed",
                6 => "send rejected",
                7 => "delivery unconfirmed",
                _ => "no startup record",
            };
            if (requireBoot || !ready || status != 1)
            {
                WriteLine("[IPIBOOT] CPU " + cpu + " " + mode + " boot=" + detail + " ready=" + ready);
            }

            if (status == 1)
            {
                verified++;
            }

            if (ready && backend != 0)
            {
                available++;
            }
        }

        string summary = "boot deliveries " + verified + "/" + (count - 1)
            + " ready now " + available + "/" + (count - 1);
        return Result.Check(available == count - 1 && (!requireBoot || verified == count - 1), summary);
    }

    private static Result FilePageTest() => RunFilePages(1);

    private static Result FilePageSoak() => RunFilePages(4);

    private static Result MappingTest() => RunFilePages(1, 13);

    private static Result MappingSoak() => RunFilePages(8, 13);

    private static Result MappingAllTest()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count > 64 || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("mapping test requires consistent CPU counts");
        }

        return RunFilePages((int)count, 14);
    }

    private static Result TierTest() => RunFilePages(1, 11);

    private static Result TierSoak() => RunFilePages(8, 11);

    private static Result TierAllTest()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count > 64 || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("tier test requires consistent CPU counts");
        }

        return RunFilePages((int)count, 12);
    }

    private static Result ContextTest() => RunContextPairs(1, false);

    private static Result ContextAllTest() => RunContextPairs(1, true);

    private static Result ContextSoak() => RunContextPairs(8, true);

    private static Result RunContextPairs(int rounds, bool sweep)
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count > 64 || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("context test requires consistent online CPU counts");
        }

        uint pairs = sweep ? (count + 1) / 2 : 1u;
        int updates = 0;
        for (int round = 0; round < rounds; round++)
        {
            for (uint pair = 0; pair < pairs; pair++)
            {
                uint first = (pair * 2 + (uint)round) % count;
                uint second = (first + 1) % count;
                uint status = MemoryDiagnostics.TestContextPair(first, second, out ulong left, out ulong right,
                    out int completed);
                WriteLine("[VMCONTEXT] round " + (round + 1) + "/" + rounds + " CPUs " + first
                    + "/" + second + " PIDs " + left + "/" + right + " updates " + completed + " status " + status);
                if (status != 1)
                {
                    return status switch
                    {
                        92 => Result.Fail("worker migration failed"),
                        134 => Result.Fail("unexpected context owner CPU"),
                        250 => Result.Fail("invalid saved context, frame or identity"),
                        251 => Result.Fail("integer, x87, XMM, stack, page or fault state mismatch"),
                        252 => Result.Fail("context pager setup failed"),
                        253 => Result.Fail("unexpected continuation"),
                        254 => Result.Fail("working set change or process rendezvous failed"),
                        255 => Result.Fail("worker cancelled or CPU changed"),
                        256 => Result.Fail("context page allocation failed"),
                        257 => Result.Fail("fresh page contained stale data"),
                        258 => Result.Fail("restored page mismatch"),
                        259 => Result.Fail("user write or lease return failed"),
                        260 => Result.Fail("terminal fault or final rendezvous failed"),
                        261 => Result.Fail("final compressed page comparison failed"),
                        262 => Result.Fail("compressed writeback accounting failed"),
                        263 => Result.Fail("frame limit or process cleanup mismatch"),
                        264 => Result.Fail("context pair timed out"),
                        265 => Result.Fail("duplicate PID or incomplete execution"),
                        267 => Result.Fail("CPU floating-point or SSE context unavailable"),
                        268 => Result.Fail("x87, MXCSR or XMM state changed on guest exit"),
                        269 => Result.Fail("saved floating-point state changed before restart"),
                        266 => Result.Fail("dense page refusal or retry lost data"),
                        _ => Result.Fail("context status " + status),
                    };
                }

                updates += completed;
            }
        }

        if (count != SchedulerDiagnostics.CpuCount || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("CPU topology changed during context sweep");
        }

        return Result.Pass(updates + " verified integer, x87 and SIMD updates across " + (updates / 32) + " processes");
    }

    private static Result ResumeAllTest()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count > int.MaxValue || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("scheduler, discovery and online counts must agree");
        }

        return RunFilePages((int)count, 10);
    }

    private static Result ResumeTest() => RunFilePages(1, 8);

    private static Result ResumeSoak() => RunFilePages(8, 8);

    private static Result CompleteMemoryTest()
    {
        Result core = FullMemoryTest();
        if (core.State != Status.Pass)
        {
            return core;
        }

        WriteLine("[VMCOMPLETE] " + core.Detail);
        Result contexts = ContextAllTest();
        if (contexts.State != Status.Pass)
        {
            return contexts;
        }

        WriteLine("[VMCOMPLETE] " + contexts.Detail);
        Result storage = RunFilePages(16, 9);
        if (storage.State != Status.Pass)
        {
            return storage;
        }

        return Result.Pass("22 VM checks, all-CPU context sweep and 16 storage workers including two guest demand streams");
    }

    private static Result BudgetTest() => RunFilePages(1, 6);

    private static Result MemoryMarathon() => RunFilePages(20, 7);

    private static Result ViewTest() => RunFilePages(1, 4);

    private static Result StorageTest() => RunFilePages(8, 5);

    private static Result CacheTest() => RunFilePages(1, 1);

    private static Result SwapTest() => RunFilePages(1, 2);

    private static Result PagerSoak() => RunFilePages(8, 3);

    private static Result RunFilePages(int cycles, int workload = 0)
    {
        if (!FatBootstrap.UsersReady)
        {
            return Result.Skip("Users volume is not mounted");
        }

        long missing = 0;
        long upgrades = 0;
        for (int cycle = 1; cycle <= cycles; cycle++)
        {
            uint target = (uint)(cycle - 1);
            int kind = workload switch
            {
                3 => 1 + (cycle - 1) % 2,
                4 => 3,
                5 => (cycle - 1) % 4,
                6 => 4,
                7 => (cycle - 1) % 5,
                8 => 5,
                9 => (cycle - 1) % 8,
                13 => 7,
                14 => 7,
                11 => 6,
                12 => 6,
                10 => 5,
                _ => workload,
            };
            string path = kind == 7 ? "Users:/VM136.TMP" : kind == 6 ? "Users:/VM135.TMP" : kind == 5 ? "Users:/VM132.TMP" : kind == 4 ? "Users:/VM131.TMP" : kind == 0 ? "Users:/VM128.TMP" : kind == 3 ? "Users:/VM130.TMP" : "Users:/VM129.TMP";
            string label = workload == 14 ? "[VMMAP CPU " + target + "]" : kind == 7 ? "[VMMAP]" : workload == 12 ? "[VMTIER CPU " + target + "]" : kind == 6 ? "[VMTIER]" : workload == 10 ? "[VMRESUME CPU " + target + "]" : kind == 5 ? "[VMRESUME]" : kind == 4 ? "[VMBUDGET]" : kind == 0 ? "[VMFILE]" : kind == 1 ? "[VMCACHE]" : kind == 2 ? "[VMSWAP]" : "[VMVIEWS]";
            uint status = 9;
            ulong pid = 0;
            int reads = 0;
            int writes = 0;
            int fileWrites = 0;
            int fileMerged = 0;
            int swapWrites = 0;
            int swapMerged = 0;
            Thread worker = new(() =>
            {
                try
                {
                    status = kind == 0 ? MemoryDiagnostics.TestFilePages(out pid, out reads, out writes)
                        : kind == 7 ? MemoryDiagnostics.TestFileMapping(workload == 14 ? target : uint.MaxValue,
                            out pid, out reads, out writes)
                        : kind == 6 ? MemoryDiagnostics.TestTieredPages(workload == 12 ? target : uint.MaxValue,
                            out pid, out reads, out writes)
                        : kind == 5 ? MemoryDiagnostics.TestResumeAccounting(workload == 10 ? target : uint.MaxValue,
                            out pid, out reads, out writes, out fileWrites, out fileMerged, out swapWrites, out swapMerged)
                        : kind == 4 ? MemoryDiagnostics.TestWorkingSet(out pid, out reads, out writes)
                        : kind == 3 ? MemoryDiagnostics.TestMappedViews(out pid, out reads, out writes)
                        : MemoryDiagnostics.TestPager(kind == 2, out pid, out reads, out writes);
                }
                catch (Exception)
                {
                    status = 9;
                }
            });
            worker.Start();
            if (!worker.Join(kind >= 3 ? 90000 : 30000))
            {
                return Result.Fail("file worker timed out, check " + path + " after it exits");
            }

            if (kind == 5)
            {
                WriteLine(label + " file writebacks " + fileWrites + " merged " + fileMerged
                    + " swap saves " + swapWrites + " merged " + swapMerged);
            }

            WriteLine(label + " cycle " + cycle + "/" + cycles + " PID " + pid
                + (kind == 7 ? " COW splits " : kind == 6 ? " compressed saves " : kind == 5 ? " guest missing-page faults " : " loads ") + reads
                + (kind == 7 ? " rollbacks " : kind == 6 ? " disk saves " : kind == 5 ? " guest write faults " : " writebacks ") + writes + " status " + status);
            if (status != 1)
            {
                return status switch
                {
                    160 => Result.Fail("file mapping parameters rejected"),
                    165 => Result.Fail("file mapping or guard changed"),
                    166 => Result.Fail("expected first-read fault missing"),
                    167 => Result.Fail("file page was not accessed"),
                    168 => Result.Fail("read-only protection mismatch"),
                    169 => Result.Fail("unexpected dirty bit or fault"),
                    170 => Result.Fail("file size or seek failed"),
                    171 => Result.Fail("short page read"),
                    172 => Result.Fail("unexpected file contents on reload"),
                    173 => Result.Fail("page bytes or final-page padding changed"),
                    174 => Result.Fail("writeback or flush failed"),
                    175 => Result.Fail("failed to release file page"),
                    176 => Result.Fail("file page budget or accounting mismatch"),
                    181 => Result.Fail("cannot reopen scratch file"),
                    182 => Result.Fail("initial file write or flush failed"),
                    183 => Result.Fail("reopened length or read count incorrect"),
                    184 => Result.Fail("reopened byte comparison failed"),
                    185 => Result.Fail("Users directory unavailable"),
                    186 => Result.Skip(path + " already exists, left untouched"),
                    187 => Result.Fail("scratch file creation failed"),
                    188 => Result.Fail("scratch file cleanup failed"),
                    190 => Result.Fail("pin, permission or close invariant"),
                    191 => Result.Fail("dirty page lost during failed eviction"),
                    192 => Result.Fail("page-in or reclaim failed"),
                    193 => Result.Fail("Ring 3 access or dirty bit mismatch"),
                    194 => Result.Fail("page data or zero padding mismatch"),
                    195 => Result.Fail("page lease return failed"),
                    196 => Result.Fail("eviction, flush or trim count mismatch"),
                    197 => Result.Fail("swap restore or discard failed"),
                    198 => Result.Fail("resident set or load count mismatch"),
                    199 => Result.Fail("quota, peak or outstanding lease mismatch"),
                    201 => Result.Fail("mapping, range protection or alias visibility"),
                    202 => Result.Fail("active view lease violation"),
                    203 => Result.Fail("private copy or write restart failed"),
                    204 => Result.Fail("shared view or read restart failed"),
                    205 => Result.Fail("copy count, sync or eviction failed"),
                    206 => Result.Fail("reloaded view isolation failed"),
                    207 => Result.Fail("private discard or unmapped access failed"),
                    208 => Result.Fail("view reuse or teardown failed"),
                    209 => Result.Fail("view accounting failed"),
                    210 => Result.Fail("corrupt private page accepted or restore failed"),
                    211 => Result.Fail("budget or extent admission"),
                    212 => Result.Fail("initial file leases"),
                    213 => Result.Fail("pin blocking, resize or clean reclaim"),
                    214 => Result.Fail("sparse page allocation"),
                    215 => Result.Fail("swap exhaustion or retained dirty data"),
                    216 => Result.Fail("old generation reload"),
                    217 => Result.Fail("interrupted spill handling"),
                    218 => Result.Fail("old slot preservation or retry"),
                    219 => Result.Fail("zero-page suppression or slot reuse"),
                    220 => Result.Fail("one-frame alternating access"),
                    221 => Result.Fail("cross-mapping eviction or growth"),
                    222 => Result.Fail("sparse restore mismatch"),
                    223 => Result.Fail("slot retirement"),
                    224 => Result.Fail("budget shutdown"),
                    225 => Result.Fail("swap extent clearing"),
                    226 => Result.Fail("budget accounting"),
                    229 => Result.Fail("cross-page instruction or reload mismatch"),
                    230 => Result.Fail("guest fault state or page flags invalid"),
                    231 => Result.Fail("stream admission or dirty permission"),
                    232 => Result.Fail("missing or unexpected guest fault request"),
                    233 => Result.Fail("stream budget change failed"),
                    234 => Result.Fail("short read published an incomplete frame or failed injection"),
                    235 => Result.Fail("stream page-in failed"),
                    236 => Result.Fail("page contents before restart"),
                    237 => Result.Fail("guest restart, instruction position or accumulator mismatch"),
                    238 => Result.Fail("repeated, skipped or unexpected write"),
                    239 => Result.Fail("dirty accounting failed"),
                    240 => Result.Fail("stream pin release failed"),
                    241 => Result.Fail("stream fault totals incomplete"),
                    245 => Result.Fail("resident frames remain or group close failed"),
                    246 => Result.Fail("file writes and merged commits do not reconcile"),
                    247 => Result.Fail("anonymous writes, merged commits or swap saves disagree"),
                    248 => Result.Fail("swap occupancy, replacements or reloads disagree"),
                    242 => Result.Fail("stream swap clearing failed"),
                    243 => Result.Fail("stream process accounting mismatch"),
                    244 => Result.Fail("guest stream CPU identity changed"),
                    250 => Result.Fail("context or frame admission failed"),
                    251 => Result.Fail("register, x87, XMM, page or stack state mismatch"),
                    267 => Result.Fail("CPU floating-point or SSE context unavailable"),
                    268 => Result.Fail("x87, MXCSR or XMM state changed on guest exit"),
                    269 => Result.Fail("saved floating-point state changed before restart"),
                    270 => Result.Fail("tier setup or frame budget failed"),
                    271 => Result.Fail("unexpected tier continuation"),
                    272 => Result.Fail("tier working set resize failed"),
                    273 => Result.Fail("tier page-in failed"),
                    274 => Result.Fail("backing version mismatch"),
                    275 => Result.Fail("tier update or unpin failed"),
                    276 => Result.Fail("failed spill did not preserve compressed copy"),
                    277 => Result.Fail("failed replacement did not preserve disk copy"),
                    278 => Result.Fail("tier occupancy or drain mismatch"),
                    279 => Result.Fail("tier transition totals or terminal fault mismatch"),
                    280 => Result.Fail("reverse-order tier verification failed"),
                    281 => Result.Fail("zero-page reclamation failed"),
                    282 => Result.Fail("stale contents after zeroing"),
                    283 => Result.Fail("tier close or save count failed"),
                    284 => Result.Fail("tier scratch clearing failed"),
                    285 => Result.Fail("tier CPU or account balance changed"),
                    286 => Result.Fail("damaged page accepted or failed read leaked a frame"),
                    290 => Result.Fail("mapping CPU or quota"),
                    291 => Result.Fail("mapping admission or permission escalation"),
                    292 => Result.Fail("cross-page write or bounds"),
                    293 => Result.Fail("alias visibility or snapshot isolation"),
                    294 => Result.Fail("fork copied pages prematurely or write failed"),
                    295 => Result.Fail("quota rollback or reference accounting"),
                    296 => Result.Fail("read-only denial or writable hardware split"),
                    297 => Result.Fail("partial final page access"),
                    298 => Result.Fail("post-eviction data or split count"),
                    299 => Result.Fail("unmap, revert or shared lifetime"),
                    300 => Result.Fail("stale handle or surviving alias"),
                    301 => Result.Fail("concurrent retirement or lease lifetime"),
                    302 => Result.Fail("mapping cleanup or frame peak"),
                    303 => Result.Fail("application mapping seed failed"),
                    304 => Result.Fail("snapshot sharing or initial accounting"),
                    305 => Result.Fail("two-writer isolation check or timeout"),
                    306 => Result.Fail("original view changed or page copies disagree"),
                    307 => Result.Fail("writer cleanup left private frames"),
                    308 => Result.Fail("public file session or source comparison"),
                    _ => Result.Fail("file mapping status " + status),
                };
            }

            if (pid == 0 || (kind == 7 ? reads != 2 || writes != 1 : kind == 6 ? reads != 8 || writes != 24 : kind == 5 ? reads != 72 || writes != 64 : kind == 4 ? reads < 24 || writes != 18 : kind == 3 ? reads < 36 || writes < 18 :
                reads != (kind == 0 ? 8 : kind == 1 ? 18 : 17) || writes != (kind == 0 ? 2 : kind == 1 ? 9 : 8)))
            {
                return Result.Fail("incomplete file mapping cycle");
            }

            if (kind == 5)
            {
                missing += reads;
                upgrades += writes;
            }
        }

        if ((workload == 10 || workload == 12 || workload == 14) && (SchedulerDiagnostics.CpuCount != (uint)cycles ||
            SmpHardwareDiagnostics.OnlineCount != (uint)cycles ||
            SmpHardwareDiagnostics.DiscoveredCount != (uint)cycles))
        {
            return Result.Fail("CPU topology changed during guest stream sweep");
        }

        if (workload == 13 || workload == 14)
        {
            return Result.Pass("shared edits, private snapshots, rollback and cleanup across " + cycles + " cycles");
        }

        if (workload == 11 || workload == 12)
        {
            return Result.Pass("verified compressed and disk-backed versions, recovery and clearing across " + cycles + " cycles");
        }

        if (workload == 8 || workload == 10)
        {
            return Result.Pass("guest missing-page faults " + missing + ", write faults "
                + upgrades + ", verified faults " + (missing + upgrades));
        }

        if (workload == 9)
        {
            return Result.Pass("sixteen storage workers completed");
        }

        if (workload == 6 || workload == 7)
        {
            return Result.Pass("working set, sparse swap, fault restart and cleanup across " + cycles + " cycles");
        }

        if (workload == 5)
        {
            return Result.Pass("two complete file, cache, swap and mapped view cycles");
        }

        if (workload != 0)
        {
            return Result.Pass("two-frame paging, eviction, reload and cleanup across " + cycles + " cycles");
        }

        return Result.Pass("file-backed paging, private discard, shared flush and cleanup across "
            + cycles + " cycles");
    }

    private static Result PageLeaseTest()
    {
        uint status = MemoryDiagnostics.TestPageLeases();
        return status switch
        {
            1 => Result.Pass("close deferred reclamation until the last borrower returned both pages"),
            143 => Result.Fail("borrower identity or early release"),
            144 => Result.Fail("closed account accepted work or lost a borrowed page"),
            145 => Result.Fail("first return or retained data"),
            146 => Result.Fail("last return, double return or page clearing"),
            _ => Result.Fail("page lease status " + status),
        };
    }

    private static Result PagePressureTest()
    {
        uint status = MemoryDiagnostics.TestPagePressure(out ulong peak, out ulong denied);
        WriteLine("[VMPRESSURE] workers " + SchedulerDiagnostics.CpuCount
            + " contention peak " + peak + " refused " + denied + " status " + status);
        return status switch
        {
            1 => Result.Pass("quota held under competition, independent allocation and recovery passed"),
            90 => Result.Fail("pressure worker startup timeout"),
            91 => Result.Fail("pressure worker completion timeout"),
            148 => Result.Fail("physical allocation unavailable or worker exception"),
            149 => Result.Fail("page budget, peak, denial count or pending reservation"),
            150 => Result.Fail("zero fill or foreign release"),
            151 => Result.Fail("page isolation or release"),
            152 => Result.Fail("grant count, zero limit or resize"),
            153 => Result.Fail("multi-page recovery or independent account changed"),
            _ => Result.Fail("pressure status " + status),
        };
    }

    private static Result PageAccountReport()
    {
        int capacity = MemoryDiagnostics.ProcessCapacity;
        int samples = 0;
        ulong total = 0;
        for (int i = 0; i < capacity; i++)
        {
            if (!MemoryDiagnostics.ProcessSnapshot(i, out ulong pid, out _, out _, out _, out _) ||
                !MemoryDiagnostics.TryReadPageAccount(pid, out ulong pages, out ulong peak,
                    out ulong limit, out ulong pending, out ulong denied, out ulong unavailable, out int leases))
            {
                continue;
            }

            string cap = limit == ulong.MaxValue ? "unlimited" : limit.ToString();
            WriteLine("[VMSTATS] PID " + pid + " pages " + pages + " peak " + peak + " limit " + cap
                + " pending " + pending + " denied " + denied + " unavailable " + unavailable
                + " leases " + leases);
            if (peak < pages || pages > limit || pending > limit - pages || leases < 0)
            {
                return Result.Fail("inconsistent page accounting for PID " + pid);
            }

            total += pages;
            samples++;
        }

        return Result.Pass("sampled " + samples + " live process accounts, " + total + " pages");
    }


    private static Result FullMemoryTest()
    {
        string[] names =
        [
            "ipiboot", "pageowner", "vmleases", "vmpressure", "vmspace", "vmcr3", "vmsched", "vmpair", "vmmigrate",
            "ring3", "faultlife", "demandpage", "demandalloc", "vmpool", "vmregions", "vmcow",
            "vmshared", "vmall", "vmsoak", "pageowner", "vmstats", "ipiboot"
        ];
        int completed = 0;
        foreach (string name in names)
        {
            Case? selected = null;
            foreach (Case candidate in s_cases)
            {
                if (candidate.Name == name)
                {
                    selected = candidate;
                    break;
                }
            }

            if (selected == null)
            {
                return Result.Fail("missing test " + name);
            }

            WriteLine("[VMFULL] step " + (completed + 1) + "/" + names.Length + " " + name);
            Result current = ExecuteCase(selected);
            if (current.State != Status.Pass)
            {
                string reason = "stopped at " + name + " after " + completed + " passes, " + current.Detail;
                return current.State == Status.Skip ? Result.Skip(reason) : Result.Fail(reason);
            }

            completed++;
        }

        return Result.Pass("all " + completed + " memory and interrupt checks passed");
    }

    private static Result AllTranslationTest() => RunTranslationCycles(1, 8);

    private static Result TranslationSoak() => RunTranslationCycles(16, 32);

    private static Result RunTranslationCycles(int cycles, uint rounds)
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("scheduler, discovery and online counts must agree");
        }

        if (count == 1)
        {
            return Result.Skip("all-CPU invalidation requires a secondary processor");
        }

        Result interrupts = CheckInterruptState(false);
        if (interrupts.State != Status.Pass)
        {
            return interrupts;
        }

        for (int cycle = 1; cycle <= cycles; cycle++)
        {
            uint status = 9;
            Thread worker = new(() =>
            {
                try
                {
                    status = MemoryDiagnostics.TestAllTranslations(rounds);
                }
                catch (Exception)
                {
                    status = 9;
                }
            });
            worker.Start();
            if (!worker.Join(30000))
            {
                return Result.Fail("all-CPU worker timeout in cycle " + cycle);
            }

            WriteLine("[VMALL] cycle " + cycle + "/" + cycles + " CPUs " + count
                + " rounds " + rounds + " status " + status);
            if (status != 1)
            {
                return status switch
                {
                    50 => Result.Fail("account still owns pages after close"),
                    76 => Result.Fail("eight-page allocation unavailable"),
                    93 => Result.Fail("worker could not reach bootstrap processor"),
                    94 => Result.Fail("CPU topology or IPI readiness changed after setup"),
                    95 => Result.Fail("unsupported root or occupied mapping"),
                    99 => Result.Fail("CPU exit unconfirmed, eight pages retained, reboot guest"),
                    100 => Result.Fail("mapping test busy or quarantined"),
                    103 => Result.Fail("bootstrap processor read stale data"),
                    104 => Result.Fail("mapping or guard remained present"),
                    105 => Result.Fail("retired frame clearing failed"),
                    106 => Result.Fail("retired frame contents or guard changed"),
                    >= 5000 => Result.Fail("unmap acknowledgement failed at discovery index " + (status - 5000)),
                    >= 4000 => Result.Fail("exit failed at discovery index " + (status - 4000)),
                    >= 3000 => Result.Fail("replacement failed at discovery index " + (status - 3000)),
                    >= 2000 => Result.Fail("arrival failed at discovery index " + (status - 2000)),
                    _ => Result.Fail("all-CPU status " + status),
                };
            }

            if (cycle < cycles)
            {
                Thread.Sleep(10);
            }
        }

        return Result.Pass("verified " + (2UL * rounds * (uint)cycles)
            + " page replacements, " + (2UL * ((rounds + 1) / 2) * (uint)cycles)
            + " intermediate page removals across " + count + " CPUs and " + cycles + " account closures");
    }

    private static Result SharedTranslationTest()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count != SmpHardwareDiagnostics.DiscoveredCount)
        {
            return Result.Fail("scheduler and hardware CPU counts must agree");
        }

        if (count == 1)
        {
            return Result.Skip("shared translation needs two CPUs");
        }

        Result interrupts = CheckInterruptState(false);
        if (interrupts.State != Status.Pass)
        {
            return interrupts;
        }

        for (uint target = 1; target < count; target++)
        {
            uint requested = target;
            uint status = 9;
            Thread worker = new(() =>
            {
                try
                {
                    status = MemoryDiagnostics.TestSharedTranslation(requested);
                }
                catch (Exception)
                {
                    status = 9;
                }
            });
            worker.Start();
            if (!worker.Join(15000))
            {
                return Result.Fail("shared translation timeout on CPU " + requested);
            }

            WriteLine("[VMSHARED] BSP 0 target " + requested + " status " + status);
            if (status != 1)
            {
                return status switch
                {
                    93 => Result.Fail("worker could not reach BSP"),
                    94 => Result.Fail("target CPU unavailable after interrupt setup"),
                    95 => Result.Fail("incompatible root or occupied test address"),
                    96 => Result.Fail("IPI send or rendezvous timeout"),
                    97 => Result.Fail("BSP translation or handshake failed"),
                    98 => Result.Fail("AP root, readback or rendezvous failed"),
                    99 => Result.Fail("unconfirmed AP exit, pages retained, reboot guest"),
                    100 => Result.Fail("shared test busy or quarantined"),
                    _ => Result.Fail("shared translation status " + status),
                };
            }
        }

        return Result.Pass("shared page replacement verified between BSP and all " + (count - 1) + " APs");
    }

    private static Result SharedPoolTest()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        uint status = MemoryDiagnostics.TestSharedPool(count, out uint observed);
        WriteLine("[VMPOOL] verified CPUs " + observed + "/" + count + " status " + status);
        if (status != 1)
        {
            return status >= 1000 && status < 1256
                ? Result.Fail("pool migration did not reach CPU " + (status - 1000))
                : Result.Fail("shared frame pool status " + status);
        }

        if (count == 1)
        {
            return Result.Skip("pool checks passed on one CPU, SMP untested");
        }

        return observed == count
            ? Result.Pass("shared table, unique frames, exhaustion and cleanup")
            : Result.Fail("incomplete scheduler CPU coverage");
    }

    private static Result CopyOnWriteTest() => SnapshotCycles(1);

    private static Result CopyOnWriteSoak() => SnapshotCycles(8);

    private static Result SnapshotCycles(int cycles)
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count == 0 || count > 64 || count != SmpHardwareDiagnostics.DiscoveredCount ||
            count != SmpHardwareDiagnostics.OnlineCount)
        {
            return Result.Fail("copy-on-write requires a consistent scheduler topology");
        }

        uint pairs = (count + 1) / 2;
        for (int cycle = 0; cycle < cycles; cycle++)
        {
            for (uint pair = 0; pair < pairs; pair++)
            {
                uint first = (pair * 2 + (uint)cycle) % count;
                uint second = (first + 1) % count;
                uint status = MemoryDiagnostics.TestCopyOnWrite(first, second, out ulong left, out ulong right);
                WriteLine("[VMCOW] cycle " + (cycle + 1) + "/" + cycles + " CPUs " + first
                    + "/" + second + " writer PIDs " + left + "/" + right + " status " + status);
                if (status != 1)
                {
                    return status switch
                    {
                        81 => Result.Fail("copy-on-write requires NX"),
                        92 => Result.Fail("migration to requested CPU failed"),
                        126 => Result.Fail("guard or read-only alias changed"),
                        127 => Result.Fail("private write, copy or page flags incorrect"),
                        128 => Result.Fail("unexpected handling of refused write"),
                        129 => Result.Fail("shared snapshot changed"),
                        130 => Result.Fail("private copy differs from expected contents"),
                        131 => Result.Fail("private page clearing failed"),
                        132 => Result.Fail("snapshot writers did not rendezvous"),
                        133 => Result.Fail("snapshot worker timed out"),
                        134 => Result.Fail("unexpected CPU or missing PID"),
                        135 => Result.Fail("snapshot PID reused"),
                        136 => Result.Fail("incorrect source ownership"),
                        137 => Result.Fail("source release or double release failed"),
                        138 => Result.Fail("snapshot account did not close"),
                        _ => Result.Fail("copy-on-write status " + status),
                    };
                }
            }
        }

        uint snapshots = pairs * (uint)cycles;
        return Result.Pass(snapshots + " snapshots, " + (2 * snapshots) + " private copies, "
            + (2 * snapshots) + " protected refusals across " + count + " CPUs");
    }

    private static Result RegionTest()
    {
        uint online = SchedulerDiagnostics.CpuCount;
        if (online == 0 || online > 256)
        {
            return Result.Fail("unsupported scheduler CPU count " + online);
        }

        int count = (int)online;
        Thread[] workers = new Thread[count];
        uint[] results = new uint[count];
        uint[] cpus = new uint[count];
        ulong[] ids = new ulong[count];
        bool[] seen = new bool[count];
        int ready = 0;
        int start = 0;
        try
        {
            for (int i = 0; i < count; i++)
            {
                int slot = i;
                workers[i] = new Thread(() =>
                {
                    try
                    {
                        Interlocked.Increment(ref ready);
                        while (Volatile.Read(ref start) == 0)
                        {
                            Thread.Sleep(1);
                        }

                        if (Volatile.Read(ref start) == 1)
                        {
                            results[slot] = MemoryDiagnostics.TestRegions(out ids[slot], out _, out cpus[slot]);
                        }
                    }
                    catch (Exception)
                    {
                        results[slot] = 9;
                    }
                });
                workers[i].Start();
            }

            for (int wait = 0; wait < 500 && Volatile.Read(ref ready) != count; wait++)
            {
                Thread.Sleep(10);
            }
        }
        finally
        {
            Volatile.Write(ref start, Volatile.Read(ref ready) == count ? 1 : -1);
        }

        int covered = 0;
        bool valid = true;
        for (int i = 0; i < count; i++)
        {
            if (!workers[i].Join(10000))
            {
                return Result.Fail("region worker timeout");
            }

            WriteLine("[VM] PID " + ids[i] + " CPU " + cpus[i] + " status " + results[i]);
            if (results[i] != 1 || ids[i] == 0 || cpus[i] >= online)
            {
                valid = false;
            }
            else if (!seen[cpus[i]])
            {
                seen[cpus[i]] = true;
                covered++;
            }
        }

        if (!valid)
        {
            return Result.Fail("region worker failed, see PID and status above");
        }

        for (uint target = 0; target < online; target++)
        {
            if (seen[target])
            {
                continue;
            }

            uint requested = target;
            uint actual = uint.MaxValue;
            ulong pid = 0;
            uint status = 9;
            Thread sweep = new(() =>
            {
                try
                {
                    status = MemoryDiagnostics.TestRegionOnCpu(requested, out pid, out actual);
                }
                catch (Exception)
                {
                    status = 9;
                }
            });
            sweep.Start();
            if (!sweep.Join(10000))
            {
                return Result.Fail("region migration timeout for CPU " + requested);
            }

            WriteLine("[VM] target " + requested + " PID " + pid + " CPU " + actual + " status " + status);
            if (status != 1 || pid == 0 || actual != requested)
            {
                return Result.Fail("region target CPU " + requested + " actual " + actual + " status " + status);
            }

            seen[actual] = true;
            covered++;
        }

        return covered == count
            ? Result.Pass("private pager and teardown verified on " + covered + " CPUs")
            : Result.Fail("successful CPU coverage " + covered + "/" + count);
    }

    private static Result DemandAllocationTest() => RunDemandTest(true);

    private static Result DemandPageTest() => RunDemandTest(false);

    private static Result RunDemandTest(bool allocate)
    {
        uint status = 9;
        ulong pid = 0;
        ulong pages = 0;
        Thread worker = new(() =>
        {
            try
            {
                status = allocate
                    ? MemoryDiagnostics.TestDemandAllocation(out pid, out pages)
                    : MemoryDiagnostics.TestDemandPage(out pid, out pages);
            }
            catch (Exception)
            {
                status = 9;
            }
        });
        worker.Start();
        if (!worker.Join(10000))
        {
            return Result.Fail("first-write worker timed out");
        }

        WriteLine("[DEMAND] PID " + pid + " pages before exit " + pages + " status " + status);
        return status switch
        {
            1 when pid != 0 && pages != 0 && MemoryDiagnostics.PingWorkers(pid) == 22 =>
                Result.Pass(allocate
                    ? "two post-fault allocations, stores, unmaps and releases, PID retired"
                    : "first write retried, zero fill and guard verified, PID retired"),
            140 => Result.Fail("process quota did not refuse or recover"),
            141 => Result.Fail("live process page count or unsafe budget reduction"),
            142 => Result.Fail("peak usage or release accounting"),
            73 => Result.Fail("invalid backing frame"),
            75 => Result.Fail("missing-page trap or baseline accounting"),
            76 => Result.Fail("physical page unavailable"),
            77 => Result.Fail("page ownership or CPU changed"),
            78 => Result.Fail("retry did not complete"),
            79 => Result.Fail("store, release or double-release check"),
            67 => Result.Fail("page was already mapped"),
            68 => Result.Fail("reserved frame was not clear"),
            69 => Result.Fail("mapping, dirty bit, guard or retried write mismatch"),
            70 => Result.Fail("unexpected data outside the written byte"),
            _ => Result.Fail("demand page status " + status),
        };
    }

    private static Result FaultLifeTest()
    {
        uint setup = MemoryDiagnostics.StartWorkers(1, out ulong peer);
        if (setup != 1)
        {
            return Result.Fail("peer startup status " + setup);
        }

        try
        {
            byte[] marker = new byte[] { 19, 115, 7 };
            if (MemoryDiagnostics.IpcSend(peer, peer, marker, out ulong id) != 1)
            {
                return Result.Fail("peer mailbox setup");
            }

            ulong previous = 0;
            foreach (bool guard in new bool[] { false, true })
            {
                uint status = 9;
                ulong pid = 0;
                ulong pages = 0;
                Thread owner = new(() =>
                {
                    try
                    {
                        status = MemoryDiagnostics.TestFaultOwner(guard, out pid, out pages);
                    }
                    catch (Exception)
                    {
                        status = 9;
                    }
                });
                owner.Start();
                if (!owner.Join(10000))
                {
                    return Result.Fail("fault owner timed out");
                }

                string phase = guard ? "stack guard" : "read-only code";
                WriteLine("[FAULT] " + phase + " PID " + pid + " pages before exit " + pages + " status " + status);
                if (status != 1 || pid <= previous || pid == peer || pages == 0)
                {
                    return Result.Fail(phase + " owner status " + status);
                }

                if (MemoryDiagnostics.PingWorkers(pid) != 22 || MemoryDiagnostics.PingWorkers(peer) != 1 ||
                    MemoryDiagnostics.IpcSend(peer, pid, marker, out _) != 22)
                {
                    return Result.Fail("stale PID or surviving peer after " + phase);
                }

                previous = pid;
            }

            byte[] output = new byte[marker.Length];
            if (MemoryDiagnostics.IpcRead(peer, false, output, out int length, out ulong sender,
                out ulong received, out bool reply) != 1 || length != marker.Length ||
                !output.AsSpan().SequenceEqual(marker) || sender != peer || received != id || reply)
            {
                return Result.Fail("peer message changed during fault recovery");
            }

            if (MemoryDiagnostics.StopWorkers(peer) != 1)
            {
                return Result.Fail("peer shutdown");
            }

            peer = 0;
            return Result.Pass("two fault owners reclaimed, retired PIDs rejected, peer message intact");
        }
        finally
        {
            if (peer != 0)
            {
                MemoryDiagnostics.StopWorkers(peer);
            }
        }
    }

    private static Result RingTransitionTest()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        uint status = 9;
        uint cpu = uint.MaxValue;
        uint passed = 0;
        uint detach = 0;
        Thread worker = new(() =>
        {
            try
            {
                status = MemoryDiagnostics.StartWorkers(1, out ulong peer);
                if (status != 1)
                {
                    return;
                }

                try
                {
                    status = MemoryDiagnostics.PingWorkers(peer) == 1
                        ? MemoryDiagnostics.TestRingTransition(out cpu, out passed, out detach)
                        : 51u;
                    if (status == 1 && MemoryDiagnostics.PingWorkers(peer) != 1)
                    {
                        status = 52;
                    }
                }
                finally
                {
                    if (MemoryDiagnostics.StopWorkers(peer) != 1 && status == 1)
                    {
                        status = 53;
                    }
                }
            }
            catch (Exception)
            {
                status = 9;
            }
        });
        worker.Start();
        if (!worker.Join(20000 + (int)count * 1000))
        {
            return Result.Fail("Ring 3 diagnostic worker timed out");
        }

        string last = cpu == uint.MaxValue ? "none" : cpu.ToString();
        WriteLine("[RING3] CPU " + last + "  passed " + passed + "/" + count
            + "  status " + status + "  detach " + detach);
        if (status == 1 && (passed != count || detach != 1 || count == 0))
        {
            return Result.Fail("incomplete CPU coverage or detach");
        }

        return status switch
        {
            1 => Result.Pass("user return, write fault and second return on " + count + " CPUs, peer responded"),
            0 => Result.Fail("unable to allocate test pages"),
            2 or 4 or 6 => Result.Skip("diagnostic root unavailable, status " + status),
            5 => Result.Fail("private root dispatch or restore failed"),
            7 => Result.Fail("no scheduler resume before detach"),
            8 => Result.Fail("unable to detach private root"),
            12 => Result.Fail("scheduler migration failed"),
            41 => Result.Fail("unsupported control registers or unexpected CPU"),
            42 => Result.Fail("missing supervisor scratch root"),
            43 or 44 => Result.Fail("invalid GDT, IDT or TSS, status " + status),
            54 => Result.Fail("bootstrap task register setup failed"),
            55 => Result.Fail("task register selector outside GDT"),
            56 => Result.Fail("unexpected task descriptor type or size"),
            57 => Result.Fail("invalid task state address"),
            58 => Result.Fail("private GDT or I/O bitmap validation failed"),
            59 => Result.Fail("user return frame setup failed"),
            45 => Result.Fail("first user return frame"),
            46 => Result.Fail("expected user write protection fault"),
            47 => Result.Fail("post-fault user return frame"),
            48 => Result.Fail("root or descriptor table restoration"),
            49 => Result.Fail("code or stack marker"),
            50 => Result.Fail("test page reclamation"),
            51 => Result.Fail("peer unavailable before transition"),
            52 => Result.Fail("peer unavailable after fault"),
            53 => Result.Fail("peer shutdown"),
            _ => Result.Fail("Ring 3 worker status " + status),
        };
    }

    private static Result RootMigrationTest()
    {
        uint count = SchedulerDiagnostics.CpuCount;
        if (count < 2)
        {
            return Result.Skip("requires at least two scheduler CPUs");
        }

        uint status = 9;
        Thread worker = new(() =>
        {
            try
            {
                status = MemoryDiagnostics.TestRootMigration();
            }
            catch (Exception)
            {
                status = 9;
            }
        });
        worker.Start();
        if (!worker.Join(5000 + (int)count * 1000))
        {
            return Result.Fail("private root migration timed out");
        }

        return status switch
        {
            1 => Result.Pass("private page verified on " + count + " CPUs including return to origin"),
            2 => Result.Skip("requires four-level x64 paging without PCID"),
            4 => Result.Skip("scratch slot occupied"),
            6 => Result.Skip("requires a free diagnostic slot and a managed Stride worker"),
            5 => Result.Fail("root activation or restoration failed"),
            7 => Result.Fail("no verified resume"),
            8 => Result.Fail("owner mismatch on detach, frames retained"),
            12 => Result.Fail("CPU transfer, owner or private page token mismatch"),
            _ => Result.Fail("root migration status " + status),
        };
    }

    private static Result RootPairTest()
    {
        uint status = MemoryDiagnostics.TestRootPair();
        return status switch
        {
            1 => Result.Pass("two overlapping owners resumed with distinct markers and detached"),
            2 => Result.Skip("requires four-level x64 paging without PCID"),
            4 => Result.Skip("scratch slot occupied"),
            6 => Result.Skip("requires two available diagnostic slots and managed Stride workers"),
            7 => Result.Fail("one worker did not switch away and resume"),
            8 => Result.Fail("owner mismatch on detach, frames retained"),
            10 => Result.Fail("workers did not rendezvous while bound"),
            11 => Result.Fail("worker join timeout"),
            _ => Result.Fail("paired root diagnostic status " + status),
        };
    }

    private static Result ScheduledRootTest()
    {
        uint status = 9;
        Thread worker = new(() =>
        {
            try
            {
                status = MemoryDiagnostics.TestScheduledRoot();
            }
            catch (Exception)
            {
                status = 9;
            }
        });
        worker.Start();
        if (!worker.Join(5000))
        {
            return Result.Fail("scheduled root worker timed out");
        }

        return status switch
        {
            1 => Result.Pass("private CR3 restored on dispatch and kernel CR3 restored on detach"),
            2 => Result.Skip("requires four-level x64 paging without PCID"),
            4 => Result.Skip("scratch slot occupied"),
            6 => Result.Skip("requires an unpinned managed Stride worker and a free diagnostic slot"),
            7 => Result.Fail("no actual switch away and resume observed"),
            8 => Result.Fail("owner mismatch on detach, frames retained"),
            _ => Result.Fail("scheduled root diagnostic status " + status),
        };
    }

    private static Result RootSwitchTest()
    {
        uint status = MemoryDiagnostics.TestRootSwitch();
        return status switch
        {
            0 => Result.Fail("unable to allocate private roots"),
            1 => Result.Pass("CR3 A-B-A markers matched and original root restored"),
            2 => Result.Skip("requires four-level x64 paging without PCID and a valid direct map"),
            3 => Result.Fail("private frame or page-table validation failed"),
            4 => Result.Skip("scratch PML4 slot already occupied"),
            5 => Result.Fail("CR3 marker mismatch after restoration"),
            _ => Result.Fail("unexpected root-switch status " + status),
        };
    }

    private static Result AddressSpaceTest()
    {
        return Result.Check(MemoryDiagnostics.TestAddressSpaces(), "Offline x64 mapping, permissions and reclamation");
    }

    private static Result PageOwnership()
    {
        return Result.Check(MemoryDiagnostics.TestPageOwnership(), "Page ownership, clearing and reclamation");
    }

    private static Result MemoryStatistics()
    {
        ulong total = MemoryDiagnostics.TotalPages;
        ulong free = MemoryDiagnostics.FreePages;
        ulong size = MemoryDiagnostics.PageSizeBytes;
        return Result.Check(total > 0 && free <= total && size >= 512,
            "pages=" + total + ", free=" + free + ", page bytes=" + size);
    }

    private static Result SchedulerState() => Result.Check(SchedulerDiagnostics.IsInitialized
        && SchedulerDiagnostics.IsRunning, "scheduler active");

    private static Result CpuCount()
    {
        if (!SchedulerDiagnostics.IsInitialized) { return Result.Skip("scheduler not initialized"); }
        uint count = SchedulerDiagnostics.CpuCount;
        return Result.Check(count > 0, "CPUs reported=" + count);
    }

    /// <summary>
    /// Proves secondary processors actually ran native arithmetic. This is not
    /// evidence of managed multi-core scheduling; smp-execute tests that.
    /// </summary>
    private static Result SmpNative()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        WriteLine("[SMP] Limine discovered=" + count + " online native=" + online
            + " managed scheduler=" + SchedulerDiagnostics.CpuCount);
        if (count == 0 || online != count)
        {
            return Result.Fail("native topology mismatch: discovered=" + count + ", online=" + online);
        }
        if (count == 1)
        {
            return Result.Pass("single native CPU detected; no application processors to probe");
        }

        ulong epoch = SmpHardwareDiagnostics.BeginProbe();
        TimerManager.Wait(300);
        int workers = 0;
        for (uint i = 0; i < count; i++)
        {
            if (i == SmpHardwareDiagnostics.BootstrapCpuIndex || !SmpHardwareDiagnostics.HasStarted(i))
            {
                continue;
            }
            if (SmpHardwareDiagnostics.CompletedEpoch(i) == epoch)
            {
                ulong actual = SmpHardwareDiagnostics.Digest(i);
                ulong expected = SmpHardwareDiagnostics.ExpectedDigest(i, epoch);
                if (actual == expected)
                {
                    workers++;
                }
                WriteLine("[SMP] CPU record " + i + " LAPIC=" + SmpHardwareDiagnostics.ApicId(i)
                    + " result=0x" + actual.ToString("X16")
                    + " expected=0x" + expected.ToString("X16"));
            }
        }
        return Result.Check(workers == (int)online - 1,
            "Native APs executed=" + workers + " of " + (online - 1)
            + "; scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>Use real AP-specific native execution, never a scheduler assignment claim.</summary>
    private static Result SmpAffinity()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        if (count == 0 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            return Result.Fail("native topology mismatch: discovered=" + count
                + ", online=" + SmpHardwareDiagnostics.OnlineCount);
        }
        if (count == 1) { return Result.Skip("single native CPU; no AP affinity to verify"); }
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        int passed = 0;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong before = SmpHardwareDiagnostics.CompletedJobs(cpu);
            ulong epoch = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
            if (epoch == 0)
            {
                return Result.Fail("CPU " + cpu + " did not accept targeted work");
            }
            TimerManager.Wait(300);
            if (SmpHardwareDiagnostics.CompletedEpoch(cpu) != epoch
                || SmpHardwareDiagnostics.CompletedJobs(cpu) != before + 1
                || SmpHardwareDiagnostics.Digest(cpu) != SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch))
            {
                return Result.Fail("CPU " + cpu + " failed work/integrity check");
            }
            for (uint other = 0; other < count; other++)
            {
                if (other != cpu && other != bsp && SmpHardwareDiagnostics.CompletedEpoch(other) == epoch)
                {
                    return Result.Fail("CPU " + other + " executed work targeted to " + cpu);
                }
            }
            passed++;
        }
        return Result.Pass("Verified native targeted work on " + passed + " APs; managed SMP not implied");
    }

    private static Result SmpMailbox()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            return Result.Fail("native CPUs are not all online (discovered=" + count
                + ", online=" + SmpHardwareDiagnostics.OnlineCount + ")");
        }
        if (count == 1) { return Result.Skip("single native CPU; no AP mailbox to verify"); }
        ulong[] epochs = new ulong[(int)count];
        ulong[] previousJobs = new ulong[(int)count];
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            previousJobs[(int)cpu] = SmpHardwareDiagnostics.CompletedJobs(cpu);
            epochs[(int)cpu] = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
            if (epochs[(int)cpu] == 0)
            {
                return Result.Fail("CPU " + cpu + " has busy mailbox");
            }
        }
        TimerManager.Wait(300);
        int verified = 0;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong epoch = epochs[(int)cpu];
            if (SmpHardwareDiagnostics.PendingEpoch(cpu) != epoch
                || SmpHardwareDiagnostics.CompletedEpoch(cpu) != epoch
                || SmpHardwareDiagnostics.CompletedJobs(cpu) != previousJobs[(int)cpu] + 1
                || SmpHardwareDiagnostics.Digest(cpu) != SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch)
                || SmpHardwareDiagnostics.ApicId(cpu) != SmpHardwareDiagnostics.ObservedApicId(cpu))
            {
                return Result.Fail("CPU " + cpu + " mailbox/identity/result mismatch");
            }
            verified++;
        }
        return Result.Pass("independent native mailboxes and hardware identities=" + verified);
    }

    private static Result SmpAtomic()
    {
        if (SmpHardwareDiagnostics.DiscoveredCount == 1)
        {
            return Result.Skip("single native CPU; no AP atomic contention to verify");
        }
        if (SmpHardwareDiagnostics.OnlineCount < 2)
        {
            return Result.Fail("secondary native processors are not online");
        }
        return Result.Check(SmpCommands.AtomicTest(), "AP shared-memory increments and identity");
    }

    private static Result SmpInterruptDiscovery()
    {
        if (SmpHardwareDiagnostics.DiscoveredCount == 1 && SmpHardwareDiagnostics.OnlineCount == 1)
        {
            return Result.Skip("single processor configuration has no secondary interrupt target");
        }
        return Result.Check(SmpCommands.InterruptInfo(), "AP-local interrupt prerequisites; no IPI delivery claimed");
    }

    private static Result SmpSoftwareInterrupt()
    {
        if (SmpHardwareDiagnostics.DiscoveredCount == 1 && SmpHardwareDiagnostics.OnlineCount == 1)
        {
            return Result.Skip("single processor configuration has no secondary interrupt target");
        }
        if (SmpHardwareDiagnostics.OnlineCount < 2)
        {
            return Result.Fail("no secondary native processors online");
        }
        return Result.Check(SmpCommands.SoftwareInterruptTest(), "native AP-local INT handler completed (not a hardware IPI)");
    }

    private static Result SmpIpi()
    {
        if (SmpHardwareDiagnostics.DiscoveredCount == 1 && SmpHardwareDiagnostics.OnlineCount == 1)
        {
            return Result.Skip("single processor configuration has no secondary interrupt target");
        }
        if (!SmpHardwareDiagnostics.IsIpiTestSupported)
        {
            return Result.Skip("no usable xAPIC or x2APIC backend");
        }
        if (SmpHardwareDiagnostics.OnlineCount < 2)
        {
            return Result.Fail("no secondary native CPU is online");
        }
        return Result.Check(SmpCommands.InterruptDelivery(), "native AP interrupt handler confirmed targeted delivery");
    }

    /// <summary>
    /// Validate discovery identity independently of managed scheduling. A
    /// processor count alone cannot establish that each record is a distinct
    /// physical or virtual CPU; check native LAPIC IDs and AP startup.
    /// </summary>
    private static Result SmpIdentities()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0 || bsp >= count)
        {
            return Result.Fail("invalid native CPU discovery or bootstrap CPU index");
        }
        if (online != count)
        {
            return Result.Fail("native CPUs discovered=" + count + ", online=" + online);
        }
        if (count > 256)
        {
            return Result.Skip("more than 256 CPUs; bounded identity audit limit");
        }
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu != bsp && !SmpHardwareDiagnostics.HasStarted(cpu))
            {
                return Result.Fail("native AP " + cpu + " has not started");
            }
            for (uint earlier = 0; earlier < cpu; earlier++)
            {
                if (SmpHardwareDiagnostics.ApicId(cpu) == SmpHardwareDiagnostics.ApicId(earlier))
                {
                    return Result.Fail("duplicate APIC identity on CPU " + earlier + " and " + cpu);
                }
            }
        }
        return Result.Pass("distinct APIC identities=" + count + "; native processors online=" + online
            + "; managed execution not implied");
    }

    private static Result SmpTopology()
    {
        if (!SchedulerDiagnostics.IsInitialized) { return Result.Skip("scheduler not initialized"); }
        uint discovered = SmpHardwareDiagnostics.DiscoveredCount;
        uint nativeOnline = SmpHardwareDiagnostics.OnlineCount;
        uint managedOnline = SchedulerDiagnostics.CpuCount;
        if (discovered == 0 || nativeOnline != discovered)
        {
            return Result.Fail("native CPUs discovered=" + discovered + ", online=" + nativeOnline);
        }
        return Result.Check(managedOnline == discovered,
            "managed scheduler CPUs=" + managedOnline + ", native discovered=" + discovered
            + ", native online=" + nativeOnline);
    }

    /// <summary>
    /// Tests actual multi-processor execution, not merely the number of vCPUs
    /// provided by QEMU. A worker can be scheduled on one CPU while four
    /// virtual CPUs exist, so progress alone is not sufficient evidence.
    /// The scheduler's per-thread CPU assignments and charged runtime must
    /// demonstrate work on every detected online CPU for this to pass.
    /// </summary>
    private static Result SmpExecute()
    {
        if (!SchedulerDiagnostics.IsRunning)
        {
            return Result.Skip("scheduler not running");
        }

        uint online = SchedulerDiagnostics.CpuCount;
        uint discovered = SmpHardwareDiagnostics.DiscoveredCount;
        uint nativeOnline = SmpHardwareDiagnostics.OnlineCount;
        if (online == 0 || discovered == 0 || nativeOnline != discovered)
        {
            return Result.Fail("invalid topology: discovered=" + discovered
                + ", native online=" + nativeOnline + ", managed online=" + online);
        }
        if (online != discovered)
        {
            return Result.Fail("managed CPUs=" + online + " but discovered CPUs=" + discovered
                + "; managed AP scheduling is not enabled on every CPU");
        }
        if (online > 256)
        {
            return Result.Skip("more than 256 CPUs; bounded managed-worker probe limit");
        }
        int workerCount = (int)online;
        // Preserve the highest registered kernel thread ID before starting
        // the workers. New managed worker threads are distinguished from
        // long-running driver and shell service threads by this watermark.
        uint watermark = 0;
        for (int slot = 0; slot < SchedulerDiagnostics.ThreadSlotCount; slot++)
        {
            if (SchedulerDiagnostics.TryGetThreadInSlot(slot, out KernelThreadInfo info)
                && info.Id > watermark)
            {
                watermark = info.Id;
            }
        }

        // Each processor receives a worker; no QEMU-specific fixed count.
        WorkerRun run = new(workerCount);

        // These are real System.Threading.Thread workers. No host process or
        // synthetic counter increments on behalf of an unstarted processor.
        int started = 0;
        bool[] observedCpuTime = new bool[workerCount];
        try
        {
            for (int i = 0; i < workerCount; i++)
            {
                int workerIndex = i;
                Thread worker = new(() => SmpWorker(run, workerIndex));
                worker.Start();
                started++;
            }

            // The primary shell sleeps to allow scheduler ticks to charge
            // CPU time to the test workers, including on application CPUs.
            Volatile.Write(ref run.Window, 0);
            TimerManager.Wait(SmpObservationMs / 2);
            Volatile.Write(ref run.Window, 1);
            TimerManager.Wait(SmpObservationMs - SmpObservationMs / 2);
            Volatile.Write(ref run.Window, -1);

            int movingWorkers = 0;
            int covered = 0;
            int totalProgress = 0;
            for (int i = 0; i < workerCount; i++)
            {
                int count = Volatile.Read(ref run.Progress[i]);
                totalProgress += count;
                if (count > 0)
                {
                    movingWorkers++;
                }
                WriteLine("[SMP] worker " + i + " work batches=" + count
                    + " observed CPU changes=" + Volatile.Read(ref run.Moves[i]));
                int first = Volatile.Read(ref run.Samples[i]);
                int second = Volatile.Read(ref run.Samples[workerCount + i]);
                if (first > 0 && second > 0)
                {
                    covered++;
                }
                WriteLine("[SMP] logical CPU " + i + " CPUID and live IDT samples="
                    + first + "/" + second);
            }

            for (int slot = 0; slot < SchedulerDiagnostics.ThreadSlotCount; slot++)
            {
                if (!SchedulerDiagnostics.TryGetThreadInSlot(slot, out KernelThreadInfo info)
                    || !info.IsManaged || info.IsIdle || info.Id <= watermark)
                {
                    continue;
                }

                WriteLine("[SMP] thread " + info.Id + " assigned CPU " + info.CpuId
                    + " runtime=" + info.TotalRuntimeNs + "ns state=" + (int)info.State);

                // A merely allocated per-CPU state does not pass. The
                // scheduler must have charged nonzero execution time to
                // a newly created test worker on the corresponding CPU.
                if (info.CpuId < online && info.TotalRuntimeNs > 0)
                {
                    observedCpuTime[(int)info.CpuId] = true;
                }
            }

            int measuredCpuCount = 0;
            for (int cpu = 0; cpu < workerCount; cpu++)
            {
                if (observedCpuTime[cpu]) { measuredCpuCount++; }
                else { WriteLine("[SMP] no measured managed-worker CPU time on CPU " + cpu); }
            }
            WriteLine("[SMP] discovered CPUs=" + discovered + ", managed CPUs=" + online
                + ", CPUs with observed worker runtime=" + measuredCpuCount
                + ", worker batches=" + totalProgress);

            if (movingWorkers != workerCount || covered != workerCount || Volatile.Read(ref run.Invalid) != 0)
            {
                return Result.Fail("workers making progress=" + movingWorkers + "/" + workerCount
                    + ", CPUs in both windows=" + covered + "/" + workerCount
                    + ", invalid hardware or IDT samples=" + Volatile.Read(ref run.Invalid));
            }
            if (measuredCpuCount != workerCount)
            {
                return Result.Fail("measured managed-worker runtime on " + measuredCpuCount
                    + " of " + workerCount + " detected CPUs");
            }

            Interlocked.Exchange(ref run.Stop, 1);
            TimerManager.Wait(SmpShutdownMs);
            int finished = Volatile.Read(ref run.Finished);
            if (finished != started || Volatile.Read(ref run.Invalid) != 0)
            {
                return Result.Fail("worker shutdown=" + finished + "/" + started
                    + ", invalid hardware or IDT samples=" + Volatile.Read(ref run.Invalid));
            }
            return Result.Pass("hardware identity, live IDT and scheduled runtime on all "
                + workerCount + " CPUs in two observation windows");
        }
        finally
        {
            // Workers have bounded computational loops and a stop flag; do
            // not block the shell forever if the scheduler is defective.
            Interlocked.Exchange(ref run.Stop, 1);
            if (Volatile.Read(ref run.Finished) != started)
            {
                TimerManager.Wait(SmpShutdownMs);
            }
        }
    }

    /// <summary>
    /// Pure bounded arithmetic executed on the managed kernel scheduler.
    /// The observable progress counter is only liveness evidence; the
    /// separate CPU-time snapshots above establish core attribution.
    /// </summary>
    private static void SmpWorker(WorkerRun run, int index)
    {
        uint value = (uint)(index + 1);
        int batches = 0;
        uint previous = uint.MaxValue;
        // The deadline ensures no worker runs forever if the main shell
        // cannot regain control to raise the stop flag.
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
        while (Volatile.Read(ref run.Stop) == 0 && Stopwatch.GetTimestamp() < deadline)
        {
            for (int n = 0; n < 4096; n++)
            {
                value = unchecked(value * 1664525U + 1013904223U);
            }
            if ((batches & 63) == 0)
            {
                int window = Volatile.Read(ref run.Window);
                uint cpu = SmpCommands.SampleWorkerCpu();
                if (cpu >= run.Progress.Length)
                {
                    Interlocked.Increment(ref run.Invalid);
                    break;
                }
                if (previous != uint.MaxValue && previous != cpu)
                {
                    Interlocked.Increment(ref run.Moves[index]);
                }
                previous = cpu;
                if (window >= 0 && window == Volatile.Read(ref run.Window))
                {
                    Interlocked.Increment(ref run.Samples[window * run.Progress.Length + (int)cpu]);
                }
            }
            Volatile.Write(ref run.Progress[index], ++batches);
        }
        // Avoid making the arithmetic a dead loop in optimised builds.
        if (value == 0U)
        {
            Interlocked.Increment(ref run.Progress[index]);
        }
        Interlocked.Increment(ref run.Finished);
    }

    private static Result ThreadDispatch()
    {
        if (!SchedulerDiagnostics.IsRunning) { return Result.Skip("scheduler not running"); }
        s_threadFired = 0;
        Thread worker = new(static () => s_threadFired = 1);
        worker.Start();
        TimerManager.Wait(WorkerWaitMs);
        return Result.Check(s_threadFired == 1, "thread callback ran within one second");
    }

    private static Result TimerCallback()
    {
        s_timerFired = 0;
        SoftwareTimer? timer = TimerManager.Schedule(static () => s_timerFired = 1,
            TimeSpan.FromMilliseconds(100));
        if (timer is null) { return Result.Skip("no system timer registered"); }
        try
        {
            TimerManager.Wait(TimerWaitMs);
            return Result.Check(s_timerFired == 1, "timer callback ran");
        }
        finally { TimerManager.Cancel(timer); }
    }

    private static Result DriverState() => Result.Check(DriverDiagnostics.IsStarted
        && DriverDiagnostics.DriverCount > 0,
        "registered=" + DriverDiagnostics.DriverCount);

    private static Result DeviceState()
    {
        if (!DriverDiagnostics.IsStarted) { return Result.Skip("driver kit not started"); }
        return Result.Check(DriverDiagnostics.DeviceCount > 0,
            "published devices=" + DriverDiagnostics.DeviceCount);
    }

    private static Result AudioState()
    {
        if (!AudioManager.IsEnabled) { return Result.Skip("audio disabled in build"); }
        return Result.Check(AudioManager.Primary is not null,
            "audio outputs=" + AudioManager.Count);
    }

    private static Result AudioFormatState()
    {
        if (!AudioManager.IsEnabled) { return Result.Skip("audio disabled in build"); }
        AudioDevice? device = AudioManager.Primary;
        if (device is null) { return Result.Skip("no audio output available"); }
        AudioFormat format = device.Format;
        return Result.Check(device.SampleRate > 0 && format.Channels > 0 && format.ChannelSize > 0,
            device.SampleRate + " Hz, " + format.Channels + " channel(s)");
    }

    private static Result NetworkState()
    {
        if (NetworkManager.DeviceCount == 0) { return Result.Skip("no network adapter"); }
        // NetworkAdapter is a value type, so Primary cannot be compared to null.
        // DeviceCount is the supported availability check used above.
        return Result.Pass("NICs=" + NetworkManager.DeviceCount);
    }

    private static Result NetworkLink()
    {
        if (NetworkManager.DeviceCount == 0) { return Result.Skip("no network adapter"); }
        return Result.Check(NetworkManager.LinkUp && NetworkManager.Ready,
            "link up=" + NetworkManager.LinkUp + ", ready=" + NetworkManager.Ready);
    }

    private static Result NetworkConfig()
    {
        if (NetworkManager.DeviceCount == 0) { return Result.Skip("no network adapter"); }
        if (NetworkManager.Primary.IPConfig is null) { return Result.Skip("DHCP/static IP not configured"); }
        return Result.Check(NetworkManager.Ready, "primary IP configuration present");
    }

    private static Result DiskState()
    {
        IBlockDevice? device = StorageManager.PrimaryDevice;
        if (device is null) { return Result.Skip("no block device"); }
        return Result.Check(device.BlockSize >= 512 && device.BlockCount > 0,
            "block bytes=" + device.BlockSize + ", blocks=" + device.BlockCount);
    }

    private static Result DiskRead()
    {
        IBlockDevice? device = StorageManager.PrimaryDevice;
        if (device is null) { return Result.Skip("no block device"); }
        if (device.BlockCount == 0 || device.BlockSize == 0 || device.BlockSize > MaxReadBlockBytes)
        {
            return Result.Skip("unusual disk block geometry");
        }
        byte[] bytes = new byte[(int)device.BlockSize];
        device.ReadBlock(0, 1, bytes);
        return Result.Pass("read block 0 (" + bytes.Length + " bytes); no write");
    }

    private static Result BootProtection()
    {
        IReadOnlyList<IBlockDevice> disks = StorageManager.Devices;
        for (int i = 0; i < disks.Count; i++)
        {
            IBlockDevice device = disks[i];
            if (!BootDiskSafety.IsProtectedDisk(device)) { continue; }
            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(device);
            for (int j = 0; j < partitions.Count; j++)
            {
                if (BootDiskSafety.IsProtectedPartition(partitions[j]))
                {
                    return Result.Pass("provisioned boot partition protected");
                }
            }
            return Result.Fail("protected boot disk has no protected partition");
        }
        return Result.Skip("provisioned Cosmos boot disk not detected");
    }

    private static Result MountRegistry()
    {
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        return Result.Pass("mount points=" + mounts.Count);
    }

    private static Result UsersMount()
    {
        if (!FatBootstrap.UsersReady) { return Result.Skip("Users filesystem is not mounted"); }
        return Result.Check(VfsManager.TryOpenDirectory(FatBootstrap.UsersMountPoint, out _),
            "Users directory accessible");
    }

    private static Result ReadDirectory()
    {
        if (!FatBootstrap.UsersReady) { return Result.Skip("Users filesystem is not mounted"); }
        if (!VfsManager.TryOpenDirectory(FatBootstrap.UsersMountPoint, out IVfsDirectoryHandle? directory))
        {
            return Result.Fail("cannot open Users directory");
        }
        bool read = directory.TryReadDir(out IReadOnlyList<IVfsInode> entries);
        return Result.Check(read, read ? "Users entries=" + entries.Count : "read-dir returned false");
    }

    private static Result PathOperations()
    {
        return Result.Check(VfsPath.Normalize("/Users/alpha/../beta") == "/Users/beta"
            && VfsPath.Resolve("/", "Users:hello") == "/Users/hello"
            && VfsPath.Display("/Users") == "Users:", "path normalization");
    }

    private static Result ShellRegistry()
    {
        CommandShell shell = CommandRegistry.CreateDefault();
        return Result.Check(shell.TryResolve("help", out _)
            && shell.TryResolve("testall", out _)
            && shell.TryResolve("beep", out _), "command lookup");
    }

    private static Result Beep()
    {
        if (!AudioManager.IsEnabled || AudioManager.Primary is null)
        {
            return Result.Skip("no audio output");
        }
#pragma warning disable CA1416
        Console.Beep(440, 150);
#pragma warning restore CA1416
        return Result.Pass("440 Hz / 150 ms accepted by audio API; audibility is manual");
    }

    /// <summary>
    /// Explicit-only file test. A pre-existing same-named file is NEVER
    /// touched. Always attempt cleanup of a file this test itself created.
    /// No partition formats, raw sector writes or other destructive operations.
    /// </summary>
    private static Result FileRoundtrip()
    {
        if (!FatBootstrap.UsersReady) { return Result.Skip("Users filesystem is not mounted"); }
        if (!VfsManager.TryOpenDirectory(FatBootstrap.UsersMountPoint, out IVfsDirectoryHandle? parent))
        {
            return Result.Fail("cannot open Users directory");
        }
        string fullPath = FatBootstrap.UsersMountPoint + "/" + TestFileName;
        if (VfsManager.TryStat(fullPath, out _))
        {
            return Result.Skip("reserved test filename already exists; not overwriting it");
        }
        VfsMode mode = VfsMode.RegularFile | VfsMode.OwnerRead | VfsMode.OwnerWrite;
        if (!parent.TryCreateFile(TestFileName, mode, out _))
        {
            return Result.Fail("could not create test file");
        }
        Result result = Result.Fail("file I/O did not complete");
        bool cleanupSucceeded;
        try
        {
            byte[] payload = new byte[TestFileBytes];
            for (int i = 0; i < payload.Length; i++) { payload[i] = (byte)(i ^ 0xA5); }
            if (!VfsManager.TryOpenFile(fullPath, out IVfsFileHandle? writer))
            {
                result = Result.Fail("cannot open new file for writing");
            }
            else
            {
                bool writeSucceeded;
                try
                {
                    writeSucceeded = writer.Write(payload) == payload.Length && writer.TryFlush();
                }
                finally { writer.Dispose(); }
                if (!writeSucceeded)
                {
                    result = Result.Fail("short write or flush failed");
                }
                else if (!VfsManager.TryOpenFile(fullPath, out IVfsFileHandle? reader))
                {
                    result = Result.Fail("cannot reopen test file");
                }
                else
                {
                    try
                    {
                        byte[] actual = new byte[TestFileBytes];
                        long read = reader.Read(actual);
                        bool same = read == payload.Length;
                        for (int i = 0; i < payload.Length && same; i++)
                        {
                            same = actual[i] == payload[i];
                        }
                        result = Result.Check(same, "64-byte write/flush/reopen/read/compare");
                    }
                    finally { reader.Dispose(); }
                }
            }
        }
        finally
        {
            cleanupSucceeded = parent.TryUnlink(TestFileName);
        }
        if (!cleanupSucceeded)
        {
            return Result.Fail("test file cleanup failed at " + fullPath);
        }
        return result;
    }
}
