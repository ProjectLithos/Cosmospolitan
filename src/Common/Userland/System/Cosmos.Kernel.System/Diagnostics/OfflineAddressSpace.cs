using System;
using System.Threading;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.Contracts.Memory;
using Cosmos.Kernel.Core.Memory;
using Entry = Cosmos.Kernel.Contracts.Memory.X64PageTableEntry;
using Access = Cosmos.Kernel.Contracts.Memory.UserMappingPermissions;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>
/// Single-writer builder for inactive four-level roots. Each entry is backed by
/// a private frame. Only the native diagnostics and their pinned worker may activate fresh roots.
/// </summary>
internal sealed partial class OfflineAddressSpace
{
    private const ulong Size = X64UserMemoryValidation.PageSize;
    private const Access Read = Access.User | Access.Read;
    private const Access Data = Read | Access.Write;
    private const Access Code = Read | Access.Execute;
    private readonly ProcessPageAccount _account = new();
    private readonly Frame?[] _frames;
    private readonly UserMappingTable _mappings;
    private readonly byte _bits;
    private readonly bool _nx;
    private readonly Frame? _root;

    private OfflineAddressSpace(int budget, byte bits, bool nx, int? mappingCount = null)
    {
        _bits = bits;
        _nx = nx;
        _frames = new Frame?[budget];
        _mappings = new UserMappingTable(mappingCount ?? budget);
        _root = Take();
    }

    private Frame? Take()
    {
        for (int i = 0; i < _frames.Length; i++)
        {
            if (_frames[i] == null)
            {
                Frame? frame = _account.Allocate(1);
                _frames[i] = frame;
                return frame;
            }
        }

        return null;
    }

    private void Drop(Frame frame)
    {
        for (int i = 0; i < _frames.Length; i++)
        {
            if (_frames[i] == frame)
            {
                _frames[i] = null;
                _account.Release(frame);
                return;
            }
        }
    }

    // Follow only exact entries pointing at this account's frames. Never
    // reinterpret an arbitrary physical address as a kernel pointer.
    private Frame? Resolve(ulong physical)
    {
        foreach (Frame? frame in _frames)
        {
            if (frame != null && frame.Physical == physical)
            {
                return frame;
            }
        }

        return null;
    }

    private Frame? Child(ulong entry)
    {
        ulong physical = entry & ~(Size - 1);
        return Entry.TryUserTablePointer(physical, _bits, out ulong expected) && entry == expected
            ? Resolve(physical) : null;
    }

    private bool Map(ulong address, Access access)
    {
        if (_root == null || !X64UserMemoryValidation.TryValidateMapping(address, Size, access, out _))
        {
            return false;
        }

        return Insert(_root, address, access, 39);
    }

    private bool Insert(Frame table, ulong address, Access access, int shift)
    {
        int index = (int)((address >> shift) & 511);
        ulong entry = table.ReadWord(index);
        if (entry != 0)
        {
            if (shift == 12)
            {
                return false;
            }

            Frame? child = Child(entry);
            return child != null && Insert(child, address, access, shift - 9);
        }

        Frame? fresh = Take();
        if (fresh == null)
        {
            return false;
        }

        // Publish a new branch only after the complete suffix succeeds.
        bool ok = shift == 12
            ? Entry.TryUserLeaf(fresh.Physical, _bits, access, _nx, out entry) &&
              _mappings.TryAdd(address, Size, fresh.Physical, access, _bits, _nx)
            : Entry.TryUserTablePointer(fresh.Physical, _bits, out entry) &&
              Insert(fresh, address, access, shift - 9);
        if (!ok)
        {
            Drop(fresh);
            return false;
        }

        table.WriteWord(index, entry);
        return true;
    }

    private Frame? Walk(ulong address, out Access access)
    {
        access = Access.None;
        if (_root == null || !Entry.TryIndices(address, out int a, out int b, out int c, out int d))
        {
            return null;
        }

        Frame? pdpt = Child(_root.ReadWord(a));
        Frame? pd = pdpt == null ? null : Child(pdpt.ReadWord(b));
        Frame? pt = pd == null ? null : Child(pd.ReadWord(c));
        if (pt == null || !Entry.TryReadUserLeaf(pt.ReadWord(d), _bits, _nx, out ulong physical, out access))
        {
            return null;
        }

        return Resolve(physical);
    }

    private static bool Empty(Frame table)
    {
        for (int i = 0; i < 512; i++)
        {
            if (table.ReadWord(i) != 0)
            {
                return false;
            }
        }

        return true;
    }

