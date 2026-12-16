using System;

namespace DevKernel.Shell;

/// <summary>Shared semantic colours for shell commands and prompts.</summary>
internal static class Terminal
{
    public const int LabelColumnWidth = 14;
    private const string LineIndent = "  ";
    private const string PromptSeparator = ":";
    private const string PromptSigil = "$ ";

    /// <summary>Write a coloured line without changing the caller's colour.</summary>
    private static void WriteLine(string message, ConsoleColor colour)
    {
        ConsoleColor previous = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = colour;
            Console.WriteLine(message);
        }
        finally
        {
            Console.ForegroundColor = previous;
        }
    }

    public static void Header(string title) => WriteLine(title, ConsoleColor.Cyan);
    public static void Info(string message) => WriteLine(message, ConsoleColor.Cyan);
    public static void Hint(string message) => WriteLine(message, ConsoleColor.Gray);
    public static void Error(string message) => WriteLine(message, ConsoleColor.Red);
    public static void Success(string message) => WriteLine(message, ConsoleColor.Green);
    public static void Warning(string message) => WriteLine(message, ConsoleColor.Yellow);
    public static void Muted(string message) => WriteLine(message, ConsoleColor.DarkGray);

    public static void InfoLine(string label, string value) => InfoLine(label, value, LabelColumnWidth);

    public static void InfoLine(string label, string value, int labelWidth) =>
        StatusLine(label, value, ConsoleColor.Cyan, labelWidth);

    public static void StatusLine(string label, string value, ConsoleColor valueColor) =>
        StatusLine(label, value, valueColor, LabelColumnWidth);

    public static void StatusLine(string label, string value, ConsoleColor valueColor, int labelWidth)
    {
        ConsoleColor previous = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = ConsoleColor.Gray;
            Console.Write(LineIndent);
            Console.Write(label.PadRight(labelWidth));
            Console.ForegroundColor = valueColor;
            Console.WriteLine(value);
        }
        finally
        {
            Console.ForegroundColor = previous;
        }
    }

    public static void WritePrompt(string prompt, string cwd)
    {
        ConsoleColor previous = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write(prompt);
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(PromptSeparator);
            Console.ForegroundColor = ConsoleColor.Blue;
            Console.Write(cwd);
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(PromptSigil);
        }
        finally
        {
            Console.ForegroundColor = previous;
        }
    }
}
