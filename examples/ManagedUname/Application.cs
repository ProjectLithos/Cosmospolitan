// BSD-3-Clause. Independent uname command, compiled as its own ELF.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Contracts.Abi;

namespace Cosmospolitan.ManagedUname;

internal static class Application
{
    private static int Main() => 125;

    [UnmanagedCallersOnly(EntryPoint = "cosmospolitan_application_main", CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static unsafe int Enter(byte* startup, nint trap, uint architecture)
    {
        if (startup == null || trap == 0 || architecture != CabiNumbers.ArchitectureX64)
        {
            return 125;
        }
        try
        {
            Console.WriteLine("Cosmospolitan");
            return 0;
        }
        catch (Exception)
        {
            return 1;
        }
    }
}
