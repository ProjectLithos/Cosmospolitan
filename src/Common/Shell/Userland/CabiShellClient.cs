// BSD-3-Clause. User-side CABI bindings; no kernel references or Linux syscalls.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Cosmos.Kernel.Contracts.Abi;

namespace Cosmospolitan.Shell;

internal interface ICabiShellTrap
{
    long Invoke(uint operation, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0, ulong a5 = 0);
}

// The address must come from the application runtime's own linked native shim.
// Never run this transport on a host OS; host tests inject a fake transport.
internal sealed unsafe class CabiNativeShellTrap(nint address) : ICabiShellTrap
{
    public long Invoke(uint operation, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0, ulong a5 = 0)
    {
        if (address == 0) { throw new InvalidOperationException("CABI trap is not linked."); }
        return ((delegate* unmanaged[Cdecl]<uint, ulong, ulong, ulong, ulong, ulong, ulong, long>)address)(operation, a0, a1, a2, a3, a4, a5);
    }
}

internal sealed class CabiShellException(long status, string operation) : IOException($"{operation}: {status}")
{
    public long Status { get; } = status;
    public string Operation { get; } = operation;
}

internal readonly record struct CabiShellHandles(ulong Input, ulong Output, ulong Error)
{
    public static CabiShellHandles ReadStartup(ReadOnlySpan<byte> record)
    {
        if (record.Length < 80 || BinaryPrimitives.ReadUInt32LittleEndian(record) != 80 ||
            BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(4)) != CabiNumbers.Major ||
            BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(6)) < CabiNumbers.Minor ||
            BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(72)) != 0)
        { throw new CabiShellException(CabiNumbers.StatusAbiMismatch, "Startup record"); }
        CabiShellHandles handles = new(BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(32)),
            BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(40)), BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(48)));
        if (handles.Input == 0 || handles.Output == 0 || handles.Error == 0)
        { throw new CabiShellException(CabiNumbers.StatusBadHandle, "Startup handles"); }
        return handles;
    }
}

internal readonly record struct CabiShellCursor(int Cols, int Rows, int Left, int Top, bool IsRemote);

internal readonly record struct CabiShellChildResult(uint Kind, int ExitCode);

internal sealed unsafe class CabiShellClient(ICabiShellTrap trap, CabiShellHandles handles)
{
    private const ulong Required = CabiNumbers.FeatureBootstrap | CabiNumbers.FeatureConsoleWrite |
        CabiNumbers.FeatureConsoleStyle | CabiNumbers.FeatureConsoleRead | CabiNumbers.FeatureProcessSpawnWait |
        CabiNumbers.FeatureConsoleEditing | CabiNumbers.FeatureManagedRuntime;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public CabiShellHandles Handles => handles;

    public void VerifyAbi(uint architecture)
    {
        Span<byte> info = stackalloc byte[40];
        info.Clear();
        fixed (byte* p = info) { Require(trap.Invoke(CabiNumbers.CallAbiQuery, (ulong)p, 40), "ABI query"); }
        if (BinaryPrimitives.ReadUInt32LittleEndian(info) != 40 ||
            BinaryPrimitives.ReadUInt16LittleEndian(info.Slice(4)) != CabiNumbers.Major ||
            BinaryPrimitives.ReadUInt16LittleEndian(info.Slice(6)) < CabiNumbers.Minor ||
            BinaryPrimitives.ReadUInt32LittleEndian(info.Slice(8)) != architecture ||
            (BinaryPrimitives.ReadUInt64LittleEndian(info.Slice(16)) & Required) != Required)
        { throw new CabiShellException(CabiNumbers.StatusAbiMismatch, "Required Shell ABI"); }
    }

    public void Write(string text, bool error = false)
    {
        // The currently implemented console profile supports ASCII only.
        // Reject the entire string before writing a partial unsupported message.
        foreach (char c in text)
        {
            if (c is not ('\b' or '\t' or '\n' or '\r') && (c < 32 || c > 126))
            { throw new CabiShellException(CabiNumbers.StatusNotSupported, "Console character"); }
        }
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        int offset = 0;
        fixed (byte* p = bytes)
        {
            while (offset < bytes.Length)
            {
                ulong done = 0;
                ulong count = (ulong)Math.Min(1024, bytes.Length - offset);
                Require(trap.Invoke(CabiNumbers.CallConsoleWrite, error ? handles.Error : handles.Output,
                    (ulong)(p + offset), count, (ulong)&done), "Console write");
                if (done == 0 || done > count) { throw new CabiShellException(CabiNumbers.StatusIoError, "Console write count"); }
                offset += (int)done;
            }
        }
    }

