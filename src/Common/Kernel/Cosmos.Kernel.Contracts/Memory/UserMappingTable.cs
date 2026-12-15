using System;

namespace Cosmos.Kernel.Contracts.Memory;

/// <summary>Read-only mapping descriptor; contains no reference to mapped data.</summary>
public readonly struct UserMapping
{
    public ulong Start { get; }
    public ulong Length { get; }
    public ulong PhysicalStart { get; }
    public UserMappingPermissions Permissions { get; }

    public UserMapping(ulong start, ulong length, ulong physicalStart, UserMappingPermissions permissions)
    {
        Start = start;
        Length = length;
        PhysicalStart = physicalStart;
        Permissions = permissions;
    }
}

/// <summary>
/// Growable per-address-space mapping manifest. Rejects overlaps,
/// cross-process physical aliases within THIS manifest and partial unmaps.
/// It does NOT allocate or install page tables, protect memory, own frames,
/// synchronize concurrent writers, or detect aliases in other processes.
/// Kernel integrations must serialize edits, track physical-frame ownership
/// globally, and update hardware tables transactionally before activation.
/// </summary>
public sealed class UserMappingTable
{
    private UserMapping[] _mappings;
    private int _count;
    public int Count => _count;
    public int Capacity => _mappings.Length;

    public UserMappingTable(int capacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }
        _mappings = new UserMapping[capacity];
    }

    public bool TryGet(int index, out UserMapping mapping)
    {
        mapping = default;
        if (index < 0 || index >= _count) { return false; }
        mapping = _mappings[index];
        return true;
    }

    public bool TryAdd(ulong start, ulong length, ulong physicalStart,
        UserMappingPermissions permissions, byte physicalAddressBits, bool nxSupported)
    {
        if (!X64UserMemoryValidation.TryValidateMapping(start, length, permissions, out ulong end) ||
            !X64PageTableEntry.TryUserLeaf(physicalStart, physicalAddressBits, permissions,
                nxSupported, out _) || length - 1UL > ulong.MaxValue - physicalStart)
        {
            return false;
        }
        ulong physicalEnd = physicalStart + length;
        if (physicalAddressBits < 12 || physicalAddressBits > 52 ||
            (physicalEnd - 1UL) >> physicalAddressBits != 0)
        {
            return false;
        }
        for (int i = 0; i < _count; i++)
        {
            UserMapping existing = _mappings[i];
            if (Overlaps(start, end, existing.Start, existing.Start + existing.Length) ||
                Overlaps(physicalStart, physicalEnd, existing.PhysicalStart,
                    existing.PhysicalStart + existing.Length))
            {
                return false;
            }
        }
        // Capacity is a starting allocation. Grow only for valid additions.
        // Callers must serialize writers and allow allocation on this path.
        if (_count == Capacity)
        {
            int next = (int)Math.Min((long)Array.MaxLength, Capacity + Math.Max(1L, Capacity / 2L));
            if (next <= Capacity)
            {
                return false;
            }

            Array.Resize(ref _mappings, next);
        }

        // Sorted for deterministic enumeration and contiguous buffer checks.
        int insert = _count;
        while (insert > 0 && _mappings[insert - 1].Start > start)
        {
            _mappings[insert] = _mappings[insert - 1];
            insert--;
        }
        _mappings[insert] = new UserMapping(start, length, physicalStart, permissions);
        _count++;
        return true;
    }

    /// <summary>Remove one exact mapping; pages remain allocated until independently freed.</summary>
    public bool TryRemoveExact(ulong start, ulong length)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_mappings[i].Start != start || _mappings[i].Length != length) { continue; }
            for (int j = i; j + 1 < _count; j++) { _mappings[j] = _mappings[j + 1]; }
            _mappings[--_count] = default;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Check every byte of a requested buffer belongs to continuously mapped
    /// pages of this manifest with the requested permissions. The caller still
    /// must pin pages and use a safe copy-from-user fault recovery mechanism.
    /// </summary>
    public bool Covers(ulong address, ulong length, UserMappingPermissions required)
    {
        if (!X64UserMemoryValidation.TryValidateBuffer(address, length, out ulong end) ||
            (required & ~(UserMappingPermissions.Read | UserMappingPermissions.Write |
                UserMappingPermissions.Execute | UserMappingPermissions.User)) != 0 ||
            (required & UserMappingPermissions.User) == 0)
        {
            return false;
        }
        ulong cursor = address;
        for (int i = 0; i < _count; i++)
        {
            UserMapping mapping = _mappings[i];
            if (mapping.Start > cursor) { return false; }
            ulong mappingEnd = mapping.Start + mapping.Length;
            if (mappingEnd <= cursor) { continue; }
            if ((mapping.Permissions & required) != required) { return false; }
            cursor = mappingEnd < end ? mappingEnd : end;
            if (cursor == end) { return true; }
        }
        return false;
    }

    private static bool Overlaps(ulong aStart, ulong aEnd, ulong bStart, ulong bEnd)
        => aStart < bEnd && bStart < aEnd;
}