    private void Prune(Frame parent, int index, Frame child)
    {
        if (Empty(child))
        {
            parent.WriteWord(index, 0);
            Drop(child);
        }
    }

    private bool Unmap(ulong address)
    {
        if (_root == null || address % Size != 0 ||
            !Entry.TryIndices(address, out int a, out int b, out int c, out int d))
        {
            return false;
        }

        Frame? pdpt = Child(_root.ReadWord(a));
        Frame? pd = pdpt == null ? null : Child(pdpt.ReadWord(b));
        Frame? pt = pd == null ? null : Child(pd.ReadWord(c));
        Frame? leaf = Walk(address, out _);
        if (pdpt == null || pd == null || pt == null || leaf == null ||
            !_mappings.TryRemoveExact(address, Size))
        {
            return false;
        }

        pt.WriteWord(d, 0);
        Drop(leaf);
        Prune(pd, c, pt);
        Prune(pdpt, b, pd);
        Prune(_root, a, pdpt);
        return true;
    }

    // The two barriers require overlapping lifetimes, including a sleep
    // between them. A late worker cannot turn two serial runs into a pass.
    private sealed class Pair
    {
        private int _arrivals;
        private int _returns;

        internal bool Meet(bool resumed)
        {
            ref int counter = ref (resumed ? ref _returns : ref _arrivals);
            Interlocked.Increment(ref counter);
            for (int i = 0; i < 100; i++)
            {
                if (Volatile.Read(ref counter) == 2)
                {
                    return true;
                }

                Thread.Sleep(10);
            }

            return Volatile.Read(ref counter) == 2;
        }
    }

    internal static uint ProbeProcess()
    {
        uint status = ProcessCycle(out ulong first);
        if (status != 1)
        {
            return status;
        }

        status = ProcessCycle(out ulong second);
        return status == 1 && second <= first ? 14u : status;
    }

    private static uint ProcessCycle(out ulong pid)
    {
        pid = 0;
        OfflineAddressSpace space = new(6, 52, false);
        ProcessRecord? record = null;
        try
        {
            const ulong address = 128UL << 39;
            if (space._root == null || !space.Map(address, Code))
            {
                return 0;
            }

            Frame? leaf = space.Walk(address, out Access access);
            Frame? second = space.Take();
            if (leaf == null || second == null || access != Code || space._account.Pages != 6)
            {
                return 3;
            }

            // Both top-level pages borrow the same process subtree. Each
            // CPU can refresh its own kernel entries without racing its peer.
            second.WriteWord(128, space._root.ReadWord(128));
            ProcessRecord process = new(space._account, space._root.Physical, second.Physical, leaf.Physical);
            record = process;
            if (!SchedulerManager.RegisterProcess(process))
            {
                return 14;
            }

            pid = process.Id;
            leaf.WriteWord(0, pid);
            Pair pair = new();
            uint writerResult = 9;
            uint readerResult = 9;
            Thread writer = new(() => writerResult = ProcessMember(process, pair, leaf, null));
            Thread reader = new(() => readerResult = ProcessMember(process, pair, leaf, writer));
            writer.Start();
            reader.Start();
            bool readerDone = reader.Join(5000);
            bool writerDone = writer.Join(5000);
            if (!writerDone || !readerDone)
            {
                return 11;
            }

            if (writerResult != 1 || readerResult != 1)
            {
                if (writerResult == 1 || (writerResult == 10 && readerResult != 1))
                {
                    return readerResult;
                }

                return writerResult;
            }

            return process.Stopping && process.Claimed && process.Members == 0 &&
                space._account.Pages == 0 && space._account.Allocate(1) == null ? 1u : 15u;
        }
        finally
        {
            if (record == null)
            {
                space._account.Close();
            }
            else
            {
                SchedulerManager.StopProcess(record);
            }
        }
    }

    private static uint ProcessMember(ProcessRecord process, Pair pair, Frame leaf, Thread? writer)
    {
        uint slot = writer == null ? 0u : 1u;
        ulong root = writer == null ? process.First : process.Second;
        ulong token = process.Id ^ 0x5170A1B2UL;
        try
        {
            uint result = SchedulerManager.BindDiagnosticRoot(root, process.Leaf, slot, process);
            if (result != 1)
            {
                return result;
            }

            uint check = 10;
            try
            {
                if (writer == null)
                {
                    leaf.WriteWord(1, token);
                }

                if (pair.Meet(false))
                {
                    bool shared = SchedulerManager.CheckProcessPage(process, slot, 2, token);
                    Thread.Sleep(30);
                    if (pair.Meet(true))
                    {
                        if (writer == null)
                        {
                            SchedulerManager.StopProcess(process);
                            check = shared && process.Account.Pages == 6 ? 1u : 16u;
                        }
                        else if (writer.Join(2000))
                        {
                            check = shared && process.Account.Pages == 6 &&
                                SchedulerManager.CheckProcessPage(process, slot, 1, token) ? 1u : 17u;
                        }
                    }
                }
            }
            finally
            {
                result = SchedulerManager.UnbindDiagnosticRoot();
            }

            return result == 1 ? check : result;
        }
        catch (Exception)
        {
            return 9;
        }
    }

