// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.IO;

namespace Cosmospolitan.Shell;

// A host owns session I/O, history storage, and optional lifecycle hooks.
internal interface IShellLoopHost<TContext>
{
    ShellSessionState State(TContext context);
    string? ReadCommandLine();
    void Execute(TContext context, string line);
    void Ready(bool primary);
    void InputAccepted(bool primary);
}

internal static class ShellLoopCore
{
    public static bool RunOnce<TContext>(TContext context, IShellLoopHost<TContext> host, ShellTerminal terminal, bool primary)
    {
        ShellSessionState state = host.State(context);
        terminal.WritePrompt(state.Prompt, ShellPath.Display(state.Cwd));
        host.Ready(primary);
        try
        {
            string? input = host.ReadCommandLine();
            if (input is null) { return false; }
            host.InputAccepted(primary);
            if (input.Trim().Length != 0) { host.Execute(context, input); }
            return !state.ExitRequested;
        }
        catch (IOException ex)
        {
            terminal.Error($"I/O error: {ex.Message}");
            return true;
        }
        catch (Exception ex)
        {
            terminal.Error($"Exception: {ex.Message}");
            return false;
        }
    }
}
