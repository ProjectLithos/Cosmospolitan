// BSD-3-Clause. Opt-in fixed user-mode SYSCALL diagnostic. Not an application launcher.
#if ARCH_X64
using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using Entry = Cosmos.Kernel.Contracts.Memory.X64PageTableEntry;
using Access = Cosmos.Kernel.Contracts.Memory.UserMappingPermissions;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "cabi_probe_hardware")]
    [SuppressGCTransition]
    internal static unsafe partial uint StepCabiHardware(ulong root, ulong workspace, ulong* frame, uint phase);

    // Unlike the short IF-masked probe this entry can deliver an IRQ and
    // schedule another kernel thread; do not suppress the transition.
    [LibraryImport("*", EntryPoint = "cabi_probe_hardware_irq")]
    internal static unsafe partial uint StepCabiHardwareIrq(ulong root, ulong workspace, ulong* frame, uint phase, ulong* continuation);
}

internal sealed partial class OfflineAddressSpace
{
    private const ulong CabiHardwareWorkspacePages = 11;
    private const ulong CabiHardwareBase = 0x400000000000UL;

    // Hardware can set A on table pointers and A/D on leaf entries. The
    // original inactive walker intentionally accepts only exact encodings.
    // Once the shadow CR3 has been restored, normalize those hardware bits
    // on owned frames only. Do not relax the mapping validator globally.
    private bool NormalizeCabiHardwareTables(Frame table, int shift)
    {
        for (int i = 0; i < 512; i++)
        {
            ulong raw = table.ReadWord(i);
            if (raw == 0) { continue; }
            if (shift != 12)
            {
                ulong clean = raw & ~0x20UL;
                Frame? child = Child(clean);
                if (child == null || !NormalizeCabiHardwareTables(child, shift - 9)) { return false; }
                table.WriteWord(i, clean);
            }
            else
            {
                ulong clean = raw & ~0x60UL;
                if (!Entry.TryReadUserLeaf(clean, _bits, _nx, out ulong physical, out Access access) ||
                    Resolve(physical) == null || ((raw & 0x40UL) != 0 && (access & Access.Write) == 0))
                {
                    return false;
                }
                table.WriteWord(i, clean);
            }
        }
        return true;
    }

    private long CheckHardwareCabi(ProcessRecord process, ulong[] plan, bool console, bool input, bool childTest, bool irqTest = false)
    {
        ApplicationLaunchContext? application = process.Application;
        Frame? root = _root;
        if (application == null || root == null || plan[0] != CabiHardwareBase ||
            plan[4] != 2 || plan[8] != CabiHardwareBase || plan[10] != (irqTest ? 67UL : childTest ? 234UL : input ? 261UL : console ? 165UL : 58UL) || plan[11] != 4096 ||
            plan[14] != 5 || plan[15] != CabiHardwareBase + 0x2000 || plan[18] != 8192 ||
            plan[21] != 6 || application.Root != root.Physical)
        {
            return CabiNumbers.StatusInvalidExecutable;
        }
        Frame? workspace = _account.Allocate(CabiHardwareWorkspacePages);
        if (workspace == null) { return CabiNumbers.StatusOutOfMemory; }

        // A close request cannot reclaim a physical page while it is leased.
        // Pin every owned page, including page tables and the private native
        // stack. Keep these leases through the final restored-root check.
        ProcessPageAccount.Lease?[] leases = new ProcessPageAccount.Lease?[_frames.Length + 1];
        int count = 0;
        try
        {
            foreach (Frame? item in _frames)
            {
                if (item == null) { continue; }
                ProcessPageAccount.Lease? lease = _account.Borrow(item);
                if (lease == null) { return CabiNumbers.StatusBusy; }
                leases[count++] = lease;
            }
            ProcessPageAccount.Lease? stackLease = _account.Borrow(workspace);
            if (stackLease == null) { return CabiNumbers.StatusBusy; }
            leases[count++] = stackLease;
            if (!process.TryAcquire()) { return CabiNumbers.StatusBusy; }
            try
            {
                if (!console)
                {
                    return RunHardwareCabi(process, application, root, workspace, plan[1], plan[2], false, false, childTest, irqTest);
                }
                global::System.ConsoleColor foreground = global::System.Console.ForegroundColor;
                global::System.ConsoleColor background = global::System.Console.BackgroundColor;
                try
                {
                    return RunHardwareCabi(process, application, root, workspace, plan[1], plan[2], true, input, false);
                }
                finally
                {
                    global::System.Console.ForegroundColor = foreground;
                    global::System.Console.BackgroundColor = background;
                }
            }
            finally
            {
                process.Release();
            }
        }
        finally
        {
            for (int i = count - 1; i >= 0; i--)
            {
                leases[i]?.Return();
            }
        }
    }

