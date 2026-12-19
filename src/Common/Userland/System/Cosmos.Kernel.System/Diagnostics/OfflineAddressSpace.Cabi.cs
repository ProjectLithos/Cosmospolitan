// BSD-3-Clause. Prepare an inactive application image using real process-owned pages.
using System;
using System.Runtime.InteropServices;
using System.Buffers.Binary;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.Contracts.Memory;
using Access = Cosmos.Kernel.Contracts.Memory.UserMappingPermissions;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Prepare and register an inactive CABI image, then retire it through the scheduler.
    /// Approved diagnostics, protected system commands and explicitly selected administrator-trusted applications may execute; staging alone only prepares pages.</summary>
    public static long PrepareCabiImage(byte[] executable, byte[] name, out ulong entry,
        out ulong stack, out ulong startup, out ulong pages)
    {
#if ARCH_X64
        return OfflineAddressSpace.PrepareCabiImage(executable, name, out entry, out stack, out startup, out pages);
#else
        entry = stack = startup = pages = 0;
        return CabiNumbers.StatusNotSupported;
#endif
    }

    /// <summary>Run the approved parent fixture or approved independent Shell with a trusted kernel-side reader for its child.
    /// The reader runs on the queued child worker, after the spawn handle is published.
    /// A missing or different disk executable fails the child; there is no embedded fallback.
    /// An exact approved Shell snapshot selects the scoped live Shell profile. This is not a general application execution API.</summary>
    public static long PrepareCabiSystemProcess(byte[] executable, Func<byte[]?> readChild,
        out ulong entry, out ulong stack, out ulong startup, out ulong pages)
    {
#if ARCH_X64
        ArgumentNullException.ThrowIfNull(readChild);
        return OfflineAddressSpace.PrepareCabiSystemProcess(executable, readChild,
            out entry, out stack, out startup, out pages);
#else
        entry = stack = startup = pages = 0;
        return CabiNumbers.StatusNotSupported;
#endif
    }
}

#if ARCH_X64
internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "cabi_prepare_image")]
    internal static unsafe partial long PrepareCabiImage(byte* image, nuint size, byte* name,
        nuint nameSize, uint arch, ulong* words, nuint wordCount, byte* startup, nuint capacity);

    [LibraryImport("*", EntryPoint = "cabi_prepare_shell_image")]
    internal static unsafe partial long PrepareCabiShellImage(byte* image, nuint size,
        uint arch, ulong* words, nuint wordCount, byte* startup, nuint capacity);

    [LibraryImport("*", EntryPoint = "cabi_prepare_managed_image")]
    internal static unsafe partial long PrepareCabiManagedImage(byte* image, nuint size,
        uint arch, ulong* words, nuint wordCount, byte* startup, nuint capacity);

    [LibraryImport("*", EntryPoint = "cabi_find_managed_trap")]
    internal static unsafe partial long FindManagedTrap(byte* image, nuint size, ulong* trap);

    [LibraryImport("*", EntryPoint = "cabi_x64_initial_context")]
    internal static unsafe partial int InitialCabiContext(ulong entry, ulong stack, ulong startup,
        ulong* registers, nuint count);
}

internal sealed partial class OfflineAddressSpace
{
    private const int CabiPageBytes = 4096;
    private const int CabiPlanWords = 8 + 7 * 32;
    private const int CabiMaxFile = 8 * 1024 * 1024;
    private const ulong CabiStackTop = 0x00007fffffff1000UL;
    private const ulong CabiStartupAddress = 0x00007ffffffff000UL;

    // The caller retains the source, but validation and copying operate on
    // the same private snapshot. Only supervisor aliases are used here.
    internal static long PrepareCabiImage(byte[] executable, byte[] name,
        out ulong entry, out ulong stack, out ulong startup, out ulong pages) =>
        PrepareCabiImageCore(executable, name, out entry, out stack, out startup, out pages, out _, out _);

    internal static long PrepareCabiSystemProcess(byte[] executable, Func<byte[]?> readChild,
        out ulong entry, out ulong stack, out ulong startup, out ulong pages) =>
        PrepareCabiImageCore(executable, executable.Length == ApprovedCabiShell.Length
                ? "System:/Command/Shell.elf"u8.ToArray() : "cabi-process-fixture.elf"u8.ToArray(),
            out entry, out stack, out startup, out pages, out _, out _, readChild);

