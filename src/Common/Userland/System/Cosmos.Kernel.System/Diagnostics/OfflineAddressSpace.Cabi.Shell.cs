// BSD-3-Clause. Approved Shell preparation and scoped live execution.
#if ARCH_X64
using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "cabi_probe_hardware_managed")]
    internal static unsafe partial uint StepCabiManaged(ulong root, ulong workspace, ulong* frame, uint phase,
        ulong* continuation, ulong* image);

    [LibraryImport("*", EntryPoint = "cabi_probe_hardware_shell")]
    internal static unsafe partial uint StepCabiShell(ulong root, ulong workspace, ulong* frame, uint phase, ulong* continuation);
}

internal sealed partial class OfflineAddressSpace
{
    private bool _cabiShellLive;
    private bool _cabiManagedLive;
    private bool _cabiTrustedApplication;
    private bool _cabiSystemCommand;
    private ulong _cabiManagedTrap;
    private ulong _cabiManagedEnd;

    // Internal diagnostic status only: never returned through the user syscall ABI.
    // Preserve the legacy shell's status and all existing rejection predicates.
    private long CabiLiveFailure(long diagnostic, string detail)
    {
        if (!_cabiManagedLive) { return CabiNumbers.StatusIoError; }
        Serial.WriteString("[CABI MANAGED FAILURE] status=" + diagnostic + " " + detail + "\n");
        return diagnostic;
    }