    private unsafe long RunHardwareCabi(ProcessRecord process, ApplicationLaunchContext application,
        Frame root, Frame workspace, ulong stack, ulong startup, bool console, bool input, bool childTest, bool irqTest = false)
    {
        Span<ulong> frame = stackalloc ulong[18];
        Span<ulong> request = stackalloc ulong[8];
        Span<ulong> continuation = stackalloc ulong[4];
        continuation.Clear();
        uint interrupts = 0;
        ulong firstVector = 0;
        Span<byte> data = stackalloc byte[8];
        // Consume the scheduler-owned initial register image, rather than
        // reconstructing an unrelated synthetic context. RCX/R11 are the
        // CABI syscall-clobbered registers and initially must be zero.
        ReadOnlySpan<ulong> registers = application.Registers;
        if (registers.Length != 18 || registers[2] != 0 || registers[11] != 0 ||
            registers[5] != startup || registers[7] != stack || registers[16] != CabiHardwareBase)
        {
            return CabiNumbers.StatusIoError;
        }
        frame.Clear();
        frame[0] = registers[15]; frame[1] = registers[14]; frame[2] = registers[13];
        frame[3] = registers[12]; frame[4] = registers[6]; frame[5] = registers[1];
        frame[6] = registers[9]; frame[7] = registers[8]; frame[8] = registers[10];
        frame[9] = registers[3]; frame[10] = registers[4]; frame[11] = registers[5];
        frame[12] = registers[0]; frame[13] = registers[16]; frame[15] = registers[17];
        frame[16] = registers[7];
        uint phases = childTest || input ? 6u : console ? 4u : 3u;
        uint rejectPhase = childTest ? 0u : input ? 1u : phases - 2;
        for (uint phase = 0; phase < phases; phase++)
        {
            if (process.Stopping || process.Members != 0 ||
                SchedulerManager.FindProcess(process.Id) != process)
            {
                return CabiNumbers.StatusCancelled;
            }
            request.Clear();
            while (true)
            {
                uint got;
                fixed (ulong* saved = frame, irq = continuation)
                {
                    got = irqTest
                        ? RootSwitchProbe.StepCabiHardwareIrq(root.Physical, workspace.Physical, saved, phase, irq)
                        : RootSwitchProbe.StepCabiHardware(root.Physical, workspace.Physical, saved, childTest ? phase + 48u : input ? phase + 32u : console ? phase + 16u : phase);
                }
                if (got != 1 && !(irqTest && got == 3)) { return -2000L - phase * 100L - got; }
                if (!NormalizeCabiHardwareTables(root, 39)) { return -1100L - phase; }
                if (got == 1) { break; }
                // A real IRQ returned the user context. Its ordinary handler
                // already ran with the kernel root restored. No event polling.
                if (interrupts == 0) { firstVector = continuation[0]; }
                if (++interrupts > 4096 || process.Stopping || SchedulerManager.FindProcess(process.Id) != process)
                { return CabiNumbers.StatusCancelled; }
            }
            ulong cs = frame[14], ss = frame[17];
            fixed (ulong* state = application.DeferredCall, saved = frame, args = request)
            {
                if (RootSwitchProbe.CaptureCabi(state, process.Id, saved, cs, ss) != 1 ||
                    RootSwitchProbe.ClaimCabi(state, process.Id, args, (nuint)request.Length) != 1 ||
                    request[0] != phase + 1UL)
                {
                    return -1200L - phase;
                }
                long status = DispatchPreparedCabi(process, request, out int exit, console, input, childTest);
                long expected = phase == rejectPhase ? CabiNumbers.StatusInvalidAddress :
                    childTest && phase == 4 ? CabiNumbers.StatusBadHandle : CabiNumbers.StatusOk;
                if (status != expected || exit != (phase == phases - 1 ? 1 : 0) ||
                    RootSwitchProbe.CompleteCabi(state, process.Id, request[0], status, exit) != 1)
                {
                    return -1300L - phase;
                }
                if (phase == phases - 1)
                {
                    // Terminal state records the actual exit code and must
                    // never make a fourth application entry possible.
                    if (irqTest)
                    {
                        global::Cosmos.Kernel.Core.IO.Serial.WriteString("[CABI IRQ] restored and delivered interrupts=" + interrupts +
                            " firstVector=0x" + firstVector.ToString("X") + "\n");
                        if (interrupts == 0) { return -1600L; }
                    }
                    return application.DeferredCall[21] == 42 &&
                        RootSwitchProbe.ResumeCabi(state, process.Id, request[0], saved, cs, ss) == 0
                        ? CabiNumbers.StatusOk : -1400L - phase;
                }
                if (RootSwitchProbe.ResumeCabi(state, process.Id, request[0], saved, cs, ss) != 1 ||
                    unchecked((long)frame[12]) != expected)
                {
                    return -1400L - phase;
                }
            }
            if (!childTest && !input && phase == (console ? 1u : 0u) && (!CopyCabiBuffer(stack - 8, data, false) ||
                BinaryPrimitives.ReadUInt64LittleEndian(data) != (console ? 37UL : process.Id)))
            {
                return -1500L;
            }
            if (phase == rejectPhase && (!CopyCabiBuffer(startup, data, false) ||
                BinaryPrimitives.ReadUInt32LittleEndian(data) != 80))
            {
                return -1501L;
            }
        }
        return CabiNumbers.StatusIoError;
    }
}
#endif
