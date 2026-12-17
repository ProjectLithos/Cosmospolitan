// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;

namespace Cosmospolitan.Shell;

// The platform supplies a console; the shared Shell owns its visual policy.
internal interface IShellConsole
{
    ConsoleColor ForegroundColor { get; set; }
    ConsoleColor BackgroundColor { get; set; }
    void Write(string text);
    void WriteLine(string text);
}

internal sealed class ShellTerminal(IShellConsole console)
{
    public const int LabelColumnWidth = 14;
    public ConsoleColor ForegroundColor { get => console.ForegroundColor; set => console.ForegroundColor = value; }
    public ConsoleColor BackgroundColor { get => console.BackgroundColor; set => console.BackgroundColor = value; }

    public void WriteLine(string message, ConsoleColor colour)
    {
        ConsoleColor previous = ForegroundColor;
        try
        {
            ForegroundColor = colour;
            console.WriteLine(message);
        }
        finally
        {
            ForegroundColor = previous;
        }
    }

    public void BlankLine() => console.WriteLine(string.Empty);
    public void Header(string title) => WriteLine(title, ConsoleColor.Cyan);
    public void Info(string message) => WriteLine(message, ConsoleColor.Cyan);
    public void Hint(string message) => WriteLine(message, ConsoleColor.Gray);
    public void Error(string message) => WriteLine(message, ConsoleColor.Red);
    public void Success(string message) => WriteLine(message, ConsoleColor.Green);
    public void Warning(string message) => WriteLine(message, ConsoleColor.Yellow);
    public void Muted(string message) => WriteLine(message, ConsoleColor.DarkGray);

    public void StatusLine(string label, string value, ConsoleColor valueColor, int labelWidth)
    {
        ConsoleColor previous = ForegroundColor;
        try
        {
            ForegroundColor = ConsoleColor.Gray;
            console.Write("  ");
            console.Write(label.PadRight(labelWidth));
            ForegroundColor = valueColor;
            console.WriteLine(value);
        }
        finally
        {
            ForegroundColor = previous;
        }
    }

    public void WritePrompt(string prompt, string cwd)
    {
        ConsoleColor previous = ForegroundColor;
        try
        {
            ForegroundColor = ConsoleColor.Green;
            console.Write(prompt);
            ForegroundColor = ConsoleColor.White;
            console.Write(":");
            ForegroundColor = ConsoleColor.Blue;
            console.Write(cwd);
            ForegroundColor = ConsoleColor.White;
            console.Write("$ ");
        }
        finally
        {
            ForegroundColor = previous;
        }
    }
}
