// BSD-3-Clause. Independent C# application; no kernel assemblies or host console.
using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Contracts.Abi;

namespace Cosmospolitan.ManagedApplication;

internal static class Application
{
    // ILC split initialization requires an ECMA-335 managed entry point.
    // CABI enters through Enter after process-local runtime initialization.
    // Reject invocation through the ordinary managed executable entry point.
    private static int Main() => 125;

    // An ordinary managed entry after the real runtime has initialized its heap,
    // modules, statics, exception dispatcher and initial thread.
    [UnmanagedCallersOnly(EntryPoint = "cosmospolitan_application_main", CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static unsafe int Enter(byte* startup, nint trap, uint architecture)
    {
        if (startup == null || trap == 0 || architecture is not (CabiNumbers.ArchitectureX64 or CabiNumbers.ArchitectureArm64))
        {
            return 125;
        }
        try
        {
            ReadOnlySpan<byte> record = new(startup, 80);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 80 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) != CabiNumbers.Major ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[6..]) != CabiNumbers.Minor)
            {
                return 125;
            }
            ulong output = BinaryPrimitives.ReadUInt64LittleEndian(record[40..]);
            if (output == 0) { return 125; }
            return Run(new CabiConsole(trap, output));
        }
        catch (Exception)
        {
            // Never unwind across the CABI entry.
            return 125;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(CabiConsole console)
    {
        ProbeValue[] values = [new(19), new(23)];
        string text = string.Concat("Independent C# application: ", values[0].Value.ToString(), " + ", values[1].Value.ToString(), "\n");
        GC.Collect();
        int sum = values[0].Value + values[1].Value;
        bool caught = false;
        try { ThrowProbeException(); }
        catch (InvalidOperationException) { caught = true; }
        GC.KeepAlive(values);
        if (sum != 42 || !caught || !console.Write(text)) { return 1; }
#if CABI_RUNTIME_PROFILE
        Console.WriteLine("System.Console through the shared CABI runtime.");
#endif
        return console.Write("Objects, arrays, collection and exception checks passed.\n") ? 42 : 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowProbeException() => throw new InvalidOperationException("Managed exception probe");

    private sealed class ProbeValue(int value)
    {
        internal int Value { get; } = value;
    }
}

internal sealed unsafe class CabiConsole(nint trap, ulong handle)
{
    internal bool Write(string text)
    {
        // The existing CABI console profile supports only ASCII. This application
        // deliberately does not invoke the host's System.Console implementation.
        foreach (char character in text)
        {
            if (character is not ('\b' or '\t' or '\n' or '\r') && (character is < ' ' or > '~')) { return false; }
        }
        byte* buffer = stackalloc byte[128];
        int offset = 0;
        while (offset < text.Length)
        {
            int count = Math.Min(128, text.Length - offset);
            for (int index = 0; index < count; index++) { buffer[index] = (byte)text[offset + index]; }
            int sent = 0;
            while (sent < count)
            {
                ulong written = 0;
                ulong remaining = (ulong)(count - sent);
                long status = ((delegate* unmanaged[Cdecl]<uint, ulong, ulong, ulong, ulong, ulong, ulong, long>)trap)(
                    CabiNumbers.CallConsoleWrite, handle, (ulong)(buffer + sent), remaining, (ulong)&written, 0, 0);
                if (status != 0 || written == 0 || written > remaining) { return false; }
                sent += (int)written;
            }
            offset += count;
        }
        return true;
    }
}
