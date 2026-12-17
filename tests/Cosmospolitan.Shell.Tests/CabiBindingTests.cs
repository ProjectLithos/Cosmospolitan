// BSD-3-Clause. Exercise the real managed bindings against a deterministic wire provider.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Cosmospolitan.Shell;
using Cosmos.Kernel.Contracts.Abi;

namespace Cosmospolitan.Shell.Tests;

internal static unsafe class CabiBindingTests
{
    private static void Check(bool condition, string label)
    {
        if (!condition) { throw new InvalidOperationException(label); }
    }
    private static void ExpectStatus(long status, Action action)
    {
        try { action(); }
        catch (CabiShellException ex) when (ex.Status == status) { return; }
        throw new InvalidOperationException("Expected CABI status " + status);
    }
    public static void Run()
    {
        byte[] startup = new byte[80];
        BinaryPrimitives.WriteUInt32LittleEndian(startup, 80);
        BinaryPrimitives.WriteUInt16LittleEndian(startup.AsSpan(4), CabiNumbers.Major);
        BinaryPrimitives.WriteUInt64LittleEndian(startup.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(startup.AsSpan(40), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(startup.AsSpan(48), 1);
        CabiShellHandles handles = CabiShellHandles.ReadStartup(startup);
        Check(handles == new CabiShellHandles(2, 1, 1), "startup handles");
        ExpectStatus(CabiNumbers.StatusAbiMismatch, () => CabiShellHandles.ReadStartup(new byte[79]));
        byte[] packet = CabiShellClient.BuildSpawnPacket(new[] { "cabichild" }, handles);
        Check(packet.Length == 50 && packet.AsSpan(40).SequenceEqual("cabichild\0"u8), "spawn golden bytes");
        Check(BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(16)) == 2, "stdin inheritance request");
        ExpectStatus(CabiNumbers.StatusInvalidArgument, () => CabiShellClient.BuildSpawnPacket(new[] { "../x" }, handles));
        ExpectStatus(CabiNumbers.StatusResourceLimit, () => CabiShellClient.BuildSpawnPacket(new[] { "x", new string('a', 4096) }, handles));
        ExpectStatus(CabiNumbers.StatusInvalidArgument, () => CabiShellClient.BuildSpawnPacket(new[] { "x", "a\0b" }, handles));
        for (int i = 0; i < 16; i++)
        {
            ConsoleColor color = (ConsoleColor)i;
            Check(CabiShellEditingProtocol.TryColor(CabiShellEditingProtocol.ToRgb(color), out ConsoleColor decoded) && decoded == color, "palette round trip");
        }
        foreach (ShellEditKey key in Enum.GetValues<ShellEditKey>())
        {
            Check(CabiShellEditingProtocol.TryDecode(CabiShellEditingProtocol.Encode(key), 0, out ShellEditEvent decoded) && decoded.Key == key, "semantic key round trip");
        }
        Check(!CabiShellEditingProtocol.TryDecode(12, 0, out _) && !CabiShellEditingProtocol.TryDecode(1, 65, out _), "malformed key records rejected");
        FakeTrap trap = new();
        CabiShellClient client = new(trap, handles);
        trap.Editing = false;
        ExpectStatus(CabiNumbers.StatusAbiMismatch, () => client.VerifyAbi(CabiNumbers.ArchitectureX64));
        trap.Editing = true;
        CabiShellHost host = new(client, CabiNumbers.ArchitectureX64);
        host.Add(new CabiShellCommand("exit", "exit", "End session", "General", 0, 0, Array.Empty<string>(),
            (state, _) => state.ExitRequested = true));
        ShellSessionState session = new();
        trap.Type("cabichilx"); trap.Key(ShellEditKey.Backspace); trap.Type("d"); trap.Key(ShellEditKey.Enter);
        Check(host.RunOnce(session) && host.LastExitCode == 42, "shared editor and dispatcher executed external child");
        Check(trap.Spawns == 1 && trap.Waits == 1 && trap.Closes == 1, "spawn wait close ownership");
        trap.Key(ShellEditKey.Up); trap.Key(ShellEditKey.Enter);
        Check(host.RunOnce(session) && trap.Spawns == 2, "shared history recall through structured wire key");
        trap.Type("exxit"); trap.Key(ShellEditKey.Home); trap.Key(ShellEditKey.Right); trap.Key(ShellEditKey.Delete); trap.Key(ShellEditKey.Enter);
        Check(!host.RunOnce(session) && session.ExitRequested, "shared forward deletion and exit");
        trap.WaitStatus = CabiNumbers.StatusNotFound;
        ExpectStatus(CabiNumbers.StatusNotFound, () => client.Execute(new[] { "cabichild" }));
        Check(trap.Closes == 3, "wait failure still closes handle");
        trap.WaitStatus = 0;
        trap.MalformedWait = true;
        ExpectStatus(CabiNumbers.StatusIoError, () => client.Execute(new[] { "cabichild" }));
        Check(trap.Closes == 4, "malformed wait still closes handle");
        trap.ZeroWrite = true;
        ExpectStatus(CabiNumbers.StatusIoError, () => client.Write("x"));
        trap.ZeroWrite = false;
        ExpectStatus(CabiNumbers.StatusNotSupported, () => client.Write("\u00e9"));
        Check(client.ReadKey() is null, "EOF does not spin");
        FakeTrap applicationTrap = new();
        applicationTrap.Type("help"); applicationTrap.Key(ShellEditKey.Enter);
        applicationTrap.Type("cabichild"); applicationTrap.Key(ShellEditKey.Enter);
        applicationTrap.Type("history"); applicationTrap.Key(ShellEditKey.Enter);
        applicationTrap.Type("exit"); applicationTrap.Key(ShellEditKey.Enter);
        Check(CabiShellApplication.Run(startup, applicationTrap, CabiNumbers.ArchitectureX64) == 42,
            "managed application entry returns last child status");
        Check(applicationTrap.Spawns == 1 && applicationTrap.Waits == 1 && applicationTrap.Closes == 1,
            "local session commands do not spawn processes");
        Check(applicationTrap.Transcript.ToString().Contains("List available session commands", StringComparison.Ordinal), "entry help");
        ExpectStatus(CabiNumbers.StatusAbiMismatch, () => CabiShellApplication.Run(startup, new FakeTrap { Editing = false }, CabiNumbers.ArchitectureX64));
        Console.WriteLine("PASS: CABI startup, palette, structured input, shared dispatch/editor, spawn/wait/close, invalid replies and EOF");
    }
    private sealed class FakeTrap : ICabiShellTrap
    {
        private readonly Queue<ShellEditEvent> _keys = new();
        private int _left, _top;
        public System.Text.StringBuilder Transcript { get; } = new();
        public bool Editing { get; set; } = true;
        public int Spawns { get; private set; }
        public int Waits { get; private set; }
        public int Closes { get; private set; }
        public long WaitStatus { get; set; }
        public bool MalformedWait { get; set; }
        public bool ZeroWrite { get; set; }
        public void Type(string text) { foreach (char c in text) { _keys.Enqueue(new ShellEditEvent(ShellEditKey.Character, c)); } }
        public void Key(ShellEditKey key) => _keys.Enqueue(new ShellEditEvent(key));
        public long Invoke(uint operation, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0, ulong a5 = 0)
        {
            Check(a5 == 0, "reserved tail");
            switch (operation)
            {
                case CabiNumbers.CallAbiQuery:
                    Check(a1 == 40, "query capacity");
                    Span<byte> info = new((void*)a0, 40);
                    info.Clear();
                    BinaryPrimitives.WriteUInt32LittleEndian(info, 40);
                    BinaryPrimitives.WriteUInt16LittleEndian(info.Slice(4), CabiNumbers.Major);
                    BinaryPrimitives.WriteUInt32LittleEndian(info.Slice(8), CabiNumbers.ArchitectureX64);
                    BinaryPrimitives.WriteUInt64LittleEndian(info.Slice(16), 0x30fUL | (Editing ? CabiNumbers.FeatureConsoleEditing : 0));
                    return 0;
                case CabiNumbers.CallConsoleWrite:
                    Check(a0 == 1 && a2 is > 0 and <= 1024, "write request");
                    int count = ZeroWrite ? 0 : Math.Min(7, (int)a2);
                    foreach (byte c in new ReadOnlySpan<byte>((void*)a1, count))
                    {
                        Transcript.Append((char)c);
                        if (c == 10) { _left = 0; _top = Math.Min(24, _top + 1); }
                        else { _left++; if (_left == 80) { _left = 0; _top = Math.Min(24, _top + 1); } }
                    }
                    *(ulong*)a3 = (ulong)count;
                    return 0;
                case CabiNumbers.CallConsoleSetStyle:
                    Check(a0 == 1 && a2 == 16 && *(uint*)a1 == 16, "style packet");
                    return 0;
                case CabiNumbers.CallConsoleReadKey:
                    Check(a0 == 2 && a2 == 8 && a3 == ulong.MaxValue, "blocking key read");
                    if (!_keys.TryDequeue(out ShellEditEvent key)) { return CabiNumbers.StatusEndOfStream; }
                    *(uint*)a1 = CabiShellEditingProtocol.Encode(key.Key);
                    *((uint*)a1 + 1) = key.Character;
                    return 0;
                case CabiNumbers.CallConsoleGetCursor:
                    Check(a0 == 1 && a2 == 24, "cursor packet");
                    uint* cursor = (uint*)a1;
                    cursor[0] = 24; cursor[1] = 80; cursor[2] = 25; cursor[3] = (uint)_left; cursor[4] = (uint)_top; cursor[5] = 0;
                    return 0;
                case CabiNumbers.CallConsoleSetCursor:
                    Check(a0 == 1 && a1 < 80 && a2 < 25, "cursor bounds");
                    _left = (int)a1; _top = (int)a2; return 0;
                case CabiNumbers.CallConsoleEditControl:
                    Check(a0 == 1 && a1 <= 5, "edit control");
                    if (a1 == CabiShellEditingProtocol.MoveLeft) { _left = Math.Max(0, _left - 1); }
                    if (a1 == CabiShellEditingProtocol.MoveRight) { _left = Math.Min(79, _left + 1); }
                    return 0;
                case CabiNumbers.CallProcessSpawn:
                    Check(a1 == 50 && new ReadOnlySpan<byte>((void*)(a0 + 40), 10).SequenceEqual("cabichild\0"u8), "external command packet");
                    Spawns++; *(ulong*)a2 = 3; return 0;
                case CabiNumbers.CallProcessWait:
                    Check(a0 == 3 && a1 == ulong.MaxValue && a3 == 16, "wait request");
                    Waits++;
                    if (WaitStatus != 0) { return WaitStatus; }
                    uint* result = (uint*)a2;
                    result[0] = MalformedWait ? 0U : 16U; result[1] = 1; result[2] = 42; result[3] = 0;
                    return 0;
                case CabiNumbers.CallHandleClose:
                    Check(a0 == 3, "child handle close"); Closes++; return 0;
                default: return CabiNumbers.StatusNotSupported;
            }
        }
    }
}
