using System;

namespace Cosmos.Kernel.Contracts.Memory;

/// <summary>
/// Encodes ordinary 4 KiB x86-64 paging entries, with a configurable physical
/// address width. Encoding an entry DOES NOT write a hardware page table,
/// allocate RAM, change CR3, flush TLBs, or enforce memory protection.
/// </summary>
public static class X64PageTableEntry
{
    public const ulong Present = 1UL << 0;
    public const ulong Writable = 1UL << 1;
    public const ulong UserAccessible = 1UL << 2;
    public const ulong LargePage = 1UL << 7;
    public const ulong NoExecute = 1UL << 63;
    private const ulong AddressMask52 = 0x000FFFFFFFFFF000UL;
    private const ulong LowBits = 0xFFFUL;

    /// <summary>Return the indices of a canonical lower-half 4-level address.</summary>
    public static bool TryIndices(ulong virtualAddress, out int pml4, out int pdpt, out int pd, out int pt)
    {
        pml4 = pdpt = pd = pt = 0;
        if (virtualAddress < X64UserMemoryValidation.LowestUserAddress ||
            virtualAddress >= X64UserMemoryValidation.UserAddressLimitExclusive)
        {
            return false;
        }
        pml4 = (int)((virtualAddress >> 39) & 0x1FFUL);
        pdpt = (int)((virtualAddress >> 30) & 0x1FFUL);
        pd = (int)((virtualAddress >> 21) & 0x1FFUL);
        pt = (int)((virtualAddress >> 12) & 0x1FFUL);
        return true;
    }

    /// <summary>
    /// Encode a leaf PTE for a 4 KiB user page. NX must be available when
    /// the requested mapping is not executable; otherwise fail closed.
    /// </summary>
    public static bool TryUserLeaf(ulong physicalAddress, byte physicalAddressBits,
        UserMappingPermissions permissions, bool nxSupported, out ulong entry)
    {
        entry = 0;
        if (!ValidPhysicalPage(physicalAddress, physicalAddressBits) ||
            !X64UserMemoryValidation.TryValidateMapping(
                X64UserMemoryValidation.LowestUserAddress,
                X64UserMemoryValidation.PageSize, permissions, out _))
        {
            return false;
        }
        bool executable = (permissions & UserMappingPermissions.Execute) != 0;
        if (!executable && !nxSupported)
        {
            return false;
        }
        entry = physicalAddress | Present | UserAccessible;
        if ((permissions & UserMappingPermissions.Write) != 0)
        {
            entry |= Writable;
        }
        if (!executable)
        {
            entry |= NoExecute;
        }
        return true;
    }

    /// <summary>
    /// Encode a non-leaf pointer for a user page-table walk. These entries
    /// permit writable/user access so leaf permissions can be authoritative;
    /// the parent and leaf are both required by the hardware. The supplied
    /// physical page must belong exclusively to a valid page-table allocator.
    /// </summary>
    public static bool TryUserTablePointer(ulong physicalAddress, byte physicalAddressBits, out ulong entry)
    {
        entry = 0;
        if (!ValidPhysicalPage(physicalAddress, physicalAddressBits))
        {
            return false;
        }
        entry = physicalAddress | Present | Writable | UserAccessible;
        return true;
    }

    /// <summary>
    /// Decode a strictly formatted user leaf. This is not a page walk and
    /// cannot prove the memory is mapped by the currently running CPU.
    /// </summary>
    public static bool TryReadUserLeaf(ulong entry, byte physicalAddressBits,
        bool nxSupported, out ulong physicalAddress, out UserMappingPermissions permissions)
    {
        physicalAddress = 0;
        permissions = UserMappingPermissions.None;
        ulong allowed = AddressMask52 | Present | Writable | UserAccessible;
        if (nxSupported)
        {
            allowed |= NoExecute;
        }
        if ((entry & ~allowed) != 0 || (entry & (Present | UserAccessible)) !=
            (Present | UserAccessible))
        {
            return false;
        }
        ulong physical = entry & AddressMask52;
        if (!ValidPhysicalPage(physical, physicalAddressBits))
        {
            return false;
        }
        bool executable = (entry & NoExecute) == 0;
        bool writable = (entry & Writable) != 0;
        if (writable && executable)
        {
            return false;
        }
        physicalAddress = physical;
        permissions = UserMappingPermissions.Read | UserMappingPermissions.User;
        if (writable) { permissions |= UserMappingPermissions.Write; }
        if (executable) { permissions |= UserMappingPermissions.Execute; }
        return true;
    }

    private static bool ValidPhysicalPage(ulong address, byte bits)
    {
        // x86-64 defines at most 52 address bits in standard PTE address fields.
        // CPUID must establish the actual physical width before using this API.
        if (bits < 12 || bits > 52 || (address & LowBits) != 0)
        {
            return false;
        }
        return (address >> bits) == 0;
    }
}
