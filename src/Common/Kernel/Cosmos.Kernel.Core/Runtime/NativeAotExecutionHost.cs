// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.Core.Runtime;

/// <summary>
/// Kernel services for NativeAOT allocation exports, boxing and exception diagnostics.
/// The application host must implement the same semantics using process-owned memory.
/// </summary>
internal static unsafe class NativeAotExecutionHost
{
    internal static ulong TotalAvailableMemoryBytes => PageAllocator.RamSize;

    // Same pre-GC allocation path, including null on failure; header initialization
    // and checked object sizing stay in the shared Memory implementation.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void* AllocateBootstrapMemory(uint size) => MemoryOp.Alloc(size);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FillMemory(byte* destination, byte value, int count)
        => MemoryOp.MemSet(destination, value, count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CopyMemory(byte* destination, byte* source, int count)
        => MemoryOp.MemCopy(destination, source, count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void MoveMemory(byte* destination, byte* source, int count)
        => MemoryOp.MemMove(destination, source, count);

    internal static void WriteString(string value) => Serial.WriteString(value);
    internal static void WriteNumber(nuint value) => Serial.WriteNumber((ulong)value);
    internal static void WriteHex(nuint value) => Serial.WriteHex((ulong)value);
}
