using System;

namespace Cosmos.Kernel.Contracts.Memory;

/// <summary>
/// Requested user mapping permissions. These are policy inputs, not hardware
/// page-table bits. A page-table implementation must enforce them in hardware.
/// </summary>
[Flags]
public enum UserMappingPermissions : byte
{
    None = 0,
    Read = 1,
    Write = 2,
    Execute = 4,
    User = 8,
}

/// <summary>
/// Validates addresses for 4 KiB pages and 48-bit canonical x86-64 paging.
/// No mapping is created and no physical memory is accessed by these methods.
/// A future mapper must verify the actual paging mode, reserve ownership,
/// configure U/S and NX/PTE bits, flush stale translations, and reject aliases.
/// </summary>
public static class X64UserMemoryValidation
{
    /// <summary>Hardware page granularity assumed by this contract.</summary>
    public const ulong PageSize = 4096UL;

    /// <summary>Keep the null page unmapped, including low offsets.</summary>
    public const ulong LowestUserAddress = PageSize;

    /// <summary>Exclusive limit of canonical lower half under 4-level x64 paging.</summary>
    public const ulong UserAddressLimitExclusive = 0x0000800000000000UL;

    private const UserMappingPermissions KnownPermissions = UserMappingPermissions.Read
        | UserMappingPermissions.Write | UserMappingPermissions.Execute
        | UserMappingPermissions.User;

    /// <summary>
    /// Validate a proposed user mapping without touching memory. Requires
    /// page-aligned start and size, readable user access, and W^X. The end
    /// address is exclusive. Rejects overflow and kernel-half crossings.
    /// </summary>
    public static bool TryValidateMapping(
        ulong address,
        ulong length,
        UserMappingPermissions permissions,
        out ulong endExclusive)
    {
        endExclusive = 0UL;
        if (address < LowestUserAddress || address >= UserAddressLimitExclusive ||
            length == 0UL || (address % PageSize) != 0UL ||
            (length % PageSize) != 0UL ||
            (permissions & ~KnownPermissions) != UserMappingPermissions.None ||
            (permissions & (UserMappingPermissions.Read | UserMappingPermissions.User)) !=
                (UserMappingPermissions.Read | UserMappingPermissions.User) ||
            (permissions & (UserMappingPermissions.Write | UserMappingPermissions.Execute)) ==
                (UserMappingPermissions.Write | UserMappingPermissions.Execute) ||
            length > UserAddressLimitExclusive - address)
        {
            return false;
        }
        endExclusive = address + length;
        return true;
    }

    /// <summary>
    /// Validate the numeric bounds of a nonempty user buffer, which need not
    /// be page-aligned. This does NOT establish that any page is mapped,
    /// accessible, pinned, or owned by the calling process. Callers must still
    /// walk and permission-check every covered page before copying data.
    /// </summary>
    public static bool TryValidateBuffer(ulong address, ulong length, out ulong endExclusive)
    {
        endExclusive = 0UL;
        if (address < LowestUserAddress || address >= UserAddressLimitExclusive ||
            length == 0UL || length > UserAddressLimitExclusive - address)
        {
            return false;
        }
        endExclusive = address + length;
        return true;
    }
}
