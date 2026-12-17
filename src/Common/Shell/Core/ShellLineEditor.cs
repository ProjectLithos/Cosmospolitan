// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System.Collections.Generic;
using System.Text;

namespace Cosmospolitan.Shell;

// These are semantic input events, not hardware scan codes or CABI wire values.
internal enum ShellEditKey
{
    Character, Enter, Backspace, Delete, Left, Right, Home, End, Up, Down, PageUp, PageDown
}

internal readonly record struct ShellEditEvent(ShellEditKey Key, char Character = '\0');

// The binding owns the event wait, rendering and session history persistence.
// A null event means end of input; implementations must not poll for input.
internal interface IShellLineHost
{
    ShellEditEvent? ReadKey();
    bool IsRemote { get; }
    bool HistoryEnabled { get; }
    IReadOnlyList<string> History { get; }
    void RecordLine(string line);
    int CursorLeft { get; }
    int CursorTop { get; }
    int Cols { get; }
    int Rows { get; }
    void Write(char value);
    void Flush();
    void ShowLatestOutput();
    void ScrollPageUp();
    void ScrollPageDown();
    void MoveCursorLeft();
    void MoveCursorRight();
    void SetCursorPosition(int left, int top);
}

// One recall cursor per read, with a saved draft rather than a global index.
internal sealed class ShellHistoryRecall
{
    private int _index;
    private string _draft = string.Empty;

    public ShellHistoryRecall(int count) => _index = count;

    public string? Previous(IReadOnlyList<string> history, string current)
    {
        if (_index > history.Count) { _index = history.Count; }
        if (_index == 0) { return null; }
        if (_index == history.Count) { _draft = current; }
        return history[--_index];
    }

    public string? Next(IReadOnlyList<string> history)
    {
        if (_index >= history.Count) { return null; }
        ++_index;
        return _index == history.Count ? _draft : history[_index];
    }
}

/// <summary>Shared interactive editor, extracted from the monolithic console implementation.</summary>
internal static class ShellLineEditor
{
    public static string? ReadLine(IShellLineHost host)
    {
        StringBuilder line = new();
        int cursor = 0;
        ShellHistoryRecall recall = new(host.History.Count);
        while (true)
        {
            ShellEditEvent? input = host.ReadKey();
            if (input is not ShellEditEvent key) { return null; }
            switch (key.Key)
            {
                case ShellEditKey.PageUp:
                    if (!host.IsRemote) { host.ScrollPageUp(); }
                    break;
                case ShellEditKey.PageDown:
                    if (!host.IsRemote) { host.ScrollPageDown(); }
                    break;
                case ShellEditKey.Enter:
                    host.ShowLatestOutput();
                    host.Write('\n');
                    host.Flush();
                    string completed = line.ToString();
                    if (host.HistoryEnabled) { host.RecordLine(completed); }
                    return completed;
                case ShellEditKey.Backspace:
                    if (cursor > 0)
                    {
                        host.ShowLatestOutput();
                        line.Remove(--cursor, 1);
                        host.MoveCursorLeft();
                        RedrawTail(host, line, cursor);
                        host.Flush();
                    }
                    break;
                case ShellEditKey.Delete:
                    if (cursor < line.Length)
                    {
                        host.ShowLatestOutput();
                        line.Remove(cursor, 1);
                        RedrawTail(host, line, cursor);
                        host.Flush();
                    }
                    break;
                case ShellEditKey.Up:
                    if (host.HistoryEnabled && recall.Previous(host.History, line.ToString()) is string previous)
                    {
                        ReplaceLine(host, line, ref cursor, previous);
                        host.Flush();
                    }
                    break;
                case ShellEditKey.Down:
                    if (host.HistoryEnabled && recall.Next(host.History) is string next)
                    {
                        ReplaceLine(host, line, ref cursor, next);
                        host.Flush();
                    }
                    break;
                case ShellEditKey.Left:
                    if (cursor > 0)
                    {
                        host.ShowLatestOutput();
                        cursor--;
                        host.MoveCursorLeft();
                        host.Flush();
                    }
                    break;
                case ShellEditKey.Right:
                    if (cursor < line.Length)
                    {
                        host.ShowLatestOutput();
                        cursor++;
                        host.MoveCursorRight();
                        host.Flush();
                    }
                    break;
                case ShellEditKey.Home:
                    if (cursor > 0) { host.ShowLatestOutput(); }
                    while (cursor > 0) { cursor--; host.MoveCursorLeft(); }
                    host.Flush();
                    break;
                case ShellEditKey.End:
                    if (cursor < line.Length) { host.ShowLatestOutput(); }
                    while (cursor < line.Length) { cursor++; host.MoveCursorRight(); }
                    host.Flush();
                    break;
                case ShellEditKey.Character:
                    if (key.Character != '\0')
                    {
                        host.ShowLatestOutput();
                        Insert(host, line, ref cursor, key.Character);
                        host.Flush();
                    }
                    break;
            }
        }
    }

    // Preserve the existing screen and remote-terminal redraw contract.
    private static void ReplaceLine(IShellLineHost host, StringBuilder line, ref int cursor, string replacement)
    {
        host.ShowLatestOutput();
        int oldLength = line.Length;
        int originColumn = host.CursorLeft - cursor;
        int originRow = host.CursorTop;
        while (originColumn < 0 && originRow > 0)
        {
            originColumn += host.Cols;
            originRow--;
        }
        if (originColumn < 0) { originColumn = 0; }
        host.SetCursorPosition(originColumn, originRow);
        line.Clear();
        line.Append(replacement);
        int drawLength = oldLength > line.Length ? oldLength : line.Length;
        for (int i = 0; i < drawLength; i++) { host.Write(i < line.Length ? line[i] : ' '); }
        cursor = line.Length;
        int cursorColumn = originColumn + cursor;
        int cursorRow = originRow + cursorColumn / host.Cols;
        if (cursorRow < host.Rows) { host.SetCursorPosition(cursorColumn % host.Cols, cursorRow); }
    }

    private static void Insert(IShellLineHost host, StringBuilder line, ref int cursor, char value)
    {
        if (cursor == line.Length)
        {
            line.Append(value);
            cursor++;
            host.Write(value);
            return;
        }
        line.Insert(cursor, value);
        cursor++;
        int left = host.CursorLeft + 1;
        int top = host.CursorTop;
        for (int i = cursor - 1; i < line.Length; i++) { host.Write(line[i]); }
        host.SetCursorPosition(left, top);
    }

    private static void RedrawTail(IShellLineHost host, StringBuilder line, int cursor)
    {
        int left = host.CursorLeft;
        int top = host.CursorTop;
        for (int i = cursor; i < line.Length; i++) { host.Write(line[i]); }
        host.Write(' ');
        host.SetCursorPosition(left, top);
    }
}
