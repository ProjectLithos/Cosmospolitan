// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Globalization;

namespace Cosmospolitan.Shell;

// Preserve the original Shell grammar, including raw argument spacing.
internal readonly struct ShellArguments
{
    private readonly string[] _tokens;
    public ShellArguments(string line, string[] tokens)
    {
        _tokens = tokens;
        int split = line.IndexOf(' ');
        RawTail = split < 0 ? string.Empty : line.Substring(split + 1);
    }
    public static string[] Tokenize(string line) => line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    public int Count => _tokens.Length - 1;
    public string CommandToken => _tokens[0];
    public string RawTail { get; }
    public string this[int index] => _tokens[index + 1];
    public string GetOrDefault(int index, string fallback) => index < Count ? this[index] : fallback;
    public string Join(int startIndex)
    {
        if (startIndex >= Count) { return string.Empty; }
        string result = this[startIndex];
        for (int i = startIndex + 1; i < Count; i++) { result += " " + this[i]; }
        return result;
    }
    public bool TryGetInt(int index, out int value)
    {
        value = 0;
        return index < Count && int.TryParse(this[index], out value);
    }
    public bool TryGetUInt(int index, out uint value)
    {
        value = 0;
        return index < Count && uint.TryParse(this[index], out value);
    }
    public bool TryGetULong(int index, out ulong value)
    {
        value = 0;
        return index < Count && ulong.TryParse(this[index], out value);
    }
    public bool TryGetHexByte(int index, out byte value)
    {
        value = 0;
        return index < Count && byte.TryParse(this[index], NumberStyles.HexNumber, null, out value);
    }
    public string GetLower(int index) => this[index].ToLower();
}
