// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Collections.Generic;
using Cosmospolitan.Shell;

namespace Cosmospolitan.Shell.Tests;

internal static class LineEditorTests
{
    public static void Run()
    {
        TestLineHost host = new();
        host.Type("acx");
        host.Press(ShellEditKey.Left, ShellEditKey.Left);
        host.Type("b");
        host.Press(ShellEditKey.Right, ShellEditKey.Delete, ShellEditKey.End);
        host.Type("dX");
        host.Press(ShellEditKey.Backspace, ShellEditKey.Enter);
        Equal("abcd", ShellLineEditor.ReadLine(host), "insert, forward delete, backspace and enter");
        Equal("abcd", host.VisibleLine, "redraw erases removed characters");
        Equal(1, host.History.Count, "command recorded");

        host.ResetScreen();
        host.Type("draft");
        host.Press(ShellEditKey.Up, ShellEditKey.Down, ShellEditKey.Enter);
        Equal("draft", ShellLineEditor.ReadLine(host), "down restores unsent draft");
        Equal("draft", host.VisibleLine, "draft redraw");
        host.ResetScreen();
        host.Press(ShellEditKey.Up, ShellEditKey.Up, ShellEditKey.Up, ShellEditKey.Home);
        host.Type("X");
        host.Press(ShellEditKey.End, ShellEditKey.Enter);
        Equal("Xabcd", ShellLineEditor.ReadLine(host), "history oldest boundary and home insertion");
        Equal("Xabcd", host.VisibleLine, "home insertion redraw");

        host.ResetScreen();
        host.Press(ShellEditKey.PageUp, ShellEditKey.PageDown, ShellEditKey.Backspace, ShellEditKey.Delete, ShellEditKey.Enter);
        Equal("", ShellLineEditor.ReadLine(host), "empty line and deletion boundaries");
        Equal(1, host.PageUpCount, "local page up");
        Equal(1, host.PageDownCount, "local page down");

        int savedCount = host.History.Count;
        host.ResetScreen();
        host.HistoryEnabled = false;
        host.Type("password");
        host.Press(ShellEditKey.Up, ShellEditKey.Down, ShellEditKey.Enter);
        Equal("password", ShellLineEditor.ReadLine(host), "non-shell line ignores history");
        Equal(savedCount, host.History.Count, "non-shell input is not retained");

        TestLineHost remote = new() { IsRemote = true };
        remote.Type("other");
        remote.Press(ShellEditKey.Up, ShellEditKey.PageUp, ShellEditKey.PageDown, ShellEditKey.Enter);
        Equal("other", ShellLineEditor.ReadLine(remote), "separate session history");
        Equal(0, remote.PageUpCount + remote.PageDownCount, "remote scrolling not intercepted");
        Equal(savedCount, host.History.Count, "remote history does not alter primary history");
        remote.ResetScreen();
        remote.Type("unfinished");
        Equal(null, ShellLineEditor.ReadLine(remote), "EOF discards partial line");
        Equal(1, remote.History.Count, "EOF does not record partial input");
        Console.WriteLine("PASS: common editor, redraw, control keys, draft recall, local/remote sessions and history privacy");
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{label}: expected {expected}, actual {actual}");
        }
    }

    private sealed class TestLineHost : IShellLineHost
    {
        private readonly Queue<ShellEditEvent> _keys = new();
        private readonly List<string> _history = new();
        private readonly char[] _screen = new char[80];
        public bool IsRemote { get; init; }
        public bool HistoryEnabled { get; set; } = true;
        public IReadOnlyList<string> History => _history;
        public int CursorLeft { get; private set; }
        public int CursorTop { get; private set; }
        public int Cols => 80;
        public int Rows => 25;
        public int PageUpCount { get; private set; }
        public int PageDownCount { get; private set; }
        public string VisibleLine => new string(_screen).TrimEnd('\0', ' ');
        public void Type(string text)
        {
            foreach (char c in text) { _keys.Enqueue(new ShellEditEvent(ShellEditKey.Character, c)); }
        }
        public void Press(params ShellEditKey[] keys)
        {
            foreach (ShellEditKey key in keys) { _keys.Enqueue(new ShellEditEvent(key)); }
        }
        public void ResetScreen()
        {
            Array.Clear(_screen);
            CursorLeft = 0;
            CursorTop = 0;
        }
        public ShellEditEvent? ReadKey() => _keys.TryDequeue(out ShellEditEvent key) ? key : null;
        public void RecordLine(string line)
        {
            if (!string.IsNullOrWhiteSpace(line)) { _history.Add(line); }
        }
        public void Write(char value)
        {
            if (value == '\n') { CursorTop++; CursorLeft = 0; return; }
            if (CursorTop == 0) { _screen[CursorLeft] = value; }
            CursorLeft++;
        }
        public void Flush() { }
        public void ShowLatestOutput() { }
        public void ScrollPageUp() => PageUpCount++;
        public void ScrollPageDown() => PageDownCount++;
        public void MoveCursorLeft() => CursorLeft = Math.Max(0, CursorLeft - 1);
        public void MoveCursorRight() => CursorLeft = Math.Min(Cols - 1, CursorLeft + 1);
        public void SetCursorPosition(int left, int top)
        {
            if ((uint)left >= Cols || (uint)top >= Rows) { throw new InvalidOperationException("Cursor off test screen"); }
            CursorLeft = left;
            CursorTop = top;
        }
    }
}
