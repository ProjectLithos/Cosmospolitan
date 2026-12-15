using System;

namespace Cosmos.Kernel.Contracts.Memory;

/// <summary>
/// Exclusive physical-frame reservation record. Owner identity must be assigned
/// by the trusted process manager and must never be taken from an IPC payload.
/// </summary>
public readonly struct PhysicalFrameReservation
{
    public ulong OwnerId { get; }
    public ulong PhysicalStart { get; }
    public ulong Length { get; }

    public PhysicalFrameReservation(ulong ownerId, ulong physicalStart, ulong length)
    {
        OwnerId = ownerId;
        PhysicalStart = physicalStart;
        Length = length;
    }
}

/// <summary>
/// A growable ownership ledger for frame
/// ranges. Prevents two owners claiming overlapping physical memory within
/// one shared ledger. Does NOT allocate/zero frames, protect RAM, pin pages,
/// track DMA, or install PTEs. The real allocator must synchronise operations,
/// exclude reserved/firmware/device frames and own the ledger globally.
/// </summary>
public sealed class PhysicalFrameOwnershipTable
{
    private PhysicalFrameReservation[] _reservations;
    private int _count;
    public int Count => _count;
    public int Capacity => _reservations.Length;

    public PhysicalFrameOwnershipTable(int capacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }
        _reservations = new PhysicalFrameReservation[capacity];
    }

    public bool TryReserve(ulong ownerId, ulong physicalStart, ulong length,
        byte physicalAddressBits)
    {
        if (ownerId == 0 || length == 0 ||
            (physicalStart & (X64UserMemoryValidation.PageSize - 1UL)) != 0 ||
            (length & (X64UserMemoryValidation.PageSize - 1UL)) != 0 ||
            physicalAddressBits < 12 || physicalAddressBits > 52 ||
            length - 1UL > ulong.MaxValue - physicalStart)
        {
            return false;
        }
        ulong end = physicalStart + length;
        if (((end - 1UL) >> physicalAddressBits) != 0)
        {
            return false;
        }
        for (int i = 0; i < _count; i++)
        {
            PhysicalFrameReservation old = _reservations[i];
            if (physicalStart < old.PhysicalStart + old.Length &&
                old.PhysicalStart < end)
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

            Array.Resize(ref _reservations, next);
        }

        _reservations[_count++] = new PhysicalFrameReservation(ownerId, physicalStart, length);
        return true;
    }

    /// <summary>
    /// Releases only a complete, matching ownership claim. This is NOT a
    /// substitute for unmapping every alias, TLB shootdown or scrubbing RAM.
    /// </summary>
    public bool TryRelease(ulong ownerId, ulong physicalStart, ulong length)
    {
        for (int i = 0; i < _count; i++)
        {
            PhysicalFrameReservation value = _reservations[i];
            if (value.OwnerId != ownerId || value.PhysicalStart != physicalStart ||
                value.Length != length)
            {
                continue;
            }
            for (int j = i; j + 1 < _count; j++)
            {
                _reservations[j] = _reservations[j + 1];
            }
            _reservations[--_count] = default;
            return true;
        }
        return false;
    }

    public bool IsOwnedBy(ulong ownerId, ulong physicalStart, ulong length)
    {
        if (ownerId == 0 || length == 0 || length - 1UL > ulong.MaxValue - physicalStart)
        {
            return false;
        }
        ulong end = physicalStart + length;
        for (int i = 0; i < _count; i++)
        {
            PhysicalFrameReservation value = _reservations[i];
            if (value.OwnerId == ownerId && physicalStart >= value.PhysicalStart &&
                end <= value.PhysicalStart + value.Length)
            {
                return true;
            }
        }
        return false;
    }
}
