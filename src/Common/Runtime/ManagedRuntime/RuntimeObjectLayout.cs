// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using System.Runtime.CompilerServices;

namespace Cosmospolitan.Runtime.Shared;

/// <summary>NativeAOT 64-bit object sizing and initial header publication, shared by runtime hosts.</summary>
internal static unsafe class RuntimeObjectLayout
{
    // Both current hosts use 64-bit pointers. The existing kernel zeroing and
    // free-list paths take signed 32-bit sizes; leave room for alignment.
    internal const uint MaximumBytes = 0x7ffffff8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TrySize(uint baseSize, uint componentSize, uint count, bool variable, out uint size)
    {
        size = 0;
        if (baseSize < (variable ? 12u : 8u) || baseSize > MaximumBytes ||
            count > int.MaxValue || (!variable && (count != 0 || componentSize != 0)) ||
            (variable && componentSize == 0))
        {
            return false;
        }

        // Avoid overflow before any allocation, including on the kernel's fast path.
        ulong total = (ulong)baseSize + (ulong)componentSize * count;
        if (total > MaximumBytes)
        {
            return false;
        }
        size = (uint)total;
        return true;
    }

    // The kernel collector uses bit zero of the MethodTable word as its mark bit.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static nuint CleanMethodTable(nuint value) => value & ~(nuint)1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsMarked(nuint value) => (value & 1) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static nuint Mark(nuint value) => value | 1;

    /// <summary>Initialize a zeroed, unpublished object in host-owned storage.</summary>
    /// <remarks>The caller supplies the validated compiler MethodTable pointer and keeps collection excluded until publication.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void InitializeHeader(void* storage, nuint methodTable, bool variable, int length)
    {
        *(nuint*)storage = methodTable;
        if (variable)
        {
            *(int*)((byte*)storage + sizeof(nuint)) = length;
        }
    }
}
