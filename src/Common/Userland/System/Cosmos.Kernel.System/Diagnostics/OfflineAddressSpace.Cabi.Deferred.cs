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
    private long DispatchPreparedCabi(ProcessRecord process, ReadOnlySpan<ulong> request, out int exit, bool console = false, bool input = false, bool childTest = false)
    {
        exit = 0;
        if (process.Account != _account || process.Application == null || process.Stopping ||
            process.Members != 0 || process.Id == 0 || SchedulerManager.FindProcess(process.Id) != process)
        {
            return CabiNumbers.StatusAccessDenied;
        }

        // request[0] is the private generation, [1] the operation, [2..7] arguments.
        ulong operation = request[1];
        ApplicationHandles handles = process.Application.Handles;
        if (operation == CabiNumbers.CallHandleClose)
        {
            if (!CabiZeroTail(request, 3)) { return CabiNumbers.StatusInvalidArgument; }
            return handles.Close(request[2]) ? CabiNumbers.StatusOk : CabiNumbers.StatusBadHandle;
        }
        if (childTest && (operation == CabiNumbers.CallProcessSpawn || operation == CabiNumbers.CallProcessWait))
        {
            return DispatchCabiProcess(process, handles, operation, request);
        }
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
            // Features of the exact approved application profile, not global capabilities.
            if (_cabiShellLive || _cabiManagedLive)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(info.Slice(16), process.Application.RequiredFeatures);
            }
            BinaryPrimitives.WriteUInt64LittleEndian(info.Slice(24), 4096);
            BinaryPrimitives.WriteUInt64LittleEndian(info.Slice(32), 0x0000800000000000UL);
            return CopyCabiBuffer(request[2], info, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidAddress;
        }
        if ((_cabiShellLive || _cabiManagedLive) && operation == CabiNumbers.CallClockMonotonic)
        {
            if (!CabiZeroTail(request, 3)) { return CabiNumbers.StatusInvalidArgument; }
            long timestamp = global::System.Diagnostics.Stopwatch.GetTimestamp();
            long frequency = global::System.Diagnostics.Stopwatch.Frequency;
            if (timestamp < 0 || frequency <= 0) { return CabiNumbers.StatusIoError; }
            ulong ticks = (ulong)timestamp, hz = (ulong)frequency;
            ulong seconds = ticks / hz, remainder = ticks % hz;
            const ulong billion = 1000000000;
            if (seconds > ulong.MaxValue / billion || remainder > ulong.MaxValue / billion)
            { return CabiNumbers.StatusResourceLimit; }
            ulong whole = seconds * billion, fraction = remainder * billion / hz;
            if (fraction > ulong.MaxValue - whole) { return CabiNumbers.StatusResourceLimit; }
            Span<byte> value = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(value, whole + fraction);
            return CopyCabiBuffer(request[2], value, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidAddress;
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
        // This draft provider is only reachable for a future admitted program
        // whose negotiated profile contains ConsoleEditing. The approved C
        // bootstrap does not request it; its feature mask and entry stay unchanged.
        if (_cabiShellLive && (process.Application.RequiredFeatures & CabiNumbers.FeatureConsoleEditing) != 0 &&
            operation is CabiNumbers.CallConsoleReadKey or CabiNumbers.CallConsoleGetCursor or CabiNumbers.CallConsoleSetCursor or CabiNumbers.CallConsoleEditControl)
        {
            bool permitted = operation == CabiNumbers.CallConsoleReadKey ? handles.CanRead(request[2]) : handles.CanWrite(request[2]);
            return permitted ? DispatchShellEditing(operation, request) : CabiNumbers.StatusBadHandle;
        }
        if (input && operation == CabiNumbers.CallConsoleRead)
        {
            return handles.CanRead(request[2]) ? (_cabiShellLive ? DispatchShellInput(request) : DispatchCabiInput(request)) : CabiNumbers.StatusBadHandle;
        }
        if (input && operation == CabiNumbers.CallConsoleGetSize)
        {
            return handles.CanWrite(request[2]) ? DispatchCabiSize(request) : CabiNumbers.StatusBadHandle;
        }
        if (_cabiManagedLive && operation == CabiNumbers.CallThreadYield)
        {
            // Single managed thread: acknowledge the hint without promising scheduling.
            return CabiZeroTail(request, 2) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidArgument;
        }
        if (console && (operation == CabiNumbers.CallConsoleWrite || (!_cabiManagedLive && operation == CabiNumbers.CallConsoleSetStyle)))
        {
            return handles.CanWrite(request[2]) ? ((_cabiShellLive || _cabiManagedLive) ? DispatchShellConsole(operation, request) : DispatchCabiConsole(operation, request)) : CabiNumbers.StatusBadHandle;
        }
        return CabiNumbers.StatusNotSupported;
    }

    // Scoped diagnostic provider: a single stdout handle, one RGB style and
    // bounded ASCII output. No general console capability is advertised.
    private long DispatchCabiConsole(ulong operation, ReadOnlySpan<ulong> request)
    {
        if (request[2] != 1) { return CabiNumbers.StatusBadHandle; }
        if (operation == CabiNumbers.CallConsoleSetStyle)
        {
            if (request[4] != 16 || !CabiZeroTail(request, 5)) { return CabiNumbers.StatusInvalidArgument; }
            Span<byte> style = stackalloc byte[16];
            if (!CopyCabiBuffer(request[3], style, false)) { return CabiNumbers.StatusInvalidAddress; }
            if (BinaryPrimitives.ReadUInt32LittleEndian(style) != 16 ||
                BinaryPrimitives.ReadUInt32LittleEndian(style.Slice(4)) != 0x55ff55 ||
                BinaryPrimitives.ReadUInt64LittleEndian(style.Slice(8)) != 0)
            {
                return CabiNumbers.StatusNotSupported;
            }
            global::System.Console.ForegroundColor = global::System.ConsoleColor.Green;
            global::System.Console.BackgroundColor = global::System.ConsoleColor.Black;
            return CabiNumbers.StatusOk;
        }
        if (request[4] == 0 || request[4] > 128 || !CabiZeroTail(request, 6))
        {
            return CabiNumbers.StatusInvalidArgument;
        }
        Span<byte> message = stackalloc byte[(int)request[4]];
        Span<byte> count = stackalloc byte[8];
        // Validate all output bytes before any visible console side effect.
        // This writes the unchanged value back through the all-page write preflight.
        if (!CopyCabiBuffer(request[3], message, false) ||
            !CopyCabiBuffer(request[5], count, false) || !CopyCabiBuffer(request[5], count, true))
        {
            return CabiNumbers.StatusInvalidAddress;
        }
        foreach (byte value in message)
        {
            if (value != 10 && (value < 32 || value > 126)) { return CabiNumbers.StatusInvalidArgument; }
        }
        global::System.Console.Write(global::System.Text.Encoding.ASCII.GetString(message));
        BinaryPrimitives.WriteUInt64LittleEndian(count, (ulong)message.Length);
        return CopyCabiBuffer(request[5], count, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusIoError;
    }

    // Scope: one printable ASCII key, blocking mode only, stdin handle 2.
    // The native window has already restored kernel CR3, IDT, MSRs and IF.
    // Preflight both writable destinations before consuming a keyboard event.
    private long DispatchCabiInput(ReadOnlySpan<ulong> request)
    {
        if (request[2] != 2) { return CabiNumbers.StatusBadHandle; }
        if (request[4] != 1 || request[5] != 0 || !CabiZeroTail(request, 7))
        {
            return CabiNumbers.StatusInvalidArgument;
        }
        ulong destination = request[3], countAddress = request[6];
        if (destination >= countAddress && destination - countAddress < 8)
        {
            return CabiNumbers.StatusInvalidArgument;
        }
        Span<byte> key = stackalloc byte[1];
        Span<byte> count = stackalloc byte[8];
        if (!CabiWritable(destination, key) || !CabiWritable(countAddress, count))
        {
            return CabiNumbers.StatusInvalidAddress;
        }
        char value;
        try
        {
            value = global::System.Console.ReadKey(true).KeyChar;
        }
        catch (global::System.IO.EndOfStreamException) { return CabiNumbers.StatusEndOfStream; }
        catch (InvalidOperationException) { return CabiNumbers.StatusNotSupported; }
        if (value < 32 || value > 126) { return CabiNumbers.StatusInvalidArgument; }
        key[0] = (byte)value;
        BinaryPrimitives.WriteUInt64LittleEndian(count, 1);
        return CopyCabiBuffer(destination, key, true) && CopyCabiBuffer(countAddress, count, true)
            ? CabiNumbers.StatusOk : CabiNumbers.StatusIoError;
    }

    private long DispatchCabiSize(ReadOnlySpan<ulong> request)
    {
        if (request[2] != 1) { return CabiNumbers.StatusBadHandle; }
        ulong colsAddress = request[3], rowsAddress = request[4];
        if (!CabiZeroTail(request, 5) || (colsAddress >= rowsAddress
            ? colsAddress - rowsAddress : rowsAddress - colsAddress) < 4)
        {
            return CabiNumbers.StatusInvalidArgument;
        }
        Span<byte> cols = stackalloc byte[4];
        Span<byte> rows = stackalloc byte[4];
        if (!CabiWritable(colsAddress, cols) || !CabiWritable(rowsAddress, rows))
        {
            return CabiNumbers.StatusInvalidAddress;
        }
        int width = global::System.Console.WindowWidth, height = global::System.Console.WindowHeight;
        if (width <= 0 || height <= 0) { return CabiNumbers.StatusIoError; }
        BinaryPrimitives.WriteUInt32LittleEndian(cols, (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(rows, (uint)height);
        return CopyCabiBuffer(colsAddress, cols, true) && CopyCabiBuffer(rowsAddress, rows, true)
            ? CabiNumbers.StatusOk : CabiNumbers.StatusIoError;
    }

    private bool CabiWritable(ulong address, Span<byte> scratch) =>
        CopyCabiBuffer(address, scratch, false) && CopyCabiBuffer(address, scratch, true);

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