    internal static uint ProbePair()
    {
        Pair pair = new();
        uint first = 9;
        uint second = 9;
        Thread left = new(() => first = RunMember(0, pair));
        Thread right = new(() => second = RunMember(1, pair));
        left.Start();
        right.Start();
        bool leftDone = left.Join(5000);
        bool rightDone = right.Join(5000);
        if (!leftDone || !rightDone)
        {
            return 11;
        }

        // An unsupported worker must not mask its peer's actual failure.
        if (first is not (1 or 2 or 4 or 6 or 10))
        {
            return first;
        }

        if (second is not (1 or 2 or 4 or 6 or 10))
        {
            return second;
        }

        if (first is 2 or 4 or 6)
        {
            return first;
        }

        return second != 1 ? second : first;
    }

    private static uint RunMember(uint slot, Pair pair)
    {
        try
        {
            return ProbeWorker(slot, pair);
        }
        catch (Exception)
        {
            return 9;
        }
    }

    internal static uint ProbeScheduledRoot() => ProbeWorker(0, null);

    internal static uint ProbeMigration() => ProbeWorker(0, null, true);

    private sealed class RingRun
    {
        internal Frame Memory { get; }
        internal uint Cpu { get; set; } = uint.MaxValue;
        internal uint Passed { get; set; }
        internal uint Detach { get; set; }

        internal RingRun(Frame memory)
        {
            Memory = memory;
        }
    }

    internal static uint ProbeRing(out uint cpu, out uint passed, out uint detach)
    {
        ProcessPageAccount account = new();
        uint status;
        try
        {
            cpu = uint.MaxValue;
            passed = 0;
            detach = 0;
            Frame? memory = account.Allocate(13);
            if (memory == null)
            {
                return 0;
            }

            RingRun run = new(memory);
            status = ProbeWorker(0, null, true, run);
            cpu = run.Cpu;
            passed = run.Passed;
            detach = run.Detach;
        }
        finally
        {
            account.Close();
        }

        return account.Pages == 0 ? status : 50u;
    }

    private static uint VisitProcessors(Frame leaf, RingRun? ring)
    {
        uint count = SchedulerManager.CpuCount;
        uint start = SchedulerManager.GetCurrentCpuId();
        if (start >= count || (count == 1 && ring == null))
        {
            return 12;
        }

        for (uint step = 0; step < count; step++)
        {
            uint cpu = (start + step) % count;
            if (ring != null)
            {
                ring.Cpu = cpu;
                uint status = RootSwitchProbe.RunRingProbe(ring.Memory.Physical, cpu);
                if (status != 1)
                {
                    return status;
                }

                ring.Passed++;
                if (count == 1)
                {
                    // No migration on one CPU. Require a real scheduled resume.
                    Thread.Sleep(30);
                }
            }

            if (count > 1)
            {
                uint target = (cpu + 1) % count;
                ulong token = ((ulong)(step + 1) << 32) | target;
                leaf.WriteWord(1, token);
                if (!SchedulerManager.TryMoveRootOwner(target, token))
                {
                    return 12;
                }
            }
        }

        return SchedulerManager.GetCurrentCpuId() == start ? 1u : 12u;
    }

