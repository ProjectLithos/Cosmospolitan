// BSD-3-Clause. Process-local execution binding for the source-shared engine.
using System.Runtime.InteropServices;
using System.Diagnostics.CodeAnalysis;

namespace Cosmos.Kernel.Core.Runtime;

internal static unsafe partial class NativeAotExecutionHost
{
    internal static ulong TotalAvailableMemoryBytes => Capacity();
    internal static void* AllocateBootstrapMemory(uint size) => BootstrapAllocate(size);
    internal static void FillMemory(byte* destination, byte value, int count) => Fill(destination, value, count);
    internal static void CopyMemory(byte* destination, byte* source, int count) => Move(destination, source, count);
    internal static void MoveMemory(byte* destination, byte* source, int count) => Move(destination, source, count);

    // Runtime diagnostics must never allocate another managed object. Convert in
    // fixed-size stack buffers and use the already negotiated error stream.
    internal static void WriteString(string value)
    {
        byte* buffer = stackalloc byte[128];
        int offset = 0;
        while (offset < value.Length)
        {
            int count = System.Math.Min(128, value.Length - offset);
            for (int index = 0; index < count; index++)
            {
                char character = value[offset + index];
                buffer[index] = character is '\b' or '\t' or '\n' or '\r' || character is >= ' ' and <= '~'
                    ? (byte)character : (byte)'?';
            }
            if (Write(buffer, (uint)count, 1) != 0) { return; }
            offset += count;
        }
    }

    [DoesNotReturn]
    internal static void FailFast(string message)
    {
        WriteString("[CABI runtime] ");
        WriteString(message);
        WriteString("\n");
        Abort(1512); // CABI_APP_EXIT_FATAL in runtime_contract.h
        // The native abort issues PROCESS_EXIT then traps if the kernel returns.
        while (true) { }
    }

    internal static void WriteSigned(int value)
    {
        if (value < 0) { WriteString("-"); WriteNumber((nuint)(-(long)value)); }
        else { WriteNumber((nuint)value); }
    }

    internal static bool TryWriteConsole(string? value, bool newline)
    {
        if (value is not null)
        {
            foreach (char character in value)
            {
                if (character is not ('\b' or '\t' or '\n' or '\r') && (character is < ' ' or > '~')) { return false; }
            }
            byte* bytes = stackalloc byte[128];
            int offset = 0;
            while (offset < value.Length)
            {
                int count = System.Math.Min(128, value.Length - offset);
                for (int index = 0; index < count; index++) { bytes[index] = (byte)value[offset + index]; }
                if (Write(bytes, (uint)count, 0) != 0) { return false; }
                offset += count;
            }
        }
        byte lineFeed = (byte)'\n';
        return !newline || Write(&lineFeed, 1, 0) == 0;
    }

    [DoesNotReturn]
    [LibraryImport("*", EntryPoint = "cabi_runtime_abort")]
    [SuppressGCTransition]
    private static partial void Abort(int code);

    internal static void WriteNumber(nuint value) => WriteUnsigned(value, 10);
    internal static void WriteHex(nuint value) => WriteUnsigned(value, 16);

    private static void WriteUnsigned(nuint value, uint radix)
    {
        byte* buffer = stackalloc byte[32];
        int position = 32;
        do
        {
            uint digit = (uint)(value % radix);
            buffer[--position] = (byte)(digit < 10 ? '0' + digit : 'A' + digit - 10);
            value /= radix;
        } while (value != 0);
        _ = Write(buffer + position, (uint)(32 - position), 1);
    }

    [LibraryImport("*", EntryPoint = "cabi_runtime_capacity")]
    [SuppressGCTransition]
    private static partial ulong Capacity();
    [LibraryImport("*", EntryPoint = "cabi_runtime_bootstrap_alloc")]
    [SuppressGCTransition]
    private static partial void* BootstrapAllocate(uint bytes);
    [LibraryImport("*", EntryPoint = "cabi_runtime_fill")]
    [SuppressGCTransition]
    private static partial void Fill(void* destination, byte value, int count);
    [LibraryImport("*", EntryPoint = "cabi_runtime_move")]
    [SuppressGCTransition]
    private static partial void Move(void* destination, void* source, int count);
    [LibraryImport("*", EntryPoint = "cabi_runtime_write")]
    [SuppressGCTransition]
    private static partial long Write(byte* bytes, uint count, uint error);
}