    private static unsafe long PrepareCabiImageCore(byte[] executable, byte[] name,
        out ulong entry, out ulong stack, out ulong startup, out ulong pages, out ulong pid, out int exitCode,
        Func<byte[]?>? readSystemChild = null)
    {
        entry = stack = startup = pages = pid = 0;
        exitCode = 0;
        if (executable.Length == 0 || executable.Length > CabiMaxFile || name.Length == 0 || name.Length > 1024)
        {
            return CabiNumbers.StatusInvalidArgument;
        }
        OfflineAddressSpace? space = null;
        ProcessRecord? process = null;
        long result = CabiNumbers.StatusIoError;
        bool managedLive = false;
        long Failure(long diagnostic, string detail)
        {
            if (!managedLive) { return CabiNumbers.StatusIoError; }
            global::Cosmos.Kernel.Core.IO.Serial.WriteString("[CABI MANAGED FAILURE] status=" + diagnostic + " " + detail + "\n");
            return diagnostic;
        }
        try
        {
            byte[] image = (byte[])executable.Clone();
            byte[] command = (byte[])name.Clone();
            bool shellStage = command.AsSpan().SequenceEqual("System:/Command/Shell.elf"u8);
            bool shellLive = shellStage && readSystemChild != null;
            bool systemCommand = command.AsSpan().SequenceEqual("cabi-system-command.elf"u8);
            bool trustedApplication = systemCommand || command.AsSpan().SequenceEqual("cabi-trusted-app.elf"u8);
            managedLive = trustedApplication || command.AsSpan().SequenceEqual("cabi-managed-live.elf"u8);
            bool managedStage = managedLive || command.AsSpan().SequenceEqual("cabi-managed-stage.elf"u8);
            ulong managedTrap = 0;
            if (trustedApplication)
            {
                fixed (byte* file = image)
                {
                    result = RootSwitchProbe.FindManagedTrap(file, (nuint)image.Length, &managedTrap);
                }
                if (result != CabiNumbers.StatusOk) { return result; }
            }
            else if (managedLive && !ApprovedCabiManaged.Matches(image, out managedTrap))
            {
                return CabiNumbers.StatusInvalidExecutable;
            }
            // The kernel independently compares its private immutable snapshot.
            // Neither a name nor a caller-side comparison grants activation.
            if (shellLive && !ApprovedCabiShell.Matches(image))
            {
                return CabiNumbers.StatusInvalidExecutable;
            }
            ulong[] plan = new ulong[CabiPlanWords];
            byte[] start = new byte[CabiPageBytes];
            fixed (byte* imagePointer = image, namePointer = command, startupPointer = start)
            fixed (ulong* planPointer = plan)
            {
                result = managedStage
                    ? RootSwitchProbe.PrepareCabiManagedImage(imagePointer, (nuint)image.Length,
                        CabiNumbers.ArchitectureX64, planPointer, (nuint)plan.Length, startupPointer, (nuint)start.Length)
                    : shellStage
                    ? RootSwitchProbe.PrepareCabiShellImage(imagePointer, (nuint)image.Length,
                        CabiNumbers.ArchitectureX64, planPointer, (nuint)plan.Length, startupPointer, (nuint)start.Length)
                    : RootSwitchProbe.PrepareCabiImage(imagePointer, (nuint)image.Length,
                        namePointer, (nuint)command.Length, CabiNumbers.ArchitectureX64,
                        planPointer, (nuint)plan.Length, startupPointer, (nuint)start.Length);
            }
            if (result != CabiNumbers.StatusOk) { return result; }
            // Recheck the internal bridge's counts and addresses before using them.
            if (plan[1] != CabiStackTop || plan[2] != CabiStartupAddress ||
                plan[3] != CabiPageBytes || plan[4] == 0 || plan[4] > 32 ||
                plan[5] < 18 || plan[5] > 1024 || plan[7] != 16)
            {
                return Failure(-3120, "invalid loader plan");
            }
            int count = (int)plan[5];
            // Each mapping can require at most three private table frames.
            // The lower-half root stays inactive; no live CR3 or TLB changes.
            space = new OfflineAddressSpace(1 + count * 4, 52, true, count);
            // Scope the trusted storage provider to this parent image; it is
            // neither a global hook nor a pointer supplied by user mode.
            space._cabiReadSystemChild = readSystemChild;
            space._cabiShellLive = shellLive;
            space._cabiManagedLive = managedLive;
            space._cabiTrustedApplication = trustedApplication;
            space._cabiSystemCommand = systemCommand;
            space._cabiManagedTrap = managedTrap;
            Frame? root = space._root;
            if (root == null) { return CabiNumbers.StatusOutOfMemory; }
            int mapped = 0;
            ulong managedEnd = CabiHardwareBase;
            for (int index = 0; index < (int)plan[4]; index++)
            {
                int i = 8 + 7 * index;
                ulong address = plan[i], offset = plan[i+1], fileBytes = plan[i+2];
                ulong memoryBytes = plan[i+3], first = plan[i+4], length = plan[i+5], flags = plan[i+6];
                if (length == 0 || length % CabiPageBytes != 0 || first % CabiPageBytes != 0 ||
                    first < 4096 || first >= CabiStackTop - 17UL * CabiPageBytes ||
                    length > CabiStackTop - 17UL * CabiPageBytes - first ||
                    address < first || address - first >= CabiPageBytes ||
                    memoryBytes > length - (address - first) || fileBytes > memoryBytes ||
                    offset > (ulong)image.Length || fileBytes > (ulong)image.Length - offset ||
                    flags is not (4 or 5 or 6) || length / CabiPageBytes > (ulong)(count - mapped))
                {
                    return Failure(-3121, "invalid segment plan index=" + index);
                }
                if (managedLive)
                {
                    const ulong limit = CabiHardwareBase + 0x2000000UL;
                    if (first < CabiHardwareBase || first >= limit || length > limit - first)
                    { return CabiNumbers.StatusInvalidExecutable; }
                    managedEnd = global::System.Math.Max(managedEnd, first + length);
                }
                Access access = flags == 5 ? Code : flags == 6 ? Data : Read;
                for (ulong page = first; page < first + length; page += CabiPageBytes)
                {
                    if (!space.Map(page, access)) { return CabiNumbers.StatusOutOfMemory; }
                    Frame? frame = space.Walk(page, out Access observed);
                    if (frame == null || frame.Address == null || observed != access) { return Failure(-3122, "segment mapping verification address=0x" + page.ToString("X")); }
                    Span<byte> bytes = new(frame.Address, CabiPageBytes);
                    bytes.Clear();
                    ulong begin = global::System.Math.Max(page, address);
                    ulong end = global::System.Math.Min(page + CabiPageBytes, address + fileBytes);
                    if (end > begin)
                    {
                        image.AsSpan((int)(offset + begin - address), (int)(end - begin)).CopyTo(bytes.Slice((int)(begin - page)));
                    }
                    mapped++;
                }
            }
            space._cabiManagedEnd = managedEnd;
            ulong low = plan[1] - plan[7] * CabiPageBytes;
            for (ulong page = low; page < plan[1]; page += CabiPageBytes)
            {
                if (!space.Map(page, Data)) { return CabiNumbers.StatusOutOfMemory; }
                Frame? frame = space.Walk(page, out Access observed);
                if (frame == null || frame.Address == null || observed != Data) { return Failure(-3123, "stack mapping verification address=0x" + page.ToString("X")); }
                new Span<byte>(frame.Address, CabiPageBytes).Clear();
                mapped++;
            }
            if (!space.Map(plan[2], Read)) { return CabiNumbers.StatusOutOfMemory; }
            Frame? record = space.Walk(plan[2], out Access recordAccess);
            Frame? code = space.Walk(plan[0], out Access codeAccess);
            if (record == null || record.Address == null || recordAccess != Read || code == null ||
                codeAccess != Code || space.Walk(low - CabiPageBytes, out _) != null || ++mapped != count)
            {
                return Failure(-3124, "entry/startup/guard/page count verification");
            }
            // Only the fixed console fixture receives a scoped stdout handle.
            bool irqTest = command.AsSpan().SequenceEqual("cabi-irq-fixture.elf"u8);
            bool childTest = command.AsSpan().SequenceEqual("cabi-process-fixture.elf"u8);
            bool input = command.AsSpan().SequenceEqual("cabi-input-fixture.elf"u8);
            bool console = input || command.AsSpan().SequenceEqual("cabi-console-fixture.elf"u8);
            if (console)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(start.AsSpan(40, 8), 1);
            }
            if (input)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(start.AsSpan(32, 8), 2);
            }
            // Separate runtime diagnostics from normal stdout for managed images.
            if (managedStage) { BinaryPrimitives.WriteUInt64LittleEndian(start.AsSpan(48, 8), 3); }
            start.AsSpan().CopyTo(new Span<byte>(record.Address, CabiPageBytes));
            if (!space.CheckCabiCopy(low, plan[1], plan[2], start))
            {
                return Failure(-3125, "startup and stack copy verification");
            }