    private static uint ProbeWorker(uint slot, Pair? pair, bool migrate = false, RingRun? ring = null)
    {
        const ulong scratch = 128UL << 39;
        OfflineAddressSpace space = new(5, 52, false);
        bool bound = false;
        try
        {
            if (space._root == null || !space.Map(scratch, Code))
            {
                return 0;
            }

            Frame? leaf = space.Walk(scratch, out Access access);
            if (leaf == null || access != Code || space._account.Pages != 5)
            {
                return 3;
            }

            leaf.WriteWord(0, slot == 0 ? 0x13579BDFUL : 0x2468ACE0UL);
            uint result = SchedulerManager.BindDiagnosticRoot(space._root.Physical, leaf.Physical, slot);
            if (result != 1)
            {
                return result;
            }

            bool completed;
            uint visit = 12;
            bound = true;
            try
            {
                if (migrate)
                {
                    visit = VisitProcessors(leaf, ring);
                    completed = visit == 1;
                }
                else
                {
                    bool ready = pair == null || (pair.Meet(false) && SchedulerManager.StartRootObservation(slot));
                    for (int i = 0; i < 3; i++)
                    {
                        Thread.Sleep(30);
                    }

                    completed = ready && (pair == null || pair.Meet(true));
                }
            }
            finally
            {
                result = SchedulerManager.UnbindDiagnosticRoot();
                bound = result == 8;
            }

            if (ring != null)
            {
                ring.Detach = result;
                // Detach 7 means no redispatch. An earlier probe failure can
                // prevent migration entirely. Never promote a 7 to success.
                if (!completed && result == 7)
                {
                    return visit;
                }
            }

            if (result == 1 && !completed)
            {
                return migrate ? visit : 10u;
            }

            return result;
        }
        finally
        {
            // An uncertain detach must never release a potentially live root.
            if (!bound)
            {
                space._account.Close();
            }
        }
    }

    internal static uint ProbeRoots()
    {
        // The native bridge rechecks physical width on the executing CPU.
        // Code encodes a read-only leaf. The bridge makes its entire slot
        // supervisor-only and applies NX when EFER.NXE is set.
        const ulong scratch = 128UL << 39;
        OfflineAddressSpace left = new(5, 52, false);
        try
        {
            OfflineAddressSpace right = new(5, 52, false);
            try
            {
                if (left._root == null || right._root == null ||
                    !left.Map(scratch, Code) || !right.Map(scratch, Code))
                {
                    return 0;
                }

                Frame? a = left.Walk(scratch, out Access first);
                Frame? b = right.Walk(scratch, out Access second);
                if (a == null || b == null || first != Code || second != Code ||
                    left._account.Pages != 5 || right._account.Pages != 5)
                {
                    return 3;
                }

                a.WriteWord(0, 0x13579BDFUL);
                b.WriteWord(0, 0x2468ACE0UL);
                return RootSwitchProbe.RoundTrip(left._root.Physical, right._root.Physical,
                    a.Physical, b.Physical);
            }
            finally
            {
                right._account.Close();
            }
        }
        finally
        {
            left._account.Close();
        }
    }

    internal static bool SelfTest()
    {
        // Synthetic encoding profile, never a claim about the boot CPU.
        OfflineAddressSpace first = new(8, 52, true);
        try
        {
            OfflineAddressSpace second = new(5, 52, true);
            try
            {
                return Verify(first, second);
            }
            finally
            {
                second._account.Close();
            }
        }
        finally
        {
            first._account.Close();
        }

        static bool Verify(OfflineAddressSpace left, OfflineAddressSpace right)
        {
            const ulong address = 0x0000123456789000UL;
            const ulong last = X64UserMemoryValidation.UserAddressLimitExclusive - Size;
            if (left._root == null || right._root == null || left._root.Physical == right._root.Physical ||
                left.Map(0, Data) || left.Map(address + 1, Data) || left.Map(last + Size, Data) ||
                left.Map(address, Code | Access.Write) || !left.Map(address, Data) ||
                left.Map(address, Read) || !right.Map(address, Code) ||
                !left.Map(address + Size, Read) || left._account.Pages != 6 ||
                left.Map(last, Data) || left._account.Pages != 6)
            {
                return false;
            }

            Frame? one = left.Walk(address, out Access data);
            Frame? two = right.Walk(address, out Access code);
            if (one == null || two == null || one.Physical == two.Physical || data != Data || code != Code)
            {
                return false;
            }

            one.WriteWord(0, 123);
            if (two.ReadWord(0) != 0 || one.ReadWord(0) != 123 ||
                left.Unmap(address + 1) || !left.Unmap(address) || left.Unmap(address) ||
                left.Walk(address, out _) != null || left.Walk(address + Size, out Access adjacent) == null ||
                adjacent != Read || !left.Unmap(address + Size) || left._account.Pages != 1 ||
                right.Walk(address, out _) != two || !left.Map(last, Data))
            {
                return false;
            }

            Frame? reused = left.Walk(last, out _);
            return reused != null && reused.ReadWord(0) == 0 && left.Unmap(last) &&
                right.Unmap(address) && left._account.Pages == 1 && right._account.Pages == 1 &&
                left._mappings.Count == 0 && right._mappings.Count == 0;
        }
    }
}
