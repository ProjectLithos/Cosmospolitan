// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;

namespace Cosmospolitan.Runtime.Shared;

[Flags]
internal enum RuntimeImageAccess : byte
{
    Read = 1,
    Write = 2,
    Execute = 4
}

/// <summary>One actually mapped, caller-described half-open range of an application image.</summary>
internal readonly struct RuntimeImageRange
{
    public readonly nuint Start;
    public readonly nuint Bytes;
    public readonly RuntimeImageAccess Access;

    internal RuntimeImageRange(nuint start, nuint bytes, RuntimeImageAccess access)
    {
        Start = start;
        Bytes = bytes;
        Access = access;
    }
}

/// <summary>
/// Bounded view of trusted, immutable loader-provided mappings; this does not map pages or
/// verify hardware permissions. Writable-executable and overlapping ranges are refused.
/// </summary>
internal readonly unsafe struct RuntimeImageMap
{
    private readonly RuntimeImageRange* _ranges;
    private readonly int _count;

    private RuntimeImageMap(RuntimeImageRange* ranges, int count)
    {
        _ranges = ranges;
        _count = count;
    }

    internal bool IsInitialized => _ranges != null;

    internal static bool TryCreate(RuntimeImageRange* ranges, int count, out RuntimeImageMap map)
    {
        map = default;
        if (sizeof(nuint) != 8 || ranges == null || ((nuint)ranges & 7) != 0 || count <= 0 ||
            !RuntimeAddressRange.TryElementBytes(count, (uint)sizeof(RuntimeImageRange), out nuint tableBytes) ||
            !RuntimeAddressRange.IsValid((nuint)ranges, tableBytes))
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            RuntimeImageRange current = ranges[i];
            const RuntimeImageAccess known = RuntimeImageAccess.Read | RuntimeImageAccess.Write | RuntimeImageAccess.Execute;
            if (!RuntimeAddressRange.IsValid(current.Start, current.Bytes) ||
                (current.Access & RuntimeImageAccess.Read) == 0 || (current.Access & ~known) != 0 ||
                (current.Access & (RuntimeImageAccess.Write | RuntimeImageAccess.Execute)) ==
                    (RuntimeImageAccess.Write | RuntimeImageAccess.Execute) ||
                RuntimeAddressRange.Overlaps(current.Start, current.Bytes, (nuint)ranges, tableBytes))
            {
                return false;
            }
            for (int j = 0; j < i; j++)
            {
                if (RuntimeAddressRange.Overlaps(current.Start, current.Bytes, ranges[j].Start, ranges[j].Bytes))
                {
                    return false;
                }
            }
        }

        map = new RuntimeImageMap(ranges, count);
        return true;
    }

    /// <summary>Entire nonempty range must be contained in one declared mapping.</summary>
    internal bool Contains(nuint address, nuint bytes, RuntimeImageAccess required)
    {
        if (!RuntimeAddressRange.IsValid(address, bytes) || required == 0)
        {
            return false;
        }
        for (int i = 0; i < _count; i++)
        {
            RuntimeImageRange range = _ranges[i];
            if ((range.Access & required) == required && address >= range.Start &&
                bytes <= range.Bytes && address - range.Start <= range.Bytes - bytes)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>True for any mapping or the immutable range-descriptor storage itself.</summary>
    internal bool OverlapsStorage(nuint address, nuint bytes)
    {
        if (!RuntimeAddressRange.IsValid(address, bytes))
        {
            return true;
        }
        if (_ranges != null &&
            RuntimeAddressRange.Overlaps(address, bytes, (nuint)_ranges, (nuint)_count * (nuint)sizeof(RuntimeImageRange)))
        {
            return true;
        }
        for (int i = 0; i < _count; i++)
        {
            if (RuntimeAddressRange.Overlaps(address, bytes, _ranges[i].Start, _ranges[i].Bytes))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>Overflow-safe geometry helpers for caller-owned native storage.</summary>
internal static class RuntimeAddressRange
{
    internal static bool IsValid(nuint address, nuint bytes) =>
        address != 0 && bytes != 0 && address <= nuint.MaxValue - bytes;

    internal static bool Overlaps(nuint a, nuint aBytes, nuint b, nuint bBytes) =>
        IsValid(a, aBytes) && IsValid(b, bBytes) && a < b + bBytes && b < a + aBytes;

    internal static bool TryElementBytes(int count, uint elementBytes, out nuint bytes)
    {
        bytes = 0;
        if (count < 0 || elementBytes == 0 || (ulong)count * elementBytes > RuntimeObjectLayout.MaximumBytes)
        {
            return false;
        }
        bytes = (nuint)count * elementBytes;
        return true;
    }
}
