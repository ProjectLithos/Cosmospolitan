// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

internal enum RuntimeHandleKind : byte
{
    Free,
    Strong,
    Pinned,
    Weak,
    Dependent
}

/// <summary>Stable slot storage for one application-owned, explicitly synchronized handle table.</summary>
internal struct RuntimeHandleSlot
{
    public uint Generation;
    public RuntimeHandleKind Kind;
    public nint Primary;
    public nint Secondary;
}

/// <summary>
/// A bounded, allocation-free handle table. Tokens include generations so released slots cannot
/// be accessed through stale tokens. The owner supplies writable, disjoint unmanaged storage,
/// excludes concurrent access and must not copy this mutable table. This is not the Rhp handle ABI.
/// </summary>
internal unsafe struct RuntimeHandleTable
{
    private RuntimeHandleSlot* _slots;
    private int _capacity;

    internal readonly int Capacity => _capacity;

    internal bool TryInitialize(RuntimeHandleSlot* slots, int capacity)
    {
        if (_slots != null || slots == null || capacity <= 0 || ((nuint)slots & 7) != 0 ||
            (ulong)capacity * (uint)sizeof(RuntimeHandleSlot) > RuntimeObjectLayout.MaximumBytes ||
            (nuint)slots > nuint.MaxValue - (nuint)capacity * (nuint)sizeof(RuntimeHandleSlot))
        {
            return false;
        }
        _slots = slots;
        _capacity = capacity;
        for (int i = 0; i < capacity; i++)
        {
            _slots[i] = default;
        }
        return true;
    }

    internal bool TryAllocate(RuntimeHandleKind kind, nint primary, nint secondary, out ulong token)
    {
        token = 0;
        if (!ValidKind(kind) || (kind != RuntimeHandleKind.Dependent && secondary != 0) ||
            (primary == 0 && secondary != 0))
        {
            return false;
        }
        for (int i = 0; i < _capacity; i++)
        {
            RuntimeHandleSlot* slot = _slots + i;
            if (slot->Kind == RuntimeHandleKind.Free && slot->Generation != uint.MaxValue)
            {
                slot->Generation++;
                slot->Primary = primary;
                slot->Secondary = secondary;
                slot->Kind = kind;
                token = ((ulong)slot->Generation << 32) | (uint)(i + 1);
                return true;
            }
        }
        return false;
    }

    internal readonly bool TryGet(ulong token, out nint primary, out nint secondary)
    {
        RuntimeHandleSlot* slot = Resolve(token);
        if (slot == null)
        {
            primary = 0;
            secondary = 0;
            return false;
        }
        primary = slot->Primary;
        secondary = slot->Secondary;
        return true;
    }

    internal bool TrySet(ulong token, nint primary, nint secondary)
    {
        RuntimeHandleSlot* slot = Resolve(token);
        if (slot == null || (slot->Kind != RuntimeHandleKind.Dependent && secondary != 0) ||
            (primary == 0 && secondary != 0))
        {
            return false;
        }
        slot->Primary = primary;
        slot->Secondary = secondary;
        return true;
    }

    internal bool TryFree(ulong token)
    {
        RuntimeHandleSlot* slot = Resolve(token);
        if (slot == null)
        {
            return false;
        }
        slot->Primary = 0;
        slot->Secondary = 0;
        slot->Kind = RuntimeHandleKind.Free;
        return true;
    }

    internal readonly bool OverlapsStorage(nuint address, nuint bytes) =>
        _slots != null && RuntimeAddressRange.Overlaps(address, bytes, (nuint)_slots,
            (nuint)_capacity * (nuint)sizeof(RuntimeHandleSlot));

    // For stop-the-world traversal only; the caller has excluded mutation.
    internal readonly RuntimeHandleSlot* GetSlot(int index) =>
        index >= 0 && index < _capacity ? _slots + index : null;

    private readonly RuntimeHandleSlot* Resolve(ulong token)
    {
        uint index = (uint)token;
        if (index == 0 || index > (uint)_capacity)
        {
            return null;
        }
        RuntimeHandleSlot* slot = _slots + (index - 1);
        return slot->Kind != RuntimeHandleKind.Free && slot->Generation == (uint)(token >> 32)
            ? slot : null;
    }

    private static bool ValidKind(RuntimeHandleKind kind) =>
        kind is RuntimeHandleKind.Strong or RuntimeHandleKind.Pinned or RuntimeHandleKind.Weak or RuntimeHandleKind.Dependent;
}
