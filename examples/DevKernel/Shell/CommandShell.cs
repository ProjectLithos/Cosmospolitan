using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Cosmospolitan.Shell;
using DevKernel.Commands;

namespace DevKernel.Shell;

/// <summary>Kernel command binding for the common Shell dispatcher.</summary>
internal sealed class CommandShell
{
    private readonly ShellEngine<ShellContext, ShellCommand> _engine = new(Terminal.Shared, new KernelCommandHost());
    public IReadOnlyList<ShellCommand> Commands => _engine.Commands;

    public void Register(string category, params ShellCommand[] commands)
    {
        foreach (ShellCommand command in commands)
        {
            command.Category = category;
            _engine.Add(command);
        }
    }

    public bool TryResolve(string token, [NotNullWhen(true)] out ShellCommand? command) => _engine.TryResolve(token, out command);
    public void Execute(ShellContext context, string line) => _engine.Execute(context, line);
    public static void PrintUsage(ShellCommand command) => Terminal.Error("Usage: " + command.Usage);
    public void PrintHelp() => _engine.PrintHelp();

    private sealed class KernelCommandHost : IShellCommandHost<ShellContext, ShellCommand>
    {
        public void Invoke(ShellContext context, ShellCommand command, string line, string[] tokens) => command.Execute(context, new CommandArgs(command, line, tokens));
        public bool TryExecuteExternal(ShellContext context, string token, string[] tokens) => DiskCommandLoader.TryExecute(context, token, tokens);
        public void PrintTests() => TestCommands.PrintHelp();
    }
}
