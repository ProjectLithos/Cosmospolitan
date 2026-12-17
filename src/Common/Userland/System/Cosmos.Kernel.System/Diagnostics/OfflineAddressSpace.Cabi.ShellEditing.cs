// BSD-3-Clause. Draft structured console service for the future common userland Shell.
#if ARCH_X64
using System;
using System.Buffers.Binary;
using Cosmospolitan.Shell;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Sessions;

namespace Cosmos.Kernel.System.Diagnostics;

internal sealed partial class OfflineAddressSpace
{
    private long DispatchShellEditing(ulong operation, ReadOnlySpan<ulong> request)
    {
        ConsoleSession? session = SessionManager.Current;
        if (session is null) { return CabiNumbers.StatusNotSupported; }
        if (session.IsClosed) { return CabiNumbers.StatusEndOfStream; }
        if (operation == CabiNumbers.CallConsoleReadKey)
        {
            if (request[4] != CabiShellEditingProtocol.KeyBytes || request[5] != ulong.MaxValue || !CabiZeroTail(request, 6))
            { return CabiNumbers.StatusInvalidArgument; }
            Span<byte> record = stackalloc byte[CabiShellEditingProtocol.KeyBytes];
            record.Clear();
            if (!CabiWritable(request[3], record)) { return CabiNumbers.StatusInvalidAddress; }
            SchedulerThread? caller = SchedulerManager.CurrentCpuState?.CurrentThread;
            if (caller is null || caller.IsIdle || !SchedulerManager.IsRunning || !InternalCpu.InterruptsEnabled)
            { return CabiNumbers.StatusBusy; }
            KeyEvent? key = session.WaitForKey();
            if (key is null) { return CabiNumbers.StatusEndOfStream; }
            ShellEditEvent translated = LineEditor.TranslateKey(key);
            uint character = translated.Key == ShellEditKey.Character && translated.Character is >= ' ' and <= '~' ? translated.Character : 0U;
            BinaryPrimitives.WriteUInt32LittleEndian(record, CabiShellEditingProtocol.Encode(translated.Key));
            BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(4), character);
            return CopyCabiBuffer(request[3], record, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidAddress;
        }
        if (operation == CabiNumbers.CallConsoleGetCursor)
        {
            if (request[4] != CabiShellEditingProtocol.CursorBytes || !CabiZeroTail(request, 5))
            { return CabiNumbers.StatusInvalidArgument; }
            Span<byte> record = stackalloc byte[CabiShellEditingProtocol.CursorBytes];
            record.Clear();
            if (!CabiWritable(request[3], record)) { return CabiNumbers.StatusInvalidAddress; }
            int cols = session.Cols, rows = session.Rows, left = session.CursorLeft, top = session.CursorTop;
            if (cols <= 0 || rows <= 0 || (uint)left >= (uint)cols || (uint)top >= (uint)rows) { return CabiNumbers.StatusIoError; }
            BinaryPrimitives.WriteUInt32LittleEndian(record, CabiShellEditingProtocol.CursorBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(4), (uint)cols);
            BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(8), (uint)rows);
            BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(12), (uint)left);
            BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(16), (uint)top);
            BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(20), session.IsRemote ? 1U : 0U);
            return CopyCabiBuffer(request[3], record, true) ? CabiNumbers.StatusOk : CabiNumbers.StatusInvalidAddress;
        }
        if (operation == CabiNumbers.CallConsoleSetCursor)
        {
            if (!CabiZeroTail(request, 5) || request[3] >= (ulong)session.Cols || request[4] >= (ulong)session.Rows)
            { return CabiNumbers.StatusInvalidArgument; }
            session.SetCursorPosition((int)request[3], (int)request[4]);
            return CabiNumbers.StatusOk;
        }
        if (operation != CabiNumbers.CallConsoleEditControl || !CabiZeroTail(request, 4))
        { return CabiNumbers.StatusInvalidArgument; }
        switch (request[3])
        {
            case CabiShellEditingProtocol.ShowLatest: session.ShowLatestOutput(); break;
            case CabiShellEditingProtocol.PageUp: if (!session.IsRemote) { session.ScrollPageUp(); } break;
            case CabiShellEditingProtocol.PageDown: if (!session.IsRemote) { session.ScrollPageDown(); } break;
            case CabiShellEditingProtocol.MoveLeft: session.MoveCursorLeft(); break;
            case CabiShellEditingProtocol.MoveRight: session.MoveCursorRight(); break;
            case CabiShellEditingProtocol.Flush: session.Flush(); break;
            default: return CabiNumbers.StatusInvalidArgument;
        }
        return CabiNumbers.StatusOk;
    }
}
#endif
