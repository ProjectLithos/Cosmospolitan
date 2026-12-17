// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Cosmospolitan.Shell;

internal interface IShellCommand
{
    string Name { get; }
    string Usage { get; }
    string Description { get; }
    string Category { get; }
    int MinArgs { get; }
    int MaxArgs { get; }
    string[] Aliases { get; }
}

internal interface IShellCommandHost<TContext, TCommand> where TCommand : class, IShellCommand
{
    void Invoke(TContext context, TCommand command, string line, string[] tokens);
    bool TryExecuteExternal(TContext context, string token, string[] tokens);
    void PrintTests();
}

// The dispatcher and help formatter are the original monolithic Shell policy,
// not a new userland-only command language. No kernel service references here.
internal sealed class ShellEngine<TContext, TCommand>(ShellTerminal terminal, IShellCommandHost<TContext, TCommand> host)
    where TCommand : class, IShellCommand
{
    private readonly List<TCommand> _commands = new();
    public IReadOnlyList<TCommand> Commands => _commands;
    public void Add(TCommand command) => _commands.Add(command);

    public bool TryResolve(string token, [NotNullWhen(true)] out TCommand? command)
    {
        foreach (TCommand candidate in _commands)
        {
            if (ShellCommandMatcher.Matches(candidate, token)) { command = candidate; return true; }
        }
        command = null;
        return false;
    }

    public void Execute(TContext context, string line)
    {
        ConsoleColor foreground = terminal.ForegroundColor;
        ConsoleColor background = terminal.BackgroundColor;
        try
        {
            terminal.ForegroundColor = ConsoleColor.Cyan;
            string trimmed = line.Trim();
            string[] tokens = ShellArguments.Tokenize(trimmed);
            if (tokens.Length == 0) { return; }
            string token = tokens[0].ToLowerInvariant();
            if (token == "help" && tokens.Length == 2 && string.Equals(tokens[1], "tests", StringComparison.OrdinalIgnoreCase))
            {
                host.PrintTests();
                return;
            }
            if (!TryResolve(token, out TCommand? command))
            {
                // Built-ins retain precedence until external migration is complete.
                if (host.TryExecuteExternal(context, token, tokens)) { return; }
                terminal.Error($"\"{token}\" is not a command");
                terminal.Info("Type 'help' for available commands.");
                return;
            }
            int count = tokens.Length - 1;
            if (count < command.MinArgs || count > command.MaxArgs)
            {
                terminal.Error("Usage: " + command.Usage);
                return;
            }
            host.Invoke(context, command, trimmed, tokens);
        }
        finally
        {
            terminal.BackgroundColor = background;
            terminal.ForegroundColor = foreground;
        }
    }

    public void PrintHelp()
    {
        const int DescriptionWidth = 68;
        string category = string.Empty;
        for (int i = 0; i < _commands.Count; i++)
        {
            TCommand command = _commands[i];
            if (!string.Equals(category, command.Category, StringComparison.Ordinal))
            {
                category = command.Category;
                if (i > 0) { terminal.BlankLine(); }
                terminal.Header(category + ":");
                if (category == "Tests") { PrintHelpEntry("help tests", "List the kernel self-tests and how to run them", DescriptionWidth); }
            }
            if (category == "Tests") { continue; }
            bool alreadyShown = false;
            for (int previous = 0; previous < i; previous++)
            {
                TCommand preceding = _commands[previous];
                if (string.Equals(preceding.Category, category, StringComparison.Ordinal)
                    && string.Equals(preceding.Usage, command.Usage, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyShown = true;
                    break;
                }
            }
            if (!alreadyShown) { PrintHelpEntry(command.Usage, command.Description, DescriptionWidth); }
        }
    }

    private void PrintHelpEntry(string usage, string description, int descriptionWidth)
    {
        terminal.WriteLine("  " + usage, ConsoleColor.White);
        const string indent = "    ";
        string line = indent;
        foreach (string original in description.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string word = original;
            if (line.Length > indent.Length && line.Length + 1 + word.Length > descriptionWidth)
            {
                terminal.Hint(line);
                line = indent;
            }
            while (word.Length > descriptionWidth - indent.Length)
            {
                if (line.Length > indent.Length) { terminal.Hint(line); line = indent; }
                int chunkLength = descriptionWidth - indent.Length;
                terminal.Hint(indent + word.Substring(0, chunkLength));
                word = word.Substring(chunkLength);
            }
            if (word.Length > 0)
            {
                if (line.Length > indent.Length) { line += " "; }
                line += word;
            }
        }
        if (line.Length > indent.Length) { terminal.Hint(line); }
    }
}

internal static class ShellCommandMatcher
{
    public static bool Matches(IShellCommand command, string token)
    {
        if (string.Equals(command.Name, token, StringComparison.Ordinal)) { return true; }
        foreach (string alias in command.Aliases)
        {
            if (string.Equals(alias, token, StringComparison.Ordinal)) { return true; }
        }
        return false;
    }
}
