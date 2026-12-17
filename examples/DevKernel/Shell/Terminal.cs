using System;
using Cosmospolitan.Shell;

namespace DevKernel.Shell;

/// <summary>Compatibility facade for existing command handlers.</summary>
internal static class Terminal
{
    internal static ShellTerminal Shared { get; } = new(new KernelShellConsole());
    public const int LabelColumnWidth = ShellTerminal.LabelColumnWidth;
    public static void Header(string title) => Shared.Header(title);
    public static void Info(string message) => Shared.Info(message);
    public static void Hint(string message) => Shared.Hint(message);
    public static void Error(string message) => Shared.Error(message);
    public static void Success(string message) => Shared.Success(message);
    public static void Warning(string message) => Shared.Warning(message);
    public static void Muted(string message) => Shared.Muted(message);
    public static void InfoLine(string label, string value) => InfoLine(label, value, LabelColumnWidth);
    public static void InfoLine(string label, string value, int labelWidth) => StatusLine(label, value, ConsoleColor.Cyan, labelWidth);
    public static void StatusLine(string label, string value, ConsoleColor valueColor) => StatusLine(label, value, valueColor, LabelColumnWidth);
    public static void StatusLine(string label, string value, ConsoleColor valueColor, int labelWidth) => Shared.StatusLine(label, value, valueColor, labelWidth);
    public static void WritePrompt(string prompt, string cwd) => Shared.WritePrompt(prompt, cwd);

    private sealed class KernelShellConsole : IShellConsole
    {
        public ConsoleColor ForegroundColor { get => Console.ForegroundColor; set => Console.ForegroundColor = value; }
        public ConsoleColor BackgroundColor { get => Console.BackgroundColor; set => Console.BackgroundColor = value; }
        public void Write(string text) => Console.Write(text);
        public void WriteLine(string text) => Console.WriteLine(text);
    }
}