            // No CPU-specific selectors or live stack pointer are selected here.
            // The initial register image is owned by the scheduler record.
            ulong[] registers = new ulong[18];
            fixed (ulong* registerPointer = registers)
            {
                if (RootSwitchProbe.InitialCabiContext(plan[0], plan[1], plan[2],
                    registerPointer, (nuint)registers.Length) != 1)
                {
                    return Failure(-3126, "native initial register construction");
                }
            }

            if (registers[5] != plan[2] || registers[7] != plan[1] ||
                registers[16] != plan[0] || registers[17] != 0x202 || SchedulerManager.ProcessCapacity == 0)
            {
                return Failure(-3127, "initial register or process capacity verification");
            }

            entry = plan[0]; stack = plan[1]; startup = plan[2]; pages = space._account.Pages;
            // Do not place an application root in the diagnostic root slots.
            // Once registered, only the process lifecycle owns these frames.
            ApplicationLaunchContext application = new(root.Physical, registers, console || shellStage || managedStage, input || shellStage, managedStage)
            {
                RequiredFeatures = plan[6],
            };
            ProcessRecord candidate = new(space._account, 0, 0, 0)
            {
                Application = application,
            };
            if (!SchedulerManager.RegisterProcess(candidate))
            {
                return CabiNumbers.StatusBusy;
            }

