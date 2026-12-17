// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using Cosmospolitan.Shell;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Sessions;
using DevKernel.Diagnostics;

namespace DevKernel.Shell;

/// <summary>Connect the common Shell loop to the existing kernel console sessions.</summary>
internal static class ShellLoop
{
    private static readonly KernelLoopHost Host = new();
    public static void Run(ShellContext context)
    {
        while (RunOnce(context))
        {
        }
    }
    public static bool RunOnce(ShellContext context, bool isPrimary = false) => ShellLoopCore.RunOnce(context, Host, Terminal.Shared, isPrimary);

    private sealed class KernelLoopHost : IShellLoopHost<ShellContext>
    {
        public ShellSessionState State(ShellContext context) => context.State;
        public string? ReadCommandLine()
        {
            // Existing line editor, history navigation and event-driven input remain in the session service.
            ConsoleLineHistory.EnableForCurrentSession();
            try
            {
                return Console.ReadLine();
            }
            finally
            {
                ConsoleLineHistory.DisableForCurrentSession();
            }
        }
        public void Execute(ShellContext context, string line) => context.Shell.Execute(context, line);
        public void Ready(bool primary)
        {
            if (primary) { BootTiming.Complete("Primary shell accepting input"); }
        }
        public void InputAccepted(bool primary)
        {
            if (primary) { BootTimeHistory.TrySaveCurrent(); }
        }
    }
}