    public void SetStyle(uint foreground, uint background)
    {
        if (foreground > 0xffffff || background > 0xffffff) { throw new ArgumentOutOfRangeException(nameof(foreground)); }
        Span<byte> style = stackalloc byte[16];
        style.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(style, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(style.Slice(4), foreground);
        BinaryPrimitives.WriteUInt32LittleEndian(style.Slice(8), background);
        fixed (byte* p = style) { Require(trap.Invoke(CabiNumbers.CallConsoleSetStyle, handles.Output, (ulong)p, 16), "Console style"); }
    }

    // Exactly one blocking event read; no retry loop on would-block or zero bytes.
    public byte? ReadByte()
    {
        byte value = 0;
        ulong count = 0;
        long status = trap.Invoke(CabiNumbers.CallConsoleRead, handles.Input, (ulong)&value, 1, ulong.MaxValue, (ulong)&count);
        if (status == CabiNumbers.StatusEndOfStream) { return null; }
        Require(status, "Console read");
        if (count != 1) { throw new CabiShellException(CabiNumbers.StatusIoError, "Console read count"); }
        return value;
    }

    public ShellEditEvent? ReadKey()
    {
        Span<byte> result = stackalloc byte[CabiShellEditingProtocol.KeyBytes];
        result.Clear();
        long status;
        fixed (byte* p = result)
        { status = trap.Invoke(CabiNumbers.CallConsoleReadKey, handles.Input, (ulong)p, (ulong)result.Length, ulong.MaxValue); }
        if (status == CabiNumbers.StatusEndOfStream) { return null; }
        Require(status, "Console key");
        if (!CabiShellEditingProtocol.TryDecode(BinaryPrimitives.ReadUInt32LittleEndian(result),
            BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(4)), out ShellEditEvent key))
        { throw new CabiShellException(CabiNumbers.StatusIoError, "Console key record"); }
        return key;
    }

    public CabiShellCursor GetCursor()
    {
        Span<byte> result = stackalloc byte[CabiShellEditingProtocol.CursorBytes];
        result.Clear();
        fixed (byte* p = result)
        { Require(trap.Invoke(CabiNumbers.CallConsoleGetCursor, handles.Output, (ulong)p, (ulong)result.Length), "Console cursor"); }
        uint cols = BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(4));
        uint rows = BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(8));
        uint left = BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(12));
        uint top = BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(16));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(20));
        if (BinaryPrimitives.ReadUInt32LittleEndian(result) != result.Length || cols == 0 || rows == 0 ||
            cols > int.MaxValue || rows > int.MaxValue || left >= cols || top >= rows || flags > 1)
        { throw new CabiShellException(CabiNumbers.StatusIoError, "Console cursor record"); }
        return new((int)cols, (int)rows, (int)left, (int)top, flags != 0);
    }

    public void SetCursor(int left, int top)
    {
        if (left < 0 || top < 0) { throw new ArgumentOutOfRangeException(nameof(left)); }
        Require(trap.Invoke(CabiNumbers.CallConsoleSetCursor, handles.Output, (ulong)left, (ulong)top), "Console set cursor");
    }
    public void EditControl(uint action) => Require(trap.Invoke(CabiNumbers.CallConsoleEditControl, handles.Output, action), "Console edit control");

    public CabiShellChildResult Execute(string[] tokens)
    {
        byte[] packet = BuildSpawnPacket(tokens, handles);
        ulong child = 0;
        fixed (byte* p = packet)
        { Require(trap.Invoke(CabiNumbers.CallProcessSpawn, (ulong)p, (ulong)packet.Length, (ulong)&child), "Process spawn"); }
        if (child == 0) { throw new CabiShellException(CabiNumbers.StatusIoError, "Child handle"); }
        long status = CabiNumbers.StatusIoError;
        long close = CabiNumbers.StatusIoError;
        Span<byte> result = stackalloc byte[16];
        result.Clear();
        try
        {
            fixed (byte* p = result)
            { status = trap.Invoke(CabiNumbers.CallProcessWait, child, ulong.MaxValue, (ulong)p, 16); }
        }
        finally
        {
            close = trap.Invoke(CabiNumbers.CallHandleClose, child);
        }
        Require(status, "Process wait");
        Require(close, "Handle close");
        uint kind = BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(4));
        if (BinaryPrimitives.ReadUInt32LittleEndian(result) != 16 || kind is < 1 or > 3 ||
            BinaryPrimitives.ReadUInt32LittleEndian(result.Slice(12)) != 0)
        { throw new CabiShellException(CabiNumbers.StatusIoError, "Wait result"); }
        return new(kind, BinaryPrimitives.ReadInt32LittleEndian(result.Slice(8)));
    }

    internal static byte[] BuildSpawnPacket(string[] tokens, CabiShellHandles handles)
    {
        if (tokens.Length is < 1 or > 32 || tokens[0].Length is < 1 or > 64)
        { throw new CabiShellException(CabiNumbers.StatusInvalidArgument, "Command arguments"); }
        foreach (char c in tokens[0])
        {
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-'))
            { throw new CabiShellException(CabiNumbers.StatusInvalidArgument, "Command name"); }
        }
        int size = 40;
        foreach (string token in tokens)
        {
            if (token.Contains('\0')) { throw new CabiShellException(CabiNumbers.StatusInvalidArgument, "Embedded NUL"); }
            int bytes;
            try { bytes = Utf8.GetByteCount(token); }
            catch (EncoderFallbackException) { throw new CabiShellException(CabiNumbers.StatusInvalidArgument, "Argument UTF-8"); }
            if (bytes >= 4096 - size) { throw new CabiShellException(CabiNumbers.StatusResourceLimit, "Spawn packet"); }
            size += bytes + 1;
        }
        byte[] packet = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)tokens.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(16), handles.Input);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(24), handles.Output);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(32), handles.Error);
        int offset = 40;
        foreach (string token in tokens) { offset += Utf8.GetBytes(token.AsSpan(), packet.AsSpan(offset)) + 1; }
        return packet;
    }

    public void Exit(int code)
    {
        Require(trap.Invoke(CabiNumbers.CallProcessExit, unchecked((ulong)(long)code)), "Process exit");
        throw new CabiShellException(CabiNumbers.StatusIoError, "ProcessExit returned");
    }

    private static void Require(long status, string operation)
    {
        if (status != CabiNumbers.StatusOk) { throw new CabiShellException(status, operation); }
    }
}
