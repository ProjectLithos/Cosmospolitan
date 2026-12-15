using System;
using Cosmos.Kernel.Contracts.Memory;

internal static class Program
{
    private static int s_count;
    private static void Check(bool condition, string name)
    {
        s_count++;
        if (!condition) { throw new InvalidOperationException("FAIL: " + name); }
    }

    private static int Main()
    {
        try
        {
            const UserMappingPermissions read = UserMappingPermissions.Read | UserMappingPermissions.User;
            const UserMappingPermissions write = read | UserMappingPermissions.Write;
            const UserMappingPermissions execute = read | UserMappingPermissions.Execute;
            Check(X64PageTableEntry.TryIndices(0x1000, out int l4, out int l3, out int l2, out int l1), "indices valid");
            Check(l4 == 0 && l3 == 0 && l2 == 0 && l1 == 1, "indices first page");
            Check(X64PageTableEntry.TryIndices(0x00007FFFFFFFF000UL, out l4, out l3, out l2, out l1), "indices last page");
            Check(l4 == 255 && l3 == 511 && l2 == 511 && l1 == 511, "indices boundary");
            Check(!X64PageTableEntry.TryIndices(0, out _, out _, out _, out _), "null page");
            Check(!X64PageTableEntry.TryIndices(0xFFFF800000001000UL, out _, out _, out _, out _), "kernel space");
            Check(X64PageTableEntry.TryUserLeaf(0x2000, 48, read, true, out ulong entry), "read-only entry");
            Check((entry & X64PageTableEntry.NoExecute) != 0, "nonexec NX");
            Check((entry & X64PageTableEntry.Writable) == 0, "not writable");
            Check(X64PageTableEntry.TryReadUserLeaf(entry, 48, true, out ulong pa, out var got), "decode read");
            Check(pa == 0x2000 && got == read, "round trip read");
            Check(X64PageTableEntry.TryUserLeaf(0x4000, 48, write, true, out entry), "writable entry");
            Check((entry & X64PageTableEntry.Writable) != 0, "writable bit");
            Check((entry & X64PageTableEntry.NoExecute) != 0, "writable is NX");
            Check(X64PageTableEntry.TryUserLeaf(0x5000, 48, execute, true, out entry), "executable entry");
            Check((entry & X64PageTableEntry.NoExecute) == 0, "executable bit");
            Check(!X64PageTableEntry.TryUserLeaf(0x5000, 48, write | UserMappingPermissions.Execute, true, out _), "reject W+X");
            Check(!X64PageTableEntry.TryUserLeaf(0x5000, 48, read, false, out _), "no NX fail closed");
            Check(X64PageTableEntry.TryUserLeaf(0x5000, 48, execute, false, out _), "executable without NX");
            Check(!X64PageTableEntry.TryUserLeaf(0x5001, 48, read, true, out _), "unaligned physical");
            Check(!X64PageTableEntry.TryUserLeaf(0x0001000000000000UL, 48, read, true, out _), "out of physical range");
            Check(!X64PageTableEntry.TryUserLeaf(0x1000, 11, read, true, out _), "invalid width low");
            Check(!X64PageTableEntry.TryUserLeaf(0x1000, 53, read, true, out _), "invalid width high");
            Check(X64PageTableEntry.TryUserTablePointer(0x7000, 48, out entry), "table pointer");
            Check((entry & X64PageTableEntry.UserAccessible) != 0, "table pointer user bit");
            Check(!X64PageTableEntry.TryReadUserLeaf(entry | X64PageTableEntry.LargePage, 48, true, out _, out _), "reject large-page bit in leaf");
            Check(!X64PageTableEntry.TryReadUserLeaf(entry & ~X64PageTableEntry.UserAccessible, 48, true, out _, out _), "reject supervisor PTE");
            Check(!X64PageTableEntry.TryReadUserLeaf(entry, 48, true, out _, out _), "reject implicit W+X");

            UserMappingTable map = new UserMappingTable(3);
            Check(map.TryAdd(0x5000, 0x1000, 0xA000, read, 48, true), "add first");
            Check(map.TryAdd(0x1000, 0x2000, 0x10000, write, 48, true), "add sorted second");
            Check(map.TryGet(0, out UserMapping first) && first.Start == 0x1000, "sorted map");
            Check(map.Count == 2, "count");
            Check(!map.TryAdd(0x2000, 0x1000, 0x20000, read, 48, true), "reject virtual overlap");
            Check(!map.TryAdd(0x7000, 0x1000, 0x10000, read, 48, true), "reject physical alias");
            Check(!map.TryAdd(0x7000, 0x1000, 0x20001, read, 48, true), "reject misaligned physical");
            Check(!map.TryAdd(0x7000, 0x2000, 0x0000FFFFFFFFF000UL, read, 48, true), "reject physical address limit crossing");
            Check(map.Covers(0x1001, 0x1FFE, write), "spanning mapped bytes");
            Check(!map.Covers(0x1000, 0x3000, read), "gap rejected");
            Check(!map.Covers(0x5000, 0x100, write), "access mismatch");
            Check(map.Covers(0x5000, 0x100, read), "read permission");
            Check(!map.Covers(0x1000, 0, read), "empty buffer");
            Check(!map.Covers(0x1000, 0x1000, UserMappingPermissions.Read), "missing user flag");
            Check(map.TryAdd(0x3000, 0x2000, 0x30000, read, 48, true), "fill gap");
            Check(map.Covers(0x2FFF, 0x2001, read), "contiguous mappings");
            Check(!map.Covers(0x2FFF, 0x2001, write), "mixed permissions");
            Check(map.TryAdd(0x7000, 0x1000, 0x50000, read, 48, true), "grow beyond initial mapping storage");
            Check(map.Count == 4 && map.Capacity >= 4 && map.Covers(0x1000, 0x5000, read), "mapping growth preserves earlier entries");
            Check(map.TryRemoveExact(0x7000, 0x1000), "remove new mapping");
            Check(!map.TryRemoveExact(0x3000, 0x1000), "partial unmap rejected");
            Check(map.TryRemoveExact(0x3000, 0x2000), "exact unmap");
            Check(!map.Covers(0x2FFF, 0x2001, read), "unmap invalidates coverage");
            Check(map.Count == 2, "remove decrements count");
            Check(!map.TryGet(2, out _), "out of range lookup");
            Check(map.TryAdd(0x3000, 0x2000, 0x30000, read, 48, true), "readd unmapped region");
            PhysicalFrameOwnershipTable ledger = new PhysicalFrameOwnershipTable(2);
            Check(ledger.TryReserve(1, 0x1000, 0x2000, 48), "reserve first owner");
            Check(!ledger.TryReserve(2, 0x2000, 0x1000, 48), "reject cross-owner alias");
            Check(!ledger.TryReserve(1, 0x1000, 0x1000, 48), "reject self alias");
            Check(!ledger.TryReserve(0, 0x4000, 0x1000, 48), "zero owner rejected");
            Check(!ledger.TryReserve(2, 0x4001, 0x1000, 48), "unaligned physical rejected");
            Check(!ledger.TryReserve(2, 0x4000, 0x1001, 48), "unaligned length rejected");
            Check(ledger.TryReserve(2, 0x4000, 0x1000, 48), "reserve second owner");
            Check(ledger.TryReserve(3, 0x9000, 0x1000, 48), "grow beyond initial ledger storage");
            Check(ledger.Count == 3 && ledger.Capacity >= 3 && ledger.IsOwnedBy(2, 0x4000, 0x1000), "ledger growth preserves owners");
            Check(ledger.TryRelease(3, 0x9000, 0x1000), "release new reservation");
            Check(ledger.Count == 2, "ledger count");
            Check(ledger.IsOwnedBy(1, 0x2000, 0x1000), "contained frame owned");
            Check(!ledger.IsOwnedBy(2, 0x2000, 0x1000), "wrong owner rejected");
            Check(!ledger.IsOwnedBy(1, 0x2000, 0x2000), "cross-end check");
            Check(!ledger.TryRelease(2, 0x1000, 0x2000), "cannot release other owner");
            Check(!ledger.TryRelease(1, 0x1000, 0x1000), "cannot partial release");
            Check(ledger.TryRelease(1, 0x1000, 0x2000), "release owner");
            Check(!ledger.IsOwnedBy(1, 0x2000, 0x1000), "released frame no longer owned");
            Check(ledger.TryReserve(3, 0x1000, 0x2000, 48), "reuse released range");
            Check(!ledger.TryReserve(4, 0x0000FFFFFFFFF000UL, 0x2000, 48), "reject width crossing");
            Console.WriteLine("PASS: " + s_count + " x64 paging/mapping checks.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