            process = candidate;
            if (candidate.Id == 0)
            {
                return Failure(-3128, "process ID publication");
            }

            pid = candidate.Id;
            // Explicit diagnostic selection; native entry also verifies the
            // complete RX page and each expected instruction boundary.
            if (managedStage)
            {
                result = space.CheckStagedManaged(candidate, start, plan);
                if (result == CabiNumbers.StatusOk && managedLive)
                {
                    result = space.RunApprovedApplication(candidate, plan);
                    if (result == CabiNumbers.StatusOk)
                    {
                        exitCode = unchecked((int)application.DeferredCall[21]);
                        if (systemCommand && exitCode != 0)
                        {
                            result = space.CabiLiveFailure(-3111, "system command exit=" + exitCode);
                        }
                        else if (trustedApplication && !systemCommand)
                        {
                            global::System.Console.WriteLine("Application exit code: " + exitCode);
                        }
                        // The managed application probe explicitly returns 42 on success.
                        // A bootstrap failure, fault or other exit is not a pass.
                        if (!trustedApplication && exitCode != 42)
                        {
                            result = space.CabiLiveFailure(-3111, "application exit=" + exitCode + " expected=42; " + (exitCode switch
                            {
                                >= 1401 and <= 1499 => "ABI negotiation failure (status magnitude " + (exitCode - 1400) + ")",
                                1500 => "runtime arguments or lifecycle",
                                1501 => "layout arguments",
                                1502 => "startup address",
                                1503 => "initial stack top",
                                1504 => "ELF range decoding",
                                1505 => "ELF header mapping",
                                1506 => "module table",
                                1507 => "EH frame range",
                                1508 => "NativeAOT EH table range",
                                1509 => "module name",
                                1510 => "OS module registration",
                                1511 => "managed runtime not ready",
                                1512 => "runtime fail-fast",
                                _ => "application returned unexpected exit"
                            }));
                        }
                    }
                }
            }
            else if (shellStage)
            {
                result = space.CheckStagedShell(candidate, start, plan);
                if (result == CabiNumbers.StatusOk && shellLive)
                {
                    result = space.RunApprovedApplication(candidate, plan);
                    if (result == CabiNumbers.StatusOk)
                    {
                        exitCode = unchecked((int)application.DeferredCall[21]);
                    }
                }
            }
            else if (irqTest || childTest || console || command.AsSpan().SequenceEqual("cabi-hardware-fixture.elf"u8) ||
                command.AsSpan().SequenceEqual("System:/Command/CabiChild.elf"u8))
            {
                result = space.CheckHardwareCabi(candidate, plan, console, input, childTest, irqTest);
                if (result == CabiNumbers.StatusOk)
                {
                    exitCode = unchecked((int)application.DeferredCall[21]);
                }
            }
            else
            {
                result = space.CheckDeferredCabi(candidate, plan[0], plan[1], plan[2])
                    ? CabiNumbers.StatusOk : CabiNumbers.StatusIoError;
            }
        }
        catch (OutOfMemoryException) { result = CabiNumbers.StatusOutOfMemory; }
        finally
        {
            // Once published, retire via the scheduler, not by freeing the
            // process account directly. No runnable member has been created.
            if (process != null)
            {
                SchedulerManager.StopProcess(process);
            }
            else
            {
                space?._account.Close();
            }
        }
        if (process != null && (!process.Stopping || !process.Claimed ||
            SchedulerManager.FindProcess(process.Id) != null))
        {
            return Failure(-3129, "process retirement failed; previous status=" + result);
        }

        return space != null && space._account.Pages != 0 ? Failure(-3130, "page account not empty; previous status=" + result) : result;
    }

    // Single-owner, inactive image only. Never use this routine for a running
    // address space: live mappings require a scheduler-owned pin/lease protocol.
    // Preflight the entire buffer before copying any byte, including across pages.
    private unsafe bool CopyCabiBuffer(ulong address, Span<byte> buffer, bool toUser)
    {
        if (buffer.IsEmpty || !X64UserMemoryValidation.TryValidateBuffer(address,
            (ulong)buffer.Length, out ulong end))
        {
            return false;
        }

        Access required = toUser ? Data : Read;
        for (ulong page = address & ~4095UL; page < end; page += CabiPageBytes)
        {
            Frame? frame = Walk(page, out Access access);
            if (frame == null || frame.Address == null || (access & required) != required)
            {
                return false;
            }
        }

        int copied = 0;
        while (copied < buffer.Length)
        {
            ulong current = address + (ulong)copied;
            Frame? frame = Walk(current, out _);
            if (frame == null || frame.Address == null)
            {
                return false;
            }

            int offset = (int)(current & 4095UL);
            int count = global::System.Math.Min(buffer.Length - copied, CabiPageBytes - offset);
            Span<byte> memory = new(frame.Address + offset, count);
            if (toUser)
            {
                buffer.Slice(copied, count).CopyTo(memory);
            }
            else
            {
                memory.CopyTo(buffer.Slice(copied, count));
            }

            copied += count;
        }

        return true;
    }

    private bool CheckCabiCopy(ulong low, ulong top, ulong startup, byte[] start)
    {
        Span<byte> sample = stackalloc byte[16];
        Span<byte> observed = stackalloc byte[16];
        sample.Fill(0x5a);
        ulong crossPage = low + CabiPageBytes - 8;
        if (!CopyCabiBuffer(crossPage, sample, true) ||
            !CopyCabiBuffer(crossPage, observed, false) || !observed.SequenceEqual(sample) ||
            CopyCabiBuffer(startup, sample, true) || CopyCabiBuffer(low - 8, sample, true) ||
            CopyCabiBuffer(top - 8, sample, true) || CopyCabiBuffer(ulong.MaxValue - 4, sample, false) ||
            !CopyCabiBuffer(startup, observed, false) || !observed.SequenceEqual(start.AsSpan(0, 16)))
        {
            return false;
        }

        // Failed cross-page writes must not have changed the mapped portion.
        sample.Clear();
        observed.Clear();
        if (!CopyCabiBuffer(top - 8, observed.Slice(0, 8), false) ||
            !observed.SequenceEqual(sample))
        {
            return false;
        }

        return CopyCabiBuffer(crossPage, sample, true);
    }
}
#endif
