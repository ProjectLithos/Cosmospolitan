// BSD-3-Clause. Console services for the approved independent bootstrap Shell.
#if ARCH_X64
using System;
using System.Buffers.Binary;
using Cosmospolitan.Shell;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.System.Diagnostics;

internal sealed partial class OfflineAddressSpace
{
    private long DispatchShellConsole(ulong operation, ReadOnlySpan<ulong> request)
    {
        if (operation == CabiNumbers.CallConsoleSetStyle)
        {
            if (request[4] != 16 || !CabiZeroTail(request, 5)) { return CabiNumbers.StatusInvalidArgument; }
            Span<byte> style = stackalloc byte[16];
            if (!CopyCabiBuffer(request[3], style, false)) { return CabiNumbers.StatusInvalidAddress; }
            if (BinaryPrimitives.ReadUInt32LittleEndian(style) != 16 || BinaryPrimitives.ReadUInt32LittleEndian(style.Slice(12)) != 0 ||
                !CabiShellEditingProtocol.TryColor(BinaryPrimitives.ReadUInt32LittleEndian(style.Slice(4)), out global::System.ConsoleColor foreground) ||
                !CabiShellEditingProtocol.TryColor(BinaryPrimitives.ReadUInt32LittleEndian(style.Slice(8)), out global::System.ConsoleColor background))
            { return CabiNumbers.StatusNotSupported; }
            global::System.Console.ForegroundColor = foreground;
            global::System.Console.BackgroundColor = background;
            return CabiNumbers.StatusOk;
        }
        if (request[4] == 0 || request[4] > 1024 || !CabiZeroTail(request, 6))
        { return CabiNumbers.StatusInvalidArgument; }
        if (request[3] >= request[5] ? request[3] - request[5] < 8 : request[5] - request[3] < request[4])
        { return CabiNumbers.StatusInvalidArgument; }
        Span<byte> message = stackalloc byte[(int)request[4]];
        Span<byte> count = stackalloc byte[8];
        if (!CopyCabiBuffer(request[3], message, false) || !CabiWritable(request[5], count))
        { return CabiNumbers.StatusInvalidAddress; }
        // The current console input profile is ASCII; never silently replace
        // invalid bytes or pass arbitrary control sequences to the terminal.
        foreach (byte value in message)
        {
            if (value is not (8 or 9 or 10 or 13) && (value < 32 || value > 126))
            { return CabiNumbers.StatusNotSupported; }
        }
        string text = global::System.Text.Encoding.ASCII.GetString(message);
        if (_cabiManagedLive && request[2] == 3)
        {
            global::Cosmos.Kernel.Core.IO.Serial.WriteString(text);
        }
        else
        {
            global::System.Console.Write(text);
        }
        BinaryPrimitives.WriteUInt64LittleEndian(count, (ulong)message.Length);
        return CopyCabiBuffer(request[5], count, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusIoError;
    }

    private long DispatchShellInput(ReadOnlySpan<ulong> request)
    {
        if (request[4] != 1 || request[5] != ulong.MaxValue || !CabiZeroTail(request, 7))
        { return CabiNumbers.StatusInvalidArgument; }
        ulong destination = request[3], countAddress = request[6];
        if (destination >= countAddress && destination - countAddress < 8)
        { return CabiNumbers.StatusInvalidArgument; }
        Span<byte> key = stackalloc byte[1];
        Span<byte> count = stackalloc byte[8];
        if (!CabiWritable(destination, key) || !CabiWritable(countAddress, count))
        { return CabiNumbers.StatusInvalidAddress; }
        SchedulerThread? caller = SchedulerManager.CurrentCpuState?.CurrentThread;
        if (caller == null || caller.IsIdle || !SchedulerManager.IsRunning || !InternalCpu.InterruptsEnabled)
        { return CabiNumbers.StatusBusy; }
        try
        {
            // Ignore keys outside the current ASCII stream profile. Each
            // iteration consumes a real event and blocks again when empty.
            // The console distinguishes virtual keys from text. In particular,
            // Enter and Backspace can have KeyChar == '\0'; dropping these
            // events leaves the independent Shell unable to submit or edit.
            // Use the named key first, even if a layout supplies a different
            // character, and retain the existing ASCII byte-stream contract.
            char value;
            do
            {
                global::System.ConsoleKeyInfo input = global::System.Console.ReadKey(true);
                value = input.Key switch
                {
                    global::System.ConsoleKey.Enter => '\r',
                    global::System.ConsoleKey.Backspace => '\b',
                    global::System.ConsoleKey.Tab => '\t',
                    global::System.ConsoleKey.Delete => '\u007f',
                    _ => input.KeyChar,
                };
            }
            while (value is not ('\b' or '\t' or '\r' or '\n' or '\u007f') && (value < 32 || value > 126));
            key[0] = (byte)value;
        }
        catch (global::System.IO.EndOfStreamException) { return CabiNumbers.StatusEndOfStream; }
        catch (InvalidOperationException) { return CabiNumbers.StatusNotSupported; }
        BinaryPrimitives.WriteUInt64LittleEndian(count, 1);
        return CopyCabiBuffer(destination, key, true) && CopyCabiBuffer(countAddress, count, true)
            ? CabiNumbers.StatusOk : CabiNumbers.StatusIoError;
    }
}
#endif
