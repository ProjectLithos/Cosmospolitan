// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;

namespace Cosmospolitan.Runtime.Shared;

/// <summary>Single-threaded, allocation-free bootstrap storage for runtime initialization.</summary>
/// <remarks>Not a GC heap. Objects cannot be published to a collector or survive arena teardown.
/// The eventual managed runtime must supply its actual MethodTable metadata and GC allocation host.
/// The owner supplies disjoint, writable, application-local memory and must not copy this mutable arena.</remarks>
internal unsafe struct BootstrapObjectArena
{
    private byte* _base;
    private uint _capacity;
    private uint _used;

    internal readonly uint Used => _used;
    internal readonly uint Available => _capacity - _used;

    internal bool TryInitialize(void* memory, uint bytes)
    {
        if (_base != null || memory == null || sizeof(nuint) != 8 || ((nuint)memory & 15) != 0 ||
            bytes < 16 || (bytes & 15) != 0 || bytes > RuntimeObjectLayout.MaximumBytes ||
            (nuint)memory > nuint.MaxValue - bytes)
        {
            return false;
        }
        _base = (byte*)memory;
        _capacity = bytes;
        _used = 0;
        Clear(_base, bytes);
        return true;
    }

    /// <summary>Allocate disjoint zeroed storage using the existing NativeAOT object header convention.</summary>
    internal bool TryAllocate(nuint methodTable, uint baseSize, uint componentSize, uint count,
        bool variable, out nint result)
    {
        result = 0;
        if (_base == null || methodTable == 0 || (methodTable & 7) != 0 ||
            !RuntimeObjectLayout.TrySize(baseSize, componentSize, count, variable, out uint size))
        {
            return false;
        }
        uint aligned = (size + 15u) & ~15u;
        if (aligned > Available)
        {
            return false;
        }
        byte* storage = _base + _used;
        Clear(storage, aligned);
        RuntimeObjectLayout.InitializeHeader(storage, methodTable, variable, (int)count);
        _used += aligned;
        result = (nint)storage;
        return true;
    }

    /// <summary>Only after all bootstrap users have stopped; invalidates every returned pointer.</summary>
    internal void Release()
    {
        if (_base != null)
        {
            Clear(_base, _capacity);
        }
        _base = null;
        _capacity = 0;
        _used = 0;
    }

    private static void Clear(byte* address, uint bytes)
    {
        // No library calls, object allocation, or privileged instructions.
        for (uint i = 0; i < bytes; i++)
        {
            address[i] = 0;
        }
    }
}