    private long CheckStagedManaged(ProcessRecord process, byte[] startup, ulong[] plan)
    {
        const ulong required = CabiNumbers.FeatureBootstrap | CabiNumbers.FeatureConsoleWrite |
            CabiNumbers.FeatureManagedRuntime;
        ApplicationLaunchContext? app = process.Application;
        if (app == null || app.RequiredFeatures != required || plan[6] != required ||
            app.Registers[16] != plan[0] || app.Registers[5] != plan[2] || app.Registers[7] != plan[1] ||
            app.Handles.CanRead(2) || !app.Handles.CanWrite(1) || !app.Handles.CanWrite(3) ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(32, 8)) != 0 ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(40, 8)) != 1 ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(48, 8)) != 3 ||
            Walk(plan[0], out var access) == null || access != Code)
        { return CabiLiveFailure(-3101, "startup/profile/register/handle validation"); }
        byte[] observed = new byte[CabiPageBytes];
        if (!CopyCabiBuffer(plan[2], observed, false) || !observed.AsSpan().SequenceEqual(startup))
        { return CabiLiveFailure(-3102, "mapped startup record mismatch"); }
        if (_cabiManagedLive)
        {
            if (_cabiManagedTrap < CabiHardwareBase + 2 || _cabiManagedTrap >= _cabiManagedEnd ||
                Walk(_cabiManagedTrap, out var trapAccess) == null || trapAccess != Code ||
                Walk(_cabiManagedTrap - 2, out var opcodeAccess) == null || opcodeAccess != Code ||
                Walk(_cabiManagedTrap - 1, out var secondAccess) == null || secondAccess != Code)
            { return CabiNumbers.StatusInvalidExecutable; }
            Span<byte> opcode = stackalloc byte[2];
            if (!CopyCabiBuffer(_cabiManagedTrap - 2, opcode, false) || opcode[0] != 0x0f || opcode[1] != 0x05)
            { return CabiNumbers.StatusInvalidExecutable; }
        }
        return CabiNumbers.StatusOk;
    }

    private long CheckStagedShell(ProcessRecord process, byte[] startup, ulong[] plan)
    {
        const ulong required = CabiNumbers.FeatureBootstrap | CabiNumbers.FeatureConsoleWrite |
            CabiNumbers.FeatureConsoleStyle | CabiNumbers.FeatureProcessSpawnWait | CabiNumbers.FeatureConsoleRead;
        ApplicationLaunchContext? app = process.Application;
        if (app == null || app.RequiredFeatures != required || plan[6] != required ||
            app.Registers[16] != plan[0] || app.Registers[5] != plan[2] || app.Registers[7] != plan[1] ||
            !app.Handles.CanRead(2) || !app.Handles.CanWrite(1) ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(32, 8)) != 2 ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(40, 8)) != 1 ||
            BinaryPrimitives.ReadUInt64LittleEndian(startup.AsSpan(48, 8)) != 1 ||
            Walk(plan[0], out var access) == null || access != Code)
        {
            return CabiNumbers.StatusIoError;
        }
        // Copy the actual mapped record, not just the native scratch buffer.
        byte[] observed = new byte[CabiPageBytes];
        if (!CopyCabiBuffer(plan[2], observed, false) || !observed.AsSpan().SequenceEqual(startup))
        {
            return CabiNumbers.StatusIoError;
        }
        // Preparation alone does not activate the address space.
        return CabiNumbers.StatusOk;
    }
    // Keep the original kernel console and its bound scheduler thread as the
    // recovery environment. The exact approved ELF owns its mapped memory;
    // all provider calls run after the normal kernel root has been restored.
    private long RunApprovedApplication(ProcessRecord process, ulong[] plan)
    {
        ApplicationLaunchContext? app = process.Application;
        Frame? root = _root;
        SchedulerThread? caller = SchedulerManager.CurrentCpuState?.CurrentThread;
        if (app == null || root == null || app.Root != root.Physical || caller == null || caller.IsIdle ||
            caller.CpuId != 0 || !SchedulerManager.IsRunning || !InternalCpu.InterruptsEnabled ||
            (!_cabiManagedLive && (plan[0] != CabiHardwareBase || _cabiReadSystemChild == null)) ||
            (_cabiManagedLive && (plan[0] < CabiHardwareBase || plan[0] >= _cabiManagedEnd)))
        {
            return CabiNumbers.StatusBusy;
        }
        Frame? workspace = _account.Allocate(CabiHardwareWorkspacePages);
        if (workspace == null) { return CabiNumbers.StatusOutOfMemory; }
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
            ProcessPageAccount.Lease? workspaceLease = _account.Borrow(workspace);
            if (workspaceLease == null) { return CabiNumbers.StatusBusy; }
            leases[count++] = workspaceLease;
            if (!process.TryAcquire()) { return CabiNumbers.StatusBusy; }
            global::System.ConsoleColor foreground = global::System.Console.ForegroundColor;
            global::System.ConsoleColor background = global::System.Console.BackgroundColor;
            try
            {
                return RunApprovedApplicationSlices(process, app, root, workspace, plan);
            }
            finally
            {
                process.Release();
                global::System.Console.ForegroundColor = foreground;
                global::System.Console.BackgroundColor = background;
            }
        }
        finally
        {
            for (int i = count - 1; i >= 0; i--) { leases[i]?.Return(); }
        }
    }

    private unsafe long RunApprovedApplicationSlices(ProcessRecord process, ApplicationLaunchContext app,
        Frame root, Frame workspace, ulong[] plan)
    {
        Span<ulong> frame = stackalloc ulong[18];
        Span<ulong> request = stackalloc ulong[8];
        Span<ulong> continuation = stackalloc ulong[4];
        Span<ulong> managedImage = stackalloc ulong[3];
        managedImage[0] = plan[0]; managedImage[1] = _cabiManagedTrap; managedImage[2] = _cabiManagedEnd;
        frame.Clear(); continuation.Clear();
        ReadOnlySpan<ulong> r = app.Registers;
        if (r.Length != 18 || r[2] != 0 || r[11] != 0 || r[5] != plan[2] || r[7] != plan[1] || r[16] != plan[0])
        {
            return CabiLiveFailure(-3103, "initial register frame");
        }
        frame[0] = r[15]; frame[1] = r[14]; frame[2] = r[13]; frame[3] = r[12];
        frame[4] = r[6]; frame[5] = r[1]; frame[6] = r[9]; frame[7] = r[8];
        frame[8] = r[10]; frame[9] = r[3]; frame[10] = r[4]; frame[11] = r[5];
        frame[12] = r[0]; frame[13] = r[16]; frame[15] = r[17]; frame[16] = r[7];
        uint phase = 0;
        ulong interrupts = 0;
        string marker = _cabiManagedLive ? "[CABI MANAGED]" : "[CABI SHELL]";
        Serial.WriteString(marker + (_cabiSystemCommand ? " entering protected system command ELF PID=" : _cabiTrustedApplication ? " entering administrator-trusted ELF PID=" : " entering approved independent ELF PID=") + process.Id + "\n");
        while (phase != uint.MaxValue && (!_cabiManagedLive || (phase < 65536 && interrupts < 65536)))
        {
            if (process.Stopping || process.StopRequested || process.Members != 0 ||
                SchedulerManager.FindProcess(process.Id) != process || SchedulerManager.CurrentCpuState?.CurrentThread?.CpuId != 0)
            { return CabiNumbers.StatusCancelled; }
            uint got;
            fixed (ulong* saved = frame, irq = continuation, image = managedImage)
            {
                got = _cabiManagedLive
                    ? RootSwitchProbe.StepCabiManaged(root.Physical, workspace.Physical, saved, phase, irq, image)
                    : RootSwitchProbe.StepCabiShell(root.Physical, workspace.Physical, saved, phase, irq);
            }
            if (got != 1 && got != 3)
            {
                Serial.WriteString(marker + " native entry status=" + got + " phase=" + phase + "\n");
                return got == 2 && !_cabiManagedLive ? CabiNumbers.StatusInvalidExecutable : -3000L - got;
            }
            if (!NormalizeCabiHardwareTables(root, 39)) { return CabiLiveFailure(-3104, "page-table normalization phase=" + phase); }
            if (got == 3) { interrupts++; continue; }
            request.Clear();
            ulong cs = frame[14], ss = frame[17];
            fixed (ulong* state = app.DeferredCall, saved = frame, args = request)
            {
                if (RootSwitchProbe.CaptureCabi(state, process.Id, saved, cs, ss) != 1)
                { return CabiLiveFailure(-3105, "deferred capture phase=" + phase); }
                if (RootSwitchProbe.ClaimCabi(state, process.Id, args, (nuint)request.Length) != 1)
                { return CabiLiveFailure(-3106, "deferred claim phase=" + phase); }
                if (request[0] != phase + 1UL)
                { return CabiLiveFailure(-3107, "deferred ticket mismatch phase=" + phase); }
                long status = DispatchPreparedCabi(process, request, out int exit, true, !_cabiManagedLive, !_cabiManagedLive);
                if (_cabiManagedLive && (phase < 8 || status != CabiNumbers.StatusOk || exit != 0))
                {
                    Serial.WriteString(marker + " syscall phase=" + phase + " op=0x" + request[1].ToString("X") +
                        " status=" + status + " exit=" + exit + "\n");
                }
                if (RootSwitchProbe.CompleteCabi(state, process.Id, request[0], status, exit) != 1)
                { return CabiLiveFailure(-3108, "deferred completion phase=" + phase); }
                phase++;
                if (exit != 0)
                {
                    Serial.WriteString(marker + " exit=" + unchecked((int)app.DeferredCall[21]) +
                        " syscalls=" + phase + " interrupts=" + interrupts + "\n");
                    return RootSwitchProbe.ResumeCabi(state, process.Id, request[0], saved, cs, ss) == 0
                        ? CabiNumbers.StatusOk : CabiLiveFailure(-3109, "terminal frame became resumable");
                }
                if (RootSwitchProbe.ResumeCabi(state, process.Id, request[0], saved, cs, ss) != 1)
                { return CabiLiveFailure(-3110, "deferred resume phase=" + phase); }
            }
        }
        return CabiNumbers.StatusResourceLimit;
    }
}
#endif
