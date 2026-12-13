using System;
using Cosmos.Kernel.Contracts.Memory;

internal static class Program
{
    private static int s_checks;

    private static void Check(bool condition, string name)
    {
        s_checks++;
        if (!condition)
        {
            throw new InvalidOperationException("Memory contract FAILED: " + name);
        }
    }

    private static void Mapping(ulong start, ulong length, UserMappingPermissions permissions,
        bool expected, string description)
    {
        bool accepted = X64UserMemoryValidation.TryValidateMapping(start, length, permissions,
            out ulong end);
        Check(accepted == expected, description);
        Check(accepted ? end == start + length : end == 0UL,
            description + " exclusive-end/reset");
    }

    private static void Buffer(ulong start, ulong length, bool expected, string description)
    {
        bool accepted = X64UserMemoryValidation.TryValidateBuffer(start, length, out ulong end);
        Check(accepted == expected, description);
        Check(accepted ? end == start + length : end == 0UL,
            description + " exclusive-end/reset");
    }

    private static int Main()
    {
        try
        {
            const UserMappingPermissions read = UserMappingPermissions.Read | UserMappingPermissions.User;
            const UserMappingPermissions writable = read | UserMappingPermissions.Write;
            const UserMappingPermissions executable = read | UserMappingPermissions.Execute;
            const ulong limit = X64UserMemoryValidation.UserAddressLimitExclusive;
            Mapping(0x1000UL, 0x1000UL, read, true, "one readable page");
            Mapping(0x2000UL, 0x3000UL, writable, true, "multiple writable pages");
            Mapping(limit - 0x1000UL, 0x1000UL, executable, true, "last user page");
            Mapping(0UL, 0x1000UL, read, false, "null page");
            Mapping(0x800UL, 0x1000UL, read, false, "partial null page");
            Mapping(0x1001UL, 0x1000UL, read, false, "unaligned mapping start");
            Mapping(0x1000UL, 0x1001UL, read, false, "unaligned mapping size");
            Mapping(0x1000UL, 0UL, read, false, "zero page length");
            Mapping(limit, 0x1000UL, read, false, "non-user canonical half");
            Mapping(0xFFFF800000000000UL, 0x1000UL, read, false, "kernel higher half");
            Mapping(0x1000UL, ulong.MaxValue, read, false, "overflowing length");
            Mapping(limit - 0x1000UL, 0x2000UL, read, false, "cross user boundary");
            Mapping(0x1000UL, 0x1000UL, writable | UserMappingPermissions.Execute, false, "W plus X denied");
            Mapping(0x1000UL, 0x1000UL, UserMappingPermissions.Read, false, "no user bit");
            Mapping(0x1000UL, 0x1000UL, UserMappingPermissions.User, false, "no read permission");
            Mapping(0x1000UL, 0x1000UL, (UserMappingPermissions)0x89, false, "unknown permission bits");
            Buffer(0x1000UL, 1UL, true, "one-byte buffer");
            Buffer(0x1234UL, 17UL, true, "unaligned ordinary buffer");
            Buffer(limit - 1UL, 1UL, true, "last byte");
            Buffer(limit - 1UL, 2UL, false, "buffer crosses boundary");
            Buffer(0UL, 1UL, false, "null buffer");
            Buffer(0xFFFUL, 2UL, false, "buffer starts in null page");
            Buffer(0x1000UL, 0UL, false, "empty buffer");
            Buffer(ulong.MaxValue, 1UL, false, "overflow buffer");
            Console.WriteLine("PASS: " + s_checks + " x64 user-memory contract checks.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
