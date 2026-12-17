// BSD-3-Clause. Kernel-thread service path for a suspended CABI context.
#if ARCH_X64
using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.Scheduler;
using Access = Cosmos.Kernel.Contracts.Memory.UserMappingPermissions;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "cabi_deferred_capture")]
    internal static unsafe partial int CaptureCabi(ulong* state, ulong owner, ulong* frame, ulong cs, ulong ss);

    [LibraryImport("*", EntryPoint = "cabi_deferred_claim")]
    internal static unsafe partial int ClaimCabi(ulong* state, ulong owner, ulong* request, nuint count);

    [LibraryImport("*", EntryPoint = "cabi_deferred_complete")]
    internal static unsafe partial int CompleteCabi(ulong* state, ulong owner, ulong ticket, long status, int exit);

    [LibraryImport("*", EntryPoint = "cabi_deferred_resume")]
    internal static unsafe partial int ResumeCabi(ulong* state, ulong owner, ulong ticket, ulong* frame, ulong cs, ulong ss);
}

internal sealed partial class OfflineAddressSpace
{
    // Only the single owner of an inactive, registered image can use this
    // adapter. A live worker will need a scheduler-held lifetime reference,
    // stable mapping lease, authenticated thread identity and a safe trap gate.
    // All byte output uses the existing full-range preflight and supervisor aliases.
    private long DispatchPreparedCabi(ProcessRecord process, ReadOnlySpan<ulong> request, out int exit)
    {
        exit = 0;
        if (process.Account != _account || process.Application == null || process.Stopping ||
            process.Members != 0 || process.Id == 0 || SchedulerManager.FindProcess(process.Id) != process)
        {
            return CabiNumbers.StatusAccessDenied;
        }

        // request[0] is the private generation, [1] the operation, [2..7] arguments.
        ulong operation = request[1];
        if (operation == CabiNumbers.CallAbiQuery)
        {
            if (!CabiZeroTail(request, 4)) { return CabiNumbers.StatusInvalidArgument; }
            if (request[3] < 40) { return CabiNumbers.StatusBufferTooSmall; }
            Span<byte> info = stackalloc byte[40];
            info.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(info, 40);
            BinaryPrimitives.WriteUInt16LittleEndian(info.Slice(4), CabiNumbers.Major);
            BinaryPrimitives.WriteUInt16LittleEndian(info.Slice(6), CabiNumbers.Minor);
            BinaryPrimitives.WriteUInt32LittleEndian(info.Slice(8), CabiNumbers.ArchitectureX64);
            BinaryPrimitives.WriteUInt32LittleEndian(info.Slice(12), 12);
            // No live feature bits: neither the syscall entry nor the application scheduler is active.
            BinaryPrimitives.WriteUInt64LittleEndian(info.Slice(24), 4096);
            BinaryPrimitives.WriteUInt64LittleEndian(info.Slice(32), 0x0000800000000000UL);
            return CopyCabiBuffer(request[2], info, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidAddress;
        }
        if (operation == CabiNumbers.CallProcessGetId)
        {
            if (!CabiZeroTail(request, 3)) { return CabiNumbers.StatusInvalidArgument; }
            Span<byte> id = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(id, process.Id);
            return CopyCabiBuffer(request[2], id, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidAddress;
        }
        if (operation == CabiNumbers.CallProcessExit)
        {
            int code = unchecked((int)request[2]);
            if (request[2] != unchecked((ulong)(long)code) || !CabiZeroTail(request, 3))
            {
                return CabiNumbers.StatusInvalidArgument;
            }
            exit = 1;
            return CabiNumbers.StatusOk;
        }
        return CabiNumbers.StatusNotSupported;
    }

    private static bool CabiZeroTail(ReadOnlySpan<ulong> words, int from)
    {
        for (int i = from; i < words.Length; i++)
        {
            if (words[i] != 0) { return false; }
        }
        return true;
    }

    // Bridge the native transport to actual process-owned pages and registry identity.
    // The frame and selectors here are synthetic; never execute these frames or install MSRs.
    private unsafe bool CheckDeferredCabi(ProcessRecord process, ulong entry, ulong stack, ulong startup)
    {
        if (process.Application == null) { return false; }
        ulong[] storage = process.Application.DeferredCall;
        Span<ulong> frame = stackalloc ulong[18];
        Span<ulong> request = stackalloc ulong[8];
        Span<byte> data = stackalloc byte[40];
        const ulong cs = 0x2b, ss = 0x23;
        ulong idAddress = stack - 64;
        ulong infoAddress = stack - 128;
        for (int test = 0; test < 5; test++)
        {
            frame.Clear();
            request.Clear();
            frame[12] = test switch
            {
                0 => CabiNumbers.CallAbiQuery,
                1 or 2 => CabiNumbers.CallProcessGetId,
                3 => uint.MaxValue,
                _ => CabiNumbers.CallProcessExit,
            };
            frame[11] = test switch
            {
                0 => infoAddress,
                1 => idAddress,
                2 => startup,
                4 => unchecked((ulong)-42L),
                _ => 0UL,
            };
            frame[10] = test == 0 ? 40UL : 0UL;
            frame[13] = entry;
            frame[14] = cs;
            frame[15] = 0x202;
            frame[16] = stack - 16;
            frame[17] = ss;
            fixed (ulong* state = storage, saved = frame, args = request)
            {
                if (RootSwitchProbe.CaptureCabi(state, process.Id, saved, cs, ss) != 1 ||
                    RootSwitchProbe.ClaimCabi(state, process.Id, args, (nuint)request.Length) != 1 ||
                    request[0] != (ulong)(test + 1))
                {
                    return false;
                }
                long status = DispatchPreparedCabi(process, request, out int exit);
                long expected = test == 2 ? CabiNumbers.StatusInvalidAddress :
                    test == 3 ? CabiNumbers.StatusNotSupported : CabiNumbers.StatusOk;
                if (status != expected || exit != (test == 4 ? 1 : 0) ||
                    RootSwitchProbe.CompleteCabi(state, process.Id, request[0], status, exit) != 1)
                {
                    return false;
                }
                if (test == 4)
                {
                    return RootSwitchProbe.ResumeCabi(state, process.Id, request[0], saved, cs, ss) == 0;
                }
                // Do not publish a return frame unless its addresses still belong to the image.
                if (Walk(entry, out Access codeAccess) == null || codeAccess != Code ||
                    Walk(stack - 16, out Access stackAccess) == null || stackAccess != Data ||
                    RootSwitchProbe.ResumeCabi(state, process.Id, request[0], saved, cs, ss) != 1 ||
                    unchecked((long)frame[12]) != expected || frame[13] != entry || frame[16] != stack - 16)
                {
                    return false;
                }
            }
            if (test == 0 && (!CopyCabiBuffer(infoAddress, data, false) ||
                BinaryPrimitives.ReadUInt32LittleEndian(data) != 40 ||
                BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(16)) != 0)) { return false; }
            if (test == 1 && (!CopyCabiBuffer(idAddress, data.Slice(0, 8), false) ||
                BinaryPrimitives.ReadUInt64LittleEndian(data) != process.Id)) { return false; }
        }
        return false;
    }
}
#endif
