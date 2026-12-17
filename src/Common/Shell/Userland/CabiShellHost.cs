// BSD-3-Clause. Connect the extracted Shell policy to user-space services.
using System;
using System.Collections.Generic;
using Cosmos.Kernel.Contracts.Abi;

namespace Cosmospolitan.Shell;

internal sealed class CabiShellConsole(CabiShellClient client) : IShellConsole
{
    private ConsoleColor _foreground = ConsoleColor.White;
    private ConsoleColor _background = ConsoleColor.Black;
    public ConsoleColor ForegroundColor { get => _foreground; set => Set(value, _background); }
    public ConsoleColor BackgroundColor { get => _background; set => Set(_foreground, value); }
    private void Set(ConsoleColor foreground, ConsoleColor background)
    {
        client.SetStyle(CabiShellEditingProtocol.ToRgb(foreground), CabiShellEditingProtocol.ToRgb(background));
        _foreground = foreground;
        _background = background;
    }
    public void Write(string text) => client.Write(text);
    public void WriteLine(string text) => client.Write(text + "\n");
}

// The common editor receives structured events and exact cursor state from CABI.
internal sealed class CabiShellLineHost(CabiShellClient client) : IShellLineHost
{
    private readonly List<string> _history = new();
    public bool HistoryEnabled { get; set; }
    public IReadOnlyList<string> History => _history;
    public bool IsRemote => client.GetCursor().IsRemote;
    public int CursorLeft => client.GetCursor().Left;
    public int CursorTop => client.GetCursor().Top;
    public int Cols => client.GetCursor().Cols;
    public int Rows => client.GetCursor().Rows;
    public ShellEditEvent? ReadKey() => client.ReadKey();
    public void RecordLine(string line)
    {
        if (!HistoryEnabled || string.IsNullOrWhiteSpace(line) || (_history.Count != 0 && _history[^1] == line)) { return; }
        if (_history.Count == 128) { _history.RemoveAt(0); }
        _history.Add(line);
    }
    public void Write(char value) => client.Write(value.ToString());
    public void Flush() => client.EditControl(CabiShellEditingProtocol.Flush);
    public void ShowLatestOutput() => client.EditControl(CabiShellEditingProtocol.ShowLatest);
    public void ScrollPageUp() => client.EditControl(CabiShellEditingProtocol.PageUp);
    public void ScrollPageDown() => client.EditControl(CabiShellEditingProtocol.PageDown);
    public void MoveCursorLeft() => client.EditControl(CabiShellEditingProtocol.MoveLeft);
    public void MoveCursorRight() => client.EditControl(CabiShellEditingProtocol.MoveRight);
    public void SetCursorPosition(int left, int top) => client.SetCursor(left, top);
}

// Command descriptions may be populated by a future protected catalogue;
// the adapter neither invents installed commands nor grants privileges.
internal sealed record CabiShellCommand(string Name, string Usage, string Description, string Category,
    int MinArgs, int MaxArgs, string[] Aliases, Action<ShellSessionState, ShellArguments>? Local = null) : IShellCommand;

internal sealed class CabiShellHost : IShellCommandHost<ShellSessionState, CabiShellCommand>, IShellLoopHost<ShellSessionState>
{
    private readonly CabiShellClient _client;
    private readonly CabiShellLineHost _line;
    private readonly ShellTerminal _terminal;
    private readonly ShellEngine<ShellSessionState, CabiShellCommand> _engine;
    public int LastExitCode { get; private set; }

    public CabiShellHost(CabiShellClient client, uint architecture)
    {
        client.VerifyAbi(architecture);
        client.SetStyle(CabiShellEditingProtocol.ToRgb(ConsoleColor.White), CabiShellEditingProtocol.ToRgb(ConsoleColor.Black));
        _client = client;
        _line = new(client);
        _terminal = new(new CabiShellConsole(client));
        _engine = new(_terminal, this);
    }
    public void Add(CabiShellCommand command) => _engine.Add(command);
    public void PrintHelp() => _engine.PrintHelp();
    // Only session-local operations are registered here. The remaining Mono
    // commands must be migrated to shared implementations or external ELFs.
    public void RegisterSessionCommands()
    {
        Add(new CabiShellCommand("help", "help", "List available session commands", "General", 0, 0,
            Array.Empty<string>(), (_, _) => PrintHelp()));
        Add(new CabiShellCommand("history", "history", "Show this session's command history", "General", 0, 0,
            Array.Empty<string>(), (_, _) =>
            {
                foreach (string line in _line.History) { _terminal.Info(line); }
            }));
        Add(new CabiShellCommand("exit", "exit", "End this session", "General", 0, 0,
            Array.Empty<string>(), (state, _) => state.ExitRequested = true));
    }

    public int Run(ShellSessionState state)
    {
        while (RunOnce(state)) { }
        return LastExitCode;
    }
    public bool RunOnce(ShellSessionState state, bool primary = true) => ShellLoopCore.RunOnce(state, this, _terminal, primary);
    public ShellSessionState State(ShellSessionState context) => context;
    public string? ReadCommandLine()
    {
        _line.HistoryEnabled = true;
        try { return ShellLineEditor.ReadLine(_line); }
        finally { _line.HistoryEnabled = false; }
    }
    public void Execute(ShellSessionState context, string line) => _engine.Execute(context, line);
    public void Ready(bool primary) { }
    public void InputAccepted(bool primary) { }
    public void PrintTests() => _terminal.Hint("Kernel self-test catalogue is not available through CABI.");
    public void Invoke(ShellSessionState context, CabiShellCommand command, string line, string[] tokens)
    {
        if (command.Local is not null) { command.Local(context, new ShellArguments(line, tokens)); return; }
        if (!TryExecuteExternal(context, command.Name, tokens)) { _terminal.Error("Command not found: " + command.Name); }
    }
    public bool TryExecuteExternal(ShellSessionState context, string token, string[] tokens)
    {
        string[] canonical = (string[])tokens.Clone();
        canonical[0] = token;
        try
        {
            CabiShellChildResult result = _client.Execute(canonical);
            LastExitCode = result.Kind == 1 ? result.ExitCode : 125;
            if (result.Kind != 1) { _terminal.Error("Command terminated abnormally: " + result.Kind); }
            return true;
        }
        catch (CabiShellException ex) when (ex.Status == CabiNumbers.StatusNotFound && ex.Operation == "Process spawn")
        { LastExitCode = 127; return false; }
        catch (CabiShellException ex)
        { LastExitCode = 126; _terminal.Error(ex.Message); return true; }
    }
}
