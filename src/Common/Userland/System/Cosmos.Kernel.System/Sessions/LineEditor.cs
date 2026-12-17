// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System.Collections.Generic;
using Cosmospolitan.Shell;
using Cosmos.Kernel.System.Input;

namespace Cosmos.Kernel.System.Sessions;

/// <summary>Connects the common editor to a local or remote kernel console session.</summary>
internal static class LineEditor
{
    /// <summary>Reads a line using the existing blocking console input service.</summary>
    public static string? ReadLine(ConsoleSession session) => ShellLineEditor.ReadLine(new SessionLineHost(session));

    private sealed class SessionLineHost(ConsoleSession session) : IShellLineHost
    {
        public bool IsRemote => session.IsRemote;
        public bool HistoryEnabled => session.IsCommandHistoryEnabled;
        public IReadOnlyList<string> History => session.CommandHistory;
        public void RecordLine(string line) => session.RecordCommandLine(line);
        public int CursorLeft => session.CursorLeft;
        public int CursorTop => session.CursorTop;
        public int Cols => session.Cols;
        public int Rows => session.Rows;
        public void Write(char value) => session.Write(value);
        public void Flush() => session.Flush();
        public void ShowLatestOutput() => session.ShowLatestOutput();
        public void ScrollPageUp() => session.ScrollPageUp();
        public void ScrollPageDown() => session.ScrollPageDown();
        public void MoveCursorLeft() => session.MoveCursorLeft();
        public void MoveCursorRight() => session.MoveCursorRight();
        public void SetCursorPosition(int left, int top) => session.SetCursorPosition(left, top);
        public ShellEditEvent? ReadKey()
        {
            KeyEvent? key = session.WaitForKey();
            if (key is null) { return null; }
            return TranslateKey(key);
        }
    }

    internal static ShellEditEvent TranslateKey(KeyEvent key)
    {
        ShellEditKey action = key.Key switch
        {
            Key.Enter => ShellEditKey.Enter,
            Key.Backspace => ShellEditKey.Backspace,
            Key.Delete => ShellEditKey.Delete,
            Key.LeftArrow => ShellEditKey.Left,
            Key.RightArrow => ShellEditKey.Right,
            Key.Home => ShellEditKey.Home,
            Key.End => ShellEditKey.End,
            Key.UpArrow => ShellEditKey.Up,
            Key.DownArrow => ShellEditKey.Down,
            Key.PageUp => ShellEditKey.PageUp,
            Key.PageDown => ShellEditKey.PageDown,
            _ => ShellEditKey.Character
        };
        return new ShellEditEvent(action, key.KeyChar);
    }
}
