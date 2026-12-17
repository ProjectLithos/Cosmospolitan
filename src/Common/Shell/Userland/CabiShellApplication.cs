// BSD-3-Clause. Shared Shell application entry after managed runtime initialization.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Contracts.Abi;

namespace Cosmospolitan.Shell;

internal static class CabiShellApplication
{
    // Called by an initialized user-mode runtime, not by the kernel or Linux CRT.
    // Tests invoke Run with an injected transport, never a host syscall.
    internal static int Run(ReadOnlySpan<byte> startup, ICabiShellTrap trap, uint architecture)
    {
        if (architecture is not (CabiNumbers.ArchitectureX64 or CabiNumbers.ArchitectureArm64))
        { throw new CabiShellException(CabiNumbers.StatusAbiMismatch, "Application architecture"); }
        CabiShellClient client = new(trap, CabiShellHandles.ReadStartup(startup));
        CabiShellHost host = new(client, architecture);
        host.RegisterSessionCommands();
        return host.Run(new ShellSessionState());
    }

    // Runtime contract: all managed initialization, static constructors, GC,
    // exception handling and thread registration must already be operational.
    [UnmanagedCallersOnly(EntryPoint = "cosmospolitan_shell_main", CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static unsafe int Enter(byte* startup, nint trap, uint architecture)
    {
        if (startup == null || trap == 0) { return 125; }
        try
        {
            return Run(new ReadOnlySpan<byte>(startup, 80), new CabiNativeShellTrap(trap), architecture);
        }
        catch (Exception)
        {
            // Do not unwind through the freestanding native entry. The runtime
            // adapter and native entry own termination, not a Linux exit call.
            return 125;
        }
    }
}
