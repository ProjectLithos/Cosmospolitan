// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Cosmospolitan.Shell;

namespace Cosmospolitan.Shell.Tests;

internal static class Program
{
    private static void Check(bool condition, string label)
    {
        if (!condition) { throw new InvalidOperationException(label); }
    }

    public static int Main()
    {
        LineEditorTests.Run();
        CabiBindingTests.Run();
        // Two independent service hosts consume the very same source-linked core.
        // These are host doubles, not proof of a working CABI userland binding.
        string first = Exercise(new MemoryConsole());
        string second = Exercise(new MemoryConsole());
        Check(first == second, "shared core produced different host transcripts");
        Console.WriteLine("PASS: common Shell dispatch, arguments, help, paths, colours, session loop and host parity");
        return 0;
    }

    private static string Exercise(MemoryConsole console)
    {
        ShellTerminal terminal = new(console);
        TestHost host = new();
        ShellEngine<ShellSessionState, TestCommand> engine = new(terminal, host);
        host.Engine = engine;
        ShellSessionState state = new() { Cwd = "/Users" };
        TestCommand echo = new("echo", "echo <text>", "Print text with original spacing", "General", 1, int.MaxValue, new[] { "say" });
        engine.Add(echo);
        engine.Add(new TestCommand("exit", "exit", "End the session", "General", 0, 0, Array.Empty<string>()));
        engine.Add(new TestCommand("selftest", "selftest", "Hidden test", "Tests", 0, 0, Array.Empty<string>()));

        Check(engine.TryResolve("say", out TestCommand? alias) && ReferenceEquals(alias, echo), "alias lookup");
        engine.Execute(state, "  ECHO one  two  ");
        Check(host.LastTail == "one  two", "raw tail preserved");
        Check(host.Invocations == 1, "registered command dispatched");
        Check(console.ForegroundColor == ConsoleColor.Gray && console.BackgroundColor == ConsoleColor.Black, "palette restored");
        engine.Execute(state, "echo");
        Check(host.Invocations == 1 && console.Text.Contains("Usage: echo <text>", StringComparison.Ordinal), "argument bounds");
        engine.Execute(state, "help TESTS");
        Check(host.TestHelpCount == 1, "hidden test catalogue");
        engine.Execute(state, "EXTERNAL x");
        Check(host.LastExternal == "external", "external command fallback");
        engine.Execute(state, "missing");
        Check(console.Text.Contains("\"missing\" is not a command", StringComparison.Ordinal), "unknown command");
        engine.PrintHelp();
        Check(console.Text.Contains("help tests", StringComparison.Ordinal) && !console.Text.Contains("Hidden test", StringComparison.Ordinal), "help visibility");
        Check(ShellPath.Resolve("/", "Users:\\docs") == "/Users/docs", "volume alias");
        Check(ShellPath.Normalize("/Users/a/../b/./c") == "/Users/b/c", "lexical normalization");
        Check(ShellPath.Display("/Users/docs") == "Users:/docs", "volume display");
        Check(ShellPath.Split("/Users/docs") == ("/Users", "docs"), "path split");
        ShellArguments arguments = new("echo 17 FF", new[] { "echo", "17", "FF" });
        Check(arguments.TryGetInt(0, out int number) && number == 17, "integer parsing");
        Check(arguments.TryGetHexByte(1, out byte hex) && hex == 255, "hex parsing");
        Check(arguments.Join(0) == "17 FF", "join");
        Check(arguments.GetOrDefault(2, "fallback") == "fallback", "default argument");
        host.Lines.Enqueue("echo via loop");
        host.Lines.Enqueue("exit");
        Check(ShellLoopCore.RunOnce(state, host, terminal, true), "loop continues");
        Check(!ShellLoopCore.RunOnce(state, host, terminal, true), "exit ends loop");
        Check(host.ReadyCount == 2 && host.AcceptedCount == 2, "primary hooks");
        Check(console.Text.Contains("cosmos:Users:$ ", StringComparison.Ordinal), "original prompt");
        ShellSessionState other = new();
        Check(!other.ExitRequested && other.Cwd == "/", "session state not shared");
        Check(!ShellLoopCore.RunOnce(other, host, terminal, false), "EOF ends loop");
        host.ThrowOnRead = true;
        Check(ShellLoopCore.RunOnce(other, host, terminal, false), "recoverable I/O error");
        return console.Text;
    }

    private sealed record TestCommand(string Name, string Usage, string Description, string Category, int MinArgs, int MaxArgs, string[] Aliases) : IShellCommand;

    private sealed class MemoryConsole : IShellConsole
    {
        private readonly StringBuilder _text = new();
        public ConsoleColor ForegroundColor { get; set; } = ConsoleColor.Gray;
        public ConsoleColor BackgroundColor { get; set; } = ConsoleColor.Black;
        public string Text => _text.ToString();
        public void Write(string text) => _text.Append(text);
        public void WriteLine(string text) => _text.AppendLine(text);
    }

    private sealed class TestHost : IShellCommandHost<ShellSessionState, TestCommand>, IShellLoopHost<ShellSessionState>
    {
        public ShellEngine<ShellSessionState, TestCommand>? Engine { get; set; }
        public Queue<string> Lines { get; } = new();
        public string LastTail { get; private set; } = string.Empty;
        public string LastExternal { get; private set; } = string.Empty;
        public int Invocations { get; private set; }
        public int TestHelpCount { get; private set; }
        public int ReadyCount { get; private set; }
        public int AcceptedCount { get; private set; }
        public bool ThrowOnRead { get; set; }
        public void Invoke(ShellSessionState context, TestCommand command, string line, string[] tokens)
        {
            Invocations++;
            LastTail = new ShellArguments(line, tokens).RawTail;
            if (command.Name == "exit") { context.ExitRequested = true; }
        }
        public bool TryExecuteExternal(ShellSessionState context, string token, string[] tokens)
        {
            LastExternal = token;
            return token == "external";
        }
        public void PrintTests() => TestHelpCount++;
        public ShellSessionState State(ShellSessionState context) => context;
        public string? ReadCommandLine()
        {
            if (ThrowOnRead) { throw new IOException("test I/O fault"); }
            return Lines.TryDequeue(out string? line) ? line : null;
        }
        public void Execute(ShellSessionState context, string line) => (Engine ?? throw new InvalidOperationException("No engine")).Execute(context, line);
        public void Ready(bool primary) { if (primary) { ReadyCount++; } }
        public void InputAccepted(bool primary) { if (primary) { AcceptedCount++; } }
    }
}
