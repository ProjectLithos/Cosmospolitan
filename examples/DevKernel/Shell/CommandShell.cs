using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using DevKernel.Commands;

namespace DevKernel.Shell;

/// <summary>
/// Transitional dispatcher: existing built-in commands retain their behaviour;
/// unknown names can be resolved from the protected system command directory.
/// </summary>
internal sealed class CommandShell
{
    private const int MinUsageColumnWidth = Terminal.LabelColumnWidth;
    private const int MaxUsageColumnWidth = 38;
    private const int HelpColumnGap = 2;
    private const string HelpIndent = "  ";
    private readonly List<ShellCommand> _commands = new();
    private int _usageColumnWidth = MinUsageColumnWidth;

    public IReadOnlyList<ShellCommand> Commands => _commands;

    public void Register(string category, params ShellCommand[] commands)
    {
        for (int i = 0; i < commands.Length; i++)
        {
            ShellCommand command = commands[i];
            command.Category = category;
            _commands.Add(command);
            int width = command.Usage.Length + HelpColumnGap;
            if (width > _usageColumnWidth && width <= MaxUsageColumnWidth)
            {
                _usageColumnWidth = width;
            }
        }
    }

    public bool TryResolve(string token, [NotNullWhen(true)] out ShellCommand? command)
    {
        for (int i = 0; i < _commands.Count; i++)
        {
            if (_commands[i].Matches(token))
            {
                command = _commands[i];
                return true;
            }
        }

        command = null;
        return false;
    }

    /// <summary>Set a default output colour and restore the session palette even on failure.</summary>
    public void Execute(ShellContext context, string line)
    {
        ConsoleColor foreground = Console.ForegroundColor;
        ConsoleColor background = Console.BackgroundColor;
        try
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            ExecuteCore(context, line);
        }
        finally
        {
            Console.BackgroundColor = background;
            Console.ForegroundColor = foreground;
        }
    }

    private void ExecuteCore(ShellContext context, string line)
    {
        string trimmed = line.Trim();
        string[] tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return;
        }

        string token = tokens[0].ToLowerInvariant();

        if (string.Equals(token, "help", StringComparison.Ordinal)
            && tokens.Length == 2
            && string.Equals(tokens[1], "tests", StringComparison.OrdinalIgnoreCase))
        {
            TestCommands.PrintHelp();
            return;
        }

        if (!TryResolve(token, out ShellCommand? command))
        {
            // During migration, built-ins take precedence to prevent an external
            // file from silently shadowing an established administrative command.
            if (DiskCommandLoader.TryExecute(context, token, tokens))
            {
                return;
            }
            Terminal.Error($"\"{token}\" is not a command");
            Terminal.Info("Type 'help' for available commands.");
            return;
        }

        CommandArgs args = new(command, trimmed, tokens);
        if (args.Count < command.MinArgs || args.Count > command.MaxArgs)
        {
            PrintUsage(command);
            return;
        }

        command.Execute(context, args);
    }

    public static void PrintUsage(ShellCommand command)
    {
        Terminal.Error("Usage: " + command.Usage);
    }

    /// <summary>
    /// Print the help catalogue without side-by-side columns. Native console
    /// implementations do not always expose a reliable window width, so cap
    /// each line at a conservative number of characters instead.
    /// </summary>
    public void PrintHelp()
    {
        const int DescriptionWidth = 68;
        string category = string.Empty;

        for (int i = 0; i < _commands.Count; i++)
        {
            ShellCommand command = _commands[i];
            if (!string.Equals(category, command.Category, StringComparison.Ordinal))
            {
                category = command.Category;
                if (i > 0)
                {
                    Console.WriteLine();
                }

                Terminal.Header(category + ":");
                if (string.Equals(category, "Tests", StringComparison.Ordinal))
                {
                    PrintHelpEntry("help tests", "List the kernel self-tests and how to run them", DescriptionWidth);
                }
            }

            if (string.Equals(category, "Tests", StringComparison.Ordinal))
            {
                continue;
            }

            bool alreadyShown = false;
            for (int previous = 0; previous < i; previous++)
            {
                ShellCommand preceding = _commands[previous];
                if (string.Equals(preceding.Category, category, StringComparison.Ordinal)
                    && string.Equals(preceding.Usage, command.Usage, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyShown = true;
                    break;
                }
            }

            if (!alreadyShown)
            {
                PrintHelpEntry(command.Usage, command.Description, DescriptionWidth);
            }
        }
    }

    private static void PrintHelpEntry(string usage, string description, int descriptionWidth)
    {
        ConsoleColor previous = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write("  ");
            Console.WriteLine(usage);
        }
        finally
        {
            Console.ForegroundColor = previous;
        }

        const string indent = "    ";
        string[] words = description.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string line = indent;
        for (int i = 0; i < words.Length; i++)
        {
            string word = words[i];
            if (line.Length > indent.Length && line.Length + 1 + word.Length > descriptionWidth)
            {
                Terminal.Hint(line);
                line = indent;
            }

            while (word.Length > descriptionWidth - indent.Length)
            {
                if (line.Length > indent.Length)
                {
                    Terminal.Hint(line);
                    line = indent;
                }

                int chunkLength = descriptionWidth - indent.Length;
                Terminal.Hint(indent + word.Substring(0, chunkLength));
                word = word.Substring(chunkLength);
            }

            if (word.Length > 0)
            {
                if (line.Length > indent.Length)
                {
                    line += " ";
                }

                line += word;
            }
        }

        if (line.Length > indent.Length)
        {
            Terminal.Hint(line);
        }
    }
}
